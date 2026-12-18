using System;
using System.Collections.Generic;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;
using UnityEngine;

namespace SyncPatchOC2.Safety
{
    /// <summary>
    /// A4-1 错误计数熔断：窗口内异常次数达到阈值即整体降级原版，所有 hook 放行。
    /// 窗口滑过后自动恢复（计数按时间戳裁剪）。不抛异常、只记录，安全兜底。
    /// </summary>
    internal sealed class CircuitBreaker
    {
        private readonly PluginConfig _config;
        private readonly LogRouter _log;
        private readonly Queue<float> _failures = new Queue<float>();
        private bool _tripped;
        private bool _notified;

        public CircuitBreaker(PluginConfig config, LogRouter log)
        {
            _config = config;
            _log = log;
        }

        /// <summary>熔断是否开启（开启时所有行为改动必须让路给原版）。</summary>
        public bool IsTripped
        {
            get
            {
                Prune();
                return _tripped;
            }
        }

        /// <summary>记录一次异常。只有补丁开启时调用，关闭时的异常不计入。</summary>
        public void Record(string source, Exception ex)
        {
            try
            {
                float now = Time.unscaledTime;
                Prune();
                _failures.Enqueue(now);

                int limit = Math.Max(1, _config.CircuitMaxFailures.Value);
                if (!_tripped && _failures.Count >= limit)
                {
                    _tripped = true;
                    _notified = true;
                    if (_log != null)
                    {
                        _log.Error("熔断触发：" + _failures.Count + " 次异常/" +
                                   _config.CircuitWindowSeconds.Value + "s，来源 " + source +
                                   " (" + ex.GetType().Name + ")。补丁已整体降级为原版，窗口过后自动恢复。");
                    }
                }
            }
            catch
            {
                // 熔断自身绝不抛异常
            }
        }

        /// <summary>由每帧 Tick 调用：窗口滑过后自动恢复。</summary>
        public void Tick()
        {
            bool was = _tripped;
            Prune();
            if (was && !_tripped && _notified)
            {
                _notified = false;
                if (_log != null)
                {
                    _log.Info("熔断恢复：异常窗口已滑过，补丁重新接管（受各开关约束）。");
                }
            }
        }

        public void Reset()
        {
            _failures.Clear();
            _tripped = false;
            _notified = false;
        }

        private void Prune()
        {
            float now = Time.unscaledTime;
            float window = Mathf.Max(1f, _config.CircuitWindowSeconds.Value);
            while (_failures.Count > 0 && now - _failures.Peek() > window)
            {
                _failures.Dequeue();
            }
            if (_tripped && _failures.Count == 0)
            {
                _tripped = false;
            }
        }
    }
}
