using System;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// A1 定案的 Example 通道封装。骨架阶段只做 payload 注册尝试与状态记录；
    /// 注册时机（覆盖本体 ExampleNetworkMessage）为 UNKNOWN，阶段 3 需实测确认。
    /// 不发起任何外部连接，消息只走游戏既有收发路径。
    /// </summary>
    internal sealed class ExampleChannel
    {
        private static readonly SyncMessage s_Payload = new SyncMessage();

        private readonly LogRouter _log;
        private readonly PluginConfig _config;
        private readonly RoleDetector _role;
        private bool _registered;

        public bool Registered
        {
            get { return _registered; }
        }

        public ExampleChannel(LogRouter log, PluginConfig config, RoleDetector role)
        {
            _log = log;
            _config = config;
            _role = role;
        }

        public void TryRegisterPayload()
        {
            try
            {
                SerialisationRegistry<MessageType>.RegisterMessageType(MessageType.Example, s_Payload);
                _registered = true;
                _log.Info("Example 通道：payload 注册完成（opcode hello/ack/coord/converged/heartbeat）");
            }
            catch (Exception ex)
            {
                _registered = false;
                _log.Warn("Example 通道：payload 注册失败，将保持原版行为 — " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// 握手心跳占位。阶段 3 实现：客机发 hello、主机回 ack、收敛后发 converged。
        /// 骨架阶段仅按配置节流输出一条调试记录，不实际发包。
        /// </summary>
        public void TickHandshake(float deltaTime)
        {
            if (!_config.HandshakeEnabled.Value || !_registered)
            {
                return;
            }
            // TODO(阶段 3): 依 _config.HandshakeIntervalSeconds 构造并发送 hello/ack。
            _log.Debug("握手 tick（骨架占位）：role=" + _role.LastRole + " dt=" + deltaTime.ToString("F3"));
        }
    }
}
