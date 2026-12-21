using BepInEx.Configuration;

namespace SyncPatchOC2.Config
{
    /// <summary>
    /// 全部配置项。默认补丁关闭 / 徽标常驻，符合"关闭时与原版一致"的验收标准。
    /// 注释中的方案参数对应 2026-12-18 阶段 1 定案（档位③，A1/B1/C2/D1）与后续 A/B/U 修订。
    /// </summary>
    internal sealed class PluginConfig
    {
        // A 总开关：补丁默认关闭
        public readonly ConfigEntry<bool> PatchEnabled;

        // 只读诊断：默认开启，仅本地日志/CSV，不改游戏行为
        public readonly ConfigEntry<bool> DiagnosticsEnabled;
        public readonly ConfigEntry<bool> VerboseLog;
        public readonly ConfigEntry<bool> CsvEnabled;
        public readonly ConfigEntry<int> CsvMaxRows;

        // B1 只读交互延迟探针（只观察，不改任何行为）
        public readonly ConfigEntry<bool> ProbeEnabled;

        // §11 降级兜底表现层平滑（默认关闭；仅渲染期偏移，不写物理/速度/位置记录）
        public readonly ConfigEntry<bool> FallbackSmoothEnabled;
        public readonly ConfigEntry<float> FallbackMaxOffsetMeters;
        public readonly ConfigEntry<float> FallbackHalfLifeMs;

        // B/C 握手：Example 通道 hello/ack，未就绪保持原版行为。
        // 单一开关：由 PatchEnabled 控制，不再有独立 Handshake.Enabled（默认值曾为 false，导致只开主开关时客机发不出 hello）。
        public readonly ConfigEntry<float> HandshakeIntervalSeconds;
        public readonly ConfigEntry<float> HandshakeTimeoutSeconds;   // A2-1 心跳超时
        public readonly ConfigEntry<float> EntityRescanSeconds;       // A3-1 实体 ID 重探测间隔

        // v3：坐标/朝向持续上报频率（与握手间隔解耦）；事件瞬间补发不受其限制
        public readonly ConfigEntry<float> CoordSendHz;

        // D1 软切换：偏差收敛到阈值内才通知客机停止接受纠正
        public readonly ConfigEntry<bool> SoftHandoverEnabled;
        public readonly ConfigEntry<float> ConvergeThresholdMeters;   // 约 0.2m
        public readonly ConfigEntry<float> ConvergeTimeoutSeconds;    // 超时回退原版

        // B1 物理对齐：限速 / 限距防瞬移（具体数值待阶段 3 实测调参）
        public readonly ConfigEntry<float> MaxCorrectionSpeed;
        public readonly ConfigEntry<float> MaxSnapDistanceMeters;

        // A4-1 熔断：窗口内连续异常超阈值则整体降级原版
        public readonly ConfigEntry<int> CircuitMaxFailures;
        public readonly ConfigEntry<float> CircuitWindowSeconds;

        // U 状态徽标
        public readonly ConfigEntry<int> HudFontSize;
        public readonly ConfigEntry<float> HudBackgroundAlpha;   // 默认 0
        public readonly ConfigEntry<float> HudOffsetX;
        public readonly ConfigEntry<float> HudOffsetY;
        public readonly ConfigEntry<bool> HudAlwaysShow;         // true=长显；false=状态变化显示3秒
        public readonly ConfigEntry<float> HudChangeVisibleSeconds;

        public PluginConfig(ConfigFile file)
        {
            PatchEnabled = file.Bind("General", "PatchEnabled", false,
                "主开关。false=不改同步行为（与原版一致）；徽标仍显示未启用。运行中切换即时生效（无需重启）。");

            DiagnosticsEnabled = file.Bind("Diagnostics", "Enabled", true,
                "只读诊断：角色 / 坐标 / 回弹事件落本地日志，不改游戏行为。");
            VerboseLog = file.Bind("Diagnostics", "VerboseLog", false,
                "输出高频调试日志（可能很大，默认关闭）。");
            CsvEnabled = file.Bind("Diagnostics", "CsvEnabled", true,
                "结构化诊断 CSV（BepInEx/diagnostics.csv）。仅事件与偏差采样，不记坐标绝对值。");
            CsvMaxRows = file.Bind("Diagnostics", "CsvMaxRows", 5000,
                "CSV 最大行数，超出后覆盖写，避免无限增长。");
            ProbeEnabled = file.Bind("Probe", "Enabled", true,
                "只读交互逻辑延迟探针：CSV 记录 probe_client（按键到客机状态机生效）与 probe_host（主机处理耗时）。只观察，不改行为。");

            FallbackSmoothEnabled = file.Bind("FallbackSmooth", "Enabled", false,
                "降级兜底平滑（默认关闭）：仅客机未握手/未收敛时，渲染期临时偏移 Chef 子物体掩盖回弹；不写物理/速度/位置记录，主机不启用。");
            FallbackMaxOffsetMeters = file.Bind("FallbackSmooth", "MaxOffsetMeters", 0.38f,
                "兜底平滑最大视觉偏移（米），夹在 0.05–0.65；默认 0.38。");
            FallbackHalfLifeMs = file.Bind("FallbackSmooth", "HalfLifeMs", 36f,
                "兜底平滑偏移衰减半衰期（毫秒），默认 36；下限 5ms。");

            HandshakeIntervalSeconds = file.Bind("Handshake", "IntervalSeconds", 1f,
                "hello/heartbeat 心跳间隔（秒）。");
            HandshakeTimeoutSeconds = file.Bind("Handshake", "TimeoutSeconds", 3f,
                "A2-1 心跳超时（秒）：主机侧清就绪用户、客机侧 ack/converged 失效并恢复原版。");
            EntityRescanSeconds = file.Bind("Handshake", "EntityRescanSeconds", 1f,
                "A3-1 本地 chef 实体 ID 重探测间隔（秒）；换关后换新 ID 会自动重置本机握手状态。");

            CoordSendHz = file.Bind("Coord", "SendHz", 10f,
                "坐标+朝向持续上报频率（Hz），默认 10，夹在 2–30。与握手心跳间隔解耦；投掷/放置瞬间补发不受此限。");

            SoftHandoverEnabled = file.Bind("Handover", "SoftEnabled", true,
                "软切换：主机物理对齐到自报坐标且偏差收敛后才通知客机停收纠正。");
            ConvergeThresholdMeters = file.Bind("Handover", "ConvergeThresholdMeters", 0.2f,
                "软切换收敛阈值（米）。偏差进入该范围才触发切换。");
            ConvergeTimeoutSeconds = file.Bind("Handover", "ConvergeTimeoutSeconds", 2f,
                "软切换等待超时（秒）。超时则本轮不接管，保持原版。");

            MaxCorrectionSpeed = file.Bind("Safety", "MaxCorrectionSpeed", 6f,
                "主机物理对齐的最大修正速度（米/秒），防瞬移。阶段 3 实测调参。");
            MaxSnapDistanceMeters = file.Bind("Safety", "MaxSnapDistanceMeters", 2.5f,
                "超过该距离不做直接对齐，交给原版逻辑，防穿墙。阶段 3 实测调参。");

            CircuitMaxFailures = file.Bind("Safety", "CircuitMaxFailures", 8,
                "A4-1 熔断：窗口内异常次数达到该值则整体降级原版，所有 hook 放行。");
            CircuitWindowSeconds = file.Bind("Safety", "CircuitWindowSeconds", 60f,
                "A4-1 熔断统计窗口（秒）。窗口过后自动恢复。");

            HudFontSize = file.Bind("StatusHud", "FontSize", 14,
                "状态徽标字号。");
            HudBackgroundAlpha = file.Bind("StatusHud", "BackgroundAlpha", 0f,
                "状态徽标背景透明度 0–1；0=纯文字无底色。");
            HudOffsetX = file.Bind("StatusHud", "OffsetX", 20f,
                "状态徽标距左下角 X 偏移（像素）。");
            HudOffsetY = file.Bind("StatusHud", "OffsetY", 20f,
                "状态徽标距左下角 Y 偏移（像素）。");
            HudAlwaysShow = file.Bind("StatusHud", "AlwaysShow", true,
                "勾选=常驻显示；取消勾选=状态变化时显示数秒后消失。");
            HudChangeVisibleSeconds = file.Bind("StatusHud", "ChangeVisibleSeconds", 3f,
                "非长显模式下，状态变化后保持可见的秒数。");
        }
    }
}
