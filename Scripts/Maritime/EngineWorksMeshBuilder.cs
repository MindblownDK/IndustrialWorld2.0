// Assets/Scripts/VoxelEngine/Maritime/EngineWorksMeshBuilder.cs
//
// Shared procedural 3D engine assembly builder for Engine Works (18.48.0).
// Zero external asset dependencies, cached shared URP materials, and zero
// per-frame allocations (thermal/refusal tinting uses MaterialPropertyBlock).
// Reused by both the EngineWorksPanel 3D preview studio and the placed
// GridEngineWorks block visual.

using System.Collections.Generic;
using UnityEngine;

namespace VoxelEngine.Maritime
{
    public sealed class EngineWorksRig
    {
        public GameObject Root;
        public Transform CrankPivot;
        public Transform FanPivot;
        public Transform ShroudGroup;
        public Transform IntakeGroup;
        public Transform ExhaustGroup;
        public Transform CoolingGroup;
        public readonly List<Transform> Pistons = new();
        public readonly List<Transform> Rods = new();
        public readonly List<Vector3> PistonBasePos = new();
        public readonly List<Vector3> PistonAxis = new();
        public readonly List<float> PistonPhase = new();
        public readonly List<Renderer> KnockRenderers = new();
        public readonly List<Renderer> IntakeRenderers = new();
        public readonly List<Renderer> CoolingRenderers = new();
        public readonly List<Renderer> ExhaustRenderers = new();

        public Vector3 ShroudRest, IntakeRest, ExhaustRest, CoolingRest;
        public float CrankPhase;
        public float LastExplode = -1f;
        public EngineRefusalFlags LastRefusals = (EngineRefusalFlags)255;
        public float LastHeat01 = -1f;
        public bool IsTurbine;
        public float BoundsRadius = 1.2f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static MaterialPropertyBlock _mpb;

        public void SetExplode(float t01)
        {
            t01 = Mathf.Clamp01(t01);
            if (Mathf.Abs(t01 - LastExplode) < 0.002f) return;
            LastExplode = t01;
            if (ShroudGroup != null) ShroudGroup.localPosition = ShroudRest + new Vector3(0f, 0.58f * t01, 0f);
            if (IntakeGroup != null) IntakeGroup.localPosition = IntakeRest + new Vector3(0f, 0.36f * t01, 0f);
            if (ExhaustGroup != null) ExhaustGroup.localPosition = ExhaustRest + new Vector3(0.42f * t01, 0.08f * t01, 0f);
            if (CoolingGroup != null) CoolingGroup.localPosition = CoolingRest + new Vector3(0f, 0f, 0.45f * t01);
        }

        public void ApplyStatusTints(EngineRefusalFlags refusals, float heatRatio01, bool running)
        {
            float heat = running ? Mathf.Clamp01(heatRatio01) : Mathf.Clamp01(heatRatio01 * 0.25f);
            if (refusals == LastRefusals && Mathf.Abs(heat - LastHeat01) < 0.02f) return;
            LastRefusals = refusals;
            LastHeat01 = heat;

            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            ApplyHighlight(KnockRenderers, (refusals & EngineRefusalFlags.KnockLimitExceeded) != 0);
            ApplyHighlight(IntakeRenderers,
                (refusals & (EngineRefusalFlags.AirStarved | EngineRefusalFlags.IntakeOversized)) != 0);
            ApplyHighlight(CoolingRenderers, (refusals & EngineRefusalFlags.CoolingUndersized) != 0);

            Color exColor = Color.Lerp(
                new Color(0.28f, 0.26f, 0.25f),
                new Color(0.95f, 0.34f, 0.08f),
                heat);
            Color exEmit = running
                ? new Color(1.0f, 0.28f, 0.04f) * (Mathf.Max(0f, heat - 0.30f) * 1.4f)
                : Color.black;

            for (int i = 0; i < ExhaustRenderers.Count; i++)
            {
                var r = ExhaustRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorId, exColor);
                _mpb.SetColor(ColorId, exColor);
                _mpb.SetColor(EmissionColorId, exEmit);
                r.SetPropertyBlock(_mpb);
            }
        }

        private static void ApplyHighlight(List<Renderer> list, bool alert)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                if (alert)
                {
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, new Color(0.92f, 0.22f, 0.18f));
                    _mpb.SetColor(ColorId, new Color(0.92f, 0.22f, 0.18f));
                    _mpb.SetColor(EmissionColorId, new Color(0.65f, 0.08f, 0.05f));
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
            if (dt <= 0f) return;
            float angular = running ? Mathf.Clamp(rpm / 600f, 2.0f, 18.0f) : 0f;
            if (angular <= 0.001f) return;

            CrankPhase += dt * angular;
            if (CrankPhase > Mathf.PI * 200f) CrankPhase -= Mathf.PI * 200f;

            float deg = CrankPhase * Mathf.Rad2Deg;
            if (CrankPivot != null) CrankPivot.localRotation = Quaternion.Euler(0f, 0f, deg);
            if (FanPivot != null) FanPivot.localRotation = Quaternion.Euler(0f, 0f, -deg * (IsTurbine ? 1.8f : 1.0f));

            float stroke = 0.045f;
            for (int i = 0; i < Pistons.Count; i++)
            {
                var p = Pistons[i];
                if (p == null) continue;
                float offset = Mathf.Sin(CrankPhase + PistonPhase[i]) * stroke;
                Vector3 axis = PistonAxis[i];
                p.localPosition = PistonBasePos[i] + axis * offset;
                if (i < Rods.Count && Rods[i] != null)
                {
                    float sway = Mathf.Cos(CrankPhase + PistonPhase[i]) * 0.018f;
                    Rods[i].localPosition = PistonBasePos[i] * 0.55f + axis * (offset * 0.45f) + new Vector3(sway, 0f, 0f);
                }
            }
        }
    }

    public static class EngineWorksMeshBuilder
    {
        private static Material _blockMat;
        private static Material _metalMat;
        private static Material _chromeMat;
        private static Material _copperMat;
        private static Material _hoseMat;
        private static Material _exhaustMat;
        private static Material _intakeMat;
        private static Material _finMat;
        private static Material _shroudMat;
        private static Material _pistonMat;
        private static Shader _cachedShader;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCachedMaterials()
        {
            _blockMat = _metalMat = _chromeMat = _copperMat = _hoseMat = null;
            _exhaustMat = _intakeMat = _finMat = _shroudMat = _pistonMat = null;
            _cachedShader = null;
        }

        private static Material MakeMat(Color color, float metallic, float smoothness, Color? emission = null)
        {
            if (_cachedShader == null)
                _cachedShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(_cachedShader) { hideFlags = HideFlags.HideAndDontSave };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (emission.HasValue && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission.Value);
            }
            return m;
        }

        private static void EnsureMaterials()
        {
            if (_blockMat != null) return;
            _blockMat   = MakeMat(new Color(0.16f, 0.18f, 0.21f), 0.55f, 0.36f);
            _metalMat   = MakeMat(new Color(0.56f, 0.59f, 0.63f), 0.78f, 0.56f);
            _chromeMat  = MakeMat(new Color(0.82f, 0.85f, 0.89f), 0.92f, 0.82f);
            _copperMat  = MakeMat(new Color(0.78f, 0.44f, 0.22f), 0.85f, 0.62f);
            _hoseMat    = MakeMat(new Color(0.10f, 0.11f, 0.12f), 0.10f, 0.24f);
            _exhaustMat = MakeMat(new Color(0.30f, 0.27f, 0.26f), 0.65f, 0.34f, Color.black);
            _intakeMat  = MakeMat(new Color(0.24f, 0.28f, 0.34f), 0.62f, 0.44f);
            _finMat     = MakeMat(new Color(0.42f, 0.45f, 0.49f), 0.72f, 0.42f);
            _shroudMat  = MakeMat(new Color(0.22f, 0.30f, 0.38f), 0.48f, 0.52f);
            _pistonMat  = MakeMat(new Color(0.88f, 0.66f, 0.24f), 0.86f, 0.72f);
        }

        private static GameObject Part(PrimitiveType type, string name, Transform parent,
            Vector3 pos, Vector3 scale, Material mat, int layer, Quaternion? rot = null, List<Renderer> track = null)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.layer = layer;
            var col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot ?? Quaternion.identity;
            t.localScale = scale;
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                r.receiveShadows = true;
                if (track != null) track.Add(r);
            }
            return go;
        }

        public static EngineWorksRig Build(in EngineWorksSpec spec, in EngineBalanceSheet sheet,
            bool running, float explode01, Transform parent, int layer, float uniformScale = 1f)
        {
            EnsureMaterials();
            var root = new GameObject("EngineWorksModel");
            root.layer = layer;
            root.transform.SetParent(parent, false);
            root.transform.localScale = Vector3.one * uniformScale;

            var rig = new EngineWorksRig
            {
                Root = root,
                IsTurbine = spec.config == EngineConfiguration.Turbine,
            };

            var crankGo = new GameObject("CrankPivot");
            crankGo.layer = layer;
            crankGo.transform.SetParent(root.transform, false);
            rig.CrankPivot = crankGo.transform;

            var shroudGo = new GameObject("ShroudGroup");
            shroudGo.layer = layer;
            shroudGo.transform.SetParent(root.transform, false);
            rig.ShroudGroup = shroudGo.transform;

            var intakeGo = new GameObject("IntakeGroup");
            intakeGo.layer = layer;
            intakeGo.transform.SetParent(root.transform, false);
            rig.IntakeGroup = intakeGo.transform;

            var exhaustGo = new GameObject("ExhaustGroup");
            exhaustGo.layer = layer;
            exhaustGo.transform.SetParent(root.transform, false);
            rig.ExhaustGroup = exhaustGo.transform;

            var coolingGo = new GameObject("CoolingGroup");
            coolingGo.layer = layer;
            coolingGo.transform.SetParent(root.transform, false);
            rig.CoolingGroup = coolingGo.transform;

            int cyl = Mathf.Clamp(spec.cylinders, 1, 16);
            float boreScale = spec.boreStroke == EngineBoreStroke.Overbore ? 1.18f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 0.88f : 1.0f);
            float strokeScale = spec.boreStroke == EngineBoreStroke.Overbore ? 0.86f
                : (spec.boreStroke == EngineBoreStroke.Oversquare ? 1.20f : 1.0f);

            float intakeScale = Mathf.Lerp(0.65f, 1.55f, Mathf.Clamp01((spec.intakeLitres - 0.5f) / 24f));

            if (rig.IsTurbine)
            {
                BuildTurbine(rig, cyl, boreScale, strokeScale, intakeScale, layer);
                rig.BoundsRadius = Mathf.Clamp(1.05f + cyl * 0.04f, 1.15f, 1.85f);
            }
            else
            {
                float length = BuildPistonLayout(rig, spec.config, cyl, boreScale, strokeScale, spec.cooling, layer);
                BuildIntake(rig, spec.config, length, intakeScale, layer);
                BuildCooling(rig, spec.cooling, spec.config, length, layer);
                rig.BoundsRadius = Mathf.Clamp(0.95f + length * 0.45f, 1.1f, 2.25f);
            }

            rig.ShroudRest = rig.ShroudGroup.localPosition;
            rig.IntakeRest = rig.IntakeGroup.localPosition;
            rig.ExhaustRest = rig.ExhaustGroup.localPosition;
            rig.CoolingRest = rig.CoolingGroup.localPosition;

            rig.SetExplode(explode01);
            float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
            rig.ApplyStatusTints(sheet.refusals, heatRatio, running);
            return rig;
        }

        private static void BuildTurbine(EngineWorksRig rig, int stages, float boreScale, float strokeScale,
            float intakeScale, int layer)
        {
            float len = Mathf.Clamp(0.95f + stages * 0.09f, 1.1f, 2.35f);
            float radius = Mathf.Clamp(0.28f * boreScale + stages * 0.008f, 0.28f, 0.52f);

            // Base frame / mounts
            Part(PrimitiveType.Cube, "TurbineFrame", rig.Root.transform,
                new Vector3(0f, -radius - 0.14f, 0f), new Vector3(radius * 1.55f, 0.10f, len * 0.85f), _blockMat, layer);

            // Compressor front bell + intake lip
            Part(PrimitiveType.Cylinder, "IntakeBell", rig.IntakeGroup,
                new Vector3(0f, 0f, -len * 0.48f),
                new Vector3(radius * 2.15f * Mathf.Lerp(0.85f, 1.18f, intakeScale * 0.65f), 0.13f, radius * 2.15f * Mathf.Lerp(0.85f, 1.18f, intakeScale * 0.65f)),
                _intakeMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.IntakeRenderers);

            // Compressor housing
            Part(PrimitiveType.Cylinder, "CompressorCore", rig.Root.transform,
                new Vector3(0f, 0f, -len * 0.22f), new Vector3(radius * 1.75f, len * 0.20f, radius * 1.75f),
                _metalMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.KnockRenderers);

            // Combustor ring + top shroud
            Part(PrimitiveType.Cylinder, "CombustorRing", rig.ShroudGroup,
                new Vector3(0f, 0f, len * 0.08f), new Vector3(radius * 2.05f, len * 0.17f, radius * 2.05f),
                _shroudMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.KnockRenderers);

            // Exhaust diffuser & nozzle
            Part(PrimitiveType.Cylinder, "ExhaustDiffuser", rig.ExhaustGroup,
                new Vector3(0f, 0f, len * 0.36f), new Vector3(radius * 1.52f, len * 0.18f, radius * 1.52f),
                _exhaustMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.ExhaustRenderers);
            Part(PrimitiveType.Cylinder, "ExhaustNozzle", rig.ExhaustGroup,
                new Vector3(0f, 0f, len * 0.56f), new Vector3(radius * 1.18f, 0.12f, radius * 1.18f),
                _exhaustMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.ExhaustRenderers);

            // Rotating turbine fan hub + blades
            var fan = new GameObject("FanPivot");
            fan.layer = layer;
            fan.transform.SetParent(rig.Root.transform, false);
            fan.transform.localPosition = new Vector3(0f, 0f, -len * 0.52f);
            rig.FanPivot = fan.transform;

            Part(PrimitiveType.Sphere, "Spinner", fan.transform,
                new Vector3(0f, 0f, -0.05f), Vector3.one * (radius * 0.62f), _chromeMat, layer);

            int blades = Mathf.Clamp(6 + stages / 2, 7, 14);
            for (int i = 0; i < blades; i++)
            {
                float ang = (360f / blades) * i;
                var q = Quaternion.Euler(0f, 0f, ang) * Quaternion.Euler(0f, 22f, 0f);
                Part(PrimitiveType.Cube, "Blade", fan.transform,
                    Quaternion.Euler(0f, 0f, ang) * new Vector3(0f, radius * 0.56f, 0f),
                    new Vector3(0.055f, radius * 0.78f, 0.022f), _chromeMat, layer, q);
            }

            // Cooling bypass ring
            Part(PrimitiveType.Cylinder, "CoolingJacket", rig.CoolingGroup,
                new Vector3(0f, radius * 0.85f, -len * 0.04f),
                new Vector3(0.14f, len * 0.34f, 0.14f), _copperMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.CoolingRenderers);

            // Central rotor shaft visible when exploded
            Part(PrimitiveType.Cylinder, "RotorShaft", rig.CrankPivot,
                Vector3.zero, new Vector3(0.10f, len * 0.45f, 0.10f), _chromeMat, layer, Quaternion.Euler(90f, 0f, 0f));
            // Rear coupling flange
            Part(PrimitiveType.Cylinder, "RearFlange", rig.CrankPivot,
                new Vector3(0f, 0f, len * 0.66f), new Vector3(radius * 0.70f, 0.035f, radius * 0.70f),
                _pistonMat, layer, Quaternion.Euler(90f, 0f, 0f));
            // Fuel rails
            Part(PrimitiveType.Cylinder, "FuelRail", rig.Root.transform,
                new Vector3(radius * 0.96f, radius * 0.25f, 0f),
                new Vector3(0.045f, len * 0.35f, 0.045f), _copperMat, layer, Quaternion.Euler(90f, 0f, 0f));
            Part(PrimitiveType.Cylinder, "FuelRailL", rig.Root.transform,
                new Vector3(-radius * 0.96f, radius * 0.25f, 0f),
                new Vector3(0.045f, len * 0.35f, 0.045f), _copperMat, layer, Quaternion.Euler(90f, 0f, 0f));
            // Side cooling fins
            for (int f = -1; f <= 1; f += 2)
                Part(PrimitiveType.Cube, "BypassMount", rig.Root.transform,
                    new Vector3(f * radius * 0.88f, -radius * 0.48f, -len * 0.06f),
                    new Vector3(0.12f, 0.22f, len * 0.22f * strokeScale), _finMat, layer);
        }

        private static float BuildPistonLayout(EngineWorksRig rig, EngineConfiguration config,
            int cyl, float boreScale, float strokeScale, EngineCooling cooling, int layer)
        {
            float spacing = 0.21f * Mathf.Clamp(boreScale, 0.9f, 1.15f);
            float cylRad = 0.088f * boreScale;
            float cylLen = 0.26f * strokeScale;
            bool finned = cooling == EngineCooling.Air;

            int perBank = config switch
            {
                EngineConfiguration.V       => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Boxer   => Mathf.Max(1, cyl / 2),
                EngineConfiguration.Opposed => Mathf.Max(1, cyl / 2),
                EngineConfiguration.W       => Mathf.Max(1, cyl / 3),
                _                           => cyl,
            };

            float length = config == EngineConfiguration.Radial
                ? 0.56f
                : Mathf.Max(0.42f, (perBank - 1) * spacing + 0.34f);

            // Crankcase & oil sump
            float caseW = config switch
            {
                EngineConfiguration.Boxer => 0.36f,
                EngineConfiguration.V     => 0.38f,
                EngineConfiguration.W     => 0.46f,
                _                         => 0.30f,
            };
            Part(PrimitiveType.Cube, "Crankcase", rig.Root.transform,
                new Vector3(0f, -0.06f, 0f), new Vector3(caseW, 0.22f, length), _blockMat, layer);
            Part(PrimitiveType.Cube, "OilSump", rig.Root.transform,
                new Vector3(0f, -0.22f, 0f), new Vector3(caseW * 0.92f, 0.12f, length * 0.94f), _metalMat, layer);

            // Crankshaft + front pulley + rear flywheel
            Part(PrimitiveType.Cylinder, "Crankshaft", rig.CrankPivot,
                new Vector3(0f, -0.06f, 0f), new Vector3(0.065f, length * 0.56f, 0.065f),
                _chromeMat, layer, Quaternion.Euler(90f, 0f, 0f));
            Part(PrimitiveType.Cylinder, "FrontPulley", rig.CrankPivot,
                new Vector3(0f, -0.06f, -length * 0.55f), new Vector3(0.24f, 0.032f, 0.24f),
                _metalMat, layer, Quaternion.Euler(90f, 0f, 0f));
            Part(PrimitiveType.Cylinder, "PulleyHub", rig.CrankPivot,
                new Vector3(0f, -0.06f, -length * 0.59f), new Vector3(0.09f, 0.04f, 0.09f),
                _pistonMat, layer, Quaternion.Euler(90f, 0f, 0f));
            Part(PrimitiveType.Cylinder, "Flywheel", rig.CrankPivot,
                new Vector3(0f, -0.06f, length * 0.55f), new Vector3(0.36f, 0.04f, 0.36f),
                _finMat, layer, Quaternion.Euler(90f, 0f, 0f));

            // Cylinders, pistons, rods, headers & valve covers
            if (config == EngineConfiguration.Radial)
            {
                for (int i = 0; i < cyl; i++)
                {
                    float angDeg = (360f / cyl) * i;
                    var rot = Quaternion.Euler(0f, 0f, angDeg);
                    Vector3 axis = rot * Vector3.up;
                    AddCylinderAssembly(rig, new Vector3(0f, -0.06f, 0f), axis, rot, cylRad, cylLen,
                        i * (Mathf.PI * 2f / cyl), finned, true, layer);
                }
                Part(PrimitiveType.Cylinder, "RadialShroud", rig.ShroudGroup,
                    new Vector3(0f, -0.06f, -0.02f), new Vector3(0.92f, 0.09f, 0.92f),
                    _shroudMat, layer, Quaternion.Euler(90f, 0f, 0f));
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
                int count = (b == bankAngles.Length - 1) ? Mathf.Max(1, cyl - placed) : perBank;
                float zStart = -(count - 1) * spacing * 0.5f;

                for (int i = 0; i < count; i++)
                {
                    float z = zStart + i * spacing;
                    Vector3 origin = new Vector3(0f, config == EngineConfiguration.Opposed && b == 1 ? -0.10f : -0.04f, z);
                    AddCylinderAssembly(rig, origin, axis, rot, cylRad, cylLen,
                        (placed + i) * 1.37f, finned, true, layer);
                }

                // Valve cover / shroud rail along the bank
                Vector3 coverPos = new Vector3(0f, -0.04f, 0f) + axis * (cylLen + 0.14f);
                Part(PrimitiveType.Cube, $"ValveCover_{b}", rig.ShroudGroup,
                    coverPos, new Vector3(cylRad * 2.15f, 0.075f, count * spacing + 0.06f),
                    _shroudMat, layer, rot);

                // Exhaust collector pipe along bank outer flank
                float side = ang < -5f ? -1f : 1f;
                Vector3 exPos = coverPos + new Vector3(side * 0.18f, -0.06f, 0f);
                if (config == EngineConfiguration.Boxer) exPos = axis * (cylLen * 0.7f) + new Vector3(0f, -0.16f, 0f);
                Part(PrimitiveType.Cylinder, $"ExhaustCollector_{b}", rig.ExhaustGroup,
                    exPos, new Vector3(0.065f, length * 0.52f, 0.065f),
                    _exhaustMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.ExhaustRenderers);

                placed += count;
            }
            return length;
        }

        private static void AddCylinderAssembly(EngineWorksRig rig, Vector3 origin, Vector3 axis,
            Quaternion rot, float rad, float len, float phase, bool finned, bool addHeader, int layer)
        {
            Vector3 mid = origin + axis * (len * 0.5f + 0.04f);
            Part(PrimitiveType.Cylinder, "CylBarrel", rig.Root.transform,
                mid, new Vector3(rad * 2f, len * 0.5f, rad * 2f),
                _metalMat, layer, rot, rig.KnockRenderers);

            // Cylinder head cap
            Vector3 head = origin + axis * (len + 0.08f);
            Part(PrimitiveType.Cube, "CylHead", rig.Root.transform,
                head, new Vector3(rad * 2.25f, 0.06f, rad * 2.1f),
                _finMat, layer, rot, rig.KnockRenderers);

            // Air-cooling fins when air-cooled
            if (finned)
            {
                for (int f = 0; f < 3; f++)
                {
                    Vector3 fp = origin + axis * (len * (0.28f + f * 0.24f) + 0.04f);
                    Part(PrimitiveType.Cylinder, "Fin", rig.CoolingGroup,
                        fp, new Vector3(rad * 2.48f, 0.012f, rad * 2.48f),
                        _finMat, layer, rot, rig.CoolingRenderers);
                }
            }

            // Moving piston & connecting rod (visible when exploded or looking from underside)
            Vector3 pBase = origin + axis * (len * 0.58f + 0.02f);
            var piston = Part(PrimitiveType.Cylinder, "Piston", rig.Root.transform,
                pBase, new Vector3(rad * 1.48f, 0.045f, rad * 1.48f), _pistonMat, layer, rot);
            var rod = Part(PrimitiveType.Cube, "Rod", rig.Root.transform,
                origin + axis * (len * 0.30f), new Vector3(0.026f, len * 0.45f, 0.026f), _chromeMat, layer, rot);
            rig.Pistons.Add(piston.transform);
            rig.Rods.Add(rod.transform);
            rig.PistonBasePos.Add(pBase);
            rig.PistonAxis.Add(axis);
            rig.PistonPhase.Add(phase);

            if (addHeader)
            {
                Vector3 hPos = origin + axis * (len * 0.72f + 0.04f) + (rot * new Vector3(0.14f, 0f, 0f));
                Part(PrimitiveType.Cylinder, "Header", rig.ExhaustGroup,
                    hPos, new Vector3(0.038f, 0.07f, 0.038f),
                    _exhaustMat, layer, rot * Quaternion.Euler(0f, 0f, 90f), rig.ExhaustRenderers);
            }
        }

        private static void BuildIntake(EngineWorksRig rig, EngineConfiguration config,
            float length, float intakeScale, int layer)
        {
            float y = config == EngineConfiguration.Boxer ? 0.24f
                : config == EngineConfiguration.Radial ? 0.58f
                : 0.48f;
            float x = config == EngineConfiguration.Inline ? -0.22f : 0f;

            // Main intake plenum
            Part(PrimitiveType.Cube, "IntakePlenum", rig.IntakeGroup,
                new Vector3(x, y, 0f),
                new Vector3(0.22f * intakeScale, 0.13f * Mathf.Lerp(0.85f, 1.25f, intakeScale * 0.5f), length * 0.78f),
                _intakeMat, layer, null, rig.IntakeRenderers);

            // Air filter drum on top/front
            Part(PrimitiveType.Cylinder, "AirFilter", rig.IntakeGroup,
                new Vector3(x, y + 0.11f, -length * 0.18f),
                new Vector3(0.14f * intakeScale, 0.06f, 0.14f * intakeScale),
                _pistonMat, layer, null, rig.IntakeRenderers);
        }

        private static void BuildCooling(EngineWorksRig rig, EngineCooling cooling,
            EngineConfiguration config, float length, int layer)
        {
            if (cooling == EngineCooling.Air) return;

            if (cooling == EngineCooling.RawWater)
            {
                // Copper heat exchanger drum + inlet/outlet pipes
                Part(PrimitiveType.Cylinder, "HeatExchanger", rig.CoolingGroup,
                    new Vector3(0.28f, -0.02f, 0f), new Vector3(0.12f, length * 0.36f, 0.12f),
                    _copperMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.CoolingRenderers);
                Part(PrimitiveType.Cylinder, "WaterIn", rig.CoolingGroup,
                    new Vector3(0.28f, 0.11f, -length * 0.28f), new Vector3(0.04f, 0.14f, 0.04f),
                    _copperMat, layer, null, rig.CoolingRenderers);
                Part(PrimitiveType.Cylinder, "WaterOut", rig.CoolingGroup,
                    new Vector3(0.28f, -0.15f, length * 0.28f), new Vector3(0.04f, 0.14f, 0.04f),
                    _copperMat, layer, null, rig.CoolingRenderers);
                return;
            }

            // Closed-loop front radiator core + hoses
            float radZ = -length * 0.66f;
            float radW = config == EngineConfiguration.Boxer ? 0.86f : 0.62f;
            Part(PrimitiveType.Cube, "RadiatorFrame", rig.CoolingGroup,
                new Vector3(0f, 0.06f, radZ), new Vector3(radW, 0.48f, 0.07f),
                _blockMat, layer, null, rig.CoolingRenderers);
            Part(PrimitiveType.Cube, "RadiatorCore", rig.CoolingGroup,
                new Vector3(0f, 0.06f, radZ - 0.01f), new Vector3(radW - 0.08f, 0.40f, 0.06f),
                _copperMat, layer, null, rig.CoolingRenderers);
            Part(PrimitiveType.Cylinder, "UpperHose", rig.CoolingGroup,
                new Vector3(0.18f, 0.22f, radZ * 0.72f), new Vector3(0.042f, 0.18f, 0.042f),
                _hoseMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.CoolingRenderers);
            Part(PrimitiveType.Cylinder, "LowerHose", rig.CoolingGroup,
                new Vector3(-0.18f, -0.12f, radZ * 0.72f), new Vector3(0.042f, 0.18f, 0.042f),
                _hoseMat, layer, Quaternion.Euler(90f, 0f, 0f), rig.CoolingRenderers);
        }
    }
}
