// Assets/Scripts/VoxelEngine/Crafting/DistillationPlant.cs
//
// DISTILLATION PLANT (9.38.0-dev) — the petroleum-era machine where crude oil is
// actually converted. The Oil Refinery keeps its own role (plastics and legacy
// stock); this wide plant hall is the dedicated fractionating plant the playtest
// asked for by name: one feed tank plus six typed product tanks, so each product
// is readable by its own pipe run and the fractions can never mix.
//
// Layout:
//   * 2 input slots / 4 output slots (item side, for future item recipes)
//   * 1 feed fluid tank + 6 typed product tanks, in FractionSpecs order.
//     The feed is auto-typed: it adopts whichever feed liquid is poured first
//     (crude oil for the Atmospheric Cut, refined oil for the Re-Run), and the
//     fluid store NEVER routes outputs into it — a product can never contaminate
//     an empty feed tank.
//   * World analog dials (Transform list, authored on the prefab by Setup
//     Step 69): each entry is the NEEDLE pivot of a round dial on the plant —
//     one above every product outlet and one above each inlet. Each frame the
//     machine rotates its needle from -135 deg (empty) to +135 deg (full), so
//     the dials on the plant read exactly like the ones in the panel.
//     gaugeTankIndices says which tank each dial reads (defaults to its own
//     index; the refined-oil inlet dial points at the same feed tank as crude).
//   * Co-located PowerConsumer (auto-added in Awake).
//
// Behaviour:
//   * Each tick picks the first recipe in knownRecipes where ALL inputs are
//     present and every output has at least one slot with space. Output liquids
//     are routed by PlantFluidStore, which only fills typed product tanks, so a
//     product that is full back-pressures the batch instead of spilling anywhere
//     else.
//   * Consumes inputs at batch start, produces outputs at batch end.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Power;
using VoxelEngine.Transport;

namespace VoxelEngine.Crafting
{
    [RequireComponent(typeof(CraftingStation))]
    [RequireComponent(typeof(PortConfig))]
    [RequireComponent(typeof(ItemPortRouting))]
    public class DistillationPlant : MonoBehaviour, IItemPortHost, IMachineProcessState, VoxelEngine.Simulation.IMachine
    {
        public const int INPUT_SLOTS  = 2;
        public const int OUTPUT_SLOTS = 4;

        /// <summary>The plant's six products, in fill/draw order (heaviest first).</summary>
        public static readonly (LiquidType liquid, string label, float capacityL)[] FractionSpecs =
        {
            (LiquidType.Lpg,            "LPG",             120f),
            (LiquidType.Naphtha,        "Naphtha",         500f),
            (LiquidType.Kerosene,       "Kerosene",        600f),
            (LiquidType.Diesel,         "Diesel",         1000f),
            (LiquidType.Gasoline,       "Gasoline",        800f),
            (LiquidType.HeavyFuelOil,   "Heavy Fuel Oil", 1000f),
        };

        [Header("Recipes")]
        public List<ProcessingRecipe> knownRecipes = new();

        /// <summary>18.15.0-dev: two universal module slots, as on every other processor.</summary>
        public const int UPGRADE_SLOTS = 2;

        [Header("Containers (auto-created)")]
        public ItemContainer inputC;
        public ItemContainer outputC;
        [Tooltip("Universal machine module slots (18.15.0-dev). Appended last in the saved container order, so an older save still restores its inputs and outputs at the same index.")]
        public ItemContainer upgradeC;

        [Header("Fluid Tanks")]
        [Tooltip("Feed tank. Auto-typed: adopts crude oil for the Atmospheric Cut or refined oil for the Re-Run cut — whichever is poured in first while empty. Output routing never fills it.")]
        public MachineFluidTank feed = new MachineFluidTank("Feed Tank", 2000f, LiquidType.CrudeOil, autoType: true);
        [Tooltip("One typed tank per product cut, in FractionSpecs order. Ensured at runtime and authored on the prefab by Setup Step 69; never rebuilt over a tuned tank.")]
        public List<MachineFluidTank> cutTanks = new();

        [Header("World Analog Dials")]
        [Tooltip("Needle pivots of the round dials on the plant model. Index 0 = the crude inlet dial, 1..6 = the six product dials (FractionSpecs order), 7 = the refined-oil inlet dial. Authored by Setup Step 69.")]
        public List<Transform> gaugeNeedles = new();
        [Tooltip("Which tank each dial reads, by index into FluidTanks (0 = feed, 1..6 = the cuts). Empty = dial i reads tank i; -1 entries are skipped.")]
        public List<int> gaugeTankIndices = new();

        private MachineFluidTank[] _allTanks;   // feed + 6 cuts, cached
        private readonly ItemContainer[] _inArr = new ItemContainer[1], _outArr = new ItemContainer[1];
        private PlantFluidStore _fluidStore;
        [System.NonSerialized] private bool _gaugesAutoWired;

        public IReadOnlyList<MachineFluidTank> FluidTanks => AllTanks();

        [Header("Tuning")]
        [Tooltip("Base watts/s drawn while a batch is in progress. Multiplied by recipe.powerDrawMultiplier.")]
        public float baseWattsPerSecond = 500f;
        [Tooltip("Watts/s drawn while idle (keeps the column hot).")]
        public float idleWattsPerSecond = 40f;

        [Tooltip("How fast a dial needle swings to a new reading, in degrees per second. Keeps the needles from snapping.")]
        public float needleSwingDegPerSecond = 160f;

        // Runtime
        private ProcessingRecipe _current;
        private float _progress;
        private PowerConsumer _power;
        [SerializeField] private VoxelEngine.Simulation.OfflineClock _offline;
        private const int MaxOfflineBatches = 512;
        public int LastOfflineBatches { get; private set; }
        public bool OfflineCatchUpCapped { get; private set; }

        // ── IMachine ──────────────────────────────────────────────────
        public string MachineName => "Distillation Plant";
        public bool IsActive => _current != null && _progress > 0f;
        public bool UserEnabled { get; set; } = true;

        public float Progress01           => _current == null ? 0 : _progress / EffectiveBatchTime(_current);
        public ProcessingRecipe Current   => _current;
        public bool  IsOnline             => _power != null && _power.IsPowered;
        public float CurrentWattage       { get; private set; }
        [Header("Off-Gas")]
        [Min(1f)] public float offGasBufferCapacity = 500f;
        public float OffGasStored { get; private set; }
        public float OffGasPressure01 => Mathf.Clamp01(offGasBufferCapacity > 0f ? OffGasStored / offGasBufferCapacity : 1f);
        public bool OffGasBackedUp => OffGasPressure01 >= 0.99f;
        /// <summary>18.15.0-dev: what the socketed modules add up to.</summary>
        public VoxelEngine.Simulation.MachineModuleProfile Modules { get; private set; }
            = VoxelEngine.Simulation.MachineModuleProfile.Identity;

        /// <summary>Player-selected recipe (from the UI). Null = auto-pick the first runnable.</summary>
        [System.NonSerialized] public ProcessingRecipe selectedRecipe;

        /// <summary>Which tank a dial reads. Out-of-range / empty index lists fall back to the dial's own index.</summary>
                /// <summary>Auto-find dial needle pivots in children for instances placed in existing scenes.</summary>
        public void AutoWireGauges()
        {
            _gaugesAutoWired = true;
            var wanted = new[] {
                "Gauge_CrudeFeed", "Gauge_LPG", "Gauge_Naphtha", "Gauge_Kerosene",
                "Gauge_Diesel", "Gauge_Gasoline", "Gauge_HeavyFuelOil", "Gauge_RefinedFeed"
            };
            var map = new[] { 0, 1, 2, 3, 4, 5, 6, 0 };
            gaugeNeedles = new List<Transform>();
            gaugeTankIndices = new List<int>();
            var visuals = transform.Find("Visuals") ?? transform;
            for (int i = 0; i < wanted.Length; i++)
            {
                var g = visuals.Find(wanted[i]);
                var pivot = g != null ? g.Find("NeedlePivot") : null;
                gaugeNeedles.Add(pivot);
                gaugeTankIndices.Add(map[i]);
            }
        }

        public int TankIndexOf(int dialIndex)
        {
            if (gaugeTankIndices != null && dialIndex < gaugeTankIndices.Count) return gaugeTankIndices[dialIndex];
            return dialIndex;
        }

        private void Awake()
        {
            EnsureContainers();
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            if (knownRecipes == null) knownRecipes = new List<ProcessingRecipe>();
            EnsureTanks();
            if (gaugeNeedles == null || gaugeNeedles.Count == 0 || gaugeNeedles[0] == null)
                AutoWireGauges();
            _power = GetComponent<PowerConsumer>();
            if (_power == null) _power = gameObject.AddComponent<PowerConsumer>();
            _power.connectRadius = 2.6f;
        }

        private void OnEnable()
        {
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Register(this, this);
            SettleOfflineProduction(_offline.Claim());
        }

        private void OnDisable()
        {
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Unregister(this);
            _offline.Touch();
        }

        public void EnsureContainers()
        {
            if (inputC  == null) inputC  = new ItemContainer("Inputs",  INPUT_SLOTS);   else inputC.Resize(INPUT_SLOTS);
            if (outputC == null) outputC = new ItemContainer("Outputs", OUTPUT_SLOTS);  else outputC.Resize(OUTPUT_SLOTS);
            _inArr[0] = inputC;
            _outArr[0] = outputC;
            // 18.15.0-dev: the plant finishes batches, so it honours all three module roles.
            upgradeC = VoxelEngine.Simulation.MachineModules.Prepare(
                upgradeC, "Upgrades", UPGRADE_SLOTS, VoxelEngine.Items.MachineModuleSupport.All);
            if (!_modulesHooked)
            {
                _modulesHooked = true;
                upgradeC.OnChanged += RecalculateModules;
            }
            RecalculateModules();
        }

        [System.NonSerialized] private bool _modulesHooked;

        /// <summary>Re-read the socketed modules (18.15.0-dev).</summary>
        private void RecalculateModules()
            => Modules = VoxelEngine.Simulation.MachineModules.Read(upgradeC);

        /// <summary>Make sure the feed tank and the six typed product tanks exist.
        /// Existing entries are kept as tuned — only missing slots are created.</summary>
        public void EnsureTanks()
        {
            if (feed == null)
                feed = new MachineFluidTank("Feed Tank", 2000f, LiquidType.CrudeOil, autoType: true);
            if (cutTanks == null) cutTanks = new List<MachineFluidTank>();
            for (int i = cutTanks.Count; i < FractionSpecs.Length; i++)
                cutTanks.Add(null);
            for (int i = 0; i < FractionSpecs.Length; i++)
            {
                if (cutTanks[i] == null)
                    cutTanks[i] = new MachineFluidTank(FractionSpecs[i].label,
                        FractionSpecs[i].capacityL, FractionSpecs[i].liquid, autoType: false);
            }
            _allTanks = null;
        }

        private MachineFluidTank[] AllTanks()
        {
            if (_allTanks != null) return _allTanks;
            EnsureTanks();
            _allTanks = new MachineFluidTank[1 + FractionSpecs.Length];
            _allTanks[0] = feed;
            for (int i = 0; i < FractionSpecs.Length; i++)
                _allTanks[1 + i] = cutTanks[i];
            return _allTanks;
        }

        // ── Machine process persistence (9.57.0-dev) ────────────────────────
        // The seven tanks and the half-finished batch are state the world cannot
        // rederive, so the plant rides the shared machine payload: batch recipe and
        // progress, the player's locked recipe, and every tank's type and level. A
        // save written before this round carries no record at all, and the plant
        // then loads empty and idle exactly as it does today.

        public void CaptureProcessState(MachineProcessState state)
        {
            if (state == null) return;
            EnsureTanks();
            state.recipeName = MachineProcessPersistence.NameOf(_current);
            state.selectedRecipeName = MachineProcessPersistence.NameOf(selectedRecipe);
            state.progressSeconds = Mathf.Max(0f, _progress);
            if (isActiveAndEnabled) _offline.Touch();
            state.SetText("offlineClock", _offline.lastServicedAt.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            state.SetExtra("userEnabled", UserEnabled ? 1f : 0f);
            MachineProcessPersistence.CaptureTanks(state, FluidTanks);
            state.SetExtra("offGasStored", OffGasStored);
        }

        public void RestoreProcessState(MachineProcessState state)
        {
            if (state == null) return;
            // Containers and tanks first: the batch being resumed reads them.
            EnsureContainers();
            EnsureTanks();

            MachineProcessPersistence.RestoreTanks(state, FluidTanks);
            OffGasStored = Mathf.Clamp(state.GetExtra("offGasStored", 0f), 0f, Mathf.Max(1f, offGasBufferCapacity));

            selectedRecipe = MachineProcessPersistence.Resolve(knownRecipes, state.selectedRecipeName, nameof(DistillationPlant));
            _current = MachineProcessPersistence.Resolve(knownRecipes, state.recipeName, nameof(DistillationPlant));
            _progress = _current == null
                ? 0f
                : Mathf.Clamp(state.progressSeconds, 0f, EffectiveBatchTime(_current));
            double now = VoxelEngine.Simulation.OfflineClock.Now;
            string savedClock = state.GetText("offlineClock", "");
            if (!double.TryParse(savedClock, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double last)
                || double.IsNaN(last) || double.IsInfinity(last) || last < 0d || last > now) last = now;
            _offline.lastServicedAt = last;
            UserEnabled = state.GetExtra("userEnabled", 1f) > 0.5f;
            SettleOfflineProduction(_offline.Claim());
        }

        // ── IItemPortHost ───────────────────────────────────────────────────
        private PortConfig _portConfig;
        private ItemPortContainer[] _portContainers;

        public PortConfig PortConfig
        {
            get
            {
                if (_portConfig == null)
                {
                    _portConfig = GetComponent<PortConfig>();
                    if (_portConfig == null) _portConfig = gameObject.AddComponent<PortConfig>();
                    _portConfig.EnsureAllFaces();
                }
                return _portConfig;
            }
        }

        public IReadOnlyList<ItemPortContainer> GetPortContainers()
        {
            EnsureContainers();
            _portContainers ??= new ItemPortContainer[2];
            _portContainers[0] = new ItemPortContainer("Inputs",  inputC,  canInput: true,  canOutput: false);
            _portContainers[1] = new ItemPortContainer("Outputs", outputC, canInput: false, canOutput: true);
            return _portContainers;
        }

        // Visual-only: world dial needles ease toward their tank fill on the render frame.
        // Gauge motion is cosmetic and allocation-free, so all processing moved to the tick.
        private void Update() => UpdateGauges();

        // Driven by SimulationTickManager on a fixed tick (audit 18.35.1 #11): the plant's power
        // draw, off-gas routing, recipe pick and batch progress no longer run per frame.
        public void SimulationTick(float dt)
        {
            EnsureContainers();

            // Player hard-disable: stop drawing power and pause processing.
            if (!UserEnabled)
            {
                CurrentWattage = 0f;
                if (_power != null) _power.wattsPerSecond = 0f;
                return;
            }

            _offline.Touch();
            RouteOffGas();

            // Drive power draw.
            // 18.15.0-dev: an Efficiency module cuts the running draw.
            float wantWatts = (_current != null)
                ? baseWattsPerSecond * _current.powerDrawMultiplier * Modules.efficiencyMultiplier
                : idleWattsPerSecond;
            CurrentWattage = wantWatts;
            if (_power != null) _power.wattsPerSecond = wantWatts;

            if (!IsOnline) return;

            if (_current == null) _current = FindRecipe();
            if (_current == null) { _progress = 0; return; }
            if (OffGasStored >= Mathf.Max(1f, offGasBufferCapacity) - 0.01f) return;

            // 18.15.0-dev: a Speed module advances the cut faster.
            _progress += dt * Mathf.Max(0.01f, Modules.speedMultiplier);
            if (_progress >= EffectiveBatchTime(_current))
                CompleteBatch();
        }

        /// <summary>
        /// Swing every world dial needle to its tank's fill: -135 deg at empty,
        /// +135 deg at full — the same sweep the panel dials use. Needles ease
        /// toward the target so a filling tank reads as a moving needle rather
        /// than a teleport.
        /// </summary>
        private void UpdateGauges()
        {
            if (gaugeNeedles == null || gaugeNeedles.Count == 0 || (gaugeNeedles[0] == null && !_gaugesAutoWired))
                AutoWireGauges();
            if (gaugeNeedles == null || gaugeNeedles.Count == 0) return;
            var tanks = AllTanks();
            for (int i = 0; i < gaugeNeedles.Count; i++)
            {
                var needle = gaugeNeedles[i];
                if (needle == null) continue;
                int ti = TankIndexOf(i);
                if (ti < 0 || ti >= tanks.Length || tanks[ti] == null) continue;

                float f = Mathf.Clamp01(tanks[ti].Fill01);
                // -135° at empty (bottom-left / 7 o'clock), +135° at full (bottom-right / 5 o'clock)
                float target = Mathf.Lerp(-135f, 135f, f);
                float current = needle.localEulerAngles.z;
                if (current > 180f) current -= 360f;
                if (Mathf.Abs(Mathf.DeltaAngle(current, target)) <= 0.01f) continue;
                float step = Mathf.Max(1f, needleSwingDegPerSecond) * Time.deltaTime;
                float eased = Mathf.MoveTowardsAngle(current, target, step);
                needle.localRotation = Quaternion.Euler(0f, 0f, eased);
            }
        }

        private void SettleOfflineProduction(float seconds)
        {
            LastOfflineBatches = 0;
            OfflineCatchUpCapped = false;
            if (!UserEnabled || seconds <= 0f) return;
            if (_current == null) _current = FindRecipe();
            float work = seconds * Mathf.Max(0.01f, Modules.speedMultiplier);
            for (int i = 0; i < MaxOfflineBatches && work > 0f && _current != null; i++)
            {
                float duration = EffectiveBatchTime(_current);
                float needed = Mathf.Max(0f, duration - _progress);
                if (work < needed) { _progress += work; break; }
                work -= needed;
                _progress = duration;
                CompleteBatch();
                if (_progress >= duration) break;
                LastOfflineBatches++;
            }
            OfflineCatchUpCapped = LastOfflineBatches == MaxOfflineBatches && work > 0f && _current != null;
        }

        private float EffectiveBatchTime(ProcessingRecipe r)
            => Mathf.Max(0.1f, r.secondsPerBatch);

        // ── RECIPE ──────────────────────────────────────────────────────────
        private IFluidStore Fluids()
        {
            if (_fluidStore == null) _fluidStore = new PlantFluidStore();
            _fluidStore.Bind(AllTanks());
            return _fluidStore;
        }

        /// <summary>
        /// Fluid routing for the plant: the feed tank only ever supplies recipe
        /// inputs, and outputs only ever land in the six typed product tanks —
        /// never back in the feed. A full product therefore back-pressures the
        /// batch instead of contaminating the feed or mixing fractions.
        /// </summary>
        private sealed class PlantFluidStore : IFluidStore
        {
            private MachineFluidTank _feed;
            private readonly List<MachineFluidTank> _cuts = new();

            public void Bind(MachineFluidTank[] tanks)
            {
                _feed = tanks != null && tanks.Length > 0 ? tanks[0] : null;
                _cuts.Clear();
                if (tanks == null) return;
                for (int i = 1; i < tanks.Length; i++)
                    if (tanks[i] != null) _cuts.Add(tanks[i]);
            }

            public float Available(LiquidType type)
            {
                float n = 0f;
                if (_feed != null && _feed.liquid == type) n += _feed.stored;
                foreach (var t in _cuts) if (t.liquid == type) n += t.stored;
                return n;
            }

            public float SpaceFor(LiquidType type)
            {
                float n = 0f;
                foreach (var t in _cuts) n += t.SpaceFor(type);
                return n;
            }

            public float Draw(LiquidType type, float litres)
            {
                float drawn = 0f;
                if (_feed != null && _feed.liquid == type) drawn += _feed.Remove(litres);
                foreach (var t in _cuts)
                {
                    if (drawn >= litres) break;
                    if (t.liquid == type) drawn += t.Remove(litres - drawn);
                }
                return drawn;
            }

            public float Fill(LiquidType type, float litres)
            {
                float filled = 0f;
                foreach (var t in _cuts)
                {
                    if (filled >= litres) break;
                    filled += t.Add(type, litres - filled);
                }
                return filled;
            }
        }

        private ItemContainer[] InArr  => _inArr;
        private ItemContainer[] OutArr => _outArr;

        private ProcessingRecipe FindRecipe()
        {
            var fluids = Fluids();
            // If the player locked a recipe, only run that one.
            if (selectedRecipe != null)
                return CanBufferOffGas(selectedRecipe) && ProcessingExecutor.CanRun(selectedRecipe, InArr, OutArr, fluids)
                    ? selectedRecipe : null;
            for (int r = 0; r < knownRecipes.Count; r++)
            {
                var rec = knownRecipes[r];
                if (rec != null && CanBufferOffGas(rec) && ProcessingExecutor.CanRun(rec, InArr, OutArr, fluids)) return rec;
            }
            return null;
        }

        private bool CanBufferOffGas(ProcessingRecipe recipe)
            => CrudeOffGasYield(recipe) <= Mathf.Max(0f, Mathf.Max(1f, offGasBufferCapacity) - OffGasStored) + 0.001f;

        private static float CrudeOffGasYield(ProcessingRecipe recipe)
        {
            if (recipe?.fluidInputs == null) return 0f;
            float crude = 0f;
            foreach (var input in recipe.fluidInputs)
                if (input.liquid == LiquidType.CrudeOil) crude += Mathf.Max(0f, input.litres);
            return crude * 0.02f;
        }

        private void RouteOffGas()
        {
            if (OffGasStored <= 0.001f) return;
            var network = VoxelEngine.Gas.GasNetwork.Instance;
            var tank = network != null
                ? network.FindTankNear(transform.position, VoxelEngine.Gas.GasType.ExhaustGas, false, 3f)
                : null;
            if (tank == null) return;
            float sent = tank.TryAdd(VoxelEngine.Gas.GasType.ExhaustGas, OffGasStored);
            OffGasStored = Mathf.Max(0f, OffGasStored - sent);
        }

        /// <summary>Crude-derived off-gas waiting at the column for a connected gas line.</summary>
        public float TakeOffGas(float amount)
        {
            float taken = Mathf.Min(OffGasStored, Mathf.Max(0f, amount));
            OffGasStored -= taken;
            return taken;
        }

        private void CompleteBatch()
        {
            // Run via the shared executor (handles both item + fluid I/O). If output
            // space vanished mid-batch, pause until it frees up.
            if (!ProcessingExecutor.Run(_current, InArr, OutArr, Fluids()))
            {
                _progress = EffectiveBatchTime(_current);
                return;
            }
            // 18.15.0-dev: a socketed Yield module can hand one extra unit of the cut's main
            // product once the run has landed.
            VoxelEngine.Simulation.MachineModules.RollBonusUnit(Modules, outputC, _current.outputs);
            OffGasStored = Mathf.Min(Mathf.Max(1f, offGasBufferCapacity), OffGasStored + CrudeOffGasYield(_current));
            RouteOffGas();
            _progress = 0f;
            _current  = FindRecipe();
        }
    }
}
