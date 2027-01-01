// Assets/Scripts/VoxelEngine/Maritime/GridCustomEngine.cs
//
// Custom Engine Assembly item payload + live placed engine block (19.0.1).
// - Hides/disables any leftover placeholder prefab MeshRenderer/Collider so no
//   grey cube ever slices through the sculpted EngineWorksMeshBuilder geometry.
// - Grounds the procedural mesh flush on its support surface at all 4 scales.
// - Fits tight compound BoxColliders directly from the built sub-assembly mesh
//   bounds (no giant placeholder hitbox, no unclickable overhangs).
// - Restores internal Fuel & Coolant buffers auto-refilled from connected
//   GridLiquidNetwork / same-grid GridLiquidTank blocks on the 0.2 s FixedUpdate
//   accumulator (zero Update(), zero per-frame allocations).
// - Dual output contract: MechanicalNodeType.Engine torque/RPM + GridBlock.PowerOutput watts.

using System;
using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Fluids;
using VoxelEngine.Items;
using VoxelEngine.Networking;
using VoxelEngine.Persistence;
using VoxelEngine.Pressure;
using VoxelEngine.Thermal;
using VoxelEngine.UI;

namespace VoxelEngine.Maritime
{
    [Serializable]
    public sealed class CustomEnginePayload
    {
        public string instanceId = "";
        public string displayName = "Custom Engine";
        public EngineWorksSpec spec = EngineWorksSpec.Default;
        public float ratedPowerKw;
        public float ratedTorqueNm;
        public float massKg;
    }

    public static class CustomEngineItems
    {
        public const string ItemId = "gitem_custom_engine";

        public static GridBlockItem ResolveItemDefinition()
        {
            var wsp = WorldStatePersistence.Instance;
            if (wsp == null) return null;
            return wsp.FindItemById(ItemId) as GridBlockItem;
        }

        public static ItemStack CreateStack(GridBlockItem itemDef, in EngineWorksSpec spec, in EngineBalanceSheet sheet)
        {
            var payload = new CustomEnginePayload
            {
                instanceId = Guid.NewGuid().ToString("N"),
                displayName = GridEngineWorks.BuildDisplayName(in spec, in sheet),
                spec = spec,
                ratedPowerKw = sheet.ratedPowerKw,
                ratedTorqueNm = sheet.ratedTorqueNm,
                massKg = sheet.massKg,
            };
            return new ItemStack
            {
                item = itemDef,
                count = 1,
                durability = 0,
                charge = 0,
                payload = payload,
            };
        }

        public static ItemStack CreateStackFromPayload(GridBlockItem itemDef, CustomEnginePayload payload)
        {
            if (itemDef == null || payload == null) return new ItemStack();
            return new ItemStack
            {
                item = itemDef,
                count = 1,
                durability = 0,
                charge = 0,
                payload = payload,
            };
        }

        public static string DescribeStack(ItemStack stack)
        {
            if (stack == null || stack.IsEmpty) return "";
            if (stack.payload is CustomEnginePayload cep && !string.IsNullOrEmpty(cep.displayName))
                return cep.displayName;
            return stack.item != null ? stack.item.displayName : "Item";
        }
    }

    [DisallowMultipleComponent]
    public class GridCustomEngine : MaritimeBlockBase, IGridDataProvider, IHeatSourceBlock
    {
        // Shared maritime thermal constants (previously hosted on GridMaritimeEngine).
        // 19.0.5: the derate/trip bands are owned by the balance sheet rules, aliased here
        // so every gauge and refusal reads the same numbers.
        public const float AmbientTemperatureC = 25f;
        public const float KnockingTemperatureC = GridEngineWorks.KnockBandC;
        public const float CriticalTemperatureC = GridEngineWorks.TripBandC;
        public const float RecoverTemperatureC = 80f;
        public const float MaxTemperatureC = 130f;
        /// <summary>Casing heat capacity, kJ per kg per kelvin (cast iron and steel).</summary>
        public const float CasingHeatCapacityKjPerKgK = 0.5f;
        /// <summary>Gameplay pacing on the thermal solve — minutes of physics, tens of seconds of play.</summary>
        public const float ThermalTimeCompression = 5f;
        /// <summary>Clamp so a restored loop cools visibly instead of snapping cold.</summary>
        public const float MaxCasingRateKps = 8f;
        /// <summary>Kelvin per second shed while stopped (the visible cooldown).</summary>
        public const float CoolDownKps = 1.5f;
        /// <summary>Seconds above the trip band before a hard thermal shutdown.</summary>
        public const float TripDelaySeconds = 3f;
        public const float EfficiencyChipDryHeatRate = 5.2f;
        /// <summary>
        /// Seconds a nominal fuel needs to come up on load. A grade's response multiplier
        /// divides it, so the residual end of the ladder spools slowly and the light end
        /// almost instantly - the throttle feel the fuel table promises, as real state.
        /// </summary>
        public const float SpoolSecondsBase = 1.1f;
        public const float RadiatorWaterDrawPerModule = 2f;

        public static readonly List<GridCustomEngine> Active = new();
        private static int s_restoreDepth;
        private static bool s_restoreSuspended => s_restoreDepth > 0;

        internal static void BeginRestore() => s_restoreDepth++;
        internal static void EndRestore()
        {
            if (s_restoreDepth > 0) s_restoreDepth--;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            Active.Clear();
            s_restoreDepth = 0;
        }

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;
        private const string ColliderHolderName = "__CustomEngineColliders";

        public override MechanicalNodeType NodeType => MechanicalNodeType.Engine;

        [Header("Custom Engine Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;
        public string instanceId = "";

        [SerializeField] private bool _running = true;
        [SerializeField] private bool _outOfFuel;
        [SerializeField] private float _fuelBufferL;
        [SerializeField] private float _coolantBufferL;
        [SerializeField] private float _casingTempC = AmbientTemperatureC;
        [SerializeField] private bool _thermalTrip;

        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private EngineWorksRig _rig;
        private GameObject _colliderHolder;
        private GameObject _outputBridge;
        // 21.7.5 - registration barrier: the visual (and manifold/log) may only build
        // once GridEntity has registered this engine (OnPlaced / RestoreState), never
        // from the bare Instantiate OnEnable a ghost or a pre-registration clone fires.
        private bool _lifecycleReady;
        private bool _visualBuilt;
        private float _tickAccum;
        private float _airAccum;
        private float _gridFuelAvailL;
        private float _liveFuelLps;
        private float _lastWasteReported = -1f;
        private float _currentTorque;
        private float _currentRpm;
        private float _spool01;
        private float _liveCoolantLps;
        private float _gridCoolantAvailL;
        private readonly List<GridLiquidTank> _pipedFuelTanks = new(4);
        private readonly List<GridLiquidTank> _pipedCoolantTanks = new(4);
        private int _unpipedFuelTanks;
        private int _unpipedCoolantTanks;
        // 21.7.0 — how much of its demand the fuel actually reaches the engine at. 1 for every
        // liquid that pours cold; the viscous trickle of an unwarmed residual fuel below it.
        private float _pipedFuelCap01 = 1f;
        private float _overheatSeconds;
        private bool _coolantStarved;
        private bool _returnedOnDismantle;
        private bool _statusDirty = true;
        private string _statusLine = "CUSTOM ENGINE";
        private string _coolingState = "OK";
        private string _startRefusal = "";

        public EngineWorksSpec Spec => spec;
        public EngineScale Scale => spec.scale;
        internal Transform VisualRoot => _rig != null && _rig.Root != null ? _rig.Root.transform : null;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;

#if UNITY_EDITOR
        // Editor-only diagnostic, fired at most once per real lifecycle event:
        // post-register ("place"), post-restore barrier ("post-restore") and pipe
        // attach/remove ("pipe-change" / "placement:<id>"). It never fires from
        // OnEnable, on a placement ghost, or while a restore scope is suspended -
        // those are exactly the empty reads the old once-per-instance guard froze in.
        private const bool LogEnginePipeDebug = true;
        internal void LogEnginePipeEvent(string action)
        {
            if (!LogEnginePipeDebug || !isActiveAndEnabled || string.IsNullOrEmpty(action)) return;
            if (Grid == null || s_restoreSuspended) return;
            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return;
            if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform)) return;

            int occCells = 0;
            foreach (var kv in Grid.OccupiedCells)
                if (kv.Value == this) occCells++;
            var offsets = new List<Vector3Int>(16);
            GridEngineWorks.AppendFootprintOffsets(spec.scale, transform.localRotation, offsets);
            int fpCells = offsets.Count;

            var portsComp = GetComponent<MaritimeVariablePorts>();
            int portCount = portsComp != null ? portsComp.RecordCount : 0;
            bool linked = _pipedFuelTanks.Count > 0 || _pipedCoolantTanks.Count > 0;

            // Nearest live pipe flange to any published port mouth on this engine:
            // the distance/lateral/dot the manifold joint test actually judged.
            float nearDist = -1f, lateral = -1f, dot = 0f;
            string portName = "none";
            float bestDist = float.MaxValue;
            Transform root = transform;
            var children = root.GetComponentsInChildren<Transform>(true);
            for (int c = 0; c < children.Length; c++)
            {
                Transform child = children[c];
                if (child == null || child == root) continue;
                bool isLiquid = false, isGas = false;
                for (int i = 0; i < MaritimePorts.LiquidPrefixes.Length; i++)
                    if (child.name.StartsWith(MaritimePorts.LiquidPrefixes[i], System.StringComparison.Ordinal)) { isLiquid = true; break; }
                if (!isLiquid)
                    for (int i = 0; i < MaritimePorts.GasPrefixes.Length; i++)
                        if (child.name.StartsWith(MaritimePorts.GasPrefixes[i], System.StringComparison.Ordinal)) { isGas = true; break; }
                if (!isLiquid && !isGas) continue;
                Vector3 fallback = child.position - root.position;
                Vector3 outward = MaritimePorts.PortOutwardWorld(child,
                    fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.up);
                Vector3 mouth = MaritimePorts.SocketMouth(this, child, outward);
                if (isLiquid)
                {
                    for (int i = 0; i < WaterPipe.All.Count; i++)
                    {
                        var pipe = WaterPipe.All[i];
                        if (pipe == null || !pipe.isActiveAndEnabled) continue;
                        if (pipe.GetGridBlock() == null || pipe.GetGridBlock().Grid != Grid) continue;
                        for (int pp = 0; pp < PipeSnap.MaxPorts; pp++)
                        {
                            if (!PipeSnap.TryGetPortPose(pipe, pp, out Vector3 pos, out Vector3 normal, out _)) continue;
                            float d = (pos - mouth).magnitude;
                            if (d >= bestDist) continue;
                            bestDist = d; nearDist = d;
                            Vector3 delta = pos - mouth;
                            lateral = (delta - outward * Vector3.Dot(delta, outward)).magnitude;
                            dot = Vector3.Dot(normal.normalized, outward);
                            portName = child.name;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < VoxelEngine.Gas.GasPipe.All.Count; i++)
                    {
                        var pipe = VoxelEngine.Gas.GasPipe.All[i];
                        if (pipe == null || !pipe.isActiveAndEnabled) continue;
                        if (pipe.GetGridBlock() == null || pipe.GetGridBlock().Grid != Grid) continue;
                        for (int pp = 0; pp < PipeSnap.MaxPorts; pp++)
                        {
                            if (!PipeSnap.TryGetPortPose(pipe, pp, out Vector3 pos, out Vector3 normal, out _)) continue;
                            float d = (pos - mouth).magnitude;
                            if (d >= bestDist) continue;
                            bestDist = d; nearDist = d;
                            Vector3 delta = pos - mouth;
                            lateral = (delta - outward * Vector3.Dot(delta, outward)).magnitude;
                            dot = Vector3.Dot(normal.normalized, outward);
                            portName = child.name;
                        }
                    }
                }
            }

            var host = GetComponent<ManifoldBundleHost>();
            int lineCount = host != null ? host.LineCount : 0;
            string bundle = lineCount <= 0 ? "None" : (nearDist >= 0f ? "Port" : "Wall");
            int pipes = WaterPipe.All.Count + VoxelEngine.Gas.GasPipe.All.Count;
            Debug.Log($"[EnginePipe] tier={spec.scale} occCells={occCells} fpCells={fpCells} fuelTanks={_pipedFuelTanks.Count} coolantTanks={_pipedCoolantTanks.Count} linked={linked} ports={portCount} pipes={pipes} nearPipeDist={GridEngineWorks.Fmt(nearDist, "0.00")} lateral={GridEngineWorks.Fmt(lateral, "0.00")} dot={GridEngineWorks.Fmt(dot, "0.00")} port={portName} bundle={bundle} reason={action}");
        }
#endif
        public bool OutOfFuel => _outOfFuel;
        public float FuelBufferL => _fuelBufferL;
        public float CoolantBufferL => _coolantBufferL;
        public float GridFuelAvailableL => _gridFuelAvailL;
        /// <summary>Fraction of demand the piped fuel can deliver right now (1 = full flow).</summary>
        public float FuelSupplyCap01 => _pipedFuelCap01;
        /// <summary>True when the piped fuel is too cold to pump at full flow.</summary>
        public bool FuelViscous => _pipedFuelCap01 < 0.999f;
        /// <summary>Flow cap as a whole percentage, for a panel that has to print it.</summary>
        public int FuelSupplyPercent => Mathf.RoundToInt(_pipedFuelCap01 * 100f);
        /// <summary>Temperature of the warmest piped fuel tank, in °C. Ambient when there is none.</summary>
        public float PipedFuelTempC
        {
            get
            {
                float best = _pipedFuelTanks.Count > 0 ? -200f : AmbientTemperatureC;
                for (int i = 0; i < _pipedFuelTanks.Count; i++)
                {
                    var tank = _pipedFuelTanks[i];
                    if (tank == null) continue;
                    float t = tank.LiquidTemperatureC;
                    if (t > best) best = t;
                }
                return best;
            }
        }
        public float FuelAvailableL => _fuelBufferL + _gridFuelAvailL;
        public float LiveFuelBurnLps => _liveFuelLps;
        public float CurrentTorque => _currentTorque;
        public float CurrentRPM => _currentRpm;
        public bool HasCoolantTank => GridEngineWorks.TryGetCoolantLiquid(spec.cooling, out _);
        public bool CoolantStarved => _coolantStarved;
        public bool ThermalTripped => _thermalTrip;
        public float CasingTemperatureC => _casingTempC;
        public float LiveCoolantLps => _liveCoolantLps;
        public float GridCoolantAvailableL => _gridCoolantAvailL;
        public float CoolantHot01 => Mathf.InverseLerp(KnockingTemperatureC, CriticalTemperatureC, _casingTempC);
        /// <summary>Heat actually rejected right now — zero on a cold or stopped engine.</summary>
        public float LiveHeatKw => Running ? _sheet.heatRejectionKw * _spool01 : 0f;
        /// <summary>Heat this specification rejects at rated load, the figure the cooling is sized against.</summary>
        public float RatedPeakHeatKw => _sheet.heatRejectionKw;
        /// <summary>How this engine sheds heat: OPEN LOOP, SEALED or AIR. Only a closed loop is sealed.</summary>
        public string CoolingModeLabel => spec.cooling switch
        {
            EngineCooling.RawWater   => "OPEN LOOP",
            EngineCooling.ClosedLoop => "SEALED",
            _                        => "AIR COOLED",
        };
        public float PowerDerate01 => _sheet.powerDerate01 > 0f ? _sheet.powerDerate01 : 1f;
        /// <summary>21.5.0: the sustained-power ceiling this loop can hold with this fuel.</summary>
        public float ThermalDerate01 => _sheet.thermalDerate01 > 0f ? _sheet.thermalDerate01 : 1f;
        /// <summary>1 = the cooling tier has margin, below 1 = the loop is at or over its band.</summary>
        public float CoolingHeadroom01 => Mathf.Clamp01(_sheet.coolingHeadroom01);
        /// <summary>Rated kW this engine can hold indefinitely on its current fuel and loop.</summary>
        public float SustainPowerKw => _sheet.sustainPowerKw;
        /// <summary>Rejected heat per shaft kW - the figure the cooling tier is judged against.</summary>
        public float HeatPerKw => _sheet.heatPerKw;
        /// <summary>Short caption for the fuel grade, e.g. "+10% PWR · Clean Marine".</summary>
        public string FuelProfileTag => GridEngineWorks.GetFuelProfileTag(spec.fuel);
        /// <summary>How far up on load the engine actually is right now, 0..1.</summary>
        public float Spool01 => _spool01;
        public float EffectiveCoolingKw => _sheet.coolingAvailKw > 0f ? _sheet.coolingAvailKw : _sheet.coolingCapKw;
        /// <summary>The exact liquid this loop needs, or <see cref="LiquidType.Water"/> for air cooling.</summary>
        public LiquidType CoolantLiquid => GridEngineWorks.TryGetCoolantLiquid(spec.cooling, out var l) ? l : LiquidType.Water;
        public string CoolantLabel => GridEngineWorks.GetCoolantLabel(spec.cooling);
        /// <summary>Cached cooling/thermal state word: OK, DERATED n%, OVERHEAT, NO COOLANT or TRIPPED.</summary>
        public string CoolingState => _coolingState;
        /// <summary>Why the last start press was refused, or empty when nothing was refused.</summary>
        public string StartRefusalReason => _startRefusal;
        /// <summary>Fuel tanks this engine can actually reach through pipes (cached, 1 s).</summary>
        public IReadOnlyList<GridLiquidTank> PipedFuelTanks => _pipedFuelTanks;
        /// <summary>Coolant tanks this engine can actually reach through pipes (cached, 1 s).</summary>
        public IReadOnlyList<GridLiquidTank> PipedCoolantTanks => _pipedCoolantTanks;
        /// <summary>Matching fuel tanks on the hull with no pipe path to this engine.</summary>
        public int UnpipedFuelTankCount => _unpipedFuelTanks;
        /// <summary>Matching coolant tanks on the hull with no pipe path to this engine.</summary>
        public int UnpipedCoolantTankCount => _unpipedCoolantTanks;
        public bool IsOverheating => _casingTempC >= KnockingTemperatureC || _thermalTrip;
        public bool Running => _running && Enabled && _sheet.CanRun && !_outOfFuel && !_thermalTrip;

        public float FuelBufferCapacityL => spec.scale switch
        {
            EngineScale.Small   => 120f,
            EngineScale.Medium  => 360f,
            EngineScale.Large   => 1000f,
            EngineScale.Massive => 2800f,
            _                   => 120f,
        };

        public float CoolantBufferCapacityL => !HasCoolantTank ? 0f : spec.scale switch
        {
            EngineScale.Small   => 80f,
            EngineScale.Medium  => 240f,
            EngineScale.Large   => 700f,
            EngineScale.Massive => 1800f,
            _                   => 80f,
        };

        public float FuelBufferFill01 => FuelBufferCapacityL > 0f ? Mathf.Clamp01(_fuelBufferL / FuelBufferCapacityL) : 0f;
        public float CoolantBufferFill01 => CoolantBufferCapacityL > 0f ? Mathf.Clamp01(_coolantBufferL / CoolantBufferCapacityL) : 0f;

        public float EstimatedFuelSecondsRemaining
        {
            get
            {
                float burn = Running ? _liveFuelLps : _sheet.fuelBurnLps;
                if (burn <= 0.0001f) return 0f;
                return FuelAvailableL / burn;
            }
        }

        public static string FormatDuration(float seconds)
        {
            if (seconds <= 0.5f || float.IsNaN(seconds) || float.IsInfinity(seconds)) return "--";
            int total = Mathf.RoundToInt(seconds);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return $"{h}h {m:00}m";
            if (m > 0) return $"{m}m {s:00}s";
            return $"{s}s";
        }

        // Dual output contract: electrical watts + maritime mechanical torque/RPM
        public override float PowerOutput => Running ? _sheet.actualPowerKw * 1000f : 0f;
        public override float ContentMass => Mathf.Max(0f, _sheet.massKg - BlockMass)
            + _fuelBufferL * Mathf.Max(0.5f, spec.fuel.DensityKgPerL())
            + _coolantBufferL * 1.0f;

        public float SelfHeatC => Running ? Mathf.Clamp(_sheet.heatRejectionKw * 1.15f, 0f, 380f) : 0f;
        public float NeighbourHeatC => SelfHeatC * 0.42f;

        public string SourceName => !string.IsNullOrEmpty(blockName) ? blockName : "Custom Engine";
        public string DataCategory => "Custom Engines";

        public string StatusLine
        {
            get
            {
                if (_statusDirty) RebuildStatusLine();
                return _statusLine;
            }
        }

        public string GetDisplayData()
        {
            return $"{GridEngineWorks.GetScaleLabel(spec.scale)} {GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders)}\n" +
                   $"Fuel: {spec.fuel.DisplayName()} ({GridEngineWorks.Fmt(FuelAvailableL, "0.#")} L)\n" +
                   $"Burn: {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m\n" +
                   $"Out: {GridEngineWorks.Fmt(Running ? _sheet.actualPowerKw : 0f, "0")} kW · {GridEngineWorks.Fmt(_currentTorque, "0")} N·m\n" +
                   $"State: {(Running ? "RUNNING" : _outOfFuel ? "OUT OF FUEL" : _sheet.airStarved ? "NO AIR" : "STANDBY")}";
        }

        public void ToggleAirFallback()
        {
            spec.allowAirFallback = !spec.allowAirFallback;
            RefreshAir();
            RecomputeSheet();
            _statusDirty = true;
        }

        /// <summary>Set the saved tier before grid footprint registration, without rebuilding twice.</summary>
        internal void PrepareFootprintRestore(EngineWorksSpec savedSpec, string savedInstanceId)
        {
            spec = savedSpec;
            if (!string.IsNullOrEmpty(savedInstanceId)) instanceId = savedInstanceId;
        }

        public void ApplyPayload(CustomEnginePayload payload)
        {
            if (payload == null) return;
            spec = payload.spec;
            instanceId = string.IsNullOrEmpty(payload.instanceId) ? Guid.NewGuid().ToString("N") : payload.instanceId;
            _fuelBufferL = Mathf.Clamp(_fuelBufferL, 0f, FuelBufferCapacityL);
            _coolantBufferL = Mathf.Clamp(_coolantBufferL, 0f, CoolantBufferCapacityL);
            _casingTempC = AmbientTemperatureC;
            _thermalTrip = false;
            _overheatSeconds = 0f;
            _startRefusal = "";
            _outOfFuel = false;
            _returnedOnDismantle = false;
            RefreshAir();
            RecomputeSheet();
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            // 21.7.5 - the spec must land before footprint registration (TryPlaceBlock
            // calls this first, deliberately), but the visual rebuild waits until
            // OnPlaced reports the engine registered on its grid.
            if (Grid != null || _lifecycleReady) RebuildVisualAndCollider();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }

        public ItemStack TryTakeReturnStack(GridBlockItem fallbackItem = null)
        {
            if (_returnedOnDismantle) return new ItemStack();
            _returnedOnDismantle = true;

            var def = fallbackItem ?? (SourceItem as GridBlockItem) ?? CustomEngineItems.ResolveItemDefinition();
            if (def == null) return new ItemStack();

            var payload = new CustomEnginePayload
            {
                instanceId = string.IsNullOrEmpty(instanceId) ? Guid.NewGuid().ToString("N") : instanceId,
                displayName = GridEngineWorks.BuildDisplayName(in spec, in _sheet),
                spec = spec,
                ratedPowerKw = _sheet.ratedPowerKw,
                ratedTorqueNm = _sheet.ratedTorqueNm,
                massKg = _sheet.massKg,
            };
            return CustomEngineItems.CreateStackFromPayload(def, payload);
        }

        public bool DismantleToPlayer()
        {
            if (NetworkSession.Mode == SessionMode.Client) return false;
            var stack = TryTakeReturnStack();
            if (stack != null && !stack.IsEmpty)
            {
                var pInv = GameUIController.Instance != null ? GameUIController.Instance.inventory : null;
                if (pInv != null && pInv.container != null)
                {
                    var left = pInv.container.Insert(stack);
                    if (left != null && !left.IsEmpty)
                        DroppedItem.Spawn(left, transform.position + Vector3.up * 0.8f, Vector3.up);
                }
                else
                {
                    DroppedItem.Spawn(stack, transform.position + Vector3.up * 0.8f, Vector3.up);
                }
            }
            if (Grid != null) Grid.RemoveBlock(GridPos);
            else Destroy(gameObject);
            return true;
        }

        public void SetRunning(bool on)
        {
            if (!on)
            {
                _running = false;
                _liveFuelLps = 0f;
                _liveCoolantLps = 0f;
                _currentTorque = 0f;
                _currentRpm = 0f;
                _startRefusal = "";
                _statusDirty = true;
                if (_lastWasteReported > 0f)
                {
                    ThermalService.ReportWasteHeat(this, 0f);
                    _lastWasteReported = 0f;
                }
                return;
            }
            RefreshAir();
            RecomputeSheet();

            // 19.0.5 — a fluid-cooled engine will not start on a dry loop, and a tripped
            // engine has to shed its heat first: both refusals are named, never silent.
            _startRefusal = "";
            if (HasCoolantTank && CoolantBufferFill01 <= 0.01f && _gridCoolantAvailL <= 0.01f)
                _startRefusal = $"NO COOLANT (needs {CoolantLabel})";
            else if (_thermalTrip || _casingTempC > RecoverTemperatureC)
                _startRefusal = $"COOLING DOWN · {GridEngineWorks.Fmt(_casingTempC, "0")}°C (restart under {GridEngineWorks.Fmt(RecoverTemperatureC, "0")}°C)";
            else if (!_sheet.CanRun)
                _startRefusal = _sheet.airStarved ? "NO AIR" : "SPEC FAULT";

            if (_startRefusal.Length > 0)
            {
                _statusDirty = true;
                return;
            }
            if (FuelAvailableL < 0.01f)
            {
                _outOfFuel = true;
                _running = false;
                _statusDirty = true;
                return;
            }
            _outOfFuel = false;
            _running = true;
            _statusDirty = true;
        }

        private void OnEnable()
        {
            // 21.7.5 - OnEnable is not a registration barrier. Instantiate fires it before
            // the spec lands (TryPlaceBlock ApplyPayload / restore PrepareFootprintRestore),
            // before GridEntity registers the footprint, and on placement ghosts whose
            // GridBlock behaviour GridBuilder destroys a moment later. Building (and
            // logging / notifying manifolds) here froze an empty engine in stone: the
            // once-per-instance diagnostic was spent on occCells=0 and no later event
            // could ever re-stated it. The visual now waits for OnPlaced / RestoreState;
            // a re-enabled engine that is already on a grid rebuilds here when its
            // OnDisable teardown took the rig away.
            if (Grid == null && !_lifecycleReady) return;
            if (!Active.Contains(this)) Active.Add(this);
            if (!_visualBuilt) RebuildVisualAndCollider();
        }

        private void Start()
        {
            // Scene-authored engines registered after OnEnable still get their rig.
            if (Grid == null || _lifecycleReady || _visualBuilt) return;
            _lifecycleReady = true;
            if (!Active.Contains(this)) Active.Add(this);
            RefreshAir();
            RecomputeSheet();
            RebuildVisualAndCollider();
        }

        private void OnDisable()
        {
            // 21.6.0 — the bundle is instanced geometry owned by this block: it goes with it.
            ManifoldBundles.Release(this);
            Active.Remove(this);
            DestroyVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            // GridEntity registers cells + Grid BEFORE OnPlaced (TryAddBlockInternal /
            // precision AddBlock), so this is the first moment the real footprint,
            // spec and grid are all true at once.
            _lifecycleReady = true;
            if (!Active.Contains(this)) Active.Add(this);
            RefreshAir();
            RecomputeSheet();
            if (string.IsNullOrEmpty(instanceId)) instanceId = Guid.NewGuid().ToString("N");
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            RebuildVisualAndCollider();
            _statusDirty = true;
#if UNITY_EDITOR
            LogEnginePipeEvent("place");
#endif
        }

        public override void OnRemoved()
        {
            ManifoldBundles.Release(this);
            DestroyVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
            base.OnRemoved();
        }

        private void DestroyVisual()
        {
            _visualBuilt = false;
            MaritimePorts.InvalidateBlock(this);
            // Tear down port physics without destroying live port transforms. FinishRebuild
            // re-enables the socket triggers; OnDisable/OnRemoved leaves them disabled.
            var portFacings = GetComponentsInChildren<MaritimePortFacing>(true);
            for (int i = 0; i < portFacings.Length; i++)
            {
                if (portFacings[i] == null) continue;
                Collider[] portColliders = portFacings[i].GetComponentsInChildren<Collider>(true);
                for (int c = 0; c < portColliders.Length; c++)
                    if (portColliders[c] != null) portColliders[c].enabled = false;
            }
            _rig?.Dispose();
            _rig = null;
            if (_colliderHolder != null)
            {
                if (Application.isPlaying) Destroy(_colliderHolder);
                else DestroyImmediate(_colliderHolder);
                _colliderHolder = null;
            }
            if (_outputBridge != null)
            {
                if (Application.isPlaying) Destroy(_outputBridge);
                else DestroyImmediate(_outputBridge);
                _outputBridge = null;
            }
        }

        /// <summary>Hides placeholder cube renderers/colliders, grounds the procedural engine
        /// flush on the support surface, and fits tight compound BoxColliders to the real
        /// built sub-assembly mesh bounds.</summary>
        private void RebuildVisualAndCollider()
        {
            DestroyVisual();

            // 1) Disable pre-existing placeholder renderers & colliders from the base prefab,
            // except for service fittings and their manifold hardware.
            var existingRenderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < existingRenderers.Length; i++)
            {
                // Service fittings and their manifold hardware are not placeholder cube art.
                // Keep them alive so a rebuild cannot silently remove the sockets or hoses.
                if (IsServicePortHierarchy(existingRenderers[i].transform)
                    || IsBundleHierarchy(existingRenderers[i].transform)) continue;
                existingRenderers[i].enabled = false;
            }
            var existingColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < existingColliders.Length; i++)
            {
                if (IsServicePortHierarchy(existingColliders[i].transform))
                {
                    // Only the authored socket trigger may remain a physics hit target.
                    existingColliders[i].enabled = existingColliders[i].isTrigger;
                    continue;
                }
                if (IsBundleHierarchy(existingColliders[i].transform)) continue;
                existingColliders[i].enabled = false;
            }

            float cs = EffectiveCellSize;
            float visScale = GridEngineWorks.GetVisualScale(spec.scale);

            // 2) Build exact sculpted EngineWorksMeshBuilder geometry at tier physical scale.
            _rig = EngineWorksMeshBuilder.Build(
                in spec, in _sheet, Running, 0f, transform, gameObject.layer,
                uniformScale: visScale,
                restRootY: 0f,
                deckClearanceY: -cs * 0.48f);

            if (_rig == null || _rig.Root == null)
            {
                FinishRebuild();
                return;
            }

            // 3) Measure true local bounds across all built MeshRenderers and ground flush on deck.
            float minLocalY = float.PositiveInfinity;
            var rigRenderers = _rig.Root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < rigRenderers.Length; i++)
            {
                var mf = rigRenderers[i].GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                Vector3 c = mb.center;
                Vector3 e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = rigRenderers[i].transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                    Vector3 lp = transform.InverseTransformPoint(wp);
                    if (lp.y < minLocalY) minLocalY = lp.y;
                }
            }

            if (float.IsFinite(minLocalY))
            {
                float targetFloorY = -cs * 0.50f;
                Vector3 p = _rig.Root.transform.localPosition;
                p.y += targetFloorY - minLocalY;
                _rig.Root.transform.localPosition = p;
            }

            // 20.0.1: centre the model on its own footprint. A tier with an even width or
            // length (Medium 1x1x2, Large 2x2x3) anchors on a corner cell, so a rig built
            // around the anchor origin sat half a cell to one side and the rear flywheel
            // hub read bottom-left of the output socket instead of dead centre. This shift
            // is in block-local space, so it matches the rotated footprint exactly.
            {
                // Use the canonical offset list, including its even-tier corner-anchor
                // convention. The centre is a translation, not a negated half-size.
                Vector3 centre = GridEngineWorks.GetFootprintCenterOffset(spec.scale) * cs;
                Vector3 p = _rig.Root.transform.localPosition;
                p.x += centre.x;
                p.z += centre.z;
                _rig.Root.transform.localPosition = p;
            }

            BuildOutputBridge(cs);

            // 4) Fit tight compound BoxColliders directly to the real procedural sub-assemblies.
            _colliderHolder = new GameObject(ColliderHolderName) { layer = gameObject.layer };
            _colliderHolder.transform.SetParent(transform, false);
            AddGroupCollider(_rig.Root.transform, excludeNestedGroups: true);
            AddGroupCollider(_rig.OilSumpGroup, false);
            AddGroupCollider(_rig.HeadGroup, false);
            AddGroupCollider(_rig.ShroudGroup, false);
            AddGroupCollider(_rig.IntakeGroup, false);
            AddGroupCollider(_rig.ExhaustGroup, false);
            AddGroupCollider(_rig.CoolingGroup, false);
            AddGroupCollider(_rig.CrankPivot, false);
            AddGroupCollider(_rig.FanPivot, false);

            // Guarantee at least one clickable collider even on unexpected degenerate meshes.
            if (_colliderHolder.GetComponent<Collider>() == null)
            {
                var fb = _colliderHolder.AddComponent<BoxCollider>();
                var fp = GridEngineWorks.GetFootprintSize(spec.scale);
                Vector3 centre = GridEngineWorks.GetFootprintCenterOffset(spec.scale) * cs;
                fb.size = new Vector3(fp.x * cs * 0.85f, fp.y * cs * 0.85f, fp.z * cs * 0.85f);
                fb.center = new Vector3(centre.x, (fp.y - 1) * cs * 0.5f, centre.z);
            }
            FinishRebuild();
        }

        private void FinishRebuild()
        {
            // Re-enable every authored socket trigger after the placeholder sweep. Dynamic
            // ports are recreated by persistence after this method; their own OnEnable does
            // the same idempotent check.
            var facings = GetComponentsInChildren<MaritimePortFacing>(true);
            for (int i = 0; i < facings.Length; i++)
                if (facings[i] != null) facings[i].EnsureSocketCollider();

            _visualBuilt = true;
            PipeSnap.InvalidateSocketCache();
            MaritimePorts.InvalidateBlock(this);
            // No diagnostic here: FinishRebuild also ran from the old OnEnable path on
            // ghosts and half-registered clones. The [EnginePipe] line fires from the
            // post-register / post-restore / pipe-change barriers instead.
            if (Grid != null) ManifoldBundles.NotifyBlockChanged(this);
        }

        private bool IsServicePortHierarchy(Transform node)
        {
            for (Transform current = node; current != null && current != transform; current = current.parent)
            {
                if (current.GetComponent<MaritimePortFacing>() != null) return true;
                string name = current.name;
                if (HasPortPrefix(name, MaritimePorts.LiquidPrefixes)
                    || HasPortPrefix(name, MaritimePorts.GasPrefixes)
                    || HasPortPrefix(name, MaritimePorts.ItemPrefixes)) return true;
            }
            return false;
        }

        private bool IsBundleHierarchy(Transform node)
        {
            for (Transform current = node; current != null && current != transform; current = current.parent)
                if (current.name == "__ManifoldBundles") return true;
            return false;
        }

        private static bool HasPortPrefix(string name, string[] prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Length; i++)
                if (name.StartsWith(prefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// The crankshaft hub rides above the deck row that a one-cell shaft occupies, so a
        /// shaft bolted to the rear face met the flywheel at its upper edge. This builds a
        /// compact stepped drop collar in block-local space from the shaft row up to the
        /// measured crank height - both endpoints are read from the rig, never assumed, so
        /// it lands on the six-bolt hub on every tier. Built once, disposed with the block.
        /// </summary>
        private void BuildOutputBridge(float cs)
        {
            if (_rig == null || _rig.Root == null || _rig.CrankPivot == null) return;
            if (_outputBridge != null) return;

            var source = _rig.Root.GetComponentInChildren<MeshRenderer>(true);
            if (source == null || source.sharedMaterial == null) return;

            var fp = GridEngineWorks.GetFootprintSize(spec.scale);
            float centreZ = GridEngineWorks.GetFootprintCenterOffset(spec.scale).z * cs;
            float rearZ = centreZ + fp.z * 0.5f * cs;
            float crankY = transform.InverseTransformPoint(_rig.CrankPivot.position).y;

            var holder = new GameObject("OutputBridge") { layer = gameObject.layer };
            _outputBridge = holder;
            holder.transform.SetParent(transform, false);
            holder.transform.localPosition = new Vector3(0f, 0f, rearZ);

            Material mat = source.sharedMaterial;

            // Vertical link between the shaft row and the hub centreline.
            if (Mathf.Abs(crankY) > cs * 0.08f)
            {
                var link = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                link.name = "BridgeLink";
                link.layer = gameObject.layer;
                StripCollider(link);
                link.transform.SetParent(holder.transform, false);
                link.transform.localPosition = new Vector3(0f, crankY * 0.5f, 0f);
                link.transform.localScale = new Vector3(cs * 0.24f, Mathf.Abs(crankY) * 0.5f, cs * 0.24f);
                var lr = link.GetComponent<MeshRenderer>();
                if (lr != null) lr.sharedMaterial = mat;
            }

            // Flange where the shaft mates, and a machined cap at the hub.
            MakeBridgeFlange(holder.transform, mat, cs * 0.21f, cs * 0.07f, 0f, cs);
            MakeBridgeFlange(holder.transform, mat, cs * 0.17f, cs * 0.06f, crankY, cs);
        }

        private void MakeBridgeFlange(Transform parent, Material mat, float radius, float halfLength,
            float y, float cs)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "BridgeFlange";
            go.layer = gameObject.layer;
            StripCollider(go);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, y, 0f);
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            go.transform.localScale = new Vector3(radius * 2f, halfLength, radius * 2f);
            var r = go.GetComponent<MeshRenderer>();
            if (r != null) r.sharedMaterial = mat;
        }

        private static void StripCollider(GameObject go)
        {
            var col = go.GetComponent<Collider>();
            if (col != null) { col.enabled = false; Destroy(col); }
        }

        private void AddGroupCollider(Transform group, bool excludeNestedGroups)
        {
            if (group == null || _colliderHolder == null) return;
            bool hasAny = false;
            Vector3 mn = Vector3.zero, mx = Vector3.zero;
            var mfs = group.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < mfs.Length; i++)
            {
                var mf = mfs[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (excludeNestedGroups && IsUnderSubGroup(mf.transform)) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                Bounds mb = mf.sharedMesh.bounds;
                Vector3 c = mb.center;
                Vector3 e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = mf.transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                    Vector3 lp = transform.InverseTransformPoint(wp);
                    if (!hasAny) { mn = mx = lp; hasAny = true; }
                    else { mn = Vector3.Min(mn, lp); mx = Vector3.Max(mx, lp); }
                }
            }
            if (!hasAny) return;
            Vector3 boxSize = mx - mn;
            if (boxSize.x < 0.04f && boxSize.y < 0.04f && boxSize.z < 0.04f) return;
            var col = _colliderHolder.AddComponent<BoxCollider>();
            col.center = (mn + mx) * 0.5f;
            col.size = new Vector3(Mathf.Max(0.08f, boxSize.x), Mathf.Max(0.08f, boxSize.y), Mathf.Max(0.08f, boxSize.z));
        }

        private bool IsUnderSubGroup(Transform t)
        {
            while (t != null && t != _rig.Root.transform)
            {
                if (t == _rig.OilSumpGroup || t == _rig.HeadGroup || t == _rig.ShroudGroup
                    || t == _rig.IntakeGroup || t == _rig.ExhaustGroup || t == _rig.CoolingGroup
                    || t == _rig.GuideGroup || t == _rig.CrankPivot || t == _rig.FanPivot)
                    return true;
                t = t.parent;
            }
            return false;
        }

        private void FixedUpdate()
        {
            _tickAccum += Time.fixedDeltaTime;
            if (_tickAccum < TickInterval) return;
            float dt = _tickAccum;
            _tickAccum = 0f;

            _airAccum += dt;
            if (_airAccum >= AirRefreshInterval)
            {
                _airAccum = 0f;
                RefreshAir();
                RecomputeSheet();
                _gridFuelAvailL = SampleGridFuelL(spec.fuel);
                _statusDirty = true;
                if (_rig != null)
                {
                    float heatRatio = EffectiveCoolingKw > 1f ? _sheet.heatRejectionKw / EffectiveCoolingKw : 1f;
                    _rig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, Running, dt);
                }
            }

            // Host-authoritative internal tank refill from connected GridLiquidNetwork / same-grid tanks.
            if (NetworkSession.Mode != SessionMode.Client && Grid != null)
            {
                float fuelSpace = FuelBufferCapacityL - _fuelBufferL;
                if (fuelSpace > 0.05f)
                {
                    float wantRefill = Mathf.Min(fuelSpace, Mathf.Max(12f, _sheet.fuelBurnLps * 6f) * dt);
                    float got = DrawFuelFromGrid(spec.fuel, wantRefill);
                    if (got > 0f) _fuelBufferL += got;
                }
            }

            // 19.0.5 — the cooling loop is a real circuit, not a free spec number. It draws
            // the tier's own liquid (Water for an open loop, Marine Engine Coolant for a
            // sealed one), consumes it against rejected heat, and a dry loop collapses the
            // available cooling so the casing climbs into the derate band and trips.
            float coolantWantLps = Running
                ? GridEngineWorks.CoolantConsumptionLps(in spec, in _sheet, CoolantHot01)
                : 0f;
            _liveCoolantLps = coolantWantLps;

            if (NetworkSession.Mode != SessionMode.Client && Grid != null)
            {
                if (GridEngineWorks.TryGetCoolantLiquid(spec.cooling, out var coolantLiquid))
                {
                    if (coolantWantLps > 0f)
                        _coolantBufferL -= Mathf.Min(_coolantBufferL, coolantWantLps * dt);

                    // Open loop makes up its throughput; a sealed charge only tops itself up
                    // when it has fallen below full, so a healthy loop costs almost nothing.
                    float topUpLps = spec.cooling == EngineCooling.ClosedLoop
                        ? (CoolantBufferFill01 < 0.95f ? Mathf.Max(0.5f, coolantWantLps * 3f) : 0f)
                        : Mathf.Max(0.5f, coolantWantLps * 2.5f);
                    float space = CoolantBufferCapacityL - _coolantBufferL;
                    if (topUpLps > 0f && space > 0.02f)
                        _coolantBufferL += DrawFuelFromGrid(coolantLiquid, Mathf.Min(space, topUpLps * dt));
                    _coolantBufferL = Mathf.Clamp(_coolantBufferL, 0f, CoolantBufferCapacityL);
                }
            }

            // 21.5.0 — combustion response. The engine comes up on load at its fuel's own
            // rate; the shaft sees it because the node limits below are the ramped figures,
            // and the block heats at it because the rejected heat is the ramped heat.
            float spoolTarget = Running ? 1f : 0f;
            float spoolSeconds = Mathf.Max(0.2f, SpoolSecondsBase
                / Mathf.Max(0.2f, GridEngineWorks.GetFuelResponseFactor(spec.fuel)));

            // 21.7.0 — a cold residual fuel does not stop the engine, it slows it down. The
            // supply cap is what the tank actually delivers, so the demand is trimmed to it:
            // the shaft gives what the fuel can support, the spool is sluggish, and a cold
            // tank reads as a heavy, lazy main instead of a dead one.
            float supplyCap01 = Mathf.Clamp(_pipedFuelCap01, 0.05f, 1f);
            spoolSeconds /= Mathf.Lerp(0.60f, 1f, supplyCap01);
            spoolSeconds = Mathf.Max(0.2f, spoolSeconds);
            _spool01 = Mathf.MoveTowards(_spool01, spoolTarget, dt / spoolSeconds);

            // A residual fuel is the only thing that cares about a warm hull, and the casing
            // it sits against is the only heat source it needs: the same throttled step the
            // grid's thermal solve calls, driven here so a tank in an engine bay warms even on
            // a hull with no thermal system authored on it.
            if (spec.fuel.RequiresHeating())
            {
                for (int i = 0; i < _pipedFuelTanks.Count; i++)
                {
                    var tank = _pipedFuelTanks[i];
                    if (tank != null) tank.StepFluidTemperature(dt, AmbientTemperatureC, _casingTempC);
                }
            }

            if (_running && Enabled && _sheet.CanRun)
            {
                float burnLps = _sheet.fuelBurnLps * _spool01 * supplyCap01;
                if (NetworkSession.Mode != SessionMode.Client)
                {
                    float wantL = Mathf.Max(0.0005f, burnLps) * dt;
                    float take = Mathf.Min(_fuelBufferL, wantL);
                    _fuelBufferL -= take;
                    if (take < wantL)
                        take += DrawFuelFromGrid(spec.fuel, wantL - take);

                    if (take + 0.00001f < wantL)
                    {
                        _outOfFuel = true;
                        _running = false;
                        _liveFuelLps = 0f;
                        _currentTorque = 0f;
                        _currentRpm = 0f;
                        _gridFuelAvailL = SampleGridFuelL(spec.fuel);
                        _statusDirty = true;
                    }
                    else
                    {
                        _outOfFuel = false;
                        _liveFuelLps = burnLps;
                        // What the fuel can support, not what the nameplate promises.
                        _currentTorque = _sheet.actualTorqueNm * supplyCap01;
                        _currentRpm = _sheet.peakRpm * Mathf.Lerp(0.62f, 1f, supplyCap01);
                    }
                }
                else
                {
                    _liveFuelLps = burnLps;
                    _currentTorque = _sheet.actualTorqueNm;
                    _currentRpm = _sheet.peakRpm;
                }
            }
            else
            {
                _liveFuelLps = 0f;
                _currentTorque = 0f;
                _currentRpm = 0f;
            }

            StepThermal(dt);

            // 20.0.0: rotation is cosmetic, so it no longer happens on this 0.2 s
            // simulation tick - see Update(), which spins the rig at true speed on
            // the render frame. Nothing here moved into Update(): fuel, coolant,
            // heat and torque all still step on this accumulator.

            float waste = Running ? _sheet.heatRejectionKw : 0f;
            if (Mathf.Abs(waste - _lastWasteReported) > 0.25f)
            {
                ThermalService.ReportWasteHeat(this, waste);
                _lastWasteReported = waste;
            }
        }

        /// <summary>
        /// 19.0.5 — the casing has a real temperature: net rejected heat raises it, the
        /// loop's *available* cooling (not its spec capability) removes it, output derates
        /// from the knock band, and a sustained trip shuts the engine down until it has
        /// cooled under <see cref="RecoverTemperatureC"/>. Runs on the 0.2 s accumulator.
        /// </summary>
        /// <summary>
        /// Cosmetic spin only. The flywheel, crank, fans and pulleys ease toward the
        /// live RPM every rendered frame, so an engine at 1444 RPM reads fast and
        /// alive instead of stepping five times a second. One transform write per
        /// moving part, no allocations, and it costs nothing at all at rest.
        /// </summary>
        private void Update()
        {
            if (_rig == null) return;
            _rig.StepAnimation(Time.deltaTime, _currentRpm, Running);
        }

        private void StepThermal(float dt)
        {
            bool needsCoolant = HasCoolantTank;
            _coolantStarved = needsCoolant && CoolantBufferFill01 <= 0.01f && _gridCoolantAvailL <= 0.01f;
            GridEngineWorks.ApplyCoolingState(ref _sheet, in spec, CoolantBufferFill01, _casingTempC);

            if (!Running)
            {
                _overheatSeconds = 0f;
                if (_casingTempC > AmbientTemperatureC)
                    _casingTempC = Mathf.MoveTowards(_casingTempC, AmbientTemperatureC, CoolDownKps * dt);
                if (_thermalTrip && _casingTempC <= RecoverTemperatureC)
                {
                    _thermalTrip = false;
                    _startRefusal = "";
                    _statusDirty = true;
                }
                return;
            }

            // Thermal inertia is the engine's own mass: a massive block heats slowly, a
            // small one climbs quickly, and neither figure is a per-tier magic number.
            // 21.7.0 — the tier's inertia term rides on the same mass figure: a Large or
            // Massive casing holds its heat through a load swing instead of chasing it.
            float capacityKjPerK = Mathf.Max(40f,
                _sheet.massKg * CasingHeatCapacityKjPerKgK * Mathf.Max(1f, _sheet.thermalInertiaMul));
            float netKw = _sheet.heatRejectionKw * _spool01 - _sheet.coolingAvailKw;
            float kps = Mathf.Clamp(netKw / capacityKjPerK * ThermalTimeCompression, -MaxCasingRateKps, MaxCasingRateKps);
            _casingTempC = Mathf.Clamp(_casingTempC + kps * dt, AmbientTemperatureC, MaxTemperatureC);

            if (_casingTempC < CriticalTemperatureC)
            {
                _overheatSeconds = 0f;
                return;
            }
            _overheatSeconds += dt;
            if (_overheatSeconds < TripDelaySeconds) return;

            _thermalTrip = true;
            _running = false;
            _overheatSeconds = 0f;
            _liveFuelLps = 0f;
            _liveCoolantLps = 0f;
            _currentTorque = 0f;
            _currentRpm = 0f;
            _startRefusal = $"THERMAL TRIP · {GridEngineWorks.Fmt(_casingTempC, "0")}°C — cooling down";
            _statusDirty = true;
        }

        // ── Maritime propulsion contract ─────────────────────────────────────

        public override void PopulateMaritimeNode(ref MechanicalNode node)
        {
            node.MaxTorque = _sheet.actualTorqueNm;
            node.MaxRPM = _sheet.peakRpm;
            node.Mass = TotalMass;
            if (spec.scale >= EngineScale.Large)
                node.Flags |= MechanicalFlags.GiantDiesel;
        }

        public override void RefreshMaritimeNode(ref MechanicalNode node, float throttle)
        {
            float active01 = Running ? Mathf.Clamp01(Mathf.Abs(throttle) > 0.01f ? Mathf.Abs(throttle) : 1f) : 0f;
            // The bus sees what the engine is making now, not what it could make on a bench:
            // a heavy fuel reaches its rated torque a couple of seconds later than a light one.
            node.MaxTorque = _sheet.actualTorqueNm * _spool01;
            node.MaxRPM = Mathf.Max(0f, _sheet.peakRpm * (0.35f + 0.65f * _spool01));
            node.FuelAvailable01 = active01;
            node.PowerCommand01 = active01;
            node.Mass = TotalMass;
        }

        public override void ApplyResults(in MechanicalNode node)
        {
            if (Running)
            {
                _currentTorque = node.ShaftTorque > 0.1f ? node.ShaftTorque : _sheet.actualTorqueNm;
                _currentRpm = node.ShaftRpm > 0.1f ? node.ShaftRpm : _sheet.peakRpm;
            }
            else
            {
                _currentTorque = 0f;
                _currentRpm = 0f;
            }
        }

        // ── Liquid fuel network + same-grid tank helpers ─────────────────────

        public void CollectMatchingFuelTanks(List<GridLiquidTank> dst)
        {
            dst.Clear();
            if (Grid == null) return;
            foreach (var b in Grid.AllBlocks)
            {
                if (b is GridLiquidTank tank && tank.liquidType == spec.fuel)
                    dst.Add(tank);
            }
        }

        /// <summary>
        /// 19.0.6 - availability is PIPE-ONLY. There is no grid-wide fallback: a tank that is
        /// not plumbed to this engine through the shared liquid network contributes nothing,
        /// so a hull full of spare tanks can no longer feed an engine wirelessly.
        /// </summary>
        public float SampleGridFuelL(LiquidType liquid)
        {
            if (Grid == null) return 0f;
            var net = GridLiquidNetwork.Instance;
            if (net == null || !net.HasPipes(Grid)) return 0f;
            return net.AvailableLiquidFor(this, liquid);
        }

        private float DrawFuelFromGrid(LiquidType liquid, float litres)
        {
            if (Grid == null || litres <= 0f) return 0f;
            var net = GridLiquidNetwork.Instance;
            if (net == null || !net.HasPipes(Grid)) return 0f;
            return net.DrawLiquidFor(this, liquid, litres);
        }

        /// <summary>Post-restore barrier: all blocks, shapes, rotations and variable ports are
        /// present before any cached piped-tank list is recomputed.</summary>
        internal static void RefreshRestoredPlumbing()
        {
            // The caller owns the restore scope. Do not release it here: nested restore
            // attempts must leave any outer suspension active until their own barrier.
            if (s_restoreSuspended) return;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                GridCustomEngine engine = Active[i];
                if (engine == null) continue;
                engine.RecomputeSheet();
#if UNITY_EDITOR
                engine.LogEnginePipeEvent("post-restore");
#endif
            }
        }

        /// <summary>Re-answer cached engine plumbing after an event-driven topology edit.</summary>
        internal static void NotifyPlumbingTopologyChanged()
        {
            if (s_restoreSuspended) return;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                if (Active[i] == null) continue;
                Active[i].RecomputeSheet();
#if UNITY_EDITOR
                Active[i].LogEnginePipeEvent("pipe-change");
#endif
            }
        }

        /// <summary>Positioned form limits the refresh to engines whose footprint can reach the edit.</summary>
        internal static void NotifyPlumbingTopologyChanged(Vector3 position, float radius)
        {
            if (s_restoreSuspended) return;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                GridCustomEngine engine = Active[i];
                if (engine == null) continue;
                if (radius > 0f)
                {
                    Vector3Int fp = GridEngineWorks.GetFootprintSize(engine.Scale);
                    Vector3 centre = engine.transform.TransformPoint(
                        GridEngineWorks.GetFootprintCenterOffset(engine.Scale) * engine.EffectiveCellSize);
                    float footprintRadius = Mathf.Sqrt(fp.x * fp.x + fp.y * fp.y + fp.z * fp.z)
                        * engine.EffectiveCellSize * 0.5f;
                    float reach = radius + footprintRadius;
                    if ((centre - position).sqrMagnitude > reach * reach) continue;
                }
                engine.RecomputeSheet();
#if UNITY_EDITOR
                engine.LogEnginePipeEvent("pipe-change");
#endif
            }
        }

        /// <summary>
        /// 19.0.6 - one throttled plumbing refresh (1 s, alongside the air sample) fills the
        /// piped tank lists the panels draw and counts the matching tanks that are NOT plumbed,
        /// so the UI can say why a tank on the hull is being ignored. No per-frame scan.
        /// </summary>
        private void RefreshPlumbing()
        {
            // OnEnable/OnPlaced can run while a save is still being assembled. Keep the
            // previous cache (or an empty new-engine cache) until the post-restore barrier.
            if (s_restoreSuspended) return;
            _pipedFuelTanks.Clear();
            _pipedCoolantTanks.Clear();
            _unpipedFuelTanks = 0;
            _unpipedCoolantTanks = 0;
            // One cap for the whole fuel line, reset here so an engine with no piped supply
            // (or no grid at all) is never left throttled by a tank it no longer has.
            _pipedFuelCap01 = 1f;
            if (Grid == null) return;

            var net = GridLiquidNetwork.Instance;
            bool hasPipes = net != null && net.HasPipes(Grid);
            if (hasPipes)
            {
                net.CollectConnectedTanks(this, spec.fuel, _pipedFuelTanks);
                if (HasCoolantTank) net.CollectConnectedTanks(this, CoolantLiquid, _pipedCoolantTanks);
            }

            // 21.7.0 — one cap for the whole fuel line: the warmest piped tank decides, so a
            // single heated tank saves a hull whose second one is still cold. No piped tank at
            // all means the engine is running on its own internal buffer, which is already
            // warm, and nothing is throttled.
            if (spec.fuel.RequiresHeating() && _pipedFuelTanks.Count > 0)
            {
                float best = 0f;
                for (int i = 0; i < _pipedFuelTanks.Count; i++)
                {
                    var tank = _pipedFuelTanks[i];
                    if (tank == null) continue;
                    float cap = tank.FlowCap01;
                    if (cap > best) best = cap;
                }
                _pipedFuelCap01 = Mathf.Clamp(best, 0f, 1f);
            }

            // Count matching tanks on the hull that are not in the piped set, without allocating.
            LiquidType coolant = CoolantLiquid;
            foreach (var b in Grid.AllBlocks)
            {
                if (b is not GridLiquidTank tank) continue;
                if (tank.liquidType == spec.fuel && !_pipedFuelTanks.Contains(tank)) _unpipedFuelTanks++;
                else if (HasCoolantTank && tank.liquidType == coolant
                    && !_pipedCoolantTanks.Contains(tank)) _unpipedCoolantTanks++;
            }
        }

        public void RefreshAir()
        {
            if (Grid != null)
            {
                _lastAir = CombustionAirRules.Resolve(
                    this,
                    airIndependent: false,
                    pipeConnected: false,
                    pipeCanFeed: false,
                    bufferHasOxygen: false,
                    allowFallback: spec.allowAirFallback);
                return;
            }
            var siteAir = PressureRules.SampleAmbient(transform.position);
            if (siteAir.IsOxygenBearing && siteAir.PressureAtm > 0.05f)
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, Mathf.Clamp01(siteAir.PressureAtm));
            else
                _lastAir = CombustionAir.Fail();
        }

        public void RecomputeSheet()
        {
            _sheet = GridEngineWorks.Evaluate(in spec, in _lastAir);
            _gridFuelAvailL = SampleGridFuelL(spec.fuel);
            _gridCoolantAvailL = HasCoolantTank ? SampleGridFuelL(CoolantLiquid) : 0f;
            RefreshPlumbing();
            GridEngineWorks.ApplyCoolingState(ref _sheet, in spec, CoolantBufferFill01, _casingTempC);
            _coolantStarved = HasCoolantTank && CoolantBufferFill01 <= 0.01f && _gridCoolantAvailL <= 0.01f;
            if (FuelAvailableL > 0.05f) _outOfFuel = false;
            _statusDirty = true;
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string scaleLbl = GridEngineWorks.GetScaleLabel(spec.scale);
            string layout = GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders);

            // 19.0.5 — cooling is a state, not a footnote: the HUD says which one it is.
            _coolingState = _thermalTrip ? $"TRIPPED · {GridEngineWorks.Fmt(_casingTempC, "0")}°C"
                : _coolantStarved ? $"NO COOLANT · needs {CoolantLabel}"
                : _casingTempC >= CriticalTemperatureC ? $"OVERHEAT · {GridEngineWorks.Fmt(_casingTempC, "0")}°C"
                : _casingTempC >= KnockingTemperatureC ? $"DERATED {GridEngineWorks.Fmt(PowerDerate01 * 100f, "0")}% · {GridEngineWorks.Fmt(_casingTempC, "0")}°C"
                : $"COOLING OK · {GridEngineWorks.Fmt(_casingTempC, "0")}°C";

            string state = !_sheet.IsMechanicallyValid ? "FAULT"
                : _thermalTrip ? "THERMAL TRIP"
                : _outOfFuel ? "OUT OF FUEL"
                : _sheet.airStarved ? "NO AIR"
                : Running ? $"RUNNING · {GridEngineWorks.Fmt(_sheet.actualPowerKw, "0")} kW · {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m"
                : _startRefusal.Length > 0 ? _startRefusal
                : "STANDBY";
            _statusLine = $"{scaleLbl} {layout} · {spec.fuel.DisplayName()} · {GridEngineWorks.Fmt(_sheet.actualTorqueNm, "0")} N·m · {state} · {_coolingState}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, string savedInstanceId, bool running, bool outOfFuel,
            float fuelBufferL = 0f, float coolantBufferL = 0f,
            float casingTempC = AmbientTemperatureC, bool thermalTrip = false)
        {
            spec = savedSpec;
            instanceId = string.IsNullOrEmpty(savedInstanceId) ? Guid.NewGuid().ToString("N") : savedInstanceId;
            _fuelBufferL = Mathf.Clamp(fuelBufferL, 0f, FuelBufferCapacityL);
            _coolantBufferL = Mathf.Clamp(coolantBufferL, 0f, CoolantBufferCapacityL);
            _casingTempC = Mathf.Clamp(casingTempC, AmbientTemperatureC, MaxTemperatureC);
            _thermalTrip = thermalTrip;
            _overheatSeconds = 0f;
            _outOfFuel = outOfFuel;
            _running = running && !outOfFuel && !thermalTrip;
            RefreshAir();
            RecomputeSheet();
            _lifecycleReady = true;
            if (!Active.Contains(this)) Active.Add(this);
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            RebuildVisualAndCollider();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }
    }
}
