// Assets/Scripts/VoxelEngine/Combat/DefenseLogistics.cs
//
// Shared factory-logistics helpers for automated defense. Belts, chutes, funnels,
// and item pipes refill turret magazines (and the Auto Turret's bullet counter)
// without the player dragging ammo by hand. AcceptFilter on each magazine remains
// the single source of truth for which ammo types are valid.

using UnityEngine;
using VoxelEngine.Items;

namespace VoxelEngine.Combat
{
    /// <summary>
    /// Static helpers used by every placeable defense piece with a magazine.
    /// </summary>
    public static class DefenseLogistics
    {
        /// <summary>How many units of <paramref name="item"/> still fit in <paramref name="mag"/>.</summary>
        public static int GetMagazineCapacity(ItemContainer mag, ItemDefinition item)
        {
            if (mag == null || item == null) return 0;
            mag.EnsureValid();

            // Honour AcceptFilter (shells / fuel / cells / AA rounds, etc.).
            if (mag.AcceptFilter != null && mag.AcceptFilter(item, 1) <= 0) return 0;

            int maxStack = ItemStack.MaxItemsPerStack(item);
            if (maxStack <= 0) maxStack = 1;

            int free = 0;
            for (int i = 0; i < mag.Slots.Count; i++)
            {
                var s = mag.GetSlot(i);
                if (s == null || s.IsEmpty) free += maxStack;
                else if (s.item == item) free += Mathf.Max(0, maxStack - s.count);
            }

            if (mag.AcceptFilter != null)
                free = Mathf.Min(free, Mathf.Max(0, mag.AcceptFilter(item, free)));

            return Mathf.Max(0, free);
        }

        /// <summary>Insert up to <paramref name="count"/> into the magazine. Returns accepted count.</summary>
        public static int InsertIntoMagazine(ItemContainer mag, ItemDefinition item, int count)
        {
            if (mag == null || item == null || count <= 0) return 0;
            var leftover = mag.Insert(new ItemStack(item, count));
            return count - (leftover?.count ?? 0);
        }

        /// <summary>Capacity for the Auto Turret's integer bullet counter.</summary>
        public static int GetBulletCapacity(int ammo, int maxAmmo, ItemDefinition item)
        {
            if (item == null || item.itemId != "item_bullets") return 0;
            return Mathf.Max(0, maxAmmo - ammo);
        }

        /// <summary>Load bullets into the Auto Turret counter. Returns accepted count.</summary>
        public static int InsertBullets(ref int ammo, int maxAmmo, ItemDefinition item, int count)
        {
            int cap = GetBulletCapacity(ammo, maxAmmo, item);
            if (cap <= 0 || count <= 0) return 0;
            int got = Mathf.Min(cap, count);
            ammo += got;
            return got;
        }

        /// <summary>Returns the refillable ammo container for a magazine defense, or null for counter-based Turret.</summary>
        public static ItemContainer GetAmmoContainer(Component defense)
        {
            if (defense is Artillery art) return art.ShellMagazine;
            if (defense is FlamethrowerTurret flame) return flame.FuelMagazine;
            if (defense is MortarTurret mortar) return mortar.ShellMagazine;
            if (defense is GiantShellTurret giant) return giant.ShellMagazine;
            if (defense is AntiAirTurret aa) return aa.AmmoMagazine;
            if (defense is EnergyRelicTurret energy) return energy.CellMagazine;
            return null;
        }

        /// <summary>How many units of <paramref name="item"/> this defense can accept right now.</summary>
        public static int GetAmmoCapacity(Component defense, ItemDefinition item)
        {
            if (defense == null || item == null) return 0;
            if (defense is Turret tur) return GetBulletCapacity(tur.ammo, tur.maxAmmo, item);
            var mag = GetAmmoContainer(defense);
            return mag != null ? GetMagazineCapacity(mag, item) : 0;
        }

        /// <summary>True when <paramref name="defense"/> accepts <paramref name="item"/> (even if full).</summary>
        public static bool AcceptsAmmoType(Component defense, ItemDefinition item)
        {
            if (defense == null || item == null) return false;
            if (defense is Turret) return item.itemId == "item_bullets";
            var mag = GetAmmoContainer(defense);
            if (mag == null) return false;
            mag.EnsureValid();
            return mag.AcceptFilter == null || mag.AcceptFilter(item, 1) > 0;
        }

        /// <summary>Transfers up to <paramref name="maxMove"/> accepted ammo units from a Provider container into a defense.</summary>
        public static int SupplyFromContainer(Component defense, ItemContainer from, int maxMove)
        {
            if (defense == null || from == null || maxMove <= 0) return 0;
            int moved = 0;
            if (defense is Turret tur)
            {
                for (int i = 0; i < from.Size && moved < maxMove; i++)
                {
                    var slot = from.GetSlot(i);
                    if (slot == null || slot.IsEmpty || slot.item == null) continue;
                    int want = Mathf.Min(maxMove - moved, slot.count);
                    int got = InsertBullets(ref tur.ammo, tur.maxAmmo, slot.item, want);
                    if (got <= 0) continue;
                    from.Remove(slot.item, got);
                    moved += got;
                }
                return moved;
            }

            var mag = GetAmmoContainer(defense);
            if (mag == null) return 0;
            for (int i = 0; i < from.Size && moved < maxMove; i++)
            {
                var slot = from.GetSlot(i);
                if (slot == null || slot.IsEmpty || slot.item == null) continue;
                int cap = GetMagazineCapacity(mag, slot.item);
                if (cap <= 0) continue;
                int want = Mathf.Min(Mathf.Min(maxMove - moved, slot.count), cap);
                int got = InsertIntoMagazine(mag, slot.item, want);
                if (got <= 0) continue;
                from.Remove(slot.item, got);
                moved += got;
            }
            return moved;
        }
    }

    public enum AmmoRequestState : byte
    {
        Adequate = 0,
        Requesting = 1,
        Starved = 2
    }

    /// <summary>
    /// Conserve-ammo / reserve-stock / min-stock logistics policy shared by every automated defense piece.
    /// When conserve is on, auto-fire stops once stock is at or below the reserve.
    /// Manual cockpit fire (artillery) intentionally ignores the reserve.
    /// MinStock sets the logistics resupply target pulled from in-range Provider chests.
    /// </summary>
    public interface IDefenseFirePolicy
    {
        bool ConserveAmmo { get; set; }
        int ReserveStock { get; set; }
        int MinStock { get; set; }
        /// <summary>Current usable stock units (magazine count, bullets, or fuel cans).</summary>
        int CurrentStock { get; }
    }

    public static class DefenseFirePolicy
    {
        public const int DefaultReserve = 0;
        public const int MaxReserveClamp = 50;
        public const int DefaultMinStock = 0;
        public const int MaxMinStockClamp = 200;

        /// <summary>
        /// True when auto-fire is allowed to spend another unit.
        /// Manual fire should call with respectReserve: false.
        /// </summary>
        public static bool CanAutoSpend(IDefenseFirePolicy p)
        {
            if (p == null) return true;
            if (!p.ConserveAmmo) return p.CurrentStock > 0;
            return p.CurrentStock > Mathf.Max(0, p.ReserveStock);
        }

        public static int ClampReserve(int v) => Mathf.Clamp(v, 0, MaxReserveClamp);
        public static int ClampMinStock(int v) => Mathf.Clamp(v, 0, MaxMinStockClamp);

        public static int GetShortfall(IDefenseFirePolicy p)
        {
            if (p == null) return 0;
            int target = ClampMinStock(p.MinStock);
            if (target <= 0) return 0;
            return Mathf.Max(0, target - Mathf.Max(0, p.CurrentStock));
        }

        public static string Describe(IDefenseFirePolicy p)
        {
            if (p == null) return "";
            if (!p.ConserveAmmo) return p.MinStock > 0 ? $"Min {ClampMinStock(p.MinStock)}" : "Reserve off";
            return p.MinStock > 0
                ? $"Reserve {Mathf.Max(0, p.ReserveStock)} · Min {ClampMinStock(p.MinStock)}"
                : $"Reserve {Mathf.Max(0, p.ReserveStock)}";
        }
    }

    /// <summary>
    /// Engagement range + horizontal firing arc for automated defenses.
    /// Arc is centred on the block's placed forward (transform.forward), projected
    /// onto the local tangent plane so it works on spherical worlds.
    /// </summary>
    public interface IDefenseEngagement
    {
        /// <summary>Hard maximum range the weapon can physically reach.</summary>
        float MaxRange { get; }
        /// <summary>Player-configured engagement range (clamped to MaxRange).</summary>
        float EngagementRange { get; set; }
        /// <summary>Full cone width in degrees (360 = omnidirectional). Clamped 15–360.</summary>
        float FiringArcDegrees { get; set; }
        Transform transform { get; }
    }

    public static class DefenseEngagement
    {
        public const float MinArc = 15f;
        public const float MaxArc = 360f;
        public const float MinEngage = 2f;

        public static float ClampRange(float value, float maxRange)
            => Mathf.Clamp(value, MinEngage, Mathf.Max(MinEngage, maxRange));

        public static float ClampArc(float value)
            => Mathf.Clamp(value, MinArc, MaxArc);

        /// <summary>
        /// True if <paramref name="targetPos"/> is within engagement range AND inside
        /// the horizontal firing arc. Arc 360° disables the angle check.
        /// </summary>
        public static bool IsInEngagement(IDefenseEngagement e, Vector3 targetPos)
        {
            if (e == null || e.transform == null) return false;
            Vector3 self = e.transform.position;
            float eng = ClampRange(e.EngagementRange, e.MaxRange);
            float sqr = (targetPos - self).sqrMagnitude;
            if (sqr > eng * eng) return false;

            float arc = ClampArc(e.FiringArcDegrees);
            if (arc >= 359.5f) return true;

            Vector3 up = VoxelEngine.Cosmos.GravityProvider.GetUp(self);
            Vector3 fwd = Vector3.ProjectOnPlane(e.transform.forward, up);
            Vector3 to  = Vector3.ProjectOnPlane(targetPos - self, up);
            if (fwd.sqrMagnitude < 0.0001f || to.sqrMagnitude < 0.0001f) return true;
            float ang = Vector3.Angle(fwd.normalized, to.normalized);
            return ang <= arc * 0.5f;
        }

        public static string Describe(IDefenseEngagement e)
        {
            if (e == null) return "";
            float eng = ClampRange(e.EngagementRange, e.MaxRange);
            float arc = ClampArc(e.FiringArcDegrees);
            if (arc >= 359.5f) return $"Range {eng:0}m · 360°";
            return $"Range {eng:0}m · Arc {arc:0}°";
        }
    }
}
