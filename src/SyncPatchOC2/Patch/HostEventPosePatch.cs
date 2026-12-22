using HarmonyLib;
using Team17.Online.Multiplayer.Messaging;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// v0.1.3 事件瞬间姿态临时借用：主机收到 ChefEvent 时、在原版 OnChefEvent 处理前（Prefix）
    /// 临时把动作角色位姿写为客机事件瞬间姿态，调用返回后（Postfix）立刻还原主机原值。
    /// 只提供与原版一致的位姿输入，不改原版放置/投掷判定逻辑；主机显示仍走原版逐帧模拟。
    /// </summary>
    [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "OnChefEvent")]
    internal static class HostEventPosePatch
    {
        private static void Prefix(ServerPlayerControlsImpl_Default __instance, Serialisable serialisable)
        {
            PatchRuntime.OnHostChefEventPrefix(__instance, serialisable);
        }

        private static void Postfix()
        {
            PatchRuntime.OnHostChefEventPostfix();
        }
    }
}
