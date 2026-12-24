using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Diagnostics
{
    /// <summary>
    /// B1 只读交互逻辑延迟探针（只观察，不改任何游戏行为）：
    /// - 客机 T0：ClientMessenger.ChefEventMessage 发出键（PickUp/Place/Take/Interact/TriggerInteract/Throw）
    /// - 主机 T1/T2：ServerPlayerControlsImpl_Default.OnChefEvent 进入/返回，得主机处理耗时 proc_ms
    /// - 客机 T3：ApplyServerEvent(InputEventMessage) 或 OnCarriedItemChanged 状态机生效，得总耗时 total_ms
    /// 口径为"逻辑延迟"（客机状态机真正生效），不是动画/画面延迟。
    /// 主机与客机时钟不同源：两侧分别写本地毫秒，分析时用 total_ms - proc_ms 估算网络+排队部分。
    /// CSV 事件：probe_client（total_ms）、probe_host（proc_ms）；不记坐标。
    /// </summary>
    internal static class InteractionProbe
    {
        private const float PendingTimeoutSeconds = 5f;
        private const float SweepIntervalSeconds = 0.5f;

        private sealed class Pending
        {
            public string Action;
            public uint EntityId;
            public float StartedAt;
            public uint Seq;
        }

        private sealed class HostPending
        {
            public string Action;
            public uint EntityId;
            public float StartedAt;
        }

        private static PluginConfig s_Config;
        private static LogRouter s_Log;
        private static DiagnosticCsv s_Csv;
        private static RoleDetector s_Role;
        private static readonly Dictionary<string, Pending> s_Pending = new Dictionary<string, Pending>();
        private static readonly Dictionary<int, HostPending> s_HostPending = new Dictionary<int, HostPending>();
        private static uint s_Seq;
        private static uint s_HostSeq;
        private static float s_LastSweep;
        private static bool s_Initialised;
        private static FieldInfo s_ServerEntityField;
        private static bool s_ServerFieldLookedUp;

        public static void Initialise(LogRouter log, PluginConfig config, DiagnosticCsv csv, RoleDetector role)
        {
            s_Log = log;
            s_Config = config;
            s_Csv = csv;
            s_Role = role;
            s_Initialised = true;
        }

        public static void Shutdown()
        {
            s_Pending.Clear();
            s_HostPending.Clear();
            s_Initialised = false;
        }

        /// <summary>运行中关闭主开关时调用：丢弃未配对记录，避免重新开启后被误判超时。</summary>
        public static void ClearPending()
        {
            s_Pending.Clear();
            s_HostPending.Clear();
            s_LastSweep = 0f;
        }

        private static bool Active()
        {
            return s_Initialised && s_Config != null && s_Csv != null &&
                   s_Config.PatchEnabled.Value &&
                   s_Config.DiagnosticsEnabled.Value &&
                   s_Config.CsvEnabled.Value &&
                   s_Config.ProbeEnabled.Value;
        }

        private static string MapAction(ChefEventMessage.ChefEventType type)
        {
            switch (type)
            {
                case ChefEventMessage.ChefEventType.PickUp: return "PickUp";
                case ChefEventMessage.ChefEventType.Place: return "Place";
                case ChefEventMessage.ChefEventType.Take: return "Take";
                case ChefEventMessage.ChefEventType.Interact: return "Interact";
                case ChefEventMessage.ChefEventType.TriggerInteract: return "TriggerInteract";
                case ChefEventMessage.ChefEventType.Throw: return "Throw";
                default: return null;
            }
        }

        private static string MapAction(InputEventMessage.InputEventType type)
        {
            switch (type)
            {
                case InputEventMessage.InputEventType.TriggerInteraction: return "TriggerInteract";
                case InputEventMessage.InputEventType.BeginInteraction: return "Interact";
                case InputEventMessage.InputEventType.EndInteraction: return "Interact";
                case InputEventMessage.InputEventType.EndThrow: return "Throw";
                default: return null;
            }
        }

        /// <summary>T0：客机交互按键消息发出（ClientMessenger.ChefEventMessage 前缀）。</summary>
        public static void OnClientChefEvent(ChefEventMessage.ChefEventType type, GameObject chef)
        {
            try
            {
                if (!Active() || s_Role == null || !s_Role.IsClient || chef == null)
                {
                    return;
                }
                string action = MapAction(type);
                if (action == null)
                {
                    return;
                }
                uint entityId = EntitySerialisationRegistry.GetId(chef);
                if (entityId == 0)
                {
                    return;
                }
                s_Seq++;
                Pending p = new Pending();
                p.Action = action;
                p.EntityId = entityId;
                p.StartedAt = Time.unscaledTime;
                p.Seq = s_Seq;
                s_Pending[MakeKey(entityId, action)] = p;
            }
            catch (Exception ex)
            {
                Debug("probe.t0", ex);
            }
        }

        /// <summary>T3：客机收到主机 InputEventMessage 并应用到玩家控制状态机。</summary>
        public static void OnClientApplyServerEvent(ClientPlayerControlsImpl_Default instance, InputEventMessage msg)
        {
            try
            {
                if (!Active() || s_Role == null || !s_Role.IsClient || instance == null || msg == null)
                {
                    return;
                }
                string action = MapAction(msg.inputEventType);
                if (action == null)
                {
                    return;
                }
                uint entityId = EntitySerialisationRegistry.GetId(instance.gameObject);
                if (entityId == 0)
                {
                    return;
                }
                TryComplete(entityId, action, "input_event");
            }
            catch (Exception ex)
            {
                Debug("probe.t3.event", ex);
            }
        }

        /// <summary>T3：客机实际携带物发生变化（拿/放/拿取成功的逻辑生效点）。</summary>
        public static void OnClientCarriedItemChanged(ClientPlayerControlsImpl_Default instance, GameObject before, GameObject after)
        {
            try
            {
                if (!Active() || s_Role == null || !s_Role.IsClient || instance == null)
                {
                    return;
                }
                uint entityId = EntitySerialisationRegistry.GetId(instance.gameObject);
                if (entityId == 0)
                {
                    return;
                }
                if (before == null && after != null)
                {
                    TryComplete(entityId, "PickUp", "carried_changed");
                }
                else if (before != null && after == null)
                {
                    if (!TryComplete(entityId, "Place", "carried_changed"))
                    {
                        TryComplete(entityId, "Take", "carried_changed");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug("probe.t3.carried", ex);
            }
        }

        private static bool TryComplete(uint entityId, string action, string result)
        {
            string key = MakeKey(entityId, action);
            Pending p;
            if (!s_Pending.TryGetValue(key, out p))
            {
                return false;
            }
            s_Pending.Remove(key);
            float totalMs = Mathf.Max(0f, (Time.unscaledTime - p.StartedAt) * 1000f);
            s_Csv.Append("client", entityId, "probe_client", -1f, p.Seq, -1f,
                "action=" + action + ";total_ms=" + totalMs.ToString("F1", CultureInfo.InvariantCulture) +
                ";result=" + result);
            return true;
        }

        /// <summary>主机 T1：ServerPlayerControlsImpl_Default.OnChefEvent 进入。</summary>
        public static void OnHostChefEventBegin(ServerPlayerControlsImpl_Default instance, Serialisable serialisable)
        {
            try
            {
                if (!Active() || s_Role == null || !s_Role.IsServer || instance == null)
                {
                    return;
                }
                ChefEventMessage msg = serialisable as ChefEventMessage;
                if (msg == null)
                {
                    return;
                }
                string action = MapAction(msg.EventType);
                if (action == null)
                {
                    return;
                }
                // 仅记录真正会进入处理分支的实体（OnChefEvent 首行会过滤 m_entityID != ChefEntityID）
                uint mine = SafeEntityId(instance);
                if (mine != 0 && msg.ChefEntityID != mine)
                {
                    return;
                }
                HostPending hp = new HostPending();
                hp.Action = action;
                hp.EntityId = msg.ChefEntityID;
                hp.StartedAt = Time.unscaledTime;
                s_HostPending[instance.GetInstanceID()] = hp;
            }
            catch (Exception ex)
            {
                Debug("probe.host.begin", ex);
            }
        }

        /// <summary>主机 T2：OnChefEvent 返回，结算主机处理耗时 proc_ms。</summary>
        public static void OnHostChefEventEnd(ServerPlayerControlsImpl_Default instance)
        {
            try
            {
                if (instance == null)
                {
                    return;
                }
                int id = instance.GetInstanceID();
                HostPending hp;
                if (!s_HostPending.TryGetValue(id, out hp))
                {
                    return;
                }
                s_HostPending.Remove(id);
                if (!Active() || s_Role == null || !s_Role.IsServer)
                {
                    return;
                }
                float procMs = Mathf.Max(0f, (Time.unscaledTime - hp.StartedAt) * 1000f);
                s_HostSeq++;
                s_Csv.Append("host", hp.EntityId, "probe_host", -1f, s_HostSeq, -1f,
                    "action=" + hp.Action + ";proc_ms=" + procMs.ToString("F1", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Debug("probe.host.end", ex);
            }
        }

        /// <summary>每帧由 PatchRuntime 调用：清理超时未配对的探针记录（写入 timeout 行，避免无数据可查）。</summary>
        public static void Tick(float now)
        {
            if (!s_Initialised)
            {
                return;
            }
            if (now - s_LastSweep < SweepIntervalSeconds)
            {
                return;
            }
            s_LastSweep = now;
            try
            {
                if (!Active())
                {
                    s_Pending.Clear();
                    s_HostPending.Clear();
                    return;
                }
                if (s_Pending.Count > 0)
                {
                    List<string> expired = null;
                    foreach (KeyValuePair<string, Pending> kv in s_Pending)
                    {
                        if (now - kv.Value.StartedAt > PendingTimeoutSeconds)
                        {
                            if (expired == null)
                            {
                                expired = new List<string>();
                            }
                            expired.Add(kv.Key);
                        }
                    }
                    if (expired != null)
                    {
                        for (int i = 0; i < expired.Count; i++)
                        {
                            string key = expired[i];
                            Pending p = s_Pending[key];
                            s_Pending.Remove(key);
                            float ageMs = Mathf.Max(0f, (now - p.StartedAt) * 1000f);
                            s_Csv.Append("client", p.EntityId, "probe_client", -1f, p.Seq, -1f,
                                "action=" + p.Action + ";result=timeout;age_ms=" +
                                ageMs.ToString("F1", CultureInfo.InvariantCulture));
                        }
                    }
                }
                if (s_HostPending.Count > 0)
                {
                    List<int> stale = null;
                    foreach (KeyValuePair<int, HostPending> kv in s_HostPending)
                    {
                        if (now - kv.Value.StartedAt > PendingTimeoutSeconds)
                        {
                            if (stale == null)
                            {
                                stale = new List<int>();
                            }
                            stale.Add(kv.Key);
                        }
                    }
                    if (stale != null)
                    {
                        for (int i = 0; i < stale.Count; i++)
                        {
                            s_HostPending.Remove(stale[i]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug("probe.tick", ex);
            }
        }

        private static uint SafeEntityId(ServerPlayerControlsImpl_Default instance)
        {
            try
            {
                if (!s_ServerFieldLookedUp)
                {
                    s_ServerFieldLookedUp = true;
                    s_ServerEntityField = typeof(ServerPlayerControlsImpl_Default)
                        .GetField("m_entityID", BindingFlags.Instance | BindingFlags.NonPublic);
                }
                if (s_ServerEntityField != null)
                {
                    return (uint)s_ServerEntityField.GetValue(instance);
                }
                return instance.GetEntityId();
            }
            catch
            {
                return 0;
            }
        }

        private static string MakeKey(uint entityId, string action)
        {
            return entityId.ToString(CultureInfo.InvariantCulture) + ":" + action;
        }

        private static void Debug(string source, Exception ex)
        {
            if (s_Log != null)
            {
                s_Log.Debug("交互探针异常（" + source + "）：" + ex.GetType().Name + " " + ex.Message);
            }
        }
    }
}
