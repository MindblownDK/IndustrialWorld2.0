// Assets/Scripts/VoxelEngine/GridSystem/GridLiquidTank.cs
//
// Unified liquid tank for grids — replaces the old GridWaterTank and
// GridLiquidFuelTank. The liquid type is configurable from the tank UI (only
// while empty), it can be drained (voids its contents), and its stored liquid
// adds mass to the ship (litres × density).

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

        public float Fill01 => capacity > 0 ? Mathf.Clamp01(stored / capacity) : 0f;

        /// <summary>Stored liquid mass (kg) = litres × density. Feeds the ship's total mass.</summary>
        public override float ContentMass => stored * liquidType.DensityKgPerL();

        public override void OnPlaced()
        {
            base.OnPlaced();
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
            return true;
        }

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
