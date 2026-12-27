// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeMeshBuilder.cs
//
// Universal liquid/gas pipe geometry. One shape set serves grids and non-grids:
// the caller asks for a variant, a straight length and a service family, and gets
// back a mesh whose four submeshes are shell / trim / gasket / band, so a renderer
// can share four cached materials and create none of its own.
//
// Conventions follow Power/EnergyPipeMeshBuilder exactly: local +Z is forward, the
// first port sits at the origin facing back, a straight run is 1-5 whole metres and
// fittings reach half a metre. Ports are published as EndpointInfo from the same
// numbers the mesh is built from, so the shape wheel and the topology hookup never
// have to re-derive geometry.
//
// 21.2.1 proportions: a liquid barrel is a heavy industrial main and a gas barrel is
// a slim line. Every fitting ratio is taken off the barrel radius, so both tiers keep
// the same visual language and both stay inside a 0.5 m cell. Glass pipes add a second
// body - an inner core that shows the carried fluid - plus one shared UV ticker; the
// ticker is the only thing in this file that runs on a frame.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine.Gas;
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
        // ── Proportions ──────────────────────────────────────────────────────

        /// <summary>Heavy industrial liquid main: 0.23 m across, inside a 0.5 m cell.</summary>
        public const float LiquidBarrelRadius = 0.115f;

        /// <summary>Slim gas line: 0.11 m across, the same fitting language at half the size.</summary>
        public const float GasBarrelRadius = 0.055f;

        /// <summary>Liquid barrel radius, kept under the old name for the default argument.</summary>
        public const float PipeRadius = LiquidBarrelRadius;

        /// <summary>How far a fitting reaches from its port, in metres.</summary>
        public const float FittingReach = 0.5f;

        // Every fitting is a ratio of the barrel radius, so a liquid main and a gas line
        // stay the same shape at two sizes and neither can clip out of its cell:
        // gasket (the widest part) is r * 1.84, i.e. 0.42 m on liquid and 0.20 m on gas.
        private const float FlangeRatio = 1.72f;
        private const float GasketRatio = 1.84f;
        private const float CollarRatio = 1.09f;
        private const float BoltRatio = 1.41f;
        private const float SpringRatio = 1.20f;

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

        // ── Service look ─────────────────────────────────────────────────────

        /// <summary>Barrel radius for a service family. One number per family, one owner.</summary>
        public static float BarrelRadiusFor(PipeFamily family)
            => family == PipeFamily.Gas ? GasBarrelRadius : LiquidBarrelRadius;

        /// <summary>Shell tint for a family, solid or glass. Both tiers are declared here.</summary>
        public static Color ShellColorFor(PipeFamily family, bool glass)
        {
            if (family == PipeFamily.Gas)
                return glass ? new Color(0.80f, 0.78f, 0.62f) : new Color(0.66f, 0.60f, 0.44f);
            return glass ? new Color(0.74f, 0.85f, 0.92f) : new Color(0.62f, 0.64f, 0.67f);
        }

        /// <summary>Fluid colour of the glass core. Muted, so it reads as cargo not neon.</summary>
        public static Color FluidColorFor(LiquidType fluid)
        {
            switch (fluid)
            {
                case LiquidType.Diesel:
                case LiquidType.LiquidFuel:
                    return new Color(0.72f, 0.52f, 0.18f); // amber-ochre
                case LiquidType.HeavyFuelOil:
                case LiquidType.RefinedOil:
                    return new Color(0.44f, 0.30f, 0.10f); // dark amber
                case LiquidType.CrudeOil:
                    return new Color(0.16f, 0.13f, 0.10f); // near-black crude
                case LiquidType.MarineGasOil:
                    return new Color(0.62f, 0.52f, 0.24f);
                case LiquidType.MarineEngineCoolant:
                    return new Color(0.28f, 0.52f, 0.50f); // desaturated teal
                case LiquidType.Water:
                default:
                    return new Color(0.36f, 0.52f, 0.68f); // steel-blue
            }
        }

        /// <summary>Gas colour of the glass core: thin, pale, hardly there.</summary>
        public static Color GasColorFor(GasType gas)
        {
            switch (gas)
            {
                case GasType.Hydrogen:
                    return new Color(0.62f, 0.82f, 0.90f); // pale cyan
                case GasType.Oxygen:
                    return new Color(0.60f, 0.72f, 0.92f); // pale blue
                case GasType.Steam:
                    return new Color(0.86f, 0.89f, 0.92f); // wispy white
                case GasType.ExhaustGas:
                    return new Color(0.42f, 0.34f, 0.28f); // sooty brown
                default:
                    return new Color(0.66f, 0.78f, 0.82f); // silver-cyan
            }
        }

        // ── Shared materials ─────────────────────────────────────────────────

        private static readonly Dictionary<int, Material[]> s_materialCache = new Dictionary<int, Material[]>(8);
        private static readonly Dictionary<int, Material> s_coreCache = new Dictionary<int, Material>(8);
        private static Shader s_litShader;

        /// <summary>
        /// The four cached materials a pipe renderer assigns, in submesh order. Keyed by
        /// tint pair and shell type, so every pipe of one service shares one material set
        /// and no pipe ever creates an instance of its own. The band colour is a
        /// material-level choice rather than a property block because a block applies to
        /// the whole renderer and would tint the shell, trim and gasket with it.
        /// </summary>
        public static Material[] GetSharedMaterials(PipeFamily family, bool glass)
            => GetSharedMaterials(ShellColorFor(family, glass),
                LiquidPipeDefinition.BandColorFor(family), glass);

        /// <summary>Tint-driven overload, for callers that already resolved their own colours.</summary>
        public static Material[] GetSharedMaterials(Color shellTint, Color bandTint, bool glassShell)
        {
            int key = (ColourKey(shellTint) * 397) ^ (ColourKey(bandTint) * 31) ^ (glassShell ? 0x5F5F : 0);
            if (s_materialCache.TryGetValue(key, out Material[] cached) && cached != null
                && cached[ShellSubmesh] != null)
                return cached;

            var mats = new Material[SubmeshCount];
            mats[ShellSubmesh] = glassShell
                ? CreateGlass("LiquidPipe_GlassShell", shellTint)
                : CreateLit("LiquidPipe_Shell", shellTint, 0.70f, 0.34f);
            // Machined metal stays opaque on a glass pipe: the joints are what stop a
            // translucent barrel reading as a plastic block.
            mats[TrimSubmesh] = CreateLit("LiquidPipe_Trim", new Color(0.72f, 0.74f, 0.76f), 0.90f, 0.55f);
            mats[GasketSubmesh] = CreateLit("LiquidPipe_Gasket", new Color(0.10f, 0.10f, 0.11f), 0.02f, 0.10f);
            mats[BandSubmesh] = CreateLit("LiquidPipe_Band", bandTint, 0.28f, 0.22f);
            s_materialCache[key] = mats;
            return mats;
        }

        /// <summary>Core material for a carried liquid. Null when the pipe is empty.</summary>
        public static Material GetSharedCoreMaterial(LiquidType? fluid, bool flowing)
            => fluid.HasValue ? CoreMaterial(FluidColorFor(fluid.Value), flowing) : null;

        /// <summary>Core material for a carried gas. Null when the pipe is empty.</summary>
        public static Material GetSharedGasCoreMaterial(GasType? gas, bool flowing)
            => gas.HasValue ? CoreMaterial(GasColorFor(gas.Value), flowing) : null;

        private static Material CoreMaterial(Color tint, bool flowing)
        {
            int key = (ColourKey(tint) * 397) ^ (flowing ? 0x2D : 0);
            if (s_coreCache.TryGetValue(key, out Material cached) && cached != null) return cached;

            var m = CreateLit(flowing ? "LiquidPipe_Core_Flow" : "LiquidPipe_Core_Still",
                tint, 0.10f, 0.62f);
            if (m != null)
            {
                Texture2D flow = FlowTexture();
                if (flow != null && m.HasProperty("_BaseMap"))
                {
                    m.SetTexture("_BaseMap", flow);
                    m.SetTextureScale("_BaseMap", Vector2.one);
                }
                if (m.HasProperty("_EmissionColor"))
                {
                    m.EnableKeyword("_EMISSION");
                    m.SetColor("_EmissionColor", new Color(tint.r, tint.g, tint.b, 1f) * 0.10f);
                }
            }
            s_coreCache[key] = m;
            return m;
        }

        private static Material CreateLit(string name, Color tint, float metallic, float smoothness)
        {
            Shader shader = LitShader();
            if (shader == null) return null;

            var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            VoxelEngine.Maritime.EngineWorksMeshBuilder.ForceOpaqueUrp(m);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            return m;
        }

        /// <summary>
        /// Borosilicate shell: real URP transparent state (surface type, blend, no depth
        /// write, transparent queue, double sided) so the inner core is visible through it
        /// and the run still catches a specular edge. Stock URP Lit, no ShaderGraph.
        /// </summary>
        private static Material CreateGlass(string name, Color tint)
        {
            Shader shader = LitShader();
            if (shader == null) return null;

            var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            var glassTint = new Color(tint.r, tint.g, tint.b, 0.30f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", glassTint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", glassTint);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.04f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.94f);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.94f);

            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
            if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            return m;
        }

        private static Shader LitShader()
        {
            if (s_litShader == null) s_litShader = Shader.Find("Universal Render Pipeline/Lit");
            if (s_litShader == null) s_litShader = Shader.Find("Standard");
            return s_litShader;
        }

        private static int ColourKey(Color c)
        {
            int r = Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f);
            int g = Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f);
            int b = Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f);
            return (r << 16) | (g << 8) | b;
        }

        // ── Flow texture ─────────────────────────────────────────────────────

        private static Texture2D s_flowTexture;

        /// <summary>
        /// One tiny shared streak map for every fluid core: bands along V with a little
        /// per-column breakup, wrapping seamlessly. Scrolling its V offset is the whole
        /// flow animation, so a running line costs one texture offset per fluid type and
        /// no pipe ever needs its own Update.
        /// </summary>
        private static Texture2D FlowTexture()
        {
            if (s_flowTexture != null) return s_flowTexture;

            const int w = 16;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "LiquidPipe_FlowStreaks",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = y / (float)h;
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)w;
                    // Two counter-drifts of soft bands plus a faint bubble speckle.
                    float band = 0.62f
                        + 0.20f * Mathf.Sin((v * 6f + u * 1.3f) * Mathf.PI * 2f)
                        + 0.10f * Mathf.Sin((v * 13f - u * 3.7f) * Mathf.PI * 2f);
                    float speckle = Mathf.PerlinNoise(u * 7.3f, v * 21.7f) * 0.16f;
                    byte shade = (byte)Mathf.RoundToInt(Mathf.Clamp01(band + speckle) * 255f);
                    pixels[y * w + x] = new Color32(shade, shade, shade, 255);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            s_flowTexture = tex;
            return tex;
        }

        /// <summary>
        /// The one frame-cost of the glass system: a hidden driver that scrolls the V
        /// offset of each material that currently has flowing cargo. Materials are counted,
        /// so the loop is empty when nothing flows, and it allocates nothing per frame.
        /// </summary>
        internal static class FlowTicker
        {
            private static readonly Dictionary<Material, int> s_active = new Dictionary<Material, int>(8);
            private static Driver s_driver;

            public static void SetFlowing(Material material, bool flowing)
            {
                if (material == null) return;
                s_active.TryGetValue(material, out int count);
                if (flowing)
                {
                    s_active[material] = count + 1;
                    EnsureDriver();
                }
                else if (count <= 1) s_active.Remove(material);
                else s_active[material] = count - 1;
            }

            public static void Reset()
            {
                s_active.Clear();
                if (s_driver != null)
                {
                    UnityEngine.Object.Destroy(s_driver.gameObject);
                    s_driver = null;
                }
            }

            private static void EnsureDriver()
            {
                if (s_driver != null) return;
                var go = new GameObject("LiquidPipeFlowTicker")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                UnityEngine.Object.DontDestroyOnLoad(go);
                s_driver = go.AddComponent<Driver>();
            }

            private sealed class Driver : MonoBehaviour
            {
                private void Update()
                {
                    if (s_active.Count == 0) return;
                    float step = Time.unscaledDeltaTime * 0.42f;
                    foreach (var kv in s_active)
                    {
                        Material m = kv.Key;
                        if (m == null || !m.HasProperty("_BaseMap")) continue;
                        Vector2 offset = m.GetTextureOffset("_BaseMap");
                        offset.y -= step;
                        if (offset.y < -1f) offset.y += 1f;
                        m.SetTextureOffset("_BaseMap", offset);
                    }
                }
            }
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

            foreach (var kv in s_coreCache)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            s_coreCache.Clear();

            foreach (var kv in s_meshCache)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            s_meshCache.Clear();

            foreach (var kv in s_coreMeshCache)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            s_coreMeshCache.Clear();

            if (s_flowTexture != null) UnityEngine.Object.Destroy(s_flowTexture);
            s_flowTexture = null;

            FlowTicker.Reset();
            s_litShader = null;
        }

        // ── Shared meshes ────────────────────────────────────────────────────

        private static readonly Dictionary<int, Mesh> s_meshCache = new Dictionary<int, Mesh>(32);
        private static readonly Dictionary<int, Mesh> s_coreMeshCache = new Dictionary<int, Mesh>(32);

        /// <summary>
        /// The mesh for a variant, length and service, built once and shared by every pipe
        /// that asks for the same triple. A pipe therefore owns no mesh at all, so a hundred
        /// identical runs cost one mesh and removing a pipe destroys nothing another still
        /// uses.
        /// </summary>
        public static Mesh GetSharedMesh(LiquidPipeVariant variant, int straightLength, PipeFamily family)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            int key = ((int)variant * 64) + (step * 2) + tier;
            if (s_meshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            Mesh mesh = BuildMesh(variant, step, BarrelRadiusFor(family));
            mesh.name = "LiquidPipe_" + family + "_" + variant + "_" + step + "m";
            s_meshCache[key] = mesh;
            return mesh;
        }

        /// <summary>
        /// Inner cargo core for a glass pipe: the same centreline as the shell at just over
        /// half the radius, so it sits inside the barrel with a visible gap all the way
        /// round. Shared and cached exactly like the shell.
        /// </summary>
        public static Mesh GetSharedCoreMesh(LiquidPipeVariant variant, int straightLength, PipeFamily family)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            int key = ((int)variant * 64) + (step * 2) + tier;
            if (s_coreMeshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            float radius = BarrelRadiusFor(family) * (family == PipeFamily.Gas ? 0.60f : 0.62f);
            Mesh mesh = BuildCoreMesh(variant, step, radius);
            mesh.name = "LiquidPipeCore_" + family + "_" + variant + "_" + step + "m";
            s_coreMeshCache[key] = mesh;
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
        /// Builds the four-submesh pipe mesh. Destroy the returned mesh when the pipe goes
        /// away; the materials that go with it are cached and shared.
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

        /// <summary>
        /// One-submesh cargo core: the shell centreline at core radius, with V running
        /// along the axis in metres so a scrolled offset reads as motion from end to end.
        /// </summary>
        public static Mesh BuildCoreMesh(LiquidPipeVariant variant, int straightLength, float coreRadius)
        {
            var core = new Group();
            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);
            float r = Mathf.Max(0.01f, coreRadius);
            float v = 0f;

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    AddFlowSegment(core, Vector3.zero, Vector3.forward * length, r, ref v);
                    break;

                case LiquidPipeVariant.ElbowRight:
                    AddFlowPath(core, ElbowPath(Vector3.right), r, ref v);
                    break;

                case LiquidPipeVariant.ElbowUp:
                    AddFlowPath(core, ElbowPath(Vector3.up), r, ref v);
                    break;

                case LiquidPipeVariant.Tee:
                case LiquidPipeVariant.Cross:
                {
                    Vector3 hub = new Vector3(0f, 0f, 0.5f);
                    AddFlowSegment(core, Vector3.zero, hub, r, ref v);
                    v = 0f;
                    AddFlowSegment(core, hub, Vector3.forward, r, ref v);
                    v = 0f;
                    AddFlowSegment(core, hub, hub + Vector3.right * FittingReach, r, ref v);
                    if (variant == LiquidPipeVariant.Cross)
                    {
                        v = 0f;
                        AddFlowSegment(core, hub, hub + Vector3.left * FittingReach, r, ref v);
                    }
                    break;
                }

                case LiquidPipeVariant.EndCap:
                    AddFlowSegment(core, Vector3.zero, Vector3.forward * FittingReach, r, ref v);
                    break;

                case LiquidPipeVariant.ValveCoupler:
                    AddFlowSegment(core, Vector3.zero, Vector3.forward, r, ref v);
                    break;
            }

            var mesh = new Mesh { name = "LiquidPipeCore_" + variant };
            mesh.subMeshCount = 1;
            mesh.SetVertices(core.Verts);
            mesh.SetNormals(core.Normals);
            mesh.SetUVs(0, core.Uvs);
            mesh.SetTriangles(core.Indices, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        private static Vector3[] ElbowPath(Vector3 bendAxis)
        {
            var path = new Vector3[ArcSegments + 1];
            Vector3 centre = bendAxis * FittingReach;
            for (int i = 0; i <= ArcSegments; i++)
            {
                float t = (i / (float)ArcSegments) * Mathf.PI * 0.5f;
                path[i] = centre - bendAxis * (FittingReach * Mathf.Cos(t))
                          + Vector3.forward * (FittingReach * Mathf.Sin(t));
            }
            return path;
        }

        private static void AddFlowPath(Group dst, Vector3[] path, float radius, ref float v)
        {
            if (path == null || path.Length < 2) return;

            BuildRingBasis(FirstDirection(path), Vector3.up, out Vector3 bu, out Vector3 bv);
            for (int i = 0; i < path.Length - 1; i++)
            {
                Vector3 dir = path[i + 1] - path[i];
                if (dir.sqrMagnitude < 1e-6f) continue;
                dir.Normalize();
                if (i > 0)
                {
                    Quaternion turn = Quaternion.FromToRotation(path[i] - path[i - 1], dir);
                    bu = turn * bu;
                    bv = turn * bv;
                }
                AddFlowBand(dst, path[i], path[i + 1], bu, bv, radius, radius, ref v);
            }
        }

        private static void AddFlowSegment(Group dst, Vector3 a, Vector3 b, float radius, ref float v)
        {
            Vector3 dir = b - a;
            if (dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();
            BuildRingBasis(dir, Vector3.up, out Vector3 bu, out Vector3 bv);
            AddFlowBand(dst, a, b, bu, bv, radius, radius, ref v);
        }

        private static void AddFlowBand(Group dst, Vector3 a, Vector3 b, Vector3 bu, Vector3 bv,
            float ra, float rb, ref float v)
        {
            float span = (b - a).magnitude;
            float v0 = v;
            float v1 = v + span;
            v = v1;

            int start = dst.Verts.Count;
            for (int row = 0; row < 2; row++)
            {
                Vector3 c = row == 0 ? a : b;
                float rad = row == 0 ? ra : rb;
                float vv = row == 0 ? v0 : v1;
                for (int s = 0; s <= Sides; s++)
                {
                    float ang = (s / (float)Sides) * Mathf.PI * 2f;
                    Vector3 n = bu * Mathf.Cos(ang) + bv * Mathf.Sin(ang);
                    dst.Verts.Add(c + n * rad);
                    dst.Normals.Add(n);
                    dst.Uvs.Add(new Vector2(s / (float)Sides, vv));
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
            float bandWidth = BandWidthFor(r);
            for (int i = 0; i < collars; i++)
            {
                float t = collars == 1 ? 0.5f : i / (float)(collars - 1);
                float z = Mathf.Clamp(Mathf.Lerp(0.4f, length - 0.4f, t),
                    bandWidth, Mathf.Max(bandWidth, length - bandWidth));
                AddCollar(band, new Vector3(0f, 0f, z), Vector3.forward, r);
            }
        }

        private static void BuildElbow(Group shell, Group trim, Group gasket, Group band, Vector3 bendAxis, float r)
        {
            // Quarter circle of radius FittingReach, tangent to +Z at the entry port and
            // to bendAxis at the exit port: constant diameter, no pinched bend.
            Vector3[] path = ElbowPath(bendAxis);

            AddTubePath(shell, path, r);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, path[ArcSegments], bendAxis, r);

            Vector3 centre = bendAxis * FittingReach;
            Vector3 midAt = centre - bendAxis * (FittingReach * 0.30f) + Vector3.forward * (FittingReach * 0.60f);
            AddCollar(band, midAt, Vector3.Normalize(Vector3.forward + bendAxis), r);
        }

        private static void BuildJunction(Group shell, Group trim, Group gasket, Group band, float r, bool fourWay)
        {
            Vector3 hub = new Vector3(0f, 0f, 0.5f);
            // The hub is a short cast boss: slightly proud of the barrel so the three
            // nozzles visibly meet in one casting instead of three tubes crossing.
            float boss = r * 1.14f;
            AddTube(shell, hub - Vector3.forward * (r * 1.15f), hub + Vector3.forward * (r * 1.15f), boss, Vector3.up);
            AddTube(shell, hub, Vector3.zero, r, Vector3.up);
            AddTube(shell, hub, Vector3.forward, r, Vector3.up);
            AddTube(shell, hub, hub + Vector3.right * FittingReach, r, Vector3.up);
            if (fourWay) AddTube(shell, hub, hub + Vector3.left * FittingReach, r, Vector3.up);

            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r);
            AddFlange(shell, trim, gasket, hub + Vector3.right * FittingReach, Vector3.right, r);
            if (fourWay) AddFlange(shell, trim, gasket, hub + Vector3.left * FittingReach, Vector3.left, r);

            AddCollar(band, hub, Vector3.forward, boss);
        }

        private static void BuildEndCap(Group shell, Group trim, Group gasket, Group band, float r)
        {
            Vector3 end = Vector3.forward * FittingReach;
            AddTube(shell, Vector3.zero, end, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddCollar(band, Vector3.forward * (FittingReach * 0.42f), Vector3.forward, r);

            float[] radius = { r * 1.10f, r * 0.86f, r * 0.52f };
            AddTube(shell, end, end + Vector3.forward * (r * 0.30f), (radius[0] + radius[1]) * 0.5f, Vector3.up);
            AddTube(shell, end + Vector3.forward * (r * 0.30f), end + Vector3.forward * (r * 0.54f),
                (radius[1] + radius[2]) * 0.5f, Vector3.up);
            AddCapDisc(shell, end + Vector3.forward * (r * 0.54f), Vector3.forward, radius[2]);

            AddBoltRing(trim, end + Vector3.forward * (r * 0.10f), Vector3.forward, r * SpringRatio, 6, r);
        }

        private static void BuildValveCoupler(Group shell, Group trim, Group gasket, Group band, float r)
        {
            AddTube(shell, Vector3.zero, Vector3.forward, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r);

            // Valve casting with a machined shoulder at each end and a sight-glass band.
            AddTube(shell, Vector3.forward * 0.30f, Vector3.forward * 0.70f, r * 1.30f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.26f, Vector3.forward * 0.30f, r * 1.12f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.70f, Vector3.forward * 0.74f, r * 1.12f, Vector3.up);
            AddTube(band, Vector3.forward * 0.43f, Vector3.forward * 0.57f, r * 1.36f, Vector3.up);
            AddBoltRing(trim, Vector3.forward * 0.30f, Vector3.forward, r * 1.40f, 6, r);
            AddBoltRing(trim, Vector3.forward * 0.70f, Vector3.forward, r * 1.40f, 6, r);
        }

        // ── Fitting proportions ──────────────────────────────────────────────

        private static float FlangeOuterFor(float r) => r * FlangeRatio;
        private static float GasketOuterFor(float r) => r * GasketRatio;
        private static float FlangeWidthFor(float r) => Mathf.Clamp(r * 0.26f, 0.018f, 0.040f);
        private static float GasketWidthFor(float r) => Mathf.Clamp(r * 0.09f, 0.007f, 0.014f);
        private static float BandWidthFor(float r) => Mathf.Clamp(r * 0.28f, 0.020f, 0.045f);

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
            float outer = FlangeOuterFor(radius);
            float width = FlangeWidthFor(radius);
            float gasketOuter = GasketOuterFor(radius);
            float gasketWidth = GasketWidthFor(radius);

            Vector3 centre = port - axis * (width * 0.5f);
            Vector3 u = RingU(axis);
            Vector3 v = RingV(axis);

            AddRingBand(trim, centre - axis * (width * 0.5f), centre + axis * (width * 0.5f),
                u, v, outer, outer);
            AddAnnulus(trim, centre - axis * (width * 0.5f), -axis, radius, outer);
            AddAnnulus(trim, centre + axis * (width * 0.5f), axis, radius, outer);

            Vector3 gasketCentre = port - axis * (gasketWidth * 0.5f);
            AddRingBand(gasket, gasketCentre - axis * (gasketWidth * 0.5f), gasketCentre + axis * (gasketWidth * 0.5f),
                u, v, gasketOuter, gasketOuter);
            AddAnnulus(gasket, port, -axis, radius, gasketOuter);

            AddBoltRing(trim, centre, axis, radius * BoltRatio, 6, radius);
        }

        private static void AddCollar(Group dst, Vector3 centre, Vector3 axis, float radius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float width = BandWidthFor(radius);
            float bandR = radius * CollarRatio;
            AddRingBand(dst, centre - a * (width * 0.5f), centre + a * (width * 0.5f), u, v, bandR, bandR);
            AddAnnulus(dst, centre - a * (width * 0.5f), -a, radius, bandR);
            AddAnnulus(dst, centre + a * (width * 0.5f), a, radius, bandR);
        }

        private static void AddBoltRing(Group dst, Vector3 centre, Vector3 axis, float radius, int count, float barrelRadius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float studRadius = Mathf.Clamp(barrelRadius * 0.14f, 0.005f, 0.011f);
            float studLength = Mathf.Clamp(barrelRadius * 0.14f, 0.006f, 0.012f);
            for (int i = 0; i < count; i++)
            {
                float ang = (i / (float)count) * Mathf.PI * 2f;
                Vector3 at = centre + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * radius;
                AddTube(dst, at - a * (studLength * 0.4f), at + a * studLength, studRadius, u);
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
