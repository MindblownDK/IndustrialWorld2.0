// Assets/Scripts/VoxelEngine/Maritime/GridEngineWorks.cs
//
// Engine Works custom engine builder block (18.49.0).
// - Real Bill of Materials using ONLY existing repo ItemDefinitions (item_steelplate,
//   iron_plate, iron_gear, copper_wire, item_circuit with canonical fallbacks).
// - Atomic consumption across player inventory + same-grid IGridItemStore containers,
//   net-delta rebuilds against saved _paidSpec (refunding surplus), and one-shot
//   dismantle/OnRemoved refunds with zero duplication exploits.
// - Live fractionation LiquidType fuel burn via GridLiquidNetwork / same-grid
//   GridLiquidTank on the existing 0.2 s FixedUpdate accumulator (stops cleanly with
//   OUT OF FUEL when empty) and delivers real watts via GridBlock.PowerOutput.
// - Zero Update() loops; zero per-frame allocations; clean Dispose() on teardown.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Networking;
using VoxelEngine.Persistence;
using VoxelEngine.Pressure;
using VoxelEngine.Thermal;
using VoxelEngine.UI;

namespace VoxelEngine.Maritime
{
    public enum EngineConfiguration : byte
    {
        Inline  = 0,
        V       = 1,
        W       = 2,
        Radial  = 3,
        Boxer   = 4,
        Opposed = 5,
        Turbine = 6,
    }

    public enum EngineBoreStroke : byte
    {
        Square     = 0,
        Overbore   = 1,
        Oversquare = 2,
    }

    public enum EngineCooling : byte
    {
        Air        = 0,
        RawWater   = 1,
        ClosedLoop = 2,
    }

    public enum EnginePreviewEnv : byte
    {
        Site   = 0,
        OneAtm = 1,
        Vacuum = 2,
    }

    [Serializable]
    public struct EngineWorksSpec
    {
        public EngineConfiguration config;
        public int cylinders;
        public EngineBoreStroke boreStroke;
        public float intakeLitres;
        public LiquidType fuel;
        public float compressionRatio;
        public EngineCooling cooling;
        public bool allowAirFallback;

        public static EngineWorksSpec Default => new()
        {
            config = EngineConfiguration.Inline,
            cylinders = 4,
            boreStroke = EngineBoreStroke.Square,
            intakeLitres = 3.0f,
            fuel = LiquidType.Diesel,
            compressionRatio = 16.0f,
            cooling = EngineCooling.RawWater,
            allowAirFallback = true,
        };

        public bool SameAs(in EngineWorksSpec other) =>
            config == other.config &&
            cylinders == other.cylinders &&
            boreStroke == other.boreStroke &&
            Mathf.Abs(intakeLitres - other.intakeLitres) < 0.05f &&
            fuel == other.fuel &&
            Mathf.Abs(compressionRatio - other.compressionRatio) < 0.05f &&
            cooling == other.cooling;
    }

    public struct EngineCostLine
    {
        public string label;
        public string itemId;
        public ItemDefinition item;
        public int need;
        public int paid;
        public int delta; // need - paid (>0 pull, <0 refund)
        public int have;
    }

    [Flags]
    public enum EngineRefusalFlags : byte
    {
        None               = 0,
        IntakeOversized    = 1 << 0,
        KnockLimitExceeded = 1 << 1,
        CoolingUndersized  = 1 << 2,
    }

    public struct EngineBalanceSheet
    {
        public float displacementL;
        public float blockVolumeL;
        public float ratedPowerKw;
        public float ratedTorqueNm;
        public float actualPowerKw;
        public float actualTorqueNm;
        public float peakRpm;
        public float sfcKgPerKwh;
        public float fuelBurnLps;
        public float airDemandLps;
        public float heatRejectionKw;
        public float coolingCapKw;
        public float knockLimitRatio;
        public float massKg;
        public float airQuality01;
        public bool airStarved;
        public EngineRefusalFlags mechRefusals;
        public string primaryMechRefusal;

        public bool IsMechanicallyValid => mechRefusals == EngineRefusalFlags.None;
        public bool CanRun => IsMechanicallyValid && !airStarved;
    }

    public class GridEngineWorks : GridBlock, IHeatSourceBlock
    {
        public static readonly List<GridEngineWorks> Active = new();

        public static readonly LiquidType[] SupportedFuels =
        {
            LiquidType.Gasoline,
            LiquidType.Kerosene,
            LiquidType.Diesel,
            LiquidType.MarineGasOil,
            LiquidType.HeavyFuelOil,
            LiquidType.Lpg,
            LiquidType.Biofuel,
            LiquidType.LiquidFuel,
        };

        // 5 canonical material slots — ONLY real existing repo ItemDefinitions!
        public const int CostSlotCount = 5;
        private static readonly string[][] CostCandidates =
        {
            new[] { "item_steelplate", "steel_plate", "steel_ingot" },
            new[] { "iron_plate", "iron_ingot" },
            new[] { "iron_gear", "iron_ingot" },
            new[] { "copper_wire", "copper_ingot" },
            new[] { "item_circuit", "item_advcircuit" },
        };
        private static readonly string[] CostLabels =
        {
            "Steel Plate",
            "Iron Plate",
            "Iron Gear",
            "Copper Wire",
            "Circuit",
        };

        private const float TickInterval = 0.2f;
        private const float AirRefreshInterval = 1.0f;

        private static readonly List<ItemContainer> _storeScratch = new(8);
        private static readonly int[] _needScratch = new int[CostSlotCount];
        private static readonly int[] _paidScratch = new int[CostSlotCount];
        private static readonly EngineCostLine[] _costScratch = new EngineCostLine[CostSlotCount];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            Active.Clear();
            _storeScratch.Clear();
        }

        [Header("Engine Works Spec")]
        public EngineWorksSpec spec = EngineWorksSpec.Default;

        [SerializeField] private bool _built;
        [SerializeField] private bool _running;
        [SerializeField] private bool _hasPaidSpec;
        [SerializeField] private EngineWorksSpec _paidSpec;
        [SerializeField] private bool _outOfFuel;

        private EnginePreviewEnv _previewEnv = EnginePreviewEnv.Site;
        private EngineBalanceSheet _sheet;
        private CombustionAir _lastAir;
        private string _airDiag = "Ambient Planet Air";
        private float _tickAccum;
        private float _airAccum;
        private float _fuelAvailL;
        private float _liveFuelLps;
        private float _lastWasteReported = -1f;
        private string _statusLine = "ENGINE WORKS · UNBUILT";
        private bool _statusDirty = true;
        private EngineWorksRig _worldRig;

        public static string Fmt(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

        public EngineWorksSpec Spec => spec;
        public EngineWorksSpec PaidSpec => _paidSpec;
        public bool HasPaidSpec => _hasPaidSpec;
        public bool HasUncommittedChanges => _hasPaidSpec && !spec.SameAs(in _paidSpec);
        public EnginePreviewEnv PreviewEnv => _previewEnv;
        public bool Built => _built && _hasPaidSpec;
        public bool OutOfFuel => _outOfFuel;
        public float FuelAvailableL => _fuelAvailL;
        public float LiveFuelBurnLps => _liveFuelLps;
        public bool Running => _running && Built && Enabled && _sheet.CanRun && !_outOfFuel;
        public EngineBalanceSheet LastSheet => _sheet;
        public CombustionAir LastAir => _lastAir;
        public string AirDiagnostics => _airDiag;

        public string StatusLine
        {
            get
            {
                if (_statusDirty) RebuildStatusLine();
                return _statusLine;
            }
        }

        // Real grid power output in watts (matches GridHydrogenEngine / GridBlock contract)
        public override float PowerOutput => Running ? _sheet.actualPowerKw * 1000f : 0f;
        public override float ContentMass => Built ? Mathf.Max(0f, _sheet.massKg - BlockMass) : 0f;

        public float SelfHeatC => Running ? Mathf.Clamp(_sheet.heatRejectionKw * 1.15f, 0f, 380f) : 0f;
        public float NeighbourHeatC => SelfHeatC * 0.42f;

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
        }

        private void OnDisable()
        {
            Active.Remove(this);
            DestroyWorldVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            if (string.IsNullOrEmpty(blockName)) blockName = "Engine Works";
            // Newly placed blocks start UNBUILT — no free mounted engine or output
            _built = false;
            _running = false;
            _hasPaidSpec = false;
            _outOfFuel = false;
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
            _statusDirty = true;
        }

        public override void OnRemoved()
        {
            // One-shot refund of invested materials when block is broken/deconstructed
            if (_hasPaidSpec && NetworkSession.Mode != SessionMode.Client)
                RefundPaidSpecInternal();
            DestroyWorldVisual();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
            base.OnRemoved();
        }

        private void DestroyWorldVisual()
        {
            _worldRig?.Dispose();
            _worldRig = null;
        }

        private void RebuildWorldVisual()
        {
            DestroyWorldVisual();
            if (!Built) return;
            var renderSpec = _hasPaidSpec ? _paidSpec : spec;
            _worldRig = EngineWorksMeshBuilder.Build(
                in renderSpec, in _sheet, Running, 0f, transform, gameObject.layer, 0.42f, 0.62f, 0.50f);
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
                if (_worldRig != null)
                {
                    float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                    _worldRig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, Running, dt);
                }
            }

            // Live fractionation LiquidType fuel burn when running
            if (_running && Built && Enabled && _sheet.CanRun)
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
                        _fuelAvailL = SampleAvailableFuelL(spec.fuel);
                        _statusDirty = true;
                    }
                    else
                    {
                        _outOfFuel = false;
                        _liveFuelLps = burnLps;
                        _fuelAvailL = Mathf.Max(0f, _fuelAvailL - drawn);
                    }
                }
                else
                {
                    _liveFuelLps = burnLps;
                }
            }
            else
            {
                _liveFuelLps = 0f;
            }

            if (_worldRig != null && Running)
                _worldRig.StepAnimation(dt, _sheet.peakRpm, true);

            float waste = Running ? _sheet.heatRejectionKw : 0f;
            if (Mathf.Abs(waste - _lastWasteReported) > 0.25f)
            {
                ThermalService.ReportWasteHeat(this, waste);
                _lastWasteReported = waste;
            }
        }

        // ── Fuel network & same-grid tank helpers ────────────────────────────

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

        // ── Bill of Materials & Resource Checking ────────────────────────────

        /// <summary>Pure deterministic material cost scaling with layout, cylinders, bore/stroke, intake & cooling.</summary>
        public static void ComputeBuildCost(in EngineWorksSpec s, int[] outCounts)
        {
            int cyl = Mathf.Clamp(s.cylinders, 1, 16);
            bool turbine = s.config == EngineConfiguration.Turbine;

            float cfgMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.18f,
                EngineConfiguration.W       => 1.38f,
                EngineConfiguration.Radial  => 1.24f,
                EngineConfiguration.Boxer   => 1.15f,
                EngineConfiguration.Opposed => 1.20f,
                EngineConfiguration.Turbine => 1.65f,
                _                           => 1.00f,
            };
            float boreMul = s.boreStroke switch
            {
                EngineBoreStroke.Overbore   => 1.08f,
                EngineBoreStroke.Oversquare => 1.14f,
                _                           => 1.00f,
            };
            float intakeAdd = Mathf.Clamp(s.intakeLitres, 0.5f, 30f) * 0.25f;
            float coolSteel = s.cooling == EngineCooling.ClosedLoop ? 6f : s.cooling == EngineCooling.RawWater ? 2f : 0f;
            float coolCopper = s.cooling == EngineCooling.ClosedLoop ? 8f : s.cooling == EngineCooling.RawWater ? 3f : 0f;
            float scale = (0.55f + cyl * 0.14f) * cfgMul * boreMul;

            outCounts[0] = Mathf.Max(4, Mathf.RoundToInt(4f * scale + intakeAdd * 0.6f + coolSteel));              // Steel Plate
            outCounts[1] = Mathf.Max(3, Mathf.RoundToInt(3f * scale + intakeAdd * 1.1f));                           // Iron Plate
            outCounts[2] = Mathf.Max(3, Mathf.RoundToInt((turbine ? 5f : 3.5f) * scale));                           // Iron Gear
            outCounts[3] = Mathf.Max(2, Mathf.RoundToInt(1.8f * scale + coolCopper));                               // Copper Wire
            outCounts[4] = Mathf.Max(1, Mathf.RoundToInt((turbine ? 3.2f : 1.0f) * (0.6f + cyl * 0.12f) * (s.cooling == EngineCooling.ClosedLoop ? 1.3f : 1f))); // Circuit
        }

        private static ItemDefinition ResolveCostItem(int slot, bool preferAdvCircuit)
        {
            var wsp = WorldStatePersistence.Instance;
            if (wsp == null) return null;
            if (slot == 4 && preferAdvCircuit)
            {
                var adv = wsp.FindItemById("item_advcircuit");
                if (adv != null) return adv;
            }
            var cands = CostCandidates[slot];
            for (int i = 0; i < cands.Length; i++)
            {
                var def = wsp.FindItemById(cands[i]);
                if (def != null) return def;
            }
            return null;
        }

        private static Inventory FindPlayerInventory()
        {
            return GameUIController.Instance != null ? GameUIController.Instance.inventory : null;
        }

        private void CollectStores(List<ItemContainer> outStores)
        {
            outStores.Clear();
            var pInv = FindPlayerInventory();
            if (pInv != null && pInv.container != null)
                outStores.Add(pInv.container);
            if (Grid != null)
            {
                foreach (var b in Grid.AllBlocks)
                {
                    if (b is IGridItemStore s && s.ItemStore != null && !outStores.Contains(s.ItemStore))
                        outStores.Add(s.ItemStore);
                }
            }
        }

        private static int CountAcrossStores(List<ItemContainer> stores, ItemDefinition def)
        {
            if (def == null) return 0;
            int total = 0;
            for (int i = 0; i < stores.Count; i++)
                total += stores[i].CountOf(def);
            return total;
        }

        public bool BuildCostLines(EngineCostLine[] dst, out bool allResolved, out bool canAfford, out int totalPositiveDelta)
        {
            allResolved = true;
            canAfford = true;
            totalPositiveDelta = 0;
            ComputeBuildCost(in spec, _needScratch);
            if (_hasPaidSpec) ComputeBuildCost(in _paidSpec, _paidScratch);
            else Array.Clear(_paidScratch, 0, CostSlotCount);

            CollectStores(_storeScratch);
            bool preferAdv = spec.config == EngineConfiguration.Turbine;

            for (int i = 0; i < CostSlotCount; i++)
            {
                var def = ResolveCostItem(i, preferAdv);
                int need = _needScratch[i];
                int paid = _paidScratch[i];
                int delta = need - paid;
                int have = CountAcrossStores(_storeScratch, def);
                dst[i] = new EngineCostLine
                {
                    label = def != null && !string.IsNullOrEmpty(def.displayName) ? def.displayName : CostLabels[i],
                    itemId = def != null ? def.itemId : CostCandidates[i][0],
                    item = def,
                    need = need,
                    paid = paid,
                    delta = delta,
                    have = have,
                };
                if (delta > 0)
                {
                    totalPositiveDelta += delta;
                    if (def == null) allResolved = false;
                    else if (have < delta) canAfford = false;
                }
            }
            return allResolved && canAfford;
        }

        private void GiveOrDropRefund(ItemDefinition def, int count)
        {
            if (def == null || count <= 0) return;
            var rem = new ItemStack(def, count);
            CollectStores(_storeScratch);
            for (int i = 0; i < _storeScratch.Count && rem.count > 0; i++)
            {
                var left = _storeScratch[i].Insert(rem);
                rem = left ?? new ItemStack();
            }
            if (rem.count > 0 && rem.item != null)
                DroppedItem.Spawn(rem, transform.position + Vector3.up * 0.85f, Vector3.up);
        }

        private void RefundPaidSpecInternal()
        {
            if (!_hasPaidSpec) return;
            // Clear flag BEFORE spawning refunds so no re-entry can ever duplicate items
            var refundedSpec = _paidSpec;
            _hasPaidSpec = false;
            _built = false;
            _running = false;
            _outOfFuel = false;
            _liveFuelLps = 0f;

            ComputeBuildCost(in refundedSpec, _paidScratch);
            bool preferAdv = refundedSpec.config == EngineConfiguration.Turbine;
            for (int i = 0; i < CostSlotCount; i++)
            {
                int amt = _paidScratch[i];
                if (amt <= 0) continue;
                var def = ResolveCostItem(i, preferAdv);
                GiveOrDropRefund(def, amt);
            }
            DestroyWorldVisual();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }

        public bool Dismantle()
        {
            if (!_hasPaidSpec) return false;
            if (NetworkSession.Mode == SessionMode.Client) return false;
            RefundPaidSpecInternal();
            if (_lastWasteReported > 0f)
            {
                ThermalService.ReportWasteHeat(this, 0f);
                _lastWasteReported = 0f;
            }
            return true;
        }

        public void CyclePreviewEnv(int delta = 1)
        {
            int count = 3;
            _previewEnv = (EnginePreviewEnv)(((int)_previewEnv + delta % count + count) % count);
            RefreshAir();
            RecomputeSheet();
            _statusDirty = true;
        }

        public void RefreshAir()
        {
            if (_previewEnv == EnginePreviewEnv.OneAtm)
            {
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, 1f);
                _airDiag = "Studio Sim: 1.0 atm breathable air";
                return;
            }
            if (_previewEnv == EnginePreviewEnv.Vacuum)
            {
                _lastAir = CombustionAir.Fail();
                _airDiag = "Studio Sim: Vacuum (0 atm) — needs piped O2";
                return;
            }

            if (Grid != null)
            {
                _lastAir = CombustionAirRules.Resolve(
                    this,
                    airIndependent: false,
                    pipeConnected: false,
                    pipeCanFeed: false,
                    bufferHasOxygen: false,
                    allowFallback: spec.allowAirFallback);

                if (_lastAir.Source == AirSource.Atmosphere)
                    _airDiag = $"Ambient Planet Air ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                else if (_lastAir.Source == AirSource.RoomAir)
                    _airDiag = $"Room O2 ({Fmt(_lastAir.Quality01 * 100f, "0")}%)";
                else if (_lastAir.Source == AirSource.PipedOxygen)
                    _airDiag = "Piped O2 (100%)";
                else
                {
                    var cell = GridPos + CombustionAirRules.IntakeCellOf(transform);
                    bool blocked = Grid.GetBlock(cell) != null;
                    var ambient = PressureRules.SampleAmbient(transform.position);
                    _airDiag = blocked
                        ? "Intake cell blocked by adjacent block"
                        : (!ambient.IsOxygenBearing || ambient.PressureAtm <= 0.05f)
                        ? $"Non-breathable/vacuum ({Fmt(ambient.PressureAtm, "0.00")} atm)"
                        : "Sealed room depleted — ventilate or plumb O2";
                }
                return;
            }

            if (!spec.allowAirFallback)
            {
                _lastAir = new CombustionAir(AirSource.None, null, false, false, true, 0f, starvedOnLine: true);
                _airDiag = "Strict mode: piped O2 required (standalone block has no pipe)";
                return;
            }

            var siteAir = PressureRules.SampleAmbient(transform.position);
            if (siteAir.IsOxygenBearing && siteAir.PressureAtm > 0.05f)
            {
                float q = Mathf.Lerp(CombustionAirRules.AtmosphereQualityFloor01, 1f, Mathf.Clamp01(siteAir.PressureAtm));
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, q);
                _airDiag = $"Ambient Planet Air ({Fmt(siteAir.PressureAtm, "0.00")} atm)";
            }
            else if (siteAir.PressureAtm <= 0.001f && !siteAir.IsOxygenBearing)
            {
                _lastAir = new CombustionAir(AirSource.Atmosphere, null, false, true, false, 1f);
                _airDiag = "Unmapped test site (assumed 1.0 atm breathable)";
            }
            else
            {
                _lastAir = CombustionAir.Fail();
                _airDiag = $"Vacuum / non-oxygen atmosphere ({Fmt(siteAir.PressureAtm, "0.00")} atm)";
            }
        }

        public void RecomputeSheet()
        {
            ClampSpec();
            var prevMech = _sheet.mechRefusals;
            var prevAir = _sheet.airStarved;
            var prevRated = _sheet.ratedPowerKw;
            var prevMass = _sheet.massKg;

            _sheet = Evaluate(in spec, in _lastAir);
            _fuelAvailL = SampleAvailableFuelL(spec.fuel);
            if (_fuelAvailL > 0.05f) _outOfFuel = false;

            if (!_sheet.CanRun && _running)
                _running = false;

            if (prevMech != _sheet.mechRefusals ||
                prevAir != _sheet.airStarved ||
                Mathf.Abs(prevRated - _sheet.ratedPowerKw) > 0.5f ||
                Mathf.Abs(prevMass - _sheet.massKg) > 0.5f)
            {
                _statusDirty = true;
                if (Built && Mathf.Abs(prevMass - _sheet.massKg) > 0.5f)
                    Grid?.RecalculateMass();
            }
        }

        private void ClampSpec()
        {
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders);
            spec.intakeLitres = Mathf.Clamp(spec.intakeLitres, 0.5f, 30f);
            spec.compressionRatio = Mathf.Clamp(spec.compressionRatio, 6f, 22f);
            if (!IsSupportedFuel(spec.fuel)) spec.fuel = LiquidType.Diesel;
        }

        public static int GetCylinderStep(EngineConfiguration config) => config switch
        {
            EngineConfiguration.V       => 2,
            EngineConfiguration.Boxer   => 2,
            EngineConfiguration.Opposed => 2,
            EngineConfiguration.W       => 3,
            EngineConfiguration.Radial  => 2,
            _                           => 1,
        };

        public static string GetLayoutNote(EngineConfiguration config, int cyl) => config switch
        {
            EngineConfiguration.Inline  => $"I{cyl}",
            EngineConfiguration.V       => $"2×{Mathf.Max(1, cyl / 2)}",
            EngineConfiguration.W       => $"3×{Mathf.Max(1, cyl / 3)}",
            EngineConfiguration.Radial  => $"{cyl}-star",
            EngineConfiguration.Boxer   => $"flat-{cyl}",
            EngineConfiguration.Opposed => $"{Mathf.Max(1, cyl / 2)}×2",
            EngineConfiguration.Turbine => $"{Mathf.Max(1, cyl)}-stg",
            _                           => cyl.ToString(),
        };

        public static int SnapCylinders(EngineConfiguration config, int raw) => config switch
        {
            EngineConfiguration.V       => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.Boxer   => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.Opposed => Mathf.Clamp(Mathf.RoundToInt(raw / 2f) * 2, 2, 16),
            EngineConfiguration.W       => Mathf.Clamp(Mathf.RoundToInt(raw / 3f) * 3, 6, 15),
            EngineConfiguration.Radial  => Mathf.Clamp(Mathf.RoundToInt((raw - 1) / 2f) * 2 + 1, 3, 15),
            _                           => Mathf.Clamp(raw, 1, 16),
        };

        public static bool IsSupportedFuel(LiquidType fuel)
        {
            for (int i = 0; i < SupportedFuels.Length; i++)
                if (SupportedFuels[i] == fuel) return true;
            return false;
        }

        public static float GetFuelKnockLimit(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 11.5f,
            LiquidType.Lpg          => 12.5f,
            LiquidType.Kerosene     => 14.0f,
            LiquidType.Biofuel      => 17.5f,
            LiquidType.LiquidFuel   => 18.0f,
            LiquidType.Diesel       => 20.0f,
            LiquidType.MarineGasOil => 21.0f,
            LiquidType.HeavyFuelOil => 22.0f,
            _                       => 14.0f,
        };

        private static float GetFuelEnergyFactor(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 1.08f,
            LiquidType.Lpg          => 0.96f,
            LiquidType.Kerosene     => 1.04f,
            LiquidType.Biofuel      => 0.90f,
            LiquidType.LiquidFuel   => 1.00f,
            LiquidType.Diesel       => 1.12f,
            LiquidType.MarineGasOil => 1.16f,
            LiquidType.HeavyFuelOil => 1.18f,
            _                       => 1.00f,
        };

        private static float GetFuelHeatFactor(LiquidType fuel) => fuel switch
        {
            LiquidType.Gasoline     => 1.12f,
            LiquidType.Lpg          => 0.92f,
            LiquidType.Kerosene     => 1.08f,
            LiquidType.Biofuel      => 0.96f,
            LiquidType.LiquidFuel   => 1.00f,
            LiquidType.Diesel       => 1.02f,
            LiquidType.MarineGasOil => 1.06f,
            LiquidType.HeavyFuelOil => 1.16f,
            _                       => 1.00f,
        };

        public static float GetCoolingCapacityKw(EngineCooling cooling) => cooling switch
        {
            EngineCooling.Air        => 85f,
            EngineCooling.RawWater   => 380f,
            EngineCooling.ClosedLoop => 800f,
            _                        => 85f,
        };

        public static EngineBalanceSheet Evaluate(in EngineWorksSpec s, in CombustionAir air)
        {
            var b = new EngineBalanceSheet();
            int cyl = Mathf.Clamp(s.cylinders, 1, 16);
            bool turbine = s.config == EngineConfiguration.Turbine;

            float configPowerMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.12f,
                EngineConfiguration.W       => 1.24f,
                EngineConfiguration.Radial  => 1.08f,
                EngineConfiguration.Boxer   => 1.02f,
                EngineConfiguration.Opposed => 1.06f,
                EngineConfiguration.Turbine => 1.48f,
                _                           => 1.00f,
            };

            float configHeatMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.08f,
                EngineConfiguration.W       => 1.20f,
                EngineConfiguration.Radial  => 0.94f,
                EngineConfiguration.Boxer   => 0.92f,
                EngineConfiguration.Opposed => 1.02f,
                EngineConfiguration.Turbine => 1.34f,
                _                           => 1.00f,
            };

            float configMassMul = s.config switch
            {
                EngineConfiguration.Inline  => 1.00f,
                EngineConfiguration.V       => 1.12f,
                EngineConfiguration.W       => 1.24f,
                EngineConfiguration.Radial  => 1.16f,
                EngineConfiguration.Boxer   => 0.96f,
                EngineConfiguration.Opposed => 1.06f,
                EngineConfiguration.Turbine => 0.86f,
                _                           => 1.00f,
            };

            float boreDispMul = s.boreStroke switch
            {
                EngineBoreStroke.Square     => 1.00f,
                EngineBoreStroke.Overbore   => 0.92f,
                EngineBoreStroke.Oversquare => 1.12f,
                _                           => 1.00f,
            };

            float borePowerMul = s.boreStroke == EngineBoreStroke.Overbore ? 1.10f : 1.00f;
            float boreTorqueMul = s.boreStroke == EngineBoreStroke.Oversquare ? 1.18f : (s.boreStroke == EngineBoreStroke.Overbore ? 0.92f : 1.00f);
            float baseRpm = turbine ? 14000f : s.boreStroke switch
            {
                EngineBoreStroke.Overbore   => 5400f,
                EngineBoreStroke.Oversquare => 2600f,
                _                           => 3800f,
            };

            float perCylL = turbine ? 0.85f : 0.65f * boreDispMul;
            b.displacementL = Mathf.Max(0.5f, (turbine ? Mathf.Max(2, cyl / 2) : cyl) * perCylL);
            b.blockVolumeL = Mathf.Max(3.5f, b.displacementL * (turbine ? 2.4f : 2.1f) * configMassMul);

            float intakeRatio = Mathf.Clamp(s.intakeLitres / Mathf.Max(0.5f, b.displacementL * 1.15f), 0.40f, 1.35f);
            float compMul = 0.72f + (Mathf.Clamp(s.compressionRatio, 6f, 22f) - 6f) * 0.035f;
            float airQ = air.Source == AirSource.None ? 0f : Mathf.Clamp01(air.Quality01);
            b.airQuality01 = airQ;
            b.airStarved = air.Source == AirSource.None;

            float fuelE = GetFuelEnergyFactor(s.fuel);
            float fuelH = GetFuelHeatFactor(s.fuel);
            b.ratedPowerKw = b.displacementL * 28f * configPowerMul * borePowerMul * fuelE * compMul * intakeRatio;
            b.peakRpm = baseRpm;
            b.ratedTorqueNm = turbine ? b.ratedPowerKw * 1.6f : (b.ratedPowerKw * 9549f) / Mathf.Max(600f, b.peakRpm) * boreTorqueMul;

            b.actualPowerKw = b.ratedPowerKw * airQ;
            b.actualTorqueNm = b.ratedTorqueNm * airQ;

            b.airDemandLps = b.displacementL * (turbine ? 18f : 7.5f) * Mathf.Max(0.6f, intakeRatio);
            b.heatRejectionKw = b.ratedPowerKw * 0.54f * configHeatMul * fuelH * (0.85f + (s.compressionRatio - 6f) * 0.024f);
            b.sfcKgPerKwh = Mathf.Clamp((0.26f / (compMul * fuelE)) * (turbine ? 1.18f : 1.0f), 0.14f, 0.58f);
            float densityKgL = Mathf.Max(0.5f, s.fuel.DensityKgPerL());
            b.fuelBurnLps = (b.actualPowerKw * b.sfcKgPerKwh) / 3600f / densityKgL;

            b.coolingCapKw = GetCoolingCapacityKw(s.cooling);
            b.knockLimitRatio = GetFuelKnockLimit(s.fuel);
            b.massKg = 140f + b.displacementL * 62f * configMassMul + (s.cooling == EngineCooling.ClosedLoop ? 90f : s.cooling == EngineCooling.RawWater ? 42f : 0f);

            var flags = EngineRefusalFlags.None;
            string reason = null;
            if (s.intakeLitres > b.blockVolumeL)
            {
                flags |= EngineRefusalFlags.IntakeOversized;
                reason ??= $"Intake ({Fmt(s.intakeLitres, "0.#")} L) > block volume ({Fmt(b.blockVolumeL, "0.#")} L) — lower Intake L";
            }
            if (s.compressionRatio > b.knockLimitRatio + 0.05f)
            {
                flags |= EngineRefusalFlags.KnockLimitExceeded;
                reason ??= $"Compression {Fmt(s.compressionRatio, "0.#")}:1 > {s.fuel.DisplayName()} knock limit ({Fmt(b.knockLimitRatio, "0.#")}:1)";
            }
            if (b.heatRejectionKw > b.coolingCapKw)
            {
                flags |= EngineRefusalFlags.CoolingUndersized;
                reason ??= $"Heat ({Fmt(b.heatRejectionKw, "0")} kW) > {s.cooling} cooling ({Fmt(b.coolingCapKw, "0")} kW) — upgrade Cooling";
            }

            b.mechRefusals = flags;
            b.primaryMechRefusal = reason ?? string.Empty;
            return b;
        }

        public bool TryCommitBuild(out string reason)
        {
            RefreshAir();
            RecomputeSheet();
            if (!_sheet.IsMechanicallyValid)
            {
                reason = _sheet.primaryMechRefusal;
                return false;
            }
            if (NetworkSession.Mode == SessionMode.Client)
            {
                reason = "Host validates build materials";
                return false;
            }

            if (!BuildCostLines(_costScratch, out bool resolved, out bool afford, out _))
            {
                if (!resolved)
                {
                    reason = "Missing item definitions in registry";
                    return false;
                }
                reason = "Missing required materials";
                return false;
            }

            // Pull all positive deltas atomically across player inventory + same-grid cargo
            CollectStores(_storeScratch);
            for (int i = 0; i < CostSlotCount; i++)
            {
                int needPull = _costScratch[i].delta;
                if (needPull <= 0) continue;
                var def = _costScratch[i].item;
                for (int s = 0; s < _storeScratch.Count && needPull > 0; s++)
                {
                    int took = _storeScratch[s].Remove(def, needPull);
                    needPull -= took;
                }
            }

            // Refund any negative deltas (when downsizing an already-built engine)
            for (int i = 0; i < CostSlotCount; i++)
            {
                if (_costScratch[i].delta < 0)
                    GiveOrDropRefund(_costScratch[i].item, -_costScratch[i].delta);
            }

            _paidSpec = spec;
            _hasPaidSpec = true;
            _built = true;
            _outOfFuel = false;
            _statusDirty = true;
            Grid?.RecalculateMass();
            RebuildWorldVisual();
            reason = string.Empty;
            return true;
        }

        public void SetRunning(bool on)
        {
            if (!on)
            {
                _running = false;
                _liveFuelLps = 0f;
                _statusDirty = true;
                if (_worldRig != null)
                {
                    float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                    _worldRig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, false, 0f);
                }
                if (_lastWasteReported > 0f)
                {
                    ThermalService.ReportWasteHeat(this, 0f);
                    _lastWasteReported = 0f;
                }
                return;
            }

            // Never run an unbuilt/unpaid engine for free
            if (!Built) return;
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
            if (_worldRig != null)
            {
                float heatRatio = _sheet.coolingCapKw > 1f ? _sheet.heatRejectionKw / _sheet.coolingCapKw : 1f;
                _worldRig.ApplyStatusTints(_sheet.mechRefusals, _sheet.airStarved, heatRatio, true, 0f);
            }
        }

        public void CycleConfig(int delta)
        {
            int count = 7;
            spec.config = (EngineConfiguration)(((int)spec.config + delta % count + count) % count);
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders);
            MarkSpecChanged();
        }

        public void AdjustCylinders(int delta)
        {
            int step = GetCylinderStep(spec.config);
            int dir = delta >= 0 ? 1 : -1;
            spec.cylinders = SnapCylinders(spec.config, spec.cylinders + dir * step);
            MarkSpecChanged();
        }

        public void CycleBoreStroke(int delta)
        {
            int count = 3;
            spec.boreStroke = (EngineBoreStroke)(((int)spec.boreStroke + delta % count + count) % count);
            MarkSpecChanged();
        }

        public void AdjustIntake(float delta)
        {
            spec.intakeLitres = Mathf.Round(Mathf.Clamp(spec.intakeLitres + delta, 0.5f, 30f) * 2f) * 0.5f;
            MarkSpecChanged();
        }

        public void CycleFuel(int delta)
        {
            int idx = Array.IndexOf(SupportedFuels, spec.fuel);
            if (idx < 0) idx = 0;
            int count = SupportedFuels.Length;
            spec.fuel = SupportedFuels[(idx + delta % count + count) % count];
            MarkSpecChanged();
        }

        public void AdjustCompression(float delta)
        {
            spec.compressionRatio = Mathf.Round(Mathf.Clamp(spec.compressionRatio + delta, 6f, 22f) * 2f) * 0.5f;
            MarkSpecChanged();
        }

        public void CycleCooling(int delta)
        {
            int count = 3;
            spec.cooling = (EngineCooling)(((int)spec.cooling + delta % count + count) % count);
            MarkSpecChanged();
        }

        public void ToggleAirFallback()
        {
            spec.allowAirFallback = !spec.allowAirFallback;
            RefreshAir();
            RecomputeSheet();
            _statusDirty = true;
        }

        private void MarkSpecChanged()
        {
            // Keep previously paid mounted engine intact until player commits delta rebuild or dismantles!
            if (_hasPaidSpec && _running && !spec.SameAs(in _paidSpec))
                _running = false;
            RecomputeSheet();
            _statusDirty = true;
        }

        private void RebuildStatusLine()
        {
            _statusDirty = false;
            string tag;
            if (!Built)
            {
                bool ok = BuildCostLines(_costScratch, out _, out bool afford, out _);
                tag = !_sheet.IsMechanicallyValid ? "FAULT"
                    : (!ok || !afford) ? "MISSING MATERIALS"
                    : "UNBUILT";
            }
            else if (!_sheet.IsMechanicallyValid) tag = "FAULT";
            else if (_outOfFuel) tag = $"OUT OF FUEL ({spec.fuel.DisplayName()})";
            else if (Running) tag = $"RUNNING · {Fmt(_sheet.actualPowerKw, "0")} kW · {Fmt(_liveFuelLps * 60f, "0.0")} L/m";
            else if (_sheet.airStarved) tag = "BUILT · NO AIR";
            else if (HasUncommittedChanges) tag = "BUILT · UNCOMMITTED DELTA";
            else tag = "BUILT · READY";

            _statusLine = $"{GetLayoutNote(spec.config, spec.cylinders)} · {Fmt(_sheet.displacementL, "0.#")} L {spec.fuel.DisplayName()} · {Fmt(_sheet.ratedPowerKw, "0")} kW · {Fmt(_sheet.massKg, "0")} kg · {tag}";
        }

        public void RestoreState(EngineWorksSpec savedSpec, bool built, bool running,
            bool hasPaidSpec = false, EngineWorksSpec paidSpec = default, bool outOfFuel = false)
        {
            spec = savedSpec;
            _hasPaidSpec = hasPaidSpec || built;
            _paidSpec = hasPaidSpec ? paidSpec : savedSpec;
            _built = built && _hasPaidSpec;
            _outOfFuel = outOfFuel;
            _running = running && _built && !_outOfFuel;
            ClampSpec();
            RefreshAir();
            RecomputeSheet();
            RebuildWorldVisual();
            _statusDirty = true;
            Grid?.RecalculateMass();
        }
    }
}
