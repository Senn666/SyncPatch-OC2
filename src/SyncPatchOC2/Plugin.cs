using BepInEx;
using SyncPatchOC2.Config;
using SyncPatchOC2.Diagnostics;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;
using SyncPatchOC2.Patch;
using SyncPatchOC2.Safety;
using SyncPatchOC2.UI;
using UnityEngine;

namespace SyncPatchOC2
{
    /// <summary>
    /// 插件入口。默认 PatchEnabled=false → 只初始化运行时对象，不安装任何 hook，游戏行为与原版一致；
    /// 状态徽标始终显示（未启用=黄），用于一眼确认插件已加载。
    /// 开启后：安装 Awake postfix 接入 Example 通道，客机软切换跳过纠正；熔断触发时全部放行原版。
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class SyncPatchPlugin : BaseUnityPlugin
    {
        private PluginConfig _config;
        private LogRouter _log;
        private RoleDetector _role;
        private GameBridge _bridge;
        private DiagnosticCsv _csv;
        private CircuitBreaker _circuit;
        private ChannelHub _hub;
        private PatchManager _patches;
        private StatusHud _hud;
        private bool _ready;
        private bool _warnedRestart;

        private void Awake()
        {
            _config = new PluginConfig(Config);
            _log = new LogRouter(Logger, _config);
            _role = new RoleDetector(_log);
            _bridge = new GameBridge(_log);
            _csv = new DiagnosticCsv(_config, _log);
            _circuit = new CircuitBreaker(_config, _log);
            _hub = new ChannelHub(_log, _config, _role, _bridge, _csv, _circuit);
            _patches = new PatchManager(_log);
            _hud = new StatusHud(_config, _log);

            _log.Raw("[SyncPatchOC2] v" + PluginInfo.Version + " 已加载");
            _ready = true;

            // 仅开关开启时装 hook；关闭时完全不触碰游戏同步路径。
            if (_config.PatchEnabled.Value)
            {
                _patches.Install(_config, _role, _bridge, _hub, _circuit, _csv);
                PatchRuntime.TryEnsureChannelReady();
                _log.Warn("补丁开关已开启（PatchEnabled=true）");
            }
            else
            {
                _log.Info("补丁开关关闭：行为与原版一致；仅只读诊断与状态徽标可用");
            }
        }

        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            if (_config.DiagnosticsEnabled.Value)
            {
                _role.RefreshThrottled();
            }

            if (_config.PatchEnabled.Value && !PatchRuntime.IsInstalled && !_warnedRestart)
            {
                // BepInEx 5 不监听 cfg 文件；即使在运行中被改值，hook 也只在启动时安装一次。
                _warnedRestart = true;
                _log.Warn("运行中打开 PatchEnabled：hook 仅在启动时安装，本次不生效，请重启游戏");
            }

            if (_config.PatchEnabled.Value)
            {
                PatchRuntime.Tick(Time.unscaledTime);
            }

            _hud.Tick(Time.unscaledTime);
        }

        private void OnGUI()
        {
            if (_ready)
            {
                _hud.OnGUI();
            }
        }

        private void OnDestroy()
        {
            if (!_ready)
            {
                return;
            }
            _patches.UninstallAll();
            PatchRuntime.Shutdown();
            _csv.Shutdown();
        }
    }
}
