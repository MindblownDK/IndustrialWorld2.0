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
        //  CUSTOM ENGINE — machined engine-room console (19.0.6)
        // ════════════════════════════════════════════════════════════════
        //  Instrument-panel grammar, not a web dashboard: flat anodised faces,
        //  1 px hairlines, inset wells, etched section indices, stamped nameplate,
        //  annunciator lamp, graduated sight glasses and a recessed switchgear
        //  footer. Gauges are Painter2D strokes on the element's own mesh, so a
        //  face costs no GameObjects, no textures and no per-frame allocation.
        private static VisualElement CustomEnginePanel(GridCustomEngine eng)
        {
            var b = eng.LastSheet;
            var s = eng.Spec;
            var air = eng.LastAir;

            // ── Console palette (flat anodised gunmetal / charcoal) ──────
            Color ink       = new(0.043f, 0.055f, 0.075f, 1f);   // #0B0E13 chassis
            Color face      = new(0.055f, 0.070f, 0.090f, 1f);   // #0C1015 faceplate
            Color well      = new(0.033f, 0.043f, 0.058f, 1f);   // inset instrument well
            Color hair      = new(1f, 1f, 1f, 0.075f);
            Color hairLit   = new(1f, 1f, 1f, 0.135f);
            Color txt       = new(0.88f, 0.91f, 0.94f);
            Color txtDim    = new(0.55f, 0.61f, 0.68f);
            Color txtFaint  = new(0.36f, 0.41f, 0.48f);

            // Fluids stay muted and material - amber-ochre diesel, steel-blue water,
            // desaturated teal marine coolant. No neon anywhere on this panel.
            Color fuelTint  = new(0.74f, 0.56f, 0.24f);
            Color waterTint = new(0.40f, 0.56f, 0.70f);
            Color coolTint  = new(0.34f, 0.60f, 0.58f);
            Color ledGreen  = new(0.36f, 0.70f, 0.44f);
            Color ledAmber  = new(0.84f, 0.62f, 0.22f);
            Color ledRed    = new(0.78f, 0.28f, 0.22f);
            Color airTint   = new(0.46f, 0.58f, 0.70f);

            static string F(float v, string fmt) => GridEngineWorks.Fmt(v, fmt);
            // The nameplate formats its own mass. Every other number on this line already
            // comes from the invariant helper above, so the mass must not borrow a
            // general-purpose formatter that can answer with the machine's culture - that
            // mismatch is exactly how one line read "98.8 L ... 9,98 t".
            static string MassText(float kg)
            {
                float abs = kg < 0f ? -kg : kg;
                if (abs < 1f)       return F(kg * 1000f, "0.##") + " g";
                if (abs < 1000f)    return F(kg, "0.##") + " kg";
                if (abs < 1000000f) return F(kg / 1000f, "0.##") + " t";
                return F(kg / 1000000f, "0.##") + " kt";
            }

            // ── Primitive builders ───────────────────────────────────────
            static void Border(VisualElement el, Color c, float w = 1f)
            {
                el.style.borderTopWidth = w; el.style.borderBottomWidth = w;
                el.style.borderLeftWidth = w; el.style.borderRightWidth = w;
                el.style.borderTopColor = c; el.style.borderBottomColor = c;
                el.style.borderLeftColor = c; el.style.borderRightColor = c;
            }
            static void Square(VisualElement el, float r = 2f)
            {
                el.style.borderTopLeftRadius = r; el.style.borderTopRightRadius = r;
                el.style.borderBottomLeftRadius = r; el.style.borderBottomRightRadius = r;
            }
            static Label Text(string value, int size, Color c, bool bold = false)
            {
                var l = new Label(value);
                l.style.fontSize = size;
                l.style.color = c;
                l.style.whiteSpace = WhiteSpace.NoWrap;
                l.style.paddingTop = 0; l.style.paddingBottom = 0;
                l.style.marginTop = 0; l.style.marginBottom = 0;
                if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold;
                return l;
            }
            static VisualElement Hair(Color c)
            {
                var h = new VisualElement();
                h.style.height = 1;
                h.style.flexGrow = 1;
                h.style.backgroundColor = c;
                return h;
            }
            // Etched section index + title + rule to the edge of the face.
            static VisualElement SectionHead(string index, string title, Color dim, Color faint, Color rule)
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                row.style.marginTop = 11; row.style.marginBottom = 7;
                var idx = Text(index, 11, faint, true);
                idx.style.letterSpacing = 0.8f;
                idx.style.marginRight = 6;
                row.Add(idx);
                var ttl = Text(title, 9, dim, true);
                ttl.style.letterSpacing = 1.2f;
                ttl.style.marginRight = 8;
                row.Add(ttl);
                row.Add(Hair(rule));
                return row;
            }
            // Stacks an arc/tick/bar painter onto the element's own mesh. The value is
            // captured once; the element repaints on layout or an explicit MarkDirtyRepaint.
            static void Paint(VisualElement el, System.Action<Painter2D, Rect> draw)
            {
                el.generateVisualContent += ctx =>
                {
                    var p = ctx.painter2D;
                    p.lineWidth = 1f;
                    p.lineCap = LineCap.Butt;
                    p.lineJoin = LineJoin.Miter;
                    draw(p, el.contentRect);
                };
            }
            static void Arc(Painter2D p, Vector2 c, float radius, float a0, float a1, int steps)
            {
                float r0 = a0 * Mathf.Deg2Rad, r1 = a1 * Mathf.Deg2Rad;
                p.BeginPath();
                for (int i = 0; i <= steps; i++)
                {
                    float t = Mathf.Lerp(r0, r1, i / (float)steps);
                    var pt = new Vector2(c.x + Mathf.Cos(t) * radius, c.y + Mathf.Sin(t) * radius);
                    if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
                }
                p.Stroke();
            }
            static void Line(Painter2D p, Vector2 a, Vector2 c)
            {
                p.BeginPath(); p.MoveTo(a); p.LineTo(c); p.Stroke();
            }
            // 0.1 s eased colour/border transitions, so switchgear settles instead of snapping.
            static void Ease(VisualElement el)
            {
                el.style.transitionProperty = new List<StylePropertyName>
                {
                    new("background-color"), new("border-top-color"), new("border-bottom-color"),
                    new("border-left-color"), new("border-right-color"), new("color"),
                };
                el.style.transitionDuration = new List<TimeValue>
                {
                    new(0.1f, TimeUnit.Second), new(0.1f, TimeUnit.Second), new(0.1f, TimeUnit.Second),
                    new(0.1f, TimeUnit.Second), new(0.1f, TimeUnit.Second), new(0.1f, TimeUnit.Second),
                };
                el.style.transitionTimingFunction = new List<EasingFunction>
                {
                    new(EasingMode.EaseOutCubic), new(EasingMode.EaseOutCubic), new(EasingMode.EaseOutCubic),
                    new(EasingMode.EaseOutCubic), new(EasingMode.EaseOutCubic), new(EasingMode.EaseOutCubic),
                };
            }

            // ── Chassis ─────────────────────────────────────────────────
            var root = new VisualElement { name = "CustomEngineConsole" };
            // Two fifths of the viewport, but able to shrink: a hard 560 floor was what
            // made MASSIVE I16 ride over the Equipment panel on a 4:3 Game view. It gives
            // way down to 400 before it would ever touch the dock.
            root.style.width = Mathf.Clamp(Screen.width * 0.38f, 420f, 720f);
            root.style.minWidth = 400;
            root.style.maxWidth = 720;
            root.style.flexGrow = 0;
            root.style.flexShrink = 0;
            root.style.alignSelf = Align.Center;
            root.style.backgroundColor = ink;
            Border(root, new Color(1f, 1f, 1f, 0.10f), 1f);
            Square(root, 3f);
            root.style.paddingLeft = 14; root.style.paddingRight = 14;
            root.style.paddingTop = 12; root.style.paddingBottom = 12;

            // ── Stamped nameplate ───────────────────────────────────────
            var head = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.FlexStart } };
            head.style.paddingBottom = 8;

            var titleCol = new VisualElement { style = { flexGrow = 1, flexShrink = 1 } };
            var title = Text($"{GridEngineWorks.GetScaleLabel(s.scale)} {GridEngineWorks.GetLayoutNote(s.config, s.cylinders)}", 21, txt, true);
            title.style.letterSpacing = 0.6f;
            titleCol.Add(title);
            var specStrip = Text(
                $"{GridEngineWorks.GetScaleDimsLabel(s.scale)} · {F(b.displacementL, "0.#")} L · {s.fuel.DisplayName().ToUpperInvariant()} {eng.FuelProfileTag.ToUpperInvariant()} · {MassText(eng.TotalMass)}",
                11, txtDim);
            specStrip.style.letterSpacing = 0.5f;
            specStrip.style.marginTop = 3;
            titleCol.Add(specStrip);

            // 21.5.0 — how much of the rated figure this loop can actually hold, and the one
            // line that says why when it cannot. Both figures are the sheet's own.
            float heldPct = (1f - eng.ThermalDerate01) * 100f;
            var holdStrip = Text(
                heldPct >= 0.5f
                    ? $"HELD {F(eng.SustainPowerKw, "0")} kW · THERMAL DERATE {F(heldPct, "0")}% · {eng.CoolingModeLabel}"
                    : $"HELD {F(eng.SustainPowerKw, "0")} kW · {F(eng.CoolingHeadroom01 * 100f, "0")}% COOLING HEADROOM",
                10, heldPct >= 0.5f ? ledAmber : txtFaint);
            holdStrip.style.letterSpacing = 0.4f;
            holdStrip.style.marginTop = 2;
            holdStrip.style.whiteSpace = WhiteSpace.Normal;
            titleCol.Add(holdStrip);
            head.Add(titleCol);

            // Annunciator: recessed housing, one lamp, one plain uppercase state word.
            string stateWord;
            Color lamp;
            if (eng.ThermalTripped)                                             { stateWord = "THERMAL TRIP"; lamp = ledRed; }
            else if (eng.CasingTemperatureC >= GridCustomEngine.CriticalTemperatureC) { stateWord = "OVERHEAT"; lamp = ledRed; }
            else if (eng.CasingTemperatureC >= GridCustomEngine.KnockingTemperatureC) { stateWord = "DERATED"; lamp = ledAmber; }
            else if (eng.Running)                                               { stateWord = "RUNNING"; lamp = ledGreen; }
            else if (eng.CoolantStarved)                                        { stateWord = "NO COOLANT"; lamp = ledAmber; }
            else if (eng.OutOfFuel)                                             { stateWord = "OUT OF FUEL"; lamp = ledAmber; }
            else if (b.airStarved)                                              { stateWord = "NO AIR"; lamp = ledAmber; }
            else if (!b.IsMechanicallyValid)                                    { stateWord = "SPEC FAULT"; lamp = ledRed; }
            else                                                                { stateWord = "STANDBY"; lamp = new(0.42f, 0.50f, 0.58f); }

            var annun = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            annun.style.marginLeft = 10;
            annun.style.marginTop = 2;
            var lampWell = new VisualElement();
            lampWell.style.width = 14; lampWell.style.height = 14;
            lampWell.style.backgroundColor = well;
            Border(lampWell, hairLit, 1f);
            Square(lampWell, 2f);
            lampWell.style.justifyContent = Justify.Center;
            lampWell.style.alignItems = Align.Center;
            var lampDot = new VisualElement();
            lampDot.style.width = 6; lampDot.style.height = 6;
            lampDot.style.backgroundColor = lamp;
            lampDot.style.borderTopLeftRadius = 1; lampDot.style.borderTopRightRadius = 1;
            lampDot.style.borderBottomLeftRadius = 1; lampDot.style.borderBottomRightRadius = 1;
            lampWell.Add(lampDot);
            annun.Add(lampWell);
            var stateLbl = Text(stateWord, 11, lamp, true);
            stateLbl.style.letterSpacing = 1.3f;
            stateLbl.style.marginLeft = 6;
            annun.Add(stateLbl);
            head.Add(annun);

            var closeBtn = new Button(() => GameUIController.Instance?.CloseAll()) { text = "×" };
            closeBtn.style.width = 24; closeBtn.style.height = 24;
            closeBtn.style.fontSize = 16;
            closeBtn.style.color = txtFaint;
            closeBtn.style.backgroundColor = Color.clear;
            closeBtn.style.borderTopWidth = 0; closeBtn.style.borderBottomWidth = 0;
            closeBtn.style.borderLeftWidth = 0; closeBtn.style.borderRightWidth = 0;
            closeBtn.style.paddingLeft = 0; closeBtn.style.paddingRight = 0;
            closeBtn.style.paddingTop = 0; closeBtn.style.paddingBottom = 0;
            closeBtn.style.marginLeft = 8;
            Ease(closeBtn);
            closeBtn.RegisterCallback<MouseEnterEvent>(_ => closeBtn.style.color = txt);
            closeBtn.RegisterCallback<MouseLeaveEvent>(_ => closeBtn.style.color = txtFaint);
            head.Add(closeBtn);
            root.Add(head);
            root.Add(Hair(hair));
            root.Add(SectionHead("01", "OUTPUT", txtDim, txtFaint, hair));

            // ── Instruments: tachometer (left) + thermal & intake stack (right) ──
            var instruments = new VisualElement { style = { flexDirection = FlexDirection.Row } };

            float rpmPeak = Mathf.Max(1f, b.peakRpm);
            float rpmNow = eng.Running ? Mathf.Clamp(eng.CurrentRPM, 0f, rpmPeak) : 0f;
            float kwRated = Mathf.Max(0.1f, b.ratedPowerKw);
            float kwNow = eng.Running ? Mathf.Clamp(b.actualPowerKw, 0f, kwRated) : 0f;
            float rpm01 = rpmNow / rpmPeak;
            float kw01 = kwNow / kwRated;

            var dialWell = new VisualElement();
            dialWell.style.width = 188; dialWell.style.height = 188;
            dialWell.style.backgroundColor = well;
            Border(dialWell, hairLit, 1f);
            Square(dialWell, 2f);
            dialWell.style.justifyContent = Justify.Center;
            dialWell.style.alignItems = Align.Center;
            var dial = new VisualElement();
            dial.style.position = Position.Absolute;
            dial.style.left = 0; dial.style.top = 0; dial.style.right = 0; dial.style.bottom = 0;
            Paint(dial, (p, r) =>
            {
                var c = new Vector2(r.width * 0.5f, r.height * 0.5f);
                p.strokeColor = new Color(1f, 1f, 1f, 0.10f);
                p.lineWidth = 3f;
                Arc(p, c, 74f, 135f, 405f, 96);
                // Load sweep, drawn over the track from the 135 degree seat.
                p.strokeColor = eng.IsOverheating ? ledAmber : (eng.Running ? ledGreen : new Color(1f, 1f, 1f, 0.22f));
                p.lineWidth = 3f;
                Arc(p, c, 74f, 135f, 135f + 270f * Mathf.Clamp01(kw01), 80);
                // Tachometer needle lags the load sweep a touch, so the two arcs read apart.
                p.strokeColor = new Color(1f, 1f, 1f, 0.34f);
                p.lineWidth = 1.5f;
                Arc(p, c, 62f, 135f, 135f + 270f * Mathf.Clamp01(rpm01), 80);
            });
            dialWell.Add(dial);

            var dialText = new VisualElement { style = { alignItems = Align.Center } };
            var rpmBig = Text(F(rpmNow, "0"), 34, txt, true);
            rpmBig.style.letterSpacing = 0.4f;
            dialText.Add(rpmBig);
            var rpmSub = Text($"OF {F(rpmPeak, "0")} RPM", 11, txtDim);
            rpmSub.style.letterSpacing = 1.1f;
            dialText.Add(rpmSub);
            dialWell.Add(dialText);

            // Only the RPM lives inside the ring now. Power and torque sit beneath the dial
            // on their own line, so no number can touch the load arc.
            var powerRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            // Clear of the load arc's stroke, with margin to spare: the ring is drawn to a
            // 74 px radius inside a 188 px well, so this row must start below 188.
            powerRow.style.marginTop = 16;
            var kwBig = Text($"{F(kwNow, "0")} kW", 18, eng.Running ? txt : txtDim, true);
            powerRow.Add(kwBig);
            var kwSub = Text($"OF {F(kwRated, "0")} kW · {F(eng.CurrentTorque, "0")} N·m", 11, txtDim);
            kwSub.style.marginLeft = 8;
            kwSub.style.letterSpacing = 0.4f;
            powerRow.Add(kwSub);

            var dialCol = new VisualElement { style = { flexDirection = FlexDirection.Column, flexShrink = 0 } };
            dialCol.style.marginRight = 14;
            dialCol.Add(dialWell);
            dialCol.Add(powerRow);
            instruments.Add(dialCol);

            var stack = new VisualElement { style = { flexGrow = 1, flexShrink = 1 } };

            // 02 THERMAL — graduated casing thermometer.
            stack.Add(SectionHead("02", "THERMAL", txtDim, txtFaint, hair));
            float liveHeat = eng.LiveHeatKw;
            float availCool = eng.EffectiveCoolingKw;
            float peakHeat = eng.RatedPeakHeatKw;
            float heat01 = eng.Running ? (availCool > 0.1f ? Mathf.Clamp01(liveHeat / availCool) : 1f) : 0f;
            float temp01 = Mathf.InverseLerp(GridCustomEngine.AmbientTemperatureC, GridCustomEngine.MaxTemperatureC, eng.CasingTemperatureC);

            var thermRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var thermCap = Text("CASING", 11, txtDim, true);
            thermCap.style.letterSpacing = 1.1f;
            thermCap.style.flexGrow = 1;
            thermRow.Add(thermCap);
            Color tempCol = eng.ThermalTripped ? ledRed
                : eng.CasingTemperatureC >= GridCustomEngine.CriticalTemperatureC ? ledRed
                : eng.CasingTemperatureC >= GridCustomEngine.KnockingTemperatureC ? ledAmber
                : txt;
            var tempVal = Text($"{F(eng.CasingTemperatureC, "0")} °C", 16, tempCol, true);
            thermRow.Add(tempVal);
            stack.Add(thermRow);

            var thermoWell = new VisualElement();
            thermoWell.style.height = 36;
            thermoWell.style.backgroundColor = well;
            Border(thermoWell, hairLit, 1f);
            Square(thermoWell, 2f);
            thermoWell.style.marginTop = 6;
            var thermo = new VisualElement { style = { position = Position.Absolute, left = 0, top = 0, right = 0, bottom = 0 } };
            Paint(thermo, (p, r) =>
            {
                // Graduated scale, seated on ambient and ending at max: four named bands.
                float x0 = 4f, x1 = r.width - 4f, y = r.height * 0.5f;
                float amb = 0f;
                float norm = Mathf.InverseLerp(GridCustomEngine.AmbientTemperatureC, GridCustomEngine.MaxTemperatureC, GridCustomEngine.KnockingTemperatureC);
                float derate = Mathf.InverseLerp(GridCustomEngine.AmbientTemperatureC, GridCustomEngine.MaxTemperatureC, GridCustomEngine.CriticalTemperatureC);
                p.strokeColor = new Color(1f, 1f, 1f, 0.10f);
                p.lineWidth = 1f;
                Line(p, new Vector2(x0, y), new Vector2(x1, y));
                // Band ticks, taller at the two that matter.
                for (int i = 0; i < 4; i++)
                {
                    float t = i switch { 0 => amb, 1 => norm, 2 => derate, _ => 1f };
                    float x = Mathf.Lerp(x0, x1, t);
                    float h = i == 0 || i == 3 ? 5f : 9f;
                    Line(p, new Vector2(x, y - h), new Vector2(x, y + h));
                }
                // Live casing position as a crisp bar, not a filled candy block.
                float fillX = Mathf.Lerp(x0, x1, Mathf.Clamp01(temp01));
                p.strokeColor = tempCol;
                p.lineWidth = 3f;
                Line(p, new Vector2(x0, y), new Vector2(Mathf.Max(x0, fillX), y));
            });
            thermoWell.Add(thermo);
            stack.Add(thermoWell);

            var thermScale = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            thermScale.style.marginTop = 2;
            var s0 = Text("AMB", 8, txtFaint); s0.style.flexGrow = 1; thermScale.Add(s0);
            var s1 = Text("NORM", 8, txtFaint); s1.style.flexGrow = 1; s1.style.unityTextAlign = TextAnchor.MiddleCenter; thermScale.Add(s1);
            var s2 = Text("DERATE", 8, txtFaint); s2.style.flexGrow = 1; s2.style.unityTextAlign = TextAnchor.MiddleCenter; thermScale.Add(s2);
            var s3 = Text("TRIP", 8, txtFaint); thermScale.Add(s3);
            stack.Add(thermScale);

            // Live vs rated heat, both named, so a cold engine can never read as an alarm.
            var heatLine = Text(
                eng.Running
                    ? $"{F(liveHeat, "0")} kW live · {F(availCool, "0")} kW cooling · {F(peakHeat, "0")} kW peak"
                    : $"IDLE · 0 kW live · {F(availCool, "0")} kW cooling · {F(peakHeat, "0")} kW peak",
                9, eng.CoolantStarved ? ledAmber : txtDim);
            heatLine.style.marginTop = 3;
            heatLine.style.whiteSpace = WhiteSpace.Normal;
            stack.Add(heatLine);

            var heatWell = new VisualElement();
            heatWell.style.height = 4;
            heatWell.style.backgroundColor = well;
            heatWell.style.marginTop = 4;
            var heatBar = new VisualElement();
            heatBar.style.height = 4;
            heatBar.style.width = new Length(heat01 * 100f, LengthUnit.Percent);
            heatBar.style.backgroundColor = eng.Running ? (heat01 > 0.9f ? ledAmber : ledGreen) : new Color(1f, 1f, 1f, 0.14f);
            heatWell.Add(heatBar);
            stack.Add(heatWell);

            // 03 INTAKE — segmented manifold bar with named airflow source.
            stack.Add(SectionHead("03", "INTAKE", txtDim, txtFaint, hair));
            var intakeHead = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            intakeHead.style.marginTop = 10;
            var intakeCap = Text("MANIFOLD", 9, txtFaint, true);
            intakeCap.style.letterSpacing = 1.1f;
            intakeCap.style.flexGrow = 1;
            intakeHead.Add(intakeCap);
            var intakeVal = Text($"{F(b.airQuality01 * 100f, "0")}%", 12, b.airStarved ? ledAmber : txt, true);
            intakeHead.Add(intakeVal);
            stack.Add(intakeHead);

            var intakeWell = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            intakeWell.style.height = 20;
            intakeWell.style.marginTop = 6;
            int segments = 20;
            int litSegments = Mathf.Clamp(Mathf.RoundToInt(b.airQuality01 * segments), 0, segments);
            for (int i = 0; i < segments; i++)
            {
                var seg = new VisualElement();
                seg.style.flexGrow = 1;
                seg.style.height = 20;
                seg.style.marginRight = i == segments - 1 ? 0 : 2;
                bool lit = i < litSegments;
                bool notch = i == 4 || i == 9 || i == 14;   // 25 / 50 / 75
                seg.style.backgroundColor = lit
                    ? (b.airStarved ? new Color(ledAmber.r, ledAmber.g, ledAmber.b, 0.55f) : new Color(airTint.r, airTint.g, airTint.b, 0.70f))
                    : well;
                if (notch) { seg.style.borderTopWidth = 1; seg.style.borderTopColor = new Color(1f, 1f, 1f, lit ? 0.30f : 0.14f); }
                Square(seg, 1f);
                intakeWell.Add(seg);
            }
            stack.Add(intakeWell);

            string airTag = air.Source switch
            {
                VoxelEngine.Thermal.AirSource.PipedOxygen => "PIPED O2",
                VoxelEngine.Thermal.AirSource.RoomAir     => "VENTILATED ROOM",
                VoxelEngine.Thermal.AirSource.Atmosphere  => "OPEN ATMOSPHERE",
                VoxelEngine.Thermal.AirSource.ClosedCycle => "CLOSED CYCLE",
                _                                         => "STARVED / VACUUM",
            };
            var airTagLbl = Text(airTag, 9, b.airStarved ? ledAmber : txtDim);
            airTagLbl.style.letterSpacing = 0.9f;
            airTagLbl.style.marginTop = 3;
            stack.Add(airTagLbl);

            instruments.Add(stack);
            root.Add(instruments);

            // ── 04 SUPPLY BAY — fuel and coolant are separate schematics ──
            root.Add(SectionHead("04", "SUPPLY BAY", txtDim, txtFaint, hair));
            var bay = new VisualElement { style = { flexDirection = FlexDirection.Row } };

            VisualElement Column(string header, Color headerTint, out VisualElement body, bool last)
            {
                var col = new VisualElement { style = { flexGrow = 1, flexShrink = 1 } };
                if (!last) col.style.marginRight = 10;
                var cap = Text(header, 9, headerTint, true);
                cap.style.letterSpacing = 0.9f;
                cap.style.whiteSpace = WhiteSpace.Normal;
                col.Add(cap);
                var rule = new VisualElement();
                rule.style.height = 1;
                rule.style.marginTop = 4; rule.style.marginBottom = 5;
                rule.style.backgroundColor = hair;
                col.Add(rule);
                body = col;
                return col;
            }

            // Graduated sight glass: inset well, quarter ticks, muted fluid fill.
            void SightGlass(VisualElement host, string caption, string amount, float fill01, Color tint, bool dry)
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                row.style.marginTop = 5;
                var name = Text(caption, 12, dry ? txtDim : txt);
                name.style.flexGrow = 1;
                name.style.flexShrink = 1;
                name.style.overflow = Overflow.Hidden;
                row.Add(name);
                var amt = Text(amount, 12, dry ? txtDim : txt, true);
                row.Add(amt);
                host.Add(row);

                var glass = new VisualElement();
                glass.style.height = 15;
                glass.style.backgroundColor = well;
                Border(glass, hair, 1f);
                Square(glass, 1f);
                glass.style.marginTop = 3;
                var fill = new VisualElement();
                fill.style.position = Position.Absolute;
                fill.style.left = 1; fill.style.top = 1; fill.style.bottom = 1;
                fill.style.width = new Length(Mathf.Clamp01(fill01) * 100f, LengthUnit.Percent);
                fill.style.backgroundColor = new Color(tint.r, tint.g, tint.b, dry ? 0.16f : 0.62f);
                glass.Add(fill);
                var ticks = new VisualElement { style = { position = Position.Absolute, left = 0, top = 0, right = 0, bottom = 0 } };
                Paint(ticks, (p, r) =>
                {
                    p.strokeColor = new Color(1f, 1f, 1f, 0.13f);
                    p.lineWidth = 1f;
                    for (int i = 1; i < 4; i++)
                    {
                        float x = r.width * (i * 0.25f);
                        Line(p, new Vector2(x, r.height * 0.55f), new Vector2(x, r.height));
                    }
                });
                glass.Add(ticks);
                host.Add(glass);
            }

            // ── Fuel column ──
            float burnLpm = (eng.Running ? eng.LiveFuelBurnLps : b.fuelBurnLps) * 60f;
            Color fuelHead = new Color(fuelTint.r, fuelTint.g, fuelTint.b, 0.92f);
            var fuelCol = Column($"FUEL LINE · {s.fuel.DisplayName().ToUpperInvariant()}", fuelHead, out var fuelBody, last: false);
            var fuelStats = Text(
                $"{F(burnLpm, "0.0")} L/m · ETA {GridCustomEngine.FormatDuration(eng.EstimatedFuelSecondsRemaining)}",
                10, eng.FuelAvailableL > 0.05f ? txtDim : ledAmber);
            fuelBody.Add(fuelStats);
            SightGlass(fuelBody, "Internal tank", $"{F(eng.FuelBufferL, "0.#")} / {F(eng.FuelBufferCapacityL, "0")} L",
                eng.FuelBufferCapacityL > 0.1f ? eng.FuelBufferL / eng.FuelBufferCapacityL : 0f,
                fuelTint, eng.FuelBufferL <= 0.05f);
            int fuelShown = Mathf.Min(eng.PipedFuelTanks.Count, 2);
            for (int i = 0; i < fuelShown; i++)
            {
                var tank = eng.PipedFuelTanks[i];
                if (tank == null) continue;
                SightGlass(fuelBody, string.IsNullOrEmpty(tank.blockName) ? $"Piped tank {i + 1}" : tank.blockName,
                    $"{F(tank.stored, "0")} / {F(tank.capacity, "0")} L",
                    tank.capacity > 0.1f ? tank.stored / tank.capacity : 0f,
                    fuelTint, tank.stored <= 0.05f);
            }
            if (eng.PipedFuelTanks.Count > fuelShown)
                fuelBody.Add(Text($"+{eng.PipedFuelTanks.Count - fuelShown} more piped", 9, txtFaint));
            if (eng.PipedFuelTanks.Count == 0)
                fuelBody.Add(Text("No piped tank connected", 9, ledAmber));

            // 21.7.0 — a residual fuel too cold to pump at full flow says so once, quietly.
            // The tank panel is where it gets fixed; this is where it gets noticed.
            if (eng.FuelViscous)
                fuelBody.Add(Text("COLD HFO — HEAT TANK · " + F(eng.PipedFuelTempC, "0.0") + " °C · "
                    + GridEngineWorks.Fmt(eng.FuelSupplyPercent, "0") + "% FLOW", 9, ledAmber));
            bay.Add(fuelCol);

            // ── Coolant column ──
            bool fluidCooled = eng.HasCoolantTank;
            Color coolHead = fluidCooled ? new Color(coolTint.r, coolTint.g, coolTint.b, 0.95f) : new Color(airTint.r, airTint.g, airTint.b, 0.9f);
            string coolantHeader = fluidCooled
                ? $"COOLANT · {eng.CoolantLabel.ToUpperInvariant()} [{eng.CoolingModeLabel}]"
                : "COOLANT · NONE [AIR COOLED]";
            var coolCol = Column(coolantHeader, coolHead, out var coolBody, last: true);
            if (fluidCooled)
            {
                Color fluidTint = s.cooling == EngineCooling.ClosedLoop ? coolTint : waterTint;
                var coolStats = Text(
                    eng.LiveCoolantLps > 0.0001f ? $"{F(eng.LiveCoolantLps, "0.00")} L/s flow" : "no flow while stopped",
                    10, eng.CoolantBufferL <= 0.05f ? ledAmber : txtDim);
                coolBody.Add(coolStats);
                SightGlass(coolBody, "Internal loop", $"{F(eng.CoolantBufferL, "0.#")} / {F(eng.CoolantBufferCapacityL, "0")} L",
                    eng.CoolantBufferCapacityL > 0.1f ? eng.CoolantBufferL / eng.CoolantBufferCapacityL : 0f,
                    fluidTint, eng.CoolantBufferL <= 0.05f);
                int coolShown = Mathf.Min(eng.PipedCoolantTanks.Count, 2);
                for (int i = 0; i < coolShown; i++)
                {
                    var tank = eng.PipedCoolantTanks[i];
                    if (tank == null) continue;
                    SightGlass(coolBody, string.IsNullOrEmpty(tank.blockName) ? $"Piped tank {i + 1}" : tank.blockName,
                        $"{F(tank.stored, "0")} / {F(tank.capacity, "0")} L",
                        tank.capacity > 0.1f ? tank.stored / tank.capacity : 0f,
                        fluidTint, tank.stored <= 0.05f);
                }
                if (eng.PipedCoolantTanks.Count > coolShown)
                    coolBody.Add(Text($"+{eng.PipedCoolantTanks.Count - coolShown} more piped", 9, txtFaint));
                if (eng.PipedCoolantTanks.Count == 0)
                    coolBody.Add(Text("No piped tank connected", 9, ledAmber));
            }
            else
            {
                coolBody.Add(Text("Air cooled · no fluid circuit", 10, txtFaint));
                coolBody.Add(Text($"Cooling {F(availCool, "0")} kW at {F(b.airQuality01 * 100f, "0")}% airflow", 9, txtDim));
            }
            bay.Add(coolCol);
            root.Add(bay);

            // ── Unpiped footer indicator (quiet, one line, only when true) ──
            int unpiped = eng.UnpipedFuelTankCount + eng.UnpipedCoolantTankCount;
            if (unpiped > 0)
            {
                var notice = Text($"{unpiped} unpiped tank{(unpiped == 1 ? "" : "s")} on grid ignored — connect pipes to engine",
                    9, txtFaint);
                notice.style.marginTop = 7;
                notice.style.whiteSpace = WhiteSpace.Normal;
                root.Add(notice);
            }

            // ── Switchgear footer ───────────────────────────────────────
            var footerRule = new VisualElement();
            footerRule.style.height = 1;
            footerRule.style.backgroundColor = hair;
            footerRule.style.marginTop = 9; footerRule.style.marginBottom = 7;
            root.Add(footerRule);

            bool canStart = b.CanRun && eng.FuelAvailableL > 0.01f
                && !eng.ThermalTripped && eng.CasingTemperatureC <= GridCustomEngine.RecoverTemperatureC
                && (!eng.HasCoolantTank || eng.CoolantBufferL > 0.05f || eng.GridCoolantAvailableL > 0.01f);
            if (!eng.Running && eng.StartRefusalReason.Length > 0)
            {
                var refusal = Text(eng.StartRefusalReason, 9, ledAmber);
                refusal.style.whiteSpace = WhiteSpace.Normal;
                refusal.style.marginBottom = 6;
                root.Add(refusal);
            }

            var switchgear = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

            // Recessed room-air switch with its own LED pip - a switch, not a pill.
            var airSwitch = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            airSwitch.style.height = 26;
            airSwitch.style.paddingLeft = 7; airSwitch.style.paddingRight = 9;
            airSwitch.style.backgroundColor = face;
            Border(airSwitch, hairLit, 1f);
            Square(airSwitch, 2f);
            airSwitch.style.marginRight = 8;
            var airPip = new VisualElement();
            airPip.style.width = 5; airPip.style.height = 5;
            airPip.style.marginRight = 6;
            airPip.style.backgroundColor = s.allowAirFallback ? ledGreen : new Color(1f, 1f, 1f, 0.16f);
            airSwitch.Add(airPip);
            var airSwitchLbl = Text("ROOM AIR", 9, s.allowAirFallback ? txt : txtFaint, true);
            airSwitchLbl.style.letterSpacing = 0.9f;
            airSwitch.Add(airSwitchLbl);
            Ease(airSwitch);
            airSwitch.RegisterCallback<MouseEnterEvent>(_ => airSwitch.style.borderTopColor = airSwitch.style.borderBottomColor = airSwitch.style.borderLeftColor = airSwitch.style.borderRightColor = new Color(1f, 1f, 1f, 0.22f));
            airSwitch.RegisterCallback<MouseLeaveEvent>(_ => airSwitch.style.borderTopColor = airSwitch.style.borderBottomColor = airSwitch.style.borderLeftColor = airSwitch.style.borderRightColor = hairLit);
            airSwitch.RegisterCallback<PointerDownEvent>(_ => eng.ToggleAirFallback());
            switchgear.Add(airSwitch);

            string ignitionText = eng.Running ? "STOP ENGINE"
                : eng.ThermalTripped ? "COOLING DOWN"
                : eng.OutOfFuel ? "OUT OF FUEL"
                : eng.CoolantStarved ? "NO COOLANT"
                : b.airStarved ? "NO AIR"
                : "START ENGINE";
            var ignition = new Button(() => eng.SetRunning(!eng.Running)) { text = ignitionText };
            ignition.SetEnabled(eng.Running || canStart);
            ignition.style.flexGrow = 1;
            ignition.style.height = 30;
            ignition.style.marginRight = 8;
            ignition.style.fontSize = 14;
            ignition.style.unityFontStyleAndWeight = FontStyle.Bold;
            ignition.style.letterSpacing = 1.1f;
            Color ignFace = eng.Running ? new Color(0.30f, 0.13f, 0.12f) : canStart ? new Color(0.10f, 0.20f, 0.17f) : new Color(0.09f, 0.11f, 0.13f);
            Color ignEdge = eng.Running ? new Color(0.62f, 0.26f, 0.22f, 0.80f) : canStart ? new Color(0.26f, 0.62f, 0.44f, 0.80f) : hairLit;
            ignition.style.backgroundColor = ignFace;
            ignition.style.color = canStart || eng.Running ? txt : txtFaint;
            Border(ignition, ignEdge, 1f);
            Square(ignition, 2f);
            ignition.style.paddingLeft = 0; ignition.style.paddingRight = 0;
            Color ignFaceHover = eng.Running ? new Color(0.38f, 0.15f, 0.14f) : canStart ? new Color(0.13f, 0.26f, 0.21f) : new Color(0.09f, 0.11f, 0.13f);
            Ease(ignition);
            ignition.RegisterCallback<MouseEnterEvent>(_ => { ignition.style.backgroundColor = ignFaceHover; ignition.style.borderTopColor = ignition.style.borderBottomColor = ignition.style.borderLeftColor = ignition.style.borderRightColor = ignEdge * 1.35f; });
            ignition.RegisterCallback<MouseLeaveEvent>(_ => { ignition.style.backgroundColor = ignFace; ignition.style.marginTop = 0; ignition.style.borderTopColor = ignition.style.borderBottomColor = ignition.style.borderLeftColor = ignition.style.borderRightColor = ignEdge; });
            ignition.RegisterCallback<PointerDownEvent>(_ => ignition.style.marginTop = 1);
            ignition.RegisterCallback<PointerUpEvent>(_ => ignition.style.marginTop = 0);
            switchgear.Add(ignition);

            var reclaim = new Button(() =>
            {
                if (eng.DismantleToPlayer())
                    GameUIController.Instance?.CloseAll();
            }) { text = "DISMANTLE" };
            reclaim.style.width = 92;
            reclaim.style.height = 30;
            reclaim.style.fontSize = 11;
            reclaim.style.unityFontStyleAndWeight = FontStyle.Bold;
            reclaim.style.letterSpacing = 0.9f;
            reclaim.style.color = txtFaint;
            reclaim.style.backgroundColor = Color.clear;
            Border(reclaim, hairLit, 1f);
            Square(reclaim, 2f);
            Ease(reclaim);
            reclaim.RegisterCallback<MouseEnterEvent>(_ => { reclaim.style.color = txtDim; reclaim.style.borderTopColor = reclaim.style.borderBottomColor = reclaim.style.borderLeftColor = reclaim.style.borderRightColor = new Color(1f, 1f, 1f, 0.24f); });
            reclaim.RegisterCallback<MouseLeaveEvent>(_ => { reclaim.style.color = txtFaint; reclaim.style.borderTopColor = reclaim.style.borderBottomColor = reclaim.style.borderLeftColor = reclaim.style.borderRightColor = hairLit; });
            switchgear.Add(reclaim);

            root.Add(switchgear);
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
            ratioSummary.style.fontSize = 12;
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
