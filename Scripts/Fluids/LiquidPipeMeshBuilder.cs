// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeMeshBuilder.cs
//
// Universal liquid/gas pipe geometry. One shape set serves grids and non-grids:
// the caller asks for a variant, a straight length and a service family, and gets
// back a mesh whose four submeshes are body / trim / seal / band, so a renderer
// can share four cached materials and create none of its own.
//
// Conventions follow Power/EnergyPipeMeshBuilder exactly: local +Z is forward, the
// first port sits at the origin facing back, a straight run is 1-5 whole metres and
// fittings reach half a metre. Ports are published as EndpointInfo from the same
// numbers the mesh is built from, so the shape wheel, the placement snap and the
// topology hookup never have to re-derive geometry.
//
// 21.3.1 rebuilds the set around ONE dimension contract per family and a lathe that
// takes every normal from its own revolution tangent, so nothing here can invert a
// flange or guess a winding. What the geometry guarantees:
//
//   bore < glassInner < glassOuter <= ptfeOuter < flangeFaceInner
//   flangeOuter >= boltCircle + nutOuter + rimMargin     (no hardware outside the rim)
//   washer sits on the flange face, nut on the washer, acorn cap on the nut
//   nothing at all sits in front of a port plane         (mating flanges meet flush)
//   every collar and band touches the surface under it   (nothing hovers in air)
//
// Bends are one welded sweep along a true circular arc with parallel-transported
// frames and analytic radial normals, so a bend has no stripes and no separate ring
// lying across it. Flange plates, seals and washers are closed lathe solids with
// sharp machined edges; barrels are smooth. A glass pipe puts its barrel on the
// transparent submesh and every steel part on the trim submesh, which is why a sight
// glass no longer shows a translucent flange.
//
// Glass pipes also carry an inner cargo core whose V axis runs along the pipe
// centreline on every variant, so scrolling the shared cargo map reads as flow
// through straights and bends alike. The scroll itself belongs to PipeFlowDriver.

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
        ValveCoupler = 6,   // inline gate valve with a shutoff handwheel
        FlowGauge = 7       // inline flow and pressure gauge with a live dial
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

        public const int ShellSubmesh = 0;
        public const int TrimSubmesh = 1;
        public const int GasketSubmesh = 2;
        public const int BandSubmesh = 3;
        /// <summary>Printed dial ground. Only a gauge writes to it.</summary>
        public const int DialSubmesh = 4;
        /// <summary>Protective pane over the dial. Only a gauge writes to it.</summary>
        public const int LensSubmesh = 5;

        /// <summary>Submeshes an ordinary fitting draws.</summary>
        public const int SubmeshCount = 4;

        /// <summary>Material slots a pipe renderer is handed, dial and lens included.</summary>
        public const int MaterialSlotCount = 6;

        /// <summary>Submeshes a gauge draws: body, trim, seal, band, dial face, lens.</summary>
        public const int GaugeSubmeshCount = 6;

        public struct EndpointInfo
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector3 Right;
            public Vector3 Up;
        }

        /// <summary>
        /// The one dimension contract. Every radius and thickness in the set comes from here,
        /// so a liquid main and a gas line keep one visual language at two sizes and the
        /// inequalities in the header hold by construction rather than by luck.
        /// </summary>
        private struct Dims
        {
            public float Bore;          // barrel radius
            public float GlassInner;    // bore wall of a sight glass
            public float GlassOuter;    // outer wall of a sight glass
            public float PtfeOuter;     // PTFE seal ring outer radius
            public float FaceInner;     // machined flange face radius (gasket seat)
            public float Bolt;          // bolt / tie-rod circle radius
            public float Nut;           // acorn nut outer radius
            public float Rod;           // tie-rod / stud radius
            public float Rim;           // material that must be left outside the hardware
            public float FlangeOuter;   // flange plate outer radius
            public float FlangeThick;   // flange plate thickness
            public float WasherT;       // washer thickness
            public float NutH;          // hex nut height
            public float CapH;          // acorn cap height
            public float Hub;           // weld-neck collar outer radius
            public float SealT;         // PTFE seal ring thickness
            public float GaskT;         // gasket seat depth in the port face
            public float Chamfer;       // machined edge chamfer
            public int Sides;           // radial segments around a barrel
            public int Arcs;            // sweep steps around a bend
            public int Rods;            // tie-rods around a sight glass

            public float Hardware => WasherT + NutH + CapH;
            public float PlateOuter => Mathf.Max(FlangeOuter, Bolt + Nut + Rim);
        }

        private static readonly Dims LiquidDims = new Dims
        {
            Bore = 0.11500f,
            GlassInner = 0.11730f,
            GlassOuter = 0.13570f,
            PtfeOuter = 0.14930f,
            FaceInner = 0.15230f,
            Bolt = 0.24200f,
            Nut = 0.02400f,
            Rod = 0.01400f,
            Rim = 0.02200f,
            FlangeOuter = 0.29200f,
            FlangeThick = 0.05800f,
            WasherT = 0.00600f,
            NutH = 0.02000f,
            CapH = 0.01400f,
            Hub = 0.17600f,
            SealT = 0.01200f,
            GaskT = 0.00400f,
            Chamfer = 0.00600f,
            Sides = 30,
            Arcs = 20,
            Rods = 6
        };

        private static readonly Dims GasDims = new Dims
        {
            Bore = 0.05500f,
            GlassInner = 0.05610f,
            GlassOuter = 0.06490f,
            PtfeOuter = 0.07141f,
            FaceInner = 0.07284f,
            Bolt = 0.12000f,
            Nut = 0.01500f,
            Rod = 0.00800f,
            Rim = 0.01200f,
            FlangeOuter = 0.15200f,
            FlangeThick = 0.03400f,
            WasherT = 0.00350f,
            NutH = 0.01200f,
            CapH = 0.00850f,
            Hub = 0.08600f,
            SealT = 0.00800f,
            GaskT = 0.00300f,
            Chamfer = 0.00400f,
            Sides = 22,
            Arcs = 20,
            Rods = 4
        };

        private static Dims DimsFor(PipeFamily family)
            => family == PipeFamily.Gas ? GasDims : LiquidDims;

        private static Dims DimsForRadius(float radius)
            => radius <= (LiquidBarrelRadius + GasBarrelRadius) * 0.5f ? GasDims : LiquidDims;

        // ── Service look ─────────────────────────────────────────────────────

        /// <summary>Barrel radius for a service family. One number per family, one owner.</summary>
        public static float BarrelRadiusFor(PipeFamily family)
            => family == PipeFamily.Gas ? GasBarrelRadius : LiquidBarrelRadius;

        /// <summary>Machined flange plate radius for a family. Site hardware bolted onto a
        /// pipe's own flange sizes itself from this, never from a hose radius.</summary>
        public static float FlangeOuterFor(PipeFamily family)
            => family == PipeFamily.Gas ? GasDims.FlangeOuter : LiquidDims.FlangeOuter;

        /// <summary>Flange plate thickness for a family.</summary>
        public static float FlangeThicknessFor(PipeFamily family)
            => family == PipeFamily.Gas ? GasDims.FlangeThick : LiquidDims.FlangeThick;

        /// <summary>Body tint for a family, solid or glass. Both tiers are declared here.</summary>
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
                    return new Color(0.86f, 0.89f, 0.92f); // steam white
                case GasType.ExhaustGas:
                    return new Color(0.42f, 0.34f, 0.28f); // sooty brown
                default:
                    return new Color(0.66f, 0.78f, 0.82f);
            }
        }

        /// <summary>Service accent painted on collars, never on the window.</summary>
        private static Color BandColorFor(PipeFamily family)
            => family == PipeFamily.Gas ? new Color(0.30f, 0.62f, 0.70f) : new Color(0.72f, 0.55f, 0.16f);

        // ── Materials ────────────────────────────────────────────────────────

        private static readonly Dictionary<int, Material[]> s_materialCache = new Dictionary<int, Material[]>(16);
        private static readonly Dictionary<int, Material> s_coreCache = new Dictionary<int, Material>(16);
        private static readonly Dictionary<int, Mesh> s_meshCache = new Dictionary<int, Mesh>(64);
        private static readonly Dictionary<int, Mesh> s_coreMeshCache = new Dictionary<int, Mesh>(32);
        private static Texture2D s_liquidCargo;
        private static Texture2D s_gasCargo;
        private static Shader s_litShader;

        /// <summary>The four shared material slots for a family: body, trim, seal, band.</summary>
        public static Material[] GetSharedMaterials(PipeFamily family, bool glass)
            => GetSharedMaterials(ShellColorFor(family, glass), BandColorFor(family), glass, family);

        /// <summary>Same slots with explicit tints, so a caller can preview a service.</summary>
        public static Material[] GetSharedMaterials(Color shellTint, Color bandTint, bool glassShell,
            PipeFamily family = PipeFamily.Liquid)
        {
            // The dialect plate is part of the key: a liquid gauge and a gas gauge print
            // different scales on the same tint, and handing one the other's face would be a
            // silently wrong instrument.
            int key = (ColourKey(shellTint) * 397) ^ ColourKey(bandTint) ^ (glassShell ? 0x51 : 0)
                ^ (family == PipeFamily.Gas ? 0x8D : 0);
            if (s_materialCache.TryGetValue(key, out Material[] cached) && cached != null && cached[0] != null)
                return cached;

            var mats = new Material[MaterialSlotCount];
            mats[ShellSubmesh] = glassShell
                ? CreateGlass("LiquidPipe_Glass", shellTint)
                : CreateLit("LiquidPipe_Body", shellTint, 0.58f, 0.52f);
            mats[TrimSubmesh] = CreateLit("LiquidPipe_Trim", new Color(0.76f, 0.78f, 0.80f), 0.95f, 0.58f);
            mats[GasketSubmesh] = glassShell
                ? CreateLit("LiquidPipe_PTFE", new Color(0.94f, 0.95f, 0.94f), 0.02f, 0.22f)
                : CreateLit("LiquidPipe_Gasket", new Color(0.10f, 0.10f, 0.11f), 0.02f, 0.10f);
            mats[BandSubmesh] = CreateLit("LiquidPipe_Band", bandTint, 0.28f, 0.30f);
            // The instrument slots come from the shared instrument art, so a gauge costs the
            // same two cached materials as every other gauge in the world.
            mats[DialSubmesh] = VoxelEngine.Rendering.InstrumentFace.FluidDialMaterial(family == PipeFamily.Gas);
            mats[LensSubmesh] = VoxelEngine.Rendering.InstrumentFace.LensMaterial();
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
                Texture2D flow = gas ? GasCargoTexture() : LiquidCargoTexture();
                BindCargoMap(m, flow);
                // No keyword write: the cargo map and the tint carry the read, and toggling a
                // local URP keyword from a global string is what desynchronised the material in
                // the first place. The colour is raised a little instead so the column still
                // separates from the steel in a dim engine room.
                if (m.HasProperty("_EmissionColor"))
                    m.SetColor("_EmissionColor", new Color(tint.r, tint.g, tint.b, 1f) * 0.14f);
                if (m.HasProperty("_BaseColor"))
                    m.SetColor("_BaseColor", new Color(
                        Mathf.Min(1f, tint.r * 1.12f),
                        Mathf.Min(1f, tint.g * 1.12f),
                        Mathf.Min(1f, tint.b * 1.12f), 1f));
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
        /// Crystal-clear borosilicate shell: alpha blending, no depth write, no culling, a thin
        /// specular and almost no tint, so the cargo column inside stays sharp instead of
        /// sitting behind a cloudy pane. Every bit of it is a material property URP Lit already
        /// reads, so no shader keyword is touched.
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
            // Transparency here is state, not keyword: URP Lit reads its blend, depth and cull
            // from _SrcBlend / _DstBlend / _ZWrite / _Cull, and the queue from renderQueue, so
            // the barrel blends correctly without touching a single shader keyword. Writing
            // those keywords from their global string overloads is what left the material's
            // local keyword space out of step with the shader and threw the editor error.
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("ShadowCaster", false);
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

        /// <summary>Drops every cached material, mesh and texture. Called on subsystem reload.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetSharedMaterials()
        {
            foreach (var pair in s_materialCache)
            {
                if (pair.Value == null) continue;
                // Instrument art belongs to Rendering/InstrumentFace; destroying it here would
                // pull the dials out from under every other gauge in the world.
                for (int i = 0; i < pair.Value.Length && i < DialSubmesh; i++) DestroyObject(pair.Value[i]);
            }
            s_materialCache.Clear();
            s_capsuleCache.Clear();

            foreach (var pair in s_coreCache) DestroyObject(pair.Value);
            s_coreCache.Clear();

            foreach (var pair in s_meshCache) DestroyObject(pair.Value);
            s_meshCache.Clear();

            foreach (var pair in s_coreMeshCache) DestroyObject(pair.Value);
            s_coreMeshCache.Clear();

            DestroyObject(s_liquidCargo);
            DestroyObject(s_gasCargo);
            s_liquidCargo = null;
            s_gasCargo = null;
            s_litShader = null;

            PipeFlowDriver.Reset();
            PipeRupture.Reset();
            PipeSnap.Reset();
        }

        private static void DestroyObject(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }

        // ── Cargo maps ───────────────────────────────────────────────────────

        private const int CargoWidth = 64;
        private const int CargoHeight = 128;

        /// <summary>
        /// Tileable liquid cargo map: broad longitudinal streaks with pressure bands and a
        /// scatter of micro-bubbles. High contrast on purpose - a scroll has to read as flow
        /// at gameplay distance, not as a change of shade.
        /// </summary>
        private static Texture2D LiquidCargoTexture()
        {
            if (s_liquidCargo != null) return s_liquidCargo;

            var tex = new Texture2D(CargoWidth, CargoHeight, TextureFormat.RGBA32, true, false)
            {
                name = "LiquidPipe_CargoLiquid",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color[CargoWidth * CargoHeight];
            var streaks = new float[CargoWidth];
            for (int x = 0; x < CargoWidth; x++)
            {
                float u = x / (float)CargoWidth;
                float s = Mathf.PerlinNoise(u * 6.5f, 0.37f);
                float t = Mathf.PerlinNoise(u * 17.0f + 4.2f, 0.71f);
                streaks[x] = Mathf.Clamp01(s * 0.72f + t * 0.45f);
            }

            for (int y = 0; y < CargoHeight; y++)
            {
                float v = y / (float)CargoHeight;
                float band = 0.5f + 0.5f * Mathf.Sin(v * Mathf.PI * 8f);
                float swell = Mathf.PerlinNoise(0.13f, v * 5.0f);
                for (int x = 0; x < CargoWidth; x++)
                {
                    float shade = streaks[x];
                    float grain = Mathf.PerlinNoise(x * 0.19f, y * 0.42f);
                    float bubble = Mathf.PerlinNoise(x * 0.61f + 11f, y * 0.57f + 3f);
                    float l = shade * 0.55f + grain * 0.25f + 0.20f;
                    l = Mathf.Clamp01(l * (0.86f + band * 0.20f + swell * 0.12f));
                    if (bubble > 0.78f) l = Mathf.Clamp01(l + (bubble - 0.78f) * 2.6f);
                    pixels[y * CargoWidth + x] = new Color(l, l, l, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            s_liquidCargo = tex;
            return tex;
        }

        /// <summary>Tileable gas cargo map: thin wispy directional streaks at a higher frequency.</summary>
        private static Texture2D GasCargoTexture()
        {
            if (s_gasCargo != null) return s_gasCargo;

            var tex = new Texture2D(CargoWidth, CargoHeight, TextureFormat.RGBA32, true, false)
            {
                name = "LiquidPipe_CargoGas",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color[CargoWidth * CargoHeight];
            for (int y = 0; y < CargoHeight; y++)
            {
                float v = y / (float)CargoHeight;
                for (int x = 0; x < CargoWidth; x++)
                {
                    float u = x / (float)CargoWidth;
                    float wisps = Mathf.PerlinNoise(u * 11f, v * 2.4f);
                    float fine = Mathf.PerlinNoise(u * 23f + 7f, v * 6.5f + 2f);
                    float swirl = Mathf.PerlinNoise(u * 4f + v * 2.5f, v * 3f);
                    float l = wisps * 0.52f + fine * 0.30f + swirl * 0.18f;
                    l = Mathf.Clamp01(l * 1.15f - 0.10f);
                    pixels[y * CargoWidth + x] = new Color(l, l, l, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            s_gasCargo = tex;
            return tex;
        }

        // ── Shared meshes ────────────────────────────────────────────────────

        /// <summary>
        /// The mesh for a variant, length and service, built once and shared by every pipe
        /// that asks for the same set. A pipe therefore owns no mesh at all.
        /// </summary>
        public static Mesh GetSharedMesh(LiquidPipeVariant variant, int straightLength, PipeFamily family, bool glass)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            // Glass is geometry, not a tint: a sight-glass section carries tie-rods and PTFE
            // seams where a solid run carries weld necks. It is part of the cache key so the
            // two builds can never be handed to each other.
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
            Mesh mesh = BuildCoreMesh(variant, step, radius, family);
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
                case LiquidPipeVariant.FlowGauge:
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
        /// <summary>
        /// One solid lump of a fitting: a capsule (a segment with a radius), plus the port
        /// whose flange plate it represents. This is the ONE answer to "how much space does
        /// this pipe occupy", so placement clearance, pipe-vs-pipe overlap and the solid
        /// probe all measure the same body the mesh actually draws.
        /// </summary>
        public struct Capsule
        {
            public Vector3 A;
            public Vector3 B;
            public float Radius;
            /// <summary>0-3 when this capsule is the flange plate at that port, else -1.</summary>
            public int Port;
        }

        private static readonly Dictionary<int, Capsule[]> s_capsuleCache = new Dictionary<int, Capsule[]>(32);
        private static readonly List<Vector3> s_capsulePath = new List<Vector3>(32);

        /// <summary>
        /// Capsule volume of one fitting in its own local space, cached per variant/length/
        /// family. The body comes from the same centreline the barrel is swept along and the
        /// plates come from the published endpoints, so a fitting can never occupy a space
        /// its mesh does not - and a housing, bonnet or wheel is added explicitly because it
        /// is wider than the barrel it sits on.
        /// </summary>
        public static void SampleCapsules(PipeFamily family, LiquidPipeVariant variant, int straightLength,
            List<Capsule> dst)
        {
            if (dst == null) return;
            dst.Clear();
            Capsule[] cached = CapsuleSet(family, variant, straightLength);
            for (int i = 0; i < cached.Length; i++) dst.Add(cached[i]);
        }

        /// <summary>The cached capsule set, so a placement test allocates nothing per frame.</summary>
        public static Capsule[] CapsuleSet(PipeFamily family, LiquidPipeVariant variant, int straightLength)
        {
            int step = Mathf.Clamp(straightLength,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
            int tier = family == PipeFamily.Gas ? 1 : 0;
            int key = ((int)variant * 64) + (step * 2) + tier;
            if (s_capsuleCache.TryGetValue(key, out Capsule[] cached) && cached != null) return cached;

            Capsule[] built = BuildCapsules(family, variant, step);
            s_capsuleCache[key] = built;
            return built;
        }

        private static Capsule[] BuildCapsules(PipeFamily family, LiquidPipeVariant variant, int step)
        {
            Dims d = DimsFor(family);
            float bore = d.Bore;
            float plate = d.PlateOuter;
            var list = new List<Capsule>(24);

            void Body(Vector3 a, Vector3 b, float radius)
                => list.Add(new Capsule { A = a, B = b, Radius = radius, Port = -1 });
            void Blob(Vector3 centre, float radius)
                => list.Add(new Capsule { A = centre, B = centre, Radius = radius, Port = -1 });

            // 1. The barrel and every arm, from the swept centreline.
            SampleCentreline(variant, step, s_capsulePath);
            if (s_capsulePath.Count == 1) Body(s_capsulePath[0], s_capsulePath[0], bore);
            for (int i = 0; i + 1 < s_capsulePath.Count; i++)
                Body(s_capsulePath[i], s_capsulePath[i + 1], bore);

            // 2. Fittings that are fatter than their barrel.
            switch (variant)
            {
                case LiquidPipeVariant.ValveCoupler:
                {
                    float bodyR = bore * 1.46f;
                    Body(new Vector3(0f, 0f, 0.300f), new Vector3(0f, 0f, 0.700f), bodyR);
                    float neckBase = bodyR * 0.62f;
                    float wheelY = neckBase + 0.078f + 0.030f + 0.110f;
                    Body(new Vector3(0f, neckBase, 0.5f), new Vector3(0f, wheelY, 0.5f), bore * 0.90f);
                    Blob(new Vector3(0f, wheelY, 0.5f), bore * 1.10f);
                    break;
                }

                case LiquidPipeVariant.FlowGauge:
                {
                    GaugeLayout g = GaugeFor(d);
                    Body(new Vector3(0f, 0f, g.BodyFrom), new Vector3(0f, 0f, g.BodyTo), g.BodyR);
                    // Neck and housing: the part a neighbouring pipe or a hull actually hits.
                    Body(new Vector3(0f, g.NeckBase, 0.5f),
                        new Vector3(0f, g.NeckTop + g.HousingH + 0.010f, 0.5f), g.HousingR);
                    break;
                }
            }

            // 3. Every port contributes its flange plate as a sphere on the face.
            List<EndpointInfo> ports = GetLocalEndpoints(variant, step);
            for (int i = 0; i < ports.Count && i < PipeSnap.MaxPorts; i++)
                list.Add(new Capsule
                {
                    A = ports[i].Position,
                    B = ports[i].Position,
                    Radius = plate,
                    Port = i
                });

            return list.ToArray();
        }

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

                // The gauge is a unit fitting with its ports at 0 and 1, exactly like the
                // valve coupler. Sampling it as a full run put 4 m of phantom barrel - and
                // phantom collision - behind a housing that is only 1 m long.
                case LiquidPipeVariant.FlowGauge:
                    SampleLine(dst, Vector3.zero, Vector3.forward);
                    break;

                case LiquidPipeVariant.ElbowRight:
                case LiquidPipeVariant.ElbowUp:
                {
                    Vector3 axis = variant == LiquidPipeVariant.ElbowUp ? Vector3.up : Vector3.right;
                    Vector3 exit = axis * FittingReach + Vector3.forward * FittingReach;
                    // Ports first: a fitting's flange faces are the parts most likely to clip.
                    dst.Add(Vector3.zero);
                    SamplePath(dst, ElbowPath(axis, LiquidDims.FlangeThick, LiquidDims.Arcs));
                    dst.Add(exit);
                    break;
                }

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

        // ── Bend centreline ──────────────────────────────────────────────────

        /// <summary>
        /// The true circular arc between a bend's two ports, inset by the flange plate at each
        /// end. The radius is FittingReach minus that plate, so the arc meets both flange rear
        /// faces exactly - no pinch, no kink, no separate ring across the middle.
        /// </summary>
        private static Vector3[] ElbowPath(Vector3 bendAxis, float flangeThick, int steps)
        {
            float rho = FittingReach - flangeThick;
            Vector3 centre = bendAxis * rho + Vector3.forward * flangeThick;
            if (steps < 2) steps = 2;

            bool riser = bendAxis.y > 0.5f;
            Vector3 startRadial = riser ? -Vector3.up : -Vector3.right;
            Vector3 endRadial = Vector3.forward;

            var path = new Vector3[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                Vector3 radial = Vector3.Slerp(startRadial, endRadial, t).normalized;
                path[i] = centre + radial * rho;
            }
            return path;
        }

        // ── Geometry core ────────────────────────────────────────────────────

        /// <summary>An oriented frame: point, tangent (the lathe axis) and the ring basis.</summary>
        private struct Frame
        {
            public Vector3 P;
            public Vector3 T;
            public Vector3 U;
            public Vector3 V;
        }

        private static Frame MakeFrame(Vector3 point, Vector3 tangent, Vector3 upSeed)
        {
            Vector3 t = tangent.sqrMagnitude > 1e-8f ? tangent.normalized : Vector3.forward;
            Vector3 up = upSeed;
            if (up.sqrMagnitude < 1e-8f || Mathf.Abs(Vector3.Dot(up.normalized, t)) > 0.98f)
                up = Mathf.Abs(Vector3.Dot(t, Vector3.up)) > 0.98f ? Vector3.forward : Vector3.up;
            up = Vector3.ProjectOnPlane(up, t);
            if (up.sqrMagnitude < 1e-8f) up = Vector3.ProjectOnPlane(Vector3.right, t);
            up.Normalize();
            return new Frame { P = point, T = t, U = up, V = Vector3.Cross(t, up) };
        }

        /// <summary>One point of a lathe cross-section: radius, offset along the axis, and whether
        /// the edge through it is a smooth blend or a sharp machined corner.</summary>
        private struct Prof
        {
            public float R;
            public float Z;
            public bool Smooth;
            public Prof(float r, float z, bool smooth = false) { R = r; Z = z; Smooth = smooth; }
        }

        private static Vector3 PointAt(Frame f, float radius, float z, float angle)
        {
            Vector3 radial = f.U * Mathf.Cos(angle) + f.V * Mathf.Sin(angle);
            return f.P + radial * radius + f.T * z;
        }

        private static Vector3 NormalAt(Frame f, float angle, float normalRadial, float normalAxial)
        {
            Vector3 radial = f.U * Mathf.Cos(angle) + f.V * Mathf.Sin(angle);
            Vector3 n = radial * normalRadial + f.T * normalAxial;
            return n.sqrMagnitude > 1e-10f ? n.normalized : radial;
        }

        /// <summary>
        /// Revolves a closed profile around a frame axis. The profile is traversed
        /// counter-clockwise in the (radius, axis) plane, which makes the outward normal of
        /// every segment (dZ, -dR) - the revolution's own tangent, never a triangle guess.
        /// Points flagged smooth share one blended ring, so barrels read round while machined
        /// faces stay crisp.
        /// </summary>
        private static void LatheClosed(Group g, Frame f, Prof[] loop, int sides)
            => Lathe(g, f, loop, sides, true);

        /// <summary>Same revolution without the closing segment: an open barrel or cone.</summary>
        private static void LatheOpen(Group g, Frame f, Prof[] loop, int sides)
            => Lathe(g, f, loop, sides, false);

        private static void Lathe(Group g, Frame f, Prof[] loop, int sides, bool closed)
        {
            int n = loop.Length;
            if (n < 2 || sides < 3) return;
            int segments = closed ? n : n - 1;

            var segNr = new float[segments];
            var segNz = new float[segments];
            var segOk = new bool[segments];
            for (int k = 0; k < segments; k++)
            {
                int k2 = (k + 1) % n;
                float dr = loop[k2].R - loop[k].R;
                float dz = loop[k2].Z - loop[k].Z;
                float len = Mathf.Sqrt(dr * dr + dz * dz);
                if (len < 1e-7f) continue;
                segOk[k] = true;
                segNr[k] = dz / len;
                segNz[k] = -dr / len;
            }

            var smoothRing = new int[n];
            var ringNr = new float[n];
            var ringNz = new float[n];
            for (int i = 0; i < n; i++) smoothRing[i] = -1;

            for (int i = 0; i < n; i++)
            {
                if (!loop[i].Smooth) continue;
                int prev = closed ? (i - 1 + n) % n : i - 1;
                int next = i;
                bool hasPrev = prev >= 0 && prev < segments && segOk[prev];
                bool hasNext = next >= 0 && next < segments && segOk[next];
                if (!hasPrev || !hasNext) continue;
                float nr = segNr[prev] + segNr[next];
                float nz = segNz[prev] + segNz[next];
                float len = Mathf.Sqrt(nr * nr + nz * nz);
                if (len < 1e-6f) continue;
                ringNr[i] = nr / len;
                ringNz[i] = nz / len;
                smoothRing[i] = AddRing(g, f, loop[i].R, loop[i].Z, ringNr[i], ringNz[i], sides, loop[i].Z);
            }

            for (int k = 0; k < segments; k++)
            {
                if (!segOk[k]) continue;
                int k2 = (k + 1) % n;

                int ringA = smoothRing[k] >= 0
                    ? smoothRing[k]
                    : AddRing(g, f, loop[k].R, loop[k].Z, segNr[k], segNz[k], sides, loop[k].Z);
                int ringB = smoothRing[k2] >= 0
                    ? smoothRing[k2]
                    : AddRing(g, f, loop[k2].R, loop[k2].Z, segNr[k], segNz[k], sides, loop[k2].Z);

                for (int s = 0; s < sides; s++)
                {
                    int a0 = ringA + s;
                    int a1 = ringA + s + 1;
                    int b0 = ringB + s;
                    int b1 = ringB + s + 1;
                    g.Index(a0, a1, b1);
                    g.Index(a0, b1, b0);
                }
            }
        }

        /// <summary>Appends one ring of vertices and returns its first index.</summary>
        private static int AddRing(Group g, Frame f, float radius, float z, float nRadial, float nAxial,
            int sides, float vCoordinate)
        {
            int start = g.Verts.Count;
            for (int s = 0; s <= sides; s++)
            {
                float angle = (s / (float)sides) * Mathf.PI * 2f;
                g.Verts.Add(PointAt(f, radius, z, angle));
                g.Normals.Add(NormalAt(f, angle, nRadial, nAxial));
                g.Uvs.Add(new Vector2(s / (float)sides, vCoordinate));
            }
            return start;
        }

        /// <summary>Builds frames along a polyline, parallel-transported so a sweep never twists.</summary>
        private static Frame[] FramesAlong(Vector3[] path, Vector3 upSeed)
        {
            var frames = new Frame[path.Length];
            if (path.Length == 0) return frames;
            Vector3 tangent = path.Length > 1 ? path[1] - path[0] : Vector3.forward;
            frames[0] = MakeFrame(path[0], tangent, upSeed);
            for (int i = 1; i < path.Length; i++)
            {
                Vector3 dir = i + 1 < path.Length ? path[i + 1] - path[i] : path[i] - path[i - 1];
                if (dir.sqrMagnitude < 1e-9f) dir = frames[i - 1].T;
                Quaternion turn = Quaternion.FromToRotation(frames[i - 1].T, dir.normalized);
                frames[i] = MakeFrame(path[i], dir, turn * frames[i - 1].U);
            }
            return frames;
        }

        /// <summary>
        /// One wall of a swept tube. Normals are the exact radial of each ring, so a bend is
        /// smooth across every step instead of banded; the winding is reversed for an inner
        /// wall so the outside of a shell and its bore both face the right way.
        /// </summary>
        private static void SweepWall(Group g, Frame[] frames, float radius, float normalSign, int sides)
        {
            if (frames == null || frames.Length < 2) return;
            int stride = sides + 1;
            int start = g.Verts.Count;

            float travelled = 0f;
            var path = new Vector3[frames.Length];
            for (int i = 0; i < frames.Length; i++) path[i] = frames[i].P;

            for (int i = 0; i < frames.Length; i++)
            {
                if (i > 0) travelled += Vector3.Distance(path[i - 1], path[i]);
                AddRing(g, frames[i], radius, 0f, normalSign, 0f, sides, travelled);
            }

            for (int i = 0; i < frames.Length - 1; i++)
            {
                int ra = start + i * stride;
                int rb = start + (i + 1) * stride;
                for (int s = 0; s < sides; s++)
                {
                    int a0 = ra + s;
                    int a1 = ra + s + 1;
                    int b0 = rb + s;
                    int b1 = rb + s + 1;
                    if (normalSign >= 0f)
                    {
                        g.Index(a0, a1, b1);
                        g.Index(a0, b1, b0);
                    }
                    else
                    {
                        g.Index(a0, b1, a1);
                        g.Index(a0, b0, b1);
                    }
                }
            }

        }

        /// <summary>A solid barrel along a path: the pipe wall itself.</summary>
        private static void SweepBarrel(Group g, Vector3[] path, Vector3 upSeed, float radius, int sides)
            => SweepWall(g, FramesAlong(path, upSeed), radius, 1f, sides);

        /// <summary>
        /// A hollow sight-glass bay along a path: outer wall, inner bore wall. Both ends are
        /// buried in a PTFE seal or a flange plate, so no end cap is needed and none can be
        /// seen through.
        /// </summary>
        private static void SweepShell(Group g, Vector3[] path, Vector3 upSeed,
            float inner, float outer, int sides)
        {
            Frame[] frames = FramesAlong(path, upSeed);
            SweepWall(g, frames, outer, 1f, sides);
            SweepWall(g, frames, inner, -1f, sides);
        }

        // ── Hardware ─────────────────────────────────────────────────────────

        /// <summary>Flat disc facing +/- the frame axis, used to close a prism end.</summary>
        private static void CapDisc(Group g, Frame f, float radius, float z, float sign, int sides)
        {
            Vector3 n = f.T * sign;
            int centre = g.Verts.Count;
            g.Verts.Add(f.P + f.T * z);
            g.Normals.Add(n);
            g.Uvs.Add(new Vector2(0.5f, 0.5f));

            int first = g.Verts.Count;
            for (int s = 0; s <= sides; s++)
            {
                float angle = (s / (float)sides) * Mathf.PI * 2f;
                Vector3 radial = f.U * Mathf.Cos(angle) + f.V * Mathf.Sin(angle);
                g.Verts.Add(f.P + radial * radius + f.T * z);
                g.Normals.Add(n);
                g.Uvs.Add(new Vector2(0.5f + radial.x * 0.5f, 0.5f + radial.y * 0.5f));
            }

            for (int s = 0; s < sides; s++)
            {
                if (sign > 0f) g.Index(centre, first + s, first + s + 1);
                else g.Index(centre, first + s + 1, first + s);
            }
        }

        /// <summary>
        /// A hex prism with flat machined faces, sharp edges and closed ends: nut, bolt head,
        /// gland nut, stem nut. `acrossCorners` is the corner radius.
        /// </summary>
        private static void HexPrism(Group g, Frame f, float acrossCorners, float z0, float z1, bool caps = true)
        {
            const int flats = 6;
            for (int k = 0; k < flats; k++)
            {
                float a0 = (k / (float)flats) * Mathf.PI * 2f;
                float a1 = ((k + 1) / (float)flats) * Mathf.PI * 2f;
                float am = (a0 + a1) * 0.5f;
                Vector3 n = (f.U * Mathf.Cos(am) + f.V * Mathf.Sin(am)).normalized;
                int i0 = g.Verts.Count;
                g.Verts.Add(PointAt(f, acrossCorners, z0, a0)); g.Normals.Add(n); g.Uvs.Add(new Vector2(0f, z0));
                g.Verts.Add(PointAt(f, acrossCorners, z0, a1)); g.Normals.Add(n); g.Uvs.Add(new Vector2(1f, z0));
                g.Verts.Add(PointAt(f, acrossCorners, z1, a1)); g.Normals.Add(n); g.Uvs.Add(new Vector2(1f, z1));
                g.Verts.Add(PointAt(f, acrossCorners, z1, a0)); g.Normals.Add(n); g.Uvs.Add(new Vector2(0f, z1));
                g.Index(i0, i0 + 1, i0 + 2);
                g.Index(i0, i0 + 2, i0 + 3);
            }

            if (!caps) return;
            CapDisc(g, f, acrossCorners, z0, -1f, flats);
            CapDisc(g, f, acrossCorners, z1, 1f, flats);
        }

        /// <summary>Domed acorn cap: a hex shoulder topped by a smooth dome, seated on a nut.</summary>
        private static void AcornCap(Group g, Frame f, float radius, float z0, float z1)
        {
            // Seated a hair inside the nut under it: two discs in one plane would flicker.
            float seat = z0 - 0.0006f;
            float shoulder = seat + (z1 - seat) * 0.40f;
            // Closed solid: base disc, hex shoulder, then a smooth dome to a small top face.
            CapDisc(g, f, radius, seat, -1f, 18);
            HexPrism(g, f, radius, seat, shoulder, false);

            var dome = new[]
            {
                new Prof(radius, shoulder, false),
                new Prof(radius * 0.94f, shoulder + (z1 - shoulder) * 0.42f, true),
                new Prof(radius * 0.66f, shoulder + (z1 - shoulder) * 0.76f, true),
                new Prof(radius * 0.30f, z1, true)
            };
            LatheOpen(g, f, dome, 18);
            CapDisc(g, f, radius * 0.30f, z1, 1f, 18);
        }

        /// <summary>Flat washer pressed against a flange face.</summary>
        private static void Washer(Group g, Frame f, float inner, float outer, float z0, float z1)
        {
            var loop = new[]
            {
                new Prof(inner, z0, false),
                new Prof(outer, z0, false),
                new Prof(outer, z1, false),
                new Prof(inner, z1, false)
            };
            LatheClosed(g, f, loop, 18);
        }

        /// <summary>
        /// The threaded-hardware stack on a flange face: washer flush on the face, hex nut
        /// flush on the washer, acorn cap seated on the nut. Nothing extends in front of the
        /// port plane, and every piece is threaded onto a rod that is really there.
        /// </summary>
        private static void AddStudStack(Group g, Frame f, in Dims d, float z0)
        {
            Washer(g, f, d.Rod * 1.15f, d.Nut * 1.12f, z0, z0 + d.WasherT);
            HexPrism(g, f, d.Nut, z0 + d.WasherT, z0 + d.WasherT + d.NutH);
            AcornCap(g, f, d.Nut, z0 + d.WasherT + d.NutH, z0 + d.Hardware);
        }

        /// <summary>
        /// Tie-rods around a sight glass: continuous solid cylinders spanning both flanges along
        /// the bolt circle, with the full hardware stack seated on each flange face.
        /// </summary>
        private static void AddTieRods(Group trim, in Dims d, float length)
        {
            if (length <= d.FlangeThick * 2f + 1e-4f) return;

            for (int i = 0; i < d.Rods; i++)
            {
                float angle = (i / (float)d.Rods) * Mathf.PI * 2f;
                float cx = Mathf.Cos(angle) * d.Bolt;
                float cy = Mathf.Sin(angle) * d.Bolt;

                float zFrom = d.FlangeThick * 0.5f;
                float zTo = length - d.FlangeThick * 0.5f;
                var rodFrame = MakeFrame(new Vector3(cx, cy, zFrom), Vector3.forward, Vector3.up);
                var rod = new[]
                {
                    new Prof(d.Rod, 0f, true),
                    new Prof(d.Rod, zTo - zFrom, true)
                };
                LatheOpen(trim, rodFrame, rod, 10);

                AddStudStack(trim, MakeFrame(new Vector3(cx, cy, d.FlangeThick), Vector3.forward, Vector3.up), d, 0f);
                AddStudStack(trim, MakeFrame(new Vector3(cx, cy, length - d.FlangeThick), Vector3.back, Vector3.up), d, 0f);
            }
        }

        /// <summary>
        /// The studs of a mid-run bolted joint. Each stud passes through both plates and
        /// carries a washer, nut and cap on each face, so no hardware ever hangs on nothing.
        /// </summary>
        private static void AddJointStuds(Group trim, in Dims d, float z, float jointT)
        {
            for (int i = 0; i < d.Rods; i++)
            {
                float angle = (i / (float)d.Rods) * Mathf.PI * 2f;
                float cx = Mathf.Cos(angle) * d.Bolt;
                float cy = Mathf.Sin(angle) * d.Bolt;

                var studFrame = MakeFrame(new Vector3(cx, cy, z - jointT), Vector3.forward, Vector3.up);
                var stud = new[]
                {
                    new Prof(d.Rod, 0f, true),
                    new Prof(d.Rod, jointT * 2f, true)
                };
                LatheOpen(trim, studFrame, stud, 10);

                AddStudStack(trim, MakeFrame(new Vector3(cx, cy, z + jointT), Vector3.forward, Vector3.up), d, 0f);
                AddStudStack(trim, MakeFrame(new Vector3(cx, cy, z - jointT), Vector3.back, Vector3.up), d, 0f);
            }
        }

        // ── Instrument layout ────────────────────────────────────────────────

        /// <summary>
        /// Where a gauge's dial sits, in the same contract the geometry uses. Both the mesh
        /// builder and the runtime pointer head read this one struct, so the pointers can
        /// never be mounted anywhere the housing was not built.
        /// </summary>
        private struct GaugeLayout
        {
            public float BodyR;
            public float BodyFrom;
            public float BodyTo;
            public float NeckBase;
            public float NeckTop;
            public float HousingR;
            public float HousingH;
            public float Pocket;
            public float DialR;
            public float PivotY;
        }

        private static GaugeLayout GaugeFor(in Dims d)
        {
            float bodyR = d.Bore * 1.46f;
            float neckBase = bodyR * 0.62f;
            float neckLen = d.Bore * 0.714f;         // 0.082 m on a liquid main
            float housingH = d.Bore * 0.278f;        // 0.032 m
            // Recess depth: the printed face, the swinging pointer and the pane all have to
            // fit inside it, so a slim gas gauge gets a floor value rather than a scaled one.
            float pocket = Mathf.Max(d.Bore * 0.078f, 0.008f);
            return new GaugeLayout
            {
                BodyR = bodyR,
                BodyFrom = 0.300f,
                BodyTo = 0.700f,
                NeckBase = neckBase,
                NeckTop = neckBase + neckLen,
                // 1.47 x bore leaves a 30 mm machined rim on a liquid main: wide enough to
                // seat a cap screw with margin, which is exactly what "hardware stays inside
                // the rim" means when the rim is only 10 mm wider than the dial seat.
                HousingR = d.Bore * 1.47f,
                HousingH = housingH,
                Pocket = pocket,
                DialR = d.Bore * 1.10f,
                // Above the printed face, below the pane, so the pointers swing in the pocket.
                PivotY = neckBase + neckLen + housingH + 0.010f - pocket + 0.0025f
            };
        }

        /// <summary>
        /// Dial pivot, dial normal and the two pointer lengths for a service. False for a
        /// family the gauge is not built for, so a caller never mounts pointers on nothing.
        /// </summary>
        public static bool TryGetGaugeDial(PipeFamily family,
            out Vector3 pivot, out Vector3 normal, out float primaryLength, out float secondaryLength)
        {
            Dims d = DimsFor(family);
            GaugeLayout layout = GaugeFor(d);
            pivot = new Vector3(0f, layout.PivotY, 0.5f);
            normal = Vector3.up;
            primaryLength = layout.DialR * 0.86f;
            secondaryLength = layout.DialR * 0.54f;
            return true;
        }

        // ── Fittings ─────────────────────────────────────────────────────────

        /// <summary>
        /// One flange plate: a closed lathe solid with a recessed gasket seat in the port face,
        /// a chamfered outer rim, a machined rear face and a bore wall. The port face is the
        /// plane z = 0, so a mating flange lands flush on it and nothing sticks out of it.
        /// </summary>
        private static void AddFlange(Group trim, Group seal, Frame f, in Dims d,
            float bore, float thickness, bool gasket)
        {
            float c = d.Chamfer;
            // The plate's mouth is a clearance over the barrel it carries: matching the two
            // exactly would put a bore wall and a pipe wall in the same place and flicker.
            float mouth = bore * 1.02f;
            float face = Mathf.Max(d.FaceInner, mouth * 1.01f);
            float outer = d.PlateOuter;
            float hub = Mathf.Max(d.Hub, bore * 1.06f);

            var loop = new[]
            {
                new Prof(mouth, d.GaskT, false),
                new Prof(face, d.GaskT, false),
                new Prof(face, 0f, false),
                new Prof(outer - c, 0f, false),
                new Prof(outer, c, false),
                new Prof(outer, thickness - c, false),
                new Prof(outer - c, thickness, false),
                new Prof(hub, thickness, false),
                new Prof(mouth, thickness, false)
            };
            LatheClosed(trim, f, loop, d.Sides);

            if (!gasket) return;
            var ring = new[]
            {
                new Prof(mouth, 0f, false),
                new Prof(face, 0f, false),
                new Prof(face, d.GaskT, false),
                new Prof(mouth, d.GaskT, false)
            };
            LatheClosed(seal, f, ring, d.Sides);
        }

        /// <summary>
        /// The weld-neck collar behind a solid flange: a truncated cone that takes the plate
        /// down to the barrel, so the fitting reads as forged into the pipe rather than bolted
        /// onto it. Its ends are buried in the plate and the barrel, so it needs no caps.
        /// </summary>
        private static void AddWeldNeck(Group trim, Frame f, in Dims d, float bore, float from, float to)
        {
            if (to <= from + 1e-4f) return;
            var cone = new[]
            {
                new Prof(Mathf.Max(d.Hub, bore * 1.06f), from, true),
                new Prof(bore * 1.06f, to, true)
            };
            LatheOpen(trim, f, cone, d.Sides);
        }

        /// <summary>
        /// A collar or stiffening rib whose inner radius is exactly the surface under it, so it
        /// always hugs the barrel or the glass instead of hovering off it.
        /// </summary>
        private static void AddBarrelCollar(Group dst, Frame f, float underRadius, float halfWidth, float proud)
        {
            var loop = new[]
            {
                new Prof(underRadius, -halfWidth, false),
                new Prof(underRadius + proud, -halfWidth * 0.5f, false),
                new Prof(underRadius + proud, halfWidth * 0.5f, false),
                new Prof(underRadius, halfWidth, false)
            };
            LatheOpen(dst, f, loop, 26);
        }

        /// <summary>Service colour band: a thin ring that wraps the barrel or the glass mid-bay.</summary>
        private static void AddServiceBand(Group band, Frame f, float underRadius, float halfWidth)
            => AddBarrelCollar(band, f, underRadius, halfWidth, 0.006f);

        /// <summary>
        /// A bolted clamp at the root of a branch or a bend: a ring around the barrel with hex
        /// studs rooted in its own rim. Used wherever a tie-rod cannot run.
        /// </summary>
        private static void AddClampCollar(Group trim, Frame f, in Dims d, float underRadius)
        {
            float proud = Mathf.Max(0.006f, d.FlangeThick * 0.34f);
            AddBarrelCollar(trim, f, underRadius, d.FlangeThick * 0.34f, proud);

            float rim = underRadius + proud;
            int studs = d.Rods;
            for (int i = 0; i < studs; i++)
            {
                float angle = (i / (float)studs) * Mathf.PI * 2f;
                Vector3 radial = f.U * Mathf.Cos(angle) + f.V * Mathf.Sin(angle);
                // Rooted inside the rim: the head emerges from the metal, it never floats.
                Vector3 seat = f.P + radial * (rim - d.Nut * 0.30f);
                var studFrame = MakeFrame(seat, radial, f.T);
                HexPrism(trim, studFrame, d.Nut * 0.55f, 0f, d.NutH * 0.55f);
            }
        }

        // ── Variant builders ─────────────────────────────────────────────────

        /// <summary>
        /// A straight run of 1-5 m: an end flange at each port, a bolted joint at every whole
        /// metre, the barrel or sight glass between them, and tie-rods spanning the lot.
        /// </summary>
        private static void BuildStraightRun(Group body, Group trim, Group seal, Group band,
            in Dims d, float length, bool glass)
        {
            float t = d.FlangeThick;
            float jointT = t * 0.72f;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;
            int joints = Mathf.Max(0, Mathf.RoundToInt(length) - 1);

            AddFlange(trim, seal, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, true);
            AddFlange(trim, seal, MakeFrame(new Vector3(0f, 0f, length), Vector3.back, Vector3.up), d, bore, t, true);

            if (!glass)
            {
                AddWeldNeck(trim, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, t + 0.024f);
                AddWeldNeck(trim, MakeFrame(new Vector3(0f, 0f, length), Vector3.back, Vector3.up), d, bore, t, t + 0.024f);
                var barrelPath = new[]
                {
                    new Vector3(0f, 0f, t - 0.002f),
                    new Vector3(0f, 0f, length - t + 0.002f)
                };
                SweepBarrel(body, barrelPath, Vector3.up, d.Bore, d.Sides);
            }

            for (int j = 1; j <= joints; j++)
            {
                float z = j;
                var fwd = MakeFrame(new Vector3(0f, 0f, z), Vector3.forward, Vector3.up);
                var back = MakeFrame(new Vector3(0f, 0f, z), Vector3.back, Vector3.up);
                AddFlange(trim, seal, fwd, d, bore, jointT, true);
                AddFlange(trim, seal, back, d, bore, jointT, true);
                AddJointStuds(trim, d, z, jointT);
            }

            if (glass)
            {
                float zFrom = t;
                for (int bay = 0; bay <= joints; bay++)
                {
                    float zTo = bay < joints ? (bay + 1) - jointT : length - t;
                    AddGlassBay(body, seal, band, d, zFrom, zTo);
                    zFrom = bay < joints ? (bay + 1) + jointT : length - t;
                }
                AddTieRods(trim, d, length);
            }
            else
            {
                int bands = Mathf.Max(1, Mathf.RoundToInt(length));
                for (int b = 0; b < bands; b++)
                {
                    float z = b + 0.5f;
                    if (z <= t + 0.020f || z >= length - t - 0.020f) continue;
                    AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, z), Vector3.forward, Vector3.up),
                        d.Bore, 0.016f);
                }
            }
        }

        /// <summary>
        /// One sight-glass bay: the borosilicate tube plus a PTFE seal pressed into each end
        /// flange face. The tube ends 1 mm inside each seal, so the joint is watertight on
        /// screen as well as in the dimension table.
        /// </summary>
        private static void AddGlassBay(Group body, Group seal, Group band, in Dims d, float zFrom, float zTo)
        {
            float inner = d.GlassInner;
            float outer = d.GlassOuter;
            float t = d.SealT;
            if (zTo - zFrom <= 2f * t + 0.004f) return;

            var path = new[]
            {
                new Vector3(0f, 0f, zFrom + t - 0.001f),
                new Vector3(0f, 0f, zTo - t + 0.001f)
            };
            SweepShell(body, path, Vector3.up, inner, outer, d.Sides);

            var sealLoop = new[]
            {
                new Prof(inner, 0f, false),
                new Prof(d.PtfeOuter, 0f, false),
                new Prof(d.PtfeOuter, t, false),
                new Prof(inner, t, false)
            };
            LatheClosed(seal, MakeFrame(new Vector3(0f, 0f, zFrom), Vector3.forward, Vector3.up), sealLoop, d.Sides);
            LatheClosed(seal, MakeFrame(new Vector3(0f, 0f, zTo), Vector3.back, Vector3.up), sealLoop, d.Sides);

            float mid = (zFrom + zTo) * 0.5f;
            if (mid > zFrom + t + 0.020f && mid < zTo - t - 0.020f)
                AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, mid), Vector3.forward, Vector3.up),
                    outer, 0.012f);
        }

        /// <summary>
        /// A 90 degree bend: one continuous welded sweep around a true circular arc, with a
        /// flange at each port and a bolted clamp at each root. No ring crosses the bend and no
        /// strip is welded to its neighbour, so there is nothing to stripe or detach.
        /// </summary>
        private static void BuildElbow(Group body, Group trim, Group seal, Group band,
            in Dims d, Vector3 bendAxis, bool glass)
        {
            float t = d.FlangeThick;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;
            Vector3 exitPort = bendAxis * FittingReach + Vector3.forward * FittingReach;
            Vector3[] path = ElbowPath(bendAxis, t, d.Arcs);

            AddFlange(trim, seal, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, true);
            AddFlange(trim, seal, MakeFrame(exitPort, -bendAxis, Vector3.forward), d, bore, t, true);

            if (glass)
            {
                // One wall, not two. The borosilicate material is Cull Off and ZWrite Off, so a
                // single swept wall already reads as a clear tube from both sides; the second
                // (inner bore) wall added nothing a viewer could see and cost four blended
                // layers per pixel. On a straight bay those layers stay depth-ordered; around
                // an arc the fixed triangle order and the changing depth disagree, which is
                // what striped the bend bright/dark. The ends stay buried in the PTFE seals,
                // exactly as before, so nothing is left open.
                SweepWall(body, FramesAlong(path, Vector3.up), d.GlassOuter, 1f, d.Sides);
                AddGlassSeal(seal, d, Vector3.forward * t, Vector3.forward);
                AddGlassSeal(seal, d, exitPort - bendAxis * t, -bendAxis);
            }
            else
            {
                SweepBarrel(body, path, Vector3.up, d.Bore, d.Sides);
                AddWeldNeck(trim, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, t + 0.024f);
                AddWeldNeck(trim, MakeFrame(exitPort, -bendAxis, Vector3.forward), d, bore, t, t + 0.024f);
            }

            // Clamps that wrap the true tangent of the arc at each root.
            Frame[] frames = FramesAlong(path, Vector3.up);
            Frame startFrame = frames[0];
            Frame endFrame = frames[frames.Length - 1];
            float clampR = glass ? d.GlassOuter : d.Bore;
            AddClampCollar(trim, startFrame, d, clampR);
            AddClampCollar(trim, endFrame, d, clampR);

            int midIndex = frames.Length / 2;
            AddServiceBand(band, frames[midIndex], clampR, 0.010f);
        }

        private static void AddGlassSeal(Group seal, in Dims d, Vector3 origin, Vector3 inward)
        {
            var loop = new[]
            {
                new Prof(d.GlassInner, 0f, false),
                new Prof(d.PtfeOuter, 0f, false),
                new Prof(d.PtfeOuter, d.SealT, false),
                new Prof(d.GlassInner, d.SealT, false)
            };
            LatheClosed(seal, MakeFrame(origin, inward, Vector3.up), loop, d.Sides);
        }

        /// <summary>
        /// Tee or cross: a heavy hub with a chamfered boss, one nozzle per port, a bolted clamp
        /// and a cast gusset at every branch root.
        /// </summary>
        private static void BuildJunction(Group body, Group trim, Group seal, Group band,
            in Dims d, bool fourWay, bool glass)
        {
            float t = d.FlangeThick;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;
            Vector3 hub = new Vector3(0f, 0f, 0.5f);
            float bossR = bore * 1.34f;

            var legs = new List<Vector3>(4)
            {
                Vector3.zero,
                Vector3.forward,
                hub + Vector3.right * FittingReach
            };
            if (fourWay) legs.Add(hub + Vector3.left * FittingReach);

            // Nozzles: from the hub out to each port.
            for (int i = 0; i < legs.Count; i++)
            {
                Vector3 target = legs[i];
                float span = (target - hub).magnitude;
                if (span < 1e-4f) continue;
                Vector3 inward = (hub - target) / span;

                SweepBarrel(body, new[] { hub, target }, Vector3.up, bore, d.Sides);
                AddFlange(trim, seal, MakeFrame(target, inward, Vector3.up), d, bore, t, true);
                AddClampCollar(trim, MakeFrame(target + inward * (t + 0.034f), inward, Vector3.up), d, bore);
                if (glass) AddGlassSeal(seal, d, target + inward * t, inward);
            }

            // Hub boss along the through axis.
            var boss = new[]
            {
                new Prof(bore * 1.02f, -0.150f, false),
                new Prof(bossR - 0.010f, -0.138f, true),
                new Prof(bossR, -0.124f, true),
                new Prof(bossR, 0.124f, true),
                new Prof(bossR - 0.010f, 0.138f, true),
                new Prof(bore * 1.02f, 0.150f, false)
            };
            LatheOpen(trim, MakeFrame(hub, Vector3.forward, Vector3.up), boss, d.Sides);

            // Cast gussets at the crotches between the through run and the branch.
            for (int s = -1; s <= 1; s += 2)
            {
                Vector3 start = hub + Vector3.forward * (bossR * 0.55f * s);
                Vector3 end = hub + Vector3.right * (bore * 1.55f) + Vector3.forward * (bossR * 0.30f * s);
                SweepBarrel(trim, new[] { start, end }, Vector3.up, Mathf.Max(0.006f, bore * 0.10f), 8);
                if (!fourWay) continue;
                Vector3 left = hub + Vector3.left * (bore * 1.55f) + Vector3.forward * (bossR * 0.30f * s);
                SweepBarrel(trim, new[] { start, left }, Vector3.up, Mathf.Max(0.006f, bore * 0.10f), 8);
            }

            AddServiceBand(band, MakeFrame(hub, Vector3.forward, Vector3.up), bossR, 0.014f);
        }

        /// <summary>
        /// Blind termination: a barrel stub, a thick bolted blind flange and a domed cap, with a
        /// ring of hex bolts seated on the blind face.
        /// </summary>
        private static void BuildEndCap(Group body, Group trim, Group seal, Group band,
            in Dims d, bool glass)
        {
            float t = d.FlangeThick;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;
            const float stub = 0.130f;
            float plateT = t * 1.55f;
            float plateZ = stub + plateT;

            SweepBarrel(body, new[] { Vector3.zero, new Vector3(0f, 0f, stub + 0.004f) }, Vector3.up,
                glass ? d.GlassOuter : d.Bore, d.Sides);

            AddFlange(trim, seal, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, true);
            if (glass) AddGlassSeal(seal, d, Vector3.forward * t, Vector3.forward);

            var plateFrame = MakeFrame(new Vector3(0f, 0f, stub), Vector3.forward, Vector3.up);
            float outer = d.PlateOuter;
            var plate = new[]
            {
                new Prof(bore, 0f, false),
                new Prof(outer, 0f, false),
                new Prof(outer, plateT - d.Chamfer, false),
                new Prof(outer - d.Chamfer, plateT, false),
                new Prof(bore, plateT, false)
            };
            LatheClosed(trim, plateFrame, plate, d.Sides);

            var domeFrame = MakeFrame(new Vector3(0f, 0f, plateZ), Vector3.forward, Vector3.up);
            AcornCap(trim, domeFrame, outer * 0.40f, 0f, 0.054f);

            int bolts = d.Rods;
            for (int i = 0; i < bolts; i++)
            {
                float angle = (i / (float)bolts) * Mathf.PI * 2f;
                float ring = d.Bolt * 0.60f;
                Vector3 seat = new Vector3(Mathf.Cos(angle) * ring, Mathf.Sin(angle) * ring, plateZ);
                var boltFrame = MakeFrame(seat, Vector3.forward, Vector3.up);
                HexPrism(trim, boltFrame, d.Nut * 0.80f, 0f, d.NutH * 0.60f);
                AcornCap(trim, boltFrame, d.Nut * 0.80f, d.NutH * 0.60f, d.NutH * 0.60f + d.CapH * 0.50f);
            }

            AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, stub * 0.5f), Vector3.forward, Vector3.up),
                glass ? d.GlassOuter : d.Bore, 0.014f);
        }

        /// <summary>
        /// Inline gate valve: a heavy flanged spool with a raised ribbed bonnet neck, a bolted
        /// bonnet flange, a machined stem, a gland packing nut and a spoked handwheel. On a
        /// sight-glass line the spool wall is the window, so the fitting reads as a valve
        /// instead of a straight pipe with a band on it.
        /// </summary>
        private static void BuildValveCoupler(Group body, Group trim, Group seal, Group band,
            in Dims d, bool glass)
        {
            float t = d.FlangeThick;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;
            float bodyR = bore * 1.46f;
            const float bodyFrom = 0.300f;
            const float bodyTo = 0.700f;
            float bodyLen = bodyTo - bodyFrom;

            if (glass)
            {
                var path = new[] { new Vector3(0f, 0f, t), new Vector3(0f, 0f, 1f - t) };
                SweepShell(body, path, Vector3.up, d.GlassInner, d.GlassOuter, d.Sides);
                AddGlassSeal(seal, d, Vector3.forward * t, Vector3.forward);
                AddGlassSeal(seal, d, Vector3.forward * (1f - t), Vector3.back);
            }
            else
            {
                SweepBarrel(body, new[] { Vector3.zero, Vector3.forward }, Vector3.up, d.Bore, d.Sides);
            }

            AddFlange(trim, seal, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, true);
            AddFlange(trim, seal, MakeFrame(Vector3.forward, Vector3.back, Vector3.up), d, bore, t, true);

            // Valve body: a heavy spool with machined shoulders.
            var bodyLoop = new[]
            {
                new Prof(bore * 1.04f, 0f, false),
                new Prof(bodyR - 0.012f, 0.016f, true),
                new Prof(bodyR, 0.036f, true),
                new Prof(bodyR, bodyLen - 0.036f, true),
                new Prof(bodyR - 0.012f, bodyLen - 0.016f, true),
                new Prof(bore * 1.04f, bodyLen, false)
            };
            LatheOpen(trim, MakeFrame(new Vector3(0f, 0f, bodyFrom), Vector3.forward, Vector3.up),
                bodyLoop, d.Sides);

            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, 0f, bodyFrom + 0.024f), Vector3.forward, Vector3.up),
                bodyR, 0.008f, 0.007f);
            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, 0f, bodyTo - 0.024f), Vector3.forward, Vector3.up),
                bodyR, 0.008f, 0.007f);

            // Bonnet neck rising from the body.
            float neckBase = bodyR * 0.62f;
            float neckLen = 0.078f;
            var neckLoop = new[]
            {
                new Prof(bore * 0.46f, 0f, true),
                new Prof(bore * 0.34f, 0.012f, true),
                new Prof(bore * 0.34f, neckLen, true)
            };
            LatheOpen(trim, MakeFrame(new Vector3(0f, neckBase, 0.5f), Vector3.up, Vector3.forward),
                neckLoop, 20);
            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, neckBase + 0.014f, 0.5f), Vector3.up, Vector3.forward),
                bore * 0.40f, 0.008f, 0.006f);

            // Bolted bonnet flange.
            float bonnetY = neckBase + neckLen;
            float bonnetR = bore * 0.90f;
            var bonnetFrame = MakeFrame(new Vector3(0f, bonnetY, 0.5f), Vector3.up, Vector3.forward);
            var bonnetLoop = new[]
            {
                new Prof(bore * 0.36f, 0f, false),
                new Prof(bonnetR, 0f, false),
                new Prof(bonnetR, 0.024f, false),
                new Prof(bonnetR - 0.006f, 0.030f, false),
                new Prof(bore * 0.36f, 0.030f, false)
            };
            LatheClosed(trim, bonnetFrame, bonnetLoop, 22);

            for (int i = 0; i < 4; i++)
            {
                float angle = (i / 4f) * Mathf.PI * 2f + Mathf.PI * 0.25f;
                Vector3 radial = bonnetFrame.U * Mathf.Cos(angle) + bonnetFrame.V * Mathf.Sin(angle);
                Vector3 seat = bonnetFrame.P + radial * (bonnetR * 0.62f);
                HexPrism(trim, MakeFrame(seat, Vector3.up, radial), d.Nut * 0.58f, 0.030f, 0.030f + d.NutH * 0.7f);
            }

            // Stem, gland packing nut and handwheel.
            float stemBase = bonnetY + 0.030f;
            float stemLen = 0.110f;
            var stemLoop = new[]
            {
                new Prof(bore * 0.12f, 0f, true),
                new Prof(bore * 0.12f, stemLen, true)
            };
            LatheOpen(trim, MakeFrame(new Vector3(0f, stemBase, 0.5f), Vector3.up, Vector3.forward), stemLoop, 12);

            HexPrism(trim, MakeFrame(new Vector3(0f, stemBase + 0.016f, 0.5f), Vector3.up, Vector3.forward),
                bore * 0.40f, 0f, 0.028f);

            float wheelY = stemBase + stemLen;
            var wheelFrame = MakeFrame(new Vector3(0f, wheelY, 0.5f), Vector3.up, Vector3.forward);
            float rimR = bore * 1.02f;
            float rimTube = Mathf.Max(0.007f, bore * 0.075f);

            var rimLoop = new[]
            {
                new Prof(rimR - rimTube, -rimTube * 0.75f, true),
                new Prof(rimR + rimTube, -rimTube * 0.75f, true),
                new Prof(rimR + rimTube, rimTube * 0.75f, true),
                new Prof(rimR - rimTube, rimTube * 0.75f, true)
            };
            LatheClosed(trim, wheelFrame, rimLoop, 26);

            var hubLoop = new[]
            {
                new Prof(bore * 0.24f, 0f, true),
                new Prof(bore * 0.24f, 0.026f, true)
            };
            LatheOpen(trim, MakeFrame(new Vector3(0f, wheelY - 0.010f, 0.5f), Vector3.up, Vector3.forward), hubLoop, 14);

            int spokes = 5;
            for (int i = 0; i < spokes; i++)
            {
                float angle = (i / (float)spokes) * Mathf.PI * 2f;
                Vector3 dir = wheelFrame.U * Mathf.Cos(angle) + wheelFrame.V * Mathf.Sin(angle);
                Vector3 a = new Vector3(0f, wheelY, 0.5f) + dir * (bore * 0.22f);
                Vector3 b = new Vector3(0f, wheelY, 0.5f) + dir * (rimR - rimTube * 0.5f);
                SweepBarrel(trim, new[] { a, b }, wheelFrame.T, rimTube * 0.55f, 8);
            }

            HexPrism(trim, MakeFrame(new Vector3(0f, wheelY + 0.024f, 0.5f), Vector3.up, Vector3.forward),
                bore * 0.20f, 0f, d.NutH * 0.8f);

            AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, bodyFrom + 0.010f), Vector3.forward, Vector3.up),
                bodyR, 0.010f);
            AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, bodyTo - 0.010f), Vector3.forward, Vector3.up),
                bodyR, 0.010f);
        }

        /// <summary>
        /// Inline flow and pressure gauge. A heavy flanged spool that welds into a run like
        /// the valve does, a machined manifold neck rising square off it, and a cast dial
        /// housing on top with a recessed printed face, a protective pane and six seated
        /// cap screws. The pointers are NOT geometry here: they are runtime children, because
        /// a needle has to turn and this mesh is shared by every gauge in the world.
        /// </summary>
        private static void BuildGauge(Group body, Group trim, Group seal, Group band, Group dial, Group lens,
            in Dims d, bool glass)
        {
            GaugeLayout g = GaugeFor(d);
            float t = d.FlangeThick;
            float bore = glass ? d.GlassInner * 1.02f : d.Bore;

            // 1. The run itself, flange to flange, exactly like every other fitting.
            if (glass)
            {
                var path = new[] { new Vector3(0f, 0f, t), new Vector3(0f, 0f, 1f - t) };
                SweepShell(body, path, Vector3.up, d.GlassInner, d.GlassOuter, d.Sides);
                AddGlassSeal(seal, d, Vector3.forward * t, Vector3.forward);
                AddGlassSeal(seal, d, Vector3.forward * (1f - t), Vector3.back);
            }
            else
            {
                SweepBarrel(body, new[] { Vector3.zero, Vector3.forward }, Vector3.up, d.Bore, d.Sides);
            }
            AddFlange(trim, seal, MakeFrame(Vector3.zero, Vector3.forward, Vector3.up), d, bore, t, true);
            AddFlange(trim, seal, MakeFrame(Vector3.forward, Vector3.back, Vector3.up), d, bore, t, true);

            // 2. Heavy instrument spool with machined shoulders, closed around the barrel.
            var spoolFrame = MakeFrame(new Vector3(0f, 0f, g.BodyFrom), Vector3.forward, Vector3.up);
            float spoolLen = g.BodyTo - g.BodyFrom;
            var spool = new[]
            {
                new Prof(bore * 1.04f, 0f, false),
                new Prof(g.BodyR - 0.014f, 0.016f, true),
                new Prof(g.BodyR, 0.036f, true),
                new Prof(g.BodyR, spoolLen - 0.036f, true),
                new Prof(g.BodyR - 0.014f, spoolLen - 0.016f, true),
                new Prof(bore * 1.04f, spoolLen, false)
            };
            LatheClosed(trim, spoolFrame, spool, d.Sides);

            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, 0f, g.BodyFrom + 0.052f), Vector3.forward, Vector3.up),
                g.BodyR, 0.009f, 0.006f);
            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, 0f, g.BodyTo - 0.052f), Vector3.forward, Vector3.up),
                g.BodyR, 0.009f, 0.006f);
            AddServiceBand(band, MakeFrame(new Vector3(0f, 0f, 0.5f), Vector3.forward, Vector3.up),
                g.BodyR, 0.012f);

            // 3. Manifold neck: rooted inside the spool, flared into the housing base.
            var neckFrame = MakeFrame(new Vector3(0f, g.NeckBase, 0.5f), Vector3.up, Vector3.forward);
            float neckLen = g.NeckTop - g.NeckBase;
            var neck = new[]
            {
                new Prof(bore * 0.54f, -0.024f, false),
                new Prof(bore * 0.46f, 0f, true),
                new Prof(bore * 0.40f, 0.014f, true),
                new Prof(bore * 0.40f, neckLen - 0.012f, true),
                new Prof(bore * 0.54f, neckLen, false)
            };
            LatheOpen(trim, neckFrame, neck, 20);
            AddBarrelCollar(trim, MakeFrame(new Vector3(0f, g.NeckBase + 0.016f, 0.5f), Vector3.up, Vector3.forward),
                bore * 0.44f, 0.007f, 0.005f);

            // 4. Cast dial housing: a closed cup, chamfered bezel rim, recessed dial seat.
            var housingFrame = MakeFrame(new Vector3(0f, g.NeckTop, 0.5f), Vector3.up, Vector3.forward);
            float h = g.HousingH;
            float rimTop = h + 0.010f;
            float seat = g.DialR * 1.10f;
            float pocketFloor = rimTop - g.Pocket;
            var housing = new[]
            {
                new Prof(bore * 0.54f, 0f, false),
                new Prof(g.HousingR * 0.92f, 0f, false),
                new Prof(g.HousingR, 0.012f, true),
                new Prof(g.HousingR, h, true),
                new Prof(g.HousingR - 0.010f, rimTop, false),
                new Prof(seat, rimTop, false),
                new Prof(seat, pocketFloor, false),
                new Prof(bore * 0.54f, pocketFloor, false)
            };
            LatheClosed(trim, housingFrame, housing, d.Sides);

            // 5. Six cap screws seated inside the rim, sunk 2.5 mm so the head never shares a
            //    plane with the rim face and the whole head stays within the machined edge.
            float screwRing = g.HousingR - d.Nut * 0.60f;
            const float screwSink = 0.0025f;
            for (int i = 0; i < 6; i++)
            {
                float angle = (i / 6f) * Mathf.PI * 2f + Mathf.PI / 6f;
                Vector3 radial = housingFrame.U * Mathf.Cos(angle) + housingFrame.V * Mathf.Sin(angle);
                Vector3 seatPoint = housingFrame.P + radial * screwRing;
                HexPrism(trim, MakeFrame(seatPoint, Vector3.up, radial),
                    d.Nut * 0.52f, rimTop - screwSink, rimTop + d.NutH * 0.52f);
            }

            // 6. Printed face, then the pane over it. The face sits on the pocket floor and
            //    the pane sits inside the recess, so neither can poke through the rim.
            AddDialFace(dial, housingFrame, g.DialR,
                MakeFrame(new Vector3(0f, g.NeckTop + pocketFloor + 0.0015f, 0.5f), Vector3.up, Vector3.forward),
                d.Sides);
            AddLensDisc(lens, housingFrame, g.DialR * 1.02f,
                pocketFloor + 0.0035f, pocketFloor + 0.0065f, d.Sides);
        }

        /// <summary>
        /// Flat printed face with a radial UV, so the dial ground maps exactly once across the
        /// disc. Normals come from the frame's own axis, never from a triangle cross product.
        /// </summary>
        private static void AddDialFace(Group dst, Frame faceFrame, float radius, Frame discFrame, int sides)
        {
            int centre = dst.Verts.Count;
            dst.Verts.Add(discFrame.P);
            dst.Normals.Add(faceFrame.T);
            dst.Uvs.Add(new Vector2(0.5f, 0.5f));

            for (int i = 0; i <= sides; i++)
            {
                float angle = (i / (float)sides) * Mathf.PI * 2f;
                float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                dst.Verts.Add(discFrame.P + (discFrame.U * cos + discFrame.V * sin) * radius);
                dst.Normals.Add(faceFrame.T);
                dst.Uvs.Add(new Vector2(0.5f + cos * 0.5f, 0.5f + sin * 0.5f));
            }

            for (int i = 0; i < sides; i++)
            {
                dst.Index(centre, centre + 1 + i, centre + 2 + i);
            }
        }

        /// <summary>
        /// Thin closed pane: a face looking out of the dial, a face looking in, and a rim.
        /// Transparent, but still a solid, so it reads as glass in a bezel rather than a decal.
        /// </summary>
        private static void AddLensDisc(Group dst, Frame frame, float radius, float z0, float z1, int sides)
        {
            Frame bottom = frame;
            bottom.P = frame.P + frame.T * z0;
            Frame top = frame;
            top.P = frame.P + frame.T * z1;

            int bottomCentre = dst.Verts.Count;
            dst.Verts.Add(bottom.P);
            dst.Normals.Add(-frame.T);
            dst.Uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i <= sides; i++)
            {
                float angle = (i / (float)sides) * Mathf.PI * 2f;
                Vector3 p = bottom.P + (bottom.U * Mathf.Cos(angle) + bottom.V * Mathf.Sin(angle)) * radius;
                dst.Verts.Add(p);
                dst.Normals.Add(-frame.T);
                dst.Uvs.Add(new Vector2(0.5f + Mathf.Cos(angle) * 0.5f, 0.5f + Mathf.Sin(angle) * 0.5f));
            }
            for (int i = 0; i < sides; i++)
                dst.Index(bottomCentre, bottomCentre + 2 + i, bottomCentre + 1 + i);

            int topCentre = dst.Verts.Count;
            dst.Verts.Add(top.P);
            dst.Normals.Add(frame.T);
            dst.Uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i <= sides; i++)
            {
                float angle = (i / (float)sides) * Mathf.PI * 2f;
                Vector3 p = top.P + (top.U * Mathf.Cos(angle) + top.V * Mathf.Sin(angle)) * radius;
                dst.Verts.Add(p);
                dst.Normals.Add(frame.T);
                dst.Uvs.Add(new Vector2(0.5f + Mathf.Cos(angle) * 0.5f, 0.5f + Mathf.Sin(angle) * 0.5f));
            }
            for (int i = 0; i < sides; i++)
                dst.Index(topCentre, topCentre + 1 + i, topCentre + 2 + i);

            // Rim: side wall between the two rings, normals radial.
            int rimBase = dst.Verts.Count;
            for (int i = 0; i <= sides; i++)
            {
                float angle = (i / (float)sides) * Mathf.PI * 2f;
                Vector3 radial = bottom.U * Mathf.Cos(angle) + bottom.V * Mathf.Sin(angle);
                dst.Verts.Add(bottom.P + radial * radius);
                dst.Normals.Add(radial);
                dst.Uvs.Add(new Vector2(i / (float)sides, 0f));
                dst.Verts.Add(top.P + radial * radius);
                dst.Normals.Add(radial);
                dst.Uvs.Add(new Vector2(i / (float)sides, 1f));
            }
            for (int i = 0; i < sides; i++)
            {
                int a = rimBase + i * 2;
                dst.Index(a, a + 1, a + 3);
                dst.Index(a, a + 3, a + 2);
            }
        }

        // ── Mesh assembly ────────────────────────────────────────────────────

        /// <summary>
        /// Builds the four-submesh pipe mesh. Destroy the returned mesh when the pipe goes
        /// away; the materials that go with it are cached and shared.
        /// </summary>
        public static Mesh BuildMesh(LiquidPipeVariant variant, int straightLength = 1,
            float pipeRadius = PipeRadius, List<Vector3> machineTargetsLocal = null,
            bool glass = false)
        {
            var body = new Group();
            var trim = new Group();
            var seal = new Group();
            var band = new Group();
            var dial = new Group();
            var lens = new Group();

            Dims d = DimsForRadius(pipeRadius);
            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    BuildStraightRun(body, trim, seal, band, d, length, glass);
                    break;
                case LiquidPipeVariant.ElbowRight:
                    BuildElbow(body, trim, seal, band, d, Vector3.right, glass);
                    break;
                case LiquidPipeVariant.ElbowUp:
                    BuildElbow(body, trim, seal, band, d, Vector3.up, glass);
                    break;
                case LiquidPipeVariant.Tee:
                    BuildJunction(body, trim, seal, band, d, false, glass);
                    break;
                case LiquidPipeVariant.Cross:
                    BuildJunction(body, trim, seal, band, d, true, glass);
                    break;
                case LiquidPipeVariant.EndCap:
                    BuildEndCap(body, trim, seal, band, d, glass);
                    break;
                case LiquidPipeVariant.ValveCoupler:
                    BuildValveCoupler(body, trim, seal, band, d, glass);
                    break;
                case LiquidPipeVariant.FlowGauge:
                    BuildGauge(body, trim, seal, band, dial, lens, d, glass);
                    break;
            }

            var verts = new List<Vector3>(body.Verts.Count + trim.Verts.Count + seal.Verts.Count + band.Verts.Count);
            var normals = new List<Vector3>(verts.Capacity);
            var uvs = new List<Vector2>(verts.Capacity);
            var sub0 = new List<int>();
            var sub1 = new List<int>();
            var sub2 = new List<int>();
            var sub3 = new List<int>();
            var sub4 = new List<int>();
            var sub5 = new List<int>();

            body.MergeInto(verts, normals, uvs, sub0);
            trim.MergeInto(verts, normals, uvs, sub1);
            seal.MergeInto(verts, normals, uvs, sub2);
            band.MergeInto(verts, normals, uvs, sub3);
            dial.MergeInto(verts, normals, uvs, sub4);
            lens.MergeInto(verts, normals, uvs, sub5);

            // Only a gauge carries the printed face and the pane, so only a gauge pays for the
            // two extra submeshes. Every other fitting stays a four-submesh draw.
            bool instrument = variant == LiquidPipeVariant.FlowGauge;
            int slots = instrument ? GaugeSubmeshCount : SubmeshCount;

            var mesh = new Mesh { name = "LiquidPipe", hideFlags = HideFlags.HideAndDontSave };
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.subMeshCount = slots;
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(sub0, ShellSubmesh, false);
            mesh.SetTriangles(sub1, TrimSubmesh, false);
            mesh.SetTriangles(sub2, GasketSubmesh, false);
            mesh.SetTriangles(sub3, BandSubmesh, false);
            if (instrument)
            {
                mesh.SetTriangles(sub4, DialSubmesh, false);
                mesh.SetTriangles(sub5, LensSubmesh, false);
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Cargo core: a tube along the centreline, no trim, V running the whole run.</summary>
        public static Mesh BuildCoreMesh(LiquidPipeVariant variant, int straightLength, float coreRadius,
            PipeFamily family)
        {
            var g = new Group();
            float length = LiquidPipeDefinition.StraightLengthFor(straightLength);
            // The column follows the SHELL's own bend geometry, never a tier guessed from the
            // cargo radius: a liquid sight glass core is 0.076 m, which fell under the gas
            // threshold, took the gas flange thickness and the gas arc, and so ran up to 34 mm
            // off the shell centreline inside every bend instead of concentric with the bore.
            Dims d = DimsFor(family);
            float t = d.FlangeThick;

            switch (variant)
            {
                case LiquidPipeVariant.Straight:
                    CoreTube(g, new[] { Vector3.zero, new Vector3(0f, 0f, length) }, coreRadius);
                    break;

                case LiquidPipeVariant.ElbowRight:
                case LiquidPipeVariant.ElbowUp:
                {
                    // Runs port to port through the flange bores, so the column is continuous
                    // from bore to bore with no gap at the bend.
                    Vector3 axis = variant == LiquidPipeVariant.ElbowUp ? Vector3.up : Vector3.right;
                    Vector3 exit = axis * FittingReach + Vector3.forward * FittingReach;
                    Vector3[] arc = ElbowPath(axis, t, d.Arcs);
                    var path = new Vector3[arc.Length + 2];
                    path[0] = Vector3.zero;
                    for (int i = 0; i < arc.Length; i++) path[i + 1] = arc[i];
                    path[path.Length - 1] = exit;
                    CoreTube(g, path, coreRadius);
                    break;
                }

                case LiquidPipeVariant.Tee:
                case LiquidPipeVariant.Cross:
                {
                    Vector3 hub = new Vector3(0f, 0f, 0.5f);
                    CoreTube(g, new[] { Vector3.zero, hub }, coreRadius);
                    CoreTube(g, new[] { hub, Vector3.forward }, coreRadius);
                    CoreTube(g, new[] { hub, hub + Vector3.right * FittingReach }, coreRadius);
                    if (variant == LiquidPipeVariant.Cross)
                        CoreTube(g, new[] { hub, hub + Vector3.left * FittingReach }, coreRadius);
                    break;
                }

                case LiquidPipeVariant.EndCap:
                    CoreTube(g, new[] { Vector3.zero, new Vector3(0f, 0f, 0.128f) }, coreRadius);
                    break;

                case LiquidPipeVariant.ValveCoupler:
                case LiquidPipeVariant.FlowGauge:
                    CoreTube(g, new[] { Vector3.zero, Vector3.forward }, coreRadius);
                    break;
            }

            var mesh = new Mesh { name = "LiquidPipeCore", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(g.Verts);
            mesh.SetNormals(g.Normals);
            mesh.SetUVs(0, g.Uvs);
            mesh.SetTriangles(g.Indices, 0, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>A cargo tube along a path, with V running the whole length for the scroll.</summary>
        private static void CoreTube(Group g, Vector3[] path, float radius)
        {
            Frame[] frames = FramesAlong(path, Vector3.up);
            if (frames.Length < 2) return;
            const int sides = 16;
            SweepWall(g, frames, radius, 1f, sides);
        }

        // ── Buffers ──────────────────────────────────────────────────────────

        /// <summary>One material group. Lives for the duration of a single build.</summary>
        private sealed class Group
        {
            public readonly List<Vector3> Verts = new List<Vector3>(1024);
            public readonly List<Vector3> Normals = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Indices = new List<int>(2048);

            public void Index(int a, int b, int c)
            {
                Indices.Add(a);
                Indices.Add(b);
                Indices.Add(c);
            }

            /// <summary>Folds this group into a shared vertex stream, offsetting its indices.</summary>
            public void MergeInto(List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<int> dst)
            {
                int offset = verts.Count;
                verts.AddRange(Verts);
                normals.AddRange(Normals);
                uvs.AddRange(Uvs);
                for (int i = 0; i < Indices.Count; i++) dst.Add(Indices[i] + offset);
            }
        }
    }
}
