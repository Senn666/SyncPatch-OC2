using HarmonyLib;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// v0.1.5 主机物理帧后置平滑跟随：PlayerControls.FixedUpdate 原方法执行后调用，
    /// 仅对干预期客机角色按最近上报坐标做有界指数跟随（MovePosition/MoveRotation）；
    /// v0.2.0 起同步 velocity/angularVelocity 为实际推进速度。
    /// </summary>
    [HarmonyPatch(typeof(PlayerControls), "FixedUpdate")]
    internal static class HostFollowPatch
    {
        private static void Postfix(PlayerControls __instance)
        {
            PatchRuntime.OnHostPlayerFixedUpdate(__instance);
        }
    }
}
