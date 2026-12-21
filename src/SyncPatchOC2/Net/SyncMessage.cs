using BitStream;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道 payload（A1 定案）：opcode 区分 hello / ack / coord / converged / heartbeat / echo。
    /// 通过覆盖 SerialisationRegistry&lt;MessageType&gt; 的 Example 注册生效，不新增协议枚举。
    /// 注意：MessageType.Example 本体未被游戏注册为任何消息，收到时原版 Deserialise 会返回 false，
    /// 因此覆盖不会破坏原版行为；本插件 postfix 在 MultiplayerController.Awake 之后注册。
    /// B2-1：ProtocolVersion=2，新增 Seq/EchoTime/LastSeq 用于 RTT 与丢包诊断；旧版本包直接丢弃。
    /// v3（v0.1.1）：新增 Forward（朝向）与 IsEvent（事件瞬间补发标记）；协议号升 3，旧版包丢弃。
    /// </summary>
    internal sealed class SyncMessage : Serialisable
    {
        public const byte OpcodeHello = 1;
        public const byte OpcodeAck = 2;
        public const byte OpcodeCoord = 3;
        public const byte OpcodeConverged = 4;
        public const byte OpcodeHeartbeat = 5;
        public const byte OpcodeEcho = 6;

        public const ushort ProtocolVersion = 3;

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

        public static SyncMessage Ack(uint entityId, uint lastSeq)
        {
            return new SyncMessage
            {
                Opcode = OpcodeAck,
                Version = ProtocolVersion,
                EntityId = entityId,
                Ready = true,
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

        public static SyncMessage Converged(uint entityId, uint lastSeq)
        {
            return new SyncMessage
            {
                Opcode = OpcodeConverged,
                Version = ProtocolVersion,
                EntityId = entityId,
                Ready = true,
                LastSeq = lastSeq
            };
        }

        public static SyncMessage Heartbeat(uint seq)
        {
            return new SyncMessage { Opcode = OpcodeHeartbeat, Version = ProtocolVersion, Seq = seq };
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
