// Assets/Scripts/VoxelEngine/Crafting/ElectricFurnace.cs
//
// Power-driven smelter:
//   * 1 input slot + 4 OUTPUT slots (parallel batch output)
//   * No fuel slot — power comes from a co-located PowerConsumer
//   * Online/Offline status driven by power network
//   * Accepts upgrade modules (Speed / Efficiency) via dedicated upgrade slots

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
    public class ElectricFurnace : MonoBehaviour, IItemPortHost, IMachineProcessState, VoxelEngine.Simulation.IMachine
    {
        [Header("Recipes")]
        public List<SmeltingRecipe> knownRecipes = new();

        [Header("Containers (auto-created)")]
        public ItemContainer inputC;
        public ItemContainer outputC;
        public ItemContainer upgradeC;     // 4 slots — accepts Speed / Efficiency upgrades

        [Header("Tuning")]
        [Tooltip("Base watts/s drawn while smelting. Modified by efficiency upgrades.")]
        public float baseWattsPerSecond = 200f;
        [Tooltip("Watts/s drawn while idle (heating element kept warm).")]
        public float idleWattsPerSecond = 5f;

        /// <summary>
        /// Player-controlled hard-disable toggle. When false, the furnace
        /// stops drawing power and pauses smelting. Exposed via the UI's
        /// ENABLED pill to the left of the status badge.
        /// </summary>
        public bool userEnabled = true;

        [Tooltip("When on, the furnace auto-pulls smeltable items from nearby chests/containers into its input.")]
        public bool autoPull = false;
        [Tooltip("Radius (m) to scan for source containers when auto-pull is on.")]
        public float autoPullRadius = 4f;
        private float _pullTimer;

        // Runtime
        private SmeltingRecipe _current;
        private float _smeltProgress;
        private PowerConsumer _power;
        private CraftingStation _station;

        public float SmeltProgress01     => _current == null ? 0 : _smeltProgress / EffectiveSmeltTime(_current);
        public float CurrentWattage      { get; private set; }
        public bool  IsOnline            => _power != null && _power.IsPowered;
        public SmeltingRecipe Current    => _current;
        public float SpeedMultiplier     { get; private set; } = 1f;
        public float EfficiencyMultiplier{ get; private set; } = 1f;
        /// <summary>18.15.0-dev: every socketed module, read once per container change.</summary>
        public VoxelEngine.Simulation.MachineModuleProfile Modules { get; private set; }
            = VoxelEngine.Simulation.MachineModuleProfile.Identity;

        public const int OUTPUT_SLOTS  = 4;
        public const int UPGRADE_SLOTS = 4;
        private static readonly Collider[] s_pullProbe = new Collider[24];

        // ── IMachine ──────────────────────────────────────────────────
        public string MachineName => "Electric Furnace";
        public bool IsActive => _current != null && IsOnline && userEnabled;
        public float Progress01 => SmeltProgress01;
        public bool UserEnabled
        {
            get => userEnabled;
            set => userEnabled = value;
        }

        private void Awake()
        {
            EnsureContainers();
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();

            _station = GetComponent<CraftingStation>();
            var ports = GetComponent<PortConfig>();
            if (ports != null) ports.showPortIndicators = false;
            _power   = GetComponent<PowerConsumer>();
            if (_power == null) _power = gameObject.AddComponent<PowerConsumer>();
            _power.connectRadius = 1.6f;

            upgradeC.OnChanged += RecalculateUpgrades;
            RecalculateUpgrades();
        }

        private void OnEnable()
        {
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Register(this, this);
        }

        private void OnDisable()
        {
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Unregister(this);
        }

        private void OnDestroy()
        {
            if (upgradeC != null) upgradeC.OnChanged -= RecalculateUpgrades;
        }

        public void EnsureContainers()
        {
            if (inputC   == null) inputC   = new ItemContainer("Input",   1);             else inputC.Resize(1);
            if (outputC  == null) outputC  = new ItemContainer("Outputs", OUTPUT_SLOTS);  else outputC.Resize(OUTPUT_SLOTS);
            // 18.15.0-dev: shared module system installs the role filter here, so a quarry
            // upgrade or an engine module can no longer take a furnace slot for nothing.
            upgradeC = VoxelEngine.Simulation.MachineModules.Prepare(
                upgradeC, "Upgrades", UPGRADE_SLOTS, MachineModuleSupport.All);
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
            _portContainers[0] = new ItemPortContainer("Input",   inputC,  canInput: true,  canOutput: false);
            _portContainers[1] = new ItemPortContainer("Outputs", outputC, canInput: false, canOutput: true);
            return _portContainers;
        }

        // Driven by SimulationTickManager on a fixed tick (18.38.0) instead of per-frame Update().
        public void SimulationTick(float dt)
        {
            EnsureContainers();

            // Player has hard-disabled the furnace — draw nothing, smelt nothing.
            if (!userEnabled)
            {
                CurrentWattage = 0f;
                if (_power != null) _power.wattsPerSecond = 0f;
                return;
            }

            // Drive the PowerConsumer's draw — idle if not smelting, full when active.
            float wantWattage = (_current != null) ? baseWattsPerSecond * EfficiencyMultiplier : idleWattsPerSecond;
            CurrentWattage = wantWattage;
            if (_power != null) _power.wattsPerSecond = wantWattage;

            // Pause if offline.
            if (!IsOnline) { ReportStallChange(); return; }

            // Auto-pull smeltable items from nearby containers into the input slot.
            if (autoPull)
            {
                _pullTimer += dt;
                if (_pullTimer >= 0.5f) { _pullTimer = 0f; AutoPullSmeltables(); }
            }

            // Pick a recipe matching the current input.
            if (_current == null) _current = FindRecipeForInput();
            if (_current == null) { _smeltProgress = 0; ReportStallChange(); return; }

            ReportStallChange();
            _smeltProgress += dt * SpeedMultiplier;
            if (_smeltProgress >= EffectiveSmeltTime(_current))
                CompleteOneBatch();
        }

        private float EffectiveSmeltTime(SmeltingRecipe r) => r.smeltSeconds; // SpeedMultiplier already accelerates progress

        // Pull smeltable items from nearby chests into the input slot (auto-pull mode).
        private void AutoPullSmeltables()
        {
            var slot = inputC.GetSlot(0);
            // If the input already holds something the furnace can smelt, only top it up.
            ItemDefinition wanted = !slot.IsEmpty ? slot.item : null;

            int hitCount = Physics.OverlapSphereNonAlloc(transform.position, autoPullRadius, s_pullProbe);
            try
            {
                for (int h = 0; h < hitCount; h++)
                {
                    var col = s_pullProbe[h];
                    if (col == null) continue;
                    var chest = col.GetComponentInParent<VoxelEngine.Building.Chest>();
                    if (chest == null || chest.container == null) continue;

                    for (int i = 0; i < chest.container.Size; i++)
                    {
                        var s = chest.container.GetSlot(i);
                        if (s == null || s.IsEmpty || s.item == null) continue;
                        if (wanted != null && !ItemIdentity.Same(s.item, wanted)) continue;
                        if (!IsSmeltable(s.item)) continue;
                        if (!inputC.HasSpace(s.item, 1)) return;

                        int take = Mathf.Min(s.count, ItemStack.MaxItemsPerStack(s.item));
                        int moved = chest.container.Remove(s.item, take);
                        if (moved > 0)
                        {
                            var leftover = inputC.Insert(new ItemStack(s.item, moved));
                            if (leftover != null && !leftover.IsEmpty) chest.container.Insert(leftover);
                            return; // one transfer per tick
                        }
                    }
                }
            }
            finally
            {
                for (int h = 0; h < hitCount; h++) s_pullProbe[h] = null;
            }
        }

        private bool IsSmeltable(ItemDefinition item)
        {
            foreach (var r in knownRecipes)
                if (r != null && ItemIdentity.Same(r.input, item)) return true;
            return false;
        }

        // ============================================================
        //                       Upgrades
        // ============================================================
        private void RecalculateUpgrades()
        {
            Modules = VoxelEngine.Simulation.MachineModules.Read(upgradeC);
            SpeedMultiplier      = Modules.speedMultiplier;
            EfficiencyMultiplier = Modules.efficiencyMultiplier;
        }

        // ============================================================
        //   10.2.0-dev — batch, progress and the player's own switches survive a reload
        // ============================================================
        // The furnace came back mid-batch with progress lost and both player
        // switches reset to their prefab defaults, so a disabled furnace started
        // drawing power again on reload and an auto-pulling one stopped pulling.
        // The record is additive: a save written before this round has no payload
        // and the furnace keeps the defaults its prefab gave it.
        private const string UserEnabledKey = "userEnabled";
        private const string AutoPullKey    = "autoPull";

        public void CaptureProcessState(MachineProcessState state)
        {
            if (state == null) return;
            state.recipeName = _current != null ? _current.name : string.Empty;
            state.progressSeconds = Mathf.Max(0f, _smeltProgress);
            // Both switches are written every save rather than only when they differ
            // from a default, so a reload can never confuse "the player turned this
            // off" with "this record predates the switch".
            state.SetExtra(UserEnabledKey, userEnabled ? 1f : 0f);
            state.SetExtra(AutoPullKey, autoPull ? 1f : 0f);
        }

        public void RestoreProcessState(MachineProcessState state)
        {
            if (state == null || state.IsEmpty) return;

            userEnabled = state.GetExtraBool(UserEnabledKey, userEnabled);
            autoPull = state.GetExtraBool(AutoPullKey, autoPull);

            var recipe = MachineProcessPersistence.Resolve(knownRecipes, state.recipeName, "ElectricFurnace");
            _current = recipe != null ? recipe : FindRecipeForInput();
            float seconds = _current != null ? EffectiveSmeltTime(_current) : 0f;
            _smeltProgress = MachineProcessPersistence.ClampOr(state.progressSeconds, 0f, seconds, 0f);
        }

        // ============================================================
        //   11.0.0-dev — say why the furnace is not smelting
        // ============================================================
        // An electric furnace has one more way to stand still than a fuel furnace — it
        // needs the network — and a panel that shows nothing while it waits is
        // indistinguishable from a broken machine. This names the actual cause.
        private string _lastStallReason = string.Empty;

        /// <summary>Why the furnace is not making progress right now. Empty when it is smelting.</summary>
        public string StallReason
        {
            get
            {
                if (!userEnabled) return "Switched off";
                if (!IsOnline) return "No power";
                if (inputC == null || inputC.GetSlot(0).IsEmpty) return "No input";
                if (_current == null) return "No recipe for this input";
                if (!outputC.HasSpace(_current.output, _current.outputCount)) return "Outputs full";
                return string.Empty;
            }
        }

        /// <summary>Log the stall reason the first time it appears and whenever it changes.</summary>
        private void ReportStallChange()
        {
            string reason = StallReason;
            if (reason == _lastStallReason) return;
            _lastStallReason = reason;
            if (string.IsNullOrEmpty(reason)) return;
            int inputCount = inputC != null ? inputC.GetSlot(0).count : 0;
            string inputName = inputC != null && inputC.GetSlot(0).item != null ? inputC.GetSlot(0).item.name : "nothing";
            int assigned = knownRecipes != null ? knownRecipes.Count : 0;
            int broken = CountBrokenRecipes();
            string recipes = assigned == 0
                ? "no smelting recipe is assigned to this furnace — run the industrial content setup step"
                : broken > 0
                    ? $"{assigned} smelting recipe(s) assigned but {broken} of them have no input or output item, so they can never match — re-run the setup step that authors them to repair the links"
                    : $"{assigned} smelting recipe(s) assigned, all linked";
            Debug.Log($"[ElectricFurnace] Not smelting: {reason}. Input slot holds {inputCount} x {inputName}; {recipes}.");
        }

        // ============================================================
        //                       Smelting
        // ============================================================
        /// <summary>
        /// How many assigned recipes could never match anything: a recipe with no input
        /// item is skipped by <see cref="FindRecipeForInput"/>, and one with no output
        /// could not complete a batch. This is the difference between "this furnace was
        /// never given recipes" and "its recipes lost their links" — the first needs them
        /// assigned, the second needs the authoring step re-run.
        /// </summary>
        private int CountBrokenRecipes()
        {
            if (knownRecipes == null) return 0;
            int broken = 0;
            foreach (var r in knownRecipes)
                if (r == null || r.input == null || r.output == null) broken++;
            return broken;
        }

        /// <summary>
        /// True when at least one assigned recipe lost its input or output link. The panel
        /// uses this to tell the player which setup step repairs it instead of showing a
        /// bare "no recipe" line.
        /// </summary>
        public bool HasBrokenRecipes => CountBrokenRecipes() > 0;

        private SmeltingRecipe FindRecipeForInput()
        {
            var slot = inputC.GetSlot(0);
            if (slot.IsEmpty) return null;
            foreach (var r in knownRecipes)
            {
                if (r == null || r.input == null) continue;
                // 17.26.0-dev: research-gated smelts (steel, brass) are skipped until
                // their alloy node is finished - the furnace simply has no recipe for
                // the input yet, exactly as if the ore were unknown.
                if (!r.IsAvailable) continue;
                // Identity, not reference: the same logical ore exists as more than one
                // asset in the project, and a stack from the "other" one must still smelt.
                if (ItemIdentity.Same(r.input, slot.item) && slot.count >= r.inputCount) return r;
            }
            return null;
        }

        private void CompleteOneBatch()
        {
            // Verify any output slot has space.
            if (!outputC.HasSpace(_current.output, _current.outputCount))
            {
                _smeltProgress = EffectiveSmeltTime(_current); // pause until output drained
                return;
            }
            inputC.Remove(_current.input, _current.inputCount);
            VoxelEngine.Simulation.ProductionStatsTracker.RecordConsumed(_current.input, _current.inputCount);
            outputC.Insert(new ItemStack(_current.output, _current.outputCount));
            VoxelEngine.Simulation.ProductionStatsTracker.RecordProduced(_current.output, _current.outputCount);
            // 18.15.0-dev: a socketed Yield module can hand one extra smelted unit per batch.
            VoxelEngine.Simulation.MachineModules.RollBonusUnit(
                Modules, outputC, _current.output, _current.outputCount);
            _smeltProgress = 0f;
            _current = FindRecipeForInput();
        }
    }
}
