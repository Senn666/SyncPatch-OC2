using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>主机侧缓存的一条客机上报表态（位置/速度/朝向），附带到达时刻与是否事件快照。</summary>
    internal struct RemotePose
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 Forward;
        public uint Seq;
        public float ReceivedAt;
        public bool IsEvent;
    }
}
