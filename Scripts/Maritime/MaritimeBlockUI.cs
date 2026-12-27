// Assets/Scripts/VoxelEngine/Maritime/MaritimeBlockUI.cs
//
//  ╔══════════════════════════════════════════════════════════════════╗
//  ║   MARITIME BLOCK UIs — industrial-themed panels for every         ║
//  ║   propulsion/power block. Uses the shared UITheme design system.  ║
//  ╚══════════════════════════════════════════════════════════════════╝
//
//  Routed from GridBlockUI.BuildPanel() — handles both right-click on a
//  placed block AND the ship master terminal.
//
//  Panels built:
//    • GridCustomEngine        — Engine Works dashboard: fuel/coolant buffers, live
//                                cooling-loop state (derate, overheat, trip), dual
//                                power output, air supply, Parts Bay-free stats.
//    • GridMaritimeGenerator   — power + shaft-speed bonus, heat/coolant,
//                                upgrade module sockets, internal buffer.
//    • GridGearbox             — torque/speed in-out, 20-speed live gear
//                                selection, bidirectional flow, overstress.
//    • GridBilgePump           — draining status + radius.
//    • GridPropeller           — speed, torque, thrust (terminal only).
//    • GridElectricalPropeller — speed, thrust, power usage (terminal only).
//    • GridTurbocharger        — boost pressure + turbo rotations.
//    • GridWaterwheel          — dual-mode status.
//    • GridDriveShaft          — RPM passthrough.
//    • GridShaftHousing        — sealed shaft pass-through + RPM.
//    • GridExhaustPipe         — venting status.
//    • GridHelm                — throttle + steer status.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.GridSystem;
using VoxelEngine.GridSystem.UI;
using VoxelEngine.Items;
using VoxelEngine.UI;
using T = VoxelEngine.UI.UITheme;

namespace VoxelEngine.Maritime
{
    public static class MaritimeBlockUI
    {
        /// <summary>True while a maritime numeric field owns keyboard input.</summary>
        public static bool IsNumericInputFocused { get; private set; }

        /// <summary>
        /// Hull-side heat of a working machine (9.31.0): what the block does to the
        /// plates around it, as opposed to its internal coolant temperature above.
        /// </summary>
        private static void AddHullHeatRows(VisualElement p, GridBlock block)
        {
            if (block is not VoxelEngine.Thermal.IHeatSourceBlock source || block.Grid == null) return;
            var thermal = block.Grid.GetComponent<VoxelEngine.Thermal.GridThermalSystem>();
            float surface = thermal != null ? thermal.TemperatureOf(block) : VoxelEngine.Thermal.ThermalRules.FallbackAmbientC;
            float tolerance = VoxelEngine.Thermal.ThermalRules.ToleranceC(block);
            var band = VoxelEngine.Thermal.ThermalRules.Band(surface, tolerance);
            p.Add(T.StatRow("♨", "Casing Surface",
                $"{surface:0}°C · {VoxelEngine.Thermal.ThermalRules.BandLabel(band)} · tolerance {tolerance:0}°C",
                VoxelEngine.Thermal.ThermalRules.BandColor(band)));
            if (source.SelfHeatC > 1f)
                p.Add(T.StatRow("🔥", "Heat Output",
                    $"+{source.SelfHeatC:0}°C self · +{source.NeighbourHeatC:0}°C into neighbours", T.AccentAmber));
        }

        /// <summary>
        /// What the compartment around this machine is doing to it, and what the machine
        /// is doing back (roadmap 5.1 item 14). Nothing is printed for a block under an
        /// open sky: a machine that can shed its heat into the planet has no engine room
        /// problem, and the panel should not pretend otherwise.
        /// </summary>
        private static void AddEngineRoomRows(VisualElement p, GridBlock block)
        {
            if (p == null || block == null) return;
            var room = VoxelEngine.Pressure.GridPressureSystem.ConcealedRoom(block);
            if (room == null) return;

            p.Add(T.Spacer(4));
            p.Add(GridUIHelpers.SectionTitle("Engine Room"));
            var band = room.Band;
            p.Add(T.StatRow("🏠", "Compartment Air",
                $"room air {room.AirTemperatureC:0}°C  ·  {VoxelEngine.Thermal.ThermalRules.RoomBandLabel(band)}",
                VoxelEngine.Thermal.ThermalRules.BandColor(band)));
            if (room.ExhaustLoad01 > 0.02f)
                p.Add(T.StatRow("💨", "Trapped Exhaust", $"{room.ExhaustLoad01 * 100f:0}%",
                    room.ExhaustLoad01 > 0.5f ? T.AccentRed : T.AccentAmber));
            if (room.IsOverheating)
                p.Add(T.Muted("The compartment cannot clear its own heat. Vent it, or the room will destroy what is inside it."));
        }

        /// <summary>Entry point — called by GridBlockUI.BuildPanel for maritime blocks.</summary>
        public static VisualElement BuildPanel(GridBlock block, MachineUIs.SlotBuilder slot = null)
        {
            return block switch
            {
                GridCustomEngine eng        => CustomEnginePanel(eng),
                GridMaritimeGenerator gen   => MakeScrollable(GeneratorPanel(gen, slot)),
                GridGearbox gb              => GearboxPanel(gb),
                GridBilgePump bp            => BilgePumpPanel(bp),
                GridMarineWaterPump mwp     => MarineWaterPumpPanel(mwp),
                GridPropeller prop          => PropellerPanel(prop),
                GridElectricalPropeller ep  => EPropellerPanel(ep),
                GridTurbocharger tc         => TurbochargerPanel(tc),
                GridWaterwheel ww           => WaterwheelPanel(ww),
                GridDriveShaft ds           => DriveShaftPanel(ds),
                GridShaftHousing housing    => ShaftHousingPanel(housing),
                GridExhaustPipe ex          => ExhaustPipePanel(ex),
                GridHelm helm               => MakeScrollable(HelmPanel(helm)),
                GridHullBlock hull          => HullPanel(hull),
                _                           => null,
            };
        }

        /// <summary>
        /// Wraps a maritime machine panel's content in a vertical ScrollView so tall
        /// panels (engine/generator readouts, many rows) never clip their slots.
        /// </summary>
        private static VisualElement MakeScrollable(VisualElement panel)
        {
            if (panel == null) return panel;
            var children = new List<VisualElement>();
            foreach (var child in panel.Children())
            {
                // Theme frames anchor to the panel corners and stay on the
                // panel: moved into the scroller they would scroll with the
                // content and paint over it.
                if (child.name == "ThemeFrame") continue;
                children.Add(child);
            }
            foreach (var child in children) child.RemoveFromHierarchy();

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            // Named so the panel rebuild can carry the scroll offset back over.
            scroll.name = "PanelScroll_" + (panel != null ? panel.name : "Machine");
            scroll.style.flexGrow = 1;
            scroll.style.marginTop = 2;
            T.StyleScroller(scroll);
            foreach (var child in children) scroll.Add(child);
            panel.Add(scroll);
            return panel;
        }

        // ════════════════════════════════════════════════════════════════
        //  CUSTOM ENGINE — Obsidian Studio Dashboard (19.0.1)
        // ════════════════════════════════════════════════════════════════
        private static readonly List<GridLiquidTank> _customTankScratch = new(8);
        private static readonly List<GridLiquidTank> _customCoolantTankScratch = new(4);

        private static VisualElement CustomEnginePanel(GridCustomEngine eng)
        {
            var b = eng.LastSheet;
            var s = eng.Spec;
            var air = eng.LastAir;

            Color bgObsidian  = new(0.055f, 0.075f, 0.106f, 0.98f);
            Color bgCard      = new(0.086f, 0.114f, 0.157f, 0.98f);
            Color bgWell      = new(0.043f, 0.059f, 0.086f, 0.98f);
            Color hair        = new(0.62f, 0.72f, 0.84f, 0.16f);
            Color textPrimary = new(0.95f, 0.97f, 0.99f);
            Color textSilver  = new(0.70f, 0.78f, 0.86f);
            Color textSlate   = new(0.62f, 0.70f, 0.79f);

            Color colGreen  = new(0.20f, 0.84f, 0.56f);
            Color colCyan   = new(0.28f, 0.82f, 0.95f);
            Color colAmber  = new(0.98f, 0.72f, 0.24f);
            Color colOrange = new(0.96f, 0.48f, 0.24f);
            Color colRed    = new(0.95f, 0.34f, 0.30f);

            // 19.0.5 — the pill follows the real thermal/loop state, most severe first.
            string statusTxt = eng.ThermalTripped ? "THERMAL TRIP"
                : eng.CasingTemperatureC >= GridCustomEngine.CriticalTemperatureC ? "OVERHEAT"
                : eng.CasingTemperatureC >= GridCustomEngine.KnockingTemperatureC ? $"DERATED {F(eng.PowerDerate01 * 100f, "0")}%"
                : eng.Running ? "RUNNING"
                : eng.OutOfFuel ? "OUT OF FUEL"
                : eng.CoolantStarved ? "NO COOLANT"
                : b.airStarved ? "NO AIR"
                : "STANDBY";
            Color statusCol = eng.ThermalTripped ? colRed
                : eng.CasingTemperatureC >= GridCustomEngine.KnockingTemperatureC ? colRed
                : eng.Running ? colGreen
                : eng.OutOfFuel ? colOrange
                : eng.CoolantStarved || b.airStarved ? colAmber
                : colCyan;

            static void BoxBorder(VisualElement el, Color c, float w = 1f)
            {
                el.style.borderTopWidth = w; el.style.borderBottomWidth = w;
                el.style.borderLeftWidth = w; el.style.borderRightWidth = w;
                el.style.borderTopColor = c; el.style.borderBottomColor = c;
                el.style.borderLeftColor = c; el.style.borderRightColor = c;
            }
            static void Radius(VisualElement el, float r)
            {
                el.style.borderTopLeftRadius = r; el.style.borderTopRightRadius = r;
                el.style.borderBottomLeftRadius = r; el.style.borderBottomRightRadius = r;
            }
            static string F(float v, string fmt) => GridEngineWorks.Fmt(v, fmt);

            var root = new VisualElement { name = "CustomEngineDashboard" };
            root.style.width = 430;
            root.style.flexGrow = 0;
            root.style.flexShrink = 0;
            root.style.alignSelf = Align.Center;
            root.style.backgroundColor = bgObsidian;
            BoxBorder(root, new Color(0.28f, 0.44f, 0.58f, 0.38f), 1f);
            Radius(root, 10f);
            root.style.paddingLeft = 14; root.style.paddingRight = 14;
            root.style.paddingTop = 12; root.style.paddingBottom = 12;

            // ── Header ───────────────────────────────────────────────────
            var hdr = new VisualElement();
            hdr.style.flexDirection = FlexDirection.Row;
            hdr.style.alignItems = Align.Center;
            hdr.style.justifyContent = Justify.SpaceBetween;
            hdr.style.marginBottom = 10;
            hdr.style.paddingBottom = 8;
            hdr.style.borderBottomWidth = 1;
            hdr.style.borderBottomColor = hair;

            var titleCol = new VisualElement { style = { flexGrow = 1, flexShrink = 1, marginRight = 8 } };
            var titleLbl = new Label($"{GridEngineWorks.GetScaleLabel(s.scale).ToUpperInvariant()} {GridEngineWorks.GetLayoutNote(s.config, s.cylinders)}");
            titleLbl.style.fontSize = 16;
            titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLbl.style.color = textPrimary;
            titleCol.Add(titleLbl);

            var subLbl = new Label($"{GridEngineWorks.GetScaleDimsLabel(s.scale)} · {F(b.displacementL, "0.#")} L · {s.fuel.DisplayName()} · {MassFormat.Format(eng.TotalMass)}");
            subLbl.style.fontSize = 11;
            subLbl.style.color = textSilver;
            subLbl.style.marginTop = 1;
            titleCol.Add(subLbl);
            hdr.Add(titleCol);

            var rightHdr = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0 } };
            var pill = new Label(statusTxt);
            pill.style.fontSize = 10;
            pill.style.unityFontStyleAndWeight = FontStyle.Bold;
            pill.style.color = statusCol;
            pill.style.backgroundColor = new Color(statusCol.r, statusCol.g, statusCol.b, 0.14f);
            pill.style.paddingLeft = 8; pill.style.paddingRight = 8;
            pill.style.paddingTop = 3; pill.style.paddingBottom = 3;
            pill.style.marginRight = 8;
            BoxBorder(pill, new Color(statusCol.r, statusCol.g, statusCol.b, 0.45f), 1f);
            Radius(pill, 4f);
            rightHdr.Add(pill);

            var closeBtn = new Button(() => GameUIController.Instance?.CloseAll()) { text = "×" };
            closeBtn.style.width = 26; closeBtn.style.height = 26;
            closeBtn.style.fontSize = 17;
            closeBtn.style.color = textPrimary;
            closeBtn.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            closeBtn.style.paddingLeft = 0; closeBtn.style.paddingRight = 0;
            closeBtn.style.paddingTop = 0; closeBtn.style.paddingBottom = 0;
            BoxBorder(closeBtn, hair, 1f);
            Radius(closeBtn, 5f);
            rightHdr.Add(closeBtn);
            hdr.Add(rightHdr);
            root.Add(hdr);

            // ── Compact 2×2 Telemetry Grid ───────────────────────────────
            var grid = new VisualElement();
            grid.style.flexDirection = FlexDirection.Row;
            grid.style.flexWrap = Wrap.Wrap;
            grid.style.justifyContent = Justify.SpaceBetween;
            grid.style.marginBottom = 8;

            VisualElement TelemetryCard(string cap, string val, string sub, Color accent, float bar01)
            {
                var c = new VisualElement();
                c.style.width = new Length(48.8f, LengthUnit.Percent);
                c.style.backgroundColor = bgCard;
                BoxBorder(c, hair, 1f);
                c.style.borderLeftWidth = 3;
                c.style.borderLeftColor = accent;
                Radius(c, 6f);
                c.style.paddingLeft = 10; c.style.paddingRight = 9;
                c.style.paddingTop = 7; c.style.paddingBottom = 7;
                c.style.marginBottom = 6;

                var capL = new Label(cap);
                capL.style.fontSize = 10;
                capL.style.unityFontStyleAndWeight = FontStyle.Bold;
                capL.style.color = textSlate;
                c.Add(capL);

                var valL = new Label(val);
                valL.style.fontSize = 14;
                valL.style.unityFontStyleAndWeight = FontStyle.Bold;
                valL.style.color = textPrimary;
                valL.style.marginTop = 1;
                c.Add(valL);

                if (!string.IsNullOrEmpty(sub))
                {
                    var subL = new Label(sub);
                    subL.style.fontSize = 10;
                    subL.style.color = textSilver;
                    subL.style.whiteSpace = WhiteSpace.Normal;
                    subL.style.marginTop = 1;
                    c.Add(subL);
                }

                if (bar01 >= 0f)
                {
                    var track = new VisualElement();
                    track.style.height = 4;
                    track.style.marginTop = 5;
                    track.style.backgroundColor = bgWell;
                    Radius(track, 2f);
                    var fill = new VisualElement();
                    fill.style.height = 4;
                    fill.style.width = new Length(Mathf.Clamp01(bar01) * 100f, LengthUnit.Percent);
                    fill.style.backgroundColor = accent;
                    Radius(fill, 2f);
                    track.Add(fill);
                    c.Add(track);
                }
                return c;
            }

            float actKw = eng.Running ? b.actualPowerKw : 0f;
            float pwrPct = b.ratedPowerKw > 0.1f ? actKw / b.ratedPowerKw : 0f;
            // 19.0.5 — the gauge reads the loop's *available* cooling, not its rated capability.
            float heatPct = eng.EffectiveCoolingKw > 0.1f ? b.heatRejectionKw / eng.EffectiveCoolingKw : 1f;
            string airSrc = air.Source switch
            {
                VoxelEngine.Thermal.AirSource.PipedOxygen => "Piped O2 line",
                VoxelEngine.Thermal.AirSource.RoomAir     => "Enclosed room air",
                VoxelEngine.Thermal.AirSource.Atmosphere  => "Open atmosphere",
                VoxelEngine.Thermal.AirSource.ClosedCycle => "Closed cycle",
                _ => "Blocked / vacuum"
            };
            string airNote = b.airStarved ? $"{airSrc} · insufficient O2" : airSrc;

            // 19.0.5 — casing temperature and the live loop state lead the card; the
            // tier name alone no longer answers "is it actually being cooled".
            string heatSub = $"{F(eng.CasingTemperatureC, "0")}°C casing · {eng.CoolantLabel}";
            if (eng.CoolantStarved) heatSub = $"NO COOLANT · needs {eng.CoolantLabel}";
            else if (eng.ThermalTripped) heatSub = $"TRIPPED · cooling to {F(GridCustomEngine.RecoverTemperatureC, "0")}°C";
            else if (eng.PowerDerate01 < 0.999f) heatSub = $"{F(eng.CasingTemperatureC, "0")}°C casing · derated {F(eng.PowerDerate01 * 100f, "0")}%";

            grid.Add(TelemetryCard("POWER OUTPUT",
                $"{F(actKw, "0")} / {F(b.ratedPowerKw, "0")} kW",
                eng.Running ? "Active grid + shaft load" : "Idle / disconnected",
                eng.Running ? colGreen : colCyan, pwrPct));
            grid.Add(TelemetryCard("TORQUE & RPM",
                $"{F(eng.CurrentTorque, "0")} N·m",
                $"{F(eng.CurrentRPM, "0")} / {F(b.peakRpm, "0")} RPM peak",
                colCyan, b.peakRpm > 1f ? eng.CurrentRPM / b.peakRpm : 0f));
            grid.Add(TelemetryCard("THERMAL / COOLING",
                $"{F(b.heatRejectionKw, "0")} / {F(eng.EffectiveCoolingKw, "0")} kW",
                heatSub,
                eng.IsOverheating ? colRed : heatPct > 0.80f ? colAmber : colGreen, heatPct));
            grid.Add(TelemetryCard("AIR / O2 SUPPLY",
                $"{F(b.airQuality01 * 100f, "0")}% O2",
                airNote,
                b.airStarved ? colAmber : colGreen, b.airQuality01));
            root.Add(grid);

            // ── Fuel Tanks & Supply Section ──────────────────────────────
            var fuelCard = new VisualElement();
            fuelCard.style.backgroundColor = bgCard;
            BoxBorder(fuelCard, hair, 1f);
            Radius(fuelCard, 6f);
            fuelCard.style.paddingLeft = 10; fuelCard.style.paddingRight = 10;
            fuelCard.style.paddingTop = 8; fuelCard.style.paddingBottom = 8;
            fuelCard.style.marginBottom = 8;

            var fcHdr = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween, marginBottom = 6 } };
            var fcTitle = new Label("FUEL TANKS & SUPPLY");
            fcTitle.style.fontSize = 10;
            fcTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            fcTitle.style.color = textSilver;
            fcHdr.Add(fcTitle);

            float burnLpm = (eng.Running ? eng.LiveFuelBurnLps : b.fuelBurnLps) * 60f;
            var etaLbl = new Label($"{F(burnLpm, "0.0")} L/m · ETA {GridCustomEngine.FormatDuration(eng.EstimatedFuelSecondsRemaining)}");
            etaLbl.style.fontSize = 10;
            etaLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            etaLbl.style.color = eng.FuelAvailableL > 0.05f ? colAmber : colOrange;
            fcHdr.Add(etaLbl);
            fuelCard.Add(fcHdr);

            void AddLiquidBar(string name, float curL, float capL, string tag, Color fillCol)
            {
                var row = new VisualElement { style = { marginBottom = 5 } };
                var top = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween, marginBottom = 2 } };
                var nm = new Label(name);
                nm.style.fontSize = 11;
                nm.style.color = textPrimary;
                top.Add(nm);
                float pct = capL > 0.01f ? Mathf.Clamp01(curL / capL) : 0f;
                var val = new Label($"{F(curL, "0.#")} / {F(capL, "0")} L ({F(pct * 100f, "0")}%) · {tag}");
                val.style.fontSize = 10;
                val.style.color = textSilver;
                top.Add(val);
                row.Add(top);

                var tr = new VisualElement { style = { height = 6, backgroundColor = bgWell } };
                Radius(tr, 3f);
                var fl = new VisualElement { style = { height = 6, width = new Length(pct * 100f, LengthUnit.Percent), backgroundColor = fillCol } };
                Radius(fl, 3f);
                tr.Add(fl);
                row.Add(tr);
                fuelCard.Add(row);
            }

            AddLiquidBar($"Internal {s.fuel.DisplayName()} Tank", eng.FuelBufferL, eng.FuelBufferCapacityL,
                eng.FuelBufferL > 0.05f ? "MATCHED" : "DRY",
                eng.FuelBufferL > 0.05f ? colAmber : colRed);

            if (eng.HasCoolantTank)
            {
                // 19.0.5 — this buffer now drains against rejected heat, and the label names
                // the liquid the tier actually needs instead of assuming water.
                string coolTag = eng.CoolantBufferL <= 0.05f
                    ? $"DRY · needs {eng.CoolantLabel}"
                    : eng.LiveCoolantLps > 0.0001f
                        ? $"{F(eng.LiveCoolantLps, "0.00")} L/s draw"
                        : "SEALED";
                AddLiquidBar($"{eng.CoolantLabel} Loop", eng.CoolantBufferL, eng.CoolantBufferCapacityL,
                    coolTag,
                    eng.CoolantBufferL <= 0.05f ? colRed : eng.CasingTemperatureC >= GridCustomEngine.KnockingTemperatureC ? colAmber : colCyan);
            }

            eng.CollectMatchingFuelTanks(_customTankScratch);
            int maxShown = Mathf.Min(_customTankScratch.Count, 3);
            for (int i = 0; i < maxShown; i++)
            {
                var tk = _customTankScratch[i];
                AddLiquidBar(string.IsNullOrEmpty(tk.blockName) ? $"Fuel Tank #{i + 1}" : tk.blockName,
                    tk.stored, tk.capacity, tk.stored > 0.05f ? "GRID TANK" : "EMPTY",
                    tk.stored > 0.05f ? colGreen : colOrange);
            }
            if (eng.HasCoolantTank)
            {
                eng.CollectMatchingCoolantTanks(_customCoolantTankScratch);
                int coolShown = Mathf.Min(_customCoolantTankScratch.Count, 2);
                for (int i = 0; i < coolShown; i++)
                {
                    var tk = _customCoolantTankScratch[i];
                    AddLiquidBar(string.IsNullOrEmpty(tk.blockName) ? $"{eng.CoolantLabel} Tank #{i + 1}" : tk.blockName,
                        tk.stored, tk.capacity, tk.stored > 0.05f ? "GRID TANK" : "EMPTY",
                        tk.stored > 0.05f ? colCyan : colOrange);
                }
                if (_customCoolantTankScratch.Count == 0 && eng.CoolantBufferL <= 0.05f)
                {
                    var coolWarn = new Label($"No {eng.CoolantLabel} connected — this engine will not start on a dry loop.");
                    coolWarn.style.fontSize = 10;
                    coolWarn.style.color = new Color(1f, 0.80f, 0.56f);
                    coolWarn.style.backgroundColor = new Color(0.32f, 0.16f, 0.06f, 0.55f);
                    coolWarn.style.paddingLeft = 7; coolWarn.style.paddingRight = 7;
                    coolWarn.style.paddingTop = 4; coolWarn.style.paddingBottom = 4;
                    coolWarn.style.marginTop = 3;
                    coolWarn.style.whiteSpace = WhiteSpace.Normal;
                    BoxBorder(coolWarn, new Color(colOrange.r, colOrange.g, colOrange.b, 0.45f), 1f);
                    Radius(coolWarn, 4f);
                    fuelCard.Add(coolWarn);
                }
            }

            if (_customTankScratch.Count > maxShown)
            {
                var more = new Label($"+{_customTankScratch.Count - maxShown} more matching tank(s) on grid");
                more.style.fontSize = 10;
                more.style.color = textSlate;
                fuelCard.Add(more);
            }

            if (eng.FuelAvailableL < 0.05f)
            {
                var warn = new Label(_customTankScratch.Count == 0
                    ? $"No {s.fuel.DisplayName()} tank connected — place a matching tank or pipe {s.fuel.DisplayName()} to fill the internal buffer."
                    : $"All connected {s.fuel.DisplayName()} tanks are empty — refill to start engine.");
                warn.style.fontSize = 10;
                warn.style.color = new Color(1f, 0.80f, 0.56f);
                warn.style.backgroundColor = new Color(0.32f, 0.16f, 0.06f, 0.55f);
                warn.style.paddingLeft = 7; warn.style.paddingRight = 7;
                warn.style.paddingTop = 4; warn.style.paddingBottom = 4;
                warn.style.marginTop = 3;
                warn.style.whiteSpace = WhiteSpace.Normal;
                BoxBorder(warn, new Color(colOrange.r, colOrange.g, colOrange.b, 0.45f), 1f);
                Radius(warn, 4f);
                fuelCard.Add(warn);
            }
            root.Add(fuelCard);

            // Concealed engine room warning (only when enclosed)
            var room = VoxelEngine.Pressure.GridPressureSystem.ConcealedRoom(eng);
            if (room != null)
            {
                var rmBar = new Label($"Compartment Air: {F(room.AirTemperatureC, "0")}°C · Exhaust {F(room.ExhaustLoad01 * 100f, "0")}%"
                    + (room.IsOverheating ? " — vent room to prevent damage" : ""));
                rmBar.style.fontSize = 10;
                rmBar.style.color = room.IsOverheating ? colRed : textSilver;
                rmBar.style.marginBottom = 8;
                rmBar.style.whiteSpace = WhiteSpace.Normal;
                root.Add(rmBar);
            }

            // ── Air Fallback Toggle + Footer Actions ─────────────────────
            var airRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, justifyContent = Justify.SpaceBetween, marginBottom = 8 } };
            var airLbl = new Label("Allow Room Air Fallback");
            airLbl.style.fontSize = 11;
            airLbl.style.color = textSilver;
            airRow.Add(airLbl);

            var fbBtn = new Button(() => eng.ToggleAirFallback())
            {
                text = s.allowAirFallback ? "FALLBACK ON" : "STRICT PIPED O2"
            };
            fbBtn.style.height = 24;
            fbBtn.style.fontSize = 10;
            fbBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            fbBtn.style.paddingLeft = 10; fbBtn.style.paddingRight = 10;
            fbBtn.style.color = s.allowAirFallback ? colGreen : colAmber;
            fbBtn.style.backgroundColor = s.allowAirFallback ? new Color(0.08f, 0.24f, 0.18f) : new Color(0.26f, 0.18f, 0.07f);
            BoxBorder(fbBtn, s.allowAirFallback ? new Color(colGreen.r, colGreen.g, colGreen.b, 0.45f) : new Color(colAmber.r, colAmber.g, colAmber.b, 0.45f), 1f);
            Radius(fbBtn, 4f);
            airRow.Add(fbBtn);
            root.Add(airRow);

            if (!eng.Running && eng.StartRefusalReason.Length > 0)
            {
                var refusal = new Label(eng.StartRefusalReason);
                refusal.style.fontSize = 10;
                refusal.style.color = colAmber;
                refusal.style.marginBottom = 6;
                refusal.style.whiteSpace = WhiteSpace.Normal;
                root.Add(refusal);
            }

            var footer = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            bool canStart = b.CanRun && eng.FuelAvailableL > 0.01f
                && !eng.ThermalTripped && eng.CasingTemperatureC <= GridCustomEngine.RecoverTemperatureC
                && (!eng.HasCoolantTank || eng.CoolantBufferL > 0.05f || eng.GridCoolantAvailableL > 0.01f);
            var toggle = new Button(() => eng.SetRunning(!eng.Running))
            {
                text = eng.Running ? "STOP ENGINE"
                    : eng.ThermalTripped ? "COOLING DOWN"
                    : eng.OutOfFuel ? "OUT OF FUEL"
                    : eng.CoolantStarved ? $"NO COOLANT ({eng.CoolantLabel.ToUpperInvariant()})"
                    : b.airStarved ? "NO AIR"
                    : "START ENGINE"
            };
            toggle.SetEnabled(eng.Running || canStart);
            toggle.style.flexGrow = 1;
            toggle.style.height = 36;
            toggle.style.marginRight = 8;
            toggle.style.fontSize = 12;
            toggle.style.unityFontStyleAndWeight = FontStyle.Bold;
            toggle.style.color = Color.white;
            toggle.style.backgroundColor = eng.Running ? new Color(0.56f, 0.16f, 0.15f) : new Color(0.08f, 0.46f, 0.30f);
            BoxBorder(toggle, eng.Running ? new Color(colRed.r, colRed.g, colRed.b, 0.55f) : new Color(colGreen.r, colGreen.g, colGreen.b, 0.55f), 1f);
            Radius(toggle, 5f);
            footer.Add(toggle);

            var reclaim = new Button(() =>
            {
                if (eng.DismantleToPlayer())
                    GameUIController.Instance?.CloseAll();
            }) { text = "DISMANTLE" };
            reclaim.style.width = 96;
            reclaim.style.height = 36;
            reclaim.style.fontSize = 10;
            reclaim.style.unityFontStyleAndWeight = FontStyle.Bold;
            reclaim.style.color = textSilver;
            reclaim.style.backgroundColor = new Color(0.14f, 0.17f, 0.22f);
            BoxBorder(reclaim, hair, 1f);
            Radius(reclaim, 5f);
            footer.Add(reclaim);
            root.Add(footer);

            return root;
        }

        private static VisualElement GeneratorPanel(GridMaritimeGenerator gen, MachineUIs.SlotBuilder slot)
        {
            var p = T.MachinePanel();

            string status;
            Color statusColor;
            if (gen.CriticalFailure)         { status = "⛔ CRITICAL HEAT"; statusColor = T.AccentRed; }
            else if (gen.GeneratedWatts > 1f) { status = "● GENERATING";   statusColor = T.AccentGreen; }
            else                              { status = "○ IDLE";         statusColor = T.AccentDim; }

            var (hdr, _, _, _) = T.HeaderRow("🔌 Maritime Generator", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(gen.CriticalFailure ? 0 : gen.GeneratedWatts > 1f ? 2 : 1));

            // ── Power production ──────────────────────────────────────
            p.Add(GridUIHelpers.SectionTitle("Power Production"));
            p.Add(T.StatRow("⚡", "Output", PowerFormat.Watts(gen.GeneratedWatts), T.AccentGreen));

            string rated = PowerFormat.Watts(gen.EffectiveMaxWattOutput);
            if (gen.ModuleOutputMultiplier > 1.001f)
                rated += $"  ({PowerFormat.Watts(gen.maxWattOutput)} × {gen.ModuleOutputMultiplier:0.##} modules)";
            p.Add(T.StatRow("📊", "Rated Max", rated, T.AccentCyan));
            p.Add(T.StatRow("⚙", "Shaft Speed", $"{gen.CurrentRPM:0} RPM", T.AccentTeal));

            // Speed bonus: the faster the shaft spins (relative to rated speed),
            // the more power the generator squeezes out — up to +50%.
            p.Add(T.StatRow("🚀", "Speed Bonus",
                $"×{gen.CurrentSpeedBonusMultiplier:0.00} output (max ×{1f + gen.maxSpeedBonus:0.00})",
                gen.CurrentSpeedBonusMultiplier > 1.01f ? T.AccentGold : T.TextSecondary));

            // Production bar.
            float prodRatio = gen.EffectiveMaxWattOutput > 0f ? Mathf.Clamp01(gen.GeneratedWatts / gen.EffectiveMaxWattOutput) : 0f;
            var (prodBar, _) = T.ProgressBar(prodRatio, T.AccentGreen, 8, true);
            p.Add(prodBar);

            p.Add(T.Spacer(8));

            // ── Temperature + coolant ─────────────────────────────────
            p.Add(GridUIHelpers.SectionTitle("Thermal"));
            Color heatColor = gen.CriticalFailure ? T.AccentRed
                            : gen.TemperatureC >= GridCustomEngine.KnockingTemperatureC ? T.AccentAmber
                            : T.AccentGreen;
            p.Add(T.StatRow("🌡", "Temperature", $"{gen.TemperatureC:0}°C", heatColor));
            var (heatBar, _) = T.ProgressBar(gen.Heat01, heatColor, 6, false);
            p.Add(heatBar);
            AddHullHeatRows(p, gen);
            AddEngineRoomRows(p, (GridBlock)gen);
            if (gen.CriticalFailure)
            {
                p.Add(T.Spacer(4));
                var crit = T.StatusPill("⛔ CRITICAL HEAT — OUTPUT CUT · COOL BELOW 80°C TO RECOVER", T.AccentRed);
                p.Add(crit.pill);
            }

            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.SpaceAround;
            Color batColor = gen.BufferFill01 > 0.2f ? T.AccentGreen : T.AccentRed;
            gaugeRow.Add(T.TankGauge("BUFFER", gen.BufferFill01, batColor,
                $"{gen.BufferCharge:0} / {gen.bufferCapacityWh:0} Wh", 70, 120));
            gaugeRow.Add(T.TankGauge("COOLANT", gen.CoolantFill01, new Color(0.25f, 0.55f, 0.95f),
                $"{gen.CoolantBuffer:0} / {gen.coolantCapacity:0} L", 70, 120));
            p.Add(gaugeRow);
            p.Add(T.Muted("Smooths output — the generator charges this buffer from " +
                          "shaft power, then feeds steady electricity to the grid."));

            // ── Upgrade modules ───────────────────────────────────────
            var moduleSlots = gen.GetModuleSlots();
            if (moduleSlots != null && slot != null)
            {
                p.Add(T.Spacer(6));
                p.Add(GridUIHelpers.SectionTitle($"Upgrade Modules ({GridMaritimeGenerator.MaxModuleSlots} slots)"));
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(moduleSlots), "Modules"));
                var moduleGrid = T.SlotGrid(GridMaritimeGenerator.MaxModuleSlots);
                for (int i = 0; i < moduleSlots.Size; i++)
                    moduleGrid.Add(slot(moduleSlots, i, moduleSlots.GetSlot(i), false, true));
                p.Add(moduleGrid);

                if (gen.EfficiencyChipCount > 0)
                    p.Add(T.StatRow("🧩", "Efficiency Chip", $"Output ×{gen.ModuleOutputMultiplier:0.##} · requires active coolant flow", T.AccentPurple));
                else
                    p.Add(T.Muted("Socket an Efficiency Tuning Chip (+40% max output, requires coolant) " +
                                  "or a Super-Cooler Radiator Jacket (+200% heat dissipation, draws water)."));

                if (gen.RadiatorModuleCount > 0)
                {
                    Color radColor = gen.RadiatorCoolingActive ? T.AccentCyan : T.AccentRed;
                    p.Add(T.StatRow("💧", "Radiator Water", gen.RadiatorCoolingActive ? "FLOWING" : "DRY — DRAWING", radColor));
                    var (radBar, _) = T.ProgressBar(gen.RadiatorWaterFill01, radColor, 5, false);
                    p.Add(radBar);
                }
            }

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  GEARBOX — torque/speed in-out, gear ratio, overstress
        // ════════════════════════════════════════════════════════════════
        private static VisualElement GearboxPanel(GridGearbox gb)
        {
            var p = T.MachinePanel();

            string status = gb.IsOverstressed ? "⚠ OVERSTRESSED" : "● OPERATIONAL";
            Color statusColor = gb.IsOverstressed ? T.AccentRed : T.AccentGreen;

            var (hdr, _, _, _) = T.HeaderRow("⚙ Gearbox", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(gb.IsOverstressed ? 0 : 2));

            // ── Two-column: input vs output ───────────────────────────
            p.Add(GridUIHelpers.SectionTitle("Torque & Speed"));

            // Gear ratio display.
            p.Add(T.StatRow("🔩", "Gear Ratio", $"{gb.EffectiveRatio:0.##}×", T.AccentGold));
            if (Mathf.Abs(gb.AppliedRatio - gb.EffectiveRatio) > 0.01f)
                p.Add(T.StatRow("⛔", "Governed Ratio", $"{gb.AppliedRatio:0.##}× at current RPM", T.AccentAmber));
            p.Add(T.StatRow("⚡", "Max Speed", $"{gb.maxOutputSpeed:0} RPM", T.AccentCyan));

            p.Add(T.Spacer(4));

            // Input stats.
            p.Add(T.StatRow("↙", "Input Speed", $"{gb.InputRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("↙", "Input Torque", $"{gb.InputTorque:0} N·m", T.TextSecondary));

            // Output stats.
            p.Add(T.StatRow("↗", "Output Speed", $"{gb.OutputRPM:0} RPM", T.AccentTeal));
            float outTorque = gb.gearRatio > 0.01f ? 1f / gb.gearRatio : 0f;
            p.Add(T.StatRow("↗", "Output Torque", $"{gb.OutputTorque:0} N·m · {outTorque * 100f:0}%", T.AccentGold));
            p.Add(T.StatRow("⛓", "Mechanical Load", $"{gb.MechanicalLoadRatio * 100f:0}%", gb.MechanicalLoadRatio > 1f ? T.AccentRed : T.AccentTeal));

            p.Add(T.Spacer(6));

            // Stress bar.
            Color stressColor = gb.IsOverstressed ? T.AccentRed
                              : gb.Stress01 > 0.7f ? T.AccentAmber
                              : T.AccentGreen;
            p.Add(T.StatRow("📈", "Stress", $"{gb.Stress01 * 100f:0}%", stressColor));
            var (stressBar, _) = T.ProgressBar(gb.Stress01, stressColor, 6, false);
            p.Add(stressBar);

            if (gb.IsOverstressed)
            {
                p.Add(T.Spacer(4));
                var warn = T.StatusPill("⚠ OVERSTRESSED — REDUCE GEAR RATIO!", T.AccentRed);
                p.Add(warn.pill);
            }

            // ── Free-form ratio: type a number or drag the slider ─────
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Gear Ratio"));

            var slider = new Slider(GridGearbox.MinGearRatio, GridGearbox.MaxGearRatio)
            {
                value = gb.EffectiveRatio,
                showInputField = true, // the player can type e.g. 6 for 6× directly
                lowValue = GridGearbox.MinGearRatio,
                highValue = GridGearbox.MaxGearRatio,
            };
            slider.style.marginTop = 2;

            var ratioSummary = new Label();
            ratioSummary.style.fontSize = 10;
            ratioSummary.style.marginTop = 4;
            ratioSummary.style.color = new StyleColor(T.TextSecondary);
            ratioSummary.style.whiteSpace = WhiteSpace.Normal;

            void UpdateSummary()
            {
                float r = gb.EffectiveRatio;
                ratioSummary.text =
                    $"Output: speed ×{r:0.##}  ·  torque ÷{r:0.##}" +
                    (r > 1f ? "   (high gear — speed build)" : r < 1f ? "   (low gear — heavy loads)" : "   (1:1 direct drive)");
            }

            // Do not write back into the slider while its text field is being edited:
            // that used to replace a partially typed value every 4 Hz panel refresh.
            slider.RegisterValueChangedCallback(evt =>
            {
                gb.SetRatio(evt.newValue);   // applies live through the propulsion job
                UpdateSummary();
            });

            var numberField = slider.Q<TextField>();
            if (numberField != null)
            {
                numberField.RegisterCallback<FocusInEvent>(_ => IsNumericInputFocused = true);
                numberField.RegisterCallback<FocusOutEvent>(_ => IsNumericInputFocused = false);
            }
            slider.RegisterCallback<DetachFromPanelEvent>(_ => IsNumericInputFocused = false);
            slider.RegisterCallback<WheelEvent>(evt =>
            {
                if (Mathf.Abs(evt.delta.y) < 0.001f) return;
                // Fine 0.05× adjustments by wheel; Shift accelerates to 0.25×.
                float step = evt.shiftKey ? 0.25f : 0.05f;
                gb.SetRatio(gb.EffectiveRatio + Mathf.Sign(-evt.delta.y) * step);
                slider.SetValueWithoutNotify(gb.EffectiveRatio);
                UpdateSummary();
                evt.StopPropagation();
            });
            UpdateSummary();

            p.Add(slider);
            p.Add(ratioSummary);
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Bidirectional: power can enter from EITHER side — the opposite side " +
                          "automatically becomes the output. Higher ratio = faster output but less " +
                          "torque. Low ratios for heavy props, high ratios for generators."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  BILGE PUMP — draining status
        // ════════════════════════════════════════════════════════════════
        private static VisualElement BilgePumpPanel(GridBilgePump bp)
        {
            var p = T.MachinePanel();

            bool hasPower = bp.Grid != null && bp.Grid.HasPower;
            string status = !hasPower ? "⚠ NO POWER" : bp.IsActive ? "● DRAINING" : "○ STANDBY";
            Color statusColor = !hasPower ? T.AccentRed : bp.IsActive ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("💧 Bilge Pump", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!hasPower ? 0 : bp.IsActive ? 2 : 1));

            p.Add(GridUIHelpers.SectionTitle("Draining"));
            p.Add(T.StatRow("🚿", "Drain Rate", $"{bp.drainRate:0.#} kg/s per hull", T.AccentCyan));
            p.Add(T.StatRow("📏", "Radius", $"{bp.drainRadiusCells:0} cells", T.AccentTeal));
            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(bp.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("📊", "Status", bp.IsActive ? "Actively draining waterlogged hulls" : "No waterlogged hulls in range", T.TextSecondary));

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Scans nearby hull blocks and removes absorbed water. " +
                          "Essential for untreated-wood ships in storms or after hull breaches."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  PROPELLER — speed, torque, thrust
        // ════════════════════════════════════════════════════════════════
        // ════════════════════════════════════════════════════════════════
        //  MARINE WATER PUMP
        // ════════════════════════════════════════════════════════════════
        private static VisualElement MarineWaterPumpPanel(GridMarineWaterPump mwp)
        {
            var p = T.MachinePanel();

            string status = !mwp.IsSubmerged ? "⚠ NOT SUBMERGED" : mwp.IsPumping ? "● PUMPING" : "○ IDLE";
            Color statusColor = !mwp.IsSubmerged ? T.AccentRed : mwp.IsPumping ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("🌊 Marine Water Pump", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!mwp.IsSubmerged ? 0 : mwp.IsPumping ? 2 : 1));

            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.Center;
            gaugeRow.Add(T.TankGauge("WATER", mwp.Fill01, new Color(0.25f, 0.55f, 0.95f),
                $"{mwp.Buffer:0} / {mwp.bufferCapacity:0} L", 70, 120));
            p.Add(gaugeRow);
            p.Add(T.Spacer(6));

            p.Add(T.StatRow("🚿", "Pump Rate", $"{mwp.pumpRate:0} L/s", T.AccentCyan));
            p.Add(T.StatRow("📏", "Suction Depth", $"{mwp.suctionDepth:0.#} m", T.AccentTeal));
            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(mwp.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("🌊", "Submerged", mwp.IsSubmerged ? "Yes — pumping from ocean" : "No — must be below waterline", T.TextSecondary));

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Sucks water from the ocean and pushes it into connected Water tanks. " +
                          "Place below the waterline. Used for engine coolant supply."));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static VisualElement PropellerPanel(GridPropeller prop)
        {
            var p = T.MachinePanel();

            bool spinning = prop.CurrentRPM > 1f;
            string status = spinning ? "● SPINNING" : "○ STOPPED";
            Color statusColor = spinning ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow($"🌀 {prop.blockName}", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(spinning ? 2 : 1));

            p.Add(GridUIHelpers.SectionTitle("Propulsion"));
            p.Add(T.StatRow("⚙", "Speed", $"{prop.CurrentRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("🌊", "Submergence", $"{prop.Submergence * 100f:0}%", T.AccentBlue));
            p.Add(T.StatRow("🚀", "Thrust", PowerFormat.Newtons(prop.CurrentThrustN), T.AccentGreen));
            p.Add(T.StatRow("📐", "Size", $"{prop.propellerSize:0}×", T.AccentCyan));

            // Submergence bar.
            var (subBar, _) = T.ProgressBar(prop.Submergence, T.AccentBlue, 6, false);
            p.Add(subBar);

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Thrust = RPM × Submergence × Size. " +
                          "Must be below the waterline to generate thrust."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  ELECTRICAL PROPELLER — speed, thrust, power usage
        // ════════════════════════════════════════════════════════════════
        private static VisualElement EPropellerPanel(GridElectricalPropeller ep)
        {
            var p = T.MachinePanel();

            bool spinning = ep.CurrentRPM > 1f;
            bool commanded = ep.CommandedPowerWatts > 0.01f;
            bool powerLimited = commanded && ep.PowerAvailability01 < 0.99f;
            string status = !ep.Enabled ? "○ OFFLINE"
                : !commanded ? "○ STANDBY"
                : powerLimited ? $"◐ POWER {ep.PowerAvailability01 * 100f:0}%"
                : spinning ? "● SPINNING"
                : "○ STOPPED";
            Color statusColor = !ep.Enabled ? T.AccentDim
                : powerLimited ? T.AccentAmber
                : spinning ? T.AccentGreen
                : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("⚡ Electrical Propeller", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(spinning ? 2 : 1));

            p.Add(GridUIHelpers.SectionTitle("Propulsion"));
            p.Add(T.StatRow("⚙", "Speed", $"{ep.CurrentRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("🚀", "Thrust", PowerFormat.Newtons(ep.CurrentThrustN), T.AccentGreen));
            p.Add(T.StatRow("📐", "Size", $"{ep.propellerSize:0}×", T.AccentCyan));

            p.Add(T.Spacer(4));
            p.Add(GridUIHelpers.SectionTitle("Power"));
            p.Add(T.StatRow("⌁", "Command", PowerFormat.Watts(ep.CommandedPowerWatts), T.AccentGold));
            p.Add(T.StatRow("⚡", "Delivered", PowerFormat.Watts(ep.DeliveredPowerWatts),
                ep.PowerAvailability01 >= 0.99f ? T.AccentGreen : T.AccentAmber));
            p.Add(T.StatRow("📊", "Grid Service", $"{ep.PowerAvailability01 * 100f:0}%", T.AccentCyan));
            p.Add(T.StatRow("▣", "Rated Max", PowerFormat.Watts(ep.powerDrawWatts), T.AccentAmber));
            var (powerBar, _) = T.ProgressBar(ep.PowerAvailability01, T.AccentCyan, 6, false);
            p.Add(powerBar);

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Commanded draw is billed once by the grid power bus. Delivered power sets real RPM and thrust. " +
                          "Must be below the waterline to generate thrust."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  TURBOCHARGER — boost pressure + turbo rotations
        // ════════════════════════════════════════════════════════════════
        private static VisualElement TurbochargerPanel(GridTurbocharger tc)
        {
            var p = T.MachinePanel();

            string status = tc.IsConnected ? "● BOOSTING" : "○ DISCONNECTED";
            Color statusColor = tc.IsConnected ? T.AccentGreen : T.AccentRed;

            var (hdr, _, _, _) = T.HeaderRow("🌀 Turbocharger", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(tc.IsConnected ? 2 : 0));

            p.Add(GridUIHelpers.SectionTitle("Boost"));
            p.Add(T.StatRow("📊", "Boost Pressure", $"{tc.BoostPressure:0.##} bar", T.AccentGold));
            p.Add(T.StatRow("🔄", "Turbo Rotations", $"{tc.TurboRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("⚡", "Boost Multiplier", $"{tc.EffectiveBoost:0.00}× torque ({tc.tier})", T.AccentGreen));

            // Pressure bar (0..4 bar range).
            float pressureRatio = Mathf.Clamp01(tc.BoostPressure / 4f);
            var (presBar, _) = T.ProgressBar(pressureRatio, T.AccentGold, 8, false);
            p.Add(presBar);

            p.Add(T.Spacer(6));
            if (!tc.IsConnected)
                p.Add(T.Muted("Place directly next to a Giant Diesel Engine to boost its torque by 40%."));
            else
                p.Add(T.Muted("Connected to a Giant Diesel. The red core glows under load."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  WATERWHEEL — dual-mode status
        // ════════════════════════════════════════════════════════════════
        private static VisualElement WaterwheelPanel(GridWaterwheel ww)
        {
            var p = T.MachinePanel();

            bool spinning = ww.CurrentRPM > 1f;
            string status = spinning ? "● SPINNING" : "○ STILL";
            Color statusColor = spinning ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("🌊 Waterwheel", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(spinning ? 2 : 1));

            p.Add(GridUIHelpers.SectionTitle("Mechanical"));
            p.Add(T.StatRow("⚙", "Speed", $"{ww.CurrentRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("🌊", "Submergence", $"{ww.Submergence * 100f:0}%", T.AccentBlue));
            p.Add(T.StatRow("📐", "Wheel Size", $"{ww.wheelSize:0}×", T.AccentCyan));

            p.Add(T.Spacer(6));
            p.Add(T.Muted("DUAL-MODE: Generates torque from water flow when stationary. " +
                          "Produces paddle thrust when driven by a shaft on a moving ship."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  DRIVE SHAFT — RPM passthrough
        // ════════════════════════════════════════════════════════════════
        private static VisualElement DriveShaftPanel(GridDriveShaft ds)
        {
            var p = T.MachinePanel();

            bool spinning = ds.CurrentRPM > 1f;
            string status = spinning ? "● ROTATING" : "○ STATIC";
            Color statusColor = spinning ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("🔗 Drive Shaft", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(spinning ? 2 : 1));

            p.Add(T.StatRow("⚙", "Speed", $"{ds.CurrentRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("⚡", "Max Safe RPM", $"{ds.maxSafeRPM:0} RPM", T.AccentAmber));

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Transmits torque from an engine to propellers, gearboxes, or generators. " +
                          "If disabled or destroyed, the propulsion chain stops downstream."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  WATERTIGHT SHAFT HOUSING — sealed mechanical pass-through
        // ════════════════════════════════════════════════════════════════
        private static VisualElement ShaftHousingPanel(GridShaftHousing housing)
        {
            var p = T.MachinePanel();
            bool spinning = housing.CurrentRPM > 1f;
            string status = spinning ? "● SEALED + ROTATING" : "● SEALED";
            Color statusColor = spinning ? T.AccentGreen : T.AccentTeal;

            var (hdr, _, _, _) = T.HeaderRow("◉ Watertight Shaft Housing", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!housing.waterproof ? 0 : spinning ? 2 : 1));
            p.Add(T.StatRow("⚙", "Shaft Speed", $"{housing.CurrentRPM:0} RPM", T.AccentTeal));
            p.Add(T.StatRow("⚡", "Max Safe RPM", $"{housing.maxSafeRPM:0} RPM", T.AccentAmber));
            p.Add(T.StatRow("💧", "Hull Seal", housing.waterproof ? "WATERTIGHT" : "CHECK SEAL", housing.waterproof ? T.AccentGreen : T.AccentRed));
            p.Add(T.Spacer(6));
            p.Add(T.Muted("A sealed hull block with a through-shaft. Use it where a mechanical line crosses the water-facing hull, then belt-link parallel shafts to branch additional outputs."));
            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  EXHAUST PIPE — venting status
        // ════════════════════════════════════════════════════════════════
        private static VisualElement ExhaustPipePanel(GridExhaustPipe ex)
        {
            var p = T.MachinePanel();

            string status = ex.IsVenting ? "● VENTING" : "○ IDLE";
            Color statusColor = ex.IsVenting ? T.AccentAmber : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("💨 Exhaust Pipe", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(ex.IsVenting ? 2 : 1));

            p.Add(T.StatRow("🌫", "Smoke Rate", $"{ex.smokeRate:0}/s", T.AccentAmber));
            p.Add(T.StatRow("💨", "Status", ex.IsVenting ? "Venting gas from adjacent engine(s)" : "No active engines adjacent", T.TextSecondary));

            // Roadmap 5.1 item 14: where the gas goes matters as much as how much there is.
            if (ex.ConcealedVent01 > 0.02f)
            {
                p.Add(T.StatRow("🏥", "Venting Into",
                    $"{ex.ConcealedVent01 * 100f:0}% trapped in a sealed compartment", T.AccentRed));
                var sroom = ex.ServedRoom;
                if (sroom != null)
                    p.Add(T.StatRow("🔥", "Room Air",
                        $"{sroom.AirTemperatureC:0} °C  ·  {VoxelEngine.Thermal.ThermalRules.RoomBandLabel(sroom.Band)}",
                        VoxelEngine.Thermal.ThermalRules.BandColor(sroom.Band)));
                p.Add(T.Muted("The plume stopped at the bulkhead. The room keeps the heat, the casing runs hotter, and the engine it serves feels back-pressure — this funnel needs an exhaust scrubber, or the space needs an opening."));
            }

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Every engine requires at least one adjacent exhaust pipe. " +
                          "Without one, exhaust gas backs up and the engine chokes. " +
                          "Emits visible smoke while venting — black for Giant Diesel, grey for small engines."));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  HELM — throttle + steer status
        // ════════════════════════════════════════════════════════════════
        private static VisualElement HelmPanel(GridHelm helm)
        {
            var p = T.MachinePanel();

            string status = helm.IsActive ? "● MANNED" : "○ UNMANNED";
            Color statusColor = helm.IsActive ? T.AccentGreen : T.AccentDim;

            var (hdr, _, _, _) = T.HeaderRow("🧭 Helm", status, statusColor);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(statusColor));

            if (helm.IsActive)
            {
                var maritime = helm.Grid?.Maritime;
                if (maritime != null)
                {
                    p.Add(GridUIHelpers.SectionTitle("Ship Controls"));
                    p.Add(T.StatRow("🚢", "Throttle", $"{maritime.Throttle * 100f:0}%", T.AccentGreen));
                    p.Add(T.StatRow("🧭", "Steer", $"{maritime.Steer:+0.00;-0.00;0}", T.AccentCyan));

                    // Throttle bar.
                    var (throttleBar, _) = T.ProgressBar(maritime.Throttle, T.AccentGreen, 8, true);
                    p.Add(throttleBar);
                }
            }

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Walk up and press E to take the helm. " +
                          "W = throttle up, S = throttle down, A/D = steer left/right."));

            StarshipTheme.Frame(p, statusColor);
            return p;
        }

        // ════════════════════════════════════════════════════════════════
        //  HULL MATERIAL — buoyancy + waterlogging status
        // ════════════════════════════════════════════════════════════════
        private static VisualElement HullPanel(GridHullBlock hull)
        {
            var p = T.MachinePanel();

            string status = hull.WaterloggedMass > 0.1f ? "⚠ WATERLOGGED" : "● DRY";
            Color statusColor = hull.WaterloggedMass > 0.1f ? T.AccentAmber : T.AccentGreen;

            var (hdr, _, _, _) = T.HeaderRow($"🧱 {hull.blockName}", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(hull.WaterlogFill01 > 0.5f ? 0 : hull.WaterloggedMass > 0.1f ? 1 : 2));

            p.Add(GridUIHelpers.SectionTitle("Material"));
            p.Add(T.StatRow("🌊", "Buoyancy", $"{hull.buoyancyFactor * 100f:0}%", T.AccentBlue));
            p.Add(T.StatRow("💧", "Waterproof", hull.waterproof ? "Yes" : "No — absorbs water",
                hull.waterproof ? T.AccentGreen : T.AccentAmber));
            p.Add(T.StatRow("⚖", "Base Mass", MassFormat.Format(hull.BlockMass), T.AccentCyan));
            p.Add(T.StatRow("❤", "Integrity", $"{hull.currentHP:0} / {hull.maxHP:0}", T.AccentGreen));

            if (hull.maxWaterlogging > 0f)
            {
                p.Add(T.Spacer(4));
                p.Add(GridUIHelpers.SectionTitle("Waterlogging"));
                p.Add(T.StatRow("💧", "Absorbed Water", $"{hull.WaterloggedMass:0.#} / {hull.maxWaterlogging:0} kg",
                    hull.WaterlogFill01 > 0.5f ? T.AccentRed : T.AccentAmber));
                var (logBar, _) = T.ProgressBar(hull.WaterlogFill01, T.AccentBlue, 8, true);
                p.Add(logBar);
                p.Add(T.Muted("Soaks up water while submerged, increasing mass. " +
                              "Use a Bilge Pump to drain."));
            }

            IndustrialTheme.Frame(p);
            return p;
        }

        // ── Helper ─────────────────────────────────────────────────────
        private static VisualElement Row()
        {
            var r = new VisualElement();
            r.style.flexDirection = FlexDirection.Row;
            r.style.alignItems = Align.Center;
            return r;
        }
    }
}
