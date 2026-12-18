using BepInEx.Configuration;

namespace SyncPatchOC2.Config
{
    /// <summary>
    /// 全部配置项。默认全部关闭 / 只读，符合"关闭时与原版一致"的验收标准。
    /// 注释中的方案参数对应 2026-12-18 阶段 1 定案（档位③，A1/B1/C2/D1）。
    /// </summary>
    internal sealed class PluginConfig
    {
        // A 总开关：补丁默认关闭
        public readonly ConfigEntry<bool> PatchEnabled;

        // 只读诊断：默认开启，仅本地日志，不改游戏行为
        public readonly ConfigEntry<bool> DiagnosticsEnabled;
        public readonly ConfigEntry<bool> VerboseLog;

        // B/C 握手：Example 通道 hello/ack，未就绪保持原版行为
        public readonly ConfigEntry<bool> HandshakeEnabled;
        public readonly ConfigEntry<float> HandshakeIntervalSeconds;

        // D1 软切换：偏差收敛到阈值内才通知客机停止接受纠正
        public readonly ConfigEntry<bool> SoftHandoverEnabled;
        public readonly ConfigEntry<float> ConvergeThresholdMeters;   // 约 0.2m
        public readonly ConfigEntry<float> ConvergeTimeoutSeconds;    // 超时回退原版

        // B1 物理对齐：限速 / 限距防瞬移（具体数值待阶段 3 实测调参）
        public readonly ConfigEntry<float> MaxCorrectionSpeed;
        public readonly ConfigEntry<float> MaxSnapDistanceMeters;

        public PluginConfig(ConfigFile file)
        {
            PatchEnabled = file.Bind("General", "PatchEnabled", false,
                "主开关。false=完全不改同步行为（与原版一致）。");

            DiagnosticsEnabled = file.Bind("Diagnostics", "Enabled", true,
                "只读诊断：角色 / 坐标 / 回弹事件落本地日志，不改游戏行为。");
            VerboseLog = file.Bind("Diagnostics", "VerboseLog", false,
                "输出高频调试日志（可能很大，默认关闭）。");

            HandshakeEnabled = file.Bind("Handshake", "Enabled", false,
                "Example 通道 hello/ack 握手。未就绪的客机保持原版行为。");
            HandshakeIntervalSeconds = file.Bind("Handshake", "IntervalSeconds", 1f,
                "hello/ack 心跳间隔（秒）。");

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
        }
    }
}
