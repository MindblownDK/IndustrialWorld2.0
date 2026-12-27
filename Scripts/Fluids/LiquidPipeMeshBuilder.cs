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
// numbers the mesh is built from, so the shape wheel, the placement snap and the
// topology hookup never have to re-derive geometry.
//
// 21.3.0 builds the heavy pressurised look: stepped chamfered stainless flanges with
// weld-neck hubs, PTFE seal rings at the glass joints, full-length external tie-rods
// with hex nuts, washers and domed acorn caps on glass runs, gusseted junctions and a
// bolted bonnet valve on solid runs. Geometry is still four submeshes and nothing here
// creates a GameObject or a material instance.
//
// Glass pipes also carry an inner cargo core with a V axis that runs along the pipe
// centreline on every variant, so scrolling the shared cargo map reads as flow through
// straights and elbows alike. The scroll itself belongs to PipeFlowDriver.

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
        EndCap = 5,         // bolted blind flange termination, one port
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

        // Every fitting is a ratio of the barrel radius, so a liquid main and a gas line keep
        // one visual language at two sizes and neither can clip out of its 0.5 m cell:
        // the tie-rods are the widest part at r * 1.95 + rod, i.e. 0.46 m on liquid.
        private const float FlangeRatio = 1.72f;      // machined flange outer radius
        private const float FlangeFaceRatio = 1.62f;  // chamfered machined face
        private const float FlangeHubRatio = 1.12f;   // weld-neck bore collar
        private const float GasketRatio = 1.78f;      // full-face gasket (solid runs)
        private const float SealRatio = 1.38f;        // PTFE seal ring at the glass joint
        private const float CollarRatio = 1.09f;      // painted/stiffening collar
        private const float BoltRatio = 1.41f;        // bolt circle
        private const float TieRodRatio = 1.95f;      // external tie-rod circle
        private const float RodRatio = 0.085f;        // tie-rod / stud radius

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
                return glass ? new Color(0.86f, 0.90f, 0.92f) : new Color(0.66f, 0.60f, 0.44f);
            return glass ? new Color(0.88f, 0.93f, 0.96f) : new Color(0.62f, 0.64f, 0.67f);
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
        /// and no pipe ever creates an instance of its own.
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
                : CreateLit("LiquidPipe_Shell", shellTint, 0.74f, 0.36f);
            // Brushed stainless joints: bright enough to read as machined, never chrome.
            mats[TrimSubmesh] = CreateLit("LiquidPipe_Trim", new Color(0.76f, 0.78f, 0.80f), 0.95f, 0.58f);
            // A glass run seals on frosted white PTFE; a solid run on dark rubber.
            mats[GasketSubmesh] = glassShell
                ? CreateLit("LiquidPipe_PTFE", new Color(0.94f, 0.95f, 0.94f), 0.02f, 0.22f)
                : CreateLit("LiquidPipe_Gasket", new Color(0.10f, 0.10f, 0.11f), 0.02f, 0.10f);
            mats[BandSubmesh] = CreateLit("LiquidPipe_Band", bandTint, 0.28f, 0.22f);
            s_materialCache[key] = mats;
            return mats;
        }

        /// <summary>Core material for a carried liquid. Null when the pipe is empty.</summary>
        public static Material GetSharedCoreMaterial(LiquidType? fluid, bool flowing)
            => fluid.HasValue ? CoreMaterial(FluidColorFor(fluid.Value), flowing, false) : null;

        /// <summary>Core material for a carried gas. Null when the pipe is empty.</summary>
        public static Material GetSharedGasCoreMaterial(GasType? gas, bool flowing)
            => gas.HasValue ? CoreMaterial(GasColorFor(gas.Value), flowing, true) : null;

        private static Material CoreMaterial(Color tint, bool flowing, bool gas)
        {
            int key = (ColourKey(tint) * 397) ^ (flowing ? 0x2D : 0) ^ (gas ? 0x71 : 0);
            if (s_coreCache.TryGetValue(key, out Material cached) && cached != null) return cached;

            var m = CreateLit(flowing ? "LiquidPipe_Core_Flow" : "LiquidPipe_Core_Still",
                tint, 0.12f, 0.66f);
            if (m != null)
            {
                Texture2D flow = gas ? GasFlowTexture() : LiquidFlowTexture();
                BindCargoMap(m, flow);
                if (m.HasProperty("_EmissionColor"))
                {
                    m.EnableKeyword("_EMISSION");
                    m.SetColor("_EmissionColor", new Color(tint.r, tint.g, tint.b, 1f) * 0.14f);
                }
            }
            s_coreCache[key] = m;
            return m;
        }

        /// <summary>
        /// Writes the cargo map to whichever texture property the shader actually has. A URP
        /// Lit material reads <c>_BaseMap</c>, a Standard fallback reads <c>_MainTex</c>, and
        /// writing only one of them left the core flat and frozen on the other.
        /// </summary>
        private static void BindCargoMap(Material m, Texture2D tex)
        {
            if (m == null || tex == null) return;
            if (m.HasProperty("_BaseMap"))
            {
                m.SetTexture("_BaseMap", tex);
                m.SetTextureScale("_BaseMap", Vector2.one);
            }
            if (m.HasProperty("_MainTex"))
            {
                m.SetTexture("_MainTex", tex);
                m.SetTextureScale("_MainTex", Vector2.one);
            }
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
        /// Crystal-clear borosilicate shell: real URP transparent state, no depth write, a
        /// thin specular and almost no tint, so the cargo column inside stays sharp instead of
        /// sitting behind a cloudy pane.
        /// </summary>
        private static Material CreateGlass(string name, Color tint)
        {
            Shader shader = LitShader();
            if (shader == null) return null;

            var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            var glassTint = new Color(tint.r, tint.g, tint.b, 0.16f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", glassTint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", glassTint);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.02f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.97f);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.97f);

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
            // Opaque core draws first (geometry queue), glass draws over it (transparent
            // queue), so the cargo is never hidden by its own barrel.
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

        // ── Cargo maps ───────────────────────────────────────────────────────

        private const int CargoWidth = 64;
        private const int CargoHeight = 128;

        private static Texture2D s_liquidFlow;
        private static Texture2D s_gasFlow;

        /// <summary>
        /// Longitudinal streaks, pressure bands and suspended micro-bubbles, tileable on both
        /// axes with strong contrast - a wash of one colour would scroll without ever looking
        /// like it moved.
        /// </summary>
        private static Texture2D LiquidFlowTexture()
        {
            if (s_liquidFlow != null) return s_liquidFlow;

            var pixels = new Color32[CargoWidth * CargoHeight];
            for (int y = 0; y < CargoHeight; y++)
            {
                float v = y / (float)CargoHeight;
                for (int x = 0; x < CargoWidth; x++)
                {
                    float u = x / (float)CargoWidth;

                    // Long streaks that wrap in X: an integer number of lobes keeps the seam invisible.
                    float streak = 0f;
                    streak += 0.34f * Mathf.Sin((u * 3f + v * 1f) * Mathf.PI * 2f);
                    streak += 0.22f * Mathf.Sin((u * 7f - v * 2f) * Mathf.PI * 2f);
                    streak += 0.14f * Mathf.Sin((u * 13f + v * 4f) * Mathf.PI * 2f);

                    // Pressure bands riding along the run.
                    float band = 0.16f * Mathf.Sin((v * 8f) * Mathf.PI * 2f);

                    // Suspended micro-bubbles: sparse round highlights, integer cells so
                    // the map tiles vertically.
                    float bubble = 0f;
                    int cells = 7;
                    float cu = u * cells;
                    float cv = v * (cells * 2);
                    float cellU = Mathf.Floor(cu);
                    float cellV = Mathf.Floor(cv);
                    float hash = Mathf.PerlinNoise(cellU * 12.9898f + 0.5f, cellV * 78.233f + 0.5f);
                    if (hash > 0.62f)
                    {
                        float du = cu - cellU - 0.5f;
                        float dv = cv - cellV - 0.5f;
                        bubble = Mathf.Clamp01(0.55f - Mathf.Sqrt(du * du + dv * dv)) * 0.9f;
                    }

                    float shade = Mathf.Clamp01(0.52f + streak + band + bubble);
                    byte b = (byte)Mathf.RoundToInt(shade * 255f);
                    pixels[y * CargoWidth + x] = new Color32(b, b, b, 255);
                }
            }
            s_liquidFlow = BuildCargoTexture("LiquidPipe_CargoLiquid", pixels);
            return s_liquidFlow;
        }

        /// <summary>Wispy directional streaks for gas: thinner, faster-reading, no bubbles.</summary>
        private static Texture2D GasFlowTexture()
        {
            if (s_gasFlow != null) return s_gasFlow;

            var pixels = new Color32[CargoWidth * CargoHeight];
            for (int y = 0; y < CargoHeight; y++)
            {
                float v = y / (float)CargoHeight;
                for (int x = 0; x < CargoWidth; x++)
                {
                    float u = x / (float)CargoWidth;
                    float wisp = 0f;
                    wisp += 0.30f * Mathf.Sin((u * 2f + v * 3f) * Mathf.PI * 2f);
                    wisp += 0.24f * Mathf.Sin((u * 5f - v * 6f) * Mathf.PI * 2f);
                    wisp += 0.16f * Mathf.Sin((u * 11f + v * 9f) * Mathf.PI * 2f);
                    float veil = Mathf.PerlinNoise(u * 4f, v * 12f) * 0.24f;
                    float shade = Mathf.Clamp01(0.54f + wisp + veil);
                    byte b = (byte)Mathf.RoundToInt(shade * 255f);
                    pixels[y * CargoWidth + x] = new Color32(b, b, b, 255);
                }
            }
            s_gasFlow = BuildCargoTexture("LiquidPipe_CargoGas", pixels);
            return s_gasFlow;
        }

        private static Texture2D BuildCargoTexture(string name, Color32[] pixels)
        {
            var tex = new Texture2D(CargoWidth, CargoHeight, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
                anisoLevel = 0
            };
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        /// <summary>Play Mode without domain reload must not keep materials or maps alive.</summary>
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

            if (s_liquidFlow != null) UnityEngine.Object.Destroy(s_liquidFlow);
            s_liquidFlow = null;
            if (s_gasFlow != null) UnityEngine.Object.Destroy(s_gasFlow);
            s_gasFlow = null;

            PipeFlowDriver.Reset();
            PipeRupture.Reset();
            s_litShader = null;
        }

        // ── Shared meshes ────────────────────────────────────────────────────

        private static readonly Dictionary<int, Mesh> s_meshCache = new Dictionary<int, Mesh>(32);
        private static readonly Dictionary<int, Mesh> s_coreMeshCache = new Dictionary<int, Mesh>(32);

        /// <summary>
        /// The mesh for a variant, length and service, built once and shared by every pipe
        /// that asks for the same triple. A pipe therefore owns no mesh at all.
        /// </summary>
        public static Mesh GetSharedMesh(LiquidPipeVariant variant, int straightLength, PipeFamily family, bool glass)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            // Glass is geometry, not a tint: a sight-glass section carries tie-rods and PTFE
            // seams where a solid run carries ribs, gussets and a valve bonnet. It is part of
            // the cache key so the two builds can never be handed to each other.
            int key = ((int)variant * 128) + (step * 4) + (tier * 2) + (glass ? 1 : 0);
            if (s_meshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            Mesh mesh = BuildMesh(variant, step, BarrelRadiusFor(family), null, glass);
            mesh.name = "LiquidPipe_" + family + (glass ? "_glass_" : "_solid_") + variant + "_" + step + "m";
            s_meshCache[key] = mesh;
            return mesh;
        }

        /// <summary>
        /// Inner cargo core for a glass pipe: the same centreline as the shell at just over
        /// half the radius, so it sits inside the barrel with a visible gap all the way round.
        /// </summary>
        public static Mesh GetSharedCoreMesh(LiquidPipeVariant variant, int straightLength, PipeFamily family)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            int key = ((int)variant * 64) + (step * 2) + tier;
            if (s_coreMeshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            float radius = BarrelRadiusFor(family) * (family == PipeFamily.Gas ? 0.62f : 0.66f);
            Mesh mesh = BuildCoreMesh(variant, step, radius);
            mesh.name = "LiquidPipeCore_" + family + "_" + variant + "_" + step + "m";
            s_coreMeshCache[key] = mesh;
            return mesh;
        }

        // ── Ports ────────────────────────────────────────────────────────────

        /// <summary>
        /// Open ports for a variant, in the same local frame the mesh uses. Port 0 is the
        /// entry face at the origin; the flange face is drawn AT the port, so two pipes mated
        /// port to port meet flush with no gap to fill.
        /// </summary>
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

        /// <summary>
        /// Centreline samples for a variant, in local space, roughly every 0.25 m. Used by the
        /// placement snap to prove a fitting does not clip into a hull, and by the rupture
        /// check to know where a severed run would open.
        /// </summary>
        public static void SampleCentreline(LiquidPipeVariant variant, int straightLength, List<Vector3> dst)
        {
            if (dst == null) return;
            dst.Clear();
            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    SampleLine(dst, Vector3.zero, Vector3.forward * length);
                    break;

                case LiquidPipeVariant.ElbowRight:
                case LiquidPipeVariant.ElbowUp:
                    SamplePath(dst, ElbowPath(variant == LiquidPipeVariant.ElbowUp ? Vector3.up : Vector3.right));
                    break;

                case LiquidPipeVariant.Tee:
                case LiquidPipeVariant.Cross:
                {
                    Vector3 hub = new Vector3(0f, 0f, 0.5f);
                    SampleLine(dst, Vector3.zero, hub);
                    SampleLine(dst, hub, Vector3.forward);
                    SampleLine(dst, hub, hub + Vector3.right * FittingReach);
                    if (variant == LiquidPipeVariant.Cross)
                        SampleLine(dst, hub, hub + Vector3.left * FittingReach);
                    break;
                }

                case LiquidPipeVariant.EndCap:
                    SampleLine(dst, Vector3.zero, Vector3.forward * FittingReach);
                    break;

                case LiquidPipeVariant.ValveCoupler:
                    SampleLine(dst, Vector3.zero, Vector3.forward);
                    break;
            }
        }

        private static void SampleLine(List<Vector3> dst, Vector3 a, Vector3 b)
        {
            float len = (b - a).magnitude;
            int steps = Mathf.Max(1, Mathf.CeilToInt(len / 0.25f));
            for (int i = 0; i <= steps; i++)
                dst.Add(Vector3.Lerp(a, b, i / (float)steps));
        }

        private static void SamplePath(List<Vector3> dst, Vector3[] path)
        {
            for (int i = 0; i < path.Length - 1; i++) SampleLine(dst, path[i], path[i + 1]);
        }

        // ── Mesh ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Builds the four-submesh pipe mesh. Destroy the returned mesh when the pipe goes
        /// away; the materials that go with it are cached and shared.
        /// </summary>
        public static Mesh BuildMesh(LiquidPipeVariant variant, int straightLength = 1,
            float pipeRadius = PipeRadius, List<Vector3> machineTargetsLocal = null,
            bool glass = false)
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
                    BuildStraightRun(shell, trim, gasket, band, length, r, glass);
                    break;
                case LiquidPipeVariant.ElbowRight:
                    BuildElbow(shell, trim, gasket, band, Vector3.right, r, glass);
                    break;
                case LiquidPipeVariant.ElbowUp:
                    BuildElbow(shell, trim, gasket, band, Vector3.up, r, glass);
                    break;
                case LiquidPipeVariant.Tee:
                    BuildJunction(shell, trim, gasket, band, r, false, glass);
                    break;
                case LiquidPipeVariant.Cross:
                    BuildJunction(shell, trim, gasket, band, r, true, glass);
                    break;
                case LiquidPipeVariant.EndCap:
                    BuildEndCap(shell, trim, gasket, band, r, glass);
                    break;
                case LiquidPipeVariant.ValveCoupler:
                    BuildValveCoupler(shell, trim, gasket, band, r, glass);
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
        /// along the axis in metres so a scrolled offset reads as motion from end to end on
        /// straights and on bends alike.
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
                AddFlange(shell, trim, gasket, target, dir, r, false);
            }
        }

        // ── Variant builders ─────────────────────────────────────────────────

        private static void BuildStraightRun(Group shell, Group trim, Group gasket, Group band,
            float length, float r, bool glass)
        {
            AddTube(shell, Vector3.zero, Vector3.forward * length, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r, glass);
            AddFlange(shell, trim, gasket, Vector3.forward * length, Vector3.forward, r, glass);

            // A stretched run is a stack of one-metre sight-glass sections: a real bolted
            // joint with its own flange pair and tie-rods every metre, never one long tube.
            int sections = Mathf.Max(1, Mathf.RoundToInt(length));
            for (int i = 1; i < sections; i++)
            {
                float z = i;
                AddFlange(shell, trim, gasket, new Vector3(0f, 0f, z), Vector3.forward, r, glass);
                AddFlange(shell, trim, gasket, new Vector3(0f, 0f, z), Vector3.back, r, glass);
            }

            if (glass)
            {
                for (int i = 0; i < sections; i++)
                    AddTieRods(trim, new Vector3(0f, 0f, i), new Vector3(0f, 0f, i + 1), r);
            }
            else
            {
                // Stiffening collar ribs and a weld seam per metre on a solid run.
                for (int i = 0; i < sections; i++)
                {
                    float mid = i + 0.5f;
                    AddCollar(band, new Vector3(0f, 0f, mid), Vector3.forward, r);
                    AddRibRing(trim, new Vector3(0f, 0f, i + 0.22f), Vector3.forward, r);
                    AddRibRing(trim, new Vector3(0f, 0f, i + 0.78f), Vector3.forward, r);
                }
            }
        }

        private static void BuildElbow(Group shell, Group trim, Group gasket, Group band,
            Vector3 bendAxis, float r, bool glass)
        {
            Vector3[] path = ElbowPath(bendAxis);

            AddTubePath(shell, path, r);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r, glass);
            AddFlange(shell, trim, gasket, path[ArcSegments], bendAxis, r, glass);

            Vector3 centre = bendAxis * FittingReach;
            Vector3 midAt = centre - bendAxis * (FittingReach * 0.30f) + Vector3.forward * (FittingReach * 0.60f);
            Vector3 midAxis = Vector3.Normalize(Vector3.forward + bendAxis);

            if (glass)
            {
                // Tie-rods cannot follow an arc, so a bend carries a bolted strap across it
                // instead of pretending to be straight.
                AddRibRing(trim, midAt, midAxis, r);
                AddCollar(band, midAt, midAxis, r);
            }
            else
            {
                AddCollar(band, midAt, midAxis, r);
                AddRibRing(trim, midAt, midAxis, r);
                // Gusset wedges either side of the bend, from the shoulder into the arc.
                AddGusset(trim, centre - bendAxis * (FittingReach * 0.55f)
                    + Vector3.forward * (FittingReach * 0.18f), midAxis, bendAxis, r);
            }
        }

        private static void BuildJunction(Group shell, Group trim, Group gasket, Group band,
            float r, bool fourWay, bool glass)
        {
            Vector3 hub = new Vector3(0f, 0f, 0.5f);
            float boss = r * 1.20f;
            AddTube(shell, hub - Vector3.forward * (r * 1.25f), hub + Vector3.forward * (r * 1.25f), boss, Vector3.up);
            AddTube(shell, hub, Vector3.zero, r, Vector3.up);
            AddTube(shell, hub, Vector3.forward, r, Vector3.up);
            AddTube(shell, hub, hub + Vector3.right * FittingReach, r, Vector3.up);
            if (fourWay) AddTube(shell, hub, hub + Vector3.left * FittingReach, r, Vector3.up);

            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r, glass);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r, glass);
            AddFlange(shell, trim, gasket, hub + Vector3.right * FittingReach, Vector3.right, r, glass);
            if (fourWay) AddFlange(shell, trim, gasket, hub + Vector3.left * FittingReach, Vector3.left, r, glass);

            AddCollar(band, hub, Vector3.forward, boss);

            if (!glass)
            {
                // Cast gussets between the hub and each nozzle: four ribs per leg.
                AddGusset(trim, hub, Vector3.forward, Vector3.up, r);
                AddGusset(trim, hub, Vector3.forward, Vector3.right, r);
                AddGusset(trim, hub, Vector3.right, Vector3.up, r);
                if (fourWay) AddGusset(trim, hub, Vector3.left, Vector3.up, r);
            }
        }

        private static void BuildEndCap(Group shell, Group trim, Group gasket, Group band,
            float r, bool glass)
        {
            Vector3 end = Vector3.forward * FittingReach;
            AddTube(shell, Vector3.zero, end, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r, glass);
            AddCollar(band, Vector3.forward * (FittingReach * 0.42f), Vector3.forward, r);

            // Bolted blind flange: a thick plate, a raised face and a hex-studded rim.
            float plateWidth = FlangeWidthFor(r) * 1.6f;
            float plateOuter = FlangeOuterFor(r) * 1.06f;
            AddRingBand(trim, end - Vector3.forward * plateWidth, end, RingU(Vector3.forward), RingV(Vector3.forward),
                plateOuter, plateOuter * 0.96f);
            AddAnnulus(trim, end, Vector3.forward, r * 0.98f, plateOuter * 0.96f);
            AddAnnulus(trim, end - Vector3.forward * plateWidth, Vector3.back, r, plateOuter);
            AddBoltRing(trim, end - Vector3.forward * (plateWidth * 0.5f), Vector3.forward,
                r * BoltRatio, BoltCountFor(r), r, true);
            AddCapDisc(shell, end, Vector3.forward, r * 0.98f);
        }

        private static void BuildValveCoupler(Group shell, Group trim, Group gasket, Group band,
            float r, bool glass)
        {
            AddTube(shell, Vector3.zero, Vector3.forward, r, Vector3.up);
            AddFlange(shell, trim, gasket, Vector3.zero, Vector3.back, r, glass);
            AddFlange(shell, trim, gasket, Vector3.forward, Vector3.forward, r, glass);

            // Valve body: a machined casting with a shoulder at each end and a sight band.
            AddTube(shell, Vector3.forward * 0.30f, Vector3.forward * 0.70f, r * 1.34f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.26f, Vector3.forward * 0.30f, r * 1.14f, Vector3.up);
            AddTube(shell, Vector3.forward * 0.70f, Vector3.forward * 0.74f, r * 1.14f, Vector3.up);
            AddTube(band, Vector3.forward * 0.43f, Vector3.forward * 0.57f, r * 1.40f, Vector3.up);
            AddBoltRing(trim, Vector3.forward * 0.30f, Vector3.forward, r * 1.42f, BoltCountFor(r), r, false);
            AddBoltRing(trim, Vector3.forward * 0.70f, Vector3.forward, r * 1.42f, BoltCountFor(r), r, false);

            if (!glass)
            {
                // Bolted bonnet and a handwheel: the part that says "this is a valve".
                Vector3 neckBase = Vector3.forward * 0.5f + Vector3.up * (r * 1.05f);
                Vector3 neckTop = Vector3.forward * 0.5f + Vector3.up * (r * 2.35f);
                AddTube(trim, neckBase, neckTop, r * 0.42f, Vector3.forward);
                AddAnnulus(trim, neckTop, Vector3.up, r * 0.42f, r * 0.86f);
                AddRingBand(trim, neckTop, neckTop + Vector3.up * (FlangeWidthFor(r) * 0.9f),
                    RingU(Vector3.up), RingV(Vector3.up), r * 0.86f, r * 0.86f);
                AddBoltRing(trim, neckTop + Vector3.up * (FlangeWidthFor(r) * 0.45f), Vector3.up,
                    r * 0.66f, 4, r * 0.7f, true);

                Vector3 wheelCentre = neckTop + Vector3.up * (r * 0.42f + 0.012f);
                AddRingBand(trim, wheelCentre, wheelCentre + Vector3.up * 0.010f,
                    RingU(Vector3.up), RingV(Vector3.up), r * 1.02f, r * 1.02f);
                AddAnnulus(trim, wheelCentre + Vector3.up * 0.010f, Vector3.up, r * 0.86f, r * 1.02f);
                for (int i = 0; i < 4; i++)
                {
                    float ang = (i / 4f) * Mathf.PI * 2f;
                    Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                    AddTube(trim, wheelCentre, wheelCentre + dir * (r * 0.98f), r * 0.07f, Vector3.up);
                }
            }
        }

        // ── Fitting proportions ──────────────────────────────────────────────

        private static float FlangeOuterFor(float r) => r * FlangeRatio;
        private static float FlangeFaceOuterFor(float r) => r * FlangeFaceRatio;
        private static float FlangeHubOuterFor(float r) => r * FlangeHubRatio;
        private static float GasketOuterFor(float r) => r * GasketRatio;
        private static float SealOuterFor(float r) => r * SealRatio;
        private static float FlangeWidthFor(float r) => Mathf.Clamp(r * 0.34f, 0.020f, 0.052f);
        private static float GasketWidthFor(float r) => Mathf.Clamp(r * 0.10f, 0.008f, 0.016f);
        private static float BandWidthFor(float r) => Mathf.Clamp(r * 0.28f, 0.020f, 0.045f);
        private static float RodRadiusFor(float r) => Mathf.Clamp(r * RodRatio, 0.0045f, 0.010f);
        private static int BoltCountFor(float r) => r > 0.08f ? 6 : 4;
        private static int TieRodCountFor(float r) => r > 0.08f ? 6 : 4;

        // ── Pressurised fittings ─────────────────────────────────────────────

        /// <summary>
        /// One machined joint: a weld-neck hub, a stepped chamfered flange body, both machined
        /// faces, a seal ring at the glass bore, and a stud set. The flange face sits exactly
        /// ON the port, so a mating pipe meets it flush.
        /// </summary>
        private static void AddFlange(Group shell, Group trim, Group gasket, Vector3 port,
            Vector3 outward, float radius, bool glass)
        {
            Vector3 axis = outward.sqrMagnitude > 1e-5f ? outward.normalized : Vector3.forward;
            Vector3 u = RingU(axis);
            Vector3 v = RingV(axis);

            float outer = FlangeOuterFor(radius);
            float faceOuter = FlangeFaceOuterFor(radius);
            float hubOuter = FlangeHubOuterFor(radius);
            float width = FlangeWidthFor(radius);
            float gasketWidth = GasketWidthFor(radius);

            // The flange body runs from (port - width) to the port: the machined face is the
            // port plane and the chamfer narrows it, so nothing sticks past the cell.
            Vector3 back = port - axis * width;
            AddRingBand(trim, back, port - axis * (width * 0.30f), u, v, outer, faceOuter);
            AddRingBand(trim, port - axis * (width * 0.30f), port, u, v, faceOuter, faceOuter);
            AddAnnulus(trim, port, axis, radius * 0.99f, faceOuter);
            AddAnnulus(trim, back, -axis, radius, outer);
            AddRingBand(trim, back + axis * (width * 0.30f), back + axis * (width * 0.62f),
                u, v, hubOuter, hubOuter);
            AddAnnulus(trim, back + axis * (width * 0.62f), -axis, radius * 0.99f, hubOuter);

            // Seal: frosted PTFE at the glass joint, dark rubber on a solid run.
            if (glass)
            {
                float sealOuter = SealOuterFor(radius);
                Vector3 sealA = port + axis * (gasketWidth * 0.15f);
                AddRingBand(gasket, sealA, sealA + axis * (gasketWidth * 1.15f), u, v, sealOuter, sealOuter);
                AddAnnulus(gasket, sealA, -axis, radius * 0.99f, sealOuter);
                AddAnnulus(gasket, sealA + axis * (gasketWidth * 1.15f), axis, radius * 0.99f, sealOuter);
            }
            else
            {
                float gasketOuter = GasketOuterFor(radius);
                Vector3 gasketCentre = port - axis * (gasketWidth * 0.5f);
                AddRingBand(gasket, gasketCentre - axis * (gasketWidth * 0.5f),
                    gasketCentre + axis * (gasketWidth * 0.5f), u, v, gasketOuter, gasketOuter);
                AddAnnulus(gasket, port, -axis, radius, gasketOuter);
            }

            AddBoltRing(trim, port - axis * (width * 0.55f), axis, radius * BoltRatio,
                BoltCountFor(radius), radius, true);
        }

        /// <summary>
        /// A stud with a washer, a hex nut and a domed acorn cap, all merged into the trim
        /// submesh. This is the detail that reads as "pressurised" at a glance.
        /// </summary>
        private static void AddBoltRing(Group dst, Vector3 centre, Vector3 axis, float radius,
            int count, float barrelRadius, bool acorn)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float studRadius = RodRadiusFor(barrelRadius);
            float studLength = Mathf.Clamp(barrelRadius * 0.30f, 0.014f, 0.034f);

            for (int i = 0; i < count; i++)
            {
                float ang = (i / (float)count) * Mathf.PI * 2f;
                Vector3 at = centre + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * radius;

                Vector3 a0 = at - a * (studLength * 0.45f);
                Vector3 a1 = at + a * (studLength * 0.55f);
                AddTube(dst, a0, a1, studRadius, u);

                // Washer + hex nut on both faces of the flange.
                AddWasher(dst, a0 + a * (studRadius * 1.2f), a, studRadius);
                AddHexNut(dst, a0 + a * (studRadius * 2.0f), a, studRadius);
                AddWasher(dst, a1 - a * (studRadius * 1.2f), a, studRadius);
                AddHexNut(dst, a1 - a * (studRadius * 2.0f), a, studRadius);

                if (acorn) AddAcornCap(dst, a1 + a * (studRadius * 1.1f), a, studRadius);
            }
        }

        private static void AddWasher(Group dst, Vector3 centre, Vector3 axis, float studRadius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float inner = studRadius;
            float outer = studRadius * 1.85f;
            float half = studRadius * 0.35f;
            AddRingBand(dst, centre - a * half, centre + a * half, u, v, outer, outer);
            AddAnnulus(dst, centre, -a, inner, outer);
        }

        private static void AddHexNut(Group dst, Vector3 centre, Vector3 axis, float studRadius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float outer = studRadius * 2.05f;
            float half = studRadius * 1.15f;
            AddRingBandSides(dst, centre - a * half, centre + a * half, u, v, outer, outer, 6);
            AddAnnulusSides(dst, centre + a * half, a, studRadius, outer, 6);
        }

        private static void AddAcornCap(Group dst, Vector3 centre, Vector3 axis, float studRadius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float outer = studRadius * 1.95f;
            float height = studRadius * 2.2f;
            AddRingBand(dst, centre, centre + a * (height * 0.45f), u, v, outer, outer * 0.86f);
            AddRingBand(dst, centre + a * (height * 0.45f), centre + a * (height * 0.78f), u, v,
                outer * 0.86f, outer * 0.42f);
            AddCapDisc(dst, centre + a * (height * 0.78f), a, outer * 0.42f);
        }

        /// <summary>
        /// Full-length threaded tie-rods outside the glass, spanning flange face to flange
        /// face, with washer + hex nut + domed acorn cap at each end.
        /// </summary>
        private static void AddTieRods(Group trim, Vector3 from, Vector3 to, float r)
        {
            Vector3 axis = to - from;
            if (axis.sqrMagnitude < 1e-5f) return;
            axis.Normalize();

            Vector3 u = RingU(axis);
            Vector3 v = RingV(axis);
            float circle = r * TieRodRatio;
            float rod = RodRadiusFor(r);
            int count = TieRodCountFor(r);

            // Rods stop just short of each flange face so they read as spanning the gap.
            Vector3 a = from + axis * (FlangeWidthFor(r) * 0.85f);
            Vector3 b = to - axis * (FlangeWidthFor(r) * 0.85f);
            if ((b - a).magnitude < 0.05f) return;

            for (int i = 0; i < count; i++)
            {
                float ang = (i / (float)count) * Mathf.PI * 2f;
                Vector3 offset = (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * circle;
                Vector3 p0 = a + offset;
                Vector3 p1 = b + offset;

                AddTube(trim, p0, p1, rod, u);

                AddWasher(trim, p0 + axis * (rod * 1.4f), axis, rod);
                AddHexNut(trim, p0 + axis * (rod * 3.4f), axis, rod);
                AddAcornCap(trim, p0 - axis * (rod * 1.2f), -axis, rod);

                AddWasher(trim, p1 - axis * (rod * 1.4f), axis, rod);
                AddHexNut(trim, p1 - axis * (rod * 3.4f), axis, rod);
                AddAcornCap(trim, p1 + axis * (rod * 1.2f), axis, rod);
            }
        }

        /// <summary>Stiffening collar rib: a thin machined ring proud of the barrel.</summary>
        private static void AddRibRing(Group dst, Vector3 centre, Vector3 axis, float radius)
        {
            Vector3 a = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            float ribOuter = radius * 1.16f;
            float half = Mathf.Clamp(radius * 0.05f, 0.004f, 0.010f);
            AddRingBand(dst, centre - a * half, centre + a * half, u, v, ribOuter, ribOuter);
            AddAnnulus(dst, centre - a * half, -a, radius, ribOuter);
            AddAnnulus(dst, centre + a * half, a, radius, ribOuter);
        }

        /// <summary>A cast gusset between a hub and a nozzle: two wedged ribs, not a solid block.</summary>
        private static void AddGusset(Group dst, Vector3 hub, Vector3 legDir, Vector3 around, float r)
        {
            Vector3 leg = legDir.sqrMagnitude > 1e-5f ? legDir.normalized : Vector3.forward;
            Vector3 side = around.sqrMagnitude > 1e-5f ? around.normalized : Vector3.up;
            if (Mathf.Abs(Vector3.Dot(leg, side)) > 0.95f) side = Vector3.Cross(leg, Vector3.forward);

            float reach = r * 1.5f;
            float ribRadius = Mathf.Clamp(r * 0.11f, 0.005f, 0.014f);
            for (int s = -1; s <= 1; s += 2)
            {
                Vector3 offset = side * (r * 1.05f * s);
                Vector3 a = hub + offset;
                Vector3 b = hub + leg * reach + offset * 0.62f;
                AddTube(dst, a, b, ribRadius, Vector3.up);
            }
        }

        /// <summary>Painted/stiffening collar, kept on the flange shoulder and off the glass.</summary>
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
            => AddRingBandSides(dst, a, b, u, v, ra, rb, Sides);

        private static void AddRingBandSides(Group dst, Vector3 a, Vector3 b, Vector3 u, Vector3 v,
            float ra, float rb, int sides)
        {
            int start = dst.Verts.Count;
            for (int row = 0; row < 2; row++)
            {
                Vector3 c = row == 0 ? a : b;
                float rad = row == 0 ? ra : rb;
                for (int s = 0; s <= sides; s++)
                {
                    float ang = (s / (float)sides) * Mathf.PI * 2f;
                    Vector3 n = u * Mathf.Cos(ang) + v * Mathf.Sin(ang);
                    dst.Verts.Add(c + n * rad);
                    dst.Normals.Add(n);
                    dst.Uvs.Add(new Vector2(s / (float)sides, row));
                }
            }

            int stride = sides + 1;
            for (int s = 0; s < sides; s++)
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

        private static void AddAnnulus(Group dst, Vector3 centre, Vector3 normal, float inner, float outer)
            => AddAnnulusSides(dst, centre, normal, inner, outer, Sides);

        private static void AddAnnulusSides(Group dst, Vector3 centre, Vector3 normal,
            float inner, float outer, int sides)
        {
            Vector3 a = normal.sqrMagnitude > 1e-5f ? normal.normalized : Vector3.forward;
            Vector3 u = RingU(a);
            Vector3 v = RingV(a);
            int start = dst.Verts.Count;
            for (int ring = 0; ring < 2; ring++)
            {
                float rad = ring == 0 ? inner : outer;
                for (int s = 0; s <= sides; s++)
                {
                    float ang = (s / (float)sides) * Mathf.PI * 2f;
                    dst.Verts.Add(centre + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * rad);
                    dst.Normals.Add(a);
                    dst.Uvs.Add(new Vector2(s / (float)sides, ring));
                }
            }

            int stride = sides + 1;
            for (int s = 0; s < sides; s++)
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
            public readonly List<Vector3> Verts = new List<Vector3>(1024);
            public readonly List<Vector3> Normals = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Indices = new List<int>(2048);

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
