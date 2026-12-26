// Assets/Scripts/VoxelEngine/GridSystem/GridPortableReactor.cs
//
// Ship-mountable version of the portable nuclear reactor.
// Provides power to the grid. Uses LEU pellets + ice.

using UnityEngine;
using VoxelEngine.Items;

namespace VoxelEngine.GridSystem
{
    public class GridPortableReactor : GridBlock, VoxelEngine.Thermal.IHeatSourceBlock
    {
        [Header("Reactor")]
        public ItemDefinition leuPelletItem;
        public ItemDefinition iceItem;
        public ItemDefinition wasteItem;
        public float pelletBurnTime = 300f;
        public int icePerPellet = 2;
        public float wattsOutput = 800f;

        public ItemContainer fuelC;
        public ItemContainer iceC;
        public ItemContainer wasteC;

        public float FuelRemaining01 { get; private set; } = 1f;
        public bool IsRunning { get; private set; }

        public override float PowerOutput => Enabled && IsRunning ? wattsOutput : 0f;

        // ── Heat source (9.31.0) ─────────────────────────────────────────────
        // The pellet reactor is shielded, so its casing stays comparatively mild, but
        // it never stops radiating while a pellet burns: a reactor boxed into a hull
        // with no air gap slowly cooks its neighbours.
        public float SelfHeatC => Enabled && IsRunning ? VoxelEngine.Thermal.ThermalRules.PortableReactorSelfHeatC : 0f;
        public float NeighbourHeatC => Enabled && IsRunning ? VoxelEngine.Thermal.ThermalRules.PortableReactorNeighbourHeatC : 0f;

        private float _burnTimer;
        private float _tickAccum;
        private const float TickInterval = 0.2f;

        public const int FUEL_SLOTS = 2;
        public const int ICE_SLOTS = 4;
        public const int WASTE_SLOTS = 4;

        public float BurnTimer => _burnTimer;

        public void RestoreBurnTimer(float seconds)
        {
            _burnTimer = Mathf.Clamp(seconds, 0f, Mathf.Max(0.1f, pelletBurnTime));
            FuelRemaining01 = 1f - Mathf.Clamp01(_burnTimer / Mathf.Max(0.1f, pelletBurnTime));
        }

        public void EnsureContainers()
        {
            if (fuelC == null) fuelC = new ItemContainer("LEU", FUEL_SLOTS);
            else fuelC.Resize(FUEL_SLOTS);
            if (iceC == null) iceC = new ItemContainer("Ice", ICE_SLOTS);
            else iceC.Resize(ICE_SLOTS);
            if (wasteC == null) wasteC = new ItemContainer("Waste", WASTE_SLOTS);
            else wasteC.Resize(WASTE_SLOTS);
        }

        public override void OnPlaced()
        {
            base.OnPlaced();
            EnsureContainers();
        }

        private void FixedUpdate()
        {
            _tickAccum += Time.fixedDeltaTime;
            if (_tickAccum < TickInterval) return;
            float dt = _tickAccum;
            _tickAccum = 0f;

            if (fuelC == null || iceC == null || wasteC == null) return;
            if (!Enabled) { IsRunning = false; return; }
            bool hasFuel = leuPelletItem != null && fuelC.CountOf(leuPelletItem) > 0;
            bool hasIce = iceItem != null && iceC.CountOf(iceItem) >= icePerPellet;

            if (hasFuel && hasIce)
            {
                IsRunning = true;
                _burnTimer += dt;
                float burnTime = Mathf.Max(0.1f, pelletBurnTime);
                FuelRemaining01 = 1f - Mathf.Clamp01(_burnTimer / burnTime);
                if (_burnTimer >= burnTime)
                {
                    fuelC.Remove(leuPelletItem, 1);
                    iceC.Remove(iceItem, icePerPellet);
                    if (wasteItem != null) wasteC.Insert(new ItemStack(wasteItem, 1));
                    _burnTimer = 0f;
                }
            }
            else
            {
                IsRunning = false;
            }
        }
    }
}
