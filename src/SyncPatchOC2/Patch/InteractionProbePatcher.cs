using System;
using System.Reflection;
using HarmonyLib;
using SyncPatchOC2.Logging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// 手动给游戏 internal 类 ClientMessenger.ChefEventMessage 的三个重载挂只读前缀（B1 探针 T0）。
    /// 只观察，不修改参数或返回值。失败只丢一个探针点，不影响其它功能。
    /// </summary>
    internal static class InteractionProbePatcher
    {
        public static void Install(Harmony harmony, LogRouter log)
        {
            if (harmony == null)
            {
                return;
            }
            try
            {
                Type messenger = typeof(MultiplayerController).Assembly.GetType("ClientMessenger", false);
                if (messenger == null)
                {
                    if (log != null)
                    {
                        log.Debug("交互探针：找不到 ClientMessenger 类型，T0 探针不挂接（不影响其它功能）");
                    }
                    return;
                }
                MethodInfo prefix = typeof(ProbePatches).GetMethod(
                    "ClientChefEventPrefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (prefix == null)
                {
                    return;
                }
                MethodInfo[] methods = messenger.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                int count = 0;
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m == null || m.Name != "ChefEventMessage")
                    {
                        continue;
                    }
                    harmony.Patch(m, prefix: new HarmonyMethod(prefix));
                    count++;
                }
                if (log != null)
                {
                    log.Info("交互探针：ClientMessenger.ChefEventMessage 挂接 " + count + " 个重载");
                }
            }
            catch (Exception ex)
            {
                if (log != null)
                {
                    log.Warn("交互探针：ClientMessenger 挂接异常（仅 T0 探针缺失）：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }
    }
}
