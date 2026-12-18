using HarmonyLib;
using Team17.Online.Multiplayer.Messaging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// hook ClientChefSynchroniser.RunCorrection 的 prefix（D1 软切换）。
    /// 返回 false = 跳过原版纠正（不回弹）；返回 true = 保持原版。
    /// 仅当：补丁开启 + 已收到主机 ack + 已 converged 时才跳过，其余一律原版，保证安全降级。
    /// 注意：RunCorrection 是 private 实例方法，Harmony 按方法名匹配即可。
    /// </summary>
    [HarmonyPatch(typeof(ClientChefSynchroniser), "RunCorrection")]
    internal static class ClientCorrectionPatch
    {
        private static bool Prefix(ClientChefSynchroniser __instance)
        {
            return PatchRuntime.ShouldRunCorrection(__instance);
        }
    }
}
