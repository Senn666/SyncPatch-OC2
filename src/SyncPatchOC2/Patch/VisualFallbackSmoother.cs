using System;
using System.Collections.Generic;
using System.Reflection;
using SyncPatchOC2.Config;
using SyncPatchOC2.Inspection;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Safety;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Patch
{
    /// <summary>
    /// §11 档位③降级兜底表现层平滑（默认关闭，仅客机未握手/未收敛时启用）：
    /// - FixedUpdate 前后差分检测 ClientChefSynchroniser 的纠正跳跃（只读根位置，不改根/物理/速度/位置记录）
    /// - 误差按半衰期衰减，幅度限制 MaxOffsetMeters
    /// - 仅在渲染窗口 Camera.onPreCull 临时偏移子物体 "Chef" 的 localPosition，Camera.onPostRender 立即还原
    /// - 任何异常：立即全量还原 + 停用自身 + 汇入现有熔断
    /// - 互斥：检测到已加载的第三方平滑/防回弹插件程序集则不自启（只看程序集名，不读取其内容）
    /// 主机本地永不启用。
    /// </summary>
    internal static class VisualFallbackSmoother
    {
        private const float MinCorrectionMeters = 0.055f;
        private const float MaxJumpMeters = 1.55f;
        private const float MaxVerticalJump = 0.26f;
        private const float Gain = 0.82f;
        private const float ErrorLifetimeSeconds = 0.32f;
        private const float MinErrorMeters = 0.003f;
        private const float MinErrorSq = MinErrorMeters * MinErrorMeters;
        private const float MaxShiftSq = 4f;

        private sealed class Track
        {
            public ClientChefSynchroniser Owner;
            public Transform Root;
            public Transform Model;
            public Vector2 Error; // 世界空间水平误差 (X, Z)
            public float Age;
            public Transform LastParent;
            public bool Applied;
            public Vector3 OriginalLocalPos;
        }

        private sealed class StepSample
        {
            public Track Track;
            public Vector3 RootWorldPos;
            public Transform Parent;
        }

        private static readonly List<Track> s_Tracks = new List<Track>();
        private static readonly Dictionary<int, StepSample> s_Samples = new Dictionary<int, StepSample>();
        private static PluginConfig s_Config;
        private static LogRouter s_Log;
        private static RoleDetector s_Role;
        private static CircuitBreaker s_Circuit;
        private static FieldInfo s_LocalControlledField;
        private static bool s_Initialised;
        private static bool s_CameraHooked;
        private static bool s_Faulted;
        private static bool s_Blocked;
        private static bool s_CheckedAssemblies;
        private static bool s_LoggedActive;
        private static int s_DrawFrame = -1;

        public static void Initialise(LogRouter log, PluginConfig config, RoleDetector role, CircuitBreaker circuit)
        {
            s_Log = log;
            s_Config = config;
            s_Role = role;
            s_Circuit = circuit;
            s_LocalControlledField = typeof(ClientChefSynchroniser)
                .GetField("m_bLocallyControlled", BindingFlags.Instance | BindingFlags.NonPublic);
            s_Initialised = true;
            // 始终订阅相机回调（回调内 ShouldRun 检查开关）；这样运行中把开关从关改到开也能即时生效。
            SubscribeCamera();
        }

        /// <summary>运行中关闭主开关时调用：立即还原并清空所有视觉偏移，不解除相机订阅。</summary>
        public static void ResetOnDisable()
        {
            if (!s_Initialised)
            {
                return;
            }
            try
            {
                RestoreAllApplied();
                ClearAll();
                s_LoggedActive = false;
            }
            catch
            {
                // 清理异常不抛出
            }
        }

        public static void Shutdown()
        {
            try
            {
                RestoreAllApplied();
            }
            catch
            {
                // 收尾异常忽略
            }
            UnsubscribeCamera();
            s_Tracks.Clear();
            s_Samples.Clear();
            s_LoggedActive = false;
            s_Initialised = false;
        }

        private static void SubscribeCamera()
        {
            if (s_CameraHooked)
            {
                return;
            }
            Camera.onPreCull += OnPreCull;
            Camera.onPostRender += OnPostRender;
            s_CameraHooked = true;
        }

        private static void UnsubscribeCamera()
        {
            if (!s_CameraHooked)
            {
                return;
            }
            Camera.onPreCull -= OnPreCull;
            Camera.onPostRender -= OnPostRender;
            s_CameraHooked = false;
        }

        private static bool ShouldRun()
        {
            if (!s_Initialised || s_Faulted || s_Blocked || s_Config == null)
            {
                return false;
            }
            if (!s_Config.PatchEnabled.Value || !s_Config.FallbackSmoothEnabled.Value)
            {
                return false;
            }
            if (s_Role == null || !s_Role.IsClient)
            {
                return false;
            }
            // 正常生效路径不启用；熔断降级时即使残留 acked/converged 也视为未生效（RunCorrection 已放行原版）
            if (!PatchRuntime.IsTripped && PatchRuntime.IsClientEffective)
            {
                return false;
            }
            CheckAssembliesOnce();
            return !s_Blocked;
        }

        private static void CheckAssembliesOnce()
        {
            if (s_CheckedAssemblies)
            {
                return;
            }
            s_CheckedAssemblies = true;
            try
            {
                string own = typeof(VisualFallbackSmoother).Assembly.GetName().Name;
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    Assembly asm = assemblies[i];
                    if (asm == null)
                    {
                        continue;
                    }
                    string name = asm.GetName().Name;
                    if (string.IsNullOrEmpty(name) || name == own)
                    {
                        continue;
                    }
                    string lower = name.ToLowerInvariant();
                    if (lower.Contains("smooth") || lower.Contains("rubber") ||
                        lower.Contains("jitter") || lower.Contains("snap"))
                    {
                        s_Blocked = true;
                        if (s_Log != null)
                        {
                            s_Log.Info("降级兜底平滑：检测到已加载的平滑/防回弹类插件程序集 " + name + "，保守不自启（互斥）");
                        }
                        return;
                    }
                }
            }
            catch
            {
                // 互斥检测失败按未发现处理
            }
        }

        /// <summary>ClientChefSynchroniser.FixedUpdate 前缀：只记录根位置与父物体，不改任何状态。</summary>
        public static void BeforeFixedUpdate(ClientChefSynchroniser instance)
        {
            if (instance == null)
            {
                return;
            }
            int id = instance.GetInstanceID();
            try
            {
                if (!ShouldRun() || !IsLocallyControlled(instance))
                {
                    s_Samples.Remove(id);
                    return;
                }
                Track t = GetOrCreateTrack(instance);
                if (t == null || !IsTrackUsable(t))
                {
                    s_Samples.Remove(id);
                    return;
                }
                t.LastParent = t.Root.parent;
                StepSample sample = new StepSample();
                sample.Track = t;
                sample.RootWorldPos = t.Root.position;
                sample.Parent = t.Root.parent;
                s_Samples[id] = sample;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>ClientChefSynchroniser.FixedUpdate 后缀：差分检测纠正跳跃并累积视觉补偿误差。</summary>
        public static void AfterFixedUpdate(ClientChefSynchroniser instance)
        {
            if (instance == null)
            {
                return;
            }
            int id = instance.GetInstanceID();
            StepSample sample;
            if (!s_Samples.TryGetValue(id, out sample))
            {
                return;
            }
            s_Samples.Remove(id);
            try
            {
                if (sample == null || sample.Track == null)
                {
                    return;
                }
                Track t = sample.Track;
                if (!ShouldRun())
                {
                    ClearTrackError(t);
                    return;
                }
                if (!IsTrackUsable(t) || t.Root.parent != sample.Parent)
                {
                    ClearTrackError(t);
                    return;
                }
                Vector3 d = t.Root.position - sample.RootWorldPos;
                if (!Finite(d.x) || !Finite(d.y) || !Finite(d.z))
                {
                    ClearTrackError(t);
                    return;
                }
                if (Mathf.Abs(d.y) > MaxVerticalJump || (d.x * d.x + d.z * d.z) > MaxJumpMeters * MaxJumpMeters)
                {
                    // 掉落/传送/大幅回卷：视作不连续，清空误差
                    ClearTrackError(t);
                    return;
                }
                if ((d.x * d.x + d.z * d.z) < MinCorrectionMeters * MinCorrectionMeters)
                {
                    return;
                }
                float limit = Mathf.Clamp(s_Config.FallbackMaxOffsetMeters.Value, 0.05f, 0.65f);
                t.Error.x -= Gain * d.x;
                t.Error.y -= Gain * d.z;
                float sq = t.Error.sqrMagnitude;
                if (sq > 1e-8f && sq > limit * limit)
                {
                    float scale = limit / Mathf.Sqrt(sq);
                    t.Error.x *= scale;
                    t.Error.y *= scale;
                }
                t.Age = 0f;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>每帧由 PatchRuntime 调用：衰减误差、清理失效对象、兜底还原上一帧未还原的偏移。</summary>
        public static void Tick(float dt)
        {
            try
            {
                if (!s_Initialised)
                {
                    return;
                }
                if (s_DrawFrame >= 0 && Time.frameCount != s_DrawFrame)
                {
                    RestoreAllApplied();
                }
                if (!ShouldRun())
                {
                    ClearAll();
                    s_LoggedActive = false;
                    return;
                }
                if (!s_LoggedActive)
                {
                    s_LoggedActive = true;
                    if (s_Log != null)
                    {
                        s_Log.Info("降级兜底平滑启用：客机当前未生效，仅渲染期临时偏移 Chef 子物体（不写物理/速度/位置记录）");
                    }
                }
                if (!(dt > 0f && dt <= 0.095f) || Time.timeScale <= 0f)
                {
                    for (int i = 0; i < s_Tracks.Count; i++)
                    {
                        ClearTrackError(s_Tracks[i]);
                    }
                    return;
                }
                float halfLife = Mathf.Max(5f, s_Config.FallbackHalfLifeMs.Value) * 0.001f;
                float k = (float)Math.Exp(-0.69314718056f * dt / halfLife);
                for (int i = s_Tracks.Count - 1; i >= 0; i--)
                {
                    Track t = s_Tracks[i];
                    if (t == null || t.Owner == null || !IsTrackUsable(t) ||
                        !t.Owner.enabled || !t.Root.gameObject.activeInHierarchy)
                    {
                        RestoreTrack(t);
                        s_Tracks.RemoveAt(i);
                        continue;
                    }
                    if (t.Root.parent != t.LastParent)
                    {
                        // 父物体切换（平台/挂点）清空误差
                        RestoreTrack(t);
                        t.Error = Vector2.zero;
                        t.Age = 0f;
                        t.LastParent = t.Root.parent;
                        continue;
                    }
                    if (t.Error.x == 0f && t.Error.y == 0f)
                    {
                        continue;
                    }
                    t.Age += dt;
                    t.Error.x *= k;
                    t.Error.y *= k;
                    if (t.Age >= ErrorLifetimeSeconds || t.Error.sqrMagnitude < MinErrorSq ||
                        !Finite(t.Error.x) || !Finite(t.Error.y))
                    {
                        t.Error = Vector2.zero;
                        t.Age = 0f;
                    }
                }
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void OnPreCull(Camera cam)
        {
            try
            {
                if (!s_Initialised || s_Faulted || !ShouldRun())
                {
                    return;
                }
                for (int i = 0; i < s_Tracks.Count; i++)
                {
                    Track t = s_Tracks[i];
                    if (t == null || t.Applied || !IsTrackUsable(t))
                    {
                        continue;
                    }
                    if (t.Error.x == 0f && t.Error.y == 0f)
                    {
                        continue;
                    }
                    Vector3 shift = t.Root.InverseTransformVector(new Vector3(t.Error.x, 0f, t.Error.y));
                    if (!Finite(shift.x) || !Finite(shift.y) || !Finite(shift.z) || shift.sqrMagnitude > MaxShiftSq)
                    {
                        continue;
                    }
                    t.OriginalLocalPos = t.Model.localPosition;
                    t.Model.localPosition = t.OriginalLocalPos + shift;
                    t.Applied = true;
                    s_DrawFrame = Time.frameCount;
                }
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void OnPostRender(Camera cam)
        {
            try
            {
                RestoreAllApplied();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void RestoreAllApplied()
        {
            bool any = false;
            for (int i = 0; i < s_Tracks.Count; i++)
            {
                Track t = s_Tracks[i];
                if (t != null && t.Applied)
                {
                    RestoreTrack(t);
                }
                if (t != null && t.Applied)
                {
                    any = true;
                }
            }
            if (!any)
            {
                s_DrawFrame = -1;
            }
        }

        private static void RestoreTrack(Track t)
        {
            if (t == null || !t.Applied)
            {
                return;
            }
            try
            {
                if (t.Model != null)
                {
                    t.Model.localPosition = t.OriginalLocalPos;
                }
            }
            catch
            {
                // 还原失败时由全局 Fail 兜底前先吞掉
            }
            t.Applied = false;
        }

        private static void ClearTrackError(Track t)
        {
            if (t == null)
            {
                return;
            }
            RestoreTrack(t);
            t.Error = Vector2.zero;
            t.Age = 0f;
        }

        private static void ClearAll()
        {
            for (int i = 0; i < s_Tracks.Count; i++)
            {
                ClearTrackError(s_Tracks[i]);
            }
            s_Samples.Clear();
        }

        private static Track GetOrCreateTrack(ClientChefSynchroniser instance)
        {
            for (int i = 0; i < s_Tracks.Count; i++)
            {
                if (ReferenceEquals(s_Tracks[i].Owner, instance))
                {
                    return s_Tracks[i];
                }
            }
            Transform root = instance.transform;
            if (root == null)
            {
                return null;
            }
            Transform model = root.Find("Chef");
            if (model == null || model == root || model.parent != root || model.GetComponent<Rigidbody>() != null)
            {
                return null;
            }
            Track t = new Track();
            t.Owner = instance;
            t.Root = root;
            t.Model = model;
            t.LastParent = root.parent;
            s_Tracks.Add(t);
            if (s_Log != null)
            {
                s_Log.Info("降级兜底平滑：开始跟踪本地 Chef 子物体（entity=" +
                           SafeName(instance.gameObject) + "）");
            }
            return t;
        }

        private static bool IsLocallyControlled(ClientChefSynchroniser instance)
        {
            if (s_LocalControlledField == null)
            {
                return false;
            }
            try
            {
                return (bool)s_LocalControlledField.GetValue(instance);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsTrackUsable(Track t)
        {
            if (t == null || t.Owner == null || t.Root == null || t.Model == null)
            {
                return false;
            }
            try
            {
                return t.Model.parent == t.Root && t.Root != t.Model &&
                       t.Model.GetComponent<Rigidbody>() == null;
            }
            catch
            {
                return false;
            }
        }

        private static string SafeName(GameObject go)
        {
            try
            {
                return EntitySerialisationRegistry.GetId(go).ToString();
            }
            catch
            {
                return "?";
            }
        }

        private static bool Finite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }

        /// <summary>异常：全量还原 + 一次性停用 + 汇入熔断（不抛出）。</summary>
        private static void Fail(Exception ex)
        {
            if (s_Faulted)
            {
                return;
            }
            s_Faulted = true;
            try
            {
                RestoreAllApplied();
            }
            catch
            {
                // 忽略
            }
            s_Tracks.Clear();
            s_Samples.Clear();
            if (s_Log != null)
            {
                s_Log.Error("降级兜底平滑异常，已停用并还原所有渲染偏移：" + ex.GetType().Name + " " + ex.Message);
            }
            if (s_Circuit != null)
            {
                s_Circuit.Record("fallback.smooth", ex);
            }
        }
    }
}
