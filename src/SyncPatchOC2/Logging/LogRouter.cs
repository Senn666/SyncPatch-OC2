using BepInEx.Logging;
using SyncPatchOC2.Config;

namespace SyncPatchOC2.Logging
{
    /// <summary>
    /// 本地日志封装。全部走 BepInEx 日志（落本地文件），不做任何网络上报。
    /// </summary>
    internal sealed class LogRouter
    {
        private readonly ManualLogSource _logger;
        private readonly PluginConfig _config;

        public LogRouter(ManualLogSource logger, PluginConfig config)
        {
            _logger = logger;
            _config = config;
        }

        public void Raw(string message)
        {
            _logger.LogInfo(message);
        }

        public void Info(string message)
        {
            _logger.LogInfo("[info] " + message);
        }

        public void Warn(string message)
        {
            _logger.LogWarning("[warn] " + message);
        }

        public void Error(string message)
        {
            _logger.LogError("[error] " + message);
        }

        public void Debug(string message)
        {
            if (!_config.VerboseLog.Value)
            {
                return;
            }
            _logger.LogDebug("[dbg] " + message);
        }
    }
}
