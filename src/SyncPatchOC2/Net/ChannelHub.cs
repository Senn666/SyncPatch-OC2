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
    /// Example 通道收发中枢（v0.2.0 默认常驻客机权威，协议 v5；按需/常开双模仍可配）：
    /// - payload 注册（Example 未被本体占用）、双向 hello/ack 握手与心跳保活
    /// - 静默监测（按需档）：客机只读钩子观察原版 RunCorrection 实际纠正量，平时不发 coord、主机不硬对齐
    /// - 默认常驻（v0.2.0）：握手后客机即进入干预期并 30Hz 持续上报姿态；取消“稳定交还—冷却”循环，
    ///   仅在强制位移/熔断/关开关/断连时退出，强制位移抑制窗口（默认 2s）结束后自动重新介入
    /// - 实际效果：干预期用 GetServerGap×num6 估算原版本帧会施加的纠正量，≥阈值（默认 0.05m）算一次效果，
    ///   即时生效并保持默认 2s；状态随 coord 末尾 1 bit（协议 v5）上报，主机镜像并自行保持，驱动 HUD/CSV
    /// - 主机跟随：按物理帧指数趋近（默认 40ms 半衰期、15m/s、1440°/s 上限）用 MovePosition/MoveRotation，
    ///   并把 rigidbody.velocity/angularVelocity 同步为实际推进速度，保持主机副本速度连续（v0.2.1 起不再用于物品松手速度继承）
    /// - 事件姿态借用：Place/Throw/Take 瞬间补发事件 coord；Throw/Take 另补发 OpcodeEventItem 物品位姿
    ///   （v0.2.1：绑定同一次事件 coord 的 Seq、仅当客户端物品确实是厨师子节点才附带、不再上报速度；
    ///   主机只对 Throw/Take 应用且要求主机侧物品仍挂在手上并实体匹配，Place 只借角色姿态；
    ///   返回后仅还原父节点未变的携带物品，已投出/放下的留在事件位姿，不碰任何速度）
    /// - 强制位移回退（v0.1.6）：重生/kinematic/控件失活/异常跳变 → 主机撤销并 Ack(Ready=false)，客机抑制
    /// - 主机看门狗（v0.1.4）：跟随残差持续超硬上限（默认 1.5m/3s）撤销干预兜底
    /// - 心跳超时、换关实体变化、异常熔断、异版本包限流记录、CSV 诊断（v0.2.0 新表结构）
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
        // v0.2.0 主机侧效果镜像：客机上报 EffectActive=1 的时刻 / 最近收到 coord 的时刻
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _clientEffectAt =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _clientCoordAt =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private bool _hostEffectActive;
        private float _hostEffectStartAt;
        private IOnlineMultiplayerSessionUserId _hostEffectUser;

        // 主机侧：实体 -> 最近一次上报姿态（仅在干预期收到 coord 时缓存）
        private readonly Dictionary<uint, RemotePose> _remotePoses = new Dictionary<uint, RemotePose>();

        // 主机侧：实体 -> 最近一次 IsEvent 上报姿态（独立缓存，避免被随后的普通 coord 覆盖）
        private readonly Dictionary<uint, RemotePose> _eventPoses = new Dictionary<uint, RemotePose>();

        // 主机侧：厨师实体 -> 最近一次事件物品快照（OpcodeEventItem，仅 Throw/Take 发送）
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
            /// <summary>配对的同一次事件 coord 的 Seq（主机按此 1:1 绑定，防跨事件串包）。</summary>
            public uint BoundSeq;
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
        private float _lastAckTime;
        private float _intervenedAt;
        private float _cooldownUntil;
        private float _handoverStableSince = -1f;
        private uint _coordSeq;
        private float _lastRtt;
        private readonly Queue<float> _triggerTimes = new Queue<float>();
        private int _lastDroppedVersion = int.MinValue;
        // v0.2.1 客机：TakeItem 前缀同帧抓取（服务器确认收起携带物、物品将脱离厨师子节点前）
        private bool _takeItemCaptureValid;
        private uint _takeItemCaptureChef;
        private uint _takeItemCaptureItem;
        private Vector3 _takeItemCapturePosition;
        private Vector3 _takeItemCaptureForward;
        private int _takeItemCaptureFrame = -1;
        // v0.1.8：原版实际纠正量诊断窗口（供 vanilla_corr 采样）
        private float _vanillaCorrMax;
        private float _vanillaCorrMaxJump;
        private float _vanillaCorrMaxDv;
        private float _lastVanillaCorrCsvTime;

        // 客机侧：强制位移抑制（P0）
        private bool _lastLocalPosValid;
        private Vector3 _lastLocalPos;
        private float _lastLocalPosTime;
        private float _forcedMoveSuppressUntil;

        // v0.2.0 客机侧实际效果状态：估计原版会施加的纠正量 ≥ 阈值即达标，并保持 EffectHoldSeconds
        private bool _effectActive;
        private float _lastEffectAt = -999f;
        private float _effectEpisodeStart;
        private float _effectPeakMeters;

        private readonly OrderedMessageReceivedCallback _serverCallback;
        private readonly OrderedMessageReceivedCallback _clientCallback;

        private bool _payloadRegistered;
        private bool _callbacksHooked;

        private const float ResidualCsvIntervalSeconds = 0.5f;   // residual CSV 独立节流到 2Hz
        private const float RemotePoseMaxAgeSeconds = 2f;        // 超过该时长视为姿态失效
        private const float HostInterveneIdleExitSeconds = 1f;   // 主机 1s 收不到 coord 自动退出干预期
        private const float HostRevokeBlockSeconds = 2f;         // 撤销后忽略在途 coord / 下发 Ready=false 的时长
        private const float HostFollowStaleSeconds = 0.5f;       // 超过该时长未更新则停止跟随，交还原版模拟
        private const float EventPoseFreshSeconds = 0.45f;       // 事件姿态有效期（超时视为未收到，事件按原版处理）
        private const float EventItemMaxAgeSeconds = 1f;         // 事件物品快照有效期（秒）
        private const float ForcedJumpSpeedFloor = 15f;          // 位置跳变判定附加速率下限（米/秒），防丢包后误判
        private const float VanillaCorrCsvIntervalSeconds = 1f;  // vanilla_corr 采样窗口（≤1Hz 写一行）
        private const float HostEffectPacketFreshSeconds = 0.5f; // 主机镜像效果位：超过该时长无 coord 视为该客机状态作废

        public bool ServerAcked { get { return _serverAcked; } }
        public bool IsClientIntervening { get { return _intervening; } }
        public bool IsClientEffectActive { get { return _effectActive; } }
        public bool HasInterveningClient { get { return _interveningUsers.Count > 0; } }
        public bool IsServerEffectActive { get { return _hostEffectActive; } }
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
                UpdateHostEffectState(now, null, null);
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
                    _csv.Append("host", entity == 0 ? -1 : (long)entity, "intervene_end", -1f, -1, -1f,
                        "reason=timeout;user=" + SafeName(user));
                }
                _readyUsers.Remove(user);
                ClearHostUserState(user, true);
                _log.Info("[host] 心跳超时，移除就绪用户 " + SafeName(user));
                _csv.Append("host", -1, "heartbeat_timeout", -1f, -1, -1f, SafeName(user));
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
            _clientEffectAt.Remove(user);
            _clientCoordAt.Remove(user);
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
                _clientEffectAt.Remove(user);
                _clientCoordAt.Remove(user);
                if (entity != 0)
                {
                    _remotePoses.Remove(entity);
                    _eventPoses.Remove(entity);
                    _eventItems.Remove(entity);
                    ClearHostFollow(entity);
                }
                _entityByUser.Remove(user);
                _log.Info("[host] 客机停止上报，退出干预状态 " + SafeName(user));
                _csv.Append("host", entity == 0 ? -1 : (long)entity, "intervene_end", -1f, -1, -1f,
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
                _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "ack_timeout", -1f,
                    _coordSeq, _lastRtt, "reason=heartbeat_timeout");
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
            UpdateClientEffectState(now);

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
            }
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
                _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "forced_move", -1f,
                    _coordSeq, _lastRtt, detail);
                ExitClientIntervention("forced_move", detail);
            }
            else
            {
                _log.Debug("[client] 强制位移，抑制按需触发 trigger=" + trigger);
            }
        }

        private void SendCoord(Client client, float now)
        {
            float hz = Mathf.Clamp(_config.CoordSendHz.Value, 2f, 60f);
            float interval = 1f / hz;
            if (now - _lastCoordTime < interval)
            {
                return;
            }
            _lastCoordTime = now;
            SendCoordNow(client, now, false);
        }

        private uint SendCoordNow(Client client, float now, bool isEvent)
        {
            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                return 0;
            }
            Rigidbody rb = chef.GetComponent<Rigidbody>();
            Vector3 pos = chef.transform.position;
            Vector3 vel = rb == null ? Vector3.zero : rb.velocity;
            Vector3 forward = chef.transform.forward;

            _coordSeq++;
            float sentAt = now;
            client.SendMessageToServer(
                MessageType.Example,
                SyncMessage.Coord(_localEntityId, pos, vel, forward, sentAt, sentAt, _coordSeq, isEvent, _effectActive), true);
            _log.Debug("-> coord entity=" + _localEntityId + " seq=" + _coordSeq +
                       " event=" + isEvent + " effect=" + _effectActive + " pos=" + pos);
            return _coordSeq;
        }

        /// <summary>
        /// 客机：投掷/放置/松手按键瞬间强制补发一条带姿态与 IsEvent 的 coord。
        /// 仅干预期发送（静默监测期保持完全原版，不向主机上报）；v0.1.7 起不再节流，
        /// 每次事件独立发送（避免连续操作的第二件物品拿到上一件物品的陈旧姿态）。
        /// v0.2.1：返回本次 coord 的 Seq（0=未发送），供同一次事件的物品包绑定。
        /// </summary>
        public uint SendEventPose()
        {
            if (_role == null || !_role.IsClient)
            {
                return 0;
            }
            if (_config == null || !_config.PatchEnabled.Value || (_circuit != null && _circuit.IsTripped))
            {
                return 0;
            }
            if (!_intervening || !_callbacksHooked || !_payloadRegistered || !_serverAcked || _localEntityId == 0)
            {
                return 0;
            }
            Client client = _bridge.GetClient();
            if (client == null)
            {
                return 0;
            }
            float now = Time.unscaledTime;
            return SendCoordNow(client, now, true);
        }

        /// <summary>
        /// 客机：Throw/Take 事件瞬间补发物品实体世界位姿（v0.2.1 语义对齐参照路线）：
        /// - 只在物品确实挂在厨师手下（item.transform.IsChildOf(chef.transform)）时附带当前位姿；
        ///   否则回退到同一帧 TakeItem 前缀抓到的“脱离前”位姿；都没有则不发（主机不借用，事件按原版处理）。
        /// - 不采集/不上报任何速度（Velocity 恒 zero），投掷初速与松手物理全交回原版。
        /// - seq 传入同一次事件 coord 的 Seq，主机据此 1:1 绑定，防跨事件串包。
        /// </summary>
        public void SendEventItemPose(uint boundSeq)
        {
            if (boundSeq == 0)
            {
                return;
            }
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
                uint itemEntityId = 0;
                Vector3 pos = Vector3.zero;
                Vector3 forward = Vector3.zero;
                bool captured = false;

                ClientPlayerAttachmentCarrier carrier = chef.GetComponent<ClientPlayerAttachmentCarrier>();
                if (carrier == null)
                {
                    carrier = chef.GetComponentInChildren<ClientPlayerAttachmentCarrier>(true);
                }
                if (carrier != null)
                {
                    GameObject itemGo = carrier.InspectCarriedItem(PlayerAttachTarget.Default);
                    if (itemGo != null && itemGo.transform.IsChildOf(chef.transform))
                    {
                        uint id = EntitySerialisationRegistry.GetId(itemGo);
                        if (id != 0)
                        {
                            itemEntityId = id;
                            pos = itemGo.transform.position;
                            forward = itemGo.transform.forward;
                            captured = true;
                        }
                    }
                }
                if (!captured && _takeItemCaptureValid
                    && _takeItemCaptureChef == _localEntityId
                    && _takeItemCaptureFrame == Time.frameCount
                    && _takeItemCaptureItem != 0)
                {
                    // 同帧兜底：服务器确认收起携带物瞬间（物品可能刚脱离厨师子节点）
                    itemEntityId = _takeItemCaptureItem;
                    pos = _takeItemCapturePosition;
                    forward = _takeItemCaptureForward;
                    captured = true;
                }
                if (!captured)
                {
                    _log.Debug("-> event_item skipped（物品未挂在厨师手下） bound_seq=" + boundSeq);
                    return;
                }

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
                float now = Time.unscaledTime;
                client.SendMessageToServer(MessageType.Example,
                    SyncMessage.EventItem(_localEntityId, itemEntityId, pos, Vector3.zero, forward, now, boundSeq), true);
                _log.Debug("-> event_item item=" + itemEntityId + " bound_seq=" + boundSeq);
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

        /// <summary>
        /// v0.2.1 客机：ClientPlayerAttachmentCarrier.TakeItem 前缀调用——服务器确认收起携带物、
        /// 客户端即将把物品从手下移除前，若物品仍挂在厨师子节点下则记下其位姿（同帧兜底用）。
        /// </summary>
        public void RememberClientTakeItem(uint itemEntityId, Vector3 position, Vector3 forward)
        {
            if (itemEntityId == 0 || _localEntityId == 0 || _role == null || !_role.IsClient)
            {
                return;
            }
            _takeItemCaptureValid = true;
            _takeItemCaptureChef = _localEntityId;
            _takeItemCaptureItem = itemEntityId;
            _takeItemCapturePosition = position;
            _takeItemCaptureForward = forward;
            _takeItemCaptureFrame = Time.frameCount;
        }

        private void ClearClientTakeItemCapture()
        {
            _takeItemCaptureValid = false;
            _takeItemCaptureChef = 0;
            _takeItemCaptureItem = 0;
            _takeItemCaptureFrame = -1;
        }

        /// <summary>
        /// 主机：一次性消费该实体新鲜（EventPoseFreshSeconds 内）的 IsEvent 上报姿态。
        /// v0.1.7：不再回退普通 _remotePoses（陈旧姿态会让事件在滞后位置生效）；
        /// 且要求该实体确实处于主机干预集（否则返回 false，事件按原版处理）。
        /// </summary>
        public bool TryConsumeEventPose(uint entityId, out RemotePose pose)
        {
            pose = default(RemotePose);
            RemotePose p;
            if (!_eventPoses.TryGetValue(entityId, out p))
            {
                return false;
            }
            float now = Time.unscaledTime;
            if (now - p.ReceivedAt > EventPoseFreshSeconds || !IsEntityIntervening(entityId))
            {
                return false;
            }
            _eventPoses.Remove(entityId);
            pose = p;
            return true;
        }

        private bool IsEntityIntervening(uint entityId)
        {
            foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, uint> kv in _entityByUser)
            {
                if (kv.Value == entityId && _interveningUsers.Contains(kv.Key))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 主机：取并消费与本次事件 coord（boundSeq = pose.Seq）绑定的物品快照。
        /// v0.2.1：必须 Seq 完全一致才采用（防上一件的快照被下一次事件消费）；不再返回速度。
        /// </summary>
        public bool TryTakeEventItem(uint chefEntityId, uint boundSeq,
                                     out uint snapshotItemId, out Vector3 position, out Vector3 forward)
        {
            snapshotItemId = 0;
            position = Vector3.zero;
            forward = Vector3.forward;
            if (boundSeq == 0)
            {
                return false;
            }
            EventItemSnapshot snap;
            if (!_eventItems.TryGetValue(chefEntityId, out snap))
            {
                return false;
            }
            float now = Time.unscaledTime;
            if (now - snap.ReceivedAt > EventItemMaxAgeSeconds)
            {
                _eventItems.Remove(chefEntityId);
                return false;
            }
            if (snap.BoundSeq != boundSeq)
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
            if (msg.LastSeq == 0 || msg.Seq == 0)
            {
                return;
            }
            EventItemSnapshot snap = new EventItemSnapshot();
            snap.ItemEntityId = msg.LastSeq;
            snap.BoundSeq = msg.Seq;
            snap.Position = msg.Position;
            snap.Forward = msg.Forward;
            snap.ReceivedAt = now;
            _eventItems[msg.EntityId] = snap;
        }

        /// <summary>
        /// 客机：RunCorrection prefix 的干预期入口（跳过原版前的观察）。
        /// rawDistance = 主机最近下发位置与本机当前位置之差（GetServerGap）。
        /// v0.2.0：
        /// - 实际效果估算：rawDistance × num6（num6 = Lerp(1,2,(gap-1.25)/1.25)，对应原版弹簧增量
        ///   CorrectionForce×num6×delta 的每帧等效纠正量）≥ 效果阈值 → 记一次达标并保持 EffectHoldSeconds；
        /// - 常驻档不做交还（直接返回）；仅按需档（常开模式=false）继续沿用交还判定。
        /// </summary>
        public void ObserveClientIntervention(uint entityId, float rawDistance)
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
            if (!_intervening)
            {
                return;
            }
            float now = Time.unscaledTime;
            UpdateClientEffectState(now);
            if (now < _forcedMoveSuppressUntil)
            {
                return;
            }

            // v0.2.0 实际效果：用当前主机下发差估算“原版这一帧本会施加的纠正量”
            float gap = Mathf.Max(0f, rawDistance);
            float num6 = Mathf.Lerp(1f, 2f, (gap - 1.25f) / 1.25f);
            float estimate = gap * num6;

            if (_config.AlwaysOnMode.Value)
            {
                // 常驻档本帧必定跳过原版纠正 → 直接按估算记效果
                MarkClientEffect(estimate, now);
                return;
            }
            float handoverThreshold = Mathf.Max(0.01f, _config.HandoverMaxCorrectionMeters.Value);
            if (rawDistance <= handoverThreshold)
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
                                    ";dist=" + rawDistance.ToString("F3", CultureInfo.InvariantCulture);
                    ExitClientIntervention("handover", detail);
                }
            }
            else
            {
                _handoverStableSince = -1f;
            }
            if (_intervening)
            {
                // 按需档：本帧未交还才会真正跳过原版纠正，此时才算一次效果
                MarkClientEffect(estimate, now);
            }
        }

        /// <summary>
        /// 客机：RunCorrection postfix 的原版实际纠正量观察（非干预期，用于按需触发）。
        /// v0.1.8：correctionMeters = 原版本次调用实际施加的纠正量（瞬移位移 或 弹簧速度增量/CorrectionForce）。
        /// v0.2.0：写入门槛改用 `效果阈值（米）`（与 HUD effect 同配置）；另以 ≤1Hz 写 `vanilla_corr`。
        /// </summary>
        public void ObserveClientVanillaCorrection(uint entityId, float correctionMeters, float posJumpMeters, float velocityDelta)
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

            // 诊断采样：窗口内最大值（窗口结束且有显著纠正时写一行，≤1Hz）
            if (correctionMeters > _vanillaCorrMax)
            {
                _vanillaCorrMax = correctionMeters;
                _vanillaCorrMaxJump = posJumpMeters;
                _vanillaCorrMaxDv = velocityDelta;
            }
            if (now - _lastVanillaCorrCsvTime >= VanillaCorrCsvIntervalSeconds)
            {
                if (_vanillaCorrMax >= EffectThresholdMeters())
                {
                    _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "vanilla_corr",
                        _vanillaCorrMax, _coordSeq, _lastRtt,
                        "jump=" + _vanillaCorrMaxJump.ToString("F3", CultureInfo.InvariantCulture) +
                        ";dv=" + _vanillaCorrMaxDv.ToString("F2", CultureInfo.InvariantCulture) +
                        ";window_s=" + (now - _lastVanillaCorrCsvTime).ToString("F1", CultureInfo.InvariantCulture));
                }
                _lastVanillaCorrCsvTime = now;
                _vanillaCorrMax = 0f;
                _vanillaCorrMaxJump = 0f;
                _vanillaCorrMaxDv = 0f;
            }

            if (_intervening)
            {
                return;
            }
            if (now < _forcedMoveSuppressUntil)
            {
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
            if (correctionMeters >= minDistance)
            {
                _triggerTimes.Enqueue(now);
                int needHits = Mathf.Max(1, _config.TriggerMinCorrections.Value);
                if (_triggerTimes.Count >= needHits)
                {
                    string detail = "reason=trigger;hits=" + _triggerTimes.Count +
                                    ";window_s=" + window.ToString("F1", CultureInfo.InvariantCulture) +
                                    ";dist=" + correctionMeters.ToString("F3", CultureInfo.InvariantCulture);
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
            _vanillaCorrMax = 0f;
            _vanillaCorrMaxJump = 0f;
            _vanillaCorrMaxDv = 0f;
            _lastVanillaCorrCsvTime = now;
            _effectActive = false;
            _lastEffectAt = -999f;
            _effectEpisodeStart = 0f;
            _effectPeakMeters = 0f;
            _log.Info("[client] 干预开始 reason=" + reason);
            _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "intervene_start", -1f,
                _coordSeq, _lastRtt, detail);
        }

        private void ExitClientIntervention(string reason, string detail)
        {
            if (!_intervening)
            {
                return;
            }
            float now = Time.unscaledTime;
            EndClientEffect(reason, now);
            _intervening = false;
            _handoverStableSince = -1f;
            _triggerTimes.Clear();
            // v0.2.0：常驻档退出后（强制位移抑制窗口结束/主机撤销）尽快自动重新介入，不再叠加 5s 冷却；
            // 按需档仍沿用触发冷却。
            _cooldownUntil = _config.AlwaysOnMode.Value
                ? 0f
                : now + Mathf.Max(0f, _config.InterventionCooldownSeconds.Value);
            _log.Info("[client] 干预结束 reason=" + reason);
            _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "intervene_end", -1f,
                _coordSeq, _lastRtt, detail);
        }

        // ===== v0.2.0 实际效果状态（客机估算 + 主机镜像；驱动 HUD 与 effect_start/end） =====

        private float EffectThresholdMeters()
        {
            return Mathf.Clamp(_config.EffectThresholdMeters.Value, 0.01f, 0.5f);
        }

        private float EffectHoldSeconds()
        {
            return Mathf.Clamp(_config.EffectHoldSeconds.Value, 0.5f, 5f);
        }

        private static string Fmt3(float v)
        {
            return v.ToString("F3", CultureInfo.InvariantCulture);
        }

        private static string Fmt1(float v)
        {
            return v.ToString("F1", CultureInfo.InvariantCulture);
        }

        /// <summary>客机：效果保持到期回落（每帧调用；不达标自然超时）。</summary>
        private void UpdateClientEffectState(float now)
        {
            if (!_effectActive)
            {
                return;
            }
            if (!_intervening || now - _lastEffectAt > EffectHoldSeconds())
            {
                EndClientEffect("hold_elapsed", now);
            }
        }

        /// <summary>客机：本次估算的原版本帧纠正量达到阈值 → 即时生效并刷新保持时间。</summary>
        private void MarkClientEffect(float estimateMeters, float now)
        {
            if (_config == null || _role == null || !_role.IsClient)
            {
                return;
            }
            float threshold = EffectThresholdMeters();
            if (estimateMeters < threshold)
            {
                return;
            }
            float hold = EffectHoldSeconds();
            _lastEffectAt = now;
            if (!_effectActive)
            {
                _effectActive = true;
                _effectEpisodeStart = now;
                _effectPeakMeters = estimateMeters;
                _log.Debug("[client] 实际效果开始 est=" + Fmt3(estimateMeters) + "m");
                _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "effect_start",
                    estimateMeters, _coordSeq, _lastRtt,
                    "est_m=" + Fmt3(estimateMeters) + ";thr_m=" + Fmt3(threshold) + ";hold_s=" + Fmt1(hold));
            }
            else if (estimateMeters > _effectPeakMeters)
            {
                _effectPeakMeters = estimateMeters;
            }
        }

        /// <summary>客机：效果状态结束（保持到期 / 退出干预 / 换实体），写 effect_end。</summary>
        private void EndClientEffect(string reason, float now)
        {
            if (!_effectActive)
            {
                return;
            }
            _effectActive = false;
            float threshold = EffectThresholdMeters();
            float hold = EffectHoldSeconds();
            float peak = _effectPeakMeters;
            float dur = Mathf.Max(0f, now - _effectEpisodeStart);
            _log.Debug("[client] 实际效果结束 reason=" + reason + " peak=" + Fmt3(peak) + "m dur=" + Fmt1(dur) + "s");
            _csv.Append("client", _localEntityId == 0 ? -1 : (long)_localEntityId, "effect_end", peak,
                _coordSeq, _lastRtt,
                "est_m=" + Fmt3(peak) + ";thr_m=" + Fmt3(threshold) + ";hold_s=" + Fmt1(hold) +
                ";dur_s=" + Fmt1(dur) + ";reason=" + reason);
        }

        /// <summary>
        /// v0.2.0 主机：镜像“干预中”效果状态。任一已握手客机最近 0.5s 内有 coord、且最近一次
        /// EffectActive=1 在 效果保持 时长内 → 主机处于效果态；状态切换时写 effect_start/effect_end。
        /// 主机不重算估算值（协议 v5 只带状态位），故 est_m=-1。
        /// </summary>
        private void UpdateHostEffectState(float now, IOnlineMultiplayerSessionUserId sourceUser, SyncMessage sourceMsg)
        {
            if (_config == null || _role == null || !_role.IsServer)
            {
                return;
            }
            float hold = EffectHoldSeconds();
            bool any = false;
            IOnlineMultiplayerSessionUserId activeUser = null;
            foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, float> kv in _clientEffectAt)
            {
                if (!_readyUsers.ContainsKey(kv.Key))
                {
                    continue;
                }
                float lastCoord;
                if (!_clientCoordAt.TryGetValue(kv.Key, out lastCoord) ||
                    now - lastCoord > HostEffectPacketFreshSeconds ||
                    now - kv.Value > hold)
                {
                    continue;
                }
                any = true;
                activeUser = kv.Key;
                break;
            }
            float threshold = EffectThresholdMeters();
            if (any && !_hostEffectActive)
            {
                _hostEffectActive = true;
                _hostEffectStartAt = now;
                _hostEffectUser = activeUser;
                bool haveSource = sourceUser != null && sourceMsg != null && ReferenceEquals(sourceUser, activeUser);
                uint entity = haveSource ? sourceMsg.EntityId : EntityOfUser(activeUser);
                _csv.Append("host", entity == 0 ? -1 : (long)entity, "effect_start", -1f,
                    haveSource ? (long)sourceMsg.Seq : -1,
                    haveSource ? ReportedRttOfUser(activeUser) : -1f,
                    "src=peer;est_m=-1;thr_m=" + Fmt3(threshold) + ";hold_s=" + Fmt1(hold) +
                    ";user=" + SafeName(activeUser));
            }
            else if (!any && _hostEffectActive)
            {
                IOnlineMultiplayerSessionUserId user = _hostEffectUser;
                uint entity = user == null ? 0 : EntityOfUser(user);
                float dur = Mathf.Max(0f, now - _hostEffectStartAt);
                _csv.Append("host", entity == 0 ? -1 : (long)entity, "effect_end", -1f, -1, -1f,
                    "src=peer;est_m=-1;thr_m=" + Fmt3(threshold) + ";hold_s=" + Fmt1(hold) +
                    ";dur_s=" + Fmt1(dur) + ";reason=hold_elapsed;user=" + (user == null ? "na" : SafeName(user)));
                _hostEffectActive = false;
                _hostEffectUser = null;
            }
        }

        /// <summary>换关/换房本地实体变化：只重置本机握手与干预状态。</summary>
        public void OnLocalEntityChanged(uint newId, uint oldId)
        {
            bool wasIntervening = _intervening;
            if (_effectActive)
            {
                EndClientEffect("entity_changed", Time.unscaledTime);
            }
            _localEntityId = newId;
            _serverAcked = false;
            _intervening = false;
            _handoverStableSince = -1f;
            _cooldownUntil = 0f;
            _lastAckTime = 0f;
            _lastHelloTime = 0f;
            _lastCoordTime = -999f;
            _coordSeq = 0;
            ClearClientTakeItemCapture();
            _lastRtt = 0f;
            _triggerTimes.Clear();
            _vanillaCorrMax = 0f;
            _vanillaCorrMaxJump = 0f;
            _vanillaCorrMaxDv = 0f;
            _lastVanillaCorrCsvTime = 0f;
            _lastLocalPosValid = false;
            _forcedMoveSuppressUntil = 0f;
            _effectActive = false;
            _lastEffectAt = -999f;
            _effectPeakMeters = 0f;
            if (wasIntervening)
            {
                _csv.Append("client", newId == 0 ? -1 : (long)newId, "intervene_end", -1f, -1, -1f,
                    "reason=entity_changed");
            }
            _log.Info("[client] 本地实体变更 " + oldId + " -> " + newId + "，重置本机握手状态");
            _csv.Append("client", newId == 0 ? -1 : (long)newId, "entity_changed", -1f, -1, -1f,
                "old=" + oldId);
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
                      "）：请确保主机与所有已安装客机使用同一版本（协议 v5：v0.2.0/v0.2.1 与 ≤v0.1.8 不互通；事件语义以 v0.2.1 两端为准）");
            _csv.Append(role, -1, "version_dropped", -1f, -1, -1f, "peer=v" + v);
        }

        private void HandleServerHello(IOnlineMultiplayerSessionUserId fromUser)
        {
            if (fromUser == null)
            {
                return;
            }
            _readyUsers[fromUser] = Time.unscaledTime;
            _log.Info("[host] 收到 hello from " + SafeName(fromUser) + "，就绪用户数=" + _readyUsers.Count);

            // 客机重新握手（换关/换房/重连后本地实体变化都会重新发 hello）：
            // 清掉旧干预/撤销/看门狗状态，避免旧状态导致不接收后续 coord 或 HUD 假绿。
            bool hadActive = _interveningUsers.Contains(fromUser);
            bool hadRevoked = _revokedUntil.ContainsKey(fromUser);
            ClearHostUserState(fromUser, true);
            if (hadActive || hadRevoked)
            {
                _log.Info("[host] 客机重新握手，清除旧干预状态 " + SafeName(fromUser));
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
        /// v0.2.0 干预期主机在物理帧后置平滑跟随客机上报位置/朝向（默认 40ms/15mps/1440dps），
        /// 并同步 velocity/angularVelocity 为实际推进速度；目标过期即交还原版。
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
                _csv.Append("host", msg.EntityId, "packet_loss", -1f, msg.Seq, -1f, "lost=" + lost);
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
                _csv.Append("host", msg.EntityId, "coord_rejected", -1f, msg.Seq, -1f, SafeName(fromUser));
                return;
            }

            // v0.2.0：记录客机坐标新鲜度与效果位（EffectActive=1 时刷新该客机效果时刻）
            _clientCoordAt[fromUser] = now;
            if (msg.EffectActive)
            {
                _clientEffectAt[fromUser] = now;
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
                _csv.Append("host", msg.EntityId, "align_failed", -1f, msg.Seq, -1f, "entity missing");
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

            // v0.2.0 主机侧效果镜像：客机效果位=1 → 刷新并自行保持；同时驱动 HUD 与 residual 采样门控
            UpdateHostEffectState(now, fromUser, msg);

            // residual 采样（v0.2.0“有作用才写”）：仅在主机处于“干预中”效果保持期时按 2Hz 写，监测中不写
            if (_hostEffectActive && now - _lastResidualCsvTime >= ResidualCsvIntervalSeconds)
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
        /// v0.2.0：以指数趋近（默认半衰期 40ms）朝最近上报坐标移动（MovePosition/MoveRotation，默认上限
        /// 15m/s、1440°/s），并把刚体 velocity/angularVelocity 同步为实际推进速度（受上限保护）；
        /// 残差在跟随后测量，看门狗阈值沿用 v0.1.4。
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
            float maxSpeed = Mathf.Clamp(_config.HostFollowMaxSpeedMps.Value, 0.5f, 30f);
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
                // v0.2.0：同步线速度为实际推进速度（受同一上限保护），保持速度连续：
                // 保持主机副本速度连续（v0.2.1 起不再供物品松手继承，物品/容器速度一律不写）
                Vector3 syncVelocity = step / dt;
                float syncSpeed = syncVelocity.magnitude;
                if (syncSpeed > maxSpeed && syncSpeed > 1e-6f)
                {
                    syncVelocity *= maxSpeed / syncSpeed;
                }
                body.velocity = syncVelocity;
            }
            else
            {
                body.velocity = Vector3.zero;
            }

            if (state.HasRotation)
            {
                float maxTurn = Mathf.Clamp(_config.HostFollowMaxTurnDegPerSec.Value, 90f, 2880f);
                Quaternion beforeRotation = body.rotation;
                Quaternion next = Quaternion.Slerp(beforeRotation, state.Rotation, Mathf.Clamp01(alpha));
                next = Quaternion.RotateTowards(beforeRotation, next, maxTurn * dt);
                body.MoveRotation(next);
                if (!body.freezeRotation)
                {
                    // 同步角速度为实际旋转速度（度/秒 → 弧度/秒，受转向限速保护）
                    Quaternion deltaRot = next * Quaternion.Inverse(beforeRotation);
                    float angle;
                    Vector3 axis;
                    deltaRot.ToAngleAxis(out angle, out axis);
                    if (angle > 180f)
                    {
                        angle -= 360f;
                    }
                    float maxAngular = maxTurn * Mathf.Deg2Rad;
                    float angular = Mathf.Clamp(angle * Mathf.Deg2Rad / dt, -maxAngular, maxAngular);
                    if (axis.sqrMagnitude > 1e-8f && Mathf.Abs(angular) > 1e-5f)
                    {
                        body.angularVelocity = axis.normalized * angular;
                    }
                    else
                    {
                        body.angularVelocity = Vector3.zero;
                    }
                }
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
            _clientEffectAt.Remove(user);
            _clientCoordAt.Remove(user);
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
            _csv.Append("host", entity == 0 ? -1 : (long)entity, "drift_revoke", residual, seq, rttValue, detail);
            UpdateHostEffectState(now, null, null);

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
            _clientEffectAt.Clear();
            _clientCoordAt.Clear();
            _hostEffectActive = false;
            _hostEffectStartAt = 0f;
            _hostEffectUser = null;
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
            _lastResidualCsvTime = 0f;
            _intervenedAt = 0f;
            _cooldownUntil = 0f;
            _handoverStableSince = -1f;
            _coordSeq = 0;
            ClearClientTakeItemCapture();
            _lastRtt = 0f;
            _triggerTimes.Clear();
            _lastDroppedVersion = int.MinValue;
            _vanillaCorrMax = 0f;
            _vanillaCorrMaxJump = 0f;
            _vanillaCorrMaxDv = 0f;
            _lastVanillaCorrCsvTime = 0f;
            _lastLocalPosValid = false;
            _lastLocalPos = Vector3.zero;
            _lastLocalPosTime = 0f;
            _forcedMoveSuppressUntil = 0f;
            _effectActive = false;
            _lastEffectAt = -999f;
            _effectEpisodeStart = 0f;
            _effectPeakMeters = 0f;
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
