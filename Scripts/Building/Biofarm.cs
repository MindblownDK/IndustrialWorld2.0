// Assets/Scripts/VoxelEngine/Building/Biofarm.cs
//
// Passive oxygen garden / biofarm. Slow, renewable O2 for offline survival.
// Requires power + water (fluid network) + biomass (farming products).
// Produces oxygen into nearby gas pipes / tanks.
//
// Design goals for 11.5:
//   • Expensive to build (steel, glass, circuits, biomass need)
//   • Needs physical space (large-ish prefab, prevents spam)
//   • Power + water + biomass = slow but reliable O2
//   • Slower than industrial electrolyser but renewable and offline-friendly
//   • Feeds gas tanks, cryobeds, life-support rooms via GasNetwork
//   • Water MUST be piped via WaterPipe + WaterTank network (no adjacent-tank cheat)

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Farming;
using VoxelEngine.Fluids;
using VoxelEngine.Gas;
using VoxelEngine.Items;
using VoxelEngine.Power;
using VoxelEngine.Transport;

namespace VoxelEngine.Building
{
    [RequireComponent(typeof(PlacedBlock))]
    [RequireComponent(typeof(PortConfig))]
    [RequireComponent(typeof(ItemPortRouting))]
    public class Biofarm : MonoBehaviour, IItemPortHost, VoxelEngine.Crafting.IMachineProcessState, VoxelEngine.Simulation.IMachine
    {
        [Header("Biofarm Tuning — expensive but reliable")]
        [Tooltip("Watts drawn while producing")]
        public float powerDraw = 65f;
        [Tooltip("Water litres consumed per second while producing")]
        public float waterConsumptionLps = 0.18f;
        [Tooltip("Oxygen units produced per second (slower than electrolyser)")]
        public float oxygenPerSecond = 0.55f;
        [Tooltip("Seconds of production per 1 biomass item")]
        public float secondsPerBiomass = 45f;
        [Tooltip("Internal oxygen buffer capacity")]
        public float bufferCapacity = 260f;

        [Header("Biomass Container")]
        public ItemContainer biomassInput;

        // Runtime state
        public float OxygenBuffer { get; private set; }
        public float BiomassTimeRemaining { get; private set; }
        public bool IsRunning { get; private set; }
        public string Status { get; private set; } = "Idle";
        public float LastOfflineOxygen { get; private set; }
        public float Buffer01 => bufferCapacity > 0 ? Mathf.Clamp01(OxygenBuffer / bufferCapacity) : 0f;

        // ── IMachine ──────────────────────────────────────────────────
        public string MachineName => "Biofarm";
        public bool IsActive => IsRunning;
        public bool IsOnline => _power == null || _power.IsPowered;
        public float Progress01 => Buffer01;
        public float CurrentWattage { get; private set; }
        public bool UserEnabled { get; set; } = true;

        private PowerConsumer _power;
        private float _pushTimer;
        private float _waterCheckTimer;
        private bool _hasWaterConnection;
        private float _offlinePendingSeconds;
        [SerializeField] private VoxelEngine.Simulation.OfflineClock _offline;

        private PortConfig _portConfig;
        private ItemPortContainer[] _portContainers;

        private static readonly Collider[] s_waterProbe = new Collider[24];

        private void Awake()
        {
            EnsureContainers();
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            _power = GetComponent<PowerConsumer>();
        }

        private void OnEnable()
        {
            VoxelEngine.Simulation.SimulationTickManager.EnsureInstance();
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Register(this, this);
            _offlinePendingSeconds += _offline.Claim();
        }

        private void OnDisable()
        {
            VoxelEngine.Simulation.SimulationTickManager.Instance?.Unregister(this);
            _offline.Touch();
        }

        public void CaptureProcessState(VoxelEngine.Crafting.MachineProcessState state)
        {
            if (state == null) return;
            EnsureContainers();
            if (isActiveAndEnabled) _offline.Touch();
            state.SetExtra("biofarmOxygen", OxygenBuffer);
            state.SetExtra("biofarmFuelSeconds", BiomassTimeRemaining);
            state.SetExtra("biofarmOfflineElapsed", (float)Mathf.Min((float)_offline.ElapsedRaw,
                (float)VoxelEngine.Simulation.OfflineClock.MaxCatchUpSeconds));
            state.SetExtra("biofarmPendingSeconds", _offlinePendingSeconds);
            state.SetExtra("userEnabled", UserEnabled ? 1f : 0f);
        }

        public void RestoreProcessState(VoxelEngine.Crafting.MachineProcessState state)
        {
            if (state == null) return;
            EnsureContainers();
            UserEnabled = state.GetExtra("userEnabled", 1f) > 0.5f;
            OxygenBuffer = Mathf.Clamp(state.GetExtra("biofarmOxygen", OxygenBuffer), 0f, Mathf.Max(0f, bufferCapacity));
            BiomassTimeRemaining = Mathf.Max(0f, state.GetExtra("biofarmFuelSeconds", BiomassTimeRemaining));
            float elapsed = Mathf.Clamp(state.GetExtra("biofarmOfflineElapsed", 0f), 0f,
                (float)VoxelEngine.Simulation.OfflineClock.MaxCatchUpSeconds);
            _offline.lastServicedAt = VoxelEngine.Simulation.OfflineClock.Now - elapsed;
            _offlinePendingSeconds = Mathf.Max(0f, state.GetExtra("biofarmPendingSeconds", 0f)) + _offline.Claim();
        }

        private void SettleOfflineProduction(float seconds)
        {
            LastOfflineOxygen = 0f;
            if (!UserEnabled || seconds <= 0f || oxygenPerSecond <= 0f || bufferCapacity <= OxygenBuffer) return;

            float availableFuel = BiomassTimeRemaining;
            for (int i = 0; i < biomassInput.Size; i++)
            {
                var slot = biomassInput.GetSlot(i);
                if (slot != null && !slot.IsEmpty && IsBiomass(slot.item))
                    availableFuel += slot.count * Mathf.Max(0f, secondsPerBiomass);
            }
            float targetSeconds = Mathf.Min(seconds, Mathf.Min(availableFuel,
                (bufferCapacity - OxygenBuffer) / oxygenPerSecond));
            if (targetSeconds <= 0f) return;

            float waterUsed = ConsumePipedWaterUpTo(targetSeconds * Mathf.Max(0f, waterConsumptionLps));
            float producedSeconds = waterConsumptionLps > 0f
                ? Mathf.Min(targetSeconds, waterUsed / waterConsumptionLps)
                : targetSeconds;
            if (producedSeconds <= 0f) return;

            while (BiomassTimeRemaining < producedSeconds && TryConsumeBiomassItem()) { }
            if (BiomassTimeRemaining < producedSeconds) return;
            BiomassTimeRemaining -= producedSeconds;
            LastOfflineOxygen = Mathf.Min(bufferCapacity - OxygenBuffer, oxygenPerSecond * producedSeconds);
            OxygenBuffer += LastOfflineOxygen;
            Status = $"Offline +{LastOfflineOxygen:0.#} O₂";
        }

        private float ConsumePipedWaterUpTo(float litres)
        {
            if (litres <= 0f) return 0f;
            float taken = 0f;
            int hitCount = Physics.OverlapSphereNonAlloc(transform.position, 3.5f, s_waterProbe, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hitCount && taken < litres; i++)
            {
                var col = s_waterProbe[i];
                s_waterProbe[i] = null;
                if (col == null || col.gameObject == gameObject) continue;
                var node = col.GetComponent<FluidNode>();
                if (node == null || node.Kind != FluidNodeKind.Pipe || node.network == null) continue;
                foreach (var connected in node.network.nodes)
                {
                    if (connected is not WaterTank tank || tank.liquidType != LiquidType.Water) continue;
                    taken += tank.TakeSome(Mathf.Min(litres - taken, tank.water));
                    if (taken >= litres) return taken;
                }
            }
            return taken;
        }

        public void EnsureContainers()
        {
            if (biomassInput == null) biomassInput = new ItemContainer("Biomass Input", 4);
            else biomassInput.Resize(4);
            biomassInput.AcceptFilter = (item, wanted) => IsBiomass(item) ? wanted : 0;
        }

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
            _portContainers ??= new ItemPortContainer[1];
            _portContainers[0] = new ItemPortContainer("Biomass Input", biomassInput, canInput: true, canOutput: false);
            return _portContainers;
        }

        // Driven by SimulationTickManager on a fixed tick (audit 18.35.1 #11): the biofarm's
        // water probe, biomass feed, oxygen production and tank push no longer run per frame.
        // The 1.2 s water re-check and 0.5 s oxygen-push cadence are preserved by accumulating dt.
        public void SimulationTick(float dt)
        {
            EnsureContainers();

            // Player hard-disable: stop producing and report zero draw.
            if (!UserEnabled)
            {
                IsRunning = false;
                Status = "Disabled";
                CurrentWattage = 0f;
                return;
            }

            _waterCheckTimer += dt;
            if (_waterCheckTimer >= 1.2f)
            {
                _waterCheckTimer = 0f;
                _hasWaterConnection = CheckWaterPiped();
                if (_offlinePendingSeconds > 0f)
                {
                    float pending = _offlinePendingSeconds;
                    _offlinePendingSeconds = 0f;
                    if (_hasWaterConnection) SettleOfflineProduction(pending);
                }
            }

            bool hasPower = _power == null || _power.IsPowered;
            if (!hasPower)
            {
                IsRunning = false;
                Status = "No Power";
                CurrentWattage = 0f;
                return;
            }

            if (!_hasWaterConnection)
            {
                IsRunning = false;
                Status = "No Piped Water";
                CurrentWattage = 0f;
                return;
            }

            if (BiomassTimeRemaining <= 0f)
            {
                if (!TryConsumeBiomassItem())
                {
                    IsRunning = false;
                    Status = "No Biomass";
                    CurrentWattage = 0f;
                    return;
                }
            }

            if (OxygenBuffer >= bufferCapacity - 0.01f)
            {
                IsRunning = false;
                Status = "Oxygen Full";
                CurrentWattage = 0f;
            }
            else
            {
                IsRunning = true;
                Status = "Producing";
                CurrentWattage = powerDraw;

                float needWater = waterConsumptionLps * dt;
                if (!ConsumePipedWater(needWater))
                {
                    IsRunning = false;
                    Status = "No Piped Water";
                    _hasWaterConnection = false;
                    CurrentWattage = 0f;
                    return;
                }

                BiomassTimeRemaining -= dt;
                float produced = oxygenPerSecond * dt;
                OxygenBuffer = Mathf.Min(bufferCapacity, OxygenBuffer + produced);
            }

            _pushTimer += dt;
            if (_pushTimer >= 0.5f)
            {
                _pushTimer = 0f;
                PushOxygen();
            }
        }

        private bool TryConsumeBiomassItem()
        {
            if (biomassInput == null) return false;
            for (int i = 0; i < biomassInput.Size; i++)
            {
                var slot = biomassInput.GetSlot(i);
                if (slot == null || slot.IsEmpty) continue;
                if (!IsBiomass(slot.item)) continue;
                if (biomassInput.Remove(slot.item, 1) > 0)
                {
                    BiomassTimeRemaining += secondsPerBiomass;
                    return true;
                }
            }
            return false;
        }

        private bool IsBiomass(ItemDefinition item)
        {
            if (item == null) return false;
            if (item is FoodItem) return true;
            if (item is SeedItem) return true;
            string id = item.itemId?.ToLowerInvariant() ?? "";
            if (id.Contains("biomass") || id.Contains("organic") || id.Contains("wheat") || id.Contains("corn") || id.Contains("carrot") || id.Contains("fiber") || id.Contains("algae") || id.Contains("compost"))
                return true;
            if (!string.IsNullOrEmpty(item.category) && item.category.ToLowerInvariant().Contains("farm"))
                return true;
            return false;
        }

        // Water MUST come via WaterPipe network that contains a WaterTank.
        // Adjacent tanks without a pipe are intentionally ignored.
        private bool CheckWaterPiped()
        {
            int hitCount = Physics.OverlapSphereNonAlloc(transform.position, 3.5f, s_waterProbe, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hitCount; i++)
            {
                var col = s_waterProbe[i];
                s_waterProbe[i] = null;
                if (col == null) continue;
                if (col.gameObject == gameObject) continue;
                var node = col.GetComponent<FluidNode>();
                if (node == null) continue;
                if (node.Kind != FluidNodeKind.Pipe) continue; // need a pipe near biofarm
                if (node.network == null) continue;
                foreach (var n in node.network.nodes)
                    if (n is WaterTank t && t.liquidType == LiquidType.Water && t.water > 1f)
                        return true;
            }
            return false;
        }

        private bool ConsumePipedWater(float litres)
        {
            int hitCount = Physics.OverlapSphereNonAlloc(transform.position, 3.5f, s_waterProbe, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hitCount; i++)
            {
                var col = s_waterProbe[i];
                s_waterProbe[i] = null;
                if (col == null) continue;
                if (col.gameObject == gameObject) continue;
                var node = col.GetComponent<FluidNode>();
                if (node == null) continue;
                if (node.Kind != FluidNodeKind.Pipe) continue;
                if (node.network == null) continue;
                foreach (var n in node.network.nodes)
                {
                    if (n is WaterTank t && t.liquidType == LiquidType.Water && t.water >= litres)
                    {
                        t.TakeSome(litres);
                        return true;
                    }
                }
            }
            return false;
        }

        private void PushOxygen()
        {
            if (OxygenBuffer <= 0.01f) return;
            var tank = GasNetwork.Instance?.FindTankNear(transform.position, GasType.Oxygen, false);
            if (tank != null)
            {
                float pushed = tank.TryAdd(GasType.Oxygen, OxygenBuffer);
                OxygenBuffer -= pushed;
            }
        }

        public void EnsureContainersPublic() => EnsureContainers();
    }
}
