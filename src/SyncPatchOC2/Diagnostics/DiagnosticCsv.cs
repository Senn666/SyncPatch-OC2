using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;

namespace SyncPatchOC2.Diagnostics
{
    /// <summary>
    /// B1-1/B3-1 结构化诊断 CSV：仅本地、仅事件与偏差采样，绝不记录坐标绝对值。
    /// 路径 BepInEx/diagnostics.csv。平时单行追加；内存保留全量行，超过 CsvMaxRows 时
    /// 整文件重写为最后 N 行，避免无限增长。所有 IO 异常吞掉并只警告一次，不拖垮游戏。
    /// </summary>
    internal sealed class DiagnosticCsv
    {
        private const string Header = "time,role,entity,event,residual,seq,rtt,detail";

        private readonly PluginConfig _config;
        private readonly LogRouter _log;
        private readonly object _lock = new object();
        private readonly Queue<string> _allLines = new Queue<string>();
        private readonly string _path;
        private bool _ioFailed;
        private bool _rewriteNeeded;

        public DiagnosticCsv(PluginConfig config, LogRouter log)
        {
            _config = config;
            _log = log;
            _path = Path.Combine(Paths.BepInExRootPath, "diagnostics.csv");
            _rewriteNeeded = !File.Exists(_path);
        }

        /// <summary>记一行。参数可空；字符串内部逗号会被替换为分号，避免破坏列。</summary>
        public void Append(string role, uint entityId, string eventName, float residual, uint seq, float rtt, string detail)
        {
            if (!_config.DiagnosticsEnabled.Value || !_config.CsvEnabled.Value || _ioFailed)
            {
                return;
            }
            try
            {
                string safeDetail = detail == null ? string.Empty : detail.Replace(',', ';').Replace('\n', ' ');
                string line = DateTime.Now.ToString("HH:mm:ss.fff") + "," +
                              Clean(role) + "," + entityId + "," + Clean(eventName) + "," +
                              residual.ToString("F3") + "," + seq + "," + rtt.ToString("F3") + "," + safeDetail;

                lock (_lock)
                {
                    _allLines.Enqueue(line);
                    int max = Math.Max(100, _config.CsvMaxRows.Value);
                    while (_allLines.Count > max)
                    {
                        _allLines.Dequeue();
                        _rewriteNeeded = true;
                    }

                    if (_rewriteNeeded)
                    {
                        RewriteUnsafe();
                    }
                    else
                    {
                        using (StreamWriter writer = new StreamWriter(_path, true))
                        {
                            writer.WriteLine(line);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WarnOnce(ex);
            }
        }

        public void Shutdown()
        {
            // 每行即时落盘，无需收尾 flush。
        }

        private void RewriteUnsafe()
        {
            using (StreamWriter writer = new StreamWriter(_path, false))
            {
                writer.WriteLine(Header);
                foreach (string line in _allLines)
                {
                    writer.WriteLine(line);
                }
            }
            _rewriteNeeded = false;
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            return s.Replace(',', ';').Replace('\n', ' ');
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
