using System;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;
using UnityEngine;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// 补丁运行时协调器：持有配置/日志/通道引用，向 Harmony patch 提供回调。
    /// 所有入口都有开关与安全兜底，异常不外抛到游戏。
    /// </summary>
    internal static class PatchRuntime
    {
        private static LogRouter s_Log;
        private static PluginConfig s_Config;
        private static RoleDetector s_Role;
        private static GameBridge s_Bridge;
        private static ChannelHub s_Hub;
        private static bool s_Initialised;
        private static bool s_ChannelReady;

        public static void Initialise(LogRouter log, PluginConfig config, RoleDetector role, GameBridge bridge, ChannelHub hub)
        {
            s_Log = log;
            s_Config = config;
            s_Role = role;
            s_Bridge = bridge;
            s_Hub = hub;
            HostAuthority.Initialise(log);
            s_Initialised = true;
        }

        /// <summary>
        /// 插件 Awake 安装 patch 后调用：若 MultiplayerController 已存在（patch 安装晚于其 Awake），
        /// 补一次通道接入，避免 postfix 不再触发导致通道接不上。
        /// </summary>
        public static void TryEnsureChannelReady()
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value)
            {
                return;
            }
            try
            {
                if (UnityEngine.Object.FindObjectOfType<MultiplayerController>() != null)
                {
                    OnMultiplayerAwake();
                }
            }
            catch (Exception ex)
            {
                s_Log.Debug("TryEnsureChannelReady 异常：" + ex.GetType().Name);
            }
        }

        /// <summary>由 MultiplayerController.Awake postfix 触发：接入 Example 通道。</summary>
        public static void OnMultiplayerAwake()
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value || s_ChannelReady)
            {
                return;
            }
            try
            {
                s_Role.Refresh();
                s_Hub.ResetHandshake();
                s_Hub.Initialise();
                s_ChannelReady = true;
                s_Log.Info("补丁运行时：MultiplayerController.Awake 后接入通道完成，role=" + s_Role.LastRole);
            }
            catch (Exception ex)
            {
                s_Log.Warn("补丁运行时接入异常：" + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>客机每帧心跳：发 hello/heartbeat/coord，并探测本地实体 ID。</summary>
        public static void Tick(float now)
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value || !s_Config.HandshakeEnabled.Value)
            {
                return;
            }
            try
            {
                if (s_Role.IsClient && s_Hub.LocalEntityId == 0)
                {
                    uint id = DetectLocalEntityId();
                    if (id != 0)
                    {
                        s_Hub.SetLocalEntityId(id);
                        s_Log.Info("客机本地实体 ID=" + id);
                    }
                }
                s_Hub.TickClient(now);
            }
            catch (Exception ex)
            {
                s_Log.Debug("PatchRuntime.Tick 异常：" + ex.GetType().Name);
            }
        }

        /// <summary>
        /// RunCorrection prefix：返回 false 跳过原版纠正。
        /// 仅已握手 + 已 converged 才跳过，且与目标实体匹配。
        /// </summary>
        public static bool ShouldRunCorrection(ClientChefSynchroniser instance)
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value || !s_Config.HandshakeEnabled.Value)
            {
                return true;
            }
            if (!s_Role.IsClient || !s_Hub.ServerAcked || !s_Hub.Converged)
            {
                return true;
            }
            if (!s_Config.SoftHandoverEnabled.Value)
            {
                // 关闭软切换时仍跳过纠正（档位③客户端权威始终不回弹），保留配置以便回滚对照
                return false;
            }

            // 只对本机控制的实体跳过；其他玩家实体由原版 lerp 逻辑处理
            try
            {
                uint entityId = GetEntityIdOf(instance);
                if (entityId != 0 && entityId == s_Hub.LocalEntityId)
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                s_Log.Debug("ShouldRunCorrection 异常：" + ex.GetType().Name);
            }
            return true;
        }

        private static uint GetEntityIdOf(ClientChefSynchroniser instance)
        {
            if (s_Bridge == null || !s_Bridge.Available)
            {
                return 0;
            }
            return EntitySerialisationRegistry.GetId(instance.gameObject);
        }

        /// <summary>枚举本地控制的 chef，取其实体 ID。</summary>
        private static uint DetectLocalEntityId()
        {
            try
            {
                var providers = PlayerIDProvider.s_AllProviders;
                if (providers == null)
                {
                    return 0;
                }
                for (int i = 0; i < providers.Count; i++)
                {
                    PlayerIDProvider p = providers._items[i];
                    if (p != null && p.IsLocallyControlled() && p.GetComponent<ClientChefSynchroniser>() != null)
                    {
                        return EntitySerialisationRegistry.GetId(p.gameObject);
                    }
                }
            }
            catch (Exception ex)
            {
                s_Log.Debug("DetectLocalEntityId 异常：" + ex.GetType().Name);
            }
            return 0;
        }

        public static void Shutdown()
        {
            if (s_Hub != null)
            {
                s_Hub.Shutdown();
            }
            s_ChannelReady = false;
            s_Initialised = false;
        }
    }
}
