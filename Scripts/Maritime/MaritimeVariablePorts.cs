// Assets/Scripts/VoxelEngine/Maritime/MaritimeVariablePorts.cs
//
//  ╔══════════════════════════════════════════════════════════════════╗
//  ║  VARIABLE SERVICE PORTS — color-coded, "connect from anywhere"    ║
//  ║  attachment points for the HFO V8 (Medium) and MGO V12 (Giant)    ║
//  ║  maritime engines.                                                 ║
//  ║                                                                    ║
//  ║  Instead of forcing the player to thread pipes onto fixed ports   ║
//  ║  buried deep inside the engine hull, the player aims at ANY face  ║
//  ║  of the engine and a color-coded service port is born exactly at  ║
//  ║  the surface — always OUTSIDE the body, always visible, always    ║
//  ║  easy to chain more pipe onto.                                    ║
//  ║                                                                    ║
//  ║  Rules (per engine):                                              ║
//  ║    • 1 × Fuel   (amber)   • 1 × Coolant (teal)                    ║
//  ║    • 1 × Oxygen (sky-blue) • 2 × Exhaust (red)                    ║
//  ║  Trying to attach a pipe whose service is already at capacity is  ║
//  ║  rejected with feedback — no pipe spam on a single engine.        ║
//  ║                                                                    ║
//  ║  Each dynamic port is a plain child transform named with the SAME ║
//  ║  prefix as the authored ports (Port_FuelInput, Port_CoolantInput, ║
//  ║  Port_OxygenInput, Port_ExhaustOutput) and carries a              ║
//  ║  MaritimePortFacing tag, so EVERY existing system — pipe snapping ║
//  ║  (BuildSystem/GridBuilder), network topology (GridLiquidNetwork / ║
//  ║  GridGasNetwork) and machine consumption — works unchanged. The   ║
//  ║  authored model ports stay in place as save-compatible defaults;  ║
//  ║  dynamic ports are purely additive and serialize across saves.    ║
//  ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;

namespace VoxelEngine.Maritime
{
    /// <summary>The engine service categories a pipe can hook into.</summary>
    public enum PortService : byte
    {
        /// <summary>"any service" — accepted by the proximity queries, never installed.</summary>
        None = 255,
        Fuel = 0,
        Coolant = 1,
        Oxygen = 2,
        Exhaust = 3,
        Item = 4,
    }

    /// <summary>Which pipe family the player is holding — drives which service a
    /// variable port takes on.</summary>
    public enum PipeFamily : byte
    {
        Liquid = 0,
        Gas = 1,
        Item = 2,
    }

    /// <summary>Serializable description of one dynamic service port. Stored on the
    /// engine and re-materialised on save/load — a dynamic port is fully defined by
    /// its service + engine-local position + engine-local outward direction.</summary>
    [System.Serializable]
    public class VariablePortRecord
    {
        public int service;
        public Vector3 localPos;
        public Vector3 localOutward;

        public VariablePortRecord() { }
        public VariablePortRecord(PortService s, Vector3 pos, Vector3 outward)
        {
            service = (int)s;
            localPos = pos;
            localOutward = outward;
        }

        public PortService Service => (PortService)service;
    }

    /// <summary>
    /// Lives on a maritime engine. Owns the set of player-installed dynamic service
    /// ports, enforces the per-service caps, and (re)builds the physical port
    /// GameObjects. Authored model ports are NOT tracked here — they remain the
    /// engine's built-in defaults and keep existing saves working untouched.
    /// </summary>
    [DisallowMultipleComponent]
    public class MaritimeVariablePorts : MonoBehaviour
    {
        [SerializeField] private List<VariablePortRecord> _records = new List<VariablePortRecord>();
        private readonly List<Transform> _runtimePorts = new List<Transform>(4);

        // 21.7.5 - live-instance registry (same pattern as GridCustomEngine.Active):
        // the ONE post-restore orphan prune walks this list instead of a scene scan,
        // so placed (non-grid) hosts are covered as well as grid blocks.
        internal static readonly List<MaritimeVariablePorts> Live = new List<MaritimeVariablePorts>(8);

        private void Awake()
        {
            if (!Live.Contains(this)) Live.Add(this);
        }

        private void OnDestroy()
        {
            Live.Remove(this);
        }

        // ── Per-service configuration ─────────────────────────────────
        /// <summary>Maximum dynamic ports of a service allowed on one engine.</summary>
        public static int MaxFor(PortService s)
        {
            switch (s)
            {
                case PortService.Fuel: return 1;
                case PortService.Coolant: return 1;
                case PortService.Oxygen: return 1;
                case PortService.Exhaust: return 2;
                case PortService.Item: return 1;
                default: return 1;
            }
        }

        /// <summary>Named-port prefix used by snapping + network code. The dynamic
        /// port transform is named "<prefix>_V" so StartsWith(prefix) still matches.</summary>
        public static string PrefixFor(PortService s)
        {
            switch (s)
            {
                case PortService.Fuel: return "Port_FuelInput";
                case PortService.Coolant: return "Port_CoolantInput";
                case PortService.Oxygen: return "Port_OxygenInput";
                case PortService.Exhaust: return "Port_ExhaustOutput";
                case PortService.Item: return "Port_ItemIntake";
                default: return "Port_LiquidIO";
            }
        }

        /// <summary>Color-coded ring material per service — the player reads the
        /// service of an installed port at a glance.</summary>
        public static Color ColorFor(PortService s)
        {
            switch (s)
            {
                case PortService.Fuel: return new Color(0.95f, 0.62f, 0.12f);    // amber
                case PortService.Coolant: return new Color(0.20f, 0.85f, 0.75f);  // teal
                case PortService.Oxygen: return new Color(0.45f, 0.75f, 1.00f);   // sky-blue
                case PortService.Exhaust: return new Color(0.90f, 0.20f, 0.12f);  // red
                case PortService.Item: return new Color(0.62f, 0.86f, 0.32f);     // green
                default: return Color.white;
            }
        }

        public static string LabelFor(PortService s)
        {
            switch (s)
            {
                case PortService.Fuel: return "Fuel input";
                case PortService.Coolant: return "Coolant input";
                case PortService.Oxygen: return "Oxygen input";
                case PortService.Exhaust: return "Exhaust output";
                case PortService.Item: return "Item intake";
                default: return "Service port";
            }
        }

        /// <summary>Which services an engine tier offers as variable ports. The Crude
        /// Inline-4 (Small, solid-fuel) takes only oxygen + item intake; the liquid
        /// HFO V8 (Medium) and MGO V12 (Giant) take fuel + coolant + oxygen. Exhaust
        /// always uses the engine's authored exhaust collector(s).</summary>

        /// <summary>
        /// Which service a gas pipe takes on when it is snapped to an engine surface. The
        /// family alone cannot answer this any more than the liquid family could: a gas line
        /// may be an oxygen feed OR the far end of an exhaust run, and wiring the wrong one
        /// silently starves the engine. Priority is (1) the fitting the player actually
        /// aimed at, (2) what the run they are extending carries, (3) the oxygen feed.
        /// </summary>
        public static PortService ResolveGasService(GridEntity grid, GridCustomEngine engine,
            MaritimeVariablePorts vports, Vector3 hitPoint, float reach)
        {
            // 1 — a pipe dropped on this engine's own exhaust-output flange is a gas run
            // pointing OUT (the tap arrangement, and the only way to lead exhaust away
            // from an engine that has no stack of its own).
            var tapPort = VoxelEngine.Maritime.MaritimePorts.FindNearest(engine.transform,
                new[] { "Port_ExhaustOutput" }, hitPoint, reach);
            if (tapPort != null) return PortService.Exhaust;

            // 2 — an installed variable port at the aim point keeps its own service.
            var aimed = FindInstalledPortNear(engine, hitPoint, reach);
            if (aimed != null) return ServiceOf(aimed);

            // 3 — read the run being extended.
            var net = VoxelEngine.GridSystem.GridGasNetwork.Instance;
            var seed = MaritimePortPlanner.FindNearestPipe(grid, hitPoint, isGas: true);
            if (net != null && seed != null)
            {
                if (net.AvailableGasFor(seed, VoxelEngine.Gas.GasType.ExhaustGas, true) > 0.001f
                    && net.AvailableGasFor(seed, VoxelEngine.Gas.GasType.Oxygen) <= 0.001f)
                    return PortService.Exhaust;
                if (net.AvailableGasFor(seed, VoxelEngine.Gas.GasType.Oxygen, true) > 0.001f
                    && net.AvailableGasFor(seed, VoxelEngine.Gas.GasType.ExhaustGas) <= 0.001f)
                    return PortService.Oxygen;
            }

            return PortService.Oxygen;
        }

        /// <summary>The nearest player-installed port of any service at a world point.</summary>
        public static Transform FindInstalledPortNear(GridCustomEngine engine, Vector3 worldPoint, float maxDistance)
        {
            MaritimeVariablePorts vports = engine != null ? engine.GetComponent<MaritimeVariablePorts>() : null;
            return vports != null ? vports.FindExistingNear(worldPoint, maxDistance, PortService.None) : null;
        }

        /// <summary>Which service an installed port carries, read off its own name.</summary>
        public static PortService ServiceOf(Transform port)
        {
            if (port == null) return PortService.Oxygen;
            string n = port.name;
            if (n.StartsWith(PrefixFor(PortService.Exhaust), System.StringComparison.Ordinal)) return PortService.Exhaust;
            if (n.StartsWith(PrefixFor(PortService.Fuel), System.StringComparison.Ordinal)) return PortService.Fuel;
            if (n.StartsWith(PrefixFor(PortService.Coolant), System.StringComparison.Ordinal)) return PortService.Coolant;
            if (n.StartsWith(PrefixFor(PortService.Item), System.StringComparison.Ordinal)) return PortService.Item;
            if (n.StartsWith(PrefixFor(PortService.Oxygen), System.StringComparison.Ordinal)) return PortService.Oxygen;
            return PortService.Oxygen;
        }

        public static bool IsServiceAllowed(EngineScale tier, PortService s)
        {
            switch (tier)
            {
                case EngineScale.Small:
                    // The Crude engine takes no liquid feeds, but exhaust routing is not a
                    // feed: without it the smallest engine could never be plumbed into a
                    // disposal line, which is exactly what the gas vent is for.
                    return s == PortService.Oxygen || s == PortService.Item || s == PortService.Exhaust;
                case EngineScale.Medium:
                case EngineScale.Massive:
                case EngineScale.Large:
                    return s == PortService.Fuel || s == PortService.Coolant
                        || s == PortService.Oxygen || s == PortService.Exhaust;
                default:
                    return false;
            }
        }

        // ── Queries ───────────────────────────────────────────────────
        public int Count(PortService s)
        {
            int n = 0;
            for (int i = 0; i < _records.Count; i++)
                if (_records[i] != null && _records[i].Service == s) n++;
            return n;
        }

        public bool HasAny(PortService s) => Count(s) > 0;

        /// <summary>Record count without allocating a capture list for editor diagnostics.</summary>
        public int RecordCount => _records.Count;

        public bool CanAdd(PortService s) => Count(s) < MaxFor(s);

        /// <summary>The transform of an already-installed dynamic port of this
        /// service, or null. Used so a second pipe of the same service re-snaps to
        /// the existing port instead of spawning a duplicate.</summary>
        /// <summary>Nearest installed port to a world point, whatever it carries (pass
        /// <see cref="PortService.None"/>). Used so aiming AT a free port extends its run
        /// instead of being refused as "already connected".</summary>
        public Transform FindExistingNear(Vector3 worldPoint, float maxDistance,
            PortService s = PortService.None)
        {
            Transform best = null;
            float bestDist = maxDistance * maxDistance;
            for (int i = 0; i < _runtimePorts.Count; i++)
            {
                var t = _runtimePorts[i];
                if (t == null) continue;
                if (s != PortService.None && !t.name.StartsWith(PrefixFor(s), System.StringComparison.Ordinal)) continue;
                float d = (t.position - worldPoint).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = t; }
            }
            return best;
        }

        /// <summary>True when a pipe of this family already stands on the hub cell just
        /// outside the port — i.e. the fitting is occupied and a second pipe must not be
        /// stacked onto the same seat.</summary>
        public static bool IsPortOccupied(Transform port, float radius)
        {
            if (port == null || radius <= 0.0001f) return false;
            var facing = port.GetComponent<VoxelEngine.Maritime.MaritimePortFacing>();
            Vector3 outward = facing != null
                ? port.parent.TransformDirection(facing.localOutward).normalized
                : port.transform.forward;
            var owner = port.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
            Vector3 mouth = MaritimePorts.SocketMouth(owner, port, outward);
            Vector3 seat = mouth + outward * (radius * 0.9f);
            int hits = UnityEngine.Physics.OverlapSphereNonAlloc(seat, radius, s_portProbe, ~0,
                UnityEngine.QueryTriggerInteraction.Collide);
            for (int i = 0; i < hits; i++)
            {
                var col = s_portProbe[i];
                if (col == null) continue;
                var block = col.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
                if (block == null) continue;
                if (block.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                    || block.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null) return true;
            }
            return false;
        }
        private static readonly UnityEngine.Collider[] s_portProbe = new UnityEngine.Collider[8];

        public Transform FindExisting(PortService s)
        {
            string prefix = PrefixFor(s);
            for (int i = 0; i < _runtimePorts.Count; i++)
            {
                var t = _runtimePorts[i];
                if (t != null && t.name.StartsWith(prefix, System.StringComparison.Ordinal)) return t;
            }
            return null;
        }

        // ── Creation ──────────────────────────────────────────────────
        /// <summary>Install a new dynamic service port. Returns the port transform,
        /// or null when the service is already at capacity. The port is parented to
        /// this engine so it moves + persists with the grid.</summary>
        public Transform AddPort(PortService s, Vector3 localPos, Vector3 localOutward)
        {
            if (!CanAdd(s)) return null;
            if (localOutward.sqrMagnitude < 0.0001f) localOutward = Vector3.up;
            localOutward = localOutward.normalized;

            var record = new VariablePortRecord(s, localPos, localOutward);
            _records.Add(record);
            var port = BuildPortObject(record);
            if (port != null) _runtimePorts.Add(port);
            else _records.RemoveAt(_records.Count - 1);
            VoxelEngine.Fluids.PipeSnap.InvalidateSocketCache();
            return port;
        }

        /// <summary>Roll back one just-created port without disturbing any other fitting.</summary>
        public bool RemovePort(Transform port)
        {
            if (port == null) return false;
            int runtimeIndex = _runtimePorts.IndexOf(port);
            if (runtimeIndex < 0) return false;
            _runtimePorts.RemoveAt(runtimeIndex);
            PortService service = ServiceOf(port);
            for (int i = _records.Count - 1; i >= 0; i--)
            {
                VariablePortRecord record = _records[i];
                if (record == null || record.Service != service) continue;
                if ((record.localPos - port.localPosition).sqrMagnitude > 0.000001f) continue;
                _records.RemoveAt(i);
                break;
            }
            DisablePortColliders(port);
            Destroy(port.gameObject);
            VoxelEngine.Fluids.PipeSnap.InvalidateSocketCache();
            return true;
        }

        /// <summary>Rebuild every dynamic port from saved records (save/load). Clears
        /// any existing dynamic port objects first — idempotent.</summary>
        public void RebuildFromRecords(List<VariablePortRecord> records)
        {
            ClearDynamicObjects();
            _records.Clear();
            if (records == null) return;
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if (r == null) continue;
                if (r.localOutward.sqrMagnitude < 0.0001f) r.localOutward = Vector3.up;
                _records.Add(r);
                var port = BuildPortObject(r);
                if (port != null) _runtimePorts.Add(port);
            }
            // The snap caches each machine's socket list by root transform; the objects it
            // cached were just destroyed and rebuilt, so the machine would aim at nothing.
            VoxelEngine.Fluids.PipeSnap.InvalidateSocketCache();
        }

        /// <summary>Snapshot of the current records for the save system.</summary>
        public List<VariablePortRecord> CaptureRecords()
        {
            var copy = new List<VariablePortRecord>(_records.Count);
            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                if (r == null) continue;
                copy.Add(new VariablePortRecord(r.Service, r.localPos, r.localOutward));
            }
            return copy;
        }

        /// <summary>True when a live pipe flange sits at this port's mouth - the seat the
        /// snap and the plumbing network both measure. Proximity-only on purpose: a
        /// capture/prune filter must never drop a port whose pipe merely seats a little
        /// off the lattice centre.</summary>
        public bool IsPortAttached(Transform port)
        {
            if (port == null) return false;
            if (ServiceOf(port) == PortService.Item) return true; // item pipes are not flange-scanned here
            var owner = port.GetComponentInParent<GridBlock>();
            if (owner == null) return false;
            Vector3 outward = MaritimePorts.PortOutwardWorld(port, transform.forward);
            Vector3 mouth = MaritimePorts.SocketMouth(owner, port, outward);
            return HasLiveFlangeNear(mouth, port.position, null);
        }

        /// <summary>Shared attachment probe (also used by the tank port registry): any
        /// live water/gas pipe flange within 0.40 m of the mouth or the port origin,
        /// optionally ignoring one pipe (the one being removed).</summary>
        internal static bool HasLiveFlangeNear(Vector3 mouth, Vector3 portPos, Object excludePipe)
        {
            const float nearSqr = 0.40f * 0.40f;
            for (int i = 0; i < VoxelEngine.Fluids.WaterPipe.All.Count; i++)
            {
                var pipe = VoxelEngine.Fluids.WaterPipe.All[i];
                if (pipe == null || ReferenceEquals(pipe, excludePipe) || !pipe.isActiveAndEnabled) continue;
                if (FlangeNearWater(pipe, mouth, portPos, nearSqr)) return true;
            }
            for (int i = 0; i < VoxelEngine.Gas.GasPipe.All.Count; i++)
            {
                var pipe = VoxelEngine.Gas.GasPipe.All[i];
                if (pipe == null || ReferenceEquals(pipe, excludePipe) || !pipe.isActiveAndEnabled) continue;
                if (FlangeNearGas(pipe, mouth, portPos, nearSqr)) return true;
            }
            return false;
        }

        private static bool FlangeNearWater(VoxelEngine.Fluids.WaterPipe pipe, Vector3 mouth, Vector3 portPos, float nearSqr)
        {
            for (int p = 0; p < VoxelEngine.Fluids.PipeSnap.MaxPorts; p++)
            {
                if (!VoxelEngine.Fluids.PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out _, out _)) continue;
                if ((pos - mouth).sqrMagnitude <= nearSqr || (pos - portPos).sqrMagnitude <= nearSqr) return true;
            }
            return false;
        }

        private static bool FlangeNearGas(VoxelEngine.Gas.GasPipe pipe, Vector3 mouth, Vector3 portPos, float nearSqr)
        {
            for (int p = 0; p < VoxelEngine.Fluids.PipeSnap.MaxPorts; p++)
            {
                if (!VoxelEngine.Fluids.PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out _, out _)) continue;
                if ((pos - mouth).sqrMagnitude <= nearSqr || (pos - portPos).sqrMagnitude <= nearSqr) return true;
            }
            return false;
        }

        /// <summary>Records whose port still carries a live pipe - the only records the
        /// save system may write. An orphaned port left by a disconnect is dropped at
        /// capture instead of being carried into every future save.</summary>
        public List<VariablePortRecord> CaptureAttachedRecords()
        {
            var copy = new List<VariablePortRecord>(_records.Count);
            if (_runtimePorts.Count != _records.Count)
                return CaptureRecords(); // ports not materialised this session: cannot judge, keep all
            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                if (r == null) continue;
                var port = i < _runtimePorts.Count ? _runtimePorts[i] : null;
                if (port != null && !IsPortAttached(port)) continue;
                copy.Add(new VariablePortRecord(r.Service, r.localPos, r.localOutward));
            }
            return copy;
        }

        /// <summary>Destroy every variable port no live pipe is mated to (post-restore
        /// self-healing pass and live disconnect cleanup share this one rule).</summary>
        public int PruneOrphanedPorts()
        {
            int removed = 0;
            for (int i = _runtimePorts.Count - 1; i >= 0; i--)
            {
                var port = _runtimePorts[i];
                if (port == null) { _runtimePorts.RemoveAt(i); continue; }
                if (IsPortAttached(port)) continue;
                if (RemovePort(port)) removed++;
            }
            return removed;
        }

        /// <summary>Release the variable port this removed pipe was seated on, when no
        /// other live pipe is mated to it. Called from the pipes' OnDestroy - the one
        /// seam every removal path (dismantle, delete, grid teardown) passes through.</summary>
        internal void ReleaseOrphanedNear(List<Vector3> removedFlanges, Object removedPipe, GridBlock hostBlock)
        {
            if (removedFlanges == null || removedFlanges.Count == 0 || hostBlock == null) return;
            const float nearSqr = 0.35f * 0.35f;
            for (int i = _runtimePorts.Count - 1; i >= 0; i--)
            {
                var port = _runtimePorts[i];
                if (port == null) continue;
                Vector3 outward = MaritimePorts.PortOutwardWorld(port, transform.forward);
                Vector3 mouth = MaritimePorts.SocketMouth(hostBlock, port, outward);
                bool near = false;
                for (int f = 0; f < removedFlanges.Count; f++)
                {
                    Vector3 flange = removedFlanges[f];
                    if ((flange - mouth).sqrMagnitude <= nearSqr || (flange - port.position).sqrMagnitude <= nearSqr) { near = true; break; }
                }
                if (!near) continue;
                if (HasLiveFlangeNear(mouth, port.position, removedPipe)) continue;
                Vector3 freedPos = port.position;
                if (!RemovePort(port)) continue;
                if (hostBlock is GridCustomEngine)
                {
                    GridCustomEngine.NotifyPlumbingTopologyChanged(freedPos, 1f);
                    ManifoldBundles.NotifyBlockChanged(hostBlock);
                }
            }
        }

        /// <summary>Pipe-removal entry point: find this pipe's grid, then release its
        /// orphaned variable port on any engine/tank host standing on that grid.</summary>
        internal static void ReleaseOrphanedPortsFor(Object removedPipe)
        {
            if (removedPipe == null) return;
            var water = removedPipe as VoxelEngine.Fluids.WaterPipe;
            var gas = removedPipe as VoxelEngine.Gas.GasPipe;
            GridBlock pipeBlock = water != null ? water.GetGridBlock() : gas != null ? gas.GetGridBlock() : null;
            var grid = pipeBlock != null ? pipeBlock.Grid : null;
            if (grid == null) return;

            var flanges = new List<Vector3>(4);
            if (water != null)
            {
                for (int p = 0; p < VoxelEngine.Fluids.PipeSnap.MaxPorts; p++)
                    if (VoxelEngine.Fluids.PipeSnap.TryGetPortPose(water, p, out Vector3 pos, out _, out _)) flanges.Add(pos);
            }
            else if (gas != null)
            {
                for (int p = 0; p < VoxelEngine.Fluids.PipeSnap.MaxPorts; p++)
                    if (VoxelEngine.Fluids.PipeSnap.TryGetPortPose(gas, p, out Vector3 pos, out _, out _)) flanges.Add(pos);
            }
            if (flanges.Count == 0) return;

            foreach (var block in grid.AllBlocks)
            {
                if (block == null) continue;
                var vports = block.GetComponent<MaritimeVariablePorts>();
                if (vports != null) vports.ReleaseOrphanedNear(flanges, removedPipe, block);
                var tankPorts = block.GetComponent<GridTankVariablePorts>();
                if (tankPorts != null) tankPorts.ReleaseOrphanedNear(flanges, removedPipe, block);
            }
        }

        public bool HasRecords => _records != null && _records.Count > 0;

        private void ClearDynamicObjects()
        {
            for (int i = 0; i < _runtimePorts.Count; i++)
            {
                Transform port = _runtimePorts[i];
                if (port == null) continue;
                DisablePortColliders(port);
                Destroy(port.gameObject);
            }
            _runtimePorts.Clear();
        }

        private static void DisablePortColliders(Transform port)
        {
            if (port == null) return;
            Collider[] colliders = port.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null) colliders[i].enabled = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Live.Clear();
            for (int i = 0; i < s_portProbe.Length; i++) s_portProbe[i] = null;
        }

        // ── Physical port object ──────────────────────────────────────
        // A short color-coded collar + glowing eye sitting proud of the hull. The
        // container carries the MaritimePortFacing tag (single source of truth for
        // snap orientation) and is named with the service prefix so all existing
        // snapping / network code discovers it like an authored port.
        private Transform BuildPortObject(VariablePortRecord r)
        {
            // 21.7.5 - the old colour-coded collar/eye/nipple stack is deleted. It read as
            // a loose washer, a glowing dot and a 35 mm straw (the cylinder primitives are
            // 1 m across, so the ".035" nipple was 35 mm, not the 70 mm the comment claimed)
            // and the manifold plate that later dressed the joint was sized from a totally
            // different stack, so the two never met. A variable port is now ONE heavy
            // bolted bulkhead boss: flush mounting plate with a perimeter bolt ring, a
            // full-diameter weld-neck barrel (1.12x the family barrel radius, never a
            // pinch), a muted service band and a dark gasket face the mating flange
            // presses against. The manifold spool sleeves over the neck when piped.
            // Authored Port_LiquidIO_*/Port_GasIO_* sockets are never touched here.
            var service = r.Service;
            var container = new GameObject(PrefixFor(service) + "_V");
            container.transform.SetParent(transform, false);
            container.transform.localPosition = r.localPos;

            // Orient +Z of the container along the authored outward so child discs
            // face the right way (matches MaritimeMeshBuilder.Port behaviour).
            Vector3 dir = r.localOutward.normalized;
            Vector3 guide = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            container.transform.localRotation = Quaternion.LookRotation(dir, guide);

            var facing = container.AddComponent<MaritimePortFacing>();
            facing.localOutward = dir;

            bool isGas = service == PortService.Oxygen || service == PortService.Exhaust;
            PipeFamily family = isGas ? PipeFamily.Gas : PipeFamily.Liquid;
            float barrel = VoxelEngine.Fluids.LiquidPipeMeshBuilder.BarrelRadiusFor(family);
            float flangeOuter = VoxelEngine.Fluids.LiquidPipeMeshBuilder.FlangeOuterFor(family);
            Color bandColor = service switch
            {
                PortService.Fuel => VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(VoxelEngine.Items.LiquidType.HeavyFuelOil),
                PortService.Coolant => VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(VoxelEngine.Items.LiquidType.MarineEngineCoolant),
                PortService.Oxygen => VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(PipeFamily.Gas),
                PortService.Exhaust => VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(PipeFamily.Gas),
                _ => VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(PipeFamily.Liquid),
            };
            var shared = VoxelEngine.Fluids.LiquidPipeMeshBuilder.GetSharedMaterials(
                new Color(0.52f, 0.54f, 0.57f), bandColor, false, family);
            Material shellMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.ShellSubmesh];
            Material trimMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.TrimSubmesh];
            Material gasketMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.GasketSubmesh];
            Material bandMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.BandSubmesh];

            // Cylinder primitives are 1 m in diameter and 1 m tall: localScale.x/z is the
            // DIAMETER and localScale.y (after the 90-degree X rotation) is the length
            // along the container's +Z. Every radius below is taken from the pipe family.
            float plateFrontZ = 0.021f;
            AddBossPart(container.transform, "BulkheadPlate", flangeOuter * 2f * 0.96f, 0.034f, 0.004f, shellMat);
            float neckFrontZ = plateFrontZ - 0.005f + 0.062f;
            AddBossPart(container.transform, "WeldNeck", barrel * 2f * 1.12f, 0.062f,
                plateFrontZ - 0.005f + 0.031f, trimMat);
            AddBossPart(container.transform, "ServiceBand", barrel * 2f * 1.19f, 0.022f,
                neckFrontZ - 0.013f, bandMat);
            AddBossPart(container.transform, "GasketFace", barrel * 2f * 1.04f, 0.012f,
                neckFrontZ - 0.002f, gasketMat);

            int boltCount = isGas ? 6 : 8;
            float boltDia = Mathf.Clamp(barrel * 0.24f, 0.016f, 0.028f);
            float boltRingR = flangeOuter * 0.74f;
            for (int i = 0; i < boltCount; i++)
            {
                float a = (i / (float)boltCount) * Mathf.PI * 2f;
                var bolt = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                bolt.name = "BulkheadBolt";
                bolt.transform.SetParent(container.transform, false);
                bolt.transform.localPosition = new Vector3(
                    Mathf.Cos(a) * boltRingR, Mathf.Sin(a) * boltRingR, plateFrontZ + 0.004f);
                bolt.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                bolt.transform.localScale = new Vector3(boltDia, 0.020f, boltDia);
                ApplyVisual(bolt, trimMat);
            }

            return container.transform;
        }

        private static void AddBossPart(Transform parent, string partName, float diameter,
            float length, float z, Material mat)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            part.name = partName;
            part.transform.SetParent(parent, false);
            part.transform.localPosition = new Vector3(0f, 0f, z);
            part.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            part.transform.localScale = new Vector3(diameter, length, diameter);
            ApplyVisual(part, mat);
        }

        private static void ApplyVisual(GameObject part, Material mat)
        {
            part.GetComponent<Renderer>().sharedMaterial = mat;
            part.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            part.GetComponent<Renderer>().receiveShadows = false;
            var col = part.GetComponent<Collider>();
            if (col != null) Destroy(col);
        }

    }

    // ════════════════════════════════════════════════════════════════════
    //  PORT PLANNER — used by BuildSystem for liquid / gas / item pipe
    //  snaps. Pure geometry + capacity logic; the caller decides whether to
    //  commit (placement) or just preview (ghost). Ghost ≡ placed because
    //  both run the same math. Exhaust uses the engine's authored exhaust
    //  collectors (no variable exhaust port), so it isn't planned here.
    // ════════════════════════════════════════════════════════════════════
    public static class MaritimePortPlanner
    {
        public struct Plan
        {
            public bool ok;               // a pipe can attach here (new or existing port)
            public bool reusesExisting;   // snapping to an already-installed port
            public bool atCap;            // rejected: service already at capacity
            public PortService service;
            public Vector3 portLocal;     // engine-local dynamic-port position
            public Vector3 outLocal;      // engine-local outward (for MaritimePortFacing)
            public Vector3 seatGridLocal; // grid-local occupancy cell (snapped to the detail lattice)
            public Vector3 anchorGridLocal; // exact socket-mouth pose; may differ from the occupancy cell
            public Vector3Int faceAxis;   // grid-space outward face axis
            public Transform existing;    // existing port transform when reusesExisting
        }

        /// <summary>Plan a liquid / gas / item pipe attachment onto an engine surface.</summary>
        public static Plan PlanPipe(GridEntity grid, GridCustomEngine engine, PipeFamily family,
            Vector3 hitPointWorld, Vector3 hitNormalWorld, float detailCell)
        {
            var plan = new Plan();
            if (grid == null || engine == null) return plan;

            // Planning is deliberately side-effect free. In particular, do not AddComponent
            // here: previewing, cancelling and changing the held shape must leave no empty
            // port registry or variable-port record on the engine.
            var vports = engine.GetComponent<MaritimeVariablePorts>();
            if (vports == null) vports = engine.GetComponentInChildren<MaritimeVariablePorts>(true);
            float reach = detailCell * 1.5f;
            PortService service = ResolveService(family, grid, vports, engine.Scale, hitPointWorld, engine, reach);
            plan.service = service;

            // This engine tier doesn't offer that service (e.g. a liquid pipe on the
            // solid-fuel Crude engine) — decline so placement falls through to a normal
            // detail-lattice pipe instead of forcing an unsupported port.
            if (!MaritimeVariablePorts.IsServiceAllowed(engine.Scale, service)) return plan;

            // A player-installed variable port is a single-pipe service socket.
            // Do NOT re-snap additional pipes to it: that made multiple pipes try to
            // share one dynamic connector. Treat an existing variable service port as
            // full so the builder shows the same red over-cap feedback as engines.
            // A player-installed variable port is a single-pipe service socket: while a pipe
            // stands on it, a second one is refused. Aim AT the fitting to extend its run —
            // that is a reuse, not a duplicate. An AUTHORED port (no `_V`) is not a dynamic
            // socket at all, so a fresh run may always claim it; refusing those is what made
            // the second gas pipe on an engine look like it "connected to oxygen instead".
            var existing = vports != null
                ? vports.FindExistingNear(hitPointWorld, reach, service) ?? vports.FindExisting(service)
                : null;
            bool occupied = existing != null && MaritimeVariablePorts.IsPortOccupied(existing, detailCell);
            plan.existing = existing;
            if (existing != null && occupied)
            {
                plan.reusesExisting = true;
                FillSeatFromPort(grid, engine, existing, detailCell, ref plan);
                plan.atCap = true;
                return plan;
            }
            if (existing != null)
            {
                // Reuse the fitting's own published pose. Do not install a second record
                // merely because the per-service record cap has already been reached.
                plan.reusesExisting = true;
                FillSeatFromPort(grid, engine, existing, detailCell, ref plan);
                plan.ok = true;
                return plan;
            }

            if (vports != null && !vports.CanAdd(service))
            {
                // Still compute the chassis/grid-bound preview geometry for the red
                // over-cap ghost. Otherwise callers only had default local positions,
                // which could draw the service ring at the construct Rigidbody origin
                // instead of on the engine hull the player is aiming at.
                FillSeatFromSurface(grid, engine, hitPointWorld, hitNormalWorld, detailCell, ref plan);
                plan.atCap = true; // → caller shows "<service> already connected (max N)"
                return plan;
            }

            FillSeatFromSurface(grid, engine, hitPointWorld, hitNormalWorld, detailCell, ref plan);
            plan.ok = true;
            return plan;
        }

        // The dynamic port collar mounts FLUSH on the hull (inset a touch so it reads
        // as bolted to the engine — never floating off the collider). The pipe hub
        // claims the detail cell just OUTSIDE the surface; the caller snaps the hub
        // onto that lattice cell so placement is fine-grid aligned.
        private static void FillSeatFromSurface(GridEntity grid, GridCustomEngine engine,
            Vector3 hitPointWorld, Vector3 hitNormalWorld, float detailCell, ref Plan plan)
        {
            Vector3 outWorld = SnapOutwardToWorld(grid, hitNormalWorld);

            // Keep the lattice cell for occupancy, but seat the actual pipe on the same
            // SocketMouth that PipeSnap and the plumbing network will use after the port is
            // created. A lattice-centre anchor used to sit one stub away from that mouth,
            // so the pipe looked attached while the network correctly refused the joint.
            Vector3 rawPortGridLocal = grid.transform.InverseTransformPoint(
                hitPointWorld - outWorld * 0.02f);
            Vector3 portWorld = grid.transform.TransformPoint(rawPortGridLocal);
            Vector3 mouthWorld = MaritimePorts.SocketMouth(engine, portWorld, outWorld);
            Vector3 rawSeatGridLocal = grid.transform.InverseTransformPoint(
                mouthWorld + outWorld * (detailCell * 0.55f));
            Vector3 snappedSeatGridLocal = new Vector3(
                Mathf.Floor(rawSeatGridLocal.x / detailCell + 0.5f) * detailCell,
                Mathf.Floor(rawSeatGridLocal.y / detailCell + 0.5f) * detailCell,
                Mathf.Floor(rawSeatGridLocal.z / detailCell + 0.5f) * detailCell);

            plan.portLocal = engine.transform.InverseTransformPoint(portWorld);
            plan.outLocal = engine.transform.InverseTransformDirection(outWorld).normalized;
            plan.seatGridLocal = snappedSeatGridLocal;
            plan.anchorGridLocal = grid.transform.InverseTransformPoint(mouthWorld);
            plan.faceAxis = UnifiedGridTopology.SnapFaceAxis(grid, outWorld);
            if (plan.faceAxis == Vector3Int.zero) plan.faceAxis = Vector3Int.up;
        }

        // When reusing an existing dynamic port, seat the pipe one stub-distance beyond
        // the port along its authored outward (identical look to a fresh port).
        private static void FillSeatFromPort(GridEntity grid, GridCustomEngine engine,
            Transform port, float detailCell, ref Plan plan)
        {
            Vector3 outWorld = MaritimePorts.PortOutwardWorld(port, engine.transform.up);
            Vector3 mouthWorld = MaritimePorts.SocketMouth(engine, port, outWorld);
            Vector3 seatWorld = mouthWorld + outWorld * (detailCell * 0.55f);
            Vector3 seatGridLocal = grid.transform.InverseTransformPoint(seatWorld);
            plan.portLocal = engine.transform.InverseTransformPoint(port.position);
            plan.outLocal = engine.transform.InverseTransformDirection(outWorld).normalized;
            plan.seatGridLocal = new Vector3(
                Mathf.Floor(seatGridLocal.x / detailCell + 0.5f) * detailCell,
                Mathf.Floor(seatGridLocal.y / detailCell + 0.5f) * detailCell,
                Mathf.Floor(seatGridLocal.z / detailCell + 0.5f) * detailCell);
            plan.anchorGridLocal = grid.transform.InverseTransformPoint(mouthWorld);
            plan.faceAxis = UnifiedGridTopology.SnapFaceAxis(grid, outWorld);
            if (plan.faceAxis == Vector3Int.zero) plan.faceAxis = Vector3Int.up;
        }

        /// <summary>Snap a world normal to the nearest grid-frame cardinal axis so
        /// ports + pipes always route along clean lattice lines.</summary>
        private static Vector3 SnapOutwardToWorld(GridEntity grid, Vector3 normalWorld)
        {
            Vector3 local = grid.transform.InverseTransformDirection(
                normalWorld.sqrMagnitude > 0.0001f ? normalWorld.normalized : Vector3.up);
            float ax = Mathf.Abs(local.x), ay = Mathf.Abs(local.y), az = Mathf.Abs(local.z);
            Vector3 card;
            if (ax >= ay && ax >= az) card = new Vector3(Mathf.Sign(LocalSign(local.x)), 0f, 0f);
            else if (ay >= ax && ay >= az) card = new Vector3(0f, Mathf.Sign(LocalSign(local.y)), 0f);
            else card = new Vector3(0f, 0f, Mathf.Sign(LocalSign(local.z)));
            Vector3 world = grid.transform.TransformDirection(card).normalized;
            return world.sqrMagnitude > 0.0001f ? world : Vector3.up;
        }
        private static float LocalSign(float v) => Mathf.Approximately(v, 0f) ? 1f : v;

        // ── Service resolution ────────────────────────────────────────
        private static PortService ResolveService(PipeFamily family, GridEntity grid,
            MaritimeVariablePorts vports, EngineScale tier, Vector3 hitPoint,
            GridCustomEngine engine, float reach)
        {
            switch (family)
            {
                case PipeFamily.Liquid: return ResolveLiquidService(grid, vports, hitPoint);
                case PipeFamily.Gas:    return MaritimeVariablePorts.ResolveGasService(grid, engine, vports, hitPoint, reach);
                case PipeFamily.Item:   return PortService.Item;
                default:                return PortService.Fuel;
            }
        }

        // Liquid pipes are generic; the SERVICE (fuel vs coolant) is inferred from what
        // the pipe run being extended actually carries — queried through the cached
        // liquid network from the nearest already-placed liquid pipe. When nothing is
        // connected yet (building engine-first) we fall back to "what the engine still
        // needs". There is deliberately NO auto-switch when a service is full, so the
        // caller surfaces the "<service> already connected (max N)" message.
        private static PortService ResolveLiquidService(GridEntity grid, MaritimeVariablePorts vports, Vector3 hitPoint)
        {
            // Belt and braces: an engine with no port registry yet simply has nothing
            // installed, so the first liquid run it receives is its fuel line.
            if (vports == null) return PortService.Fuel;

            bool hasFuel = false, hasCoolant = false;
            var net = GridLiquidNetwork.Instance;
            var seed = FindNearestPipe(grid, hitPoint, isGas: false);
            if (net != null && seed != null)
            {
                hasFuel =
                    net.AvailableLiquidFor(seed, LiquidType.HeavyFuelOil) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.MarineGasOil) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.LiquidFuel) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.CrudeOil) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.RefinedOil) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Lpg) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Naphtha) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Kerosene) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Diesel) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Gasoline) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Biofuel) > 0.001f;
                hasCoolant =
                    net.AvailableLiquidFor(seed, LiquidType.MarineEngineCoolant) > 0.001f ||
                    net.AvailableLiquidFor(seed, LiquidType.Water) > 0.001f;
            }

            if (hasFuel && !hasCoolant) return PortService.Fuel;
            if (hasCoolant && !hasFuel) return PortService.Coolant;
            // Ambiguous (both / neither) — assign by what the engine still needs.
            return !vports.HasAny(PortService.Fuel) ? PortService.Fuel
                : !vports.HasAny(PortService.Coolant) ? PortService.Coolant
                : PortService.Fuel;
        }

        /// <summary>Nearest already-placed pipe of the family within ~3 m of the aim
        /// point — the run the player is extending. Used to read what it carries.</summary>
        public static GridBlock FindNearestPipe(GridEntity grid, Vector3 worldPos, bool isGas)
        {
            GridBlock best = null;
            float bestSq = 9f; // 3 m
            foreach (var b in grid.AllBlocks)
            {
                if (b == null) continue;
                bool match = isGas
                    ? b.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                    : b.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
                if (!match) continue;
                float d = (b.transform.position - worldPos).sqrMagnitude;
                if (d < bestSq) { bestSq = d; best = b; }
            }
            return best;
        }
    }
}
