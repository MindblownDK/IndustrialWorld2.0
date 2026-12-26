// Assets/Scripts/VoxelEngine/Crafting/OilRefinery.cs
//
// Industrial Oil Refinery — the legacy multi-recipe processor of the refined-oil
// era. Built around ProcessingRecipe (N inputs / M outputs): two fluid tanks
// (an auto-typing input tank and an auto-typing output tank) plus item slots for
// recipes that also take or make items (plastic, etc.).
//
// Layout:
//   * 2 input slots / 4 output slots (item side)
//   * 2 upgrade slots (Speed / Efficiency, same item type as ElectricFurnace)
//   * 1 input fluid tank + 1 output fluid tank (both auto-type)
//   * Co-located PowerConsumer (auto-added in Awake)
//
// NOTE (9.38.0-dev): crude conversion now lives ONLY in the dedicated
// DistillationPlant block — see Scripts/Crafting/DistillationPlant.cs. The
// refinery is a plastics and legacy-stock machine: it runs the refined-oil
// plastic recipe and the naphtha-fed plastic recipe the plant's research
// unlocks. Refine Crude Oil, Distil Heavy Fuel Oil and Distil Marine Gas Oil
// are no longer attached here (or on the ship refinery) — the recipe ASSETS are
// kept, because saves that already hold them keep running, and Step 69 detaches
// them from both prefabs. Old saves and placed refineries keep working.
//
// Behaviour:
//   * Each tick picks the first recipe in knownRecipes where ALL inputs
//     are present and every output has at least one slot with space.
//   * Consumes inputs at batch start, produces outputs at batch end.
//   * Pulls baseWattsPerSecond * recipe.powerDrawMultiplier * efficiency
//     while a batch is in progress; idleWattsPerSecond otherwise.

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
    public class OilRefinery : MonoBehaviour, IItemPortHost, IMachineProcessState, VoxelEngine.Simulation.IMachine
    {
        public const int INPUT_SLOTS   = 2;
        public const int OUTPUT_SLOTS  = 4;
        public const int UPGRADE_SLOTS = 2;

        [Header("Recipes")]
        public List<ProcessingRecipe> knownRecipes = new();

        [Header("Containers (auto-created)")]
        public ItemContainer inputC;
        public ItemContainer outputC;
        public ItemContainer upgradeC;

        [Header("Fluid Tanks")]
        [Tooltip("Input tank. Auto-typed: adopts whatever feed liquid is poured in first (crude, refined oil, or naphtha for the plastic feed).")]
        public MachineFluidTank fluidIn  = new MachineFluidTank("Fluid In",  2000f, LiquidType.CrudeOil,   autoType: true);
        [Tooltip("Output tank. Auto-typed: adopts whatever liquid the running recipe produces first (Refined Oil, Heavy Fuel Oil, MGO).")]
        public MachineFluidTank fluidOut = new MachineFluidTank("Fluid Out", 2000f, LiquidType.RefinedOil, autoType: true);

        private readonly MachineFluidTank[] _fluidTankView = new MachineFluidTank[2];
        private readonly ItemContainer[] _inArr = new ItemContainer[1], _outArr = new ItemContainer[1];
        private MachineFluidStore _fluidStore;
        [SerializeField] private VoxelEngine.Simulation.OfflineClock _offline;
        private const int MaxOfflineBatches = 512;
        public IReadOnlyList<MachineFluidTank> FluidTanks
        {
            get { _fluidTankView[0] = fluidIn; _fluidTankView[1] = fluidOut; return _fluidTankView; }
        }

        [Header("Tuning")]
        [Tooltip("Base watts/s drawn while a batch is in progress. Multiplied by recipe.powerDrawMultiplier and efficiency upgrades.")]
        public float baseWattsPerSecond = 400f;
        [Tooltip("Watts/s drawn while idle.")]
        public float idleWattsPerSecond = 20f;

        // Runtime
        private ProcessingRecipe _current;
        private float _progress;
        private PowerConsumer _power;

        public float Progress01           => _current == null ? 0 : _progress / EffectiveBatchTime(_current);
        public ProcessingRecipe Current   => _current;
        public bool  IsOnline             => _power != null && _power.IsPowered;
        public float CurrentWattage       { get; private set; }
        public float SpeedMultiplier      { get; private set; } = 1f;
        public float EfficiencyMultiplier { get; private set; } = 1f;
        /// <summary>18.15.0-dev: every socketed module, read once per container change.</summary>
        public VoxelEngine.Simulation.MachineModuleProfile Modules { get; private set; }
            = VoxelEngine.Simulation.MachineModuleProfile.Identity;
        public int LastOfflineBatches { get; private set; }
        public bool OfflineCatchUpCapped { get; private set; }

        // ── IMachine ──────────────────────────────────────────────────
        public string MachineName => "Oil Refinery";
        public bool IsActive => _current != null && _progress > 0f;
        public bool UserEnabled { get; set; } = true;

        private void Awake()
        {
            EnsureContainers();
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            _power = GetComponent<PowerConsumer>();
            if (_power == null) _power = gameObject.AddComponent<PowerConsumer>();
            _power.connectRadius = 1.8f;

            upgradeC.OnChanged += RecalculateUpgrades;
            RecalculateUpgrades();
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

        private void OnDestroy()
        {
            if (upgradeC != null) upgradeC.OnChanged -= RecalculateUpgrades;
        }

        public void EnsureContainers()
        {
            if (inputC   == null) inputC   = new ItemContainer("Inputs",   INPUT_SLOTS);   else inputC.Resize(INPUT_SLOTS);
            if (outputC  == null) outputC  = new ItemContainer("Outputs", OUTPUT_SLOTS);  else outputC.Resize(OUTPUT_SLOTS);
            _inArr[0] = inputC;
            _outArr[0] = outputC;
            // 18.15.0-dev: shared module system sizes the slots and installs the role filter.
            upgradeC = VoxelEngine.Simulation.MachineModules.Prepare(
                upgradeC, "Upgrades", UPGRADE_SLOTS, MachineModuleSupport.All);
        }

        // ── Machine process persistence (9.57.0-dev) ────────────────────────
        // Both fluid tanks, the batch in progress and the player's locked recipe.
        // The upgrade slots are saved as containers like every other machine's, and
        // refilling them re-fires ItemContainer.OnChanged, so the speed and
        // efficiency multipliers are recomputed on restore without extra plumbing.

        public void CaptureProcessState(MachineProcessState state)
        {
            if (state == null) return;
            EnsureContainers();
            state.recipeName = MachineProcessPersistence.NameOf(_current);
            state.selectedRecipeName = MachineProcessPersistence.NameOf(selectedRecipe);
            state.progressSeconds = Mathf.Max(0f, _progress);
            if (isActiveAndEnabled) _offline.Touch();
            state.SetText("offlineClock", _offline.lastServicedAt.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            state.SetExtra("userEnabled", UserEnabled ? 1f : 0f);
            MachineProcessPersistence.CaptureTanks(state, FluidTanks);
        }

        public void RestoreProcessState(MachineProcessState state)
        {
            if (state == null) return;
            EnsureContainers();

            MachineProcessPersistence.RestoreTanks(state, FluidTanks);

            selectedRecipe = MachineProcessPersistence.Resolve(knownRecipes, state.selectedRecipeName, nameof(OilRefinery));
            _current = MachineProcessPersistence.Resolve(knownRecipes, state.recipeName, nameof(OilRefinery));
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

        // Driven by SimulationTickManager on a fixed tick instead of per-frame Update(),
        // so the refinery no longer pays a per-frame cost for every placed block (audit 18.35.1 #11).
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

            // Drive power draw.
            float wantWatts = (_current != null)
                ? baseWattsPerSecond * _current.powerDrawMultiplier * EfficiencyMultiplier
                : idleWattsPerSecond;
            CurrentWattage = wantWatts;
            if (_power != null) _power.wattsPerSecond = wantWatts;

            if (!IsOnline) return;

            if (_current == null) _current = FindRecipe();
            if (_current == null) { _progress = 0; return; }

            _progress += dt * SpeedMultiplier;
            if (_progress >= EffectiveBatchTime(_current))
                CompleteBatch();
        }

        private void SettleOfflineProduction(float seconds)
        {
            LastOfflineBatches = 0;
            OfflineCatchUpCapped = false;
            if (!UserEnabled || seconds <= 0f) return;
            if (_current == null) _current = FindRecipe();
            float work = seconds * Mathf.Max(0.01f, SpeedMultiplier);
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

        // ============================================================
        //                          UPGRADES
        // ============================================================
        private void RecalculateUpgrades()
        {
            Modules = VoxelEngine.Simulation.MachineModules.Read(upgradeC);
            SpeedMultiplier      = Modules.speedMultiplier;
            EfficiencyMultiplier = Modules.efficiencyMultiplier;
        }

        // ============================================================
        //                           RECIPE
        // ============================================================
        private IFluidStore Fluids()
        {
            var tanks = FluidTanks;
            return _fluidStore ??= new MachineFluidStore(tanks);
        }

        private ItemContainer[] InArr  => _inArr;
        private ItemContainer[] OutArr => _outArr;

        /// <summary>Player-selected recipe (from the UI). Null = auto-pick the first runnable.</summary>
        [System.NonSerialized] public ProcessingRecipe selectedRecipe;

        private ProcessingRecipe FindRecipe()
        {
            var fluids = Fluids();
            // If the player locked a recipe, only run that one.
            if (selectedRecipe != null)
                return ProcessingExecutor.CanRun(selectedRecipe, InArr, OutArr, fluids) ? selectedRecipe : null;
            for (int r = 0; r < knownRecipes.Count; r++)
            {
                var rec = knownRecipes[r];
                if (rec != null && ProcessingExecutor.CanRun(rec, InArr, OutArr, fluids)) return rec;
            }
            return null;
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
            // 18.15.0-dev: a socketed Yield module can hand one extra unit of the batch's
            // main product after a successful run.
            VoxelEngine.Simulation.MachineModules.RollBonusUnit(Modules, outputC, _current.outputs);
            _progress = 0f;
            _current  = FindRecipe();
        }
    }
}
