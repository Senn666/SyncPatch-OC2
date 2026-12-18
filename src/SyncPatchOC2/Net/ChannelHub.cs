using System;
using System.Collections.Generic;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道收发中枢（A1/C2/B1/D1 定案落地）：
    /// - payload 注册（Example 未被本体占用）
    /// - 双向 hello/ack 握手：主机维护就绪用户表、客机维护自身被 ack/converged 状态
    /// - coord 上行 + 主机归属校验与物理对齐
    /// - converged 下行通知客机停止接受纠正（软切换）
    /// 只走游戏既有通道，不发起任何外部连接。
    /// </summary>
    internal sealed class ChannelHub
    {
        private static readonly SyncMessage s_Payload = new SyncMessage();

        private readonly LogRouter _log;
        private readonly PluginConfig _config;
        private readonly RoleDetector _role;
        private readonly GameBridge _bridge;

        private readonly Dictionary<IOnlineMultiplayerSessionUserId, float> _readyUsers =
            new Dictionary<IOnlineMultiplayerSessionUserId, float>();
        private readonly HashSet<IOnlineMultiplayerSessionUserId> _convergedUsers =
            new HashSet<IOnlineMultiplayerSessionUserId>();
        // 软切换收敛计数：连续 N 次偏差进入阈值才通知客机，避免抖动误判
        private readonly System.Collections.Generic.Dictionary<IOnlineMultiplayerSessionUserId, int> _convergeStreak =
            new System.Collections.Generic.Dictionary<IOnlineMultiplayerSessionUserId, int>();
        private const int ConvergeRequiredStreak = 3;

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

        public bool ServerAcked { get { return _serverAcked; } }
        public bool Converged { get { return _converged; } }

        public ChannelHub(LogRouter log, PluginConfig config, RoleDetector role, GameBridge bridge)
        {
            _log = log;
            _config = config;
            _role = role;
            _bridge = bridge;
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
                _log.Info("Example 通道：payload 注册完成");
            }
            catch (Exception ex)
            {
                _payloadRegistered = false;
                _log.Warn("Example 通道：payload 注册失败 — " + ex.GetType().Name + " " + ex.Message);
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
            }
        }

        public void Shutdown()
        {
            if (!_callbacksHooked)
            {
                return;
            }
            try
            {
                _bridge.UnregisterExampleCallback(true, _serverCallback);
                _bridge.UnregisterExampleCallback(false, _clientCallback);
            }
            catch (Exception ex)
            {
                _log.Warn("Example 通道：回调卸载异常 — " + ex.GetType().Name);
            }
            _callbacksHooked = false;
            _readyUsers.Clear();
            _convergedUsers.Clear();
            _convergeStreak.Clear();
        }

        /// <summary>客机每帧调用：节流发送 hello 与 coord。</summary>
        public void TickClient(float now)
        {
            if (!_config.HandshakeEnabled.Value || !_callbacksHooked || !_payloadRegistered || !_role.IsClient)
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
                    client.SendMessageToServer(MessageType.Example, SyncMessage.Heartbeat(), true);
                }
            }

            // 客机权威必须持续上报坐标：converged 只表示"不再接受主机纠正"，不能停止上报，
            // 否则主机侧刚体失去权威数据源会冻结。
            if (_serverAcked && _localEntityId != 0)
            {
                SendCoord(client, now);
            }
        }

        private void SendCoord(Client client, float now)
        {
            // 节流：与握手间隔一致，避免每帧刷屏
            float interval = Mathf.Max(0.02f, _config.HandshakeIntervalSeconds.Value * 0.5f);
            if (now - _lastCoordTime < interval)
            {
                return;
            }
            _lastCoordTime = now;

            GameObject chef = _bridge.GetChefObject(_localEntityId);
            if (chef == null)
            {
                return;
            }
            Rigidbody rb = chef.GetComponent<Rigidbody>();
            Vector3 pos = chef.transform.position;
            Vector3 vel = rb == null ? Vector3.zero : rb.velocity;
            client.SendMessageToServer(
                MessageType.Example,
                SyncMessage.Coord(_localEntityId, pos, vel, Time.time, Time.time), true);
            _log.Debug("-> coord entity=" + _localEntityId + " pos=" + pos);
        }

        /// <summary>设置本地玩家实体 ID（由 Patch 层通过 PlayerIDProvider 获得）。</summary>
        public void SetLocalEntityId(uint entityId)
        {
            _localEntityId = entityId;
        }

        public uint LocalEntityId
        {
            get { return _localEntityId; }
        }

        private void OnServerMessage(IOnlineMultiplayerSessionUserId fromUser, Serialisable message)
        {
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
                    TouchReady(fromUser);
                    break;
                default:
                    break;
            }
        }

        private void OnClientMessage(IOnlineMultiplayerSessionUserId fromUser, Serialisable message)
        {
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
                default:
                    break;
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

            Server server = _bridge.GetServer();
            if (server == null)
            {
                return;
            }
            // 回 ack：告知对方主机已装插件并接入通道
            server.SendMessageToClient(fromUser, MessageType.Example, SyncMessage.Ack(0), true);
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
        /// 主机收到客机自报坐标：先做归属校验，再交给 Patch 层对齐刚体。
        /// 归属判断仅用公开 API：server 侧 ServerUserSystem 的实体→用户映射（由 Patch 层注入回调）。
        /// </summary>
        private void HandleServerCoord(IOnlineMultiplayerSessionUserId fromUser, SyncMessage msg)
        {
            if (fromUser == null || !_readyUsers.ContainsKey(fromUser))
            {
                // 未握手的客户端不发来的坐标不接收
                return;
            }

            bool owned = HostAuthority.IsOwner(msg.EntityId, fromUser);
            if (!owned)
            {
                _log.Warn("[host] 拒绝 coord：实体归属不匹配 entity=" + msg.EntityId + " from=" + SafeName(fromUser));
                return;
            }

            float residual = HostAuthority.ApplyPosition(msg.EntityId, msg.Position, msg.Velocity, _config);
            if (residual < 0f)
            {
                return;
            }

            if (!_convergedUsers.Contains(fromUser))
            {
                float threshold = Mathf.Max(0.01f, _config.ConvergeThresholdMeters.Value);
                if (residual <= threshold)
                {
                    int streak = 0;
                    _convergeStreak.TryGetValue(fromUser, out streak);
                    streak++;
                    _convergeStreak[fromUser] = streak;
                    if (streak >= ConvergeRequiredStreak)
                    {
                        _convergedUsers.Add(fromUser);
                        Server server = _bridge.GetServer();
                        if (server != null)
                        {
                            server.SendMessageToClient(fromUser, MessageType.Example, SyncMessage.Converged(msg.EntityId), true);
                            _log.Info("[host] -> converged to " + SafeName(fromUser) + " entity=" + msg.EntityId + " streak=" + streak);
                        }
                    }
                }
                else
                {
                    // 偏差回到阈值外，重置收敛计数
                    _convergeStreak[fromUser] = 0;
                }
            }
        }

        private void HandleClientAck(SyncMessage msg)
        {
            _serverAcked = true;
            _log.Info("[client] 收到主机 ack，握手完成");
        }

        private void HandleClientConverged(SyncMessage msg)
        {
            _converged = true;
            _log.Info("[client] 收到 converged entity=" + msg.EntityId + "，软切换完成：停止接受纠正");
        }

        public void ResetHandshake()
        {
            _readyUsers.Clear();
            _convergedUsers.Clear();
            _convergeStreak.Clear();
            _serverAcked = false;
            _converged = false;
        }

        private static string SafeName(IOnlineMultiplayerSessionUserId user)
        {
            return user == null ? "<null>" : (user.DisplayName ?? user.UniqueId.ToString());
        }
    }
}
