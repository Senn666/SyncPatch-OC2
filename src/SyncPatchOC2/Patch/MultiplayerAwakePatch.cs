using HarmonyLib;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// hook MultiplayerController.Awake 的 postfix：
    /// 游戏在该 Awake 内 Initialise 注册表并注册所有消息类型（Example 未被占用），
    /// 因此必须在其之后注册我们的 Example payload 与 Mailbox 回调，否则会被清空冲掉。
    /// 该 patch 只读接入通道，不修改任何原版同步行为。
    /// </summary>
    [HarmonyPatch(typeof(MultiplayerController), "Awake")]
    internal static class MultiplayerAwakePatch
    {
        private static void Postfix()
        {
            PatchRuntime.OnMultiplayerAwake();
        }
    }
}
