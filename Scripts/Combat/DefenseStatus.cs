// Assets/Scripts/VoxelEngine/Combat/DefenseStatus.cs
//
// Shared status / low-ammo helpers for the automated defense network.
// World inspection, interaction prompts, and empty-magazine toasts all read here
// so every turret kind stays consistent.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Transport;
using VoxelEngine.UI;

namespace VoxelEngine.Combat
{
    public static class DefenseStatus
    {
        public static readonly List<Component> Active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            Active.Clear();
            _nextEmptyToastAt = 0f;
        }

        public static void Register(Component defense)
        {
            if (defense != null && !Active.Contains(defense)) Active.Add(defense);
        }

        public static void Unregister(Component defense)
        {
            if (defense != null) Active.Remove(defense);
        }

        private static float _nextEmptyToastAt;

        public struct Info
        {
            public string title;
            public string detail;   // DEFENSE · AUTO / MANUAL
            public string status;   // ammo + filter line
            public float health01;
            public string healthText;
            public bool showHealth;
            public bool isEmpty;
            public bool isLow;
            public AmmoRequestState requestState;
            public int nearbyAvailable;
        }

        public static bool TryDescribe(Component c, out Info info)
        {
            info = default;
            if (c == null) return false;

            if (c is Artillery art) { Fill(ref info, art.variant.ToString(), art.autoMode, art.filter, CountMagazine(art.ShellMagazine), 6, art); info.status = $"Shells: {CountMagazine(art.ShellMagazine)} · {FilterLabel(art.filter)}{PolicySuffix(art)}{EngagementSuffix(art)}"; ApplyReserveLow(ref info, art); ApplyLogistics(ref info, art, art); return true; }
            if (c is Turret tur) { Fill(ref info, "Auto Turret", tur.autoMode, tur.filter, tur.ammo, tur.maxAmmo, tur); info.status = $"Ammo: {tur.ammo}/{tur.maxAmmo} · {FilterLabel(tur.filter)}{PolicySuffix(tur)}{EngagementSuffix(tur)}"; info.isEmpty = tur.ammo <= 0; info.isLow = tur.ammo > 0 && tur.ammo <= Mathf.Max(5, tur.maxAmmo / 5); ApplyReserveLow(ref info, tur); ApplyLogistics(ref info, tur, tur); return true; }
            if (c is FlamethrowerTurret flame)
            {
                int fuelItems = CountMagazine(flame.FuelMagazine);
                float fuelSec = flame.FuelSeconds;
                Fill(ref info, "Flamethrower Turret", flame.autoMode, flame.filter, fuelItems, 6, flame);
                info.status = $"Fuel: {fuelSec:0.0}s + {fuelItems} cans · {FilterLabel(flame.filter)}{PolicySuffix(flame)}{EngagementSuffix(flame)}";
                info.isEmpty = fuelSec <= 0.05f && fuelItems <= 0;
                info.isLow = !info.isEmpty && fuelSec < 3f && fuelItems <= 1;
                ApplyReserveLow(ref info, flame);
                ApplyLogistics(ref info, flame, flame);
                return true;
            }
            if (c is MortarTurret mortar) { Fill(ref info, "Mortar Turret", mortar.autoMode, mortar.filter, CountMagazine(mortar.ShellMagazine), 6, mortar); info.status = $"Shells: {CountMagazine(mortar.ShellMagazine)} · {FilterLabel(mortar.filter)}{PolicySuffix(mortar)}{EngagementSuffix(mortar)}"; ApplyReserveLow(ref info, mortar); ApplyLogistics(ref info, mortar, mortar); return true; }
            if (c is GiantShellTurret giant) { Fill(ref info, "Giant Shell Turret", giant.autoMode, giant.filter, CountMagazine(giant.ShellMagazine), 4, giant); info.status = $"Giant Shells: {CountMagazine(giant.ShellMagazine)} · {FilterLabel(giant.filter)}{PolicySuffix(giant)}{EngagementSuffix(giant)}"; ApplyReserveLow(ref info, giant); ApplyLogistics(ref info, giant, giant); return true; }
            if (c is AntiAirTurret aa)
            {
                Fill(ref info, "Anti-Air Turret", aa.autoMode, aa.filter, CountMagazine(aa.AmmoMagazine), 12, aa);
                info.status = $"AA Ammo: {CountMagazine(aa.AmmoMagazine)} · {(aa.preferAerialOnly ? "Aerial" : "All")} · {FilterLabel(aa.filter)}{PolicySuffix(aa)}{EngagementSuffix(aa)}";
                ApplyReserveLow(ref info, aa);
                ApplyLogistics(ref info, aa, aa);
                return true;
            }
            if (c is EnergyRelicTurret energy) { Fill(ref info, "Energy / Relic Turret", energy.autoMode, energy.filter, CountMagazine(energy.CellMagazine), 8, energy); info.status = $"Cells: {CountMagazine(energy.CellMagazine)} · {FilterLabel(energy.filter)}{PolicySuffix(energy)}{EngagementSuffix(energy)}"; ApplyReserveLow(ref info, energy); ApplyLogistics(ref info, energy, energy); return true; }

            // Also accept any child Damageable host looked at via collider.
            var d = c.GetComponentInParent<Damageable>();
            if (d != null && !ReferenceEquals(d, c))
                return TryDescribe(d, out info);

            return false;
        }

        public static bool TryGetLookPrompt(Component c, out string prompt)
        {
            prompt = null;
            if (c is Artillery art && Artillery.ActiveArtilleryCockpit == null)
            {
                prompt = "Configure (RMB to enter)";
                return true;
            }
            if (c is Turret || c is FlamethrowerTurret || c is MortarTurret ||
                c is GiantShellTurret || c is AntiAirTurret || c is EnergyRelicTurret)
            {
                prompt = "Configure defense";
                return true;
            }
            var d = c != null ? c.GetComponentInParent<Damageable>() : null;
            if (d != null && !ReferenceEquals(d, c))
                return TryGetLookPrompt(d, out prompt);
            return false;
        }

        /// <summary>Throttled toast when a defense piece runs dry mid-fight.</summary>
        public static void NotifyEmpty(string defenseName)
        {
            if (Time.time < _nextEmptyToastAt) return;
            _nextEmptyToastAt = Time.time + 2.8f;
            BuildFeedbackHud.Show(
                string.IsNullOrEmpty(defenseName) ? "Defense" : defenseName,
                "Out of ammo — resupply via belt / pipe / panel",
                null,
                new Color(1f, 0.75f, 0.25f));
        }

        public static int CountMagazine(ItemContainer mag)
        {
            if (mag == null) return 0;
            mag.EnsureValid();
            int n = 0;
            for (int i = 0; i < mag.Slots.Count; i++)
            {
                var s = mag.GetSlot(i);
                if (s != null && !s.IsEmpty) n += s.count;
            }
            return n;
        }

        private static void Fill(ref Info info, string title, bool auto, TargetFilter filter, int stock, int lowThreshold, Damageable hp)
        {
            info.title = title;
            info.detail = auto ? "DEFENSE · AUTO" : "DEFENSE · MANUAL";
            info.isEmpty = stock <= 0;
            info.isLow = !info.isEmpty && stock <= lowThreshold;
            if (hp != null && hp.maxHealth > 0f)
            {
                info.showHealth = true;
                info.health01 = Mathf.Clamp01(hp.Health / hp.maxHealth);
                info.healthText = $"{Mathf.Max(0f, hp.Health):0}/{hp.maxHealth:0}";
            }
        }

        private static string FilterLabel(TargetFilter f)
        {
            if (f == TargetFilter.None) return "No targets";
            bool e = (f & TargetFilter.Enemies) != 0;
            bool p = (f & TargetFilter.Players) != 0;
            bool a = (f & TargetFilter.Passive) != 0;
            if (e && !p && !a) return "Enemies";
            if (e && p && a) return "All factions";
            var parts = new System.Collections.Generic.List<string>(3);
            if (e) parts.Add("Enemies");
            if (p) parts.Add("Players");
            if (a) parts.Add("Passive");
            return string.Join("+", parts);
        }

        private static string PolicySuffix(IDefenseFirePolicy p)
        {
            if (p == null || !p.ConserveAmmo) return "";
            bool holding = p.CurrentStock > 0 && !DefenseFirePolicy.CanAutoSpend(p);
            return holding ? $" · HOLD r{p.ReserveStock}" : $" · r{p.ReserveStock}";
        }

        private static string EngagementSuffix(Component c)
        {
            if (c is IDefenseEngagement e) return " · " + DefenseEngagement.Describe(e);
            return "";
        }

        private static void ApplyReserveLow(ref Info info, IDefenseFirePolicy p)
        {
            if (p == null || !p.ConserveAmmo) return;
            // Holding at reserve counts as LOW so the player sees why auto-fire stopped.
            if (p.CurrentStock > 0 && !DefenseFirePolicy.CanAutoSpend(p))
                info.isLow = true;
        }

        private static void ApplyLogistics(ref Info info, Component c, IDefenseFirePolicy p)
        {
            if (p == null) return;
            int deficit = DefenseFirePolicy.GetShortfall(p);
            bool wantsSupply = info.isEmpty || info.isLow || deficit > 0;
            if (!wantsSupply)
            {
                info.requestState = AmmoRequestState.Adequate;
                return;
            }

            var net = LogisticsNetwork.Instance;
            int avail = net != null ? net.CountCompatibleAmmoNear(c, LogisticsNetwork.DefaultRange) : 0;
            info.nearbyAvailable = avail;
            if (avail > 0)
            {
                info.requestState = AmmoRequestState.Requesting;
                info.status += $" · REQ ({avail} avail)";
            }
            else
            {
                info.requestState = AmmoRequestState.Starved;
                info.status += " · NO SUPPLY";
            }
        }

        /// <summary>Zero-alloc summary across all active defenses for the top-left alert chip.</summary>
        public static void GetNetworkSummary(out int total, out int empty, out int starved, out int requesting, out int low)
        {
            total = 0; empty = 0; starved = 0; requesting = 0; low = 0;
            var net = LogisticsNetwork.Instance;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var c = Active[i];
                if (c == null) { Active.RemoveAt(i); continue; }
                if (c is Behaviour b && !b.isActiveAndEnabled) continue;
                if (c is not IDefenseFirePolicy p) continue;

                total++;
                int stock = p.CurrentStock;
                bool isEmpty = stock <= 0;
                if (c is FlamethrowerTurret f && f.FuelSeconds > 0.05f) isEmpty = false;
                bool holding = p.ConserveAmmo && stock > 0 && !DefenseFirePolicy.CanAutoSpend(p);
                int deficit = DefenseFirePolicy.GetShortfall(p);
                bool isLow = !isEmpty && (holding || deficit > 0);
                if (c is Turret t && !isEmpty && stock <= Mathf.Max(5, t.maxAmmo / 5)) isLow = true;

                if (isEmpty) empty++;
                else if (isLow) low++;

                if (isEmpty || deficit > 0 || isLow)
                {
                    int avail = net != null ? net.CountCompatibleAmmoNear(c, LogisticsNetwork.DefaultRange) : 0;
                    if (avail > 0) requesting++;
                    else if (isEmpty || deficit > 0) starved++;
                }
            }
        }
    }
}
