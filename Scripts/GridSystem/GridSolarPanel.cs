// Assets/Scripts/VoxelEngine/GridSystem/GridSolarPanel.cs
//
// Solar panel that generates power based on sunlight exposure.
// Works on both ground placements and ships/vehicles.
//
// Phase 5: now requires LINE-OF-SIGHT to the sun via the CosmicRegistry. On a spherical
// planet, the sun is occluded by the planet itself on the night side → solar panels produce
// ZERO power at night. This is checked via a ray-vs-sphere occlusion test (cheap, no physics).

using UnityEngine;
using VoxelEngine.Cosmos;
using VoxelEngine.Environment;

namespace VoxelEngine.GridSystem
{
    public class GridSolarPanel : GridBlock
    {
        [Header("Solar")]
        [Tooltip("Maximum power output in full sunlight (W).")]
        public float maxOutput = 400f;

        [Tooltip("Panel normal direction check interval (seconds).")]
        public float checkInterval = 1f;

        private float _currentOutput;
        private float _timer;
        private float _localSmog01;
        private float _pollutionEfficiency01 = 1f;

        public override float PowerOutput => Enabled ? _currentOutput : 0f;

        /// <summary>Current wattage being generated right now (0 when disabled).</summary>
        public float CurrentOutput => PowerOutput;

        /// <summary>0..1 efficiency = current output ÷ rated max (sunlight × weather × local air).</summary>
        public float Efficiency01 => maxOutput > 0f ? Mathf.Clamp01(PowerOutput / maxOutput) : 0f;
        public float LocalSmog01 => _localSmog01;
        public float PollutionEfficiency01 => _pollutionEfficiency01;
        public string SunlightStatus { get; private set; } = "WAITING";

        private void Update()
        {
            _timer += Time.deltaTime;
            if (_timer < checkInterval) return;
            _timer = 0;

            float sunDot = 0f;
            bool hasSun = false, belowHorizon = false, shadowed = false;
            Vector3 sunDir = GetSunDirection();

            if (sunDir.sqrMagnitude > 0.01f)
            {
                hasSun = true;
                sunDot = Mathf.Clamp01(Vector3.Dot(transform.up, sunDir));
                belowHorizon = !CanSeeSun(sunDir);
                if (belowHorizon) sunDot = 0f;

                // Also check for local obstructions (buildings, terrain).
                if (sunDot > 0f && Physics.Raycast(transform.position + transform.up * 0.3f, sunDir, 100f))
                {
                    sunDot *= 0.1f;
                    shadowed = true;
                }
            }

            // Weather & Planetary Seasons affect solar output.
            //
            // 17.31.0-dev: a panel reads the sky above ITSELF. Before regions the body had one
            // weather, so a panel anywhere on the planet felt the same storm; now the state's
            // penalty only applies to the share of the weather system actually over this panel
            // (PrecipitationAt), and a panel 2 km outside the rain band is simply in sunshine.
            var wm = Weather.WeatherManager.Instance;
            float weatherMult = 1f;
            if (wm != null)
            {
                float stateMult = wm.LocalState switch
                {
                    Weather.WeatherState.Overcast   => 0.5f,
                    Weather.WeatherState.LightRain  => 0.3f,
                    Weather.WeatherState.HeavyRain  => 0.1f,
                    Weather.WeatherState.Snow       => 0.4f,
                    Weather.WeatherState.Blizzard   => 0.05f,
                    _ => 1f
                };
                weatherMult = Mathf.Lerp(1f, stateMult, Mathf.Clamp01(wm.PrecipitationAt(transform.position)));
            }

            var season = Weather.PlanetarySeasons.GetCurrentSeasonInfo();
            float seasonSolarMult = season.solarMultiplier;

            _localSmog01 = PollutionService.SampleAirborne01(transform.position);
            _pollutionEfficiency01 = Mathf.Lerp(1f, 0.65f, _localSmog01);
            _currentOutput = maxOutput * sunDot * weatherMult * seasonSolarMult
                * _pollutionEfficiency01;
            SunlightStatus = !Enabled ? "DISABLED"
                : !hasSun ? "NO SUN SOURCE"
                : belowHorizon ? "NIGHT"
                : sunDot <= 0f ? "PANEL MISALIGNED"
                : shadowed ? "SHADOWED"
                : _currentOutput > 1f ? "GENERATING"
                : "WEATHER / AIR REDUCED";
        }

        /// <summary>
        /// Get the current sun direction from the CosmicRegistry (the actual star position
        /// relative to the active body). Falls back to the scene's directional light.
        /// </summary>
        private Vector3 GetSunDirection()
        {
            var registry = CosmicRegistry.Instance;
            var body = GravityProvider.ActiveBody;
            if (registry != null && registry.IsReady && body != null && registry.Sun != null)
            {
                // Find the active body's cosmic position.
                Vector3 bodyKmPos = Vector3.zero;
                for (int i = 0; i < registry.Bodies.Count; i++)
                {
                    if (registry.Bodies[i].settings == body.settings)
                    {
                        bodyKmPos = registry.Bodies[i].positionKm;
                        break;
                    }
                }
                Vector3 dir = registry.Sun.positionKm - bodyKmPos;
                if (dir.sqrMagnitude > 1f) return dir.normalized;
            }
            // Fallback: scene directional light.
            var mainLight = RenderSettings.sun;
            if (mainLight != null) return -mainLight.transform.forward;
            return Vector3.zero;
        }

        /// <summary>
        /// Check if the sun is visible from this position (not occluded by the planet itself).
        /// On a sphere, the planet blocks the sun when it's below the local horizon. We test
        /// this by checking if the sun direction has a positive component along the radial up.
        /// </summary>
        private bool CanSeeSun(Vector3 sunDir)
        {
            var body = GravityProvider.ActiveBody;
            if (body == null) return true; // flat world: no planet occlusion

            // Radial up at the panel's position.
            Vector3 radialUp = body.UpAt(transform.position);
            // If the sun is below the horizon (dot < 0), the planet is in the way.
            float horizonDot = Vector3.Dot(sunDir, radialUp);
            return horizonDot > -0.05f; // small tolerance for grazing angles
        }
    }
}
