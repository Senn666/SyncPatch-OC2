using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;

namespace SyncPatchOC2.Diagnostics
{
    /// <summary>
    /// v0.2.0 结构化诊断 CSV（仅本地、仅“有作用”的数据；不记录坐标绝对值）：
    /// 路径 BepInEx/diagnostics.csv，单文件持续追加（不归档、不产生第二个 CSV）。
    /// 列：time,sid,ver,role,entity,event,value,seq,rtt,detail
    /// - time：yyyy-MM-dd HH:mm:ss.fff；sid：日期-当日序号（如 20261224-01）；ver：插件版本（每行）
    /// - value：该行主数值（米，语义按事件表）；无值数值列统一写 -1
    /// - detail：严格 k=v;k=v（值内的 , ; = 在写入前替换为 '_'）
    /// 每次启动写一行 session_start（角色/本地实体 + 关键参数快照），正常退出写 session_end。
    /// 超“诊断表最大行数”时先整段删最旧会话；仅剩当前会话仍超时才删当前会话最旧行（保留 session_start）。
    /// 旧 8 列文件（time,role,entity,event,residual,seq,rtt,detail）启动时就地升级为新 10 列（sid=-1, ver=legacy）。
    /// </summary>
    internal sealed class DiagnosticCsv
    {
        private const string Header = "time,sid,ver,role,entity,event,value,seq,rtt,detail";
        private const string LegacyHeader = "time,role,entity,event,residual,seq,rtt,detail";

        private sealed class Block
        {
            public string Sid;
            public readonly List<string> Lines = new List<string>();
        }

        private readonly PluginConfig _config;
        private readonly LogRouter _log;
        private readonly object _lock = new object();
        private readonly string _path;
        private readonly List<Block> _blocks = new List<Block>();
        private Block _currentBlock;
        private int _totalRows;
        private bool _loaded;
        private bool _rewriteNeeded;
        private bool _ioFailed;
        private bool _started;
        private string _sid;
        private string _sessionRole = "unknown";
        private uint _sessionEntity;

        public DiagnosticCsv(PluginConfig config, LogRouter log)
        {
            _config = config;
            _log = log;
            _path = Path.Combine(Paths.BepInExRootPath, "diagnostics.csv");
        }

        /// <summary>
        /// 每次启动写一行 session_start（role=本机角色、entity=本地实体或 -1、detail=关键参数快照）。
        /// 幂等：仅首次调用生效；CSV 未启用/写失败时静默跳过。
        /// </summary>
        public void EnsureSessionStarted(string role, uint localEntityId)
        {
            try
            {
                if (!CanWrite())
                {
                    return;
                }
                lock (_lock)
                {
                    if (_started)
                    {
                        return;
                    }
                    EnsureSessionStartedUnsafe(role, localEntityId);
                }
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
            }
        }

        /// <summary>记一行。entityId/value/seq/rtt 传 -1 表示不适用；detail 为 k=v;k=v（或空）。</summary>
        public void Append(string role, long entityId, string eventName, float value, long seq, float rtt, string detail)
        {
            try
            {
                if (!CanWrite())
                {
                    return;
                }
                lock (_lock)
                {
                    EnsureLoadedUnsafe();
                    if (!_started)
                    {
                        uint sessionEntity = role == "client" && entityId > 0 ? (uint)entityId : 0u;
                        EnsureSessionStartedUnsafe(role, sessionEntity);
                    }
                    if (_ioFailed)
                    {
                        return;
                    }
                    string line = BuildRow(DateTime.Now, _sid, role, entityId, eventName, value, seq, rtt, detail);
                    AppendRowUnsafe(line);
                }
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
            }
        }

        /// <summary>正常退出：补 session_end（reason=quit）；若未曾写过会话头则先补 session_start。</summary>
        public void Shutdown()
        {
            try
            {
                if (!CanWrite())
                {
                    return;
                }
                lock (_lock)
                {
                    EnsureLoadedUnsafe();
                    if (!_started)
                    {
                        EnsureSessionStartedUnsafe(_sessionRole, 0u);
                    }
                    if (_ioFailed)
                    {
                        return;
                    }
                    string role = string.IsNullOrEmpty(_sessionRole) ? "unknown" : _sessionRole;
                    long entity = _sessionEntity == 0 ? -1 : (long)_sessionEntity;
                    string line = BuildRow(DateTime.Now, _sid, role, entity, "session_end", -1f, -1, -1f, "reason=quit");
                    AppendRowUnsafe(line);
                }
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
            }
        }

        private bool CanWrite()
        {
            return _config != null && _config.DiagnosticsEnabled.Value && _config.CsvEnabled.Value && !_ioFailed;
        }

        // ===== 内部（调用方需持有 _lock） =====

        private void EnsureLoadedUnsafe()
        {
            if (_loaded)
            {
                return;
            }
            _loaded = true;
            string[] lines = null;
            try
            {
                if (File.Exists(_path))
                {
                    lines = File.ReadAllLines(_path);
                }
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
                return;
            }
            if (lines == null || lines.Length == 0)
            {
                _rewriteNeeded = true;
                return;
            }
            string first = lines[0].Trim();
            if (first == Header)
            {
                for (int i = 1; i < lines.Length; i++)
                {
                    AddParsedLineUnsafe(lines[i]);
                }
                return;
            }
            // 旧 8 列（或无法识别表头）：逐行升级为新 10 列，并整文件重写
            bool legacy = first == LegacyHeader;
            int start = legacy ? 1 : 0;
            for (int i = start; i < lines.Length; i++)
            {
                string converted = MigrateLegacyLine(lines[i]);
                if (converted != null)
                {
                    AddParsedLineUnsafe(converted);
                }
            }
            _rewriteNeeded = true;
            if (!legacy && _log != null)
            {
                _log.Warn("诊断 CSV 表头无法识别，已按旧格式尝试转换并重写为 v0.2.0 新表头");
            }
        }

        private void AddParsedLineUnsafe(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }
            string[] parts = line.Split(',');
            string ev = parts.Length > 5 ? parts[5] : "";
            if (ev == "session_start")
            {
                Block nb = new Block();
                nb.Sid = parts.Length > 1 ? parts[1] : null;
                _blocks.Add(nb);
                _currentBlock = nb;
            }
            else if (_currentBlock == null)
            {
                _currentBlock = new Block();
                _blocks.Add(_currentBlock);
            }
            _currentBlock.Lines.Add(line);
            _totalRows++;
        }

        private void EnsureSessionStartedUnsafe(string role, uint localEntityId)
        {
            if (_started)
            {
                return;
            }
            EnsureLoadedUnsafe();
            if (_ioFailed)
            {
                return;
            }
            string safeRole = string.IsNullOrEmpty(role) ? "unknown" : role;
            string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            int next = 1;
            for (int i = 0; i < _blocks.Count; i++)
            {
                string s = _blocks[i].Sid;
                if (s == null || !s.StartsWith(today + "-", StringComparison.Ordinal))
                {
                    continue;
                }
                int n;
                if (int.TryParse(s.Substring(today.Length + 1), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out n) && n >= next)
                {
                    next = n + 1;
                }
            }
            _sid = today + "-" + next.ToString("D2", CultureInfo.InvariantCulture);
            _sessionRole = safeRole;
            _sessionEntity = localEntityId;
            _started = true;

            Block nb2 = new Block();
            nb2.Sid = _sid;
            _blocks.Add(nb2);
            _currentBlock = nb2;
            string line = BuildRow(DateTime.Now, _sid, safeRole,
                localEntityId == 0 ? -1 : (long)localEntityId, "session_start", -1f, -1, -1f,
                BuildSessionDetail());
            AppendRowUnsafe(line);
        }

        private void AppendRowUnsafe(string line)
        {
            if (_currentBlock == null)
            {
                _currentBlock = new Block();
                _blocks.Add(_currentBlock);
            }
            _currentBlock.Lines.Add(line);
            _totalRows++;

            if (!_rewriteNeeded)
            {
                try
                {
                    using (StreamWriter writer = new StreamWriter(_path, true))
                    {
                        writer.WriteLine(line);
                    }
                }
                catch (Exception ex)
                {
                    WarnOnce(ex);
                    return;
                }
            }

            if (_totalRows > MaxRows())
            {
                TrimUnsafe();
            }
            if (_rewriteNeeded)
            {
                RewriteAllUnsafe();
            }
        }

        private int MaxRows()
        {
            return Math.Max(100, _config.CsvMaxRows.Value);
        }

        /// <summary>整会话裁剪：先删最旧会话；仅剩当前会话仍超时才删其最旧行（保留 session_start）。</summary>
        private void TrimUnsafe()
        {
            int max = MaxRows();
            bool trimmed = false;
            while (_totalRows > max && _blocks.Count > 1)
            {
                Block oldest = _blocks[0];
                _blocks.RemoveAt(0);
                _totalRows -= oldest.Lines.Count;
                trimmed = true;
            }
            if (_totalRows > max && _blocks.Count == 1)
            {
                Block cur = _blocks[0];
                int keepStart = cur.Lines.Count > 0 && GetEventField(cur.Lines[0]) == "session_start" ? 1 : 0;
                int removable = cur.Lines.Count - keepStart;
                int removeCount = Math.Min(_totalRows - max, removable);
                if (removeCount > 0)
                {
                    cur.Lines.RemoveRange(keepStart, removeCount);
                    _totalRows -= removeCount;
                    trimmed = true;
                }
            }
            // 让 _currentBlock 始终指向最后一块（当前会话）
            _currentBlock = _blocks.Count > 0 ? _blocks[_blocks.Count - 1] : null;
            if (trimmed)
            {
                _rewriteNeeded = true;
            }
        }

        private void RewriteAllUnsafe()
        {
            try
            {
                using (StreamWriter writer = new StreamWriter(_path, false))
                {
                    writer.WriteLine(Header);
                    for (int i = 0; i < _blocks.Count; i++)
                    {
                        List<string> lines = _blocks[i].Lines;
                        for (int j = 0; j < lines.Count; j++)
                        {
                            writer.WriteLine(lines[j]);
                        }
                    }
                }
                _rewriteNeeded = false;
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
            }
        }

        private string BuildSessionDetail()
        {
            string mode = _config.AlwaysOnMode.Value ? "always" : "ondemand";
            return "proto=" + SyncMessage.ProtocolVersion +
                   ";send_hz=" + Fmt(_config.CoordSendHz.Value, "F0", 2f, 60f) +
                   ";mode=" + mode +
                   ";effect_thr=" + Fmt(_config.EffectThresholdMeters.Value, "F3", 0.01f, 0.5f) +
                   ";effect_hold=" + Fmt(_config.EffectHoldSeconds.Value, "F1", 0.5f, 5f) +
                   ";follow_half_ms=" + Fmt(_config.HostFollowHalfLifeMs.Value, "F0", 10f, 500f) +
                   ";follow_max_mps=" + Fmt(_config.HostFollowMaxSpeedMps.Value, "F1", 0.5f, 30f) +
                   ";turn_dps=" + Fmt(_config.HostFollowMaxTurnDegPerSec.Value, "F0", 90f, 2880f) +
                   ";patch=" + (_config.PatchEnabled.Value ? "1" : "0") +
                   ";diag=" + (_config.DiagnosticsEnabled.Value ? "1" : "0") +
                   ";probe=" + (_config.ProbeEnabled.Value ? "1" : "0");
        }

        private static string Fmt(float value, string format, float min, float max)
        {
            float clamped = value < min ? min : (value > max ? max : value);
            return clamped.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string BuildRow(DateTime now, string sid, string role, long entityId, string eventName,
                                       float value, long seq, float rtt, string detail)
        {
            StringBuilder sb = new StringBuilder(128);
            sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            sb.Append(',').Append(CleanToken(sid));
            sb.Append(',').Append(PluginInfo.Version);
            sb.Append(',').Append(CleanToken(role));
            sb.Append(',').Append(entityId < 0 ? "-1" : entityId.ToString(CultureInfo.InvariantCulture));
            sb.Append(',').Append(CleanToken(eventName));
            sb.Append(',').Append(value < 0f ? "-1" : value.ToString("F3", CultureInfo.InvariantCulture));
            sb.Append(',').Append(seq < 0 ? "-1" : seq.ToString(CultureInfo.InvariantCulture));
            sb.Append(',').Append(rtt < 0f ? "-1" : rtt.ToString("F3", CultureInfo.InvariantCulture));
            sb.Append(',').Append(SanitizeDetail(detail));
            return sb.ToString();
        }

        /// <summary>旧 8 列行 → 新 10 列：time 原样保留（无日期）、sid=-1、ver=legacy、residual→value（按事件判定）。</summary>
        private static string MigrateLegacyLine(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return null;
            }
            string[] p = line.Split(',');
            if (p.Length < 8)
            {
                return null;
            }
            string time = p[0].Trim();
            string role = p[1].Trim();
            string entity = p[2].Trim();
            string ev = p[3].Trim();
            string residual = p[4].Trim();
            string seq = p[5].Trim();
            string rtt = p[6].Trim();
            string detail = p.Length > 7 ? string.Join(",", p, 7, p.Length - 7) : string.Empty;

            string value;
            if (ev == "residual" || ev == "vanilla_corr" || ev == "drift_revoke" ||
                (ev == "intervene_start" && role == "host"))
            {
                value = residual;
            }
            else
            {
                value = "-1";
            }
            string newEntity = entity == "0" ? "-1" : entity;
            string newSeq = seq == "0" ? "-1" : seq;
            float rttVal;
            string newRtt = float.TryParse(rtt, NumberStyles.Float, CultureInfo.InvariantCulture, out rttVal) && rttVal > 0f
                ? rtt
                : "-1";
            StringBuilder sb = new StringBuilder(128);
            sb.Append(time).Append(",-1,legacy,").Append(CleanToken(role)).Append(',').Append(newEntity)
              .Append(',').Append(CleanToken(ev)).Append(',').Append(value).Append(',').Append(newSeq)
              .Append(',').Append(newRtt).Append(',').Append(SanitizeDetail(detail));
            return sb.ToString();
        }

        private static string GetEventField(string line)
        {
            string[] p = line.Split(',');
            return p.Length > 5 ? p[5] : "";
        }

        private static string CleanToken(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            return s.Replace(',', '_').Replace(';', '_').Replace('\n', ' ').Replace('\r', ' ');
        }

        /// <summary>detail 规范为严格 k=v;k=v：替换值内 , ; = 与换行，丢弃空/畸形片段。</summary>
        private static string SanitizeDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail))
            {
                return string.Empty;
            }
            string[] tokens = detail.Replace('\n', ' ').Replace('\r', ' ').Split(';');
            StringBuilder sb = new StringBuilder(detail.Length + 8);
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                if (token.Length == 0)
                {
                    continue;
                }
                int eq = token.IndexOf('=');
                string key;
                string val;
                if (eq > 0)
                {
                    key = token.Substring(0, eq).Trim();
                    val = token.Substring(eq + 1).Trim();
                }
                else
                {
                    key = "raw";
                    val = token;
                }
                key = key.Replace(',', '_').Replace('=', '_').Replace(';', '_');
                val = val.Replace(',', '_').Replace('=', '_').Replace(';', '_');
                if (key.Length == 0)
                {
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append(';');
                }
                sb.Append(key).Append('=').Append(val);
            }
            return sb.ToString();
        }

        private void WarnOnce(Exception ex)
        {
            if (_ioFailed)
            {
                return;
            }
            _ioFailed = true;
            if (_log != null)
            {
                _log.Warn("诊断 CSV 写入失败，已停止 CSV 记录（不影响游戏）：" + ex.GetType().Name + " " + ex.Message);
            }
        }
    }
}
