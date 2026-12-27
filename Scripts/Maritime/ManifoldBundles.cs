// Assets/Scripts/VoxelEngine/Maritime/ManifoldBundles.cs
//
// Stage 4 — the hose that dresses a joint the pipe system already accepts.
//
// A pipe that terminates on a custom engine, a tank or a multi-port machine is plumbed,
// but the last hand-span between the pipe's own flange and the machine's fitting was bare
// geometry: a flange floating a few centimetres off a boss, or a hose going nowhere. This
// owner draws that span as a real bundle - an armored line swept between the two flanges,
// a bolted mounting plate and a dark gasket ring at BOTH ends, service-tinted, with
// parallel lines sharing the same face offset onto their own lanes.
//
// It never invents a connection. A line is built only for a pipe end that PipeSnap already
// reports as seated on the block's own face or socket, so an unpiped engine stays bare and
// a mismatched service never gets a hose (21.5.0 fuel and coolant rules still decide what
// the engine does with the fluid; this file only draws what is already true).
//
// Lifecycle: one host per block, rebuilt on a topology or fluid-type change, torn down
// per-line when its pipe goes, disposed with the block. No Update(), no per-frame physics,
// no per-instance materials, no allocation on a frame.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine.Fluids;
using VoxelEngine.Gas;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;

namespace VoxelEngine.Maritime
{
    /// <summary>
    /// The bundle lines of one machine. Lives on the block's own GameObject, so a dismantled
    /// or destroyed block takes its hoses with it instead of leaving them in the world.
    /// </summary>
    public sealed class ManifoldBundleHost : MonoBehaviour
    {
        private const string RootName = "__ManifoldBundles";
        private const string LineName = "BundleLine";
        private const float LineRadius = 0.042f;
        private const float PlateOuterMul = 1.95f;
        private const float GasketOuterMul = 1.62f;
        private const float PlateThickness = 0.022f;
        private const float GasketThickness = 0.012f;
        private const float LaneSpacing = 0.062f;
        private const float ApproachLength = 0.42f;
        private const int SweepSteps = 16;
        private const int SweepSides = 12;
        private const int PlateSides = 20;

        private GridBlock _block;
        private Transform _root;
        private readonly List<GameObject> _lines = new List<GameObject>(4);
        private readonly List<Transform> _ports = new List<Transform>(8);
        private readonly List<PipeFamily> _portFamilies = new List<PipeFamily>(8);
        private readonly List<WaterPipe> _liquidEnds = new List<WaterPipe>(4);
        private readonly List<GasPipe> _gasEnds = new List<GasPipe>(4);

        public GridBlock Block => _block;
        public int LineCount => _lines.Count;

        internal void Bind(GridBlock block)
        {
            _block = block;
        }

        internal void Rebuild()
        {
            ClearLines();
            if (_block == null || !isActiveAndEnabled) return;
            if (_block.Grid == null) return;

            CollectPorts();
            if (_ports.Count == 0) return;

            float cs = _block.Grid.gridSize.CellSize();
            CollectLinkedEnds(cs);
            if (_liquidEnds.Count == 0 && _gasEnds.Count == 0) return;

            EnsureRoot();

            // Lanes: lines aiming at the same face of the same block share one clamp plate but
            // run beside each other, so a fuel main, a return and a coolant pair never clip.
            int liquidLane = 0;
            for (int i = 0; i < _liquidEnds.Count; i++)
                BuildLine(_liquidEnds[i], ref liquidLane);
            int gasLane = 0;
            for (int i = 0; i < _gasEnds.Count; i++)
                BuildLine(_gasEnds[i], ref gasLane);
        }

        /// <summary>Tears down the line fed by one pipe, leaving every other line running.</summary>
        internal void ReleaseLineFor(Object pipe)
        {
            if (pipe == null || _lines.Count == 0) return;
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                GameObject line = _lines[i];
                if (line == null) { _lines.RemoveAt(i); continue; }
                var tag = line.GetComponent<ManifoldLineTag>();
                if (tag == null || !ReferenceEquals(tag.Owner, pipe)) continue;
                _lines.RemoveAt(i);
                DestroyLine(line);
            }
        }

        internal void Dispose()
        {
            ClearLines();
            if (_root != null)
            {
                DestroyImmediateSafe(_root.gameObject);
                _root = null;
            }
        }

        private void OnDisable() => Dispose();

        private void OnDestroy() => Dispose();

        // ── Discovery ────────────────────────────────────────────────────────

        private void CollectPorts()
        {
            _ports.Clear();
            _portFamilies.Clear();
            string[] liquid = MaritimePorts.LiquidPrefixes;
            string[] gas = MaritimePorts.GasPrefixes;
            // A rebuild event, not a frame: one walk of the block's own hierarchy is cheaper
            // than keeping a port list in sync with an authored prefab.
            Transform[] all = _block.transform.GetComponentsInChildren<Transform>(true);
            for (int c = 0; c < all.Length; c++)
            {
                Transform child = all[c];
                if (child == null || child == _block.transform) continue;
                string name = child.name;
                if (HasPrefix(name, liquid)) { _ports.Add(child); _portFamilies.Add(PipeFamily.Liquid); }
                else if (HasPrefix(name, gas)) { _ports.Add(child); _portFamilies.Add(PipeFamily.Gas); }
            }
        }

        private void CollectLinkedEnds(float cellSize)
        {
            _liquidEnds.Clear();
            _gasEnds.Clear();

            // A world-placed pipe is linked through a flange on this block's own face; a grid
            // pipe is linked the same way, so one test answers both.
            s_faces.Clear();
            var hostGrid = _block.Grid;
            if (hostGrid != null)
            {
                foreach (var cell in hostGrid.OccupiedCells)
                {
                    if (cell.Value != _block) continue;
                    s_faces.Add(hostGrid.GridToWorld(cell.Key));
                }
            }

            for (int i = 0; i < WaterPipe.All.Count; i++)
            {
                WaterPipe pipe = WaterPipe.All[i];
                if (pipe == null) continue;
                if (!IsLinked(pipe, _block, cellSize)) continue;
                if (!HasOpenEndNear(pipe)) continue;
                _liquidEnds.Add(pipe);
                if (_liquidEnds.Count >= 6) break;
            }

            for (int i = 0; i < GasPipe.All.Count; i++)
            {
                GasPipe pipe = GasPipe.All[i];
                if (pipe == null) continue;
                if (!IsLinked(pipe, _block, cellSize)) continue;
                if (!HasOpenEndNear(pipe)) continue;
                _gasEnds.Add(pipe);
                if (_gasEnds.Count >= 6) break;
            }
        }

        private static bool IsLinked(WaterPipe pipe, GridBlock block, float cellSize)
        {
            if (PipeSnap.FlangeMeetsBlockFace(pipe, s_faces, cellSize)) return true;
            return pipe.GetGridBlock() == block;
        }

        private static bool IsLinked(GasPipe pipe, GridBlock block, float cellSize)
        {
            if (PipeSnap.FlangeMeetsBlockFace(pipe, s_faces, cellSize)) return true;
            return pipe.GetGridBlock() == block;
        }

        /// <summary>The far end of a run is the end a bundle dresses; a fully mated pipe has none.</summary>
        private static bool HasOpenEndNear(WaterPipe pipe)
        {
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out _, out _)) continue;
                if (!PipeSnap.IsPortMated(pos, pipe)) return true;
            }
            return false;
        }

        private static bool HasOpenEndNear(GasPipe pipe)
        {
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out _, out _)) continue;
                if (!PipeSnap.IsPortMated(pos, pipe)) return true;
            }
            return false;
        }

        // ── Geometry ─────────────────────────────────────────────────────────

        private void BuildLine(WaterPipe pipe, ref int lane)
        {
            if (pipe == null) return;
            if (!TryChoosePort(PipeFamily.Liquid, pipe.transform.position, out Transform port, out Vector3 portOut))
                return;
            if (!TryChooseEnd(pipe, port.position, out Vector3 flangePos, out Vector3 flangeOut)) return;
            Build(pipe, PipeFamily.Liquid, pipe.carriedFluid, null,
                flangePos, flangeOut, port.position, portOut, ref lane);
        }

        private void BuildLine(GasPipe pipe, ref int lane)
        {
            if (pipe == null) return;
            if (!TryChoosePort(PipeFamily.Gas, pipe.transform.position, out Transform port, out Vector3 portOut))
                return;
            if (!TryChooseEnd(pipe, port.position, out Vector3 flangePos, out Vector3 flangeOut)) return;
            Build(pipe, PipeFamily.Gas, null, pipe.carriedGas,
                flangePos, flangeOut, port.position, portOut, ref lane);
        }

        private void Build(Object owner, PipeFamily family, LiquidType? liquid, GasType? gas,
            Vector3 flangePos, Vector3 flangeOut, Vector3 portPos, Vector3 portOut, ref int lane)
        {
            Vector3 axisA = flangeOut.sqrMagnitude > 1e-4f ? flangeOut.normalized : Vector3.up;
            Vector3 axisB = portOut.sqrMagnitude > 1e-4f ? portOut.normalized : -axisA;

            // The lane runs tangentially across the face the two ends share, so lines that
            // converge on one block sit side by side instead of inside each other.
            Vector3 across = Vector3.Cross(axisA, axisB);
            if (across.sqrMagnitude < 1e-4f) across = Vector3.Cross(axisA, Vector3.up);
            if (across.sqrMagnitude < 1e-4f) across = Vector3.Cross(axisA, Vector3.right);
            across.Normalize();
            Vector3 laneOffset = across * (lane * LaneSpacing);
            lane++;

            Vector3 a = flangePos + axisA * 0.02f + laneOffset;
            Vector3 b = portPos + axisB * 0.02f + laneOffset;
            float span = Vector3.Distance(a, b);
            if (span < 0.03f) return;
            float approach = Mathf.Min(ApproachLength, span * 0.45f);

            Vector3 c1 = a + axisA * approach;
            Vector3 c2 = b + axisB * approach;

            ServiceTint(family, liquid, gas, out Color shell, out Color band);

            var line = new GameObject(LineName);
            line.transform.SetParent(_root, false);
            var tag = line.AddComponent<ManifoldLineTag>();
            tag.Owner = owner;
            tag.Service = liquid.HasValue ? liquid.Value.DisplayName() : gas.HasValue ? gas.Value.ToString() : family.ToString();
            _lines.Add(line);

            Material[] shared = LiquidPipeMeshBuilder.GetSharedMaterials(shell, band, false, family);
            if (shared == null || shared.Length < 3) return;
            Material hoseMat = shared[LiquidPipeMeshBuilder.ShellSubmesh];
            Material trimMat = shared[LiquidPipeMeshBuilder.TrimSubmesh];
            Material gasketMat = shared[LiquidPipeMeshBuilder.GasketSubmesh];

            Mesh hose = EngineWorksMeshBuilder.MakeSweptCubic(a, c1, c2, b,
                LineRadius, SweepSteps, SweepSides, true);
            Attach(line.transform, "Hose", hose, hoseMat, false);

            float plateOuter = LineRadius * PlateOuterMul;
            float plateBore = LineRadius * 0.55f;
            Mesh plates = Combine(
                MakeRing(plateOuter, plateBore, PlateThickness, PlateSides, a, axisA),
                MakeRing(plateOuter, plateBore, PlateThickness, PlateSides, b, axisB));
            Attach(line.transform, "Plates", plates, trimMat, true);

            float gasketOuter = LineRadius * GasketOuterMul;
            Mesh gaskets = Combine(
                MakeRing(gasketOuter, plateBore, GasketThickness, PlateSides, a + axisA * -PlateThickness, axisA),
                MakeRing(gasketOuter, plateBore, GasketThickness, PlateSides, b + axisB * -PlateThickness, axisB));
            Attach(line.transform, "Gaskets", gaskets, gasketMat, true);

            // Shared stainless clamps at the two shoulders where the flex meets its plates.
            Mesh clamps = Combine(
                MakeClamp(a + axisA * (approach * 0.5f), axisA),
                MakeClamp(b + axisB * (approach * 0.5f), axisB));
            Attach(line.transform, "Clamps", clamps, trimMat, true);
        }

        private static Mesh MakeClamp(Vector3 centre, Vector3 axis)
        {
            float r = LineRadius * 1.34f;
            return MakeRing(r, LineRadius * 1.02f, 0.026f, PlateSides, centre, axis);
        }

        private void EnsureRoot()
        {
            if (_root != null) return;
            var go = new GameObject(RootName);
            go.transform.SetParent(transform, false);
            _root = go.transform;
        }

        private static void Attach(Transform parent, string name, Mesh mesh, Material material, bool smallPart)
        {
            if (mesh == null || material == null) return;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            // A collar or a clamp is small hardware: it neither casts nor receives, so a
            // finished hull is not carrying forty extra shadow casters.
            renderer.shadowCastingMode = smallPart ? ShadowCastingMode.Off : ShadowCastingMode.On;
            renderer.receiveShadows = !smallPart;
        }

        private void ClearLines()
        {
            for (int i = 0; i < _lines.Count; i++)
                if (_lines[i] != null) DestroyLine(_lines[i]);
            _lines.Clear();
        }

        private static void DestroyLine(GameObject line)
        {
            var filters = line.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i] == null) continue;
                Mesh mesh = filters[i].sharedMesh;
                filters[i].sharedMesh = null;
                if (mesh != null) DestroyImmediateSafe(mesh);
            }
            DestroyImmediateSafe(line);
        }

        private static void DestroyImmediateSafe(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        // ── Ports and ends ───────────────────────────────────────────────────

        private bool TryChoosePort(PipeFamily family, Vector3 near, out Transform port, out Vector3 outward)
        {
            port = null;
            outward = Vector3.zero;
            float best = float.MaxValue;
            for (int i = 0; i < _ports.Count; i++)
            {
                if (_portFamilies[i] != family) continue;
                Transform candidate = _ports[i];
                if (candidate == null) continue;
                float d = (candidate.position - near).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                port = candidate;
            }
            if (port == null) return false;
            Vector3 fallback = (port.position - _block.transform.position).normalized;
            outward = MaritimePorts.PortOutwardWorld(port, fallback);
            return outward.sqrMagnitude > 1e-4f;
        }

        private static bool TryChooseEnd(WaterPipe pipe, Vector3 near, out Vector3 flangePos, out Vector3 flangeOut)
        {
            flangePos = default;
            flangeOut = default;
            float best = float.MaxValue;
            bool found = false;
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (PipeSnap.IsPortMated(pos, pipe)) continue;
                float d = (pos - near).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                flangePos = pos;
                flangeOut = normal;
                found = true;
            }
            return found;
        }

        private static bool TryChooseEnd(GasPipe pipe, Vector3 near, out Vector3 flangePos, out Vector3 flangeOut)
        {
            flangePos = default;
            flangeOut = default;
            float best = float.MaxValue;
            bool found = false;
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(pipe, p, out Vector3 pos, out Vector3 normal, out _)) continue;
                if (PipeSnap.IsPortMated(pos, pipe)) continue;
                float d = (pos - near).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                flangePos = pos;
                flangeOut = normal;
                found = true;
            }
            return found;
        }

        // ── Service colour ───────────────────────────────────────────────────
        // The bundle's own collar palette. The pipe body keeps its family colours; a hose
        // reads which fluid is actually in it, which is the whole point of dressing a line.

        private static void ServiceTint(PipeFamily family, LiquidType? liquid, GasType? gas,
            out Color shell, out Color band)
        {
            if (!liquid.HasValue)
            {
                shell = new Color(0.20f, 0.24f, 0.28f);
                band = new Color(0.44f, 0.56f, 0.62f);
                return;
            }

            switch (liquid.Value)
            {
                case LiquidType.Water:
                    shell = new Color(0.16f, 0.24f, 0.34f);
                    band = new Color(0.32f, 0.48f, 0.62f);
                    return;
                case LiquidType.MarineEngineCoolant:
                    shell = new Color(0.16f, 0.27f, 0.27f);
                    band = new Color(0.30f, 0.50f, 0.46f);
                    return;
                case LiquidType.Gasoline:
                case LiquidType.Kerosene:
                case LiquidType.Diesel:
                case LiquidType.MarineGasOil:
                case LiquidType.HeavyFuelOil:
                case LiquidType.Lpg:
                case LiquidType.Biofuel:
                case LiquidType.LiquidFuel:
                    shell = new Color(0.22f, 0.18f, 0.13f);
                    band = new Color(0.64f, 0.46f, 0.18f);
                    return;
                default:
                    shell = family == PipeFamily.Gas ? new Color(0.20f, 0.24f, 0.28f) : new Color(0.19f, 0.21f, 0.23f);
                    band = family == PipeFamily.Gas ? new Color(0.44f, 0.56f, 0.62f) : new Color(0.46f, 0.48f, 0.50f);
                    return;
            }
        }

        // ── Small mesh helpers ───────────────────────────────────────────────
        // A plate and a gasket ring are hardware, not pipe: they are built here, from the
        // same positive radii, and never from an authored constant.

        private static Mesh MakeRing(float outer, float inner, float thickness, int sides,
            Vector3 centre, Vector3 axis)
        {
            axis = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.up;
            Vector3 up = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 u = Vector3.Cross(axis, up).normalized * outer;
            Vector3 w = Vector3.Cross(axis, u).normalized * outer;
            Vector3 ui = Vector3.Cross(axis, up).normalized * inner;
            Vector3 wi = Vector3.Cross(axis, u).normalized * inner;
            Vector3 half = axis * (thickness * 0.5f);

            int rings = 5;
            var verts = new Vector3[sides * rings];
            var tris = new int[sides * (rings - 1) * 6];
            int v = 0;
            for (int r = 0; r < rings; r++)
            {
                bool innerRing = r == 1 || r == 2;
                float dir = (r == 0 || r == 4 || r == 1) ? -1f : 1f;
                for (int s = 0; s < sides; s++)
                {
                    float t = (s / (float)sides) * Mathf.PI * 2f;
                    float ct = Mathf.Cos(t);
                    float st = Mathf.Sin(t);
                    Vector3 radial = innerRing ? ui * ct + wi * st : u * ct + w * st;
                    verts[v++] = centre + radial + half * dir;
                }
            }

            int ti = 0;
            for (int r = 0; r < rings - 1; r++)
            {
                int a0 = r * sides;
                int b0 = (r + 1) * sides;
                for (int s = 0; s < sides; s++)
                {
                    int s1 = (s + 1) % sides;
                    tris[ti++] = a0 + s; tris[ti++] = b0 + s; tris[ti++] = b0 + s1;
                    tris[ti++] = a0 + s; tris[ti++] = b0 + s1; tris[ti++] = a0 + s1;
                }
            }

            var mesh = new Mesh { name = "ManifoldRing" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh Combine(Mesh first, Mesh second)
        {
            if (first == null) return second;
            if (second == null) return first;
            var combine = new CombineInstance[2];
            combine[0].mesh = first;
            combine[0].transform = Matrix4x4.identity;
            combine[1].mesh = second;
            combine[1].transform = Matrix4x4.identity;
            var merged = new Mesh { name = "ManifoldParts" };
            merged.CombineMeshes(combine, true, false);
            merged.RecalculateNormals();
            merged.RecalculateBounds();
            DestroyImmediateSafe(first);
            DestroyImmediateSafe(second);
            return merged;
        }

        private static bool HasPrefix(string name, string[] prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Length; i++)
                if (name.StartsWith(prefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        private static readonly List<Vector3> s_faces = new List<Vector3>(16);
    }

    /// <summary>Which pipe owns a drawn line, so a sever tears down exactly that hose.</summary>
    public sealed class ManifoldLineTag : MonoBehaviour
    {
        public Object Owner;
        public string Service;
    }

    /// <summary>
    /// The one owner of every bundle in the world. Blocks are discovered from the pipe side,
    /// so a hose only ever exists where a flange is genuinely seated on a block face.
    /// </summary>
    public static class ManifoldBundles
    {
        private static readonly Dictionary<GridBlock, ManifoldBundleHost> s_hosts =
            new Dictionary<GridBlock, ManifoldBundleHost>(32);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_hosts.Clear();
            s_cells.Clear();
            s_rebuild.Clear();
            s_rebuildSet.Clear();
        }

        /// <summary>
        /// A topology change happened here. Every pipe in range re-states which block it is
        /// seated on, and that block's bundle is rebuilt from the answer.
        /// </summary>
        public static void NotifyTopologyChanged(Vector3 position, float radius)
        {
            if (radius <= 0f) return;
            float sqrRadius = radius * radius;

            s_rebuild.Clear();
            s_rebuildSet.Clear();
            RebuildNear(WaterPipe.All, position, sqrRadius);
            RebuildNear(GasPipe.All, position, sqrRadius);
            for (int i = 0; i < s_rebuild.Count; i++)
            {
                var host = HostFor(s_rebuild[i]);
                if (host != null) host.Rebuild();
            }
            s_rebuild.Clear();
            s_rebuildSet.Clear();
        }

        /// <summary>A severed or removed pipe tears down its own hose, and nothing else.</summary>
        public static void NotifySevered(Object pipe)
        {
            if (pipe == null) return;
            List<GridBlock> keys = null;
            foreach (var pair in s_hosts)
            {
                if (pair.Value == null) continue;
                int before = pair.Value.LineCount;
                pair.Value.ReleaseLineFor(pipe);
                if (pair.Value.LineCount == before) continue;
                keys ??= new List<GridBlock>(4);
                keys.Add(pair.Key);
            }
            if (keys == null) return;
            for (int i = 0; i < keys.Count; i++)
            {
                var host = Find(keys[i]);
                host?.Rebuild();
            }
        }

        /// <summary>Disposes a block's bundle; called when the block leaves the world.</summary>
        public static void Release(GridBlock block)
        {
            if (block == null) return;
            ManifoldBundleHost host = Find(block);
            if (host == null) return;
            host.Dispose();
            s_hosts.Remove(block);
        }

        private static void RebuildNear(List<WaterPipe> pipes, Vector3 position, float sqrRadius)
        {
            for (int i = 0; i < pipes.Count; i++)
            {
                WaterPipe pipe = pipes[i];
                if (pipe == null) continue;
                if ((pipe.transform.position - position).sqrMagnitude > sqrRadius) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null) continue;
                if (!s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
        }

        private static void RebuildNear(List<GasPipe> pipes, Vector3 position, float sqrRadius)
        {
            for (int i = 0; i < pipes.Count; i++)
            {
                GasPipe pipe = pipes[i];
                if (pipe == null) continue;
                if ((pipe.transform.position - position).sqrMagnitude > sqrRadius) continue;
                GridBlock block = SeatedBlock(pipe);
                if (block == null) continue;
                if (!s_rebuildSet.Add(block)) continue;
                s_rebuild.Add(block);
            }
        }

        /// <summary>
        /// The block this pipe is actually plumbed to, or null. One rule for both families:
        /// a flange seated on the block's own cell face, or a flange in its named socket.
        /// </summary>
        private static GridBlock SeatedBlock(WaterPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            if (owner != null && IsFluidBlock(owner)) return owner;
            return SearchedBlock(pipe);
        }

        private static GridBlock SeatedBlock(GasPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            if (owner != null && IsFluidBlock(owner)) return owner;
            return SearchedBlock(pipe);
        }

        /// <summary>Fallback: a run that terminates against a machine it was not placed on.</summary>
        private static GridBlock SearchedBlock(WaterPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            var grid = owner != null ? owner.Grid : null;
            if (grid == null) return null;
            float cs = grid.gridSize.CellSize();
            s_cells.Clear();
            foreach (var cell in grid.OccupiedCells) s_cells.Add(cell.Value);
            for (int i = 0; i < s_cells.Count; i++)
            {
                GridBlock block = s_cells[i];
                if (block == null || !IsFluidBlock(block)) continue;
                if (!Faces(block, cs)) continue;
                if (PipeSnap.FlangeMeetsBlockFace(pipe, s_faces, cs)) { s_cells.Clear(); return block; }
            }
            s_cells.Clear();
            return null;
        }

        private static GridBlock SearchedBlock(GasPipe pipe)
        {
            GridBlock owner = pipe.GetGridBlock();
            var grid = owner != null ? owner.Grid : null;
            if (grid == null) return null;
            float cs = grid.gridSize.CellSize();
            s_cells.Clear();
            foreach (var cell in grid.OccupiedCells) s_cells.Add(cell.Value);
            for (int i = 0; i < s_cells.Count; i++)
            {
                GridBlock block = s_cells[i];
                if (block == null || !IsFluidBlock(block)) continue;
                if (!Faces(block, cs)) continue;
                if (PipeSnap.FlangeMeetsBlockFace(pipe, s_faces, cs)) { s_cells.Clear(); return block; }
            }
            s_cells.Clear();
            return null;
        }

        private static bool Faces(GridBlock block, float cellSize)
        {
            s_faces.Clear();
            var grid = block.Grid;
            if (grid == null) return false;
            foreach (var cell in grid.OccupiedCells)
            {
                if (cell.Value != block) continue;
                s_faces.Add(grid.GridToWorld(cell.Key));
            }
            return s_faces.Count > 0;
        }

        private static bool IsFluidBlock(GridBlock block)
        {
            if (block is GridCustomEngine) return true;
            if (block is GridLiquidTank) return true;
            if (block is GridGasTank) return true;
            if (block is GridBiofarm) return true;
            if (block is GridH2O2Generator) return true;
            if (block is GridCryobed) return true;
            if (block is VoxelEngine.Maritime.GridExhaustPipe) return true;
            return false;
        }

        private static ManifoldBundleHost HostFor(GridBlock block)
        {
            if (block == null) return null;
            if (s_hosts.TryGetValue(block, out ManifoldBundleHost existing) && existing != null)
                return existing;

            var host = block.gameObject.GetComponent<ManifoldBundleHost>();
            if (host == null) host = block.gameObject.AddComponent<ManifoldBundleHost>();
            host.Bind(block);
            s_hosts[block] = host;
            return host;
        }

        private static ManifoldBundleHost Find(GridBlock block)
        {
            if (block == null) return null;
            return s_hosts.TryGetValue(block, out ManifoldBundleHost host) ? host : null;
        }

        private static readonly List<GridBlock> s_cells = new List<GridBlock>(32);
        private static readonly List<GridBlock> s_rebuild = new List<GridBlock>(16);
        private static readonly HashSet<GridBlock> s_rebuildSet = new HashSet<GridBlock>();
        private static readonly List<Vector3> s_faces = new List<Vector3>(16);
    }
}
