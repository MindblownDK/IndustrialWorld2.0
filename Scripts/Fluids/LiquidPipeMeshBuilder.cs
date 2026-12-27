// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeMeshBuilder.cs
//
// Universal liquid/gas pipe geometry. One shape set serves grids and non-grids:
// the caller asks for a variant, a straight length and a radius, and gets back a
// mesh whose four submeshes are shell / trim / gasket / band, so a renderer can
// share four cached materials and create none of its own.
//
// Conventions follow Power/EnergyPipeMeshBuilder exactly: local +Z is forward, the
// first port sits at the origin facing back, a straight run is 1-5 whole metres and
// fittings reach half a metre. Ports are published as EndpointInfo from the same
// numbers the mesh is built from, so the shape wheel and the topology hookup never
// have to re-derive geometry.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    public enum LiquidPipeVariant
    {
        Straight = 0,       // 1-5 m adjustable straight run
        ElbowRight = 1,     // 90 degree bend, forward to right
        ElbowUp = 2,        // 90 degree riser, forward to up
        Tee = 3,            // three-way junction
        Cross = 4,          // four-way planar cross
        EndCap = 5,         // bolted termination, one port
        ValveCoupler = 6    // inline valve with a sight-glass band
    }

    /// <summary>
    /// Builds the shared pipe mesh set. Nothing here touches topology, no material
    /// instances are created, and every buffer is local to the call - so a rebuild
    /// only allocates while a pipe is actually placed, removed or re-shaped.
    /// </summary>
    public static class LiquidPipeMeshBuilder
    {
        public const float PipeRadius = 0.055f;
        public const float FlangeOuter = 0.094f;
        public const float FlangeInner = 0.060f;
        public const float FlangeWidth = 0.026f;
        public const float GasketOuter = 0.100f;
        public const float GasketWidth = 0.009f;
        public const float BandWidth = 0.028f;
        public const float FittingReach = 0.5f;

        private const int Sides = 14;
        private const int ArcSegments = 12;

        public const int ShellSubmesh = 0;
        public const int TrimSubmesh = 1;
        public const int GasketSubmesh = 2;
        public const int BandSubmesh = 3;
        public const int SubmeshCount = 4;

        public struct EndpointInfo
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector3 Right;
            public Vector3 Up;
        }

        // ── Shared materials ─────────────────────────────────────────────────

        private static readonly Dictionary<int, Material[]> s_materialCache = new Dictionary<int, Material[]>(8);
        private static Shader s_litShader;

        /// <summary>
        /// The four cached materials a pipe renderer assigns, in submesh order. Keyed by
        /// tint pair, so every pipe carrying the same fluid shares one material set and no
        /// pipe ever creates an instance of its own. The band colour is a material-level
        /// choice rather than a property block because a block applies to the whole
        /// renderer and would tint the shell, trim and gasket along with the band.
        /// </summary>
        public static Material[] GetSharedMaterials(Color shellTint, Color bandTint)
        {
            int key = (ColourKey(shellTint) * 397) ^ ColourKey(bandTint);
            if (s_materialCache.TryGetValue(key, out Material[] cached) && cached != null
                && cached[ShellSubmesh] != null)
                return cached;

            var mats = new Material[SubmeshCount];
            mats[ShellSubmesh] = CreateLit("LiquidPipe_Shell", shellTint, 0.70f, 0.34f);
            mats[TrimSubmesh] = CreateLit("LiquidPipe_Trim", new Color(0.72f, 0.74f, 0.76f), 0.88f, 0.52f);
            mats[GasketSubmesh] = CreateLit("LiquidPipe_Gasket", new Color(0.10f, 0.10f, 0.11f), 0.02f, 0.10f);
            mats[BandSubmesh] = CreateLit("LiquidPipe_Band", bandTint, 0.28f, 0.22f);
            s_materialCache[key] = mats;
            return mats;
        }

        /// <summary>
        /// Material set for a service. With no fluid assigned yet the family decides the
        /// band, so a pipe that has never carried anything still reads as liquid or gas.
        /// </summary>
        public static Material[] GetSharedMaterials(PipeFamily family, LiquidType? fluid = null)
            => GetSharedMaterials(
                new Color(0.62f, 0.64f, 0.67f),
                fluid.HasValue ? LiquidPipeDefinition.BandColorFor(fluid.Value) : LiquidPipeDefinition.BandColorFor(family));

        private static Material CreateLit(string name, Color tint, float metallic, float smoothness)
        {
            if (s_litShader == null) s_litShader = Shader.Find("Universal Render Pipeline/Lit");
            if (s_litShader == null) s_litShader = Shader.Find("Standard");
            if (s_litShader == null) return null;

            var m = new Material(s_litShader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            VoxelEngine.Maritime.EngineWorksMeshBuilder.ForceOpaqueUrp(m);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            return m;
        }

        private static int ColourKey(Color c)
        {
            int r = Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f);
            int g = Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f);
            int b = Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f);
            return (r << 16) | (g << 8) | b;
        }

        /// <summary>Play Mode without domain reload must not keep created materials alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSharedMaterials()
        {
            foreach (var kv in s_materialCache)
            {
                Material[] set = kv.Value;
                if (set == null) continue;
                for (int i = 0; i < set.Length; i++)
                    if (set[i] != null) UnityEngine.Object.Destroy(set[i]);
            }
            s_materialCache.Clear();
            s_litShader = null;

            foreach (var kv in s_meshCache)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            s_meshCache.Clear();
        }

        // ── Shared meshes (21.2.0) ───────────────────────────────────────────

        private static readonly Dictionary<int, Mesh> s_meshCache = new Dictionary<int, Mesh>(16);

        /// <summary>
        /// The mesh for a variant and length, built once and shared by every pipe that asks
        /// for the same pair. A pipe therefore owns no mesh at all, so a hundred identical
        /// runs cost one mesh and removing a pipe destroys nothing that another still uses.
        /// Keyed by variant and length step, both of which are the whole geometry input.
        /// </summary>
        public static Mesh GetSharedMesh(LiquidPipeVariant variant, int straightLength)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int key = ((int)variant * 8) + step;
            if (s_meshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            Mesh mesh = BuildMesh(variant, step);
            mesh.name = "LiquidPipe_" + variant + "_" + step + "m";
            s_meshCache[key] = mesh;
            return mesh;
        }

        // ── Ports ────────────────────────────────────────────────────────────

        /// <summary>Open ports for a variant, in the same local frame the mesh uses.</summary>
        public static List<EndpointInfo> GetLocalEndpoints(LiquidPipeVariant variant, int straightLength = 1)
        {
            var list = new List<EndpointInfo>(4);
            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);
            float r = FittingReach;

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(Vector3.forward * length, Vector3.forward, Vector3.right, Vector3.up));
                    break;

                case LiquidPipeVariant.ElbowRight:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(new Vector3(r, 0f, r), Vector3.right, Vector3.back, Vector3.up));
                    break;

                case LiquidPipeVariant.ElbowUp:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(new Vector3(0f, r, r), Vector3.up, Vector3.right, Vector3.back));
                    break;

                case LiquidPipeVariant.Tee:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(Vector3.forward, Vector3.forward, Vector3.right, Vector3.up));
                    list.Add(Port(new Vector3(r, 0f, 0.5f), Vector3.right, Vector3.back, Vector3.up));
                    break;

                case LiquidPipeVariant.Cross:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(Vector3.forward, Vector3.forward, Vector3.right, Vector3.up));
                    list.Add(Port(new Vector3(r, 0f, 0.5f), Vector3.right, Vector3.back, Vector3.up));
                    list.Add(Port(new Vector3(-r, 0f, 0.5f), Vector3.left, Vector3.forward, Vector3.up));
                    break;

                case LiquidPipeVariant.EndCap:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    break;

                case LiquidPipeVariant.ValveCoupler:
                    list.Add(Port(Vector3.zero, Vector3.back, Vector3.right, Vector3.up));
                    list.Add(Port(Vector3.forward, Vector3.forward, Vector3.right, Vector3.up));
                    break;
            }

            return list;
        }

        private static EndpointInfo Port(Vector3 position, Vector3 normal, Vector3 right, Vector3 up)
            => new EndpointInfo { Position = position, Normal = normal, Right = right, Up = up };

        // ── Mesh ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Builds the four-submesh pipe mesh. Destroy the returned mesh when the pipe
        /// goes away; the materials that go with it are cached and shared.
        /// </summary>
        public static Mesh BuildMesh(LiquidPipeVariant variant, int straightLength = 1,
            float pipeRadius = PipeRadius, List<Vector3> machineTargetsLocal = null)
        {
            var shell = new Group();
            var trim = new Group();
            var gasket = new Group();
            var band = new Group();

            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);
            float r = Mathf.Max(0.02f, pipeRadius);

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    BuildStraightRun(shell, trim, gasket, band, length, r);
                    break;
                case LiquidPipeVariant.ElbowRight:
                    BuildElbow(shell, trim, gasket, band, Vector3.right, r);
                    break;
                case LiquidPipeVariant.ElbowUp:
                    BuildElbow(shell, trim, gasket, band, Vector3.up, r);
                    break;
                case LiquidPipeVariant.Tee:
                    BuildJunction(shell, trim, gasket, band, r, false);
                    break;
                case LiquidPipeVariant.Cross:
                    BuildJunction(shell, trim, gasket, band, r, true);
                    break;
                case LiquidPipeVariant.EndCap:
                    BuildEndCap(shell, trim, gasket, band, r);
                    break;
                case LiquidPipeVariant.ValveCoupler:
                    BuildValveCoupler(shell, trim, gasket, band, r);
                    break;
            }

            // Reach into a machine face when the caller knows where it is, so a pipe
            // never stops short of the thing it is plugged into.
            if (machineTargetsLocal != null && machineTargetsLocal.Count > 0)
                ExtendToMachines(shell, trim, gasket, variant, straightLength, r, machineTargetsLocal);

            // Fold the three secondary groups into the shell's vertex stream, keeping
            // their triangles in their own index lists for their own submesh.
            var trimIdx = new List<int>(trim.Indices.Count);
            var gasketIdx = new List<int>(gasket.Indices.Count);
            var bandIdx = new List<int>(band.Indices.Count);
            trim.MergeInto(shell, trimIdx);
            gasket.MergeInto(shell, gasketIdx);
            band.MergeInto(shell, bandIdx);

            var mesh = new Mesh { name = "LiquidPipe_" + variant };
            mesh.subMeshCount = SubmeshCount;
            mesh.SetVertices(shell.Verts);
            mesh.SetNormals(shell.Normals);
            mesh.SetUVs(0, shell.Uvs);
            mesh.SetTriangles(shell.Indices, ShellSubmesh);
            mesh.SetTriangles(trimIdx, TrimSubmesh);
            mesh.SetTriangles(gasketIdx, GasketSubmesh);
            mesh.SetTriangles(bandIdx, BandSubmesh);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        private static void ExtendToMachines(Group shell, Group trim, Group gasket,
            LiquidPipeVariant variant, int straightLength, float r, List<Vector3> targets)
        {
            var ports = GetLocalEndpoints(variant, straightLength);
            for (int m = 0; m < targets.Count; m++)
            {
                Vector3 target = targets[m];
                int best = -1;
                float bestSq = float.MaxValue;
                for (int p = 0; p < ports.Count; p++)
                {
                    float d = (ports[p].Position - target).sqrMagnitude;
                    if (d < bestSq) { bestSq = d; best = p; }
                }
                if (best < 0) continue;

                Vector3 from = ports[best].Position;
                Vector3 delta = target - from;
                float dist = delta.magnitude;
                if (dist < 0.02f || dist > 2.5f) continue;

                Vector3 dir = delta / dist;
                AddTube(shell, from, target + dir * 0.04f, r, Vector3.up);
                AddFlange(shell, trim, gasket, target, dir, r);
            }
        }

        // ── Variant builders ─────────────────────────────────────────────────

        private static void BuildStraightRun(Group shell, Group trim, Group gasket, Group band, float length, float r)
        {
            AddTube(shell, Vector3.zero, Vector3.forward * length, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, Vector3.forward * length, Vector3.forward, r);

            int collars = Mathf.Max(1, Mathf.RoundToInt(length));
            for (int i = 0; i < collars; i++)
            {
                float t = collars == 1 ? 0.5f : i / (float)(collars - 1);
                float z = Mathf.Clamp(Mathf.Lerp(0.4f, length - 0.4f, t), 0.25f, Mathf.Max(0.25f, length - 0.25f));
                AddCollar(band, new Vector3(0f, 0f, z), Vector3.forward, r);
            }
        }

        private static void BuildElbow(Group shell, Group trim, Group gasket, Group band, Vector3 bendAxis, float r)
        {
            // Quarter circle of radius FittingReach, tangent to +Z at the entry port and
            // to bendAxis at the exit port: constant diameter, no pinched bend.
            var path = new Vector3[ArcSegments + 1];
            Vector3 centre = bendAxis * FittingReach;
            for (int i = 0; i <= ArcSegments; i++)
            {
                float t = (i / (float)ArcSegments) * Mathf.PI * 0.5f;
                path[i] = centre - bendAxis * (FittingReach * Mathf.Cos(t))
                          + Vector3.forward * (FittingReach * Mathf.Sin(t));
            }

            AddTubePath(shell, path, r);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, path[ArcSegments], bendAxis, r);

            Vector3 midAt = centre - bendAxis * (FittingReach * 0.30f) + Vector3.forward * (FittingReach * 0.60f);
            AddCollar(band, midAt, Vector3.Normalize(Vector3.forward + bendAxis), r);
        }

        private static void BuildJunction(Group shell, Group trim, Group gasket, Group band, float r, bool fourWay)
        {
            Vector3 hub = new Vector3(0f, 0f, 0.5f);
            AddTube(shell, hub - Vector3.forward * 0.06f, hub + Vector3.forward * 0.06f, r * 1.35f, Vector3.up);
            AddTube(shell, hub, Vector3.zero, r, Vector3.up);
            AddTube(shell, hub, Vector3.forward, r, Vector3.up);
            AddTube(shell, hub, hub + Vector3.right * FittingReach, r, Vector3.up);
            if (fourWay) AddTube(shell, hub, hub + Vector3.left * FittingReach, r, Vector3.up);

            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r);
            AddFlange(shell, trim, gasket, hub + Vector3.right * FittingReach, Vector3.right, r);
            if (fourWay) AddFlange(shell, trim, gasket, hub + Vector3.left * FittingReach, Vector3.left, r);

            AddCollar(band, hub, Vector3.forward, r * 1.35f);
        }

        private static void BuildEndCap(Group shell, Group trim, Group gasket, Group band, float r)
        {
            Vector3 end = Vector3.forward * FittingReach;
            AddTube(shell, Vector3.zero, end, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddCollar(band, Vector3.forward * (FittingReach * 0.42f), Vector3.forward, r);

            float[] radius = { r * 1.10f, r * 0.86f, r * 0.52f };
            AddTube(shell, end, end + Vector3.forward * 0.035f, (radius[0] + radius[1]) * 0.5f, Vector3.up);
            AddTube(shell, end + Vector3.forward * 0.035f, end + Vector3.forward * 0.062f,
                (radius[1] + radius[2]) * 0.5f, Vector3.up);
            AddCapDisc(shell, end + Vector3.forward * 0.062f, Vector3.forward, radius[2]);

            AddBoltRing(trim, end + Vector3.forward * 0.012f, Vector3.forward, r * 1.18f, 6);
        }

        private static void BuildValveCoupler(Group shell, Group trim, Group gasket, Group band, float r)
        {
            AddTube(shell, Vector3.zero, Vector3.forward, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r);

            // Valve casting with a machined shoulder at each end and a sight-glass band.
            AddTube(shell, Vector3.forward * 0.30f, Vector3.forward * 0.70f, r * 1.45f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.26f, Vector3.forward * 0.30f, r * 1.20f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.70f, Vector3.forward * 0.74f, r * 1.20f, Vector3.up);
            AddTube(band, Vector3.forward * 0.43f, Vector3.forward * 0.57f, r * 1.52f, Vector3.up);
            AddBoltRing(trim, Vector3.forward * 0.30f, Vector3.forward, r * 1.56f, 6);
            AddBoltRing(trim, Vector3.forward * 0.70f, Vector3.forward, r * 1.56f, 6);
        }

        // ── Geometry primitives ──────────────────────────────────────────────

        private static void AddTube(Group dst, Vector3 a, Vector3 b, float radius, Vector3 seed)
        {
            Vector3 dir = b - a;
            if (dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();
            BuildRingBasis(dir, seed, out Vector3 u, out Vector3 v);
            AddRingBand(dst, a, b, u, v, radius, radius);
        }

        /// <summary>Bishop-framed sweep through a polyline: no pinched bends, no twist.</summary>
        private static void AddTubePath(Group dst, Vector3[] path, float radius)
        {
            if (path == null || path.Length < 2) return;

            BuildRingBasis(FirstDirection(path), Vector3.up, out Vector3 u, out Vector3 v);
            for (int i = 0; i < path.Length - 1; i++)
            {
                Vector3 dir = path[i + 1] - path[i];
                if (dir.sqrMagnitude < 1e-6f) continue;
                dir.Normalize();
                if (i > 0)
                {
                    Quaternion turn = Quaternion.FromToRotation(path[i] - path[i - 1], dir);
                    u = turn * u;
                    v = turn * v;
                }
                AddRingBand(dst, path[i], path[i + 1], u, v, radius, radius);
            }
        }

        private static Vector3 FirstDirection(Vector3[] path)
        {
            for (int i = 0; i < path.Length - 1; i++)
            {
                Vector3 d = path[i + 1] - path[i];
                if (d.sqrMagnitude > 1e-6f) return d.normalized;
            }
            return Vector3.forward;
        }

        private static void BuildRingBasis(Vector3 dir, Vector3 seed, out Vector3 u, out Vector3 v)
        {
            Vector3 s = Mathf.Abs(Vector3.Dot(dir, seed)) > 0.95f ? Vector3.right : seed;
            u = Vector3.Cross(dir, s);
            if (u.sqrMagnitude < 1e-4f) u = Vector3.Cross(dir, Vector3.forward);
            u.Normalize();
            v = Vector3.Cross(dir, u).normalized;
        }

        private static void AddRingBand(Group dst, Vector3 a, Vector3 b, Vector3 u, Vector3 v, float ra, float rb)
        {
            int start = dst.Verts.Count;
            for (int row = 0; row < 2; row++)
            {
                Vector3 c = row == 0 ? a : b;
                float rad = row == 0 ? ra : rb;
                for (int s = 0; s <= Sides; s++)
                {
                    float ang = (s / (float)Sides) * Mathf.PI * 2f;
                    Vector3 n = u * Mathf.Cos(ang) + v * Mathf.Sin(ang);
                    dst.Verts.Add(c + n * rad);
                    dst.Normals.Add(n);
                    dst.Uvs.Add(new Vector2(s / (float)Sides, row));
                }
            }

            int stride = Sides + 1;
            for (int s = 0; s < Sides; s++)
            {
                int i0 = start + s;
                int i1 = start + s + 1;
                int i2 = start + stride + s;
                int i3 = start + stride + s + 1;
                Vector3 faceN = dst.Normals[i0] + dst.Normals[i1] + dst.Normals[i2];
                AddTri(dst, i0, i2, i1, faceN);
                AddTri(dst, i1, i2, i3, faceN);
            }
        }

        /// <summary>Bolt flange: machined body, both faces, studs, and a rubber gasket ring.</summary>
        private static void AddFlange(Group shell, Group trim, Group gasket, Vector3 port, Vector3 outward, float radius)
        {
            Vector3 axis = outward.sqrMagnitude > 1e-5f ? outward.normalized : Vector3.forward;
            Vector3 centre = port - axis * (FlangeWidth * 0.5f);
            Vector3 u = RingU(axis);
            Vector3 v = RingV(axis);

            AddRingBand(trim, centre - axis * (FlangeWidth * 0.5f), centre + axis * (FlangeWidth * 0.5f),
                u, v, FlangeOuter, FlangeOuter);
            AddAnnulus(trim, centre - axis * (FlangeWidth * 0.5f), -axis, radius, FlangeOuter);
            AddAnnulus(trim, centre + axis * (FlangeWidth * 0.5f), axis, radius, FlangeOuter);

            Vector3 gasketCentre = port - axis * (GasketWidth * 0.5f);
            AddRingBand(gasket, gasketCentre - axis * (GasketWidth * 0.5f), gasketCentre + axis * (GasketWidth * 0.5f),
                u, v, GasketOuter, GasketOuter);
            AddAnnulus(gasket, port, -axis, radius, GasketOuter);

            AddBoltRing(trim, centre, axis, (FlangeOuter + FlangeInner) * 0.5f, 6);
        }

        private static void AddCollar(Group dst, Vector3 centre, Vector3 axis, float radius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float bandR = radius * 1.055f;
            AddRingBand(dst, centre - a * (BandWidth * 0.5f), centre + a * (BandWidth * 0.5f), u, v, bandR, bandR);
            AddAnnulus(dst, centre - a * (BandWidth * 0.5f), -a, radius, bandR);
            AddAnnulus(dst, centre + a * (BandWidth * 0.5f), a, radius, bandR);
        }

        private static void AddBoltRing(Group dst, Vector3 centre, Vector3 axis, float radius, int count)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            for (int i = 0; i < count; i++)
            {
                float ang = (i / (float)count) * Mathf.PI * 2f;
                Vector3 at = centre + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * radius;
                AddTube(dst, at - a * 0.006f, at + a * 0.010f, 0.0085f, u);
            }
        }

        private static void AddAnnulus(Group dst, Vector3 centre, Vector3 normal, float inner, float outer)
        {
            Vector3 a = normal.sqrMagnitude > 1e-5f ? normal.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            int start = dst.Verts.Count;
            for (int ring = 0; ring < 2; ring++)
            {
                float rad = ring == 0 ? inner : outer;
                for (int s = 0; s <= Sides; s++)
                {
                    float ang = (s / (float)Sides) * Mathf.PI * 2f;
                    dst.Verts.Add(centre + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * rad);
                    dst.Normals.Add(a);
                    dst.Uvs.Add(new Vector2(s / (float)Sides, ring));
                }
            }

            int stride = Sides + 1;
            for (int s = 0; s < Sides; s++)
            {
                int i0 = start + s;
                int i1 = start + s + 1;
                int i2 = start + stride + s;
                int i3 = start + stride + s + 1;
                AddTri(dst, i0, i2, i1, a);
                AddTri(dst, i1, i2, i3, a);
            }
        }

        private static void AddCapDisc(Group dst, Vector3 centre, Vector3 normal, float radius)
        {
            Vector3 a = normal.sqrMagnitude > 1e-5f ? normal.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            int centreIndex = dst.Verts.Count;
            dst.Verts.Add(centre);
            dst.Normals.Add(a);
            dst.Uvs.Add(new Vector2(0.5f, 0.5f));

            int first = dst.Verts.Count;
            for (int s = 0; s <= Sides; s++)
            {
                float ang = (s / (float)Sides) * Mathf.PI * 2f;
                Vector3 radial = u * Mathf.Cos(ang) + v * Mathf.Sin(ang);
                dst.Verts.Add(centre + radial * radius);
                dst.Normals.Add(a);
                dst.Uvs.Add(new Vector2(0.5f + radial.x * 0.5f, 0.5f + radial.y * 0.5f));
            }

            for (int s = 0; s < Sides; s++)
                AddTri(dst, centreIndex, first + s, first + s + 1, a);
        }

        private static Vector3 RingU(Vector3 axis)
        {
            Vector3 seed = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.95f ? Vector3.right : Vector3.up;
            Vector3 u = Vector3.Cross(axis, seed);
            if (u.sqrMagnitude < 1e-6f) u = Vector3.Cross(axis, Vector3.forward);
            return u.normalized;
        }

        private static Vector3 RingV(Vector3 axis) => Vector3.Cross(axis, RingU(axis)).normalized;

        /// <summary>
        /// Appends one triangle, flipping it when the winding would face away from the
        /// surface normal we want. Every face in this builder goes through here, so no
        /// winding convention has to be guessed anywhere.
        /// </summary>
        private static void AddTri(Group dst, int ia, int ib, int ic, Vector3 faceNormal)
        {
            Vector3 pa = dst.Verts[ia];
            Vector3 pb = dst.Verts[ib];
            Vector3 pc = dst.Verts[ic];
            if (Vector3.Dot(Vector3.Cross(pb - pa, pc - pa), faceNormal) < 0f)
            {
                int swap = ib;
                ib = ic;
                ic = swap;
            }
            dst.Indices.Add(ia);
            dst.Indices.Add(ib);
            dst.Indices.Add(ic);
        }

        // ── Buffers ──────────────────────────────────────────────────────────

        /// <summary>One material group. Lives for the duration of a single build.</summary>
        private sealed class Group
        {
            public readonly List<Vector3> Verts = new List<Vector3>(512);
            public readonly List<Vector3> Normals = new List<Vector3>(512);
            public readonly List<Vector2> Uvs = new List<Vector2>(512);
            public readonly List<int> Indices = new List<int>(1024);

            /// <summary>Folds this group into a host vertex stream, writing its indices into dst.</summary>
            public void MergeInto(Group host, List<int> dst)
            {
                int offset = host.Verts.Count;
                host.Verts.AddRange(Verts);
                host.Normals.AddRange(Normals);
                host.Uvs.AddRange(Uvs);
                for (int i = 0; i < Indices.Count; i++) dst.Add(Indices[i] + offset);
            }
        }
    }
}
