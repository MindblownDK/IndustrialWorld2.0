// Assets/Scripts/VoxelEngine/Maritime/EngineWorksMeshBuilder.cs
//
// Sculpted procedural 3D engine assembly builder & PBR material cache (18.48.1).
// Generates real mechanical Mesh geometry (chamfered/ribbed crankcases, finned
// oil sumps, lathed intake plenums & air cones, curved swept exhaust headers,
// toothed flywheels, belt-driven pulleys, louvered radiators, axial turbine
// stages with twisted blades) plus tiny cached seamless PBR Texture2D maps.
// Zero external assets, zero per-frame allocations, clean Dispose() teardown.

using System.Collections.Generic;
using UnityEngine;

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

        public readonly List<Transform> Pistons = new();
        public readonly List<Transform> Rods = new();
        public readonly List<Vector3> PistonBasePos = new();
        public readonly List<Vector3> PistonAxis = new();
        public readonly List<float> PistonPhase = new();

        public readonly List<Transform> ExplodeItems = new();
        public readonly List<Vector3> ExplodeRest = new();
        public readonly List<Vector3> ExplodeDelta = new();

        public readonly List<Renderer> KnockRenderers = new();
        public readonly List<Renderer> IntakeRenderers = new();
        public readonly List<Renderer> CoolingRenderers = new();
        public readonly List<Renderer> ExhaustRenderers = new();
        public readonly List<Mesh> OwnedMeshes = new();

        public float CrankPhase;
        public float LastExplode = -1f;
        public EngineRefusalFlags LastRefusals = (EngineRefusalFlags)255;
        public float LastHeat01 = -1f;
        public float PulseTime;
        public bool IsTurbine;
        public float BoundsRadius = 1.15f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static MaterialPropertyBlock _mpb;

        public void RegisterExplode(Transform t, Vector3 delta)
        {
            if (t == null) return;
            ExplodeItems.Add(t);
            ExplodeRest.Add(t.localPosition);
            ExplodeDelta.Add(delta);
        }

        public void SetExplode(float t01)
        {
            t01 = Mathf.Clamp01(t01);
            if (Mathf.Abs(t01 - LastExplode) < 0.002f) return;
            LastExplode = t01;
            // Smooth cubic ease-out for cohesive mechanical separation
            float e = 1f - (1f - t01) * (1f - t01) * (1f - t01);
            for (int i = 0; i < ExplodeItems.Count; i++)
            {
                var t = ExplodeItems[i];
                if (t != null) t.localPosition = ExplodeRest[i] + ExplodeDelta[i] * e;
            }
            if (GuideGroup != null)
            {
                bool show = e > 0.03f;
                if (GuideGroup.gameObject.activeSelf != show)
                    GuideGroup.gameObject.SetActive(show);
            }
        }

        public void ApplyStatusTints(EngineRefusalFlags refusals, float heatRatio01, bool running, float dt = 0f)
        {
            bool hasRefusal = refusals != EngineRefusalFlags.None;
            if (hasRefusal) PulseTime += dt > 0f ? dt : 0f;
            float pulse = hasRefusal ? (0.45f + 0.55f * Mathf.Sin(PulseTime * 4.2f)) : 0f;
            float heat = running ? Mathf.Clamp01(heatRatio01) : Mathf.Clamp01(heatRatio01 * 0.22f);

            if (!hasRefusal && refusals == LastRefusals && Mathf.Abs(heat - LastHeat01) < 0.02f)
                return;

            LastRefusals = refusals;
            LastHeat01 = heat;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            // Subtle pulsing amber/red emissive glow preserving original metallic PBR albedo
            ApplyPulseGlow(KnockRenderers, (refusals & EngineRefusalFlags.KnockLimitExceeded) != 0,
                new Color(1.0f, 0.24f, 0.12f) * (0.42f + 0.52f * pulse));
            ApplyPulseGlow(IntakeRenderers,
                (refusals & (EngineRefusalFlags.AirStarved | EngineRefusalFlags.IntakeOversized)) != 0,
                ((refusals & EngineRefusalFlags.AirStarved) != 0
                    ? new Color(1.0f, 0.52f, 0.10f)
                    : new Color(1.0f, 0.24f, 0.16f)) * (0.38f + 0.48f * pulse));
            ApplyPulseGlow(CoolingRenderers, (refusals & EngineRefusalFlags.CoolingUndersized) != 0,
                new Color(1.0f, 0.26f, 0.10f) * (0.40f + 0.50f * pulse));

            // Heat-tinted exhaust headers (bronze -> glowing cherry orange while hot/running)
            Color exBase = Color.Lerp(
                new Color(0.46f, 0.39f, 0.34f),
                new Color(0.92f, 0.38f, 0.14f),
                heat * 0.85f);
            Color exEmit = running
                ? new Color(1.0f, 0.28f, 0.05f) * (Mathf.Max(0f, heat - 0.32f) * 1.35f)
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
            float angular = Mathf.Clamp(rpm / 520f, 2.2f, 18.0f);
            CrankPhase += dt * angular;
            if (CrankPhase > Mathf.PI * 200f) CrankPhase -= Mathf.PI * 200f;

            float deg = CrankPhase * Mathf.Rad2Deg;
            if (CrankPivot != null) CrankPivot.localRotation = Quaternion.Euler(0f, 0f, deg);
            if (FanPivot != null) FanPivot.localRotation = Quaternion.Euler(0f, 0f, -deg * (IsTurbine ? 1.8f : 1.0f));

            const float stroke = 0.042f;
            for (int i = 0; i < Pistons.Count; i++)
            {
                var p = Pistons[i];
                if (p == null) continue;
                float offset = Mathf.Sin(CrankPhase + PistonPhase[i]) * stroke;
                Vector3 axis = PistonAxis[i];
                p.localPosition = PistonBasePos[i] + axis * offset;
                if (i < Rods.Count && Rods[i] != null)
                {
                    float sway = Mathf.Cos(CrankPhase + PistonPhase[i]) * 0.015f;
                    Rods[i].localPosition = PistonBasePos[i] * 0.50f + axis * (offset * 0.45f) + new Vector3(sway, 0f, 0f);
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
                        float wave = Mathf.Sin((x / (float)size) * Mathf.PI * 24f) * 0.5f + 0.5f;
                        float grain = Mathf.PerlinNoise(x * 0.35f, y * 0.35f) * 0.25f;
                        n = baseVal + (wave - 0.5f) * contrast + (grain - 0.12f) * contrast * 0.6f;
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

        private static Material MakeMat(Color color, float metallic, float smoothness, Texture2D tex, Vector2? tiling = null, Color? emission = null)
        {
            if (_cachedShader == null)
                _cachedShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave };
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
            _texAlum   = MakeNoiseTex(64, 0.88f, 0.24f, false, false);
            _texSteel  = MakeNoiseTex(64, 0.90f, 0.20f, true, false);
            _texIron   = MakeNoiseTex(64, 0.84f, 0.28f, false, false);
            _texRubber = MakeNoiseTex(64, 0.78f, 0.26f, true, false);
            _texFilter = MakeNoiseTex(64, 0.82f, 0.42f, false, true);

            _castAlumMat  = MakeMat(new Color(0.60f, 0.63f, 0.67f), 0.78f, 0.44f, _texAlum, new Vector2(2f, 2f));
            _machSteelMat = MakeMat(new Color(0.80f, 0.83f, 0.87f), 0.94f, 0.78f, _texSteel, new Vector2(2f, 2f));
            _darkIronMat  = MakeMat(new Color(0.20f, 0.22f, 0.25f), 0.52f, 0.30f, _texIron, new Vector2(2f, 2f));
            _rubberMat    = MakeMat(new Color(0.11f, 0.12f, 0.13f), 0.06f, 0.18f, _texRubber, new Vector2(3f, 1f));
            _copperMat    = MakeMat(new Color(0.76f, 0.45f, 0.24f), 0.88f, 0.62f, _texSteel, new Vector2(2f, 2f));
            _brassMat     = MakeMat(new Color(0.84f, 0.68f, 0.30f), 0.88f, 0.68f, _texSteel);
            _exhaustMat   = MakeMat(new Color(0.46f, 0.39f, 0.34f), 0.72f, 0.40f, _texSteel);
            _intakeMat    = MakeMat(new Color(0.28f, 0.33f, 0.39f), 0.68f, 0.48f, _texAlum);
            _valveMat     = MakeMat(new Color(0.20f, 0.32f, 0.44f), 0.58f, 0.54f, _texAlum);
            _filterMat    = MakeMat(new Color(0.74f, 0.32f, 0.22f), 0.08f, 0.22f, _texFilter, new Vector2(2f, 1f));
            _guideMat     = MakeMat(new Color(0.24f, 0.78f, 0.92f), 0.0f, 0.0f, null, null, new Color(0.20f, 0.72f, 0.88f));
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
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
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
            t.localScale = scale;
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            if (track != null) track.Add(r);
            return go;
        }

        /// <summary>Beveled/chamfered extruded octagonal box (far cleaner than bare cubes).</summary>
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

            // Side quads (hard edges for crisp shading)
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
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 1);
                tris.Add(idx); tris.Add(idx + 3); tris.Add(idx + 2);
            }

            // Front cap (-Z)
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
                tris.Add(c0 + 1 + i);
                tris.Add(c0 + 1 + ((i + 1) % n));
            }

            // Back cap (+Z)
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
                tris.Add(c1 + 1 + ((i + 1) % n));
                tris.Add(c1 + 1 + i);
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Lathed rotational profile around the Z axis (r, z pairs).</summary>
        private static Mesh MakeLatheZ(Vector2[] rzProfile, int segs = 20)
        {
            int rings = rzProfile.Length;
            var verts = new Vector3[rings * (segs + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new List<int>();
            for (int i = 0; i < rings; i++)
            {
                float r = rzProfile[i].x;
                float z = rzProfile[i].y;
                float v = i / (float)(rings - 1);
                for (int s = 0; s <= segs; s++)
                {
                    float a = (s / (float)segs) * Mathf.PI * 2f;
                    int idx = i * (segs + 1) + s;
                    verts[idx] = new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, z);
                    uvs[idx] = new Vector2(s / (float)segs, v);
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
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Curved swept tube along a quadratic Bezier curve.</summary>
        private static Mesh MakeSweptTube(Vector3 p0, Vector3 p1, Vector3 p2, float radius, int steps = 10, int sides = 10)
        {
            var verts = new Vector3[(steps + 1) * (sides + 1)];
            var uvs = new Vector2[verts.Length];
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
                    int idx = i * (sides + 1) + s;
                    verts[idx] = pos + (right * Mathf.Cos(a) + binorm * Mathf.Sin(a)) * radius;
                    uvs[idx] = new Vector2(s / (float)sides, t);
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
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Toothed flywheel starter ring gear.</summary>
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
            bool running, float explode01, Transform parent, int layer, float uniformScale = 1f)
        {
            EnsureMaterials();
            var root = new GameObject("EngineWorksModel") { layer = layer };
            root.transform.SetParent(parent, false);
            root.transform.localScale = Vector3.one * uniformScale;

            var rig = new EngineWorksRig
            {
                Root = root,
                IsTurbine = spec.config == EngineConfiguration.Turbine,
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
            float boreScale = spec.boreStroke == EngineBoreStroke.Overbore ? 1.15f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 0.90f : 1.0f);
            float strokeScale = spec.boreStroke == EngineBoreStroke.Overbore ? 0.88f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 1.16f : 1.0f);
            float intakeScale = Mathf.Lerp(0.75f, 1.38f, Mathf.Clamp01((spec.intakeLitres - 0.5f) / 22f));

            if (rig.IsTurbine)
            {
                BuildTurbine(rig, cyl, boreScale, strokeScale, intakeScale, layer);
                rig.BoundsRadius = Mathf.Clamp(1.08f + cyl * 0.035f, 1.15f, 1.75f);
            }
            else
            {
                float length = BuildPistonEngine(rig, spec.config, cyl, boreScale, strokeScale, spec.cooling, intakeScale, layer);
                BuildCooling(rig, spec.cooling, spec.config, length, layer);
                rig.BoundsRadius = Mathf.Clamp(0.95f + length * 0.42f, 1.05f, 2.0f);
            }

            // Register cohesive exploded-view separation deltas (non-overlapping per layout)
            rig.RegisterExplode(rig.OilSumpGroup, new Vector3(0f, -0.34f, 0f));
            rig.RegisterExplode(rig.CoolingGroup, new Vector3(0f, 0f, -0.44f));
            if (!rig.IsTurbine)
            {
                rig.RegisterExplode(rig.IntakeGroup, new Vector3(0f, 0.44f, 0f));
                rig.RegisterExplode(rig.ShroudGroup, new Vector3(0f, 0.22f, 0f));
            }
            else
            {
                rig.RegisterExplode(rig.ShroudGroup, new Vector3(0f, 0.34f, 0f));
            }

            // Alignment guide rods visible during Exploded view
            AddGuideRod(rig, new Vector3(0f, -0.05f, 0f), new Vector3(0f, -0.58f, 0f), layer);
            AddGuideRod(rig, new Vector3(0f, 0.10f, 0f), new Vector3(0f, 0.86f, 0f), layer);
            AddGuideRod(rig, new Vector3(0f, 0.02f, -0.25f), new Vector3(0f, 0.02f, -1.08f), layer);

            rig.SetExplode(explode01);
            float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
            rig.ApplyStatusTints(sheet.refusals, heatRatio, running, 0f);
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
            Prim("Guide", rig.GuideGroup, PrimitiveType.Cylinder, mid,
                new Vector3(0.008f, len * 0.5f, 0.008f),
                Quaternion.FromToRotation(Vector3.up, d.normalized), _guideMat, layer);
        }

        // ── Sculpted Turbine Layout ──────────────────────────────────────────

        private static void BuildTurbine(EngineWorksRig rig, int stages, float boreScale, float strokeScale,
            float intakeScale, int layer)
        {
            float len = Mathf.Clamp(1.05f + stages * 0.08f, 1.15f, 2.25f);
            float rad = Mathf.Clamp(0.29f * boreScale + stages * 0.006f, 0.29f, 0.48f);

            // Structural cradle skid
            MeshPart(rig, "Cradle", rig.OilSumpGroup,
                MakeChamferBox(rad * 1.65f, 0.10f, len * 0.78f, 0.02f),
                new Vector3(0f, -rad - 0.14f, 0f), Quaternion.identity, _darkIronMat, layer);

            // Flared intake bellmouth (lathed smooth curve)
            float inR = rad * Mathf.Lerp(1.0f, 1.24f, intakeScale * 0.55f);
            var bellMesh = MakeLatheZ(new[]
            {
                new Vector2(inR * 1.18f, -len * 0.56f),
                new Vector2(inR * 1.02f, -len * 0.46f),
                new Vector2(rad * 0.96f, -len * 0.34f),
                new Vector2(rad * 0.88f, -len * 0.24f),
            }, 24);
            MeshPart(rig, "IntakeBell", rig.IntakeGroup, bellMesh, Vector3.zero, Quaternion.identity,
                _machSteelMat, layer, rig.IntakeRenderers);
            rig.RegisterExplode(rig.IntakeGroup, new Vector3(0f, 0f, -0.30f));

            // Multi-stage tapered compressor casing + stiffening ribs
            var compMesh = MakeLatheZ(new[]
            {
                new Vector2(rad * 0.96f, -len * 0.30f),
                new Vector2(rad * 0.90f, -len * 0.16f),
                new Vector2(rad * 0.84f, -len * 0.04f),
                new Vector2(rad * 0.80f,  len * 0.04f),
            }, 24);
            MeshPart(rig, "CompressorCasing", rig.Root.transform, compMesh, Vector3.zero, Quaternion.identity,
                _castAlumMat, layer, rig.KnockRenderers);

            // Annular combustor shroud + copper fuel manifold ring & injector bosses
            var combMesh = MakeLatheZ(new[]
            {
                new Vector2(rad * 0.84f,  len * 0.02f),
                new Vector2(rad * 1.06f,  len * 0.08f),
                new Vector2(rad * 1.08f,  len * 0.22f),
                new Vector2(rad * 0.86f,  len * 0.28f),
            }, 24);
            MeshPart(rig, "Combustor", rig.ShroudGroup, combMesh, Vector3.zero, Quaternion.identity,
                _valveMat, layer, rig.KnockRenderers);

            var fuelRing = MakeLatheZ(new[]
            {
                new Vector2(rad * 1.12f, len * 0.13f),
                new Vector2(rad * 1.16f, len * 0.15f),
                new Vector2(rad * 1.12f, len * 0.17f),
            }, 20);
            MeshPart(rig, "FuelManifold", rig.ShroudGroup, fuelRing, Vector3.zero, Quaternion.identity,
                _copperMat, layer, rig.CoolingRenderers);

            // Converging exhaust diffuser + nozzle
            var nozMesh = MakeLatheZ(new[]
            {
                new Vector2(rad * 0.86f, len * 0.26f),
                new Vector2(rad * 0.72f, len * 0.42f),
                new Vector2(rad * 0.56f, len * 0.56f),
                new Vector2(rad * 0.48f, len * 0.62f),
            }, 24);
            MeshPart(rig, "ExhaustNozzle", rig.ExhaustGroup, nozMesh, Vector3.zero, Quaternion.identity,
                _exhaustMat, layer, rig.ExhaustRenderers);
            rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.36f));

            // Spinning front intake fan + twisted blades
            var fan = NewGroup("FanPivot", rig.Root.transform, layer);
            fan.localPosition = new Vector3(0f, 0f, -len * 0.44f);
            rig.FanPivot = fan;

            var coneMesh = MakeLatheZ(new[]
            {
                new Vector2(0.01f, -0.14f),
                new Vector2(rad * 0.22f, -0.06f),
                new Vector2(rad * 0.30f, 0.04f),
                new Vector2(0.01f, 0.06f),
            }, 16);
            MeshPart(rig, "SpinnerCone", fan, coneMesh, Vector3.zero, Quaternion.identity, _machSteelMat, layer);

            int blades = Mathf.Clamp(8 + stages / 2, 8, 16);
            for (int i = 0; i < blades; i++)
            {
                float a = (360f / blades) * i;
                var q = Quaternion.Euler(0f, 0f, a) * Quaternion.Euler(0f, 28f, 0f);
                Prim("FanBlade", fan, PrimitiveType.Cube,
                    Quaternion.Euler(0f, 0f, a) * new Vector3(0f, rad * 0.56f, 0f),
                    new Vector3(0.048f * strokeScale, rad * 0.70f, 0.014f), q, _machSteelMat, layer);
            }

            // Internal rotor shaft + rear toothed coupling
            Prim("RotorShaft", rig.CrankPivot, PrimitiveType.Cylinder, Vector3.zero,
                new Vector3(0.09f, len * 0.46f, 0.09f), Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            MeshPart(rig, "OutputGear", rig.CrankPivot,
                MakeToothedDisc(rad * 0.40f, rad * 0.46f, 0.055f, 18),
                new Vector3(0f, 0f, len * 0.65f), Quaternion.identity, _darkIronMat, layer);

            // External copper cooling bypass line
            MeshPart(rig, "CoolingBypass", rig.CoolingGroup,
                MakeSweptTube(new Vector3(rad * 0.88f, 0.14f, -len * 0.22f),
                    new Vector3(rad * 1.24f, 0.22f, 0.02f),
                    new Vector3(rad * 0.82f, 0.10f, len * 0.24f), 0.036f, 10, 8),
                Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
        }

        // ── Sculpted Piston Engine Layouts ───────────────────────────────────

        private static float BuildPistonEngine(EngineWorksRig rig, EngineConfiguration config,
            int cyl, float boreScale, float strokeScale, EngineCooling cooling, float intakeScale, int layer)
        {
            float spacing = 0.21f * Mathf.Clamp(boreScale, 0.92f, 1.12f);
            float cylRad = 0.082f * boreScale;
            float cylLen = 0.24f * strokeScale;
            bool airFins = cooling == EngineCooling.Air;

            int perBank = config switch
            {
                EngineConfiguration.V       => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Boxer   => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Opposed => Mathf.Max(1, cyl / 2),
                EngineConfiguration.W       => Mathf.Max(1, cyl / 3),
                _                           => cyl,
            };

            float length = config == EngineConfiguration.Radial
                ? 0.50f
                : Mathf.Max(0.46f, (perBank - 1) * spacing + 0.36f);

            // Chamfered cast-aluminum crankcase
            float caseW = config switch
            {
                EngineConfiguration.Boxer => 0.36f,
                EngineConfiguration.V     => 0.38f,
                EngineConfiguration.W     => 0.46f,
                _                         => 0.31f,
            };
            MeshPart(rig, "Crankcase", rig.Root.transform,
                MakeChamferBox(caseW, 0.22f, length, 0.035f),
                new Vector3(0f, -0.05f, 0f), Quaternion.identity, _castAlumMat, layer);

            // Ribbed dark-iron oil sump pan + cooling ribs + brass drain plug
            MeshPart(rig, "OilSump", rig.OilSumpGroup,
                MakeChamferBox(caseW * 0.94f, 0.13f, length * 0.92f, 0.025f),
                new Vector3(0f, -0.22f, 0f), Quaternion.identity, _darkIronMat, layer);
            for (int r = -1; r <= 1; r++)
                Prim("SumpRib", rig.OilSumpGroup, PrimitiveType.Cube,
                    new Vector3(r * caseW * 0.26f, -0.295f, 0f),
                    new Vector3(0.018f, 0.022f, length * 0.84f), Quaternion.identity, _castAlumMat, layer);
            Prim("DrainPlug", rig.OilSumpGroup, PrimitiveType.Cylinder,
                new Vector3(0f, -0.25f, length * 0.47f), new Vector3(0.042f, 0.016f, 0.042f),
                Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);

            // Crankshaft + rear toothed flywheel + starter ring + front accessory dress
            Prim("Crankshaft", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, -0.05f, 0f), new Vector3(0.062f, length * 0.56f, 0.062f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            MeshPart(rig, "FlywheelRing", rig.CrankPivot,
                MakeToothedDisc(0.20f, 0.225f, 0.042f, 24),
                new Vector3(0f, -0.05f, length * 0.53f), Quaternion.identity, _darkIronMat, layer);
            Prim("FlywheelHub", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, -0.05f, length * 0.54f), new Vector3(0.18f, 0.028f, 0.18f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);

            // Front pulleys & serpentine belt loop
            float frontZ = -length * 0.54f;
            Prim("CrankPulley", rig.CrankPivot, PrimitiveType.Cylinder,
                new Vector3(0f, -0.05f, frontZ), new Vector3(0.20f, 0.032f, 0.20f),
                Quaternion.Euler(90f, 0f, 0f), _darkIronMat, layer);
            Prim("IdlerPulleyL", rig.Root.transform, PrimitiveType.Cylinder,
                new Vector3(-0.14f, 0.16f, frontZ), new Vector3(0.10f, 0.026f, 0.10f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            Prim("IdlerPulleyR", rig.Root.transform, PrimitiveType.Cylinder,
                new Vector3(0.14f, 0.14f, frontZ), new Vector3(0.09f, 0.026f, 0.09f),
                Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer);
            MeshPart(rig, "SerpentineBelt", rig.Root.transform,
                MakeSweptTube(new Vector3(-0.16f, 0.18f, frontZ),
                    new Vector3(0f, -0.20f, frontZ),
                    new Vector3(0.16f, 0.16f, frontZ), 0.015f, 12, 6),
                Vector3.zero, Quaternion.identity, _rubberMat, layer);
            MeshPart(rig, "SerpentineBeltTop", rig.Root.transform,
                MakeSweptTube(new Vector3(-0.15f, 0.19f, frontZ),
                    new Vector3(0f, 0.25f, frontZ),
                    new Vector3(0.15f, 0.17f, frontZ), 0.015f, 8, 6),
                Vector3.zero, Quaternion.identity, _rubberMat, layer);

            // Banks & cylinders
            if (config == EngineConfiguration.Radial)
            {
                for (int i = 0; i < cyl; i++)
                {
                    float angDeg = (360f / cyl) * i;
                    var rot = Quaternion.Euler(0f, 0f, angDeg);
                    Vector3 axis = rot * Vector3.up;
                    AddSculptedCylinder(rig, new Vector3(0f, -0.05f, 0f), axis, rot, cylRad, cylLen,
                        i * (Mathf.PI * 2f / cyl), airFins, layer);
                    // Curved radial exhaust stub into rear collector ring
                    Vector3 port = new Vector3(0f, -0.05f, 0.02f) + axis * (cylLen + 0.04f);
                    MeshPart(rig, "RadialPipe", rig.ExhaustGroup,
                        MakeSweptTube(port, port + new Vector3(0f, 0f, 0.14f),
                            new Vector3(0f, -0.05f, 0.22f) + axis * 0.24f, 0.024f, 8, 8),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                }
                var colRing = MakeLatheZ(new[]
                {
                    new Vector2(0.24f, 0.21f), new Vector2(0.28f, 0.24f), new Vector2(0.24f, 0.27f)
                }, 22);
                MeshPart(rig, "RadialCollector", rig.ExhaustGroup, colRing, Vector3.zero, Quaternion.identity,
                    _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(rig.ExhaustGroup, new Vector3(0f, 0f, 0.34f));
                BuildSculptedIntake(rig, config, length, intakeScale, layer);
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
                var rot = Quaternion.Euler(0f, 0f, ang);
                Vector3 axis = rot * Vector3.up;
                Vector3 sideDir = rot * Vector3.right;
                int count = (b == bankAngles.Length - 1) ? Mathf.Max(1, cyl - placed) : perBank;
                float zStart = -(count - 1) * spacing * 0.5f;

                var bankCover = NewGroup($"ValveBank_{b}", rig.ShroudGroup, layer);
                var bankExhaust = NewGroup($"ExhaustBank_{b}", rig.ExhaustGroup, layer);
                float outSign = ang < -5f ? -1f : 1f;
                Vector3 bankOrigin = new Vector3(0f, config == EngineConfiguration.Opposed && b == 1 ? -0.10f : -0.02f, 0f);
                Vector3 collectorEnd = bankOrigin + axis * (cylLen * 0.62f) + sideDir * (outSign * 0.28f) + new Vector3(0f, -0.04f, length * 0.42f);

                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    Vector3 origin = bankOrigin + new Vector3(0f, 0f, z);
                    AddSculptedCylinder(rig, origin, axis, rot, cylRad, cylLen,
                        (placed + i) * 1.37f, airFins, layer);

                    // Curved swept exhaust header joining cylinder port -> collector pipe
                    Vector3 port = origin + axis * (cylLen + 0.04f) + sideDir * (outSign * cylRad * 0.9f);
                    Vector3 mid = port + sideDir * (outSign * 0.14f) + new Vector3(0f, -0.03f, 0.04f);
                    Vector3 join = bankOrigin + axis * (cylLen * 0.58f) + sideDir * (outSign * 0.28f) + new Vector3(0f, -0.05f, z + 0.06f);
                    MeshPart(rig, "HeaderTube", bankExhaust,
                        MakeSweptTube(port, mid, join, 0.024f, 8, 8),
                        Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                }

                // Exhaust collector pipe + rear flange
                MeshPart(rig, $"Collector_{b}", bankExhaust,
                    MakeSweptTube(bankOrigin + axis * (cylLen * 0.58f) + sideDir * (outSign * 0.28f) + new Vector3(0f, -0.05f, zStart),
                        bankOrigin + axis * (cylLen * 0.56f) + sideDir * (outSign * 0.28f) + new Vector3(0f, -0.05f, 0f),
                        collectorEnd, 0.042f, 8, 10),
                    Vector3.zero, Quaternion.identity, _exhaustMat, layer, rig.ExhaustRenderers);
                rig.RegisterExplode(bankExhaust, (sideDir * outSign * 0.26f) + axis * 0.10f);

                // Beveled valve cover + brass oil filler cap + bolt bosses
                Vector3 coverPos = bankOrigin + axis * (cylLen + 0.15f);
                MeshPart(rig, $"ValveCover_{b}", bankCover,
                    MakeChamferBox(cylRad * 2.2f, 0.082f, count * spacing + 0.05f, 0.018f),
                    coverPos, rot, _valveMat, layer);
                Prim("OilFillerCap", bankCover, PrimitiveType.Cylinder,
                    coverPos + axis * 0.048f + new Vector3(0f, 0f, -count * spacing * 0.25f),
                    new Vector3(0.055f, 0.018f, 0.055f), rot, _brassMat, layer);
                // Copper fuel rail
                Prim("FuelRail", bankCover, PrimitiveType.Cylinder,
                    coverPos - sideDir * (outSign * cylRad * 1.15f),
                    new Vector3(0.022f, count * spacing * 0.45f, 0.022f),
                    rot * Quaternion.Euler(90f, 0f, 0f), _copperMat, layer);
                rig.RegisterExplode(bankCover, axis * 0.24f);

                placed += count;
            }

            BuildSculptedIntake(rig, config, length, intakeScale, layer);
            return length;
        }

        private static void AddSculptedCylinder(EngineWorksRig rig, Vector3 origin, Vector3 axis,
            Quaternion rot, float rad, float len, float phase, bool airFins, int layer)
        {
            // Turned cylinder barrel
            Vector3 mid = origin + axis * (len * 0.5f + 0.04f);
            Prim("CylBarrel", rig.Root.transform, PrimitiveType.Cylinder, mid,
                new Vector3(rad * 1.92f, len * 0.5f, rad * 1.92f), rot, _castAlumMat, layer, rig.KnockRenderers);

            // Multi-part sculpted chamfered cylinder head block
            Vector3 head = origin + axis * (len + 0.085f);
            MeshPart(rig, "CylHead", rig.HeadGroup,
                MakeChamferBox(rad * 2.3f, 0.068f, rad * 2.2f, 0.014f),
                head, rot, _machSteelMat, layer, rig.KnockRenderers);

            // Tight machined cooling fins (Air cooling)
            if (airFins)
            {
                for (int f = 0; f < 5; f++)
                {
                    Vector3 fp = origin + axis * (len * (0.18f + f * 0.16f) + 0.04f);
                    Prim("Fin", rig.CoolingGroup, PrimitiveType.Cylinder, fp,
                        new Vector3(rad * 2.48f, 0.008f, rad * 2.48f), rot, _darkIronMat, layer, rig.CoolingRenderers);
                }
            }

            // Moving piston & chrome connecting rod (clearly revealed when exploded)
            Vector3 pBase = origin + axis * (len * 0.56f + 0.02f);
            var piston = Prim("Piston", rig.Root.transform, PrimitiveType.Cylinder, pBase,
                new Vector3(rad * 1.48f, 0.042f, rad * 1.48f), rot, _brassMat, layer);
            var rod = Prim("Rod", rig.Root.transform, PrimitiveType.Cube,
                origin + axis * (len * 0.30f), new Vector3(0.022f, len * 0.44f, 0.022f), rot, _machSteelMat, layer);
            rig.Pistons.Add(piston.transform);
            rig.Rods.Add(rod.transform);
            rig.PistonBasePos.Add(pBase);
            rig.PistonAxis.Add(axis);
            rig.PistonPhase.Add(phase);
        }

        private static void BuildSculptedIntake(EngineWorksRig rig, EngineConfiguration config,
            float length, float intakeScale, int layer)
        {
            float y = config == EngineConfiguration.Boxer ? 0.25f
                : config == EngineConfiguration.Radial ? 0.56f
                : 0.46f;
            float x = config == EngineConfiguration.Inline ? -0.22f : 0f;

            // Tapered rounded aluminum plenum (lathed along Z)
            float pr = 0.095f * intakeScale;
            var plenumMesh = MakeLatheZ(new[]
            {
                new Vector2(pr * 0.55f, -length * 0.44f),
                new Vector2(pr * 0.96f, -length * 0.32f),
                new Vector2(pr * 1.04f,  0.0f),
                new Vector2(pr * 0.92f,  length * 0.32f),
                new Vector2(pr * 0.45f,  length * 0.42f),
            }, 18);
            MeshPart(rig, "IntakePlenum", rig.IntakeGroup, plenumMesh,
                new Vector3(x, y, 0f), Quaternion.identity, _intakeMat, layer, rig.IntakeRenderers);

            // Curved intake runners feeding down into the heads
            for (int r = -1; r <= 1; r++)
            {
                float z = r * length * 0.24f;
                MeshPart(rig, "Runner", rig.IntakeGroup,
                    MakeSweptTube(new Vector3(x, y - pr * 0.6f, z),
                        new Vector3(x * 0.5f, y - 0.14f, z),
                        new Vector3(config == EngineConfiguration.Inline ? 0f : (r == 0 ? 0.08f : -0.08f), y - 0.24f, z),
                        0.028f * Mathf.Clamp(intakeScale, 0.85f, 1.25f), 8, 8),
                    Vector3.zero, Quaternion.identity, _castAlumMat, layer, rig.IntakeRenderers);
            }

            // Throttle body neck + brass clamp ring + pleated cone air filter
            Vector3 neck = new Vector3(x, y, -length * 0.46f);
            Prim("ThrottleBody", rig.IntakeGroup, PrimitiveType.Cylinder, neck,
                new Vector3(pr * 1.15f, 0.06f, pr * 1.15f), Quaternion.Euler(90f, 0f, 0f), _machSteelMat, layer, rig.IntakeRenderers);
            Prim("ClampRing", rig.IntakeGroup, PrimitiveType.Cylinder, neck + new Vector3(0f, 0f, -0.05f),
                new Vector3(pr * 1.26f, 0.015f, pr * 1.26f), Quaternion.Euler(90f, 0f, 0f), _brassMat, layer);

            var coneFilter = MakeLatheZ(new[]
            {
                new Vector2(pr * 0.72f, -0.02f),
                new Vector2(pr * 0.82f, -0.14f),
                new Vector2(pr * 0.58f, -0.26f),
                new Vector2(0.01f,      -0.27f),
            }, 18);
            MeshPart(rig, "AirFilterCone", rig.IntakeGroup, coneFilter,
                neck + new Vector3(0f, 0f, -0.05f), Quaternion.identity, _filterMat, layer, rig.IntakeRenderers);
        }

        private static void BuildCooling(EngineWorksRig rig, EngineCooling cooling,
            EngineConfiguration config, float length, int layer)
        {
            if (cooling == EngineCooling.Air) return;

            if (cooling == EngineCooling.RawWater)
            {
                // Brazed copper heat exchanger + curved copper lines
                var hx = MakeLatheZ(new[]
                {
                    new Vector2(0.01f, -length * 0.34f),
                    new Vector2(0.095f, -length * 0.32f),
                    new Vector2(0.105f, 0f),
                    new Vector2(0.095f, length * 0.32f),
                    new Vector2(0.01f, length * 0.34f),
                }, 16);
                MeshPart(rig, "HeatExchanger", rig.CoolingGroup, hx,
                    new Vector3(0.32f, -0.02f, 0f), Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
                MeshPart(rig, "WaterPipeIn", rig.CoolingGroup,
                    MakeSweptTube(new Vector3(0.32f, 0.06f, -length * 0.28f),
                        new Vector3(0.24f, 0.22f, -length * 0.36f),
                        new Vector3(0.08f, 0.14f, -length * 0.42f), 0.026f, 8, 8),
                    Vector3.zero, Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
                MeshPart(rig, "WaterPipeOut", rig.CoolingGroup,
                    MakeSweptTube(new Vector3(0.32f, -0.08f, length * 0.24f),
                        new Vector3(0.26f, -0.18f, length * 0.36f),
                        new Vector3(0.14f, -0.14f, length * 0.44f), 0.026f, 8, 8),
                    Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
                return;
            }

            // Closed-loop louvered radiator + fan shroud + expansion tank + curved rubber hoses
            float radZ = -length * 0.72f;
            float radW = config == EngineConfiguration.Boxer ? 0.78f : 0.62f;
            MeshPart(rig, "RadiatorFrame", rig.CoolingGroup,
                MakeChamferBox(radW, 0.48f, 0.075f, 0.018f),
                new Vector3(0f, 0.05f, radZ), Quaternion.identity, _darkIronMat, layer, rig.CoolingRenderers);
            Prim("RadiatorCore", rig.CoolingGroup, PrimitiveType.Cube,
                new Vector3(0f, 0.05f, radZ - 0.005f), new Vector3(radW - 0.09f, 0.38f, 0.055f),
                Quaternion.identity, _copperMat, layer, rig.CoolingRenderers);
            // Expansion tank on upper side
            Prim("ExpansionTank", rig.CoolingGroup, PrimitiveType.Cylinder,
                new Vector3(radW * 0.42f, 0.26f, radZ + 0.08f), new Vector3(0.11f, 0.08f, 0.11f),
                Quaternion.identity, _brassMat, layer, rig.CoolingRenderers);
            // Curved upper & lower hoses
            MeshPart(rig, "UpperHose", rig.CoolingGroup,
                MakeSweptTube(new Vector3(0.16f, 0.22f, radZ + 0.04f),
                    new Vector3(0.22f, 0.26f, radZ * 0.72f),
                    new Vector3(0.10f, 0.18f, -length * 0.42f), 0.028f, 8, 8),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
            MeshPart(rig, "LowerHose", rig.CoolingGroup,
                MakeSweptTube(new Vector3(-0.16f, -0.14f, radZ + 0.04f),
                    new Vector3(-0.24f, -0.18f, radZ * 0.72f),
                    new Vector3(-0.12f, -0.10f, -length * 0.42f), 0.028f, 8, 8),
                Vector3.zero, Quaternion.identity, _rubberMat, layer, rig.CoolingRenderers);
        }
    }
}
