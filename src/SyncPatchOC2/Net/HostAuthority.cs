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
    /// 主机侧权威操作（B1 定案）：
    /// - 归属校验：实体对应的 ServerChefSynchroniser.m_Owner == 消息来源 sessionUser
    /// - 物理对齐：把 chef 刚体对齐到客机自报坐标，限速 + 限距防瞬移
    /// 不改 BuildMessageForRecipient：对齐后原版逻辑自然从刚体读新位置下发。
    /// </summary>
    internal static class HostAuthority
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private static LogRouter s_Log;
        private static FieldInfo s_OwnerField;
        private static CircuitBreaker s_Circuit;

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

        /// <summary>
        /// 物理对齐（B1）：距离在安全阈值内直接 MovePosition 到自报坐标（客机权威必须精确跟随，
        /// 限速只用于超距追赶，防止正常移动下永远追不上）。超距时限速逼近，防瞬移穿墙。
        /// 返回对齐后的剩余偏差（米），供软切换收敛判断；-1 表示对齐失败。
        /// </summary>
        public static float ApplyPosition(uint entityId, Vector3 targetPosition, Vector3 targetVelocity, PluginConfig config)
        {
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return -1f;
                }

                Rigidbody rb = entry.m_GameObject.GetComponent<Rigidbody>();
                if (rb == null)
                {
                    return -1f;
                }

                Vector3 current = rb.position;
                float distance = (targetPosition - current).magnitude;
                float maxSnap = Mathf.Max(0.1f, config.MaxSnapDistanceMeters.Value);
                float maxSpeed = Mathf.Max(0.1f, config.MaxCorrectionSpeed.Value);

                if (distance > maxSnap)
                {
                    // 超距：限速逼近，防瞬移穿墙；本轮不视为收敛
                    float maxStep = maxSpeed * Time.fixedDeltaTime;
                    rb.MovePosition(Vector3.MoveTowards(current, targetPosition, maxStep));
                    return distance;
                }

                // 安全阈值内：精确对齐到客机自报坐标（客机权威）
                rb.MovePosition(targetPosition);
                if (targetVelocity.sqrMagnitude > 0f)
                {
                    rb.velocity = Vector3.ClampMagnitude(targetVelocity, maxSpeed);
                }
                return 0f;
            }
            catch (Exception ex)
            {
                if (s_Log != null)
                {
                    s_Log.Debug("物理对齐异常：" + ex.GetType().Name + " " + ex.Message);
                }
                if (s_Circuit != null)
                {
                    s_Circuit.Record("host.align", ex);
                }
                return -1f;
            }
        }
    }
}
