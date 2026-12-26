// Assets/Scripts/VoxelEngine/Maritime/EngineWorksMeshBuilder.cs
//
// Sculpted, winding-verified procedural 3D engine assembly builder (18.48.3).
// - Single CrankY centerline: CrankPivot and every aux pulley spin strictly around
//   their own local (0, 0, 0) Z axis (zero off-center/oval wobble).
// - Dynamic exact-bounds MinY lift: smoothly raises Root during Exploded view so
//   NO sub-assembly ever clips into the dyno plinth or block floor.
// - Bank-local piston/rod kinematics strictly confined inside every cylinder bore.
// - Closed continuous serpentine belt loop tangent-wrapped around all front pulleys,
//   watertight capped tubes & rear plenum plate, bolted port flanges, and rear
//   bellhousing collar framing the flywheel flush with the block.
// - Outward-verified winding, forced opaque URP Lit materials, zero negative scales,
//   zero Update() loops, zero per-frame allocations, and leak-free Dispose().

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

        // Baked exact per-renderer vertical bounds for zero-allocation exploded MinY lift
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
        public float DeckClearanceY = -0.398f;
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

        /// <summary>
        /// One-time bake of exact renderer local bounding minima and their exploding
        /// ancestor chain so SetExplode computes exact assembly MinY with zero allocations.
        /// </summary>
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

                Mesh mesh = null;
                var mf = rend.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
                if (mesh == null) continue;

                Bounds lb = mesh.bounds;
                Vector3 c = lb.center;
                Vector3 e = lb.extents;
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

            // Lift Root smoothly so lowest sub-assembly NEVER touches or sinks into the deck/floor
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
                new Color(0.42f, 0.36f, 0.32f),
                new Color(0.92f, 0.36f, 0.12f),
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
            // Pure centered local Z-axis rotation — zero wobble, zero oval swing
            if (CrankPivot != null) CrankPivot.localRotation = Quaternion.AngleAxis(deg, Vector3.forward);
            if (FanPivot != null) FanPivot.localRotation = Quaternion.AngleAxis(-deg * (IsTurbine ? 1.8f : 1.0f), Vector3.forward);

            for (int i = 0; i < AuxPulleys.Count; i++)
            {
                var pulley = AuxPulleys[i];
                if (pulley != null)
                    pulley.localRotation = Quaternion.AngleAxis(deg * AuxPulleyRatios[i], Vector3.forward);
            }

            // Strictly bank-local bore kinematics so pistons & rods never leave their cylinder barrels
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

        private static Material _castAlumMat, _machSteelMat, _darkIronMat, _rubberMat;
        private static Material _copperMat, _exhaustMat, _intakeMat, _valveMat, _filterMat, _brassMat, _guideMat;
        private static Texture2D _texAlum, _texSteel, _texIron, _texRubber, _texFilter;
        private static Shader _cachedShader;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCachedAssets()
        {
            _castAlumMat = _machSteelMat = _darkIronMat = _rubberMat = null;
            _copperMat = _exhaustMat = _intakeMat = _valveMat = _filterMat = _brassMat = _guideMat = null;
            _texAlum = _texSteel = _texIron = _texRubber = _texFilter = null;
            _cachedShader = null;
        }

        private static Texture2D MakeNoiseTex(int size, float baseVal, float contrast, bool directional, bool pleated)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float n;
                    if (pleated)
                    {
                        float wave = Mathf.Sin((x / (float)size) * Mathf.PI * 28f) * 0.5f + 0.5f;
                        float grain = Mathf.PerlinNoise(x * 0.35f, y * 0.35f) * 0.2f;
                        n = baseVal + (wave - 0.5f) * contrast + (grain - 0.1f) * contrast * 0.5f;
                    }
                    else if (directional)
                    {
                        float s1 = Mathf.PerlinNoise(x * 0.08f + 11.3f, y * 1.4f + 3.1f);
                        float s2 = Mathf.PerlinNoise(x * 0.16f + 2.7f, y * 0.7f + 7.9f);
                        n = baseVal + ((s1 * 0.7f + s2 * 0.3f) - 0.5f) * contrast;
                    }
                    else
                    {
                        float s1 = Mathf.PerlinNoise(x * 0.45f + 5.1f, y * 0.45f + 1.9f);
                        float s2 = Mathf.PerlinNoise(x * 0.9f + 19.3f, y * 0.9f + 13.7f);
                        n = baseVal + ((s1 * 0.6f + s2 * 0.4f) - 0.5f) * contrast;
                    }
                    byte v = (byte)Mathf.Clamp(Mathf.RoundToInt(n * 255f), 0, 255);
                    px[y * size + x] = new Color32(v, v, v, 255);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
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

        private static Material MakeMat(Color color, float metallic, float smoothness, Texture2D tex, Vector2? tiling = null, Color? emission = null)
        {
            if (_cachedShader == null)
                _cachedShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave };
            ForceOpaqueUrp(m);
            color.a = 1f;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (tex != null)
            {
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                if (tiling.HasValue)
                {
                    if (m.HasProperty("_BaseMap")) m.SetTextureScale("_BaseMap", tiling.Value);
                    if (m.HasProperty("_MainTex")) m.SetTextureScale("_MainTex", tiling.Value);
                }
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
            _texAlum   = MakeNoiseTex(64, 0.90f, 0.22f, false, false);
            _texSteel  = MakeNoiseTex(64, 0.92f, 0.18f, true, false);
            _texIron   = MakeNoiseTex(64, 0.86f, 0.26f, false, false);
            _texRubber = MakeNoiseTex(64, 0.78f, 0.24f, true, false);
            _texFilter = MakeNoiseTex(64, 0.84f, 0.40f, false, true);

            _castAlumMat  = MakeMat(new Color(0.58f, 0.62f, 0.66f), 0.76f, 0.46f, _texAlum, new Vector2(2f, 2f));
            _machSteelMat = MakeMat(new Color(0.80f, 0.84f, 0.88f), 0.92f, 0.76f, _texSteel, new Vector2(2f, 2f));
            _darkIronMat  = MakeMat(new Color(0.18f, 0.21f, 0.24f), 0.56f, 0.34f, _texIron, new Vector2(2f, 2f));
            _rubberMat    = MakeMat(new Color(0.11f, 0.12f, 0.14f), 0.08f, 0.20f, _texRubber, new Vector2(3f, 1f));
            _copperMat    = MakeMat(new Color(0.76f, 0.46f, 0.24f), 0.88f, 0.62f, _texSteel, new Vector2(2f, 2f));
            _brassMat     = MakeMat(new Color(0.84f, 0.68f, 0.30f), 0.88f, 0.68f, _texSteel);
            _exhaustMat   = MakeMat(new Color(0.44f, 0.37f, 0.33f), 0.74f, 0.44f, _texSteel);
            _intakeMat    = MakeMat(new Color(0.28f, 0.33f, 0.39f), 0.72f, 0.52f, _texAlum);
            _valveMat     = MakeMat(new Color(0.18f, 0.28f, 0.38f), 0.62f, 0.56f, _texAlum);
            _filterMat    = MakeMat(new Color(0.70f, 0.26f, 0.19f), 0.10f, 0.24f, _texFilter, new Vector2(2f, 1f));
            _guideMat     = MakeMat(new Color(0.46f, 0.62f, 0.74f), 0.0f, 0.1f, null, null, new Color(0.16f, 0.28f, 0.36f));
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

        private static void EnsureOutwardRadial(Vector3[] verts, List<int> tris, Vector3[] centers)
        {
            double align = 0.0;
            int step = Mathf.Max(3, (tris.Count / 3 / 24) * 3);
            for (int i = 0; i < tris.Count; i += step)
            {
                int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                Vector3 v0 = verts[i0], v1 = verts[i1], v2 = verts[i2];
                Vector3 n = Vector3.Cross(v1 - v0, v2 - v0);
                Vector3 mid = (v0 + v1 + v2) / 3f;
                Vector3 c = (centers[i0] + centers[i1] + centers[i2]) / 3f;
                align += Vector3.Dot(n, mid - c);
            }
            if (align < 0.0) FlipTriangles(tris);
        }

        // ── Procedural Mesh Helpers ──────────────────────────────────────────

        private static GameObject MeshPart(EngineWorksRig rig, string name, Transform parent,
            Mesh mesh, Vector3 pos, Quaternion rot, Material mat, int layer, List<Renderer> track = null)
        {
            rig.OwnedMeshes.Add(mesh);
            var go = new GameObject(name) { layer = layer };
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.On;
            r.receiveShadows = true;
            if (track != null) track.Add(r);
            return go;
        }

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
            var tris = new List<int>();

            for (int i = 0; i < n; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % n];
                int idx = verts.Count;
                verts.Add(new Vector3(a.x, a.y, z0));
                verts.Add(new Vector3(b.x, b.y, z0));
                verts.Add(new Vector3(b.x, b.y, z1));
                verts.Add(new Vector3(a.x, a.y, z1));
                uvs.Add(new Vector2(0, 0)); uvs.Add(new Vector2(1, 0));
                uvs.Add(new Vector2(1, 1)); uvs.Add(new Vector2(0, 1));
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
            }

            int c0 = verts.Count;
            verts.Add(new Vector3(0, 0, z0)); uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vector3(poly[i].x, poly[i].y, z0));
                uvs.Add(new Vector2(0.5f + poly[i].x, 0.5f + poly[i].y));
            }
            for (int i = 0; i < n; i++)
            {
                tris.Add(c0);
                tris.Add(c0 + 1 + ((i + 1) % n));
                tris.Add(c0 + 1 + i);
            }

            int c1 = verts.Count;
            verts.Add(new Vector3(0, 0, z1)); uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vector3(poly[i].x, poly[i].y, z1));
                uvs.Add(new Vector2(0.5f + poly[i].x, 0.5f + poly[i].y));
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
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        public static Mesh MakeLatheZ(Vector2[] rzProfile, int segs = 36, bool capEnds = true)
        {
            int rings = rzProfile.Length;
            var verts = new List<Vector3>(rings * (segs + 1) + 2);
            var centers = new List<Vector3>(rings * (segs + 1) + 2);
            var uvs = new List<Vector2>(rings * (segs + 1) + 2);
            var tris = new List<int>();

            for (int i = 0; i < rings; i++)
            {
                float r = Mathf.Max(0.004f, rzProfile[i].x);
                float z = rzProfile[i].y;
                float v = i / (float)(rings - 1);
                for (int s = 0; s <= segs; s++)
                {
                    float a = (s / (float)segs) * Mathf.PI * 2f;
                    verts.Add(new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, z));
                    centers.Add(new Vector3(0f, 0f, z));
                    uvs.Add(new Vector2(s / (float)segs, v));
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
                float z0 = rzProfile[0].y;
                verts.Add(new Vector3(0f, 0f, z0));
                centers.Add(new Vector3(0f, 0f, z0));
                uvs.Add(new Vector2(0.5f, 0.5f));
                for (int s = 0; s < segs; s++)
                {
                    tris.Add(c0);
                    tris.Add(s + 1);
                    tris.Add(s);
                }

                int lastStart = (rings - 1) * (segs + 1);
                int c1 = verts.Count;
                float z1 = rzProfile[rings - 1].y;
                verts.Add(new Vector3(0f, 0f, z1));
                centers.Add(new Vector3(0f, 0f, z1));
                uvs.Add(new Vector2(0.5f, 0.5f));
                for (int s = 0; s < segs; s++)
                {
                    tris.Add(c1);
                    tris.Add(lastStart + s);
                    tris.Add(lastStart + s + 1);
                }
                EnsureOutwardClosed(verts, tris);
            }
            else
            {
                EnsureOutwardRadial(verts.ToArray(), tris, centers.ToArray());
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Watertight swept quadratic Bezier tube with end caps and verified outward winding.</summary>
        private static Mesh MakeSweptTube(Vector3 p0, Vector3 p1, Vector3 p2, float radius,
            int steps = 16, int sides = 14, bool capEnds = true)
        {
            var verts = new List<Vector3>((steps + 1) * (sides + 1) + 2);
            var centers = new List<Vector3>((steps + 1) * (sides + 1) + 2);
            var uvs = new List<Vector2>((steps + 1) * (sides + 1) + 2);
            var tris = new List<int>();

            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float it = 1f - t;
                Vector3 pos = it * it * p0 + 2f * it * t * p1 + t * t * p2;
                Vector3 tan = (2f * it * (p1 - p0) + 2f * t * (p2 - p1)).normalized;
                if (tan.sqrMagnitude < 1e-4f) tan = Vector3.forward;
                Vector3 up = Mathf.Abs(Vector3.Dot(tan, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
                Vector3 right = Vector3.Cross(up, tan).normalized;
                Vector3 binorm = Vector3.Cross(tan, right).normalized;

                for (int s = 0; s <= sides; s++)
                {
                    float a = (s / (float)sides) * Mathf.PI * 2f;
                    verts.Add(pos + (right * Mathf.Cos(a) + binorm * Mathf.Sin(a)) * radius);
                    centers.Add(pos);
                    uvs.Add(new Vector2(s / (float)sides, t));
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
                verts.Add(p0); centers.Add(p0); uvs.Add(new Vector2(0.5f, 0.5f));
                for (int s = 0; s < sides; s++)
                {
                    tris.Add(c0);
                    tris.Add(s + 1);
                    tris.Add(s);
                }

                int lastStart = steps * (sides + 1);
                int c1 = verts.Count;
                verts.Add(p2); centers.Add(p2); uvs.Add(new Vector2(0.5f, 0.5f));
                for (int s = 0; s < sides; s++)
                {
                    tris.Add(c1);
                    tris.Add(lastStart + s);
                    tris.Add(lastStart + s + 1);
                }
                EnsureOutwardClosed(verts, tris);
            }
            else
            {
                EnsureOutwardRadial(verts.ToArray(), tris, centers.ToArray());
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>
        /// Builds a single closed, tangent-continuous serpentine belt mesh wrapping tightly
        /// around a CCW convex sequence of pulley centers & radii in the XY plane at z.
        /// </summary>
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
                // Outer CCW right-hand normal offset
                float sinAlpha = Mathf.Clamp((radii[i] - radii[j]) / dist, -0.95f, 0.95f);
                tangents[i] = baseAng - Mathf.PI * 0.5f + Mathf.Asin(sinAlpha);
            }

            var path = new List<Vector2>(64);
            var normals = new List<Vector2>(64);
            for (int i = 0; i < n; i++)
            {
                int prev = (i - 1 + n) % n;
                float aStart = tangents[prev];
                float aEnd = tangents[i];
                float sweep = aEnd - aStart;
                while (sweep < 0f) sweep += Mathf.PI * 2f;
                while (sweep >= Mathf.PI * 2f) sweep -= Mathf.PI * 2f;
                int segs = Mathf.Max(4, Mathf.CeilToInt(sweep / 0.24f));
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
            float ht = thickness;
            var verts = new List<Vector3>(m * 4);
            var uvs = new List<Vector2>(m * 4);
            var tris = new List<int>(m * 24);

            for (int i = 0; i < m; i++)
            {
                Vector2 p = path[i];
                Vector2 nr = normals[i];
                Vector2 pOut = p + nr * ht;
                float u = i / (float)m;
                verts.Add(new Vector3(p.x, p.y, z - hz));      // 0: inner front
                verts.Add(new Vector3(pOut.x, pOut.y, z - hz)); // 1: outer front
                verts.Add(new Vector3(pOut.x, pOut.y, z + hz)); // 2: outer back
                verts.Add(new Vector3(p.x, p.y, z + hz));      // 3: inner back
                uvs.Add(new Vector2(u, 0f)); uvs.Add(new Vector2(u, 0.33f));
                uvs.Add(new Vector2(u, 0.66f)); uvs.Add(new Vector2(u, 1f));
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
            float uniformScale = 1f, float restRootY = 0f, float deckClearanceY = -0.398f)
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

            int cyl = Mathf.Clamp(spec.cylinders, 1, 16);
            float boreScale = spec.boreStroke == EngineBoreStroke.Overbore ? 1.12f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 0.90f : 1.0f);
            float strokeScale = spec.boreStroke == EngineBoreStroke.Overbore ? 0.88f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 1.14f : 1.0f);
            float intakeScale = Mathf.Lerp(0.80f, 1.28f, Mathf.Clamp01((spec.intakeLitres - 0.5f) / 22f));

            if (rig.IsTurbine)
            {
                rig.CrankPivot.localPosition = Vector3.zero;
                BuildTurbine(rig, cyl, boreScale, strokeScale, intakeScale, layer);
                rig.BoundsRadius = Mathf.Clamp(0.95f + cyl * 0.03f, 1.02f, 1.55f);
            }
            else
            {
                // Exact centered crankshaft pivot! Zero baked Y offset inside CrankPivot!
                rig.CrankPivot.localPosition = new Vector3(0f, CrankY, 0f);
                float length = BuildPistonEngine(rig, spec.config, cyl, boreScale, strokeScale, spec.cooling, intakeScale, layer);
                BuildCooling(rig, spec.cooling, spec.config, length, layer);
                rig.BoundsRadius = Mathf.Clamp(0.88f + length * 0.36f, 0.98f, 1.65f);
            }

            // Concentric exploded-view deltas (Root lifts smoothly via BakeMinYBounds!)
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

            // Muted leader lines kept strictly within the exploded envelope (never poke below sump)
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

        private static Transform AddAuxPulley(EngineWorksRig rig, string name, Transform parent,
            Vector2 posXY, float z, float radius, float thickness, float ratio, Material mat, int layer)
        {
            var pivot = NewGroup(name, parent, layer);
            pivot.localPosition = new Vector3(posXY.x, posXY.y, z);
            Prim("Rim", pivot, PrimitiveType.Cylinder, Vector3.zero,
                new Vector3(radius * 2f, thickness * 0.5f, radius * 2f),
                Quaternion.Euler(90f, 0f, 0f), mat, layer);
            Prim("Hub", pivot, PrimitiveType.Cylinder, new Vector3(0f, 0f, -thickness * 0.42f),
                new Vector3(radius * 0.62f, thickness * 0.25f, radius * 0.62f),
                Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
            // Small asymmetric marker bolt so concentric spinning reads clearly
            Prim("KeyPin", pivot, PrimitiveType.Cylinder, new Vector3(radius * 0.52f, 0f, -thickness * 0.48f),
                new Vector3(0.014f, 0.010f, 0.014f), Quaternion.Euler(90f, 0f, 0f), _darkIronMat, layer);
            // Mounting stand-off boss flush against timing cover behind the pulley
            Prim("MountBoss", parent, PrimitiveType.Cylinder, new Vector3(posXY.x, posXY.y, z + thickness * 0.62f),
                new Vector3(radius * 0.85f, thickness * 0.55f, radius * 0.85f),
                Quaternion.Euler(90f, 0f, 0f), _darkIronMat, layer);

            rig.AuxPulleys.Add(pivot);
            rig.AuxPulleyRatios.Add(ratio);
            return pivot;
        }

        // ── Sculpted Axial Turbine ───────────────────────────────────────────

        private static void BuildTurbine(EngineWorksRig rig, int stages, float boreScale, float strokeScale,
            float intakeScale, int layer)
        {
            float len = Mathf.Clamp(1.05f + stages * 0.06f, 1.10f, 1.85f);
            float rad = Mathf.Clamp(0.28f * boreScale + stages * 0.005f, 0.28f, 0.44f);

            MeshPart(rig, "Cradle", rig.OilSumpGroup,
                MakeChamferBox(rad * 1.62f, 0.09f, len * 0.72f, 0.018f),
                new Vector3(0f, -rad - 0.11f, 0f), Quaternion.identity, _darkIronMat, layer);

            float inR = rad * Mathf.Lerp(1.02f, 1.18f, intakeScale * 0.5f);
            MeshPart(rig, "IntakeBell", rig.IntakeGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(inR * 1.14f, -len * 0.54f),
                    new Vector2(inR * 1.00f, -len * 0.44f),
                    new Vector2(rad * 0.94f, -len * 0.32f),
                    new Vector2(rad * 0.88f, -len * 0.22f),
                }, 40, true), Vector3.zero, Quaternion.identity, _machSteelMat, layer, rig.IntakeRenderers);
            rig.RegisterExplode(rig.IntakeGroup, new Vector3(0f, 0f, -0.28f));

            MeshPart(rig, "CompressorCasing", rig.Root.transform,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.95f, -len * 0.28f),
                    new Vector2(rad * 0.89f, -len * 0.14f),
                    new Vector2(rad * 0.84f,  len * 0.04f),
                }, 40, true), Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.KnockRenderers);

            MeshPart(rig, "Combustor", rig.ShroudGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.84f, len * 0.02f),
                    new Vector2(rad * 1.05f, len * 0.09f),
                    new Vector2(rad * 1.07f, len * 0.21f),
                    new Vector2(rad * 0.86f, len * 0.28f),
                }, 40, true), Vector3.zero, Quaternion.identity, _valveMat, layer, rig.KnockRenderers);

            MeshPart(rig, "FuelManifold", rig.ShroudGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 1.10f, len * 0.13f),
                    new Vector2(rad * 1.14f, len * 0.15f),
                    new Vector2(rad * 1.10f, len * 0.17f),
                }, 36, true), Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);

            MeshPart(rig, "ExhaustNozzle", rig.ExhaustGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(rad * 0.86f, len * 0.26f),
                    new Vector2(rad * 0.72f, len * 0.42f),
                    new Vector2(rad * 0.54f, len * 0.56f),
                    new Vector2(rad * 0.46f, len * 0.62f),
                }, 40, true), Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
            rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.30f));

            var fan = NewGroup("FanPivot", rig.Root.transform, layer);
            fan.localPosition = new Vector3(0f, 0f, -len * 0.48f);
            rig.FanPivot = fan;

            MeshPart(rig, "SpinnerCone", fan,
                MakeLatheZ(new[]
                {
                    new Vector2(0.008f, -0.14f),
                    new Vector2(rad * 0.22f, -0.05f),
                    new Vector2(rad * 0.28f, 0.04f),
                }, 28, true), Vector3.zero, Quaternion.identity, _machSteelMat, layer);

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
                MakeToothedDisc(rad * 0.40f, rad * 0.46f, 0.052f, 24),
                new Vector3(0f, 0f, len * 0.65f), Quaternion.identity, _darkIronMat, layer);

            MeshPart(rig, "CoolingBypass", rig.CoolingGroup,
                MakeSweptTube(new Vector3(rad * 0.88f, 0.14f, -len * 0.20f),
                    new Vector3(rad * 1.22f, 0.22f, 0.02f),
                    new Vector3(rad * 0.82f, 0.10f, len * 0.22f), 0.032f, 16, 12, true),
                Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
        }

        // ── Sculpted Compact Piston Engine Layouts ───────────────────────────

        private static float BuildPistonEngine(EngineWorksRig rig, EngineConfiguration config,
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

            // Cast-aluminum crankcase centered on CrankY
            MeshPart(rig, "Crankcase", rig.Root.transform,
                MakeChamferBox(caseW, 0.22f, length, 0.032f),
                new Vector3(0f, CrankY, 0f), Quaternion.identity, _castAlumMat, layer);

            // Finned dark-iron oil sump pan + brass drain plug
            MeshPart(rig, "OilSump", rig.OilSumpGroup,
                MakeChamferBox(caseW * 0.94f, 0.12f, length * 0.92f, 0.022f),
                new Vector3(0f, CrankY - 0.16f, 0f), Quaternion.identity, _darkIronMat, layer);
            for (int r = -1; r <= 1; r++)
                Prim("SumpRib", rig.OilSumpGroup, PrimitiveType.Cube,
                    new Vector3(r * caseW * 0.26f, CrankY - 0.228f, 0f),
                    new Vector3(0.016f, 0.020f, length * 0.82f), Quaternion.identity, _castAlumMat, layer);
            Prim("DrainPlug", rig.OilSumpGroup, PrimitiveType.Cylinder,
                new Vector3(0f, CrankY - 0.18f, length * 0.47f), new Vector3(0.042f, 0.014f, 0.042f),
                Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);

            // Rear bellhousing / main-seal collar flush against crankcase centerline (CrankY)
            float rearZ = length * 0.50f;
            MeshPart(rig, "BellhousingCollar", rig.Root.transform,
                MakeLatheZ(new[]
                {
                    new Vector2(0.145f, rearZ - 0.015f),
                    new Vector2(0.245f, rearZ + 0.004f),
                    new Vector2(0.248f, rearZ + 0.026f),
                    new Vector2(0.215f, rearZ + 0.026f),
                }, 40, true),
                new Vector3(0f, CrankY, 0f), Quaternion.identity, _castAlumMat, layer);

            // ALL crank children strictly centered at local (0, 0, z) under CrankPivot (which sits at y = CrankY)
            Prim("Crankshaft", rig.CrankPivot, PrimitiveType.Cylinder,
                Vector3.zero, new Vector3(0.060f, length * 0.54f, 0.060f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);

            float flyZ = length * 0.545f;
            MeshPart(rig, "FlywheelRing", rig.CrankPivot,
                MakeToothedDisc(0.200f, 0.225f, 0.036f, 32),
                new Vector3(0f, 0f, flyZ), Quaternion.identity, _darkIronMat, layer);
            Prim("FlywheelHub", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, 0f, flyZ + 0.012f), new Vector3(0.178f, 0.022f, 0.178f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            for (int b = 0; b < 6; b++)
            {
                float ba = b * (Mathf.PI * 2f / 6f);
                Prim("FlywheelBolt", rig.CrankPivot, PrimitiveType.Cylinder,
                    new Vector3(Mathf.Cos(ba) * 0.115f, Mathf.Sin(ba) * 0.115f, flyZ + 0.024f),
                    new Vector3(0.020f, 0.010f, 0.020f), Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
            }

            // Front timing cover plate + centered CrankPulley + mounted Idler/Alt/Tensioner + closed serpentine belt!
            float frontZ = -length * 0.545f;
            MeshPart(rig, "TimingCover", rig.Root.transform,
                MakeChamferBox(caseW * 1.06f, 0.28f, 0.034f, 0.026f),
                new Vector3(0f, CrankY + 0.065f, frontZ + 0.034f), Quaternion.identity, _castAlumMat, layer);

            const float crankPulleyR = 0.095f;
            Prim("CrankPulley", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, 0f, frontZ), new Vector3(crankPulleyR * 2f, 0.022f, crankPulleyR * 2f),
                Quaternion.Euler(90f, 0f, 0f), _darkIronMat, layer);
            Prim("CrankPulleyFace", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, 0f, frontZ - 0.014f), new Vector3(0.105f, 0.012f, 0.105f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            for (int b = 0; b < 4; b++)
            {
                float ba = b * (Mathf.PI * 0.5f);
                Prim("PulleyBolt", rig.CrankPivot, PrimitiveType.Cylinder,
                    new Vector3(Mathf.Cos(ba) * 0.045f, Mathf.Sin(ba) * 0.045f, frontZ - 0.022f),
                    new Vector3(0.016f, 0.008f, 0.016f), Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
            }

            // Convex CCW pulley loop so one continuous serpentine belt wraps flush around every single pulley
            Vector2 pCrank = new(0f, CrankY);
            Vector2 pRight = new(0.150f, CrankY + 0.115f);
            Vector2 pTop   = new(0f, CrankY + 0.185f);
            Vector2 pLeft  = new(-0.150f, CrankY + 0.115f);

            const float rRight = 0.044f, rTop = 0.035f, rLeft = 0.048f;
            AddAuxPulley(rig, "AltPulley", rig.Root.transform, pRight, frontZ, rRight, 0.032f, -crankPulleyR / rRight, _machSteelMat, layer);
            AddAuxPulley(rig, "Tensioner", rig.Root.transform, pTop,   frontZ, rTop,   0.030f, -crankPulleyR / rTop,   _darkIronMat, layer);
            AddAuxPulley(rig, "CamPulley", rig.Root.transform, pLeft,  frontZ, rLeft,  0.032f, -crankPulleyR / rLeft,  _machSteelMat, layer);

            MeshPart(rig, "SerpentineBelt", rig.Root.transform,
                MakeClosedBeltLoop(
                    new[] { pCrank, pRight, pTop, pLeft },
                    new[] { crankPulleyR, rRight, rTop, rLeft },
                    frontZ, 0.026f, 0.012f),
                Vector3.zero, Quaternion.identity, _rubberMat, layer);

            if (config == EngineConfiguration.Radial)
            {
                for (int i = 0; i < cyl; i++)
                {
                    float angDeg = (360f / cyl) * i;
                    var rot = Quaternion.AngleAxis(angDeg, Vector3.forward);
                    Vector3 axis = rot * Vector3.up;
                    Vector3 side = rot * Vector3.right;
                    AddSculptedCylinder(rig, new Vector3(0f, CrankY, 0f), axis, side, rot, cylRad, cylLen,
                        i * (Mathf.PI * 2f / cyl), airFins, layer);
                    Vector3 port = new Vector3(0f, CrankY, 0.02f) + axis * (cylLen + 0.04f);
                    MeshPart(rig, "PortFlange", rig.ExhaustGroup,
                        MakeChamferBox(0.056f, 0.018f, 0.056f, 0.004f), port, rot, _machSteelMat, layer);
                    MeshPart(rig, "RadialPipe", rig.ExhaustGroup,
                        MakeSweptTube(port, port + new Vector3(0f, 0f, 0.14f),
                            new Vector3(0f, CrankY, 0.22f) + axis * 0.24f, 0.022f, 12, 12, true),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                }
                MeshPart(rig, "RadialCollector", rig.ExhaustGroup,
                    MakeLatheZ(new[]
                    {
                        new Vector2(0.24f, 0.20f), new Vector2(0.28f, 0.23f), new Vector2(0.24f, 0.26f)
                    }, 36, true), new Vector3(0f, CrankY, 0f), Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.30f));
                BuildSplitIntake(rig, config, length, intakeScale, layer);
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
                Vector3 colEnd = bankOrigin + axis * (cylLen * 0.56f) + sideDir * (outSign * 0.24f) + new Vector3(0f, -0.02f, length * 0.42f);

                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    Vector3 origin = bankOrigin + new Vector3(0f, 0f, z);
                    AddSculptedCylinder(rig, origin, axis, sideDir, rot, cylRad, cylLen,
                        (placed + i) * 1.37f, airFins, layer);

                    Vector3 port = origin + axis * (cylLen + 0.04f) + sideDir * (outSign * cylRad * 0.85f);
                    MeshPart(rig, "ExhaustFlange", bankExhaust,
                        MakeChamferBox(0.022f, 0.056f, 0.058f, 0.004f), port, rot, _machSteelMat, layer);
                    Vector3 mid = port + sideDir * (outSign * 0.12f) + new Vector3(0f, -0.02f, 0.04f);
                    Vector3 join = bankOrigin + axis * (cylLen * 0.55f) + sideDir * (outSign * 0.24f) + new Vector3(0f, -0.03f, z + 0.04f);
                    MeshPart(rig, "HeaderTube", bankExhaust,
                        MakeSweptTube(port, mid, join, 0.022f, 12, 12, true),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                }

                MeshPart(rig, $"Collector_{b}", bankExhaust,
                    MakeSweptTube(bankOrigin + axis * (cylLen * 0.55f) + sideDir * (outSign * 0.24f) + new Vector3(0f, -0.03f, zStart),
                        bankOrigin + axis * (cylLen * 0.54f) + sideDir * (outSign * 0.24f),
                        colEnd, 0.038f, 14, 14, true),
                    Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(bankExhaust, sideDir * (outSign * 0.20f) + axis * 0.08f);

                // Sculpted valve cover + brass filler cap + capped copper fuel rail
                Vector3 coverPos = bankOrigin + axis * (cylLen + 0.145f);
                float coverLen = count * spacing + 0.06f;
                MeshPart(rig, $"ValveCover_{b}", bankCover,
                    MakeChamferBox(cylRad * 2.25f, 0.078f, coverLen, 0.016f),
                    coverPos, rot, _valveMat, layer);
                Prim("OilFillerCap", bankCover, PrimitiveType.Cylinder,
                    coverPos + axis * 0.045f + new Vector3(0f, 0f, -coverLen * 0.26f),
                    new Vector3(0.052f, 0.016f, 0.052f), rot, _brassMat, layer);

                Vector3 railPos = coverPos - sideDir * (outSign * cylRad * 1.15f);
                float railHalfLen = count * spacing * 0.44f;
                Prim("FuelRail", bankCover, PrimitiveType.Cylinder,
                    railPos, new Vector3(0.020f, railHalfLen, 0.020f),
                    rot * Quaternion.Euler(90f, 0f, 0f), _copperMat, layer);
                // Solid brass end-caps closing both ends of every copper fuel rail
                Prim("FuelRailCapF", bankCover, PrimitiveType.Cylinder,
                    railPos + new Vector3(0f, 0f, -railHalfLen), new Vector3(0.028f, 0.012f, 0.028f),
                    rot * Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
                Prim("FuelRailCapR", bankCover, PrimitiveType.Cylinder,
                    railPos + new Vector3(0f, 0f, railHalfLen), new Vector3(0.028f, 0.012f, 0.028f),
                    rot * Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
                rig.RegisterExplode(bankCover, axis * 0.18f);

                placed += count;
            }

            BuildSplitIntake(rig, config, length, intakeScale, layer);
            return length;
        }

        private static void AddSculptedCylinder(EngineWorksRig rig, Vector3 origin, Vector3 axis,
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
                    Prim("Fin", rig.CoolingGroup, PrimitiveType.Cylinder, fp,
                        new Vector3(rad * 2.48f, 0.008f, rad * 2.48f), rot, _darkIronMat, layer, rig.CoolingRenderers);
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

        /// <summary>Closed sculpted aluminum intake plenum with rear bolted end-cap, bolted port flanges, throttle body & pleated filter.</summary>
        private static void BuildSplitIntake(EngineWorksRig rig, EngineConfiguration config,
            float length, float intakeScale, int layer)
        {
            float y = config == EngineConfiguration.Boxer ? 0.25f
                : config == EngineConfiguration.Radial ? 0.50f
                : 0.40f;
            float baseX = config == EngineConfiguration.Inline ? -0.18f : 0f;
            float plW = 0.16f * Mathf.Clamp(intakeScale, 0.85f, 1.25f);
            float plLen = Mathf.Clamp(length * 0.68f, 0.34f, 0.96f);

            MeshPart(rig, "IntakePlenum", rig.IntakeGroup,
                MakeChamferBox(plW, 0.11f, plLen, 0.024f),
                new Vector3(baseX, y, 0f), Quaternion.identity, _intakeMat, layer, rig.IntakeRenderers);

            // Machined bolted rear end-cap closing the rear of the intake plenum cleanly
            float rearCapZ = plLen * 0.50f + 0.010f;
            MeshPart(rig, "PlenumRearCap", rig.IntakeGroup,
                MakeChamferBox(plW * 1.04f, 0.116f, 0.022f, 0.020f),
                new Vector3(baseX, y, rearCapZ), Quaternion.identity, _machSteelMat, layer, rig.IntakeRenderers);
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            {
                Prim("CapBolt", rig.IntakeGroup, PrimitiveType.Cylinder,
                    new Vector3(baseX + sx * plW * 0.34f, y + sy * 0.032f, rearCapZ + 0.012f),
                    new Vector3(0.014f, 0.008f, 0.014f), Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
            }

            // Bolted cross-runners with port flanges where they meet the cylinder heads
            bool twin = config == EngineConfiguration.V || config == EngineConfiguration.Boxer || config == EngineConfiguration.W;
            for (int r = -1; r <= 1; r++)
            {
                float z = r * plLen * 0.32f;
                if (twin)
                {
                    Vector3 dstL = new(-0.20f, y - 0.18f, z);
                    Vector3 dstR = new( 0.20f, y - 0.18f, z);
                    MeshPart(rig, "RunnerL", rig.IntakeGroup,
                        MakeSweptTube(new Vector3(baseX - plW * 0.35f, y - 0.03f, z),
                            new Vector3(baseX - plW * 0.85f, y - 0.09f, z), dstL, 0.024f, 10, 10, true),
                        Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.IntakeRenderers);
                    MeshPart(rig, "RunnerR", rig.IntakeGroup,
                        MakeSweptTube(new Vector3(baseX + plW * 0.35f, y - 0.03f, z),
                            new Vector3(baseX + plW * 0.85f, y - 0.09f, z), dstR, 0.024f, 10, 10, true),
                        Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.IntakeRenderers);
                    MeshPart(rig, "IntakeFlangeL", rig.IntakeGroup,
                        MakeChamferBox(0.064f, 0.018f, 0.064f, 0.004f), dstL, Quaternion.identity, _machSteelMat, layer);
                    MeshPart(rig, "IntakeFlangeR", rig.IntakeGroup,
                        MakeChamferBox(0.064f, 0.018f, 0.064f, 0.004f), dstR, Quaternion.identity, _machSteelMat, layer);
                }
                else
                {
                    Vector3 dst = new(0f, y - 0.20f, z);
                    MeshPart(rig, "Runner", rig.IntakeGroup,
                        MakeSweptTube(new Vector3(baseX, y - 0.04f, z),
                            new Vector3(baseX * 0.5f, y - 0.12f, z), dst, 0.026f, 10, 10, true),
                        Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.IntakeRenderers);
                    MeshPart(rig, "IntakeFlange", rig.IntakeGroup,
                        MakeChamferBox(0.068f, 0.018f, 0.068f, 0.004f), dst, Quaternion.identity, _machSteelMat, layer);
                }
            }

            // Cleanly aligned front throttle body + brass clamp collar + pleated cone filter (clear of belt!)
            Vector3 neck = new(baseX, y, -plLen * 0.56f);
            Prim("ThrottleBody", rig.IntakeGroup, PrimitiveType.Cylinder, neck,
                new Vector3(0.105f, 0.045f, 0.105f), Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer, rig.IntakeRenderers);
            Prim("ClampCollar", rig.IntakeGroup, PrimitiveType.Cylinder, neck + new Vector3(0f, 0f, -0.045f),
                new Vector3(0.118f, 0.012f, 0.118f), Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);
            MeshPart(rig, "AirFilterCone", rig.IntakeGroup,
                MakeLatheZ(new[]
                {
                    new Vector2(0.062f, -0.01f),
                    new Vector2(0.074f, -0.10f),
                    new Vector2(0.052f, -0.19f),
                    new Vector2(0.008f, -0.20f),
                }, 32, true),
                neck + new Vector3(0f, 0f, -0.045f), Quaternion.identity, _filterMat, layer, rig.IntakeRenderers);
        }

        private static void BuildCooling(EngineWorksRig rig, EngineCooling cooling,
            EngineConfiguration config, float length, int layer)
        {
            if (cooling == EngineCooling.Air) return;

            if (cooling == EngineCooling.RawWater)
            {
                // Side-mounted heat exchanger + pipes cleanly routed along +X side (NEVER across front pulleys!)
                MeshPart(rig, "HeatExchanger", rig.CoolingGroup,
                    MakeLatheZ(new[]
                    {
                        new Vector2(0.088f, -length * 0.30f),
                        new Vector2(0.095f,  0f),
                        new Vector2(0.088f,  length * 0.30f),
                    }, 32, true),
                    new Vector3(0.32f, CrankY + 0.02f, 0f), Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
                MeshPart(rig, "WaterPipeIn", rig.CoolingGroup,
                    MakeSweptTube(new Vector3(0.32f, CrankY + 0.09f, -length * 0.24f),
                        new Vector3(0.28f, CrankY + 0.12f, -length * 0.18f),
                        new Vector3(0.18f, CrankY + 0.06f, -length * 0.14f), 0.022f, 12, 10, true),
                    Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
                MeshPart(rig, "WaterPipeOut", rig.CoolingGroup,
                    MakeSweptTube(new Vector3(0.32f, CrankY - 0.06f, length * 0.20f),
                        new Vector3(0.28f, CrankY - 0.10f, length * 0.28f),
                        new Vector3(0.18f, CrankY - 0.04f, length * 0.32f), 0.022f, 12, 10, true),
                    Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
                return;
            }

            // Closed-loop radiator + expansion tank + side-routed hoses (zero crossings over front belt)
            float radZ = -length * 0.72f;
            float radW = config == EngineConfiguration.Boxer ? 0.74f : 0.58f;
            MeshPart(rig, "RadiatorFrame", rig.CoolingGroup,
                MakeChamferBox(radW, 0.44f, 0.072f, 0.016f),
                new Vector3(0f, CrankY + 0.08f, radZ), Quaternion.identity, _darkIronMat, layer, rig.CoolingRenderers);
            Prim("RadiatorCore", rig.CoolingGroup, PrimitiveType.Cube,
                new Vector3(0f, CrankY + 0.08f, radZ - 0.004f), new Vector3(radW - 0.085f, 0.35f, 0.055f),
                Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
            Prim("ExpansionTank", rig.CoolingGroup, PrimitiveType.Cylinder,
                new Vector3(radW * 0.40f, CrankY + 0.27f, radZ + 0.07f), new Vector3(0.095f, 0.070f, 0.095f),
                Quaternion.identity, _brassMat, layer, rig.CoolingRenderers);
            MeshPart(rig, "UpperHose", rig.CoolingGroup,
                MakeSweptTube(new Vector3(radW * 0.34f, CrankY + 0.22f, radZ + 0.04f),
                    new Vector3(radW * 0.40f, CrankY + 0.22f, radZ * 0.65f),
                    new Vector3(0.20f, CrankY + 0.14f, -length * 0.36f), 0.024f, 12, 10, true),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
            MeshPart(rig, "LowerHose", rig.CoolingGroup,
                MakeSweptTube(new Vector3(-radW * 0.34f, CrankY - 0.08f, radZ + 0.04f),
                    new Vector3(-radW * 0.40f, CrankY - 0.10f, radZ * 0.65f),
                    new Vector3(-0.20f, CrankY - 0.06f, -length * 0.36f), 0.024f, 12, 10, true),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
        }
    }
}
