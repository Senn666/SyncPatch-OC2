using HarmonyLib;
using Team17.Online.Multiplayer.Messaging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// §11 降级兜底平滑：hook ClientChefSynchroniser.FixedUpdate 的 prefix/postfix 做只读差分检测。
    /// 原方法照常执行，绝不跳过或修改；渲染期偏移仅在 VisualFallbackSmoother 的 Camera 回调内进行。
    /// </summary>
    [HarmonyPatch(typeof(ClientChefSynchroniser), "FixedUpdate")]
    internal static class FallbackSmoothPatch
    {
        private static void Prefix(ClientChefSynchroniser __instance)
        {
            VisualFallbackSmoother.BeforeFixedUpdate(__instance);
        }

        private static void Postfix(ClientChefSynchroniser __instance)
        {
            VisualFallbackSmoother.AfterFixedUpdate(__instance);
        }
    }
}
