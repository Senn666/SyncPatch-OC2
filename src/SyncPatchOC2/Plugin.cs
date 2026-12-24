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
    /// 插件入口。hook 随插件加载常驻安装；是否实际接管由 PatchEnabled 决定
    /// （默认 false → 所有回调放行原版，游戏行为与原版一致；状态徽标显示黄色未启用）。
    /// 运行中通过配置管理器切换 PatchEnabled 即时生效：打开时重置握手并补一次通道接入，
    /// 关闭时立即放行原版并清理视觉偏移，无需重启游戏。
    /// 开启后：Awake postfix 接入 Example 通道，客机软切换跳过纠正；熔断触发时全部放行原版。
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
        private bool _lastPatchEnabled;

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

            // hook 常驻安装（回调内统一检查 PatchEnabled）；关闭时只放行原版，不触碰游戏同步路径。
            _patches.Install(_config, _role, _bridge, _hub, _circuit, _csv);
            _lastPatchEnabled = _config.PatchEnabled.Value;
            if (_lastPatchEnabled)
            {
                PatchRuntime.TryEnsureChannelReady();
                _log.Warn("补丁开关已开启（PatchEnabled=true）");
            }
            else
            {
                _log.Info("补丁开关关闭：hook 已就绪但全部回调放行原版；徽标显示未启用，可在配置管理器开启即时生效");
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
                if (_config.CsvEnabled.Value && (_role.LastRole == "host" || _role.LastRole == "client"))
                {
                    // v0.2.0：每次启动/进入多人写一行 session_start（角色 + 本地实体 + 关键参数快照）
                    _csv.EnsureSessionStarted(_role.LastRole, PatchRuntime.LocalEntityId);
                }
            }

            bool enabled = _config.PatchEnabled.Value;
            if (enabled != _lastPatchEnabled)
            {
                _lastPatchEnabled = enabled;
                if (enabled)
                {
                    _log.Warn("运行中打开 PatchEnabled：即时生效（无需重启）");
                    PatchRuntime.OnPatchEnabled();
                }
                else
                {
                    _log.Info("运行中关闭 PatchEnabled：立即放行原版行为");
                    PatchRuntime.OnPatchDisabled();
                }
            }

            if (enabled)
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
