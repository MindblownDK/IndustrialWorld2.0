// Assets/Scripts/VoxelEngine/Maritime/GridCustomEngine.cs
//
// Custom Engine Assembly item payload + live placed engine block (19.0.0).
// - Carried in ItemStack.payload across inventory, drops, cargo, storage,
//   save/load (WorldStatePersistence), GridBuilder placement, and dismantling.
// - Spawns the exact EngineWorksMeshBuilder mesh at EngineScale's physical
//   size with matching multi-block GridEntity footprint and BoxCollider.
// - Dual output contract:
//     1) Propulsion: MaritimeBlockBase / MechanicalNodeType.Engine (torque + RPM)
//     2) Electricity: GridBlock.PowerOutput in watts (actualPowerKw * 1000f)
// - Live host-authoritative fractionation LiquidType fuel burn on a 0.2 s
//   FixedUpdate() accumulator (stops cleanly with OUT OF FUEL when dry).
// - Zero Update() loops; zero per-frame allocations.

using System;
using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Networking;
using VoxelEngine.Persistence;
using VoxelEngine.Pressure;
using VoxelEngine.Thermal;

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
        public const float AmbientTemperatureC = 25f;
        public const float KnockingTemperatureC = 90f;
        public const float CriticalTemperatureC = 100f;
        public const float RecoverTemperatureC = 80f;
        public const float MaxTemperatureC = 130f;
        public const float EfficiencyChipDryHeatRate = 5.2f;
        public const float RadiatorWaterDrawPerModule = 2f;

        public static readonly List<GridCustomEngine> Active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry() => Active.Clear();

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;

        public override MechanicalNodeType NodeType => MechanicalNodeType.Engine;

        [Header("Custom Engine Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;
        public string instanceId = "";

        [SerializeField] private bool _running = true;
        [SerializeField] private bool _outOfFuel;

        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private EngineWorksRig _rig;
        private float _tickAccum;
        private float _airAccum;
        private float _fuelAvailL;
        private float _liveFuelLps;
        private float _lastWasteReported = -1f;
        private float _currentTorque;
        private float _currentRpm;
        private bool _returnedOnDismantle;
        private bool _statusDirty = true;
        private string _statusLine = "CUSTOM ENGINE";

        public EngineWorksSpec Spec => spec;
        public EngineScale Scale => spec.scale;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public bool OutOfFuel => _outOfFuel;
        public float FuelAvailableL => _fuelAvailL;
        public float LiveFuelBurnLps => _liveFuelLps;
        public float CurrentTorque => _currentTorque;
        public float CurrentRPM => _currentRpm;
        public bool Running => _running && Enabled && _sheet.CanRun && !_outOfFuel;

        // Dual output contract: electrical watts + maritime mechanical torque/RPM
        public override float PowerOutput => Running ? _sheet.actualPowerKw * 1000f : 0f;
        public override float ContentMass => Mathf.Max(0f, _sheet.massKg - BlockMass);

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
                   $"Fuel: {spec.fuel.DisplayName()} ({GridEngineWorks.Fmt(_fuelAvailL, "0.#")} L)\n" +
                   $"Burn: {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m\n" +
                   $"Out: {GridEngineWorks.Fmt(Running ? _sheet.actualPowerKw : 0f, "0")} kW · {GridEngineWorks.Fmt(_currentTorque, "0")} N·m\n" +
                   $"State: {(Running ? "RUNNING" : _outOfFuel ? "OUT OF FUEL" : _sheet.airStarved ? "NO AIR" : "STANDBY")}";
        }

        public void ApplyPayload(CustomEnginePayload payload)
        {
            if (payload == null) return;
            spec = payload.spec;
            instanceId = string.IsNullOrEmpty(payload.instanceId) ? Guid.NewGuid().ToString("N") : payload.instanceId;
            _outOfFuel = false;
            _returnedOnDismantle = false;
            RefreshAir();
            RecomputeSheet();
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            RebuildVisualAndCollider();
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

        public void SetRunning(bool on)
        {
            if (!on)
            {
                _running = false;
                _liveFuelLps = 0f;
                _currentTorque = 0f;
                _currentRpm = 0f;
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
            if (!_sheet.CanRun) return;
            _fuelAvailL = SampleAvailableFuelL(spec.fuel);
            if (_fuelAvailL < 0.01f)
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
            if (!Active.Contains(this)) Active.Add(this);
            RefreshAir();
            RecomputeSheet();
            RebuildVisualAndCollider();
        }

        private void OnDisable()
        {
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
            RefreshAir();
            RecomputeSheet();
            if (string.IsNullOrEmpty(instanceId)) instanceId = Guid.NewGuid().ToString("N");
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            RebuildVisualAndCollider();
            _statusDirty = true;
        }

        public override void OnRemoved()
        {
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
            _rig?.Dispose();
            _rig = null;
        }

        private void RebuildVisualAndCollider()
        {
            DestroyVisual();
            float cs = EffectiveCellSize;
            float visScale = GridEngineWorks.GetVisualScale(spec.scale);
            var fp = GridEngineWorks.GetFootprintSize(spec.scale);

            // Scale box collider to match the real multi-block grid footprint.
            var col = GetComponent<BoxCollider>();
            if (col == null) col = gameObject.AddComponent<BoxCollider>();
            col.size = new Vector3(fp.x * cs * 0.96f, fp.y * cs * 0.96f, fp.z * cs * 0.96f);
            col.center = new Vector3(0f, (fp.y - 1) * cs * 0.5f, 0f);

            // Spawn the exact EngineWorksMeshBuilder geometry scaled to tier dimensions.
            _rig = EngineWorksMeshBuilder.Build(
                in spec, in _sheet, Running, 0f, transform, gameObject.layer,
                uniformScale: visScale,
                restRootY: 0f,
                deckClearanceY: -cs * 0.48f);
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
                _fuelAvailL = SampleAvailableFuelL(spec.fuel);
                _statusDirty = true;
                if (_rig != null)
                {
                    float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                    _rig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, Running, dt);
                }
            }

            if (_running && Enabled && _sheet.CanRun)
            {
                float burnLps = _sheet.fuelBurnLps;
                if (NetworkSession.Mode != SessionMode.Client)
                {
                    float wantL = Mathf.Max(0.0005f, burnLps) * dt;
                    float drawn = DrawFuelFromGrid(spec.fuel, wantL);
                    if (drawn + 0.00001f < wantL)
                    {
                        _outOfFuel = true;
                        _running = false;
                        _liveFuelLps = 0f;
                        _currentTorque = 0f;
                        _currentRpm = 0f;
                        _fuelAvailL = SampleAvailableFuelL(spec.fuel);
                        _statusDirty = true;
                    }
                    else
                    {
                        _outOfFuel = false;
                        _liveFuelLps = burnLps;
                        _currentTorque = _sheet.actualTorqueNm;
                        _currentRpm = _sheet.peakRpm;
                        _fuelAvailL = Mathf.Max(0f, _fuelAvailL - drawn);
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

            if (_rig != null && Running)
                _rig.StepAnimation(dt, _sheet.peakRpm, true);

            float waste = Running ? _sheet.heatRejectionKw : 0f;
            if (Mathf.Abs(waste - _lastWasteReported) > 0.25f)
            {
                ThermalService.ReportWasteHeat(this, waste);
                _lastWasteReported = waste;
            }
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
            node.MaxTorque = _sheet.actualTorqueNm;
            node.MaxRPM = _sheet.peakRpm;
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

        public float SampleAvailableFuelL(LiquidType fuel)
        {
            if (Grid == null) return 0f;
            float piped = 0f;
            if (GridLiquidNetwork.Instance != null && GridLiquidNetwork.Instance.HasPipes(Grid))
                piped = GridLiquidNetwork.Instance.AvailableLiquidFor(this, fuel);
            float sameGrid = 0f;
            foreach (var b in Grid.AllBlocks)
            {
                if (b is GridLiquidTank tank && tank.liquidType == fuel && tank.stored > 0.001f)
                    sameGrid += tank.stored;
            }
            return Mathf.Max(piped, sameGrid);
        }

        private float DrawFuelFromGrid(LiquidType fuel, float litres)
        {
            if (Grid == null || litres <= 0f) return 0f;
            float drawn = 0f;
            if (GridLiquidNetwork.Instance != null && GridLiquidNetwork.Instance.HasPipes(Grid))
                drawn = GridLiquidNetwork.Instance.DrawLiquidFor(this, fuel, litres);
            if (drawn < litres)
            {
                foreach (var b in Grid.AllBlocks)
                {
                    if (drawn >= litres) break;
                    if (b is GridLiquidTank tank && tank.liquidType == fuel && tank.stored > 0f)
                        drawn += tank.Remove(litres - drawn);
                }
            }
            return drawn;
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
            _fuelAvailL = SampleAvailableFuelL(spec.fuel);
            if (_fuelAvailL > 0.05f) _outOfFuel = false;
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string scaleLbl = GridEngineWorks.GetScaleLabel(spec.scale);
            string layout = GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders);
            string state = !_sheet.IsMechanicallyValid ? "FAULT"
                : _outOfFuel ? "OUT OF FUEL"
                : _sheet.airStarved ? "NO AIR"
                : Running ? $"RUNNING · {GridEngineWorks.Fmt(_sheet.actualPowerKw, "0")} kW · {GridEngineWorks.Fmt(_liveFuelLps * 60f, "0.0")} L/m"
                : "STANDBY";
            _statusLine = $"{scaleLbl} {layout} · {spec.fuel.DisplayName()} · {GridEngineWorks.Fmt(_sheet.actualTorqueNm, "0")} N·m · {state}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, string savedInstanceId, bool running, bool outOfFuel)
        {
            spec = savedSpec;
            instanceId = string.IsNullOrEmpty(savedInstanceId) ? Guid.NewGuid().ToString("N") : savedInstanceId;
            _outOfFuel = outOfFuel;
            _running = running && !outOfFuel;
            RefreshAir();
            RecomputeSheet();
            blockName = GridEngineWorks.BuildDisplayName(in spec, in _sheet);
            BlockMass = Mathf.Max(100f, _sheet.massKg);
            RebuildVisualAndCollider();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }
    }
}
