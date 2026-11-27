// Assets/Scripts/VoxelEngine/Maritime/GridMaritimeEngine.cs
//
// Maritime engine block. Three tiers share one class:
//
//   Small  (Crude Inline-4 visual, 1×1×1 block)   — burns Wood/Coal items
//   Medium (Heavy Fuel Oil V8 visual)              — burns Heavy Fuel Oil
//   Giant  (MGO Marine V12 visual)                 — burns Marine Gas Oil
//
// Fuel is drawn from grid storage (cargo for solids, liquid tanks for liquids)
// into an internal buffer. FuelAvailable01 = buffer fill × throttle × penalties.
//
// REQUIRES an adjacent Exhaust Pipe — without one the engine chokes and
// produces zero torque. Turbochargers only boost when mounted on named engine
// attachment points.
//
// v6.11.0-dev — Realistic torque curve + repairable heat seizure:
//   • Torque curve: available torque sags as shaft speed climbs (marine-diesel
//     curve: 1.18× idle → 0.58× redline), so SPEED now costs TORQUE.
//   • Stress rises with speed and load-versus-curve: running an engine into the
//     redline genuinely overworks it; an overstressed engine also runs hotter.
//   • Critical heat (≥100°C) now SEIZES the engine: it stays broken until the
//     player repairs it with spare parts taken from the engine's own crafting
//     recipe (NeedsRepair → TryRepairCriticalFailure, repair requires the block
//     to have cooled below 80°C first).
//
// v6.10.0-dev — Modular Upgrade Modules + Dynamic Heat & Coolant Penalty System:
//   • Module Slots (2/3/4 by tier) accept EngineModuleItem upgrades.
//   • Live temperature model: <90°C normal, ≥90°C knocking (-25% fuel
//     efficiency), ≥100°C mechanical failure (shaft stops, black smoke).
//   • Efficiency Tuning Chip unlocks a mandatory active-coolant requirement
//     (engine overheats in ~15 s without coolant flow).
//   • Super-Cooler Radiator Jacket needs a continuous fresh/sea water feed.
//   • Honest fuel ETA: EstimatedFuelSecondsRemaining replaces the misleading
//     "buffer seconds" readout (burn time at the CURRENT throttle draw rate).

using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Thermal;

namespace VoxelEngine.Maritime
{
    /// <summary>Engine size tier — drives torque, RPM, fuel type, mass and turbo slots.</summary>
    public enum EngineTier : byte
    {
        /// <summary>Starter crude engine with a single 1×1×1 large-grid visual block. 1 small turbo slot.</summary>
        Small = 0,
        /// <summary>Large 4×3×2 visual heavy-fuel ship engine. 2 turbo slots (small or large).</summary>
        Medium = 1,
        /// <summary>Colossal 6×5×3 visual MGO ship engine. 4 turbo slots.</summary>
        Giant = 2,
    }

    public class GridMaritimeEngine : MaritimeBlockBase, IGridDataProvider, VoxelEngine.Thermal.IHeatSourceBlock
    {
        private const string TurboAttachmentNamePrefix = "Turbo attachment point ";
        private static Material _turboAttachmentMaterial;

        public override MechanicalNodeType NodeType => MechanicalNodeType.Engine;

        [Header("Engine Tier")]
        public EngineTier tier = EngineTier.Small;

        [Header("Performance")]
        [Tooltip("Maximum torque output in N·m (before turbo boost).")]
        public float maxTorque = 8000f;
        [Tooltip("Maximum rotational speed in rev/min.")]
        public float maxRPM = 1500f;
        [Tooltip("If enabled, the engine idles whenever it is fueled, cooled, enabled, and has exhaust. This keeps the machinery visibly alive and provides low RPM shaft output even before helm throttle increases.")]
        public bool idleWhenEnabled = true;
        [Range(0f, 0.35f)]
        [Tooltip("Minimum throttle fraction used while idling.")]
        public float idleThrottleFraction = 0.08f;

        [Header("Fuel")]
        public MaritimeFuelKind fuelKind = MaritimeFuelKind.Solid;
        [Tooltip("Liquid fuel type consumed (when fuelKind = Liquid).")]
        public LiquidType liquidFuel = LiquidType.LiquidFuel;
        [Tooltip("Internal fuel buffer capacity. Solid = burn-seconds, Liquid = litres.")]
        public float fuelBufferCapacity = 60f;
        [Tooltip("Fuel consumed per second at full throttle. Solid = burn-sec/sec, Liquid = litres/sec.")]
        public float fuelConsumptionRate = 1f;
        [Tooltip("Litres pulled from connected liquid pipe networks per second when refilling.")]
        public float liquidRefillRate = 10f;
        public LiquidType PreferredLiquidFuel => tier switch
        {
            EngineTier.Small => LiquidType.Kerosene,
            EngineTier.Medium => LiquidType.Diesel,
            _ => LiquidType.HeavyFuelOil,
        };
        /// <summary>Tier-to-grade match: off-grade fuels still run, with reduced output and greater fuel/heat cost.</summary>
        public float FuelGradeEfficiency01 => FuelGradeMatch(tier, liquidFuel);
        public const int SolidFuelSlotCount = 4;
        public ItemContainer SolidFuelInput { get; private set; }

        [Header("Exhaust Gas")]
        [Tooltip("Rated routed pollution profile shown in the engine panel. Actual release still occurs only at serving exhaust pipes, after capture and scrubbing.")]
        public VoxelEngine.Environment.PollutionSourceProfile routedPollutionProfile;
        [Tooltip("Maximum exhaust gas backlog before the engine chokes and stops.")]
        public float exhaustGasCapacity = 100f;
        [Tooltip("Exhaust gas produced per second at full throttle.")]
        public float exhaustGasRate = 8f;
        [Tooltip("Exhaust gas vented per second through an adjacent Exhaust Pipe.")]
        public float exhaustVentRate = 12f;

        [Header("Pumped exhaust (gas line on the exhaust port)")]
        [Tooltip("Litres per second handed to the gas network when a gas line is connected to Port_ExhaustOutput. Matched to the free vent rate so plumbing never becomes the thing that chokes the engine — it only changes where the gas goes (tanks, a scrubber, a vent overboard) instead of straight out the flange.")]
        public float exhaustGasLinePumpRate = 12f;
        [Tooltip("At this fill ratio (0..1) the engine starts losing power from back-pressure.")]
        [Range(0.5f, 0.99f)] public float exhaustChokeThreshold = 0.8f;

        [Header("Coolant")]
        [Tooltip("Internal coolant buffer capacity (litres).")]
        public float coolantCapacity = 50f;
        [Tooltip("Coolant consumed per second at full throttle (L/s).")]
        public float coolantConsumptionRate = 0.5f;
        [Tooltip("Coolant pulled from grid tanks per second when refilling.")]
        public float coolantRefillRate = 5f;
        [Tooltip("Current coolant buffer level (L).")]
        public float CoolantBuffer { get; private set; }
        /// <summary>0..1 coolant fill ratio.</summary>
        public float CoolantFill01 => coolantCapacity > 0f ? Mathf.Clamp01(CoolantBuffer / coolantCapacity) : 0f;
        /// <summary>True if using Marine Engine Coolant (vs plain water).</summary>
        public bool UsingPremiumCoolant { get; private set; }
        /// <summary>True if the engine has coolant available.</summary>
        public bool HasCoolant => CoolantBuffer > 0.01f;

        // ── Oxygen supply (combustion needs air; AIP modules close the loop) ──
        [Header("Oxygen Supply")]
        [Tooltip("Internal oxygen buffer capacity (gas units). Lets the engine ride through short supply hiccups.")]
        public float oxygenBufferCapacity = 60f;
        [Tooltip("Oxygen consumed per unit of fuel actually burned (gas units). Deliberately small — engines sip air.")]
        public float oxygenPerFuelUnit = 0.25f;
        [Tooltip("How fast the buffer refills from a connected oxygen gas supply (units/s).")]
        public float oxygenRefillRate = 12f;

        [Tooltip("When the piped oxygen line runs empty: fall back to whatever air the engine can reach (the compartment, or the planet through an open intake side) at that source's cost. Off keeps the engine true to the line: it stalls and tells you the line is empty.")]
        public bool allowAirFallbackOnStarvedLine = true;

        /// <summary>Live oxygen reserve, fed through the engine's Port_OxygenInput.</summary>
        public float OxygenBuffer { get; private set; }
        public float OxygenFill01 => oxygenBufferCapacity > 0f ? Mathf.Clamp01(OxygenBuffer / oxygenBufferCapacity) : 0f;
        /// <summary>True when no oxygen burn is possible right now and the engine needs one.</summary>
        public bool OxygenStarved { get; private set; }
        /// <summary>True while a Closed-Cycle AIP module closes the oxygen loop (no external air needed).</summary>
        public bool AirIndependent => AipModuleCount > 0;
        public bool RequiresExternalOxygen => !AirIndependent;
        /// <summary>Oxygen available for combustion this tick.</summary>
        /// <summary>
        /// Whether combustion can happen THIS frame: a charge in the buffer, or a live
        /// intake that can feed it. A plumbed line that has run dry deliberately does not
        /// qualify — the engine will not quietly switch to the room's air — and neither does
        /// a sealed room with nothing left to burn or an intake that has been walled in.
        /// </summary>
        public bool HasOxygen => !RequiresExternalOxygen || OxygenBuffer > 0.01f
                                 || _air.Source == VoxelEngine.Thermal.AirSource.RoomAir
                                 || _air.Source == VoxelEngine.Thermal.AirSource.Atmosphere
                                 || _air.Source == VoxelEngine.Thermal.AirSource.ClosedCycle
                                 || (_air.PipeConnected && _pipeCanFeed);

        // ── Combustion air and waste heat in a CONCEALED SPACE (roadmap 5.1 item 14) ──
        // A diesel in an open engine bay breathes the planet and sheds its waste heat
        // into the sky. Weld the bay shut and both of those stop being free: the room's
        // air becomes the intake, and the room's air is what keeps the block hot.

        /// <summary>Where the combustion air is coming from this tick (piped / room / atmosphere / closed loop).</summary>
        public VoxelEngine.Thermal.AirSource AirSource => _air.Source;
        /// <summary>True while this engine is taking its combustion air out of the compartment around it.</summary>
        public bool DrawsRoomAir => _air.Source == VoxelEngine.Thermal.AirSource.RoomAir;
        /// <summary>True while the engine breathes the planet through its open intake side.</summary>
        public bool DrawsAtmosphereAir => _air.Source == VoxelEngine.Thermal.AirSource.Atmosphere;
        /// <summary>True when a gas line is plumbed to the oxygen port — it then owns the intake exclusively.</summary>
        public bool PipedSupplyConnected => _air.PipeConnected;
        /// <summary>True while the plumbed line itself is dry and the strict setting is on:
        /// the intake is not missing, the supply behind it is.</summary>
        public bool StarvedOnPipedLine => _air.StarvedOnLine;
        /// <summary>True when the compartment this engine stands in still has air to burn.</summary>
        public bool RoomAirAvailable => _air.RoomHasAir || _air.Source == VoxelEngine.Thermal.AirSource.ClosedCycle;
        /// <summary>0..1 output quality of the current air source: 1 = piped, down to 0.75 = raw atmosphere.</summary>
        public float AirQuality01 => _air.Quality01;
        private VoxelEngine.Thermal.CombustionAir _air;
        /// <summary>Oxygen litres this engine is expected to take out of the room air per second.</summary>
        public float RoomOxygenDemandPerSecond { get; private set; }
        /// <summary>0..1 how much of the exhaust this engine makes has nowhere to go (blocked-in stack).</summary>
        public float ConcealedVent01 { get; private set; }
        /// <summary>°C the compartment air is holding this block's casing at, above the planetary ambient.</summary>
        public float ThermalExposureC { get; private set; }
        /// <summary>Where the combustion air is coming from, for panels and screens.</summary>
        public string AirSourceLabel => _air.Label;

        [Header("Thermal Management")]
        [Tooltip("Heat generated per second at full throttle (°C/s) before module bonuses.")]
        public float baseHeatRate = 1.4f;
        [Tooltip("Passive heat dissipation per second (°C/s) with no coolant and no radiator.")]
        public float baseDissipationRate = 1.0f;
        [Tooltip("Extra dissipation per second (°C/s) while coolant is flowing.")]
        public float coolantDissipationRate = 2.0f;
        /// <summary>Engine temperature in °C. Rises with load, sinks from dissipation.</summary>
        public float TemperatureC { get; private set; } = AmbientTemperatureC;
        /// <summary>Anchored fault state — set at CriticalTemperatureC and stays latched
        /// until the block is repaired (try TryRepairCriticalFailure once cooled).</summary>
        public bool CriticalFailure { get; private set; }
        /// <summary>True while a critical-heat seizure physically damaged the engine and
        /// it cannot run again until repaired with spare parts (subset of its recipe).</summary>
        public bool NeedsRepair { get; private set; }

        // ── Thermal thresholds (spec) ────────────────────────────────
        /// <summary>Low/normal operating heat.</summary>
        public const float AmbientTemperatureC = 25f;
        /// <summary>Comfort ceiling — below this the engine is perfectly happy.</summary>
        public const float NormalTemperatureC = 70f;
        /// <summary>Overheating: engine knocks, fuel efficiency drops 25%.</summary>
        public const float KnockingTemperatureC = 90f;
        /// <summary>Critical heat: mechanical failure — output shaft stops, heavy black smoke.</summary>
        public const float CriticalTemperatureC = 100f;
        /// <summary>Failure latch releases below this temperature (hysteresis band).</summary>
        public const float RecoverTemperatureC = 80f;
        /// <summary>Hard ceiling so temperature never runs away to silly numbers.</summary>
        public const float MaxTemperatureC = 130f;
        /// <summary>Forced heat rise (°C/s) when an Efficiency Tuning Chip is installed
        /// but no coolant is actively flowing. 25°C → 100°C in roughly 15 s (spec).</summary>
        public const float EfficiencyChipDryHeatRate = 5.2f;

        /// <summary>0..1 engine heat normalized against the critical point (UI bars).</summary>
        public float Heat01 => Mathf.Clamp01(TemperatureC / CriticalTemperatureC);

        // ── Grid heat source (9.31.0) ────────────────────────────────────────
        // The internal coolant model above decides whether the ENGINE survives; this
        // is what the engine does to the HULL around it. Surface heat follows real
        // mechanical load and grows with the engine's tier; a knocking or seized engine
        // with no coolant flow radiates far more than a healthy one.
        public float SelfHeatC
        {
            get
            {
                if (!Enabled) return 0f;
                float scale = VoxelEngine.Thermal.ThermalRules.MaritimeEngineTierScale((int)tier);
                float load = IsRunning ? Mathf.Max(MechanicalLoad01, EngineSpeed01 * 0.5f) : 0f;
                float heat = VoxelEngine.Thermal.ThermalRules.MaritimeEngineSelfHeatC * load * scale;
                if (CriticalFailure || (IsRunning && IsOverheating))
                    heat += VoxelEngine.Thermal.ThermalRules.MaritimeEngineFaultHeatC * scale * Mathf.Clamp01(Heat01);
                return heat;
            }
        }

        public float NeighbourHeatC
        {
            get
            {
                float self = SelfHeatC;
                if (self <= 0f) return 0f;
                float ratio = VoxelEngine.Thermal.ThermalRules.MaritimeEngineNeighbourHeatC
                              / VoxelEngine.Thermal.ThermalRules.MaritimeEngineSelfHeatC;
                return self * ratio;
            }
        }
        /// <summary>≥ 90°C — engine knocks and burns 25% more fuel for the same work.</summary>
        public bool IsOverheating => TemperatureC >= KnockingTemperatureC;
        /// <summary>≥ 100°C or latched failure — output shaft is stopped mechanically.</summary>
        public bool IsCriticalHeat => CriticalFailure;

        // ── Modules / upgrades ───────────────────────────────────────
        /// <summary>Module container. Socket EngineModuleItems to boost output —
        /// high-tier upgrades add logistics requirements (coolant, water).</summary>
        public ItemContainer ModuleSlots { get; private set; }
        /// <summary>Module slot count per tier: Inline-4 = 2, V8 = 3, V12 = 4.</summary>
        public int MaxModuleSlots => tier switch
        {
            EngineTier.Small  => 2,
            EngineTier.Medium => 3,
            EngineTier.Giant  => 4,
            _ => 1,
        };

        // Computed module tallies (refreshed every simulation tick).
        public int TurboModuleCount { get; private set; }
        public int EfficiencyChipCount { get; private set; }
        public int InjectorModuleCount { get; private set; }
        public int RadiatorModuleCount { get; private set; }
        public int AipModuleCount { get; private set; }
        /// <summary>Total output multiplier from socketed modules (1 = stock).</summary>
        public float ModuleOutputMultiplier { get; private set; } = 1f;
        /// <summary>Total RPM cap multiplier from socketed modules (1 = stock).</summary>
        public float ModuleSpeedCapMultiplier { get; private set; } = 1f;
        /// <summary>Total fuel-use multiplier from socketed modules (1 = stock).</summary>
        public float ModuleFuelUseMultiplier { get; private set; } = 1f;
        /// <summary>True while a Super-Cooler Radiator Jacket is socketed AND water is flowing.</summary>
        public bool RadiatorCoolingActive { get; private set; }
        /// <summary>Water intake state of the radiator (0..1 of demand met this tick).</summary>
        public float RadiatorWaterFill01 { get; private set; }

        // ── Smoke VFX modifiers (read by adjacent GridExhaustPipe) ───
        /// <summary>Exhaust smoke velocity multiplier (High-Flow Turbocharger module).</summary>
        public float SmokeSpeedMultiplier { get; private set; } = 1f;
        /// <summary>True while Overclocked Fuel Injectors dirty the exhaust.</summary>
        public bool SmokeDirty => InjectorModuleCount > 0;
        /// <summary>Smoke speed multiplier boosted by connected physical turbos (same effect as HighFlowTurbocharger module).</summary>
        public float TurboSmokeSpeed => 1f + ConnectedTurboCount * 0.10f;

        /// <summary>0..1 live engine speed — normalized RPM against the module-raised cap.
        /// Drives the visible crankshaft RPM and the piston playback rate simultaneously.</summary>
        public float EngineSpeed01
        {
            get
            {
                float cap = maxRPM * ModuleSpeedCapMultiplier;
                return cap > 0.01f ? Mathf.Clamp01(CurrentRPM / cap) : 0f;
            }
        }

        [Header("State (read-only)")]
        /// <summary>Current fuel buffer level (0..capacity).</summary>
        public float FuelBuffer { get; private set; }

        /// <summary>0..1 fill ratio of the internal fuel buffer.</summary>
        public float FuelFill01 => fuelBufferCapacity > 0f ? Mathf.Clamp01(FuelBuffer / fuelBufferCapacity) : 0f;

        /// <summary>Current exhaust gas backlog (0..capacity).</summary>
        public float ExhaustGas { get; private set; }

        /// <summary>0..1 fill ratio of the exhaust gas backlog.</summary>
        public float ExhaustFill01 => exhaustGasCapacity > 0f ? Mathf.Clamp01(ExhaustGas / exhaustGasCapacity) : 0f;

        /// <summary>True while the engine is actively producing torque.</summary>
        public bool IsRunning { get; private set; }

        /// <summary>True if exhaust gas backlog is critically high (engine losing power).</summary>
        public bool IsChoked => ExhaustFill01 >= exhaustChokeThreshold;

        /// <summary>True if an exhaust pipe is adjacent (otherwise the engine chokes).</summary>
        public bool HasExhaust { get; private set; }

        /// <summary>Current RPM (written back by ApplyResults).</summary>
        public float CurrentRPM { get; private set; }

        /// <summary>Current fuel consumption per second (solid = burn-units/s, liquid = L/s).</summary>
        public float CurrentUsage { get; private set; }

        /// <summary>Current torque output (for UI).</summary>
        public float CurrentTorque { get; private set; }

        /// <summary>0..1 stress level resolved from real downstream drivetrain load, speed, exhaust, and heat.</summary>
        public float Stress01 { get; private set; }
        /// <summary>0..1 share of available engine torque currently demanded by all connected mechanical loads.</summary>
        public float MechanicalLoad01 { get; private set; }
        /// <summary>Unclamped downstream torque demand / available torque. Values above one mean the engine is bogging under overload.</summary>
        public float MechanicalLoadRatio { get; private set; }

        /// <summary>True when the engine is approaching its continuous mechanical-load limit.</summary>
        public bool IsOverstressed => Stress01 >= 0.92f;
        /// <summary>
        /// Protective overload trip. Reaching 100% stress stops the engine instead
        /// of allowing a free sustained overload; toggle the engine OFF then ON after
        /// reducing mechanical load to reset the breaker.
        /// </summary>
        public bool IsOverstressShutdown { get; private set; }
        private float _overstressRetryAt;
        private int _overstressTripBlockCount = -1;
        private const float OverstressRetrySeconds = 0.75f;

        /// <summary>Number of turbochargers connected to this engine (for UI).</summary>
        public int ConnectedTurboCount { get; private set; }
        /// <summary>Total turbo boost multiplier (1.0 = none, 1.4 = one small, etc.).</summary>
        public float TurboBoostTotal { get; private set; } = 1f;
        /// <summary>Max turbo slots this engine supports.</summary>
        public int MaxTurboSlots => tier switch
        {
            EngineTier.Small  => 1,
            EngineTier.Medium => 2,
            EngineTier.Giant  => 4,
            _ => 0,
        };

        /// <summary>Honest burn-time estimate: seconds of fuel remaining at the CURRENT
        /// draw rate. When the engine is not consuming yet, the idle-rate estimate is
        /// shown so the number is still meaningful before throttle-up.</summary>
        public float EstimatedFuelSecondsRemaining
        {
            get
            {
                float rate = CurrentUsage;
                if (rate <= 0.0001f)
                {
                    float idleFrac = idleWhenEnabled ? Mathf.Max(0.02f, idleThrottleFraction) : 1f;
                    rate = fuelConsumptionRate * idleFrac;
                }
                if (IsOverheating) rate *= 4f / 3f; // knocking wastes 25% efficiency
                return rate > 0.0001f ? FuelBuffer / rate : 0f;
            }
        }

        /// <summary>Formats seconds as a compact human duration (e.g. "2m 14s", "43s").</summary>
        public static string FormatDuration(float seconds)
        {
            if (seconds <= 0.5f) return "0s";
            if (seconds < 90f) return $"{seconds:0}s";
            int total = Mathf.FloorToInt(seconds);
            int m = total / 60;
            int s = total % 60;
            if (m < 60) return $"{m}m {s:00}s";
            int h = m / 60;
            m %= 60;
            return $"{h}h {m:00}m";
        }

        public override float ContentMass
        {
            get
            {
                float m = 0f;
                if (fuelKind == MaritimeFuelKind.Liquid)
                    m += FuelBuffer * liquidFuel.DensityKgPerL();
                else if (SolidFuelInput != null)
                    m += MassUtil.ContainerMass(SolidFuelInput);
                if (ModuleSlots != null)
                    m += MassUtil.ContainerMass(ModuleSlots);
                // Exhaust gas adds mass too (compressed gas is heavy).
                m += ExhaustGas * 0.01f;
                return m;
            }
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            // v9.56.2-dev — fully dynamic balancing: OnPlaced preserves live block stats.
            // Only blockName and fuelKind are auto-set; all numeric outputs (maxTorque,
            // maxRPM, fuelBufferCapacity, consumption, coolant, heat) are taken from the
            // prefab's current values so rebalancing a prefab immediately flows into
            // propulsion and route assessment. Old sentinel upgrades (8000/40000/500000)
            // are kept only for very old saves.
            switch (tier)
            {
                case EngineTier.Small:
                    if (string.IsNullOrEmpty(blockName) || blockName == "Armor Block" || blockName == "Maritime Engine")
                        blockName = "Crude Engine";
                    if (fuelKind != MaritimeFuelKind.Solid && fuelKind != MaritimeFuelKind.Liquid) fuelKind = MaritimeFuelKind.Solid;
                    if (UnityEngine.Mathf.Approximately(maxTorque, 8000f)) maxTorque = 18000f;
                    break;
                case EngineTier.Medium:
                    if (string.IsNullOrEmpty(blockName) || blockName == "Armor Block" || blockName == "Maritime Engine")
                        blockName = "Heavy Fuel Oil Engine";
                    fuelKind = MaritimeFuelKind.Liquid;
                    if (liquidFuel == LiquidType.LiquidFuel) liquidFuel = LiquidType.HeavyFuelOil;
                    if (UnityEngine.Mathf.Approximately(maxTorque, 40000f)) maxTorque = 125000f;
                    break;
                case EngineTier.Giant:
                    if (string.IsNullOrEmpty(blockName) || blockName == "Armor Block" || blockName == "Maritime Engine")
                        blockName = "MGO Engine";
                    fuelKind = MaritimeFuelKind.Liquid;
                    liquidFuel = LiquidType.MarineGasOil;
                    if (UnityEngine.Mathf.Approximately(maxTorque, 500000f)) maxTorque = 950000f;
                    break;
            }
            FuelBuffer = UnityEngine.Mathf.Min(FuelBuffer, fuelBufferCapacity);            FuelBuffer = Mathf.Min(FuelBuffer, fuelBufferCapacity);
            if (TemperatureC < AmbientTemperatureC + ThermalExposureC)
                TemperatureC = AmbientTemperatureC + ThermalExposureC;
            EnsureSolidFuelInput();
            EnsureModuleSlots();
            EnsureTurboAttachmentMarkers();
        }

        public void EnsureSolidFuelInput()
        {
            if (fuelKind != MaritimeFuelKind.Solid)
            {
                SolidFuelInput = null;
                return;
            }

            if (SolidFuelInput == null) SolidFuelInput = new ItemContainer("Fuel Hopper", SolidFuelSlotCount);
            else SolidFuelInput.Resize(SolidFuelSlotCount);
            SolidFuelInput.AcceptFilter = (item, wanted) => IsValidSolidFuel(item) ? wanted : 0;
        }

        /// <summary>Ensure (or right-size) the module socket container. Re-applies the
        /// tier-compatibility accept gate so sockets migrate cleanly when a prefab is
        /// re-loaded by the persistence layer.</summary>
        public void EnsureModuleSlots()
        {
            int count = MaxModuleSlots;
            if (ModuleSlots == null) ModuleSlots = new ItemContainer("Module Slots", count);
            else ModuleSlots.Resize(count);
            ModuleSlots.AcceptFilter = (item, wanted) => CanSocketModule(item) ? wanted : 0;
        }

        /// <summary>Module container accessor that guarantees the container exists (UI use).</summary>
        public ItemContainer GetModuleSlots()
        {
            EnsureModuleSlots();
            return ModuleSlots;
        }

        // ── Variable service ports (color-coded "connect from anywhere") ──
        private MaritimeVariablePorts _variablePorts;
        /// <summary>Player-installed color-coded service ports (fuel/coolant/oxygen/
        /// exhaust). Lazily created on first use. The authored model ports remain the
        /// engine's save-compatible defaults; these dynamic ports are purely additive
        /// and never remove or alter the authored ones.</summary>
        public MaritimeVariablePorts VariablePorts
        {
            get
            {
                if (_variablePorts == null) _variablePorts = GetComponent<MaritimeVariablePorts>();
                if (_variablePorts == null) _variablePorts = gameObject.AddComponent<MaritimeVariablePorts>();
                return _variablePorts;
            }
        }

        /// <summary>Snapshot of dynamic service ports for the save system, or null
        /// when the engine carries none (legacy engines).</summary>
        public System.Collections.Generic.List<VariablePortRecord> CaptureVariablePorts()
        {
            var vp = GetComponent<MaritimeVariablePorts>();
            return vp != null && vp.HasRecords ? vp.CaptureRecords() : null;
        }

        /// <summary>Re-materialise dynamic service ports after a save/load.</summary>
        public void RestoreVariablePorts(System.Collections.Generic.List<VariablePortRecord> records)
        {
            if (records == null || records.Count == 0) return;
            VariablePorts.RebuildFromRecords(records);
        }

        /// <summary>True when the item may be socketed into this engine's module slots.</summary>
        public bool CanSocketModule(ItemDefinition item)
        {
            return item is EngineModuleItem module && module.IsCompatibleWithTier(tier);
        }

        private static bool IsValidSolidFuel(ItemDefinition item)
        {
            return item is ResourceItem resource && resource.fuelSeconds > 0f;
        }

        /// <summary>Returns true when the supplied grid cell is one of this engine's named turbo slots.</summary>
        public bool CanAttachTurboAt(Vector3Int turboGridPosition, TurboTier turboTier)
        {
            return IsTurboTierCompatible(tier, turboTier) && TryGetTurboAttachmentIndex(turboGridPosition, out _);
        }

        /// <summary>Finds the attachment-slot index occupied by <paramref name="turboGridPosition"/>.</summary>
        public bool TryGetTurboAttachmentIndex(Vector3Int turboGridPosition, out int index)
        {
            int slotCount = MaxTurboSlots;
            for (int i = 0; i < slotCount; i++)
            {
                if (GridPos + TransformLocalSlotOffsetToGrid(GetTurboAttachmentLocalOffset(i)) == turboGridPosition)
                {
                    index = i;
                    return true;
                }
            }

            index = -1;
            return false;
        }

        /// <summary>Small turbos fit every engine tier; large turbos start at HFO/MGO engines.</summary>
        public static bool IsTurboTierCompatible(EngineTier engineTier, TurboTier turboTier)
        {
            return turboTier != TurboTier.Large || engineTier != EngineTier.Small;
        }

        public Vector3Int GetTurboAttachmentLocalOffset(int slotIndex)
        {
            switch (tier)
            {
                case EngineTier.Small:
                    return Vector3Int.right;
                case EngineTier.Medium:
                    return slotIndex == 0 ? Vector3Int.right : Vector3Int.left;
                case EngineTier.Giant:
                    switch (slotIndex)
                    {
                        case 0: return Vector3Int.right;
                        case 1: return Vector3Int.left;
                        case 2: return Vector3Int.up;
                        default: return new Vector3Int(0, 0, -1);
                    }
                default:
                    return Vector3Int.right;
            }
        }

        public Vector3Int TransformLocalSlotOffsetToGrid(Vector3Int localOffset)
        {
            if (Grid == null) return localOffset;

            Vector3 worldDirection = transform.TransformDirection(new Vector3(localOffset.x, localOffset.y, localOffset.z));
            Vector3 gridDirection = Grid.transform.InverseTransformDirection(worldDirection);
            return SnapToGridCardinal(gridDirection);
        }

        private static Vector3Int SnapToGridCardinal(Vector3 direction)
        {
            direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.right;
            float ax = Mathf.Abs(direction.x);
            float ay = Mathf.Abs(direction.y);
            float az = Mathf.Abs(direction.z);

            if (ax >= ay && ax >= az) return direction.x >= 0f ? Vector3Int.right : Vector3Int.left;
            if (ay >= ax && ay >= az) return direction.y >= 0f ? Vector3Int.up : Vector3Int.down;
            return direction.z >= 0f ? new Vector3Int(0, 0, 1) : new Vector3Int(0, 0, -1);
        }

        private void EnsureTurboAttachmentMarkers()
        {
            int slotCount = MaxTurboSlots;
            float cs = Grid != null ? Grid.gridSize.CellSize() : VoxelEngine.GridSystem.GridSize.Large.CellSize();
            Vector3 markerScale = tier switch
            {
                EngineTier.Giant => Vector3.one * cs * 0.30f,
                EngineTier.Medium => Vector3.one * cs * 0.22f,
                _ => Vector3.one * cs * 0.14f,
            };

            for (int i = 0; i < slotCount; i++)
            {
                string markerName = $"{TurboAttachmentNamePrefix}{i}";
                Transform existing = transform.Find(markerName);
                Vector3 markerPosition = GetTurboAttachmentMarkerPosition(i, cs);
                if (existing != null)
                {
                    existing.localPosition = markerPosition;
                    existing.localRotation = Quaternion.identity;
                    if (existing.childCount > 0)
                    {
                        existing.localScale = Vector3.one;
                        for (int childIndex = 0; childIndex < existing.childCount; childIndex++)
                            existing.GetChild(childIndex).localScale = markerScale;
                    }
                    else
                    {
                        existing.localScale = markerScale;
                    }
                    continue;
                }

                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = markerName;
                marker.transform.SetParent(transform, false);
                marker.transform.localPosition = markerPosition;
                marker.transform.localRotation = Quaternion.identity;
                marker.transform.localScale = markerScale;

                var collider = marker.GetComponent<Collider>();
                if (collider != null) Destroy(collider);

                var renderer = marker.GetComponent<Renderer>();
                if (renderer != null) renderer.sharedMaterial = GetTurboAttachmentMaterial();
            }
        }

        /// <summary>Visual socket positions on the v6.10 engine models (Inline-4 / V8 / V12).
        /// The persistent mesh builder draws matching flange bases at these exact spots so
        /// the runtime snapping markers sit flush on the machined turbo mounting pads.</summary>
        private Vector3 GetTurboAttachmentMarkerPosition(int slotIndex, float cellSize)
        {
            return tier switch
            {
                // Inline-4: rectangular exhaust-manifold port, top-right.
                EngineTier.Small => new Vector3(cellSize * 0.16f, cellSize * 0.30f, -cellSize * 0.06f),
                // HFO V8: two flanged turbo mounts in the valley, toward the front & back.
                EngineTier.Medium => slotIndex == 0
                    ? new Vector3(cellSize * 0.58f, cellSize * 0.42f, -cellSize * 0.16f)
                    : new Vector3(-cellSize * 0.58f, cellSize * 0.42f, -cellSize * 0.16f),
                // MGO V12: four mounts in a 2×2 grid on the central exhaust plenum.
                EngineTier.Giant => slotIndex switch
                {
                    0 => new Vector3(cellSize * 1.24f, cellSize * 0.66f, -cellSize * 0.24f),
                    1 => new Vector3(-cellSize * 1.24f, cellSize * 0.66f, -cellSize * 0.24f),
                    2 => new Vector3(0f, cellSize * 0.94f, cellSize * 0.36f),
                    _ => new Vector3(0f, cellSize * 0.82f, -cellSize * 0.90f),
                },
                _ => new Vector3(GetTurboAttachmentLocalOffset(slotIndex).x, GetTurboAttachmentLocalOffset(slotIndex).y, GetTurboAttachmentLocalOffset(slotIndex).z) * (cellSize * 0.52f)
            };
        }

        private static Material GetTurboAttachmentMaterial()
        {
            if (_turboAttachmentMaterial != null) return _turboAttachmentMaterial;

            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _turboAttachmentMaterial = new Material(shader)
            {
                name = "Turbo Attachment Point",
                color = new Color(0.10f, 0.85f, 1.00f, 1f)
            };
            if (_turboAttachmentMaterial.HasProperty("_BaseColor"))
                _turboAttachmentMaterial.SetColor("_BaseColor", new Color(0.10f, 0.85f, 1.00f, 1f));
            if (_turboAttachmentMaterial.HasProperty("_EmissionColor"))
            {
                _turboAttachmentMaterial.EnableKeyword("_EMISSION");
                _turboAttachmentMaterial.SetColor("_EmissionColor", new Color(0.02f, 0.35f, 0.50f, 1f));
            }
            if (_turboAttachmentMaterial.HasProperty("_Metallic")) _turboAttachmentMaterial.SetFloat("_Metallic", 0.25f);
            if (_turboAttachmentMaterial.HasProperty("_Smoothness")) _turboAttachmentMaterial.SetFloat("_Smoothness", 0.85f);
            return _turboAttachmentMaterial;
        }

        // ══════════════════════════════════════════════════════════════
        //  IMechanicalBlock
        // ══════════════════════════════════════════════════════════════
        public override void PopulateMaritimeNode(ref MechanicalNode node)
        {
            node.MaxTorque = maxTorque;
            node.MaxRPM = maxRPM;
            node.GearRatio = 1f;
            node.PropellerSize = 1f;
            node.OutputMultiplier = 1f;

            if (tier == EngineTier.Giant)
                node.SetFlag(MechanicalFlags.GiantDiesel);
        }

        public override void RefreshMaritimeNode(ref MechanicalNode node, float throttle)
        {
            float dt = Time.fixedDeltaTime;
            EnsureModuleSlots();
            // Physical turbo state participates in module/thermal totals this tick.
            CountTurbos();
            RefreshModuleTotals();

            // Explicitly toggling an engine OFF resets a protective trip immediately.
            // If the player removes a drivetrain block, reset on that topology change;
            // otherwise make a short guarded retry so disabling a generator can clear
            // an overload without leaving a stale 100% state forever.
            if (!Enabled)
            {
                ClearOverstressShutdown();
            }
            else if (IsOverstressShutdown
                && ((Grid != null && Grid.BlockCount != _overstressTripBlockCount)
                    || Time.time >= _overstressRetryAt))
            {
                ClearOverstressShutdown();
            }

            float requestedThrottle = Enabled && idleWhenEnabled
                ? Mathf.Max(throttle, idleThrottleFraction)
                : throttle;

            // Exhaust check — need an exhaust pipe adjacent to vent gas. A gas line clamped
            // to the exhaust output flange counts too: it pumps the buffer into the network
            // below instead of losing it overboard.
            HasExhaust = HasAdjacentExhaust() || HasGasLineAtExhaustPort();
            float pumpedThisTick = 0f;

            // ── Exhaust gas accumulation ────────────────────────────────
            if (IsRunning)
            {
                ExhaustGas = Mathf.Min(exhaustGasCapacity, ExhaustGas + exhaustGasRate * requestedThrottle * dt);
            }
            // ── Pumped exhaust: hand the buffer to the gas network ──────
            // A gas line on Port_ExhaustOutput is how the player routes the engine's own
            // exhaust — to a storage tank, a scrubber, or straight into a gas vent. It rides
            // at the free-vent rate, so plumbing never chokes the engine; it only decides
            // where the gas ends up. With the run full and nowhere to dump, the flange keeps
            // venting on its own and the player simply stops collecting.
            if (HasExhaust && ExhaustGas > 0f && IsGasLinePumpLive())
                pumpedThisTick = PumpExhaustToGasLine(dt);
            if (HasExhaust && ExhaustGas > pumpedThisTick)
                ExhaustGas = Mathf.Max(0f, ExhaustGas - (exhaustVentRate * dt - pumpedThisTick));

            // ── Thermal model ──────────────────────────────────────────
            TickThermal(dt, requestedThrottle);

            // ── Oxygen (combustion air) — Closed-Cycle AIP modules skip this ──
            TickOxygen(dt, requestedThrottle); // primes the buffer from a connected supply before the run gate

            // ── Engine running conditions ───────────────────────────────
            bool exhaustChoked = ExhaustFill01 >= 0.99f;

            // Coolant: HFO and MGO engines REQUIRE coolant to run.
            bool needsCoolant = tier == EngineTier.Medium || tier == EngineTier.Giant;
            if (needsCoolant)
                RefillCoolant(dt); // allow a dry engine to prime from connected liquid pipes before evaluating run state

            // Seized engines stay down until repaired — cooling alone is not enough.
            // Without oxygen (and no Closed-Cycle AIP module) there is no combustion.
            if (!Enabled || IsOverstressShutdown || !HasExhaust || exhaustChoked || CriticalFailure
                || (needsCoolant && !HasCoolant) || (RequiresExternalOxygen && !HasOxygen))
            {
                node.FuelAvailable01 = 0f;
                IsRunning = false;
                CurrentUsage = 0f;
                node.SetFlag(MechanicalFlags.Broken);
                return;
            }
            node.ClearFlag(MechanicalFlags.Broken);

            // We already know the engine will run this frame (conditions passed above).
            // Consume coolant NOW — not from the previous frame's IsRunning value —
            // because the engine IS running this frame.
            bool frameWillRun = !exhaustChoked && HasExhaust && !CriticalFailure
                && (!needsCoolant || HasCoolant) && (!RequiresExternalOxygen || HasOxygen);
            if (frameWillRun && needsCoolant)
                CoolantBuffer = Mathf.Max(0f, CoolantBuffer - coolantConsumptionRate * requestedThrottle * dt);

            // Consume fuel from the internal buffer.
            // Marine Engine Coolant reduces fuel consumption by 33%.
            float fuelMultiplier = UsingPremiumCoolant ? 0.67f : 1f;
            fuelMultiplier *= ModuleFuelUseMultiplier;
            if (fuelKind == MaritimeFuelKind.Liquid) fuelMultiplier *= 1f + (1f - FuelGradeEfficiency01) * 0.8f;
            fuelMultiplier *= _turboFuelMultiplier; // physical turbos increase fuel use
            if (IsOverheating) fuelMultiplier *= 4f / 3f; // knocking: fuel efficiency drops 25%
            float consumption = fuelConsumptionRate * requestedThrottle * fuelMultiplier * dt;
            FuelBuffer = Mathf.Max(0f, FuelBuffer - consumption);
            CurrentUsage = fuelConsumptionRate * requestedThrottle * fuelMultiplier;

            // Refill from grid storage.
            RefillBuffer(dt);

            // Exhaust back-pressure reduces power.
            float exhaustPenalty = 1f;
            if (IsChoked)
            {
                float overChoke = (ExhaustFill01 - exhaustChokeThreshold) / (1f - exhaustChokeThreshold);
                exhaustPenalty = 1f - overChoke * 0.7f; // lose up to 70% power near full
            }
            // A stack that vents into a sealed compartment pushes against its own gas:
            // real back-pressure, cured by an exhaust scrubber or an open hatch.
            if (ConcealedVent01 > 0.001f)
                exhaustPenalty -= ConcealedVent01 * 0.25f;
            exhaustPenalty = Mathf.Clamp(exhaustPenalty, 0.05f, 1f);

            IsRunning = FuelBuffer > 0.01f && requestedThrottle > 0.01f;
            float effectiveFuel = IsRunning ? FuelFill01 * requestedThrottle * exhaustPenalty
                * (fuelKind == MaritimeFuelKind.Liquid ? 0.7f + 0.3f * FuelGradeEfficiency01 : 1f) : 0f;

            // Connected turbos were refreshed before thermal/fuel work this tick.
            // Realistic torque curve: available torque sags as the shaft approaches
            // redline, so raw SPEED now genuinely costs TORQUE.
            float speedStressTerm = EngineSpeed01;
            float torqueCurve = TorqueCurveAtSpeed(speedStressTerm);
            float turboRpmBonus = ConnectedTurboCount * 0.10f; // +10% RPM cap per connected turbo
            float turboFuelPenalty = 1f + ConnectedTurboCount * 0.10f; // +10% fuel use per turbo
            // Air quality: piped oxygen is a perfect supply, room air is lean, a raw
            // atmosphere intake runs down with density (roadmap 5.1 item 14).
            node.MaxTorque = maxTorque * TurboBoostTotal * ModuleOutputMultiplier * torqueCurve
                            * AirQuality01;
            node.MaxRPM = maxRPM * (ModuleSpeedCapMultiplier + turboRpmBonus);
            node.OutputMultiplier = 1f;
            // Apply turbo fuel penalty to the consumption multiplier for honest ETA display
            _turboFuelMultiplier = turboFuelPenalty;

            node.FuelAvailable01 = effectiveFuel;

            // Mechanical load/stress is resolved after the propagation job has seen
            // every generator, propeller, gearbox ratio, and belt take-off. Do not
            // estimate it from throttle here — that was why extra generators left the
            // engine stuck near the same low stress percentage.
        }

        public override void ApplyResults(in MechanicalNode node)
        {
            CurrentRPM = node.CurrentRPM;
            // Preserve the trip readout while the protection breaker owns the
            // shutdown. Otherwise the next no-source propagation tick would display
            // a harmless 4–8% idle value while still saying OVERSTRESSED.
            if (IsOverstressShutdown && Time.time < _overstressRetryAt)
            {
                CurrentRPM = 0f;
                CurrentTorque = 0f;
                MechanicalLoadRatio = Mathf.Max(1f, MechanicalLoadRatio);
                MechanicalLoad01 = 1f;
                Stress01 = 1f;
                return;
            }

            // The node's ShaftTorque is the aggregate bus on multi-engine builds;
            // show this engine's own serviced torque instead of duplicating the
            // whole bus value on every source.
            CurrentTorque = Mathf.Max(0f, node.MaxTorque * node.FuelAvailable01 * node.DriveService01);
            MechanicalLoadRatio = Mathf.Max(0f, node.MechanicalLoadRatio);
            MechanicalLoad01 = Mathf.Clamp01(MechanicalLoadRatio);

            // Real drivetrain stress: finite downstream torque demand is the primary
            // signal, with speed, exhaust back-pressure, and heat layered on top.
            // Above 100% demand the engine bogs and stress rises sharply toward a
            // thermal/repairable failure instead of pretending the load is free.
            float speed01 = EngineSpeed01;
            float overload = Mathf.Max(0f, MechanicalLoadRatio - 1f);
            Stress01 = Mathf.Clamp01(
                0.04f
                + MechanicalLoad01 * 0.68f
                + speed01 * speed01 * 0.14f
                + overload * 0.55f
                + ExhaustFill01 * 0.20f
                + Heat01 * 0.14f);

            if (Stress01 >= 0.999f)
            {
                IsOverstressShutdown = true;
                _overstressRetryAt = Time.time + OverstressRetrySeconds;
                _overstressTripBlockCount = Grid != null ? Grid.BlockCount : -1;
                IsRunning = false;
                CurrentTorque = 0f;
            }
        }

        private void ClearOverstressShutdown()
        {
            IsOverstressShutdown = false;
            _overstressRetryAt = 0f;
            _overstressTripBlockCount = -1;
        }

        /// <summary>Scan only named turbo attachment slots and compute stacked boost.</summary>
        private void CountTurbos()
        {
            ConnectedTurboCount = 0;
            float boost = 1f;

            if (Grid != null)
            {
                int slotCount = MaxTurboSlots;
                for (int i = 0; i < slotCount; i++)
                {
                    Vector3Int turboPos = GridPos + TransformLocalSlotOffsetToGrid(GetTurboAttachmentLocalOffset(i));
                    if (Grid.GetBlock(turboPos) is GridTurbocharger tc && IsTurboTierCompatible(tier, tc.tier))
                    {
                        ConnectedTurboCount++;
                        boost += tc.tier == TurboTier.Large ? 0.25f : 0.15f;
                    }
                }
            }

            TurboBoostTotal = boost;
        }

        // ══════════════════════════════════════════════════════════════
        //  MODULES — socketed EngineModuleItems drive output/heat/smoke
        // ══════════════════════════════════════════════════════════════
        /// <summary>Re-tally socketed modules and derive all multipliers. Runs every
        /// fixed tick: modules hot-swap instantly without needing a graph rebuild.</summary>
        private void RefreshModuleTotals()
        {
            TurboModuleCount = 0;
            EfficiencyChipCount = 0;
            InjectorModuleCount = 0;
            RadiatorModuleCount = 0;
            AipModuleCount = 0;

            float outputBonus = 0f;
            float speedBonus = 0f;
            float fuelModifier = 0f;
            float heatBonus = 0f;
            float dissipationMul = 1f;
            float smokeSpeed = 1f;
            bool any = ModuleSlots != null && ModuleSlots.Size > 0;

            if (any)
            {
                for (int i = 0; i < ModuleSlots.Size; i++)
                {
                    var stack = ModuleSlots.GetSlot(i);
                    if (stack == null || stack.IsEmpty) continue;
                    if (stack.item is not EngineModuleItem module) continue;
                    int n = Mathf.Max(1, stack.count);

                    switch (module.moduleKind)
                    {
                        case EngineModuleKind.HighFlowTurbocharger: TurboModuleCount += n; break;
                        case EngineModuleKind.EfficiencyTuningChip: EfficiencyChipCount += n; break;
                        case EngineModuleKind.OverclockedFuelInjectors: InjectorModuleCount += n; break;
                        case EngineModuleKind.SuperCoolerRadiatorJacket: RadiatorModuleCount += n; break;
                        case EngineModuleKind.AirIndependentPropulsionLoop: AipModuleCount += n; break;
                    }
                    // The flag mirrors the kind so hand-authored modules can opt in too.
                    if (module.removesOxygenRequirement && module.moduleKind != EngineModuleKind.AirIndependentPropulsionLoop)
                        AipModuleCount += n;

                    outputBonus += module.outputPowerBonus * n;
                    speedBonus += module.speedCapBonus * n;
                    fuelModifier += module.fuelUseModifier * n;
                    heatBonus += module.heatGenerationBonus * n;
                    dissipationMul *= Mathf.Pow(Mathf.Max(1f, module.dissipationMultiplier), n);
                    smokeSpeed *= Mathf.Pow(Mathf.Max(0.1f, module.exhaustSmokeVelocityMul), n);
                }
            }

            ModuleOutputMultiplier = Mathf.Max(0.05f, 1f + outputBonus);
            ModuleSpeedCapMultiplier = Mathf.Max(0.5f, 1f + speedBonus);
            ModuleFuelUseMultiplier = Mathf.Max(0.05f, 1f + fuelModifier);
            _moduleHeatBonus = heatBonus;
            _moduleDissipationMultiplier = dissipationMul;
            // Physical turbo blocks also contribute to smoke velocity
            SmokeSpeedMultiplier = smokeSpeed * TurboSmokeSpeed;
        }

        private float _moduleHeatBonus;
        private float _moduleDissipationMultiplier = 1f;
        private float _turboFuelMultiplier = 1f;

        /// <summary>True while an Efficiency Tuning Chip is socketed and therefore a
        /// continuous ACTIVE coolant flow is mandatory during operation.</summary>
        public bool RequiresActiveCoolantFlow => EfficiencyChipCount > 0;

        /// <summary>
        /// Stock engines are thermally governed: they can work hard but never exceed
        /// the 89°C safe ceiling. Performance modules or physical turbochargers opt
        /// into the higher-risk thermal envelope and can then overheat if abused.
        /// </summary>
        public bool HasThermalPerformanceUpgrade => TurboModuleCount > 0
            || EfficiencyChipCount > 0
            || InjectorModuleCount > 0
            || RadiatorModuleCount > 0
            || AipModuleCount > 0
            || ConnectedTurboCount > 0;

        // ══════════════════════════════════════════════════════════════
        //  THERMAL MODEL — heat builds with load, coolant + radiator sink it
        // ══════════════════════════════════════════════════════════════
        private void TickThermal(float dt, float requestedThrottle)
        {
            // Radiator jackets draw fresh/sea water from grid tanks while running.
            RadiatorWaterFill01 = 0f;
            RadiatorCoolingActive = false;
            if (RadiatorModuleCount > 0 && IsRunning)
            {
                float want = RadiatorWaterDrawPerModule * RadiatorModuleCount * dt;
                float got = want > 0.0001f ? DrawLiquidFuel(LiquidType.Water, want) : 0f;
                RadiatorWaterFill01 = want > 0.0001f ? Mathf.Clamp01(got / want) : 1f;
                RadiatorCoolingActive = RadiatorWaterFill01 > 0.5f;
            }

            // Mechanical resistance matters even at low helm throttle / idle. Use the
            // larger of pilot demand and resolved drivetrain load so a 93% generator
            // bank cannot remain thermally invisible merely because the engine is
            // holding a low throttle command.
            float mechanicalHeatAuthority = Mathf.Max(requestedThrottle, MechanicalLoad01);
            bool loadActive = IsRunning && mechanicalHeatAuthority > 0.01f;

            // Heat generation rises continuously with real mechanical stress, not
            // only after an arbitrary warning threshold. A loaded generator bank now
            // has a visible thermal consequence even before the protective trip.
            float heatGen = loadActive
                ? baseHeatRate * mechanicalHeatAuthority * (1f + Mathf.Max(0f, _moduleHeatBonus))
                    * (fuelKind == MaritimeFuelKind.Liquid ? 1f + (1f - FuelGradeEfficiency01) * 0.5f : 1f)
                : 0f;
            float stressHeatMultiplier = 1f
                + Stress01 * 0.55f
                + Mathf.Max(0f, MechanicalLoadRatio - 1f) * 0.75f;
            heatGen *= stressHeatMultiplier;

            // Dissipation: passive base + flowing coolant (premium coolant sinks 25% better),
            // multiplied by ACTIVE radiator jackets (water must be flowing for the bonus).
            float dissipation = baseDissipationRate;
            if (HasCoolant)
                dissipation += coolantDissipationRate * (UsingPremiumCoolant ? 1.25f : 1f);
            if (RadiatorModuleCount > 0 && RadiatorCoolingActive)
                dissipation *= _moduleDissipationMultiplier;

            float net = heatGen - dissipation;

            // Efficiency Tuning Chip: without a continuous ACTIVE coolant flow the engine
            // overheats within ~15 seconds of operation (spec).
            if (loadActive && RequiresActiveCoolantFlow && !HasCoolant)
                net += EfficiencyChipDryHeatRate;

            // Stock engines have a conservative mechanical governor and never cross
            // the 89°C safe limit. Installing a performance module or turbo deliberately
            // removes that safety ceiling so high load can create real thermal risk.
            float thermalCeiling = HasThermalPerformanceUpgrade ? MaxTemperatureC : 89f;
            // The compartment air is the floor: the internal dissipation model can shed
            // heat into a room that is already scorching, but it can never cool below it.
            float floorC = Mathf.Max(AmbientTemperatureC, AmbientTemperatureC + ThermalExposureC);
            TemperatureC = Mathf.Clamp(TemperatureC + net * dt, floorC, Mathf.Max(floorC, thermalCeiling));

            TickConcealedSpaceThermal(loadActive);

            // Critical mechanical failure at 100°C — shaft stops, heavy black smoke,
            // and the engine SEIZES: it needs spare-parts repairs to ever run again.
            if (TemperatureC >= CriticalTemperatureC)
            {
                CriticalFailure = true;
                NeedsRepair = true;
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  CONCEALED SPACE — what a running engine does to the volume around it.
        //  Nothing is bookkept here if the block can see the sky: the waste heat of a
        //  machine under an open hatch is simply gone, which is exactly the design
        //  point of item 14 (engine rooms need ventilation, not just a pipe).
        // ══════════════════════════════════════════════════════════════
        private void TickConcealedSpaceThermal(bool loadActive)
        {
            if (!loadActive)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                return;
            }

            float waste = ThermalRules.RoomEngineWasteKJperS
                          * ThermalRules.MaritimeEngineTierScale((int)tier)
                          * Mathf.Clamp01(Mathf.Max(MechanicalLoad01, Heat01));
            // A flowing Super-Cooler Jacket pulls heat out of the block and has to put
            // it somewhere: with the sea water gone, that somewhere is the room.
            if (RadiatorCoolingActive)
                waste += ThermalRules.RoomRadiatorKJperS * RadiatorModuleCount * Mathf.Clamp01(Heat01 + 0.25f);

            ThermalService.ReportWasteHeat(this, waste);
        }

        /// <summary>Set by the exhaust pipe this engine vents through: how much of the
        /// stream is trapped by the compartment around the stack (0..1).</summary>
        public void SetThermalExposure(float trappedFraction01, float thermalExposureC)
        {
            ConcealedVent01 = Mathf.Clamp01(trappedFraction01);
            ThermalExposureC = Mathf.Max(0f, thermalExposureC);
        }

        // ══════════════════════════════════════════════════════════════
        //  PUMPED EXHAUST — a gas line on Port_ExhaustOutput takes the engine's own
        //  exhaust into the grid gas network instead of losing it overboard, so it can
        //  be stored, scrubbed, or dumped through a gas vent.
        // ══════════════════════════════════════════════════════════════
        private bool _gasLineAtExhaust;
        private float _gasLineScanStamp = -999f;
        private static readonly UnityEngine.Collider[] s_gasLineProbe = new UnityEngine.Collider[8];

        /// <summary>Is a player gas pipe standing on this engine's exhaust output flange?
        /// Proximity to the flange, not a lattice neighbour: the engines span several cells
        /// and the port sits well out from the origin. Cached for half a second because it
        /// is a scene-wide physics query on a block that ticks every frame.</summary>
        public bool HasGasLineAtExhaustPort()
        {
            if (Time.unscaledTime - _gasLineScanStamp < 0.5f) return _gasLineAtExhaust;
            _gasLineScanStamp = Time.unscaledTime;
            _gasLineAtExhaust = ScanGasLineAtExhaustPort();
            return _gasLineAtExhaust;
        }

        private bool ScanGasLineAtExhaustPort()
        {
            var ports = GetComponentsInChildren<Transform>(true);
            float cs = Grid != null ? Grid.gridSize.CellSize() : 2.5f;
            for (int i = 0; i < ports.Length; i++)
            {
                var t = ports[i];
                if (t == null || t == transform) continue;
                if (!t.name.StartsWith("Port_ExhaustOutput", System.StringComparison.Ordinal)) continue;
                int n = UnityEngine.Physics.OverlapSphereNonAlloc(t.position, cs * 0.85f, s_gasLineProbe, ~0,
                                                                  UnityEngine.QueryTriggerInteraction.Collide);
                for (int k = 0; k < n; k++)
                {
                    var blk = s_gasLineProbe[k] != null ? s_gasLineProbe[k].GetComponentInParent<GridBlock>() : null;
                    if (blk == null || blk == this || blk.Grid != Grid) continue;
                    if (blk.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null) return true;
                }
            }
            return false;
        }

        /// <summary>True when the pump can actually hand gas over right now — a tank or a
        /// vent downstream. Shares the half-second cache with the pipe scan, so a full
        /// network costs one skipped line and the flange keeps venting meanwhile.</summary>
        private bool IsGasLinePumpLive()
        {
            if (!HasGasLineAtExhaustPort()) return false;
            var net = VoxelEngine.GridSystem.GridGasNetwork.Instance;
            if (net == null) return false;
            return net.HasStorageFor(this, VoxelEngine.Gas.GasType.ExhaustGas)
                || net.HasVentFor(this, VoxelEngine.Gas.GasType.ExhaustGas);
        }

        /// <summary>Litres of engine exhaust handed to the network this tick.</summary>
        private float PumpExhaustToGasLine(float dt)
        {
            if (ExhaustGas <= 0f) return 0f;
            var net = VoxelEngine.GridSystem.GridGasNetwork.Instance;
            if (net == null) return 0f;
            float amount = Mathf.Min(ExhaustGas, exhaustGasLinePumpRate * Mathf.Max(0f, dt));
            if (amount <= 0f) return 0f;
            float moved = net.FillGasFrom(this, VoxelEngine.Gas.GasType.ExhaustGas, amount);
            if (moved > 0f) ExhaustGas = Mathf.Max(0f, ExhaustGas - moved);
            return moved;
        }

        // ══════════════════════════════════════════════════════════════
        //  OXYGEN — draw from the grid gas network via Port_OxygenInput.
        //  Uses GridGasNetwork (grid-compatible), NOT the classic GasNetwork
        //  which can only find classic GasTank objects. Modern builds use
        //  GridGasTank and grid gas pipes — the classic network misses them.
        //  Falls back to direct grid-wide gas tank iteration when no grid gas
        //  pipes are present (backward-compatible with legacy builds).
        // ══════════════════════════════════════════════════════════════
        private float _oxygenScanTimer;
        private Transform _oxygenPort;

        private void TickOxygen(float dt, float requestedThrottle)
        {
            // A gas line reaching this engine's oxygen port is resolved once per refill
            // window; it is the one input that changes only when the player builds.
            _pipeScanTimer -= dt;
            if (_pipeScanTimer <= 0f)
            {
                _pipeScanTimer = 0.5f;
                var gasNet = Grid != null ? GridGasNetwork.Instance : null;
                // Strictly this engine's own run: a gas pipe two decks away that was never
                // brought to Port_OxygenInput must not be able to starve the engine on purpose.
                // "Can feed" is the second half of the test — a line that reaches storage but
                // finds no oxygen in it is a fault, while no line at all is a free pass to the
                // room or the sky.
                _pipeConnected = gasNet != null && gasNet.HasStorageFor(this, VoxelEngine.Gas.GasType.Oxygen);
                _pipeCanFeed = _pipeConnected
                    && gasNet.AvailableGasFor(this, VoxelEngine.Gas.GasType.Oxygen) > 0.01f;
            }

            _air = VoxelEngine.Thermal.CombustionAirRules.Resolve(this, AirIndependent,
                _pipeConnected, _pipeCanFeed, OxygenBuffer > 0.01f, allowAirFallbackOnStarvedLine);

            // ── Burn ────────────────────────────────────────────────────────────
            float burned = IsRunning && requestedThrottle > 0.01f
                ? fuelConsumptionRate * requestedThrottle * oxygenPerFuelUnit * dt
                : 0f;
            if (burned > 0f)
            {
                OxygenBuffer = Mathf.Max(0f, OxygenBuffer - burned);
                // Only a room-fed engine debits the compartment. Piped and atmospheric
                // engines leave the volume's air exactly as it was.
                if (_air.Source == VoxelEngine.Thermal.AirSource.RoomAir && _air.Room != null)
                    _air.Room.RemoveOxygen(burned * ThermalRoomOxygenDebit);
            }

            // What the burn rate would cost the compartment per second, so the panel can
            // warn while there is still air to notice the warning about.
            RoomOxygenDemandPerSecond = requestedThrottle > 0.01f
                ? fuelConsumptionRate * requestedThrottle * oxygenPerFuelUnit
                : 0f;

            // ── Refill, in strict source priority ───────────────────────────────
            if (OxygenBuffer < oxygenBufferCapacity - 0.01f)
            {
                float want = Mathf.Min(oxygenBufferCapacity - OxygenBuffer, oxygenRefillRate * dt);

                switch (_air.Source)
                {
                    case VoxelEngine.Thermal.AirSource.PipedOxygen:
                    {
                        // A plumbed line is the only intake allowed here, so it is also
                        // the only thing that can fill the buffer.
                        if (GridGasNetwork.Instance != null)
                        {
                            float drawn = GridGasNetwork.Instance
                                .DrawGasFor(this, VoxelEngine.Gas.GasType.Oxygen, want);
                            OxygenBuffer = Mathf.Min(oxygenBufferCapacity, OxygenBuffer + drawn);
                        }
                        break;
                    }

                    case VoxelEngine.Thermal.AirSource.RoomAir:
                    {
                        // No pipe at all: the compartment is the intake.
                        float took = _air.Room != null ? _air.Room.DrawCombustionOxygen(want) : 0f;
                        OxygenBuffer = Mathf.Min(oxygenBufferCapacity, OxygenBuffer + took);
                        break;
                    }

                    case VoxelEngine.Thermal.AirSource.Atmosphere:
                    {
                        // An open intake side needs no pump and no tanks — the planet is
                        // pushing air in. It only buys a few seconds of buffer, which is
                        // what makes a blocked intake visibly different without turning
                        // the engine into a compressor.
                        OxygenBuffer = Mathf.Min(oxygenBufferCapacity, OxygenBuffer + want);
                        break;
                    }

                    default:
                    {
                        // Nothing usable out there. If a line is plumbed, that line is the
                        // only thing allowed to fill this buffer: a starved supply is a
                        // fault to fix, never a licence to eat the room's air.
                        if (_pipeConnected && GridGasNetwork.Instance != null)
                        {
                            float drawn = GridGasNetwork.Instance
                                .DrawGasFor(this, VoxelEngine.Gas.GasType.Oxygen, want);
                            OxygenBuffer = Mathf.Min(oxygenBufferCapacity, OxygenBuffer + drawn);
                        }
                        break;
                    }
                }
            }
            else if (_pipeConnected && GridGasNetwork.Instance != null && _pipeCanFeed)
            {
                // Buffer full and a line plumbed: keep drawing nothing. The pipe is not
                // a bypass for the room rule, and the room rule is not a bypass for the pipe.
                _air = new VoxelEngine.Thermal.CombustionAir(
                    AirIndependent ? VoxelEngine.Thermal.AirSource.ClosedCycle
                                   : VoxelEngine.Thermal.AirSource.PipedOxygen,
                    _air.Room, _air.RoomHasAir, _air.AtmosphereHasAir, true, 1f);
            }

            OxygenStarved = RequiresExternalOxygen
                            && _air.Source == VoxelEngine.Thermal.AirSource.None
                            && OxygenBuffer <= 0.01f;
        }

        private bool _pipeConnected;
        private float _pipeScanTimer;
        private bool _pipeCanFeed;

        /// <summary>Multiplier turning a litre of buffered oxygen into litres taken from
        /// the compartment: room air is far leaner than a piped tank, so an engine running
        /// on it fouls and empties the space quickly.</summary>
        public const float ThermalRoomOxygenDebit = 24f;

        // ══════════════════════════════════════════════════════════════
        //  TORQUE CURVE + EMERGENCY REPAIR
        // ══════════════════════════════════════════════════════════════
        /// <summary>Marine-diesel torque curve vs normalized shaft speed (0..1):
        /// the harder the shaft screams, the less turning force the engine can push
        /// through it — 1.18× at idle → ~1.0× at 60% RPM → 0.58× at redline.</summary>
        public static float TorqueCurveAtSpeed(float speed01)
        {
            speed01 = Mathf.Clamp01(speed01);
            return 1.18f - 0.60f * speed01 * speed01;
        }

        /// <summary>One spare part needed to repair a heat-seized engine.</summary>
        [System.Serializable]
        public struct RepairPart
        {
            public ItemDefinition item;
            public int count;
        }

        [Header("Emergency Repair")]
        [Tooltip("Spare parts needed to bring a heat-seized engine back to life — a subset of its own crafting recipe. Assigned on the prefab by the content builder (Step 13).")]
        public RepairPart[] repairCost = new RepairPart[0];

        /// <summary>Effective repair cost list (prefab-defined; empty for legacy prefabs).</summary>
        public System.Collections.Generic.IReadOnlyList<RepairPart> RepairCost
            => repairCost != null && repairCost.Length > 0 ? repairCost : System.Array.Empty<RepairPart>();

        /// <summary>True when every repair part is present in the inventory.</summary>
        public bool CanAffordRepair(Inventory inventory)
        {
            if (inventory == null || inventory.container == null) return false;
            foreach (var part in RepairCost)
            {
                if (part.item == null) continue;
                if (CountInContainer(inventory.container, part.item) < part.count) return false;
            }
            return RepairCost.Count > 0;
        }

        /// <summary>Repair a heat-seized engine. Requires the block to have cooled below
        /// RecoverTemperatureC and every spare part in the inventory. Consumes the parts,
        /// clears the seized latch and brings the block to a safe idle temperature.</summary>
        public bool TryRepairCriticalFailure(Inventory inventory)
        {
            if (!NeedsRepair || inventory == null || inventory.container == null) return false;
            if (TemperatureC > RecoverTemperatureC) return false; // too hot to work on
            if (!CanAffordRepair(inventory)) return false;

            foreach (var part in RepairCost)
                if (part.item != null)
                    inventory.container.Remove(part.item, part.count);

            NeedsRepair = false;
            CriticalFailure = false;
            TemperatureC = Mathf.Min(TemperatureC, 65f);
            return true;
        }

        private static int CountInContainer(VoxelEngine.Items.ItemContainer container, ItemDefinition item)
        {
            int count = 0;
            for (int i = 0; i < container.Size; i++)
            {
                var stack = container.GetSlot(i);
                if (stack != null && !stack.IsEmpty && stack.item == item) count += stack.count;
            }
            return count;
        }

        /// <summary>Water demand (L/s at full throttle) per socketed radiator jacket.</summary>
        public const float RadiatorWaterDrawPerModule = 2f;

        // ══════════════════════════════════════════════════════════════
        //  FUEL MANAGEMENT
        // ══════════════════════════════════════════════════════════════
        private static float FuelGradeMatch(EngineTier engineTier, LiquidType fuel) => engineTier switch
        {
            EngineTier.Small => fuel switch
            {
                LiquidType.Kerosene or LiquidType.Gasoline => 1f,
                LiquidType.Diesel or LiquidType.Biofuel => 0.82f,
                LiquidType.MarineGasOil or LiquidType.LiquidFuel => 0.68f,
                LiquidType.HeavyFuelOil => 0.52f,
                _ => 0.7f,
            },
            EngineTier.Medium => fuel switch
            {
                LiquidType.Diesel or LiquidType.MarineGasOil => 1f,
                LiquidType.HeavyFuelOil => 0.92f,
                LiquidType.Kerosene or LiquidType.Biofuel => 0.82f,
                LiquidType.LiquidFuel => 0.78f,
                LiquidType.Gasoline => 0.68f,
                _ => 0.7f,
            },
            _ => fuel switch
            {
                LiquidType.MarineGasOil or LiquidType.HeavyFuelOil => 1f,
                LiquidType.Diesel => 0.82f,
                LiquidType.LiquidFuel or LiquidType.Biofuel => 0.76f,
                LiquidType.Kerosene => 0.64f,
                LiquidType.Gasoline => 0.52f,
                _ => 0.7f,
            },
        };

        private void RefillBuffer(float dt)
        {
            float space = fuelBufferCapacity - FuelBuffer;
            if (space < 0.01f) return;

            if (fuelKind == MaritimeFuelKind.Solid)
            {
                // Only pull a new fuel item when the buffer is getting low
                // (avoids draining a hopper/cargo line one item per frame).
                if (FuelBuffer < fuelBufferCapacity * 0.25f)
                {
                    float burnSec = DrawSolidFuelFromInput();
                    if (burnSec <= 0f) burnSec = DrawSolidFuel();
                    if (burnSec > 0f)
                        FuelBuffer = Mathf.Min(fuelBufferCapacity, FuelBuffer + burnSec);
                }
            }
            else
            {
                float want = Mathf.Min(space, liquidRefillRate * dt);
                float drawn = DrawLiquidFuel(liquidFuel, want);
                FuelBuffer += drawn;
            }
        }

        private float DrawSolidFuelFromInput()
        {
            if (SolidFuelInput == null) return 0f;
            for (int i = 0; i < SolidFuelInput.Size; i++)
            {
                var stack = SolidFuelInput.GetSlot(i);
                if (stack == null || stack.IsEmpty) continue;
                if (stack.item is not ResourceItem resource || resource.fuelSeconds <= 0f) continue;
                int removed = SolidFuelInput.Remove(resource, 1);
                if (removed > 0) return resource.fuelSeconds;
            }
            return 0f;
        }

        /// <summary>Refill coolant from grid tanks. Prefers Marine Engine Coolant, falls back to Water.</summary>
        private void RefillCoolant(float dt)
        {
            float space = coolantCapacity - CoolantBuffer;
            if (space < 0.01f) return;

            // Try Marine Engine Coolant first (premium — gives -33% fuel).
            float want = Mathf.Min(space, coolantRefillRate * dt);
            float drawn = DrawLiquidFuel(LiquidType.MarineEngineCoolant, want);
            if (drawn > 0.01f)
            {
                CoolantBuffer += drawn;
                UsingPremiumCoolant = true;
                return;
            }

            // Fall back to plain water (no bonus, but keeps the engine alive).
            drawn = DrawLiquidFuel(LiquidType.Water, want);
            if (drawn > 0.01f)
            {
                CoolantBuffer += drawn;
                UsingPremiumCoolant = false;
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  IGridDataProvider — live data for Grid Screens
        // ══════════════════════════════════════════════════════════════
        public string SourceName => blockName;
        public string DataCategory => "Maritime Engines";
        public string GetDisplayData()
        {
            string status =
                CriticalFailure ? "CRITICAL HEAT — SHAFT STOPPED" :
                IsOverstressShutdown ? "OVERSTRESSED — SHAFT STOPPED" :
                IsOverheating ? "KNOCKING — OVERHEATING" :
                OxygenStarved ? (StarvedOnPipedLine ? "O2 LINE EMPTY"
                                    : DrawsAtmosphereAir ? "INTAKE BLOCKED" : "NO COMBUSTION AIR") :
                IsRunning ? "RUNNING" :
                !HasExhaust ? "NO EXHAUST" :
                (RequiresExternalOxygen && !HasOxygen) ? "NO OXYGEN" : "IDLE";
            string air = AirIndependent ? "CLOSED CYCLE" : $"AIR {AirSourceLabel}";
            string fuel = fuelKind == MaritimeFuelKind.Liquid
                ? $"FUEL {FuelFill01 * 100f:0}% ({FuelBuffer:0} L)"
                : $"FUEL {FuelFill01 * 100f:0}% (≈{FormatDuration(EstimatedFuelSecondsRemaining)})";
            return
                $"ENGINE {status}\n" +
                $"{CurrentRPM:0} RPM · {CurrentTorque:0} N·m\n" +
                $"LOAD {MechanicalLoadRatio * 100f:0}% · STRESS {Stress01 * 100f:0}%\n" +
                $"{fuel}\n" +
                $"HEAT {Heat01 * 100f:0}% ({TemperatureC:0}°C)\n" +
                $"EXHAUST {ExhaustFill01 * 100f:0}%\n" +
                (AirIndependent ? "OXYGEN CLOSED-LOOP (AIP)" : $"OXYGEN {OxygenFill01 * 100f:0}% · {air}");
        }
    }
}
