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
        /// How far a run's body may reach past a flange plane and still be a SEAL rather than a
        /// telescope, in metres. A flange plate is approximated as a sphere, so a barrel that
        /// merely ends on the seam is inside that sphere by construction: what separates a
        /// sealed joint from a pipe shoved through one is whether the neighbour continues
        /// BEHIND the plate plane, and that is what this measures.
        /// </summary>
        public const float FlushContactTolerance = 0.03f;

        /// <summary>How close the two seams of a mated pair have to be, in metres.</summary>
        public const float SeatEndpointDistance = 0.05f;

        /// <summary>How squarely two port normals have to face each other: dot below -0.90.</summary>
        public const float SeatFacing = 0.90f;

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
        /// <summary>
        /// Drops the per-root socket cache. Called whenever a machine installs, clears or
        /// re-materialises its ports: the cache holds live transforms, so a rebuilt port left
        /// the machine's entry pointing at destroyed objects and every later aim found nothing.
        /// </summary>
        public static void InvalidateSocketCache() => s_socketCache.Clear();

        private static Transform[] SocketsOf(Transform root)
        {
            if (root == null) return null;
            if (s_socketCache.TryGetValue(root, out Transform[] cached)) return cached;

            var found = new List<Transform>(8);
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                // The root itself counts. A port marker authored as its own object is the
                // root the socket probe hands back, and skipping it made that port invisible
                // even once it had a collider; a machine root simply fails the prefix test.
                if (child == null || !child.gameObject.activeInHierarchy) continue;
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
                // Compound machine colliders (notably GridCustomEngine.__CustomEngineColliders)
                // are siblings of the port hierarchy. Search from the owning GridBlock, not
                // from the collider holder, or every engine socket is invisible to the probe.
                // Off-grid machines keep the old collider-root behaviour.
                var socketBlock = root.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
                if (socketBlock != null) root = socketBlock.transform;
                Transform[] sockets = SocketsOf(root);
                if (sockets == null) continue;
                // 21.7.1 — a socket is bolted to where the block's own body ends, not to
                // wherever its locator was authored. A tank marker set 0.52 m off its axis
                // sits 0.705 m inside a 2.45 m tank; seating a pipe on the locator buried the
                // flange in the hull it was meant to bolt onto, and every joint downstream
                // inherited that error.

                for (int k = 0; k < sockets.Length; k++)
                {
                    Transform socket = sockets[k];
                    if (socket == null || !HasPrefix(socket.name, prefixes)) continue;
                    Vector3 fallback = socket.position - root.position;
                    Vector3 outwardGuess = MaritimePorts.PortOutwardWorld(socket,
                        fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.up);
                    Vector3 mouth = MaritimePorts.SocketMouth(socketBlock, socket, outwardGuess);
                    float d = (mouth - aim).sqrMagnitude;
                    if (d > keep) continue;
                    keep = d;
                    position = mouth;
                    normal = outwardGuess;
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
            /// <summary>Distance from our entry seam to the mated port: 0 on a flush seat.</summary>
            public float EndpointDistance;
            /// <summary>dot(our entry outward normal, the mated port's outward normal): -1 is flush.</summary>
            public float NormalDot;
            /// <summary>Interior axial overlap of the two bodies, in metres: 0 is a clean joint.</summary>
            public float AxialOverlap;
            public int RegistryCount;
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
            // Name the test that refused, not a guess: a solid hit and a pipe clash are two very
            // different bugs and the log has to say which one produced the red.
            pose.BlockReason = pose.Valid
                ? null
                : OverlapsPipe(family, variant, steps, pose.Position, pose.Rotation, best.Owner, true)
                    ? "PIPE OVERLAP"
                    : "SOLID";
            pose.RegistryCount = WaterPipe.All.Count + GasPipe.All.Count;
            // The three numbers that describe a joint: how far the seams are apart, which way
            // their normals point at each other, and how much of the two bodies share an axis.
            // A clean chained joint reads 0.00 / -1.00 / 0.00; the half-cell bug read
            // 0.00 / -1.00 / 0.50, which is the number that would have ended the guessing.
            Vector3 entryNormal = rotation * (ports != null && ports.Length > 0
                ? ports[0].Normal
                : Vector3.back);
            entryNormal.Normalize();
            pose.EndpointDistance = Vector3.Distance(pose.Anchor, best.Anchor);
            pose.NormalDot = Vector3.Dot(entryNormal, best.Normal.sqrMagnitude > 1e-5f
                ? best.Normal.normalized
                : best.Normal);
            pose.AxialOverlap = AxialOverlapOf(variant, steps, pose.Position, pose.Rotation,
                best.Owner, pose.Anchor);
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

        /// <summary>
        /// Interior axial overlap between a candidate and the run it mated onto, in metres:
        /// the length the two bodies share along the candidate's own axis. Zero is a clean
        /// joint; anything past the seam tolerance is one pipe telescoped into the other.
        /// </summary>
        private static float AxialOverlapOf(LiquidPipeVariant variant, int steps, Vector3 position,
            Quaternion rotation, Object mate, Vector3 myAnchor)
        {
            var ports = PortsOf(variant, steps);
            if (ports == null || ports.Length < 2) return 0f;
            Vector3 entry = myAnchor;
            Vector3 exit = position + rotation * ports[ports.Length - 1].Position;
            float length = Vector3.Distance(entry, exit);
            if (length < 1e-4f) return 0f;
            Vector3 axis = (exit - entry) / length;

            if (mate is WaterPipe water)
            {
                WorldEndpoints(water.variant, water.straightLength, water.transform.position,
                    water.transform.rotation, out Vector3 a, out Vector3 b);
                return SharedSpan(entry, axis, length, a, b);
            }
            if (mate is GasPipe gas)
            {
                WorldEndpoints(gas.variant, gas.straightLength, gas.transform.position,
                    gas.transform.rotation, out Vector3 a, out Vector3 b);
                return SharedSpan(entry, axis, length, a, b);
            }
            return 0f;
        }

        private static float SharedSpan(Vector3 entry, Vector3 axis, float length, Vector3 a, Vector3 b)
        {
            float a0 = Vector3.Dot(a - entry, axis);
            float b0 = Vector3.Dot(b - entry, axis);
            float lo = Mathf.Max(0f, Mathf.Min(a0, b0));
            float hi = Mathf.Min(length, Mathf.Max(a0, b0));
            return Mathf.Max(0f, hi - lo);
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
        /// Silent since 21.6.4: the 21.6.3 seat refusal it was built to catch is closed and
        /// confirmed in play, so the line ships off and the toggle stays for the next hunt.
        /// </summary>
        public static class PipeSnapDiagnostics
        {
            public const bool LogPipeSnapDebug = false;

            /// <summary>
            /// Runtime mirror of <see cref="LogPipeSnapDebug"/>. The guard reads this, not the
            /// const: a const `true` makes the early return provably dead and Unity reports the
            /// guard itself as CS0162 unreachable code, which is noise in a console that has to
            /// stay readable. A static readonly is not folded by the compiler and the JIT still
            /// turns the check into a single branch.
            /// </summary>
            private static readonly bool s_log = LogPipeSnapDebug;

            private static bool s_has;
            private static int s_mode = -1;
            private static int s_steps = -1;
            private static int s_variant = -1;
            private static int s_valid;
            private static int s_pipes = -1;
            private static int s_grid;
            private static Vector3 s_position;
            private static Vector3 s_anchor;
            private static string s_reason;

            /// <summary>
            /// One line per target/mode/validity change, for the ground ghost AND the grid ghost.
            /// The anchor and the aim are quantised to 5 cm so a jittering ray cannot turn this
            /// into a per-frame log; everything else is a genuine state change.
            /// </summary>
            public static void Report(bool grid, bool resolved, in PipePose pose, Object aimedPipe,
                LiquidPipeVariant variant, int steps, Vector3 position, Quaternion rotation)
            {
                if (!s_log) return;

                int pipes = WaterPipe.All.Count + GasPipe.All.Count;
                int mode = resolved ? (int)pose.Mode : -1;
                int validFlag = resolved && pose.Valid ? 1 : 0;
                int gridFlag = grid ? 1 : 0;
                Vector3 aimCell = Quantise(position);
                Vector3 anchorCell = Quantise(pose.Anchor);
                if (s_has && mode == s_mode && validFlag == s_valid && pipes == s_pipes
                    && steps == s_steps && (int)variant == s_variant && gridFlag == s_grid
                    && (aimCell - s_position).sqrMagnitude < 1e-6f
                    && (anchorCell - s_anchor).sqrMagnitude < 1e-6f)
                    return;

                s_has = true;
                s_mode = mode;
                s_steps = steps;
                s_variant = (int)variant;
                s_valid = validFlag;
                s_pipes = pipes;
                s_grid = gridFlag;
                s_position = aimCell;
                s_anchor = anchorCell;
                s_reason = pose.BlockReason;

                WorldEndpoints(variant, steps, position, rotation, out Vector3 entry, out Vector3 exit);
                string neighbour = "none";
                float axial = 0f;
                if (pose.Mate is WaterPipe mateWater)
                {
                    WorldEndpoints(mateWater.variant, mateWater.straightLength,
                        mateWater.transform.position, mateWater.transform.rotation,
                        out Vector3 mEntry, out Vector3 mExit);
                    neighbour = mEntry.ToString("F3") + " / " + mExit.ToString("F3");
                    axial = AxialOverlap(entry, exit, mEntry, mExit);
                }
                else if (pose.Mate is GasPipe mateGas)
                {
                    WorldEndpoints(mateGas.variant, mateGas.straightLength,
                        mateGas.transform.position, mateGas.transform.rotation,
                        out Vector3 gEntry, out Vector3 gExit);
                    neighbour = gEntry.ToString("F3") + " / " + gExit.ToString("F3");
                    axial = AxialOverlap(entry, exit, gEntry, gExit);
                }

                Debug.Log("[PipeSnap] mode=" + (grid ? "Grid" : "Ground")
                    + " snap=" + ModeName(pose.Mode, resolved, grid)
                    + " epDist=" + (resolved ? pose.EndpointDistance.ToString("F3") : "n/a")
                    + " dot=" + (resolved ? pose.NormalDot.ToString("F2") : "n/a")
                    + " axialOverlap=" + (resolved ? pose.AxialOverlap.ToString("F3") : axial.ToString("F3"))
                    + " mated=" + (resolved && pose.Mate != null ? "True" : "False")
                    + " regCount=" + pipes
                    + " valid=" + (validFlag == 1 ? "True" : "False")
                    + " reason=" + (string.IsNullOrEmpty(s_reason) ? "none" : s_reason)
                    + (s_reason == "PIPE OVERLAP" ? " blocker=" + LastRefusal.ToString() : "")
                    + " shape=" + variant + "x" + steps
                    + " aimed=" + (aimedPipe != null ? aimedPipe.name : "none")
                    + " ghostEnds " + entry.ToString("F3") + " / " + exit.ToString("F3")
                    + " n=" + pose.AnchorNormal.ToString("F2")
                    + " mateEnds " + neighbour);
            }

            private static string ModeName(PipeSnapMode mode, bool resolved, bool grid)
                => !resolved ? (grid ? "Cell" : "Free")
                    : mode == PipeSnapMode.PipeEnd ? "PipeEnd"
                    : mode == PipeSnapMode.Socket ? "Socket"
                    : "Free";

            private static Vector3 Quantise(Vector3 v) => new Vector3(
                Mathf.Round(v.x * 20f) / 20f,
                Mathf.Round(v.y * 20f) / 20f,
                Mathf.Round(v.z * 20f) / 20f);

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
                    // A PLACED PIPE IS NEVER A WALL TO ANOTHER PIPE. Its collider is a coarse
                    // placement box, metres out of scale with the barrel, so a run that legally
                    // seats on an open flange could still have its elbow arm brush a neighbouring
                    // pipe's box and read as blocked - which is why a straight chained and an
                    // elbow at the same seam did not. Pipe against pipe is the capsule rule's
                    // business (OverlapsPipe, and only that), so its colliders are skipped here.
                    if (collider.GetComponentInParent<WaterPipe>() != null) continue;
                    if (collider.GetComponentInParent<GasPipe>() != null) continue;
                    if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(collider.transform)) continue;
                    // The builder's own body is never a wall.
                    if (selfRoot != null && collider.transform.IsChildOf(selfRoot)) continue;
                    return true;
                }
            }

            return OverlapsPipe(family, variant, straightLength, position, rotation, mate, entrySeated);
        }

        /// <summary>
        /// The last pipe-against-pipe refusal, spelled out: WHICH run was in the way, WHICH two
        /// capsules of the two bodies touched, how far apart they ran, and whether the pair
        /// shared a seam at all. "PIPE OVERLAP" on its own sent one round of this work hunting
        /// the wrong end of the rule, so the Console now names the offender instead.
        /// </summary>
        public struct OverlapRefusal
        {
            /// <summary>The run that refused us (for a jump to it in the inspector).</summary>
            public Object Other;
            public string OtherName;
            public Vector3 OtherPosition;
            public int MineIndex;
            public int TheirIndex;
            /// <summary>Port index of each capsule, or -1 for a barrel/arm segment.</summary>
            public int MinePort;
            public int TheirPort;
            public float Gap;
            public Vector3 MinePoint;
            public Vector3 TheirPoint;
            /// <summary>Our port and one of theirs sat on one seam facing each other.</summary>
            public bool SeamFound;
            /// <summary>A seam existed, but a body reaches past the plane: a telescope.</summary>
            public bool BodyCrossed;

            public bool Found => OtherName != null;

            public override string ToString()
            {
                if (!Found) return "none";
                return OtherName + "@" + OtherPosition.ToString("F2")
                    + " gap=" + Gap.ToString("F3")
                    + " mine#" + MineIndex + (MinePort >= 0 ? "(port" + MinePort + ")" : "")
                    + " their#" + TheirIndex + (TheirPort >= 0 ? "(port" + TheirPort + ")" : "")
                    + " at=" + MinePoint.ToString("F3")
                    + " seam=" + (SeamFound ? (BodyCrossed ? "crossed" : "joined") : "none");
            }
        }

        /// <summary>Filled by every <see cref="OverlapsPipe"/> call that returns true.</summary>
        public static OverlapRefusal LastRefusal;

        /// <summary>
        /// Pipe against pipe: capsule against capsule, at the real barrel, spool and housing
        /// radii. Two runs may touch at one flush joint - opposing open ports on the same
        /// plane - and nowhere else. This is the rule that replaced "pipes never block
        /// pipes", which let a ghost sit halfway down an existing barrel and read as green.
        /// </summary>
        public static bool OverlapsPipe(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            Vector3 position, Quaternion rotation, Object mate, bool entrySeated)
        {
            LastRefusal = default;
            var mine = LiquidPipeMeshBuilder.CapsuleSet(family, variant, straightLength);
            if (mine == null || mine.Length == 0) return false;
            Matrix4x4 toMine = Matrix4x4.TRS(position, rotation, Vector3.one);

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

                    // 21.6.3 - THE JOINT IS A PROPERTY OF THE PAIR, NOT OF A CONTACT.
                    // Ask it once per neighbouring run, before any capsule pair is compared.
                    // Every fitting's body lies wholly on the inboard side of its own entry
                    // face, and a bolted neighbour lies wholly on the outboard side of the
                    // same plane, so two runs that share one clean seam are separated by that
                    // plane everywhere except at the seam itself. Their bodies may therefore
                    // touch anywhere they like and the contact is still nothing but the joint.
                    bool seamFound, bodyCrossed;
                    bool joined = SeamJoin(variant, straightLength, position, rotation, mine,
                        otherVariant, otherSteps, other.transform.position, other.transform.rotation,
                        theirs, toMine, toOther, out seamFound, out bodyCrossed);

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

                            // The bodies touch. A contact is legal on exactly two grounds, and
                            // both are geometric:
                            //   - two barrels on ONE LINE: a butt joint, sharing no more than
                            //     FlushSeamTolerance of length. Collinear bodies have no lateral
                            //     separation to judge, so the axial test is the whole answer;
                            //   - the two runs are BOLTED at one clean seam (SeamJoin): a port of
                            //     each on one plane, facing each other, with each body on its own
                            //     side of that plane. Then the plane itself is what keeps them
                            //     apart, and this contact - plate on plate, plate on barrel, a
                            //     bend hugging the neighbour it turns away from - is the joint.
                            // The second ground used to be decided per contact ("this touching
                            // pair must sit within 8 cm of the seam"), which is only ever true of
                            // shapes that never leave their own axis. See SeamJoin.
                            if (IsButtJoint(left, la, lb, right, ra, rb)) continue;
                            if (joined) continue;
                            LastRefusal = new OverlapRefusal
                            {
                                Other = other,
                                OtherName = other.gameObject.name,
                                OtherPosition = other.transform.position,
                                MineIndex = a,
                                TheirIndex = b,
                                MinePort = left.Port,
                                TheirPort = right.Port,
                                Gap = gap,
                                MinePoint = (la + lb) * 0.5f,
                                TheirPoint = (ra + rb) * 0.5f,
                                SeamFound = seamFound,
                                BodyCrossed = bodyCrossed,
                            };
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
        /// True when two runs are BOLTED to each other at ONE CLEAN SEAM - and both bodies stay
        /// on their own side of that seam plane.
        ///
        /// This is a property of the PAIR, so it is asked once per neighbouring run instead of
        /// once per touching capsule. That distinction is the whole 21.6.2 -&gt; 21.6.3 fix:
        ///
        ///   - Every fitting's body lies wholly on the INBOARD side of its own entry face. A
        ///     seated neighbour lies wholly on the OUTBOARD side of the same plane. Two bodies
        ///     split by one plane cannot interpenetrate: they can only meet ON it, and a point
        ///     of that plane that both bodies reach is, by definition, the flange face.
        ///   - Therefore: find one port of ours and one port of theirs on one seam (within
        ///     <see cref="SeatEndpointDistance"/>), facing each other (dot below
        ///     -<see cref="SeatFacing"/>), with each body inside its own half of the plane
        ///     (<see cref="FlushContactTolerance"/> grace). If that holds, EVERY contact between
        ///     the two runs is legal, wherever along the bodies it happens.
        ///
        /// The old rule demanded that the *touching capsule pair* sit within eight centimetres
        /// of the seam. That is true of a straight, whose barrel runs collinear with the
        /// neighbour and so only ever touches it at the flange, and it is FALSE of a bend: a
        /// ninety degree elbow hugs the neighbour's barrel for the first
        /// two or three hundred millimetres while it turns away, so the pair that touches is
        /// nowhere near the seam and the seat was thrown away. Same seam, same numbers
        /// (epDist 0.000, dot -1.00, axialOverlap 0.000), opposite verdict - and the riser and
        /// the elbow, the only two shapes that bend immediately out of their own axis, were the
        /// only two shapes refused. A tee and a cross pass because their through-barrel is
        /// collinear and reads as a butt joint before the bend ever matters.
        ///
        /// Telescoped runs, side stabs and T-penetrations are still refused: a run shoved half a
        /// metre into its neighbour has a body on BOTH sides of the plane, and a run that never
        /// published a port on the seam has no seam to share.
        /// </summary>
        /// <param name="seamFound">A port pair on one seam facing each other was found.</param>
        /// <param name="bodyCrossed">A seam was found but a body reaches past the plane.</param>
        private static bool SeamJoin(LiquidPipeVariant variant, int steps, Vector3 position,
            Quaternion rotation, LiquidPipeMeshBuilder.Capsule[] mine,
            LiquidPipeVariant otherVariant, int otherSteps, Vector3 otherPos, Quaternion otherRot,
            LiquidPipeMeshBuilder.Capsule[] theirs, Matrix4x4 toMine, Matrix4x4 toOther,
            out bool seamFound, out bool bodyCrossed)
        {
            seamFound = false;
            bodyCrossed = false;

            var myPorts = PortsOf(variant, steps);
            var theirPorts = PortsOf(otherVariant, otherSteps);
            if (myPorts == null || theirPorts == null || myPorts.Length == 0 || theirPorts.Length == 0)
                return false;

            for (int i = 0; i < myPorts.Length; i++)
            {
                Vector3 seam = position + rotation * myPorts[i].Position;
                Vector3 outward = rotation * myPorts[i].Normal;
                if (outward.sqrMagnitude < 1e-5f) continue;
                outward.Normalize();

                for (int j = 0; j < theirPorts.Length; j++)
                {
                    Vector3 theirPort = otherPos + otherRot * theirPorts[j].Position;
                    if ((theirPort - seam).sqrMagnitude > SeatEndpointDistance * SeatEndpointDistance)
                        continue;
                    Vector3 theirNormal = otherRot * theirPorts[j].Normal;
                    if (theirNormal.sqrMagnitude < 1e-5f) continue;
                    if (Vector3.Dot(outward, theirNormal.normalized) > -SeatFacing) continue;

                    // Two ports on one seam, facing each other: a joint exists here. Whether it
                    // is a clean seat or a telescope is decided by the two bodies.
                    seamFound = true;
                    if (!BodyOnOneSide(mine, toMine, seam, outward, false)) { bodyCrossed = true; continue; }
                    if (!BodyOnOneSide(theirs, toOther, seam, outward, true)) { bodyCrossed = true; continue; }
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// True when every point of a body is on the side of a plane it should be on: OUTBOARD
        /// is the neighbour's side of the seam, INBOARD is our own. The grace is
        /// <see cref="FlushContactTolerance"/>, because a flange plate is approximated as a
        /// sphere and a barrel that ends on the seam is inside that sphere by construction -
        /// what separates a seat from a telescope is tens of centimetres, not millimetres.
        /// </summary>
        private static bool BodyOnOneSide(LiquidPipeMeshBuilder.Capsule[] caps, Matrix4x4 toWorld,
            Vector3 seam, Vector3 outward, bool outboard)
        {
            if (caps == null || caps.Length == 0) return false;
            float sign = outboard ? 1f : -1f;
            for (int i = 0; i < caps.Length; i++)
            {
                Vector3 a = toWorld.MultiplyPoint3x4(caps[i].A);
                Vector3 b = toWorld.MultiplyPoint3x4(caps[i].B);
                if (sign * Vector3.Dot(a - seam, outward) < -FlushContactTolerance) return false;
                if (sign * Vector3.Dot(b - seam, outward) < -FlushContactTolerance) return false;
            }
            return true;
        }

        /// <summary>
        /// True when the whole held run stands outboard of a socket face - the guard against a
        /// pipe whose barrel ends up inside the tank it is supposedly plugged into. A ghost that
        /// was rotated by the wheel used to be allowed to point its body into the block, because
        /// the socket sweep excluded the block's own colliders from its own probe.
        /// </summary>
        public static bool BodyClearsSocketPlane(PipeFamily family, LiquidPipeVariant variant, int steps,
            Vector3 position, Quaternion rotation, Vector3 planePoint, Vector3 outward)
        {
            if (outward.sqrMagnitude < 1e-5f) return true;
            outward = outward.normalized;
            var sides = LiquidPipeMeshBuilder.CapsuleSet(family, variant, steps);
            if (sides == null || sides.Length == 0) return true;
            for (int i = 0; i < sides.Length; i++)
            {
                Vector3 a = position + rotation * sides[i].A;
                Vector3 b = position + rotation * sides[i].B;
                if (Vector3.Dot(a - planePoint, outward) < -FlushContactTolerance) return false;
                if (Vector3.Dot(b - planePoint, outward) < -FlushContactTolerance) return false;
            }
            return true;
        }

        /// <summary>Outward normal of one port of a candidate pose, in world space.</summary>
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
