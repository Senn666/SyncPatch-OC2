using HarmonyLib;
using Team17.Online.Multiplayer.Messaging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// v0.1.1 事件瞬间姿态对齐：主机收到 ChefEvent 时、在原版 OnChefEvent 处理前，
    /// 先用客机上报的最近姿态（事件补发包或最近周期 coord）对齐主机侧角色位置与朝向。
    /// 只提供与原版一致的位姿输入，不改原版放置/投掷判定逻辑。
    /// </summary>
    [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "OnChefEvent")]
    internal static class HostEventPosePatch
    {
        private static void Prefix(ServerPlayerControlsImpl_Default __instance, Serialisable serialisable)
        {
            PatchRuntime.OnHostChefEvent(__instance, serialisable);
        }
    }
}
