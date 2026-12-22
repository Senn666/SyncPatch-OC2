using System;
using System.Collections.Generic;
using System.Globalization;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Diagnostics;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Safety;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道收发中枢（v0.1.3 按需介入，协议 v4）：
    /// - payload 注册（Example 未被本体占用）、双向 hello/ack 握手与心跳保活
    /// - 静默监测：客机只挂只读钩子观察 RunCorrection 纠偏量，平时不发 coord、主机不硬对齐
    /// - 按需触发：客机在滑动窗口内累计足够纠偏后开始干预；常开模式握手后直接保持干预
    /// - 乾预期：客机跳过原版纠正并按 Coord.SendHz 上报位置+朝向；主机缓存姿态并在物理帧后置
    ///   以有界平滑跟随（半衰期/限速，MovePosition/MoveRotation，不改 velocity；目标 0.5s 过期交还原版）
    /// - v0.1.6：主机跟随期间临时插值 + 转向角速度上限；事件坐标独立缓存避免被普通包覆盖；
    ///   投掷/放置另发事件物品实体位姿（OpcodeEventItem）；主客机检测强制位移（重生/大跳变/失活）
    ///   后撤销干预并暂交还原版（Ack.Ready=false + 抑制窗口）；客机空闲且主机副本落后时
    ///   用地面网格寻路并向主机发送合成移动轴让原版模拟走过去（实验，可配置关闭）
    /// - 事件姿态借用：临时搬运角色并同步携带物品本体与物理容器，返回时按仍携带与否还原或保留
    /// - 客机自主交还：原版纠偏量连续稳定低于阈值 → 停发 coord、恢复原版纠正
    /// - 主机看门狗：跟随后的残差持续超硬上限 → 撤销干预（Ack.Ready=false 通知客机恢复原版）
    /// - 心跳超时、换关实体变化、异常熔断、异版本包限流记录、CSV 诊断
    /// 只走游戏既有通道，不发起任何外部连接。
    /// </summary>
    internal sealed class ChannelHub
    {
        private static readonly SyncMessage s_Payload = new SyncMessage();

        private readonly LogRouter _log;
        private readonly PluginConfig _config;
        private readonly RoleDetector _role;
        private readonly GameBridge _bridge;
        private readonly DiagnosticCsv _csv;
        private readonly CircuitBreaker _circuit;

        // 主机侧：就绪用户 -> 最近心跳时刻
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _readyUsers =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, uint> _lastSeqByUser =
            new Dictionary<IOnlineMultiplayerSessionUserId, uint>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, uint> _entityByUser =
            new Dictionary<IOnlineMultiplayerSessionUserId, uint>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _reportedRttByUser =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();

        // 主机侧：干预期状态与漂移看门狗
        private readonly HashSet<IOnlineMultiplayerSessionUserId> _interveningUsers =
            new HashSet<IOnlineMultiplayerSessionUserId>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _lastInterveneCoord =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _revokedUntil =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _hardResidualSince =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();

        // 主机侧：实体 -> 最近一次上报姿态（仅在干预期收到 coord 时缓存）
        private readonly Dictionary<uint, RemotePose> _remotePoses = new Dictionary<uint, RemotePose>();

        // 主机侧：实体 -> 最近一次 IsEvent 上报姿态（独立缓存，避免被随后的普通 coord 覆盖）
        private readonly Dictionary<uint, RemotePose> _eventPoses = new Dictionary<uint, RemotePose>();

        // 主机侧：厨师实体 -> 最近一次事件物品快照（OpcodeEventItem，投掷/放置瞬间的物品实体位姿）
        private readonly Dictionary<uint, EventItemSnapshot> _eventItems =
            new Dictionary<uint, EventItemSnapshot>();

        // 主机侧：干预期平滑跟随目标（实体 -> 角色控制与最近上报位姿）
        private readonly Dictionary<uint, HostFollowState> _hostFollows =
            new Dictionary<uint, HostFollowState>();
        private float _lastResidualCsvTime;

        private struct EventItemSnapshot
        {
            public uint ItemEntityId;
            public Vector3 Position;
            public Vector3 Forward;
            public float ReceivedAt;
        }

        private struct HostFollowState
        {
            public PlayerControls Controls;
            public Rigidbody Body;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool HasRotation;
            public float UpdatedAt;
            public bool HasSavedInterpolation;
            public RigidbodyInterpolation SavedInterpolation;
            public bool InterpolationApplied;
        }

        // 客机侧：握手 / 干预 / 交还 / 触发统计
        private bool _serverAcked;
        private bool _intervening;
        private uint _localEntityId;
        private float _lastHelloTime;
        private float _lastCoordTime = -999f;
        private float _lastEventCoordTime;
        private float _lastAckTime;
        private float _intervenedAt;
        private float _cooldownUntil;
        private float _handoverStableSince = -1f;
        private uint _coordSeq;
        private uint _eventItemSeq;
        private float _lastRtt;
        private readonly Queue<float> _triggerTimes = new Queue<float>();
        private int _lastDroppedVersion = int.MinValue;

        // 客机侧：强制位移抑制与主机副本追走（P0/P3）
        private bool _lastLocalPosValid;
        private Vector3 _lastLocalPos;
        private float _lastLocalPosTime;
        private float _forcedMoveSuppressUntil;
        private bool _walkSending;
        private bool _walkHasTarget;
        private Vector3 _walkTarget;
        private float _walkPathTime;
        private float _walkLastSentAt;
        private Quaternion _walkLastRotation = Quaternion.identity;
        private bool _walkLastUnderControl = true;
        private int _walkStopPending;
        private float _walkStopNextAt;
        private bool _walkNavMissingLogged;

        private readonly OrderedMessageReceivedCallback _serverCallback;
        private readonly OrderedMessageReceivedCallback _clientCallback;

        private bool _payloadRegistered;
        private bool _callbacksHooked;

        private const float ResidualCsvIntervalSeconds = 0.5f;   // residual CSV 独立节流到 2Hz
        private const float RemotePoseMaxAgeSeconds = 2f;        // 超过该时长视为姿态失效
        private const float EventPoseMinIntervalSeconds = 0.05f;
        private const float HostInterveneIdleExitSeconds = 1f;   // 主机 1s 收不到 coord 自动退出干预期
        private const float HostRevokeBlockSeconds = 2f;         // 撤销后忽略在途 coord / 下发 Ready=false 的时长
        private const float HostFollowStaleSeconds = 0.5f;       // 超过该时长未更新则停止跟随，交还原版模拟
        private const float EventPosePreferSeconds = 0.45f;      // 事件姿态缓存优先期（秒）
        private const float EventItemMaxAgeSeconds = 1f;         // 事件物品快照有效期（秒）
        private const float ForcedJumpSpeedFloor = 15f;          // 位置跳变判定附加速率下限（米/秒），防丢包后误判
        private const float WalkRecomputeSeconds = 0.25f;        // 追走路径重算周期（秒）
        private const float WalkSendIntervalSeconds = 1f / 15f;  // 合成移动轴发送间隔
        private const int WalkStopSends = 3;                     // 停止追走时补发的零轴包数量

        public bool ServerAcked { get { return _serverAcked; } }
        public bool IsClientIntervening { get { return _intervening; } }
        public bool HasInterveningClient { get { return _interveningUsers.Count > 0; } }
        public float LastRtt { get { return _lastRtt; } }
        public uint LocalEntityId { get { return _localEntityId; } }

        public ChannelHub(LogRouter log, PluginConfig config, RoleDetector role, GameBridge bridge,
                          DiagnosticCsv csv, CircuitBreaker circuit)
        {
            _log = log;
            _config = config;
            _role = role;
            _bridge = bridge;
            _csv = csv;
            _circuit = circuit;
            _serverCallback = OnServerMessage;
            _clientCallback = OnClientMessage;
        }

        /// <summary>在 MultiplayerController.Awake postfix 后调用。</summary>
        public void Initialise()
        {
            TryRegisterPayload();
            if (!_bridge.Initialise())
            {
                return;
            }
            TryHookCallbacks();
        }

        private void TryRegisterPayload()
        {
            try
            {
                SerialisationRegistry<MessageType>.RegisterMessageType(MessageType.Example, s_Payload);
                _payloadRegistered = true;
                _log.Info("Example 通道：payload 注册完成（v" + SyncMessage.ProtocolVersion + "）");
                _csv.Append(_role.LastRole, 0, "payload_registered", 0f, 0, 0f, "v" + SyncMessage.ProtocolVersion);
            }
            catch (Exception ex)
            {
                _payloadRegistered = false;
                _log.Warn("Example 通道：payload 注册失败 — " + ex.GetType().Name + " " + ex.Message);
                _circuit.Record("payload.register", ex);
            }
        }

        private void TryHookCallbacks()
        {
            if (_callbacksHooked)
            {
                return;
            }
            try
            {
                _bridge.RegisterExampleCallback(true, _serverCallback);
                _bridge.RegisterExampleCallback(false, _clientCallback);
                _callbacksHooked = true;
                _log.Info("Example 通道：server/client 回调挂接完成");
            }
            catch (Exception ex)
            {
                _callbacksHooked = false;
                _log.Warn("Example 通道：回调挂接失败 — " + ex.GetType().Name + " " + ex.Message);
                _circuit.Record("callback.hook", ex);
            }
        }

        public void Shutdown()
        {
            _callbacksHooked = false;
            _payloadRegistered = false;
            try
            {
                if (_bridge.Available)
                {
                    _bridge.UnregisterExampleCallback(true, _serverCallback);
                    _bridge.UnregisterExampleCallback(false, _clientCallback);
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Example 通道：回调卸载异常 — " + ex.GetType().Name);
                _circuit.Record("callback.unhook", ex);
            }
            ResetAll();
        }

        /// <summary>每帧调用（主机与客机都调）：熔断 Tick 外部推进；心跳 sweep；客机超时与发包。</summary>
        public void Tick(float now)
        {
            if (_circuit.IsTripped)
            {
                return;
            }
            if (_role.IsServer)
            {
                SweepReadyUsers(now);
                SweepHostForcedMoves(now);
                SweepInterveningUsers(now);
            }
            if (_role.IsClient)
            {
                CheckClientTimeouts(now);
                TickClient(now);
            }
        }

        /// <summary>主机侧：清理超过心跳超时的就绪用户及其干预/看门狗状态。</summary>
        private void SweepReadyUsers(float now)
        {
            float timeout = Mathf.Max(1f, _config.HandshakeTimeoutSeconds.Value);
            List<IOnlineMultiplayerSessionUserId> expired = null;
            foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, float> kv in _readyUsers)
            {
                if (now - kv.Value > timeout)
                {
                    if (expired == null)
                    {
                        expired = new List<IOnlineMultiplayerSessionUserId>();
                    }
                    expired.Add(kv.Key);
                }
            }
            if (expired == null)
            {
                return;
            }
            for (int i = 0; i < expired.Count; i++)
            {
                IOnlineMultiplayerSessionUserId user = expired[i];
                if (_interveningUsers.Contains(user))
                {
                    uint entity = EntityOfUser(user);
                    _csv.Append("host", entity, "intervene_end", 0f, 0, 0f,
                        "reason=timeout;user=" + SafeName(user));
                }
                _readyUsers.Remove(user);
                ClearHostUserState(user, true);
                _log.Info("[host] 心跳超时，移除就绪用户 " + SafeName(user));
                _csv.Append("host", 0, "heartbeat_timeout", 0f, 0, 0f, SafeName(user));
            }
        }

        /// <summary>清理单个主机侧用户的全部会话/干预/看门狗状态（不影响其它用户）。</summary>
        private void ClearHostUserState(IOnlineMultiplayerSessionUserId user, bool removeSeqToo)
        {
            _interveningUsers.Remove(user);
            _lastInterveneCoord.Remove(user);
            _revokedUntil.Remove(user);
            _hardResidualSince.Remove(user);
            _reportedRttByUser.Remove(user);
            uint entity;
            if (_entityByUser.TryGetValue(user, out entity))
            {
                _remotePoses.Remove(entity);
                _eventPoses.Remove(entity);
                _eventItems.Remove(entity);
                ClearHostFollow(entity);
            }
            _entityByUser.Remove(user);
            if (removeSeqToo)
            {
                _lastSeqByUser.Remove(user);
            }
        }

        private uint EntityOfUser(IOnlineMultiplayerSessionUserId user)
        {
            uint entity;
            return _entityByUser.TryGetValue(user, out entity) ? entity : 0;
        }

        private float ReportedRttOfUser(IOnlineMultiplayerSessionUserId user)
        {
            float rtt;
            return _reportedRttByUser.TryGetValue(user, out rtt) ? rtt : 0f;
        }

        /// <summary>
        /// v0.1.6 主机侧强制位移巡检：干预期内若主机侧该角色进入重生、刚体变 kinematic 或脱离玩家控制
        /// （上炮/传送门/过场等），立即按强制位移撤销干预并交还原版，不等下一次 coord 或看门狗超时。
        /// </summary>
        private void SweepHostForcedMoves(float now)
        {
            if (_interveningUsers.Count == 0 || _entityByUser.Count == 0 || Time.timeScale <= 0f)
            {
                return;
            }
            List<IOnlineMultiplayerSessionUserId> users = null;
            List<uint> entities = null;
            List<string> triggers = null;
            foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, uint> kv in _entityByUser)
            {
                if (!_interveningUsers.Contains(kv.Key))
                {
                    continue;
                }
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(kv.Value);
                if (entry == null || entry.m_GameObject == null)
                {
                    continue;
                }
                PlayerControls controls = entry.m_GameObject.GetComponent<PlayerControls>();
                Rigidbody body = entry.m_GameObject.GetComponent<Rigidbody>();
                string trigger = null;
                if (controls != null && controls.m_bRespawning)
                {
                    trigger = "respawn";
                }
                else if (body != null && body.isKinematic)
                {
                    trigger = "kinematic";
                }
                else if (controls != null && !controls.enabled)
                {
                    trigger = "control_disabled";
                }
                if (trigger == null)
                {
                    continue;
                }
                if (users == null)
                {
                    users = new List<IOnlineMultiplayerSessionUserId>();
                    entities = new List<uint>();
                    triggers = new List<string>();
                }
                users.Add(kv.Key);
                entities.Add(kv.Value);
                triggers.Add(trigger);
            }
            if (users == null)
            {
                return;
            }
            Server server = _bridge.GetServer();
            float hold = Mathf.Clamp(_config.ForcedMoveHoldSeconds.Value, 0.5f, 10f);
            for (int i = 0; i < users.Count; i++)
            {
                uint seq = 0;
                uint tmp;
                if (_lastSeqByUser.TryGetValue(users[i], out tmp))
                {
                    seq = tmp;
                }
                string detail = "reason=forced_move;trigger=" + triggers[i] +
                                ";hold_s=" + hold.ToString("F1", CultureInfo.InvariantCulture) +
                                ";user=" + SafeName(users[i]);
                RevokeHostIntervention(users[i], entities[i], server, now, "forced_move", detail,
                    hold, 0f, seq, ReportedRttOfUser(users[i]));
            }
        }

        /// <summary>主机侧：收不到 coord 超过 1 秒自动退出干预期（客机已交还或不再上报）。</summary>
        private void SweepInterveningUsers(float now)
        {
            List<IOnlineMultiplayerSessionUserId> idle = null;
            foreach (IOnlineMultiplayerSessionUserId user in _interveningUsers)
            {
                float last;
                if (!_lastInterveneCoord.TryGetValue(user, out last))
                {
                    last = 0f;
                }
                if (now - last > HostInterveneIdleExitSeconds)
                {
                    if (idle == null)
                    {
                        idle = new List<IOnlineMultiplayerSessionUserId>();
                    }
                    idle.Add(user);
                }
            }
            if (idle == null)
            {
                return;
            }
            for (int i = 0; i < idle.Count; i++)
            {
                IOnlineMultiplayerSessionUserId user = idle[i];
                uint entity = EntityOfUser(user);
                _interveningUsers.Remove(user);
                _lastInterveneCoord.Remove(user);
                _hardResidualSince.Remove(user);
                if (entity != 0)
                {
                    _remotePoses.Remove(entity);
                    _eventPoses.Remove(entity);
                    _eventItems.Remove(entity);
                    ClearHostFollow(entity);
                }
                _entityByUser.Remove(user);
                _log.Info("[host] 客机停止上报，退出干预状态 " + SafeName(user));
                _csv.Append("host", entity, "intervene_end", 0f, 0, 0f,
                    "reason=idle;user=" + SafeName(user));
            }
        }

        /// <summary>客机侧：心跳/ack 超时则整体回退原版，防止幽灵接管。</summary>
        private void CheckClientTimeouts(float now)
        {
            float timeout = Mathf.Max(1f, _config.HandshakeTimeoutSeconds.Value);
            if (_serverAcked && now - _lastAckTime > timeout)
            {
                bool wasIntervening = _intervening;
                if (wasIntervening)
                {
                    ExitClientIntervention("timeout", "reason=timeout");
                }
                _log.Warn("[client] 主机心跳超时，握手/干预失效，恢复原版纠正");
                _csv.Append("client", _localEntityId, "ack_timeout", 0f, _coordSeq, _lastRtt, "restore vanilla");
                _serverAcked = false;
                _intervening = false;
                _handoverStableSince = -1f;
                _lastHelloTime = 0f;
                _triggerTimes.Clear();
            }
        }

        /// <summary>客机每帧调用：节流发送 hello / heartbeat；按需触发统计外的常开自动介入与 coord 上报。</summary>
        private void TickClient(float now)
        {
            if (!_callbacksHooked || !_payloadRegistered)
            {
                return;
            }
            Client client = _bridge.GetClient();
            if (client == null)
            {
                return;
            }

            float interval = Mathf.Max(0.1f, _config.HandshakeIntervalSeconds.Value);
            if (now - _lastHelloTime >= interval)
            {
                _lastHelloTime = now;
                if (!_serverAcked)
                {
                    client.SendMessageToServer(MessageType.Example, SyncMessage.Hello(), true);
                    _log.Debug("-> hello");
                }
                else
                {
                    client.SendMessageToServer(MessageType.Example,
                        SyncMessage.Heartbeat(_coordSeq, _lastRtt), true);
                }
            }

            if (!_serverAcked || _localEntityId == 0)
            {
                return;
            }

            // v0.1.6：先检测重生/瞬移等强制位移，命中则退出并进入抑制窗口
            UpdateClientForcedMoveGuard(now);

            if (_config.AlwaysOnMode.Value && !_intervening && now >= _cooldownUntil &&
                now >= _forcedMoveSuppressUntil)
            {
                StartClientIntervention("always_on", "reason=always_on");
            }

            // 只有干预期才持续上报坐标；静默监测期不发 coord（主机不硬对齐、保持原版模拟）
            if (_intervening)
            {
                SendCoord(client, now);
                UpdateClientCatchUpWalk(client, now);
            }
            else
            {
                StopClientCatchUpWalk(client, "not_intervening", now);
            }
            UpdateWalkStopPackets(client, now);
        }

        /// <summary>
        /// v0.1.6 客机侧强制位移检测：本地厨师重生标志为真，或单帧/短时间位置跳变超过阈值且速度异常，
        /// 立即退出干预并设定抑制窗口，防止重生/大炮/传送门后的原版纠偏被误当成回弹再次触发。
        /// </summary>
        private void UpdateClientForcedMoveGuard(float now)
        {
            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                _lastLocalPosValid = false;
                return;
            }
            Vector3 pos = chef.transform.position;
            PlayerControls controls = chef.GetComponent<PlayerControls>();
            Rigidbody chefBody = chef.GetComponent<Rigidbody>();
            string trigger = null;
            float dt = now - _lastLocalPosTime;
            if (controls != null && controls.m_bRespawning)
            {
                trigger = "respawn";
            }
            else if (controls != null && !controls.enabled)
            {
                trigger = "control_disabled";
            }
            else if (chefBody != null && chefBody.isKinematic)
            {
                trigger = "kinematic";
            }
            else if (_lastLocalPosValid && dt > 0f && dt <= 0.25f)
            {
                float delta = (pos - _lastLocalPos).magnitude;
                float jump = Mathf.Clamp(_config.ForcedMoveJumpMeters.Value, 1f, 10f);
                if (delta > jump && delta > ForcedJumpSpeedFloor * dt)
                {
                    trigger = "jump;delta=" + delta.ToString("F2", CultureInfo.InvariantCulture) +
                              ";dt_ms=" + (dt * 1000f).ToString("F0", CultureInfo.InvariantCulture);
                }
            }
            _lastLocalPos = pos;
            _lastLocalPosTime = now;
            _lastLocalPosValid = true;
            if (trigger == null)
            {
                return;
            }
            if (now < _forcedMoveSuppressUntil)
            {
                return;
            }
            float hold = Mathf.Clamp(_config.ForcedMoveHoldSeconds.Value, 0.5f, 10f);
            _forcedMoveSuppressUntil = now + hold;
            _triggerTimes.Clear();
            _handoverStableSince = -1f;
            string detail = "reason=forced_move;trigger=" + trigger +
                            ";hold_s=" + hold.ToString("F1", CultureInfo.InvariantCulture);
            if (_intervening)
            {
                _log.Warn("[client] 强制位移，退出干预并交还原版 trigger=" + trigger);
                _csv.Append("client", _localEntityId, "forced_move", 0f, _coordSeq, _lastRtt, detail);
                ExitClientIntervention("forced_move", detail);
            }
            else
            {
                _log.Debug("[client] 强制位移，抑制按需触发 trigger=" + trigger);
            }
        }

        /// <summary>
        /// v0.1.6 客机空闲追赶（P3，实验）：干预期内本地未按键、静止，主机副本落后
        /// [停止距离, 最大距离] 时，在地面网格上规划路径，把朝向下一路径点的合成移动轴
        /// 写入 Input 通道（只影响主机侧原版模拟，不改本机移动），让主机画面看到角色自己走过去。
        /// 无网格/寻路异常/条件不满足时静默跳过并发送零轴停止。
        /// </summary>
        private void UpdateClientCatchUpWalk(Client client, float now)
        {
            if (!_config.HostWalkCatchUpEnabled.Value)
            {
                StopClientCatchUpWalk(client, "disabled", now);
                return;
            }
            if (now < _forcedMoveSuppressUntil)
            {
                StopClientCatchUpWalk(client, "forced_move_hold", now);
                return;
            }
            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                StopClientCatchUpWalk(client, "no_chef", now);
                return;
            }
            PlayerControls controls = chef.GetComponent<PlayerControls>();
            if (!IsLocalIdleForWalk(controls, chef))
            {
                StopClientCatchUpWalk(client, "not_idle", now);
                return;
            }
            ClientChefSynchroniser sync = chef.GetComponent<ClientChefSynchroniser>();
            if (sync == null)
            {
                StopClientCatchUpWalk(client, "no_sync", now);
                return;
            }
            Vector3 localPos = chef.transform.position;
            Vector3 hostPos = sync.GetServerGlobalPosition();
            Vector3 gapVec = localPos - hostPos;
            gapVec.y = 0f;
            float gap = gapVec.magnitude;
            float stopDist = Mathf.Clamp(_config.HostWalkCatchUpStopMeters.Value, 0.15f, 2f);
            float maxDist = Mathf.Clamp(_config.HostWalkCatchUpMaxDistanceMeters.Value, 2f, 20f);
            if (gap <= stopDist)
            {
                StopClientCatchUpWalk(client, "arrived", now);
                return;
            }
            if (gap > maxDist)
            {
                StopClientCatchUpWalk(client, "too_far", now);
                return;
            }
            if (!_walkSending && gap < stopDist + 0.2f)
            {
                return;
            }
            if (!_walkHasTarget || now - _walkPathTime >= WalkRecomputeSeconds)
            {
                Vector3 target;
                if (!TryComputeWalkTarget(hostPos, localPos, out target))
                {
                    StopClientCatchUpWalk(client, "no_path", now);
                    return;
                }
                _walkTarget = target;
                _walkHasTarget = true;
                _walkPathTime = now;
            }
            Vector3 dir = _walkTarget - hostPos;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.04f)
            {
                dir = localPos - hostPos;
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 1e-4f)
            {
                StopClientCatchUpWalk(client, "zero_dir", now);
                return;
            }
            dir.Normalize();
            if (now - _walkLastSentAt >= WalkSendIntervalSeconds || !_walkSending)
            {
                if (!_walkSending)
                {
                    _walkStopPending = 0;
                    _log.Debug("[client] 主机副本追走开始 gap=" + gap.ToString("F2", CultureInfo.InvariantCulture));
                    _csv.Append("client", _localEntityId, "walk_start", gap, _coordSeq, _lastRtt,
                        "max_m=" + maxDist.ToString("F1", CultureInfo.InvariantCulture));
                }
                SendSyntheticAxis(client, controls, dir);
                _walkLastSentAt = now;
                _walkSending = true;
            }
        }

        private bool IsLocalIdleForWalk(PlayerControls controls, GameObject chef)
        {
            if (controls == null || controls.ControlScheme == null || controls.Movement == null)
            {
                return false;
            }
            if (controls.m_bRespawning || !controls.GetDirectlyUnderPlayerControl())
            {
                return false;
            }
            PlayerControls.ControlSchemeData scheme = controls.ControlScheme;
            if (scheme.m_moveX == null || scheme.m_moveY == null)
            {
                return false;
            }
            if (Mathf.Abs(scheme.m_moveX.GetValue()) > 0.05f || Mathf.Abs(scheme.m_moveY.GetValue()) > 0.05f)
            {
                return false;
            }
            if ((scheme.m_pickupButton != null && scheme.m_pickupButton.IsDown()) ||
                (scheme.m_worksurfaceUseButton != null && scheme.m_worksurfaceUseButton.IsDown()) ||
                (scheme.m_dashButton != null && scheme.m_dashButton.IsDown()) ||
                (scheme.m_curseButton != null && scheme.m_curseButton.IsDown()))
            {
                return false;
            }
            Rigidbody rb = chef.GetComponent<Rigidbody>();
            Vector3 v = rb != null ? rb.velocity : Vector3.zero;
            v.y = 0f;
            return v.magnitude <= 0.2f;
        }

        /// <summary>用关卡地面导航网格找主机副本位置到客机位置的下一个路径点（失败返回 false）。</summary>
        private bool TryComputeWalkTarget(Vector3 hostPos, Vector3 localPos, out Vector3 target)
        {
            target = localPos;
            try
            {
                GridNavSpace nav = GameUtils.GetGridNavSpace();
                if (nav == null)
                {
                    if (!_walkNavMissingLogged)
                    {
                        _walkNavMissingLogged = true;
                        _log.Debug("[client] 当前关卡没有 GridNavSpace，跳过追走");
                    }
                    return false;
                }
                Point2 start = nav.GetNavPoint(hostPos);
                Point2 end = nav.GetNavPoint(localPos);
                List<Vector3> path = nav.FindPath(start, end);
                if (path == null || path.Count == 0)
                {
                    return false;
                }
                Vector3 chosen = path[path.Count - 1];
                for (int i = 0; i < path.Count; i++)
                {
                    Vector3 d = path[i] - hostPos;
                    d.y = 0f;
                    if (d.magnitude >= 0.6f)
                    {
                        chosen = path[i];
                        break;
                    }
                }
                Vector3 cd = chosen - hostPos;
                cd.y = 0f;
                if (cd.magnitude < 0.05f)
                {
                    Vector3 ld = localPos - hostPos;
                    ld.y = 0f;
                    if (ld.sqrMagnitude < 0.01f)
                    {
                        return false;
                    }
                    target = hostPos + ld.normalized * 0.6f;
                }
                else
                {
                    target = chosen;
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!_walkNavMissingLogged)
                {
                    _walkNavMissingLogged = true;
                    _log.Debug("[client] 追走寻路不可用（仅本地记录）：" + ex.GetType().Name + " " + ex.Message);
                }
                return false;
            }
        }

        /// <summary>按方向发送一条合成输入轴（不动本机，只让主机原版模拟移动主机副本）。</summary>
        private void SendSyntheticAxis(Client client, PlayerControls controls, Vector3 dir)
        {
            Vector3 d = dir;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f)
            {
                return;
            }
            d.Normalize();
            float sx = controls.Movement.XAxisAllignment == PlayerControls.InversionType.Normal ? 1f : -1f;
            float sy = controls.Movement.YAxisAllignment == PlayerControls.InversionType.Normal ? 1f : -1f;
            ControllerStateMessage msg = new ControllerStateMessage();
            msg.m_uChefEntityID = _localEntityId;
            msg.m_ButtonStates = 0;
            msg.m_AxisX = d.x * sx;
            msg.m_AxisY = -d.z * sy;
            msg.m_Time = Time.time;
            msg.m_underControl = controls.GetDirectlyUnderPlayerControl();
            msg.rotation = Quaternion.LookRotation(d, Vector3.up);
            _walkLastRotation = msg.rotation;
            _walkLastUnderControl = msg.m_underControl;
            client.SendMessageToServer(MessageType.Input, msg);
        }

        private void StopClientCatchUpWalk(Client client, string reason, float now)
        {
            _walkHasTarget = false;
            if (!_walkSending)
            {
                return;
            }
            _walkSending = false;
            _log.Debug("[client] 主机副本追走停止 reason=" + reason);
            _csv.Append("client", _localEntityId, "walk_end", 0f, _coordSeq, _lastRtt, "reason=" + reason);
            if (reason == "not_idle")
            {
                // 玩家开始操作：真实输入包会在状态变化时自行覆盖合成轴，
                // 此时再补零轴包会把刚发出的真实输入冲掉，故只停发不补零。
                _walkStopPending = 0;
                return;
            }
            _walkStopPending = WalkStopSends;
            _walkStopNextAt = now;
            UpdateWalkStopPackets(client, now);
        }

        private void SendZeroAxisPacket(Client client)
        {
            if (client == null || _localEntityId == 0)
            {
                return;
            }
            ControllerStateMessage msg = new ControllerStateMessage();
            msg.m_uChefEntityID = _localEntityId;
            msg.m_ButtonStates = 0;
            msg.m_AxisX = 0f;
            msg.m_AxisY = 0f;
            msg.m_Time = Time.time;
            msg.m_underControl = _walkLastUnderControl;
            msg.rotation = _walkLastRotation;
            client.SendMessageToServer(MessageType.Input, msg);
        }

        private void UpdateWalkStopPackets(Client client, float now)
        {
            if (_walkStopPending <= 0 || client == null || _localEntityId == 0)
            {
                return;
            }
            if (now < _walkStopNextAt)
            {
                return;
            }
            SendZeroAxisPacket(client);
            _walkStopPending--;
            _walkStopNextAt = now + 0.06f;
        }

        private void SendCoord(Client client, float now)
        {
            float hz = Mathf.Clamp(_config.CoordSendHz.Value, 2f, 30f);
            float interval = 1f / hz;
            if (now - _lastCoordTime < interval)
            {
                return;
            }
            _lastCoordTime = now;
            SendCoordNow(client, now, false);
        }

        private void SendCoordNow(Client client, float now, bool isEvent)
        {
            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                return;
            }
            Rigidbody rb = chef.GetComponent<Rigidbody>();
            Vector3 pos = chef.transform.position;
            Vector3 vel = rb == null ? Vector3.zero : rb.velocity;
            Vector3 forward = chef.transform.forward;

            _coordSeq++;
            float sentAt = now;
            client.SendMessageToServer(
                MessageType.Example,
                SyncMessage.Coord(_localEntityId, pos, vel, forward, sentAt, sentAt, _coordSeq, isEvent), true);
            _log.Debug("-> coord entity=" + _localEntityId + " seq=" + _coordSeq +
                       " event=" + isEvent + " pos=" + pos);
        }

        /// <summary>
        /// 客机：投掷/放置按键瞬间强制补发一条带姿态与 IsEvent 的 coord。
        /// 仅干预期发送（静默监测期保持完全原版，不向主机上报）；不受 Coord.SendHz 限制，仅 50ms 最小间隔。
        /// </summary>
        public void SendEventPose()
        {
            if (_role == null || !_role.IsClient)
            {
                return;
            }
            if (_config == null || !_config.PatchEnabled.Value || (_circuit != null && _circuit.IsTripped))
            {
                return;
            }
            if (!_intervening || !_callbacksHooked || !_payloadRegistered || !_serverAcked || _localEntityId == 0)
            {
                return;
            }
            Client client = _bridge.GetClient();
            if (client == null)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (now - _lastEventCoordTime < EventPoseMinIntervalSeconds)
            {
                return;
            }
            _lastEventCoordTime = now;
            SendCoordNow(client, now, true);
        }

        /// <summary>
        /// v0.1.6 客机：投掷/放置按键瞬间另发一条独立事件物品包，携带客机当时携带物品的
        /// 实体 ID、世界位置、速度与水平朝向（同 v4 布局，新增 opcode，旧版会忽略）。
        /// 仅干预期且已握手时发送。
        /// </summary>
        public void SendEventItemPose()
        {
            if (_role == null || !_role.IsClient)
            {
                return;
            }
            if (_config == null || !_config.PatchEnabled.Value || (_circuit != null && _circuit.IsTripped))
            {
                return;
            }
            if (!_intervening || !_callbacksHooked || !_payloadRegistered || !_serverAcked || _localEntityId == 0)
            {
                return;
            }
            Client client = _bridge.GetClient();
            if (client == null)
            {
                return;
            }
            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                return;
            }
            try
            {
                ClientPlayerAttachmentCarrier carrier = chef.GetComponent<ClientPlayerAttachmentCarrier>();
                if (carrier == null)
                {
                    carrier = chef.GetComponentInChildren<ClientPlayerAttachmentCarrier>(true);
                }
                if (carrier == null)
                {
                    return;
                }
                GameObject itemGo = carrier.InspectCarriedItem(PlayerAttachTarget.Default);
                if (itemGo == null)
                {
                    return;
                }
                uint itemEntityId = EntitySerialisationRegistry.GetId(itemGo);
                if (itemEntityId == 0)
                {
                    return;
                }
                Vector3 pos = itemGo.transform.position;
                Vector3 forward = itemGo.transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude <= 1e-6f)
                {
                    forward = chef.transform.forward;
                    forward.y = 0f;
                }
                if (forward.sqrMagnitude <= 1e-6f)
                {
                    forward = Vector3.forward;
                }
                Rigidbody itemRb = itemGo.GetComponent<Rigidbody>();
                if (itemRb == null)
                {
                    itemRb = itemGo.GetComponentInChildren<Rigidbody>(true);
                }
                Vector3 vel = itemRb != null ? itemRb.velocity : Vector3.zero;
                float now = Time.unscaledTime;
                _eventItemSeq++;
                client.SendMessageToServer(MessageType.Example,
                    SyncMessage.EventItem(_localEntityId, itemEntityId, pos, vel, forward, now, _eventItemSeq), true);
                _log.Debug("-> event_item item=" + itemEntityId + " seq=" + _eventItemSeq);
            }
            catch (Exception ex)
            {
                _log.Debug("event_item 发送异常：" + ex.GetType().Name + " " + ex.Message);
                if (_circuit != null)
                {
                    _circuit.Record("client.event_item", ex);
                }
            }
        }

        /// <summary>主机：取该实体最近一次上报姿态；preferEvent 时优先 0.45s 内的事件快照；超时视为失效。</summary>
        public bool TryGetRemotePose(uint entityId, bool preferEvent, out RemotePose pose)
        {
            float now = Time.unscaledTime;
            RemotePose p;
            if (preferEvent && _eventPoses.TryGetValue(entityId, out p) &&
                now - p.ReceivedAt <= EventPosePreferSeconds)
            {
                pose = p;
                return true;
            }
            if (_remotePoses.TryGetValue(entityId, out p) && now - p.ReceivedAt <= RemotePoseMaxAgeSeconds)
            {
                pose = p;
                return true;
            }
            pose = default(RemotePose);
            return false;
        }

        /// <summary>主机：取并消费该厨师最近一次事件物品快照；匹配物品实体（传 0 表示不限）且未超时。</summary>
        public bool TryTakeEventItem(uint chefEntityId, uint itemEntityId, float now,
                                     out uint snapshotItemId, out Vector3 position, out Vector3 forward)
        {
            snapshotItemId = 0;
            position = Vector3.zero;
            forward = Vector3.forward;
            EventItemSnapshot snap;
            if (!_eventItems.TryGetValue(chefEntityId, out snap))
            {
                return false;
            }
            if (now - snap.ReceivedAt > EventItemMaxAgeSeconds)
            {
                _eventItems.Remove(chefEntityId);
                return false;
            }
            if (itemEntityId != 0 && snap.ItemEntityId != itemEntityId)
            {
                return false;
            }
            _eventItems.Remove(chefEntityId);
            snapshotItemId = snap.ItemEntityId;
            position = snap.Position;
            forward = snap.Forward;
            return true;
        }

        private void HandleServerEventItem(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            if (fromUser == null || !_readyUsers.ContainsKey(fromUser))
            {
                return;
            }
            float now = Time.unscaledTime;
            _readyUsers[fromUser] = now;
            if (IsRevoked(fromUser, now))
            {
                return;
            }
            if (!HostAuthority.IsOwner(msg.EntityId, fromUser))
            {
                return;
            }
            EventItemSnapshot snap = new EventItemSnapshot();
            snap.ItemEntityId = msg.LastSeq;
            snap.Position = msg.Position;
            snap.Forward = msg.Forward;
            snap.ReceivedAt = now;
            _eventItems[msg.EntityId] = snap;
        }

        /// <summary>
        /// 客机：RunCorrection prefix 的只读观察入口（距离 = 若未跳过原版将纠正的量）。
        /// - 未干预：按需模式滑窗统计达到阈值的纠偏，满足次数即开始干预；常开模式交给 TickClient。
        /// - 干预中：按需模式若纠偏量连续稳定低于交还阈值则自主交还；常开模式不自动交还。
        /// </summary>
        public void ObserveClientCorrection(uint entityId, float distance)
        {
            if (_config == null || !_config.PatchEnabled.Value || _role == null || !_role.IsClient)
            {
                return;
            }
            if (!_serverAcked || _localEntityId == 0 || entityId == 0 || entityId != _localEntityId)
            {
                return;
            }
            if (_circuit != null && _circuit.IsTripped)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (now < _forcedMoveSuppressUntil)
            {
                return;
            }

            if (_intervening)
            {
                if (_config.AlwaysOnMode.Value)
                {
                    return;
                }
                float handoverThreshold = Mathf.Max(0.01f, _config.HandoverMaxCorrectionMeters.Value);
                if (distance <= handoverThreshold)
                {
                    if (_handoverStableSince < 0f)
                    {
                        _handoverStableSince = now;
                    }
                    float stableNeed = Mathf.Max(0.2f, _config.HandoverStableSeconds.Value);
                    float minDuration = Mathf.Max(0f, _config.MinInterventionSeconds.Value);
                    if (now - _handoverStableSince >= stableNeed && now - _intervenedAt >= minDuration)
                    {
                        string detail = "reason=handover;stable_s=" +
                                        (now - _handoverStableSince).ToString("F1", CultureInfo.InvariantCulture) +
                                        ";dist=" + distance.ToString("F3", CultureInfo.InvariantCulture);
                        ExitClientIntervention("handover", detail);
                    }
                }
                else
                {
                    _handoverStableSince = -1f;
                }
                return;
            }

            if (_config.AlwaysOnMode.Value)
            {
                return;
            }
            if (now < _cooldownUntil)
            {
                return;
            }

            float window = Mathf.Max(0.2f, _config.TriggerWindowSeconds.Value);
            while (_triggerTimes.Count > 0 && now - _triggerTimes.Peek() > window)
            {
                _triggerTimes.Dequeue();
            }
            float minDistance = Mathf.Max(0.01f, _config.TriggerMinCorrectionMeters.Value);
            if (distance >= minDistance)
            {
                _triggerTimes.Enqueue(now);
                int needHits = Mathf.Max(1, _config.TriggerMinCorrections.Value);
                if (_triggerTimes.Count >= needHits)
                {
                    string detail = "reason=trigger;hits=" + _triggerTimes.Count +
                                    ";window_s=" + window.ToString("F1", CultureInfo.InvariantCulture) +
                                    ";dist=" + distance.ToString("F3", CultureInfo.InvariantCulture);
                    StartClientIntervention("trigger", detail);
                }
            }
        }

        private void StartClientIntervention(string reason, string detail)
        {
            if (_intervening || Time.unscaledTime < _forcedMoveSuppressUntil)
            {
                return;
            }
            float now = Time.unscaledTime;
            _intervening = true;
            _intervenedAt = now;
            _handoverStableSince = -1f;
            _lastCoordTime = -999f; // 下一帧立即上报首包
            _triggerTimes.Clear();
            _log.Info("[client] 干预开始 reason=" + reason);
            _csv.Append("client", _localEntityId, "intervene_start", 0f, _coordSeq, _lastRtt, detail);
        }

        private void ExitClientIntervention(string reason, string detail)
        {
            if (!_intervening)
            {
                return;
            }
            _intervening = false;
            _handoverStableSince = -1f;
            _triggerTimes.Clear();
            _cooldownUntil = Time.unscaledTime + Mathf.Max(0f, _config.InterventionCooldownSeconds.Value);
            _log.Info("[client] 干预结束 reason=" + reason);
            _csv.Append("client", _localEntityId, "intervene_end", 0f, _coordSeq, _lastRtt, detail);
        }

        /// <summary>换关/换房本地实体变化：只重置本机握手与干预状态。</summary>
        public void OnLocalEntityChanged(uint newId, uint oldId)
        {
            bool wasIntervening = _intervening;
            _localEntityId = newId;
            _serverAcked = false;
            _intervening = false;
            _handoverStableSince = -1f;
            _cooldownUntil = 0f;
            _lastAckTime = 0f;
            _lastHelloTime = 0f;
            _lastCoordTime = -999f;
            _lastEventCoordTime = 0f;
            _coordSeq = 0;
            _eventItemSeq = 0;
            _lastRtt = 0f;
            _triggerTimes.Clear();
            _lastLocalPosValid = false;
            _forcedMoveSuppressUntil = 0f;
            _walkSending = false;
            _walkHasTarget = false;
            _walkPathTime = 0f;
            _walkLastSentAt = 0f;
            _walkStopPending = 0;
            _walkNavMissingLogged = false;
            if (wasIntervening)
            {
                _csv.Append("client", newId, "intervene_end", 0f, 0, 0f, "reason=entity_changed");
            }
            _log.Info("[client] 本地实体变更 " + oldId + " -> " + newId + "，重置本机握手状态");
            _csv.Append("client", newId, "entity_changed", 0f, 0, 0f, "old=" + oldId);
        }

        public void SetLocalEntityId(uint entityId)
        {
            _localEntityId = entityId;
        }

        private void OnServerMessage(IOnlineMultiplayerSessionUserId fromUser, Serialisable message)
        {
            try
            {
                if (_config == null || !_config.PatchEnabled.Value)
                {
                    return;
                }
                SyncMessage msg = message as SyncMessage;
                if (msg == null)
                {
                    return;
                }
                if (msg.Version != SyncMessage.ProtocolVersion)
                {
                    WarnVersionDropped(msg.Version, "host");
                    return;
                }
                switch (msg.Opcode)
                {
                    case SyncMessage.OpcodeHello:
                        HandleServerHello(fromUser);
                        break;
                    case SyncMessage.OpcodeCoord:
                        HandleServerCoord(fromUser, msg);
                        break;
                    case SyncMessage.OpcodeHeartbeat:
                        HandleServerHeartbeat(fromUser, msg);
                        break;
                    case SyncMessage.OpcodeEventItem:
                        HandleServerEventItem(fromUser, msg);
                        break;
                    default:
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("[host] 消息处理异常：" + ex.GetType().Name + " " + ex.Message);
                _circuit.Record("host.message", ex);
            }
        }

        private void OnClientMessage(IOnlineMultiplayerSessionUserId fromUser, Serialisable message)
        {
            try
            {
                if (_config == null || !_config.PatchEnabled.Value)
                {
                    return;
                }
                SyncMessage msg = message as SyncMessage;
                if (msg == null)
                {
                    return;
                }
                if (msg.Version != SyncMessage.ProtocolVersion)
                {
                    WarnVersionDropped(msg.Version, "client");
                    return;
                }
                switch (msg.Opcode)
                {
                    case SyncMessage.OpcodeAck:
                        HandleClientAck(msg);
                        break;
                    case SyncMessage.OpcodeEcho:
                        HandleClientEcho(msg);
                        break;
                    default:
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("[client] 消息处理异常：" + ex.GetType().Name + " " + ex.Message);
                _circuit.Record("client.message", ex);
            }
        }

        /// <summary>异版本包：同一对端版本只记一次（限流），便于排查混装旧 DLL。</summary>
        private void WarnVersionDropped(ushort peerVersion, string role)
        {
            int v = (int)peerVersion;
            if (_lastDroppedVersion == v)
            {
                return;
            }
            _lastDroppedVersion = v;
            _log.Warn("丢弃异版本包 v" + v + "（当前协议 v" + SyncMessage.ProtocolVersion +
                      "）：请确保主机与所有已安装客机使用同一版本");
            _csv.Append(role, 0, "version_dropped", 0f, 0, 0f, "peer=v" + v);
        }

        private void HandleServerHello(IOnlineMultiplayerSessionUserId fromUser)
        {
            if (fromUser == null)
            {
                return;
            }
            _readyUsers[fromUser] = Time.unscaledTime;
            _log.Info("[host] 收到 hello from " + SafeName(fromUser) + "，就绪用户数=" + _readyUsers.Count);
            _csv.Append("host", 0, "hello", 0f, 0, 0f, SafeName(fromUser));

            // 客机重新握手（换关/换房/重连后本地实体变化都会重新发 hello）：
            // 清掉旧干预/撤销/看门狗状态，避免旧状态导致不接收后续 coord 或 HUD 假绿。
            bool hadActive = _interveningUsers.Contains(fromUser);
            bool hadRevoked = _revokedUntil.ContainsKey(fromUser);
            ClearHostUserState(fromUser, true);
            if (hadActive || hadRevoked)
            {
                _log.Info("[host] 客机重新握手，清除旧干预状态 " + SafeName(fromUser));
                _csv.Append("host", 0, "rehandshake", 0f, 0, 0f, SafeName(fromUser));
            }

            Server server = _bridge.GetServer();
            if (server == null)
            {
                return;
            }
            server.SendMessageToClient(fromUser, MessageType.Example, SyncMessage.Ack(0, 0, true), true);
            _log.Debug("[host] -> ack to " + SafeName(fromUser));
        }

        private void TouchReady(IOnlineMultiplayerSessionUserId fromUser)
        {
            if (fromUser != null && _readyUsers.ContainsKey(fromUser))
            {
                _readyUsers[fromUser] = Time.unscaledTime;
            }
        }

        private bool IsRevoked(IOnlineMultiplayerSessionUserId user, float now)
        {
            float until;
            return _revokedUntil.TryGetValue(user, out until) && now < until;
        }

        /// <summary>
        /// 主机收到客机心跳：刷新就绪时刻并回 ack；revoked 窗口内 Ready=false 通知客机恢复原版。
        /// 心跳 EchoTime 字段复用为客机上报的最近 RTT（秒），只用于看门狗诊断/静置判据。
        /// </summary>
        private void HandleServerHeartbeat(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            TouchReady(fromUser);
            if (fromUser == null)
            {
                return;
            }
            _reportedRttByUser[fromUser] = Mathf.Clamp(msg.EchoTime, 0f, 5f);
            Server server = _bridge.GetServer();
            if (server == null)
            {
                return;
            }
            float now = Time.unscaledTime;
            uint lastSeq;
            _lastSeqByUser.TryGetValue(fromUser, out lastSeq);
            bool ready = !IsRevoked(fromUser, now);
            server.SendMessageToClient(fromUser, MessageType.Example,
                SyncMessage.Ack(msg.EntityId, lastSeq, ready), true);
        }

        /// <summary>
        /// 主机收到客机上报坐标：归属校验、缓存并更新平滑跟随目标、残差诊断（跟随之后测量）、漂移看门狗。
        /// v0.1.5 干预期主机在物理帧后置有界平滑跟随客机上报位置/朝向，不改 velocity；目标过期即交还原版。
        /// </summary>
        private void HandleServerCoord(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            if (fromUser == null || !_readyUsers.ContainsKey(fromUser))
            {
                return;
            }
            float now = Time.unscaledTime;
            _readyUsers[fromUser] = now;
            if (IsRevoked(fromUser, now))
            {
                // 撤销窗口内忽略在途坐标，避免刚撤销又被旧包立即拉回干预期
                return;
            }

            // B2-1 丢包统计：seq 间隙
            uint lastSeq;
            if (_lastSeqByUser.TryGetValue(fromUser, out lastSeq) && msg.Seq > lastSeq + 1)
            {
                uint lost = msg.Seq - lastSeq - 1;
                _csv.Append("host", msg.EntityId, "packet_loss", 0f, msg.Seq, 0f, "lost=" + lost);
            }
            _lastSeqByUser[fromUser] = msg.Seq;

            // B2-1 回显：把客机发包时刻原样带回，供其算 RTT
            Server server = _bridge.GetServer();
            if (server != null && msg.EchoTime > 0f)
            {
                server.SendMessageToClient(fromUser, MessageType.Example,
                    SyncMessage.Echo(msg.Seq, msg.EchoTime), false);
            }

            if (!HostAuthority.IsOwner(msg.EntityId, fromUser))
            {
                _log.Debug("[host] 拒绝 coord：实体归属不匹配 entity=" + msg.EntityId + " from=" + SafeName(fromUser));
                _csv.Append("host", msg.EntityId, "coord_rejected", 0f, msg.Seq, 0f, SafeName(fromUser));
                return;
            }

            // v0.1.6：干预期检测强制位移（重生/失活/瞬移），命中则立即撤销并交还原版
            if (_interveningUsers.Contains(fromUser))
            {
                string forcedTrigger;
                if (TryDetectHostForcedMove(msg, now, out forcedTrigger))
                {
                    float forcedResidual = HostAuthority.GetResidualDistance(msg.EntityId, msg.Position);
                    if (forcedResidual < 0f)
                    {
                        forcedResidual = 0f;
                    }
                    float hold = Mathf.Clamp(_config.ForcedMoveHoldSeconds.Value, 0.5f, 10f);
                    string detail = "reason=forced_move;trigger=" + forcedTrigger +
                                    ";hold_s=" + hold.ToString("F1", CultureInfo.InvariantCulture) +
                                    ";user=" + SafeName(fromUser);
                    RevokeHostIntervention(fromUser, msg.EntityId, server, now, "forced_move", detail,
                        hold, forcedResidual, msg.Seq, ReportedRttOfUser(fromUser));
                    return;
                }
            }

            float residual = HostAuthority.GetResidualDistance(msg.EntityId, msg.Position);
            if (residual < 0f)
            {
                _csv.Append("host", msg.EntityId, "align_failed", 0f, msg.Seq, 0f, "entity missing");
                return;
            }

            if (!_interveningUsers.Contains(fromUser))
            {
                _interveningUsers.Add(fromUser);
                _hardResidualSince.Remove(fromUser);
                _log.Info("[host] 开始干预（收到客机上报表态） user=" + SafeName(fromUser) +
                          " entity=" + msg.EntityId);
                _csv.Append("host", msg.EntityId, "intervene_start", residual, msg.Seq,
                    ReportedRttOfUser(fromUser), "user=" + SafeName(fromUser));
            }
            _lastInterveneCoord[fromUser] = now;
            _entityByUser[fromUser] = msg.EntityId;

            // v0.1.5：干预期主机按有界平滑跟随客机上报位置/朝向（物理帧由 PlayerControls.FixedUpdate 后置执行）
            UpdateHostFollow(msg, now);

            // 缓存最近姿态，仅用于事件瞬间临时借用（含携带物品与容器）
            RemotePose pose = new RemotePose();
            pose.Position = msg.Position;
            pose.Velocity = msg.Velocity;
            pose.Forward = msg.Forward;
            pose.Seq = msg.Seq;
            pose.ReceivedAt = now;
            pose.IsEvent = msg.IsEvent;
            _remotePoses[msg.EntityId] = pose;
            if (msg.IsEvent)
            {
                // 事件快照独立保存：即使下一包普通 coord 先到，也不会冲掉事件瞬间姿态
                _eventPoses[msg.EntityId] = pose;
            }

            // residual 采样：coord 10Hz 上报，CSV 独立节流到 2Hz，避免刷满截断
            if (now - _lastResidualCsvTime >= ResidualCsvIntervalSeconds)
            {
                _lastResidualCsvTime = now;
                _csv.Append("host", msg.EntityId, "residual", residual, msg.Seq,
                    ReportedRttOfUser(fromUser), msg.IsEvent ? "event=1" : "");
            }

            EvaluateHostWatchdog(fromUser, server, msg, residual, now);
        }

        /// <summary>
        /// v0.1.6 主机侧干预期强制位移判定：重生标志、刚体 kinematic、控件失活（controls.enabled=false），
        /// 或相邻 coord 位置跳变超过阈值且速率异常（大炮/传送门等瞬移）→ 返回 true。
        /// </summary>
        private bool TryDetectHostForcedMove(SyncMessage msg, float now, out string trigger)
        {
            trigger = null;
            EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(msg.EntityId);
            if (entry == null || entry.m_GameObject == null)
            {
                return false;
            }
            PlayerControls controls = entry.m_GameObject.GetComponent<PlayerControls>();
            Rigidbody body = entry.m_GameObject.GetComponent<Rigidbody>();
            if (controls != null && controls.m_bRespawning)
            {
                trigger = "respawn";
                return true;
            }
            if (body != null && body.isKinematic)
            {
                trigger = "kinematic";
                return true;
            }
            if (controls != null && !controls.enabled)
            {
                trigger = "control_disabled";
                return true;
            }
            RemotePose prev;
            if (_remotePoses.TryGetValue(msg.EntityId, out prev))
            {
                float age = now - prev.ReceivedAt;
                if (age > 0f && age <= 1f)
                {
                    float delta = (msg.Position - prev.Position).magnitude;
                    float jump = Mathf.Clamp(_config.ForcedMoveJumpMeters.Value, 1f, 10f);
                    if (delta > jump && delta > ForcedJumpSpeedFloor * age)
                    {
                        trigger = "jump;delta=" + delta.ToString("F2", CultureInfo.InvariantCulture) +
                                  ";age_ms=" + (age * 1000f).ToString("F0", CultureInfo.InvariantCulture);
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>主机：记录/更新某客机实体的平滑跟随目标（不直接写刚体）；进入跟随时临时开启刚体插值。</summary>
        private void UpdateHostFollow(SyncMessage msg, float now)
        {
            EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(msg.EntityId);
            if (entry == null || entry.m_GameObject == null)
            {
                ClearHostFollow(msg.EntityId);
                return;
            }
            PlayerControls controls = entry.m_GameObject.GetComponent<PlayerControls>();
            Rigidbody body = entry.m_GameObject.GetComponent<Rigidbody>();
            if (controls == null || body == null || body.isKinematic || controls.m_bRespawning || !controls.enabled)
            {
                ClearHostFollow(msg.EntityId);
                return;
            }

            HostFollowState prev;
            bool hadPrev = _hostFollows.TryGetValue(msg.EntityId, out prev);
            HostFollowState state = new HostFollowState();
            state.Controls = controls;
            state.Body = body;
            state.Position = msg.Position;
            state.UpdatedAt = now;
            Vector3 forward = msg.Forward;
            forward.y = 0f;
            if (forward.sqrMagnitude > 1e-6f)
            {
                state.Rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
                state.HasRotation = true;
            }
            if (hadPrev && prev.HasSavedInterpolation)
            {
                state.HasSavedInterpolation = true;
                state.SavedInterpolation = prev.SavedInterpolation;
                state.InterpolationApplied = prev.InterpolationApplied;
            }
            else
            {
                state.HasSavedInterpolation = true;
                state.SavedInterpolation = body.interpolation;
                if (body.interpolation != RigidbodyInterpolation.Interpolate)
                {
                    body.interpolation = RigidbodyInterpolation.Interpolate;
                    state.InterpolationApplied = true;
                }
            }
            _hostFollows[msg.EntityId] = state;
        }

        private void ClearHostFollow(uint entityId)
        {
            HostFollowState state;
            if (!_hostFollows.TryGetValue(entityId, out state))
            {
                return;
            }
            _hostFollows.Remove(entityId);
            RestoreFollowInterpolation(state);
        }

        private static void RestoreFollowInterpolation(HostFollowState state)
        {
            if (state.InterpolationApplied && state.HasSavedInterpolation && state.Body != null)
            {
                try
                {
                    state.Body.interpolation = state.SavedInterpolation;
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// v0.1.5 主机物理帧后置平滑跟随：仅干预期且目标未过期（≤0.5s）时生效。
        /// 以指数趋近（半衰期可配）朝最近上报坐标移动，并限制最大速度，用 MovePosition/MoveRotation
        /// 写入刚体，不直接改 velocity；残差在跟随后测量，交还/看门狗阈值沿用 v0.1.4。
        /// </summary>
        public void StepHostFollow(PlayerControls controls, float now)
        {
            if (_config == null || _role == null || !_role.IsServer || controls == null)
            {
                return;
            }
            if (!_config.PatchEnabled.Value || (_circuit != null && _circuit.IsTripped))
            {
                return;
            }
            if (_hostFollows.Count == 0 || Time.timeScale <= 0f)
            {
                return;
            }

            bool found = false;
            HostFollowState state = default(HostFollowState);
            foreach (KeyValuePair<uint, HostFollowState> kv in _hostFollows)
            {
                if (ReferenceEquals(kv.Value.Controls, controls))
                {
                    state = kv.Value;
                    found = true;
                    break;
                }
            }
            if (!found || state.Body == null || state.Body.isKinematic)
            {
                return;
            }
            if (state.Controls != null && (state.Controls.m_bRespawning || !state.Controls.enabled))
            {
                return;
            }
            if (now - state.UpdatedAt > HostFollowStaleSeconds)
            {
                return;
            }

            float dt = Time.fixedDeltaTime;
            if (dt <= 0f)
            {
                return;
            }
            float halfLife = Mathf.Clamp(_config.HostFollowHalfLifeMs.Value, 10f, 500f) * 0.001f;
            float maxSpeed = Mathf.Clamp(_config.HostFollowMaxSpeedMps.Value, 0.5f, 20f);
            float alpha = 1f - Mathf.Pow(0.5f, dt / halfLife);
            Rigidbody body = state.Body;

            Vector3 current = body.position;
            Vector3 step = (state.Position - current) * alpha;
            float maxStep = maxSpeed * dt;
            float stepSq = step.sqrMagnitude;
            if (stepSq > maxStep * maxStep && stepSq > 1e-12f)
            {
                step *= maxStep / Mathf.Sqrt(stepSq);
            }
            if (step.sqrMagnitude > 1e-10f)
            {
                body.MovePosition(current + step);
            }
            if (state.HasRotation)
            {
                float maxTurn = Mathf.Clamp(_config.HostFollowMaxTurnDegPerSec.Value, 90f, 1440f);
                Quaternion next = Quaternion.Slerp(body.rotation, state.Rotation, Mathf.Clamp01(alpha));
                body.MoveRotation(Quaternion.RotateTowards(body.rotation, next, maxTurn * dt));
            }
        }

        /// <summary>
        /// 主机漂移看门狗（v0.1.4，方案 C 极宽兜底）：
        /// 仅当残差 > 漂移硬上限 持续 ≥ 超限时长（默认 1.5m / 3s）才判定为无法自行收敛的漂移；
        /// 正常停步滞后（0.3–1.1m）不再误触发，取消原“静止 + 0.35m”判据。
        /// 触发后撤销干预：清状态、忽略在途 coord 2s、立即下发 Ack(Ready=false) 让客机恢复原版纠正。
        /// </summary>
        private void EvaluateHostWatchdog(IOnlineMultiplayerSessionUserId user, Server server,
                                          SyncMessage msg, float residual, float now)
        {
            float hardLimit = Mathf.Max(0.1f, _config.DriftHardMeters.Value);
            float hardSeconds = Mathf.Max(0.1f, _config.DriftHardSeconds.Value);

            if (residual > hardLimit)
            {
                float since;
                if (!_hardResidualSince.TryGetValue(user, out since))
                {
                    since = now;
                    _hardResidualSince[user] = since;
                }
                if (now - since < hardSeconds)
                {
                    return;
                }
            }
            else
            {
                _hardResidualSince.Remove(user);
                return;
            }

            float rttValue = ReportedRttOfUser(user);
            float hardDuration = 0f;
            float t;
            if (_hardResidualSince.TryGetValue(user, out t))
            {
                hardDuration = Mathf.Max(0f, now - t);
            }

            uint entity = EntityOfUser(user);
            string detail = "reason=hard;residual=" + residual.ToString("F3", CultureInfo.InvariantCulture) +
                            ";rtt_ms=" + (rttValue * 1000f).ToString("F0", CultureInfo.InvariantCulture) +
                            ";hard_s=" + hardDuration.ToString("F2", CultureInfo.InvariantCulture) +
                            ";user=" + SafeName(user);
            RevokeHostIntervention(user, entity, server, now, "hard", detail,
                HostRevokeBlockSeconds, residual, msg.Seq, rttValue);
        }

        /// <summary>
        /// 统一撤销主机对某客机的干预：清状态（含事件姿态缓存、平滑跟随并还原刚体插值），
        /// 进入撤销窗口（期间忽略在途 coord 且心跳回 Ready=false），记 drift_revoke，立刻 Ack(Ready=false)。
        /// 供 v0.1.4 漂移看门狗与 v0.1.6 强制位移回退共用。
        /// </summary>
        private void RevokeHostIntervention(IOnlineMultiplayerSessionUserId user, uint entity, Server server,
                                            float now, string reason, string detail, float blockSeconds,
                                            float residual, uint seq, float rttValue)
        {
            _revokedUntil[user] = now + blockSeconds;
            _interveningUsers.Remove(user);
            _lastInterveneCoord.Remove(user);
            _hardResidualSince.Remove(user);
            _entityByUser.Remove(user);
            _lastSeqByUser.Remove(user);
            if (entity != 0)
            {
                _remotePoses.Remove(entity);
                _eventPoses.Remove(entity);
                _eventItems.Remove(entity);
                ClearHostFollow(entity);
            }

            if (reason == "hard")
            {
                _log.Warn("[host] 漂移看门狗触发（hard），撤销干预 entity=" + entity +
                          " residual=" + residual.ToString("F3", CultureInfo.InvariantCulture) +
                          " rtt_ms=" + (rttValue * 1000f).ToString("F0", CultureInfo.InvariantCulture) +
                          " user=" + SafeName(user));
            }
            else
            {
                _log.Warn("[host] 强制位移回退（" + reason + "），撤销干预 entity=" + entity +
                          " residual=" + residual.ToString("F3", CultureInfo.InvariantCulture) +
                          " user=" + SafeName(user));
            }
            _csv.Append("host", entity, "drift_revoke", residual, seq, rttValue, detail);

            Server target = server ?? _bridge.GetServer();
            if (target != null)
            {
                target.SendMessageToClient(user, MessageType.Example,
                    SyncMessage.Ack(entity, seq, false), true);
            }
        }

        private void HandleClientAck(SyncMessage msg)
        {
            bool was = _serverAcked;
            _serverAcked = true;
            _lastAckTime = Time.unscaledTime;
            ApplyEcho(msg);
            if (!msg.Ready)
            {
                if (_intervening)
                {
                    ExitClientIntervention("revoked", "reason=revoked");
                }
                return;
            }
            if (!was)
            {
                _log.Info("[client] 收到主机 ack，握手完成");
                _csv.Append("client", _localEntityId, "ack", 0f, msg.LastSeq, _lastRtt, "handshake ok");
            }
        }

        /// <summary>B2-1：用主机回显的发包时刻算 RTT。</summary>
        private void HandleClientEcho(SyncMessage msg)
        {
            ApplyEcho(msg);
            _log.Debug("[client] echo rtt=" + _lastRtt.ToString("F3") + "s lastSeq=" + msg.LastSeq);
        }

        private void ApplyEcho(SyncMessage msg)
        {
            if (msg.EchoTime > 0f)
            {
                _lastRtt = Mathf.Max(0f, Time.unscaledTime - msg.EchoTime);
            }
        }

        public void ResetHandshake()
        {
            ResetAll();
        }

        private void ResetAll()
        {
            if (_walkSending)
            {
                try
                {
                    SendZeroAxisPacket(_bridge.GetClient());
                }
                catch
                {
                }
            }
            _readyUsers.Clear();
            _lastSeqByUser.Clear();
            _entityByUser.Clear();
            _reportedRttByUser.Clear();
            _interveningUsers.Clear();
            _lastInterveneCoord.Clear();
            _revokedUntil.Clear();
            _hardResidualSince.Clear();
            _remotePoses.Clear();
            _eventPoses.Clear();
            _eventItems.Clear();
            foreach (KeyValuePair<uint, HostFollowState> kv in _hostFollows)
            {
                RestoreFollowInterpolation(kv.Value);
            }
            _hostFollows.Clear();
            _serverAcked = false;
            _intervening = false;
            _lastAckTime = 0f;
            _lastHelloTime = 0f;
            _lastCoordTime = -999f;
            _lastEventCoordTime = 0f;
            _lastResidualCsvTime = 0f;
            _intervenedAt = 0f;
            _cooldownUntil = 0f;
            _handoverStableSince = -1f;
            _coordSeq = 0;
            _eventItemSeq = 0;
            _lastRtt = 0f;
            _triggerTimes.Clear();
            _lastDroppedVersion = int.MinValue;
            _lastLocalPosValid = false;
            _lastLocalPos = Vector3.zero;
            _lastLocalPosTime = 0f;
            _forcedMoveSuppressUntil = 0f;
            _walkSending = false;
            _walkHasTarget = false;
            _walkTarget = Vector3.zero;
            _walkPathTime = 0f;
            _walkLastSentAt = 0f;
            _walkLastRotation = Quaternion.identity;
            _walkLastUnderControl = true;
            _walkStopPending = 0;
            _walkStopNextAt = 0f;
            _walkNavMissingLogged = false;
        }

        private static string SafeName(IOnlineMultiplayerSessionUserId user)
        {
            if (user == null)
            {
                return "<null>";
            }
            string name = user.DisplayName;
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }
            try
            {
                return user.UniqueId.ToString();
            }
            catch
            {
                return "<user>";
            }
        }
    }
}
