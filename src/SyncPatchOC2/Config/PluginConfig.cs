using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace SyncPatchOC2.Config
{
    /// <summary>
    /// 全部配置项（中文分组）。旧版英文段/键在构造时自动迁移到新键并移除；
    /// v0.1.3 分组：基础 / 诊断 / 连接 / 同步与保护 / 按需介入 / 兜底平滑 / 状态徽标。
    /// </summary>
    internal sealed class PluginConfig
    {
        private static readonly string[] LegacySections =
        {
            "General", "Diagnostics", "Handshake", "Coord",
            "Handover", "Safety", "Probe", "FallbackSmooth", "StatusHud"
        };

        // 总开关：默认关闭
        public readonly ConfigEntry<bool> PatchEnabled;

        // 本地诊断（只读）
        public readonly ConfigEntry<bool> DiagnosticsEnabled;
        public readonly ConfigEntry<bool> VerboseLog;
        public readonly ConfigEntry<bool> CsvEnabled;
        public readonly ConfigEntry<int> CsvMaxRows;

        // 只读交互延迟探针
        public readonly ConfigEntry<bool> ProbeEnabled;

        // 降级兜底表现层平滑（默认关闭）
        public readonly ConfigEntry<bool> FallbackSmoothEnabled;
        public readonly ConfigEntry<float> FallbackMaxOffsetMeters;
        public readonly ConfigEntry<float> FallbackHalfLifeMs;

        // 连接：握手 / 心跳 / 实体重识别
        public readonly ConfigEntry<float> HandshakeIntervalSeconds;
        public readonly ConfigEntry<float> HandshakeTimeoutSeconds;
        public readonly ConfigEntry<float> EntityRescanSeconds;

        // 干预期坐标与朝向上报频率
        public readonly ConfigEntry<float> CoordSendHz;

        // 同步与保护：事件姿态借用距离上限 + 异常熔断
        public readonly ConfigEntry<float> MaxEventPoseDistanceMeters;
        public readonly ConfigEntry<int> CircuitMaxFailures;
        public readonly ConfigEntry<float> CircuitWindowSeconds;

        // 按需介入（v0.1.3）
        public readonly ConfigEntry<bool> AlwaysOnMode;
        public readonly ConfigEntry<float> HostFollowHalfLifeMs;
        public readonly ConfigEntry<float> HostFollowMaxSpeedMps;
        public readonly ConfigEntry<float> HostFollowMaxTurnDegPerSec;
        public readonly ConfigEntry<float> ForcedMoveJumpMeters;
        public readonly ConfigEntry<float> ForcedMoveHoldSeconds;
        public readonly ConfigEntry<bool> HostWalkCatchUpEnabled;
        public readonly ConfigEntry<float> HostWalkCatchUpMaxDistanceMeters;
        public readonly ConfigEntry<float> HostWalkCatchUpStopMeters;
        public readonly ConfigEntry<float> TriggerWindowSeconds;
        public readonly ConfigEntry<int> TriggerMinCorrections;
        public readonly ConfigEntry<float> TriggerMinCorrectionMeters;
        public readonly ConfigEntry<float> InterventionCooldownSeconds;
        public readonly ConfigEntry<float> MinInterventionSeconds;
        public readonly ConfigEntry<float> HandoverStableSeconds;
        public readonly ConfigEntry<float> HandoverMaxCorrectionMeters;
        public readonly ConfigEntry<float> DriftHardMeters;
        public readonly ConfigEntry<float> DriftHardSeconds;

        // 状态徽标
        public readonly ConfigEntry<int> HudFontSize;
        public readonly ConfigEntry<float> HudBackgroundAlpha;
        public readonly ConfigEntry<float> HudOffsetX;
        public readonly ConfigEntry<float> HudOffsetY;
        public readonly ConfigEntry<bool> HudAlwaysShow;
        public readonly ConfigEntry<float> HudChangeVisibleSeconds;

        public PluginConfig(ConfigFile file)
        {
            // 确保磁盘上已有配置已读入，否则 file.Keys 为空会导致旧键迁移/清理整体失效。
            file.Reload();
            List<ConfigDefinition> existingBefore = new List<ConfigDefinition>(file.Keys);

            PatchEnabled = file.Bind("基础", "启用补丁", false,
                "总开关。关闭时保持原版行为、只显示左下角状态；在配置管理器（F1）中切换即时生效，直接改配置文件需重启游戏。");

            DiagnosticsEnabled = file.Bind("诊断", "启用诊断", true,
                "在本地日志记录连接、角色与异常信息，不改游戏行为。");
            VerboseLog = file.Bind("诊断", "详细日志", false,
                "输出高频调试日志，排查问题时再打开。");
            CsvEnabled = file.Bind("诊断", "输出诊断表", true,
                "在 BepInEx/diagnostics.csv 记录诊断事件与偏差采样（不记录坐标绝对值）。");
            CsvMaxRows = file.Bind("诊断", "诊断表最大行数", 5000,
                "诊断表保留的最近行数（最小 100），超出后重写为最近的这些行，避免文件无限增大。");
            ProbeEnabled = file.Bind("诊断", "交互延迟探针", true,
                "只读统计按键到操作生效的耗时并写入诊断表，不改游戏行为。");

            FallbackSmoothEnabled = file.Bind("兜底平滑", "启用兜底平滑", false,
                "仅在客机未处于干预期或已降级时，临时在画面上平滑回弹；不写物理与位置数据，主机不启用。");
            FallbackMaxOffsetMeters = file.Bind("兜底平滑", "最大视觉偏移（米）", 0.38f,
                "兜底平滑允许的最大画面偏移（0.05–0.65）。");
            FallbackHalfLifeMs = file.Bind("兜底平滑", "偏移半衰期（毫秒）", 36f,
                "兜底偏移回正的快慢，数值越小恢复越快（下限 5）。");

            HandshakeIntervalSeconds = file.Bind("连接", "心跳间隔（秒）", 1f,
                "握手与心跳的发送间隔。");
            HandshakeTimeoutSeconds = file.Bind("连接", "心跳超时（秒）", 3f,
                "超过该时间没收到心跳，判定连接中断并退回原版行为。");
            EntityRescanSeconds = file.Bind("连接", "实体重识别间隔（秒）", 1f,
                "重新识别本地厨师实体的间隔；换关或换房后会自动重置连接状态。");
            CoordSendHz = file.Bind("连接", "坐标上报频率（Hz）", 10f,
                "干预期间上报位置与朝向的频率（2–30）；未处于干预期时不发送坐标包，投掷/放置瞬间的额外上报不受此限。");

            MaxEventPoseDistanceMeters = file.Bind("同步与保护", "事件姿态最大借用距离（米）", 6f,
                "原版投掷/放置判定前临时借用客机事件瞬间姿态的最大允许距离（米，≥0.1，默认 6）；超过该值则该次不借用，保留原版输入。");
            CircuitMaxFailures = file.Bind("同步与保护", "熔断次数", 8,
                "时间窗口内异常次数达到该值，自动暂停介入并退回原版。");
            CircuitWindowSeconds = file.Bind("同步与保护", "熔断窗口（秒）", 60f,
                "异常计数的时间窗口；窗口滑过后自动恢复。");

            AlwaysOnMode = file.Bind("按需介入", "常开模式", false,
                "默认关闭=按需模式（平时完全按原版运行，检测到反复回弹才临时介入，稳定即交还）；开启=握手后一直保持干预（用于对照与验证曲线），发生漂移撤销后冷却结束会自动重新介入。");
            HostFollowHalfLifeMs = file.Bind("按需介入", "主机跟随半衰期（毫秒）", 80f,
                "干预期主机按指数趋近跟随客机上报坐标的平滑半衰期（10–500 毫秒）；越小跟得越紧，越大曲线越缓。");
            HostFollowMaxSpeedMps = file.Bind("按需介入", "主机跟随最高速度（米/秒）", 6f,
                "干预期主机跟随客机上报位置的最高移动速度（0.5–20 米/秒），避免位置突变被瞬间拉过去。");
            HostFollowMaxTurnDegPerSec = file.Bind("按需介入", "主机跟随转向限速（度/秒）", 720f,
                "v0.1.6 主机跟随朝向的角速度上限（90–1440 度/秒），避免朝向突变在主机视角里甩头。");
            ForcedMoveJumpMeters = file.Bind("按需介入", "强制位移判定距离（米）", 3f,
                "v0.1.6 主客机检测位置瞬移的阈值（1–10 米）：相邻上报/单帧位移超过该值即判为强制位移（死亡/大炮/传送门等），按强制位移回退处理。");
            ForcedMoveHoldSeconds = file.Bind("按需介入", "强制位移回退保持（秒）", 2f,
                "v0.1.6 判定强制位移后主机撤销/客机抑制干预的时长（0.5–10 秒）；期间完全交还原版纠正，结束后重新按需触发。");
            HostWalkCatchUpEnabled = file.Bind("按需介入", "主机副本追走（实验）", true,
                "v0.1.6 客机空闲且主机副本落后超过停止距离时，用地面网格规划路径并向主机发送合成移动轴，让原版模拟把主机副本沿可行走地面走过来（仅干预期、仅客机侧生效；无网格或异常时自动跳过）。");
            HostWalkCatchUpMaxDistanceMeters = file.Bind("按需介入", "追走最大距离（米）", 8f,
                "v0.1.6 主机副本落后超过该水平距离（2–20 米）时不再追走，交给平滑跟随与看门狗处理。");
            HostWalkCatchUpStopMeters = file.Bind("按需介入", "追走停止距离（米）", 0.45f,
                "v0.1.6 主机副本追到该水平距离以内（0.15–2 米）即停止追走并发送零轴输入。");
            TriggerWindowSeconds = file.Bind("按需介入", "触发窗口（秒）", 2f,
                "按需模式统计纠偏次数的滑动时间窗口。");
            TriggerMinCorrections = file.Bind("按需介入", "触发次数", 3,
                "按需模式在窗口内达到多少次达到阈值的纠偏后开始干预。");
            TriggerMinCorrectionMeters = file.Bind("按需介入", "单次纠偏阈值（米）", 0.25f,
                "按需模式只统计单次纠偏距离不小于该值的纠偏事件。");
            InterventionCooldownSeconds = file.Bind("按需介入", "触发冷却（秒）", 5f,
                "交还或撤销后，多长时间内不重新触发干预。");
            MinInterventionSeconds = file.Bind("按需介入", "最短介入（秒）", 3f,
                "按需模式一次干预至少持续的时间，避免刚进入就交还。");
            HandoverStableSeconds = file.Bind("按需介入", "交还稳定时长（秒）", 2f,
                "按需模式中，纠偏量连续不超过\"交还纠偏阈值\"达到该时长才交还原版。");
            HandoverMaxCorrectionMeters = file.Bind("按需介入", "交还纠偏阈值（米）", 0.15f,
                "按需模式中，原版若未被跳过会产生的纠偏量不超过该值才计入交还稳定时长。");
            DriftHardMeters = file.Bind("按需介入", "漂移硬上限（米）", 1.5f,
                "主机看门狗：主机模拟与客机上报位置相差超过该值并持续达到\"漂移超限时长\"则撤销干预（仅在残余偏差极大且长时间不回落时兜底，正常停步滞后不会触发）。");
            DriftHardSeconds = file.Bind("按需介入", "漂移超限时长（秒）", 3f,
                "超过漂移硬上限需持续的时长，之后撤销干预并通知客机恢复原版纠正。");

            HudFontSize = file.Bind("状态徽标", "字体大小", 14,
                "左下角状态文字的字号。");
            HudBackgroundAlpha = file.Bind("状态徽标", "背景透明度", 0f,
                "状态文字底色透明度 0–1；0 为纯文字无底色。");
            HudOffsetX = file.Bind("状态徽标", "水平偏移（像素）", 20f,
                "状态文字距离屏幕左边的偏移。");
            HudOffsetY = file.Bind("状态徽标", "垂直偏移（像素）", 20f,
                "状态文字距离屏幕底边的偏移。");
            HudAlwaysShow = file.Bind("状态徽标", "始终显示", true,
                "勾选时常驻显示；取消勾选时仅在状态变化后显示数秒。");
            HudChangeVisibleSeconds = file.Bind("状态徽标", "状态变化显示秒数", 3f,
                "未勾选「始终显示」时，状态变化后保持可见的秒数。");

            MigrateLegacy(file, existingBefore);
        }

        /// <summary>把旧英文配置值搬到对应中文键（仅当新键尚不存在），随后移除旧段。</summary>
        private void MigrateLegacy(ConfigFile file, List<ConfigDefinition> existingBefore)
        {
            bool changed = false;

            changed |= MigrateIfNew(file, existingBefore, "General", "PatchEnabled", PatchEnabled);
            changed |= MigrateIfNew(file, existingBefore, "Diagnostics", "Enabled", DiagnosticsEnabled);
            changed |= MigrateIfNew(file, existingBefore, "Diagnostics", "VerboseLog", VerboseLog);
            changed |= MigrateIfNew(file, existingBefore, "Diagnostics", "CsvEnabled", CsvEnabled);
            changed |= MigrateIfNew(file, existingBefore, "Diagnostics", "CsvMaxRows", CsvMaxRows);
            changed |= MigrateIfNew(file, existingBefore, "Probe", "Enabled", ProbeEnabled);
            changed |= MigrateIfNew(file, existingBefore, "FallbackSmooth", "Enabled", FallbackSmoothEnabled);
            changed |= MigrateIfNew(file, existingBefore, "FallbackSmooth", "MaxOffsetMeters", FallbackMaxOffsetMeters);
            changed |= MigrateIfNew(file, existingBefore, "FallbackSmooth", "HalfLifeMs", FallbackHalfLifeMs);
            changed |= MigrateIfNew(file, existingBefore, "Handshake", "IntervalSeconds", HandshakeIntervalSeconds);
            changed |= MigrateIfNew(file, existingBefore, "Handshake", "TimeoutSeconds", HandshakeTimeoutSeconds);
            changed |= MigrateIfNew(file, existingBefore, "Handshake", "EntityRescanSeconds", EntityRescanSeconds);
            changed |= MigrateIfNew(file, existingBefore, "Coord", "SendHz", CoordSendHz);
            // v0.1.3：旧 Safety.MaxSnapDistanceMeters 语义改为事件姿态借用距离
            changed |= MigrateIfNew(file, existingBefore, "Safety", "MaxSnapDistanceMeters", MaxEventPoseDistanceMeters);
            changed |= MigrateIfNew(file, existingBefore, "Safety", "CircuitMaxFailures", CircuitMaxFailures);
            changed |= MigrateIfNew(file, existingBefore, "Safety", "CircuitWindowSeconds", CircuitWindowSeconds);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "FontSize", HudFontSize);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "BackgroundAlpha", HudBackgroundAlpha);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "OffsetX", HudOffsetX);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "OffsetY", HudOffsetY);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "AlwaysShow", HudAlwaysShow);
            changed |= MigrateIfNew(file, existingBefore, "StatusHud", "ChangeVisibleSeconds", HudChangeVisibleSeconds);
            // 已废弃不再迁移：Handover.SoftEnabled / ConvergeThresholdMeters / ConvergeTimeoutSeconds,
            // Safety.MaxCorrectionSpeed（随旧段删除）。

            // 清理 v0.1.3 前未发布的中文配置页遗留项（旧中文键不再绑定）
            changed |= RemoveIfPresent(file, existingBefore, "同步与保护", "启用软切换");
            changed |= RemoveIfPresent(file, existingBefore, "同步与保护", "收敛阈值（米）");
            changed |= RemoveIfPresent(file, existingBefore, "同步与保护", "收敛超时（秒）");
            changed |= RemoveIfPresent(file, existingBefore, "同步与保护", "最大修正速度（米/秒）");
            changed |= RemoveIfPresent(file, existingBefore, "同步与保护", "最大对齐距离（米）");

            // v0.1.4：看门狗仅保留极宽硬上限兜底，移除静止漂移判据
            changed |= RemoveIfPresent(file, existingBefore, "按需介入", "静止漂移阈值（米）");
            changed |= RemoveIfPresent(file, existingBefore, "按需介入", "漂移持续时间（秒）");

            // v0.1.5：事件姿态借用距离上限默认值 2.5m → 6m（仅迁移仍为旧默认值的配置）
            if (existingBefore.Contains(MaxEventPoseDistanceMeters.Definition) &&
                Math.Abs(MaxEventPoseDistanceMeters.Value - 2.5f) < 0.001f)
            {
                MaxEventPoseDistanceMeters.Value = 6f;
                changed = true;
            }

            for (int i = 0; i < existingBefore.Count; i++)
            {
                if (IsLegacySection(existingBefore[i].Section))
                {
                    changed |= file.Remove(existingBefore[i]);
                }
            }

            if (changed)
            {
                file.Save();
            }
        }

        private static bool MigrateIfNew<T>(ConfigFile file, List<ConfigDefinition> existingBefore,
            string oldSection, string oldKey, ConfigEntry<T> entry)
        {
            if (existingBefore.Contains(entry.Definition))
            {
                return false;
            }
            ConfigEntry<T> oldEntry;
            if (!file.TryGetEntry<T>(oldSection, oldKey, out oldEntry))
            {
                return false;
            }
            entry.Value = oldEntry.Value;
            return true;
        }

        private static bool RemoveIfPresent(ConfigFile file, List<ConfigDefinition> existingBefore,
            string section, string key)
        {
            ConfigDefinition def = new ConfigDefinition(section, key);
            if (!existingBefore.Contains(def))
            {
                return false;
            }
            return file.Remove(def);
        }

        private static bool IsLegacySection(string section)
        {
            for (int i = 0; i < LegacySections.Length; i++)
            {
                if (LegacySections[i] == section)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
