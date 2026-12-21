using System;
using HarmonyLib;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Diagnostics;
using SyncPatchOC2.Net;
using SyncPatchOC2.Safety;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// Hook 安装调度（阶段 3）：
    /// - MultiplayerController.Awake postfix：接入 Example 通道（只读，不改同步）
    /// - ClientChefSynchroniser.RunCorrection prefix：软切换后跳过纠正
    /// 安装失败一律降级为只读，不拖垮游戏。所有行为受 PatchEnabled 开关控制。
    /// </summary>
    internal sealed class PatchManager
    {
        private readonly LogRouter _log;
        private readonly Harmony _harmony;
        private bool _installed;

        public PatchManager(LogRouter log)
        {
            _log = log;
            _harmony = new Harmony(PluginInfo.Guid);
        }

        public void Install(PluginConfig config, RoleDetector role, GameBridge bridge, ChannelHub hub,
                            CircuitBreaker circuit, DiagnosticCsv csv)
        {
            if (_installed)
            {
                return;
            }
            try
            {
                PatchRuntime.Initialise(_log, config, role, bridge, hub, circuit, csv);
                _harmony.PatchAll(typeof(PatchManager).Assembly);
                InteractionProbePatcher.Install(_harmony, _log);
                _installed = true;
                _log.Info("补丁 hook 安装完成（常驻；由 PatchEnabled 控制是否生效，运行中可切换）");
            }
            catch (Exception ex)
            {
                _installed = false;
                _log.Warn("补丁 hook 安装失败，降级为只读：" + ex.GetType().Name + " " + ex.Message);
                circuit.Record("patch.install", ex);
            }
        }

        public void EnsureInstalled()
        {
            // 兼容旧调用：实际安装由 Plugin 入口在开关开启时显式 Install
        }

        public void UninstallAll()
        {
            if (!_installed)
            {
                return;
            }
            try
            {
                PatchRuntime.Shutdown();
                _harmony.UnpatchSelf();
            }
            catch (Exception ex)
            {
                _log.Warn("补丁卸载异常：" + ex.GetType().Name);
            }
            _installed = false;
        }
    }
}
