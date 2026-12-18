using BepInEx;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;
using SyncPatchOC2.Patch;
using UnityEngine;

namespace SyncPatchOC2
{
    /// <summary>
    /// 插件入口。骨架阶段：只建立配置、日志、角色探测、Example 通道注册与 Patch 调度框架；
    /// 不安装任何改变同步行为的 patch（全部由配置显式开启，默认关闭）。
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class SyncPatchPlugin : BaseUnityPlugin
    {
        private PluginConfig _config;
        private LogRouter _log;
        private RoleDetector _role;
        private ExampleChannel _channel;
        private PatchManager _patches;

        private void Awake()
        {
            _config = new PluginConfig(Config);
            _log = new LogRouter(Logger, _config);
            _role = new RoleDetector(_log);
            _channel = new ExampleChannel(_log, _config, _role);
            _patches = new PatchManager(_log, _config, _channel, _role);

            _log.Raw("[SyncPatchOC2] v" + PluginInfo.Version + " 已加载（骨架阶段，未启用任何同步改动）");

            // 骨架阶段只做只读注册与探测；真正的 patch 安装放在 PatchManager，
            // 由配置显式开启，且在阶段 3 才填入具体 hook。
            _channel.TryRegisterPayload();
            _role.Refresh();
        }

        private void Update()
        {
            // 低频刷新角色探测，便于后续握手状态机使用。
            if (_config.DiagnosticsEnabled.Value)
            {
                _role.RefreshThrottled();
            }

            if (_config.PatchEnabled.Value && _role.IsClient)
            {
                _patches.EnsureInstalled();
            }
        }

        private void OnDestroy()
        {
            if (_patches != null)
            {
                _patches.UninstallAll();
            }
        }
    }
}
