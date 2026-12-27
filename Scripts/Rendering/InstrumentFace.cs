// Assets/Scripts/VoxelEngine/Rendering/InstrumentFace.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║          THE ONE DIAL FACE OWNER (21.4.0)                        ║
// ║                                                                  ║
// ║  A flow gauge and an energy wattmeter are the same instrument in  ║
// ║  two housings: a printed ground, a scale that means something,    ║
// ║  and a needle that swings. So the printed ground, the needle and  ║
// ║  the lens are built once here and shared by both - no per-pipe    ║
// ║  material, no per-pipe texture, and no second art path.           ║
// ║                                                                  ║
// ║  Every ground is drawn procedurally at 256 px from the SAME       ║
// ║  full-scale ranges the needle is normalised against, so a printed ║
// ║  number on the face can never disagree with the pointer.          ║
// ║  Nothing here runs on a frame: the textures are built on first    ║
// ║  request and dropped on SubsystemRegistration.                    ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VoxelEngine.Rendering
{
    /// <summary>Lamp state of an energy meter's status pip.</summary>
    public enum MeterLamp
    {
        Slate = 0,     // idle, no bus
        Emerald = 1,   // live and inside rating
        Amber = 2      // overload
    }

    /// <summary>
    /// Shared instrument art: dial grounds, the needle, the lens and the status lamp.
    /// One cache, one lifetime, cleared with every other static render cache.
    /// </summary>
    public static class InstrumentFace
    {
        // ── Full-scale ranges ────────────────────────────────────────────────
        // The needle is normalised against these and the printed numbers on each
        // ground are generated from these, so the two cannot drift apart.

        /// <summary>Liquid lines run at a few metres of head, so the dial is 0-2 bar.</summary>
        public const float LiquidPressureFullScale = 2f;

        /// <summary>Gas is stored as compressed volume, so the dial is 0-100 bar.</summary>
        public const float GasPressureFullScale = 100f;

        public const float LiquidFlowFullScale = 120f;
        public const float GasFlowFullScale = 60f;
        public const float VoltFullScale = 1000f;

        /// <summary>Wattage dial is read as a percentage of the conduit's own rating.</summary>
        public const float WattFullScalePercent = 100f;

        public static float PressureFullScale(bool gas) => gas ? GasPressureFullScale : LiquidPressureFullScale;
        public static float FlowFullScale(bool gas) => gas ? GasFlowFullScale : LiquidFlowFullScale;

        // The sweep every dial and needle shares: lower left to lower right, 270 degrees.
        public const float SweepMinDegrees = 225f;
        public const float SweepMaxDegrees = -45f;

        /// <summary>Pointer angle for a 0..1 reading, measured counter-clockwise from +X.</summary>
        public static float AngleFor(float t01)
            => Mathf.Lerp(SweepMinDegrees, SweepMaxDegrees, Mathf.Clamp01(t01));

        // ── Palette ─────────────────────────────────────────────────────────

        private static readonly Color FaceDark = new Color(0.055f, 0.058f, 0.065f);
        private static readonly Color FaceRim = new Color(0.13f, 0.135f, 0.15f);
        private static readonly Color InkBright = new Color(0.90f, 0.92f, 0.94f);
        private static readonly Color InkDim = new Color(0.62f, 0.65f, 0.68f);
        private static readonly Color ZoneGreen = new Color(0.24f, 0.66f, 0.36f);
        private static readonly Color ZoneAmber = new Color(0.86f, 0.62f, 0.16f);
        private static readonly Color ZoneRed = new Color(0.78f, 0.22f, 0.18f);

        // ── Caches ──────────────────────────────────────────────────────────

        private static readonly Dictionary<int, Texture2D> s_textures = new Dictionary<int, Texture2D>(8);
        private static readonly Dictionary<int, Material> s_materials = new Dictionary<int, Material>(12);
        private static Mesh s_needleMesh;
        private static Shader s_litShader;

        private const int TexLiquidDial = 0;
        private const int TexGasDial = 1;
        private const int TexVoltDial = 2;
        private const int TexWattDial = 3;

        private const int MatLiquidDial = 100;
        private const int MatGasDial = 101;
        private const int MatVoltDial = 102;
        private const int MatWattDial = 103;
        private const int MatNeedleWhite = 110;
        private const int MatNeedleAmber = 111;
        private const int MatLens = 112;
        private const int MatLampSlate = 120;
        private const int MatLampEmerald = 121;
        private const int MatLampAmber = 122;

        // ── Public art ──────────────────────────────────────────────────────

        /// <summary>Printed ground for a fluid gauge: outer bar scale, inner L/s scale.</summary>
        public static Material FluidDialMaterial(bool gas)
            => gas
                ? DialMaterial(MatGasDial, TexGasDial, true, "FlowGauge_Dial_Gas")
                : DialMaterial(MatLiquidDial, TexLiquidDial, true, "FlowGauge_Dial_Liquid");

        /// <summary>Voltage ground for the wattmeter's left dial.</summary>
        public static Material VoltDialMaterial()
            => DialMaterial(MatVoltDial, TexVoltDial, false, "Wattmeter_Dial_Volt");

        /// <summary>Load ground for the wattmeter's right dial, read as % of the conduit rating.</summary>
        public static Material WattDialMaterial()
            => DialMaterial(MatWattDial, TexWattDial, false, "Wattmeter_Dial_Watt");

        /// <summary>The two pointer materials: long bright needle, short amber needle.</summary>
        public static Material NeedleMaterial(bool amber)
        {
            int key = amber ? MatNeedleAmber : MatNeedleWhite;
            if (s_materials.TryGetValue(key, out Material cached) && cached != null) return cached;

            var m = LitMaterial(amber ? "Instrument_Needle_Amber" : "Instrument_Needle_White",
                amber ? new Color(0.94f, 0.63f, 0.16f) : new Color(0.93f, 0.94f, 0.96f), 0.35f, 0.62f);
            if (m != null && m.HasProperty("_EmissionColor"))
                m.SetColor("_EmissionColor", amber
                    ? new Color(0.34f, 0.18f, 0.02f)
                    : new Color(0.20f, 0.21f, 0.23f));
            s_materials[key] = m;
            return m;
        }

        /// <summary>
        /// The protective pane over a dial. Alpha blended, no depth write, no culling, drawn
        /// after the face - all from material properties, so no shader keyword is touched.
        /// </summary>
        public static Material LensMaterial()
        {
            if (s_materials.TryGetValue(MatLens, out Material cached) && cached != null) return cached;

            Shader shader = LitShader();
            if (shader == null) return null;

            var m = new Material(shader) { name = "Instrument_Lens", hideFlags = HideFlags.HideAndDontSave };
            var tint = new Color(0.88f, 0.93f, 0.96f, 0.14f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.02f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.96f);
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
            if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.renderQueue = (int)RenderQueue.Transparent;
            s_materials[MatLens] = m;
            return m;
        }

        /// <summary>Status pip material. Three cached colours, never a per-meter instance.</summary>
        public static Material LampMaterial(MeterLamp lamp)
        {
            int key = lamp == MeterLamp.Emerald ? MatLampEmerald
                : lamp == MeterLamp.Amber ? MatLampAmber
                : MatLampSlate;
            if (s_materials.TryGetValue(key, out Material cached) && cached != null) return cached;

            Color tint = lamp == MeterLamp.Emerald ? new Color(0.24f, 0.72f, 0.40f)
                : lamp == MeterLamp.Amber ? new Color(0.95f, 0.66f, 0.16f)
                : new Color(0.30f, 0.33f, 0.36f);
            Color glow = lamp == MeterLamp.Emerald ? new Color(0.10f, 0.42f, 0.20f)
                : lamp == MeterLamp.Amber ? new Color(0.55f, 0.32f, 0.04f)
                : new Color(0.03f, 0.03f, 0.04f);

            var m = LitMaterial(lamp == MeterLamp.Emerald ? "Instrument_Lamp_Online"
                : lamp == MeterLamp.Amber ? "Instrument_Lamp_Overload"
                : "Instrument_Lamp_Idle", tint, 0.20f, 0.72f);
            if (m != null && m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", glow);
            s_materials[key] = m;
            return m;
        }

        /// <summary>
        /// One tapered pointer in the XY plane: blade along +Y, counterweight behind the
        /// pivot, two faces so it reads from either side of the pane. Unit length, so a
        /// caller only sets localScale to the dial radius it has room for.
        /// </summary>
        public static Mesh NeedleMesh()
        {
            if (s_needleMesh != null) return s_needleMesh;

            var verts = new List<Vector3>(16);
            var normals = new List<Vector3>(16);
            var uvs = new List<Vector2>(16);
            var indices = new List<int>(24);

            // Blade outline: pivot width, taper to a point, plus a short tail.
            AddNeedleFace(verts, normals, uvs, indices, 1f);
            AddNeedleFace(verts, normals, uvs, indices, -1f);

            var mesh = new Mesh { name = "Instrument_Needle", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0, false);
            mesh.RecalculateBounds();
            s_needleMesh = mesh;
            return mesh;
        }

        private static void AddNeedleFace(List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs,
            List<int> indices, float side)
        {
            // A quad blade from -0.18 (tail) to 1.0 (tip) plus a hub disc, all in the XY plane.
            const float halfBase = 0.055f;
            const float halfTip = 0.012f;
            const float tail = -0.16f;
            const float z = 0.0006f;

            int b = verts.Count;
            verts.Add(new Vector3(-halfBase, tail, z * side));
            verts.Add(new Vector3(halfBase, tail, z * side));
            verts.Add(new Vector3(halfTip, 1f, z * side));
            verts.Add(new Vector3(-halfTip, 1f, z * side));
            Vector3 n = new Vector3(0f, 0f, side);
            for (int i = 0; i < 4; i++) { normals.Add(n); uvs.Add(new Vector2(i == 1 || i == 2 ? 1f : 0f, i >= 2 ? 1f : 0f)); }

            if (side > 0f)
            {
                indices.Add(b); indices.Add(b + 1); indices.Add(b + 2);
                indices.Add(b); indices.Add(b + 2); indices.Add(b + 3);
            }
            else
            {
                indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
                indices.Add(b); indices.Add(b + 3); indices.Add(b + 2);
            }

            // Hub cap so the pivot never shows a gap between the two blades.
            const int Sides = 12;
            const float HubR = 0.085f;
            int hub = verts.Count;
            verts.Add(new Vector3(0f, 0f, z * side * 2f));
            normals.Add(n);
            uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i <= Sides; i++)
            {
                float a = (i / (float)Sides) * Mathf.PI * 2f;
                verts.Add(new Vector3(Mathf.Cos(a) * HubR, Mathf.Sin(a) * HubR, z * side * 2f));
                normals.Add(n);
                uvs.Add(new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f));
            }
            for (int i = 0; i < Sides; i++)
            {
                if (side > 0f)
                {
                    indices.Add(hub); indices.Add(hub + 1 + i); indices.Add(hub + 2 + i);
                }
                else
                {
                    indices.Add(hub); indices.Add(hub + 2 + i); indices.Add(hub + 1 + i);
                }
            }
        }

        // ── Dial grounds ────────────────────────────────────────────────────

        private static Material DialMaterial(int matKey, int texKey, bool fluid, string name)
        {
            if (s_materials.TryGetValue(matKey, out Material cached) && cached != null) return cached;

            Texture2D tex = fluid ? FluidDialTexture(texKey) : EnergyDialTexture(texKey);
            var m = LitMaterial(name, Color.white, 0.04f, 0.28f);
            if (m != null && tex != null)
            {
                // Matte printed ground: the map carries every line, tick and number.
                if (m.HasProperty("_BaseMap")) { m.SetTexture("_BaseMap", tex); m.SetTextureScale("_BaseMap", Vector2.one); }
                if (m.HasProperty("_MainTex")) { m.SetTexture("_MainTex", tex); m.SetTextureScale("_MainTex", Vector2.one); }
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
                if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.28f);
            }
            s_materials[matKey] = m;
            return m;
        }

        private static Texture2D FluidDialTexture(int key)
        {
            if (s_textures.TryGetValue(key, out Texture2D cached) && cached != null) return cached;

            bool gas = key == TexGasDial;
            float pressureMax = PressureFullScale(gas);
            float flowMax = FlowFullScale(gas);
            Texture2D tex = BuildDial(
                gas ? "FlowGauge_Dial_Gas" : "FlowGauge_Dial_Liquid",
                pressureMax, pressureMax >= 50f ? "0" : "0.0",
                pressureMax >= 50f ? "bar" : "bar",
                primaryCaptionUpper: "PRESSURE",
                secondaryMax: flowMax, secondaryCaption: "L/s",
                gasFlavour: gas);
            s_textures[key] = tex;
            return tex;
        }

        private static Texture2D EnergyDialTexture(int key)
        {
            if (s_textures.TryGetValue(key, out Texture2D cached) && cached != null) return cached;

            bool volt = key == TexVoltDial;
            Texture2D tex = volt
                ? BuildDial("Wattmeter_Dial_Volt", VoltFullScale, "0", "V", "VOLTAGE", 0f, null, false)
                : BuildDial("Wattmeter_Dial_Watt", WattFullScalePercent, "0", "%", "LOAD", 0f, null, false);
            s_textures[key] = tex;
            return tex;
        }

        private const int DialSize = 256;

        /// <summary>
        /// Draws one dial ground. The outer annulus is the primary scale (pressure or volts),
        /// the inner annulus the secondary (flow), and every printed number is generated from
        /// the same full-scale the needle is normalised against.
        /// </summary>
        private static Texture2D BuildDial(string name, float primaryMax, string numberFormat,
            string primaryUnit, string primaryCaptionUpper, float secondaryMax, string secondaryCaption,
            bool gasFlavour)
        {
            const int size = DialSize;
            var px = new Color32[size * size];
            float cx = (size - 1) * 0.5f;
            float cy = (size - 1) * 0.5f;
            float outerR = size * 0.5f - 1.5f;

            // Ground: obsidian face, slightly lifted at the centre so the printed ring reads.
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float r01 = Mathf.Sqrt(dx * dx + dy * dy) / outerR;
                    float lift = Mathf.Lerp(0.055f, 0.012f, Mathf.Clamp01(r01));
                    float vignette = 1f - Mathf.Clamp01((r01 - 0.86f) * 3.2f) * 0.55f;
                    var c = new Color(FaceDark.r + lift, FaceDark.g + lift, FaceDark.b + lift * 1.15f);
                    px[y * size + x] = ToColor32(c * vignette);
                }
            }

            var ink = ToColor32(InkBright);
            var inkDim = ToColor32(InkDim);

            // Bezel rim line.
            Ring(px, size, cx, cy, outerR - 3.6f, outerR - 1.4f, 0f, 360f, inkDim);
            Ring(px, size, cx, cy, outerR - 1.2f, outerR - 0.2f, 0f, 360f, ToColor32(FaceRim));

            // Outer scale: 61 minor ticks over the 270 degree sweep, every fifth major.
            for (int i = 0; i <= 60; i++)
            {
                float t = i / 60f;
                float a = AngleFor(t);
                bool major = i % 5 == 0;
                float r0 = major ? outerR - 26f : outerR - 18f;
                Tick(px, size, cx, cy, a, r0, outerR - 7f, major ? 1.6f : 0.9f, ink);
            }

            // Coloured zone arcs just inside the tick band: safe / caution / limit.
            ZoneArc(px, size, cx, cy, outerR - 33f, outerR - 28f, 0f, 0.62f, ZoneGreen);
            ZoneArc(px, size, cx, cy, outerR - 33f, outerR - 28f, 0.62f, 0.85f, ZoneAmber);
            ZoneArc(px, size, cx, cy, outerR - 33f, outerR - 28f, 0.85f, 1f, ZoneRed);

            // Printed numbers on the outer scale (0, 25, 50, 75, 100 % of full scale).
            for (int i = 0; i <= 4; i++)
            {
                float t = i / 4f;
                float a = AngleFor(t) * Mathf.Deg2Rad;
                float r = outerR - 44f;
                int lx = Mathf.RoundToInt(cx + Mathf.Cos(a) * r);
                int ly = Mathf.RoundToInt(cy + Mathf.Sin(a) * r);
                string label = (primaryMax * t).ToString(numberFormat, System.Globalization.CultureInfo.InvariantCulture);
                TextCentred(px, size, label, lx, ly, 2, ink);
            }

            // Unit caption under the top of the scale.
            TextCentred(px, size, primaryUnit, (int)cx, (int)(cy + outerR * 0.42f), 2, inkDim);
            TextCentred(px, size, primaryCaptionUpper, (int)cx, (int)(cy + outerR * 0.55f), 1, inkDim);

            if (secondaryMax > 0f)
            {
                // Inner flow scale: 31 ticks over the same sweep, three printed numbers.
                for (int i = 0; i <= 30; i++)
                {
                    float t = i / 30f;
                    bool major = i % 5 == 0;
                    Tick(px, size, cx, cy, AngleFor(t), outerR * (major ? 0.50f : 0.54f), outerR * 0.61f,
                        major ? 1.2f : 0.7f, inkDim);
                }
                for (int i = 0; i <= 2; i++)
                {
                    float t = i / 2f;
                    float a = AngleFor(t) * Mathf.Deg2Rad;
                    float r = outerR * 0.36f;
                    int lx = Mathf.RoundToInt(cx + Mathf.Cos(a) * r);
                    int ly = Mathf.RoundToInt(cy + Mathf.Sin(a) * r);
                    TextCentred(px, size,
                        (secondaryMax * t).ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                        lx, ly, 1, inkDim);
                }
                TextCentred(px, size, secondaryCaption, (int)cx, (int)(cy + outerR * 0.24f), 1, inkDim);
            }
            else
            {
                // Energy meters print the tier plate mark instead of a second scale.
                TextCentred(px, size, gasFlavour ? "H2" : "BUS", (int)cx, (int)(cy + outerR * 0.22f), 2, inkDim);
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2
            };
            tex.SetPixels32(px);
            tex.Apply(true, false);
            return tex;
        }

        // ── Raster helpers ──────────────────────────────────────────────────

        private static Color32 ToColor32(Color c)
            => new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * 255f), 0, 255));

        private static void Blend(Color32[] px, int size, int x, int y, Color32 c, float a)
        {
            if (x < 0 || y < 0 || x >= size || y >= size || a <= 0f) return;
            int i = y * size + x;
            Color32 d = px[i];
            float k = Mathf.Clamp01(a);
            px[i] = new Color32(
                (byte)(d.r + (c.r - d.r) * k),
                (byte)(d.g + (c.g - d.g) * k),
                (byte)(d.b + (c.b - d.b) * k),
                255);
        }

        private static void Ring(Color32[] px, int size, float cx, float cy, float r0, float r1,
            float a0Deg, float a1Deg, Color32 color)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float edge = Mathf.Min(r - r0, r1 - r);
                    if (edge < -0.5f) continue;
                    float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                    if (a1Deg - a0Deg < 359f && !AngleWithin(ang, a0Deg, a1Deg)) continue;
                    Blend(px, size, x, y, color, Mathf.Clamp01(edge + 0.5f));
                }
            }
        }

        private static void ZoneArc(Color32[] px, int size, float cx, float cy, float r0, float r1,
            float t0, float t1, Color zone)
        {
            float a0 = AngleFor(t0), a1 = AngleFor(t1);
            Ring(px, size, cx, cy, r0, r1, Mathf.Min(a0, a1), Mathf.Max(a0, a1), ToColor32(zone));
        }

        private static void Tick(Color32[] px, int size, float cx, float cy, float angleDeg,
            float r0, float r1, float width, Color32 color)
        {
            float a = angleDeg * Mathf.Deg2Rad;
            float cos = Mathf.Cos(a), sin = Mathf.Sin(a);
            int steps = Mathf.CeilToInt(r1 - r0) + 2;
            for (int s = 0; s <= steps; s++)
            {
                float r = Mathf.Lerp(r0, r1, s / (float)steps);
                float x = cx + cos * r;
                float y = cy + sin * r;
                int px0 = Mathf.FloorToInt(x - width);
                int px1 = Mathf.CeilToInt(x + width);
                int py0 = Mathf.FloorToInt(y - width);
                int py1 = Mathf.CeilToInt(y + width);
                for (int yy = py0; yy <= py1; yy++)
                {
                    for (int xx = px0; xx <= px1; xx++)
                    {
                        float d = Mathf.Sqrt((xx - x) * (xx - x) + (yy - y) * (yy - y));
                        float alpha = Mathf.Clamp01(width * 0.9f + 0.5f - d);
                        Blend(px, size, xx, yy, color, alpha);
                    }
                }
            }
        }

        /// <summary>True when an angle in degrees lies inside the counter-clockwise arc a0..a1.</summary>
        private static bool AngleWithin(float angleDeg, float a0Deg, float a1Deg)
        {
            float span = a1Deg - a0Deg;
            if (span <= 0f || span >= 360f) return true;
            float rel = Mathf.Repeat(angleDeg - a0Deg, 360f);
            return rel <= span;
        }

        // ── 3x5 bitmap font ─────────────────────────────────────────────────
        // Three pixels wide by five tall, one 15-bit mask per glyph. Enough to print the
        // scale numbers and unit captions on a dial without shipping a font asset.

        private static ushort GlyphBits(char c)
        {
            switch (c)
            {
                case '0': return 0b111_101_101_101_111;
                case '1': return 0b010_110_010_010_111;
                case '2': return 0b111_001_111_100_111;
                case '3': return 0b111_001_111_001_111;
                case '4': return 0b101_101_111_001_001;
                case '5': return 0b111_100_111_001_111;
                case '6': return 0b111_100_111_101_111;
                case '7': return 0b111_001_001_001_001;
                case '8': return 0b111_101_111_101_111;
                case '9': return 0b111_101_111_001_111;
                case '.': return 0b000_000_000_000_010;
                case '/': return 0b001_001_010_100_100;
                case '%': return 0b101_001_010_100_101;
                case '-': return 0b000_000_111_000_000;
                case 'b': return 0b100_110_101_101_110;
                case 'a': return 0b010_001_011_101_011;
                case 'r': return 0b000_101_111_100_100;
                case 'L': return 0b100_100_100_100_111;
                case 's': return 0b011_100_010_001_110;
                case 'V': return 0b101_101_101_101_010;
                case 'W': return 0b101_101_111_111_101;
                case 'k': return 0b100_101_110_110_101;
                case 'A': return 0b010_101_111_101_101;
                case 'B': return 0b110_101_110_101_110;
                case 'C': return 0b011_100_100_100_011;
                case 'D': return 0b110_101_101_101_110;
                case 'E': return 0b111_100_110_100_111;
                case 'G': return 0b011_100_101_101_011;
                case 'H': return 0b101_101_111_101_101;
                case 'I': return 0b111_010_010_010_111;
                case 'M': return 0b101_111_111_101_101;
                case 'N': return 0b101_111_111_111_101;
                case 'O': return 0b010_101_101_101_010;
                case 'P': return 0b110_101_110_100_100;
                case 'R': return 0b110_101_110_110_101;
                case 'S': return 0b011_100_010_001_110;
                case 'T': return 0b111_010_010_010_010;
                case 'U': return 0b101_101_101_101_111;
                default: return 0;
            }
        }

        private static void Text(Color32[] px, int size, string text, int x0, int y0, int scale, Color32 color)
        {
            if (string.IsNullOrEmpty(text) || scale <= 0) return;
            int cursor = x0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                ushort bits = GlyphBits(c);
                for (int row = 0; row < 5; row++)
                {
                    int mask = (bits >> (12 - row * 3)) & 0b111;
                    for (int col = 0; col < 3; col++)
                    {
                        if ((mask & (0b100 >> col)) == 0) continue;
                        int bx = cursor + col * scale;
                        int by = y0 + (4 - row) * scale;
                        for (int sy = 0; sy < scale; sy++)
                            for (int sx = 0; sx < scale; sx++)
                                Blend(px, size, bx + sx, by + sy, color, 1f);
                    }
                }
                cursor += 4 * scale;
            }
        }

        private static void TextCentred(Color32[] px, int size, string text, int cx, int cy, int scale, Color32 color)
        {
            if (string.IsNullOrEmpty(text) || scale <= 0) return;
            int width = text.Length * 4 * scale - scale;
            int x0 = cx - width / 2;
            int y0 = cy - (5 * scale) / 2;
            Text(px, size, text, x0, y0, scale, color);
        }

        // ── Material helper ─────────────────────────────────────────────────

        private static Material LitMaterial(string name, Color tint, float metallic, float smoothness)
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

        private static Shader LitShader()
        {
            if (s_litShader == null) s_litShader = Shader.Find("Universal Render Pipeline/Lit");
            if (s_litShader == null) s_litShader = Shader.Find("Standard");
            return s_litShader;
        }

        /// <summary>Drops every cached texture, material and mesh. Nothing survives a reload.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            foreach (var pair in s_textures)
                if (pair.Value != null) UnityEngine.Object.Destroy(pair.Value);
            s_textures.Clear();

            foreach (var pair in s_materials)
                if (pair.Value != null) UnityEngine.Object.Destroy(pair.Value);
            s_materials.Clear();

            if (s_needleMesh != null) UnityEngine.Object.Destroy(s_needleMesh);
            s_needleMesh = null;
            s_litShader = null;
        }
    }
}
