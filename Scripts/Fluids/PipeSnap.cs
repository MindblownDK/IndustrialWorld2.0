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
// ║  hull, a machine or the ground. Pipes DO block pipes: two segments   ║
// ║  may meet face to face at opposing open ports and in nothing else -  ║
// ║  a side stab, a barrel crossed mid-run or a flange buried in a wall  ║
// ║  is a clash, and it reads as one.                                    ║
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

        /// <summary>How close a flange has to sit to a published socket to count as plugged in.</summary>
        public const float SocketTolerance = 0.16f;

        /// <summary>How squarely a flange has to face into the thing it is plugged into.</summary>
        public const float MatingFacing = 0.86f;

        /// <summary>Most ports any variant publishes (a cross has four).</summary>
        public const int MaxPorts = 4;

        private static readonly Dictionary<int, LiquidPipeMeshBuilder.EndpointInfo[]> s_portCache =
            new Dictionary<int, LiquidPipeMeshBuilder.EndpointInfo[]>(16);
        private static readonly Collider[] s_overlap = new Collider[32];

        /// <summary>Interpenetration a flush joint is allowed to hide, in metres.</summary>
        private const float OverlapSkin = 0.004f;

        /// <summary>
        /// Axial window a joint is allowed to hide, in metres. Two collinear barrels that
        /// share more than this much length are telescoped into each other, which is the
        /// failure a green ghost halfway down a placed pipe used to be.
        /// </summary>
        public const float FlushSeamTolerance = 0.02f;

        /// <summary>How opposed two joined port normals have to be: 0.95 is a 162 degree pair.</summary>
        public const float OpposingNormalDot = -0.95f;

        /// <summary>How close a flange has to sit to a seat to count as seated in it.</summary>
        private const float SeatTolerance = SocketTolerance * 1.5f;
        private static readonly Collider[] s_socketProbe = new Collider[16];
        private static readonly Dictionary<Transform, Transform[]> s_socketCache =
            new Dictionary<Transform, Transform[]>(32);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset() 
        {
            s_portCache.Clear();
            s_socketCache.Clear();
            s_clearanceValid = false;
            s_clearanceStamp = 0;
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

        // ── Run continuity ──────────────────────────────────────────────────

        /// <summary>
        /// Two placed pipes joined flange to flange: their open ports land on one plane and
        /// face each other. This is the only way two runs are the same run - a barrel lying
        /// against a barrel is not a connection, and a cell-centre proximity guess is not
        /// one either (a 1 m segment puts its far port exactly one cell away from its own
        /// pivot, which is why a chain of segments used to read as a chain of islands).
        /// </summary>
        public static bool PipesMated(WaterPipe a, WaterPipe b)
        {
            if (a == null || b == null || ReferenceEquals(a, b)) return false;
            var left = PortsOf(a.variant, a.straightLength);
            var right = PortsOf(b.variant, b.straightLength);
            Transform ta = a.transform, tb = b.transform;
            for (int i = 0; i < left.Length; i++)
            {
                Vector3 pa = ta.TransformPoint(left[i].Position);
                Vector3 na = ta.TransformDirection(left[i].Normal);
                for (int j = 0; j < right.Length; j++)
                {
                    Vector3 pb = tb.TransformPoint(right[j].Position);
                    if ((pa - pb).sqrMagnitude > MateTolerance * MateTolerance) continue;
                    Vector3 nb = tb.TransformDirection(right[j].Normal);
                    if (Vector3.Dot(na.normalized, nb.normalized) <= -MatingFacing) return true;
                }
            }
            return false;
        }

        /// <inheritdoc cref="PipesMated(WaterPipe,WaterPipe)"/>
        public static bool PipesMated(GasPipe a, GasPipe b)
        {
            if (a == null || b == null || ReferenceEquals(a, b)) return false;
            var left = PortsOf(a.variant, a.straightLength);
            var right = PortsOf(b.variant, b.straightLength);
            Transform ta = a.transform, tb = b.transform;
            for (int i = 0; i < left.Length; i++)
            {
                Vector3 pa = ta.TransformPoint(left[i].Position);
                Vector3 na = ta.TransformDirection(left[i].Normal);
                for (int j = 0; j < right.Length; j++)
                {
                    Vector3 pb = tb.TransformPoint(right[j].Position);
                    if ((pa - pb).sqrMagnitude > MateTolerance * MateTolerance) continue;
                    Vector3 nb = tb.TransformDirection(right[j].Normal);
                    if (Vector3.Dot(na.normalized, nb.normalized) <= -MatingFacing) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A flange seated flat on one of a block's own exterior cell faces and leaving the
        /// block: the generous machine-wall seat a hull engine or tank offers when it has no
        /// authored socket on that face. The plate has to be ON the face plane and inside the
        /// face, and its barrel has to leave outward - so a pipe pointed at a machine across
        /// open air still counts for nothing, and nothing draws without a real run.
        /// </summary>
        public static bool FlangeMeetsBlockFace(WaterPipe pipe,
            List<Vector3> cellCentres, float cellSize)
            => FlangeMeetsFace(pipe, cellCentres, cellSize);

        /// <inheritdoc cref="FlangeMeetsBlockFace(WaterPipe,List{Vector3},float)"/>
        public static bool FlangeMeetsBlockFace(GasPipe pipe,
            List<Vector3> cellCentres, float cellSize)
            => FlangeMeetsFace(pipe, cellCentres, cellSize);

        private static bool FlangeMeetsFace(WaterPipe pipe, List<Vector3> cellCentres, float cellSize)
        {
            if (pipe == null || cellCentres == null || cellSize <= 0.0001f) return false;
            var ports = PortsOf(pipe.variant, pipe.straightLength);
            Transform t = pipe.transform;
            for (int p = 0; p < ports.Length; p++)
            {
                Vector3 pos = t.TransformPoint(ports[p].Position);
                Vector3 normal = t.TransformDirection(ports[p].Normal).normalized;
                for (int i = 0; i < cellCentres.Count; i++)
                    if (FlangeOnCellFace(pos, normal, cellCentres[i], cellSize)) return true;
            }
            return false;
        }

        private static bool FlangeMeetsFace(GasPipe pipe, List<Vector3> cellCentres, float cellSize)
        {
            if (pipe == null || cellCentres == null || cellSize <= 0.0001f) return false;
            var ports = PortsOf(pipe.variant, pipe.straightLength);
            Transform t = pipe.transform;
            for (int p = 0; p < ports.Length; p++)
            {
                Vector3 pos = t.TransformPoint(ports[p].Position);
                Vector3 normal = t.TransformDirection(ports[p].Normal).normalized;
                for (int i = 0; i < cellCentres.Count; i++)
                    if (FlangeOnCellFace(pos, normal, cellCentres[i], cellSize)) return true;
            }
            return false;
        }

        private static bool FlangeOnCellFace(Vector3 flangePosition, Vector3 flangeOutward,
            Vector3 cellCentre, float cellSize)
        {
            Vector3 d = flangePosition - cellCentre;
            float half = cellSize * 0.5f;
            float ax = Mathf.Abs(d.x), ay = Mathf.Abs(d.y), az = Mathf.Abs(d.z);
            int axis = ax >= ay && ax >= az ? 0 : (ay >= az ? 1 : 2);
            float offset = axis == 0 ? d.x : axis == 1 ? d.y : d.z;
            // The plate has to be on this cell's own face plane, not floating a cell away.
            if (Mathf.Abs(Mathf.Abs(offset) - half) > SocketTolerance) return false;
            float lateralA = axis == 0 ? d.y : axis == 1 ? d.x : d.x;
            float lateralB = axis == 0 ? d.z : axis == 1 ? d.z : d.y;
            if (Mathf.Abs(lateralA) > half || Mathf.Abs(lateralB) > half) return false;

            Vector3 faceOut = axis == 0 ? new Vector3(Mathf.Sign(offset), 0f, 0f)
                : axis == 1 ? new Vector3(0f, Mathf.Sign(offset), 0f)
                : new Vector3(0f, 0f, Mathf.Sign(offset));
            // The pipe leaves the machine, so its flange points back at the face.
            return Vector3.Dot(flangeOutward, faceOut) <= -MatingFacing;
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

        // ── Connection rules ─────────────────────────────────────────────────

        /// <summary>
        /// True when a flange is genuinely plugged into a socket: its face sits on the socket
        /// and its barrel leaves along the socket's own outward normal. This is the difference
        /// between a pipe that is plumbed in and one that happens to lie against a tank wall -
        /// the second one used to siphon liquid out of a tank it never touched.
        /// </summary>
        public static bool FlangeMeetsSocket(Vector3 flangePosition, Vector3 flangeOutward,
            Vector3 socketPosition, Vector3 socketNormal)
        {
            if ((flangePosition - socketPosition).sqrMagnitude > SocketTolerance * SocketTolerance) return false;
            if (flangeOutward.sqrMagnitude < 1e-6f || socketNormal.sqrMagnitude < 1e-6f) return true;
            // The pipe leaves the socket, so the two outward normals point at each other.
            return Vector3.Dot(flangeOutward.normalized, socketNormal.normalized) <= -MatingFacing;
        }

        /// <summary>
        /// True when a flange is plugged into one face of a bare grid cell: the face is where
        /// the flange sits and the barrel runs straight into the cell. Used for tank and
        /// machine cells that publish no named port marker of their own.
        /// </summary>
        public static bool FlangeMeetsCell(Vector3 flangePosition, Vector3 flangeOutward,
            Vector3 cellCentre, float cellSize)
        {
            float reach = cellSize > 0.0001f ? cellSize * 0.80f : 0.80f;
            Vector3 toCentre = cellCentre - flangePosition;
            if (toCentre.sqrMagnitude > reach * reach) return false;
            if (flangeOutward.sqrMagnitude < 1e-6f || toCentre.sqrMagnitude < 1e-6f) return true;
            return Vector3.Dot(flangeOutward.normalized, toCentre.normalized) >= MatingFacing;
        }

        /// <summary>True when any open flange of this pipe is plugged into the given socket.</summary>
        public static bool IsPluggedIntoSocket(WaterPipe pipe, Vector3 socketPosition, Vector3 socketNormal)
        {
            if (pipe == null) return false;
            for (int p = 0; p < MaxPorts; p++)
            {
                if (!TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (FlangeMeetsSocket(pos, normal, socketPosition, socketNormal)) return true;
            }
            return false;
        }

        /// <summary>True when any open flange of this pipe is plugged into the given socket.</summary>
        public static bool IsPluggedIntoSocket(GasPipe pipe, Vector3 socketPosition, Vector3 socketNormal)
        {
            if (pipe == null) return false;
            for (int p = 0; p < MaxPorts; p++)
            {
                if (!TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (FlangeMeetsSocket(pos, normal, socketPosition, socketNormal)) return true;
            }
            return false;
        }

        /// <summary>True when any open flange of this pipe is plugged into the given grid cell.</summary>
        public static bool IsPluggedIntoCell(WaterPipe pipe, Vector3 cellCentre, float cellSize)
        {
            if (pipe == null) return false;
            for (int p = 0; p < MaxPorts; p++)
            {
                if (!TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (FlangeMeetsCell(pos, normal, cellCentre, cellSize)) return true;
            }
            return false;
        }

        /// <summary>True when any open flange of this pipe is plugged into the given grid cell.</summary>
        public static bool IsPluggedIntoCell(GasPipe pipe, Vector3 cellCentre, float cellSize)
        {
            if (pipe == null) return false;
            for (int p = 0; p < MaxPorts; p++)
            {
                if (!TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (FlangeMeetsCell(pos, normal, cellCentre, cellSize)) return true;
            }
            return false;
        }

        // ── Authored sockets ─────────────────────────────────────────────────

        /// <summary>
        /// The authored liquid and gas socket markers under one machine root, collected once.
        /// A machine's port markers are static for its lifetime, so caching them keeps the
        /// ghost path free of a full child scan on every frame.
        /// </summary>
        private static Transform[] SocketsOf(Transform root)
        {
            if (root == null) return null;
            if (s_socketCache.TryGetValue(root, out Transform[] cached)) return cached;

            var found = new List<Transform>(8);
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                string name = child.name;
                if (!HasPrefix(name, MaritimePorts.LiquidPrefixes)
                    && !HasPrefix(name, MaritimePorts.GasPrefixes)) continue;
                found.Add(child);
            }

            Transform[] array = found.ToArray();
            s_socketCache[root] = array;
            return array;
        }

        private static bool HasPrefix(string name, string[] prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Length; i++)
                if (name.StartsWith(prefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Nearest authored socket of a family around the aim point: probes the colliders in
        /// reach, reads each machine's own port markers from cache and returns the one the
        /// player is actually aiming at, with its authored outward normal.
        /// </summary>
        private static bool TryFindSocketNear(Vector3 aim, bool gas,
            out Vector3 position, out Vector3 normal, out float sqrDistance)
        {
            position = default;
            normal = default;
            sqrDistance = SnapRadius * SnapRadius;

            string[] prefixes = gas ? MaritimePorts.GasPrefixes : MaritimePorts.LiquidPrefixes;
            float keep = sqrDistance;
            bool found = false;

            int count = Physics.OverlapSphereNonAlloc(aim, SnapRadius, s_socketProbe, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                Collider collider = s_socketProbe[i];
                s_socketProbe[i] = null;
                if (collider == null) continue;

                Transform root = collider.transform;
                Transform[] sockets = SocketsOf(root);
                if (sockets == null) continue;

                for (int k = 0; k < sockets.Length; k++)
                {
                    Transform socket = sockets[k];
                    if (socket == null || !HasPrefix(socket.name, prefixes)) continue;
                    float d = (socket.position - aim).sqrMagnitude;
                    if (d > keep) continue;
                    keep = d;
                    position = socket.position;
                    Vector3 fallback = socket.position - root.position;
                    normal = MaritimePorts.PortOutwardWorld(socket,
                        fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.up);
                    found = true;
                }
            }

            sqrDistance = keep;
            return found;
        }

        // ── Snap ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Grips the open port nearest the aim and returns the flush pose for a new segment:
        /// entry face on the port, barrel along the port's outward normal, spun by the rotate
        /// key around that same axis so a bend keeps its seat.
        /// </summary>
        public static bool TryResolvePose(PipeFamily family, Vector3 aim, int rollSteps,
            out Vector3 position, out Quaternion rotation)
            => TryResolvePose(family, aim, rollSteps, out position, out rotation, out _);

        /// <summary>
        /// Same snap, and also reports the placed pipe this segment was mated onto (null when
        /// the seat was an authored socket). The clearance test needs that answer: the one
        /// pipe the new segment may touch is exactly that one, and only at the joint.
        /// </summary>
        public static bool TryResolvePose(PipeFamily family, Vector3 aim, int rollSteps,
            out Vector3 position, out Quaternion rotation, out Object mate)
        {
            position = default;
            rotation = default;
            mate = null;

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

            // Authored tank and engine sockets are sockets too, on grids and off them. They
            // win only when they are closer than any open pipe port, so a finished run is
            // always preferred over the tank it came from.
            if (TryFindSocketNear(aim, wantGas, out Vector3 socketPosition, out Vector3 socketNormal, out float socketSqr))
            {
                if (!found || socketSqr < bestSqr)
                {
                    found = true;
                    bestPosition = socketPosition;
                    bestNormal = socketNormal;
                    bestUp = Vector3.up;
                    bestOwner = null;
                    bestSqr = socketSqr;
                }
            }

            if (!found) return false;
            // An already mated port is not a socket, it is a joint.
            if (bestOwner != null && IsPortMated(bestPosition, bestOwner)) return false;
            if (bestOwner == null && IsPortMated(bestPosition, null)) return false;

            position = bestPosition;
            rotation = BuildMateRotation(bestNormal, bestUp, rollSteps);
            mate = bestOwner;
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

        // ── One resolved pose ────────────────────────────────────────────────

        /// <summary>What a held segment was resolved against.</summary>
        public enum PipeSnapMode
        {
            Free = 0,
            PipeEnd = 1,
            Socket = 2,
        }

        /// <summary>
        /// The ONE answer to "where does this segment go, and may it go there". The ghost and the
        /// click read the same struct, so a preview can never disagree with the drop.
        /// <see cref="Position"/> is entry-anchored - <c>anchor - rotation * entry.Position</c> -
        /// so a fitting whose mesh spans [0, L] can never be seated at its own centre.
        /// </summary>
        public struct PipePose
        {
            public Vector3 Position;
            public Quaternion Rotation;
            /// <summary>World point the entry flange is bolted to.</summary>
            public Vector3 Anchor;
            /// <summary>Outward normal of that anchor, pointing away from the thing it sits on.</summary>
            public Vector3 AnchorNormal;
            /// <summary>The run this segment mated onto; null for an authored socket.</summary>
            public Object Mate;
            public PipeSnapMode Mode;
            public bool Snapped;
            /// <summary>Full swept clearance verdict for this exact pose.</summary>
            public bool Valid;
            public string BlockReason;
        }

        private struct Candidate
        {
            public bool Found;
            public float Sqr;
            public Vector3 Anchor;
            public Vector3 Normal;
            public Vector3 Up;
            public Object Owner;
        }

        /// <summary>
        /// Resolve one pose from the aim alone: the nearest OPEN flange of a placed run, or the
        /// nearest unoccupied authored socket. Nothing here is quantised - a caller living on a
        /// lattice may round its own occupancy, but the pose it draws and the pose it saves are
        /// this one.
        /// </summary>
        public static bool TryResolvePipePose(PipeFamily family, LiquidPipeVariant variant, int steps,
            Vector3 aim, int rollSteps, int layerMask, Transform selfRoot, out PipePose pose)
            => TryResolvePipePose(family, variant, steps, aim, null, rollSteps, layerMask, selfRoot, out pose);

        /// <summary>
        /// Same resolve, restricted to the pipe under the cursor when there is one: aiming at ANY
        /// part of a placed run grips that run's nearest open flange, however long the run is,
        /// instead of needing the crosshair within <see cref="SnapRadius"/> of the flange. A run
        /// that is mated at every end is not a snap target at all - only open ends attract.
        /// </summary>
        public static bool TryResolvePipePose(PipeFamily family, LiquidPipeVariant variant, int steps,
            Vector3 aim, Object aimedPipe, int rollSteps, int layerMask, Transform selfRoot,
            out PipePose pose)
        {
            pose = default;
            pose.Mode = PipeSnapMode.Free;

            var best = new Candidate { Sqr = SnapRadius * SnapRadius };
            if (aimedPipe != null)
            {
                best.Sqr = float.MaxValue;
                ConsiderPipe(family, aimedPipe, aim, float.MaxValue, ref best);
                // Aimed at a run that has no free end: the aim itself may still be within reach
                // of another run's open flange, so fall through to the ordinary radius search.
                if (!best.Found) best.Sqr = SnapRadius * SnapRadius;
            }
            if (!best.Found)
            {
                for (int i = 0; i < WaterPipe.All.Count; i++)
                    ConsiderPipe(family, WaterPipe.All[i], aim, best.Sqr, ref best);
                for (int i = 0; i < GasPipe.All.Count; i++)
                    ConsiderPipe(family, GasPipe.All[i], aim, best.Sqr, ref best);
            }

            // Authored tank and engine sockets are sockets too. They win only when they are
            // nearer than any open pipe flange, and only when no flange is already plugged in.
            bool wantGas = family == PipeFamily.Gas;
            if (TryFindSocketNear(aim, wantGas, out Vector3 socketPos, out Vector3 socketNormal, out float socketSqr)
                && (!best.Found || socketSqr < best.Sqr)
                && !IsPortMated(socketPos, null))
            {
                best.Found = true;
                best.Sqr = socketSqr;
                best.Anchor = socketPos;
                best.Normal = socketNormal;
                best.Up = Vector3.up;
                best.Owner = null;
            }

            if (!best.Found) return false;

            // Entry-anchored: the entry flange lands ON the anchor, the barrel leaves along the
            // anchor's outward normal. localEntry.Position is subtracted AFTER the rotation, so a
            // variant whose entry port is not the origin still lands flush.
            Quaternion rotation = BuildMateRotation(best.Normal, best.Up, rollSteps);
            var ports = PortsOf(variant, steps);
            Vector3 entryLocal = ports != null && ports.Length > 0 ? ports[0].Position : Vector3.zero;

            pose.Position = best.Anchor - rotation * entryLocal;
            pose.Rotation = rotation;
            pose.Anchor = best.Anchor;
            pose.AnchorNormal = best.Normal;
            pose.Mate = best.Owner;
            pose.Mode = best.Owner != null ? PipeSnapMode.PipeEnd : PipeSnapMode.Socket;
            pose.Snapped = true;
            pose.Valid = ClearanceCached(family, variant, steps, pose.Position, pose.Rotation,
                layerMask, selfRoot, true, best.Owner);
            pose.BlockReason = pose.Valid ? null : "PIPE OVERLAP";
            return true;
        }

        /// <summary>
        /// Fold one placed run's open flanges into the running best. A flange another pipe is
        /// already bolted to is occupied, not available: that is what stops a second segment
        /// stacking onto a plugged junction.
        /// </summary>
        private static void ConsiderPipe(PipeFamily family, Object owner, Vector3 aim, float limit,
            ref Candidate best)
        {
            if (owner == null) return;
            if (family == PipeFamily.Gas)
            {
                var pipe = owner as GasPipe;
                if (pipe == null || pipe.transform == null) return;
                if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(pipe.transform)) return;
                var ports = PortsOf(pipe.variant, pipe.straightLength);
                for (int p = 0; p < ports.Length; p++)
                {
                    Vector3 portPos = pipe.transform.TransformPoint(ports[p].Position);
                    float d = (portPos - aim).sqrMagnitude;
                    if (d > best.Sqr || d > limit) continue;
                    if (IsPortMated(portPos, pipe)) continue;
                    best.Found = true;
                    best.Sqr = d;
                    best.Anchor = portPos;
                    best.Normal = pipe.transform.TransformDirection(ports[p].Normal).normalized;
                    best.Up = pipe.transform.TransformDirection(ports[p].Up).normalized;
                    best.Owner = pipe;
                }
                return;
            }

            var water = owner as WaterPipe;
            if (water == null || water.transform == null) return;
            if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(water.transform)) return;
            var wports = PortsOf(water.variant, water.straightLength);
            for (int p = 0; p < wports.Length; p++)
            {
                Vector3 portPos = water.transform.TransformPoint(wports[p].Position);
                float d = (portPos - aim).sqrMagnitude;
                if (d > best.Sqr || d > limit) continue;
                if (IsPortMated(portPos, water)) continue;
                best.Found = true;
                best.Sqr = d;
                best.Anchor = portPos;
                best.Normal = water.transform.TransformDirection(wports[p].Normal).normalized;
                best.Up = water.transform.TransformDirection(wports[p].Up).normalized;
                best.Owner = water;
            }
        }

        /// <summary>World positions of a variant's first and last port, from one pose.</summary>
        public static void WorldEndpoints(LiquidPipeVariant variant, int steps, Vector3 position,
            Quaternion rotation, out Vector3 entry, out Vector3 exit)
        {
            entry = position;
            exit = position;
            var ports = PortsOf(variant, steps);
            if (ports == null || ports.Length == 0) return;
            entry = position + rotation * ports[0].Position;
            exit = position + rotation * ports[ports.Length - 1].Position;
        }

#if UNITY_EDITOR
        /// <summary>
        /// One Console line whenever the held pipe's snap answer CHANGES - target, mode, shape or
        /// verdict - never once a frame. Compiled out of player builds, so the only cost in a
        /// build is nothing at all and the only cost in the editor is a field compare per frame.
        /// Flip <see cref="LogPipeSnapDebug"/> to silence it without touching a call site.
        /// </summary>
        public static class PipeSnapDiagnostics
        {
            public const bool LogPipeSnapDebug = true;

            private static bool s_has;
            private static int s_mode = -1;
            private static int s_steps = -1;
            private static int s_variant = -1;
            private static int s_valid;
            private static int s_pipes = -1;
            private static Vector3 s_position;
            private static Vector3 s_anchor;
            private static string s_reason;

            public static void Report(bool resolved, in PipePose pose, Object aimedPipe,
                LiquidPipeVariant variant, int steps, Vector3 position, Quaternion rotation)
            {
                if (!LogPipeSnapDebug) return;

                int pipes = WaterPipe.All.Count + GasPipe.All.Count;
                int mode = resolved ? (int)pose.Mode : -1;
                int validFlag = resolved && pose.Valid ? 1 : 0;
                if (s_has && mode == s_mode && validFlag == s_valid && pipes == s_pipes
                    && steps == s_steps && variant == s_variant
                    && (position - s_position).sqrMagnitude < 1e-6f
                    && (pose.Anchor - s_anchor).sqrMagnitude < 1e-6f)
                    return;

                s_has = true;
                s_mode = mode;
                s_steps = steps;
                s_variant = (int)variant;
                s_valid = validFlag;
                s_pipes = pipes;
                s_position = position;
                s_anchor = pose.Anchor;
                s_reason = pose.BlockReason;

                WorldEndpoints(variant, steps, position, rotation, out Vector3 entry, out Vector3 exit);
                string neighbour = "none";
                float axial = 0f;
                if (pose.Mate is WaterPipe mateWater)
                {
                    WorldEndpoints(mateWater.variant, mateWater.straightLength,
                        mateWater.transform.position, mateWater.transform.rotation,
                        out Vector3 mEntry, out Vector3 mExit);
                    neighbour = "WaterPipe ends " + mEntry.ToString("F3") + " / " + mExit.ToString("F3");
                    axial = AxialOverlap(entry, exit, mEntry, mExit);
                }
                else if (pose.Mate is GasPipe mateGas)
                {
                    WorldEndpoints(mateGas.variant, mateGas.straightLength,
                        mateGas.transform.position, mateGas.transform.rotation,
                        out Vector3 gEntry, out Vector3 gExit);
                    neighbour = "GasPipe ends " + gEntry.ToString("F3") + " / " + gExit.ToString("F3");
                    axial = AxialOverlap(entry, exit, gEntry, gExit);
                }

                Debug.Log("[PipeSnap] mode=" + ModeName(pose.Mode, resolved)
                    + " shape=" + variant + "x" + steps
                    + " valid=" + (validFlag == 1 ? "YES" : "NO")
                    + (string.IsNullOrEmpty(s_reason) ? "" : " (" + s_reason + ")")
                    + " aimed=" + (aimedPipe != null ? aimedPipe.name : "none")
                    + " pos=" + position.ToString("F3")
                    + " ends " + entry.ToString("F3") + " / " + exit.ToString("F3")
                    + " anchor=" + pose.Anchor.ToString("F3")
                    + " n=" + pose.AnchorNormal.ToString("F2")
                    + " mate=" + neighbour
                    + " axialOverlap=" + axial.ToString("F3") + "m"
                    + " pipesScanned=" + pipes);
            }

            private static string ModeName(PipeSnapMode mode, bool resolved)
                => !resolved ? "GridCell/Free"
                    : mode == PipeSnapMode.PipeEnd ? "PipeEnd"
                    : mode == PipeSnapMode.Socket ? "Socket"
                    : "Free";

            /// <summary>How much two barrels share along their common axis: positive = telescoped.</summary>
            private static float AxialOverlap(Vector3 aEntry, Vector3 aExit, Vector3 bEntry, Vector3 bExit)
            {
                Vector3 axis = aExit - aEntry;
                float len = axis.magnitude;
                if (len < 1e-4f) return 0f;
                axis /= len;
                float b0 = Vector3.Dot(bEntry - aEntry, axis);
                float b1 = Vector3.Dot(bExit - aEntry, axis);
                float lo = Mathf.Max(0f, Mathf.Min(b0, b1));
                float hi = Mathf.Min(len, Mathf.Max(b0, b1));
                return Mathf.Max(0f, hi - lo);
            }
        }
#endif

        // ── Clip test ────────────────────────────────────────────────────────

        /// <summary>
        /// True when the candidate barrel would run through something solid. The flange zone
        /// at each port is skipped so a segment can still sit flush against the hull face it
        /// is bolted to, and pipes are ignored entirely so a mating pair never rejects itself.
        /// </summary>
        /// <summary>
        /// Solid clearance along the whole swept body. Every capsule the mesh builder
        /// publishes is probed at its own real radius - the flange plates included, which the
        /// old 0.25 m centreline sampling skipped entirely and which is exactly how a pipe
        /// used to bury its flange in a tank wall. The entry flange is skipped when the pose
        /// came out of a snap, because that plate is the face that seats.
        /// </summary>
        public static bool IsBlocked(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, int layerMask, Transform selfRoot)
            => IsBlocked(family, variant, straightLength, position, rotation, layerMask, selfRoot, null, false);

        /// <inheritdoc cref="IsBlocked(PipeFamily,LiquidPipeVariant,int,Vector3,Quaternion,int,Transform)"/>
        public static bool IsBlocked(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, int layerMask, Transform selfRoot,
            Object mate, bool entrySeated)
        {
            var capsules = LiquidPipeMeshBuilder.CapsuleSet(family, variant, straightLength);
            Transform mateRoot = mate is Component component ? component.transform : null;
            VoxelEngine.GridSystem.GridBlock mateBlock = mateRoot != null
                ? mateRoot.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>()
                : null;
            Vector3 matedPort = mateRoot != null ? MatedPortOf(mate, position, rotation) : Vector3.zero;
            bool haveMatedPort = mateRoot != null;

            for (int i = 0; i < capsules.Length; i++)
            {
                LiquidPipeMeshBuilder.Capsule capsule = capsules[i];
                if (entrySeated && capsule.Port == 0) continue;
                // The joint we are allowed to make: the mate's own plate at the seam.
                if (haveMatedPort && capsule.Port >= 0
                    && (position + rotation * capsule.A - matedPort).sqrMagnitude
                       <= SeatTolerance * SeatTolerance) continue;

                Vector3 a = position + rotation * capsule.A;
                Vector3 b = position + rotation * capsule.B;
                // A barrel is probed at its own radius; a flange plate is probed slightly
                // small, because a plate that merely stands near a deck is not a plate buried
                // in it, while a plate inside a tank wall is far past the margin either way.
                float probeRadius = capsule.Port >= 0 ? capsule.Radius * 0.80f : capsule.Radius * 0.92f;
                int count = Physics.OverlapCapsuleNonAlloc(a, b, probeRadius, s_overlap,
                    layerMask, QueryTriggerInteraction.Ignore);
                for (int c = 0; c < count; c++)
                {
                    Collider collider = s_overlap[c];
                    s_overlap[c] = null;
                    if (collider == null || collider.isTrigger) continue;
                    // A port marker is a socket, not a wall: the plate that seats in it is
                    // the thing being placed.
                    if (collider.GetComponentInParent<MaritimePortFacing>() != null) continue;
                    if (mateRoot != null && collider.transform.IsChildOf(mateRoot)) continue;
                    // 21.6.1: the block the mated run lives in carries a 0.5 m placement box
                    // of its own. Bolting a segment onto that run puts the new barrel metres
                    // from it, but its ENTRY flange legitimately sits on it - and a box that
                    // belongs to the pipe being joined must never read as a hull wall.
                    if (mateBlock != null && collider.transform.IsChildOf(mateBlock.transform)) continue;
                    if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(collider.transform)) continue;
                    // The builder's own body is never a wall.
                    if (selfRoot != null && collider.transform.IsChildOf(selfRoot)) continue;
                    return true;
                }
            }

            return OverlapsPipe(family, variant, straightLength, position, rotation, mate, entrySeated);
        }

        /// <summary>
        /// Pipe against pipe: capsule against capsule, at the real barrel, spool and housing
        /// radii. Two runs may touch at one flush joint - opposing open ports on the same
        /// plane - and nowhere else. This is the rule that replaced "pipes never block
        /// pipes", which let a ghost sit halfway down an existing barrel and read as green.
        /// </summary>
        public static bool OverlapsPipe(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, Object mate, bool entrySeated)
        {
            var mine = LiquidPipeMeshBuilder.CapsuleSet(family, variant, straightLength);
            if (mine == null || mine.Length == 0) return false;

            for (int pass = 0; pass < 2; pass++)
            {
                int total = pass == 0 ? WaterPipe.All.Count : GasPipe.All.Count;
                for (int i = 0; i < total; i++)
                {
                    Object owner = pass == 0
                        ? (Object)WaterPipe.All[i]
                        : GasPipe.All[i];
                    var other = owner as Component;
                    if (other == null) continue;
                    if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(other.transform)) continue;

                    LiquidPipeVariant otherVariant;
                    int otherSteps;
                    PipeFamily otherFamily;
                    if (owner is WaterPipe water) { otherVariant = water.variant; otherSteps = water.straightLength; otherFamily = water.family; }
                    else if (owner is GasPipe gas) { otherVariant = gas.variant; otherSteps = gas.straightLength; otherFamily = gas.family; }
                    else continue;

                    var theirs = LiquidPipeMeshBuilder.CapsuleSet(otherFamily, otherVariant, otherSteps);
                    if (theirs == null || theirs.Length == 0) continue;

                    // Broad phase: two fittings further apart than their own reaches cannot
                    // touch, so a factory full of pipes costs a distance test each.
                    float sum = MaxReach(mine) + MaxReach(theirs) + 0.5f;
                    if ((other.transform.position - position).sqrMagnitude > sum * sum) continue;

                    Matrix4x4 toOther = Matrix4x4.TRS(other.transform.position, other.transform.rotation, Vector3.one);

                    for (int a = 0; a < mine.Length; a++)
                    {
                        LiquidPipeMeshBuilder.Capsule left = mine[a];
                        // 21.6.0 — no capsule is skipped any more, entry flange included: the old
                        // entry-seat carve-out hid exactly the capsule that sits inside a
                        // neighbour's barrel on a half-cell slide. The butt-joint and seam rules
                        // below are what make a flush joint legal now, so nothing has to be
                        // exempted from being looked at.
                        Vector3 la = position + rotation * left.A;
                        Vector3 lb = position + rotation * left.B;

                        for (int b = 0; b < theirs.Length; b++)
                        {
                            LiquidPipeMeshBuilder.Capsule right = theirs[b];
                            Vector3 ra = toOther.MultiplyPoint3x4(right.A);
                            Vector3 rb = toOther.MultiplyPoint3x4(right.B);

                            float gap = SegmentDistance(la, lb, ra, rb);
                            if (gap >= left.Radius + right.Radius - OverlapSkin) continue;

                            // The bodies touch. Exactly one contact is legal, and it is
                            // geometric rather than an exemption for a particular pipe:
                            //   - a butt joint: two collinear barrels on opposite sides of one
                            //     plane, sharing no more than FlushSeamTolerance of length;
                            //   - a seam: two flange plates on that same plane whose outward
                            //     normals oppose each other (dot <= -0.95).
                            // Everything else - a barrel inside a barrel, a half-cell slide, a
                            // side stab, a T-penetration - is an overlap.
                            if (IsButtJoint(left, la, lb, right, ra, rb)) continue;
                            if (IsFlangeSeam(left, la, rotation, variant, straightLength,
                                    right, ra, owner)) continue;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Two barrels that meet end to end on one line without entering each other. The
        /// axial test is the point: a collinear pair has zero perpendicular separation
        /// whatever it does, so distance alone cannot tell a butt joint from a pipe shoved
        /// halfway down another one.
        /// </summary>
        private static bool IsButtJoint(LiquidPipeMeshBuilder.Capsule left, Vector3 la, Vector3 lb,
            LiquidPipeMeshBuilder.Capsule right, Vector3 ra, Vector3 rb)
        {
            Vector3 spanA = lb - la;
            Vector3 spanB = rb - ra;
            if (spanA.sqrMagnitude < 1e-6f || spanB.sqrMagnitude < 1e-6f) return false;

            Vector3 axis = spanA.normalized;
            Vector3 otherAxis = spanB.normalized;
            float alignment = Vector3.Dot(axis, otherAxis);
            if (alignment * alignment < 0.9025f) return false;   // |dot| < 0.95: not one line

            Vector3 offset = ra - la;
            Vector3 radial = offset - Vector3.Dot(offset, axis) * axis;
            float radialGap = radial.magnitude;
            // Same barrel line: the two cross-sections sit on top of each other.
            if (radialGap > Mathf.Min(left.Radius, right.Radius) * 0.6f) return false;

            float aMin = 0f;
            float aMax = spanA.magnitude;
            float bMin = Vector3.Dot(ra - la, axis);
            float bMax = Vector3.Dot(rb - la, axis);
            if (bMin > bMax) { float swap = bMin; bMin = bMax; bMax = swap; }

            float shared = Mathf.Min(aMax, bMax) - Mathf.Max(aMin, bMin);
            return shared <= FlushSeamTolerance;
        }

        /// <summary>
        /// Two flange plates meeting on one plane with their faces turned toward each other.
        /// This is the joint every connected run is made of, and the only plate contact that
        /// is allowed at all: the normals must oppose (dot at or below -0.95) and the plates
        /// must be the same joint, within MateTolerance.
        /// </summary>
        private static bool IsFlangeSeam(LiquidPipeMeshBuilder.Capsule left, Vector3 la, Quaternion rotation,
            LiquidPipeVariant variant, int straightLength,
            LiquidPipeMeshBuilder.Capsule right, Vector3 ra, Object otherOwner)
        {
            if (left.Port < 0 || right.Port < 0) return false;
            Vector3 delta = ra - la;
            if (delta.sqrMagnitude > MateTolerance * MateTolerance) return false;

            Vector3 myNormal = PortNormalOf(variant, straightLength, left.Port, rotation);
            Vector3 otherNormal = PortNormalOf(otherOwner, right.Port);
            if (myNormal.sqrMagnitude < 0.5f || otherNormal.sqrMagnitude < 0.5f) return false;
            return Vector3.Dot(myNormal, otherNormal) <= OpposingNormalDot;
        }

        /// <summary>Outward normal of one port of a candidate pose, in world space.</summary>
        private static Vector3 PortNormalOf(LiquidPipeVariant variant, int straightLength, int port,
            Quaternion rotation)
        {
            var ports = PortsOf(variant, Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps));
            if (ports == null || port < 0 || port >= ports.Length) return Vector3.zero;
            return (rotation * ports[port].Normal).normalized;
        }

        /// <summary>Outward normal of one port of a placed pipe, in world space.</summary>
        private static Vector3 PortNormalOf(Object owner, int port)
        {
            if (owner is WaterPipe water && TryGetPortPose(water, port, out _, out Vector3 waterNormal, out _))
                return waterNormal;
            if (owner is GasPipe gas && TryGetPortPose(gas, port, out _, out Vector3 gasNormal, out _))
                return gasNormal;
            return Vector3.zero;
        }

        // ── Cached verdict for a ghost that is re-judged every frame ─────────
        // A ghost pose is stable between aim changes, so the whole swept test is answered
        // once per pose. The key carries the topology generation and both pipe registry
        // counts, so a pipe appearing, moving or being removed re-opens the question without
        // anybody having to remember to invalidate by hand.

        private struct ClearanceKey
        {
            public int stamp;
            public int pipes;
            public int variant;
            public int steps;
            public int family;
            public int seated;
            /// <summary>Whether the pose is bolted onto a run: that run's block is not a wall.</summary>
            public int mated;
            public long pose;
        }

        private static int s_clearanceStamp;
        private static ClearanceKey s_clearanceKey;
        private static bool s_clearanceBlocked;
        private static bool s_clearanceValid;

        /// <summary>Bumped by every seam that moves plumbing, so a stale verdict cannot survive it.</summary>
        public static void NotifyTopologyChanged()
        {
            s_clearanceStamp++;
            s_clearanceValid = false;
        }

        /// <summary>
        /// The full clearance verdict - solids along the whole swept body, then pipe against
        /// pipe - memoised against the pose. Returns true when the pose is free.
        /// </summary>
        public static bool ClearanceCached(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, int layerMask, Transform selfRoot, bool entrySeated,
            Object mate = null)
        {
            var key = new ClearanceKey
            {
                stamp = s_clearanceStamp,
                pipes = WaterPipe.All.Count + GasPipe.All.Count,
                variant = (int)variant,
                steps = straightLength,
                family = (int)family,
                seated = entrySeated ? 1 : 0,
                mated = mate != null ? 1 : 0,
                pose = PoseKey(position, rotation),
            };
            if (s_clearanceValid
                && key.stamp == s_clearanceKey.stamp && key.pipes == s_clearanceKey.pipes
                && key.variant == s_clearanceKey.variant && key.steps == s_clearanceKey.steps
                && key.family == s_clearanceKey.family && key.seated == s_clearanceKey.seated
                && key.mated == s_clearanceKey.mated
                && key.pose == s_clearanceKey.pose)
                return !s_clearanceBlocked;

            bool blocked = IsBlocked(family, variant, straightLength, position, rotation,
                layerMask, selfRoot, mate, entrySeated);
            s_clearanceKey = key;
            s_clearanceBlocked = blocked;
            s_clearanceValid = true;
            return !blocked;
        }

        /// <summary>Centimetre-quantised pose, so float drift cannot defeat the memo.</summary>
        private static long PoseKey(Vector3 position, Quaternion rotation)
        {
            long x = Mathf.RoundToInt(position.x * 100f);
            long y = Mathf.RoundToInt(position.y * 100f);
            long z = Mathf.RoundToInt(position.z * 100f);
            long qx = Mathf.RoundToInt(rotation.x * 1000f);
            long qy = Mathf.RoundToInt(rotation.y * 1000f);
            long qz = Mathf.RoundToInt(rotation.z * 1000f);
            long qw = Mathf.RoundToInt(rotation.w * 1000f);
            long hash = x * 73856093L ^ y * 19349663L ^ z * 83492791L;
            hash = hash * 31L + qx * 2654435761L;
            hash = hash * 31L + qy * 40503L;
            hash = hash * 31L + qz * 12289L;
            hash = hash * 31L + qw * 40961L;
            return hash;
        }

        /// <summary>Furthest any capsule of a fitting reaches from its own origin, radius included.</summary>
        private static float MaxReach(LiquidPipeMeshBuilder.Capsule[] capsules)
        {
            if (capsules == null) return 0f;
            float best = 0f;
            for (int i = 0; i < capsules.Length; i++)
            {
                float reach = Mathf.Max(capsules[i].A.magnitude, capsules[i].B.magnitude) + capsules[i].Radius;
                if (reach > best) best = reach;
            }
            return best;
        }

        /// <summary>World position of the port this pose is seating onto its mate, or the aim.</summary>
        private static Vector3 MatedPortOf(Object mate, Vector3 position, Quaternion rotation)
        {
            if (mate is WaterPipe water)
            {
                var ports = PortsOf(water.variant, water.straightLength);
                Vector3 best = Vector3.zero;
                float bestSqr = float.MaxValue;
                for (int p = 0; p < ports.Length; p++)
                {
                    Vector3 world = water.transform.TransformPoint(ports[p].Position);
                    float d = (world - position).sqrMagnitude;
                    if (d < bestSqr) { bestSqr = d; best = world; }
                }
                return best;
            }
            if (mate is GasPipe gas)
            {
                var ports = PortsOf(gas.variant, gas.straightLength);
                Vector3 best = Vector3.zero;
                float bestSqr = float.MaxValue;
                for (int p = 0; p < ports.Length; p++)
                {
                    Vector3 world = gas.transform.TransformPoint(ports[p].Position);
                    float d = (world - position).sqrMagnitude;
                    if (d < bestSqr) { bestSqr = d; best = world; }
                }
                return best;
            }
            return position;
        }

        /// <summary>Shortest distance between two segments (Ericson, Real-Time Collision Detection).</summary>
        private static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
        {
            Vector3 d1 = q1 - p1;
            Vector3 d2 = q2 - p2;
            Vector3 r = p1 - p2;
            float a = Vector3.Dot(d1, d1);
            float e = Vector3.Dot(d2, d2);
            float f = Vector3.Dot(d2, r);

            float s, t;
            if (a <= 1e-8f && e <= 1e-8f) return r.magnitude;
            if (a <= 1e-8f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-8f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float b = Vector3.Dot(d1, d2);
                    float denom = a * e - b * b;
                    s = denom > 1e-8f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }

            Vector3 c1 = p1 + d1 * s;
            Vector3 c2 = p2 + d2 * t;
            return (c1 - c2).magnitude;
        }

    }
}
