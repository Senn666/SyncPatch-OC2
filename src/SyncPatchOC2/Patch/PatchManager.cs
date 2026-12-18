using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// Hook 安装调度框架。骨架阶段：无论配置如何都不安装任何 patch，保证"默认与原版一致"。
    /// 阶段 3 在此填入具体 hook：
    ///   - 主机：ServerChefSynchroniser.BuildMessageForRecipient（物理对齐后下发，B1）
    ///   - 客机：ClientChefSynchroniser.RunCorrection（软切换后跳过纠正，D1）
    ///   - 收发：Example 通道 hello/ack/converged（C2）
    /// 具体方法签名以 local/reverse-notes.md 为准，不在此编造。
    /// </summary>
    internal sealed class PatchManager
    {
        private readonly LogRouter _log;
        private readonly PluginConfig _config;
        private readonly ExampleChannel _channel;
        private readonly RoleDetector _role;
        private bool _warned;

        public PatchManager(LogRouter log, PluginConfig config, ExampleChannel channel, RoleDetector role)
        {
            _log = log;
            _config = config;
            _channel = channel;
            _role = role;
        }

        public void EnsureInstalled()
        {
            if (!_warned)
            {
                _warned = true;
                _log.Warn("补丁开关已开启，但当前为骨架阶段：未安装任何 hook，游戏行为与原版一致。");
            }
            // TODO(阶段 3): 依角色安装 host/client patch；失败时降级只读，不拖垮游戏。
        }

        public void UninstallAll()
        {
            // TODO(阶段 3): Harmony.UnpatchSelf / 逐个撤销。
        }
    }
}
