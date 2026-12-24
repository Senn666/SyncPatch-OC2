using System;
using System.Globalization;
using System.Reflection;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Diagnostics;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Net;
using SyncPatchOC2.Safety;
using UnityEngine;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// 补丁运行时协调器：持有配置/日志/通道引用，向 Harmony patch 提供回调。
    /// 所有入口都有开关、熔断与安全兜底，异常不外抛到游戏。
    /// </summary>
    internal static class PatchRuntime
    {
        private static LogRouter s_Log;
        private static PluginConfig s_Config;
        private static RoleDetector s_Role;
        private static GameBridge s_Bridge;
        private static ChannelHub s_Hub;
        private static CircuitBreaker s_Circuit;
        private static DiagnosticCsv s_Csv;
        private static bool s_Initialised;
        private static bool s_ChannelReady;
        private static float s_LastEntityScan;
        private static uint s_PendingEntityId;
        private static float s_PendingSince;
        private static FieldInfo s_LocalControlledField;
        private static bool s_LocalFieldLookedUp;
        private static bool s_EventBorrowActive;
        private static int s_EventBorrowDepth;
        private static HostAuthority.PoseBorrow s_EventBorrow;
        private static bool s_EventDiagActive;
        private static string s_EventDiagAction;
        private static uint s_EventDiagChefId;
        // v0.1.8：RunCorrection 前缀快照，供 Postfix 量出原版实际纠正量
        private static bool s_CorrSampleValid;
        private static uint s_CorrPreEntityId;
        private static Vector3 s_CorrPrePos;
        private static Vector3 s_CorrPreVel;

        public static void Initialise(LogRouter log, PluginConfig config, RoleDetector role, GameBridge bridge,
                                      ChannelHub hub, CircuitBreaker circuit, DiagnosticCsv csv)
        {
            s_Log = log;
            s_Config = config;
            s_Role = role;
            s_Bridge = bridge;
            s_Hub = hub;
            s_Circuit = circuit;
            s_Csv = csv;
            HostAuthority.Initialise(log, circuit);
            InteractionProbe.Initialise(log, config, csv, role);
            VisualFallbackSmoother.Initialise(log, config, role, circuit);
            s_Initialised = true;
        }

        /// <summary>熔断状态：供 UI 徽标读取，决定是否显示红色告警。</summary>
        public static bool IsTripped
        {
            get { return s_Circuit != null && s_Circuit.IsTripped; }
        }

        /// <summary>补丁是否已安装（供 UI 徽标读取）。</summary>
        public static bool IsInstalled { get { return s_Initialised; } }

        /// <summary>Example 通道是否就绪（供 UI 徽标读取）。</summary>
        public static bool IsChannelReady { get { return s_ChannelReady; } }

        /// <summary>客机是否处于干预期（v0.1.3：按需触发或常开模式）。</summary>
        public static bool IsClientIntervening
        {
            get { return s_Hub != null && s_Hub.IsClientIntervening; }
        }

        /// <summary>主机侧是否至少有一个客机处于干预期（供 UI 徽标读取）。</summary>
        public static bool IsServerIntervening
        {
            get { return s_Hub != null && s_Hub.HasInterveningClient; }
        }

        /// <summary>v0.2.0 客机当前是否“实际效果”生效（供 UI 徽标/诊断读取）。</summary>
        public static bool IsClientEffectActive
        {
            get { return s_Hub != null && s_Hub.IsClientEffectActive; }
        }

        /// <summary>v0.2.0 主机侧是否至少一个客机处于“干预中”效果状态（供 UI 徽标读取）。</summary>
        public static bool IsServerEffectActive
        {
            get { return s_Hub != null && s_Hub.IsServerEffectActive; }
        }

        /// <summary>本机实体 ID（0 表示尚未分配；供会话头/诊断使用）。</summary>
        public static uint LocalEntityId
        {
            get { return s_Hub == null ? 0u : s_Hub.LocalEntityId; }
        }

        /// <summary>客机是否已完成与主机的握手/心跳链路（ack 有效）。</summary>
        public static bool IsClientLinked
        {
            get { return s_Hub != null && s_Hub.ServerAcked; }
        }

        /// <summary>当前角色字符串（供 UI 徽标读取）。</summary>
        public static string RoleName
        {
            get { return s_Role == null ? "unknown" : s_Role.LastRole; }
        }

        /// <summary>插件 Awake 安装 patch 后调用：若 MultiplayerController 已存在则补一次接入。</summary>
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
                SafeRecord("try_ensure", ex);
            }
        }

        /// <summary>由 MultiplayerController.Awake postfix 触发：接入 Example 通道。</summary>
        public static void OnMultiplayerAwake()
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value || s_ChannelReady || s_Circuit.IsTripped)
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
                SafeRecord("awake.init", ex);
            }
        }

        /// <summary>
        /// 运行中打开 PatchEnabled：重置旧握手状态，并按需补一次通道接入（已进多人则立即连上；
        /// 尚未进多人则等 MultiplayerController.Awake postfix 接入）。
        /// </summary>
        public static void OnPatchEnabled()
        {
            if (!s_Initialised)
            {
                return;
            }
            try
            {
                if (s_Hub != null)
                {
                    s_Hub.ResetHandshake();
                }
                TryEnsureChannelReady();
            }
            catch (Exception ex)
            {
                SafeRecord("switch.on", ex);
            }
        }

        /// <summary>
        /// 运行中关闭 PatchEnabled：清空握手状态、还原/清理视觉偏移与未配对探针；
        /// 其余回调各自检查开关放行原版。
        /// </summary>
        public static void OnPatchDisabled()
        {
            if (!s_Initialised)
            {
                return;
            }
            try
            {
                if (s_Hub != null)
                {
                    s_Hub.ResetHandshake();
                }
                VisualFallbackSmoother.ResetOnDisable();
                InteractionProbe.ClearPending();
            }
            catch (Exception ex)
            {
                SafeRecord("switch.off", ex);
            }
        }

        /// <summary>每帧：通道 Tick（A2 超时/熔断）+ A3-1 本地实体 ID 定期重探测。</summary>
        public static void Tick(float now)
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value)
            {
                return;
            }
            try
            {
                // 熔断窗口滑过恢复必须在通道 Tick 之前独立推进，
                // 否则熔断后 hub.Tick 不再被调用 → _circuit.Tick 永不执行 → 永久卡死。
                s_Circuit.Tick();
                // B1 探针只读统计与 §11 兜底平滑衰减/还原独立于熔断状态推进
                InteractionProbe.Tick(now);
                VisualFallbackSmoother.Tick(Time.unscaledDeltaTime);
                if (s_Circuit.IsTripped)
                {
                    return;
                }
                s_Hub.Tick(now);

                float rescan = Mathf.Max(0.2f, s_Config.EntityRescanSeconds.Value);
                if (now - s_LastEntityScan >= rescan)
                {
                    s_LastEntityScan = now;
                    RescanLocalEntityId();
                }
            }
            catch (Exception ex)
            {
                SafeRecord("tick", ex);
            }
        }

        /// <summary>A3-1：重探测本地 chef 实体 ID。换关/换房后 ID 变化则只重置本机握手状态。</summary>
        private static void RescanLocalEntityId()
        {
            if (!s_Role.IsClient)
            {
                return;
            }
            uint id = DetectLocalEntityId();
            if (id == 0 || id == s_Hub.LocalEntityId)
            {
                s_PendingEntityId = 0;
                return;
            }
            uint old = s_Hub.LocalEntityId;
            if (old == 0)
            {
                s_PendingEntityId = 0;
                s_Hub.SetLocalEntityId(id);
                s_Log.Info("客机本地实体 ID=" + id);
                return;
            }
            // 换关瞬间候选可能抖动（先扫到非本地厨师）：要求同一候选连续稳定一个扫描周期才切换
            if (id != s_PendingEntityId)
            {
                s_PendingEntityId = id;
                s_PendingSince = Time.unscaledTime;
                return;
            }
            float need = Mathf.Max(0.2f, s_Config.EntityRescanSeconds.Value);
            if (Time.unscaledTime - s_PendingSince < need)
            {
                return;
            }
            s_PendingEntityId = 0;
            s_Hub.OnLocalEntityChanged(id, old);
        }

        /// <summary>
        /// RunCorrection prefix：
        /// - 干预期且实体匹配本地厨师：跳过原版纠正；同时用「主机最近下发位置与本地位置之差」做
        ///   v0.2.0 实际效果估算（gap×num6 达标记效果），按需档另做交还观察。
        /// - 其余（非干预期 / 非本地厨师）：放行原版，并在调用前快照位置/速度，供 Postfix 量出
        ///   **原版这一次实际施加的纠正量**（按需触发 / vanilla_corr 诊断）。
        /// </summary>
        public static bool ShouldRunCorrection(ClientChefSynchroniser instance)
        {
            s_CorrSampleValid = false;
            if (!s_Initialised || !s_Config.PatchEnabled.Value)
            {
                return true;
            }
            if (s_Circuit.IsTripped)
            {
                return true; // 熔断：放行原版
            }
            if (s_Role == null || !s_Role.IsClient || s_Hub == null)
            {
                return true;
            }
            try
            {
                uint entityId = GetEntityIdOf(instance);
                if (entityId == 0 || entityId != s_Hub.LocalEntityId)
                {
                    return true;
                }
                if (s_Hub.ServerAcked && s_Hub.IsClientIntervening)
                {
                    s_Hub.ObserveClientIntervention(entityId, GetServerGap(instance));
                    // 交还可能在观察中触发；一旦交还本帧即放行原版
                    return !s_Hub.IsClientIntervening;
                }
                if (instance != null)
                {
                    Rigidbody rb = instance.GetComponent<Rigidbody>();
                    Vector3 pos = rb != null ? rb.position : instance.transform.position;
                    Vector3 vel = rb != null ? rb.velocity : Vector3.zero;
                    s_CorrPreEntityId = entityId;
                    s_CorrPrePos = pos;
                    s_CorrPreVel = vel;
                    s_CorrSampleValid = true;
                }
            }
            catch (Exception ex)
            {
                SafeRecord("should_correct", ex);
            }
            return true;
        }

        /// <summary>
        /// v0.1.8 RunCorrection Postfix：用调用前后位置/速度差计算原版这次实际纠正量（米等效）：
        /// - 直接瞬移 = 位移距离（`Teleport` / 原地吸附）；
        /// - 弹簧脉冲 = 速度增量 / CorrectionForce（原版每帧 `velocity += CorrectionForce * num6 * delta`，num6∈[1,2]，
        ///   故结果是对真实 delta 的偏保守估计）；新速度≈0（原版清零/停步分支）不计为弹簧项。
        /// 仅作触发判据与 `vanilla_corr` 诊断采样，不写任何状态。
        /// </summary>
        public static void AfterClientCorrection(ClientChefSynchroniser instance)
        {
            if (!s_CorrSampleValid)
            {
                return;
            }
            s_CorrSampleValid = false;
            if (!s_Initialised || s_Config == null || !s_Config.PatchEnabled.Value || s_Circuit == null || s_Circuit.IsTripped)
            {
                return;
            }
            if (s_Role == null || !s_Role.IsClient || s_Hub == null || instance == null)
            {
                return;
            }
            try
            {
                if (s_Hub.ServerAcked && s_Hub.IsClientIntervening)
                {
                    return;
                }
                Rigidbody rb = instance.GetComponent<Rigidbody>();
                Vector3 pos = rb != null ? rb.position : instance.transform.position;
                Vector3 vel = rb != null ? rb.velocity : Vector3.zero;
                float jump = (pos - s_CorrPrePos).magnitude;
                float dv = (vel - s_CorrPreVel).magnitude;
                float force = Mathf.Max(0.01f, ClientChefSynchroniser.CorrectionForce);
                float spring = vel.sqrMagnitude > 0.01f ? dv / force : 0f;
                float correction = Mathf.Max(jump, spring);
                s_Hub.ObserveClientVanillaCorrection(s_CorrPreEntityId, correction, jump, dv);
            }
            catch (Exception ex)
            {
                SafeRecord("after_correct", ex);
            }
        }

        /// <summary>主机最近一次下发的厨师位置与本机当前位置之差（含单向延迟 + 服务端更新间隔，不是真实回弹量）。</summary>
        private static float GetServerGap(ClientChefSynchroniser instance)
        {
            if (instance == null)
            {
                return 0f;
            }
            try
            {
                Vector3 server = instance.GetServerGlobalPosition();
                Vector3 local = instance.transform.position;
                return (server - local).magnitude;
            }
            catch (Exception ex)
            {
                SafeRecord("server_gap", ex);
                return 0f;
            }
        }

        /// <summary>
        /// v0.1.1 客机：投掷/放置按键消息发出前（ClientMessenger.ChefEventMessage 前缀）调用，
        /// 立刻补发一条带当前姿态与 IsEvent 的 coord。只在补丁生效（ack 握手完成）时发送。
        /// v0.2.1（对齐参照路线）：只有 Throw/Take 才另发绑定同一次事件 Seq 的物品位姿（Place 不发），
        /// 投掷/松手后的速度完全交回原版物理。
        /// </summary>
        public static void NotifyClientChefEvent(ChefEventMessage.ChefEventType type)
        {
            if (!s_Initialised || !s_Config.PatchEnabled.Value || s_Circuit.IsTripped || s_Hub == null)
            {
                return;
            }
            if (s_Role == null || !s_Role.IsClient)
            {
                return;
            }
            if (type != ChefEventMessage.ChefEventType.Place &&
                type != ChefEventMessage.ChefEventType.Throw &&
                type != ChefEventMessage.ChefEventType.Take)
            {
                return;
            }
            try
            {
                uint eventSeq = s_Hub.SendEventPose();
                if (eventSeq != 0 && (type == ChefEventMessage.ChefEventType.Throw ||
                                      type == ChefEventMessage.ChefEventType.Take))
                {
                    s_Hub.SendEventItemPose(eventSeq);
                }
            }
            catch (Exception ex)
            {
                SafeRecord("client.event_pose", ex);
            }
        }

        /// <summary>
        /// v0.2.1 客机：ClientPlayerAttachmentCarrier.TakeItem 前缀（服务器确认收起携带物、客户端
        /// 即将把物品从手下移除前）调用；仅当物品仍挂在厨师 transform 子节点下时记下实体与位姿，
        /// 供同帧事件物品包兜底（对齐参照路线 CaptureItem 的 TakeItem 前缀抓取）。
        /// </summary>
        public static void NotifyClientTakeItem(GameObject chef, ClientPlayerAttachmentCarrier carrier,
                                                PlayerAttachTarget target)
        {
            if (target != PlayerAttachTarget.Default)
            {
                return;
            }
            if (!s_Initialised || !s_Config.PatchEnabled.Value || s_Circuit.IsTripped || s_Hub == null)
            {
                return;
            }
            if (s_Role == null || !s_Role.IsClient || chef == null || carrier == null)
            {
                return;
            }
            try
            {
                GameObject itemGo = carrier.InspectCarriedItem(PlayerAttachTarget.Default);
                if (itemGo == null || !itemGo.transform.IsChildOf(chef.transform))
                {
                    return;
                }
                uint itemEntityId = EntitySerialisationRegistry.GetId(itemGo);
                if (itemEntityId == 0)
                {
                    return;
                }
                s_Hub.RememberClientTakeItem(itemEntityId, itemGo.transform.position, itemGo.transform.forward);
            }
            catch (Exception ex)
            {
                SafeRecord("client.take_item", ex);
            }
        }

        /// <summary>
        /// v0.1.5 主机：PlayerControls.FixedUpdate 后置调用，由 ChannelHub 对干预期客机实体做有界平滑跟随。
        /// 只处理主机侧且目标有效；异常只记录不打断原版物理循环。
        /// </summary>
        public static void OnHostPlayerFixedUpdate(PlayerControls controls)
        {
            if (!s_Initialised || s_Config == null || !s_Config.PatchEnabled.Value || s_Hub == null)
            {
                return;
            }
            if (s_Circuit != null && s_Circuit.IsTripped)
            {
                return;
            }
            if (s_Role == null || !s_Role.IsServer)
            {
                return;
            }
            try
            {
                s_Hub.StepHostFollow(controls, Time.unscaledTime);
            }
            catch (Exception ex)
            {
                SafeRecord("host.follow", ex);
            }
        }

        /// <summary>
        /// 主机：原版 OnChefEvent 处理前（Prefix），临时把主机侧该角色位姿借用为客机最近上报的
        /// 事件瞬间姿态（位置/速度/朝向），让原版放置/投掷判定按客机按下瞬间计算。
        /// v0.2.1（对齐参照路线）：
        /// - Place 只借角色位姿，不动物品（落点交给原版吸附/放置逻辑）；
        /// - Throw/Take 只有在物品包与本次事件 coord 同 Seq、主机侧物品仍挂在手上（attached + 厨师子节点）、
        ///   实体匹配（Throw 还要求 msg.EntityID 即该物品）时才应用客机物品位姿，否则整体不借用；
        /// - 不写/不继承任何物品速度。
        /// 调用返回立刻在 Postfix 还原主机原值（主机显示仍走原版逐帧模拟，不跳变、不漂移）。
        /// CSV 记 event_pose（matched=event|none / applied=1|0 / item=exact|none|na / lag_ms）。
        /// </summary>
        public static void OnHostChefEventPrefix(ServerPlayerControlsImpl_Default instance, Serialisable serialisable)
        {
            if (s_EventBorrowActive)
            {
                s_EventBorrowDepth++;
                return;
            }
            if (!s_Initialised || !s_Config.PatchEnabled.Value || s_Circuit.IsTripped || s_Hub == null)
            {
                return;
            }
            if (s_Role == null || !s_Role.IsServer)
            {
                return;
            }
            s_EventDiagActive = false;
            try
            {
                ChefEventMessage msg = serialisable as ChefEventMessage;
                if (msg == null || msg.ChefEntityID == 0)
                {
                    return;
                }
                string action = HostEventAction(msg.EventType);
                if (action == null)
                {
                    return;
                }
                // 与原版一致：只处理发给本控件的角色事件（m_entityID 匹配）
                uint own = HostAuthority.GetControlsEntityId(instance);
                if (own != 0 && own != msg.ChefEntityID)
                {
                    return;
                }
                bool isItemAction = action == "Place" || action == "Throw" || action == "Take";
                if (!isItemAction)
                {
                    return;
                }
                // v0.1.7 诊断：事件处理返回后记录厨师是否仍携带物品（held=1 表示原版判定未生效/被拒绝）
                s_EventDiagActive = true;
                s_EventDiagAction = action;
                s_EventDiagChefId = msg.ChefEntityID;
                // v0.1.7：只消费该角色新鲜的事件姿态（一次性），不再回退普通 coord 的陈旧姿态
                RemotePose pose;
                if (!s_Hub.TryConsumeEventPose(msg.ChefEntityID, out pose))
                {
                    if (s_Csv != null)
                    {
                        s_Csv.Append("host", msg.ChefEntityID, "event_pose", -1f, -1, -1f,
                            "action=" + action + ";matched=none;applied=0;item=na;lag_ms=-1");
                    }
                    return;
                }

                bool applyItem = false;
                uint eventItemEntityId = 0;
                Vector3 eventItemPos = Vector3.zero;
                Vector3 eventItemForward = Vector3.forward;
                if (action == "Throw" || action == "Take")
                {
                    // v0.2.1（对齐参照路线）：Throw/Take 才应用客机物品位姿，且必须同时满足：
                    // 1) 物品包 BoundSeq == 本次事件 coord 的 Seq（TryTakeEventItem 内校验）；
                    // 2) 主机侧该厨师手上确实挂着物品（attached + 厨师子节点；Throw 还要求 msg.EntityID 一致）；
                    // 3) 快照的物品实体与主机侧携带物实体一致。
                    uint expectItem = action == "Throw" ? msg.EntityID : 0u;
                    uint heldItemId;
                    uint snapItemId;
                    Vector3 snapPos;
                    Vector3 snapForward;
                    if (HostAuthority.TryGetAttachedHeldItem(msg.ChefEntityID, expectItem, out heldItemId) &&
                        s_Hub.TryTakeEventItem(msg.ChefEntityID, pose.Seq, out snapItemId, out snapPos, out snapForward) &&
                        snapItemId == heldItemId)
                    {
                        applyItem = true;
                        eventItemEntityId = snapItemId;
                        eventItemPos = snapPos;
                        eventItemForward = snapForward;
                    }
                    if (!applyItem)
                    {
                        // 参照路线：松手/投掷类事件没有有效物品快照时整体不借用，事件按原版在主机侧处理
                        if (s_Csv != null)
                        {
                            float failLagMs = Mathf.Max(0f, (Time.unscaledTime - pose.ReceivedAt) * 1000f);
                            s_Csv.Append("host", msg.ChefEntityID, "event_pose", -1f, pose.Seq, -1f,
                                "action=" + action +
                                ";matched=event;applied=0;item=none;lag_ms=" +
                                failLagMs.ToString("F1", CultureInfo.InvariantCulture));
                        }
                        return;
                    }
                }

                // Place：applyItem=false → 只借角色位姿，携带物品随刚体变换移动，不改精确落点
                HostAuthority.PoseBorrow borrow;
                bool usedExactItem;
                bool applied = HostAuthority.TryBeginEventPoseBorrow(
                    msg.ChefEntityID, pose.Position, pose.Velocity, pose.Forward, s_Config,
                    applyItem, eventItemEntityId, eventItemPos, eventItemForward,
                    out borrow, out usedExactItem);
                if (applied)
                {
                    s_EventBorrow = borrow;
                    s_EventBorrowActive = true;
                    s_EventBorrowDepth = 1;
                }
                if (s_Csv == null)
                {
                    return;
                }
                float lagMs = Mathf.Max(0f, (Time.unscaledTime - pose.ReceivedAt) * 1000f);
                s_Csv.Append("host", msg.ChefEntityID, "event_pose", -1f, pose.Seq, -1f,
                    "action=" + action +
                    ";matched=event" +
                    ";applied=" + (applied ? "1" : "0") +
                    ";item=" + (action == "Place" ? "na" : (usedExactItem ? "exact" : "none")) +
                    ";lag_ms=" + lagMs.ToString("F1", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                SafeRecord("host.event_pose", ex);
            }
        }

        /// <summary>原版 OnChefEvent 返回后立刻还原事件瞬间借用的主机位姿（含异常路径的配对深度）。</summary>
        public static void OnHostChefEventPostfix()
        {
            if (s_EventDiagActive && (!s_EventBorrowActive || s_EventBorrowDepth <= 1))
            {
                EmitHostEventResult();
            }
            if (!s_EventBorrowActive)
            {
                return;
            }
            s_EventBorrowDepth--;
            if (s_EventBorrowDepth > 0)
            {
                return;
            }
            try
            {
                HostAuthority.EndEventPoseBorrow(ref s_EventBorrow);
            }
            catch (Exception ex)
            {
                SafeRecord("host.event_pose_restore", ex);
            }
            s_EventBorrowActive = false;
            s_EventBorrowDepth = 0;
        }

        /// <summary>
        /// v0.1.7 诊断：事件处理结束后记录主机侧厨师是否仍携带物品。
        /// Throw/Take 成功应不再携带（held=0）；held=1 说明原版侧判定未生效（例如
        /// IsHeldItemInsideStaticCollision 为真或未持有物品），供两机实测定位事件丢失。
        /// </summary>
        private static void EmitHostEventResult()
        {
            s_EventDiagActive = false;
            try
            {
                if (s_Csv == null || s_EventDiagAction == null)
                {
                    return;
                }
                bool held = HostAuthority.IsCarryingAnyItem(s_EventDiagChefId);
                s_Csv.Append("host", s_EventDiagChefId, "event_result", -1f, -1, -1f,
                    "action=" + s_EventDiagAction + ";held=" + (held ? "1" : "0"));
            }
            catch (Exception ex)
            {
                SafeRecord("host.event_result", ex);
            }
        }

        private static string HostEventAction(ChefEventMessage.ChefEventType type)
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

        private static uint GetEntityIdOf(ClientChefSynchroniser instance)
        {
            if (s_Bridge == null || !s_Bridge.Available)
            {
                return 0;
            }
            return EntitySerialisationRegistry.GetId(instance.gameObject);
        }

        /// <summary>
        /// 枚举本地控制的 chef，取其实体 ID。
        /// 优先用 ClientChefSynchroniser.m_bLocallyControlled（游戏自己在 ChefSetup 里设定的权威标记），
        /// 因为 PlayerIDProvider.m_player 在进关瞬间尚未赋值（默认值也算"本地"），会把主机/别人的厨师误判成本地。
        /// </summary>
        private static uint DetectLocalEntityId()
        {
            try
            {
                var providers = PlayerIDProvider.s_AllProviders;
                if (providers == null)
                {
                    return 0;
                }
                uint fallback = 0;
                for (int i = 0; i < providers.Count; i++)
                {
                    PlayerIDProvider p = providers._items[i];
                    if (p == null)
                    {
                        continue;
                    }
                    ClientChefSynchroniser sync = p.GetComponent<ClientChefSynchroniser>();
                    if (sync == null)
                    {
                        continue;
                    }
                    if (TryGetMarkedLocal(sync, out bool marked))
                    {
                        if (marked)
                        {
                            uint markedId = EntitySerialisationRegistry.GetId(p.gameObject);
                            if (markedId != 0)
                            {
                                return markedId;
                            }
                        }
                        continue;
                    }
                    if (fallback == 0 && p.IsLocallyControlled())
                    {
                        fallback = EntitySerialisationRegistry.GetId(p.gameObject);
                    }
                }
                // 字段可用但没有任何"本地"标记（尚未 ChefSetup 完）：返回 0 保持旧状态，不误切换
                return s_LocalControlledField != null ? 0 : fallback;
            }
            catch (Exception ex)
            {
                SafeRecord("entity_scan", ex);
            }
            return 0;
        }

        private static bool TryGetMarkedLocal(ClientChefSynchroniser sync, out bool isLocal)
        {
            isLocal = false;
            if (!s_LocalFieldLookedUp)
            {
                s_LocalFieldLookedUp = true;
                s_LocalControlledField = typeof(ClientChefSynchroniser)
                    .GetField("m_bLocallyControlled", BindingFlags.Instance | BindingFlags.NonPublic);
            }
            if (s_LocalControlledField == null)
            {
                return false;
            }
            try
            {
                isLocal = (bool)s_LocalControlledField.GetValue(sync);
                return true;
            }
            catch (Exception ex)
            {
                SafeRecord("local_flag", ex);
                return false;
            }
        }

        private static void SafeRecord(string source, Exception ex)
        {
            if (s_Circuit != null)
            {
                s_Circuit.Record(source, ex);
            }
            if (s_Log != null)
            {
                s_Log.Debug("异常（" + source + "）：" + ex.GetType().Name);
            }
        }

        public static void Shutdown()
        {
            VisualFallbackSmoother.Shutdown();
            InteractionProbe.Shutdown();
            if (s_Hub != null)
            {
                s_Hub.Shutdown();
            }
            s_ChannelReady = false;
            s_Initialised = false;
        }
    }
}
