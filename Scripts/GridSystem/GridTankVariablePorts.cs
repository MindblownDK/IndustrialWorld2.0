// Assets/Scripts/VoxelEngine/GridSystem/GridTankVariablePorts.cs
//
// Additive, save-compatible variable pipe ports for grid gas/liquid tanks.
// Works like maritime engine variable ports: the player aims at a tank face while
// holding the matching pipe, a small colored connector is installed on the tank
// hull, and the pipe snaps to the Detail lattice cell just outside that point.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Maritime;

namespace VoxelEngine.GridSystem
{
    public enum GridTankPortFamily : byte
    {
        Liquid = 0,
        Gas = 1,
    }

    [System.Serializable]
    public class GridTankPortRecord
    {
        public int family;
        public Vector3 localPos;
        public Vector3 localOutward;

        public GridTankPortRecord() { }
        public GridTankPortRecord(GridTankPortFamily family, Vector3 localPos, Vector3 localOutward)
        {
            this.family = (int)family;
            this.localPos = localPos;
            this.localOutward = localOutward;
        }

        public GridTankPortFamily Family => (GridTankPortFamily)family;
    }

    [DisallowMultipleComponent]
    public sealed class GridTankVariablePorts : MonoBehaviour
    {
        [SerializeField] private List<GridTankPortRecord> _records = new();
        private readonly List<Transform> _runtimePorts = new(4);

        // 21.7.5 - live-instance registry for the ONE post-restore orphan prune
        // (same pattern as MaritimeVariablePorts.Live / GridCustomEngine.Active).
        internal static readonly List<GridTankVariablePorts> Live = new List<GridTankVariablePorts>(8);

        private void Awake()
        {
            if (!Live.Contains(this)) Live.Add(this);
        }

        private void OnDestroy()
        {
            Live.Remove(this);
        }

        public bool HasRecords => _records != null && _records.Count > 0;

        /// <summary>How many ports of a family this host carries — authored flanges are
        /// not counted, only the ones the player installed with the pipe tool (those are
        /// the ones that get a `_V` suffix and the ones a second pipe would duplicate).</summary>
        public int CountPorts(GridTankPortFamily family)
        {
            int n = 0;
            if (_records != null)
                for (int i = 0; i < _records.Count; i++)
                    if (_records[i] != null && _records[i].Family == family) n++;
            return n;
        }

        /// <summary>Nearest installed port of a family to a world point, or null. Used by
        /// the pipe snap so that aiming AT an installed port extends its run instead of
        /// being told the service is full.</summary>
        public Transform FindNearestPort(GridTankPortFamily family, Vector3 worldPoint, float maxDistance)
        {
            if (_runtimePorts.Count == 0) return null;
            string prefix = PrefixFor(family);
            Transform best = null;
            float bestDist = maxDistance * maxDistance;
            for (int i = 0; i < _runtimePorts.Count; i++)
            {
                var t = _runtimePorts[i];
                if (t == null || !t.name.StartsWith(prefix, System.StringComparison.Ordinal)) continue;
                float d = (t.position - worldPoint).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = t; }
            }
            return best;
        }

        public static string PrefixFor(GridTankPortFamily family)
            => family == GridTankPortFamily.Gas ? "Port_GasIO" : "Port_LiquidIO";

        public static Color ColorFor(GridTankPortFamily family)
            // 21.7.5 - muted band tints: the loud red/blue markers are gone; the port
            // boss carries the same restrained service band as the pipe mesh.
            => family == GridTankPortFamily.Gas
                ? new Color(0.42f, 0.48f, 0.55f, 1f)
                : new Color(0.55f, 0.62f, 0.72f, 1f);

        public static string LabelFor(GridTankPortFamily family)
            => family == GridTankPortFamily.Gas ? "Gas tank port" : "Liquid tank port";

        public Transform AddPort(GridTankPortFamily family, Vector3 localPos, Vector3 localOutward)
        {
            if (localOutward.sqrMagnitude < 0.0001f) localOutward = Vector3.up;
            localOutward = localOutward.normalized;

            var existing = FindNear(family, localPos, 0.08f);
            if (existing != null) return existing;

            var record = new GridTankPortRecord(family, localPos, localOutward);
            _records.Add(record);
            var port = BuildPortObject(record);
            if (port != null) _runtimePorts.Add(port);
            VoxelEngine.Fluids.PipeSnap.InvalidateSocketCache();
            return port;
        }

        /// <summary>Roll back the exact record created by AddPort. When AddPort reused an
        /// existing nearby fitting it returns that fitting and false; callers must then
        /// leave it alone. Never remove an older fitting because its pose happens to match.</summary>
        public bool RemovePort(Transform port)
        {
            if (port == null) return false;
            int index = _runtimePorts.IndexOf(port);
            if (index < 0) return false;
            GridTankPortFamily family = port.name.StartsWith(PrefixFor(GridTankPortFamily.Gas), System.StringComparison.Ordinal)
                ? GridTankPortFamily.Gas : GridTankPortFamily.Liquid;
            int recordIndex = -1;
            float closest = float.PositiveInfinity;
            for (int i = _records.Count - 1; i >= 0; i--)
            {
                GridTankPortRecord record = _records[i];
                if (record == null || record.Family != family) continue;
                float distance = (record.localPos - port.localPosition).sqrMagnitude;
                if (distance < closest) { closest = distance; recordIndex = i; }
            }
            // A reused pre-existing port is not owned by this transaction.
            if (recordIndex < 0 || closest > 0.000001f) return false;
            _records.RemoveAt(recordIndex);
            _runtimePorts.RemoveAt(index);
            DisablePortColliders(port);
            Destroy(port.gameObject);
            VoxelEngine.Fluids.PipeSnap.InvalidateSocketCache();
            return true;
        }

        public List<GridTankPortRecord> CaptureRecords()
        {
            var copy = new List<GridTankPortRecord>(_records.Count);
            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                if (r == null) continue;
                copy.Add(new GridTankPortRecord(r.Family, r.localPos, r.localOutward));
            }
            return copy;
        }

        /// <summary>True when a live pipe flange sits at this port's mouth.</summary>
        public bool IsPortAttached(Transform port)
        {
            if (port == null) return false;
            var owner = port.GetComponentInParent<GridBlock>();
            if (owner == null) return false;
            Vector3 outward = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(port, transform.forward);
            Vector3 mouth = VoxelEngine.Maritime.MaritimePorts.SocketMouth(owner, port, outward);
            return MaritimeVariablePorts.HasLiveFlangeNear(mouth, port.position, null);
        }

        /// <summary>Records whose port still carries a live pipe - the only records the
        /// save system may write.</summary>
        public List<GridTankPortRecord> CaptureAttachedRecords()
        {
            var copy = new List<GridTankPortRecord>(_records.Count);
            if (_runtimePorts.Count != _records.Count)
                return CaptureRecords(); // ports not materialised this session: cannot judge, keep all
            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                if (r == null) continue;
                var port = i < _runtimePorts.Count ? _runtimePorts[i] : null;
                if (port != null && !IsPortAttached(port)) continue;
                copy.Add(new GridTankPortRecord(r.Family, r.localPos, r.localOutward));
            }
            return copy;
        }

        /// <summary>Destroy every variable port no live pipe is mated to.</summary>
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
        /// other live pipe is mated to it (live disconnect cleanup).</summary>
        internal void ReleaseOrphanedNear(List<Vector3> removedFlanges, Object removedPipe, GridBlock hostBlock)
        {
            if (removedFlanges == null || removedFlanges.Count == 0 || hostBlock == null) return;
            const float nearSqr = 0.35f * 0.35f;
            for (int i = _runtimePorts.Count - 1; i >= 0; i--)
            {
                var port = _runtimePorts[i];
                if (port == null) continue;
                Vector3 outward = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(port, transform.forward);
                Vector3 mouth = VoxelEngine.Maritime.MaritimePorts.SocketMouth(hostBlock, port, outward);
                bool near = false;
                for (int f = 0; f < removedFlanges.Count; f++)
                {
                    Vector3 flange = removedFlanges[f];
                    if ((flange - mouth).sqrMagnitude <= nearSqr || (flange - port.position).sqrMagnitude <= nearSqr) { near = true; break; }
                }
                if (!near) continue;
                if (MaritimeVariablePorts.HasLiveFlangeNear(mouth, port.position, removedPipe)) continue;
                if (!RemovePort(port)) continue;
                ManifoldBundles.NotifyBlockChanged(hostBlock);
            }
        }

        public void RebuildFromRecords(List<GridTankPortRecord> records)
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

        private Transform FindNear(GridTankPortFamily family, Vector3 localPos, float radius)
        {
            string prefix = PrefixFor(family);
            float r2 = radius * radius;
            for (int i = 0; i < _runtimePorts.Count; i++)
            {
                var t = _runtimePorts[i];
                if (t == null || !t.name.StartsWith(prefix, System.StringComparison.Ordinal)) continue;
                if ((t.localPosition - localPos).sqrMagnitude <= r2) return t;
            }
            return null;
        }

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
            s_matCache.Clear();
        }

        private Transform BuildPortObject(GridTankPortRecord r)
        {
            // 21.7.5 - the 0.12-disc + 0.08-eye marker stack is deleted (the "fat wall
            // plate with a tiny straw" of the playtest): it never met the manifold
            // spool it was supposed to dress, so every seated pipe showed a plunger
            // stack between the wall and the glass flange. The tank port is now the
            // SAME heavy bolted bulkhead boss the engine uses: plate at flange scale
            // with a perimeter bolt ring, full-diameter weld-neck barrel, muted
            // service band and a gasket face - one standard part, one shared rule.
            var container = new GameObject(PrefixFor(r.Family) + "_V");
            container.transform.SetParent(transform, false);
            container.transform.localPosition = r.localPos;

            Vector3 dir = r.localOutward.normalized;
            Vector3 guide = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            container.transform.localRotation = Quaternion.LookRotation(dir, guide);
            var facing = container.AddComponent<VoxelEngine.Maritime.MaritimePortFacing>();
            facing.localOutward = dir;

            bool isGas = r.Family == GridTankPortFamily.Gas;
            PipeFamily family = isGas ? PipeFamily.Gas : PipeFamily.Liquid;
            float barrel = VoxelEngine.Fluids.LiquidPipeMeshBuilder.BarrelRadiusFor(family);
            float flangeOuter = VoxelEngine.Fluids.LiquidPipeMeshBuilder.FlangeOuterFor(family);
            Color bandColor = isGas
                ? VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(PipeFamily.Gas)
                : VoxelEngine.Fluids.LiquidPipeDefinition.BandColorFor(PipeFamily.Liquid);
            var shared = VoxelEngine.Fluids.LiquidPipeMeshBuilder.GetSharedMaterials(
                new Color(0.52f, 0.54f, 0.57f), bandColor, false, family);
            Material shellMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.ShellSubmesh];
            Material trimMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.TrimSubmesh];
            Material gasketMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.GasketSubmesh];
            Material bandMat = shared[VoxelEngine.Fluids.LiquidPipeMeshBuilder.BandSubmesh];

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

        private static void ApplyVisual(GameObject go, Material mat)
        {
            var col = go.GetComponent<Collider>();
            if (col != null) { col.enabled = false; Object.Destroy(col); }
            var rend = go.GetComponent<Renderer>();
            if (rend != null) rend.sharedMaterial = mat;
        }

        private static readonly Dictionary<int, Material> s_matCache = new();
        private static Material PortMaterial(Color color, Color emissive)
        {
            int key = (Mathf.RoundToInt(color.r * 255) << 16)
                | (Mathf.RoundToInt(color.g * 255) << 8)
                | Mathf.RoundToInt(color.b * 255);
            if (s_matCache.TryGetValue(key, out var cached) && cached != null) return cached;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = new Material(shader) { color = color };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.35f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.70f);
            if (mat.HasProperty("_EmissionColor")) { mat.EnableKeyword("_EMISSION"); mat.SetColor("_EmissionColor", emissive); }
            s_matCache[key] = mat;
            return mat;
        }
    }
}
