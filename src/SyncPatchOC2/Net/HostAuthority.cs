using System;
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
    /// 主机侧权威辅助（v0.1.3 按需介入）：
    /// - 归属校验：实体对应的 ServerChefSynchroniser.m_Owner == 消息来源 sessionUser
    /// - 只读偏差测量：主机原版模拟位置与客机上报位置的距离（不再硬对齐、不写刚体）
    /// - 事件瞬间姿态借用：原版 OnChefEvent 处理前临时写入客机事件瞬间位姿，调用返回后立刻还原
    /// 不改 BuildMessageForRecipient、不改物品判定：位置与朝向均沿用原版模拟作为显示路径。
    /// </summary>
    internal static class HostAuthority
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private static LogRouter s_Log;
        private static FieldInfo s_OwnerField;
        private static FieldInfo s_ControlsEntityField;
        private static bool s_ControlsEntityLookedUp;
        private static CircuitBreaker s_Circuit;

        /// <summary>事件姿态借用快照：Prefix 保存原值并临时写入，Postfix 按原值还原。</summary>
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
        /// 只读测量：主机原版模拟位置与客机上报位置的偏差（米），供残差诊断与漂移看门狗；
        /// 不写任何刚体/Transform。实体不存在返回 -1。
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
        /// 距离超过 MaxEventPoseDistanceMeters 时不借用（返回 false，保留原版输入）。
        /// 成功后由 EndEventPoseBorrow 在 OnChefEvent 返回时立刻还原。
        /// </summary>
        public static bool TryBeginEventPoseBorrow(uint entityId, Vector3 targetPosition, Vector3 targetVelocity,
                                                   Vector3 targetForward, PluginConfig config,
                                                   out PoseBorrow borrow)
        {
            borrow = default(PoseBorrow);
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

                borrow.Go = go;
                borrow.TransformPosition = go.transform.position;
                borrow.TransformRotation = go.transform.rotation;
                if (rb != null && !rb.isKinematic)
                {
                    borrow.HasRigidbody = true;
                    borrow.Rb = rb;
                    borrow.RbPosition = rb.position;
                    borrow.RbRotation = rb.rotation;
                    borrow.RbVelocity = rb.velocity;
                }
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

        /// <summary>事件姿态还原（Postfix）：把 Prefix 保存的主机原值写回，其它状态不动。</summary>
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
            }
        }
    }
}
