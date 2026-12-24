using System;
using HarmonyLib;
using SyncPatchOC2.Diagnostics;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Patch
{
    /// <summary>B1 探针：客机应用主机 InputEventMessage（逻辑状态机生效点 T3）。只读 postfix。</summary>
    [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "ApplyServerEvent")]
    internal static class ProbeApplyServerEventPatch
    {
        private static void Postfix(ClientPlayerControlsImpl_Default __instance, Serialisable serialisable)
        {
            InteractionProbe.OnClientApplyServerEvent(__instance, serialisable as InputEventMessage);
        }
    }

    /// <summary>B1 探针：客机实际携带物变化（拿/放逻辑生效点 T3）。只读 postfix。</summary>
    [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "OnCarriedItemChanged")]
    internal static class ProbeCarriedItemChangedPatch
    {
        private static void Postfix(ClientPlayerControlsImpl_Default __instance, GameObject _before, GameObject _after)
        {
            InteractionProbe.OnClientCarriedItemChanged(__instance, _before, _after);
        }
    }

    /// <summary>B1 探针：主机收到并处理 ChefEvent（T1 进入 / T2 返回，算主机处理耗时）。只读。</summary>
    [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "OnChefEvent")]
    internal static class ProbeHostChefEventPatch
    {
        private static void Prefix(ServerPlayerControlsImpl_Default __instance, Serialisable serialisable)
        {
            InteractionProbe.OnHostChefEventBegin(__instance, serialisable);
        }

        private static void Postfix(ServerPlayerControlsImpl_Default __instance)
        {
            InteractionProbe.OnHostChefEventEnd(__instance);
        }
    }

    /// <summary>
    /// v0.2.1：客机 ClientPlayerAttachmentCarrier.TakeItem(PlayerAttachTarget) 前缀——
    /// 服务器确认收起携带物、客户端即将把物品从手下移除前抓取位姿（供同帧事件物品包兜底）。
    /// 只读，不修改参数或返回值。
    /// </summary>
    [HarmonyPatch(typeof(ClientPlayerAttachmentCarrier), "TakeItem", new Type[] { typeof(PlayerAttachTarget) })]
    internal static class ProbeClientTakeItemPatch
    {
        private static void Prefix(ClientPlayerAttachmentCarrier __instance, PlayerAttachTarget __0)
        {
            if (__instance == null)
            {
                return;
            }
            PatchRuntime.NotifyClientTakeItem(__instance.gameObject, __instance, __0);
        }
    }

    /// <summary>
    /// 供手动 patch 使用的 ClientMessenger.ChefEventMessage 前缀（ClientMessenger 为 internal，无法用特性引用）。
    /// 三个重载都包含 _type 与 _chef 参数，按名称匹配即可。
    /// v0.1.1：除 B1 只读探针外，还在 Place/Throw 发出瞬间补发带姿态的事件 coord（见 PatchRuntime.NotifyClientChefEvent）。
    /// </summary>
    internal static class ProbePatches
    {
        private static void ClientChefEventPrefix(ChefEventMessage.ChefEventType _type, GameObject _chef)
        {
            InteractionProbe.OnClientChefEvent(_type, _chef);
            PatchRuntime.NotifyClientChefEvent(_type);
        }
    }
}
