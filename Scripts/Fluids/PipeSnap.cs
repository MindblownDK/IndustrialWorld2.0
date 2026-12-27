// Assets/Scripts/VoxelEngine/Fluids/PipeSnap.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║        MAGNETIC ENDPOINT SNAPPING + CLIP REJECTION (21.3.0)       ║
// ║                                                                  ║
// ║  A pipe mates flange to flange: the new segment's entry face goes  ║
// ║  exactly onto the neighbour's open port position, and its barrel   ║
// ║  runs along that port's outward normal. The rotation key spins the  ║
// ║  fitting around the mated port axis, so an elbow points left,       ║
// ║  right, up or down without ever leaving the port.                   ║
// ║                                                                  ║
// ║  The same class refuses a pose whose barrel would pass through a    ║
// ║  hull, a machine or the ground. Pipes never block pipes: two        ║
// ║  segments that meet face to face are the normal case, not a clash.  ║
// ║                                                                  ║
// ║  Ports come from LiquidPipeMeshBuilder.GetLocalEndpoints - the one  ║
// ║  published answer - and are cached per variant/length, so a snap    ║
// ║  costs no allocation.                                              ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Gas;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    public static class PipeSnap
    {
        /// <summary>How close the aim has to be to an open port to grip it.</summary>
        public const float SnapRadius = 0.85f;

        /// <summary>How close two ports have to be to count as mated (or as sealing one).</summary>
        public const float MateTolerance = 0.14f;

        private static readonly Dictionary<int, LiquidPipeMeshBuilder.EndpointInfo[]> s_portCache =
            new Dictionary<int, LiquidPipeMeshBuilder.EndpointInfo[]>(16);
        private static readonly List<Vector3> s_samples = new List<Vector3>(64);
        private static readonly Collider[] s_overlap = new Collider[12];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() 
        {
            s_portCache.Clear();
            s_samples.Clear();
        }

        // ── Ports ────────────────────────────────────────────────────────────

        private static LiquidPipeMeshBuilder.EndpointInfo[] PortsOf(LiquidPipeVariant variant, int straightLength)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int key = ((int)variant * 8) + step;
            if (s_portCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var list = LiquidPipeMeshBuilder.GetLocalEndpoints(variant, step);
            var array = list.ToArray();
            s_portCache[key] = array;
            return array;
        }

        /// <summary>World position and outward normal of one port of a placed pipe.</summary>
        public static bool TryGetPortPose(WaterPipe pipe, int index, out Vector3 position, out Vector3 normal, out Vector3 up)
        {
            position = default; normal = default; up = default;
            if (pipe == null) return false;
            var ports = PortsOf(pipe.variant, pipe.straightLength);
            if (index < 0 || index >= ports.Length) return false;
            Transform t = pipe.transform;
            position = t.TransformPoint(ports[index].Position);
            normal = t.TransformDirection(ports[index].Normal).normalized;
            up = t.TransformDirection(ports[index].Up).normalized;
            return true;
        }

        /// <summary>World position and outward normal of one port of a placed gas pipe.</summary>
        public static bool TryGetPortPose(GasPipe pipe, int index, out Vector3 position, out Vector3 normal, out Vector3 up)
        {
            position = default; normal = default; up = default;
            if (pipe == null) return false;
            var ports = PortsOf(pipe.variant, pipe.straightLength);
            if (index < 0 || index >= ports.Length) return false;
            Transform t = pipe.transform;
            position = t.TransformPoint(ports[index].Position);
            normal = t.TransformDirection(ports[index].Normal).normalized;
            up = t.TransformDirection(ports[index].Up).normalized;
            return true;
        }

        /// <summary>True when something else already sits on this port position.</summary>
        public static bool IsPortMated(Vector3 worldPort, Object exclude)
        {
            float tolerance = MateTolerance * MateTolerance;

            for (int i = 0; i < WaterPipe.All.Count; i++)
            {
                var pipe = WaterPipe.All[i];
                if (pipe == null || ReferenceEquals(pipe, exclude)) continue;
                var ports = PortsOf(pipe.variant, pipe.straightLength);
                for (int p = 0; p < ports.Length; p++)
                {
                    Vector3 world = pipe.transform.TransformPoint(ports[p].Position);
                    if ((world - worldPort).sqrMagnitude <= tolerance) return true;
                }
            }

            for (int i = 0; i < GasPipe.All.Count; i++)
            {
                var pipe = GasPipe.All[i];
                if (pipe == null || ReferenceEquals(pipe, exclude)) continue;
                var ports = PortsOf(pipe.variant, pipe.straightLength);
                for (int p = 0; p < ports.Length; p++)
                {
                    Vector3 world = pipe.transform.TransformPoint(ports[p].Position);
                    if ((world - worldPort).sqrMagnitude <= tolerance) return true;
                }
            }

            return false;
        }

        // ── Snap ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Grips the open port nearest the aim and returns the flush pose for a new segment:
        /// entry face on the port, barrel along the port's outward normal, spun by the rotate
        /// key around that same axis so a bend keeps its seat.
        /// </summary>
        public static bool TryResolvePose(PipeFamily family, Vector3 aim, int rollSteps,
            out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;

            bool wantGas = family == PipeFamily.Gas;
            float bestSqr = SnapRadius * SnapRadius;
            bool found = false;
            Vector3 bestPosition = default;
            Vector3 bestNormal = default;
            Vector3 bestUp = default;
            Object bestOwner = null;

            if (wantGas)
            {
                for (int i = 0; i < GasPipe.All.Count; i++)
                {
                    var pipe = GasPipe.All[i];
                    if (pipe == null) continue;
                    var ports = PortsOf(pipe.variant, pipe.straightLength);
                    for (int p = 0; p < ports.Length; p++)
                    {
                        if (!TryGetPortPose(pipe, p, out Vector3 portPos, out Vector3 portNormal, out Vector3 portUp)) continue;
                        float d = (portPos - aim).sqrMagnitude;
                        if (d > bestSqr) continue;
                        bestSqr = d;
                        bestPosition = portPos;
                        bestNormal = portNormal;
                        bestUp = portUp;
                        bestOwner = pipe;
                        found = true;
                    }
                }
            }
            else
            {
                for (int i = 0; i < WaterPipe.All.Count; i++)
                {
                    var pipe = WaterPipe.All[i];
                    if (pipe == null) continue;
                    var ports = PortsOf(pipe.variant, pipe.straightLength);
                    for (int p = 0; p < ports.Length; p++)
                    {
                        if (!TryGetPortPose(pipe, p, out Vector3 portPos, out Vector3 portNormal, out Vector3 portUp)) continue;
                        float d = (portPos - aim).sqrMagnitude;
                        if (d > bestSqr) continue;
                        bestSqr = d;
                        bestPosition = portPos;
                        bestNormal = portNormal;
                        bestUp = portUp;
                        bestOwner = pipe;
                        found = true;
                    }
                }
            }

            if (!found) return false;
            // An already mated port is not a socket, it is a joint.
            if (IsPortMated(bestPosition, bestOwner)) return false;

            position = bestPosition;
            rotation = BuildMateRotation(bestNormal, bestUp, rollSteps);
            return true;
        }

        /// <summary>
        /// The pose that puts a segment's entry face on a port whose outward normal is
        /// <paramref name="outward"/>: the barrel runs with the normal, and the roll key turns
        /// the fitting around that axis in clean 90 degree steps.
        /// </summary>
        public static Quaternion BuildMateRotation(Vector3 outward, Vector3 referenceUp, int rollSteps)
        {
            Vector3 forward = outward.sqrMagnitude > 1e-5f ? outward.normalized : Vector3.forward;
            Vector3 up = referenceUp;
            if (up.sqrMagnitude < 1e-5f || Mathf.Abs(Vector3.Dot(up, forward)) > 0.95f)
                up = Mathf.Abs(Vector3.Dot(forward, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            up = Vector3.ProjectOnPlane(up, forward).normalized;
            if (up.sqrMagnitude < 1e-5f) up = Vector3.Cross(forward, Vector3.right).normalized;

            if (rollSteps != 0)
                up = Quaternion.AngleAxis(rollSteps * 90f, forward) * up;
            return Quaternion.LookRotation(forward, up);
        }

        // ── Clip test ────────────────────────────────────────────────────────

        /// <summary>
        /// True when the candidate barrel would run through something solid. The flange zone
        /// at each port is skipped so a segment can still sit flush against the hull face it
        /// is bolted to, and pipes are ignored entirely so a mating pair never rejects itself.
        /// </summary>
        public static bool IsBlocked(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, int layerMask, Transform selfRoot)
        {
            float radius = LiquidPipeMeshBuilder.BarrelRadiusFor(family) * 0.92f;
            var ports = PortsOf(variant, straightLength);

            LiquidPipeMeshBuilder.SampleCentreline(variant, straightLength, s_samples);
            for (int i = 0; i < s_samples.Count; i++)
            {
                Vector3 local = s_samples[i];
                if (IsNearPort(local, ports)) continue;

                Vector3 world = position + rotation * local;
                int count = Physics.OverlapSphereNonAlloc(world, radius, s_overlap,
                    layerMask, QueryTriggerInteraction.Ignore);
                for (int c = 0; c < count; c++)
                {
                    Collider collider = s_overlap[c];
                    s_overlap[c] = null;
                    if (collider == null || collider.isTrigger) continue;
                    if (collider.GetComponentInParent<WaterPipe>() != null) continue;
                    if (collider.GetComponentInParent<GasPipe>() != null) continue;
                    if (collider.GetComponentInParent<MaritimePortFacing>() != null) continue;
                    // The builder's own capsule is never a wall.
                    if (selfRoot != null && collider.transform.IsChildOf(selfRoot)) continue;
                    return true;
                }
            }
            return false;
        }

        private static bool IsNearPort(Vector3 local, LiquidPipeMeshBuilder.EndpointInfo[] ports)
        {
            const float zone = 0.13f;
            for (int p = 0; p < ports.Length; p++)
                if ((ports[p].Position - local).sqrMagnitude <= zone * zone) return true;
            return false;
        }
    }
}
