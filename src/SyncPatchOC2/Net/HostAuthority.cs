using System;
using System.Collections.Generic;
using System.Reflection;
using Team17.Online;
using Team17.Online.Multiplayer.Messaging;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Safety;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// 主机侧权威辅助（v0.1.5）：
    /// - 归属校验：实体对应的 ServerChefSynchroniser.m_Owner == 消息来源 sessionUser
    /// - 只读偏差测量：主机位置与客机上报位置的距离（供残差诊断与看门狗）
    /// - 事件瞬间姿态借用：原版 OnChefEvent 处理前临时写入客机事件瞬间位姿（角色 + 携带物品与容器），
    ///   调用返回后角色必还原；仍被携带的物品还原，已投出/放下的物品留在事件位姿。
    /// 不改 BuildMessageForRecipient、不改物品判定规则。
    /// </summary>
    internal static class HostAuthority
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private static LogRouter s_Log;
        private static FieldInfo s_OwnerField;
        private static FieldInfo s_ControlsEntityField;
        private static bool s_ControlsEntityLookedUp;
        private static CircuitBreaker s_Circuit;

        /// <summary>单个携带物品的借用前快照（物品本体 + 物理容器）。</summary>
        public struct ItemBorrow
        {
            public bool Active;
            public int AttachTarget;
            public GameObject ItemGo;
            public bool HasEntityId;
            public uint EntityId;
            public Transform ItemTransform;
            public Vector3 ItemPosition;
            public Quaternion ItemRotation;
            public bool HasContainer;
            public Rigidbody Container;
            public Transform ContainerTransform;
            public Vector3 ContainerPosition;
            public Quaternion ContainerRotation;
            public Vector3 ContainerVelocity;
            public Vector3 ContainerAngularVelocity;
            public bool HasEventVelocity;
            public Vector3 EventVelocity;
        }

        /// <summary>事件姿态借用快照：Prefix 保存原值并临时写入，Postfix 按原值还原（已脱离携带的物品不还原）。</summary>
        public struct PoseBorrow
        {
            public bool Active;
            public GameObject Go;
            public Vector3 TransformPosition;
            public Quaternion TransformRotation;
            public bool HasRigidbody;
            public Rigidbody Rb;
            public Vector3 RbPosition;
            public Quaternion RbRotation;
            public Vector3 RbVelocity;
            public ServerPlayerAttachmentCarrier Carrier;
            public List<ItemBorrow> Items;
        }

        public static void Initialise(LogRouter log, CircuitBreaker circuit)
        {
            s_Log = log;
            s_Circuit = circuit;
            s_OwnerField = typeof(ServerChefSynchroniser).GetField("m_Owner", PrivateInstance);
            if (s_OwnerField == null && log != null)
            {
                log.Warn("HostAuthority：m_Owner 字段反射失败，归属校验将拒绝所有坐标（安全降级）");
            }
        }

        /// <summary>校验实体归属：只有实体的拥有者才能上报该实体坐标。</summary>
        public static bool IsOwner(uint entityId, IOnlineMultiplayerSessionUserId fromUser)
        {
            if (fromUser == null || s_OwnerField == null)
            {
                return false;
            }

            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return false;
                }

                ServerChefSynchroniser sync = entry.m_GameObject.GetComponent<ServerChefSynchroniser>();
                if (sync == null)
                {
                    return false;
                }

                object owner = s_OwnerField.GetValue(sync);
                IOnlineMultiplayerSessionUserId ownerId = owner as IOnlineMultiplayerSessionUserId;
                if (ownerId == null)
                {
                    // 主机本地玩家实体：m_Owner 可能未设置，仅主机本地控制；客机不应上报
                    return false;
                }

                return ownerId.Equals(fromUser) || ReferenceEquals(ownerId, fromUser);
            }
            catch (Exception ex)
            {
                if (s_Log != null)
                {
                    s_Log.Debug("归属校验异常：" + ex.GetType().Name);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.owner", ex);
                }
                return false;
            }
        }

        /// <summary>读取主机侧 ServerPlayerControlsImpl_Default 的实体 ID（m_entityID）。</summary>
        public static uint GetControlsEntityId(ServerPlayerControlsImpl_Default instance)
        {
            try
            {
                if (instance == null)
                {
                    return 0;
                }
                if (!s_ControlsEntityLookedUp)
                {
                    s_ControlsEntityLookedUp = true;
                    s_ControlsEntityField = typeof(ServerPlayerControlsImpl_Default)
                        .GetField("m_entityID", PrivateInstance);
                }
                if (s_ControlsEntityField == null)
                {
                    return 0;
                }
                return (uint)s_ControlsEntityField.GetValue(instance);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 只读测量：主机当前位置（含干预期平滑跟随后的位置）与客机上报位置的偏差（米），
        /// 供残差诊断与漂移看门狗；不写任何刚体/Transform。实体不存在返回 -1。
        /// </summary>
        public static float GetResidualDistance(uint entityId, Vector3 reportedPosition)
        {
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return -1f;
                }
                Rigidbody rb = entry.m_GameObject.GetComponent<Rigidbody>();
                Vector3 current = rb != null ? rb.position : entry.m_GameObject.transform.position;
                return (reportedPosition - current).magnitude;
            }
            catch (Exception ex)
            {
                if (s_Log != null)
                {
                    s_Log.Debug("偏差测量异常：" + ex.GetType().Name + " " + ex.Message);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.residual", ex);
                }
                return -1f;
            }
        }

        /// <summary>
        /// 事件瞬间姿态借用（Prefix）：在原版 OnChefEvent 执行前，临时把主机侧角色位姿写为
        /// 客机按下瞬间的位置/速度/朝向，使原版放置/投掷判定按客机瞬间姿态计算。
        /// v0.1.5：同时把角色当前携带的物品本体与物理容器移到事件瞬间对应位姿，
        /// 避免投掷/放置仍从主机滞后位置出手。
        /// v0.1.6：若客机经 OpcodeEventItem 上报了事件瞬间物品实体世界位姿（hasEventItem），
        /// 对应物品直接采用该精确位置/水平朝向；未匹配时回退到相对角色的刚体变换。
        /// v0.1.7：同时记录事件物品速度（eventItemVelocity），松手后若主机侧容器几乎无速度，
        /// 在 EndEventPoseBorrow 中继承该速度，复现客机“走动中放下被甩出”。
        /// 距离超过 MaxEventPoseDistanceMeters 时不借用（返回 false，保留原版输入）。
        /// 成功后由 EndEventPoseBorrow 在 OnChefEvent 返回时还原角色；仍被携带的物品一并还原，
        /// 已被投出/放下的物品留在事件位姿。
        /// </summary>
        public static bool TryBeginEventPoseBorrow(uint entityId, Vector3 targetPosition, Vector3 targetVelocity,
                                                   Vector3 targetForward, PluginConfig config,
                                                   bool hasEventItem, uint eventItemEntityId,
                                                   Vector3 eventItemPosition, Vector3 eventItemForward,
                                                   Vector3 eventItemVelocity,
                                                   out PoseBorrow borrow, out bool usedExactItem)
        {
            borrow = default(PoseBorrow);
            usedExactItem = false;
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return false;
                }

                GameObject go = entry.m_GameObject;
                Rigidbody rb = go.GetComponent<Rigidbody>();
                Vector3 current = rb != null ? rb.position : go.transform.position;
                float maxDistance = Mathf.Max(0.1f, config.MaxEventPoseDistanceMeters.Value);
                if ((targetPosition - current).magnitude > maxDistance)
                {
                    return false;
                }

                Quaternion targetRotation;
                bool hasForward = targetForward.sqrMagnitude > 1e-6f;
                if (hasForward)
                {
                    targetRotation = Quaternion.LookRotation(targetForward.normalized, Vector3.up);
                }
                else
                {
                    targetRotation = go.transform.rotation;
                }

                Vector3 oldPosition = go.transform.position;
                Quaternion oldRotation = go.transform.rotation;
                borrow.Go = go;
                borrow.TransformPosition = oldPosition;
                borrow.TransformRotation = oldRotation;
                if (rb != null && !rb.isKinematic)
                {
                    borrow.HasRigidbody = true;
                    borrow.Rb = rb;
                    borrow.RbPosition = rb.position;
                    borrow.RbRotation = rb.rotation;
                    borrow.RbVelocity = rb.velocity;
                }

                // 在移动角色前先抓取携带物品与其物理容器的原始位姿
                ServerPlayerAttachmentCarrier carrier = FindCarrier(go);
                borrow.Carrier = carrier;
                borrow.Items = CaptureHeldItems(carrier);

                borrow.Active = true;

                go.transform.position = targetPosition;
                if (hasForward)
                {
                    go.transform.rotation = targetRotation;
                }
                if (rb != null && !rb.isKinematic)
                {
                    rb.position = targetPosition;
                    if (hasForward && !rb.freezeRotation)
                    {
                        rb.rotation = targetRotation;
                    }
                    rb.velocity = targetVelocity;
                }

                // 按同一刚体变换把携带物品本体与容器搬到事件瞬间位姿
                if (borrow.Items != null)
                {
                    Quaternion deltaRotation = hasForward
                        ? targetRotation * Quaternion.Inverse(oldRotation)
                        : Quaternion.identity;
                    for (int i = 0; i < borrow.Items.Count; i++)
                    {
                        ItemBorrow item = borrow.Items[i];
                        if (!item.Active || item.ItemGo == null)
                        {
                            continue;
                        }
                        Vector3 desiredPosition;
                        Quaternion desiredRotation;
                        if (hasEventItem && item.HasEntityId && item.EntityId == eventItemEntityId)
                        {
                            // v0.1.6：客机事件瞬间物品实体世界位姿（精确落点/起点）
                            desiredPosition = eventItemPosition;
                            Vector3 itemForward = eventItemForward;
                            itemForward.y = 0f;
                            desiredRotation = itemForward.sqrMagnitude > 1e-6f
                                ? Quaternion.LookRotation(itemForward.normalized, Vector3.up)
                                : deltaRotation * item.ItemRotation;
                            usedExactItem = true;
                            if (eventItemVelocity.sqrMagnitude > 0.0001f)
                            {
                                item.HasEventVelocity = true;
                                item.EventVelocity = eventItemVelocity;
                            }
                        }
                        else
                        {
                            desiredPosition = targetPosition + deltaRotation * (item.ItemPosition - oldPosition);
                            desiredRotation = deltaRotation * item.ItemRotation;
                        }
                        if (item.ItemTransform != null)
                        {
                            item.ItemTransform.position = desiredPosition;
                            item.ItemTransform.rotation = desiredRotation;
                        }
                        if (item.HasContainer && item.Container != null)
                        {
                            if (item.ContainerTransform != null)
                            {
                                item.ContainerTransform.position = desiredPosition;
                                item.ContainerTransform.rotation = desiredRotation;
                            }
                            item.Container.position = desiredPosition;
                            item.Container.rotation = desiredRotation;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                borrow = default(PoseBorrow);
                if (s_Log != null)
                {
                    s_Log.Debug("事件姿态借用异常：" + ex.GetType().Name + " " + ex.Message);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.event_pose.borrow", ex);
                }
                return false;
            }
        }

        /// <summary>
        /// 事件姿态还原（Postfix）：写回角色原值；对仍被该角色携带的物品连同物理容器一并还原，
        /// 已被投出或放下的物品不还原，使其从客机事件位姿自然飞出/落下。
        /// </summary>
        public static void EndEventPoseBorrow(ref PoseBorrow borrow)
        {
            if (!borrow.Active)
            {
                return;
            }
            try
            {
                GameObject go = borrow.Go;
                if (go != null)
                {
                    go.transform.position = borrow.TransformPosition;
                    go.transform.rotation = borrow.TransformRotation;
                    Rigidbody rb = borrow.Rb;
                    if (borrow.HasRigidbody && rb != null)
                    {
                        rb.position = borrow.RbPosition;
                        rb.rotation = borrow.RbRotation;
                        rb.velocity = borrow.RbVelocity;
                    }
                }

                if (borrow.Items != null)
                {
                    for (int i = 0; i < borrow.Items.Count; i++)
                    {
                        ItemBorrow item = borrow.Items[i];
                        if (!item.Active || item.ItemGo == null)
                        {
                            continue;
                        }
                        if (!IsStillHeldBy(borrow.Carrier, item))
                        {
                            // 已投出/放下（或事件已将其转移）→ 保留在事件位姿，不拉回主机旧位置
                            ApplyReleasedItemVelocity(item);
                            continue;
                        }
                        if (item.ItemTransform != null)
                        {
                            item.ItemTransform.position = item.ItemPosition;
                            item.ItemTransform.rotation = item.ItemRotation;
                        }
                        if (item.HasContainer && item.Container != null)
                        {
                            if (item.ContainerTransform != null)
                            {
                                item.ContainerTransform.position = item.ContainerPosition;
                                item.ContainerTransform.rotation = item.ContainerRotation;
                            }
                            Rigidbody container = item.Container;
                            container.position = item.ContainerPosition;
                            container.rotation = item.ContainerRotation;
                            if (!container.isKinematic)
                            {
                                container.velocity = item.ContainerVelocity;
                                container.angularVelocity = item.ContainerAngularVelocity;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (s_Log != null)
                {
                    s_Log.Warn("事件姿态还原异常：" + ex.GetType().Name + " " + ex.Message);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.event_pose.restore", ex);
                }
            }
            finally
            {
                borrow.Active = false;
                borrow.Items = null;
                borrow.Carrier = null;
            }
        }

        /// <summary>v0.1.7 诊断：主机侧该实体当前是否携带任意物品（用于判断事件是否被原版接受）。</summary>
        public static bool IsCarryingAnyItem(uint entityId)
        {
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return false;
                }
                ServerPlayerAttachmentCarrier carrier = FindCarrier(entry.m_GameObject);
                if (carrier == null)
                {
                    return false;
                }
                int count = (int)PlayerAttachTarget.COUNT;
                for (int t = 0; t < count; t++)
                {
                    if (carrier.InspectCarriedItem((PlayerAttachTarget)t) != null)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// v0.1.7：物品已被事件松手/放下（不再被角色携带）时，若主机侧容器当前几乎无速度
        /// （原版松手后容器保持 0 速；主机跟随只改位姿不改 velocity），继承客机上报的事件速度，
        /// 让主机物理模拟把物品“甩出去”并同步给客机。已有较大速度（投掷）或已吸附（kinematic）时不覆盖。
        /// </summary>
        private static void ApplyReleasedItemVelocity(ItemBorrow item)
        {
            if (!item.HasEventVelocity || !item.HasContainer || item.Container == null)
            {
                return;
            }
            Rigidbody container = item.Container;
            if (container.isKinematic || container.velocity.sqrMagnitude >= 0.25f)
            {
                return;
            }
            container.velocity = item.EventVelocity;
        }

        private static ServerPlayerAttachmentCarrier FindCarrier(GameObject go)
        {
            if (go == null)
            {
                return null;
            }
            ServerPlayerAttachmentCarrier carrier = go.GetComponent<ServerPlayerAttachmentCarrier>();
            if (carrier == null)
            {
                carrier = go.GetComponentInParent<ServerPlayerAttachmentCarrier>();
            }
            if (carrier == null)
            {
                carrier = go.GetComponentInChildren<ServerPlayerAttachmentCarrier>(true);
            }
            return carrier;
        }

        private static List<ItemBorrow> CaptureHeldItems(ServerPlayerAttachmentCarrier carrier)
        {
            if (carrier == null)
            {
                return null;
            }
            List<ItemBorrow> items = null;
            int count = (int)PlayerAttachTarget.COUNT;
            for (int t = 0; t < count; t++)
            {
                GameObject itemGo = carrier.InspectCarriedItem((PlayerAttachTarget)t);
                if (itemGo == null)
                {
                    continue;
                }
                if (items != null)
                {
                    bool duplicate = false;
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (ReferenceEquals(items[i].ItemGo, itemGo))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate)
                    {
                        continue;
                    }
                }

                ItemBorrow item = new ItemBorrow();
                item.Active = true;
                item.AttachTarget = t;
                item.ItemGo = itemGo;
                try
                {
                    uint itemEntityId = EntitySerialisationRegistry.GetId(itemGo);
                    if (itemEntityId != 0)
                    {
                        item.HasEntityId = true;
                        item.EntityId = itemEntityId;
                    }
                }
                catch
                {
                    item.HasEntityId = false;
                }
                item.ItemTransform = itemGo.transform;
                item.ItemPosition = itemGo.transform.position;
                item.ItemRotation = itemGo.transform.rotation;

                ServerPhysicalAttachment attachment = itemGo.GetComponent<ServerPhysicalAttachment>();
                if (attachment == null)
                {
                    attachment = itemGo.GetComponentInChildren<ServerPhysicalAttachment>(true);
                }
                if (attachment != null)
                {
                    Rigidbody container = attachment.AccessRigidbody();
                    if (container != null)
                    {
                        item.HasContainer = true;
                        item.Container = container;
                        item.ContainerTransform = container.transform;
                        item.ContainerPosition = container.transform.position;
                        item.ContainerRotation = container.transform.rotation;
                        item.ContainerVelocity = container.velocity;
                        item.ContainerAngularVelocity = container.angularVelocity;
                    }
                }

                if (items == null)
                {
                    items = new List<ItemBorrow>(count);
                }
                items.Add(item);
            }
            return items;
        }

        private static bool IsStillHeldBy(ServerPlayerAttachmentCarrier carrier, ItemBorrow item)
        {
            if (carrier == null || item.ItemGo == null)
            {
                return false;
            }
            GameObject held = carrier.InspectCarriedItem((PlayerAttachTarget)item.AttachTarget);
            return ReferenceEquals(held, item.ItemGo);
        }
    }
}
