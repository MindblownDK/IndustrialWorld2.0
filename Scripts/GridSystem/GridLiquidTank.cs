// Assets/Scripts/VoxelEngine/GridSystem/GridLiquidTank.cs
//
// Unified liquid tank for grids — replaces the old GridWaterTank and
// GridLiquidFuelTank. The liquid type is configurable from the tank UI (only
// while empty), it can be drained (voids its contents), and its stored liquid
// adds mass to the ship (litres × density).
//
// 21.7.0 — the tank also owns the temperature of what is inside it, because one
// fraction cares: a heavy residual fuel sets solid around 55 °C and only pumps at
// a trickle until it is warmed. The tank steps that temperature on an existing
// throttled tick (GridThermalSystem's 0.25 s resolve, or a running engine's 0.2 s
// accumulator), soaks heat from its own steel in a warm engine bay, and carries an
// optional immersion heater that runs on the hull's power balance. Everything else
// in the game pours at 100% at any temperature, so no other tank grows a control.

using UnityEngine;
using VoxelEngine.Items;

namespace VoxelEngine.GridSystem
{
    public enum GridTankMode
    {
        Auto,
        Stockpile
    }

    public class GridLiquidTank : GridBlock
    {
        [Header("Liquid Tank")]
        public LiquidType liquidType = LiquidType.Water;

        [Tooltip("Capacity in litres.")]
        public float capacity = 500f;
        public float stored;

        [Tooltip("Auto allows machines to draw from this tank. Stockpile keeps contents reserved.")]
        public GridTankMode mode = GridTankMode.Auto;

        [Header("Fluid Temperature (21.7.0)")]
        [Tooltip("Liquid temperature in °C. Only a residual fuel reads it; everything else pours cold.")]
        [SerializeField] private float _liquidTempC = VoxelEngine.Thermal.ThermalRules.FallbackAmbientC;
        [Tooltip("True once the fluid temperature has been seeded from the world, so an old save never reads 0 °C.")]
        [SerializeField] private bool _temperatureSeeded;
        [Tooltip("Immersion heater. Only offered, and only allowed to run, on a residual fuel.")]
        [SerializeField] private bool _immersionHeater;

        /// <summary>Element rating per litre of tank volume (W).</summary>
        private const float HeaterWattsPerLitre = 3f;
        /// <summary>One element never draws more than this, however large the tank.</summary>
        private const float HeaterMaxWatts = 6000f;
        /// <summary>How fast the element lifts the fluid. A cold tank reaches full flow in ~70 s.</summary>
        private const float HeaterRampKps = 0.60f;
        /// <summary>Soak rate toward the tank's own steel when nothing is heating it.</summary>
        private const float PassiveSoakKps = 0.10f;
        /// <summary>Two drivers may tick one tank in the same window; only one may step it.</summary>
        private const float MinStepIntervalSeconds = 0.12f;
        private const float MaxStepSeconds = 0.5f;

        private float _stepStamp = -1f;

        public float Fill01 => capacity > 0 ? Mathf.Clamp01(stored / capacity) : 0f;

        /// <summary>Stored liquid mass (kg) = litres × density. Feeds the ship's total mass.</summary>
        public override float ContentMass => stored * liquidType.DensityKgPerL();

        public override void OnPlaced()
        {
            base.OnPlaced();
            EnsureTemperatureSeeded();
            if (Grid != null && GridLiquidNetwork.Instance != null)
                GridLiquidNetwork.Instance.RegisterTank(Grid, this);
            // A tank dropped beside a run that is already plumbed re-dresses that joint now,
            // instead of waiting for the pipe to be placed or rotated again (21.6.4).
            VoxelEngine.Maritime.ManifoldBundles.NotifyTopologyChanged(transform.position, 3.5f);
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            if (Grid != null && GridLiquidNetwork.Instance != null)
                GridLiquidNetwork.Instance.UnregisterTank(Grid, this);
            VoxelEngine.Maritime.ManifoldBundles.Release(this);
        }

        /// <summary>Add up to capacity. Returns the litres actually accepted.</summary>
        public float Add(float litres)
        {
            if (litres <= 0) return 0;
            float space = capacity - stored;
            float take = Mathf.Min(space, litres);
            stored += take;
            return take;
        }

        /// <summary>Remove up to <paramref name="litres"/>. Returns the litres actually drawn.</summary>
        public float Remove(float litres)
        {
            if (litres <= 0) return 0;
            float take = Mathf.Min(stored, litres);
            stored -= take;
            return take;
        }

        public bool TryConsume(float litres)
        {
            if (stored < litres) return false;
            stored -= litres;
            return true;
        }

        /// <summary>Void the entire contents (drain valve).</summary>
        public void Drain() => stored = 0f;

        /// <summary>Change the carried liquid — only allowed when empty.</summary>
        public bool SetLiquidType(LiquidType t)        {
            if (stored > 0.001f) return false;
            liquidType = t;
            // The heater belongs to the residual fuel, not to the tank: switching the tank
            // to anything that pours cold drops it instead of leaving a live element behind.
            if (!t.RequiresHeating()) _immersionHeater = false;
            return true;
        }

        // ── Fluid temperature, heater and flow cap (21.7.0) ───────
        // The one owner of "how warm is what is in this tank, and how much of it will
        // actually pump". ThermalService, the engine tick and the panels all read it.

        /// <summary>Current fluid temperature in °C.</summary>
        public float LiquidTemperatureC
        {
            get { EnsureTemperatureSeeded(); return _liquidTempC; }
        }

        /// <summary>True when the tank holds a fraction that has to be warmed to pump.</summary>
        public bool NeedsHeating => liquidType.RequiresHeating();

        /// <summary>The player's switch, independent of whether power is reaching it.</summary>
        public bool ImmersionHeaterEnabled => _immersionHeater;

        /// <summary>Switched on and able to exist at all: only a residual fuel offers it.</summary>
        public bool HeaterRequested => _immersionHeater && liquidType.RequiresHeating();

        /// <summary>
        /// Fraction of the element's rating the hull actually delivers this tick. Scaled rather
        /// than switched, the way electrical propellers already read the same figure, so a
        /// starved element warms its tank slowly instead of chattering on and off.
        /// </summary>
        public float HeaterFeed01
            => HeaterRequested && Grid != null ? Mathf.Clamp01(Grid.PowerAvailability01) : 0f;

        /// <summary>The element is drawing (some) power right now.</summary>
        public bool HeaterRunning => HeaterFeed01 > 0.02f;

        /// <summary>Element rating in watts, zero unless this tank can heat anything at all.</summary>
        public float HeaterWatts
            => liquidType.RequiresHeating()
                ? Mathf.Clamp(Mathf.Round(capacity * HeaterWattsPerLitre / 10f) * 10f, 400f, HeaterMaxWatts)
                : 0f;

        /// <summary>
        /// The fraction of a requested draw this tank can actually deliver right now. 1 for
        /// every liquid that pours cold, and never below
        /// <see cref="LiquidTypeExt.HfoColdFlow01"/> for a residual fuel.
        /// </summary>
        public float FlowCap01 => liquidType.Pumpable01(LiquidTemperatureC);

        /// <summary>Flow cap as a whole percentage, for a panel that has to print it.</summary>
        public int FlowPercent => Mathf.RoundToInt(FlowCap01 * 100f);

        /// <summary>"VISCOUS" / "WARMING" / "HEATED", or empty for a liquid with no state.</summary>
        public string ThermalStateWord
        {
            get
            {
                if (!liquidType.RequiresHeating()) return string.Empty;
                float cap = FlowCap01;
                if (cap >= 0.999f) return "HEATED";
                return cap <= LiquidTypeExt.HfoColdFlow01 + 0.001f ? "VISCOUS" : "WARMING";
            }
        }

        /// <summary>Panel switch. Refused on any liquid that pours cold, so a heater can never
        /// be left drawing power for nothing.</summary>
        public void SetImmersionHeater(bool on)
        {
            _immersionHeater = on && liquidType.RequiresHeating();
        }

        /// <summary>
        /// One throttled step of the fluid's temperature. <paramref name="ambientC"/> is the
        /// air around the tank and <paramref name="steelC"/> the tank block's own temperature,
        /// which the grid's thermal solve already raises when an engine runs beside it - that
        /// is the passive waste-heat soak, with no second thermal model behind it.
        /// </summary>
        public void StepFluidTemperature(float dt, float ambientC, float steelC)
        {
            if (dt <= 0f) return;
            float now = Time.time;
            if (now - _stepStamp < MinStepIntervalSeconds) return;
            _stepStamp = now;
            if (!_temperatureSeeded)
            {
                _liquidTempC = ambientC;
                _temperatureSeeded = true;
            }

            dt = Mathf.Min(dt, MaxStepSeconds);
            float target;
            float rate;
            float feed = HeaterFeed01;
            if (feed > 0.02f)
            {
                target = LiquidTypeExt.HfoHeatedTargetC;
                rate = HeaterRampKps * feed;
            }
            else
            {
                // No element, or nothing to feed it: the tank holds whatever heat its own
                // steel gives it, which is the passive waste-heat soak of a running engine.
                target = Mathf.Clamp(steelC, ambientC, LiquidTypeExt.HfoMaxTemperatureC);
                rate = PassiveSoakKps;
            }
            if (target > LiquidTypeExt.HfoMaxTemperatureC) target = LiquidTypeExt.HfoMaxTemperatureC;
            _liquidTempC = Mathf.MoveTowards(_liquidTempC, target, rate * dt);
        }

        /// <summary>Puts a saved temperature and switch back. Legacy saves call neither, so the
        /// fluid is simply seeded to the world's ambient and nothing freezes.</summary>
        public void RestoreThermalState(float temperatureC, bool heaterOn)
        {
            _liquidTempC = Mathf.Clamp(temperatureC, -60f, LiquidTypeExt.HfoMaxTemperatureC);
            _temperatureSeeded = true;
            _immersionHeater = heaterOn && liquidType.RequiresHeating();
        }

        private void EnsureTemperatureSeeded()
        {
            if (_temperatureSeeded) return;
            _temperatureSeeded = true;
            _liquidTempC = VoxelEngine.Thermal.ThermalService.AmbientAt(transform.position);
        }

        /// <summary>
        /// The immersion heater is a real consumer on the hull's power balance. It declares its
        /// full draw whenever it is switched on - a resistor does not ask politely - and the
        /// grid's own availability figure decides how much of that it gets.
        /// </summary>
        public override float PowerDraw => HeaterRequested ? HeaterWatts : 0f;

        // ── Liquid canister exchange (9.16.0) ─────────────────────
        /// <summary>Pour one canister click (0.5 L) into this tank. Same liquid, or any into
        /// an empty tank. The canister must carry liquid.</summary>
        public bool TryPourCanister(ItemStack can)
        {
            if (can == null || !(can.item is VoxelEngine.Items.LiquidCanister)) return false;
            var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(can);
            if (carried == null) return false;
            if (stored > 0.001f && liquidType != carried.Value) return false;
            if (stored + VoxelEngine.Items.LiquidCanister.LitresPerClick > capacity + 0.001f) return false;
            liquidType = carried.Value;
            // Same rule as SetLiquidType: nothing that pours cold keeps a live element.
            if (!liquidType.RequiresHeating()) _immersionHeater = false;
            stored += VoxelEngine.Items.LiquidCanister.LitresPerClick;
            VoxelEngine.Items.LiquidCanister.RemoveMl(can, VoxelEngine.Items.LiquidCanister.PerClickMl);
            return true;
        }

        /// <summary>Draw one canister click (0.5 L) out of this tank into an empty canister.</summary>
        public bool TryFillCanister(ItemStack can)
        {
            if (can == null || !(can.item is VoxelEngine.Items.LiquidCanister)) return false;
            if (!VoxelEngine.Items.LiquidCanister.IsEmpty(can)) return false;
            if (stored < VoxelEngine.Items.LiquidCanister.LitresPerClick) return false;
            stored -= VoxelEngine.Items.LiquidCanister.LitresPerClick;
            VoxelEngine.Items.LiquidCanister.AddMl(can, liquidType, VoxelEngine.Items.LiquidCanister.PerClickMl);
            return true;
        }
    }
}
