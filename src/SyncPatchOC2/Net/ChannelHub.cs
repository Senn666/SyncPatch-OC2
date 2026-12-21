using System;
using System.Collections.Generic;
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
    /// Example 通道收发中枢（A1/C2/B1/D1 定案 + 后续 A2/A3/A4/B2/B3 修订）：
    /// - payload 注册（Example 未被本体占用）
    /// - 双向 hello/ack 握手：主机维护就绪用户表、客机维护自身被 ack/converged 状态
    /// - A2-1 心跳超时：主机清过期就绪用户、客机 ack/converged 失效并恢复原版
    /// - A3-1 实体 ID 变更：本机握手表重置（不误清主机就绪表）
    /// - coord 上行 + 主机归属校验与物理对齐
    /// - converged 下行通知客机停止接受纠正（软切换）
    /// - B2-1 seq/回显：客机算 RTT、主机按 seq 间隙统计丢包；CSV 落本地诊断
    /// - v0.1.1（协议 v3）：coord 携带朝向 Forward，按 Coord.SendHz 持续上报；
    ///   投掷/放置瞬间强制补发带 IsEvent 的 coord，主机缓存最近姿态供 OnChefEvent 前对齐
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
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _convergeStart =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly HashSet<IOnlineMultiplayerSessionUserId> _convergedUsers =
            new HashSet<IOnlineMultiplayerSessionUserId>();
        // 软切换收敛计数：连续 N 次偏差进入阈值才通知客机
        private readonly Dictionary<IOnlineMultiplayerSessionUserId, int> _convergeStreak =
            new Dictionary<IOnlineMultiplayerSessionUserId, int>();
        private const int ConvergeRequiredStreak = 3;

        // v0.1.1 主机侧：实体 -> 最近一次上报姿态（周期 coord 或事件瞬间补发）
        private readonly Dictionary<uint, RemotePose> _remotePoses = new Dictionary<uint, RemotePose>();
        private const float ResidualCsvIntervalSeconds = 0.5f;   // residual CSV 独立节流到 2Hz
        private const float RemotePoseMaxAgeSeconds = 2f;        // 超过该时长视为姿态失效
        private float _lastResidualCsvTime;

        private readonly OrderedMessageReceivedCallback _serverCallback;
        private readonly OrderedMessageReceivedCallback _clientCallback;

        private bool _payloadRegistered;
        private bool _callbacksHooked;

        // 客机侧状态
        private bool _serverAcked;
        private bool _converged;
        private uint _localEntityId;
        private float _lastHelloTime;
        private float _lastCoordTime;
        private float _lastEventCoordTime;
        private float _lastAckTime;
        private float _lastConvergedTime;
        private uint _coordSeq;
        private float _lastRtt;
        private const float EventPoseMinIntervalSeconds = 0.05f;

        public bool ServerAcked { get { return _serverAcked; } }
        public bool Converged { get { return _converged; } }

        /// <summary>主机侧是否至少有一个客机已完成握手并软切换收敛：主机徽标"生效中"必须以此为据。</summary>
        public bool HasConvergedClient { get { return _convergedUsers.Count > 0; } }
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

        /// <summary>每帧调用（主机与客机都调）：熔断 Tick、主机 sweep、客机心跳超时检查与发包。</summary>
        public void Tick(float now)
        {
            // 熔断 Tick 由 PatchRuntime 统一推进，此处只读取状态，避免双重计数。
            if (_circuit.IsTripped)
            {
                return;
            }
            if (_role.IsServer)
            {
                SweepReadyUsers(now);
            }
            if (_role.IsClient)
            {
                CheckClientTimeouts(now);
                TickClient(now);
            }
        }

        /// <summary>A2-1 主机侧：清理超过心跳超时的就绪用户，避免幽灵 ack。</summary>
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
                _readyUsers.Remove(user);
                _lastSeqByUser.Remove(user);
                _convergedUsers.Remove(user);
                _convergeStreak.Remove(user);
                _convergeStart.Remove(user);
                _log.Info("[host] 心跳超时，移除就绪用户 " + SafeName(user));
                _csv.Append("host", 0, "heartbeat_timeout", 0f, 0, 0f, SafeName(user));
            }
        }

        /// <summary>A2-1 客机侧：心跳/收敛超时则整体回退原版，防止幽灵接管。</summary>
        private void CheckClientTimeouts(float now)
        {
            float timeout = Mathf.Max(1f, _config.HandshakeTimeoutSeconds.Value);
            if (_serverAcked && now - _lastAckTime > timeout)
            {
                _log.Warn("[client] 主机心跳超时，ack/converged 失效，恢复原版纠正");
                _csv.Append("client", _localEntityId, "ack_timeout", 0f, _coordSeq, _lastRtt, "restore vanilla");
                _serverAcked = false;
                _converged = false;
                _lastConvergedTime = 0f;
                _lastHelloTime = 0f;
            }
            // converged 不单独超时：它由 ack 心跳统一兜底（ack 失效时上面已同时清 converged）。
            // 单独超时会让正常心跳下的"生效中"反复掉回"未生效"。
        }

        /// <summary>客机每帧调用：节流发送 hello / heartbeat 与 coord。</summary>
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
                    client.SendMessageToServer(MessageType.Example, SyncMessage.Heartbeat(_coordSeq), true);
                }
            }

            // 客机权威必须持续上报坐标：converged 只表示"不再接受主机纠正"，不能停止上报
            if (_serverAcked && _localEntityId != 0)
            {
                SendCoord(client, now);
            }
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
        /// v0.1.1 客机：投掷/放置按键瞬间强制补发一条带姿态与 IsEvent 的 coord。
        /// 走同一通道、归属校验与 seq；不受 Coord.SendHz 节流限制，仅 50ms 最小间隔防连发。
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
            if (!_callbacksHooked || !_payloadRegistered || !_serverAcked || _localEntityId == 0)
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

        /// <summary>v0.1.1 主机：取该实体最近一次上报姿态；超过 2 秒未更新视为失效。</summary>
        public bool TryGetRemotePose(uint entityId, out RemotePose pose)
        {
            if (_remotePoses.TryGetValue(entityId, out pose))
            {
                if (Time.unscaledTime - pose.ReceivedAt <= RemotePoseMaxAgeSeconds)
                {
                    return true;
                }
            }
            pose = default(RemotePose);
            return false;
        }

        /// <summary>A3-1：本地实体 ID 变化（换关 / 换房）时只重置本机握手状态。</summary>
        public void OnLocalEntityChanged(uint newId, uint oldId)
        {
            _localEntityId = newId;
            _serverAcked = false;
            _converged = false;
            _lastConvergedTime = 0f;
            _lastAckTime = 0f;
            _lastHelloTime = 0f;
            _coordSeq = 0;
            _lastRtt = 0f;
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
                // 运行中关闭主开关后回调仍挂着：统一在此放行，避免继续改游戏状态。
                if (_config == null || !_config.PatchEnabled.Value)
                {
                    return;
                }
                SyncMessage msg = message as SyncMessage;
                if (msg == null || msg.Version != SyncMessage.ProtocolVersion)
                {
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
                if (msg == null || msg.Version != SyncMessage.ProtocolVersion)
                {
                    return;
                }
                switch (msg.Opcode)
                {
                    case SyncMessage.OpcodeAck:
                        HandleClientAck(msg);
                        break;
                    case SyncMessage.OpcodeConverged:
                        HandleClientConverged(msg);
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
            // 必须清掉旧收敛记录，否则主机会因 _convergedUsers 仍含该用户而跳过收敛判定、
            // 永不重发 converged → 客机永久停在"未生效"，主机却仍显示"生效中"。
            bool hadConverged = _convergedUsers.Remove(fromUser);
            _convergeStreak.Remove(fromUser);
            _convergeStart.Remove(fromUser);
            _lastSeqByUser.Remove(fromUser);
            if (hadConverged)
            {
                _log.Info("[host] 客机重新握手，清除旧收敛状态 " + SafeName(fromUser));
                _csv.Append("host", 0, "rehandshake", 0f, 0, 0f, SafeName(fromUser));
            }

            Server server = _bridge.GetServer();
            if (server == null)
            {
                return;
            }
            server.SendMessageToClient(fromUser, MessageType.Example, SyncMessage.Ack(0, 0), true);
            _log.Debug("[host] -> ack to " + SafeName(fromUser));
        }

        private void TouchReady(IOnlineMultiplayerSessionUserId fromUser)
        {
            if (fromUser != null && _readyUsers.ContainsKey(fromUser))
            {
                _readyUsers[fromUser] = Time.unscaledTime;
            }
        }

        /// <summary>
        /// 主机收到客机心跳：刷新就绪时刻并回 ack。回包是 A2-1 客机 ack 超时的保鲜来源——
        /// 没有它，客机会在 HandshakeTimeoutSeconds 后误判主机掉线、整体降级原版。
        /// </summary>
        private void HandleServerHeartbeat(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            TouchReady(fromUser);
            Server server = _bridge.GetServer();
            if (server == null || fromUser == null)
            {
                return;
            }
            uint lastSeq;
            _lastSeqByUser.TryGetValue(fromUser, out lastSeq);
            server.SendMessageToClient(fromUser, MessageType.Example,
                SyncMessage.Ack(msg.EntityId, lastSeq), true);
        }

        /// <summary>
        /// 主机收到客机自报坐标：先做归属校验，再对齐刚体。
        /// 原版 BuildMessageForRecipient 从刚体读位置下发，因此其他玩家视角天然一致。
        /// </summary>
        private void HandleServerCoord(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            if (fromUser == null || !_readyUsers.ContainsKey(fromUser))
            {
                return;
            }
            _readyUsers[fromUser] = Time.unscaledTime;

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

            bool owned = HostAuthority.IsOwner(msg.EntityId, fromUser);
            if (!owned)
            {
                // 换关/切场景瞬间旧实体归属失效会持续拒绝，属过渡态噪声：只记 CSV，不逐包刷日志
                _log.Debug("[host] 拒绝 coord：实体归属不匹配 entity=" + msg.EntityId + " from=" + SafeName(fromUser));
                _csv.Append("host", msg.EntityId, "coord_rejected", 0f, msg.Seq, 0f, SafeName(fromUser));
                return;
            }

            float residual = HostAuthority.ApplyPosition(msg.EntityId, msg.Position, msg.Velocity,
                                                         msg.Forward, _config);
            if (residual < 0f)
            {
                _csv.Append("host", msg.EntityId, "align_failed", 0f, msg.Seq, 0f, "entity missing");
                return;
            }

            // v0.1.1：缓存最近姿态（位置/速度/朝向 + 是否事件快照），供事件前对齐与诊断
            RemotePose pose = new RemotePose();
            pose.Position = msg.Position;
            pose.Velocity = msg.Velocity;
            pose.Forward = msg.Forward;
            pose.Seq = msg.Seq;
            pose.ReceivedAt = Time.unscaledTime;
            pose.IsEvent = msg.IsEvent;
            _remotePoses[msg.EntityId] = pose;

            // B3-1 residual 采样：coord 已提频到 Coord.SendHz（默认 10Hz），CSV 独立节流到 2Hz，避免刷满截断
            if (Time.unscaledTime - _lastResidualCsvTime >= ResidualCsvIntervalSeconds)
            {
                _lastResidualCsvTime = Time.unscaledTime;
                _csv.Append("host", msg.EntityId, "residual", residual, msg.Seq, 0f,
                    msg.IsEvent ? "event=1" : "");
            }

            if (!_convergedUsers.Contains(fromUser))
            {
                float threshold = Mathf.Max(0.01f, _config.ConvergeThresholdMeters.Value);
                float timeout = Mathf.Max(0.1f, _config.ConvergeTimeoutSeconds.Value);
                float started;
                if (!_convergeStart.TryGetValue(fromUser, out started))
                {
                    started = Time.unscaledTime;
                    _convergeStart[fromUser] = started;
                }

                // ConvergeTimeoutSeconds 真正启用：超时未收敛则本轮只对齐物理、不发 converged，
                // 客机保持原版纠正（因主机已对齐，纠正量接近 0，不会出现撕裂）。
                if (Time.unscaledTime - started > timeout)
                {
                    if (!_convergeStreak.ContainsKey(fromUser))
                    {
                        _convergeStreak[fromUser] = -1; // -1 表示本轮放弃软切换
                        _csv.Append("host", msg.EntityId, "converge_timeout", residual, msg.Seq, 0f, "keep vanilla correction");
                    }
                    return;
                }

                if (residual <= threshold)
                {
                    int streak = 0;
                    _convergeStreak.TryGetValue(fromUser, out streak);
                    if (streak < 0)
                    {
                        streak = 0;
                    }
                    streak++;
                    _convergeStreak[fromUser] = streak;
                    if (streak >= ConvergeRequiredStreak)
                    {
                        _convergedUsers.Add(fromUser);
                        if (server != null)
                        {
                            server.SendMessageToClient(fromUser, MessageType.Example,
                                SyncMessage.Converged(msg.EntityId, msg.Seq), true);
                            _log.Info("[host] -> converged to " + SafeName(fromUser) +
                                      " entity=" + msg.EntityId + " streak=" + streak);
                            _csv.Append("host", msg.EntityId, "converged", residual, msg.Seq, 0f, SafeName(fromUser));
                        }
                    }
                }
                else
                {
                    _convergeStreak[fromUser] = 0;
                }
            }
        }

        private void HandleClientAck(SyncMessage msg)
        {
            bool was = _serverAcked;
            _serverAcked = true;
            _lastAckTime = Time.unscaledTime;
            ApplyEcho(msg);
            if (!was)
            {
                _log.Info("[client] 收到主机 ack，握手完成");
                _csv.Append("client", _localEntityId, "ack", 0f, msg.LastSeq, _lastRtt, "handshake ok");
            }
        }

        private void HandleClientConverged(SyncMessage msg)
        {
            bool was = _converged;
            _converged = true;
            _lastConvergedTime = Time.unscaledTime;
            _lastAckTime = Time.unscaledTime;
            ApplyEcho(msg);
            if (!was)
            {
                _log.Info("[client] 收到 converged entity=" + msg.EntityId + "，软切换完成：停止接受纠正");
                _csv.Append("client", msg.EntityId, "converged", 0f, msg.LastSeq, _lastRtt, "soft handover");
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
            _convergeStart.Clear();
            _convergedUsers.Clear();
            _convergeStreak.Clear();
            _remotePoses.Clear();
            _serverAcked = false;
            _converged = false;
            _lastAckTime = 0f;
            _lastConvergedTime = 0f;
            _lastHelloTime = 0f;
            _lastCoordTime = 0f;
            _lastEventCoordTime = 0f;
            _lastResidualCsvTime = 0f;
            _coordSeq = 0;
            _lastRtt = 0f;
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
