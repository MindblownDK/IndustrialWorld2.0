// Assets/Scripts/VoxelEngine/GridSystem/UI/GridBlockUI.cs
//
// Builds the right-hand machine panel for an interactable grid block. Hooked into
// GameUIController's existing panel system, so it gets the real drag/drop slot
// widget (BuildSlot) and live container watching for free.
//
// Handles: Liquid Tank, Gas Tank, H2/O2 Generator, Battery, Cargo Container.
// (Chemical Plant / Refinery panels arrive in Phase 3.)

using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine.UIElements;
using VoxelEngine.Cosmos;
using VoxelEngine.Items;
using VoxelEngine.UI;
using T = VoxelEngine.UI.UITheme;

namespace VoxelEngine.GridSystem.UI
{
    public static class GridBlockUI
    {
        public static VisualElement BuildPanel(GridBlock block, MachineUIs.SlotBuilder slot)
        {
            // Maritime blocks have their own UI system.
            var maritimePanel = VoxelEngine.Maritime.MaritimeBlockUI.BuildPanel(block, slot);
            if (maritimePanel != null) return maritimePanel;

            var ledStrip = block != null ? block.GetComponent<VoxelEngine.Simulation.LEDStrip>() : null;
            if (ledStrip != null) return LEDStripPanel(ledStrip, block);

            switch (block)
            {
                case GridLiquidTank lt:     return LiquidTankPanel(lt);
                case GridGasTank gt:        return GasTankPanel(gt, slot);
                case GridH2O2Generator h2:  return MakeScrollable(H2O2Panel(h2, slot));
                case GridBattery bat:       return BatteryPanel(bat, slot);
                case GridWarpDrive wd:        return MakeScrollable(WarpDrivePanel(wd, slot));
                case GridWarpGate wg:         return MakeScrollable(WarpGatePanel(wg));
                case GridContainmentVault cv: return MakeScrollable(ContainmentVaultPanel(cv, slot));
                case GridSingularityHarvester sh: return MakeScrollable(HarvesterPanel(sh, slot));
                case GridLocatorBlock loc:  return MakeScrollable(LocatorPanel(loc));
                case GridSeasonMonitor sm:  return MakeScrollable(SeasonMonitorPanel(sm));
                case GridRailTruck rt:      return MakeScrollable(RailTruckPanel(rt));
                case GridRailCoupler rc:    return MakeScrollable(RailCouplerPanel(rc));
                case GridSatellitePayload sp2: return MakeScrollable(SatellitePayloadPanel(sp2));
                case GridSatelliteLab sl:   return MakeScrollable(SatelliteLabPanel(sl));
                case GridCargoContainer cc: return CargoPanel(cc, slot);
                case GridCargoDropHatch dh: return MakeScrollable(DropHatchPanel(dh, slot));
                case GridReceivingChute grc: return MakeScrollable(GridReceivingChutePanel(grc, slot));
                case GridWeapon gw:         return MakeScrollable(WeaponPanel(gw, slot));
                case GridRefinery rf:       return MakeScrollable(ProcessorPanel("⚗ Ship Refinery", rf.Current, rf.Progress01, rf.PowerDraw, rf.knownRecipes, rf.Grid, rf.selectedRecipe, r => rf.selectedRecipe = r));
                case GridChemicalPlant cp:  return MakeScrollable(ProcessorPanel("🧪 Ship Chemical Plant", cp.Current, cp.Progress01, cp.PowerDraw, cp.knownRecipes, cp.Grid, cp.selectedRecipe, r => cp.selectedRecipe = r));
                case GridPortableReactor pr: return MakeScrollable(ReactorPanel(pr, slot));
                case GridDockingPort dp:    return DockingPortPanel(dp, slot);
                case GridLandingGear lg:    return LandingGearPanel(lg);
                case GridWheel wh:          return MakeScrollable(WheelPanel(wh));
                case GridWheelTire tire:    return MakeScrollable(WheelTirePanel(tire));
                case GridSolarPanel sp:     return SolarPanel(sp);
                case GridHydrogenEngine he: return MakeScrollable(HydrogenEnginePanel(he));
                case GridDrill dr:          return MakeScrollable(DrillPanel(dr, slot));
                case GridElectricFurnace ef: return MakeScrollable(FurnacePanel(ef, slot));
                case GridBeacon bc:         return BeaconPanel(bc);
                case GridOreDetector od:    return MakeScrollable(OreDetectorPanel(od));
                case GridBiofarm bio:      return MakeScrollable(BiofarmPanel(bio, slot));
                case VoxelEngine.Maritime.GridEngineWorks ew: return EngineWorksPanel(ew);
                // 18.5.0-dev / 18.8.0-dev: the grid farm plots (Vertical Farm, Farm Box,
                // Grid Seed Planter) and the Grid Automatic Tree Farm.
                case GridFarmPlotBase plot: return MakeScrollable(GridFarmPlotPanel(plot, slot));
                case GridAutoTreeFarm atf:  return MakeScrollable(GridAutoTreeFarmPanel(atf, slot));
                case GridCryobed cryo:      return MakeScrollable(CryobedPanel(cryo));
                case GridSlidingDoor door:  return SlidingDoorPanel(door);
                case VoxelEngine.Pressure.GridAirVent vent: return MakeScrollable(AirVentPanel(vent));
                case VoxelEngine.Pressure.GridExhaustScrubber scrub: return MakeScrollable(ScrubberPanel(scrub));
                case VoxelEngine.Gas.GasVent gv: return MakeScrollable(VentDumpPanel(gv));
                case VoxelEngine.Gas.GridFlareStack fs: return MakeScrollable(FlareStackPanel(fs));
                case IndustrialWorld.Navigation.AutoRunPilot pilot:
                    return MakeScrollable(IndustrialWorld.Navigation.AutoRunPilotUI.BuildPanel(pilot));
                case VoxelEngine.Navigation.GridRouteRecorder rr: return MakeScrollable(VoxelEngine.Navigation.GridRouteUI.BuildPanel(rr));
                case VoxelEngine.Navigation.GridConnectorBlock pad: return MakeScrollable(VoxelEngine.Navigation.GridConnectorUI.BuildPanel(pad));
                case VoxelEngine.Simulation.GridLightBlock gl: return GridLightPanel(gl);
                default:                    return GenericPanel(block);
            }
        }

        /// <summary>
        /// Wraps a machine panel's content in a vertical ScrollView so tall panels
        /// (recipe books, many slot rows, tank gauges) never clip their slots —
        /// everything stays inside the box, scrollable when needed.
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

        // ── LIQUID TANK ───────────────────────────────────────────────────────
        private static VisualElement LiquidTankPanel(GridLiquidTank tank)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow($"🛢 Liquid Tank · {tank.liquidType.DisplayName()}",
                tank.Fill01 >= 0.99f ? "FULL" : "OK",
                tank.Fill01 >= 0.99f ? T.AccentAmber : T.AccentGreen);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(tank.stored > 0.001f ? 2 : 1));

            // Visual tank gauge.
            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.Center;
            gaugeRow.Add(T.TankGauge(tank.liquidType.DisplayName(), tank.Fill01, tank.liquidType.Color(),
                $"{tank.stored:0} / {tank.capacity:0} L", 70, 120));
            p.Add(gaugeRow);
            p.Add(T.Spacer(6));

            p.Add(T.StatRow("⚖", "Stored Mass", MassFormat.Format(tank.ContentMass), T.AccentCyan));
            p.Add(T.Spacer(4));

            // 21.7.0 — a residual fuel is the only liquid with a state to show. Any other
            // tank grows no control at all: its contents pour at 100% at any temperature, so
            // there is nothing here a player would ever want to touch.
            if (tank.NeedsHeating)
            {
                static string F(float v, string fmt) => VoxelEngine.Maritime.GridEngineWorks.Fmt(v, fmt);
                p.Add(GridUIHelpers.SectionTitle("Residual Fuel"));
                bool fullFlow = tank.FlowPercent >= 100;
                string tempLine = F(tank.LiquidTemperatureC, "0.0") + " °C · " + tank.ThermalStateWord
                    + " (" + F(tank.FlowPercent, "0") + "% FLOW)";
                p.Add(T.StatRow("🌡", "Fluid Temp", tempLine, fullFlow ? T.AccentGreen : T.AccentAmber));

                var heatRow = Row();
                heatRow.Add(T.SmallButton(tank.ImmersionHeaterEnabled ? "◉ Immersion Heater ON" : "○ Immersion Heater OFF", () =>
                {
                    tank.SetImmersionHeater(!tank.ImmersionHeaterEnabled);
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                }, tank.ImmersionHeaterEnabled ? T.AccentAmber : T.BgSlot));
                p.Add(heatRow);

                if (!tank.ImmersionHeaterEnabled)
                    p.Add(T.Muted("Cold residual fuel still pours at "
                        + F(LiquidTypeExt.HfoColdFlow01 * 100f, "0")
                        + "% — warm the tank for full flow and full power."));
                else if (!tank.HeaterRunning)
                    p.Add(T.Muted(F(tank.HeaterWatts, "0") + " W element idle — no power on this hull."));
                else
                    p.Add(T.Muted(F(tank.HeaterWatts, "0") + " W element · thermostats off at "
                        + F(LiquidTypeExt.HfoHeatedTargetC, "0") + " °C."));
            }

            // Liquid type selector (only while empty).
            p.Add(GridUIHelpers.SectionTitle("Liquid Type"));
            var typeRow = Row(); typeRow.style.flexWrap = Wrap.Wrap;
            foreach (LiquidType lt in System.Enum.GetValues(typeof(LiquidType)))
            {
                var captured = lt;
                bool active = tank.liquidType == lt;
                var btn = T.SmallButton(lt.DisplayName(), () =>
                {
                    if (active) return;
                    if (tank.stored <= 0.001f)
                    {
                        if (tank.SetLiquidType(captured))
                            VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                        return;
                    }

                    VoxelEngine.UI.GameUIController.Instance?.ShowTankTypeVoidConfirmation(
                        "Liquid", captured.DisplayName(), tank.stored, () =>
                        {
                            tank.Drain();
                            tank.SetLiquidType(captured);
                            VoxelEngine.UI.BuildFeedbackHud.Show("Liquid tank changed", captured.DisplayName(), null, captured.Color());
                        });
                }, active ? lt.Color() : (Color?)null);
                typeRow.Add(btn);
            }
            p.Add(typeRow);
            if (tank.stored > 0.001f)
                p.Add(T.Muted("Selecting another type asks whether to void liquid or cancel."));

            p.Add(T.Spacer(6));
            var modeRow = Row();
            modeRow.Add(T.SmallButton("Auto", () => { tank.mode = GridTankMode.Auto; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                tank.mode == GridTankMode.Auto ? T.AccentGreen : T.BgSlot));
            modeRow.Add(T.SmallButton("Stockpile", () => { tank.mode = GridTankMode.Stockpile; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                tank.mode == GridTankMode.Stockpile ? T.AccentAmber : T.BgSlot));
            p.Add(modeRow);

            p.Add(T.Spacer(8));
            var actions = Row();
            actions.Add(T.SmallButton("⊘  Drain (void)", () =>
            {
                tank.Drain();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, T.AccentRed));
            p.Add(actions);
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── GAS TANK ──────────────────────────────────────────────────────────
        private static VisualElement GasTankPanel(GridGasTank tank, MachineUIs.SlotBuilder slot = null)
        {
            tank.EnsureContainers();
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow($"🛢 Gas Tank · {tank.gasType}",
                tank.Fill01 >= 0.99f ? "FULL" : "OK",
                tank.Fill01 >= 0.99f ? T.AccentAmber : T.AccentGreen);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(tank.stored > 0.001f ? 2 : 1));

            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.Center;
            gaugeRow.Add(T.TankGauge(tank.gasType.ToString(), tank.Fill01, new Color(0.45f, 0.75f, 0.95f),
                $"{tank.stored:0} / {tank.capacity:0} L", 70, 120));
            p.Add(gaugeRow);
            p.Add(T.Spacer(6));
            p.Add(T.StatRow("⚖", "Stored Mass", MassFormat.Format(tank.ContentMass), T.AccentCyan));
            p.Add(T.Spacer(4));

            // Gas type selector (only while empty), like the liquid tank.
            p.Add(GridUIHelpers.SectionTitle("Gas Type"));
            var typeRow = Row(); typeRow.style.flexWrap = Wrap.Wrap;
            foreach (VoxelEngine.Gas.GasType gt in System.Enum.GetValues(typeof(VoxelEngine.Gas.GasType)))
            {
                if (gt == VoxelEngine.Gas.GasType.None) continue;
                var captured = gt;
                bool active = tank.gasType == gt;
                var btn = T.SmallButton(gt.ToString(), () =>
                {
                    if (active) return;
                    if (tank.stored <= 0.001f)
                    {
                        if (tank.SetGasType(captured)) VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                        return;
                    }

                    VoxelEngine.UI.GameUIController.Instance?.ShowTankTypeVoidConfirmation(
                        "Gas", captured.ToString(), tank.stored, () =>
                        {
                            tank.Drain();
                            tank.SetGasType(captured);
                            VoxelEngine.UI.BuildFeedbackHud.Show("Gas tank changed", captured.ToString(), null, T.AccentCyan);
                        });
                }, active ? T.AccentCyan : (Color?)null);
                typeRow.Add(btn);
            }
            p.Add(typeRow);
            if (tank.stored > 0.001f) p.Add(T.Muted("Selecting another type asks whether to void gas or cancel."));
            p.Add(T.Spacer(6));
            var modeRow = Row();
            modeRow.Add(T.SmallButton("Auto", () => { tank.mode = GridTankMode.Auto; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                tank.mode == GridTankMode.Auto ? T.AccentGreen : T.BgSlot));
            modeRow.Add(T.SmallButton("Stockpile", () => { tank.mode = GridTankMode.Stockpile; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                tank.mode == GridTankMode.Stockpile ? T.AccentAmber : T.BgSlot));
            p.Add(modeRow);

            // Portable H₂ dock when configured for hydrogen.
            if (tank.IsHydrogenMode && slot != null)
            {
                p.Add(T.Spacer(8));
                p.Add(GridUIHelpers.SectionTitle("H₂ Fill Dock"));
                var dock = T.SlotGrid(1);
                dock.Add(slot(tank.PortableSlot, 0, tank.PortableSlot.GetSlot(0), false, true));
                p.Add(dock);
                p.Add(T.Muted("Place a Portable Hydrogen Tank or a hydrogen jetpack (Hydrogen Boost / Hybrid) here to fill it from bulk ship H₂."));
            }

            IndustrialTheme.Frame(p);
            return p;
        }

        // ── H2/O2 GENERATOR ────────────────────────────────────────────────────
        private static VisualElement H2O2Panel(GridH2O2Generator gen, MachineUIs.SlotBuilder slot)
        {
            var p = T.MachinePanel();
            Color sc = gen.Status == "Producing" ? T.AccentGreen
                     : gen.Status == "No Power" ? T.AccentRed : T.AccentAmber;
            var (hdr, _, _, _) = T.HeaderRow("⚗ H2/O2 Generator", gen.Status.ToUpper(), sc);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(gen.Status == "Producing" ? 2 : gen.Status == "No Power" ? 0 : 1));

            // Three tanks: water buffer + H₂ and O₂ outputs.
            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.SpaceAround;
            gaugeRow.Add(T.TankGauge("Water", gen.WaterFill01, new Color(0.25f, 0.55f, 0.95f),
                $"{gen.waterStored:0}/{gen.waterCapacity:0} L", 60, 100));
            gaugeRow.Add(T.TankGauge("H₂", gen.H2Fill01, new Color(0.35f, 0.7f, 0.95f),
                $"{gen.h2Stored:0}/{gen.h2Capacity:0} L", 60, 100));
            gaugeRow.Add(T.TankGauge("O₂", gen.O2Fill01, new Color(0.4f, 0.9f, 0.5f),
                $"{gen.o2Stored:0}/{gen.o2Capacity:0} L", 60, 100));
            p.Add(gaugeRow);
            p.Add(T.Spacer(6));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(gen.CurrentWattage), T.AccentGold));
            p.Add(T.StatRow("🟦", "H₂ Rate", $"{gen.hydrogenPerSecond:0.#}/s", T.AccentCyan));
            p.Add(T.StatRow("🟩", "O₂ Rate", $"{gen.oxygenPerSecond:0.#}/s", T.AccentGreen));
            p.Add(T.Spacer(4));

            // Overflow toggle.
            var ofRow = Row();
            ofRow.Add(T.SmallButton(gen.voidOverflow ? "⊘ Void Overflow: ON" : "⏸ Void Overflow: OFF",
                () => { gen.ToggleVoidOverflow(); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                gen.voidOverflow ? T.AccentRed : T.AccentTeal));
            p.Add(ofRow);
            p.Add(T.Muted(gen.voidOverflow ? "Excess gas is vented when a tank is full."
                                           : "Production pauses when an output tank is full."));
            p.Add(T.Spacer(4));

            // 4 ice slots (water can also come from a connected Water Liquid Tank).
            p.Add(GridUIHelpers.SectionTitle("Ice Input (auto-pulled from cargo)"));
            if (gen.iceInput != null)
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(gen.iceInput), "Ice"));
            var grid = T.SlotGrid(4);
            if (gen.iceInput != null)
                for (int i = 0; i < gen.iceInput.Size; i++)
                    grid.Add(slot(gen.iceInput, i, gen.iceInput.GetSlot(i), false, true));
            p.Add(grid);
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── BATTERY ────────────────────────────────────────────────────────────
        // ── WARP DRIVE ───────────────────────────────────────────────────────
        // The hero widget: this drive's fill %, live charge kW, a bolt in a ring with
        // power visibly streaming in from both sides while it charges, time-to-full
        // pill plus red stop, then pooled-store stats and spin/jump controls. Lime on
        // void-black, space-sci-fi framing. Everything live-updates in place.

        private static readonly Color WarpLime = new Color(0.70f, 0.88f, 0.16f);
        private static readonly Color WarpLimeDim = new Color(0.45f, 0.60f, 0.14f);
        private static readonly Color WarpRed = new Color(0.78f, 0.22f, 0.18f);

        private static VisualElement WarpDrivePanel(GridWarpDrive drive, MachineUIs.SlotBuilder slot)
        {
            var p = T.MachinePanel();
            p.name = "WarpDrivePanel";
            StarshipTheme.Frame(p, WarpLime);

            var (hdr, _, _, stateLabel) = T.HeaderRow("WARP DRIVE", WarpStateWord(drive), WarpLime);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(WarpLime));

            // ── Hero card ──
            var hero = new VisualElement();
            hero.style.backgroundColor = new StyleColor(new Color(0.045f, 0.05f, 0.07f, 0.98f));
            T.Radius(hero, 14);
            hero.style.paddingLeft = 16; hero.style.paddingRight = 16;
            hero.style.paddingTop = 12; hero.style.paddingBottom = 12;
            hero.style.marginTop = 6;
            hero.pickingMode = PickingMode.Ignore;
            p.Add(hero);

            var topRow = Row();
            topRow.style.alignItems = Align.Center;
            topRow.style.justifyContent = Justify.SpaceBetween;
            var pct = new Label("0%");
            pct.style.fontSize = 34;
            pct.style.unityFontStyleAndWeight = FontStyle.Bold;
            pct.style.color = new StyleColor(Color.white);
            pct.pickingMode = PickingMode.Ignore;
            topRow.Add(pct);
            var kwRow = Row();
            kwRow.style.alignItems = Align.Center;
            var kwDot = new VisualElement();
            kwDot.style.width = 10; kwDot.style.height = 10;
            T.Radius(kwDot, 5);
            kwDot.style.backgroundColor = new StyleColor(WarpLime);
            kwDot.style.marginRight = 6;
            kwDot.pickingMode = PickingMode.Ignore;
            kwRow.Add(kwDot);
            var kw = new Label("0 kW");
            kw.style.fontSize = 15;
            kw.style.unityFontStyleAndWeight = FontStyle.Bold;
            kw.style.color = new StyleColor(WarpLime);
            kw.pickingMode = PickingMode.Ignore;
            kwRow.Add(kw);
            topRow.Add(kwRow);
            hero.Add(topRow);

            // Ring + bolt + inflow dots. Dots stream from both edges toward the ring
            // while the battery takes charge; parked and dim otherwise.
            var stage = new VisualElement();
            stage.style.position = Position.Relative;
            stage.style.height = 128;
            stage.style.marginTop = 4;
            stage.style.marginBottom = 4;
            stage.style.alignItems = Align.Center;
            stage.style.justifyContent = Justify.Center;
            stage.pickingMode = PickingMode.Ignore;
            hero.Add(stage);

            var ring = new VisualElement();
            ring.style.width = 108; ring.style.height = 108;
            T.Radius(ring, 54);
            ring.style.backgroundColor = new StyleColor(new Color(0.015f, 0.016f, 0.022f, 1f));
            ring.style.borderLeftWidth = 3; ring.style.borderRightWidth = 3;
            ring.style.borderTopWidth = 3; ring.style.borderBottomWidth = 3;
            ring.style.borderLeftColor = new StyleColor(WarpLimeDim);
            ring.style.borderRightColor = new StyleColor(WarpLimeDim);
            ring.style.borderTopColor = new StyleColor(WarpLimeDim);
            ring.style.borderBottomColor = new StyleColor(WarpLimeDim);
            ring.style.alignItems = Align.Center;
            ring.style.justifyContent = Justify.Center;
            ring.pickingMode = PickingMode.Ignore;
            var bolt = new Label("⚡");
            bolt.style.fontSize = 44;
            bolt.style.color = new StyleColor(WarpLime);
            bolt.pickingMode = PickingMode.Ignore;
            ring.Add(bolt);
            stage.Add(ring);

            const int DotsPerSide = 4;
            var dots = new VisualElement[DotsPerSide * 2];
            float[] dotTops = { 14f, 44f, 74f, 102f };
            for (int i = 0; i < dots.Length; i++)
            {
                var d = new VisualElement();
                d.style.position = Position.Absolute;
                d.style.width = 6; d.style.height = 6;
                T.Radius(d, 3);
                d.style.backgroundColor = new StyleColor(WarpLime);
                d.style.top = dotTops[i % DotsPerSide];
                d.pickingMode = PickingMode.Ignore;
                dots[i] = d;
                stage.Add(d);
            }

            var pillRow = Row();
            pillRow.style.alignItems = Align.Center;
            pillRow.style.justifyContent = Justify.Center;
            pillRow.style.marginTop = 2;
            var pill = new Label("—");
            pill.style.fontSize = 11;
            pill.style.unityFontStyleAndWeight = FontStyle.Bold;
            pill.style.color = new StyleColor(Color.white);
            pill.style.backgroundColor = new StyleColor(new Color(0.10f, 0.11f, 0.15f, 1f));
            T.Radius(pill, 9);
            pill.style.paddingLeft = 12; pill.style.paddingRight = 12;
            pill.style.paddingTop = 4; pill.style.paddingBottom = 4;
            pill.style.marginRight = 8;
            pill.pickingMode = PickingMode.Ignore;
            pillRow.Add(pill);
            var stop = T.SmallButton("■", () =>
            {
                if (drive == null) return;
                drive.recharging = false;
                GameUIController.Instance?.RefreshCurrentPanel();
            }, WarpRed);
            stop.style.width = 34;
            pillRow.Add(stop);
            hero.Add(pillRow);

            // ── Stats ──
            p.Add(T.Spacer(6));
            var storedRow = T.StatRow("🔋", "Stored", "—", WarpLime);
            var storedVal = StatRowValue(storedRow);
            p.Add(storedRow);
            var poolRow = T.StatRow("🫂", "Pooled", "—", T.AccentCyan);
            var poolVal = StatRowValue(poolRow);
            p.Add(poolRow);
            var rangeRow = T.StatRow("🎯", "Range now", "—", T.AccentGreen);
            var rangeVal = StatRowValue(rangeRow);
            p.Add(rangeRow);
            var hopRow = T.StatRow("↕", "Max hop", "—", T.AccentCyan);
            var hopVal = StatRowValue(hopRow);
            p.Add(hopRow);
            var massRow = T.StatRow("⚖", "Hull mass", "—", T.TextSecondary);
            var massVal = StatRowValue(massRow);
            p.Add(massRow);
            var penRow = T.StatRow("⛓", "Mass penalty", "—", T.AccentAmber);
            var penVal = StatRowValue(penRow);
            p.Add(penRow);
            var drawRow = T.StatRow("⚡", "Max draw", PowerFormat.Watts(drive.powerDrawWatts), T.AccentAmber);
            p.Add(drawRow);
            var priceRow = T.StatRow("⛽", "Jump price", "—", T.TextSecondary);
            var priceVal = StatRowValue(priceRow);
            p.Add(priceRow);
            var spinRow = T.StatRow("🌀", "Spin-up", "—", T.AccentCyan);
            var spinVal = StatRowValue(spinRow);
            p.Add(spinRow);
            var coolRow = T.StatRow("❄", "Cooldown", "—", T.TextSecondary);
            var coolVal = StatRowValue(coolRow);
            p.Add(coolRow);
            var coilRow = T.StatRow("🧲", "Coils", "—", T.AccentCyan);
            var coilVal = StatRowValue(coilRow);
            p.Add(coilRow);

            // ── Controls ──
            p.Add(T.Spacer(4));
            int driveTotal = drive.Grid != null ? GridWarpDrive.CountEnabledDrives(drive.Grid) : 1;
            if (driveTotal >= 2 && drive.Grid != null)
            {
                var useCaption = new Label($"USE DRIVES  {GridWarpDrive.ResolveDriveUse(drive.Grid)} / {driveTotal}");
                useCaption.style.fontSize = 11;
                useCaption.style.unityFontStyleAndWeight = FontStyle.Bold;
                useCaption.style.color = new StyleColor(Color.white);
                useCaption.style.marginBottom = 2;
                p.Add(useCaption);
                var useSlider = new SliderInt(1, driveTotal);
                useSlider.value = GridWarpDrive.ResolveDriveUse(drive.Grid);
                useSlider.RegisterValueChangedCallback(evt =>
                {
                    if (drive.Grid == null) return;
                    GridWarpDrive.SetDriveUse(drive.Grid, evt.newValue);
                    useCaption.text = $"USE DRIVES  {GridWarpDrive.ResolveDriveUse(drive.Grid)} / {GridWarpDrive.CountEnabledDrives(drive.Grid)}";
                });
                p.Add(useSlider);
                p.Add(T.Muted("How many enabled drives the next jump spends. Remembered until you change it. Ctrl is not needed here — this panel already has the mouse."));
            }
            p.Add(T.Spacer(4));
            var btnRow = Row();
            btnRow.Add(T.SmallButton(drive.recharging ? "RECHARGE ON" : "RECHARGE OFF", () =>
            {
                if (drive == null) return;
                drive.recharging = !drive.recharging;
                GameUIController.Instance?.RefreshCurrentPanel();
            }, drive.recharging ? WarpLime : T.BgSlot));
            btnRow.Add(T.SmallButton("SPIN UP", () =>
            {
                drive?.BeginCharge();
                GameUIController.Instance?.RefreshCurrentPanel();
            }, T.BgSlot));
            btnRow.Add(T.SmallButton("JUMP", () =>
            {
                drive?.TryWarp();
                GameUIController.Instance?.RefreshCurrentPanel();
            }, T.BgSlot));
            p.Add(btnRow);
            p.Add(T.Muted("Range is bought from the pooled battery of every enabled drive on this grid. Far jump, thin bank: fit more drives. A heavier hull — and the cargo in it — pays more per km and hops shorter."));

            // ── Resonators: crafted coil upgrades, installed on the drive ──
            p.Add(T.Spacer(4));
            var resCaption = new Label("RESONATORS");
            resCaption.style.fontSize = 12;
            resCaption.style.unityFontStyleAndWeight = FontStyle.Bold;
            resCaption.style.letterSpacing = 1.2f;
            resCaption.style.color = new StyleColor(WarpLime);
            p.Add(resCaption);
            var resGrid = new VisualElement();
            resGrid.style.flexDirection = FlexDirection.Row;
            resGrid.style.marginTop = 4;
            var resSlots = drive.EnsureResonatorSlots();
            for (int i = 0; i < resSlots.Size; i++)
            {
                var cell = slot(resSlots, i, resSlots.GetSlot(i), false, true);
                cell.style.marginRight = 6;
                resGrid.Add(cell);
            }
            p.Add(resGrid);
            p.Add(T.Muted("Warp Coil Resonators cut spin-up 15% each — craft them (recipe from the Coil Resonance research) and install here. Persisted with the ship."));

            // ── Destinations: charted worlds + powered beacons, lock & jump ──
            p.Add(T.Spacer(4));
            p.Add(StarshipTheme.HullDivider(WarpLime));
            var destCaption = new Label("DESTINATIONS  ·  LOCK & JUMP");
            destCaption.style.fontSize = 12;
            destCaption.style.unityFontStyleAndWeight = FontStyle.Bold;
            destCaption.style.letterSpacing = 1.2f;
            destCaption.style.color = new StyleColor(WarpLime);
            destCaption.style.marginTop = 6;
            p.Add(destCaption);
            p.Add(T.Muted("Pick a charted world, a powered beacon, or a route point — the drive plots the jump itself, no aim cone. Same confirm wheel, same price."));

            var targets = new List<GridWarpDrive.WarpTarget>();
            drive.ChartedTargets(targets);
            var destRows = new List<(VisualElement row, Label name, Label dist, Label cost, GridWarpDrive.WarpTarget target)>();
            if (targets.Count == 0)
            {
                p.Add(T.Muted("No charted worlds, powered beacons, or route destinations. Fly, chart, or light a beacon."));
            }
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.backgroundColor = new StyleColor(T.BgSlot);
                T.Radius(row, 10);
                row.style.borderLeftWidth = 2; row.style.borderRightWidth = 2;
                row.style.borderTopWidth = 2; row.style.borderBottomWidth = 2;
                row.style.borderLeftColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                row.style.borderRightColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                row.style.borderTopColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                row.style.borderBottomColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                row.style.paddingLeft = 10; row.style.paddingRight = 10;
                row.style.paddingTop = 7; row.style.paddingBottom = 7;
                row.style.marginTop = 4;

                var glyph = new Label(target.RouteName != null ? "◆" : target.Body != null ? "◉" : "✦");
                glyph.style.fontSize = 15;
                glyph.style.color = new StyleColor(target.RouteName != null ? T.AccentAmber : target.Body != null ? T.AccentCyan : WarpLime);
                glyph.style.marginRight = 8;
                glyph.pickingMode = PickingMode.Ignore;
                row.Add(glyph);

                var nameCol = new VisualElement();
                nameCol.style.flexGrow = 1f;
                nameCol.pickingMode = PickingMode.Ignore;
                var nameLabel = new Label(target.DisplayName.ToUpperInvariant());
                nameLabel.style.fontSize = 12;
                nameLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
                nameLabel.style.color = new StyleColor(Color.white);
                nameLabel.pickingMode = PickingMode.Ignore;
                nameCol.Add(nameLabel);
                var kindLabel = new Label(
                    target.RouteName != null ? "route book · plotted arrival" :
                    target.Body != null ? $"charted body · {drive.arrivalAltitudeKm:0} km shelf" :
                    $"powered beacon · {GridWarpDrive.BeaconRendezvousKm:0} km rendezvous");
                kindLabel.style.fontSize = 9;
                kindLabel.style.color = new StyleColor(T.TextMuted);
                kindLabel.pickingMode = PickingMode.Ignore;
                nameCol.Add(kindLabel);
                row.Add(nameCol);

                var numCol = new VisualElement();
                numCol.style.alignItems = Align.FlexEnd;
                numCol.pickingMode = PickingMode.Ignore;
                var distLabel = new Label("—");
                distLabel.style.fontSize = 11;
                distLabel.style.color = new StyleColor(T.TextSecondary);
                distLabel.pickingMode = PickingMode.Ignore;
                numCol.Add(distLabel);
                var costLabel = new Label("—");
                costLabel.style.fontSize = 11;
                costLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
                costLabel.pickingMode = PickingMode.Ignore;
                numCol.Add(costLabel);
                row.Add(numCol);

                row.RegisterCallback<PointerEnterEvent>(_ =>
                {
                    row.style.borderLeftColor = new StyleColor(WarpLimeDim);
                    row.style.borderRightColor = new StyleColor(WarpLimeDim);
                    row.style.borderTopColor = new StyleColor(WarpLimeDim);
                    row.style.borderBottomColor = new StyleColor(WarpLimeDim);
                    row.style.scale = new StyleScale(new Scale(new Vector3(1.02f, 1.02f, 1f)));
                });
                row.RegisterCallback<PointerLeaveEvent>(_ =>
                {
                    row.style.borderLeftColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                    row.style.borderRightColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                    row.style.borderTopColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                    row.style.borderBottomColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                    row.style.scale = new StyleScale(new Scale(Vector3.one));
                });
                row.RegisterCallback<PointerDownEvent>(_ =>
                {
                    if (drive == null || drive.Grid == null) return;
                    drive.TryWarpTo(target);
                    GameUIController.Instance?.RefreshCurrentPanel();
                });

                p.Add(row);
                destRows.Add((row, nameLabel, distLabel, costLabel, target));
            }

            // ── Live tick: labels, pill, ring pulse and inflow dots, all in place ──
            p.schedule.Execute(() =>
            {
                if (drive == null || p.panel == null) return;
                bool flowing = drive.RechargeEffective && drive.CurrentChargeWatts > 1f && !drive.GridStarved;
                bool starved = drive.GridStarved && (drive.recharging || drive.IsCharging);

                pct.text = $"{drive.Fill01 * 100f:0}%";
                kw.text = PowerFormat.Watts(drive.CurrentChargeWatts);
                kwDot.style.backgroundColor = new StyleColor(flowing ? WarpLime : (starved ? WarpRed : T.TextMuted));
                stateLabel.text = WarpStateWord(drive);

                float pulse = flowing ? 0.75f + 0.25f * Mathf.Sin(Time.time * 5f) : 1f;
                bolt.style.color = new StyleColor(new Color(WarpLime.r * pulse, WarpLime.g * pulse, WarpLime.b * pulse));
                ring.style.opacity = flowing ? 0.85f + 0.15f * Mathf.Sin(Time.time * 5f) : 1f;

                float t = Time.time * 0.55f;
                for (int i = 0; i < dots.Length; i++)
                {
                    bool left = i < DotsPerSide;
                    float phase = (t + (i % DotsPerSide) / (float)DotsPerSide) % 1f;
                    if (!flowing) phase = (i % DotsPerSide) / (float)DotsPerSide; // parked
                    float edge = phase * 36f; // percent of stage width, edge → ring
                    if (left) { dots[i].style.left = Length.Percent(edge); dots[i].style.right = StyleKeyword.Auto; }
                    else { dots[i].style.right = Length.Percent(edge); dots[i].style.left = StyleKeyword.Auto; }
                    dots[i].style.opacity = flowing ? 1f - phase * 0.55f : 0.25f;
                }

                pill.text = WarpPillText(drive, flowing, starved);
                if (storedVal != null)
                    storedVal.text = $"{drive.warpStoredWh / 1000f:0.00} / {drive.warpCapacityWh / 1000f:0.00} kWh";
                if (poolVal != null && drive.Grid != null)
                    poolVal.text = $"{GridWarpDrive.PooledStoredWh(drive.Grid) / 1000f:0.00} kWh · {GridWarpDrive.ResolveDriveUse(drive.Grid)}/{GridWarpDrive.PooledDriveCount(drive.Grid)} drives";
                if (rangeVal != null && drive.Grid != null)
                    rangeVal.text = $"{GridWarpDrive.PoolRangeKm(drive.Grid):N0} km";
                if (hopVal != null)
                    hopVal.text = $"{drive.LiveHopKm:N0} km";
                if (massVal != null && drive.Grid != null)
                    massVal.text = MassFormat.Format(drive.Grid.TotalMass);
                else if (massVal != null)
                    massVal.text = "—";
                if (penVal != null)
                {
                    float f = drive.LiveMassFactor;
                    penVal.text = f <= 1.02f ? "RATED" : $"{f:0.00}x";
                    penVal.style.color = new StyleColor(f <= 1.02f ? T.AccentGreen : T.AccentAmber);
                }
                if (priceVal != null)
                    priceVal.text = $"{drive.LiveRateWhPerKm:0.##} Wh/km";
                if (spinVal != null)
                    spinVal.text = drive.IsReady ? "READY" : (drive.IsCharging ? $"{drive.Charge01 * 100f:0}%" : "IDLE");
                if (coolVal != null)
                    coolVal.text = drive.Cooldown01 > 0f ? WarpEta(drive.Cooldown01 * drive.cooldownSeconds) : "—";
                if (coilVal != null)
                {
                    int coils = drive.Grid != null ? GridWarpDrive.CountEnabledDrives(drive.Grid) : 1;
                    int installed = drive.ResonatorCount;
                    string res = installed > 0 ? $" · {installed} resonator" + (installed == 1 ? "" : "s") : "";
                    coilVal.text = coils > 1
                        ? $"{coils} aiding · spin-up {drive.EffectiveChargeSeconds:0}s{res}"
                        : $"solo · spin-up {drive.EffectiveChargeSeconds:0}s{res}";
                }

                // Destination rows: live distance, live price, affordability colour.
                var origin = SpaceOrigin.Instance;
                var registry = CosmicRegistry.Instance;
                bool lockable = drive.IsReady;
                for (int i = 0; i < destRows.Count; i++)
                {
                    var entry = destRows[i];
                    if (entry.row == null) continue;
                    if (origin == null || registry == null || !registry.IsReady)
                    {
                        if (entry.dist != null) entry.dist.text = "—";
                        if (entry.cost != null) { entry.cost.text = "NO STAR MAP"; entry.cost.style.color = new StyleColor(T.TextMuted); }
                        entry.row.style.opacity = 0.45f;
                        continue;
                    }
                    if (!drive.TargetAlive(entry.target, registry))
                    {
                        if (entry.cost != null) { entry.cost.text = "GONE"; entry.cost.style.color = new StyleColor(T.TextMuted); }
                        entry.row.style.opacity = 0.3f;
                        continue;
                    }
                    double3 centre = drive.TargetCentreKm(entry.target, origin, registry);
                    double3 shipKm = origin.GetCosmicKm(drive.transform.position);
                    double distKm = math.length(centre - shipKm);
                    double standoff = System.Math.Max(0d, entry.target.StandoffKm);
                    double jumpKm = System.Math.Max(0d, distKm - standoff);
                    float rate = drive.Grid != null ? GridWarpDrive.EffectiveRateWhPerKm(drive.Grid) : drive.energyPerKmWh;
                    float pooled = drive.Grid != null ? GridWarpDrive.PooledStoredWh(drive.Grid) : drive.warpStoredWh;
                    double costKWh = jumpKm * rate / 1000f;
                    bool affordable = pooled >= jumpKm * rate - 0.01f;

                    if (entry.dist != null)
                        entry.dist.text = distKm >= 1d ? $"{distKm:N0} km" : $"{distKm * 1000d:N0} m";
                    if (entry.cost != null)
                    {
                        entry.cost.text = $"{costKWh:0.0} kWh";
                        entry.cost.style.color = new StyleColor(affordable ? (lockable ? WarpLime : WarpLimeDim) : T.AccentAmber);
                    }
                    entry.row.style.opacity = lockable ? 1f : 0.6f;
                }
            }).Every(50);

            return p;
        }

        // ── WARP GATE (prototype) ─────────────────────────────────────────────
        // Fixed pairing structure: charge bar, pairing code cycler, partner readout.

        private static VisualElement WarpGatePanel(GridWarpGate gate)
        {
            var p = T.MachinePanel();
            p.name = "WarpGatePanel";
            StarshipTheme.Frame(p, T.AccentCyan);

            var (hdr, _, _, stateLabel) = T.HeaderRow("WARP GATE", WarpGateStateWord(gate), T.AccentCyan);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(T.AccentCyan));

            var pct = new Label("0%");
            pct.style.fontSize = 30;
            pct.style.unityFontStyleAndWeight = FontStyle.Bold;
            pct.style.color = new StyleColor(Color.white);
            p.Add(pct);
            var kw = new Label("0 kW");
            kw.style.fontSize = 14;
            kw.style.unityFontStyleAndWeight = FontStyle.Bold;
            kw.style.color = new StyleColor(T.AccentCyan);
            p.Add(kw);

            p.Add(T.Spacer(6));
            var pairRow = Row();
            pairRow.Add(T.StatRow("⇄", "Pairing code", gate.pairingCode.ToString(), T.AccentBlue));
            pairRow.Add(T.SmallButton("◀ ▶", () =>
            {
                gate.pairingCode = (gate.pairingCode + 1) % 100;
                gate.ResetCharge();
                GameUIController.Instance?.RefreshCurrentPanel();
            }, T.BgSlot));
            p.Add(pairRow);

            var partnerRow = T.StatRow("◉", "Paired with", gate.PairedName(), T.AccentCyan);
            Label partnerVal = StatRowValue(partnerRow);
            p.Add(partnerRow);
            var drawRow = T.StatRow("⚡", "Charge draw", PowerFormat.Watts(gate.powerDrawWatts), T.AccentAmber);
            p.Add(drawRow);
            var apRow = T.StatRow("◯", "Aperture", $"{gate.apertureRadius:0} m · {gate.openSeconds:0} s window", T.TextSecondary);
            p.Add(apRow);
            var coolRow = T.StatRow("❄", "Cooldown", "—", T.TextSecondary);
            Label coolVal = StatRowValue(coolRow);
            p.Add(coolRow);

            p.Add(T.Muted("Two gates sharing a code pair up. A charged gate in vacuum opens its aperture; the first ship inside is delivered to the paired gate's rendezvous point. One transit per window."));

            p.schedule.Execute(() =>
            {
                if (gate == null || p.panel == null) return;
                pct.text = $"{gate.Charge01 * 100f:0}%";
                kw.text = PowerFormat.Watts(gate.CurrentChargeWatts);
                stateLabel.text = WarpGateStateWord(gate);
                if (partnerVal != null) partnerVal.text = gate.PairedName();
                if (coolVal != null)
                    coolVal.text = gate.Cooldown01 > 0f ? WarpEta(gate.Cooldown01 * gate.cooldownSeconds) : "—";
            }).Every(50);

            return p;
        }

        private static string WarpGateStateWord(GridWarpGate gate)
        {
            if (gate == null) return "—";
            if (!gate.Enabled) return "OFFLINE";
            if (gate.IsOpen) return "OPEN";
            if (gate.Cooldown01 > 0f) return "COOLDOWN";
            if (gate.pairingCode == 0) return "UNPAIRED";
            if (gate.Charge01 >= 1f) return "READY";
            if (gate.Grid != null && !gate.Grid.HasPower) return "NO POWER";
            return "CHARGING";
        }

        private static string WarpStateWord(GridWarpDrive drive)
        {
            if (drive == null) return "—";
            if (!drive.Enabled) return "OFFLINE";
            if (drive.Damaged) return "DAMAGED";
            if (drive.Cooldown01 > 0f) return "COOLDOWN";
            if (drive.IsReady) return "READY";
            if (drive.IsCharging) return "SPINNING UP";
            if (drive.GridStarved) return "GRID STARVED";
            if (drive.RechargeEffective) return "RECHARGING";
            if (drive.Fill01 >= 0.999f) return "FULL";
            return "IDLE";
        }

        private static string WarpPillText(GridWarpDrive drive, bool flowing, bool starved)
        {
            if (drive.Fill01 >= 0.999f) return "FULL";
            if (starved) return "GRID STARVED";
            if (!flowing) return drive.recharging ? "PAUSED" : "RECHARGE OFF";
            double secs = (drive.warpCapacityWh - drive.warpStoredWh) * 3600d / System.Math.Max(1d, drive.CurrentChargeWatts);
            if (secs > 5400d) return $"{secs / 3600d:0.0} h remaining";
            if (secs > 90d) return $"{secs / 60d:0} min remaining";
            return $"{secs:0} s remaining";
        }

        private static string WarpEta(double seconds)
        {
            long s = System.Math.Max(0L, (long)seconds);
            return $"{s / 60}:{s % 60:00}";
        }

        /// <summary>StatRow builds icon+label+value; the value label is the last Label child.</summary>
        private static Label StatRowValue(VisualElement row)
        {
            Label last = null;
            foreach (var child in row.Children())
                if (child is Label l) last = l;
            return last;
        }

        private static VisualElement BatteryPanel(GridBattery bat, MachineUIs.SlotBuilder slot)
        {
            var p = T.MachinePanel();
            Color initialStateColor = BatteryStateColor(bat);
            var (hdr, _, statePill, stateLabel) = T.HeaderRow("🔋 Battery", bat.TransferState, initialStateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(bat.IsCharging || bat.IsDischarging ? 2 : 1));

            // Premium segmented charge gauge runs in place. The surrounding labels below
            // are also refreshed in place, so mode buttons never disappear/recreate on
            // every GridEntity power tick.
            p.Add(BuildBatterySegmentGauge(bat));
            p.Add(T.Spacer(6));
            p.Add(T.StatRow("⚡", "Max Charge", PowerFormat.Watts(bat.maxChargeRate), T.AccentCyan));
            p.Add(T.StatRow("🔌", "Max Discharge", PowerFormat.Watts(bat.maxDischargeRate), T.AccentAmber));
            Label chargingNow = AddLiveBatteryStat(p, "↘", "Charging Now", T.AccentGreen);
            Label dischargingNow = AddLiveBatteryStat(p, "↗", "Discharging Now", T.AccentAmber);
            p.Add(T.Spacer(4));

            var modeRow = Row();
            modeRow.Add(T.SmallButton("Auto", () => { bat.mode = GridBatteryMode.Auto; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                bat.mode == GridBatteryMode.Auto ? T.AccentGreen : T.BgSlot));
            modeRow.Add(T.SmallButton("Recharge", () => { bat.mode = GridBatteryMode.Recharge; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                bat.mode == GridBatteryMode.Recharge ? T.AccentCyan : T.BgSlot));
            modeRow.Add(T.SmallButton("Discharge", () => { bat.mode = GridBatteryMode.Discharge; VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                bat.mode == GridBatteryMode.Discharge ? T.AccentAmber : T.BgSlot));
            p.Add(modeRow);
            Label modeReadout = AddLiveBatteryStat(p, "⚙", "Mode", T.TextSecondary);
            Label gridBalance = bat.Grid != null ? AddLiveBatteryStat(p, "⚖", "Grid Balance", T.AccentGreen) : null;

            // The ship battery owns the same one-item rechargeable dock as the
            // world battery. It is deliberately part of this in-place panel so the
            // player can drag a portable battery / power jetpack in without flicker.
            bat.EnsureContainers();
            p.Add(T.Divider());
            p.Add(GridUIHelpers.SectionTitle("Device Charger"));
            var chargerGrid = T.SlotGrid(1);
            chargerGrid.Add(slot(bat.ChargeSlot, 0, bat.ChargeSlot.GetSlot(0), false, true));
            p.Add(chargerGrid);
            var chargerReadout = new Label("NO DEVICE DOCKED");
            chargerReadout.style.fontSize = 10;
            chargerReadout.style.color = new StyleColor(T.TextMuted);
            chargerReadout.style.marginTop = 4;
            chargerReadout.pickingMode = PickingMode.Ignore;
            p.Add(chargerReadout);
            var chargerFlow = new Label("HOLD A DEVICE + RMB  //  SHIFT + RMB = FULL");
            chargerFlow.style.fontSize = 8;
            chargerFlow.style.letterSpacing = 0.55f;
            chargerFlow.style.color = new StyleColor(T.TextMuted);
            chargerFlow.style.marginTop = 2;
            chargerFlow.pickingMode = PickingMode.Ignore;
            p.Add(chargerFlow);

            void RefreshLiveValues()
            {
                if (bat == null) return;
                Color stateColor = BatteryStateColor(bat);
                if (stateLabel != null)
                {
                    stateLabel.text = bat.TransferState;
                    stateLabel.style.color = new StyleColor(stateColor);
                }
                if (statePill != null)
                {
                    statePill.style.backgroundColor = new StyleColor(new Color(stateColor.r, stateColor.g, stateColor.b, 0.22f));
                    T.Border(statePill, 1f, new Color(stateColor.r, stateColor.g, stateColor.b, 0.55f));
                    if (statePill.childCount > 0 && statePill[0] is VisualElement dot)
                        dot.style.backgroundColor = new StyleColor(stateColor);
                }
                if (chargingNow != null)
                    chargingNow.text = PowerFormat.Watts(bat.CurrentChargeWatts);
                if (dischargingNow != null)
                    dischargingNow.text = PowerFormat.Watts(bat.CurrentDischargeWatts);
                if (modeReadout != null)
                    modeReadout.text = bat.mode.ToString();
                if (gridBalance != null && bat.Grid != null)
                {
                    float balance = bat.Grid.PowerBalance;
                    gridBalance.text = PowerFormat.Watts(balance);
                    gridBalance.style.color = new StyleColor(balance >= 0f ? T.AccentGreen : T.AccentRed);
                }
                if (chargerReadout != null)
                {
                    bat.GetDockedItemCharge(out int itemStored, out int itemCapacity);
                    var docked = bat.ChargeSlot != null ? bat.ChargeSlot.GetSlot(0) : null;
                    if (docked == null || docked.IsEmpty || itemCapacity <= 0)
                    {
                        chargerReadout.text = "NO DEVICE DOCKED";
                        chargerReadout.style.color = new StyleColor(T.TextMuted);
                    }
                    else
                    {
                        float fill = Mathf.Clamp01(itemStored / (float)itemCapacity);
                        chargerReadout.text = $"{docked.item.displayName}  ·  {itemStored} / {itemCapacity} Wh  ({fill * 100f:0}%)";
                        chargerReadout.style.color = new StyleColor(bat.IsChargingItem ? T.AccentGreen : T.TextSecondary);
                    }
                }
                if (chargerFlow != null)
                {
                    chargerFlow.text = bat.IsChargingItem
                        ? $"DEVICE CHARGING  ·  {PowerFormat.Watts(bat.CurrentDeviceChargeWatts)}"
                        : "HOLD A DEVICE + RMB  //  SHIFT + RMB = FULL";
                    chargerFlow.style.color = new StyleColor(bat.IsChargingItem ? T.AccentGreen : T.TextMuted);
                }
            }

            RefreshLiveValues();
            p.schedule.Execute(RefreshLiveValues).Every(100);
            IndustrialTheme.Frame(p);
            return p;
        }

        private static Color BatteryStateColor(GridBattery battery)
        {
            if (battery == null) return T.TextMuted;
            return battery.IsCharging ? T.AccentGreen
                 : battery.IsDischarging ? T.AccentAmber
                 : T.AccentCyan;
        }

        private static Label AddLiveBatteryStat(VisualElement parent, string icon, string label, Color valueColor)
        {
            var row = T.StatRow(icon, label, "—", valueColor);
            parent.Add(row);
            return row.childCount > 0 ? row[row.childCount - 1] as Label : null;
        }

        /// <summary>
        /// 12-segment eased battery gauge for grid (ship/base) batteries — mirrors the
        /// world-battery panel look. Self-animating: eases from 0 on mount (power-on
        /// sweep) and then tracks fill + stored/capacity + % live every 30 ms.
        /// </summary>
        private static VisualElement BuildBatterySegmentGauge(GridBattery bat)
        {
            const int SegCount = 12;
            var gaugeRow = Row();
            gaugeRow.style.alignItems = Align.Center;
            gaugeRow.style.marginTop = 4;
            gaugeRow.style.marginBottom = 2;
            gaugeRow.pickingMode = PickingMode.Ignore;

            var segTrack = new VisualElement();
            segTrack.style.flexDirection = FlexDirection.Row;
            segTrack.style.flexGrow = 1;
            segTrack.style.height = 26;
            segTrack.style.paddingTop = 3;  segTrack.style.paddingBottom = 3;
            segTrack.style.paddingLeft = 3; segTrack.style.paddingRight = 3;
            segTrack.style.backgroundColor = new StyleColor(new Color(0.04f, 0.045f, 0.065f, 0.98f));
            T.Radius(segTrack, 7);
            segTrack.pickingMode = PickingMode.Ignore;

            var off = new Color(0.14f, 0.16f, 0.22f);
            var segs = new VisualElement[SegCount];
            for (int i = 0; i < SegCount; i++)
            {
                var seg = new VisualElement();
                seg.style.flexGrow = 1;
                seg.style.marginRight = i < SegCount - 1 ? 2 : 0;
                seg.style.backgroundColor = new StyleColor(off);
                T.Radius(seg, 2);
                seg.pickingMode = PickingMode.Ignore;
                segs[i] = seg;
                segTrack.Add(seg);
            }
            gaugeRow.Add(segTrack);

            var pct = new Label("0%");
            pct.style.width = 58;
            pct.style.fontSize = 18;
            pct.style.unityFontStyleAndWeight = FontStyle.Bold;
            pct.style.unityTextAlign = TextAnchor.MiddleRight;
            pct.style.color = T.TextPrimary;
            pct.style.marginLeft = 10;
            pct.pickingMode = PickingMode.Ignore;
            gaugeRow.Add(pct);

            var stored = new Label("—");
            stored.style.fontSize = 10;
            stored.style.color = T.TextMuted;
            stored.style.unityTextAlign = TextAnchor.MiddleCenter;
            stored.pickingMode = PickingMode.Ignore;

            float smooth = 0f;   // eased fill — drives the power-on sweep on mount
            gaugeRow.schedule.Execute(() =>
            {
                if (bat == null) return;
                float fill = bat.Fill01;
                smooth = Mathf.MoveTowards(smooth, fill, 0.03f * 1.2f);   // ~1.1 s sweep
                Color col = fill > 0.5f ? new Color(0.30f, 0.85f, 0.40f)
                          : fill > 0.25f ? T.AccentAmber : T.AccentRed;
                int lit = Mathf.RoundToInt(smooth * SegCount);
                for (int i = 0; i < SegCount; i++)
                    segs[i].style.backgroundColor = new StyleColor(
                        i < lit ? new Color(col.r, col.g, col.b, 0.88f) : off);
                pct.text = $"{fill * 100f:0}%";
                pct.style.color = new StyleColor(col);
                stored.text = $"{PowerFormat.WattHours(bat.storedWh)} / {PowerFormat.WattHours(bat.capacityWh)}";
            }).Every(30);

            var box = new VisualElement();
            box.pickingMode = PickingMode.Ignore;
            box.Add(gaugeRow);
            box.Add(stored);
            return box;
        }

        // ── CARGO CONTAINER ─────────────────────────────────────────────────────
        private static VisualElement CargoPanel(GridCargoContainer cc, MachineUIs.SlotBuilder slot)
        {
            if (cc.container == null) cc.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 460;
            var title = string.IsNullOrWhiteSpace(cc.blockName) || cc.blockName == "Armor Block" ? "Cargo Container" : cc.blockName;
            var (hdr, _, _, _) = T.HeaderRow($"📦 {title}",
                cc.Fill01 >= 0.99f ? "FULL" : "OK",
                cc.Fill01 >= 0.99f ? T.AccentRed : T.AccentGreen);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(cc.Fill01 >= 0.99f ? 1 : 2));

            // Mass-cap header (the headline "total weight at top of inventory").
            p.Add(GridUIHelpers.WeightCapHeader(cc.CurrentMassKg, cc.maxMassKg));
            // Animated phosphor segment fill (LCD cargo matrix style).
            var segTrack = LcdHudTheme.CreateSegmentTrack(14, out var segs, height: 9f);
            segTrack.style.marginTop = 2;
            p.Add(segTrack);
            LcdHudTheme.AnimateSegments(segs, cc.Fill01,
                cc.Fill01 >= 0.99f ? T.AccentRed : T.AccentGold);
            p.Add(T.Muted($"Cargo mass: {MassFormat.Format(cc.CurrentMassKg)} / {MassFormat.Format(cc.maxMassKg)}"));
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Cargo Filter"));
            var filter = new TextField { value = cc.itemFilter ?? "" };
            filter.tooltip = "Optional filter. Matches item id, display name, or category. Empty accepts everything.";
            filter.RegisterValueChangedCallback(e => cc.SetItemFilter(e.newValue));
            filter.RegisterCallback<FocusInEvent>(_ => PortConfigHud.IsAnyDropdownOpen = true);
            filter.RegisterCallback<FocusOutEvent>(_ => PortConfigHud.IsAnyDropdownOpen = false);
            p.Add(filter);
            p.Add(T.Muted(string.IsNullOrWhiteSpace(cc.itemFilter) ? "Accepting all items." : $"Only accepting matches for: {cc.itemFilter}"));
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Inventory"));
            var invScroll = new ScrollView(ScrollViewMode.Vertical);
            VoxelEngine.UI.UITheme.StyleScroller(invScroll);   // themed slim scrollbar
            invScroll.style.maxHeight = 360;
            invScroll.style.flexShrink = 1;
            invScroll.contentContainer.style.width = Length.Percent(100);
            var grid = T.SlotGrid(6);
            for (int i = 0; i < cc.container.Size; i++)
                grid.Add(slot(cc.container, i, cc.container.GetSlot(i), false, true));
            invScroll.Add(grid);
            p.Add(invScroll);

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(cc.Grid), T.AccentCyan));
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── CONTAINMENT VAULT ───────────────────────────────────────────────
        // The flagship panel of the Phase 5 exotic-matter loop: a live black-hole
        // visual, the containment pressure gauge with its stable band, power and
        // annihilation warnings — premium sci-fi, LCD-scanned like every machine.
        private static VisualElement ContainmentVaultPanel(GridContainmentVault cv, MachineUIs.SlotBuilder slot)
        {
            if (cv.container == null) cv.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 470;

            string status = cv.FieldStatus;
            Color statusColor = cv.FieldStatus switch
            {
                "ANNIHILATION" => T.AccentRed,
                "CRITICAL"     => T.AccentRed,
                "LOW PRESSURE" => T.AccentAmber,
                "NO POWER"     => T.AccentAmber,
                _              => T.AccentGreen,
            };
            var (hdr, _, _, _) = T.HeaderRow("◉ Containment Vault", status, statusColor);
            p.Add(hdr);
            p.Add(HighTechTheme.ScanDivider(statusColor));

            // ── The contained singularity (live) ──
            // FIXED 168×168 stage, horizontally centred in the panel, so the
            // rings hug the black hole and the spots orbit it — never drifting.
            var coreBox = new VisualElement();
            coreBox.style.width = 168;
            coreBox.style.height = 168;
            coreBox.style.alignSelf = Align.Center;
            coreBox.style.marginTop = 4;
            coreBox.style.marginBottom = 6;
            coreBox.pickingMode = PickingMode.Ignore;
            p.Add(coreBox);
            const float CX = 84f, CY = 84f;

            // Warm accretion glow behind everything (generated radial texture).
            var glow = new VisualElement();
            glow.style.position = Position.Absolute;
            glow.style.width = 150;
            glow.style.height = 150;
            glow.style.left = CX - 75f;
            glow.style.top = CY - 75f;
            glow.style.backgroundImage = new StyleBackground(Background.FromTexture2D(GlowTexture()));
            glow.pickingMode = PickingMode.Ignore;
            coreBox.Add(glow);

            // Lensed photon ring: three nested ellipses (bloom layering).
            var ringOuter = Ellipse(172, 62, new Color(1f, 0.55f, 0.22f, 0.16f), 2);
            var ringMid   = Ellipse(164, 56, new Color(1f, 0.62f, 0.28f, 0.38f), 3);
            var ringHot   = Ellipse(156, 50, new Color(1f, 0.86f, 0.68f, 0.85f), 2);
            PositionCentered(ringOuter, 172, 62, CX, CY);
            PositionCentered(ringMid, 164, 56, CX, CY);
            PositionCentered(ringHot, 156, 50, CX, CY);
            coreBox.Add(ringOuter); coreBox.Add(ringMid); coreBox.Add(ringHot);

            // The void itself.
            var core = new VisualElement();
            core.style.position = Position.Absolute;
            core.style.width = 64;
            core.style.height = 64;
            core.style.left = CX - 32f;
            core.style.top = CY - 32f;
            core.style.backgroundColor = new StyleColor(new Color(0.005f, 0.004f, 0.008f, 1f));
            UITheme.Radius(core, 32f);
            UITheme.Border(core, 1, new Color(0.55f, 0.16f, 0.10f, 0.55f));
            core.pickingMode = PickingMode.Ignore;
            coreBox.Add(core);

            // Orbiting hot-spots (animated along the disc ellipse).
            var spotA = SpotDot(); var spotB = SpotDot(); var spotC = SpotDot();
            coreBox.Add(spotA); coreBox.Add(spotB); coreBox.Add(spotC);

            // Violet containment field rings.
            var fieldOuter = Ellipse(196, 74, new Color(0.58f, 0.34f, 0.95f, 0.22f), 1);
            var fieldInner = Ellipse(184, 66, new Color(0.58f, 0.34f, 0.95f, 0.34f), 1);
            PositionCentered(fieldOuter, 196, 74, CX, CY);
            PositionCentered(fieldInner, 184, 66, CX, CY);
            coreBox.Add(fieldOuter); coreBox.Add(fieldInner);

            // ── Pressure gauge with the stable band ──
            p.Add(GridUIHelpers.SectionTitle("Containment Pressure"));
            var track = new VisualElement();
            track.style.height = 18;
            track.style.marginTop = 2;
            track.style.backgroundColor = new StyleColor(new Color(0.04f, 0.045f, 0.065f));
            UITheme.Radius(track, 4f);
            UITheme.Border(track, 1, T.BorderDim);
            track.style.overflow = Overflow.Hidden;
            track.pickingMode = PickingMode.Ignore;
            p.Add(track);

            float target = Mathf.Max(1f, cv.targetPressure);
            // Stable band (green).
            var band = new VisualElement();
            band.style.position = Position.Absolute;
            band.style.top = 2; band.style.bottom = 2;
            band.style.left = new StyleLength(new Length(Mathf.Clamp01(cv.stablePressureMin / target) * 100f, LengthUnit.Percent));
            band.style.width = new StyleLength(new Length(Mathf.Clamp01((cv.stablePressureMax - cv.stablePressureMin) / target) * 100f, LengthUnit.Percent));
            band.style.backgroundColor = new StyleColor(new Color(0.22f, 0.78f, 0.42f, 0.16f));
            band.pickingMode = PickingMode.Ignore;
            track.Add(band);
            // Critical line.
            var critLine = new VisualElement();
            critLine.style.position = Position.Absolute;
            critLine.style.top = 0; critLine.style.bottom = 0;
            critLine.style.left = new StyleLength(new Length(Mathf.Clamp01(cv.criticalPressure / target) * 100f, LengthUnit.Percent));
            critLine.style.width = 2;
            critLine.style.backgroundColor = new StyleColor(new Color(0.82f, 0.22f, 0.18f, 0.7f));
            critLine.pickingMode = PickingMode.Ignore;
            track.Add(critLine);
            // Pressure marker.
            var marker = new VisualElement();
            marker.style.position = Position.Absolute;
            marker.style.top = 1; marker.style.bottom = 1;
            marker.style.width = 3;
            marker.style.left = new StyleLength(new Length(50f, LengthUnit.Percent));
            marker.style.backgroundColor = new StyleColor(new Color(0.55f, 0.9f, 1f, 0.95f));
            marker.pickingMode = PickingMode.Ignore;
            track.Add(marker);

            var pressureText = T.Muted($"Pressure {cv.Pressure:0.0} · Target {target:0} · Stable {cv.stablePressureMin:0}–{cv.stablePressureMax:0}");
            pressureText.style.marginTop = 3;
            pressureText.style.width = Length.Percent(100f);
            pressureText.style.height = 14;              // fixed height: live text updates
            pressureText.style.whiteSpace = WhiteSpace.NoWrap;   // must never reflow the scroll view
            p.Add(pressureText);

            // ── Warning banner (live) ──
            var warn = new Label();
            warn.style.marginTop = 4;
            warn.style.paddingTop = 5;
            warn.style.paddingBottom = 5;
            warn.style.paddingLeft = 8;
            warn.style.paddingRight = 8;
            warn.style.fontSize = 10;
            warn.style.unityFontStyleAndWeight = FontStyle.Bold;
            warn.style.letterSpacing = 1.4f;
            warn.style.unityTextAlign = TextAnchor.MiddleCenter;
            warn.style.backgroundColor = new StyleColor(new Color(0.16f, 0.04f, 0.04f, 0.9f));
            UITheme.Radius(warn, 6f);
            UITheme.Border(warn, 1, new Color(0.82f, 0.22f, 0.18f, 0.6f));
            warn.style.color = new Color(1f, 0.35f, 0.25f);
            warn.style.display = DisplayStyle.None;
            p.Add(warn);

            p.Add(T.Spacer(6));

            // ── Live stats ──
            int am = 0, dm = 0;
            if (cv.container != null)
                for (int i = 0; i < cv.container.Size; i++)
                {
                    var st = cv.container.GetSlot(i);
                    if (st == null || st.IsEmpty || st.item == null) continue;
                    if (st.item.itemId != null && st.item.itemId.IndexOf("antimatter", System.StringComparison.OrdinalIgnoreCase) >= 0) am += st.count;
                    else if (st.item.itemId != null && st.item.itemId.IndexOf("dark", System.StringComparison.OrdinalIgnoreCase) >= 0) dm += st.count;
                }
            p.Add(T.StatRow("⚡", "Field Power", PowerFormat.Watts(cv.PowerDraw), cv.Grid != null && cv.Grid.HasPower ? T.AccentCyan : T.AccentAmber));
            p.Add(T.StatRow("◉", "Exotic Load", $"{cv.ExoticUnits} units", T.AccentPurple));
            p.Add(T.StatRow("💠", "Antimatter", $"{am}", new Color(1f, 0.4f, 0.7f)));
            p.Add(T.StatRow("🌌", "Dark Matter", $"{dm}", new Color(0.55f, 0.35f, 0.95f)));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Contained Matter"));
            var invScroll = new ScrollView(ScrollViewMode.Vertical);
            VoxelEngine.UI.UITheme.StyleScroller(invScroll);
            invScroll.style.maxHeight = 200;
            invScroll.style.flexShrink = 1;
            invScroll.contentContainer.style.width = Length.Percent(100);
            var grid = T.SlotGrid(6);
            if (cv.container != null)
                for (int i = 0; i < cv.container.Size; i++)
                    grid.Add(slot(cv.container, i, cv.container.GetSlot(i), false, true));
            invScroll.Add(grid);
            p.Add(invScroll);

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(cv.Grid), T.AccentCyan));

            // ── Live animation loop ──
            float shownPressure = cv.Pressure;
            var spots = new[] { spotA, spotB, spotC };
            p.schedule.Execute(() => AnimateVaultPanel(p, cv, spots, marker, warn, pressureText, ref shownPressure))
                .Every(80);
            HighTechTheme.Frame(p, statusColor);
            return p;
        }

        private static Vector2 _scrollLastSeen = new Vector2(0f, float.NaN);

        /// <summary>
        /// The live animation mutates elements inside the panel's ScrollView; UI Toolkit
        /// re-clamps the scroll offset when content reflows, which reads as "it scrolls
        /// back up". Guard: restore the offset after each frame UNLESS the user is
        /// actively scrolling (offset changed since we last looked).
        /// </summary>
        private static void PreserveScroll(VisualElement p, ref Vector2 saved)
        {
            var sv = p != null ? p.Q<ScrollView>() : null;
            if (sv == null) return;
            Vector2 current = sv.scrollOffset;
            bool userScrolling = !float.IsNaN(_scrollLastSeen.y)
                                 && Mathf.Abs(current.y - _scrollLastSeen.y) > 0.75f;
            if (userScrolling)
            {
                _scrollLastSeen = current;   // respect the user's drag
                return;
            }
            sv.scrollOffset = saved;
            _scrollLastSeen = saved;
        }

        private static void AnimateVaultPanel(VisualElement p, GridContainmentVault cv,
            VisualElement[] spots, VisualElement marker, Label warn, Label pressureText, ref float shownPressure)
        {
            // The panel may have been closed/rebuilt — stop animating detached trees.
            if (p == null || p.panel == null) return;
            float t = Time.unscaledTime;

            Vector2 savedScroll = new Vector2(0f, 0f);
            var sv = p.Q<ScrollView>();
            if (sv != null) savedScroll = sv.scrollOffset;

            // ── Orbiting hot-spots along the disc ellipse ──
            const float ax = 76f, bx = 26f;   // ellipse radii
            for (int i = 0; i < spots.Length; i++)
            {
                var s = spots[i];
                if (s == null) continue;
                float phase = t * (0.9f + i * 0.45f) + i * 2.1f;
                float ca = Mathf.Cos(phase), sa = Mathf.Sin(phase);
                s.style.left = (84 + ax * ca) - 4f;
                s.style.top = (84 + bx * sa) - 4f;
                // Front of the disc (lower half) glows brighter — the tilted-disc read.
                float front = Mathf.Clamp01(sa * 0.85f + 0.55f);
                s.style.backgroundColor = new StyleColor(new Color(1f, 0.72f, 0.38f, 0.35f + 0.6f * front));
            }

            // ── Pressure marker (smoothed) ──
            if (marker != null && cv != null)
            {
                shownPressure = Mathf.MoveTowards(shownPressure, cv.Pressure, 9f * Time.unscaledDeltaTime);
                float target = Mathf.Max(1f, cv.targetPressure);
                marker.style.left = new StyleLength(new Length(Mathf.Clamp01(shownPressure / target) * 100f, LengthUnit.Percent));
                marker.style.backgroundColor = new StyleColor(
                    cv.Pressure < cv.criticalPressure ? new Color(1f, 0.25f, 0.2f, 0.95f)
                    : cv.Pressure < cv.stablePressureMin ? new Color(1f, 0.7f, 0.25f, 0.95f)
                    : new Color(0.55f, 0.95f, 1f, 0.95f));
                if (pressureText != null)
                    pressureText.text = $"Pressure {cv.Pressure:0.0} · Target {target:0} · Stable {cv.stablePressureMin:0}–{cv.stablePressureMax:0}";
            }

            // ── Warning banner (pulsing when the field degrades) ──
            if (warn != null && cv != null)
            {
                bool danger = cv.Pressure < cv.stablePressureMin;
                if (danger)
                {
                    warn.style.display = DisplayStyle.Flex;
                    bool critical = cv.Pressure < cv.criticalPressure;
                    warn.text = critical
                        ? "⚠ CONTAINMENT FIELD FAILING — EXOTIC MATTER AT RISK"
                        : "⚠ CONTAINMENT PRESSURE BELOW STABLE RANGE";
                    float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(t * (critical ? 5.5f : 3f)));
                    warn.style.color = new Color(1f, 0.3f, 0.22f, pulse);
                    warn.style.backgroundColor = new StyleColor(new Color(0.16f, 0.03f, 0.03f, 0.55f + 0.4f * pulse));
                }
                else
                {
                    warn.style.display = DisplayStyle.None;
                }
            }

            PreserveScroll(p, ref savedScroll);
        }

        private static VisualElement SpotDot()
        {
            var dot = new VisualElement();
            dot.style.position = Position.Absolute;
            dot.style.width = 8;
            dot.style.height = 8;
            UITheme.Radius(dot, 4f);
            dot.style.backgroundColor = new StyleColor(new Color(1f, 0.75f, 0.4f, 0.9f));
            dot.pickingMode = PickingMode.Ignore;
            return dot;
        }

        private static void PositionCentered(VisualElement el, float width, float height, float cx, float cy)
        {
            el.style.left = cx - width / 2f;
            el.style.top = cy - height / 2f;
        }

        // ── SINGULARITY HARVESTER ───────────────────────────────────────────
        // The harvester finally gets its flagship panel: same live black-hole
        // visual as the vault, plus the harvest loop — status, efficiency bar,
        // horizon distance, power and the internal buffer.
        private static VisualElement HarvesterPanel(GridSingularityHarvester sh, MachineUIs.SlotBuilder slot)
        {
            if (sh.buffer == null) sh.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 470;

            bool active = sh.IsHarvesting;
            var (hdr, _, _, _) = T.HeaderRow("◉ Singularity Harvester",
                active ? "HARVESTING" : sh.Status.ToUpperInvariant(),
                active ? T.AccentGreen : sh.Status == "No Power" ? T.AccentAmber : T.AccentDim);
            p.Add(hdr);
            p.Add(HighTechTheme.ScanDivider(active ? T.AccentGreen : sh.Status == "No Power" ? T.AccentAmber : T.AccentDim));

            // ── The contained black hole (live) ──
            var coreBox = new VisualElement();
            coreBox.style.width = 168;
            coreBox.style.height = 150;
            coreBox.style.alignSelf = Align.Center;
            coreBox.style.marginTop = 4;
            coreBox.style.marginBottom = 6;
            coreBox.pickingMode = PickingMode.Ignore;
            p.Add(coreBox);
            const float CX = 84f, CY = 75f;

            var glow = new VisualElement();
            glow.style.position = Position.Absolute;
            glow.style.width = 128;
            glow.style.height = 128;
            glow.style.left = CX - 64f;
            glow.style.top = CY - 64f;
            glow.style.backgroundImage = new StyleBackground(Background.FromTexture2D(GlowTexture()));
            glow.pickingMode = PickingMode.Ignore;
            coreBox.Add(glow);

            var ringOuter = Ellipse(148, 52, new Color(1f, 0.55f, 0.22f, 0.16f), 2);
            var ringMid = Ellipse(140, 47, new Color(1f, 0.62f, 0.28f, 0.38f), 3);
            var ringHot = Ellipse(134, 42, new Color(1f, 0.86f, 0.68f, 0.85f), 2);
            PositionCentered(ringOuter, 148, 52, CX, CY);
            PositionCentered(ringMid, 140, 47, CX, CY);
            PositionCentered(ringHot, 134, 42, CX, CY);
            coreBox.Add(ringOuter); coreBox.Add(ringMid); coreBox.Add(ringHot);

            var core = new VisualElement();
            core.style.position = Position.Absolute;
            core.style.width = 52;
            core.style.height = 52;
            core.style.left = CX - 26f;
            core.style.top = CY - 26f;
            core.style.backgroundColor = new StyleColor(new Color(0.005f, 0.004f, 0.008f, 1f));
            UITheme.Radius(core, 26f);
            UITheme.Border(core, 1, new Color(0.55f, 0.16f, 0.10f, 0.55f));
            core.pickingMode = PickingMode.Ignore;
            coreBox.Add(core);

            var hSpotA = SpotDot(); var hSpotB = SpotDot(); var hSpotC = SpotDot();
            coreBox.Add(hSpotA); coreBox.Add(hSpotB); coreBox.Add(hSpotC);

            // Containment coil rings (cyan — the block's real coils).
            var coilA = Ellipse(166, 60, new Color(0.2f, 0.65f, 0.9f, 0.30f), 1);
            var coilB = Ellipse(158, 54, new Color(0.2f, 0.65f, 0.9f, 0.42f), 1);
            PositionCentered(coilA, 166, 60, CX, CY);
            PositionCentered(coilB, 158, 54, CX, CY);
            coreBox.Add(coilA); coreBox.Add(coilB);

            // ── Efficiency gauge ──
            p.Add(GridUIHelpers.SectionTitle("Harvest Efficiency"));
            var track = new VisualElement();
            track.style.height = 14;
            track.style.marginTop = 2;
            track.style.backgroundColor = new StyleColor(new Color(0.04f, 0.045f, 0.065f));
            UITheme.Radius(track, 4f);
            UITheme.Border(track, 1, T.BorderDim);
            track.style.overflow = Overflow.Hidden;
            track.pickingMode = PickingMode.Ignore;
            p.Add(track);
            var effFill = new VisualElement();
            effFill.style.position = Position.Absolute;
            effFill.style.top = 1; effFill.style.bottom = 1; effFill.style.left = 1;
            effFill.style.width = Length.Percent(0f);
            effFill.style.backgroundColor = new StyleColor(new Color(0.58f, 0.34f, 0.95f, 0.85f));
            effFill.pickingMode = PickingMode.Ignore;
            track.Add(effFill);
            var effText = T.Muted("Efficiency 0%");
            effText.style.marginTop = 3;
            effText.style.width = Length.Percent(100f);
            effText.style.height = 14;                   // fixed height: no scroll reflow
            effText.style.whiteSpace = WhiteSpace.NoWrap;
            p.Add(effText);

            // ── Warning line (rare drops stuck) ──
            var hWarn = new Label();
            hWarn.style.marginTop = 4;
            hWarn.style.paddingTop = 4;
            hWarn.style.paddingBottom = 4;
            hWarn.style.paddingLeft = 8;
            hWarn.style.paddingRight = 8;
            hWarn.style.fontSize = 10;
            hWarn.style.unityFontStyleAndWeight = FontStyle.Bold;
            hWarn.style.letterSpacing = 1.2f;
            hWarn.style.unityTextAlign = TextAnchor.MiddleCenter;
            hWarn.style.backgroundColor = new StyleColor(new Color(0.16f, 0.04f, 0.04f, 0.9f));
            UITheme.Radius(hWarn, 6f);
            UITheme.Border(hWarn, 1, new Color(0.82f, 0.22f, 0.18f, 0.6f));
            hWarn.style.color = new Color(1f, 0.35f, 0.25f);
            hWarn.style.display = DisplayStyle.None;
            p.Add(hWarn);

            p.Add(T.Spacer(6));

            p.Add(T.StatRow("🎯", "Status", sh.Status, active ? T.AccentGreen : T.AccentDim));
            p.Add(T.StatRow("◉", "Remnant", sh.NearestRemnant, T.AccentPurple));
            p.Add(T.StatRow("📏", "Horizon Distance", sh.HorizonDistanceKm >= float.MaxValue ? "—" : $"{sh.HorizonDistanceKm:0} km", T.AccentCyan));
            p.Add(T.StatRow("⚡", "Power Draw", PowerFormat.Watts(sh.PowerDraw), sh.Grid != null && sh.Grid.HasPower ? T.AccentCyan : T.AccentAmber));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Internal Buffer"));
            var invScroll = new ScrollView(ScrollViewMode.Vertical);
            VoxelEngine.UI.UITheme.StyleScroller(invScroll);
            invScroll.style.maxHeight = 160;
            invScroll.style.flexShrink = 1;
            invScroll.contentContainer.style.width = Length.Percent(100);
            var grid = T.SlotGrid(4);
            if (sh.buffer != null)
                for (int i = 0; i < sh.buffer.Size; i++)
                    grid.Add(slot(sh.buffer, i, sh.buffer.GetSlot(i), false, true));
            invScroll.Add(grid);
            p.Add(invScroll);

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(sh.Grid), T.AccentCyan));

            var hSpots = new[] { hSpotA, hSpotB, hSpotC };
            p.schedule.Execute(() => AnimateHarvesterPanel(p, sh, hSpots, effFill, effText, hWarn)).Every(80);
            HighTechTheme.Frame(p, active ? T.AccentGreen : sh.Status == "No Power" ? T.AccentAmber : T.AccentDim);
            return p;
        }

        private static void AnimateHarvesterPanel(VisualElement p, GridSingularityHarvester sh,
            VisualElement[] spots, VisualElement effFill, Label effText, Label warn)
        {
            if (p == null || p.panel == null) return;
            float t = Time.unscaledTime;

            Vector2 savedScroll = new Vector2(0f, 0f);
            var sv = p.Q<ScrollView>();
            if (sv != null) savedScroll = sv.scrollOffset;

            const float CX = 84f, CY = 75f, AX = 66f, BX = 21f;
            for (int i = 0; i < spots.Length; i++)
            {
                var s = spots[i];
                if (s == null) continue;
                float phase = t * (1.1f + i * 0.5f) + i * 2.1f;
                float ca = Mathf.Cos(phase), sa = Mathf.Sin(phase);
                s.style.left = (CX + AX * ca) - 4f;
                s.style.top = (CY + BX * sa) - 4f;
                float front = Mathf.Clamp01(sa * 0.85f + 0.55f);
                s.style.backgroundColor = new StyleColor(new Color(1f, 0.72f, 0.38f, 0.35f + 0.6f * front));
            }

            if (effFill != null && sh != null)
            {
                effFill.style.width = new StyleLength(new Length(Mathf.Clamp01(sh.Efficiency01) * 100f, LengthUnit.Percent));
                if (effText != null)
                    effText.text = $"Efficiency {sh.Efficiency01 * 100f:0}%";
            }

            if (warn != null && sh != null)
            {
                bool stuck = sh.Status != null && sh.Status.IndexOf("vault", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (stuck)
                {
                    warn.style.display = DisplayStyle.Flex;
                    warn.text = "⚠ EXOTIC MATTER BUFFERED — ADD A CONTAINMENT VAULT";
                    float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(t * 3f));
                    warn.style.color = new Color(1f, 0.3f, 0.22f, pulse);
                }
                else warn.style.display = DisplayStyle.None;
            }

            PreserveScroll(p, ref savedScroll);
        }

        // ── STAR LOCATOR ────────────────────────────────────────────────────
        private static VisualElement LocatorPanel(GridLocatorBlock loc)
        {
            var p = T.MachinePanel();
            p.style.width = 460;

            bool tracking = loc.IsTracking;
            var (hdr, _, _, _) = T.HeaderRow("✦ Astral Navigator",
                tracking ? "TRACKING" : loc.Status.ToUpperInvariant(),
                tracking ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(tracking ? T.AccentGreen : T.AccentAmber));

            // Target readout with a live pulse dot.
            var targetRow = new VisualElement();
            targetRow.style.flexDirection = FlexDirection.Row;
            targetRow.style.alignItems = Align.Center;
            targetRow.style.marginTop = 6;
            var pulseDot = new VisualElement();
            pulseDot.style.width = 10;
            pulseDot.style.height = 10;
            UITheme.Radius(pulseDot, 5f);
            pulseDot.style.backgroundColor = new StyleColor(new Color(0.2f, 0.9f, 1f));
            pulseDot.style.marginRight = 8;
            targetRow.Add(pulseDot);
            var targetLabel = new Label(loc.TargetName);
            targetLabel.style.fontSize = 16;
            targetLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            targetLabel.style.color = new Color(0.75f, 0.92f, 1f);
            targetRow.Add(targetLabel);
            p.Add(targetRow);

            var distLabel = T.Muted(loc.TargetDistanceKm >= 0d ? $"{loc.TargetDistanceKm:0} km away" : "—");
            p.Add(distLabel);
            p.Add(T.Spacer(6));

            // Mode toggle.
            p.Add(GridUIHelpers.SectionTitle("Tracking Mode"));
            var modeRow = new VisualElement();
            modeRow.style.flexDirection = FlexDirection.Row;
            modeRow.style.marginBottom = 6;
            var autoBtn = T.SmallButton("◎ AUTO", () =>
            {
                loc.mode = GridLocatorBlock.LocatorMode.Auto;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, loc.mode == GridLocatorBlock.LocatorMode.Auto ? T.AccentGreen : T.AccentDim);
            autoBtn.style.marginRight = 6;
            modeRow.Add(autoBtn);
            var specBtn = T.SmallButton("◈ SPECIFIC", () =>
            {
                loc.mode = GridLocatorBlock.LocatorMode.Specific;
                if (loc.selectedTargetIndex < 0) loc.selectedTargetIndex = 0;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, loc.mode == GridLocatorBlock.LocatorMode.Specific ? T.AccentPurple : T.AccentDim);
            modeRow.Add(specBtn);
            p.Add(modeRow);

            // Target cycle (SPECIFIC mode).
            p.Add(GridUIHelpers.SectionTitle("Target Body"));
            var cycleRow = new VisualElement();
            cycleRow.style.flexDirection = FlexDirection.Row;
            cycleRow.style.alignItems = Align.Center;
            cycleRow.style.marginBottom = 6;
            var prevBtn = T.SmallButton("◀", () => CycleTarget(loc, -1), T.AccentCyan);
            prevBtn.style.marginRight = 8;
            cycleRow.Add(prevBtn);
            var selLabel = new Label(GridLocatorBlock.TargetNameAt(loc.selectedTargetIndex));
            selLabel.style.flexGrow = 1;
            selLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            selLabel.style.color = new Color(0.9f, 0.95f, 1f);
            cycleRow.Add(selLabel);
            var nextBtn = T.SmallButton("▶", () => CycleTarget(loc, 1), T.AccentCyan);
            nextBtn.style.marginLeft = 8;
            cycleRow.Add(nextBtn);
            p.Add(cycleRow);

            p.Add(T.StatRow("⚡", "Power Draw", PowerFormat.Watts(loc.PowerDraw), loc.Grid != null && loc.Grid.HasPower ? T.AccentCyan : T.AccentAmber));
            p.Add(T.StatRow("🎯", "Status", loc.Status, tracking ? T.AccentGreen : T.AccentDim));
            p.Add(T.Muted("Aim the ship at the waypoint marker and engage the warp drive to jump to the target."));
            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(loc.Grid), T.AccentCyan));

            // Live refresh of the readouts.
            p.schedule.Execute(() =>
            {
                if (p == null || p.panel == null) return;
                pulseDot.style.backgroundColor = new StyleColor(
                    tracking ? new Color(0.2f, 0.9f, 1f, 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 3.4f))) : new Color(0.5f, 0.2f, 0.2f));
                targetLabel.text = loc.TargetName;
                distLabel.text = loc.TargetDistanceKm >= 0d ? $"{loc.TargetDistanceKm:0} km away" : "—";
                selLabel.text = GridLocatorBlock.TargetNameAt(loc.selectedTargetIndex);
                selLabel.style.color = loc.mode == GridLocatorBlock.LocatorMode.Specific
                    ? new Color(0.9f, 0.95f, 1f)
                    : new Color(0.5f, 0.55f, 0.65f);
            }).Every(400);
            StarshipTheme.Frame(p, tracking ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        private static void CycleTarget(GridLocatorBlock loc, int delta)
        {
            int count = GridLocatorBlock.TargetCount;
            if (count <= 0) return;
            loc.mode = GridLocatorBlock.LocatorMode.Specific;
            int cur = loc.selectedTargetIndex < 0 ? 0 : loc.selectedTargetIndex;
            loc.selectedTargetIndex = (cur + delta + count) % count;
        }

        // ── PLANETARY SEASON MONITOR ────────────────────────────────────────
        /// <summary>
        /// Satellite payload console. Shows why the payload is offline when it is, because
        /// the requirements (satellite class + committed orbit + power) are the whole point
        /// of the block and a silent dead panel would just read as a bug.
        /// </summary>
        /// <summary>
        /// Rail truck console. Folded into the normal grid block UI rather than living in a
        /// separate rail window - a train is a grid now, so it is inspected like one.
        /// </summary>
        private static VisualElement RailTruckPanel(GridRailTruck truck)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            var bogie = truck.Grid != null ? truck.Grid.GetComponent<GridRailBogie>() : null;
            bool railed = bogie != null && bogie.IsOnRails;

            var (hdr, _, _, _) = T.HeaderRow("\u25ac BOGIE",
                railed ? "ON RAILS" : "OFF RAILS",
                railed ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(SteampunkTheme.RivetedDivider());
            p.Add(T.Spacer(6));

            if (bogie == null)
            {
                var none = new Label("This truck is not attached to a construct yet.");
                none.style.fontSize = 11;
                none.style.whiteSpace = WhiteSpace.Normal;
                none.style.color = new StyleColor(T.AccentAmber);
                p.Add(none);
                return p;
            }

            p.Add(GridUIHelpers.SectionTitle("Status"));
            var status = new Label(bogie.StatusLabel);
            status.style.fontSize = 12;
            status.style.unityFontStyleAndWeight = FontStyle.Bold;
            status.style.color = new StyleColor(railed ? Color.white : T.AccentAmber);
            status.style.marginBottom = 6;
            p.Add(status);

            if (!railed)
            {
                var hint = new Label(
                    "Drive or place the construct within a few metres of rail track, then " +
                    "press SNAP TO RAIL. Any grid with a Bogie can run on rails - it " +
                    "does not need to be a special vehicle.");
                hint.style.fontSize = 10;
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.color = new StyleColor(T.TextMuted);
                hint.style.marginBottom = 8;
                p.Add(hint);
            }
            else
            {
                float loadFactor = bogie.LoadSpeedFactor();
                float massT = bogie.ConsistMassKg / 1000f;
                float ratedT = bogie.ConsistRatedKg / 1000f;

                var detail = new Label(
                    $"Top speed {bogie.maxSpeed * loadFactor:0.#} m/s" +
                    (loadFactor < 0.999f ? $" (limited from {bogie.maxSpeed:0.#})" : "") +
                    $"   ·   Load {massT:0.#} t / {ratedT:0.#} t rated");
                detail.style.fontSize = 10;
                detail.style.color = new StyleColor(T.TextSecondary);
                detail.style.marginBottom = 8;
                p.Add(detail);

                if (loadFactor < 0.999f)
                {
                    var overload = new Label(
                        "Overloaded. Add more rail trucks to spread the weight, or take " +
                        "cargo off - a heavier train is a slower one.");
                    overload.style.fontSize = 10;
                    overload.style.whiteSpace = WhiteSpace.Normal;
                    overload.style.color = new StyleColor(T.AccentAmber);
                    overload.style.marginBottom = 8;
                    p.Add(overload);
                }
            }

            // ── Controls ──
            // Live running state, carried over from the retired bogie console.
            if (railed)
            {
                var speed = new Label($"Speed {bogie.Speed * 3.6f:0.0} km/h.");
                speed.style.fontSize = 11;
                speed.style.unityFontStyleAndWeight = FontStyle.Bold;
                speed.style.color = new StyleColor(Color.white);
                speed.style.marginBottom = 4;
                p.Add(speed);
            }
            if (!string.IsNullOrEmpty(bogie.ServiceNote))
            {
                var service = new Label(bogie.ServiceNote);
                service.style.fontSize = 10;
                service.style.whiteSpace = WhiteSpace.Normal;
                service.style.color = new StyleColor(T.AccentCyan);
                service.style.marginBottom = 6;
                p.Add(service);
            }

            p.Add(GridUIHelpers.SectionTitle("Control"));
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.marginBottom = 6;

            var driveBtn = SteampunkTheme.SelectorButton(bogie.powered ? "\u25a0 STOP" : "\u25b6 DRIVE",
                bogie.powered, () =>
            {
                bogie.powered = !bogie.powered;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, false);
            driveBtn.style.marginRight = 6;
            row.Add(driveBtn);

            var revBtn = SteampunkTheme.SelectorButton(bogie.reversed ? "\u21c4 REVERSE" : "\u21c4 FORWARD",
                bogie.reversed, () =>
            {
                bogie.reversed = !bogie.reversed;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, false);
            revBtn.style.marginRight = 6;
            row.Add(revBtn);

            var snapBtn = SteampunkTheme.SelectorButton(railed ? "\u2195 DETACH" : "\u2195 SNAP TO RAIL",
                railed, () =>
            {
                if (bogie.IsOnRails) bogie.Detach();
                else bogie.TrySnapToTrack();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, false);
            row.Add(snapBtn);

            p.Add(row);

            // Snap policy, carried over from the retired bogie console.
            var autoBtn = SteampunkTheme.SelectorButton("AUTO-SNAP: " + (truck.autoSnap ? "ON" : "OFF"),
                truck.autoSnap, () =>
            {
                truck.autoSnap = !truck.autoSnap;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            });
            autoBtn.style.marginBottom = 4;
            p.Add(autoBtn);
            var snapHint = new Label("Auto-snap re-latches this train onto rail under it by " +
                "itself. Turn it off to keep a parked wagon parked.");
            snapHint.style.fontSize = 10;
            snapHint.style.whiteSpace = WhiteSpace.Normal;
            snapHint.style.color = new StyleColor(T.TextMuted);
            snapHint.style.marginBottom = 6;
            p.Add(snapHint);

            // ── Signalling ──
            // Shown only when it is actually the reason the train is stopped, so the panel
            // does not teach a mechanic at a player who has one train and will never hit it.
            if (bogie.BlockedReason != null && bogie.BlockedReason.StartsWith("Signal"))
            {
                p.Add(GridUIHelpers.SectionTitle("Signalling"));
                var sig = new Label(
                    "Waiting for the section ahead to clear. Only one train may occupy a " +
                    "stretch of line between junctions, which is what stops two trains " +
                    "meeting on it.");
                sig.style.fontSize = 10;
                sig.style.whiteSpace = WhiteSpace.Normal;
                sig.style.color = new StyleColor(T.AccentAmber);
                sig.style.marginBottom = 6;
                p.Add(sig);
            }

            // ── Consist ──
            p.Add(GridUIHelpers.SectionTitle("Consist"));

            if (bogie.LeadBogie != null)
            {
                var towed = new Label($"Towed by {bogie.LeadBogie.name}. A coupled wagon " +
                                      "follows the locomotive's exact route, including which " +
                                      "way each switch was thrown.");
                towed.style.fontSize = 10;
                towed.style.whiteSpace = WhiteSpace.Normal;
                towed.style.color = new StyleColor(T.TextSecondary);
                towed.style.marginBottom = 6;
                p.Add(towed);

                var uncouple = SteampunkTheme.SelectorButton("\u2702 UNCOUPLE",
                    false, () =>
                {
                    bogie.Uncouple();
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                });
                p.Add(uncouple);
            }
            else
            {
                int cars = bogie.ConsistLength;
                var lead = new Label(cars > 1
                    ? $"Leading a {cars}-car consist."
                    : "Single car. Park another railed construct behind this one to couple it.");
                lead.style.fontSize = 10;
                lead.style.whiteSpace = WhiteSpace.Normal;
                lead.style.color = new StyleColor(T.TextSecondary);
                lead.style.marginBottom = 6;
                p.Add(lead);

                var candidate = bogie.FindCouplingCandidate();
                if (candidate != null)
                {
                    var coupleRow = new VisualElement();
                    coupleRow.style.flexDirection = FlexDirection.Row;
                    coupleRow.style.marginBottom = 6;

                    var coupleBtn = SteampunkTheme.SelectorButton($"\u26d3 COUPLE TO {candidate.name}",
                        false, () =>
                    {
                        if (!bogie.TryCoupleTo(candidate, out string why))
                            VoxelEngine.UI.BuildFeedbackHud.Show("Cannot couple", why, null, T.AccentAmber);
                        VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                    }, false);
                    coupleRow.Add(coupleBtn);
                    p.Add(coupleRow);
                }

                if (cars > 1)
                {
                    var breakUp = SteampunkTheme.SelectorButton("\u2702 UNCOUPLE ALL",
                    false, () =>
                    {
                        bogie.UncoupleAll();
                        VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                    });
                    p.Add(breakUp);
                }
            }

            var note = new Label(
                "A train is an ordinary construct with a Bogie on it, so it can carry " +
                "any grid block - containers, tanks, refineries - and takes damage, paint " +
                "and power exactly like anything else you build.");
            note.style.fontSize = 10;
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.color = new StyleColor(T.TextMuted);
            p.Add(note);

            SteampunkTheme.Frame(p);
            return p;
        }

        /// <summary>Wagon coupler console: attach and release this car.</summary>
        private static VisualElement RailCouplerPanel(GridRailCoupler coupler)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            var (hdr, _, _, _) = T.HeaderRow("\u26d3 WAGON COUPLER",
                coupler.IsCoupled ? "COUPLED" : "FREE",
                coupler.IsCoupled ? T.AccentGreen : T.AccentDim);
            p.Add(hdr);
            p.Add(SteampunkTheme.RivetedDivider());
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Status"));
            var status = new Label(coupler.StatusLabel);
            status.style.fontSize = 11;
            status.style.whiteSpace = WhiteSpace.Normal;
            status.style.color = new StyleColor(Color.white);
            status.style.marginBottom = 8;
            p.Add(status);

            var button = T.SmallButton(coupler.IsCoupled ? "\u2702 RELEASE" : "\u26d3 COUPLE", () =>
            {
                if (coupler.IsCoupled) coupler.Uncouple();
                else if (!coupler.TryCouple(out string why))
                    VoxelEngine.UI.BuildFeedbackHud.Show("Cannot couple", why, null, T.AccentAmber);

                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, coupler.IsCoupled ? T.AccentAmber : T.AccentDim);
            p.Add(button);

            var note = new Label(
                "The car in front does the pulling, so only the leader needs power. A towed " +
                "wagon follows the exact route the locomotive took, including which way each " +
                "switch was thrown.");
            note.style.fontSize = 10;
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.marginTop = 8;
            note.style.color = new StyleColor(T.TextMuted);
            p.Add(note);

            SteampunkTheme.Frame(p);
            return p;
        }

        private static VisualElement SatellitePayloadPanel(GridSatellitePayload payload)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            string blocked = payload.BlockedReason();
            bool online = blocked == null;

            var (hdr, _, _, _) = T.HeaderRow("\u25c9 " + payload.KindLabel,
                online ? "OPERATIONAL" : "OFFLINE",
                online ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(online ? T.AccentGreen : T.AccentAmber));
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Orbital Relay Upgrade"));
            var relayModes = new VisualElement();
            relayModes.style.flexDirection = FlexDirection.Row;
            void RelayMode(string label, SatelliteRelayUpgrade mode)
            {
                var button = T.SmallButton(label, () =>
                {
                    payload.SetRelayUpgrade(mode);
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                }, payload.RelayUpgrade == mode ? T.AccentCyan : T.AccentDim);
                button.style.marginRight = 6;
                relayModes.Add(button);
            }
            RelayMode("STANDARD ×1", SatelliteRelayUpgrade.Standard);
            RelayMode("AMP ×1.5", SatelliteRelayUpgrade.Amplifier);
            RelayMode("HIGH GAIN ×2", SatelliteRelayUpgrade.HighGain);
            p.Add(relayModes);
            var relayCost = new Label($"RANGE ×{payload.RelayRangeMultiplier:0.#}  ·  EXTRA POWER {payload.RelayUpgradePowerDraw:0} W");
            relayCost.style.fontSize = 10;
            relayCost.style.marginBottom = 8;
            relayCost.style.color = new StyleColor(T.TextMuted);
            p.Add(relayCost);

            if (!online)
            {
                p.Add(GridUIHelpers.SectionTitle("Requirements Not Met"));
                var why = new Label(blocked);
                why.style.fontSize = 11;
                why.style.whiteSpace = WhiteSpace.Normal;
                why.style.color = new StyleColor(T.AccentAmber);
                why.style.marginBottom = 8;
                p.Add(why);

                var help = new Label(
                    "A payload only works aboard a construct classified as a SATELLITE and " +
                    "committed to a stable orbit. Press N while piloting to open the " +
                    "construct registry.");
                help.style.fontSize = 10;
                help.style.whiteSpace = WhiteSpace.Normal;
                help.style.color = new StyleColor(T.TextMuted);
                p.Add(help);
                StarshipTheme.Frame(p, online ? T.AccentGreen : T.AccentAmber);
                return p;
            }

            var body = payload.ObservedBody;
            p.Add(GridUIHelpers.SectionTitle("Observed Body"));
            var bodyLabel = new Label(body != null ? body.DisplayName : "\u2014");
            bodyLabel.style.fontSize = 13;
            bodyLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            bodyLabel.style.color = new StyleColor(T.AccentCyan);
            bodyLabel.style.marginBottom = 8;
            p.Add(bodyLabel);

            // ── Season telemetry ──
            p.Add(GridUIHelpers.SectionTitle("Season Telemetry"));
            if (payload.TryGetSeason(out var season))
            {
                var seasonLine = new Label($"{season.SeasonIcon} {season.SeasonName}  \u00b7  " +
                                           $"day {season.seasonDay}/{season.daysInSeason}  \u00b7  year {season.currentYear}");
                seasonLine.style.fontSize = 12;
                seasonLine.style.unityFontStyleAndWeight = FontStyle.Bold;
                seasonLine.style.color = new StyleColor(Color.white);
                p.Add(seasonLine);

                var detail = new Label(
                    $"Temperature {season.effectiveTemperature:0.0}\u00b0C   " +
                    $"Solar x{season.solarMultiplier:0.00}   Wind x{season.windMultiplier:0.00}\n" +
                    $"{season.daysRemainingInSeason} days until {season.NextSeasonName}   " +
                    $"Forecast: {season.forecastPrecipitation}");
                detail.style.fontSize = 10;
                detail.style.whiteSpace = WhiteSpace.Normal;
                detail.style.marginTop = 2;
                detail.style.marginBottom = 8;
                detail.style.color = new StyleColor(T.TextSecondary);
                p.Add(detail);
            }
            else
            {
                var none = new Label("No season data for this body.");
                none.style.fontSize = 10;
                none.style.marginBottom = 8;
                none.style.color = new StyleColor(T.TextMuted);
                p.Add(none);
            }

            // ── Weather telemetry ──
            if (payload.CanTrackWeather)
            {
                p.Add(GridUIHelpers.SectionTitle("Weather Telemetry"));
                if (payload.TryGetWeather(out var state, out float intensity, out string forecast))
                {
                    var w = new Label($"{state}   intensity {intensity * 100f:0}%" +
                                      (string.IsNullOrEmpty(forecast) ? "" : $"   forecast {forecast}"));
                    w.style.fontSize = 12;
                    w.style.unityFontStyleAndWeight = FontStyle.Bold;
                    w.style.color = new StyleColor(Color.white);
                    w.style.marginBottom = 8;
                    p.Add(w);
                }
                else
                {
                    // Honest about the limit rather than inventing a remote sky.
                    var w = new Label("Live weather is only resolved for the body you are " +
                                      "currently at. Season telemetry above is planet-wide.");
                    w.style.fontSize = 10;
                    w.style.whiteSpace = WhiteSpace.Normal;
                    w.style.marginBottom = 8;
                    w.style.color = new StyleColor(T.TextMuted);
                    p.Add(w);
                }
            }

            // ── Resource survey ──
            if (payload.CanSurveyResources)
            {
                p.Add(GridUIHelpers.SectionTitle("Deep Deposit Survey"));

                var deposits = payload.SurveyDeposits();
                if (deposits.Count == 0)
                {
                    var none = new Label(
                        $"No deep deposits within {payload.surveyRadius / 1000f:0.#} km of the " +
                        "satellite's ground track. Move the orbit or wait for it to carry the " +
                        "scanner over new terrain.");
                    none.style.fontSize = 10;
                    none.style.whiteSpace = WhiteSpace.Normal;
                    none.style.marginBottom = 8;
                    none.style.color = new StyleColor(T.TextMuted);
                    p.Add(none);
                }
                else
                {
                    var summary = new Label($"{deposits.Count} deposit(s) in range, nearest first:");
                    summary.style.fontSize = 10;
                    summary.style.marginBottom = 4;
                    summary.style.color = new StyleColor(T.TextSecondary);
                    p.Add(summary);

                    for (int i = 0; i < deposits.Count; i++)
                    {
                        var node = deposits[i];
                        float distance = Vector3.Distance(
                            payload.transform.position, node.Centre);

                        var row = new VisualElement();
                        row.style.flexDirection = FlexDirection.Row;
                        row.style.marginBottom = 2;

                        var name = new Label(
                            VoxelEngine.Generation.DeepOreField.MaterialName(node.Material));
                        name.style.width = 90;
                        name.style.fontSize = 10;
                        name.style.unityFontStyleAndWeight = FontStyle.Bold;
                        // An exhausted deposit is still reported, greyed out, so a player
                        // does not fly to one they already drained and assume the scanner lied.
                        name.style.color = new StyleColor(node.IsDepleted
                            ? T.TextMuted : Color.white);
                        row.Add(name);

                        var detail = new Label(node.IsDepleted
                            ? $"{distance / 1000f:0.#} km   EXHAUSTED"
                            : $"{distance / 1000f:0.#} km   {node.Remaining:N0} units " +
                              $"({node.Fraction01 * 100f:0}%)");
                        detail.style.flexGrow = 1;
                        detail.style.fontSize = 10;
                        detail.style.color = new StyleColor(node.IsDepleted
                            ? T.TextMuted : T.TextSecondary);
                        row.Add(detail);

                        p.Add(row);
                    }
                }

                var surveyNote = new Label(
                    "Surveyed from the satellite's position, not yours. Deposits still need " +
                    "a Deep Core Extractor on the ground to work.");
                surveyNote.style.fontSize = 10;
                surveyNote.style.whiteSpace = WhiteSpace.Normal;
                surveyNote.style.marginTop = 4;
                surveyNote.style.marginBottom = 8;
                surveyNote.style.color = new StyleColor(T.TextMuted);
                p.Add(surveyNote);
            }

            // ── Climate control ──
            if (payload.CanInfluenceWeather)
            {
                p.Add(GridUIHelpers.SectionTitle("Climate Directive"));

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.marginBottom = 6;

                void Directive(string label, ClimateDirective d)
                {
                    var b = T.SmallButton(label, () =>
                    {
                        payload.SetDirective(d);
                        VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                    }, payload.Directive == d ? T.AccentGreen : T.AccentDim);
                    b.style.marginRight = 6;
                    row.Add(b);
                }

                Directive("\u25cb MONITOR", ClimateDirective.Monitor);
                Directive("\u2600 SUPPRESS", ClimateDirective.Suppress);
                Directive("\u2601 ENCOURAGE", ClimateDirective.Encourage);
                p.Add(row);

                float net = GridSatellitePayload.ResolveInfluence();
                var effect = new Label(Mathf.Abs(net) < 0.001f
                    ? "No climate influence on this world."
                    : GridSatellitePayload.InfluenceLabel());
                effect.style.fontSize = 11;
                effect.style.unityFontStyleAndWeight = FontStyle.Bold;
                effect.style.color = new StyleColor(Mathf.Abs(net) < 0.001f
                    ? T.TextMuted
                    : (net < 0f ? T.AccentCyan : T.AccentAmber));
                p.Add(effect);

                var note = new Label(
                    "Influence shifts the odds of the next weather change; it does not set " +
                    "the sky directly. Satellites stack with diminishing returns, so a " +
                    "constellation steers a climate but can never lock it. " +
                    $"Active draw {payload.idleWatts + payload.influenceWatts:0} W.");
                note.style.fontSize = 10;
                note.style.whiteSpace = WhiteSpace.Normal;
                note.style.marginTop = 4;
                note.style.color = new StyleColor(T.TextMuted);
                p.Add(note);
            }

            StarshipTheme.Frame(p, online ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        /// <summary>Satellite research station console: reports whether orbital research can run.</summary>
        private static VisualElement SatelliteLabPanel(GridSatelliteLab lab)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            string blocked = lab.BlockedReason();
            bool online = blocked == null;

            var (hdr, _, _, _) = T.HeaderRow("\u2697 Satellite Research Station",
                online ? "OPERATIONAL" : "OFFLINE",
                online ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(online ? T.AccentGreen : T.AccentAmber));
            p.Add(T.Spacer(6));

            if (online)
            {
                var ok = new Label("Orbital research is available. Research nodes that require " +
                                   "an orbital laboratory can now be started.");
                ok.style.fontSize = 11;
                ok.style.whiteSpace = WhiteSpace.Normal;
                ok.style.color = new StyleColor(T.AccentGreen);
                p.Add(ok);
            }
            else
            {
                var why = new Label(blocked);
                why.style.fontSize = 11;
                why.style.whiteSpace = WhiteSpace.Normal;
                why.style.color = new StyleColor(T.AccentAmber);
                why.style.marginBottom = 8;
                p.Add(why);

                var help = new Label(
                    "This station only hosts research aboard a powered construct classified " +
                    "as a SATELLITE and committed to a stable orbit. Press N while piloting " +
                    "to open the construct registry.");
                help.style.fontSize = 10;
                help.style.whiteSpace = WhiteSpace.Normal;
                help.style.color = new StyleColor(T.TextMuted);
                p.Add(help);
            }

            StarshipTheme.Frame(p, online ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        private static VisualElement SeasonMonitorPanel(GridSeasonMonitor sm)
        {
            var p = T.MachinePanel();
            p.style.width = 470;

            bool online = sm.IsOnline;
            var (hdr, _, _, _) = T.HeaderRow("🛰 Season Monitor",
                online ? "ONLINE" : "OFFLINE",
                online ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(online ? T.AccentGreen : T.AccentAmber));
            p.Add(T.Spacer(6));

            // Target Planet section
            p.Add(GridUIHelpers.SectionTitle("Target Celestial Body"));
            var modeRow = new VisualElement();
            modeRow.style.flexDirection = FlexDirection.Row;
            modeRow.style.marginBottom = 6;

            var autoBtn = T.SmallButton("◎ AUTO / LOCAL", () =>
            {
                sm.mode = GridSeasonMonitor.MonitorMode.AutoCurrentPlanet;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, sm.mode == GridSeasonMonitor.MonitorMode.AutoCurrentPlanet ? T.AccentGreen : T.AccentDim);
            autoBtn.style.marginRight = 6;
            modeRow.Add(autoBtn);

            var specBtn = T.SmallButton("◈ SPECIFIC PLANET", () =>
            {
                sm.mode = GridSeasonMonitor.MonitorMode.SpecificPlanet;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, sm.mode == GridSeasonMonitor.MonitorMode.SpecificPlanet ? T.AccentCyan : T.AccentDim);
            modeRow.Add(specBtn);
            p.Add(modeRow);

            // Planet Cycle Row
            var cycleRow = new VisualElement();
            cycleRow.style.flexDirection = FlexDirection.Row;
            cycleRow.style.alignItems = Align.Center;
            cycleRow.style.marginBottom = 8;

            var prevBtn = T.SmallButton("◀", () => { sm.CycleTarget(-1); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, T.AccentCyan);
            prevBtn.style.marginRight = 8;
            cycleRow.Add(prevBtn);

            var targetLabel = new Label(sm.TargetName);
            targetLabel.style.flexGrow = 1;
            targetLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            targetLabel.style.fontSize = 12;
            targetLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            targetLabel.style.color = new StyleColor(new Color(0.9f, 0.95f, 1f));
            cycleRow.Add(targetLabel);

            var nextBtn = T.SmallButton("▶", () => { sm.CycleTarget(1); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, T.AccentCyan);
            nextBtn.style.marginLeft = 8;
            cycleRow.Add(nextBtn);
            p.Add(cycleRow);

            // Live Season Card
            var info = sm.CurrentSeasonInfo;
            var seasonCard = new VisualElement();
            seasonCard.style.backgroundColor = new StyleColor(new Color(0.08f, 0.10f, 0.14f, 0.90f));
            seasonCard.style.borderTopWidth = 1;
            seasonCard.style.borderBottomWidth = 1;
            seasonCard.style.borderLeftWidth = 1;
            seasonCard.style.borderRightWidth = 1;
            seasonCard.style.borderTopColor = new StyleColor(new Color(0.18f, 0.40f, 0.60f, 0.45f));
            seasonCard.style.borderBottomColor = new StyleColor(new Color(0.18f, 0.40f, 0.60f, 0.45f));
            seasonCard.style.borderLeftColor = new StyleColor(new Color(0.18f, 0.40f, 0.60f, 0.45f));
            seasonCard.style.borderRightColor = new StyleColor(new Color(0.18f, 0.40f, 0.60f, 0.45f));
            seasonCard.style.borderTopLeftRadius = 6;
            seasonCard.style.borderTopRightRadius = 6;
            seasonCard.style.borderBottomLeftRadius = 6;
            seasonCard.style.borderBottomRightRadius = 6;
            seasonCard.style.paddingLeft = 10;
            seasonCard.style.paddingRight = 10;
            seasonCard.style.paddingTop = 8;
            seasonCard.style.paddingBottom = 8;
            seasonCard.style.marginBottom = 8;

            var seasonHeaderRow = new VisualElement();
            seasonHeaderRow.style.flexDirection = FlexDirection.Row;
            seasonHeaderRow.style.justifyContent = Justify.SpaceBetween;
            seasonHeaderRow.style.alignItems = Align.Center;

            var seasonTitle = new Label($"{info.SeasonIcon} {info.SeasonName.ToUpperInvariant()}");
            seasonTitle.style.fontSize = 14;
            seasonTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            seasonTitle.style.color = new StyleColor(info.currentSeason switch
            {
                VoxelEngine.Weather.Season.Summer => new Color(1f, 0.85f, 0.35f),
                VoxelEngine.Weather.Season.Winter => new Color(0.45f, 0.85f, 1f),
                VoxelEngine.Weather.Season.Autumn => new Color(1f, 0.60f, 0.30f),
                _ => new Color(0.40f, 0.95f, 0.55f)
            });
            seasonHeaderRow.Add(seasonTitle);

            var yearBadge = new Label($"Year {info.currentYear} • Day {info.dayOfYear}/{info.totalDaysInYear}");
            yearBadge.style.fontSize = 10;
            yearBadge.style.color = new StyleColor(new Color(0.65f, 0.70f, 0.80f));
            seasonHeaderRow.Add(yearBadge);
            seasonCard.Add(seasonHeaderRow);

            // Progress bar
            var barTrack = new VisualElement();
            barTrack.style.height = 8;
            barTrack.style.backgroundColor = new StyleColor(new Color(0.04f, 0.05f, 0.07f));
            barTrack.style.borderTopLeftRadius = 4;
            barTrack.style.borderTopRightRadius = 4;
            barTrack.style.borderBottomLeftRadius = 4;
            barTrack.style.borderBottomRightRadius = 4;
            barTrack.style.marginTop = 6;
            barTrack.style.marginBottom = 4;

            var barFill = new VisualElement();
            barFill.style.height = Length.Percent(100);
            barFill.style.width = Length.Percent(Mathf.Clamp01(info.seasonProgress) * 100f);
            barFill.style.backgroundColor = new StyleColor(info.currentSeason switch
            {
                VoxelEngine.Weather.Season.Summer => new Color(1f, 0.85f, 0.35f),
                VoxelEngine.Weather.Season.Winter => new Color(0.45f, 0.85f, 1f),
                VoxelEngine.Weather.Season.Autumn => new Color(1f, 0.60f, 0.30f),
                _ => new Color(0.40f, 0.95f, 0.55f)
            });
            barFill.style.borderTopLeftRadius = 4;
            barFill.style.borderTopRightRadius = 4;
            barFill.style.borderBottomLeftRadius = 4;
            barFill.style.borderBottomRightRadius = 4;
            barTrack.Add(barFill);
            seasonCard.Add(barTrack);

            var progressLabel = new Label($"Day {info.seasonDay}/{info.daysInSeason} ({Mathf.RoundToInt(info.seasonProgress * 100f)}%) • {info.daysRemainingInSeason} days until {info.NextSeasonName}");
            progressLabel.style.fontSize = 10;
            progressLabel.style.color = new StyleColor(new Color(0.70f, 0.75f, 0.85f));
            seasonCard.Add(progressLabel);
            p.Add(seasonCard);

            // Stats rows
            p.Add(GridUIHelpers.SectionTitle("Climate Telemetry"));
            string tempSign = info.effectiveTemperature >= 0f ? "+" : "";
            string offsetSign = info.seasonalTemperatureOffset >= 0f ? "+" : "";
            var tempStat = T.StatRow("🌡", "Surface Temp", $"{tempSign}{info.effectiveTemperature:F1}°C (Shift {offsetSign}{info.seasonalTemperatureOffset:F1}°C)",
                info.isFreezing ? new Color(0.45f, 0.85f, 1f) : new Color(0.95f, 0.80f, 0.40f));
            p.Add(tempStat);

            var solarStat = T.StatRow("☀", "Solar Irradiance", $"{Mathf.RoundToInt(info.solarMultiplier * 100f)}%",
                info.solarMultiplier >= 1.0f ? T.AccentGreen : T.AccentAmber);
            p.Add(solarStat);

            var windStat = T.StatRow("💨", "Wind Multiplier", $"{Mathf.RoundToInt(info.windMultiplier * 100f)}%",
                info.windMultiplier > 1.05f ? T.AccentCyan : T.TextSecondary);
            p.Add(windStat);

            var forecastStat = T.StatRow("☁", "Forecast", $"{info.forecastPrecipitation} (Orbit {info.orbitalPhaseDegrees:F0}°)",
                info.forecastPrecipitation switch { "Snow" or "Blizzard" => new Color(0.5f, 0.85f, 1f), "Rain" or "Heavy Rain" => T.AccentCyan, _ => T.AccentGold });
            p.Add(forecastStat);

            p.Add(T.StatRow("⚡", "Power Draw", PowerFormat.Watts(sm.PowerDraw), sm.IsOnline ? T.AccentCyan : T.AccentAmber));

            p.Add(T.Spacer(6));
            p.Add(T.ActionButton("Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(sm.Grid), T.AccentCyan));

            // Live periodic refresh
            p.schedule.Execute(() =>
            {
                if (p == null || p.panel == null) return;
                var live = sm.CurrentSeasonInfo;
                targetLabel.text = sm.TargetName;
                seasonTitle.text = $"{live.SeasonIcon} {live.SeasonName.ToUpperInvariant()}";
                yearBadge.text = $"Year {live.currentYear} • Day {live.dayOfYear}/{live.totalDaysInYear}";
                barFill.style.width = Length.Percent(Mathf.Clamp01(live.seasonProgress) * 100f);
                progressLabel.text = $"Day {live.seasonDay}/{live.daysInSeason} ({Mathf.RoundToInt(live.seasonProgress * 100f)}%) • {live.daysRemainingInSeason} days until {live.NextSeasonName}";
            }).Every(400);

            StarshipTheme.Frame(p, online ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        private static VisualElement Ellipse(float width, float height, Color borderColor, float borderWidth)
        {
            var el = new VisualElement();
            el.style.position = Position.Absolute;
            el.style.width = width;
            el.style.height = height;
            el.style.borderTopWidth = borderWidth;
            el.style.borderBottomWidth = borderWidth;
            el.style.borderLeftWidth = borderWidth;
            el.style.borderRightWidth = borderWidth;
            el.style.borderTopColor = new StyleColor(borderColor);
            el.style.borderBottomColor = new StyleColor(borderColor);
            el.style.borderLeftColor = new StyleColor(borderColor);
            el.style.borderRightColor = new StyleColor(borderColor);
            el.style.borderTopLeftRadius = width / 2f;
            el.style.borderTopRightRadius = width / 2f;
            el.style.borderBottomLeftRadius = width / 2f;
            el.style.borderBottomRightRadius = width / 2f;
            el.pickingMode = PickingMode.Ignore;
            return el;
        }

        private static Texture2D _glowTex;
        private static Texture2D GlowTexture()
        {
            if (_glowTex != null) return _glowTex;
            const int S = 96;
            _glowTex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                name = "VaultGlowTex",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color32[S * S];
            Color inner = new Color(1f, 0.62f, 0.28f);
            Color outer = new Color(0.36f, 0.17f, 0.72f);
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float dx = (x + 0.5f) / S - 0.5f;
                    float dy = (y + 0.5f) / S - 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) * 2f;
                    float a = Mathf.Pow(Mathf.Clamp01(1f - d), 2.1f);
                    Color c = Color.Lerp(outer, inner, Mathf.Clamp01(1f - d * 2.4f));
                    px[y * S + x] = new Color(c.r, c.g, c.b, a);
                }
            }
            _glowTex.SetPixels32(px);
            _glowTex.Apply(false, false);
            return _glowTex;
        }

        // ── GATLING WEAPON (ammo) ───────────────────────────────────────────────
        private static VisualElement WeaponPanel(GridWeapon gw, MachineUIs.SlotBuilder slot)
        {
            if (gw.ammo == null) gw.OnPlaced();
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("🔫 Gatling Weapon", "ARMED", T.AccentRed);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(T.AccentRed));

            p.Add(T.StatRow("💥", "Damage", $"{gw.damage:0}", T.AccentAmber));
            p.Add(T.StatRow("🎯", "Range", $"{gw.range:0} m", T.AccentCyan));
            p.Add(T.StatRow("⚡", "Power/Shot", PowerFormat.Watts(gw.powerPerShot), T.AccentGold));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Ammunition"));
            p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(gw.ammo), "Ammo"));
            var grid = T.SlotGrid(6);
            for (int i = 0; i < gw.ammo.Size; i++)
                grid.Add(slot(gw.ammo, i, gw.ammo.GetSlot(i), false, true));
            p.Add(grid);
            StarshipTheme.Frame(p, T.AccentRed);
            return p;
        }

        // ── SHIP REFINERY / CHEMICAL PLANT (fluid processors) ────────────────────
        private static VisualElement ProcessorPanel(string title,
            VoxelEngine.Crafting.ProcessingRecipe current, float progress01, float powerDraw,
            System.Collections.Generic.List<VoxelEngine.Crafting.ProcessingRecipe> recipes,
            GridEntity grid,
            VoxelEngine.Crafting.ProcessingRecipe selected,
            System.Action<VoxelEngine.Crafting.ProcessingRecipe> onSelect)
        {
            var p = T.MachinePanel();
            p.style.width = 460;
            bool running = current != null;
            var (hdr, _, _, _) = T.HeaderRow(title, running ? "PROCESSING" : "IDLE",
                running ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(running ? 2 : 1));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(powerDraw), T.AccentGold));
            if (running)
            {
                p.Add(T.StatRow("⚙", "Recipe", current.GetDisplayName(), T.AccentCyan));
                var (bar, _) = T.ProgressBar(progress01, T.AccentGreen, 8, true);
                p.Add(bar);
            }
            p.Add(T.Spacer(6));

            // Connected liquid tanks on this grid (where fluids are drawn from / pushed to).
            p.Add(GridUIHelpers.SectionTitle("Connected Liquid Tanks"));
            var tankRow = Row(); tankRow.style.flexWrap = Wrap.Wrap;
            int shown = 0;
            if (grid != null && GridLiquidNetwork.Instance != null)
            {
                foreach (var t in GridLiquidNetwork.Instance.GetTanks(grid))
                {
                    if (t == null) continue;
                    tankRow.Add(T.TankGauge(t.liquidType.DisplayName(), t.Fill01, t.liquidType.Color(),
                        $"{t.stored:0}/{t.capacity:0} L", 60, 90));
                    if (++shown >= 6) break;
                }
            }
            if (shown == 0) tankRow.Add(T.Muted("No liquid tanks on this grid. Build Liquid Tanks for fluid recipes."));
            p.Add(tankRow);
            p.Add(T.Spacer(6));

            // Recipe book — click to lock a recipe, or Auto to let it pick.
            p.Add(GridUIHelpers.SectionTitle("Recipes  (click to select · Auto by default)"));
            p.Add(RecipeButton("⟳  Auto (first available)", "", selected == null, current != null && selected == null,
                () => { onSelect(null); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }));
            if (recipes != null)
                foreach (var r in recipes)
                {
                    if (r == null) continue;
                    var captured = r;
                    p.Add(RecipeButton(r.GetDisplayName(), RecipeSummary(r), selected == r, current == r,
                        () => { onSelect(captured); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }));
                }
            IndustrialTheme.Frame(p);
            return p;
        }

        private static VisualElement RecipeButton(string name, string summary, bool selected, bool active, System.Action onClick)
        {
            var btn = new Button(onClick);
            btn.style.flexDirection = FlexDirection.Column;
            btn.style.alignItems = Align.FlexStart;
            btn.style.marginBottom = 2; btn.style.paddingTop = 4; btn.style.paddingBottom = 4; btn.style.paddingLeft = 8;
            btn.style.backgroundColor = new StyleColor(selected
                ? new Color(0.18f, 0.72f, 0.88f, 0.28f) : new Color(0.12f, 0.14f, 0.18f, 0.95f));
            var title = new Label((selected ? "◉ " : "○ ") + name);
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = new StyleColor(active ? T.AccentGreen : selected ? T.AccentCyan : new Color(0.85f,0.88f,0.92f));
            btn.Add(title);
            if (!string.IsNullOrEmpty(summary))
            {
                var sub = new Label(summary);
                sub.style.fontSize = 10; sub.style.color = new StyleColor(new Color(0.6f,0.64f,0.7f));
                btn.Add(sub);
            }
            return btn;
        }

        private static string RecipeSummary(VoxelEngine.Crafting.ProcessingRecipe r)
        {
            var ins = new System.Collections.Generic.List<string>();
            if (r.HasFluidInputs) foreach (var f in r.fluidInputs) ins.Add($"{f.litres:0}L {f.liquid.DisplayName()}");
            if (r.HasItemInputs)  foreach (var i in r.inputs) if (i.item != null) ins.Add($"{i.count} {i.item.displayName}");
            var outs = new System.Collections.Generic.List<string>();
            if (r.HasFluidOutputs) foreach (var f in r.fluidOutputs) outs.Add($"{f.litres:0}L {f.liquid.DisplayName()}");
            if (r.HasItemOutputs)  foreach (var o in r.outputs) if (o.item != null) outs.Add($"{o.count} {o.item.displayName}");
            return string.Join(" + ", ins) + "  →  " + string.Join(" + ", outs);
        }

        // ── PORTABLE REACTOR ──────────────────────────────────────────────────────
        private static VisualElement ReactorPanel(GridPortableReactor r, MachineUIs.SlotBuilder slot)
        {
            if (r.fuelC == null) r.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 420;
            var (hdr, _, _, _) = T.HeaderRow("☢ Portable Reactor",
                r.IsRunning ? "RUNNING" : "IDLE",
                r.IsRunning ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(r.IsRunning ? T.AccentGreen : T.AccentAmber));

            // Fuel-remaining vector.
            p.Add(StarshipTheme.VectorMeter("FUEL", r.FuelRemaining01, new Color(0.3f, 0.85f, 0.4f),
                $"{r.FuelRemaining01 * 100f:0}%"));
            p.Add(T.Spacer(6));

            p.Add(T.StatRow("🔌", "Power Out", PowerFormat.Watts(r.PowerOutput), T.AccentGreen));
            p.Add(T.StatRow("🧊", "Ice / pellet", $"{r.icePerPellet}", T.AccentCyan));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("LEU Fuel"));
            var fg = T.SlotGrid(r.fuelC.Size);
            for (int i = 0; i < r.fuelC.Size; i++) fg.Add(slot(r.fuelC, i, r.fuelC.GetSlot(i), false, true));
            p.Add(fg);

            p.Add(GridUIHelpers.SectionTitle("Ice Coolant"));
            var ig = T.SlotGrid(r.iceC.Size);
            for (int i = 0; i < r.iceC.Size; i++) ig.Add(slot(r.iceC, i, r.iceC.GetSlot(i), false, true));
            p.Add(ig);

            p.Add(GridUIHelpers.SectionTitle("Nuclear Waste"));
            var wg = T.SlotGrid(r.wasteC.Size);
            for (int i = 0; i < r.wasteC.Size; i++) wg.Add(slot(r.wasteC, i, r.wasteC.GetSlot(i), false, true));
            p.Add(wg);
            StarshipTheme.Frame(p, r.IsRunning ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        // ── SHIP ELECTRIC FURNACE ───────────────────────────────────────────────────
        private static VisualElement FurnacePanel(GridElectricFurnace f, MachineUIs.SlotBuilder slot)
        {
            if (f.inputC == null) f.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 420;
            var (hdr, _, _, _) = T.HeaderRow("🔥 Ship Electric Furnace",
                f.IsSmelting ? "SMELTING" : "IDLE", f.IsSmelting ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(f.IsSmelting ? 2 : 1));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(f.PowerDraw), T.AccentGold));
            if (f.IsSmelting) { var (bar,_) = T.ProgressBar(f.Progress01, T.AccentGreen, 8, true); p.Add(bar); }
            p.Add(T.Spacer(4));

            var apRow = Row();
            apRow.Add(T.SmallButton(f.autoPull ? "⤵ Auto-Pull: ON" : "⤵ Auto-Pull: OFF",
                () => { f.ToggleAutoPull(); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); },
                f.autoPull ? T.AccentGreen : T.BgSlot));
            p.Add(apRow);
            p.Add(T.Muted("Auto-smelts smeltable items from ship cargo into ingots."));

            p.Add(GridUIHelpers.SectionTitle("Input"));
            var ig = T.SlotGrid(f.inputC.Size);
            for (int i = 0; i < f.inputC.Size; i++) ig.Add(slot(f.inputC, i, f.inputC.GetSlot(i), false, true));
            p.Add(ig);
            p.Add(GridUIHelpers.SectionTitle("Output"));
            var og = T.SlotGrid(f.outputC.Size);
            for (int i = 0; i < f.outputC.Size; i++) og.Add(slot(f.outputC, i, f.outputC.GetSlot(i), false, true));
            p.Add(og);
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── MINING DRILL ────────────────────────────────────────────────────────────
        private static VisualElement DrillPanel(GridDrill d, MachineUIs.SlotBuilder slot)
        {
            if (d.buffer == null) d.OnPlaced();
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("⛏ Mining Drill",
                d.IsActive ? "MINING" : "IDLE", d.IsActive ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(d.IsActive ? 2 : 1));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(d.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("◎", "Radius", $"{d.drillRadius:0.#} m", T.AccentCyan));
            p.Add(T.Spacer(4));
            p.Add(GridUIHelpers.SectionTitle("Buffer (auto-pushed to cargo)"));
            var g = T.SlotGrid(d.buffer.Size);
            for (int i = 0; i < d.buffer.Size; i++) g.Add(slot(d.buffer, i, d.buffer.GetSlot(i), false, true));
            p.Add(g);
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── LANDING GEAR ───────────────────────────────────────────────────────────
        private static VisualElement LandingGearPanel(GridLandingGear lg)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("🦿 Landing Gear",
                lg.IsLocked ? "LOCKED" : "UNLOCKED",
                lg.IsLocked ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(lg.IsLocked ? 2 : 1));

            p.Add(T.StatRow("🔒", "Lock Strength", PowerFormat.Newtons(lg.lockStrength), T.AccentCyan));
            p.Add(T.Spacer(6));
            var row = Row();
            row.Add(T.SmallButton(lg.IsLocked ? "Unlock" : "Lock", () =>
            {
                lg.ToggleLock();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, lg.IsLocked ? T.AccentRed : T.AccentGreen));
            row.Add(T.SmallButton(lg.autoLock ? "Auto-Lock: ON" : "Auto-Lock: OFF", () =>
            {
                lg.autoLock = !lg.autoLock;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, lg.autoLock ? T.AccentTeal : (Color?)null));
            p.Add(row);
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── WHEEL HUB (13.0.0) ───────────────────────────────────────────────────
        private static VisualElement WheelPanel(GridWheel wheel)
        {
            var p = T.MachinePanel();
            bool fitted = wheel.HasTire;
            string status = !fitted ? "NO TIRE" : wheel.IsGrounded ? "GROUNDED" : "AIRBORNE";
            Color statusColor = !fitted ? T.AccentRed : wheel.IsGrounded ? T.AccentGreen : T.AccentAmber;

            var (hdr, _, _, _) = T.HeaderRow($"Wheel Hub {wheel.sizeClass.Label()}", status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(wheel.IsGrounded ? 2 : 1));

            // ── Fitted tire ─────────────────────────────────────────────
            p.Add(GridUIHelpers.SectionTitle("Tire"));
            if (fitted)
            {
                var tire = wheel.Tire;
                p.Add(T.StatRow("", "Fitted", $"{tire.sizeClass.Label()} · {tire.blockName}", T.TextPrimary));
                p.Add(T.StatRow("", "Tread", $"{tire.tread01 * 100f:0}%",
                    tire.tread01 > 0.5f ? T.AccentGreen : tire.tread01 > 0.2f ? T.AccentAmber : T.AccentRed));
                p.Add(T.StatRow("", "Grip", $"{tire.EffectiveLateral:0.00} lat · {tire.EffectiveDynamic:0.00} fwd", T.AccentCyan));
                p.Add(T.SmallButton("Eject Tire", () =>
                {
                    var inventory = Object.FindAnyObjectByType<VoxelEngine.Items.Inventory>();
                    GridWheelMount.Eject(wheel, inventory);
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                }, T.AccentAmber));
            }
            else
            {
                p.Add(T.StatRow("", "Fitted", "None — hub carries no load", T.AccentRed));
                p.Add(T.StatRow("", "Fitting", "Hold a tire and aim at this hub", T.TextSecondary));
            }

            // ── Contact patch ───────────────────────────────────────────
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Contact Patch"));
            p.Add(T.StatRow("", "Surface", wheel.SurfaceName, T.AccentCyan));
            p.Add(T.StatRow("", "Slip", $"{wheel.WheelSlip * 100f:0}%",
                wheel.WheelSlip > 0.5f ? T.AccentRed : wheel.WheelSlip > 0.2f ? T.AccentAmber : T.AccentGreen));
            p.Add(T.StatRow("", "Load", PowerFormat.Newtons(wheel.NormalLoad), T.TextPrimary));
            p.Add(T.StatRow("", "Compression", $"{wheel.SuspensionCompression01 * 100f:0}%", T.TextPrimary));

            // ── Drivetrain ──────────────────────────────────────────────
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Drivetrain"));
            p.Add(T.StatRow("", "Power Use", PowerFormat.Watts(wheel.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("", "Axle Torque", $"{wheel.motorTorque / 1000f:N0} kNm", T.AccentCyan));
            p.Add(T.StatRow("", "Drive Force", PowerFormat.Newtons(wheel.driveForce), T.AccentCyan));
            p.Add(T.StatRow("", "Steer Angle", $"{wheel.SteerAngleCurrent:0.0}°", T.TextPrimary));

            // ── Tuning ──────────────────────────────────────────────────
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Suspension Tuning"));
            p.Add(SliderRow("Strength", wheel.suspensionStrength, 0.05f, 1f,
                v => { wheel.suspensionStrength = v; }, "0%", "100%"));
            p.Add(SliderRow("Ride Height", wheel.restLength, 0.3f, 3.0f,
                v => { wheel.restLength = Mathf.Min(v, wheel.suspensionLength); }, "0.3m", "3.0m"));
            p.Add(SliderRow("Travel", wheel.suspensionLength, 0.5f, 3.5f,
                v => { wheel.suspensionLength = Mathf.Max(v, wheel.restLength); }, "0.5m", "3.5m"));
            p.Add(SliderRow("Steer", wheel.steerAngle, 0f, 45f,
                v => { wheel.steerAngle = v; }, "0°", "45°"));
            p.Add(SliderRow("Steer Rate", wheel.steerSpeed, 20f, 220f,
                v => { wheel.steerSpeed = v; }, "20°/s", "220°/s"));

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton(wheel.isSteerable ? "Steering: ON" : "Steering: OFF", () =>
            {
                wheel.isSteerable = !wheel.isSteerable;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, wheel.isSteerable ? T.AccentGreen : T.BgSlot));
            p.Add(T.SmallButton(wheel.mountSide == WheelMountSide.Right ? "Mount Side: RIGHT" : "Mount Side: LEFT", () =>
            {
                wheel.mountSide = wheel.mountSide == WheelMountSide.Right ? WheelMountSide.Left : WheelMountSide.Right;
                wheel.ApplySizeClass(wheel.sizeClass);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, T.BgSlot));

            IndustrialTheme.Frame(p);
            return p;
        }

        // ── WHEEL TIRE (13.0.0) ──────────────────────────────────────────────────
        private static VisualElement WheelTirePanel(GridWheelTire tire)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow($"Tire {tire.sizeClass.Label()}",
                tire.IsMounted ? "FITTED" : "LOOSE",
                tire.IsMounted ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(T.StatRow("", "Radius", $"{tire.Radius:0.00} m", T.AccentCyan));
            p.Add(T.StatRow("", "Width", $"{tire.Width:0.00} m", T.AccentCyan));
            p.Add(T.StatRow("", "Mass", $"{tire.BlockMass:N0} kg", T.TextPrimary));
            p.Add(T.StatRow("", "Tread", $"{tire.tread01 * 100f:0}%",
                tire.tread01 > 0.5f ? T.AccentGreen : tire.tread01 > 0.2f ? T.AccentAmber : T.AccentRed));
            p.Add(T.StatRow("", "Slip", $"{tire.Slip01 * 100f:0}%", T.TextPrimary));
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Rubber"));
            p.Add(T.StatRow("", "Static", $"{tire.EffectiveStatic:0.00}", T.TextPrimary));
            p.Add(T.StatRow("", "Dynamic", $"{tire.EffectiveDynamic:0.00}", T.TextPrimary));
            p.Add(T.StatRow("", "Lateral", $"{tire.EffectiveLateral:0.00}", T.TextPrimary));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static VisualElement SliderRow(string label, float value, float min, float max,
            System.Action<float> onChanged, string left, string right)
        {
            var box = new VisualElement();
            box.style.marginBottom = 6;
            var caption = new Label($"{label}: {value:0.##}");
            caption.style.color = new StyleColor(T.TextSecondary);
            caption.style.fontSize = 10;
            caption.style.unityFontStyleAndWeight = FontStyle.Bold;
            box.Add(caption);
            var slider = new Slider(min, max) { value = value };
            slider.RegisterValueChangedCallback(e =>
            {
                onChanged?.Invoke(e.newValue);
                caption.text = $"{label}: {e.newValue:0.##}";
            });
            box.Add(slider);
            var range = new Label($"{left}  —  {right}");
            range.style.fontSize = 9;
            range.style.color = new StyleColor(T.TextMuted);
            box.Add(range);
            return box;
        }

        // ── SOLAR PANEL ──────────────────────────────────────────────────────────
        private static VisualElement SolarPanel(GridSolarPanel sp)
        {
            float eff = sp.Efficiency01;
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("☀ Solar Panel",
                sp.CurrentOutput > 1f ? "GENERATING" : "IDLE",
                sp.CurrentOutput > 1f ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(sp.CurrentOutput > 1f ? T.AccentGreen : T.AccentAmber));

            p.Add(T.StatRow("🔌", "Output", PowerFormat.Watts(sp.CurrentOutput), T.AccentGreen));
            p.Add(T.StatRow("⚡", "Rated Max", PowerFormat.Watts(sp.maxOutput), T.AccentCyan));
            p.Add(T.StatRow("📈", "Efficiency", $"{eff * 100f:0}%",
                eff >= 0.66f ? T.AccentGreen : eff >= 0.33f ? T.AccentAmber : T.AccentRed));
            if (sp.LocalSmog01 > 0.01f)
                p.Add(T.StatRow("", "Smog Transmission", $"{sp.PollutionEfficiency01 * 100f:0}%",
                    sp.PollutionEfficiency01 >= 0.85f ? T.AccentGreen : T.AccentAmber));
            p.Add(T.Spacer(6));

            // Visual efficiency vector.
            Color effColor = eff >= 0.66f ? T.AccentGreen : eff >= 0.33f ? T.AccentAmber : T.AccentRed;
            p.Add(StarshipTheme.VectorMeter("EFFICIENCY", eff, effColor, $"{eff * 100f:0}%"));
            p.Add(T.Muted("Output scales with sun angle, shadowing, weather and local smog."));
            StarshipTheme.Frame(p, effColor);
            return p;
        }

        // ── HYDROGEN ENGINE ───────────────────────────────────────────────────────
        private static VisualElement HydrogenEnginePanel(GridHydrogenEngine he)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("Hydrogen Engine",
                he.IsRunning ? "RUNNING" : "IDLE",
                he.IsRunning ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(he.IsRunning ? T.AccentGreen : T.AccentAmber));
            p.Add(StarshipTheme.VectorMeter("H2 BUFFER", he.Fill01, T.AccentCyan,
                $"{he.internalHydrogen:0}/{he.internalTankCapacity:0} L"));
            p.Add(T.Spacer(6));
            p.Add(T.StatRow("", "Output", PowerFormat.Watts(he.PowerOutput), T.AccentGreen));
            p.Add(T.StatRow("", "Hydrogen Use", $"{he.hydrogenPerSecond:0.#} H2/s", T.AccentCyan));
            p.Add(T.Muted("Buffers hydrogen internally, then burns it into grid power. Feed it through gas pipes from H2/O2 generators and gas tanks."));
            StarshipTheme.Frame(p, he.IsRunning ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        // ── DOCKING PORT (inventory + I/O filter) ────────────────────────────────
        private static VisualElement DockingPortPanel(GridDockingPort dp, MachineUIs.SlotBuilder slot)
        {
            if (dp.container == null) dp.OnPlaced();
            var p = T.MachinePanel();
            p.style.width = 460;
            var (hdr, _, _, _) = T.HeaderRow("🔗 Docking Port",
                dp.IsDocked ? "DOCKED" : "FREE",
                dp.IsDocked ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(dp.IsDocked ? T.AccentGreen : T.AccentAmber));

            p.Add(T.StatRow("⚖", "Buffer Mass", MassFormat.Format(dp.ContentMass), T.AccentCyan));
            p.Add(T.StatRow("🔒", "Lock Strength", PowerFormat.Newtons(dp.lockStrength), T.AccentCyan));
            var dockRow = Row();
            dockRow.Add(T.SmallButton(dp.IsDocked ? "Undock" : "Dock", () =>
            {
                dp.ToggleDock();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, dp.IsDocked ? T.AccentRed : T.AccentGreen));
            dockRow.Add(T.SmallButton(dp.autoDock ? "Auto-Dock: ON" : "Auto-Dock: OFF", () =>
            {
                dp.autoDock = !dp.autoDock;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, dp.autoDock ? T.AccentTeal : (Color?)null));
            p.Add(dockRow);
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Buffer Inventory"));
            p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(dp.container)));
            var grid = T.SlotGrid(6);
            for (int i = 0; i < dp.container.Size; i++)
                grid.Add(slot(dp.container, i, dp.container.GetSlot(i), false, true));
            p.Add(grid);

            p.Add(T.Spacer(6));
            p.Add(T.Muted("Configure per-face Input / Output + item filters below."));
            StarshipTheme.Frame(p, dp.IsDocked ? T.AccentGreen : T.AccentAmber);
            // The port-config UI (direction + filters) is appended by GameUIController.
            return p;
        }

        // ── GRID SLIDING DOOR ────────────────────────────────────────────────────
        private static VisualElement SlidingDoorPanel(GridSlidingDoor door)
        {
            var p = T.MachinePanel();
            string state = !door.Enabled ? "OFF" : !door.HasPower ? "NO POWER" : door.IsOpen ? "OPEN" : "CLOSED";
            Color stateColor = !door.Enabled ? T.AccentDim : !door.HasPower ? T.AccentRed : door.IsOpen ? T.AccentGreen : T.AccentAmber;
            var (hdr, _, _, _) = T.HeaderRow("▣ " + door.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!door.Enabled || !door.HasPower ? 0 : door.IsOpen ? 2 : 1));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(door.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("⇆", "Slide", $"{door.slideDistance:0.##} m", T.AccentCyan));
            p.Add(T.StatRow("◎", "Motion Radius", $"{door.motionRadius:0.#} m", T.AccentAmber));
            p.Add(T.Spacer(6));

            var row = Row();
            row.Add(T.SmallButton(door.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                door.Enabled = !door.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, door.Enabled ? T.AccentRed : T.AccentGreen));
            row.Add(T.SmallButton(door.IsOpen ? "Close" : "Open", () =>
            {
                door.Toggle();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, door.IsOpen ? T.AccentAmber : T.AccentGreen));
            row.Add(T.SmallButton(door.motionActivated ? "Motion: ON" : "Motion: OFF", () =>
            {
                door.SetMotionActivated(!door.motionActivated);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, door.motionActivated ? T.AccentGreen : T.BgSlot));
            p.Add(row);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Door Tuning"));
            p.Add(SliderRow("Motion Radius", door.motionRadius, 1f, 20f, v => door.motionRadius = v, "1m", "20m"));
            p.Add(SliderRow("Hold Time", door.motionGraceSeconds, 0.25f, 10f, v => door.motionGraceSeconds = v, "0.25s", "10s"));
            p.Add(SliderRow("Slide Speed", door.slideSpeed, 1f, 20f, v => door.slideSpeed = v, "1", "20"));
            p.Add(T.Muted("Motion mode opens the door when a player is nearby and closes after the hold time."));
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── GRID LED STRIP ───────────────────────────────────────────────────────
        private static VisualElement LEDStripPanel(VoxelEngine.Simulation.LEDStrip strip, GridBlock block)
        {
            var p = T.MachinePanel();
            string name = block != null && !string.IsNullOrWhiteSpace(block.blockName) && block.blockName != "Armor Block"
                ? block.blockName
                : "Grid LED Strip";
            bool online = block == null || (block.Enabled && block.Grid != null && block.Grid.HasPower);
            string state = block != null && !block.Enabled ? "OFF" : online ? "ON" : "NO POWER";
            Color stateColor = block != null && !block.Enabled ? T.AccentDim : online ? T.AccentGreen : T.AccentRed;
            var (hdr, _, _, _) = T.HeaderRow("▰ " + name, state, stateColor);
            p.Add(hdr);
            p.Add(T.AccentDivider(strip.stripColor));
            p.Add(IndustrialTheme.Lamps((block != null && !block.Enabled) || !online ? 0 : 2));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(strip.wattsDraw), T.AccentGold));
            p.Add(T.StatRow("📏", "Length", $"{strip.stripLength:0.##} m", T.AccentCyan));
            p.Add(T.StatRow("🔆", "Brightness", $"{strip.brightness:0.##}", T.AccentAmber));
            p.Add(T.StatRow("◫", "Segments", strip.segmentCount.ToString(), T.TextSecondary));
            p.Add(T.Spacer(6));

            var toggleRow = Row();
            if (block != null)
            {
                toggleRow.Add(T.SmallButton(block.Enabled ? "Turn OFF" : "Turn ON", () =>
                {
                    block.Enabled = !block.Enabled;
                    strip.SetEnabled(block.Enabled);
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                }, block.Enabled ? T.AccentRed : T.AccentGreen));
            }
            toggleRow.Add(T.SmallButton("Static", () => { strip.SetMode(VoxelEngine.Simulation.LEDMode.Static); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, strip.mode == VoxelEngine.Simulation.LEDMode.Static ? T.AccentGreen : T.BgSlot));
            toggleRow.Add(T.SmallButton("Pulse", () => { strip.SetMode(VoxelEngine.Simulation.LEDMode.Pulse); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, strip.mode == VoxelEngine.Simulation.LEDMode.Pulse ? T.AccentCyan : T.BgSlot));
            toggleRow.Add(T.SmallButton("Blink", () => { strip.SetMode(VoxelEngine.Simulation.LEDMode.Blink); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, strip.mode == VoxelEngine.Simulation.LEDMode.Blink ? T.AccentAmber : T.BgSlot));
            toggleRow.Add(T.SmallButton("Chase", () => { strip.SetMode(VoxelEngine.Simulation.LEDMode.Chase); VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel(); }, strip.mode == VoxelEngine.Simulation.LEDMode.Chase ? T.AccentTeal : T.BgSlot));
            toggleRow.Add(T.SmallButton(strip.showSegments ? "Segments: ON" : "Clean Strip", () =>
            {
                strip.SetSegmented(!strip.showSegments);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, strip.showSegments ? T.AccentCyan : T.BgSlot));
            p.Add(toggleRow);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Strip Tuning"));
            p.Add(SliderRow("Brightness", strip.brightness, 0f, 5f, v => strip.brightness = v, "0", "5"));
            p.Add(SliderRow("Length", strip.stripLength, 0.25f, 10f, v => strip.SetLength(v), "0.25m", "10m"));
            p.Add(SliderRow("Segments", strip.segmentCount, 2f, 32f, v => { strip.segmentCount = Mathf.RoundToInt(v); strip.SetLength(strip.stripLength); }, "2", "32"));

            p.Add(GridUIHelpers.SectionTitle("Motion Activation"));
            var motionRow = Row();
            motionRow.Add(T.SmallButton(strip.motionActivated ? "Motion: ON" : "Motion: OFF", () =>
            {
                strip.SetMotionActivated(!strip.motionActivated);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, strip.motionActivated ? T.AccentGreen : T.BgSlot));
            motionRow.Add(T.SmallButton(strip.motionChaseOnActivation ? "Wake Chase: ON" : "Wake Chase: OFF", () =>
            {
                strip.motionChaseOnActivation = !strip.motionChaseOnActivation;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, strip.motionChaseOnActivation ? T.AccentCyan : T.BgSlot));
            motionRow.Add(T.Muted("Turns on when a player is nearby."));
            p.Add(motionRow);
            p.Add(SliderRow("Sensor Radius", strip.motionRadius, 1f, 20f, v => strip.motionRadius = v, "1m", "20m"));
            p.Add(SliderRow("Hold Time", strip.motionGraceSeconds, 0.25f, 10f, v => strip.motionGraceSeconds = v, "0.25s", "10s"));

            p.Add(GridUIHelpers.SectionTitle("Color"));
            var colorRow = Row();
            colorRow.style.flexWrap = Wrap.Wrap;
            AddLedColorButton(colorRow, strip, "Cyan", T.AccentCyan);
            AddLedColorButton(colorRow, strip, "Blue", new Color(0.25f, 0.48f, 1f));
            AddLedColorButton(colorRow, strip, "Green", T.AccentGreen);
            AddLedColorButton(colorRow, strip, "Amber", T.AccentAmber);
            AddLedColorButton(colorRow, strip, "Red", T.AccentRed);
            AddLedColorButton(colorRow, strip, "White", Color.white);
            AddLedColorButton(colorRow, strip, "Violet", new Color(0.72f, 0.42f, 0.95f));
            p.Add(colorRow);

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Length changes are live now; corner-to-corner placement will use this same runtime length foundation in the next build-tool pass."));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static void AddLedColorButton(VisualElement row, VoxelEngine.Simulation.LEDStrip strip, string label, Color color)
        {
            var btn = T.SmallButton(label, () =>
            {
                strip.SetColor(color);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, color);
            btn.style.marginRight = 4;
            btn.style.marginBottom = 4;
            row.Add(btn);
        }

        // ── GRID SPOTLIGHT / LIGHT ───────────────────────────────────────────────
        private static VisualElement GridLightPanel(VoxelEngine.Simulation.GridLightBlock light)
        {
            var p = T.MachinePanel();
            string state = !light.Enabled ? "OFF" : light.IsOnline ? "ON" : "NO POWER";
            Color stateColor = !light.Enabled ? T.AccentDim : light.IsOnline ? T.AccentGreen : T.AccentRed;
            var (hdr, _, _, _) = T.HeaderRow("💡 " + light.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(T.AccentDivider(light.lightColor));
            p.Add(IndustrialTheme.Lamps(!light.Enabled || !light.IsOnline ? 0 : 2));

            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(light.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("📏", "Range", $"{light.range:0.#} m", T.AccentCyan));
            p.Add(T.StatRow("🔆", "Intensity", $"{light.intensity:0.#}", T.AccentAmber));
            p.Add(T.StatRow("◰", "Cone", $"{light.spotAngle:0}°", T.TextSecondary));
            p.Add(T.Spacer(6));

            var toggleRow = Row();
            toggleRow.Add(T.SmallButton(light.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                light.Enabled = !light.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, light.Enabled ? T.AccentRed : T.AccentGreen));
            toggleRow.Add(T.SmallButton("Reset Defaults", () =>
            {
                light.SetColor(Color.white);
                light.SetIntensity(light.EffectiveGridSize == VoxelEngine.GridSystem.GridSize.Large ? 9.5f : 4.8f);
                light.SetRange(light.EffectiveGridSize == VoxelEngine.GridSystem.GridSize.Large ? 78f : 34f);
                light.spotAngle = 42f;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, T.BgSlot));
            p.Add(toggleRow);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Beam Tuning"));
            p.Add(SliderRow("Intensity", light.intensity, 0f, 15f, v => light.SetIntensity(v), "0", "15"));
            p.Add(SliderRow("Range", light.range, 2f, 120f, v => light.SetRange(v), "2m", "120m"));
            p.Add(SliderRow("Cone", light.spotAngle, 10f, 120f, v => light.spotAngle = v, "10°", "120°"));

            p.Add(GridUIHelpers.SectionTitle("Motion Activation"));
            var motionRow = Row();
            motionRow.Add(T.SmallButton(light.motionActivated ? "Motion: ON" : "Motion: OFF", () =>
            {
                light.SetMotionActivated(!light.motionActivated);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, light.motionActivated ? T.AccentGreen : T.BgSlot));
            motionRow.Add(T.Muted("Turns on when a player is nearby."));
            p.Add(motionRow);
            p.Add(SliderRow("Sensor Radius", light.motionRadius, 1f, 30f, v => light.motionRadius = v, "1m", "30m"));
            p.Add(SliderRow("Hold Time", light.motionGraceSeconds, 0.25f, 10f, v => light.motionGraceSeconds = v, "0.25s", "10s"));

            p.Add(GridUIHelpers.SectionTitle("Color"));
            var colorRow = Row();
            colorRow.style.flexWrap = Wrap.Wrap;
            AddColorButton(colorRow, light, "White", Color.white);
            AddColorButton(colorRow, light, "Warm", new Color(1f, 0.82f, 0.55f));
            AddColorButton(colorRow, light, "Cyan", T.AccentCyan);
            AddColorButton(colorRow, light, "Blue", new Color(0.25f, 0.48f, 1f));
            AddColorButton(colorRow, light, "Green", T.AccentGreen);
            AddColorButton(colorRow, light, "Amber", T.AccentAmber);
            AddColorButton(colorRow, light, "Red", T.AccentRed);
            p.Add(colorRow);

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Right-click a spotlight to open this config. Settings apply live to all beams in dual-output lights."));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static void AddColorButton(VisualElement row, VoxelEngine.Simulation.GridLightBlock light, string label, Color color)
        {
            var btn = T.SmallButton(label, () =>
            {
                light.SetColor(color);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, color);
            btn.style.marginRight = 4;
            btn.style.marginBottom = 4;
            row.Add(btn);
        }

        // ── FALLBACK ────────────────────────────────────────────────────────────
        // ── BEACON ──────────────────────────────────────────────────────────
        private static VisualElement BeaconPanel(GridBeacon bc)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow($"📡 {bc.BeaconName}", bc.IsActive ? "● ACTIVE" : "○ OFF",
                bc.IsActive ? T.AccentCyan : T.AccentDim);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(bc.IsActive ? T.AccentCyan : T.AccentDim));
            p.Add(T.StatRow("💡", "Power Use", PowerFormat.Watts(bc.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("📊", "Beam Height", $"{bc.beamHeight:0} m", T.AccentCyan));
            p.Add(T.StatRow("🔄", "Rotation", $"{bc.rotationSpeed:0}°/s", T.AccentTeal));
            p.Add(T.Spacer(6));
            p.Add(T.SmallButton(bc.IsActive ? "Turn OFF" : "Turn ON", () =>
            {
                bc.Enabled = !bc.Enabled;
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(bc);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, bc.Enabled ? T.AccentRed : T.AccentGreen));
            p.Add(T.Spacer(8));

            // Identity & sharing (14.30.0, milestone 10): name, marker range,
            // and who may see it. Edits ride the per-block state seam - the
            // interaction notify is what lets a guest's change reach the host.
            p.Add(VoxelEngine.UI.BeaconIdentityPanel.Build(bc, () =>
            {
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(bc);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }));

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Projects a visible light beam and an on-screen marker for everyone the sharing rule allows. Powered beacons also paint on the orbital map and offer a warp rendezvous."));
            StarshipTheme.Frame(p, bc.IsActive ? T.AccentCyan : T.AccentDim);
            return p;
        }

        // ── ORE DETECTOR ───────────────────────────────────────────────────
        private static VisualElement OreDetectorPanel(GridOreDetector od)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow("🔍 Ore Detector", od.IsScanning ? "● SCANNING" : "○ OFFLINE",
                od.IsScanning ? T.AccentGreen : T.AccentDim);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(od.IsScanning ? T.AccentGreen : T.AccentDim));
            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(od.PowerDraw), T.AccentGold));
            p.Add(T.StatRow("📏", "Scan Radius", $"{od.scanRadius:0} blocks", T.AccentCyan));
            p.Add(T.StatRow("⬇", "Scan Depth", $"{od.maxScanDepth:0} blocks", T.AccentTeal));
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle($"Detected Deposits ({od.DetectedOres.Count})"));
            if (od.DetectedOres.Count == 0)
            {
                p.Add(T.Muted("No ore deposits detected within range."));
            }
            else
            {
                foreach (var ore in od.DetectedOres)
                {
                    var color = GridOreDetector.OreDisplayColor(ore.material);
                    p.Add(T.StatRow("◈", GridOreDetector.OreDisplayName(ore.material),
                        $"{ore.count} blocks @ {ore.depth:0}m deep", color));
                }
            }
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Scans the terrain below for ore deposits. Updates every 2 seconds."));
            StarshipTheme.Frame(p, od.IsScanning ? T.AccentGreen : T.AccentDim);
            return p;
        }

        // ── CRYOBED ───────────────────────────────────────────────────────
        private static VisualElement CryobedPanel(GridCryobed cryo)
        {
            var p = T.MachinePanel();
            var online = cryo.IsAvailableForRespawn;
            var (hdr, _, _, _) = T.HeaderRow($"❄ {cryo.blockName}", cryo.AvailabilityText,
                online ? T.AccentGreen : T.AccentAmber);
            p.Add(hdr);
            p.Add(StarshipTheme.HullDivider(new Color(0.45f, 0.85f, 1f)));
            p.Add(T.StatRow("⚡", "Power", cryo.PowerEstimateText, T.AccentGold));
            p.Add(T.StatRow("◉", "Oxygen", cryo.OxygenEstimateText, T.AccentCyan));
            string ownerSummary = cryo.claimedByLocalPlayer
                ? "Owned by you"
                : !string.IsNullOrEmpty(cryo.ResolvedOwnerId)
                    ? "Owned by " + VoxelEngine.Networking.SharedOwnership.FormatOwnerDisplay(cryo.ResolvedOwnerId)
                    : "Unclaimed";
            p.Add(T.StatRow("⌂", "Ownership", ownerSummary, T.AccentTeal));
            p.Add(T.Spacer(6));

            // Themed + focus-guarded (14.32.0): the plain TextField rendered its
            // label black on the dark panel and the 4 Hz live rebuild recreated
            // the field mid-word - the same bug the beacon name box had.
            var nameField = VoxelEngine.UI.UITheme.NameField("Name", cryo.blockName);
            nameField.RegisterValueChangedCallback(evt =>
            {
                cryo.blockName = string.IsNullOrWhiteSpace(evt.newValue) ? "Grid Cryobed" : evt.newValue.Trim();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            });
            p.Add(nameField);
            p.Add(T.Spacer(6));

            var row = Row(); row.style.flexWrap = Wrap.Wrap;
            row.Add(T.SmallButton(cryo.claimedByLocalPlayer ? "Claimed" : "Claim", () =>
            {
                cryo.ClaimAsSpawn();
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, online ? T.AccentCyan : T.BgSlot));
            row.Add(T.SmallButton("Remove", () =>
            {
                cryo.claimedByLocalPlayer = false;
                cryo.ownerId = "";
                var session = VoxelEngine.Menu.WorldSession.Instance;
                if (session != null && session.hasBedSpawn && (session.bedSpawnPoint - cryo.SpawnPoint).sqrMagnitude < 1.5f)
                {
                    session.hasBedSpawn = false;
                    session.bedSpawnIsOrdinaryBed = false;
                    session.SaveSpawnSidecar();
                }
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, T.AccentAmber));
            row.Add(T.SmallButton("Transfer", () =>
            {
                if (cryo.TransferToTeammate())
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, T.AccentCyan));
            p.Add(row);
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Gas pipes can install a variable oxygen port on the hull. Pump oxygen from H2/O2 generators into the cryobed for offline reserve."));
            StarshipTheme.Frame(p, online ? T.AccentGreen : T.AccentAmber);
            return p;
        }

        // ── BIOFARM (11.5) ─────────────────────────────────────────────────────
        private static VisualElement BiofarmPanel(GridBiofarm farm, MachineUIs.SlotBuilder slot)
        {
            if (farm.biomassInput == null) farm.OnPlaced();
            var p = T.MachinePanel();
            Color sc = farm.Status == "Producing" ? T.AccentGreen :
                       farm.Status == "No Power" ? T.AccentRed : T.AccentAmber;
            var (hdr, _, _, _) = T.HeaderRow($"🌿 {farm.blockName}", farm.Status.ToUpperInvariant(), sc);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(farm.Status == "Producing" ? 2 : farm.Status == "No Power" ? 0 : 1));

            var gaugeRow = Row();
            gaugeRow.style.justifyContent = Justify.SpaceAround;
            gaugeRow.Add(T.TankGauge("Water", farm.WaterFill01, new Color(0.25f,0.55f,0.95f), $"{farm.waterStored:0}/{farm.waterCapacity:0} L", 60, 100));
            gaugeRow.Add(T.TankGauge("O₂", farm.O2Fill01, new Color(0.35f,0.85f,0.55f), $"{farm.o2Stored:0}/{farm.o2Capacity:0} L", 60, 100));
            p.Add(gaugeRow);
            p.Add(T.Spacer(6));

            p.Add(T.StatRow("⚡", "Power Draw", PowerFormat.Watts(farm.powerDraw), farm.IsProducing ? T.AccentGreen : T.TextMuted));
            p.Add(T.StatRow("💧", "Water Use", $"{farm.waterConsumptionLps:0.00} L/s", T.AccentCyan));
            p.Add(T.StatRow("🌬", "O₂ Rate", $"{farm.oxygenPerSecond:0.00} L/s", new Color(0.35f,0.85f,0.55f)));
            p.Add(T.StatRow("⏳", "Fuel Time", farm.BiomassTimeRemaining > 0 ? $"{farm.BiomassTimeRemaining:0}s" : "Empty", T.AccentAmber));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Biomass Input (auto-pulled from cargo)"));
            if (farm.biomassInput != null)
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(farm.biomassInput), "Biomass"));
            var grid = T.SlotGrid(farm.biomassInput != null ? farm.biomassInput.Size : 4);
            if (farm.biomassInput != null)
                for (int i = 0; i < farm.biomassInput.Size; i++)
                    grid.Add(slot(farm.biomassInput, i, farm.biomassInput.GetSlot(i), false, true));
            p.Add(grid);
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Passive O₂: needs grid power + water tanks + biomass (wheat/corn/seeds). Slower than electrolyser but renewable and ideal for ships & cryobeds."));
            IndustrialTheme.Frame(p);
            return p;
        }

        /// <summary>
        /// 18.5.0-dev / 18.8.0-dev: live-updating panel for grid farm plots (Vertical Farm
        /// Plot, Large Farm Plot Box, and Grid Seed Planter). Mirrors PlantBoxPanel (18.7.1 /
        /// 18.7.3) with in-place 10 Hz readouts, Water and Growth/Timber bars, Self Re-seeding
        /// and Auto Output toggles, Harvest into Bin and Clear Lost Crops actions, per-cell
        /// 1-slot seed inputs (or whole-bed tree lock notice), and thermal/compartment rows.
        /// </summary>
        private static VisualElement GridFarmPlotPanel(GridFarmPlotBase plot, MachineUIs.SlotBuilder slot)
        {
            plot.EnsureState();

            var p = T.MachinePanel();
            Color statusColor = GridFarmStatusColor(plot);
            var (hdr, _, statusPill, statusLabel) = T.HeaderRow($"🌿 {plot.blockName}", plot.Status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            bool producing = plot.Enabled && (plot.Grid == null || plot.Grid.HasPower) && plot.PlantedCount > 0 && plot.HasAir && plot.HasWater;
            p.Add(IndustrialTheme.Lamps(producing ? 2 : plot.Status == "NO POWER" ? 0 : 1));

            // Two thin bars: Water and Growth/Timber.
            var (waterBar, waterFill, waterVal) = GridFarmLevelBar(
                "Water", plot.Water01, new Color(0.28f, 0.62f, 0.95f),
                $"{plot.waterStored:0.0} / {plot.waterCapacity:0} L");
            p.Add(waterBar);

            string growthTitle = plot.TreeBed ? "Timber" : "Growth";
            Color growthTint = plot.TreeBed ? new Color(0.56f, 0.42f, 0.24f) : T.AccentGreen;
            var (growthBar, growthFill, growthVal) = GridFarmLevelBar(
                growthTitle, plot.Growth01, growthTint,
                $"{plot.Growth01 * 100f:0}% · {plot.ReadyCount} ready");
            p.Add(growthBar);
            p.Add(T.Spacer(6));

            // Compact live stat card.
            var card = T.Card();
            int cellCount = plot.cells != null ? plot.cells.Length : 9;
            var cropRow = T.StatRow("🌱", "Crop", plot.CropName,
                plot.PlantedCount > 0 ? T.TextPrimary : T.TextMuted);
            var readyRow = T.StatRow("🌾", "Ready",
                plot.TreeBed
                    ? (plot.ReadyCount > 0 ? "Timber ready" : "Growing")
                    : $"{plot.ReadyCount} / {cellCount}" + (plot.DeadCount > 0 ? $" · {plot.DeadCount} withered" : ""),
                plot.ReadyCount > 0 ? T.AccentGreen : (plot.DeadCount > 0 ? T.AccentRed : T.TextSecondary));
            var powerRow = T.StatRow("⚡", "Power", PowerFormat.Watts(plot.PowerDraw),
                producing ? T.AccentGreen : T.TextMuted);
            var supplyRow = T.StatRow("💧", "Water Supply",
                plot.HasWaterSupply ? "Piped" : plot.HasWater ? "Tanked" : "Dry - connect pipe or canister",
                plot.HasWaterSupply || plot.HasWater ? T.AccentGreen : T.AccentAmber);
            var airRow = T.StatRow("🌬", "Air",
                plot.HasAir ? "Breathable" : "None - crops paused",
                plot.HasAir ? T.AccentGreen : T.AccentRed);
            var reseedRow = T.StatRow("♻", "Self Re-seeding",
                plot.replantAfterHarvest ? "Keeps 1 seed per harvest" : "Off",
                plot.replantAfterHarvest ? T.AccentGreen : T.TextMuted);

            card.Add(cropRow);
            card.Add(readyRow);
            card.Add(powerRow);
            card.Add(supplyRow);
            card.Add(airRow);
            card.Add(reseedRow);
            p.Add(card);
            p.Add(T.Spacer(6));

            var cropValue   = StatRowValue(cropRow);
            var readyValue  = StatRowValue(readyRow);
            var powerValue  = StatRowValue(powerRow);
            var supplyValue = StatRowValue(supplyRow);
            var airValue    = StatRowValue(airRow);
            var reseedValue = StatRowValue(reseedRow);

            // Toggle row: Self Re-seeding + Auto Output.
            var switches = Row();
            var reseedBtn = T.SmallButton(
                plot.replantAfterHarvest ? "♻  Self Re-seeding: ON" : "♻  Self Re-seeding: OFF",
                () =>
                {
                    plot.replantAfterHarvest = !plot.replantAfterHarvest;
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                plot.replantAfterHarvest ? T.AccentGreen : T.TextMuted);
            reseedBtn.style.flexGrow = 1;
            reseedBtn.style.marginRight = 6;
            switches.Add(reseedBtn);

            var autoBtn = T.SmallButton(
                plot.automatic ? "📦  Auto Output: ON" : "📦  Auto Output: OFF",
                () =>
                {
                    plot.automatic = !plot.automatic;
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                plot.automatic ? T.AccentCyan : T.TextMuted);
            autoBtn.style.flexGrow = 1;
            switches.Add(autoBtn);
            p.Add(switches);
            p.Add(T.Spacer(4));

            // Action row: Harvest into Bin + Clear Lost Crops (always present so layout never jumps).
            var actions = Row();
            var harvestBtn = T.SmallButton(
                "🌾  Harvest into Bin",
                () =>
                {
                    plot.HarvestAllToOutput();
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                plot.ReadyCount > 0 ? T.AccentGreen : T.TextMuted);
            harvestBtn.style.flexGrow = 1;
            harvestBtn.style.marginRight = 6;
            actions.Add(harvestBtn);

            var clearBtn = T.SmallButton(
                "☠  Clear Lost Crops",
                () =>
                {
                    plot.ClearDead();
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                plot.DeadCount > 0 ? T.AccentRed : T.TextMuted);
            clearBtn.style.flexGrow = 1;
            actions.Add(clearBtn);
            p.Add(actions);
            p.Add(T.Spacer(6));

            bool builtForTree = plot.TreeBed;
            var cellNameLabels = new Label[cellCount];
            var cellPctLabels  = new Label[cellCount];

            if (builtForTree)
            {
                p.Add(GridUIHelpers.SectionTitle("Tree Bed"));
                var treeCard = T.Card();
                int standingIdx = Mathf.Clamp(plot.treeCell, 0, Mathf.Max(0, cellCount - 1));
                var treeRow = T.StatRow("🌲",
                    $"Standing in Cell #{standingIdx + 1} - every other cell locked",
                    $"{plot.TreeGrowth01 * 100f:0}%",
                    plot.ReadyCount > 0 ? T.AccentGreen : T.AccentCyan);
                treeCard.Add(treeRow);
                p.Add(treeCard);
                p.Add(T.Muted("A standing tree claims the whole bed. Harvest the timber (or wait for Auto Output) to free the other cells."));
                p.Add(T.Spacer(6));
            }
            else
            {
                p.Add(GridUIHelpers.SectionTitle(cellCount == 1
                    ? "Planter Cell - drop a seed into the cell"
                    : "Cells - drop a seed into any cell"));
                var grid = new VisualElement();
                grid.style.flexDirection = FlexDirection.Column;
                int rows = Mathf.CeilToInt(cellCount / 3f);
                for (int r = 0; r < rows; r++)
                {
                    var row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.justifyContent = Justify.SpaceBetween;
                    row.style.marginBottom = 4;
                    for (int c = 0; c < 3; c++)
                    {
                        int idx = r * 3 + c;
                        if (idx >= cellCount) break;
                        var chip = BuildGridFarmCellChip(plot, idx, slot, out var nameLbl, out var pctLbl);
                        if (c < 2 && idx + 1 < cellCount) chip.style.marginRight = 4;
                        cellNameLabels[idx] = nameLbl;
                        cellPctLabels[idx]  = pctLbl;
                        row.Add(chip);
                    }
                    grid.Add(row);
                }
                p.Add(grid);
                p.Add(T.Spacer(6));
            }

            p.Add(GridUIHelpers.SectionTitle("Seeds (planted automatically)"));
            if (plot.seedInput != null)
            {
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(plot.seedInput), "Seeds"));
                var seedGrid = T.SlotGrid(plot.seedInput.Size);
                for (int i = 0; i < plot.seedInput.Size; i++)
                    seedGrid.Add(slot(plot.seedInput, i, plot.seedInput.GetSlot(i), false, true));
                p.Add(seedGrid);
            }
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Harvest (also pushed to connected cargo)"));
            if (plot.harvestOutput != null)
            {
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(plot.harvestOutput), "Harvest"));
                var outGrid = T.SlotGrid(plot.harvestOutput.Size);
                for (int i = 0; i < plot.harvestOutput.Size; i++)
                    outGrid.Add(slot(plot.harvestOutput, i, plot.harvestOutput.GetSlot(i), false, true));
                p.Add(outGrid);
            }
            p.Add(T.Spacer(6));

            AddThermalRow(p, plot);
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Drop seeds into a specific cell or into the seed bin below. Water draws from a connected grid liquid tank (or a hand canister). Oxygen comes from a sealed breathable room or a breathable world."));

            void RefreshLiveValues()
            {
                if (plot == null) return;
                if (plot.TreeBed != builtForTree)
                {
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                    return;
                }

                Color sc = GridFarmStatusColor(plot);
                if (statusLabel != null)
                {
                    statusLabel.text = plot.Status;
                    statusLabel.style.color = new StyleColor(sc);
                }
                if (statusPill != null)
                {
                    statusPill.style.backgroundColor = new StyleColor(new Color(sc.r, sc.g, sc.b, 0.22f));
                    T.Border(statusPill, 1f, new Color(sc.r, sc.g, sc.b, 0.55f));
                }

                if (waterFill != null)
                    waterFill.style.width = new StyleLength(new Length(Mathf.Clamp01(plot.Water01) * 100f, LengthUnit.Percent));
                if (waterVal != null)
                    waterVal.text = $"{plot.waterStored:0.0} / {plot.waterCapacity:0} L";

                if (growthFill != null)
                    growthFill.style.width = new StyleLength(new Length(Mathf.Clamp01(plot.Growth01) * 100f, LengthUnit.Percent));
                if (growthVal != null)
                    growthVal.text = $"{plot.Growth01 * 100f:0}% · {plot.ReadyCount} ready";

                if (cropValue != null)
                {
                    cropValue.text = plot.CropName;
                    cropValue.style.color = new StyleColor(plot.PlantedCount > 0 ? T.TextPrimary : T.TextMuted);
                }
                if (readyValue != null)
                {
                    int total = plot.cells != null ? plot.cells.Length : cellCount;
                    readyValue.text = plot.TreeBed
                        ? (plot.ReadyCount > 0 ? "Timber ready" : "Growing")
                        : $"{plot.ReadyCount} / {total}" + (plot.DeadCount > 0 ? $" · {plot.DeadCount} withered" : "");
                    readyValue.style.color = new StyleColor(plot.ReadyCount > 0
                        ? T.AccentGreen
                        : (plot.DeadCount > 0 ? T.AccentRed : T.TextSecondary));
                }
                if (powerValue != null)
                {
                    bool prod = plot.Enabled && (plot.Grid == null || plot.Grid.HasPower) && plot.PlantedCount > 0 && plot.HasAir && plot.HasWater;
                    powerValue.text = PowerFormat.Watts(plot.PowerDraw);
                    powerValue.style.color = new StyleColor(prod ? T.AccentGreen : T.TextMuted);
                }
                if (supplyValue != null)
                {
                    supplyValue.text = plot.HasWaterSupply ? "Piped" : plot.HasWater ? "Tanked" : "Dry - connect pipe or canister";
                    supplyValue.style.color = new StyleColor(plot.HasWaterSupply || plot.HasWater ? T.AccentGreen : T.AccentAmber);
                }
                if (airValue != null)
                {
                    airValue.text = plot.HasAir ? "Breathable" : "None - crops paused";
                    airValue.style.color = new StyleColor(plot.HasAir ? T.AccentGreen : T.AccentRed);
                }
                if (reseedValue != null)
                {
                    reseedValue.text = plot.replantAfterHarvest ? "Keeps 1 seed per harvest" : "Off";
                    reseedValue.style.color = new StyleColor(plot.replantAfterHarvest ? T.AccentGreen : T.TextMuted);
                }

                if (!builtForTree && plot.cells != null)
                {
                    int n = Mathf.Min(cellCount, plot.cells.Length);
                    for (int i = 0; i < n; i++)
                    {
                        var cell = plot.cells[i];
                        bool locked = plot.IsCellLocked(i);
                        string cname = locked ? "Locked (tree)"
                            : cell == null ? "-"
                            : cell.dead ? "Withered"
                            : cell.tree ? "Timber"
                            : cell.crop != null ? cell.crop.cropName
                            : "Empty";
                        float g = cell != null ? Mathf.Clamp01(cell.growth) : 0f;
                        string pct = !locked && cell != null && (cell.crop != null || cell.tree) ? $"{g * 100f:0}%" : "-";
                        Color tint = locked || cell == null || (cell.crop == null && !cell.tree) ? T.TextMuted
                            : cell.dead ? T.AccentRed
                            : g >= 0.999f ? T.AccentGreen
                            : T.AccentCyan;

                        if (cellNameLabels[i] != null)
                        {
                            cellNameLabels[i].text = cname;
                            cellNameLabels[i].style.color = new StyleColor(tint);
                        }
                        if (cellPctLabels[i] != null)
                        {
                            cellPctLabels[i].text = pct;
                            cellPctLabels[i].style.color = new StyleColor(tint);
                        }
                    }
                }
            }

            RefreshLiveValues();
            p.schedule.Execute(RefreshLiveValues).Every(100);
            IndustrialTheme.Frame(p);
            return p;
        }

        private static Color GridFarmStatusColor(GridFarmPlotBase plot)
        {
            if (plot == null || !plot.Enabled) return T.TextMuted;
            string s = plot.Status;
            if (s == "READY" || s == "TIMBER READY" || s.StartsWith("READY") || s.EndsWith("RIPE)")) return T.AccentGreen;
            if (s == "NO POWER" || s == "WITHERED" || s == "LOST CROP") return T.AccentRed;
            if (s == "DRY" || s == "NO O2") return T.AccentAmber;
            if (s == "GROWING" || s == "TIMBER") return T.AccentCyan;
            return T.TextMuted;
        }

        private static VisualElement BuildGridFarmCellChip(
            GridFarmPlotBase plot, int idx, MachineUIs.SlotBuilder slot,
            out Label nameLbl, out Label pctLbl)
        {
            var cell = plot.cells != null && idx < plot.cells.Length ? plot.cells[idx] : null;
            bool locked = plot.IsCellLocked(idx);
            string name = locked ? "Locked (tree)"
                : cell == null ? "-"
                : cell.dead ? "Withered"
                : cell.tree ? "Timber"
                : cell.crop != null ? cell.crop.cropName
                : "Empty";
            float growth = cell != null ? Mathf.Clamp01(cell.growth) : 0f;
            Color tint = locked || cell == null || (cell.crop == null && !cell.tree) ? T.TextMuted
                : cell.dead ? T.AccentRed
                : growth >= 0.999f ? T.AccentGreen
                : T.AccentCyan;

            var chip = new VisualElement();
            chip.style.flexGrow = 1;
            chip.style.flexBasis = new Length(31, LengthUnit.Percent);
            chip.style.paddingLeft = 6;
            chip.style.paddingRight = 6;
            chip.style.paddingTop = 4;
            chip.style.paddingBottom = 4;
            chip.style.backgroundColor = new StyleColor(new Color(0.11f, 0.13f, 0.17f, 0.92f));
            T.Radius(chip, 5);
            T.Border(chip, 1f, new Color(tint.r, tint.g, tint.b, 0.45f));

            var top = new VisualElement();
            top.style.flexDirection = FlexDirection.Row;
            top.style.justifyContent = Justify.SpaceBetween;
            var num = new Label("#" + (idx + 1));
            num.style.fontSize = 10;
            num.style.color = new StyleColor(T.TextMuted);
            pctLbl = new Label(!locked && cell != null && (cell.crop != null || cell.tree) ? $"{growth * 100f:0}%" : "-");
            pctLbl.style.fontSize = 10;
            pctLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            pctLbl.style.color = new StyleColor(tint);
            top.Add(num);
            top.Add(pctLbl);
            chip.Add(top);

            nameLbl = new Label(name);
            nameLbl.style.fontSize = 11;
            nameLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            nameLbl.style.color = new StyleColor(tint);
            nameLbl.style.marginTop = 1;
            nameLbl.style.marginBottom = 3;
            chip.Add(nameLbl);

            if (locked)
            {
                var lockNote = new Label("LOCKED");
                lockNote.style.fontSize = 9;
                lockNote.style.unityFontStyleAndWeight = FontStyle.Bold;
                lockNote.style.color = new StyleColor(T.TextMuted);
                chip.Add(lockNote);
            }
            else if (slot != null)
            {
                var bin = plot.CellInput(idx);
                if (bin != null)
                {
                    var slotRow = new VisualElement();
                    slotRow.style.flexDirection = FlexDirection.Row;
                    slotRow.style.justifyContent = Justify.Center;
                    slotRow.Add(slot(bin, 0, bin.GetSlot(0), false, true));
                    chip.Add(slotRow);
                }
            }
            return chip;
        }

        /// <summary>
        /// 18.8.0-dev: live-updating panel for the Grid Automatic Tree Farm.
        /// </summary>
        private static VisualElement GridAutoTreeFarmPanel(GridAutoTreeFarm farm, MachineUIs.SlotBuilder slot)
        {
            farm.EnsureContainers();

            var p = T.MachinePanel();
            Color statusColor = GridTreeFarmStatusColor(farm);
            var (hdr, _, statusPill, statusLabel) = T.HeaderRow($"🌲 {farm.blockName}", farm.Status, statusColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            bool producing = farm.Enabled && (farm.Grid == null || farm.Grid.HasPower) && farm.HasTree && farm.HasAir && farm.HasWater && !farm.IsReady;
            p.Add(IndustrialTheme.Lamps(producing ? 2 : farm.Status == "NO POWER" ? 0 : 1));

            var (waterBar, waterFill, waterVal) = GridFarmLevelBar(
                "Water", farm.Water01, new Color(0.28f, 0.62f, 0.95f),
                $"{farm.waterStored:0.0} / {farm.waterCapacity:0} L");
            p.Add(waterBar);

            var (timberBar, timberFill, timberVal) = GridFarmLevelBar(
                "Timber", farm.Growth01, new Color(0.42f, 0.78f, 0.36f),
                $"{farm.Growth01 * 100f:0}% · {farm.StageLabel}");
            p.Add(timberBar);
            p.Add(T.Spacer(6));

            var card = T.Card();
            var stageRow  = T.StatRow("🌲", "Stage", farm.StageLabel, farm.HasTree ? T.AccentGreen : T.TextMuted);
            var cycleRow  = T.StatRow("⏱", "Cycle Time", $"{farm.EffectiveCycleSeconds:0.0} s ({farm.SpeedMultiplier:0.00}x)", T.AccentCyan);
            var powerRow  = T.StatRow("⚡", "Power", PowerFormat.Watts(farm.PowerDraw), producing ? T.AccentGreen : T.TextMuted);
            var supplyRow = T.StatRow("💧", "Water Supply",
                farm.HasWaterSupply ? "Piped" : farm.HasWater ? "Tanked" : "Dry - connect pipe or canister",
                farm.HasWaterSupply || farm.HasWater ? T.AccentGreen : T.AccentAmber);
            var airRow    = T.StatRow("🌬", "Air",
                farm.HasAir ? "Breathable" : "None - growth paused",
                farm.HasAir ? T.AccentGreen : T.AccentRed);
            var fertRow   = T.StatRow("🧪", "Fertilizer",
                farm.IsCycleFertilized ? "Active (+45% speed, +2 Logs)" : (farm.autoFertilizeFromInput ? "Armed (uses Biomass)" : "Off"),
                farm.IsCycleFertilized ? T.AccentGreen : T.TextSecondary);
            var felledRow = T.StatRow("🪵", "Trees Felled", farm.TreesHarvested.ToString("N0"), T.AccentGold);

            card.Add(stageRow);
            card.Add(cycleRow);
            card.Add(powerRow);
            card.Add(supplyRow);
            card.Add(airRow);
            card.Add(fertRow);
            card.Add(felledRow);
            p.Add(card);
            p.Add(T.Spacer(6));

            var stageVal  = StatRowValue(stageRow);
            var cycleVal  = StatRowValue(cycleRow);
            var powerVal  = StatRowValue(powerRow);
            var supplyVal = StatRowValue(supplyRow);
            var airVal    = StatRowValue(airRow);
            var fertVal   = StatRowValue(fertRow);
            var felledVal = StatRowValue(felledRow);

            var switches1 = Row();
            var reseedBtn = T.SmallButton(
                farm.replantAfterHarvest ? "♻  Self Re-seeding: ON" : "♻  Self Re-seeding: OFF",
                () =>
                {
                    farm.replantAfterHarvest = !farm.replantAfterHarvest;
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                farm.replantAfterHarvest ? T.AccentGreen : T.TextMuted);
            reseedBtn.style.flexGrow = 1;
            reseedBtn.style.marginRight = 6;
            switches1.Add(reseedBtn);

            var autoBtn = T.SmallButton(
                farm.automatic ? "📦  Auto Output: ON" : "📦  Auto Output: OFF",
                () =>
                {
                    farm.automatic = !farm.automatic;
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                farm.automatic ? T.AccentCyan : T.TextMuted);
            autoBtn.style.flexGrow = 1;
            switches1.Add(autoBtn);
            p.Add(switches1);
            p.Add(T.Spacer(4));

            var switches2 = Row();
            var fertBtn = T.SmallButton(
                farm.autoFertilizeFromInput ? "🧪  Auto Fertilize: ON" : "🧪  Auto Fertilize: OFF",
                () =>
                {
                    farm.autoFertilizeFromInput = !farm.autoFertilizeFromInput;
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                farm.autoFertilizeFromInput ? T.AccentGreen : T.TextMuted);
            fertBtn.style.flexGrow = 1;
            fertBtn.style.marginRight = 6;
            switches2.Add(fertBtn);

            var harvestBtn = T.SmallButton(
                "🪵  Harvest into Bin",
                () =>
                {
                    farm.HarvestNowToOutput();
                    VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
                },
                farm.IsReady ? T.AccentGreen : T.TextMuted);
            harvestBtn.style.flexGrow = 1;
            switches2.Add(harvestBtn);
            p.Add(switches2);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Saplings & Fertilizer (also pulled from cargo)"));
            if (farm.inputC != null)
            {
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(farm.inputC), "Input"));
                var inGrid = T.SlotGrid(farm.inputC.Size);
                for (int i = 0; i < farm.inputC.Size; i++)
                    inGrid.Add(slot(farm.inputC, i, farm.inputC.GetSlot(i), false, true));
                p.Add(inGrid);
            }
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Timber & Biomass Output (pushed to connected cargo)"));
            if (farm.outputC != null)
            {
                p.Add(GridUIHelpers.WeightHeader(MassUtil.ContainerMass(farm.outputC), "Output"));
                var outGrid = T.SlotGrid(farm.outputC.Size);
                for (int i = 0; i < farm.outputC.Size; i++)
                    outGrid.Add(slot(farm.outputC, i, farm.outputC.GetSlot(i), false, true));
                p.Add(outGrid);
            }
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Upgrade Modules (Speed / Efficiency)"));
            if (farm.upgradeC != null)
            {
                var upgGrid = T.SlotGrid(farm.upgradeC.Size);
                for (int i = 0; i < farm.upgradeC.Size; i++)
                    upgGrid.Add(slot(farm.upgradeC, i, farm.upgradeC.GetSlot(i), false, true));
                p.Add(upgGrid);
            }
            p.Add(T.Spacer(6));

            AddThermalRow(p, farm);
            p.Add(T.Spacer(4));
            p.Add(T.Muted("Drop one Tree Sapling in the input bin to start continuous self-reseeding timber production. Needs piped water from a grid tank and breathable air."));

            void RefreshLiveValues()
            {
                if (farm == null) return;
                Color sc = GridTreeFarmStatusColor(farm);
                if (statusLabel != null)
                {
                    statusLabel.text = farm.Status;
                    statusLabel.style.color = new StyleColor(sc);
                }
                if (statusPill != null)
                {
                    statusPill.style.backgroundColor = new StyleColor(new Color(sc.r, sc.g, sc.b, 0.22f));
                    T.Border(statusPill, 1f, new Color(sc.r, sc.g, sc.b, 0.55f));
                }

                if (waterFill != null)
                    waterFill.style.width = new StyleLength(new Length(Mathf.Clamp01(farm.Water01) * 100f, LengthUnit.Percent));
                if (waterVal != null)
                    waterVal.text = $"{farm.waterStored:0.0} / {farm.waterCapacity:0} L";

                if (timberFill != null)
                    timberFill.style.width = new StyleLength(new Length(Mathf.Clamp01(farm.Growth01) * 100f, LengthUnit.Percent));
                if (timberVal != null)
                    timberVal.text = $"{farm.Growth01 * 100f:0}% · {farm.StageLabel}";

                if (stageVal != null)
                {
                    stageVal.text = farm.StageLabel;
                    stageVal.style.color = new StyleColor(farm.HasTree ? T.AccentGreen : T.TextMuted);
                }
                if (cycleVal != null)
                    cycleVal.text = $"{farm.EffectiveCycleSeconds:0.0} s ({farm.SpeedMultiplier:0.00}x)";
                if (powerVal != null)
                {
                    bool prod = farm.Enabled && (farm.Grid == null || farm.Grid.HasPower) && farm.HasTree && farm.HasAir && farm.HasWater && !farm.IsReady;
                    powerVal.text = PowerFormat.Watts(farm.PowerDraw);
                    powerVal.style.color = new StyleColor(prod ? T.AccentGreen : T.TextMuted);
                }
                if (supplyVal != null)
                {
                    supplyVal.text = farm.HasWaterSupply ? "Piped" : farm.HasWater ? "Tanked" : "Dry - connect pipe or canister";
                    supplyVal.style.color = new StyleColor(farm.HasWaterSupply || farm.HasWater ? T.AccentGreen : T.AccentAmber);
                }
                if (airVal != null)
                {
                    airVal.text = farm.HasAir ? "Breathable" : "None - growth paused";
                    airVal.style.color = new StyleColor(farm.HasAir ? T.AccentGreen : T.AccentRed);
                }
                if (fertVal != null)
                {
                    fertVal.text = farm.IsCycleFertilized ? "Active (+45% speed, +2 Logs)" : (farm.autoFertilizeFromInput ? "Armed (uses Biomass)" : "Off");
                    fertVal.style.color = new StyleColor(farm.IsCycleFertilized ? T.AccentGreen : T.TextSecondary);
                }
                if (felledVal != null)
                    felledVal.text = farm.TreesHarvested.ToString("N0");
            }

            RefreshLiveValues();
            p.schedule.Execute(RefreshLiveValues).Every(100);
            IndustrialTheme.Frame(p);
            return p;
        }

        private static (VisualElement bar, VisualElement fill, Label value) GridFarmLevelBar(
            string caption, float fill01, Color color, string valueText)
        {
            var col = new VisualElement();
            col.style.marginBottom = 6;

            var row = Row();
            var cap = new Label(caption.ToUpperInvariant());
            cap.style.color = new StyleColor(T.TextMuted);
            cap.style.fontSize = 9;
            cap.style.unityFontStyleAndWeight = FontStyle.Bold;
            cap.style.letterSpacing = 1.2f;
            cap.style.flexGrow = 1;
            cap.pickingMode = PickingMode.Ignore;
            row.Add(cap);

            var value = new Label(valueText ?? string.Empty);
            value.style.color = new StyleColor(T.TextPrimary);
            value.style.fontSize = 10;
            value.style.unityFontStyleAndWeight = FontStyle.Bold;
            value.style.unityTextAlign = TextAnchor.MiddleRight;
            value.pickingMode = PickingMode.Ignore;
            row.Add(value);

            col.Add(row);
            var (bar, fillEl) = T.ProgressBar(Mathf.Clamp01(fill01), color, 8, true);
            col.Add(bar);
            return (col, fillEl, value);
        }

        private static Color GridTreeFarmStatusColor(GridAutoTreeFarm farm)
        {
            if (farm == null || !farm.Enabled) return T.TextMuted;
            string s = farm.Status;
            if (s == "TIMBER READY" || s == "FELLING") return T.AccentGreen;
            if (s == "NO POWER") return T.AccentRed;
            if (s == "DRY" || s == "NO O2" || s == "OUTPUT FULL" || s == "NO SAPLING") return T.AccentAmber;
            if (s == "GROWING") return T.AccentCyan;
            return T.TextMuted;
        }

        private static int _ewTab; // 0 = SPEC, 1 = MATERIALS & BAY

        private static VisualElement EngineWorksPanel(VoxelEngine.Maritime.GridEngineWorks ew)
        {
            ew.RefreshAir();
            ew.RecomputeSheet();
            var s = ew.Spec;
            var b = ew.LastSheet;
            var air = ew.LastAir;
            static string F(float v, string fmt) => VoxelEngine.Maritime.GridEngineWorks.Fmt(v, fmt);

            // Obsidian dark-slate full-screen studio scrim
            var scrim = new VisualElement();
            scrim.style.position = Position.Absolute;
            scrim.style.left = 0; scrim.style.top = 0; scrim.style.right = 0; scrim.style.bottom = 0;
            scrim.style.backgroundColor = new Color(0.024f, 0.031f, 0.045f, 0.80f);
            scrim.style.alignItems = Align.Center;
            scrim.style.justifyContent = Justify.Center;
            scrim.pickingMode = PickingMode.Position;

            // Sleek responsive AAA studio window (~94% x ~92%, zero orange 4-dot chrome, no tight cap!)
            var win = new VisualElement();
            win.style.width = new Length(94f, LengthUnit.Percent);
            win.style.height = new Length(92f, LengthUnit.Percent);
            win.style.minWidth = 900;
            win.style.minHeight = 600;
            win.style.backgroundColor = new Color(0.043f, 0.059f, 0.078f, 0.985f); // #0B0F14
            win.style.borderTopWidth = 1; win.style.borderBottomWidth = 1;
            win.style.borderLeftWidth = 1; win.style.borderRightWidth = 1;
            Color hair = new Color(1f, 1f, 1f, 0.11f);
            win.style.borderTopColor = hair; win.style.borderBottomColor = hair;
            win.style.borderLeftColor = hair; win.style.borderRightColor = hair;
            win.style.borderTopLeftRadius = 10; win.style.borderTopRightRadius = 10;
            win.style.borderBottomLeftRadius = 10; win.style.borderBottomRightRadius = 10;
            win.style.flexDirection = FlexDirection.Column;
            win.style.paddingLeft = 18; win.style.paddingRight = 18;
            win.style.paddingTop = 14; win.style.paddingBottom = 14;
            win.style.overflow = Overflow.Hidden;

            // Minimal modern header bar (no 4-dot chrome)
            var hdr = new VisualElement();
            hdr.style.flexDirection = FlexDirection.Row;
            hdr.style.alignItems = Align.Center;
            hdr.style.flexShrink = 0;
            hdr.style.paddingBottom = 10;
            hdr.style.borderBottomWidth = 1;
            hdr.style.borderBottomColor = new Color(1f, 1f, 1f, 0.08f);

            var titleLbl = new Label("ENGINE WORKS");
            titleLbl.style.fontSize = 15;
            titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLbl.style.color = new Color(0.94f, 0.96f, 0.99f);
            titleLbl.style.marginRight = 12;
            hdr.Add(titleLbl);

            var subLbl = new Label("POWERTRAIN STUDIO");
            subLbl.style.fontSize = 11;
            subLbl.style.color = new Color(0.56f, 0.65f, 0.74f);
            subLbl.style.flexGrow = 1;
            hdr.Add(subLbl);

            string badgeText = !b.IsMechanicallyValid ? "FAULT"
                : ew.TestRunning ? "TEST RUNNING"
                : ew.HasPendingCraftedEngine() ? "ENGINE IN BAY"
                : (b.airStarved ? "NEEDS AIR" : "WORKBENCH");
            Color badgeCol = !b.IsMechanicallyValid ? new Color(0.95f, 0.34f, 0.28f)
                : ew.TestRunning ? new Color(0.18f, 0.82f, 0.56f)
                : ew.HasPendingCraftedEngine() ? new Color(0.22f, 0.78f, 0.94f)
                : b.airStarved ? new Color(0.96f, 0.68f, 0.20f)
                : new Color(0.58f, 0.72f, 0.84f);

            var statusPill = new Label(badgeText);
            statusPill.style.fontSize = 10;
            statusPill.style.unityFontStyleAndWeight = FontStyle.Bold;
            statusPill.style.color = badgeCol;
            statusPill.style.backgroundColor = new Color(badgeCol.r, badgeCol.g, badgeCol.b, 0.14f);
            statusPill.style.borderTopWidth = 1; statusPill.style.borderBottomWidth = 1;
            statusPill.style.borderLeftWidth = 1; statusPill.style.borderRightWidth = 1;
            Color pBorder = new Color(badgeCol.r, badgeCol.g, badgeCol.b, 0.45f);
            statusPill.style.borderTopColor = pBorder; statusPill.style.borderBottomColor = pBorder;
            statusPill.style.borderLeftColor = pBorder; statusPill.style.borderRightColor = pBorder;
            statusPill.style.paddingLeft = 10; statusPill.style.paddingRight = 10;
            statusPill.style.paddingTop = 3; statusPill.style.paddingBottom = 3;
            statusPill.style.borderTopLeftRadius = 4; statusPill.style.borderTopRightRadius = 4;
            statusPill.style.borderBottomLeftRadius = 4; statusPill.style.borderBottomRightRadius = 4;
            statusPill.style.marginRight = 10;
            hdr.Add(statusPill);

            var closeBtn = new Button(() => VoxelEngine.UI.GameUIController.Instance?.CloseAll()) { text = "×" };
            closeBtn.style.width = 28; closeBtn.style.height = 28;
            closeBtn.style.fontSize = 18;
            closeBtn.style.color = new Color(0.82f, 0.87f, 0.93f);
            closeBtn.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            closeBtn.style.borderTopWidth = 1; closeBtn.style.borderBottomWidth = 1;
            closeBtn.style.borderLeftWidth = 1; closeBtn.style.borderRightWidth = 1;
            closeBtn.style.borderTopColor = hair; closeBtn.style.borderBottomColor = hair;
            closeBtn.style.borderLeftColor = hair; closeBtn.style.borderRightColor = hair;
            closeBtn.style.borderTopLeftRadius = 5; closeBtn.style.borderTopRightRadius = 5;
            closeBtn.style.borderBottomLeftRadius = 5; closeBtn.style.borderBottomRightRadius = 5;
            closeBtn.style.paddingLeft = 0; closeBtn.style.paddingRight = 0;
            closeBtn.style.paddingTop = 0; closeBtn.style.paddingBottom = 2;
            closeBtn.style.marginTop = 0; closeBtn.style.marginBottom = 0;
            hdr.Add(closeBtn);
            win.Add(hdr);

            void Mutate(System.Action mut)
            {
                mut();
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(ew);
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }

            // Two-column studio body (~70% left 3D bay, ~410 px right rail)
            var body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1;
            body.style.minHeight = 0;
            body.style.marginTop = 12;

            var left = new VisualElement();
            left.style.flexGrow = 1;
            left.style.minWidth = 480;
            left.style.marginRight = 16;
            left.Add(EngineWorksStudioView.CreateViewport(ew, () =>
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel()));
            body.Add(left);

            // Right inspector rail (fixed comfortable width, scrollable only on tight viewports)
            var right = new VisualElement();
            right.style.width = 408;
            right.style.flexShrink = 0;
            right.style.flexDirection = FlexDirection.Column;
            right.style.minHeight = 0;

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.style.flexShrink = 1;
            scroll.style.minHeight = 0;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;

            // Hero Rated Power / Torque readout card
            var hero = new VisualElement();
            hero.style.flexShrink = 0;
            hero.style.backgroundColor = new Color(0.071f, 0.094f, 0.133f, 0.96f); // #121822
            hero.style.borderTopWidth = 1; hero.style.borderBottomWidth = 1;
            hero.style.borderLeftWidth = 1; hero.style.borderRightWidth = 1;
            hero.style.borderTopColor = hair; hero.style.borderBottomColor = hair;
            hero.style.borderLeftColor = hair; hero.style.borderRightColor = hair;
            hero.style.borderTopLeftRadius = 7; hero.style.borderTopRightRadius = 7;
            hero.style.borderBottomLeftRadius = 7; hero.style.borderBottomRightRadius = 7;
            hero.style.paddingLeft = 14; hero.style.paddingRight = 14;
            hero.style.paddingTop = 10; hero.style.paddingBottom = 10;
            hero.style.marginBottom = 10;

            var heroCap = new Label("RATED OUTPUT");
            heroCap.style.fontSize = 10;
            heroCap.style.unityFontStyleAndWeight = FontStyle.Bold;
            heroCap.style.color = new Color(0.66f, 0.74f, 0.82f);
            hero.Add(heroCap);

            var heroRow = new VisualElement();
            heroRow.style.flexDirection = FlexDirection.Row;
            heroRow.style.alignItems = Align.FlexEnd;
            var kwLbl = new Label($"{F(b.ratedPowerKw, "0")} kW");
            kwLbl.style.fontSize = 24;
            kwLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            kwLbl.style.color = new Color(0.96f, 0.98f, 1f);
            kwLbl.style.marginRight = 12;
            heroRow.Add(kwLbl);

            var nmLbl = new Label($"{F(b.ratedTorqueNm, "0")} Nm  ·  {F(b.displacementL, "0.#")} L  ·  {F(b.peakRpm, "0")} rpm");
            nmLbl.style.fontSize = 12;
            nmLbl.style.color = new Color(0.32f, 0.80f, 0.92f);
            nmLbl.style.paddingBottom = 3;
            heroRow.Add(nmLbl);
            hero.Add(heroRow);

            // 21.5.0 — the sustained figure next to the rated one. A fuel's heat and a cooling
            // tier's band decide it, so a high-grade fuel on a thin loop reads short here
            // before it is ever built.
            float heldPct = (1f - b.thermalDerate01) * 100f;
            var holdLbl = new Label(heldPct >= 0.5f
                ? $"HELD {F(b.sustainPowerKw, "0")} kW · THERMAL DERATE {F(heldPct, "0")}% · {F(b.heatPerKw, "0.00")} kW heat per kW"
                : $"HELD {F(b.sustainPowerKw, "0")} kW · {s.cooling} HEADROOM {F(b.coolingHeadroom01 * 100f, "0")}%");
            holdLbl.style.fontSize = 10;
            holdLbl.style.marginTop = 3;
            holdLbl.style.color = heldPct >= 0.5f
                ? new Color(0.98f, 0.72f, 0.28f)
                : new Color(0.42f, 0.78f, 0.86f);
            holdLbl.style.whiteSpace = WhiteSpace.Normal;
            hero.Add(holdLbl);

            if (b.airStarved)
            {
                var actLbl = new Label($"ACTUAL: 0 kW — {ew.AirDiagnostics}");
                actLbl.style.fontSize = 10;
                actLbl.style.color = new Color(0.98f, 0.72f, 0.28f);
                actLbl.style.marginTop = 3;
                actLbl.style.whiteSpace = WhiteSpace.Normal;
                hero.Add(actLbl);
            }
            scroll.Add(hero);

            // Clean SPEC | MATERIALS & BAY tab switcher inside the obsidian right rail
            var tabBar = new VisualElement();
            tabBar.style.flexDirection = FlexDirection.Row;
            tabBar.style.marginBottom = 8;
            Button TabBtn(string caption, int idx, bool highlight)
            {
                bool active = _ewTab == idx;
                var tb = new Button(() => Mutate(() => _ewTab = idx)) { text = caption };
                tb.style.flexGrow = 1;
                tb.style.height = 28;
                tb.style.fontSize = 10;
                tb.style.unityFontStyleAndWeight = FontStyle.Bold;
                tb.style.backgroundColor = active ? new Color(0.11f, 0.24f, 0.30f, 0.96f) : new Color(0.065f, 0.085f, 0.115f, 0.92f);
                tb.style.color = active ? Color.white : (highlight ? new Color(0.36f, 0.88f, 1f) : new Color(0.72f, 0.79f, 0.86f));
                tb.style.borderTopWidth = 1; tb.style.borderBottomWidth = active ? 2 : 1;
                tb.style.borderLeftWidth = 1; tb.style.borderRightWidth = 1;
                Color bc = active ? new Color(0.24f, 0.74f, 0.88f, 0.85f) : new Color(1f, 1f, 1f, 0.08f);
                tb.style.borderTopColor = bc; tb.style.borderBottomColor = bc;
                tb.style.borderLeftColor = bc; tb.style.borderRightColor = bc;
                tb.style.borderTopLeftRadius = 4; tb.style.borderTopRightRadius = 4;
                tb.style.borderBottomLeftRadius = 4; tb.style.borderBottomRightRadius = 4;
                tb.style.marginTop = 0; tb.style.marginBottom = 0;
                return tb;
            }
            var specTab = TabBtn("SPEC", 0, false);
            specTab.style.marginRight = 6;
            tabBar.Add(specTab);
            bool pendingEng = ew.HasPendingCraftedEngine();
            tabBar.Add(TabBtn(pendingEng ? "MATERIALS & BAY *" : "MATERIALS & BAY", 1, pendingEng));
            scroll.Add(tabBar);

            // Spec card
            bool intakeBad = (b.mechRefusals & VoxelEngine.Maritime.EngineRefusalFlags.IntakeOversized) != 0;
            bool knockBad  = (b.mechRefusals & VoxelEngine.Maritime.EngineRefusalFlags.KnockLimitExceeded) != 0;
            bool coolBad   = (b.mechRefusals & VoxelEngine.Maritime.EngineRefusalFlags.CoolingUndersized) != 0;

            var specCard = new VisualElement();
            specCard.style.flexShrink = 0;
            specCard.style.backgroundColor = new Color(0.071f, 0.094f, 0.133f, 0.96f);
            specCard.style.borderTopWidth = 1; specCard.style.borderBottomWidth = 1;
            specCard.style.borderLeftWidth = 1; specCard.style.borderRightWidth = 1;
            specCard.style.borderTopColor = hair; specCard.style.borderBottomColor = hair;
            specCard.style.borderLeftColor = hair; specCard.style.borderRightColor = hair;
            specCard.style.borderTopLeftRadius = 7; specCard.style.borderTopRightRadius = 7;
            specCard.style.borderBottomLeftRadius = 7; specCard.style.borderBottomRightRadius = 7;
            specCard.style.paddingLeft = 12; specCard.style.paddingRight = 12;
            specCard.style.paddingTop = 9; specCard.style.paddingBottom = 9;
            specCard.style.marginBottom = 10;

            Button StepBtn(string txt, System.Action act)
            {
                var btn = new Button(act) { text = txt };
                btn.style.width = 28; btn.style.height = 24;
                btn.style.fontSize = 13;
                btn.style.unityFontStyleAndWeight = FontStyle.Bold;
                btn.style.paddingLeft = 0; btn.style.paddingRight = 0;
                btn.style.paddingTop = 0; btn.style.paddingBottom = 0;
                btn.style.marginLeft = 0; btn.style.marginRight = 0;
                btn.style.marginTop = 0; btn.style.marginBottom = 0;
                btn.style.backgroundColor = new Color(0.11f, 0.15f, 0.21f, 1f);
                btn.style.color = new Color(0.92f, 0.95f, 0.99f);
                btn.style.borderTopWidth = 1; btn.style.borderBottomWidth = 1;
                btn.style.borderLeftWidth = 1; btn.style.borderRightWidth = 1;
                Color bc = new Color(1f, 1f, 1f, 0.12f);
                btn.style.borderTopColor = bc; btn.style.borderBottomColor = bc;
                btn.style.borderLeftColor = bc; btn.style.borderRightColor = bc;
                btn.style.borderTopLeftRadius = 4; btn.style.borderTopRightRadius = 4;
                btn.style.borderBottomLeftRadius = 4; btn.style.borderBottomRightRadius = 4;
                return btn;
            }

            VisualElement DialRow(string label, string value, System.Action prev, System.Action next,
                bool fault = false, bool warn = false, string note = null)
            {
                var wrap = new VisualElement();
                wrap.style.flexShrink = 0;
                wrap.style.marginBottom = 4;
                wrap.style.paddingLeft = (fault || warn) ? 7 : 2;
                wrap.style.paddingRight = 2;
                wrap.style.paddingTop = (fault || warn) ? 3 : 1;
                wrap.style.paddingBottom = (fault || warn) ? 3 : 1;
                wrap.style.borderTopLeftRadius = 4; wrap.style.borderTopRightRadius = 4;
                wrap.style.borderBottomLeftRadius = 4; wrap.style.borderBottomRightRadius = 4;
                if (fault)
                {
                    wrap.style.backgroundColor = new Color(0.28f, 0.08f, 0.08f, 0.55f);
                    wrap.style.borderLeftWidth = 3;
                    wrap.style.borderLeftColor = new Color(0.95f, 0.34f, 0.28f);
                }
                else if (warn)
                {
                    wrap.style.backgroundColor = new Color(0.26f, 0.17f, 0.05f, 0.50f);
                    wrap.style.borderLeftWidth = 3;
                    wrap.style.borderLeftColor = new Color(0.96f, 0.68f, 0.20f);
                }

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.height = 26;

                var l = new Label(label);
                l.style.color = fault ? new Color(1f, 0.82f, 0.78f) : new Color(0.76f, 0.82f, 0.89f);
                l.style.fontSize = 12;
                l.style.flexGrow = 1;
                row.Add(l);

                var ctrl = new VisualElement();
                ctrl.style.flexDirection = FlexDirection.Row;
                ctrl.style.alignItems = Align.Center;
                ctrl.Add(StepBtn("<", () => Mutate(prev)));

                var v = new Label(value);
                v.style.color = Color.white;
                v.style.fontSize = 12;
                v.style.unityFontStyleAndWeight = FontStyle.Bold;
                v.style.width = 148;
                v.style.unityTextAlign = TextAnchor.MiddleCenter;
                v.style.paddingLeft = 4; v.style.paddingRight = 4;
                ctrl.Add(v);

                ctrl.Add(StepBtn(">", () => Mutate(next)));
                row.Add(ctrl);
                wrap.Add(row);

                if (!string.IsNullOrEmpty(note))
                {
                    var h = new Label(note);
                    h.style.fontSize = 10;
                    h.style.color = fault ? new Color(1f, 0.74f, 0.66f) : new Color(1f, 0.84f, 0.56f);
                    h.style.marginTop = 1;
                    h.style.whiteSpace = WhiteSpace.Normal;
                    wrap.Add(h);
                }
                return wrap;
            }

            string layoutNote = VoxelEngine.Maritime.GridEngineWorks.GetLayoutNote(s.config, s.cylinders);
            specCard.Add(DialRow("Scale Tier",
                $"{VoxelEngine.Maritime.GridEngineWorks.GetScaleLabel(s.scale)} ({VoxelEngine.Maritime.GridEngineWorks.GetScaleDimsLabel(s.scale)})",
                () => ew.CycleScale(-1), () => ew.CycleScale(+1)));
            specCard.Add(DialRow("Layout", $"{s.config} ({layoutNote})", () => ew.CycleConfig(-1), () => ew.CycleConfig(+1)));
            specCard.Add(DialRow("Cylinders", s.cylinders.ToString(), () => ew.AdjustCylinders(-1), () => ew.AdjustCylinders(+1)));
            specCard.Add(DialRow("Bore / Stroke", s.boreStroke.ToString(), () => ew.CycleBoreStroke(-1), () => ew.CycleBoreStroke(+1)));
            specCard.Add(DialRow("Intake", $"{F(s.intakeLitres, "0.#")} / {F(b.blockVolumeL, "0.#")} L",
                () => ew.AdjustIntake(-0.5f), () => ew.AdjustIntake(+0.5f),
                intakeBad, !intakeBad && b.airStarved,
                intakeBad ? "Exceeds block volume — lower Intake L" : (b.airStarved ? ew.AirDiagnostics : null)));
            // 21.5.0 — the dial carries the grade's character and the power delta it buys, so
            // refining a fuel is a decision and not a rename. The caption is a literal from
            // the one fuel table in GridEngineWorks.
            specCard.Add(DialRow("Fuel", $"{s.fuel.DisplayName()} · {VoxelEngine.Maritime.GridEngineWorks.GetFuelProfileTag(s.fuel)}",
                () => ew.CycleFuel(-1), () => ew.CycleFuel(+1)));
            specCard.Add(DialRow("Compression", $"{F(s.compressionRatio, "0.#")}:1",
                () => ew.AdjustCompression(-0.5f), () => ew.AdjustCompression(+0.5f),
                knockBad, false,
                knockBad ? $"Max {F(b.knockLimitRatio, "0.#")}:1 for {s.fuel.DisplayName()}" : null));
            // 19.0.5 — the dial states the fluid the tier needs, so a closed loop is never
            // mistaken for water before the engine is built and placed.
            specCard.Add(DialRow("Cooling", $"{s.cooling} · {F(b.coolingCapKw, "0")} kW · {VoxelEngine.Maritime.GridEngineWorks.GetCoolantLabel(s.cooling)}",
                () => ew.CycleCooling(-1), () => ew.CycleCooling(+1),
                coolBad, false,
                coolBad ? $"Heat {F(b.heatRejectionKw, "0")} kW > capacity — upgrade cooling" : null));

            var fbRow = new VisualElement();
            fbRow.style.flexDirection = FlexDirection.Row;
            fbRow.style.alignItems = Align.Center;
            fbRow.style.marginTop = 5;
            fbRow.style.paddingLeft = 2; fbRow.style.paddingRight = 2;
            var fbLab = new Label("Allow Room Air");
            fbLab.style.color = new Color(0.70f, 0.78f, 0.86f);
            fbLab.style.fontSize = 12;
            fbLab.style.flexGrow = 1;
            fbRow.Add(fbLab);
            var fbBtn = new Button(() => Mutate(() => ew.ToggleAirFallback()))
            {
                text = s.allowAirFallback ? "ON" : "STRICT (O2 ONLY)"
            };
            fbBtn.style.height = 24;
            fbBtn.style.fontSize = 11;
            fbBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            fbBtn.style.paddingLeft = 10; fbBtn.style.paddingRight = 10;
            fbBtn.style.backgroundColor = s.allowAirFallback
                ? new Color(0.11f, 0.30f, 0.24f, 1f) : new Color(0.28f, 0.18f, 0.08f, 1f);
            fbBtn.style.color = s.allowAirFallback
                ? new Color(0.56f, 0.96f, 0.78f) : new Color(1f, 0.82f, 0.52f);
            fbBtn.style.borderTopWidth = 1; fbBtn.style.borderBottomWidth = 1;
            fbBtn.style.borderLeftWidth = 1; fbBtn.style.borderRightWidth = 1;
            Color fbb = s.allowAirFallback ? new Color(0.18f, 0.74f, 0.52f, 0.6f) : new Color(0.95f, 0.66f, 0.22f, 0.6f);
            fbBtn.style.borderTopColor = fbb; fbBtn.style.borderBottomColor = fbb;
            fbBtn.style.borderLeftColor = fbb; fbBtn.style.borderRightColor = fbb;
            fbBtn.style.borderTopLeftRadius = 4; fbBtn.style.borderTopRightRadius = 4;
            fbBtn.style.borderBottomLeftRadius = 4; fbBtn.style.borderBottomRightRadius = 4;
            fbRow.Add(fbBtn);
            specCard.Add(fbRow);
            scroll.Add(specCard);

            // Compact 2x2 utilization metric cards
            var grid = new VisualElement();
            grid.style.flexShrink = 0;
            grid.style.flexDirection = FlexDirection.Row;
            grid.style.flexWrap = Wrap.Wrap;
            grid.style.justifyContent = Justify.SpaceBetween;
            grid.style.marginBottom = 8;

            VisualElement MetricCard(string title, string val, Color accent, float bar01 = -1f)
            {
                var tile = new VisualElement();
                tile.style.width = new Length(48.6f, LengthUnit.Percent);
                tile.style.backgroundColor = new Color(0.071f, 0.094f, 0.133f, 0.96f);
                tile.style.borderTopWidth = 1; tile.style.borderBottomWidth = 1;
                tile.style.borderLeftWidth = 3; tile.style.borderRightWidth = 1;
                tile.style.borderTopColor = hair; tile.style.borderBottomColor = hair;
                tile.style.borderRightColor = hair; tile.style.borderLeftColor = accent;
                tile.style.borderTopLeftRadius = 5; tile.style.borderBottomLeftRadius = 5;
                tile.style.borderTopRightRadius = 5; tile.style.borderBottomRightRadius = 5;
                tile.style.paddingLeft = 10; tile.style.paddingRight = 8;
                tile.style.paddingTop = 6; tile.style.paddingBottom = 6;
                tile.style.marginBottom = 6;

                var t = new Label(title);
                t.style.fontSize = 10;
                t.style.unityFontStyleAndWeight = FontStyle.Bold;
                t.style.color = new Color(0.66f, 0.74f, 0.82f);
                tile.Add(t);
                var v = new Label(val);
                v.style.fontSize = 12;
                v.style.unityFontStyleAndWeight = FontStyle.Bold;
                v.style.color = new Color(0.93f, 0.96f, 0.99f);
                tile.Add(v);

                if (bar01 >= 0f)
                {
                    var track = new VisualElement();
                    track.style.height = 3;
                    track.style.marginTop = 4;
                    track.style.backgroundColor = new Color(1f, 1f, 1f, 0.08f);
                    track.style.borderTopLeftRadius = 2; track.style.borderBottomLeftRadius = 2;
                    track.style.borderTopRightRadius = 2; track.style.borderBottomRightRadius = 2;
                    var fill = new VisualElement();
                    fill.style.height = 3;
                    fill.style.width = new Length(Mathf.Clamp01(bar01) * 100f, LengthUnit.Percent);
                    fill.style.backgroundColor = accent;
                    fill.style.borderTopLeftRadius = 2; fill.style.borderBottomLeftRadius = 2;
                    fill.style.borderTopRightRadius = 2; fill.style.borderBottomRightRadius = 2;
                    track.Add(fill);
                    tile.Add(track);
                }
                return tile;
            }

            float heatPct = b.coolingCapKw > 1f ? b.heatRejectionKw / b.coolingCapKw : 1f;
            float compPct = b.knockLimitRatio > 1f ? s.compressionRatio / b.knockLimitRatio : 1f;

            grid.Add(MetricCard("COMPRESSION", $"{F(s.compressionRatio, "0.#")} / {F(b.knockLimitRatio, "0.#")}:1",
                knockBad ? new Color(0.95f, 0.34f, 0.28f) : (compPct > 0.88f ? new Color(0.96f, 0.68f, 0.20f) : new Color(0.22f, 0.76f, 0.90f)), compPct));
            grid.Add(MetricCard("AIR SUPPLY", $"{air.Label} ({F(b.airQuality01 * 100f, "0")}%)",
                b.airStarved ? new Color(0.96f, 0.68f, 0.20f) : new Color(0.18f, 0.82f, 0.56f), b.airQuality01));
            grid.Add(MetricCard("HEAT / COOLING", $"{F(b.heatRejectionKw, "0")} / {F(b.coolingCapKw, "0")} kW",
                coolBad ? new Color(0.95f, 0.34f, 0.28f) : (heatPct > 0.82f ? new Color(0.96f, 0.68f, 0.20f) : new Color(0.18f, 0.82f, 0.56f)), heatPct));
            specCard.style.display = _ewTab == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            grid.style.display = _ewTab == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            grid.Add(MetricCard("MASS / SFC", $"{F(b.massKg, "0")} kg · {F(b.sfcKgPerKwh, "0.00")}", new Color(0.45f, 0.65f, 0.86f)));
            // 21.7.0 — what the tier itself buys: economy, knock margin, thermal inertia.
            // One card, three numbers, no second panel and no tooltip to go and find.
            grid.Add(MetricCard("TIER ECONOMY", VoxelEngine.Maritime.GridEngineWorks.GetScalePayoffTag(s.scale),
                new Color(0.42f, 0.62f, 0.88f)));
            scroll.Add(grid);

            // Bill of Materials & Internal Parts Bay (shown cleanly on MATERIALS & BAY tab)
            ew.EnsurePartsBay();
            var costLines = new VoxelEngine.Maritime.EngineCostLine[VoxelEngine.Maritime.GridEngineWorks.CostSlotCount];
            bool costOk = ew.BuildCostLines(costLines, out bool costResolved, out bool canAfford, out int costLineCount);

            var matWrap = new VisualElement();
            matWrap.style.display = _ewTab == 1 ? DisplayStyle.Flex : DisplayStyle.None;

            var bomCard = new VisualElement();
            bomCard.style.backgroundColor = new Color(0.075f, 0.098f, 0.135f, 0.96f);
            bomCard.style.borderTopWidth = 1; bomCard.style.borderBottomWidth = 1;
            bomCard.style.borderLeftWidth = 1; bomCard.style.borderRightWidth = 1;
            var bomBorder = new Color(0.62f, 0.74f, 0.86f, 0.16f);
            bomCard.style.borderTopColor = bomBorder; bomCard.style.borderBottomColor = bomBorder;
            bomCard.style.borderLeftColor = bomBorder; bomCard.style.borderRightColor = bomBorder;
            bomCard.style.borderTopLeftRadius = 6; bomCard.style.borderTopRightRadius = 6;
            bomCard.style.borderBottomLeftRadius = 6; bomCard.style.borderBottomRightRadius = 6;
            bomCard.style.paddingLeft = 10; bomCard.style.paddingRight = 10;
            bomCard.style.paddingTop = 9; bomCard.style.paddingBottom = 9;
            bomCard.style.marginBottom = 8;

            var bomHdr = new VisualElement();
            bomHdr.style.flexDirection = FlexDirection.Row;
            bomHdr.style.justifyContent = Justify.SpaceBetween;
            bomHdr.style.alignItems = Align.Center;
            bomHdr.style.marginBottom = 7;
            var bomTitle = new Label($"BOM · {VoxelEngine.Maritime.GridEngineWorks.GetScaleLabel(s.scale)} ({VoxelEngine.Maritime.GridEngineWorks.GetScaleDimsLabel(s.scale)})");
            bomTitle.style.fontSize = 11;
            bomTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            bomTitle.style.color = new Color(0.78f, 0.85f, 0.92f);
            bomHdr.Add(bomTitle);
            var fuelTag = new Label($"{s.fuel.DisplayName()} · {F(b.fuelBurnLps * 60f, "0.0")} L/m");
            fuelTag.style.fontSize = 10;
            fuelTag.style.unityFontStyleAndWeight = FontStyle.Bold;
            fuelTag.style.color = new Color(0.38f, 0.84f, 0.96f);
            bomHdr.Add(fuelTag);
            bomCard.Add(bomHdr);

            for (int ci = 0; ci < costLineCount; ci++)
            {
                var line = costLines[ci];
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.justifyContent = Justify.SpaceBetween;
                row.style.paddingTop = 4; row.style.paddingBottom = 4;

                var leftRow = new VisualElement();
                leftRow.style.flexDirection = FlexDirection.Row;
                leftRow.style.alignItems = Align.Center;

                // Framed 30×30 icon well (high-contrast tile so dark silhouettes pop cleanly).
                var icoWell = new VisualElement();
                icoWell.style.width = 30; icoWell.style.height = 30;
                icoWell.style.marginRight = 8;
                icoWell.style.flexShrink = 0;
                icoWell.style.alignItems = Align.Center;
                icoWell.style.justifyContent = Justify.Center;
                icoWell.style.backgroundColor = new Color(0.045f, 0.062f, 0.090f, 0.98f);
                icoWell.style.borderTopWidth = 1; icoWell.style.borderBottomWidth = 1;
                icoWell.style.borderLeftWidth = 1; icoWell.style.borderRightWidth = 1;
                icoWell.style.borderTopColor = bomBorder; icoWell.style.borderBottomColor = bomBorder;
                icoWell.style.borderLeftColor = bomBorder; icoWell.style.borderRightColor = bomBorder;
                icoWell.style.borderTopLeftRadius = 5; icoWell.style.borderTopRightRadius = 5;
                icoWell.style.borderBottomLeftRadius = 5; icoWell.style.borderBottomRightRadius = 5;

                var ico = new VisualElement();
                ico.style.width = 24; ico.style.height = 24;
                if (line.item != null && line.item.icon != null)
                {
                    ico.style.backgroundImage = new StyleBackground(line.item.icon);
                }
                else
                {
                    ico.style.backgroundColor = new Color(0.22f, 0.30f, 0.38f, 0.9f);
                    ico.style.borderTopLeftRadius = 3; ico.style.borderTopRightRadius = 3;
                    ico.style.borderBottomLeftRadius = 3; ico.style.borderBottomRightRadius = 3;
                }
                icoWell.Add(ico);
                leftRow.Add(icoWell);

                var nmCol = new VisualElement();
                var nm = new Label(line.label);
                nm.style.fontSize = 12;
                nm.style.unityFontStyleAndWeight = FontStyle.Bold;
                nm.style.color = new Color(0.92f, 0.95f, 0.99f);
                nmCol.Add(nm);

                var srcLbl = new Label($"({line.inBay} bay · {line.inPlayer} inv)");
                srcLbl.style.fontSize = 10;
                srcLbl.style.color = new Color(0.68f, 0.76f, 0.84f);
                nmCol.Add(srcLbl);
                leftRow.Add(nmCol);
                row.Add(leftRow);

                bool okLine = line.item != null && line.have >= line.need;
                var qty = new Label($"{line.have} / {line.need}");
                qty.style.fontSize = 12;
                qty.style.unityFontStyleAndWeight = FontStyle.Bold;
                qty.style.color = okLine ? new Color(0.26f, 0.88f, 0.60f) : new Color(0.98f, 0.56f, 0.32f);
                row.Add(qty);
                bomCard.Add(row);
            }

            var depBtn = new Button(() => Mutate(() => ew.DepositNeededMaterials())) { text = "DEPOSIT NEEDED TO BAY" };
            depBtn.style.height = 30;
            depBtn.style.marginTop = 8;
            depBtn.style.fontSize = 11;
            depBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            depBtn.style.backgroundColor = new Color(0.10f, 0.30f, 0.38f, 0.98f);
            depBtn.style.color = new Color(0.90f, 0.97f, 1f);
            depBtn.style.borderTopWidth = 1; depBtn.style.borderBottomWidth = 1;
            depBtn.style.borderLeftWidth = 1; depBtn.style.borderRightWidth = 1;
            var depBorder = new Color(0.28f, 0.76f, 0.90f, 0.55f);
            depBtn.style.borderTopColor = depBorder; depBtn.style.borderBottomColor = depBorder;
            depBtn.style.borderLeftColor = depBorder; depBtn.style.borderRightColor = depBorder;
            depBtn.style.borderTopLeftRadius = 4; depBtn.style.borderTopRightRadius = 4;
            depBtn.style.borderBottomLeftRadius = 4; depBtn.style.borderBottomRightRadius = 4;
            bomCard.Add(depBtn);
            matWrap.Add(bomCard);

            // Persisted Parts Bay card (multi-trip stock & crafted Custom Engine outputs)
            var bayCard = new VisualElement();
            bayCard.style.backgroundColor = new Color(0.075f, 0.098f, 0.135f, 0.96f);
            bayCard.style.borderTopWidth = 1; bayCard.style.borderBottomWidth = 1;
            bayCard.style.borderLeftWidth = 1; bayCard.style.borderRightWidth = 1;
            bayCard.style.borderTopColor = bomBorder; bayCard.style.borderBottomColor = bomBorder;
            bayCard.style.borderLeftColor = bomBorder; bayCard.style.borderRightColor = bomBorder;
            bayCard.style.borderTopLeftRadius = 6; bayCard.style.borderTopRightRadius = 6;
            bayCard.style.borderBottomLeftRadius = 6; bayCard.style.borderBottomRightRadius = 6;
            bayCard.style.paddingLeft = 10; bayCard.style.paddingRight = 10;
            bayCard.style.paddingTop = 9; bayCard.style.paddingBottom = 9;

            var bayHdr = new Label($"PARTS BAY ({ew.partsBay.CurrentWeightKg:0} / {VoxelEngine.Maritime.GridEngineWorks.BayMaxMassKg:0} kg) — click to collect");
            bayHdr.style.fontSize = 10;
            bayHdr.style.unityFontStyleAndWeight = FontStyle.Bold;
            bayHdr.style.color = new Color(0.74f, 0.81f, 0.88f);
            bayHdr.style.marginBottom = 7;
            bayCard.Add(bayHdr);

            int shown = 0;
            for (int bi = 0; bi < ew.partsBay.Size; bi++)
            {
                var st = ew.partsBay.GetSlot(bi);
                if (st == null || st.IsEmpty) continue;
                shown++;
                int capturedIdx = bi;
                bool isEngine = st.payload is VoxelEngine.Maritime.CustomEnginePayload;
                var slotBtn = new Button(() => Mutate(() => ew.WithdrawBaySlot(capturedIdx)));
                slotBtn.style.flexDirection = FlexDirection.Row;
                slotBtn.style.alignItems = Align.Center;
                slotBtn.style.justifyContent = Justify.SpaceBetween;
                slotBtn.style.paddingLeft = 8; slotBtn.style.paddingRight = 10;
                slotBtn.style.paddingTop = 5; slotBtn.style.paddingBottom = 5;
                slotBtn.style.marginBottom = 5;
                slotBtn.style.backgroundColor = isEngine ? new Color(0.08f, 0.24f, 0.30f, 0.98f) : new Color(0.11f, 0.145f, 0.195f, 0.96f);
                slotBtn.style.borderTopWidth = 1; slotBtn.style.borderBottomWidth = 1;
                slotBtn.style.borderLeftWidth = isEngine ? 3 : 1; slotBtn.style.borderRightWidth = 1;
                Color sc = isEngine ? new Color(0.28f, 0.82f, 0.96f, 0.85f) : bomBorder;
                slotBtn.style.borderTopColor = sc; slotBtn.style.borderBottomColor = sc;
                slotBtn.style.borderLeftColor = sc; slotBtn.style.borderRightColor = sc;
                slotBtn.style.borderTopLeftRadius = 5; slotBtn.style.borderTopRightRadius = 5;
                slotBtn.style.borderBottomLeftRadius = 5; slotBtn.style.borderBottomRightRadius = 5;

                var slotLeft = new VisualElement();
                slotLeft.style.flexDirection = FlexDirection.Row;
                slotLeft.style.alignItems = Align.Center;

                var slotWell = new VisualElement();
                slotWell.style.width = 30; slotWell.style.height = 30;
                slotWell.style.marginRight = 8;
                slotWell.style.flexShrink = 0;
                slotWell.style.alignItems = Align.Center;
                slotWell.style.justifyContent = Justify.Center;
                slotWell.style.backgroundColor = new Color(0.045f, 0.062f, 0.090f, 0.98f);
                slotWell.style.borderTopWidth = 1; slotWell.style.borderBottomWidth = 1;
                slotWell.style.borderLeftWidth = 1; slotWell.style.borderRightWidth = 1;
                slotWell.style.borderTopColor = sc; slotWell.style.borderBottomColor = sc;
                slotWell.style.borderLeftColor = sc; slotWell.style.borderRightColor = sc;
                slotWell.style.borderTopLeftRadius = 5; slotWell.style.borderTopRightRadius = 5;
                slotWell.style.borderBottomLeftRadius = 5; slotWell.style.borderBottomRightRadius = 5;

                var sIco = new VisualElement();
                sIco.style.width = 24; sIco.style.height = 24;
                if (st.item != null && st.item.icon != null)
                    sIco.style.backgroundImage = new StyleBackground(st.item.icon);
                else
                    sIco.style.backgroundColor = isEngine ? new Color(0.24f, 0.72f, 0.88f, 0.9f) : new Color(0.22f, 0.30f, 0.38f, 0.9f);
                slotWell.Add(sIco);
                slotLeft.Add(slotWell);

                var sl = new Label(VoxelEngine.Maritime.CustomEngineItems.DescribeStack(st));
                sl.style.fontSize = 11;
                sl.style.unityFontStyleAndWeight = isEngine ? FontStyle.Bold : FontStyle.Normal;
                sl.style.color = isEngine ? new Color(0.90f, 0.98f, 1f) : new Color(0.90f, 0.94f, 0.98f);
                slotLeft.Add(sl);
                slotBtn.Add(slotLeft);

                var cnt = new Label(isEngine ? "COLLECT" : $"×{st.count}");
                cnt.style.fontSize = 11;
                cnt.style.unityFontStyleAndWeight = FontStyle.Bold;
                cnt.style.color = isEngine ? new Color(0.32f, 0.88f, 1f) : new Color(0.74f, 0.84f, 0.92f);
                slotBtn.Add(cnt);
                bayCard.Add(slotBtn);
            }
            if (shown == 0)
            {
                var emptyLbl = new Label("Bay empty — deposit parts for multi-trip crafting or collect finished engines here.");
                emptyLbl.style.fontSize = 11;
                emptyLbl.style.color = new Color(0.66f, 0.74f, 0.82f);
                emptyLbl.style.whiteSpace = WhiteSpace.Normal;
                bayCard.Add(emptyLbl);
            }
            matWrap.Add(bayCard);
            scroll.Add(matWrap);
            right.Add(scroll);

            // Pinned non-overlapping status banner + primary actions footer
            var banner = new VisualElement();
            banner.style.flexShrink = 0;
            banner.style.paddingLeft = 10; banner.style.paddingRight = 10;
            banner.style.paddingTop = 7; banner.style.paddingBottom = 7;
            banner.style.borderTopLeftRadius = 5; banner.style.borderTopRightRadius = 5;
            banner.style.borderBottomLeftRadius = 5; banner.style.borderBottomRightRadius = 5;
            banner.style.borderLeftWidth = 3;
            banner.style.marginTop = 8;
            banner.style.marginBottom = 8;
            Color bAcc = !b.IsMechanicallyValid ? new Color(0.95f, 0.34f, 0.28f)
                : (!costResolved || !canAfford) && _ewTab == 1 ? new Color(0.96f, 0.52f, 0.30f)
                : b.airStarved ? new Color(0.96f, 0.68f, 0.20f)
                : new Color(0.18f, 0.82f, 0.56f);
            banner.style.backgroundColor = new Color(bAcc.r * 0.24f, bAcc.g * 0.24f, bAcc.b * 0.24f, 0.90f);
            banner.style.borderLeftColor = bAcc;

            string bannerMsg;
            if (!b.IsMechanicallyValid)
                bannerMsg = $"MECHANICAL FAULT: {b.primaryMechRefusal}";
            else if (!string.IsNullOrEmpty(ew.LastCraftMessage) && _ewTab == 1)
                bannerMsg = ew.LastCraftMessage;
            else if (!costResolved)
                bannerMsg = "MISSING ITEM DEFINITIONS — verify persistence catalog";
            else if (ew.TestRunning)
                bannerMsg = "FREE TEST RUN — previewing spin, heat & balance sheet (no fuel consumed)";
            else if (b.airStarved)
                bannerMsg = "Valid Spec — Needs Air/O2 to Test Run (CRAFT ENGINE still available when stocked)";
            else if (!canAfford)
                bannerMsg = "TEST RUN is free · Gather materials in inventory or Parts Bay to craft";
            else
                bannerMsg = $"READY TO CRAFT — {VoxelEngine.Maritime.GridEngineWorks.GetScaleLabel(s.scale)} {VoxelEngine.Maritime.GridEngineWorks.GetLayoutNote(s.config, s.cylinders)}";

            var bannerLbl = new Label(bannerMsg);
            bannerLbl.style.fontSize = 11;
            bannerLbl.style.color = new Color(0.94f, 0.96f, 0.98f);
            bannerLbl.style.whiteSpace = WhiteSpace.Normal;
            banner.Add(bannerLbl);
            right.Add(banner);

            var actions = new VisualElement();
            actions.style.flexShrink = 0;
            actions.style.flexDirection = FlexDirection.Row;

            Button PrimaryBtn(string text, bool enabled, Color bg, Color fg, System.Action act)
            {
                var btn = new Button(act) { text = text };
                btn.SetEnabled(enabled);
                btn.style.flexGrow = 1;
                btn.style.height = 38;
                btn.style.fontSize = 11;
                btn.style.unityFontStyleAndWeight = FontStyle.Bold;
                btn.style.backgroundColor = enabled ? bg : new Color(0.12f, 0.14f, 0.18f, 0.9f);
                btn.style.color = enabled ? fg : new Color(0.46f, 0.52f, 0.58f);
                btn.style.borderTopWidth = 1; btn.style.borderBottomWidth = 1;
                btn.style.borderLeftWidth = 1; btn.style.borderRightWidth = 1;
                Color bc = enabled ? new Color(fg.r, fg.g, fg.b, 0.35f) : new Color(1f, 1f, 1f, 0.06f);
                btn.style.borderTopColor = bc; btn.style.borderBottomColor = bc;
                btn.style.borderLeftColor = bc; btn.style.borderRightColor = bc;
                btn.style.borderTopLeftRadius = 6; btn.style.borderTopRightRadius = 6;
                btn.style.borderBottomLeftRadius = 6; btn.style.borderBottomRightRadius = 6;
                btn.style.marginTop = 0; btn.style.marginBottom = 0;
                return btn;
            }

            // Free prototype dyno run (zero materials required)
            bool runEnabled = ew.TestRunning || b.CanRun;
            var runBtn = PrimaryBtn(ew.TestRunning ? "STOP TEST" : "TEST RUN",
                runEnabled,
                ew.TestRunning ? new Color(0.64f, 0.16f, 0.15f) : new Color(0.08f, 0.48f, 0.34f),
                Color.white,
                () => Mutate(() => ew.SetRunning(!ew.TestRunning)));
            runBtn.style.marginRight = 8;
            actions.Add(runBtn);

            bool craftEnabled = b.IsMechanicallyValid && costOk;
            string craftCaption = !b.IsMechanicallyValid ? "FAULT"
                : !costOk ? "MISSING MATERIALS"
                : "CRAFT ENGINE";
            var craftBtn = PrimaryBtn(craftCaption, craftEnabled,
                new Color(0.08f, 0.42f, 0.52f), Color.white,
                () => Mutate(() => { ew.TryCraftEngine(out _); _ewTab = 1; }));
            actions.Add(craftBtn);
            right.Add(actions);

            body.Add(right);
            win.Add(body);
            scrim.Add(win);
            return scrim;
        }

        private static VisualElement GenericPanel(GridBlock block)
        {
            var p = T.MachinePanel();
            var (hdr, _, _, _) = T.HeaderRow(block.blockName, "INFO", T.AccentCyan);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(T.StatRow("❤", "Integrity", $"{block.currentHP:0} / {block.maxHP:0}", IntegrityColor(block)));
            p.Add(T.StatRow("⚖", "Mass", MassFormat.Format(block.TotalMass), T.AccentCyan));
            if (block.PowerDraw > 0)   p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(block.PowerDraw), T.AccentGold));
            if (block.PowerOutput > 0) p.Add(T.StatRow("🔌", "Power Out", PowerFormat.Watts(block.PowerOutput), T.AccentGreen));
            AddThermalRow(p, block);
            IndustrialTheme.Frame(p);
            return p;
        }

        /// <summary>Integrity value colour: green when sound, amber when cracked, red when failing.</summary>
        private static Color IntegrityColor(GridBlock block)
        {
            float d = block.Damage01;
            return d < 0.25f ? T.AccentGreen : d < 0.6f ? T.AccentAmber : T.AccentRed;
        }

        /// <summary>Block temperature and thermal band (9.30.0). Roadmap 5.1 item 8:
        /// "every grid block has a heat tolerance value shown in its description".</summary>
        private static void AddThermalRow(VisualElement panel, GridBlock block)
        {
            if (block == null || block.Grid == null) return;
            var thermal = block.Grid.GetComponent<VoxelEngine.Thermal.GridThermalSystem>();
            float temp = thermal != null ? thermal.TemperatureOf(block) : VoxelEngine.Thermal.ThermalRules.FallbackAmbientC;
            float tolerance = VoxelEngine.Thermal.ThermalRules.ToleranceC(block);
            var band = VoxelEngine.Thermal.ThermalRules.Band(temp, tolerance);
            string label = VoxelEngine.Thermal.ThermalRules.BandLabel(band);
            panel.Add(T.StatRow("🌡", "Temperature", $"{temp:0} °C · {label}", VoxelEngine.Thermal.ThermalRules.BandColor(band)));
            // Tolerance is per block family (9.31.0): glass and electronics fail first,
            // hull plate at 800 °C, machinery is built hot, intact shields ablate.
            panel.Add(T.StatRow("🔥", "Heat Tolerance",
                $"{tolerance:0} °C · {VoxelEngine.Thermal.ThermalRules.ToleranceFamily(block)}", T.TextSecondary));
            if (block is VoxelEngine.Thermal.IHeatSourceBlock source && source.SelfHeatC > 1f)
                panel.Add(T.StatRow("♨", "Heat Output",
                    $"+{source.SelfHeatC:0} °C self · +{source.NeighbourHeatC:0} °C neighbours", T.AccentAmber));
            AddCompartmentRows(panel, block);
        }

        /// <summary>
        /// What the concealed space around this block is doing to it (roadmap 5.1 item 14).
        /// Only appears for blocks that are actually welded into a volume — under an open
        /// hatch there is nothing to report, which is the point of the system.
        /// </summary>
        private static void AddCompartmentRows(VisualElement panel, GridBlock block)
        {
            if (panel == null || block == null || block.Grid == null) return;
            var pressure = block.Grid.GetComponent<VoxelEngine.Pressure.GridPressureSystem>();
            var room = pressure != null ? pressure.RoomAtCell(block.GridPos) : null;
            if (room == null || !room.IsSealed) return;

            var band = room.Band;
            var color = VoxelEngine.Thermal.ThermalRules.BandColor(band);
            panel.Add(T.StatRow("🏠", "Compartment Air",
                $"{room.AirTemperatureC:0} °C · {VoxelEngine.Thermal.ThermalRules.RoomBandLabel(band)}", color));
            if (room.ExhaustLoad01 > 0.02f)
                panel.Add(T.StatRow("💨", "Trapped Exhaust",
                    $"{room.ExhaustLoad01 * 100f:0}% · {room.ExhaustHeatC:0} °C of stream",
                    room.ExhaustLoad01 > 0.5f ? T.AccentRed : T.AccentAmber));
            if (room.IsOverheating)
                panel.Add(T.Muted("This volume cannot clear its own heat. Vent the room, open a hatch, or fit an Exhaust Scrubber — the space destroys what is inside it at "
                    + $"{VoxelEngine.Thermal.ThermalRules.RoomDamageHeatC:0} °C above the outside air."));
        }

        // ── EXHAUST SCRUBBER ─────────────────────────────────────────────────
        private static VisualElement ScrubberPanel(VoxelEngine.Pressure.GridExhaustScrubber scrub)
        {
            var p = T.MachinePanel();
            p.style.width = 440;

            var room = scrub.ServicedRoom;
            bool online = scrub.HasPower;
            string state = !scrub.Enabled ? "OFF" : !online ? "NO POWER" : scrub.Status;
            Color stateColor = !scrub.Enabled ? T.AccentDim
                : !online ? T.AccentRed
                : scrub.IsWorking ? T.AccentAmber : T.AccentGreen;

            var (hdr, _, _, _) = T.HeaderRow("◈ " + scrub.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!scrub.Enabled || !online ? 0 : scrub.IsWorking ? 2 : 1));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Sealed Compartment"));
            if (room == null)
            {
                p.Add(T.Muted("No sealed room detected. Enclose the scrubber with airtight blocks and keep every door shut — an open engine bay needs no scrubber."));
            }
            else
            {
                var band = room.Band;
                p.Add(T.StatRow("🌡", "Air Temperature",
                    $"{room.AirTemperatureC:0} °C · {VoxelEngine.Thermal.ThermalRules.RoomBandLabel(band)}",
                    VoxelEngine.Thermal.ThermalRules.BandColor(band)));
                p.Add(T.StatRow("💨", "Trapped Exhaust", $"{room.ExhaustLoad01 * 100f:0}%",
                    room.ExhaustLoad01 > 0.5f ? T.AccentRed : T.AccentAmber));
                p.Add(T.StatRow("O₂", "Oxygen", $"{room.OxygenLitres:0} / {room.CapacityLitres:0} L",
                    room.IsBreathable ? T.AccentBlue : T.AccentRed));
                p.Add(T.StatRow("◻", "Volume", $"{room.Cells.Count} cells · {room.VolumeM3:0} m³", T.TextSecondary));

                var (bar, fill) = T.ProgressBar(Mathf.Clamp01(room.RoomRiseC
                    / VoxelEngine.Thermal.ThermalRules.RoomMaxRiseC),
                    VoxelEngine.Thermal.ThermalRules.BandColor(band), 8, true);
                bar.style.marginTop = 4;
                bar.style.marginBottom = 6;
                p.Add(bar);

                p.Add(T.Muted(room.RoomRiseC < 2f && room.ExhaustHeatC < 5f
                    ? "Compartment is clear. The unit idles and draws no work."
                    : $"Clearing {room.RoomRiseC:0} °C of trapped heat at {scrub.HeatExtractionCPerSecond:0} °C/s."));

                // Live refresh keeps the gauge honest while the unit works.
                p.schedule.Execute(() =>
                {
                    if (p.panel == null || scrub == null) return;
                    var live = scrub.ServicedRoom;
                    if (live == null) return;
                    fill.style.width = Length.Percent(Mathf.Clamp01(live.RoomRiseC
                        / VoxelEngine.Thermal.ThermalRules.RoomMaxRiseC) * 100f);
                }).Every(200);
            }

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Scrub Mode"));
            var modeRow = Row();
            modeRow.Add(ScrubModeButton(scrub, VoxelEngine.Pressure.ScrubMode.Scrub, "⬇ SCRUB", T.AccentCyan));
            modeRow.Add(ScrubModeButton(scrub, VoxelEngine.Pressure.ScrubMode.Idle, "❙❙ IDLE", T.AccentDim));
            p.Add(modeRow);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Tuning"));
            p.Add(SliderRow("Air Changes / Minute", scrub.airChangesPerMinute, 1f, 60f,
                v => scrub.airChangesPerMinute = v, "1 ACP", "60 ACP"));
            p.Add(SliderRow("Scrub Efficiency", scrub.scrubEfficiency, 0.2f, 1f,
                v => scrub.scrubEfficiency = v, "20 %", "100 %"));
            // The air-change rating scales with the compartment, so on a big room it demands more
            // than the feed line carries. Setting the line's rate here makes the unit run slower
            // and say "Supply Limited" instead of quietly starving the room it is meant to clear.
            p.Add(SliderRow("Feed Line Flow", scrub.supplyFlowLitresPerSecond, 0f, 12000f,
                v => scrub.supplyFlowLitresPerSecond = v, "unlimited", "12 000 L/s"));
            p.Add(T.StatRow("◍", "Moving",
                $"{scrub.LitresPerSecond:0} L/s"
                + (scrub.SupplyHeadroom01 < 0.995f
                    ? $" · {scrub.SupplyHeadroom01 * 100f:0}% of the rating (line limited)"
                    : " · full rating"),
                scrub.SupplyHeadroom01 < 0.995f ? T.AccentAmber : T.AccentGreen));

            p.Add(T.Spacer(4));
            var powerRow = Row();
            powerRow.Add(T.SmallButton(scrub.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                scrub.Enabled = !scrub.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }));
            p.Add(powerRow);
            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(scrub.PowerDraw), T.AccentGold));

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Heat and foul gas leave overboard; the vacated air volume is replaced from the gas "
                + "network through the vent ports. On an airless world with no piped oxygen, scrubbing also "
                + "lowers room pressure — cool a compartment and you may need the Air Vent to hold it up."));
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── GAS VENT (dump end of a run) ──────────────────────────────────────
        private static VisualElement VentDumpPanel(VoxelEngine.Gas.GasVent vent)
        {
            var p = T.MachinePanel();
            p.style.width = 440;

            bool open2 = vent.IsOpen;
            string state = !vent.Enabled ? "OFF" : !open2 ? "SHUT"
                : vent.HasPower ? "EXTRACTING" : "DRAFT ONLY";
            Color stateColor = !vent.Enabled ? T.AccentDim
                : !open2 ? T.AccentDim
                : vent.HasPower ? T.AccentGreen : T.AccentAmber;

            var (hdr, _, _, _) = T.HeaderRow("◈ " + vent.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!vent.Enabled ? 0 : !open2 ? 1 : vent.HasPower ? 2 : 1));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Disposal"));
            p.Add(T.StatRow("↯", "Flow Out", $"{vent.CurrentFlow:0} L/s", T.AccentCyan));
            var (bar, fill) = T.ProgressBar(vent.Flow01, T.AccentCyan, 8, true);
            bar.style.marginTop = 4; bar.style.marginBottom = 6;
            p.Add(bar);
            p.Add(T.StatRow("∑", "Destroyed", $"{vent.TotalDumped:0} L", T.TextSecondary));
            p.Add(T.StatRow("◍", "Last Gas",
                vent.LastGas == VoxelEngine.Gas.GasType.None ? "—" : vent.LastGas.ToString(), T.AccentAmber));

            var room = vent.RoomSide;
            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Terminus"));
            p.Add(T.Muted(room == null
                ? "Open to space: everything this vent takes is gone for good and the run stays clear."
                : $"Set into a sealed compartment ({room.Cells.Count} cells, {room.VolumeM3:0} m³): the gas is moved out of "
                    + "the pipes and into this room's air — exhaust will foul it, oxygen will help it."));
            if (room != null && room.IsSealed)
            {
                // The room model is what limits the sleeve, not the fan: say so in its own units.
                float cap = room.CapacityLitres;
                p.Add(T.StatRow("◍", "Room Metering",
                    $"{vent.EffectiveFlow:0} L/s · {VoxelEngine.Pressure.VentilationRules.AirChangesPerMinute(vent.EffectiveFlow, cap):0.0} ACP"
                    + (vent.EffectiveFlow < vent.RatedFlow - 0.05f ? " (capped by the room)" : " (uncapped)"),
                    vent.EffectiveFlow < vent.RatedFlow - 0.05f ? T.AccentAmber : T.AccentGreen));
            }

            p.schedule.Execute(() =>
            {
                if (p.panel == null || vent == null) return;
                fill.style.width = Length.Percent(Mathf.Clamp01(vent.Flow01) * 100f);
            }).Every(200);

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Louvres"));
            var modeRow = Row();
            modeRow.Add(VentModeButton(vent, true, "OPEN", T.AccentGreen));
            modeRow.Add(VentModeButton(vent, false, "SHUT", T.AccentDim));
            p.Add(modeRow);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Tuning"));
            p.Add(SliderRow("Draft Flow (unpowered)", vent.draftFlowLitresPerSecond, 0f, 500f,
                v => vent.draftFlowLitresPerSecond = v, "0 L/s", "500 L/s"));
            p.Add(SliderRow("Extractor Flow", vent.forcedFlowLitresPerSecond, 10f, 12000f,
                v => vent.forcedFlowLitresPerSecond = v, "10 L/s", "12 000 L/s"));

            var ventScaleRow = Row();
            ventScaleRow.Add(T.SmallButton("AUTO-SCALE", () =>
            {
                vent.autoScaleFlow = true;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, vent.autoScaleFlow ? T.AccentCyan : T.BgSlot));
            ventScaleRow.Add(T.SmallButton("FIXED", () =>
            {
                vent.autoScaleFlow = false;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, !vent.autoScaleFlow ? T.AccentAmber : T.BgSlot));
            ventScaleRow.Add(T.Muted(vent.autoScaleFlow ? "held down to the room" : "rating taken exactly"));
            p.Add(ventScaleRow);

            p.Add(T.Spacer(4));
            var powerRow = Row();
            powerRow.Add(T.SmallButton(vent.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                vent.Enabled = !vent.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }));
            p.Add(powerRow);
            p.Add(T.StatRow("⚡", "Power Use", PowerFormat.Watts(vent.PowerDraw), T.AccentGold));

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Storage first, disposal second: a tank on the run is filled before the vent sees any "
                + "gas, so a line that ends in a tank never leaks to the wind. A power cut drops the unit to its "
                + "draft rate instead of trapping the exhaust — the engine keeps running, the plume just thickens."));
            IndustrialTheme.Frame(p);
            return p;
        }

        
        // ── FLARE STACK / WASTE-HEAT RECOVERY ─────────────────────────────────
        private static VisualElement FlareStackPanel(VoxelEngine.Gas.GridFlareStack flare)
        {
            var p = T.MachinePanel();
            p.style.width = 460;

            string state = !flare.Enabled ? "OFF" : !flare.IsOpen ? "SHUT"
                : flare.OxygenStarved ? "NO OXYGEN"
                : flare.BurnLoad01 > 0.01f ? (flare.wasteHeatRecovery ? "POWER RECOVERY" : "FLARING")
                : "PILOT FLAME";

            Color stateColor = !flare.Enabled ? T.AccentDim
                : !flare.IsOpen ? T.AccentDim
                : flare.OxygenStarved ? T.AccentRed
                : flare.BurnLoad01 > 0.01f ? (flare.wasteHeatRecovery ? T.AccentGold : T.AccentOrange)
                : T.AccentGreen;

            var (hdr, _, _, _) = T.HeaderRow("🔥 " + flare.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!flare.Enabled || flare.OxygenStarved ? 0 : flare.BurnLoad01 > 0.01f ? 2 : 1));
            p.Add(T.Spacer(4));

            p.Add(GridUIHelpers.SectionTitle("Thermal Disposal & Flaring"));
            p.Add(T.StatRow("🔥", "Burn Load", $"{flare.BurnLoad01 * 100f:0}%", flare.BurnLoad01 > 0.01f ? T.AccentOrange : T.TextSecondary));
            var (bar, fill) = T.ProgressBar(flare.BurnLoad01, T.AccentOrange, 8, true);
            bar.style.marginTop = 4; bar.style.marginBottom = 6;
            p.Add(bar);

            p.Add(T.StatRow("💧", "Liquid Flare", $"{flare.CurrentLiquidFlow:0.0} L/s · total {flare.TotalLiquidBurned:0} L", T.AccentAmber));
            if (flare.HasBurnedLiquid)
                p.Add(T.StatRow("⚗", "Last Liquid", flare.LastLiquid.DisplayName(), flare.LastLiquid.Color()));

            p.Add(T.StatRow("💨", "Gas Flare", $"{flare.CurrentGasFlow:0} L/s · total {flare.TotalGasBurned:0} L", T.AccentCyan));
            if (flare.LastGas != VoxelEngine.Gas.GasType.None)
                p.Add(T.StatRow("◌", "Last Gas", flare.LastGas.ToString(), T.AccentCyan));

            p.schedule.Execute(() =>
            {
                if (p.panel == null || flare == null) return;
                fill.style.width = Length.Percent(Mathf.Clamp01(flare.BurnLoad01) * 100f);
            }).Every(200);

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Waste-Heat Power Recovery"));
            var recRow = Row();
            recRow.Add(T.SmallButton(flare.wasteHeatRecovery ? "RECOVERY: ONLINE" : "RECOVERY: OFF", () =>
            {
                flare.wasteHeatRecovery = !flare.wasteHeatRecovery;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, flare.wasteHeatRecovery ? T.AccentGold : T.BgSlot));
            recRow.Add(T.Muted(flare.wasteHeatRecovery ? "20% thermal → electricity" : "flaring to atmosphere"));
            p.Add(recRow);

            if (flare.wasteHeatRecovery)
                p.Add(T.StatRow("⚡", "Recovered Power", PowerFormat.Watts(flare.CurrentWattsGenerated), T.AccentGold));

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Atmosphere & Combustion"));
            var room = flare.RoomSide;
            if (room != null && room.IsSealed)
            {
                p.Add(T.StatRow("🫁", "Compartment O₂", $"{room.CombustionAirAtm:0.00} atm",
                    flare.OxygenStarved ? T.AccentRed : T.AccentAmber));
                p.Add(T.StatRow("🌡", "Room Temp", $"{room.AirTemperatureC:0}°C", T.AccentRed));
            }
            else
            {
                p.Add(T.StatRow("🌐", "Intake", "Atmosphere / Open Space", T.AccentGreen));
            }

            p.Add(T.StatRow("♨", "Heat Output", $"+{flare.SelfHeatC:0}°C casing · +{flare.NeighbourHeatC:0}°C ambient", T.AccentOrange));

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Controls"));
            var ctrlRow = Row();
            ctrlRow.Add(T.SmallButton(flare.open ? "FLARE: IGNITED" : "FLARE: SHUT", () =>
            {
                flare.open = !flare.open;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, flare.open ? T.AccentGreen : T.AccentDim));

            ctrlRow.Add(T.SmallButton(flare.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                flare.Enabled = !flare.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }));
            p.Add(ctrlRow);

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Run terminator for excess petroleum cuts and off-gases. Destroys surplus fractions "
                + "so distillation never stops. Waste heat recovery generator converts burn energy into electric power."));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static Button VentModeButton(VoxelEngine.Gas.GasVent vent, bool open, string label, Color accent)
        {
            var btn = T.SmallButton(label, () =>
            {
                vent.open = open;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, vent.open == open ? accent : T.BgSlot);
            btn.style.marginRight = 6;
            return btn;
        }

        private static Button ScrubModeButton(VoxelEngine.Pressure.GridExhaustScrubber scrub,
            VoxelEngine.Pressure.ScrubMode mode, string label, Color accent)
        {
            var btn = T.SmallButton(label, () =>
            {
                scrub.mode = mode;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, scrub.mode == mode ? accent : T.BgSlot);
            btn.style.marginRight = 6;
            return btn;
        }

        // ── AIR VENT / ROOM PRESSURE ─────────────────────────────────────────
        private static VisualElement AirVentPanel(VoxelEngine.Pressure.GridAirVent vent)
        {
            var p = T.MachinePanel();
            p.style.width = 440;

            var room = vent.ServicedRoom;
            bool online = vent.HasPower;
            string state = !vent.Enabled ? "OFF" : !online ? "NO POWER" : vent.Status;
            Color stateColor = !vent.Enabled ? T.AccentDim
                : !online ? T.AccentRed
                : vent.IsWorking ? T.AccentCyan : T.AccentGreen;

            var (hdr, _, _, _) = T.HeaderRow("◉ " + vent.SourceName, state, stateColor);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!vent.Enabled || !online ? 0 : vent.IsWorking ? 2 : 1));
            p.Add(T.Spacer(4));

            // Live room telemetry.
            p.Add(GridUIHelpers.SectionTitle("Sealed Compartment"));
            if (room == null)
            {
                p.Add(T.Muted("No sealed room detected. Enclose the vent with airtight blocks and keep every door shut to form a pressure hull."));
            }
            else
            {
                Color pressureColor = room.IsBreathable ? T.AccentGreen
                    : room.PressureAtm > 0.02f ? T.AccentAmber : T.AccentRed;

                p.Add(T.StatRow("◈", "Status", room.StatusLabel, pressureColor));
                p.Add(T.StatRow("⇡", "Pressure", $"{room.PressureAtm * 100f:0} %", pressureColor));
                p.Add(T.StatRow("▣", "Volume", $"{room.VolumeM3:0} m³", T.AccentCyan));
                p.Add(T.StatRow("O₂", "Oxygen", $"{room.OxygenLitres:0} / {room.CapacityLitres:0} L", T.AccentBlue));
                p.Add(T.StatRow("☍", "Outside", room.Ambient.IsOxygenBearing
                        ? $"{room.Ambient.PressureAtm * 100f:0} % breathable"
                        : room.Ambient.PressureAtm > 0.01f
                            ? $"{room.Ambient.PressureAtm * 100f:0} % inert"
                            : "vacuum",
                    room.Ambient.IsOxygenBearing ? T.AccentGreen : T.AccentDim));
                p.Add(T.StatRow("☺", "Occupants", room.Occupants.ToString(),
                    room.Occupants > 0 ? T.AccentAmber : T.TextSecondary));

                var (bar, fill) = T.ProgressBar(room.Fill01, pressureColor, 8, true);
                bar.style.marginTop = 4;
                bar.style.marginBottom = 6;
                p.Add(bar);

                // Live refresh keeps the gauge honest while the vent charges the room.
                p.schedule.Execute(() =>
                {
                    if (p.panel == null || vent == null) return;
                    var live = vent.ServicedRoom;
                    if (live == null) return;
                    fill.style.width = Length.Percent(Mathf.Clamp01(live.Fill01) * 100f);
                }).Every(200);
            }

            p.Add(T.Spacer(6));
            p.Add(GridUIHelpers.SectionTitle("Vent Mode"));

            var modeRow = Row();
            modeRow.Add(ModeButton(vent, VoxelEngine.Pressure.VentMode.Pressurise, "⬆ PRESSURISE", T.AccentGreen));
            modeRow.Add(ModeButton(vent, VoxelEngine.Pressure.VentMode.Depressurise, "⬇ DEPRESSURISE", T.AccentAmber));
            modeRow.Add(ModeButton(vent, VoxelEngine.Pressure.VentMode.Idle, "❙❙ IDLE", T.AccentDim));
            p.Add(modeRow);
            p.Add(T.Spacer(6));

            p.Add(GridUIHelpers.SectionTitle("Tuning"));
            p.Add(SliderRow("Target Pressure", vent.targetPressureAtm, 0.2f, 1.2f,
                v => vent.targetPressureAtm = v, "0.2 atm", "1.2 atm"));
            // The authored figure used to top out at 80 L/s, which is a closet-sized number: a
            // hangar cannot be charged at any rate the slider could reach. The scale is wide
            // now and the honest ceiling is the shared ventilation clamp, so the panel prints
            // what the unit is actually moving rather than a number the block ignores.
            p.Add(SliderRow("Flow Rate", vent.flowLitresPerSecond, 4f, 2000f,
                v => vent.flowLitresPerSecond = v, "4 L/s", "2 000 L/s"));
            p.Add(T.StatRow("◍", "Effective",
                $"{vent.EffectiveFlowLitresPerSecond:0} L/s · {vent.AirChangesPerMinute:0.0} ACP"
                + (vent.autoScaleFlow ? (vent.EffectiveFlowLitresPerSecond > vent.flowLitresPerSecond + 0.05f
                        ? " (scaled up for the room)" : " (at authored rate)")
                    : " (pinned)"),
                vent.autoScaleFlow && vent.EffectiveFlowLitresPerSecond > vent.flowLitresPerSecond + 0.05f
                    ? T.AccentCyan : T.AccentDim));

            var scaleRow = Row();
            scaleRow.Add(T.SmallButton("AUTO-SCALE", () =>
            {
                vent.autoScaleFlow = true;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, vent.autoScaleFlow ? T.AccentCyan : T.BgSlot));
            scaleRow.Add(T.SmallButton("FIXED", () =>
            {
                vent.autoScaleFlow = false;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, !vent.autoScaleFlow ? T.AccentAmber : T.BgSlot));
            scaleRow.Add(T.Muted(vent.autoScaleFlow
                ? (vent.HasPipedSupply ? "scaling against the room" : "no gas line — pinned to the rating")
                : "no scaling, no clamp"));
            p.Add(scaleRow);

            p.Add(T.Spacer(4));
            var powerRow = Row();
            powerRow.Add(T.SmallButton(vent.Enabled ? "Turn OFF" : "Turn ON", () =>
            {
                vent.Enabled = !vent.Enabled;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, vent.Enabled ? T.AccentRed : T.AccentGreen));
            p.Add(powerRow);

            p.Add(T.Spacer(4));
            p.Add(T.Muted("Oxygen reaches this vent through GAS PIPES only — run a pipe from an oxygen tank to one of the vent's gas ports. Depressurising pumps the room back into those tanks before a spacewalk."));
            IndustrialTheme.Frame(p);
            return p;
        }

        private static Button ModeButton(VoxelEngine.Pressure.GridAirVent vent,
            VoxelEngine.Pressure.VentMode mode, string label, Color accent)
        {
            var btn = T.SmallButton(label, () =>
            {
                vent.mode = mode;
                VoxelEngine.UI.GameUIController.Instance?.RefreshCurrentPanel();
            }, vent.mode == mode ? accent : T.BgSlot);
            btn.style.marginRight = 6;
            return btn;
        }

        private static VisualElement Row()
        {
            var r = new VisualElement();
            r.style.flexDirection = FlexDirection.Row;
            r.style.alignItems = Align.Center;
            return r;
        }

        // ── CARGO DROP HATCH (17.24.0-dev) ──────────────────────────────────────
        private static VisualElement DropHatchPanel(GridCargoDropHatch dh, MachineUIs.SlotBuilder slot)
        {
            dh.EnsureContainers();
            var p = T.MachinePanel();
            p.style.width = 470;

            bool dropping = dh.Enabled && dh.hatchOpen && dh.Open01 >= 0.65f && !dh.container.IsEmpty();
            string status = !dh.Enabled ? "DISABLED"
                : dropping ? "DROPPING"
                : dh.hatchOpen ? "BAY OPEN"
                : "CLOSED";
            Color statusCol = !dh.Enabled ? T.AccentRed
                : dropping ? T.AccentGreen
                : dh.hatchOpen ? T.AccentGold
                : T.TextMuted;

            var title = string.IsNullOrWhiteSpace(dh.blockName) || dh.blockName == "Armor Block"
                ? "Cargo Drop Hatch"
                : dh.blockName;
            var (hdr, _, _, _) = T.HeaderRow($"🪂 {title}", status, statusCol);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!dh.Enabled ? 0 : dh.hatchOpen ? 2 : 1));

            p.Add(GridUIHelpers.WeightCapHeader(dh.CurrentMassKg, dh.maxMassKg));
            var segTrack = LcdHudTheme.CreateSegmentTrack(14, out var segs, height: 9f);
            segTrack.style.marginTop = 2;
            p.Add(segTrack);
            LcdHudTheme.AnimateSegments(segs, dh.Fill01, dh.Fill01 >= 0.99f ? T.AccentRed : T.AccentGold);
            p.Add(T.StatRow("📦", "Total Dropped", $"{dh.TotalDroppedCount:N0} items", T.AccentCyan));
            p.Add(T.StatRow("🚪", "Bay Doors", $"{dh.Open01 * 100f:0}% ({(dh.hatchOpen ? "OPEN" : "SHUT")})",
                dh.hatchOpen ? T.AccentGreen : T.TextSecondary));
            p.Add(T.Spacer(6));

            // ── Primary Hatch Controls ──
            p.Add(GridUIHelpers.SectionTitle("Bay Door & Auto-Pull Controls"));
            var ctrlRow = new VisualElement();
            ctrlRow.style.flexDirection = FlexDirection.Row;
            ctrlRow.style.flexWrap = Wrap.Wrap;
            ctrlRow.style.alignItems = Align.Center;
            ctrlRow.style.marginBottom = 6;

            var doorBtn = T.SmallButton(dh.hatchOpen ? "🚪 CLOSE HATCH" : "🚪 OPEN HATCH", () =>
            {
                dh.ToggleHatchOpen();
            }, dh.hatchOpen ? T.AccentAmber : T.AccentGreen);
            doorBtn.style.marginRight = 6;
            doorBtn.style.marginBottom = 4;
            ctrlRow.Add(doorBtn);

            var pullBtn = T.SmallButton(dh.autoPullFromGrid ? "Auto-Pull: ON" : "Auto-Pull: OFF", () =>
            {
                dh.autoPullFromGrid = !dh.autoPullFromGrid;
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(dh);
                VoxelEngine.UI.GameUIController.Instance?.RequestRefresh();
            }, dh.autoPullFromGrid ? T.AccentCyan : T.BgSlot);
            pullBtn.style.marginRight = 6;
            pullBtn.style.marginBottom = 4;
            ctrlRow.Add(pullBtn);

            var autoDoorBtn = T.SmallButton(
                dh.autoOpenWithFilter ? "Auto-Open Hatch on Filter: ON" : "Auto-Open Hatch on Filter: OFF",
                () => dh.ToggleAutoOpenWithFilter(),
                dh.autoOpenWithFilter ? T.AccentGold : T.BgSlot);
            autoDoorBtn.style.marginBottom = 4;
            ctrlRow.Add(autoDoorBtn);
            p.Add(ctrlRow);

            // ── 4 Toggleable Multi-Item Filters (only one active at once) ──
            var filterHeaderRow = new VisualElement();
            filterHeaderRow.style.flexDirection = FlexDirection.Row;
            filterHeaderRow.style.alignItems = Align.Center;
            filterHeaderRow.style.marginTop = 4;
            filterHeaderRow.style.marginBottom = 4;
            var filterTitle = GridUIHelpers.SectionTitle("4 Toggleable Export Filters (1 Active Max)");
            filterTitle.style.flexGrow = 1;
            filterHeaderRow.Add(filterTitle);

            var allOffBtn = T.SmallButton("ALL OFF", () => dh.SetActiveFilter(-1),
                dh.activeFilterIndex < 0 ? T.AccentRed : T.BgSlot);
            filterHeaderRow.Add(allOffBtn);
            p.Add(filterHeaderRow);

            for (int i = 0; i < GridCargoDropHatch.FilterCount; i++)
            {
                int filterIdx = i;
                var preset = dh.GetFilter(filterIdx);
                bool isActive = dh.activeFilterIndex == filterIdx;

                var card = T.Card();
                card.style.marginBottom = 6;
                card.style.flexDirection = FlexDirection.Column;
                if (isActive) T.Border(card, 1, T.AccentGreen);

                var topRow = new VisualElement();
                topRow.style.flexDirection = FlexDirection.Row;
                topRow.style.alignItems = Align.Center;
                topRow.style.flexWrap = Wrap.Wrap;

                var toggleBtn = T.SmallButton(isActive ? $"● F{filterIdx + 1}: ACTIVE" : $"○ F{filterIdx + 1}: OFF", () =>
                {
                    dh.ToggleFilter(filterIdx);
                }, isActive ? T.AccentGreen : T.BgSlot);
                toggleBtn.style.marginRight = 6;
                toggleBtn.style.minWidth = 104;
                topRow.Add(toggleBtn);

                var nameField = new TextField { value = preset.label ?? $"Filter {filterIdx + 1}" };
                nameField.style.width = 115;
                nameField.style.marginRight = 6;
                nameField.RegisterValueChangedCallback(e =>
                {
                    preset.label = e.newValue;
                    VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(dh);
                });
                nameField.RegisterCallback<FocusInEvent>(_ => PortConfigHud.IsAnyDropdownOpen = true);
                nameField.RegisterCallback<FocusOutEvent>(_ => PortConfigHud.IsAnyDropdownOpen = false);
                topRow.Add(nameField);

                var allItemsBtn = T.SmallButton(preset.matchAllItems ? "All Items: ON" : "All Items: OFF", () =>
                {
                    preset.matchAllItems = !preset.matchAllItems;
                    VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(dh);
                    VoxelEngine.UI.GameUIController.Instance?.RequestRefresh();
                }, preset.matchAllItems ? T.AccentGold : T.BgSlot);
                allItemsBtn.style.marginRight = 6;
                topRow.Add(allItemsBtn);

                var editBtn = T.SmallButton("Edit Items...", () =>
                {
                    var root = card.panel?.visualTree;
                    if (root != null)
                    {
                        preset.ResolveSavedIds();
                        ItemFilterDialog.OpenList(
                            root,
                            $"Drop Hatch · Filter {filterIdx + 1} ({preset.label})",
                            "Search or shift-click inventory items to include in this filter preset.",
                            () =>
                            {
                                preset.ResolveSavedIds();
                                return preset.items;
                            },
                            item =>
                            {
                                preset.AddItem(item);
                                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(dh);
                            },
                            item =>
                            {
                                preset.RemoveItem(item);
                                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(dh);
                            },
                            () => VoxelEngine.UI.GameUIController.Instance?.RequestRefresh());
                    }
                }, T.AccentCyan);
                topRow.Add(editBtn);

                card.Add(topRow);
                card.Add(T.Spacer(3));
                card.Add(T.Muted($"Matches: {preset.SummaryText()}"));
                p.Add(card);
            }

            p.Add(T.Spacer(4));
            p.Add(GridUIHelpers.SectionTitle("Hatch Drop Buffer"));
            var grid = T.SlotGrid(6);
            for (int i = 0; i < dh.container.Size; i++)
                grid.Add(slot(dh.container, i, dh.container.GetSlot(i), false, true));
            p.Add(grid);

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(dh.Grid), T.AccentCyan));
            IndustrialTheme.Frame(p);
            return p;
        }

        // ── GRID RECEIVING CHUTE (17.24.0-dev) ──────────────────────────────────
        private static VisualElement GridReceivingChutePanel(GridReceivingChute grc, MachineUIs.SlotBuilder slot)
        {
            grc.EnsureContainers();
            var p = T.MachinePanel();
            p.style.width = 460;

            string status = !grc.Enabled ? "DISABLED"
                : grc.Fill01 >= 0.99f ? "FULL"
                : "CATCHING";
            Color statusCol = !grc.Enabled ? T.AccentRed
                : grc.Fill01 >= 0.99f ? T.AccentAmber
                : T.AccentGreen;

            var title = string.IsNullOrWhiteSpace(grc.blockName) || grc.blockName == "Armor Block"
                ? "Grid Receiving Chute"
                : grc.blockName;
            var (hdr, _, _, _) = T.HeaderRow($"📥 {title}", status, statusCol);
            p.Add(hdr);
            p.Add(IndustrialTheme.HazardDivider());
            p.Add(IndustrialTheme.Lamps(!grc.Enabled ? 0 : grc.Fill01 >= 0.99f ? 1 : 2));

            p.Add(GridUIHelpers.WeightCapHeader(grc.CurrentMassKg, grc.maxMassKg));
            var segTrack = LcdHudTheme.CreateSegmentTrack(14, out var segs, height: 9f);
            segTrack.style.marginTop = 2;
            p.Add(segTrack);
            LcdHudTheme.AnimateSegments(segs, grc.Fill01, grc.Fill01 >= 0.99f ? T.AccentRed : T.AccentCyan);
            p.Add(T.StatRow("📥", "Total Captured", $"{grc.TotalCapturedCount:N0} items", T.AccentCyan));
            p.Add(T.Spacer(6));

            var ctrlRow = new VisualElement();
            ctrlRow.style.flexDirection = FlexDirection.Row;
            ctrlRow.style.alignItems = Align.Center;
            ctrlRow.style.marginBottom = 8;

            var enableBtn = T.SmallButton(grc.Enabled ? "Enabled" : "Disabled", () =>
            {
                grc.Enabled = !grc.Enabled;
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(grc);
                VoxelEngine.UI.GameUIController.Instance?.RequestRefresh();
            }, grc.Enabled ? T.AccentGreen : T.AccentRed);
            enableBtn.style.marginRight = 8;
            ctrlRow.Add(enableBtn);

            var pushBtn = T.SmallButton(grc.autoPushToGridCargo ? "Auto-Push to Grid Cargo: ON" : "Auto-Push to Grid Cargo: OFF", () =>
            {
                grc.autoPushToGridCargo = !grc.autoPushToGridCargo;
                VoxelEngine.Networking.GridStateSync.NotifyLocalInteraction(grc);
                VoxelEngine.UI.GameUIController.Instance?.RequestRefresh();
            }, grc.autoPushToGridCargo ? T.AccentCyan : T.BgSlot);
            ctrlRow.Add(pushBtn);
            p.Add(ctrlRow);

            p.Add(GridUIHelpers.SectionTitle("Captured Hopper Buffer"));
            var grid = T.SlotGrid(6);
            for (int i = 0; i < grc.container.Size; i++)
                grid.Add(slot(grc.container, i, grc.container.GetSlot(i), false, true));
            p.Add(grid);

            p.Add(T.Spacer(6));
            p.Add(T.SmallButton("🛰  Open Ship Terminal",
                () => VoxelEngine.UI.GameUIController.Instance?.OpenGridTerminal(grc.Grid), T.AccentCyan));
            IndustrialTheme.Frame(p);
            return p;
        }
    }
}
