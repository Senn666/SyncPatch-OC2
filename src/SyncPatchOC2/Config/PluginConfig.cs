using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx.Configuration;

namespace SyncPatchOC2.Config
{
    /// <summary>
    /// 全部配置项（中文分组）。旧版英文段/键在构造时按磁盘原文迁移取值到新键
    /// （BepInEx 把未绑定键保存为 orphan，file.Keys/TryGetEntry/Remove 都看不到它们，故直接读文件文本）；
    /// v0.1.3 分组：基础 / 诊断 / 连接 / 同步与保护 / 按需介入 / 兜底平滑 / 状态徽标。
    /// </summary>
    internal sealed class PluginConfig
    {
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
        public readonly ConfigEntry<float> TriggerWindowSeconds;
        public readonly ConfigEntry<int> TriggerMinCorrections;
        public readonly ConfigEntry<float> TriggerMinCorrectionMeters;
        public readonly ConfigEntry<float> InterventionCooldownSeconds;
        public readonly ConfigEntry<float> MinInterventionSeconds;
        public readonly ConfigEntry<float> HandoverStableSeconds;
        public readonly ConfigEntry<float> HandoverMaxCorrectionMeters;
        public readonly ConfigEntry<float> DriftHardMeters;
        public readonly ConfigEntry<float> DriftHardSeconds;
        // v0.2.0：HUD/CSV “实际效果”判定（与 vanilla_corr 写入门槛共用）
        public readonly ConfigEntry<float> EffectThresholdMeters;
        public readonly ConfigEntry<float> EffectHoldSeconds;

        // 状态徽标
        public readonly ConfigEntry<int> HudFontSize;
        public readonly ConfigEntry<float> HudBackgroundAlpha;
        public readonly ConfigEntry<float> HudOffsetX;
        public readonly ConfigEntry<float> HudOffsetY;
        public readonly ConfigEntry<bool> HudAlwaysShow;
        public readonly ConfigEntry<float> HudChangeVisibleSeconds;

        public PluginConfig(ConfigFile file)
        {
            // 确保磁盘上已有配置已读入；旧版/已废弃键在 BepInEx 中属于 orphan（file.Keys 不含），
            // 因此直接解析配置文件原文用于取值迁移。
            file.Reload();
            Dictionary<string, string> raw = ReadRawEntries(file);

            PatchEnabled = file.Bind("基础", "启用补丁", false,
                "总开关。关闭时保持原版行为、只显示左下角状态；在配置管理器（F1）中切换即时生效，直接改配置文件需重启游戏。");

            DiagnosticsEnabled = file.Bind("诊断", "启用诊断", true,
                "在本地日志记录连接、角色与异常信息，不改游戏行为。");
            VerboseLog = file.Bind("诊断", "详细日志", false,
                "输出高频调试日志，排查问题时再打开。");
            CsvEnabled = file.Bind("诊断", "输出诊断表", true,
                "在 BepInEx/diagnostics.csv 记录有作用的诊断事件与偏差采样（不记录坐标绝对值）。");
            CsvMaxRows = file.Bind("诊断", "诊断表最大行数", 5000,
                "诊断表保留的最近行数（最小 100）；超出后按整会话裁剪最旧会话，仅剩当前会话仍超时才删其最旧行（保留 session_start）。");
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
            CoordSendHz = file.Bind("连接", "坐标上报频率（Hz）", 30f,
                "v0.2.0 干预期（默认常驻）上报位置与朝向的频率（2–60，默认 30）；静默监测期不发坐标包，投掷/放置瞬间的额外上报不受此限。");

            MaxEventPoseDistanceMeters = file.Bind("同步与保护", "事件姿态最大借用距离（米）", 6f,
                "原版投掷/放置判定前临时借用客机事件瞬间姿态的最大允许距离（米，≥0.1，默认 6）；超过该值则该次不借用，保留原版输入。");
            CircuitMaxFailures = file.Bind("同步与保护", "熔断次数", 8,
                "时间窗口内异常次数达到该值，自动暂停介入并退回原版。");
            CircuitWindowSeconds = file.Bind("同步与保护", "熔断窗口（秒）", 60f,
                "异常计数的时间窗口；窗口滑过后自动恢复。");

            AlwaysOnMode = file.Bind("按需介入", "常开模式", true,
                "v0.2.0 默认开启=常驻客机权威：握手后一直保持干预、持续高频上报姿态（取消稳定交还）；仅在强制位移/熔断/关开关/断连时退出。关闭=按需模式（平时完全按原版，检测到反复回弹才临时介入，稳定即交还）。");
            HostFollowHalfLifeMs = file.Bind("按需介入", "主机跟随半衰期（毫秒）", 40f,
                "干预期主机按指数趋近跟随客机上报坐标的平滑半衰期（10–500 毫秒，默认 40）；越小跟得越紧，越大曲线越缓。");
            HostFollowMaxSpeedMps = file.Bind("按需介入", "主机跟随最高速度（米/秒）", 15f,
                "干预期主机跟随客机上报位置的最高移动/同步速度（0.5–30 米/秒，默认 15），避免位置突变被瞬间拉过去。");
            HostFollowMaxTurnDegPerSec = file.Bind("按需介入", "主机跟随转向限速（度/秒）", 1440f,
                "v0.1.6 主机跟随朝向的角速度上限（90–2880 度/秒，默认 1440），避免朝向突变在主机视角里甩头。");
            ForcedMoveJumpMeters = file.Bind("按需介入", "强制位移判定距离（米）", 3f,
                "v0.1.6 主客机检测位置瞬移的阈值（1–10 米）：相邻上报/单帧位移超过该值即判为强制位移（死亡/大炮/传送门等），按强制位移回退处理。");
            ForcedMoveHoldSeconds = file.Bind("按需介入", "强制位移回退保持（秒）", 2f,
                "v0.1.6 判定强制位移后主机撤销/客机抑制干预的时长（0.5–10 秒）；期间完全交还原版纠正，结束后重新按需触发。");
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
            EffectThresholdMeters = file.Bind("按需介入", "效果阈值（米）", 0.05f,
                "v0.2.0 判定“实际效果”的阈值（0.01–0.5 米，默认 0.05）：干预期用 主机最近下发位置与本机位置之差 × num6 估算原版本帧会施加的纠正量，达到该值才让 HUD 显示「干预中」并写 effect_start/end；同时作为 vanilla_corr 的 CSV 写入门槛。");
            EffectHoldSeconds = file.Bind("按需介入", "效果保持（秒）", 2f,
                "v0.2.0 达到一次实际效果后保持「干预中」的时长（0.5–5 秒，默认 2）：期间无新达标才回落「监测中」并写 effect_end（主机按收到客机效果位再保持同样时长）。");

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

            MigrateLegacy(file, raw);
        }

        private const char RawKeySeparator = '\u0001';

        /// <summary>读取配置文件原文的 分段+键 -> 原始值 映射（用于 orphan / 已废弃键的取值迁移）。</summary>
        private static Dictionary<string, string> ReadRawEntries(ConfigFile file)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                string path = file == null ? null : file.ConfigFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return map;
                }
                string section = string.Empty;
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    {
                        continue;
                    }
                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        section = line.Substring(1, line.Length - 2).Trim();
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    map[section + RawKeySeparator + key] = val;
                }
            }
            catch
            {
            }
            return map;
        }

        /// <summary>把旧英文配置值搬到对应中文键（仅当旧键存在于文件原文且新键不在原文中）。</summary>
        private void MigrateLegacy(ConfigFile file, Dictionary<string, string> raw)
        {
            bool changed = false;

            changed |= MigrateIfNew(raw, "General", "PatchEnabled", PatchEnabled);
            changed |= MigrateIfNew(raw, "Diagnostics", "Enabled", DiagnosticsEnabled);
            changed |= MigrateIfNew(raw, "Diagnostics", "VerboseLog", VerboseLog);
            changed |= MigrateIfNew(raw, "Diagnostics", "CsvEnabled", CsvEnabled);
            changed |= MigrateIfNew(raw, "Diagnostics", "CsvMaxRows", CsvMaxRows);
            changed |= MigrateIfNew(raw, "Probe", "Enabled", ProbeEnabled);
            changed |= MigrateIfNew(raw, "FallbackSmooth", "Enabled", FallbackSmoothEnabled);
            changed |= MigrateIfNew(raw, "FallbackSmooth", "MaxOffsetMeters", FallbackMaxOffsetMeters);
            changed |= MigrateIfNew(raw, "FallbackSmooth", "HalfLifeMs", FallbackHalfLifeMs);
            changed |= MigrateIfNew(raw, "Handshake", "IntervalSeconds", HandshakeIntervalSeconds);
            changed |= MigrateIfNew(raw, "Handshake", "TimeoutSeconds", HandshakeTimeoutSeconds);
            changed |= MigrateIfNew(raw, "Handshake", "EntityRescanSeconds", EntityRescanSeconds);
            changed |= MigrateIfNew(raw, "Coord", "SendHz", CoordSendHz);
            // v0.1.3：旧 Safety.MaxSnapDistanceMeters 语义改为事件姿态借用距离
            changed |= MigrateIfNew(raw, "Safety", "MaxSnapDistanceMeters", MaxEventPoseDistanceMeters);
            changed |= MigrateIfNew(raw, "Safety", "CircuitMaxFailures", CircuitMaxFailures);
            changed |= MigrateIfNew(raw, "Safety", "CircuitWindowSeconds", CircuitWindowSeconds);
            changed |= MigrateIfNew(raw, "StatusHud", "FontSize", HudFontSize);
            changed |= MigrateIfNew(raw, "StatusHud", "BackgroundAlpha", HudBackgroundAlpha);
            changed |= MigrateIfNew(raw, "StatusHud", "OffsetX", HudOffsetX);
            changed |= MigrateIfNew(raw, "StatusHud", "OffsetY", HudOffsetY);
            changed |= MigrateIfNew(raw, "StatusHud", "AlwaysShow", HudAlwaysShow);
            changed |= MigrateIfNew(raw, "StatusHud", "ChangeVisibleSeconds", HudChangeVisibleSeconds);
            // 已废弃不再迁移：Handover.SoftEnabled / ConvergeThresholdMeters / ConvergeTimeoutSeconds,
            // Safety.MaxCorrectionSpeed（随旧段删除）。

            // v0.1.5：事件姿态借用距离上限默认值 2.5m → 6m（仅迁移文件中仍为旧默认值 2.5 的配置）。
            // 注意：BepInEx 会把未绑定/旧键保存为 orphan，file.Keys 与 file.Remove 均看不到它们，
            // 因此迁移只看磁盘原文；旧键残留为无副作用的 orphan 行，不再尝试删除。
            string poseRaw;
            float poseVal;
            if (raw.TryGetValue("同步与保护" + RawKeySeparator + "事件姿态最大借用距离（米）", out poseRaw) &&
                float.TryParse(poseRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out poseVal) &&
                Math.Abs(poseVal - 2.5f) < 0.001f)
            {
                MaxEventPoseDistanceMeters.Value = 6f;
                changed = true;
            }

            // v0.2.0：仍为旧默认值的配置迁到新默认（用户明确改过的值保持不动）
            // 常驻客机权威（常开模式 false→true）、上报频率 10→30Hz、跟随 80ms/6mps/720dps → 40ms/15mps/1440dps
            changed |= MigrateOldDefaultBool(raw, "按需介入", "常开模式", false, true, AlwaysOnMode);
            changed |= MigrateOldDefaultFloat(raw, "连接", "坐标上报频率（Hz）", 10f, 30f, CoordSendHz);
            changed |= MigrateOldDefaultFloat(raw, "按需介入", "主机跟随半衰期（毫秒）", 80f, 40f, HostFollowHalfLifeMs);
            changed |= MigrateOldDefaultFloat(raw, "按需介入", "主机跟随最高速度（米/秒）", 6f, 15f, HostFollowMaxSpeedMps);
            changed |= MigrateOldDefaultFloat(raw, "按需介入", "主机跟随转向限速（度/秒）", 720f, 1440f, HostFollowMaxTurnDegPerSec);

            if (changed)
            {
                file.Save();
            }
        }

        private static bool MigrateOldDefaultFloat(Dictionary<string, string> raw, string section, string key,
            float oldDefault, float newDefault, ConfigEntry<float> entry)
        {
            string rawValue;
            if (!raw.TryGetValue(section + RawKeySeparator + key, out rawValue))
            {
                return false;
            }
            float v;
            if (!float.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ||
                Math.Abs(v - oldDefault) > 0.001f)
            {
                return false;
            }
            if (Math.Abs(entry.Value - newDefault) < 0.001f)
            {
                return false;
            }
            entry.Value = newDefault;
            return true;
        }

        private static bool MigrateOldDefaultBool(Dictionary<string, string> raw, string section, string key,
            bool oldDefault, bool newDefault, ConfigEntry<bool> entry)
        {
            string rawValue;
            if (!raw.TryGetValue(section + RawKeySeparator + key, out rawValue))
            {
                return false;
            }
            bool v;
            if (!bool.TryParse(rawValue, out v) || v != oldDefault || entry.Value == newDefault)
            {
                return false;
            }
            entry.Value = newDefault;
            return true;
        }

        private static bool MigrateIfNew<T>(Dictionary<string, string> raw, string oldSection, string oldKey,
            ConfigEntry<T> entry)
        {
            string rawValue;
            if (!raw.TryGetValue(oldSection + RawKeySeparator + oldKey, out rawValue))
            {
                return false;
            }
            if (raw.ContainsKey(entry.Definition.Section + RawKeySeparator + entry.Definition.Key))
            {
                return false;
            }
            T parsed;
            if (!TryParseRawValue(rawValue, out parsed))
            {
                return false;
            }
            entry.Value = parsed;
            return true;
        }

        private static bool TryParseRawValue<T>(string rawValue, out T value)
        {
            value = default(T);
            object boxed;
            if (typeof(T) == typeof(bool))
            {
                bool b;
                if (!bool.TryParse(rawValue, out b))
                {
                    return false;
                }
                boxed = b;
            }
            else if (typeof(T) == typeof(int))
            {
                int i;
                if (!int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out i))
                {
                    return false;
                }
                boxed = i;
            }
            else if (typeof(T) == typeof(float))
            {
                float f;
                if (!float.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                {
                    return false;
                }
                boxed = f;
            }
            else
            {
                return false;
            }
            value = (T)boxed;
            return true;
        }
    }
}
