using BitStream;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// Example 通道 payload（A1 定案）：opcode 区分 hello / ack / coord / converged / heartbeat。
    /// 通过覆盖 SerialisationRegistry&lt;MessageType&gt; 的 Example 注册生效，不新增协议枚举。
    /// 注意：MessageType.Example 本体未被游戏注册为任何消息，收到时原版 Deserialise 会返回 false，
    /// 因此覆盖不会破坏原版行为；本插件 postfix 在 MultiplayerController.Awake 之后注册。
    /// </summary>
    internal sealed class SyncMessage : Serialisable
    {
        public const byte OpcodeHello = 1;
        public const byte OpcodeAck = 2;
        public const byte OpcodeCoord = 3;
        public const byte OpcodeConverged = 4;
        public const byte OpcodeHeartbeat = 5;

        public const ushort ProtocolVersion = 1;

        public byte Opcode;
        public ushort Version;
        public uint EntityId;
        public Vector3 Position;
        public Vector3 Velocity;
        public float NetworkTime;
        public float ClientTimeStamp;
        public bool Ready;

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
            return true;
        }

        public static SyncMessage Hello()
        {
            return new SyncMessage { Opcode = OpcodeHello, Version = ProtocolVersion };
        }

        public static SyncMessage Ack(uint entityId)
        {
            return new SyncMessage { Opcode = OpcodeAck, Version = ProtocolVersion, EntityId = entityId, Ready = true };
        }

        public static SyncMessage Coord(uint entityId, Vector3 position, Vector3 velocity, float networkTime, float clientTimeStamp)
        {
            return new SyncMessage
            {
                Opcode = OpcodeCoord,
                Version = ProtocolVersion,
                EntityId = entityId,
                Position = position,
                Velocity = velocity,
                NetworkTime = networkTime,
                ClientTimeStamp = clientTimeStamp
            };
        }

        public static SyncMessage Converged(uint entityId)
        {
            return new SyncMessage { Opcode = OpcodeConverged, Version = ProtocolVersion, EntityId = entityId, Ready = true };
        }

        public static SyncMessage Heartbeat()
        {
            return new SyncMessage { Opcode = OpcodeHeartbeat, Version = ProtocolVersion };
        }
    }
}
