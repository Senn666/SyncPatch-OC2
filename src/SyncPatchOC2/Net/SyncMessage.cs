using BitStream;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道 payload（A1 定案）：opcode 区分 hello / ack / coord / converged(停用) / heartbeat / echo / eventitem。
    /// 报文布局自 v5 起在末尾增加 1 bit `EffectActive`（客机当前“干预中”效果状态，供主机 HUD 与诊断镜像）；
    /// ProtocolVersion=5（旧版 v4 包直接丢弃并在日志限流提示，v0.2.0 与 ≤v0.1.8 不互通）：
    /// - 默认常驻客机权威：握手后客机持续上报 coord（位置/朝向），主机平滑跟随并同步速度；
    /// - Ack.Ready=false 表示主机看门狗/强制位移撤销干预，客机收到后立刻恢复原版纠正；
    /// - Heartbeat 的 EchoTime 字段复为客机上报的最近 RTT（秒，仅供主机看门狗诊断参考）；
    /// - v0.2.1（协议仍 v5，报文布局不变）：事件物品包只在 Throw/Take 时发送，Seq 必须等于配对的
    ///   事件 coord 的 Seq（主机据此 1:1 绑定同一次事件）；Velocity 字段保留但恒为 0，不再使用。
    /// </summary>
    internal sealed class SyncMessage : Serialisable
    {
        public const byte OpcodeHello = 1;
        public const byte OpcodeAck = 2;
        public const byte OpcodeCoord = 3;
        public const byte OpcodeConverged = 4; // v0.1.3 起停用（保留编号）
        public const byte OpcodeHeartbeat = 5;
        public const byte OpcodeEcho = 6;
        public const byte OpcodeEventItem = 7; // v0.2.1：仅 Throw/Take 事件瞬间的物品实体位姿（Seq 绑定配对事件 coord 的 Seq）

        public const ushort ProtocolVersion = 5;

        public byte Opcode;
        public ushort Version;
        public uint EntityId;
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 Forward;
        public float NetworkTime;
        public float ClientTimeStamp;
        public bool Ready;
        public bool IsEvent;
        /// <summary>v5：客机当前是否处于“干预中”效果状态（含其 2s 保持），仅 coord 有意义。</summary>
        public bool EffectActive;

        // B2-1 诊断字段
        public uint Seq;
        public float EchoTime;   // 客机发包时刻（客机本地 unscaledTime），主机原样回显
        public uint LastSeq;     // 主机最后收到的该客机 seq

        public void Serialise(BitStreamWriter writer)
        {
            writer.Write(Opcode, 8);
            writer.Write(Version, 16);
            writer.Write(EntityId, 10);
            writer.Write(Position.x);
            writer.Write(Position.y);
            writer.Write(Position.z);
            writer.Write(Velocity.x);
            writer.Write(Velocity.y);
            writer.Write(Velocity.z);
            writer.Write(NetworkTime);
            writer.Write(ClientTimeStamp);
            writer.Write(Ready);
            writer.Write(Seq, 32);
            writer.Write(EchoTime);
            writer.Write(LastSeq, 32);
            writer.Write(Forward.x);
            writer.Write(Forward.y);
            writer.Write(Forward.z);
            writer.Write(IsEvent);
            writer.Write(EffectActive);
        }

        public bool Deserialise(BitStreamReader reader)
        {
            Opcode = reader.ReadByte(8);
            Version = (ushort)reader.ReadUInt32(16);
            EntityId = reader.ReadUInt32(10);
            Position = new Vector3(reader.ReadFloat32(), reader.ReadFloat32(), reader.ReadFloat32());
            Velocity = new Vector3(reader.ReadFloat32(), reader.ReadFloat32(), reader.ReadFloat32());
            NetworkTime = reader.ReadFloat32();
            ClientTimeStamp = reader.ReadFloat32();
            Ready = reader.ReadBit();
            Seq = reader.ReadUInt32(32);
            EchoTime = reader.ReadFloat32();
            LastSeq = reader.ReadUInt32(32);
            Forward = new Vector3(reader.ReadFloat32(), reader.ReadFloat32(), reader.ReadFloat32());
            IsEvent = reader.ReadBit();
            EffectActive = reader.ReadBit();
            return true;
        }

        public static SyncMessage Hello()
        {
            return new SyncMessage { Opcode = OpcodeHello, Version = ProtocolVersion };
        }

        /// <summary>握手/心跳应答；ready=false 时表示主机撤销该客机当前干预（看门狗触发）。</summary>
        public static SyncMessage Ack(uint entityId, uint lastSeq, bool ready)
        {
            return new SyncMessage
            {
                Opcode = OpcodeAck,
                Version = ProtocolVersion,
                EntityId = entityId,
                Ready = ready,
                LastSeq = lastSeq
            };
        }

        public static SyncMessage Coord(uint entityId, Vector3 position, Vector3 velocity,
                                        Vector3 forward, float networkTime, float clientTimeStamp,
                                        uint seq, bool isEvent, bool effectActive)
        {
            return new SyncMessage
            {
                Opcode = OpcodeCoord,
                Version = ProtocolVersion,
                EntityId = entityId,
                Position = position,
                Velocity = velocity,
                Forward = forward,
                NetworkTime = networkTime,
                ClientTimeStamp = clientTimeStamp,
                Seq = seq,
                EchoTime = networkTime,
                IsEvent = isEvent,
                EffectActive = effectActive
            };
        }

        /// <summary>客机心跳：EchoTime 复用为客机最近一次测得 RTT（秒），仅供主机看门狗诊断参考。</summary>
        public static SyncMessage Heartbeat(uint seq, float reportedRtt)
        {
            return new SyncMessage
            {
                Opcode = OpcodeHeartbeat,
                Version = ProtocolVersion,
                Seq = seq,
                EchoTime = reportedRtt
            };
        }

        /// <summary>
        /// 事件物品位姿（v0.2.1，复用既有布局、不改 wire format）：
        /// EntityId=厨师实体，LastSeq=物品实体，Position=物品世界位置，Forward=物品水平朝向，
        /// Seq=配对的同一次事件 coord 的 Seq（绑定键）；Velocity 保留恒为 0（不再上报/继承物品速度）。
        /// 仅 Throw/Take 发送（Place 的物品落点交给原版吸附逻辑）。
        /// </summary>
        public static SyncMessage EventItem(uint chefEntityId, uint itemEntityId, Vector3 position, Vector3 velocity,
                                            Vector3 forward, float time, uint seq)
        {
            return new SyncMessage
            {
                Opcode = OpcodeEventItem,
                Version = ProtocolVersion,
                EntityId = chefEntityId,
                LastSeq = itemEntityId,
                Position = position,
                Velocity = velocity,
                Forward = forward,
                ClientTimeStamp = time,
                Seq = seq
            };
        }

        /// <summary>主机回显：带回客机的 seq 与发包时刻，供客机算 RTT 与丢包。</summary>
        public static SyncMessage Echo(uint lastSeq, float echoTime)
        {
            return new SyncMessage
            {
                Opcode = OpcodeEcho,
                Version = ProtocolVersion,
                LastSeq = lastSeq,
                EchoTime = echoTime
            };
        }
    }
}
