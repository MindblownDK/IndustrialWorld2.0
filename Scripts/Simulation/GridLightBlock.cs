// Assets/Scripts/VoxelEngine/Simulation/GridLightBlock.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║  INDUSTRIAL WORLD — GRID LIGHT BLOCK                            ║
// ║  Small spotlight / floodlight for grid vehicles and bases.      ║
// ║  Configurable color, intensity, range. Toggles with grid power. ║
// ╚══════════════════════════════════════════════════════════════════╝
// v5.57.0-dev — Motion activation option for player-sensitive spotlights.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;

namespace VoxelEngine.Simulation
{
    /// <summary>
    /// A light block that attaches to a grid (ship, rover, station).
    /// Draws power from the grid and can be toggled on/off.
    /// </summary>
    public class GridLightBlock : GridBlock, IGridDataProvider
    {
        [Header("Light Configuration")]
        [Tooltip("Light colour. Can be changed at runtime.")]
        public Color lightColor = Color.white;

        [Tooltip("Maximum range of the spotlight in meters.")]
        public float range = 20f;

        [Tooltip("Spotlight cone angle in degrees.")]
        [Range(10f, 170f)]
        public float spotAngle = 60f;

        [Tooltip("Light intensity (brightness).")]
        public float intensity = 3f;

        [Tooltip("Type of light — Spot (focused beam) or Point (omni).")]
        public LightType lightType = LightType.Spot;

        [Header("Motion Activation")]
        [Tooltip("Only turn on when a player is near this spotlight.")]
        public bool motionActivated;
        [Tooltip("Player detection radius in meters.")]
        public float motionRadius = 8f;
        [Tooltip("Seconds to stay on after the last player detection.")]
        public float motionGraceSeconds = 2.5f;

        [Header("Power")]
        [Tooltip("Power consumed while the light is enabled.")]
        public float wattsDraw = 25f;

        // ── Runtime ───────────────────────────────────────────────────

        private readonly List<Light> _lights = new();
        private Renderer _indicatorRenderer;
        private MaterialPropertyBlock _indicatorBlock;
        // -1 = nothing pushed yet, so the first Update always applies the real state.
        private int _lastOnState = -1;
        private float _motionCheckTimer;
        private float _lastMotionTime = -999f;
        private bool _lightsReady;

        // 18.17.2-dev: last values pushed into the Light components. A light block had
        // no change detection at all - every placed lamp rewrote six native Light
        // properties on every frame, forever, whether anything had moved or not.
        private bool _settingsApplied;
        private Color _appliedColor;
        private float _appliedRange, _appliedIntensity, _appliedSpotAngle;
        private LightType _appliedType;

        /// <summary>Power consumed while the light is enabled. It is still counted when the
        /// grid is under-powered so total current loss remains visible in Power displays.</summary>
        public override float PowerDraw => Enabled ? Mathf.Max(0f, wattsDraw) : 0f;

        public bool HasGridPower => Enabled && Grid != null && Grid.HasPower;
        public bool MotionSatisfied => !motionActivated || Time.time - _lastMotionTime <= Mathf.Max(0.1f, motionGraceSeconds);
        public bool IsIlluminating => HasGridPower && MotionSatisfied;
        public bool IsOnline => IsIlluminating;

        // ── IGridDataProvider ─────────────────────────────────────────
        public string SourceName => string.IsNullOrWhiteSpace(blockName) || blockName == "Armor Block"
            ? "Grid Light Block"
            : blockName;

        public string DataCategory => "Light";

        public string GetDisplayData()
        {
            string state = !Enabled ? "DISABLED" : Grid == null ? "UNPLACED" : !Grid.HasPower ? "NO POWER" : motionActivated && !MotionSatisfied ? "MOTION STANDBY" : "ONLINE";
            return "LIGHT\n" + state + "\n" +
                   "Draw " + FormatWatts(PowerDraw) + "\n" +
                   "Range " + range.ToString("0.#") + "m\n" +
                   "Intensity " + intensity.ToString("0.#");
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            if (string.IsNullOrWhiteSpace(blockName) || blockName == "Armor Block")
                blockName = "Grid Light Block";
            CreateLight();
            _lightsReady = true;
        }

        private void CreateLight()
        {
            CacheLights();
            if (_lights.Count == 0)
            {
                Transform existingLight = transform.Find("GridLight");
                GameObject lightGo = existingLight != null ? existingLight.gameObject : new GameObject("GridLight");
                lightGo.transform.SetParent(transform, false);
                lightGo.transform.localPosition = Vector3.forward * 0.3f;
                lightGo.transform.localRotation = Quaternion.identity;

                var light = lightGo.GetComponent<Light>();
                if (light == null) light = lightGo.AddComponent<Light>();
                light.shadows = LightShadows.Soft;
                _lights.Add(light);
            }

            ApplyLightSettings();
            CreateEmissiveIndicator();
        }

        private void CacheLights()
        {
            _lights.Clear();
            var found = GetComponentsInChildren<Light>(true);
            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] == null) continue;
                // Status/indicator lights are decorative and should not become beam emitters.
                if (found[i].name.IndexOf("Status", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                _lights.Add(found[i]);
            }
        }

        private void CreateEmissiveIndicator()
        {
            Transform existingIndicator = transform.Find("LightIndicator");
            GameObject indicator;
            if (existingIndicator == null)
            {
                indicator = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                indicator.name = "LightIndicator";
                indicator.transform.SetParent(transform, false);
                indicator.transform.localPosition = Vector3.forward * 0.4f;
                indicator.transform.localScale = Vector3.one * 0.12f;

                var col = indicator.GetComponent<Collider>();
                if (col != null) Destroy(col);
            }
            else
            {
                indicator = existingIndicator.gameObject;
            }

            _indicatorRenderer = indicator.GetComponent<Renderer>();
            if (_indicatorRenderer != null && _indicatorRenderer.sharedMaterial == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                _indicatorRenderer.sharedMaterial = new Material(shader) { name = "GridLightIndicator_Runtime" };
            }

            _indicatorBlock ??= new MaterialPropertyBlock();
        }

        private void Update()
        {
            // One lookup, once. `_lights.Count == 0` is a live test, so the old line
            // re-ran CacheLights (GetComponentsInChildren, which allocates) every frame
            // on any block whose beam light had been removed.
            if (!_lightsReady)
            {
                CreateLight();
                _lightsReady = true;
            }

            TickMotionSensor();
            ApplyLightSettings();

            // Only touch the lights and the indicator when the answer actually changed.
            int onState = IsIlluminating ? 1 : 0;
            if (onState == _lastOnState) return;

            _lastOnState = onState;
            for (int i = 0; i < _lights.Count; i++)
                if (_lights[i] != null) _lights[i].enabled = onState == 1;
            UpdateIndicator(onState == 1);
        }

        private void TickMotionSensor()
        {
            if (!motionActivated) return;
            _motionCheckTimer -= Time.deltaTime;
            if (_motionCheckTimer > 0f) return;
            _motionCheckTimer = 0.20f;

            var players = Object.FindObjectsByType<VoxelEngine.Player.PlayerController>(FindObjectsInactive.Exclude);
            float radiusSqr = Mathf.Max(0.1f, motionRadius) * Mathf.Max(0.1f, motionRadius);
            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] == null) continue;
                if ((players[i].transform.position - transform.position).sqrMagnitude <= radiusSqr)
                {
                    _lastMotionTime = Time.time;
                    return;
                }
            }
        }

        /// <summary>
        /// Pushes the authored settings into the Light components, but only when one of
        /// them has actually moved. Reading the fields it is about to write is cheaper
        /// than six native property writes per light per frame, and it keeps the runtime
        /// setters (SetColor / SetRange / SetIntensity) working without extra plumbing.
        /// </summary>
        private void ApplyLightSettings()
        {
            if (_lights.Count == 0) return;
            if (_settingsApplied
                && lightColor == _appliedColor
                && lightType == _appliedType
                && Mathf.Approximately(range, _appliedRange)
                && Mathf.Approximately(intensity, _appliedIntensity)
                && Mathf.Approximately(spotAngle, _appliedSpotAngle))
                return;

            _settingsApplied = true;
            _appliedColor = lightColor;
            _appliedType = lightType;
            _appliedRange = range;
            _appliedIntensity = intensity;
            _appliedSpotAngle = spotAngle;

            float litRange = Mathf.Max(0f, range);
            float litIntensity = Mathf.Max(0f, intensity);
            float litAngle = Mathf.Clamp(spotAngle, 10f, 170f);
            for (int i = 0; i < _lights.Count; i++)
            {
                var light = _lights[i];
                if (light == null) continue;
                light.type = lightType;
                light.color = lightColor;
                light.range = litRange;
                light.intensity = litIntensity;
                light.spotAngle = litAngle;
                light.shadows = LightShadows.Soft;
            }
        }

        private void UpdateIndicator(bool online)
        {
            if (_indicatorRenderer == null) return;

            Color indicatorColor = !Enabled
                ? new Color(0.25f, 0.25f, 0.25f, 0.55f)
                : online ? lightColor : new Color(0.95f, 0.18f, 0.10f, 0.85f);
            float emissionStrength = online ? Mathf.Max(0.25f, intensity) : 0.15f;

            _indicatorBlock ??= new MaterialPropertyBlock();
            _indicatorRenderer.GetPropertyBlock(_indicatorBlock);
            _indicatorBlock.SetColor("_Color", indicatorColor);
            _indicatorBlock.SetColor("_BaseColor", indicatorColor);
            _indicatorBlock.SetColor("_EmissionColor", indicatorColor * emissionStrength);
            _indicatorRenderer.SetPropertyBlock(_indicatorBlock);
        }

        public void SetMotionActivated(bool activated)
        {
            motionActivated = activated;
            if (!activated) _lastMotionTime = Time.time;
        }

        /// <summary>Change the light colour at runtime.</summary>
        public void SetColor(Color newColor)
        {
            lightColor = newColor;
            ApplyLightSettings();
            UpdateIndicator(IsOnline);
        }

        /// <summary>Change the light range at runtime.</summary>
        public void SetRange(float newRange)
        {
            range = Mathf.Max(0f, newRange);
            ApplyLightSettings();
        }

        /// <summary>Change the light intensity at runtime.</summary>
        public void SetIntensity(float newIntensity)
        {
            intensity = Mathf.Max(0f, newIntensity);
            ApplyLightSettings();
            UpdateIndicator(IsOnline);
        }

        private static string FormatWatts(float watts)
        {
            float abs = Mathf.Abs(watts);
            if (abs >= 1000000f) return (watts / 1000000f).ToString("0.##") + " MW";
            if (abs >= 1000f) return (watts / 1000f).ToString("0.#") + " kW";
            return watts.ToString("0") + " W";
        }
    }
}
