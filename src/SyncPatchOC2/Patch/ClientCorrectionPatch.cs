using HarmonyLib;
using Team17.Online.Multiplayer.Messaging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// hook ClientChefSynchroniser.RunCorrection 的 prefix/postfix（D1 软切换）。
    /// Prefix 返回 false = 跳过原版纠正（不回弹）；返回 true = 保持原版。
    /// 仅当：补丁开启 + 已收到主机 ack + 处于干预期 时才跳过，其余一律原版，保证安全降级。
    /// v0.1.8：Postfix 量出原版这一次实际施加的纠正量（前缀快照 → 调用后位置/速度差），
    /// 作为按需触发的判据（旧版用原始服务端快照距离，含延迟，会把正常走路误判为回弹）。
    /// 注意：RunCorrection 是 private 实例方法，Harmony 按方法名匹配即可。
    /// </summary>
    [HarmonyPatch(typeof(ClientChefSynchroniser), "RunCorrection")]
    internal static class ClientCorrectionPatch
    {
        private static bool Prefix(ClientChefSynchroniser __instance)
        {
            return PatchRuntime.ShouldRunCorrection(__instance);
        }

        private static void Postfix(ClientChefSynchroniser __instance)
        {
            PatchRuntime.AfterClientCorrection(__instance);
        }
    }
}
