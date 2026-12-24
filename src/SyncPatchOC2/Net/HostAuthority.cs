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

        /// <summary>单个携带物品的借用前快照（物品本体 + 物理容器；v0.2.1 不涉及任何速度）。</summary>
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
            public Transform ParentTransform;
            public Vector3 ItemLocalPosition;
            public Quaternion ItemLocalRotation;
            public bool HasContainer;
            public Rigidbody Container;
            public Transform ContainerTransform;
            public Vector3 ContainerPosition;
            public Quaternion ContainerRotation;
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
        /// v0.2.1（对齐参照路线）：仅当调用方确认为 Throw/Take 且主机侧物品校验通过时，
        /// 才按 eventItemPosition/eventItemForward 精确摆放该物品（hasEventItem=true）；
        /// Place 只借角色姿态，物品随角色刚体变换移动。不写入/不继承任何物品速度。
        /// 距离超过 MaxEventPoseDistanceMeters 时不借用（返回 false，保留原版输入）。
        /// 成功后由 EndEventPoseBorrow 在 OnChefEvent 返回时还原角色；父节点未变的物品一并还原，
        /// 已脱离（投出/放下）的物品留在事件位姿交给原版物理。
        /// </summary>
        public static bool TryBeginEventPoseBorrow(uint entityId, Vector3 targetPosition, Vector3 targetVelocity,
                                                   Vector3 targetForward, PluginConfig config,
                                                   bool hasEventItem, uint eventItemEntityId,
                                                   Vector3 eventItemPosition, Vector3 eventItemForward,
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
                            // v0.2.1：Throw/Take 且主机侧物品校验通过 → 采用客机事件瞬间物品世界位姿（精确落点/起点）
                            desiredPosition = eventItemPosition;
                            Vector3 itemForward = eventItemForward;
                            itemForward.y = 0f;
                            desiredRotation = itemForward.sqrMagnitude > 1e-6f
                                ? Quaternion.LookRotation(itemForward.normalized, Vector3.up)
                                : deltaRotation * item.ItemRotation;
                            usedExactItem = true;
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
        /// 事件姿态还原（Postfix）：写回角色原值；v0.2.1（对齐参照路线）对物品只判断
        /// “父节点是否仍是借用前那个（仍挂在角色手下）”——是则还原 local 位姿与容器，
        /// 已脱离（投出/放下/转移）的物品留在事件位姿交给原版物理；全程不写任何速度。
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
                        if (item.ItemTransform == null || item.ItemTransform.parent != item.ParentTransform)
                        {
                            // 父节点已变（已投出/放下/转移）→ 保留在事件位姿，不拉回主机旧位置
                            continue;
                        }
                        item.ItemTransform.localPosition = item.ItemLocalPosition;
                        item.ItemTransform.localRotation = item.ItemLocalRotation;
                        if (item.HasContainer && item.Container != null)
                        {
                            if (item.ContainerTransform != null)
                            {
                                item.ContainerTransform.position = item.ContainerPosition;
                                item.ContainerTransform.rotation = item.ContainerRotation;
                            }
                            item.Container.position = item.ContainerPosition;
                            item.Container.rotation = item.ContainerRotation;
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
        /// v0.2.1 主机：校验并取该厨师当前挂在手上的物品实体（Default 槽），条件与参照路线一致：
        /// 携带物非空、ServerPhysicalAttachment.IsAttached()、物品 transform 是厨师 transform 的子节点；
        /// expectItemEntityId != 0（Throw 事件的 msg.EntityID）时还要求与携带物实体一致。
        /// 任一不满足返回 false（事件物品位姿不借用，按原版处理）。
        /// </summary>
        public static bool TryGetAttachedHeldItem(uint chefEntityId, uint expectItemEntityId, out uint itemEntityId)
        {
            itemEntityId = 0;
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(chefEntityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return false;
                }
                GameObject chefGo = entry.m_GameObject;
                ServerPlayerAttachmentCarrier carrier = FindCarrier(chefGo);
                if (carrier == null)
                {
                    return false;
                }
                GameObject itemGo = carrier.InspectCarriedItem(PlayerAttachTarget.Default);
                if (itemGo == null || !itemGo.transform.IsChildOf(chefGo.transform))
                {
                    return false;
                }
                ServerPhysicalAttachment attachment = itemGo.GetComponent<ServerPhysicalAttachment>();
                if (attachment == null)
                {
                    attachment = itemGo.GetComponentInChildren<ServerPhysicalAttachment>(true);
                }
                if (attachment == null || !attachment.IsAttached())
                {
                    return false;
                }
                uint id = EntitySerialisationRegistry.GetId(itemGo);
                if (id == 0)
                {
                    return false;
                }
                if (expectItemEntityId != 0 && expectItemEntityId != id)
                {
                    return false;
                }
                itemEntityId = id;
                return true;
            }
            catch (Exception ex)
            {
                if (s_Log != null)
                {
                    s_Log.Debug("携带物校验异常：" + ex.GetType().Name);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.event_item", ex);
                }
                return false;
            }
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
                item.ParentTransform = itemGo.transform.parent;
                item.ItemLocalPosition = itemGo.transform.localPosition;
                item.ItemLocalRotation = itemGo.transform.localRotation;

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
    }
}
