// Assets/Scripts/VoxelEngine/Transport/DronePortUI.cs
//
// Panel for the Drone Port: link status, the current flight, and lifetime traffic.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Building;
using T = VoxelEngine.UI.UITheme;

namespace VoxelEngine.Transport
{
    public static class DronePortUI
    {
        private static readonly List<Chest> _providers  = new();
        private static readonly List<Chest> _requesters = new();

        /// <summary>Slot factory, matching the one the machine panels use.</summary>
        public delegate VisualElement SlotBuilder(
            VoxelEngine.Items.IItemContainer c, int idx, VoxelEngine.Items.ItemStack s,
            bool highlight, bool interactive);

        public static VisualElement BuildPanel(DronePort port) => BuildPanel(port, null);

        public static VisualElement BuildPanel(DronePort port, SlotBuilder slot)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            bool powered = port != null && port.IsPowered;
            bool hasBattery = port != null && port.BatteryWh > 0.01f;

            var (hdr, _, _, _) = T.HeaderRow("Drone Port",
                powered ? "ONLINE" : hasBattery ? "BATTERY" : "NO POWER",
                powered ? T.AccentGreen : hasBattery ? T.AccentCyan : T.AccentAmber);
            p.Add(hdr);
            p.Add(VoxelEngine.UI.IndustrialTheme.HazardDivider());
            p.Add(VoxelEngine.UI.IndustrialTheme.Lamps(port == null || !powered ? 0 : port.IsInFlight ? 2 : 1));
            p.Add(T.Spacer(6));

            if (port == null)
            {
                VoxelEngine.UI.IndustrialTheme.Frame(p);
                return p;
            }

            if (!powered)
            {
                var warn = T.Muted(hasBattery
                    ? "Off-grid. Stored charge can still launch a drone; reconnect to recharge and receive cargo."
                    : "No grid power or stored charge. Connect the port to recharge before dispatch.");
                warn.style.whiteSpace = WhiteSpace.Normal;
                warn.style.marginBottom = 8;
                p.Add(warn);
            }

            var net = DroneNetwork.Instance;
            var (linked, unpowered, dormant) = net != null ? net.LinkStatus(port) : (0, 0, 0);

            p.Add(T.StatRow("", "Linked ports", linked.ToString(),
                linked > 0 ? T.TextSecondary : T.AccentAmber));

            // A link that exists but cannot work is the confusing case, so it is named
            // explicitly rather than left as a silent "nothing is happening".
            if (unpowered > 0)
            {
                var warn = T.Muted(unpowered == 1
                    ? "One linked port cannot receive cargo or recharge without grid power; a charged drone may still depart."
                    : unpowered + " linked ports cannot receive cargo or recharge without grid power; a charged drone may still depart.");
                warn.style.color = new StyleColor(T.AccentAmber);
                warn.style.whiteSpace = WhiteSpace.Normal;
                warn.style.marginBottom = 5;
                p.Add(warn);
            }
            if (dormant > 0)
            {
                var far = T.Muted(dormant == 1
                    ? "One linked port is too far away to be loaded right now. The route is kept, but it can only trade while you are near enough for its chunk to load."
                    : dormant + " linked ports are too far away to be loaded right now. Their routes are kept, but they can only trade while you are near enough for their chunks to load.");
                far.style.whiteSpace = WhiteSpace.Normal;
                far.style.fontSize = 9;
                far.style.marginBottom = 5;
                p.Add(far);
            }
            p.Add(T.StatRow("", "Link range", port.linkRange.ToString("0") + " m"));
            string batteryState = port.IsCharging ? "CHARGING" : port.IsInFlight ? "IN FLIGHT"
                : port.BatteryWh >= port.batteryCapacityWh - 0.01f ? "READY" : port.IsPowered ? "DOCKED" : "NO POWER";
            p.Add(T.StatRow("", "Drone battery",
                $"{port.BatteryWh:0.0}/{port.batteryCapacityWh:0.#} Wh · {batteryState}",
                port.IsCharging ? T.AccentCyan : port.Battery01 > 0.25f ? T.AccentGreen : T.AccentAmber));

            // Show the upgraded figure, and the base alongside it when a module changes it,
            // so the player can see what the modules actually bought them.
            bool fasterThanBase = port.EffectiveSpeed > port.droneSpeed + 0.01f;
            bool biggerThanBase = port.EffectivePayload > port.payloadPerTrip;

            p.Add(T.StatRow("", "Payload",
                biggerThanBase
                    ? port.EffectivePayload + " per trip   (base " + port.payloadPerTrip + ")"
                    : port.EffectivePayload + " per trip",
                biggerThanBase ? T.AccentGreen : T.TextSecondary));

            bool speedChanged = !Mathf.Approximately(port.EffectiveSpeed, port.droneSpeed);
            p.Add(T.StatRow("", "Speed",
                speedChanged
                    ? port.EffectiveSpeed.ToString("0.0") + " m/s   (base " + port.droneSpeed.ToString("0.0") + ")"
                    : port.EffectiveSpeed.ToString("0.0") + " m/s",
                fasterThanBase ? T.AccentGreen : port.heavyLiftMode ? T.AccentAmber : T.TextSecondary));

            var (carrierToggle, _) = T.MachineToggle(port.heavyLiftMode,
                on => port.heavyLiftMode = on, "HEAVY LIFT", "STANDARD CARRIER");
            p.Add(carrierToggle);
            var carrierNote = T.Muted("Heavy Lift doubles item capacity with 0.8× speed and 1.5× flight energy. Applies to the next dispatch.");
            carrierNote.style.whiteSpace = WhiteSpace.Normal;
            carrierNote.style.fontSize = 9;
            p.Add(carrierNote);

            // Which logistic chests this port actually serves. A port is a bridge, not a
            // store, so this is the honest measure of whether it can do anything.
            port.CollectLocalChests(_providers, _requesters);
            p.Add(T.StatRow("", "Chests in service range",
                _providers.Count + " providing  ·  " + _requesters.Count + " requesting",
                (_providers.Count + _requesters.Count) > 0 ? T.TextSecondary : T.AccentAmber));

            p.Add(T.Spacer(8));
            p.Add(T.AccentDivider(T.AccentCyan));
            p.Add(T.Spacer(6));

            // ── Current flight ──────────────────────────────────────────────
            if (port.IsBlocked)
            {
                var blocked = T.Muted("Drone is holding " + port.CargoTypeCount + " item types / " + port.CargoCount +
                                      " items. It will retry when either end has room.");
                blocked.style.whiteSpace = WhiteSpace.Normal;
                blocked.style.color = new StyleColor(T.AccentAmber);
                p.Add(blocked);
            }
            else if (port.IsInFlight)
            {
                string cargo = port.CargoTypeCount + " item types · " + port.CargoCount + " items";
                string target = port.CurrentPartner != null ? port.CurrentPartner.portName : "destination";

                p.Add(T.StatRow("", "In flight", cargo, T.AccentCyan));
                p.Add(T.StatRow("", "Bound for", target));

                float t = port.FlightTotal > 0f
                    ? Mathf.Clamp01(1f - (port.FlightRemaining / port.FlightTotal))
                    : 0f;
                var (bar, _) = T.ProgressBar(t, T.AccentCyan, 8, true);
                bar.style.marginTop = 4;
                p.Add(bar);

                var eta = T.Muted(port.FlightRemaining.ToString("0.0") + " s remaining");
                eta.style.marginTop = 4;
                p.Add(eta);
            }
            else
            {
                var idle = T.Muted(linked == 0
                    ? "Idle. No other port is within link range — build a second port at the far site."
                    : "Idle. A drone launches when a requester near another port needs something " +
                      "this port's providers can supply.");
                idle.style.whiteSpace = WhiteSpace.Normal;
                p.Add(idle);
            }

            p.Add(T.Spacer(8));
            p.Add(T.StatRow("", "Trips completed", port.TripsCompleted.ToString()));
            p.Add(T.StatRow("", "Items delivered", port.ItemsDelivered.ToString()));

            // ── Upgrades ────────────────────────────────────────────────────
            // Reuses the universal modules the machines already take, so there is no second
            // upgrade economy to learn for one block.
            if (slot != null)
            {
                port.EnsureContainers();
                port.RecalculateUpgrades();

                p.Add(T.Spacer(8));
                p.Add(T.AccentDivider(T.AccentGold));
                p.Add(T.Spacer(4));

                var upgHead = new Label("DRONE UPGRADES");
                upgHead.style.color = new StyleColor(T.TextPrimary);
                upgHead.style.fontSize = 10;
                upgHead.style.unityFontStyleAndWeight = FontStyle.Bold;
                upgHead.style.letterSpacing = 1.1f;
                upgHead.style.marginBottom = 2;
                p.Add(upgHead);

                var upgNote = T.Muted("Machine Speed Module makes the drone FLY FASTER.  " +
                                      "Machine Efficiency Module makes it CARRY MORE.");
                upgNote.style.fontSize = 9;
                upgNote.style.whiteSpace = WhiteSpace.Normal;
                upgNote.style.marginBottom = 6;
                p.Add(upgNote);

                var slots = new VisualElement();
                slots.style.flexDirection = FlexDirection.Row;
                slots.style.flexWrap = Wrap.Wrap;
                slots.style.alignItems = Align.Center;
                for (int i = 0; i < port.upgrades.Size; i++)
                {
                    var cell = slot(port.upgrades, i, port.upgrades.GetSlot(i), false, true);
                    cell.style.marginRight = 6;
                    cell.style.marginBottom = 4;
                    slots.Add(cell);
                }
                p.Add(slots);

                var fitted = T.Muted(port.speedLevel + " speed  ·  " + port.capacityLevel + " capacity  fitted");
                fitted.style.fontSize = 9;
                fitted.style.marginTop = 2;
                p.Add(fitted);
            }

            // ── Visual drone toggle ─────────────────────────────────────────
            p.Add(T.Spacer(8));
            var (togglePill, _) = T.MachineToggle(
                port.showDrone,
                on => port.showDrone = on,
                "DRONE VISIBLE",
                "DRONE HIDDEN");
            p.Add(togglePill);

            var toggleNote = T.Muted("Cosmetic only. Deliveries are identical with the drone hidden.");
            toggleNote.style.fontSize = 9;
            toggleNote.style.whiteSpace = WhiteSpace.Normal;
            p.Add(toggleNote);

            p.Add(T.Spacer(6));
            var note = T.Muted("Drones only carry what the local wireless network cannot. " +
                               "A flight reserves its full battery energy and recharges while docked. " +
                               "Anything a provider within " + DronePort.ServiceRadius.ToString("0") +
                               " m of the requester can already supply never takes a flight.");
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.fontSize = 9;
            p.Add(note);

            VoxelEngine.UI.IndustrialTheme.Frame(p);
            return p;
        }
    }
}
