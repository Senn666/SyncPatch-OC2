using BitStream;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道 payload（A1 定案）：opcode 区分 hello / ack / coord / converged(停用) / heartbeat / echo。
    /// 报文布局保持 v3 不变，但语义在 v4 变更，因此 ProtocolVersion=4（旧版包直接丢弃并在日志限流提示）：
    /// - 主机不再硬对齐 coord，coord 只用于姿态缓存/偏差诊断/看门狗；
    /// - Ack.Ready=false 表示主机看门狗撤销干预，客机收到后立刻恢复原版纠正；
    /// - Heartbeat 的 EchoTime 字段复用为客机上报的最近 RTT（秒，仅供主机看门狗静置判据参考）。
    /// </summary>
    internal sealed class SyncMessage : Serialisable
    {
        public const byte OpcodeHello = 1;
        public const byte OpcodeAck = 2;
        public const byte OpcodeCoord = 3;
        public const byte OpcodeConverged = 4; // v0.1.3 起停用（保留编号）
        public const byte OpcodeHeartbeat = 5;
        public const byte OpcodeEcho = 6;
        public const byte OpcodeEventItem = 7; // v0.1.6：投掷/放置事件瞬间的物品实体位姿（复用同一报文布局，旧版按未知 opcode 忽略）

        public const ushort ProtocolVersion = 4;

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
                                        uint seq, bool isEvent)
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
                IsEvent = isEvent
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
        /// v0.1.6 事件物品位姿：复用既有布局（不改 wire format）——
        /// EntityId=厨师实体，LastSeq=物品实体，Position=物品世界位置，Velocity=物品刚体速度，
        /// Forward=物品水平朝向，Seq=事件物品包独立序号。旧版收到未知 opcode 直接忽略，仍按 v4 兼容。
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
