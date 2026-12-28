// Assets/Scripts/VoxelEngine/Maritime/EngineWorksMeshBuilder.cs
//
// High-detail procedural 3D engine assembly builder (18.48.4).
// - Rotation-Minimizing Frame (parallel transport / Bishop frame) + cubic Bezier
//   arc-length resampling so bent pipes keep a constant circular cross-section
//   with zero twisting, flattening, or pinching on sharp/vertical bends.
// - Merged micro-detail batcher (DetailBatch) emitting hex bolts, washers, ribs,
//   stepped port flanges, silicone couplers, stainless hose clamps (band + screw
//   housing), and T-junction bosses into one combined Mesh per (group, material).
// - Procedural PBR Texture2D sets (Albedo + Sobel Normal + Metallic/Smoothness):
//   sand-cast aluminum, brushed steel, copper/bronze patina, matte cast iron,
//   ribbed elastomer rubber, woven pleated filter, and analytical vertex cavity AO.
// - Centered local spinning pivots, exact baked MinY deck-clearance lift,
//   bank-local bore kinematics, zero Update() loops, zero per-frame allocations,
//   strict opaque URP Lit flags, zero negative scales, and clean Dispose().

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VoxelEngine.Maritime
{
    public sealed class EngineWorksRig
    {
        public GameObject Root;
        public Transform CrankPivot;
        public Transform FanPivot;
        public Transform OilSumpGroup;
        public Transform HeadGroup;
        public Transform ShroudGroup;
        public Transform IntakeGroup;
        public Transform ExhaustGroup;
        public Transform CoolingGroup;
        public Transform GuideGroup;

        public readonly List<Transform> AuxPulleys = new();
        public readonly List<float> AuxPulleyRatios = new();

        public readonly List<Transform> Pistons = new();
        public readonly List<Transform> Rods = new();
        public readonly List<Vector3> PistonBasePos = new();
        public readonly List<Vector3> PistonAxis = new();
        public readonly List<Vector3> PistonSide = new();
        public readonly List<Vector3> RodBasePos = new();
        public readonly List<Quaternion> RodBaseRot = new();
        public readonly List<float> PistonPhase = new();
        public readonly List<float> PistonStroke = new();

        public readonly List<Transform> ExplodeItems = new();
        public readonly List<Vector3> ExplodeRest = new();
        public readonly List<Vector3> ExplodeDelta = new();

        private readonly List<float> _boundMinY = new();
        private readonly List<int[]> _boundAncestors = new();
        private float _baseMinY;

        public readonly List<Renderer> KnockRenderers = new();
        public readonly List<Renderer> IntakeRenderers = new();
        public readonly List<Renderer> CoolingRenderers = new();
        public readonly List<Renderer> ExhaustRenderers = new();
        public readonly List<Mesh> OwnedMeshes = new();

        public float CrankPhase;
        public float LastExplode = -1f;
        public float LiftY;
        public float CurrentMinLocalY;
        public float RestRootY;
        public float DeckClearanceY = -0.394f;
        public EngineRefusalFlags LastRefusals = (EngineRefusalFlags)255;
        public bool LastAirStarved;
        public float LastHeat01 = -1f;
        public float PulseTime;
        public bool IsTurbine;
        public float BoundsRadius = 1.15f;
        public float BottomY = -0.31f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static MaterialPropertyBlock _mpb;

        public void RegisterExplode(Transform t, Vector3 delta)
        {
            if (t == null) return;
            for (int i = 0; i < ExplodeItems.Count; i++)
            {
                if (ExplodeItems[i] == t)
                {
                    ExplodeDelta[i] += delta;
                    return;
                }
            }
            ExplodeItems.Add(t);
            ExplodeRest.Add(t.localPosition);
            ExplodeDelta.Add(delta);
        }

        public void BakeMinYBounds()
        {
            _boundMinY.Clear();
            _boundAncestors.Clear();
            _baseMinY = float.PositiveInfinity;
            if (Root == null) return;

            var rootT = Root.transform;
            var renderers = Root.GetComponentsInChildren<Renderer>(true);
            var ancBuf = new List<int>(4);
            var idxByTr = new Dictionary<Transform, int>(ExplodeItems.Count);
            for (int i = 0; i < ExplodeItems.Count; i++)
                if (ExplodeItems[i] != null) idxByTr[ExplodeItems[i]] = i;

            for (int r = 0; r < renderers.Length; r++)
            {
                var rend = renderers[r];
                if (rend == null) continue;
                if (GuideGroup != null && rend.transform.IsChildOf(GuideGroup)) continue;

                var mf = rend.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;

                Bounds lb = mesh.bounds;
                Vector3 c = lb.center, e = lb.extents;
                float minY = float.PositiveInfinity;
                Matrix4x4 m = rootT.worldToLocalMatrix * rend.transform.localToWorldMatrix;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 pt = m.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                    if (pt.y < minY) minY = pt.y;
                }

                ancBuf.Clear();
                var cur = rend.transform;
                while (cur != null && cur != rootT)
                {
                    if (idxByTr.TryGetValue(cur, out int idx))
                        ancBuf.Add(idx);
                    cur = cur.parent;
                }

                if (ancBuf.Count == 0)
                {
                    if (minY < _baseMinY) _baseMinY = minY;
                }
                else
                {
                    _boundMinY.Add(minY);
                    _boundAncestors.Add(ancBuf.ToArray());
                }
            }

            if (float.IsPositiveInfinity(_baseMinY)) _baseMinY = -0.30f;
            BottomY = ComputeMinLocalY(0f);
            CurrentMinLocalY = BottomY;
        }

        private float ComputeMinLocalY(float eased)
        {
            float minY = _baseMinY;
            for (int i = 0; i < _boundMinY.Count; i++)
            {
                float y = _boundMinY[i];
                var anc = _boundAncestors[i];
                for (int a = 0; a < anc.Length; a++)
                    y += ExplodeDelta[anc[a]].y * eased;
                if (y < minY) minY = y;
            }
            return minY;
        }

        public void SetExplode(float t01, bool force = false)
        {
            t01 = Mathf.Clamp01(t01);
            if (!force && Mathf.Abs(t01 - LastExplode) < 0.002f) return;
            LastExplode = t01;
            float e = 1f - (1f - t01) * (1f - t01) * (1f - t01);

            for (int i = 0; i < ExplodeItems.Count; i++)
            {
                var t = ExplodeItems[i];
                if (t != null) t.localPosition = ExplodeRest[i] + ExplodeDelta[i] * e;
            }

            CurrentMinLocalY = ComputeMinLocalY(e);
            if (Root != null)
            {
                float sy = Mathf.Abs(Root.transform.localScale.y);
                float minWorldY = RestRootY + CurrentMinLocalY * sy;
                LiftY = Mathf.Max(0f, DeckClearanceY - minWorldY);
                var lp = Root.transform.localPosition;
                Root.transform.localPosition = new Vector3(lp.x, RestRootY + LiftY, lp.z);
            }

            if (GuideGroup != null)
            {
                bool show = e > 0.04f;
                if (GuideGroup.gameObject.activeSelf != show)
                    GuideGroup.gameObject.SetActive(show);
            }
        }

        public void ApplyStatusTints(EngineRefusalFlags mechRefusals, bool airStarved, float heatRatio01, bool running, float dt = 0f)
        {
            bool anyAlert = mechRefusals != EngineRefusalFlags.None || airStarved;
            if (anyAlert) PulseTime += dt > 0f ? dt : 0f;
            float pulse = anyAlert ? (0.45f + 0.55f * Mathf.Sin(PulseTime * 3.8f)) : 0f;
            float heat = running ? Mathf.Clamp01(heatRatio01) : Mathf.Clamp01(heatRatio01 * 0.16f);

            if (!anyAlert && mechRefusals == LastRefusals && airStarved == LastAirStarved && Mathf.Abs(heat - LastHeat01) < 0.02f)
                return;

            LastRefusals = mechRefusals;
            LastAirStarved = airStarved;
            LastHeat01 = heat;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            ApplyPulseGlow(KnockRenderers, (mechRefusals & EngineRefusalFlags.KnockLimitExceeded) != 0,
                new Color(1.0f, 0.24f, 0.14f) * (0.36f + 0.44f * pulse));
            ApplyPulseGlow(IntakeRenderers,
                (mechRefusals & EngineRefusalFlags.IntakeOversized) != 0 || airStarved,
                ((mechRefusals & EngineRefusalFlags.IntakeOversized) != 0
                    ? new Color(1.0f, 0.24f, 0.14f)
                    : new Color(1.0f, 0.62f, 0.14f)) * (0.32f + 0.40f * pulse));
            ApplyPulseGlow(CoolingRenderers, (mechRefusals & EngineRefusalFlags.CoolingUndersized) != 0,
                new Color(1.0f, 0.28f, 0.12f) * (0.36f + 0.44f * pulse));

            Color exBase = Color.Lerp(
                new Color(0.50f, 0.36f, 0.27f),
                new Color(0.95f, 0.36f, 0.12f),
                heat * 0.85f);
            Color exEmit = running
                ? new Color(1.0f, 0.28f, 0.04f) * (Mathf.Max(0f, heat - 0.30f) * 1.25f)
                : Color.black;

            for (int i = 0; i < ExhaustRenderers.Count; i++)
            {
                var r = ExhaustRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorId, exBase);
                _mpb.SetColor(ColorId, exBase);
                _mpb.SetColor(EmissionColorId, exEmit);
                r.SetPropertyBlock(_mpb);
            }
        }

        private static void ApplyPulseGlow(List<Renderer> list, bool alert, Color emit)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                if (alert)
                {
                    _mpb.Clear();
                    _mpb.SetColor(EmissionColorId, emit);
                    r.SetPropertyBlock(_mpb);
                }
                else
                {
                    r.SetPropertyBlock(null);
                }
            }
        }

        public void StepAnimation(float dt, float rpm, bool running)
        {
            if (dt <= 0f || !running) return;
            float angular = Mathf.Clamp(rpm / 520f, 2.5f, 18.0f);
            CrankPhase += dt * angular;
            if (CrankPhase > Mathf.PI * 200f) CrankPhase -= Mathf.PI * 200f;

            float deg = CrankPhase * Mathf.Rad2Deg;
            if (CrankPivot != null) CrankPivot.localRotation = Quaternion.AngleAxis(deg, Vector3.forward);
            if (FanPivot != null) FanPivot.localRotation = Quaternion.AngleAxis(-deg * (IsTurbine ? 1.8f : 1.0f), Vector3.forward);

            for (int i = 0; i < AuxPulleys.Count; i++)
            {
                var pulley = AuxPulleys[i];
                if (pulley != null)
                    pulley.localRotation = Quaternion.AngleAxis(deg * AuxPulleyRatios[i], Vector3.forward);
            }

            for (int i = 0; i < Pistons.Count; i++)
            {
                var p = Pistons[i];
                if (p == null) continue;
                float s = Mathf.Sin(CrankPhase + PistonPhase[i]);
                float c = Mathf.Cos(CrankPhase + PistonPhase[i]);
                float offset = s * PistonStroke[i];
                Vector3 axis = PistonAxis[i];
                p.localPosition = PistonBasePos[i] + axis * offset;
                if (i < Rods.Count && Rods[i] != null)
                {
                    Vector3 side = PistonSide[i];
                    Rods[i].localPosition = RodBasePos[i] + axis * (offset * 0.45f) + side * (c * 0.008f);
                    Rods[i].localRotation = RodBaseRot[i] * Quaternion.AngleAxis(-c * 4.2f, Vector3.forward);
                }
            }
        }

        public void Dispose()
        {
            if (Root != null) Object.Destroy(Root);
            Root = null;
            for (int i = 0; i < OwnedMeshes.Count; i++)
                if (OwnedMeshes[i] != null) Object.Destroy(OwnedMeshes[i]);
            OwnedMeshes.Clear();
        }
    }

    public static class EngineWorksMeshBuilder
    {
        private const float CrankY = -0.05f;

        private static Material _castAlumMat, _castAlumDarkMat, _machSteelMat, _stainlessMat;
        private static Material _darkIronMat, _rubberMat, _siliconeMat, _copperMat, _exhaustMat;
        private static Material _intakeMat, _valveMat, _valveRecessMat, _filterMat, _filterDarkMat, _brassMat, _guideMat;
        private static Material _stationScreenMat, _stationBeaconMat, _stationLampMat;
        private static readonly List<Texture2D> _cachedTextures = new();
        private static Shader _cachedShader;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCachedAssets()
        {
            _castAlumMat = _castAlumDarkMat = _machSteelMat = _stainlessMat = null;
            _darkIronMat = _rubberMat = _siliconeMat = _copperMat = _exhaustMat = null;
            _intakeMat = _valveMat = _valveRecessMat = _filterMat = _filterDarkMat = _brassMat = _guideMat = null;
            _stationScreenMat = _stationBeaconMat = _stationLampMat = null;
            for (int i = 0; i < _cachedTextures.Count; i++)
                if (_cachedTextures[i] != null) Object.Destroy(_cachedTextures[i]);
            _cachedTextures.Clear();
            _cachedShader = null;
        }

        // ── Fast Deterministic Hash Noise + Lean Subtle PBR Maps ─────────────

        private enum TexKind { SandCast, BrushedLinear, BrushedRadial, RibbedRubber, PleatedFilter }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                int n = x * 374761393 + y * 668265263 + seed * 1442695041;
                n = (n ^ (n >> 13)) * 1274126177;
                return ((n ^ (n >> 16)) & 0x7FFFFFFF) / 2147483647f;
            }
        }

        private static float TileNoise(float u, float v, int period, int seed)
        {
            float fx = u * period;
            float fy = v * period;
            int ix = Mathf.FloorToInt(fx);
            int iy = Mathf.FloorToInt(fy);
            float tx = fx - ix; tx = tx * tx * (3f - 2f * tx);
            float ty = fy - iy; ty = ty * ty * (3f - 2f * ty);
            int x0 = ((ix % period) + period) % period;
            int y0 = ((iy % period) + period) % period;
            int x1 = (x0 + 1) % period;
            int y1 = (y0 + 1) % period;
            float a = Hash01(x0, y0, seed);
            float b = Hash01(x1, y0, seed);
            float c = Hash01(x0, y1, seed);
            float d = Hash01(x1, y1, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
        }

        private static void MakePbrMaps(int size, TexKind kind, Color baseTint, float metalMin, float metalMax,
            float smoothMin, float smoothMax, float bumpStrength,
            out Texture2D albedo, out Texture2D normal, out Texture2D metalGloss)
        {
            var heights = new float[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float h;
                    if (kind == TexKind.BrushedRadial)
                    {
                        float du = u - 0.5f, dv = v - 0.5f;
                        float r = Mathf.Sqrt(du * du + dv * dv);
                        // Ultra-subtle fine radial hairline brushing (NO tire-tread sine corrugation!)
                        float hairline = TileNoise(r * 2.5f, 0.25f, 48, 17) * 0.55f
                                       + TileNoise(r * 6.0f, 0.75f, 64, 31) * 0.45f;
                        h = Mathf.Clamp01(0.35f + (hairline - 0.5f) * 0.42f);
                    }
                    else if (kind == TexKind.BrushedLinear)
                    {
                        float s1 = TileNoise(u, v, 8, 11);
                        float s2 = TileNoise(u * 0.5f, v * 4f, 16, 29);
                        h = Mathf.Clamp01(0.30f + (s1 * 0.45f + s2 * 0.55f) * 0.45f);
                    }
                    else if (kind == TexKind.RibbedRubber)
                    {
                        float rib = Mathf.Sin(v * Mathf.PI * 16f) * 0.5f + 0.5f;
                        float grain = TileNoise(u, v, 16, 43);
                        h = Mathf.Clamp01(rib * 0.38f + grain * 0.40f + 0.12f);
                    }
                    else if (kind == TexKind.PleatedFilter)
                    {
                        float weave = TileNoise(u * 2f, v * 2f, 24, 59);
                        float fine = TileNoise(u * 4f, v * 4f, 32, 71);
                        h = Mathf.Clamp01(0.25f + (weave * 0.60f + fine * 0.40f) * 0.55f);
                    }
                    else // Fine bead-blasted SandCast
                    {
                        float n1 = TileNoise(u, v, 16, 5);
                        float n2 = TileNoise(u, v, 32, 19);
                        h = Mathf.Clamp01(0.35f + ((n1 * 0.55f + n2 * 0.45f) - 0.5f) * 0.52f);
                    }
                    heights[y * size + x] = h;
                }
            }

            albedo = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            normal = new Texture2D(size, size, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            metalGloss = new Texture2D(size, size, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };

            var aPx = new Color32[size * size];
            var nPx = new Color32[size * size];
            var mPx = new Color32[size * size];

            float H(int x, int y) => heights[((y + size) % size) * size + ((x + size) % size)];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int idx = y * size + x;
                    float h = heights[idx];

                    // Gentle machined tonal variation (zero black pitting or white sparkle!)
                    float shade = Mathf.Lerp(0.93f, 1.05f, h);
                    byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(baseTint.r * shade * 255f), 0, 255);
                    byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(baseTint.g * shade * 255f), 0, 255);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(baseTint.b * shade * 255f), 0, 255);
                    aPx[idx] = new Color32(r, g, b, 255);

                    float gx = (H(x + 1, y - 1) + 2f * H(x + 1, y) + H(x + 1, y + 1))
                             - (H(x - 1, y - 1) + 2f * H(x - 1, y) + H(x - 1, y + 1));
                    float gy = (H(x - 1, y + 1) + 2f * H(x, y + 1) + H(x + 1, y + 1))
                             - (H(x - 1, y - 1) + 2f * H(x, y - 1) + H(x + 1, y - 1));
                    Vector3 n = new Vector3(-gx * bumpStrength, -gy * bumpStrength, 1f).normalized;
                    nPx[idx] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.z * 0.5f + 0.5f) * 255f), 0, 255),
                        255);

                    byte met = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(metalMin, metalMax, h) * 255f), 0, 255);
                    byte sm  = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(smoothMin, smoothMax, h) * 255f), 0, 255);
                    mPx[idx] = new Color32(met, met, met, sm);
                }
            }

            albedo.SetPixels32(aPx); albedo.Apply(true, true);
            normal.SetPixels32(nPx); normal.Apply(true, true);
            metalGloss.SetPixels32(mPx); metalGloss.Apply(true, true);
        }

        public static void MakeRadialDeckMaps(int size, out Texture2D albedo, out Texture2D normal, out Texture2D metalGloss)
        {
            MakePbrMaps(size, TexKind.BrushedRadial, new Color(0.115f, 0.135f, 0.165f),
                0.58f, 0.72f, 0.28f, 0.40f, 0.22f, out albedo, out normal, out metalGloss);
        }

        public static void ForceOpaqueUrp(Material m)
        {
            if (m == null) return;
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 0f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 1f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Back);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHABLEND_ON");
            m.SetOverrideTag("RenderType", "Opaque");
            m.renderQueue = (int)RenderQueue.Geometry;
        }

        private static Material MakePbrMat(int texSize, TexKind kind, Color tint,
            float metalMin, float metalMax, float smoothMin, float smoothMax,
            float bumpStrength, float bumpScale, Vector2 tiling, Color? emission = null)
        {
            if (_cachedShader == null)
                _cachedShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            MakePbrMaps(texSize, kind, tint, metalMin, metalMax, smoothMin, smoothMax, bumpStrength,
                out var alb, out var nrm, out var mg);
            _cachedTextures.Add(alb);
            _cachedTextures.Add(nrm);
            _cachedTextures.Add(mg);

            var m = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave };
            ForceOpaqueUrp(m);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            if (m.HasProperty("_BaseMap")) { m.SetTexture("_BaseMap", alb); m.SetTextureScale("_BaseMap", tiling); }
            if (m.HasProperty("_MainTex")) { m.SetTexture("_MainTex", alb); m.SetTextureScale("_MainTex", tiling); }
            if (m.HasProperty("_BumpMap"))
            {
                m.SetTexture("_BumpMap", nrm);
                m.SetTextureScale("_BumpMap", tiling);
                m.SetFloat("_BumpScale", bumpScale);
                m.EnableKeyword("_NORMALMAP");
            }
            if (m.HasProperty("_MetallicGlossMap"))
            {
                m.SetTexture("_MetallicGlossMap", mg);
                m.SetTextureScale("_MetallicGlossMap", tiling);
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.SetFloat("_Smoothness", 1.0f);
                m.SetFloat("_Metallic", 1.0f);
            }
            if (m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission ?? Color.black);
            }
            return m;
        }

        private static void EnsureMaterials()
        {
            if (_castAlumMat != null) return;
            // Sleek machined industrial PBR finishes — tuned for crisp readability both in Studio and outdoors.
            _castAlumMat     = MakePbrMat(64, TexKind.SandCast,      new Color(0.70f, 0.73f, 0.77f), 0.62f, 0.72f, 0.30f, 0.40f, 0.38f, 0.09f, new Vector2(2f, 2f));
            _castAlumDarkMat = MakePbrMat(64, TexKind.SandCast,      new Color(0.47f, 0.51f, 0.56f), 0.56f, 0.66f, 0.25f, 0.35f, 0.38f, 0.09f, new Vector2(2f, 2f));
            _machSteelMat    = MakePbrMat(64, TexKind.BrushedLinear, new Color(0.84f, 0.87f, 0.90f), 0.78f, 0.86f, 0.54f, 0.66f, 0.26f, 0.05f, new Vector2(2f, 2f));
            _stainlessMat    = MakePbrMat(64, TexKind.BrushedLinear, new Color(0.88f, 0.90f, 0.93f), 0.82f, 0.90f, 0.58f, 0.70f, 0.20f, 0.04f, new Vector2(2f, 1f));
            _darkIronMat     = MakePbrMat(64, TexKind.SandCast,      new Color(0.28f, 0.31f, 0.36f), 0.42f, 0.54f, 0.24f, 0.34f, 0.42f, 0.10f, new Vector2(2f, 2f));
            _rubberMat       = MakePbrMat(64, TexKind.RibbedRubber,  new Color(0.14f, 0.16f, 0.19f), 0.03f, 0.07f, 0.12f, 0.20f, 0.38f, 0.06f, new Vector2(2f, 1f));
            _siliconeMat     = MakePbrMat(32, TexKind.SandCast,      new Color(0.15f, 0.22f, 0.31f), 0.02f, 0.05f, 0.22f, 0.32f, 0.18f, 0.04f, new Vector2(2f, 2f));
            // Satin oxidized bronze/copper (toned down — never neon orange!)
            _copperMat       = MakePbrMat(64, TexKind.BrushedLinear, new Color(0.68f, 0.47f, 0.34f), 0.68f, 0.78f, 0.40f, 0.52f, 0.24f, 0.05f, new Vector2(2f, 2f));
            _brassMat        = MakePbrMat(32, TexKind.BrushedLinear, new Color(0.82f, 0.67f, 0.36f), 0.74f, 0.84f, 0.48f, 0.60f, 0.22f, 0.05f, new Vector2(2f, 2f));
            _exhaustMat      = MakePbrMat(64, TexKind.BrushedLinear, new Color(0.56f, 0.42f, 0.33f), 0.58f, 0.70f, 0.32f, 0.44f, 0.30f, 0.06f, new Vector2(2f, 2f));
            _intakeMat       = MakePbrMat(64, TexKind.SandCast,      new Color(0.55f, 0.60f, 0.65f), 0.62f, 0.72f, 0.30f, 0.40f, 0.34f, 0.08f, new Vector2(2f, 2f));
            _valveMat        = MakePbrMat(64, TexKind.SandCast,      new Color(0.25f, 0.36f, 0.47f), 0.48f, 0.58f, 0.30f, 0.40f, 0.32f, 0.08f, new Vector2(2f, 2f));
            _valveRecessMat  = MakePbrMat(32, TexKind.SandCast,      new Color(0.14f, 0.19f, 0.25f), 0.38f, 0.48f, 0.20f, 0.28f, 0.26f, 0.06f, new Vector2(2f, 2f));
            // Matte crimson-burgundy woven pleated air filter (zero plastic shine)
            _filterMat       = MakePbrMat(64, TexKind.PleatedFilter, new Color(0.48f, 0.13f, 0.12f), 0.00f, 0.03f, 0.08f, 0.14f, 0.48f, 0.12f, new Vector2(2f, 1f));
            _filterDarkMat   = MakePbrMat(32, TexKind.PleatedFilter, new Color(0.24f, 0.06f, 0.06f), 0.00f, 0.02f, 0.05f, 0.10f, 0.42f, 0.10f, new Vector2(2f, 1f));
            _guideMat        = MakePbrMat(16, TexKind.SandCast,      new Color(0.46f, 0.62f, 0.74f), 0.00f, 0.05f, 0.10f, 0.18f, 0.05f, 0.02f, Vector2.one, new Color(0.16f, 0.28f, 0.36f));

            // Cached station-specific display, beacon & warm work-lamp materials (19.0.2).
            if (_stationScreenMat == null)
            {
                var tex = BuildConsoleScreenTexture();
                _cachedTextures.Add(tex);
                _stationScreenMat = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave, color = Color.white };
                ForceOpaqueUrp(_stationScreenMat);
                if (_stationScreenMat.HasProperty("_BaseColor")) _stationScreenMat.SetColor("_BaseColor", Color.white);
                if (_stationScreenMat.HasProperty("_BaseMap")) _stationScreenMat.SetTexture("_BaseMap", tex);
                _stationScreenMat.mainTexture = tex;
                if (_stationScreenMat.HasProperty("_Smoothness")) _stationScreenMat.SetFloat("_Smoothness", 0.55f);
                if (_stationScreenMat.HasProperty("_Metallic")) _stationScreenMat.SetFloat("_Metallic", 0.08f);
                if (_stationScreenMat.HasProperty("_EmissionColor"))
                {
                    _stationScreenMat.EnableKeyword("_EMISSION");
                    if (_stationScreenMat.HasProperty("_EmissionMap")) _stationScreenMat.SetTexture("_EmissionMap", tex);
                    _stationScreenMat.SetColor("_EmissionColor", new Color(0.52f, 0.78f, 0.88f));
                }
            }
            if (_stationBeaconMat == null)
            {
                _stationBeaconMat = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave, color = new Color(0.24f, 0.68f, 0.80f) };
                ForceOpaqueUrp(_stationBeaconMat);
                if (_stationBeaconMat.HasProperty("_BaseColor")) _stationBeaconMat.SetColor("_BaseColor", new Color(0.24f, 0.68f, 0.80f));
                if (_stationBeaconMat.HasProperty("_Smoothness")) _stationBeaconMat.SetFloat("_Smoothness", 0.45f);
                if (_stationBeaconMat.HasProperty("_Metallic")) _stationBeaconMat.SetFloat("_Metallic", 0.12f);
                if (_stationBeaconMat.HasProperty("_EmissionColor"))
                {
                    _stationBeaconMat.EnableKeyword("_EMISSION");
                    _stationBeaconMat.SetColor("_EmissionColor", new Color(0.18f, 0.55f, 0.66f));
                }
            }
            if (_stationLampMat == null)
            {
                _stationLampMat = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave, color = new Color(0.96f, 0.86f, 0.64f) };
                ForceOpaqueUrp(_stationLampMat);
                if (_stationLampMat.HasProperty("_BaseColor")) _stationLampMat.SetColor("_BaseColor", new Color(0.96f, 0.86f, 0.64f));
                if (_stationLampMat.HasProperty("_Smoothness")) _stationLampMat.SetFloat("_Smoothness", 0.35f);
                if (_stationLampMat.HasProperty("_Metallic")) _stationLampMat.SetFloat("_Metallic", 0.0f);
                if (_stationLampMat.HasProperty("_EmissionColor"))
                {
                    _stationLampMat.EnableKeyword("_EMISSION");
                    _stationLampMat.SetColor("_EmissionColor", new Color(0.88f, 0.72f, 0.42f));
                }
            }
        }

        private static Texture2D BuildConsoleScreenTexture()
        {
            const int W = 32, H = 16;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
            };
            Color32 bg     = new(12, 20, 30, 255);
            Color32 border = new(44, 86, 112, 255);
            Color32 grid   = new(20, 38, 54, 255);
            Color32 line   = new(66, 198, 224, 255);
            Color32 bar    = new(52, 204, 138, 255);
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    bool edge = x == 0 || x == W - 1 || y == 0 || y == H - 1;
                    bool g = (x % 6 == 0) || (y == 5 || y == 10);
                    px[y * W + x] = edge ? border : (g ? grid : bg);
                }
            }
            // Crisp minimal torque curve + header bar + 2 status ticks (zero Perlin noise)
            for (int x = 3; x <= 20; x++) px[13 * W + x] = line;
            int[] curveY = { 3, 4, 6, 7, 9, 10, 10, 9, 8, 7, 5, 4 };
            for (int i = 0; i < curveY.Length; i++) px[curveY[i] * W + (3 + i)] = line;
            for (int y = 3; y <= 9; y++) { px[y * W + 23] = bar; px[y * W + 24] = bar; }
            for (int y = 3; y <= 7; y++) { px[y * W + 27] = line; px[y * W + 28] = line; }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        // ── Winding Verification Helpers ─────────────────────────────────────

        private static void FlipTriangles(List<int> tris)
        {
            for (int i = 0; i < tris.Count; i += 3)
            {
                int tmp = tris[i + 1];
                tris[i + 1] = tris[i + 2];
                tris[i + 2] = tmp;
            }
        }

        private static void EnsureOutwardClosed(List<Vector3> verts, List<int> tris)
        {
            double vol = 0.0;
            for (int i = 0; i < tris.Count; i += 3)
            {
                Vector3 v0 = verts[tris[i]];
                Vector3 v1 = verts[tris[i + 1]];
                Vector3 v2 = verts[tris[i + 2]];
                vol += Vector3.Dot(v0, Vector3.Cross(v1, v2));
            }
            if (vol < 0.0) FlipTriangles(tris);
        }

        // ── Merged Micro-Detail Batcher (zero per-bolt GameObjects!) ─────────

        private sealed class DetailBatch
        {
            private sealed class Bucket
            {
                public Transform Parent;
                public Material Mat;
                public readonly List<Vector3> V = new();
                public readonly List<Vector2> Uv = new();
                public readonly List<Color> Col = new();
                public readonly List<int> T = new();
            }

            private static readonly List<Bucket> _pool = new();
            private readonly List<Bucket> _buckets = new();

            private Bucket Get(Transform parent, Material mat)
            {
                for (int i = 0; i < _buckets.Count; i++)
                    if (_buckets[i].Parent == parent && _buckets[i].Mat == mat) return _buckets[i];
                Bucket b;
                if (_pool.Count > 0)
                {
                    b = _pool[_pool.Count - 1];
                    _pool.RemoveAt(_pool.Count - 1);
                    b.V.Clear(); b.Uv.Clear(); b.Col.Clear(); b.T.Clear();
                    b.Parent = parent;
                    b.Mat = mat;
                }
                else
                {
                    b = new Bucket { Parent = parent, Mat = mat };
                }
                _buckets.Add(b);
                return b;
            }

            private static void AppendPrism(Bucket b, Vector3 pos, Quaternion rot, int sides,
                float r0, float r1, float z0, float z1, float ao = 1f)
            {
                int baseIdx = b.V.Count;
                Color c = new Color(ao, ao, ao, 1f);
                Color cDark = new Color(ao * 0.72f, ao * 0.72f, ao * 0.72f, 1f);

                for (int i = 0; i < sides; i++)
                {
                    float a = (i / (float)sides) * Mathf.PI * 2f;
                    float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                    b.V.Add(pos + rot * new Vector3(ca * r0, sa * r0, z0));
                    b.Uv.Add(new Vector2(i / (float)sides, 0f));
                    b.Col.Add(cDark);

                    b.V.Add(pos + rot * new Vector3(ca * r1, sa * r1, z1));
                    b.Uv.Add(new Vector2(i / (float)sides, 1f));
                    b.Col.Add(c);
                }
                for (int i = 0; i < sides; i++)
                {
                    int n = (i + 1) % sides;
                    int a = baseIdx + i * 2;
                    int d = baseIdx + n * 2;
                    b.T.Add(a); b.T.Add(d); b.T.Add(d + 1);
                    b.T.Add(a); b.T.Add(d + 1); b.T.Add(a + 1);
                }
                // Caps
                int c0 = b.V.Count;
                b.V.Add(pos + rot * new Vector3(0f, 0f, z0)); b.Uv.Add(new Vector2(0.5f, 0.5f)); b.Col.Add(cDark);
                for (int i = 0; i < sides; i++)
                {
                    int n = (i + 1) % sides;
                    b.T.Add(c0); b.T.Add(baseIdx + n * 2); b.T.Add(baseIdx + i * 2);
                }
                int c1 = b.V.Count;
                b.V.Add(pos + rot * new Vector3(0f, 0f, z1)); b.Uv.Add(new Vector2(0.5f, 0.5f)); b.Col.Add(c);
                for (int i = 0; i < sides; i++)
                {
                    int n = (i + 1) % sides;
                    b.T.Add(c1); b.T.Add(baseIdx + i * 2 + 1); b.T.Add(baseIdx + n * 2 + 1);
                }
            }

            public void AddHexBolt(Transform parent, Material mat, Vector3 pos, Vector3 normal, float radius, float height, float ao = 0.92f)
            {
                var q = Quaternion.FromToRotation(Vector3.forward, normal.normalized);
                var b = Get(parent, mat);
                // Washer ring + crisp 6-sided hex head
                AppendPrism(b, pos, q, 10, radius * 1.32f, radius * 1.32f, -0.001f, height * 0.24f, ao * 0.85f);
                AppendPrism(b, pos, q, 6,  radius,         radius * 0.94f, height * 0.22f, height, ao);
            }

            public void AddDisc(Transform parent, Material mat, Vector3 pos, Vector3 axis, float r, float height, int segs = 16, float ao = 0.95f)
            {
                var q = Quaternion.FromToRotation(Vector3.forward, axis.normalized);
                AppendPrism(Get(parent, mat), pos, q, segs, r, r, -height * 0.5f, height * 0.5f, ao);
            }

            public void AddBox(Transform parent, Material mat, Vector3 pos, Quaternion rot, Vector3 size, float ao = 0.88f)
            {
                var b = Get(parent, mat);
                Vector3 h = size * 0.5f;
                int baseIdx = b.V.Count;
                Color cTop = new Color(ao, ao, ao, 1f);
                Color cBot = new Color(ao * 0.72f, ao * 0.72f, ao * 0.72f, 1f);

                Vector3[] corners =
                {
                    new(-h.x, -h.y, -h.z), new( h.x, -h.y, -h.z),
                    new( h.x,  h.y, -h.z), new(-h.x,  h.y, -h.z),
                    new(-h.x, -h.y,  h.z), new( h.x, -h.y,  h.z),
                    new( h.x,  h.y,  h.z), new(-h.x,  h.y,  h.z),
                };
                int[] f =
                {
                    0, 2, 1, 0, 3, 2, // -Z
                    4, 5, 6, 4, 6, 7, // +Z
                    0, 1, 5, 0, 5, 4, // -Y
                    2, 3, 7, 2, 7, 6, // +Y
                    0, 4, 7, 0, 7, 3, // -X
                    1, 2, 6, 1, 6, 5, // +X
                };
                for (int i = 0; i < 8; i++)
                {
                    b.V.Add(pos + rot * corners[i]);
                    b.Uv.Add(new Vector2(corners[i].x + corners[i].z + 0.5f, corners[i].y + 0.5f));
                    b.Col.Add(corners[i].y > 0f ? cTop : cBot);
                }
                for (int i = 0; i < f.Length; i++) b.T.Add(baseIdx + f[i]);
            }

            public void AddRing(Transform parent, Material mat, Vector3 pos, Vector3 axis,
                float outerR, float innerR, float width, int segs = 18, float ao = 0.90f,
                float innerAo = -1f)
            {
                var q = Quaternion.FromToRotation(Vector3.forward, axis.normalized);
                var b = Get(parent, mat);
                float hw = width * 0.5f;
                int baseIdx = b.V.Count;
                Color c = new Color(ao, ao, ao, 1f);
                // The inner wall is naturally dark; a caller bolting a ring onto a pale hose or
                // a glass barrel can pin it, because a band whose inside is 0.68 ao reads as a
                // black ring lying across the barrel rather than as metal around it.
                float ia = innerAo >= 0f ? innerAo : ao * 0.68f;
                Color cIn = new Color(ia, ia, ia, 1f);

                for (int i = 0; i < segs; i++)
                {
                    float a = (i / (float)segs) * Mathf.PI * 2f;
                    float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                    float u = i / (float)segs;
                    b.V.Add(pos + q * new Vector3(ca * outerR, sa * outerR, -hw)); b.Uv.Add(new Vector2(u, 0f)); b.Col.Add(c);
                    b.V.Add(pos + q * new Vector3(ca * outerR, sa * outerR,  hw)); b.Uv.Add(new Vector2(u, 1f)); b.Col.Add(c);
                    b.V.Add(pos + q * new Vector3(ca * innerR, sa * innerR,  hw)); b.Uv.Add(new Vector2(u, 1f)); b.Col.Add(cIn);
                    b.V.Add(pos + q * new Vector3(ca * innerR, sa * innerR, -hw)); b.Uv.Add(new Vector2(u, 0f)); b.Col.Add(cIn);
                }
                for (int i = 0; i < segs; i++)
                {
                    int n = (i + 1) % segs;
                    int a = baseIdx + i * 4;
                    int d = baseIdx + n * 4;
                    for (int k = 0; k < 4; k++)
                    {
                        int k1 = (k + 1) % 4;
                        b.T.Add(a + k); b.T.Add(d + k); b.T.Add(d + k1);
                        b.T.Add(a + k); b.T.Add(d + k1); b.T.Add(a + k1);
                    }
                }
            }

            public void AddHoseClamp(Transform parent, Vector3 pos, Vector3 axis, float pipeRadius, float width = 0.014f)
            {
                // 21.7.1 - a worm-drive clamp has one right way up: the screw housing rides the
                // outside of the hose, and on a hose that is already vertical "outside" is the
                // direction the hose was bent towards, not whatever the axis frame's own +Y
                // happened to be. Riding +Y rotated every clamp on a +Y run (cooling) or a +X
                // run (cabinet) by ninety degrees: housing sunk in the hose, adjuster sideways.
                Vector3 a = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector3.forward;
                Vector3 up = Mathf.Abs(Vector3.Dot(a, Vector3.up)) > 0.90f ? Vector3.forward : Vector3.up;
                Vector3 radial = Vector3.ProjectOnPlane(up, a);
                if (radial.sqrMagnitude < 1e-6f) radial = Vector3.ProjectOnPlane(Vector3.right, a);
                radial.Normalize();
                Vector3 tangent = Vector3.Cross(radial, a).normalized;

                // Stainless band, its inside pinned light enough that it cannot read as a dark
                // ring across the hose; housing flush on the band; worm screw stainless like the
                // band and sunk into the housing, never a bright brass stub standing off it.
                AddRing(parent, _stainlessMat, pos, a,
                    pipeRadius + 0.0050f, pipeRadius + 0.0006f, width, 18, 0.96f, 0.88f);
                Vector3 housing = pos + radial * (pipeRadius + 0.0080f);
                Quaternion q = Quaternion.LookRotation(a, radial);
                AddBox(parent, _stainlessMat, housing, q,
                    new Vector3(0.015f, 0.010f, width * 1.10f), 0.95f);
                AddHexBolt(parent, _stainlessMat, housing + radial * 0.0042f, tangent,
                    0.0038f, 0.0080f, 0.92f);
            }

            /// <summary>
            /// A hose clamp threaded onto a swept run's own centreline. Callers used to pass a
            /// hand-guessed point and axis, which is how the oil transfer clamps ended up 48 mm
            /// off the tube they were supposed to pinch; sampling the run makes that impossible.
            /// </summary>
            public void AddClampOnCubic(Transform parent, Vector3 p0, Vector3 p1, Vector3 p2,
                Vector3 p3, float pipeRadius, float t, float width = 0.014f)
            {
                float u = Mathf.Clamp01(t);
                Vector3 point = EvalCubic(p0, p1, p2, p3, u);
                Vector3 tangent = EvalCubicTan(p0, p1, p2, p3, u);
                if (tangent.sqrMagnitude < 1e-8f) return;
                AddHoseClamp(parent, point, tangent.normalized, pipeRadius, width);
            }

            public void Flush(EngineWorksRig rig, int layer) => FlushTo(rig.OwnedMeshes, layer, null);

            public void Flush(List<Mesh> ownedMeshes, int layer, List<Renderer> track = null) => FlushTo(ownedMeshes, layer, track);

            private void FlushTo(List<Mesh> ownedMeshes, int layer, List<Renderer> track)
            {
                for (int i = 0; i < _buckets.Count; i++)
                {
                    var b = _buckets[i];
                    if (b.T.Count == 0 || b.Parent == null) continue;
                    var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    if (b.V.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                    mesh.SetVertices(b.V);
                    mesh.SetUVs(0, b.Uv);
                    mesh.SetColors(b.Col);
                    mesh.SetTriangles(b.T, 0);
                    mesh.RecalculateNormals();
                    StationMeshPart(ownedMeshes, $"Detail_{b.Mat.name}", b.Parent, mesh, Vector3.zero, Quaternion.identity, b.Mat, layer, track);
                }
                for (int i = 0; i < _buckets.Count; i++)
                {
                    var b = _buckets[i];
                    b.Parent = null; b.Mat = null;
                    b.V.Clear(); b.Uv.Clear(); b.Col.Clear(); b.T.Clear();
                    _pool.Add(b);
                }
                _buckets.Clear();
            }
        }

        // ── Procedural Mesh Helpers ──────────────────────────────────────────

        private static GameObject StationMeshPart(List<Mesh> ownedMeshes, string name, Transform parent,
            Mesh mesh, Vector3 pos, Quaternion rot, Material mat, int layer, List<Renderer> track = null)
        {
            ownedMeshes.Add(mesh);
            var go = new GameObject(name) { layer = layer };
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot;
            t.localScale = Vector3.one;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.On;
            r.receiveShadows = true;
            if (track != null) track.Add(r);
            return go;
        }

        private static GameObject MeshPart(EngineWorksRig rig, string name, Transform parent,
            Mesh mesh, Vector3 pos, Quaternion rot, Material mat, int layer, List<Renderer> track = null)
            => StationMeshPart(rig.OwnedMeshes, name, parent, mesh, pos, rot, mat, layer, track);

        private static GameObject Prim(string name, Transform parent, PrimitiveType type,
            Vector3 pos, Vector3 scale, Quaternion rot, Material mat, int layer, List<Renderer> track = null)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.layer = layer;
            var c = go.GetComponent<Collider>(); if (c != null) Object.Destroy(c);
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot;
            t.localScale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            if (track != null) track.Add(r);
            return go;
        }

        private static void EmitHexRing(DetailBatch batch, Transform parent, Material mat,
            Vector3 center, Vector3 axis, float ringRadius, int count, float boltR, float boltH)
        {
            var q = Quaternion.FromToRotation(Vector3.forward, axis.normalized);
            for (int i = 0; i < count; i++)
            {
                float a = (i / (float)count) * Mathf.PI * 2f;
                Vector3 p = center + q * new Vector3(Mathf.Cos(a) * ringRadius, Mathf.Sin(a) * ringRadius, 0f);
                batch.AddHexBolt(parent, mat, p, axis, boltR, boltH);
            }
        }

        private static Mesh MakeChamferBox(float w, float h, float d, float bevel)
        {
            float hw = w * 0.5f, hh = h * 0.5f, hd = d * 0.5f;
            float b = Mathf.Min(bevel, Mathf.Min(hw, hh) * 0.45f);
            Vector2[] profile =
            {
                new(-hw + b, -hh), new(hw - b, -hh),
                new(hw, -hh + b),  new(hw, hh - b),
                new(hw - b, hh),   new(-hw + b, hh),
                new(-hw, hh - b),  new(-hw, -hh + b),
            };
            return ExtrudePolygonZ(profile, -hd, hd);
        }

        private static Mesh ExtrudePolygonZ(Vector2[] poly, float z0, float z1)
        {
            int n = poly.Length;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var cols = new List<Color>();
            var tris = new List<int>();

            for (int i = 0; i < n; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % n];
                int idx = verts.Count;
                float aoA = a.y < 0f ? 0.72f : 0.98f;
                float aoB = b.y < 0f ? 0.72f : 0.98f;
                verts.Add(new Vector3(a.x, a.y, z0)); uvs.Add(new Vector2(0, 0)); cols.Add(new Color(aoA, aoA, aoA, 1f));
                verts.Add(new Vector3(b.x, b.y, z0)); uvs.Add(new Vector2(1, 0)); cols.Add(new Color(aoB, aoB, aoB, 1f));
                verts.Add(new Vector3(b.x, b.y, z1)); uvs.Add(new Vector2(1, 1)); cols.Add(new Color(aoB, aoB, aoB, 1f));
                verts.Add(new Vector3(a.x, a.y, z1)); uvs.Add(new Vector2(0, 1)); cols.Add(new Color(aoA, aoA, aoA, 1f));
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
            }

            int c0 = verts.Count;
            verts.Add(new Vector3(0, 0, z0)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(new Color(0.88f, 0.88f, 0.88f, 1f));
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vector3(poly[i].x, poly[i].y, z0));
                uvs.Add(new Vector2(0.5f + poly[i].x, 0.5f + poly[i].y));
                cols.Add(new Color(0.92f, 0.92f, 0.92f, 1f));
            }
            for (int i = 0; i < n; i++)
            {
                tris.Add(c0);
                tris.Add(c0 + 1 + ((i + 1) % n));
                tris.Add(c0 + 1 + i);
            }

            int c1 = verts.Count;
            verts.Add(new Vector3(0, 0, z1)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(new Color(0.88f, 0.88f, 0.88f, 1f));
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vector3(poly[i].x, poly[i].y, z1));
                uvs.Add(new Vector2(0.5f + poly[i].x, 0.5f + poly[i].y));
                cols.Add(new Color(0.92f, 0.92f, 0.92f, 1f));
            }
            for (int i = 0; i < n; i++)
            {
                tris.Add(c1);
                tris.Add(c1 + 1 + i);
                tris.Add(c1 + 1 + ((i + 1) % n));
            }

            EnsureOutwardClosed(verts, tris);
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        public static Mesh MakeLatheZ(Vector2[] rzProfile, int segs = 36, bool capEnds = true)
        {
            int rings = rzProfile.Length;
            var verts = new List<Vector3>(rings * (segs + 1) + 2);
            var uvs = new List<Vector2>(rings * (segs + 1) + 2);
            var cols = new List<Color>(rings * (segs + 1) + 2);
            var tris = new List<int>();

            for (int i = 0; i < rings; i++)
            {
                float r = Mathf.Max(0.004f, rzProfile[i].x);
                float z = rzProfile[i].y;
                float v = i / (float)(rings - 1);
                for (int s = 0; s <= segs; s++)
                {
                    float a = (s / (float)segs) * Mathf.PI * 2f;
                    float sy = Mathf.Sin(a);
                    float ao = Mathf.Lerp(0.72f, 1.0f, sy * 0.5f + 0.5f);
                    verts.Add(new Vector3(Mathf.Cos(a) * r, sy * r, z));
                    uvs.Add(new Vector2(s / (float)segs, v));
                    cols.Add(new Color(ao, ao, ao, 1f));
                }
            }
            for (int i = 0; i < rings - 1; i++)
            {
                for (int s = 0; s < segs; s++)
                {
                    int a = i * (segs + 1) + s;
                    int b = a + 1;
                    int c = a + segs + 1;
                    int d = c + 1;
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                }
            }

            if (capEnds)
            {
                int c0 = verts.Count;
                verts.Add(new Vector3(0f, 0f, rzProfile[0].y)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(Color.white);
                for (int s = 0; s < segs; s++) { tris.Add(c0); tris.Add(s + 1); tris.Add(s); }

                int lastStart = (rings - 1) * (segs + 1);
                int c1 = verts.Count;
                verts.Add(new Vector3(0f, 0f, rzProfile[rings - 1].y)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(Color.white);
                for (int s = 0; s < segs; s++) { tris.Add(c1); tris.Add(lastStart + s); tris.Add(lastStart + s + 1); }
                EnsureOutwardClosed(verts, tris);
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>3D alternating-ridge pleated conical air filter mesh (real radial folds, not a smooth cone).</summary>
        private static Mesh MakePleatedCone(float rBase, float rTip, float length, int pleats = 36)
        {
            int rings = 2;
            int segs = pleats * 2;
            var verts = new List<Vector3>(rings * (segs + 1) + 2);
            var uvs = new List<Vector2>(rings * (segs + 1) + 2);
            var cols = new List<Color>(rings * (segs + 1) + 2);
            var tris = new List<int>();

            for (int i = 0; i < rings; i++)
            {
                float t = i / (float)(rings - 1);
                float z = -t * length;
                float rOuter = Mathf.Lerp(rBase, rTip, t);
                float rInner = rOuter * 0.80f;
                for (int s = 0; s <= segs; s++)
                {
                    bool peak = (s % 2 == 0);
                    float r = peak ? rOuter : rInner;
                    float ao = peak ? 1.0f : 0.62f;
                    float a = (s / (float)segs) * Mathf.PI * 2f;
                    verts.Add(new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, z));
                    uvs.Add(new Vector2(s / (float)segs, t));
                    cols.Add(new Color(ao, ao, ao, 1f));
                }
            }
            for (int s = 0; s < segs; s++)
            {
                int a = s;
                int b = a + 1;
                int c = a + segs + 1;
                int d = c + 1;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }

            int c0 = verts.Count;
            verts.Add(new Vector3(0f, 0f, 0f)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(Color.white);
            for (int s = 0; s < segs; s++) { tris.Add(c0); tris.Add(s + 1); tris.Add(s); }
            int c1 = verts.Count;
            int ls = segs + 1;
            verts.Add(new Vector3(0f, 0f, -length)); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(Color.white);
            for (int s = 0; s < segs; s++) { tris.Add(c1); tris.Add(ls + s); tris.Add(ls + s + 1); }

            EnsureOutwardClosed(verts, tris);
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static Vector3 EvalCubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float it = 1f - t;
            return it * it * it * p0 + 3f * it * it * t * p1 + 3f * it * t * t * p2 + t * t * t * p3;
        }

        private static Vector3 EvalCubicTan(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float it = 1f - t;
            return 3f * it * it * (p1 - p0) + 6f * it * t * (p2 - p1) + 3f * t * t * (p3 - p2);
        }

        /// <summary>
        /// Rotation-Minimizing Frame (parallel transport / Bishop frame) cubic-Bezier tube
        /// with arc-length uniform resampling — guarantees constant circular cross-section
        /// with ZERO twist, compression, or pinching on sharp or vertical bends.
        /// </summary>
        internal static Mesh MakeSweptCubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            float radius, int steps = 18, int sides = 14, bool capEnds = true)
        {
            // Oversample curve to build cumulative arc-length table for even spacing
            const int lutN = 48;
            var lutPos = new Vector3[lutN + 1];
            var lutLen = new float[lutN + 1];
            lutPos[0] = p0;
            float totalLen = 0f;
            for (int i = 1; i <= lutN; i++)
            {
                lutPos[i] = EvalCubic(p0, p1, p2, p3, i / (float)lutN);
                totalLen += Vector3.Distance(lutPos[i - 1], lutPos[i]);
                lutLen[i] = totalLen;
            }

            var centers = new Vector3[steps + 1];
            var tans = new Vector3[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float target = (i / (float)steps) * totalLen;
                int k = 0;
                while (k < lutN - 1 && lutLen[k + 1] < target) k++;
                float seg = Mathf.Max(1e-5f, lutLen[k + 1] - lutLen[k]);
                float t = (k + Mathf.Clamp01((target - lutLen[k]) / seg)) / lutN;
                centers[i] = EvalCubic(p0, p1, p2, p3, t);
                Vector3 tn = EvalCubicTan(p0, p1, p2, p3, t);
                tans[i] = tn.sqrMagnitude > 1e-6f ? tn.normalized : (i > 0 ? tans[i - 1] : Vector3.forward);
            }

            // Initialize first orthonormal frame perpendicular to tans[0]
            Vector3 refUp = Mathf.Abs(Vector3.Dot(tans[0], Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 right = Vector3.Cross(refUp, tans[0]).normalized;
            Vector3 binorm = Vector3.Cross(tans[0], right).normalized;

            var verts = new List<Vector3>((steps + 1) * (sides + 1) + 2);
            var uvs = new List<Vector2>((steps + 1) * (sides + 1) + 2);
            var cols = new List<Color>((steps + 1) * (sides + 1) + 2);
            var tris = new List<int>();

            for (int i = 0; i <= steps; i++)
            {
                if (i > 0)
                {
                    // Parallel transport (Bishop frame): minimal rotation carrying tans[i-1] -> tans[i]
                    Quaternion q = Quaternion.FromToRotation(tans[i - 1], tans[i]);
                    right = (q * right);
                    right -= tans[i] * Vector3.Dot(right, tans[i]);
                    if (right.sqrMagnitude < 1e-6f)
                        right = Vector3.Cross(Mathf.Abs(tans[i].y) > 0.9f ? Vector3.right : Vector3.up, tans[i]);
                    right.Normalize();
                    binorm = Vector3.Cross(tans[i], right).normalized;
                }

                float v = i / (float)steps;
                for (int s = 0; s <= sides; s++)
                {
                    float a = (s / (float)sides) * Mathf.PI * 2f;
                    Vector3 radial = right * Mathf.Cos(a) + binorm * Mathf.Sin(a);
                    float ao = Mathf.Lerp(0.76f, 1.0f, radial.y * 0.5f + 0.5f);
                    verts.Add(centers[i] + radial * radius);
                    uvs.Add(new Vector2(s / (float)sides, v * 2.5f));
                    cols.Add(new Color(ao, ao, ao, 1f));
                }
            }

            for (int i = 0; i < steps; i++)
            {
                for (int s = 0; s < sides; s++)
                {
                    int a = i * (sides + 1) + s;
                    int b = a + 1;
                    int c = a + sides + 1;
                    int d = c + 1;
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                }
            }

            if (capEnds)
            {
                int c0 = verts.Count;
                verts.Add(centers[0]); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(new Color(0.78f, 0.78f, 0.78f, 1f));
                for (int s = 0; s < sides; s++) { tris.Add(c0); tris.Add(s + 1); tris.Add(s); }

                int lastStart = steps * (sides + 1);
                int c1 = verts.Count;
                verts.Add(centers[steps]); uvs.Add(new Vector2(0.5f, 0.5f)); cols.Add(new Color(0.78f, 0.78f, 0.78f, 1f));
                for (int s = 0; s < sides; s++) { tris.Add(c1); tris.Add(lastStart + s); tris.Add(lastStart + s + 1); }
                EnsureOutwardClosed(verts, tris);
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static Mesh MakeSweptTube(Vector3 p0, Vector3 p1, Vector3 p2, float radius,
            int steps = 18, int sides = 14, bool capEnds = true)
        {
            // Exact degree elevation quadratic -> cubic so every caller gets Bishop-frame perfection
            Vector3 c1 = p0 + (p1 - p0) * (2f / 3f);
            Vector3 c2 = p2 + (p1 - p2) * (2f / 3f);
            return MakeSweptCubic(p0, c1, c2, p2, radius, steps, sides, capEnds);
        }

        private static Mesh MakeClosedBeltLoop(Vector2[] centers, float[] radii, float z, float width, float thickness)
        {
            int n = centers.Length;
            var tangents = new float[n];
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Vector2 d = centers[j] - centers[i];
                float dist = Mathf.Max(0.001f, d.magnitude);
                float baseAng = Mathf.Atan2(d.y, d.x);
                float sinAlpha = Mathf.Clamp((radii[i] - radii[j]) / dist, -0.95f, 0.95f);
                tangents[i] = baseAng - Mathf.PI * 0.5f + Mathf.Asin(sinAlpha);
            }

            var path = new List<Vector2>(80);
            var normals = new List<Vector2>(80);
            for (int i = 0; i < n; i++)
            {
                int prev = (i - 1 + n) % n;
                float aStart = tangents[prev];
                float aEnd = tangents[i];
                float sweep = aEnd - aStart;
                while (sweep < 0f) sweep += Mathf.PI * 2f;
                while (sweep >= Mathf.PI * 2f) sweep -= Mathf.PI * 2f;
                int segs = Mathf.Max(5, Mathf.CeilToInt(sweep / 0.18f));
                for (int s = 0; s <= segs; s++)
                {
                    float a = aStart + sweep * (s / (float)segs);
                    Vector2 nrm = new(Mathf.Cos(a), Mathf.Sin(a));
                    path.Add(centers[i] + nrm * radii[i]);
                    normals.Add(nrm);
                }
            }

            int m = path.Count;
            float hz = width * 0.5f;
            var verts = new List<Vector3>(m * 4);
            var uvs = new List<Vector2>(m * 4);
            var cols = new List<Color>(m * 4);
            var tris = new List<int>(m * 24);

            for (int i = 0; i < m; i++)
            {
                Vector2 p = path[i];
                Vector2 nr = normals[i];
                Vector2 pOut = p + nr * thickness;
                float u = (i / (float)m) * 4f;
                verts.Add(new Vector3(p.x, p.y, z - hz));      uvs.Add(new Vector2(u, 0f));    cols.Add(new Color(0.68f, 0.68f, 0.68f, 1f));
                verts.Add(new Vector3(pOut.x, pOut.y, z - hz)); uvs.Add(new Vector2(u, 0.33f)); cols.Add(new Color(0.95f, 0.95f, 0.95f, 1f));
                verts.Add(new Vector3(pOut.x, pOut.y, z + hz)); uvs.Add(new Vector2(u, 0.66f)); cols.Add(new Color(0.95f, 0.95f, 0.95f, 1f));
                verts.Add(new Vector3(p.x, p.y, z + hz));      uvs.Add(new Vector2(u, 1f));    cols.Add(new Color(0.68f, 0.68f, 0.68f, 1f));
            }
            for (int i = 0; i < m; i++)
            {
                int a = i * 4;
                int b = ((i + 1) % m) * 4;
                for (int k = 0; k < 4; k++)
                {
                    int k1 = (k + 1) % 4;
                    tris.Add(a + k); tris.Add(a + k1); tris.Add(b + k1);
                    tris.Add(a + k); tris.Add(b + k1); tris.Add(b + k);
                }
            }
            EnsureOutwardClosed(verts, tris);
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static Mesh MakeToothedDisc(float innerR, float outerR, float thickness, int teeth)
        {
            int pts = teeth * 2;
            var poly = new Vector2[pts];
            for (int i = 0; i < pts; i++)
            {
                float a = (i / (float)pts) * Mathf.PI * 2f;
                float r = (i % 2 == 0) ? outerR : innerR;
                poly[i] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
            }
            return ExtrudePolygonZ(poly, -thickness * 0.5f, thickness * 0.5f);
        }

        // ── Main Entry Point ─────────────────────────────────────────────────

        public static EngineWorksRig Build(in EngineWorksSpec spec, in EngineBalanceSheet sheet,
            bool running, float explode01, Transform parent, int layer,
            float uniformScale = 1f, float restRootY = 0f, float deckClearanceY = -0.394f)
        {
            EnsureMaterials();
            var root = new GameObject("EngineWorksModel") { layer = layer };
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, restRootY, 0f);
            root.transform.localScale = Vector3.one * Mathf.Abs(uniformScale);

            var rig = new EngineWorksRig
            {
                Root = root,
                IsTurbine = spec.config == EngineConfiguration.Turbine,
                RestRootY = restRootY,
                DeckClearanceY = deckClearanceY,
            };

            rig.CrankPivot   = NewGroup("CrankPivot", root.transform, layer);
            rig.OilSumpGroup = NewGroup("OilSumpGroup", root.transform, layer);
            rig.HeadGroup    = NewGroup("HeadGroup", root.transform, layer);
            rig.ShroudGroup  = NewGroup("ShroudGroup", root.transform, layer);
            rig.IntakeGroup  = NewGroup("IntakeGroup", root.transform, layer);
            rig.ExhaustGroup = NewGroup("ExhaustGroup", root.transform, layer);
            rig.CoolingGroup = NewGroup("CoolingGroup", root.transform, layer);
            rig.GuideGroup   = NewGroup("GuideGroup", root.transform, layer);
            rig.GuideGroup.gameObject.SetActive(false);

            var batch = new DetailBatch();

            int cyl = Mathf.Clamp(spec.cylinders, 1, 16);
            float boreScale = spec.boreStroke == EngineBoreStroke.Overbore ? 1.12f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 0.90f : 1.0f);
            float strokeScale = spec.boreStroke == EngineBoreStroke.Overbore ? 0.88f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 1.14f : 1.0f);
            float intakeScale = Mathf.Lerp(0.80f, 1.28f, Mathf.Clamp01((spec.intakeLitres - 0.5f) / 22f));

            if (rig.IsTurbine)
            {
                rig.CrankPivot.localPosition = Vector3.zero;
                BuildTurbine(rig, batch, cyl, boreScale, strokeScale, intakeScale, layer);
                rig.BoundsRadius = Mathf.Clamp(0.95f + cyl * 0.03f, 1.02f, 1.55f);
            }
            else
            {
                rig.CrankPivot.localPosition = new Vector3(0f, CrankY, 0f);
                float length = BuildPistonEngine(rig, batch, spec.config, cyl, boreScale, strokeScale, spec.cooling, intakeScale, layer);
                BuildCooling(rig, batch, spec.cooling, spec.config, length, layer);
                rig.BoundsRadius = Mathf.Clamp(0.88f + length * 0.36f, 0.98f, 1.65f);
            }

            // Flush ALL merged micro-details (hex bolts, washers, ribs, flanges, couplers, clamps)
            batch.Flush(rig, layer);

            rig.RegisterExplode(rig.OilSumpGroup, new Vector3(0f, -0.24f, 0f));
            rig.RegisterExplode(rig.CoolingGroup, new Vector3(0f, 0f, -0.34f));
            if (!rig.IsTurbine)
            {
                rig.RegisterExplode(rig.IntakeGroup, new Vector3(0f, 0.34f, 0f));
                rig.RegisterExplode(rig.ShroudGroup, new Vector3(0f, 0.14f, 0f));
            }
            else
            {
                rig.RegisterExplode(rig.ShroudGroup, new Vector3(0f, 0.24f, 0f));
            }

            AddGuideRod(rig, new Vector3(0f, CrankY - 0.05f, 0f), new Vector3(0f, CrankY - 0.36f, 0f), layer);
            AddGuideRod(rig, new Vector3(0f, 0.14f, 0f), new Vector3(0f, 0.66f, 0f), layer);
            AddGuideRod(rig, new Vector3(0f, 0.02f, -0.24f), new Vector3(0f, 0.02f, -0.82f), layer);

            rig.BakeMinYBounds();
            rig.SetExplode(explode01, true);
            float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
            rig.ApplyStatusTints(sheet.mechRefusals, sheet.airStarved, heatRatio, running, 0f);
            return rig;
        }

        private static Transform NewGroup(string name, Transform parent, int layer)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private static void AddGuideRod(EngineWorksRig rig, Vector3 a, Vector3 b, int layer)
        {
            Vector3 mid = (a + b) * 0.5f;
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 0.05f) return;
            Prim("LeaderLine", rig.GuideGroup, PrimitiveType.Cylinder, mid,
                new Vector3(0.004f, len * 0.5f, 0.004f),
                Quaternion.FromToRotation(Vector3.up, d.normalized), _guideMat, layer);
        }

        private static Transform AddAuxPulley(EngineWorksRig rig, DetailBatch batch, string name, Transform parent,
            Vector2 posXY, float z, float radius, float thickness, float ratio, Material mat, int layer)
        {
            var pivot = NewGroup(name, parent, layer);
            pivot.localPosition = new Vector3(posXY.x, posXY.y, z);

            float ht = thickness * 0.5f;
            // Flanged multi-step pulley lathe centered strictly on local (0, 0, 0)
            MeshPart(rig, "GroovedPulley", pivot,
                MakeLatheZ(new[]
                {
                    new Vector2(radius * 1.06f, -ht),
                    new Vector2(radius * 0.94f, -ht * 0.65f),
                    new Vector2(radius * 0.94f,  ht * 0.65f),
                    new Vector2(radius * 1.06f,  ht),
                }, 32, true), Vector3.zero, Quaternion.identity, mat, layer);

            // Recessed center face + hex nut + marker bolts for clear concentric rotation
            batch.AddDisc(pivot, _darkIronMat, new Vector3(0f, 0f, -ht * 0.85f), Vector3.forward, radius * 0.52f, 0.008f, 18, 0.72f);
            batch.AddHexBolt(pivot, _stainlessMat, new Vector3(0f, 0f, -ht), -Vector3.forward, radius * 0.24f, 0.011f);
            EmitHexRing(batch, pivot, _brassMat, new Vector3(0f, 0f, -ht * 0.95f), -Vector3.forward, radius * 0.42f, 3, 0.006f, 0.006f);

            // Stationary mount boss flush into timing cover
            batch.AddDisc(parent, _darkIronMat, new Vector3(posXY.x, posXY.y, z + thickness * 0.58f),
                Vector3.forward, radius * 0.55f, thickness * 0.65f, 16, 0.74f);

            rig.AuxPulleys.Add(pivot);
            rig.AuxPulleyRatios.Add(ratio);
            return pivot;
        }

        // ── High-Detail Axial Turbine ────────────────────────────────────────

        private static void BuildTurbine(EngineWorksRig rig, DetailBatch batch, int stages,
            float boreScale, float strokeScale, float intakeScale, int layer)
        {
            float len = Mathf.Clamp(1.05f + stages * 0.06f, 1.10f, 1.85f);
            float rad = Mathf.Clamp(0.28f * boreScale + stages * 0.005f, 0.28f, 0.44f);

            MeshPart(rig, "Cradle", rig.OilSumpGroup,
                MakeChamferBox(rad * 1.62f, 0.09f, len * 0.72f, 0.018f),
                new Vector3(0f, -rad - 0.11f, 0f), Quaternion.identity, _darkIronMat, layer);
            for (int r = -1; r <= 1; r++)
                batch.AddBox(rig.OilSumpGroup, _castAlumDarkMat,
                    new Vector3(0f, -rad - 0.105f, r * len * 0.22f), Quaternion.identity,
                    new Vector3(rad * 1.66f, 0.055f, 0.032f), 0.78f);

            float inR = rad * Mathf.Lerp(1.02f, 1.18f, intakeScale * 0.5f);
            MeshPart(rig, "IntakeBell", rig.IntakeGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(inR * 1.14f, -len * 0.54f),
                    new Vector2(inR * 1.00f, -len * 0.44f),
                    new Vector2(rad * 0.94f, -len * 0.32f),
                    new Vector2(rad * 0.88f, -len * 0.22f),
                }, 40, true), Vector3.zero, Quaternion.identity, _machSteelMat, layer, rig.IntakeRenderers);
            EmitHexRing(batch, rig.IntakeGroup, _stainlessMat, new Vector3(0f, 0f, -len * 0.26f), -Vector3.forward, rad * 0.98f, 12, 0.010f, 0.011f);
            rig.RegisterExplode(rig.IntakeGroup, new Vector3(0f, 0f, -0.28f));

            MeshPart(rig, "CompressorCasing", rig.Root.transform,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.95f, -len * 0.28f),
                    new Vector2(rad * 0.89f, -len * 0.14f),
                    new Vector2(rad * 0.84f,  len * 0.04f),
                }, 40, true), Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.KnockRenderers);

            // Stiffening flange rings + bolts on compressor case
            for (int f = 0; f < 3; f++)
            {
                float z = Mathf.Lerp(-len * 0.24f, -len * 0.02f, f / 2f);
                float rr = Mathf.Lerp(rad * 0.95f, rad * 0.87f, f / 2f);
                batch.AddRing(rig.Root.transform, _castAlumDarkMat, new Vector3(0f, 0f, z), Vector3.forward, rr + 0.032f, rr - 0.008f, 0.024f, 32, 0.84f);
                EmitHexRing(batch, rig.Root.transform, _stainlessMat, new Vector3(0f, 0f, z - 0.012f), -Vector3.forward, rr + 0.018f, 12, 0.008f, 0.009f);
            }

            MeshPart(rig, "Combustor", rig.ShroudGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.84f, len * 0.02f),
                    new Vector2(rad * 1.05f, len * 0.09f),
                    new Vector2(rad * 1.07f, len * 0.21f),
                    new Vector2(rad * 0.86f, len * 0.28f),
                }, 40, true), Vector3.zero, Quaternion.identity, _valveMat, layer, rig.KnockRenderers);

            // Copper fuel manifold + clamp brackets
            MeshPart(rig, "FuelManifold", rig.ShroudGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 1.11f, len * 0.13f),
                    new Vector2(rad * 1.15f, len * 0.15f),
                    new Vector2(rad * 1.11f, len * 0.17f),
                }, 36, true), Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
            for (int c = 0; c < 6; c++)
            {
                float a = c * (Mathf.PI * 2f / 6f);
                Vector3 dir = new(Mathf.Cos(a), Mathf.Sin(a), 0f);
                batch.AddBox(rig.ShroudGroup, _stainlessMat,
                    dir * (rad * 1.12f) + new Vector3(0f, 0f, len * 0.15f),
                    Quaternion.AngleAxis(a * Mathf.Rad2Deg, Vector3.forward), new Vector3(0.036f, 0.020f, 0.046f), 0.90f);
            }

            MeshPart(rig, "ExhaustNozzle", rig.ExhaustGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.86f, len * 0.26f),
                    new Vector2(rad * 0.72f, len * 0.42f),
                    new Vector2(rad * 0.54f, len * 0.56f),
                    new Vector2(rad * 0.46f, len * 0.62f),
                }, 40, true), Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
            batch.AddRing(rig.ExhaustGroup, _machSteelMat, new Vector3(0f, 0f, len * 0.28f), Vector3.forward, rad * 0.91f, rad * 0.83f, 0.026f, 36, 0.90f);
            EmitHexRing(batch, rig.ExhaustGroup, _brassMat, new Vector3(0f, 0f, len * 0.268f), -Vector3.forward, rad * 0.88f, 12, 0.008f, 0.009f);
            rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.30f));

            var fan = NewGroup("FanPivot", rig.Root.transform, layer);
            fan.localPosition = new Vector3(0f, 0f, -len * 0.48f);
            rig.FanPivot = fan;

            MeshPart(rig, "SpinnerCone", fan,
                MakeLatheZ(new[]
                {
                    new Vector2(0.008f, -0.14f),
                    new Vector2(rad * 0.22f, -0.05f),
                    new Vector2(rad * 0.28f,  0.04f),
                }, 32, true), Vector3.zero, Quaternion.identity, _machSteelMat, layer);

            int blades = Mathf.Clamp(10 + stages / 2, 10, 18);
            for (int i = 0; i < blades; i++)
            {
                float a = (360f / blades) * i;
                var q = Quaternion.AngleAxis(a, Vector3.forward) * Quaternion.Euler(0f, 28f, 0f);
                Prim("FanBlade", fan, PrimitiveType.Cube,
                    Quaternion.AngleAxis(a, Vector3.forward) * new Vector3(0f, rad * 0.54f, 0f),
                    new Vector3(0.045f * strokeScale, rad * 0.68f, 0.014f), q, _machSteelMat, layer);
            }

            Prim("RotorShaft", rig.CrankPivot, PrimitiveType.Cylinder, Vector3.zero,
                new Vector3(0.085f, len * 0.46f, 0.085f), Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            MeshPart(rig, "OutputGear", rig.CrankPivot,
                MakeToothedDisc(rad * 0.40f, rad * 0.46f, 0.052f, 28),
                new Vector3(0f, 0f, len * 0.65f), Quaternion.identity, _darkIronMat, layer);

            // Braided-style copper feed pipe with Bishop-frame smoothness + hose clamps
            Vector3 fp0 = new(rad * 0.90f, 0.14f, -len * 0.20f);
            Vector3 fp3 = new(rad * 0.84f, 0.10f,  len * 0.20f);
            MeshPart(rig, "CoolingBypass", rig.CoolingGroup,
                MakeSweptCubic(fp0, fp0 + new Vector3(0.20f, 0.08f, 0.08f), fp3 + new Vector3(0.22f, 0.08f, -0.08f), fp3, 0.028f, 20, 14, true),
                Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
            batch.AddClampOnCubic(rig.CoolingGroup, fp0,
                fp0 + new Vector3(0.20f, 0.08f, 0.08f),
                fp3 + new Vector3(0.22f, 0.08f, -0.08f), fp3, 0.028f, 0.12f);
            batch.AddClampOnCubic(rig.CoolingGroup, fp0,
                fp0 + new Vector3(0.20f, 0.08f, 0.08f),
                fp3 + new Vector3(0.22f, 0.08f, -0.08f), fp3, 0.028f, 0.88f);
        }

        // ── High-Detail Compact Piston Engine Layouts ────────────────────────

        private static float BuildPistonEngine(EngineWorksRig rig, DetailBatch batch, EngineConfiguration config,
            int cyl, float boreScale, float strokeScale, EngineCooling cooling, float intakeScale, int layer)
        {
            int perBank = config switch
            {
                EngineConfiguration.V       => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Boxer   => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Opposed => Mathf.Max(1, cyl / 2),
                EngineConfiguration.W       => Mathf.Max(1, cyl / 3),
                _                           => cyl,
            };

            float rawSpacing = Mathf.Lerp(0.19f, 0.145f, Mathf.Clamp01((perBank - 4f) / 4f));
            float spacing = rawSpacing * Mathf.Clamp(boreScale, 0.92f, 1.08f);
            float cylRad = Mathf.Clamp(0.078f * boreScale * (perBank > 6 ? 0.92f : 1.0f), 0.056f, 0.095f);
            float cylLen = 0.23f * strokeScale;
            bool airFins = cooling == EngineCooling.Air;

            float length = config == EngineConfiguration.Radial
                ? 0.48f
                : Mathf.Max(0.46f, (perBank - 1) * spacing + 0.30f);

            float caseW = config switch
            {
                EngineConfiguration.Boxer => 0.36f,
                EngineConfiguration.V     => 0.36f,
                EngineConfiguration.W     => 0.42f,
                _                         => 0.30f,
            };

            // Cast-aluminum crankcase with horizontal & vertical stiffening ribs
            MeshPart(rig, "Crankcase", rig.Root.transform,
                MakeChamferBox(caseW, 0.22f, length, 0.032f),
                new Vector3(0f, CrankY, 0f), Quaternion.identity, _castAlumMat, layer);

            int ribCount = Mathf.Clamp(Mathf.RoundToInt(length / 0.18f), 2, 6);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                float wallX = sx * (caseW * 0.50f + 0.004f);
                // Horizontal casting belt rib
                batch.AddBox(rig.Root.transform, _castAlumDarkMat,
                    new Vector3(wallX, CrankY + 0.01f, 0f), Quaternion.identity, new Vector3(0.014f, 0.022f, length * 0.92f), 0.80f);
                for (int r = 0; r < ribCount; r++)
                {
                    float z = Mathf.Lerp(-length * 0.38f, length * 0.38f, ribCount == 1 ? 0.5f : r / (float)(ribCount - 1));
                    batch.AddBox(rig.Root.transform, _castAlumDarkMat,
                        new Vector3(wallX, CrankY, z), Quaternion.identity, new Vector3(0.016f, 0.17f, 0.018f), 0.78f);
                }
            }

            // Sleek tucked aluminum sump pan flush beneath block (no boxy slab!)
            float sumpY = CrankY - 0.135f;
            float sumpW = config == EngineConfiguration.Opposed ? caseW * 0.90f : caseW * 0.94f;
            float sumpL = length * 0.90f;
            MeshPart(rig, "OilSump", rig.OilSumpGroup,
                MakeChamferBox(sumpW, 0.088f, sumpL, 0.026f),
                new Vector3(0f, sumpY, 0f), Quaternion.identity, _castAlumDarkMat, layer);

            // Sump top mounting flange + perimeter hex bolts
            batch.AddBox(rig.OilSumpGroup, _machSteelMat,
                new Vector3(0f, sumpY + 0.044f, 0f), Quaternion.identity, new Vector3(sumpW + 0.028f, 0.012f, sumpL + 0.028f), 0.86f);
            int sumpBoltsZ = Mathf.Clamp(Mathf.RoundToInt(sumpL / 0.14f), 3, 7);
            for (int sx = -1; sx <= 1; sx += 2)
            for (int i = 0; i < sumpBoltsZ; i++)
            {
                float bz = Mathf.Lerp(-sumpL * 0.44f, sumpL * 0.44f, i / (float)(sumpBoltsZ - 1));
                batch.AddHexBolt(rig.OilSumpGroup, _stainlessMat,
                    new Vector3(sx * (sumpW * 0.50f + 0.006f), sumpY + 0.050f, bz), Vector3.up, 0.0065f, 0.008f);
            }
            // Deep cast cooling fins along bottom of sump
            for (int r = -2; r <= 2; r++)
                batch.AddBox(rig.OilSumpGroup, _darkIronMat,
                    new Vector3(r * sumpW * 0.17f, sumpY - 0.050f, 0f), Quaternion.identity,
                    new Vector3(0.011f, 0.016f, sumpL * 0.82f), 0.72f);
            // 21.7.1 - the drain plug belongs under the pan on its own boss, pointing down.
            // It sat INSIDE the pan pointing forward, so the only part that cleared the hull
            // was the last few millimetres of hex head poking out of the sump's front face:
            // a bright brass stub with nothing behind it, between two cooling fins.
            batch.AddDisc(rig.OilSumpGroup, _castAlumDarkMat,
                new Vector3(sumpW * 0.085f, sumpY - 0.044f, 0f), Vector3.up, 0.017f, 0.012f, 12, 0.84f);
            batch.AddHexBolt(rig.OilSumpGroup, _brassMat,
                new Vector3(sumpW * 0.085f, sumpY - 0.050f, 0f), Vector3.down, 0.011f, 0.010f);

            // Secondary lower oil/coolant transfer pipe clamped along +X crankcase flank (clear of belt!)
            float oilZ0 = -length * 0.34f, oilZ1 = length * 0.32f;
            float oilX = caseW * 0.50f + 0.044f;
            MeshPart(rig, "OilTransferPipe", rig.Root.transform,
                MakeSweptCubic(
                    new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ0),
                    new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ0 + 0.04f),
                    new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ1 - 0.04f),
                    new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ1),
                    0.014f, 16, 12, true),
                Vector3.zero, Quaternion.identity, _copperMat, layer);
            batch.AddClampOnCubic(rig.Root.transform,
                new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ0),
                new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ0 + 0.04f),
                new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ1 - 0.04f),
                new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ1), 0.014f, 0.16f, 0.012f);
            batch.AddClampOnCubic(rig.Root.transform,
                new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ0),
                new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ0 + 0.04f),
                new Vector3(oilX + 0.02f, CrankY - 0.055f, oilZ1 - 0.04f),
                new Vector3(oilX - 0.04f, CrankY - 0.055f, oilZ1), 0.014f, 0.84f, 0.012f);

            // Rear stepped bolted bellhousing collar flush against crankcase centerline
            float rearZ = length * 0.50f;
            MeshPart(rig, "BellhousingCollar", rig.Root.transform,
                MakeLatheZ(new[]
                {
                    new Vector2(0.145f, rearZ - 0.015f),
                    new Vector2(0.245f, rearZ + 0.004f),
                    new Vector2(0.258f, rearZ + 0.012f),
                    new Vector2(0.258f, rearZ + 0.028f),
                    new Vector2(0.215f, rearZ + 0.028f),
                }, 44, true),
                new Vector3(0f, CrankY, 0f), Quaternion.identity, _castAlumMat, layer);
            EmitHexRing(batch, rig.Root.transform, _stainlessMat,
                new Vector3(0f, CrankY, rearZ + 0.028f), Vector3.forward, 0.238f, 10, 0.009f, 0.010f);

            // ALL crank children strictly centered at local (0, 0, z) under CrankPivot (y = CrankY)
            Prim("Crankshaft", rig.CrankPivot, PrimitiveType.Cylinder,
                Vector3.zero, new Vector3(0.060f, length * 0.54f, 0.060f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);

            float flyZ = length * 0.548f;
            MeshPart(rig, "FlywheelRing", rig.CrankPivot,
                MakeToothedDisc(0.200f, 0.228f, 0.036f, 36),
                new Vector3(0f, 0f, flyZ), Quaternion.identity, _darkIronMat, layer);
            // Machined recessed flywheel face + lightening ring + hub bolts
            MeshPart(rig, "FlywheelFace", rig.CrankPivot,
                MakeLatheZ(new[]
                {
                    new Vector2(0.055f, flyZ + 0.006f),
                    new Vector2(0.125f, flyZ + 0.006f),
                    new Vector2(0.145f, flyZ + 0.020f),
                    new Vector2(0.194f, flyZ + 0.020f),
                    new Vector2(0.194f, flyZ - 0.006f),
                }, 40, true), Vector3.zero, Quaternion.identity, _machSteelMat, layer);
            EmitHexRing(batch, rig.CrankPivot, _brassMat, new Vector3(0f, 0f, flyZ + 0.014f), Vector3.forward, 0.090f, 6, 0.010f, 0.010f);

            // Front timing cover hugging the crank-to-tensioner pulley envelope (no tall boxy slab!)
            float frontZ = -length * 0.545f;
            float tcW = Mathf.Min(caseW * 0.94f, 0.34f);
            MeshPart(rig, "TimingCover", rig.Root.transform,
                MakeChamferBox(tcW, 0.215f, 0.030f, 0.036f),
                new Vector3(0f, CrankY + 0.055f, frontZ + 0.032f), Quaternion.identity, _castAlumMat, layer);
            for (int i = 0; i < 6; i++)
            {
                float bx = (i % 2 == 0 ? -1f : 1f) * (tcW * 0.40f);
                float by = CrankY + Mathf.Lerp(-0.02f, 0.135f, (i / 2) / 2f);
                batch.AddHexBolt(rig.Root.transform, _stainlessMat, new Vector3(bx, by, frontZ + 0.017f), -Vector3.forward, 0.006f, 0.008f);
            }

            const float crankPulleyR = 0.095f;
            // Multi-groove V-ribbed crank pulley centered on (0, 0, frontZ)
            MeshPart(rig, "CrankPulley", rig.CrankPivot,
                MakeLatheZ(new[]
                {
                    new Vector2(crankPulleyR * 1.06f, frontZ - 0.020f),
                    new Vector2(crankPulleyR * 0.96f, frontZ - 0.012f),
                    new Vector2(crankPulleyR * 1.02f, frontZ - 0.004f),
                    new Vector2(crankPulleyR * 0.96f, frontZ + 0.004f),
                    new Vector2(crankPulleyR * 1.02f, frontZ + 0.012f),
                    new Vector2(crankPulleyR * 1.06f, frontZ + 0.020f),
                }, 40, true), Vector3.zero, Quaternion.identity, _darkIronMat, layer);
            batch.AddDisc(rig.CrankPivot, _machSteelMat, new Vector3(0f, 0f, frontZ - 0.016f), Vector3.forward, 0.056f, 0.010f, 24, 0.92f);
            batch.AddHexBolt(rig.CrankPivot, _stainlessMat, new Vector3(0f, 0f, frontZ - 0.022f), -Vector3.forward, 0.016f, 0.012f);
            EmitHexRing(batch, rig.CrankPivot, _brassMat, new Vector3(0f, 0f, frontZ - 0.021f), -Vector3.forward, 0.040f, 4, 0.007f, 0.008f);

            Vector2 pCrank = new(0f, CrankY);
            Vector2 pRight = new(0.150f, CrankY + 0.115f);
            Vector2 pTop   = new(0f, CrankY + 0.185f);
            Vector2 pLeft  = new(-0.150f, CrankY + 0.115f);
            const float rRight = 0.044f, rTop = 0.035f, rLeft = 0.048f;
            AddAuxPulley(rig, batch, "AltPulley", rig.Root.transform, pRight, frontZ, rRight, 0.032f, -crankPulleyR / rRight, _machSteelMat, layer);
            AddAuxPulley(rig, batch, "Tensioner", rig.Root.transform, pTop,   frontZ, rTop,   0.030f, -crankPulleyR / rTop,   _darkIronMat, layer);
            AddAuxPulley(rig, batch, "CamPulley", rig.Root.transform, pLeft,  frontZ, rLeft,  0.032f, -crankPulleyR / rLeft,  _machSteelMat, layer);

            MeshPart(rig, "SerpentineBelt", rig.Root.transform,
                MakeClosedBeltLoop(
                    new[] { pCrank, pRight, pTop, pLeft },
                    new[] { crankPulleyR, rRight, rTop, rLeft },
                    frontZ, 0.028f, 0.013f),
                Vector3.zero, Quaternion.identity, _rubberMat, layer);

            if (config == EngineConfiguration.Radial)
            {
                for (int i = 0; i < cyl; i++)
                {
                    float angDeg = (360f / cyl) * i;
                    var rot = Quaternion.AngleAxis(angDeg, Vector3.forward);
                    Vector3 axis = rot * Vector3.up;
                    Vector3 side = rot * Vector3.right;
                    AddSculptedCylinder(rig, batch, new Vector3(0f, CrankY, 0f), axis, side, rot, cylRad, cylLen,
                        i * (Mathf.PI * 2f / cyl), airFins, layer);
                    Vector3 port = new Vector3(0f, CrankY, 0.02f) + axis * (cylLen + 0.04f);
                    Vector3 dst = new Vector3(0f, CrankY, 0.22f) + axis * 0.24f;
                    batch.AddBox(rig.ExhaustGroup, _machSteelMat, port, rot, new Vector3(0.056f, 0.016f, 0.056f), 0.90f);
                    MeshPart(rig, "RadialPipe", rig.ExhaustGroup,
                        MakeSweptCubic(port, port + axis * 0.06f + Vector3.forward * 0.06f, dst - Vector3.forward * 0.08f, dst, 0.022f, 16, 12, true),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                }
                MeshPart(rig, "RadialCollector", rig.ExhaustGroup,
                    MakeLatheZ(new[]
                    {
                        new Vector2(0.24f, 0.20f), new Vector2(0.28f, 0.23f), new Vector2(0.24f, 0.26f)
                    }, 40, true), new Vector3(0f, CrankY, 0f), Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.30f));
                BuildSplitIntake(rig, batch, config, length, intakeScale, layer);
                return length;
            }

            float[] bankAngles = config switch
            {
                EngineConfiguration.Inline  => new[] { 0f },
                EngineConfiguration.V       => new[] { -32f, 32f },
                EngineConfiguration.W       => new[] { -48f, 0f, 48f },
                EngineConfiguration.Boxer   => new[] { -90f, 90f },
                EngineConfiguration.Opposed => new[] { 0f, 180f },
                _                           => new[] { 0f },
            };

            int placed = 0;
            for (int b = 0; b < bankAngles.Length; b++)
            {
                float ang = bankAngles[b];
                var rot = Quaternion.AngleAxis(ang, Vector3.forward);
                Vector3 axis = rot * Vector3.up;
                Vector3 sideDir = rot * Vector3.right;
                int count = (b == bankAngles.Length - 1) ? Mathf.Max(1, cyl - placed) : perBank;
                float zStart = -(count - 1) * spacing * 0.5f;

                var bankCover = NewGroup($"ValveBank_{b}", rig.ShroudGroup, layer);
                var bankExhaust = NewGroup($"ExhaustBank_{b}", rig.ExhaustGroup, layer);
                float outSign = ang < -5f ? -1f : 1f;
                Vector3 bankOrigin = new Vector3(0f, CrankY, 0f);
                Vector3 colStart = bankOrigin + axis * (cylLen * 0.55f) + sideDir * (outSign * 0.24f) + new Vector3(0f, -0.02f, zStart);
                Vector3 colEnd   = bankOrigin + axis * (cylLen * 0.55f) + sideDir * (outSign * 0.24f) + new Vector3(0f, -0.02f, length * 0.44f);

                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    Vector3 origin = bankOrigin + new Vector3(0f, 0f, z);
                    AddSculptedCylinder(rig, batch, origin, axis, sideDir, rot, cylRad, cylLen,
                        (placed + i) * 1.37f, airFins, layer);

                    // Stepped bolted exhaust flange + Bishop-frame mandrel-bent header tube
                    Vector3 port = origin + axis * (cylLen + 0.04f) + sideDir * (outSign * cylRad * 0.85f);
                    Vector3 outDir = sideDir * outSign;
                    batch.AddBox(bankExhaust, _machSteelMat, port, rot, new Vector3(0.020f, 0.056f, 0.062f), 0.88f);
                    batch.AddHexBolt(bankExhaust, _stainlessMat, port + axis * 0.020f + outDir * 0.012f, outDir, 0.005f, 0.007f);
                    batch.AddHexBolt(bankExhaust, _stainlessMat, port - axis * 0.020f + outDir * 0.012f, outDir, 0.005f, 0.007f);

                    Vector3 join = bankOrigin + axis * (cylLen * 0.55f) + outDir * 0.24f + new Vector3(0f, -0.02f, z + 0.04f);
                    Vector3 c1 = port + outDir * 0.085f;
                    Vector3 c2 = join + Vector3.up * 0.065f - Vector3.forward * 0.03f;
                    MeshPart(rig, "HeaderTube", bankExhaust,
                        MakeSweptCubic(port, c1, c2, join, 0.021f, 16, 12, true),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                    // Collector collar ring
                    batch.AddRing(bankExhaust, _darkIronMat, join, Vector3.forward, 0.044f, 0.034f, 0.016f, 16, 0.78f);
                }

                MeshPart(rig, $"Collector_{b}", bankExhaust,
                    MakeSweptCubic(colStart, colStart + Vector3.forward * 0.14f, colEnd - Vector3.forward * 0.14f, colEnd,
                        0.036f, 16, 14, true),
                    Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(bankExhaust, sideDir * (outSign * 0.20f) + axis * 0.08f);

                // Multi-stepped ribbed valve cover + recessed dark trough + perimeter bolts + coil bosses + knurled brass cap
                Vector3 coverPos = bankOrigin + axis * (cylLen + 0.145f);
                float coverLen = count * spacing + 0.06f;
                float coverW = cylRad * 2.25f;
                MeshPart(rig, $"ValveCover_{b}", bankCover,
                    MakeChamferBox(coverW, 0.072f, coverLen, 0.016f),
                    coverPos, rot, _valveMat, layer);
                // Recessed dark trough along valve cover center
                batch.AddBox(bankCover, _valveRecessMat, coverPos + axis * 0.035f, rot,
                    new Vector3(coverW * 0.42f, 0.012f, coverLen * 0.88f), 0.70f);
                // Perimeter hex bolts + raised coil/injector bosses
                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    Vector3 cz = coverPos + new Vector3(0f, 0f, z);
                    batch.AddDisc(bankCover, _darkIronMat, cz + axis * 0.044f, axis, 0.022f, 0.018f, 12, 0.82f);
                    batch.AddHexBolt(bankCover, _stainlessMat, cz + axis * 0.036f + sideDir * (coverW * 0.41f), axis, 0.0055f, 0.008f);
                    batch.AddHexBolt(bankCover, _stainlessMat, cz + axis * 0.036f - sideDir * (coverW * 0.41f), axis, 0.0055f, 0.008f);
                }
                // Knurled stepped brass oil filler cap
                Vector3 capPos = coverPos + axis * 0.046f + new Vector3(0f, 0f, -coverLen * 0.28f);
                batch.AddDisc(bankCover, _brassMat, capPos, axis, 0.026f, 0.022f, 18, 0.96f);
                batch.AddDisc(bankCover, _brassMat, capPos + axis * 0.013f, axis, 0.021f, 0.010f, 10, 1.0f);

                // Capped copper fuel rail with T-junction injector bosses
                Vector3 railPos = coverPos - sideDir * (outSign * cylRad * 1.15f);
                float railHalfLen = count * spacing * 0.44f;
                Prim("FuelRail", bankCover, PrimitiveType.Cylinder,
                    railPos, new Vector3(0.020f, railHalfLen, 0.020f),
                    rot * Quaternion.Euler(90f, 0f, 0f), _copperMat, layer);
                batch.AddDisc(bankCover, _brassMat, railPos + new Vector3(0f, 0f, -railHalfLen), Vector3.forward, 0.015f, 0.016f, 12, 0.96f);
                batch.AddDisc(bankCover, _brassMat, railPos + new Vector3(0f, 0f,  railHalfLen), Vector3.forward, 0.015f, 0.016f, 12, 0.96f);
                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    batch.AddRing(bankCover, _brassMat, railPos + new Vector3(0f, 0f, z - railPos.z), Vector3.forward, 0.017f, 0.009f, 0.020f, 12, 0.92f);
                }

                rig.RegisterExplode(bankCover, axis * 0.18f);
                placed += count;
            }

            BuildSplitIntake(rig, batch, config, length, intakeScale, layer);
            return length;
        }

        private static void AddSculptedCylinder(EngineWorksRig rig, DetailBatch batch, Vector3 origin, Vector3 axis,
            Vector3 side, Quaternion rot, float rad, float len, float phase, bool airFins, int layer)
        {
            Vector3 mid = origin + axis * (len * 0.5f + 0.04f);
            Prim("CylBarrel", rig.Root.transform, PrimitiveType.Cylinder, mid,
                new Vector3(rad * 1.92f, len * 0.5f, rad * 1.92f), rot, _castAlumMat, layer, rig.KnockRenderers);

            Vector3 head = origin + axis * (len + 0.085f);
            MeshPart(rig, "CylHead", rig.HeadGroup,
                MakeChamferBox(rad * 2.28f, 0.064f, rad * 2.15f, 0.013f),
                head, rot, _machSteelMat, layer, rig.KnockRenderers);

            if (airFins)
            {
                for (int f = 0; f < 5; f++)
                {
                    Vector3 fp = origin + axis * (len * (0.18f + f * 0.16f) + 0.04f);
                    batch.AddDisc(rig.CoolingGroup, _darkIronMat, fp, axis, rad * 1.24f, 0.012f, 24, 0.78f);
                }
            }

            Vector3 pBase = origin + axis * (len * 0.54f + 0.04f);
            Vector3 rBase = origin + axis * (len * 0.30f + 0.02f);
            var piston = Prim("Piston", rig.Root.transform, PrimitiveType.Cylinder, pBase,
                new Vector3(rad * 1.46f, 0.036f, rad * 1.46f), rot, _brassMat, layer);
            var rod = Prim("Rod", rig.Root.transform, PrimitiveType.Cube,
                rBase, new Vector3(0.018f, len * 0.38f, 0.018f), rot, _machSteelMat, layer);

            rig.Pistons.Add(piston.transform);
            rig.Rods.Add(rod.transform);
            rig.PistonBasePos.Add(pBase);
            rig.PistonAxis.Add(axis);
            rig.PistonSide.Add(side);
            rig.RodBasePos.Add(rBase);
            rig.RodBaseRot.Add(rot);
            rig.PistonPhase.Add(phase);
            rig.PistonStroke.Add(Mathf.Min(0.024f, len * 0.11f));
        }

        private static void BuildSplitIntake(EngineWorksRig rig, DetailBatch batch, EngineConfiguration config,
            float length, float intakeScale, int layer)
        {
            float y = config == EngineConfiguration.Boxer ? 0.25f
                : config == EngineConfiguration.Radial ? 0.50f
                : 0.40f;
            float baseX = config == EngineConfiguration.Inline ? -0.18f : 0f;
            float plW = 0.17f * Mathf.Clamp(intakeScale, 0.85f, 1.25f);
            float plLen = Mathf.Clamp(length * 0.68f, 0.34f, 0.96f);

            // Ribbed cast-aluminum plenum
            MeshPart(rig, "IntakePlenum", rig.IntakeGroup,
                MakeChamferBox(plW, 0.112f, plLen, 0.024f),
                new Vector3(baseX, y, 0f), Quaternion.identity, _intakeMat, layer, rig.IntakeRenderers);

            // Transverse cast reinforcement ribs + longitudinal split seam flange with hex bolts
            int ribs = Mathf.Clamp(Mathf.RoundToInt(plLen / 0.14f), 3, 7);
            for (int r = 0; r < ribs; r++)
            {
                float rz = Mathf.Lerp(-plLen * 0.40f, plLen * 0.40f, r / (float)(ribs - 1));
                batch.AddBox(rig.IntakeGroup, _castAlumDarkMat,
                    new Vector3(baseX, y + 0.056f, rz), Quaternion.identity, new Vector3(plW * 0.94f, 0.014f, 0.016f), 0.88f);
            }
            for (int sx = -1; sx <= 1; sx += 2)
            {
                batch.AddBox(rig.IntakeGroup, _castAlumDarkMat,
                    new Vector3(baseX + sx * (plW * 0.51f), y, 0f), Quaternion.identity, new Vector3(0.016f, 0.018f, plLen * 0.96f), 0.82f);
                for (int r = 0; r < ribs; r++)
                {
                    float rz = Mathf.Lerp(-plLen * 0.40f, plLen * 0.40f, r / (float)(ribs - 1));
                    batch.AddHexBolt(rig.IntakeGroup, _stainlessMat,
                        new Vector3(baseX + sx * (plW * 0.515f), y + 0.009f, rz), Vector3.up, 0.0055f, 0.007f);
                }
            }
            // MAP/temp sensor boss on plenum top rear
            batch.AddDisc(rig.IntakeGroup, _brassMat, new Vector3(baseX + plW * 0.25f, y + 0.064f, plLen * 0.30f), Vector3.up, 0.016f, 0.024f, 12, 0.94f);

            // Machined bolted rear end-cap
            float rearCapZ = plLen * 0.50f + 0.010f;
            MeshPart(rig, "PlenumRearCap", rig.IntakeGroup,
                MakeChamferBox(plW * 1.05f, 0.118f, 0.022f, 0.020f),
                new Vector3(baseX, y, rearCapZ), Quaternion.identity, _machSteelMat, layer, rig.IntakeRenderers);
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
                batch.AddHexBolt(rig.IntakeGroup, _stainlessMat,
                    new Vector3(baseX + sx * plW * 0.34f, y + sy * 0.032f, rearCapZ + 0.011f), Vector3.forward, 0.007f, 0.009f);

            // Bishop-frame mandrel-bent cross-runners with silicone couplers, hose clamps & bolted port flanges
            bool twin = config == EngineConfiguration.V || config == EngineConfiguration.Boxer || config == EngineConfiguration.W;
            for (int r = -1; r <= 1; r++)
            {
                float z = r * plLen * 0.32f;
                if (twin)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 src = new(baseX + side * plW * 0.42f, y - 0.02f, z);
                        Vector3 dst = new(side * 0.20f, y - 0.18f, z);
                        MeshPart(rig, "Runner", rig.IntakeGroup,
                            MakeSweptCubic(src, src + new Vector3(side * 0.08f, -0.02f, 0f), dst + Vector3.up * 0.09f, dst, 0.023f, 14, 12, true),
                            Vector3.zero, Quaternion.identity, _copperMat, layer, rig.IntakeRenderers);
                        // Silicone coupler sleeve + stainless clamps + bolted head port flange
                        Vector3 r0 = src, r1 = src + new Vector3(side * 0.08f, -0.02f, 0f);
                        Vector3 r2 = dst + Vector3.up * 0.09f, r3 = dst;
                        Vector3 mid = EvalCubic(r0, r1, r2, r3, 0.5f);
                        Vector3 tan = EvalCubicTan(r0, r1, r2, r3, 0.5f).normalized;
                        batch.AddRing(rig.IntakeGroup, _siliconeMat, mid, tan, 0.027f, 0.022f, 0.042f, 14, 0.85f);
                        batch.AddClampOnCubic(rig.IntakeGroup, r0, r1, r2, r3, 0.027f, 0.44f, 0.009f);
                        batch.AddClampOnCubic(rig.IntakeGroup, r0, r1, r2, r3, 0.027f, 0.56f, 0.009f);
                        batch.AddBox(rig.IntakeGroup, _machSteelMat, dst, Quaternion.identity, new Vector3(0.064f, 0.016f, 0.064f), 0.90f);
                        batch.AddHexBolt(rig.IntakeGroup, _stainlessMat, dst + new Vector3(0.021f, 0.008f, 0.021f), Vector3.up, 0.005f, 0.007f);
                        batch.AddHexBolt(rig.IntakeGroup, _stainlessMat, dst + new Vector3(-0.021f, 0.008f, -0.021f), Vector3.up, 0.005f, 0.007f);
                    }
                }
                else
                {
                    Vector3 src = new(baseX, y - 0.04f, z);
                    Vector3 dst = new(0f, y - 0.20f, z);
                    MeshPart(rig, "Runner", rig.IntakeGroup,
                        MakeSweptCubic(src, src + Vector3.down * 0.07f, dst + Vector3.up * 0.08f, dst, 0.025f, 14, 12, true),
                        Vector3.zero, Quaternion.identity, _copperMat, layer, rig.IntakeRenderers);
                    Vector3 r0 = src, r1 = src + Vector3.down * 0.07f;
                    Vector3 r2 = dst + Vector3.up * 0.08f, r3 = dst;
                    Vector3 mid = EvalCubic(r0, r1, r2, r3, 0.5f);
                    Vector3 tan = EvalCubicTan(r0, r1, r2, r3, 0.5f).normalized;
                    batch.AddRing(rig.IntakeGroup, _siliconeMat, mid, tan, 0.029f, 0.024f, 0.040f, 14, 0.85f);
                    batch.AddClampOnCubic(rig.IntakeGroup, r0, r1, r2, r3, 0.029f, 0.5f, 0.010f);
                    batch.AddBox(rig.IntakeGroup, _machSteelMat, dst, Quaternion.identity, new Vector3(0.068f, 0.016f, 0.068f), 0.90f);
                }
            }

            // Bolted throttle body collar + matte silicone coupler + dual stainless worm-gear clamps + 36-pleat conical air filter!
            Vector3 neck = new(baseX, y, -plLen * 0.54f);
            Prim("ThrottleBody", rig.IntakeGroup, PrimitiveType.Cylinder, neck,
                new Vector3(0.106f, 0.040f, 0.106f), Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer, rig.IntakeRenderers);
            EmitHexRing(batch, rig.IntakeGroup, _stainlessMat, neck + new Vector3(0f, 0f, 0.036f), Vector3.forward, 0.056f, 6, 0.006f, 0.008f);

            // Silicone coupler sleeve connecting throttle body to filter collar
            Vector3 coup = neck + new Vector3(0f, 0f, -0.052f);
            batch.AddRing(rig.IntakeGroup, _siliconeMat, coup, Vector3.forward, 0.061f, 0.050f, 0.046f, 24, 0.80f);
            batch.AddHoseClamp(rig.IntakeGroup, coup + new Vector3(0f, 0f,  0.015f), Vector3.forward, 0.061f, 0.012f);
            batch.AddHoseClamp(rig.IntakeGroup, coup + new Vector3(0f, 0f, -0.015f), Vector3.forward, 0.061f, 0.012f);

            // True 3D radially pleated matte crimson-burgundy air filter + darker inner crease bands + spun-metal end cap
            Vector3 fStart = neck + new Vector3(0f, 0f, -0.072f);
            MeshPart(rig, "AirFilterCone", rig.IntakeGroup,
                MakePleatedCone(0.074f, 0.054f, 0.175f, 32),
                fStart, Quaternion.identity, _filterMat, layer, rig.IntakeRenderers);
            // Subtle darker woven inner cuff collar at filter neck
            batch.AddRing(rig.IntakeGroup, _filterDarkMat, fStart + new Vector3(0f, 0f, -0.010f), Vector3.forward, 0.072f, 0.056f, 0.020f, 28, 0.72f);
            batch.AddDisc(rig.IntakeGroup, _stainlessMat, fStart + new Vector3(0f, 0f, -0.178f), Vector3.forward, 0.056f, 0.012f, 28, 0.94f);
            batch.AddHexBolt(rig.IntakeGroup, _darkIronMat, fStart + new Vector3(0f, 0f, -0.184f), -Vector3.forward, 0.011f, 0.008f);
        }

        private static void BuildCooling(EngineWorksRig rig, DetailBatch batch, EngineCooling cooling,
            EngineConfiguration config, float length, int layer)
        {
            if (cooling == EngineCooling.Air) return;

            if (cooling == EngineCooling.RawWater)
            {
                // Sleek compact tucked heat exchanger with cast end-bonnets & dark anodized straps
                float hxLen = Mathf.Clamp(length * 0.46f, 0.24f, 0.48f);
                float hxR = 0.050f;
                Vector3 hxPos = new(0.235f, CrankY - 0.03f, 0f);
                MeshPart(rig, "HeatExchanger", rig.CoolingGroup,
                    MakeLatheZ(new[]
                    {
                        new Vector2(hxR * 0.92f, -hxLen * 0.44f),
                        new Vector2(hxR,          0f),
                        new Vector2(hxR * 0.92f,  hxLen * 0.44f),
                    }, 32, true), hxPos, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
                // Cast aluminum end-bonnets closing both ends cleanly
                batch.AddDisc(rig.CoolingGroup, _castAlumDarkMat, hxPos + new Vector3(0f, 0f, -hxLen * 0.47f), Vector3.forward, hxR * 1.06f, 0.036f, 24, 0.85f);
                batch.AddDisc(rig.CoolingGroup, _castAlumDarkMat, hxPos + new Vector3(0f, 0f,  hxLen * 0.47f), Vector3.forward, hxR * 1.06f, 0.036f, 24, 0.85f);
                // Dark anodized mounting straps
                batch.AddRing(rig.CoolingGroup, _darkIronMat, hxPos + new Vector3(0f, 0f, -hxLen * 0.22f), Vector3.forward, hxR + 0.007f, hxR - 0.002f, 0.018f, 24, 0.78f);
                batch.AddRing(rig.CoolingGroup, _darkIronMat, hxPos + new Vector3(0f, 0f,  hxLen * 0.22f), Vector3.forward, hxR + 0.007f, hxR - 0.002f, 0.018f, 24, 0.78f);

                Vector3 wi0 = hxPos + new Vector3(0f, hxR * 0.8f, -hxLen * 0.36f);
                Vector3 wi3 = new(0.16f, CrankY + 0.04f, -hxLen * 0.24f);
                MeshPart(rig, "WaterPipeIn", rig.CoolingGroup,
                    MakeSweptCubic(wi0, wi0 + Vector3.up * 0.04f, wi3 + new Vector3(0.05f, 0.04f, 0f), wi3, 0.016f, 14, 12, true),
                    Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
                batch.AddClampOnCubic(rig.CoolingGroup, wi0, wi0 + Vector3.up * 0.04f,
                    wi3 + new Vector3(0.05f, 0.04f, 0f), wi3, 0.016f, 0.14f, 0.009f);

                Vector3 wo0 = hxPos + new Vector3(0f, -hxR * 0.7f, hxLen * 0.34f);
                Vector3 wo3 = new(0.16f, CrankY - 0.05f, hxLen * 0.42f);
                MeshPart(rig, "WaterPipeOut", rig.CoolingGroup,
                    MakeSweptCubic(wo0, wo0 + new Vector3(0f, -0.04f, 0.03f), wo3 + new Vector3(0.04f, -0.03f, 0f), wo3, 0.016f, 14, 12, true),
                    Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
                batch.AddClampOnCubic(rig.CoolingGroup, wo0,
                    wo0 + new Vector3(0f, -0.04f, 0.03f), wo3 + new Vector3(0.04f, -0.03f, 0f), wo3,
                    0.016f, 0.14f, 0.009f);
                return;
            }

            // Closed-loop radiator + expansion tank + side-routed Bishop-frame hoses + stainless clamps
            float radZ = -length * 0.72f;
            float radW = config == EngineConfiguration.Boxer ? 0.74f : 0.58f;
            MeshPart(rig, "RadiatorFrame", rig.CoolingGroup,
                MakeChamferBox(radW, 0.44f, 0.072f, 0.016f),
                new Vector3(0f, CrankY + 0.08f, radZ), Quaternion.identity, _darkIronMat, layer, rig.CoolingRenderers);
            Prim("RadiatorCore", rig.CoolingGroup, PrimitiveType.Cube,
                new Vector3(0f, CrankY + 0.08f, radZ - 0.004f), new Vector3(radW - 0.085f, 0.35f, 0.055f),
                Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
            batch.AddDisc(rig.CoolingGroup, _brassMat, new Vector3(radW * 0.40f, CrankY + 0.27f, radZ + 0.07f), Vector3.up, 0.048f, 0.14f, 20, 0.94f);
            batch.AddDisc(rig.CoolingGroup, _darkIronMat, new Vector3(radW * 0.40f, CrankY + 0.345f, radZ + 0.07f), Vector3.up, 0.030f, 0.018f, 12, 0.85f);

            Vector3 uh0 = new(radW * 0.34f, CrankY + 0.22f, radZ + 0.04f);
            Vector3 uh3 = new(0.20f, CrankY + 0.14f, -length * 0.36f);
            MeshPart(rig, "UpperHose", rig.CoolingGroup,
                MakeSweptCubic(uh0, uh0 + Vector3.forward * 0.10f, uh3 - Vector3.forward * 0.10f, uh3, 0.024f, 16, 12, true),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
            batch.AddClampOnCubic(rig.CoolingGroup, uh0, uh0 + Vector3.forward * 0.10f,
                uh3 - Vector3.forward * 0.10f, uh3, 0.024f, 0.10f);
            batch.AddClampOnCubic(rig.CoolingGroup, uh0, uh0 + Vector3.forward * 0.10f,
                uh3 - Vector3.forward * 0.10f, uh3, 0.024f, 0.90f);

            Vector3 lh0 = new(-radW * 0.34f, CrankY - 0.08f, radZ + 0.04f);
            Vector3 lh3 = new(-0.20f, CrankY - 0.06f, -length * 0.36f);
            MeshPart(rig, "LowerHose", rig.CoolingGroup,
                MakeSweptCubic(lh0, lh0 + Vector3.forward * 0.10f, lh3 - Vector3.forward * 0.10f, lh3, 0.024f, 16, 12, true),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
            batch.AddClampOnCubic(rig.CoolingGroup, lh0, lh0 + Vector3.forward * 0.10f,
                lh3 - Vector3.forward * 0.10f, lh3, 0.024f, 0.10f);
            batch.AddClampOnCubic(rig.CoolingGroup, lh0, lh0 + Vector3.forward * 0.10f,
                lh3 - Vector3.forward * 0.10f, lh3, 0.024f, 0.90f);
        }

        // ════════════════════════════════════════════════════════════════════
        //  PHYSICAL ENGINE WORKS STATION (19.0.2)
        //  Reuses persistent PBR caches, DetailBatch, MakeChamferBox, and
        //  Bishop-frame MakeSweptCubic tubes — zero new Perlin loops, zero
        //  draw-call bloat, positive scales only, flush floor seating.
        // ════════════════════════════════════════════════════════════════════

        public sealed class EngineWorksStationRig
        {
            public GameObject Root;
            public Transform StandPivot;
            public Transform BaseGroup;
            public Transform GantryGroup;
            public Transform CabinetGroup;
            public Transform ConsoleGroup;
            public readonly List<Renderer> StatusRenderers = new();
            public readonly List<Renderer> ScreenRenderers = new();
            public readonly List<Mesh> OwnedMeshes = new();
            public EngineWorksRig PreviewRig;
            public int LastSpecHash;
            public int LastStatusMode = -1;
            public float TurnAngle;

            private static MaterialPropertyBlock _mpb;
            private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
            private static readonly int ColorId = Shader.PropertyToID("_Color");
            private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

            /// <summary>Rebuilds the compact miniature engine preview ONLY when the spec signature changes.</summary>
            public void UpdatePreview(in EngineWorksSpec spec, in EngineBalanceSheet sheet, bool running, int layer)
            {
                if (StandPivot == null) return;
                unchecked
                {
                    int h = 17;
                    h = h * 31 + (int)spec.scale;
                    h = h * 31 + (int)spec.config;
                    h = h * 31 + spec.cylinders;
                    h = h * 31 + (int)spec.cooling;
                    h = h * 31 + (int)spec.boreStroke;
                    h = h * 31 + Mathf.RoundToInt(spec.intakeLitres * 10f);
                    if (h == LastSpecHash && PreviewRig != null) return;
                    LastSpecHash = h;
                }

                PreviewRig?.Dispose();
                PreviewRig = null;

                // Canonical mini build, then dynamically fitted to ~0.34 cell diameter so all
                // 4 scales & 7 layouts frame cleanly on the turntable without clipping the gantry.
                PreviewRig = Build(in spec, in sheet, running, 0f, StandPivot, layer,
                    uniformScale: 0.16f, restRootY: 0f, deckClearanceY: -0.05f);
                if (PreviewRig == null || PreviewRig.Root == null) return;

                float radius = Mathf.Max(0.85f, PreviewRig.BoundsRadius);
                float tierBias = spec.scale switch
                {
                    EngineScale.Small   => 0.78f,
                    EngineScale.Medium  => 0.90f,
                    EngineScale.Large   => 1.02f,
                    EngineScale.Massive => 1.12f,
                    _                   => 0.90f,
                };
                float targetScale = Mathf.Clamp((0.185f * tierBias) / radius, 0.11f, 0.21f);
                PreviewRig.Root.transform.localScale = Vector3.one * targetScale;

                // Ground the miniature flush onto the cradle top pad (y = 0.025 in StandPivot space).
                float minY = float.PositiveInfinity;
                var renderers = PreviewRig.Root.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var mf = renderers[i].GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    Bounds mb = mf.sharedMesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 wp = renderers[i].transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                        Vector3 lp = StandPivot.InverseTransformPoint(wp);
                        if (lp.y < minY) minY = lp.y;
                    }
                }
                if (!float.IsInfinity(minY) && !float.IsNaN(minY))
                {
                    Vector3 p = PreviewRig.Root.transform.localPosition;
                    p.y += 0.026f - minY;
                    PreviewRig.Root.transform.localPosition = p;
                }
            }

            /// <summary>Updates slim status beacon strip, column beacon & console tint on state change.</summary>
            public void ApplyStatus(bool testRunning, bool faultOrStarved)
            {
                int mode = testRunning ? 2 : (faultOrStarved ? 1 : 0);
                if (mode == LastStatusMode) return;
                LastStatusMode = mode;

                Color baseCol = mode switch
                {
                    2 => new Color(0.20f, 0.84f, 0.56f), // emerald — active test run
                    1 => new Color(0.96f, 0.64f, 0.22f), // amber — mechanical refusal / air starved
                    _ => new Color(0.26f, 0.66f, 0.78f), // muted cyan/slate — idle ready
                };
                Color emitCol = baseCol * (mode == 2 ? 0.92f : mode == 1 ? 0.78f : 0.45f);
                Color screenEmit = mode switch
                {
                    2 => new Color(0.42f, 0.90f, 0.68f),
                    1 => new Color(0.96f, 0.70f, 0.36f),
                    _ => new Color(0.46f, 0.74f, 0.86f),
                };

                if (_mpb == null) _mpb = new MaterialPropertyBlock();
                for (int i = 0; i < StatusRenderers.Count; i++)
                {
                    var r = StatusRenderers[i];
                    if (r == null) continue;
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, baseCol);
                    _mpb.SetColor(ColorId, baseCol);
                    _mpb.SetColor(EmissionColorId, emitCol);
                    r.SetPropertyBlock(_mpb);
                }
                for (int i = 0; i < ScreenRenderers.Count; i++)
                {
                    var r = ScreenRenderers[i];
                    if (r == null) continue;
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(EmissionColorId, screenEmit);
                    r.SetPropertyBlock(_mpb);
                }
            }

            /// <summary>Gentle test-run animation called on the existing 0.2 s FixedUpdate cadence.</summary>
            public void StepTestRun(float dt, float rpm, bool testRunning, float heatRatio01,
                EngineRefusalFlags refusals, bool airStarved)
            {
                if (StandPivot != null)
                {
                    if (testRunning)
                        TurnAngle = Mathf.Repeat(TurnAngle + dt * 26f, 360f);
                    else
                        TurnAngle = Mathf.MoveTowardsAngle(TurnAngle, 0f, dt * 60f);
                    StandPivot.localRotation = Quaternion.Euler(0f, TurnAngle, 0f);
                }
                if (PreviewRig != null)
                {
                    if (testRunning)
                        PreviewRig.StepAnimation(dt, rpm, true);
                    PreviewRig.ApplyStatusTints(refusals, airStarved, heatRatio01, testRunning, dt);
                }
            }

            public void Dispose()
            {
                PreviewRig?.Dispose();
                PreviewRig = null;
                if (Root != null)
                {
                    if (Application.isPlaying) Object.Destroy(Root);
                    else Object.DestroyImmediate(Root);
                }
                Root = null;
                for (int i = 0; i < OwnedMeshes.Count; i++)
                {
                    if (OwnedMeshes[i] == null) continue;
                    if (Application.isPlaying) Object.Destroy(OwnedMeshes[i]);
                    else Object.DestroyImmediate(OwnedMeshes[i]);
                }
                OwnedMeshes.Clear();
            }
        }

        /// <summary>Builds the physical Engine Works fabrication station scaled cleanly to <paramref name="cellSize"/>.
        /// Local +Z is the front operator face (console pedestal, bumpers, open stand access).</summary>
        public static EngineWorksStationRig BuildStation(Transform parent, int layer, float cellSize)
        {
            EnsureMaterials();
            float cs = Mathf.Max(0.4f, cellSize);
            var root = new GameObject("EngineWorksStationModel") { layer = layer };
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localScale = Vector3.one * cs;

            var rig = new EngineWorksStationRig { Root = root };
            rig.BaseGroup    = NewGroup("BaseFrame", root.transform, layer);
            rig.GantryGroup  = NewGroup("HoistGantry", root.transform, layer);
            rig.CabinetGroup = NewGroup("PartsBayCabinet", root.transform, layer);
            rig.ConsoleGroup = NewGroup("OperatorConsole", root.transform, layer);
            rig.StandPivot   = NewGroup("StandPivot", root.transform, layer);

            var batch = new DetailBatch();
            var m = rig.OwnedMeshes;

            // ── 1) Heavy Chamfered Base Frame, Anchor Feet & Bumpers ─────────
            // Grounded dead flush at y = -0.50 in canonical cell units.
            StationMeshPart(m, "BasePlinth", rig.BaseGroup,
                MakeChamferBox(0.90f, 0.085f, 0.90f, 0.018f),
                new Vector3(0f, -0.440f, 0f), Quaternion.identity, _darkIronMat, layer);
            StationMeshPart(m, "LowerSkirt", rig.BaseGroup,
                MakeChamferBox(0.84f, 0.025f, 0.84f, 0.008f),
                new Vector3(0f, -0.487f, 0f), Quaternion.identity, _castAlumDarkMat, layer);

            float[] footPos = { -0.415f, 0.415f };
            for (int fx = 0; fx < 2; fx++)
            for (int fz = 0; fz < 2; fz++)
            {
                Vector3 fp = new(footPos[fx], -0.486f, footPos[fz]);
                batch.AddBox(rig.BaseGroup, _darkIronMat, fp, Quaternion.identity, new Vector3(0.13f, 0.028f, 0.13f), 0.82f);
                // 4 corner anchor bolts per foot (outer corners)
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, fp + new Vector3( 0.042f, 0.014f,  0.042f), Vector3.up, 0.011f, 0.012f, 0.96f);
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, fp + new Vector3(-0.042f, 0.014f,  0.042f), Vector3.up, 0.011f, 0.012f, 0.96f);
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, fp + new Vector3( 0.042f, 0.014f, -0.042f), Vector3.up, 0.011f, 0.012f, 0.96f);
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, fp + new Vector3(-0.042f, 0.014f, -0.042f), Vector3.up, 0.011f, 0.012f, 0.96f);
            }

            // Front (+Z) rubber bumpers & subtle muted brass/amber lip strips
            batch.AddBox(rig.BaseGroup, _rubberMat, new Vector3(-0.36f, -0.436f, 0.456f), Quaternion.identity, new Vector3(0.16f, 0.048f, 0.026f), 0.88f);
            batch.AddBox(rig.BaseGroup, _rubberMat, new Vector3( 0.36f, -0.436f, 0.456f), Quaternion.identity, new Vector3(0.16f, 0.048f, 0.026f), 0.88f);
            batch.AddBox(rig.BaseGroup, _brassMat,  new Vector3( 0.00f, -0.402f, 0.448f), Quaternion.identity, new Vector3(0.56f, 0.014f, 0.018f), 0.85f);
            batch.AddBox(rig.BaseGroup, _brassMat,  new Vector3( 0.00f, -0.402f,-0.448f), Quaternion.identity, new Vector3(0.76f, 0.014f, 0.018f), 0.80f);

            // ── 2) Recessed Brushed-Steel Dyno Deck & Turntable Stand ────────
            StationMeshPart(m, "DynoDeck", rig.BaseGroup,
                MakeChamferBox(0.84f, 0.032f, 0.84f, 0.009f),
                new Vector3(0f, -0.386f, 0f), Quaternion.identity, _machSteelMat, layer);

            // Subtle longitudinal T-slot guide rails & bolted end clamps
            for (int r = -2; r <= 2; r++)
            {
                float rz = -0.02f;
                float rx = r * 0.14f;
                if (Mathf.Abs(rx) > 0.30f) continue;
                batch.AddBox(rig.BaseGroup, _darkIronMat, new Vector3(rx, -0.368f, rz), Quaternion.identity, new Vector3(0.018f, 0.010f, 0.66f), 0.86f);
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, new Vector3(rx, -0.363f, -0.32f), Vector3.up, 0.008f, 0.008f, 0.94f);
                batch.AddHexBolt(rig.BaseGroup, _stainlessMat, new Vector3(rx, -0.363f,  0.28f), Vector3.up, 0.008f, 0.008f, 0.94f);
            }

            // Central turntable base ring (fixed) + rotating StandPivot cradle
            batch.AddRing(rig.BaseGroup, _darkIronMat, new Vector3(0.04f, -0.362f, 0.01f), Vector3.up, 0.21f, 0.16f, 0.022f, 24, 0.88f);
            rig.StandPivot.localPosition = new Vector3(0.04f, -0.340f, 0.01f);
            batch.AddDisc(rig.StandPivot, _castAlumDarkMat, Vector3.zero, Vector3.up, 0.175f, 0.022f, 24, 0.92f);
            batch.AddRing(rig.StandPivot, _stainlessMat, new Vector3(0f, 0.012f, 0f), Vector3.up, 0.172f, 0.145f, 0.012f, 24, 0.95f);
            for (int a = 0; a < 4; a++)
            {
                float ang = a * 90f + 45f;
                Quaternion rq = Quaternion.Euler(0f, ang, 0f);
                batch.AddBox(rig.StandPivot, _castAlumMat, rq * new Vector3(0.115f, 0.020f, 0f), rq, new Vector3(0.095f, 0.016f, 0.036f), 0.92f);
                batch.AddDisc(rig.StandPivot, _brassMat, rq * new Vector3(0.145f, 0.020f, 0f), Vector3.up, 0.015f, 0.024f, 10, 0.92f);
            }

            // ── 3) Rigid A-Frame Overhead Gantry, Trolley & Winch Hook ───────
            float[] colX = { -0.39f, 0.39f };
            for (int c = 0; c < 2; c++)
            {
                float cx = colX[c];
                // Main vertical box column
                StationMeshPart(m, $"GantryCol_{c}", rig.GantryGroup,
                    MakeChamferBox(0.068f, 0.77f, 0.072f, 0.012f),
                    new Vector3(cx, 0.010f, -0.08f), Quaternion.identity, _castAlumDarkMat, layer);
                // Rear angled A-frame diagonal brace (-Z)
                batch.AddBox(rig.GantryGroup, _darkIronMat,
                    new Vector3(cx, -0.02f, -0.23f), Quaternion.Euler(24f, 0f, 0f),
                    new Vector3(0.044f, 0.72f, 0.048f), 0.86f);
                // Base gusset plate + bolts
                batch.AddBox(rig.GantryGroup, _darkIronMat,
                    new Vector3(cx, -0.34f, -0.08f), Quaternion.identity, new Vector3(0.096f, 0.070f, 0.11f), 0.84f);
                batch.AddHexBolt(rig.GantryGroup, _stainlessMat, new Vector3(cx + (c == 0 ? -0.034f : 0.034f), -0.32f, -0.04f),
                    c == 0 ? Vector3.left : Vector3.right, 0.009f, 0.009f, 0.95f);
                // Upper gusset collar + bolts
                batch.AddBox(rig.GantryGroup, _darkIronMat,
                    new Vector3(cx, 0.34f, -0.08f), Quaternion.identity, new Vector3(0.088f, 0.082f, 0.105f), 0.86f);
                batch.AddHexBolt(rig.GantryGroup, _stainlessMat, new Vector3(cx, 0.34f, -0.024f), Vector3.forward, 0.009f, 0.009f, 0.95f);
            }

            // Rear cross tie-beam between A-frame legs
            batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(0f, 0.16f, -0.28f), Quaternion.identity, new Vector3(0.76f, 0.042f, 0.042f), 0.84f);
            // Overhead I-beam hoist bridge (web + top/bottom flanges + end caps)
            StationMeshPart(m, "HoistBeamWeb", rig.GantryGroup,
                MakeChamferBox(0.86f, 0.088f, 0.068f, 0.010f),
                new Vector3(0f, 0.405f, -0.08f), Quaternion.identity, _castAlumDarkMat, layer);
            batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(0f, 0.452f, -0.08f), Quaternion.identity, new Vector3(0.88f, 0.020f, 0.115f), 0.90f);
            batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(0f, 0.358f, -0.08f), Quaternion.identity, new Vector3(0.88f, 0.018f, 0.105f), 0.82f);

            // Beam flange hex bolts & stiffener ribs
            for (int ri = -2; ri <= 2; ri++)
            {
                float rx = ri * 0.16f;
                batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(rx, 0.405f, -0.08f), Quaternion.identity, new Vector3(0.012f, 0.082f, 0.086f), 0.88f);
                batch.AddHexBolt(rig.GantryGroup, _stainlessMat, new Vector3(rx, 0.405f, -0.040f), Vector3.forward, 0.008f, 0.008f, 0.96f);
            }

            // Rail-mounted hoist trolley, winch drum, cable & forged hook
            batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(0.04f, 0.332f, -0.04f), Quaternion.identity, new Vector3(0.16f, 0.056f, 0.12f), 0.90f);
            batch.AddDisc(rig.GantryGroup, _stainlessMat, new Vector3(0.04f, 0.326f, -0.04f), Vector3.right, 0.036f, 0.072f, 16, 0.94f);
            batch.AddBox(rig.GantryGroup, _stainlessMat, new Vector3(0.04f, 0.228f, -0.04f), Quaternion.identity, new Vector3(0.010f, 0.16f, 0.010f), 0.92f);
            batch.AddDisc(rig.GantryGroup, _brassMat, new Vector3(0.04f, 0.145f, -0.04f), Vector3.up, 0.020f, 0.026f, 12, 0.94f);
            // Forged steel hook ring tucked safely above the miniature preview envelope
            batch.AddRing(rig.GantryGroup, _machSteelMat, new Vector3(0.04f, 0.118f, -0.04f), Vector3.forward, 0.024f, 0.014f, 0.012f, 14, 0.95f);

            // Slim front gantry status beacon strip + right column beacon dome (MPB-driven)
            StationMeshPart(m, "StatusStrip", rig.GantryGroup,
                MakeChamferBox(0.52f, 0.016f, 0.018f, 0.004f),
                new Vector3(0f, 0.405f, -0.034f), Quaternion.identity, _stationBeaconMat, layer, rig.StatusRenderers);
            StationMeshPart(m, "BeaconDome", rig.GantryGroup,
                MakeChamferBox(0.050f, 0.058f, 0.050f, 0.014f),
                new Vector3(0.39f, 0.490f, -0.08f), Quaternion.identity, _stationBeaconMat, layer, rig.StatusRenderers);

            // Compact overhead warm work lamp hood (emissive lens only — zero dynamic shadows)
            batch.AddBox(rig.GantryGroup, _darkIronMat, new Vector3(-0.18f, 0.340f, 0.01f), Quaternion.Euler(22f, 0f, 0f), new Vector3(0.11f, 0.024f, 0.068f), 0.88f);
            StationMeshPart(m, "WorkLampLens", rig.GantryGroup,
                MakeChamferBox(0.088f, 0.010f, 0.048f, 0.003f),
                new Vector3(-0.18f, 0.326f, 0.016f), Quaternion.Euler(22f, 0f, 0f), _stationLampMat, layer);

            // ── 4) Integrated Parts Bay Cabinet + Swept Copper Manifold ──────
            Vector3 cabPos = new(-0.31f, -0.195f, -0.18f);
            StationMeshPart(m, "PartsBayBody", rig.CabinetGroup,
                MakeChamferBox(0.20f, 0.35f, 0.38f, 0.014f),
                cabPos, Quaternion.identity, _darkIronMat, layer);
            // 3 ribbed steel drawer fronts facing +X toward the central assembly deck
            for (int d = 0; d < 3; d++)
            {
                float dy = -0.295f + d * 0.10f;
                batch.AddBox(rig.CabinetGroup, _castAlumMat, new Vector3(-0.206f, dy, -0.18f), Quaternion.identity, new Vector3(0.016f, 0.080f, 0.32f), 0.92f);
                batch.AddBox(rig.CabinetGroup, _stainlessMat, new Vector3(-0.194f, dy + 0.012f, -0.18f), Quaternion.identity, new Vector3(0.012f, 0.012f, 0.13f), 0.96f);
                batch.AddDisc(rig.CabinetGroup, _brassMat, new Vector3(-0.196f, dy + 0.012f, -0.055f), Vector3.right, 0.008f, 0.010f, 8, 0.94f);
            }
            // Top chamfered rubber work mat lip on cabinet
            batch.AddBox(rig.CabinetGroup, _rubberMat, new Vector3(-0.31f, -0.016f, -0.18f), Quaternion.identity, new Vector3(0.19f, 0.014f, 0.36f), 0.85f);

            // Swept Bishop-frame copper pneumatic/lubricant manifold pipes + clamps + brass gauge
            Vector3 cp0 = new(-0.21f, -0.08f, -0.03f);
            Vector3 cp3 = new(-0.08f, -0.34f, -0.08f);
            StationMeshPart(m, "ManifoldPipeA", rig.CabinetGroup,
                MakeSweptCubic(cp0, cp0 + new Vector3(0.09f, -0.02f, 0.02f), cp3 + new Vector3(-0.04f, 0.14f, 0.02f), cp3, 0.013f, 16, 10, true),
                Vector3.zero, Quaternion.identity, _copperMat, layer);
            batch.AddClampOnCubic(rig.CabinetGroup, cp0,
                cp0 + new Vector3(0.09f, -0.02f, 0.02f), cp3 + new Vector3(-0.04f, 0.14f, 0.02f), cp3,
                0.013f, 0.10f, 0.010f);
            batch.AddClampOnCubic(rig.CabinetGroup, cp0,
                cp0 + new Vector3(0.09f, -0.02f, 0.02f), cp3 + new Vector3(-0.04f, 0.14f, 0.02f), cp3,
                0.013f, 0.90f, 0.010f);

            Vector3 lp0 = new(-0.21f, -0.13f, -0.09f);
            Vector3 lp3 = new(-0.11f, -0.34f, -0.14f);
            StationMeshPart(m, "ManifoldPipeB", rig.CabinetGroup,
                MakeSweptCubic(lp0, lp0 + new Vector3(0.07f, -0.04f, 0f), lp3 + new Vector3(-0.02f, 0.11f, 0f), lp3, 0.010f, 14, 10, true),
                Vector3.zero, Quaternion.identity, _stainlessMat, layer);
            // Brass pressure gauge mounted on cabinet front corner (+Z)
            batch.AddDisc(rig.CabinetGroup, _brassMat, new Vector3(-0.26f, -0.04f, 0.014f), Vector3.forward, 0.032f, 0.022f, 16, 0.96f);
            batch.AddDisc(rig.CabinetGroup, _machSteelMat, new Vector3(-0.26f, -0.04f, 0.026f), Vector3.forward, 0.024f, 0.006f, 16, 0.98f);

            // ── 5) Front-Right Angled Operator Console Pedestal (+Z face) ─────
            Vector3 conBase = new(0.28f, -0.37f, 0.27f);
            batch.AddBox(rig.ConsoleGroup, _darkIronMat, conBase + new Vector3(0f, 0.02f, 0f), Quaternion.identity, new Vector3(0.14f, 0.04f, 0.14f), 0.86f);
            StationMeshPart(m, "ConsolePost", rig.ConsoleGroup,
                MakeChamferBox(0.076f, 0.29f, 0.076f, 0.012f),
                conBase + new Vector3(0f, 0.17f, 0f), Quaternion.identity, _castAlumDarkMat, layer);

            // Angled control lectern pitched toward player standing on +Z
            Quaternion tilt = Quaternion.Euler(-28f, -14f, 0f);
            Vector3 headPos = conBase + new Vector3(0f, 0.34f, 0.018f);
            StationMeshPart(m, "ConsoleHousing", rig.ConsoleGroup,
                MakeChamferBox(0.24f, 0.16f, 0.072f, 0.014f),
                headPos, tilt, _darkIronMat, layer);
            // Subtle backlit dark-slate console screen (low-glare diagnostic texture)
            StationMeshPart(m, "ConsoleScreen", rig.ConsoleGroup,
                MakeChamferBox(0.195f, 0.10f, 0.012f, 0.002f),
                headPos + tilt * new Vector3(0f, 0.016f, 0.036f), tilt, _stationScreenMat, layer, rig.ScreenRenderers);
            // Tactile buttons + brass emergency-stop collar below the screen
            batch.AddDisc(rig.ConsoleGroup, _filterMat, headPos + tilt * new Vector3(0.068f, -0.052f, 0.040f), tilt * Vector3.forward, 0.015f, 0.014f, 12, 0.94f);
            batch.AddRing(rig.ConsoleGroup, _brassMat,  headPos + tilt * new Vector3(0.068f, -0.052f, 0.038f), tilt * Vector3.forward, 0.020f, 0.015f, 0.008f, 12, 0.92f);
            batch.AddBox(rig.ConsoleGroup, _stainlessMat, headPos + tilt * new Vector3(-0.048f, -0.052f, 0.039f), tilt, new Vector3(0.028f, 0.014f, 0.010f), 0.95f);
            batch.AddBox(rig.ConsoleGroup, _machSteelMat, headPos + tilt * new Vector3(-0.010f, -0.052f, 0.039f), tilt, new Vector3(0.028f, 0.014f, 0.010f), 0.95f);

            // Flush all merged micro-details into minimal draw calls
            batch.Flush(m, layer);

            // Initial idle status tint
            rig.ApplyStatus(false, false);
            return rig;
        }
    }
}
