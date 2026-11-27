// Assets/Scripts/VoxelEngine/UI/SettingsUI.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║            INDUSTRIAL WORLD — SHARED SETTINGS SURFACE          ║
// ║                                                                  ║
// ║  ONE premium settings builder consumed by BOTH the main menu    ║
// ║  and the in-game pause menu, so the two can never drift apart.   ║
// ║                                                                  ║
// ║  Polished widgets:                                               ║
// ║   • Segmented chooser  → graphical Quality (Low/Med/High/Ultra)  ║
// ║                          and Window Mode selectors.             ║
// ║   • Toggle switch      → VSync on/off, Invert-Y.                ║
// ║   • Styled dropdowns   → Monitor / Resolution / Refresh Rate.   ║
// ║   • Value sliders      → View Distance, FOV, Sensitivity,       ║
// ║                          Master Volume (now 0–100, not 0–1).    ║
// ╚══════════════════════════════════════════════════════════════════╝

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Settings;
using T = VoxelEngine.UI.UITheme;

namespace VoxelEngine.UI
{
    /// <summary>
    /// Stateless builders that populate a settings tab body with our themed,
    /// micro-interactive controls. Both menu controllers route through here.
    /// </summary>
    public static class SettingsUI
    {
        /// <summary>
        /// Turns a settings tab body into an inset phosphor-glass LCD screen (shared by
        /// the main menu and the in-game pause menu so both settings surfaces match).
        /// The surrounding panel already provides chassis, bezel, scanlines and boot.
        /// </summary>
        public static void ApplyLcdScreen(VisualElement body)
        {
            if (body == null) return;
            body.style.backgroundColor = new StyleColor(LcdHudTheme.Glass);
            body.style.paddingTop = 10;
            body.style.paddingBottom = 10;
            body.style.paddingLeft = 12;
            body.style.paddingRight = 12;
            UITheme.Radius(body, 2f);
            UITheme.Border(body, 1f, new Color(LcdHudTheme.Bezel.r, LcdHudTheme.Bezel.g, LcdHudTheme.Bezel.b, 0.9f));
        }

        // ════════════════════════════════════════════════════════════
        //  TABS
        // ════════════════════════════════════════════════════════════

        /// <summary>Display / graphics: quality, window mode, resolution, vsync…</summary>
        public static void DisplayTab(VisualElement p, Action rebuild)
        {
            // ── Graphics Quality (graphical chooser) ──────────────────
            p.Add(SectionLabel("Graphics Quality"));
            string[] qNames = QualitySettings.names;
            int curQ = GameSettings.Quality;
            if (curQ < 0 || curQ >= qNames.Length) curQ = QualitySettings.GetQualityLevel();
            p.Add(Segmented(qNames, curQ, i => { GameSettings.Quality = i; rebuild?.Invoke(); }));
            p.Add(Hint("Higher presets enable richer shadows, draw distance and post-processing."));
            p.Add(T.Divider());

            // ── VSync (on/off toggle) ─────────────────────────────────
            p.Add(ToggleRow("VSync", "Caps the framerate to your monitor to remove screen tearing.",
                GameSettings.VSync > 0,
                on => { GameSettings.VSync = on ? 1 : 0; rebuild?.Invoke(); }));
            p.Add(T.Divider());

            // ── Window Mode (graphical chooser) ───────────────────────
            p.Add(SectionLabel("Window Mode"));
            var modes = new[] { "Fullscreen", "Borderless", "Windowed" };
            var modeValues = new[] { FullScreenMode.ExclusiveFullScreen, FullScreenMode.FullScreenWindow, FullScreenMode.Windowed };
            int curMode = Array.IndexOf(modeValues, GameSettings.FullscreenMode);
            if (curMode < 0) curMode = 1; // default borderless
            p.Add(Segmented(modes, curMode, i => { GameSettings.FullscreenMode = modeValues[i]; rebuild?.Invoke(); }));
            p.Add(T.Spacer(10));

            // ── Resolution (dropdown) ─────────────────────────────────
            BuildResolutionDropdown(p, rebuild);

            // ── Refresh Rate (dropdown) ───────────────────────────────
            BuildRefreshRateDropdown(p, rebuild);

            // ── Monitor (dropdown, only if more than one is connected) ─
            if (Display.displays != null && Display.displays.Length > 1)
            {
                var monitors = new List<string>();
                for (int i = 0; i < Display.displays.Length; i++) monitors.Add($"Display {i + 1}");
                int curMon = Mathf.Clamp(GameSettings.DisplayIndex, 0, monitors.Count - 1);
                p.Add(DropdownRow("Monitor", monitors, curMon,
                    i => { GameSettings.DisplayIndex = i; rebuild?.Invoke(); }));
            }

            p.Add(T.Divider());

            // ── View Distance (slider) ────────────────────────────────
            p.Add(IntSliderRow("View Distance", 2, 16, GameSettings.ViewDistance, " chunks",
                v => GameSettings.ViewDistance = v));

            p.Add(T.Divider());

            // ── Wind Lines (17.20.0-dev) ──────────────────────────────
            p.Add(ToggleRow("Wind Lines",
                $"Subtle streaks drifting just above the ground, showing where wind blows. {GameSettings.GetKey(InputAction.WindLines)} toggles in game.",
                GameSettings.WindLinesVisible,
                on => { GameSettings.WindLinesVisible = on; rebuild?.Invoke(); }));
        }

        /// <summary>Camera / input feel.</summary>
        public static void CameraTab(VisualElement p, Action rebuild)
        {
            p.Add(FloatSliderRow("Field of View", 40f, 120f, GameSettings.Fov, "0", "°",
                v => GameSettings.Fov = v));
            p.Add(T.Spacer(12));
            p.Add(FloatSliderRow("Mouse Sensitivity", 0.02f, 1.5f, GameSettings.MouseSensitivity, "0.00", "",
                v => GameSettings.MouseSensitivity = v));
            p.Add(T.Divider());
            p.Add(ToggleRow("Invert Y-Axis", "Flip vertical look direction.",
                GameSettings.InvertY, on => GameSettings.InvertY = on));
        }

        /// <summary>Audio — Master / Music / SFX, all on a clean 0–100 scale.</summary>
        public static void AudioTab(VisualElement p, Action rebuild, MonoBehaviour host = null)
        {
            p.Add(ToggleRow("Mute Game Audio", "Silence game output without changing saved volume levels.",
                GameSettings.AudioMuted, on => GameSettings.AudioMuted = on));
            p.Add(T.Spacer(12));
            p.Add(PercentSliderRow("Master Volume", Mathf.RoundToInt(GameSettings.MasterVolume * 100f),
                v => GameSettings.MasterVolume = v / 100f));
            p.Add(T.Spacer(12));
            p.Add(PercentSliderRow("Music Volume", Mathf.RoundToInt(GameSettings.MusicVolume * 100f),
                v => GameSettings.MusicVolume = v / 100f));
            p.Add(T.Spacer(12));
            p.Add(PercentSliderRow("SFX Volume", Mathf.RoundToInt(GameSettings.SfxVolume * 100f),
                v => GameSettings.SfxVolume = v / 100f));

            if (!VoxelEngine.FX.AudioManager.HasMixer)
            {
                p.Add(T.Spacer(10));
                p.Add(Hint("Music & SFX channels become independent once the GameAudioMixer " +
                           "asset is added. Until then, Master controls overall volume."));
            }

            p.Add(T.Divider());
            VoiceSection(p, host, rebuild);
        }

        /// <summary>Proximity voice (14.20.0-dev). Lives in the Audio tab rather
        /// than a tab of its own: a player looking for "why can nobody hear me"
        /// looks under Audio, and the mute list belongs beside the volume that
        /// governs it.</summary>
        private static void VoiceSection(VisualElement p, MonoBehaviour host, Action rebuild)
        {
            p.Add(SectionLabel("Proximity Voice"));

            // One control, four states. Turning voice off, holding a key,
            // latching a key and letting the room open the mic are the same
            // decision, so they are the same row - not a toggle plus a toggle.
            var mode = GameSettings.VoiceMode;
            p.Add(Segmented(new List<string> { "Off", "Push To Talk", "Toggle", "Open Mic" },
                (int)mode,
                i => { GameSettings.VoiceMode = (VoiceTalkMode)i; rebuild?.Invoke(); }));

            string talkKey = GameSettings.GetKey(InputAction.PushToTalk);
            p.Add(Hint(mode switch
            {
                VoiceTalkMode.Off =>
                    $"Voice is off. Nothing is captured and nothing is played back - other players within " +
                    $"{Mathf.RoundToInt(VoxelEngine.Networking.NetworkBootstrap.VoiceRange)} m can still be read in text chat.",
                VoiceTalkMode.PushToTalk =>
                    $"Hold [{talkKey}] to speak. Release it and the microphone closes immediately.",
                VoiceTalkMode.Toggle =>
                    $"Tap [{talkKey}] to open the microphone and tap it again to close it. The voice bar on " +
                    "the HUD stays lit the whole time it is open, so an open mic is never a surprise.",
                _ =>
                    "Your microphone transmits whenever it is louder than the activation level below."
            }));

            if (mode == VoiceTalkMode.Off) return;

            p.Add(T.Spacer(12));
            p.Add(Hint($"Voices carry {Mathf.RoundToInt(VoxelEngine.Networking.NetworkBootstrap.VoiceRange)} m " +
                       "and come from the speaker's position, so you hear which side they stand on."));

            // The talk key is rebindable from here as well as from Keybinds -
            // it is the one key you want to change while you are testing a mic,
            // and sending the player to another tab to do it would be rude.
            if (mode != VoiceTalkMode.OpenMic)
            {
                p.Add(T.Spacer(12));
                p.Add(TalkKeyRow(host, rebuild));
            }

            p.Add(T.Spacer(12));
            p.Add(PercentSliderRow("Voice Volume",
                Mathf.RoundToInt(GameSettings.VoiceVolume * 50f),
                v => GameSettings.VoiceVolume = v / 50f));
            p.Add(Hint("100% is normal; the slider reaches 200% for quiet speakers."));

            if (mode == VoiceTalkMode.OpenMic)
            {
                p.Add(T.Spacer(12));
                p.Add(IntSliderRow("Mic Activation", 1, 50,
                    Mathf.RoundToInt(GameSettings.VoiceActivation * 200f), "",
                    v => GameSettings.VoiceActivation = v / 200f));
                p.Add(Hint("Raise this until the meter below stops reacting to your room."));
            }

            p.Add(T.Spacer(12));
            p.Add(MicMeterRow());

            MicDeviceRow(p, rebuild);
            MuteList(p, rebuild);
        }

        /// <summary>Rebind the talk key without leaving the audio page.</summary>
        private static VisualElement TalkKeyRow(MonoBehaviour host, Action rebuild)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingTop = 6;
            row.style.paddingBottom = 6;
            row.style.paddingLeft = 10;
            row.style.paddingRight = 10;
            row.style.backgroundColor = new StyleColor(T.BgCard);
            T.Radius(row, 5f);

            var label = new Label("Talk Key");
            label.style.color = new StyleColor(T.TextSecondary);
            label.style.fontSize = 12;
            label.style.flexGrow = 1;
            label.style.minHeight = 22;
            row.Add(label);

            var btn = T.SmallButton(GameSettings.GetKey(InputAction.PushToTalk), null, T.AccentTeal);
            btn.style.minWidth = 120;
            btn.clickable.clicked += () =>
            {
                btn.text = "Press key…";
                btn.style.backgroundColor = new StyleColor(
                    new Color(T.AccentGold.r, T.AccentGold.g, T.AccentGold.b, 0.80f));
                CaptureTalkKey(host, rebuild);
            };
            row.Add(btn);

            return row;
        }

        /// <summary>Runs the one-shot key capture. The keybind tab borrows its
        /// menu's MonoBehaviour; the audio tab may not have one, so the capture
        /// gets a throwaway object that is destroyed the moment it reports.</summary>
        private static void CaptureTalkKey(MonoBehaviour host, Action rebuild)
        {
            GameObject owned = null;
            KeyRebindCapture capture;
            if (host != null) capture = host.gameObject.AddComponent<KeyRebindCapture>();
            else
            {
                owned = new GameObject("TalkKeyRebindCapture");
                capture = owned.AddComponent<KeyRebindCapture>();
            }

            capture.onCaptured = code =>
            {
                GameSettings.SetKey(InputAction.PushToTalk, code);
                if (owned != null) UnityEngine.Object.Destroy(owned);
                rebuild?.Invoke();
            };
        }

        /// <summary>Capture device chooser. Always shown while voice is on, even
        /// with a single microphone: "which microphone is this actually using"
        /// is the first question asked when nobody can hear you.</summary>
        private static void MicDeviceRow(VisualElement p, Action rebuild)
        {
            string[] devices = Microphone.devices;
            p.Add(T.Spacer(12));

            if (devices == null || devices.Length == 0)
            {
                p.Add(Hint("No microphone detected. Plug one in, then reopen this page."));
                return;
            }

            // Entry 0 is the system default, so a player can always get back to
            // "whatever Windows says" after unplugging the headset they picked.
            var choices = new List<string> { "System Default" };
            for (int i = 0; i < devices.Length; i++) choices.Add(devices[i]);

            string chosen = GameSettings.VoiceDevice;
            int index = 0;
            if (!string.IsNullOrEmpty(chosen))
            {
                int found = choices.IndexOf(chosen);
                index = found > 0 ? found : 0;
            }

            p.Add(DropdownRow("Microphone", choices, index,
                i => { GameSettings.VoiceDevice = i <= 0 ? "" : choices[i]; rebuild?.Invoke(); }));

            if (index == 0 && !string.IsNullOrEmpty(chosen))
                p.Add(Hint($"\"{chosen}\" is no longer connected - falling back to the system default."));
        }

        /// <summary>Live input meter - the fastest way to prove a microphone
        /// works without asking another player to listen.</summary>
        private static VisualElement MicMeterRow()
        {
            var column = new VisualElement();

            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            column.Add(row);

            var label = new Label("Input Level");
            label.style.color = new StyleColor(T.TextPrimary);
            label.style.fontSize = 13;
            label.style.flexGrow = 1;
            row.Add(label);

            var track = new VisualElement();
            track.style.width = 160;
            track.style.height = 8;
            track.style.backgroundColor = new StyleColor(new Color(1f, 1f, 1f, 0.12f));
            T.Radius(track, 4f);

            var fill = new VisualElement();
            fill.style.height = 8;
            fill.style.width = Length.Percent(0);
            fill.style.backgroundColor = new StyleColor(T.AccentTeal);
            T.Radius(fill, 4f);
            track.Add(fill);
            row.Add(track);

            var status = new Label("");
            status.style.color = new StyleColor(new Color(0.95f, 0.62f, 0.45f));
            status.style.fontSize = 11;
            status.style.marginTop = 6;
            status.style.whiteSpace = WhiteSpace.Normal;
            status.style.display = DisplayStyle.None;
            column.Add(status);

            // Driven by the scheduler so the meter lives as long as the panel.
            track.schedule.Execute(() =>
            {
                // Keeps the microphone open while this page is visible, and only
                // while it is visible - the meter must tell the truth offline too.
                VoxelEngine.Networking.VoiceChat.RequestLocalMonitor();
                float level = VoxelEngine.Networking.VoiceChat.LocalLevel;
                fill.style.width = Length.Percent(Mathf.Clamp01(level) * 100f);
                fill.style.backgroundColor = new StyleColor(
                    VoxelEngine.Networking.VoiceChat.LocalTransmitting
                        ? new Color(0.42f, 0.92f, 0.62f) : T.AccentTeal);

                // Capture failures are quiet by nature - say them out loud here
                // rather than letting the player wonder why nobody answers.
                string problem = VoxelEngine.Networking.VoiceChat.LocalStatus;
                status.text = problem;
                status.style.display = string.IsNullOrEmpty(problem)
                    ? DisplayStyle.None : DisplayStyle.Flex;
            }).Every(33);

            return column;
        }

        /// <summary>Per-player mute, keyed by stable player id so it survives a
        /// rename, a reconnect and the next session.</summary>
        private static void MuteList(VisualElement p, Action rebuild)
        {
            var others = new List<VoxelEngine.Networking.PlayerPresence>();
            foreach (var presence in VoxelEngine.Networking.NetworkSession.Players)
                if (presence != null && presence.playerId != VoxelEngine.Networking.PlayerIdentity.LocalId)
                    others.Add(presence);

            p.Add(T.Spacer(14));
            p.Add(SectionLabel("Players"));

            if (others.Count == 0)
            {
                p.Add(Hint("Nobody else is in this session."));
                return;
            }

            for (int i = 0; i < others.Count; i++)
            {
                var presence = others[i];
                bool muted = GameSettings.IsPlayerMuted(presence.playerId);

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginBottom = 5;
                row.style.paddingTop = 6; row.style.paddingBottom = 6;
                row.style.paddingLeft = 10; row.style.paddingRight = 10;
                row.style.backgroundColor = new StyleColor(T.BgCard);
                T.Radius(row, 5f);

                var name = new Label(string.IsNullOrEmpty(presence.displayName)
                    ? "Crusader" : presence.displayName);
                name.style.color = new StyleColor(muted ? T.TextMuted : T.TextSecondary);
                name.style.fontSize = 12;
                name.style.flexGrow = 1;
                name.style.minHeight = 22;
                row.Add(name);

                string id = presence.playerId;
                var btn = T.SmallButton(muted ? "Muted" : "Audible", null,
                    muted ? T.AccentGold : T.AccentTeal);
                btn.style.minWidth = 96;
                btn.clickable.clicked += () =>
                {
                    GameSettings.SetPlayerMuted(id, !GameSettings.IsPlayerMuted(id));
                    rebuild?.Invoke();
                };
                row.Add(btn);
                p.Add(row);
            }
        }

        /// <summary>
        /// Interface sizing, first row of the Interface tab.
        ///
        /// Auto is the shared height-anchored law: the layout area stays 1080 design
        /// units tall on every supported display and only the width follows the aspect
        /// ratio, so a 49 inch 5120x1440 sizes exactly like a 2560x1440. Small, Normal
        /// and Large are absolute multipliers for players who want a literally fixed
        /// size, and Custom takes the slider below.
        ///
        /// Every control updates live and in place - no tab rebuild - so the scroll
        /// position holds while the player drags and the readout never goes stale.
        /// </summary>
        private static void BuildUiScaleSection(VisualElement p)
        {
            p.Add(SectionLabel("UI Scale"));

            var presets = (UiScalePreset[])Enum.GetValues(typeof(UiScalePreset));
            var labels = new List<string>(presets.Length);
            for (int i = 0; i < presets.Length; i++) labels.Add(UiScaleSystem.PresetLabel(presets[i]));

            var hint = Hint(UiScaleSystem.Describe());

            // Rebuilt in place rather than through `rebuild`, which would reconstruct
            // the whole tab and throw the scroll position away mid-interaction.
            var segHolder = new VisualElement();
            void RefreshSegments()
            {
                segHolder.Clear();
                int selected = Math.Max(0, Array.IndexOf(presets, UiScaleSystem.Preset));
                segHolder.Add(Segmented(labels, selected, i =>
                {
                    UiScaleSystem.Preset = presets[i];
                    RefreshSegments();
                    hint.text = UiScaleSystem.Describe();
                }));
            }
            RefreshSegments();
            p.Add(segHolder);
            p.Add(hint);

            p.Add(FloatSliderRow("Custom Scale", UiScaleSystem.CustomMinScale, UiScaleSystem.CustomMaxScale,
                UiScaleSystem.CustomScale, "0.00", "x",
                v =>
                {
                    UiScaleSystem.CustomScale = v;
                    // Touching the fine control means the player wants their own number.
                    if (UiScaleSystem.Preset != UiScalePreset.Custom)
                    {
                        UiScaleSystem.Preset = UiScalePreset.Custom;
                        RefreshSegments();
                    }
                    hint.text = UiScaleSystem.Describe();
                }));
            p.Add(Hint("Only used while Custom is selected. Auto, Small, Normal and Large ignore it."));

            // A monitor switch or a dragged window border changes the law with no
            // Settings event behind it; follow it so the readout stays honest.
            Action<float> onScale = _ => hint.text = UiScaleSystem.Describe();
            UiScaleSystem.OnScaleChanged += onScale;
            p.RegisterCallback<DetachFromPanelEvent>(_ => UiScaleSystem.OnScaleChanged -= onScale);
        }

        /// <summary>Interface theming and production-planner presentation — now full custom editor.</summary>
        public static void InterfaceTab(VisualElement p, Action rebuild)
        {
            BuildUiScaleSection(p);
            p.Add(T.Divider());

            // ── World HUD (18.17.0-dev) ───────────────────────────────
            p.Add(SectionLabel("World HUD"));
            p.Add(ToggleRow("Team Locator",
                "Mark every teammate on screen with their name, distance and health, and pin anyone off screen to the screen edge with an arrow. Team only - your own marker layer, not a map, and hidden entirely when you are in no team.",
                GameSettings.TeamLocatorEnabled,
                on => GameSettings.TeamLocatorEnabled = on));
            p.Add(T.Divider());

            p.Add(SectionLabel("Global UI Theme"));
            var themes = (BuiltInUITheme[])Enum.GetValues(typeof(BuiltInUITheme));
            var labels = new List<string>();
            int selected = 0;
            for (int i = 0; i < themes.Length; i++)
            {
                labels.Add(UIThemeManager.Label(themes[i]));
                if (themes[i] == UIThemeManager.Current) selected = i;
            }
            p.Add(Segmented(labels, selected, i =>
            {
                UIThemeManager.Current = themes[i];
                rebuild?.Invoke();
            }));
            var themeDescLabel = Hint(UIThemeManager.DescriptionFor(UIThemeManager.Current));
            p.Add(themeDescLabel);
            var previewHolder = new VisualElement();
            previewHolder.Add(ThemePreview());
            p.Add(previewHolder);

            Label codeLabel = null;

            // Helper to refresh preview in-place without rebuilding whole settings tab (prevents scroll jump)
            void RefreshPreview()
            {
                previewHolder.Clear();
                previewHolder.Add(ThemePreview());
                themeDescLabel.text = UIThemeManager.DescriptionFor(UIThemeManager.Current);
                if (codeLabel != null)
                    codeLabel.text = $"Code: {UIThemeManager.ExportThemeCode()}";
            }

            // The preview is a live view, not a snapshot. Unsubscribe when its
            // element leaves the panel so tab rebuilds do not accumulate listeners.
            Action onThemeChanged = RefreshPreview;
            UIThemeManager.OnThemeChanged += onThemeChanged;
            previewHolder.RegisterCallback<DetachFromPanelEvent>(
                _ => UIThemeManager.OnThemeChanged -= onThemeChanged);

            p.Add(T.Divider());
            p.Add(SectionLabel("Custom Accent Override"));
            p.Add(ToggleRow("Enable Custom Accent", "Override the current theme accent with your own RGB color. Reactive — no reload needed.",
                UIThemeManager.CustomAccentEnabled,
                on =>
                {
                    UIThemeManager.CustomAccentEnabled = on;
                    // Need to show/hide RGB sliders, so rebuild this tab but preserve scroll via menu controllers
                    rebuild?.Invoke();
                }));
            if (UIThemeManager.CustomAccentEnabled)
            {
                var c = UIThemeManager.CustomAccent;
                // RGB sliders are reactive - no rebuild on each drag to keep scroll position stable
                p.Add(FloatSliderRow("Accent Red", 0f, 1f, c.r, "0.00", "", v => { var color = UIThemeManager.CustomAccent; color.r = v; UIThemeManager.CustomAccent = color; }));
                p.Add(FloatSliderRow("Accent Green", 0f, 1f, c.g, "0.00", "", v => { var color = UIThemeManager.CustomAccent; color.g = v; UIThemeManager.CustomAccent = color; }));
                p.Add(FloatSliderRow("Accent Blue", 0f, 1f, c.b, "0.00", "", v => { var color = UIThemeManager.CustomAccent; color.b = v; UIThemeManager.CustomAccent = color; }));

                var chipRow = new VisualElement();
                chipRow.style.flexDirection = FlexDirection.Row;
                chipRow.style.flexWrap = Wrap.Wrap;
                chipRow.style.marginTop = 6;
                Color[] presets = new[]
                {
                    T.AccentCyan, T.AccentTeal, T.AccentGold, T.AccentAmber,
                    T.AccentGreen, T.AccentOrange, T.AccentPurple, T.AccentBlue,
                    new Color(0.95f,0.24f,0.85f), new Color(0.40f,0.52f,0.92f), new Color(0.58f,0.68f,0.36f)
                };
                foreach (var pc in presets)
                {
                    var chip = new VisualElement();
                    chip.style.width = 26; chip.style.height = 26;
                    chip.style.marginRight = 5; chip.style.marginBottom = 5;
                    chip.style.backgroundColor = new StyleColor(pc);
                    T.Radius(chip, 5);
                    bool activeChip = Mathf.Abs(pc.r - c.r) < 0.02f && Mathf.Abs(pc.g - c.g) < 0.02f && Mathf.Abs(pc.b - c.b) < 0.02f;
                    T.Border(chip, activeChip ? 2 : 1, activeChip ? T.TextPrimary : new Color(1,1,1,0.12f));
                    Color cap = pc;
                    chip.RegisterCallback<ClickEvent>(_ =>
                    {
                        UIThemeManager.CustomAccent = cap;
                        rebuild?.Invoke();
                    });
                    chipRow.Add(chip);
                }
                p.Add(chipRow);
            }

            p.Add(T.Divider());
            p.Add(SectionLabel("Advanced Theme Shape"));
            p.Add(FloatSliderRow($"Panel Opacity", 0.45f, 1f, UIThemeManager.PanelOpacity, "0.00", "", v => UIThemeManager.PanelOpacity = v));
            p.Add(FloatSliderRow($"Corner Radius", 2f, 24f, UIThemeManager.CornerRadius, "0", " px", v => UIThemeManager.CornerRadius = v));

            p.Add(T.Divider());
            p.Add(SectionLabel("Effects & Motion"));
            p.Add(FloatSliderRow($"Accent Glow", 0f, 1f, UIThemeManager.AccentGlow, "0.00", "", v => UIThemeManager.AccentGlow = v));
            p.Add(FloatSliderRow($"Animation Speed", 0.2f, 3f, UIThemeManager.AnimationSpeed, "0.00", " x", v => UIThemeManager.AnimationSpeed = v));
            p.Add(Hint("Glow controls border emissive intensity. Animation speed scales UI transition durations."));

            p.Add(T.Divider());
            p.Add(SectionLabel("Share & Manage"));
            var toolRow = new VisualElement();
            toolRow.style.flexDirection = FlexDirection.Row;
            toolRow.style.flexWrap = Wrap.Wrap;
            toolRow.style.marginTop = 8;
            toolRow.Add(T.SmallButton("Copy Theme Code", () => GUIUtility.systemCopyBuffer = UIThemeManager.ExportThemeCode(), T.AccentGreen));
            toolRow.Add(T.SmallButton("Import Clipboard", () => { if (UIThemeManager.TryImportThemeCode(GUIUtility.systemCopyBuffer)) rebuild?.Invoke(); }, T.AccentCyan));
            toolRow.Add(T.SmallButton("Reset to Default", () =>
            {
                UIThemeManager.ResetToDefault();
                rebuild?.Invoke();
            }, T.AccentRed));
            p.Add(toolRow);

            codeLabel = new Label($"Code: {UIThemeManager.ExportThemeCode()}");
            codeLabel.style.color = new StyleColor(T.TextMuted);
            codeLabel.style.fontSize = 8;
            codeLabel.style.whiteSpace = WhiteSpace.Normal;
            codeLabel.style.marginTop = 6;
            p.Add(codeLabel);

            p.Add(T.Divider());
            p.Add(SectionLabel("Production Panel Accent"));
            var prodLabels = new List<string> { "Steel", "Amber", "Cyan", "Violet" };
            int prodIndex = ProductionPanelThemeState.Current switch
            {
                ProductionPanelTheme.AmberFactory => 1,
                ProductionPanelTheme.CyanLogistics => 2,
                ProductionPanelTheme.VioletResearch => 3,
                _ => 0
            };
            p.Add(Segmented(prodLabels, prodIndex, i =>
            {
                while ((int)ProductionPanelThemeState.Current != i) ProductionPanelThemeState.Next();
                // production accent change needs rebuild to update browser panels, but preserve scroll via menu logic
                rebuild?.Invoke();
            }));
            p.Add(Hint("Overrides Recipe Browser and Production Statistics accent colors without affecting gameplay."));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            p.Add(T.Divider());
            p.Add(SectionLabel("Developer Testing"));
            p.Add(ToggleRow("Infinite Health (Development Only)",
                "Development build only: the player takes no damage while this test flag is on.",
                GameSettings.InfiniteHealth, on => GameSettings.InfiniteHealth = on));
#endif
        }

        private static VisualElement ThemePreview()
        {
            var preview = T.Card();
            preview.style.marginTop = 8;
            preview.style.marginBottom = 8;
            preview.style.borderLeftWidth = 4;
            preview.style.borderLeftColor = new StyleColor(UIThemeManager.Accent);
            preview.AddToClassList("themed-panel");
            var titleRow = new VisualElement();
            titleRow.style.flexDirection = FlexDirection.Row;
            titleRow.style.alignItems = Align.Center;
            var dot = new VisualElement();
            dot.style.width = 10; dot.style.height = 10;
            dot.style.backgroundColor = new StyleColor(UIThemeManager.Accent);
            T.Radius(dot, 5);
            dot.style.marginRight = 8;
            titleRow.Add(dot);
            var title = new Label(UIThemeManager.CurrentLabel);
            title.style.color = new StyleColor(UIThemeManager.TextColor);
            title.style.fontSize = 13;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.flexGrow = 1;
            titleRow.Add(title);
            var (pill, _) = T.StatusPill("LIVE REACTIVE", UIThemeManager.Accent);
            titleRow.Add(pill);
            preview.Add(titleRow);

            var body = new Label($"Preview · accent, panel border, text tone, glow ({UIThemeManager.AccentGlow:0.00}) and radius ({UIThemeManager.CornerRadius:0}px) update immediately via USS variables.");
            body.style.color = new StyleColor(UIThemeManager.TextColor);
            body.style.fontSize = 10;
            body.style.whiteSpace = WhiteSpace.Normal;
            body.style.marginTop = 6;
            preview.Add(body);

            var sampleRow = new VisualElement();
            sampleRow.style.flexDirection = FlexDirection.Row;
            sampleRow.style.marginTop = 8;
            sampleRow.Add(T.SmallButton("Action", () => {}, UIThemeManager.Accent));
            sampleRow.style.flexWrap = Wrap.Wrap;
            var spacer = T.Spacer(6);
            sampleRow.Add(spacer);
            sampleRow.Add(T.SmallButton("Secondary", () => {}, T.TextMuted));
            preview.Add(sampleRow);

            var divider = T.AccentDivider(UIThemeManager.Accent);
            divider.AddToClassList("themed-accent-divider");
            preview.Add(divider);

            return preview;
        }

        /// <summary>Saving — autosave cadence chooser.</summary>
        public static void SavingTab(VisualElement p, Action rebuild)
        {
            p.Add(SectionLabel("Autosave Interval"));

            var labels = new List<string>();
            int cur = GameSettings.AutosaveSeconds;
            int curIdx = 0;
            for (int i = 0; i < GameSettings.AUTOSAVE_CHOICES.Length; i++)
            {
                int s = GameSettings.AUTOSAVE_CHOICES[i];
                labels.Add(s <= 0 ? "Off" : (s < 60 ? $"{s}s" : $"{s / 60}m"));
                if (s == cur) curIdx = i;
            }

            p.Add(Segmented(labels, curIdx, i =>
            {
                GameSettings.AutosaveSeconds = GameSettings.AUTOSAVE_CHOICES[i];
                rebuild?.Invoke();
            }));
            p.Add(Hint(cur <= 0
                ? "Autosave is OFF — the world only saves on quit / return to menu. Save often!"
                : $"The world autosaves in the background every {(cur < 60 ? cur + " seconds" : cur / 60 + " minute(s)")}."));
        }

        /// <summary>Keybinds — one rebindable row per action.</summary>
        /// <summary>14.50.0 - the keybind search text. Static so a rebuild
        /// after a rebind (or switching menus) keeps the filter you typed.</summary>
        private static string _keybindFilter = "";

        /// <summary>14.51.0 - what the search reads: 0 = the function names,
        /// 1 = the bound buttons. Two explicit buttons, as requested.</summary>
        private static int _keybindSearchMode;

        public static void KeybindTab(VisualElement p, MonoBehaviour host, Action rebuild)
        {
            // ── search bar + the two mode buttons ─────────────────────
            // Filtering toggles row visibility in place - no rebuild while
            // typing, so the field never loses focus mid-word.
            var search = new TextField { value = _keybindFilter };
            search.style.minHeight       = 30;
            search.style.marginBottom    = 4;
            search.style.backgroundColor = new StyleColor(T.BgCard);
            search.style.color           = new StyleColor(T.TextPrimary);
            search.style.fontSize        = 13;
            T.Radius(search, 5f);
            T.Border(search, 1, T.BorderDim);
            p.Add(search);

            var rows = new List<(VisualElement row, string funcHay, string keyHay)>();
            var nothing = Hint("No keybind matches that search.");
            nothing.style.display = DisplayStyle.None;

            void ApplyFilter()
            {
                string f = (_keybindFilter ?? "").Trim().ToLowerInvariant();
                int visible = 0;
                foreach (var (row, funcHay, keyHay) in rows)
                {
                    string hay = _keybindSearchMode == 1 ? keyHay : funcHay;
                    bool show = string.IsNullOrEmpty(f) || hay.Contains(f);
                    row.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                    if (show) visible++;
                }
                nothing.style.display = visible == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }

            var modeRow = Segmented(new[] { "Search By Function", "Search By Button" },
                _keybindSearchMode, i => { _keybindSearchMode = i; rebuild?.Invoke(); });
            modeRow.style.marginBottom = 4;
            p.Add(modeRow);

            var searchHint = Hint(_keybindSearchMode == 1
                ? "Type a button: F, Tab, Mouse1, LeftShift... Blank shows everything."
                : "Type a function: jump, inventory, screenshot... Blank shows everything.");
            searchHint.style.marginBottom = 8;
            p.Add(searchHint);
            p.Add(nothing);

            search.RegisterValueChangedCallback(e => { _keybindFilter = e.newValue; ApplyFilter(); });

            foreach (InputAction a in Enum.GetValues(typeof(InputAction)))
            {
                var row = new VisualElement();
                row.style.flexDirection   = FlexDirection.Row;
                row.style.alignItems      = Align.Center;
                row.style.marginBottom    = 5;
                row.style.paddingTop      = 6;
                row.style.paddingBottom   = 6;
                row.style.paddingLeft     = 10;
                row.style.paddingRight    = 10;
                row.style.backgroundColor = new StyleColor(T.BgCard);
                T.Radius(row, 5f);

                var lbl = new Label(ActionName(a));
                lbl.style.color    = new StyleColor(T.TextSecondary);
                lbl.style.fontSize = 12;
                lbl.style.flexGrow = 1;
                lbl.style.minHeight = 22;
                row.Add(lbl);

                var btn = T.SmallButton(GameSettings.GetKey(a), null, T.AccentTeal);
                btn.style.minWidth = 120;
                // This row's index in `rows` - captured at build time (the row is
                // appended right below), NOT at click time when every row exists.
                int rowIdx = rows.Count;
                btn.clickable.clicked += () =>
                {
                    btn.text = "Press key…";
                    btn.style.backgroundColor = new StyleColor(
                        new Color(T.AccentGold.r, T.AccentGold.g, T.AccentGold.b, 0.80f));
                    var cap = host.gameObject.AddComponent<KeyRebindCapture>();
                    // 17.20.1-dev: update THIS row in place. The full rebuild used to
                    // reset the keybind tab's scroll position to the top on every
                    // capture, which made binding anything below the fold a chore.
                    cap.onCaptured = code =>
                    {
                        GameSettings.SetKey(a, code);
                        btn.text = code;                       // combo codes read as stored: "Ctrl+B"
                        btn.style.backgroundColor = new StyleColor(T.AccentTeal);
                        if (rowIdx >= 0 && rowIdx < rows.Count)
                        {
                            var r = rows[rowIdx];
                            rows[rowIdx] = (r.row, r.funcHay, code.ToLowerInvariant());
                        }
                    };
                };
                row.Add(btn);
                p.Add(row);

                rows.Add((row,
                    ActionName(a).ToLowerInvariant(),
                    GameSettings.GetKey(a).ToLowerInvariant()));
            }

            ApplyFilter();
        }

        // ════════════════════════════════════════════════════════════
        //  WIDGETS
        // ════════════════════════════════════════════════════════════

        /// <summary>Bold section heading used between control groups.</summary>
        private static Label SectionLabel(string text)
        {
            var l = T.Subtitle(text);
            l.style.marginBottom = 6;
            return l;
        }

        private static Label Hint(string text)
        {
            var l = T.Muted(text);
            l.style.marginTop = 4;
            return l;
        }

        // ── Segmented chooser (graphical Low/Med/High/Ultra style) ────
        /// <summary>
        /// Row of connected pill buttons; the selected one glows with the cyan
        /// accent. Equal-width segments, full hover/press micro-interactions.
        /// </summary>
        public static VisualElement Segmented(IReadOnlyList<string> options, int selected, Action<int> onSelect)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap      = Wrap.Wrap;

            int currentSelected = selected;
            var segments = new List<VisualElement>(options.Count);
            var labels = new List<Label>(options.Count);

            void ApplySegmentStyles()
            {
                Color activeBg = new Color(T.AccentCyan.r, T.AccentCyan.g, T.AccentCyan.b, 0.20f);
                for (int j = 0; j < segments.Count; j++)
                {
                    bool isAct = j == currentSelected;
                    var s = segments[j];
                    var lbl = labels[j];
                    s.style.backgroundColor = new StyleColor(isAct ? activeBg : T.BgSlot);
                    T.Border(s, isAct ? 2 : 1, isAct ? T.AccentCyan : T.BorderDim);
                    lbl.style.color = new StyleColor(isAct ? T.TextPrimary : T.TextSecondary);
                }
            }

            for (int i = 0; i < options.Count; i++)
            {
                int idx = i;

                var seg = new VisualElement();
                seg.style.flexGrow        = 1;
                seg.style.flexBasis       = 0;
                seg.style.minWidth        = 70;
                seg.style.height          = 38;
                seg.style.marginRight     = 4;
                seg.style.marginBottom    = 4;
                seg.style.alignItems      = Align.Center;
                seg.style.justifyContent  = Justify.Center;
                T.Radius(seg, T.ButtonRadius);

                var l = new Label(Prettify(options[i]));
                l.style.fontSize = 12;
                l.style.unityFontStyleAndWeight = FontStyle.Bold;
                l.style.letterSpacing = 0.4f;
                l.pickingMode = PickingMode.Ignore;
                seg.Add(l);

                segments.Add(seg);
                labels.Add(l);

                // micro-interaction
                seg.style.transitionProperty = new List<StylePropertyName> { "scale", "background-color" };
                seg.style.transitionDuration = new List<TimeValue> { new TimeValue(0.10f, TimeUnit.Second), new TimeValue(0.10f, TimeUnit.Second) };
                seg.RegisterCallback<MouseEnterEvent>(_ =>
                {
                    seg.style.scale = new StyleScale(new Scale(new Vector3(1.03f, 1.03f, 1f)));
                    if (idx != currentSelected) { seg.style.backgroundColor = new StyleColor(T.BgHover); T.Border(seg, 1, T.BorderBright); }
                });
                seg.RegisterCallback<MouseLeaveEvent>(_ =>
                {
                    seg.style.scale = new StyleScale(new Scale(Vector3.one));
                    if (idx != currentSelected) { seg.style.backgroundColor = new StyleColor(T.BgSlot); T.Border(seg, 1, T.BorderDim); }
                });
                VoxelEngine.FX.UiAudio.MarkClickable(seg);
                seg.RegisterCallback<ClickEvent>(_ =>
                {
                    currentSelected = idx;
                    ApplySegmentStyles();
                    onSelect?.Invoke(idx);
                });

                row.Add(seg);
            }

            ApplySegmentStyles();
            return row;
        }

        // ── Toggle row (label + description left, switch right) ────────
        public static VisualElement ToggleRow(string label, string desc, bool value, Action<bool> onToggle)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems    = Align.Center;

            var col = new VisualElement();
            col.style.flexGrow = 1;
            var l = new Label(label);
            l.style.color = new StyleColor(T.TextPrimary);
            l.style.fontSize = 13;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            col.Add(l);
            if (!string.IsNullOrEmpty(desc))
            {
                var d = T.Muted(desc);
                d.style.marginTop = 1;
                col.Add(d);
            }
            row.Add(col);

            row.Add(Switch(value, onToggle));
            return row;
        }

        /// <summary>Premium pill on/off switch with sliding knob + colour shift.</summary>
        public static VisualElement Switch(bool value, Action<bool> onToggle)
        {
            bool state = value;

            // Geometry (kept as named constants so the knob is always perfectly
            // centred regardless of future size tweaks).
            const float TrackW = 52f, TrackH = 28f, Border = 1f;
            const float Knob   = 22f;
            // Inner padding so the knob never touches the border. Vertically this
            // is what centres the knob: gap top == gap bottom.
            const float Pad    = (TrackH - 2f * Border - Knob) / 2f; // → 2px

            var track = new VisualElement();
            track.style.width      = TrackW;
            track.style.height     = TrackH;
            track.style.flexShrink = 0;
            // Use flex layout to vertically centre the knob — no absolute top math.
            track.style.flexDirection = FlexDirection.Row;
            track.style.alignItems    = Align.Center;
            track.style.paddingLeft   = Pad;
            track.style.paddingRight  = Pad;
            T.Radius(track, TrackH / 2f);

            var knob = new VisualElement();
            knob.style.width  = Knob;
            knob.style.height = Knob;
            T.Radius(knob, Knob / 2f);
            knob.style.backgroundColor = new StyleColor(Color.white);
            knob.pickingMode = PickingMode.Ignore;
            // Slide horizontally via translate (the flexbox keeps it centred Y).
            knob.style.transitionProperty = new List<StylePropertyName> { "translate" };
            knob.style.transitionDuration = new List<TimeValue> { new TimeValue(0.12f, TimeUnit.Second) };
            track.Add(knob);

            // Distance the knob travels between the two states.
            float travel = TrackW - 2f * Border - 2f * Pad - Knob; // → 24px

            void Apply()
            {
                Color on  = T.AccentGreen;
                Color off = new Color(0.30f, 0.32f, 0.38f);
                track.style.backgroundColor = new StyleColor(state
                    ? new Color(on.r, on.g, on.b, 0.40f)
                    : new Color(off.r, off.g, off.b, 0.55f));
                T.Border(track, Border, state ? new Color(on.r, on.g, on.b, 0.80f) : T.BorderDim);
                knob.style.translate = new StyleTranslate(new Translate(
                    new Length(state ? travel : 0f, LengthUnit.Pixel),
                    new Length(0f, LengthUnit.Pixel), 0f));
            }
            Apply();

            VoxelEngine.FX.UiAudio.MarkClickable(track);
            track.RegisterCallback<ClickEvent>(_ => { state = !state; Apply(); onToggle?.Invoke(state); });
            return track;
        }

        // ── Dropdown row ──────────────────────────────────────────────
        public static VisualElement DropdownRow(string label, List<string> choices, int index, Action<int> onChange)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems    = Align.Center;
            row.style.marginBottom  = 8;

            var l = new Label(label);
            l.style.color = new StyleColor(T.TextSecondary);
            l.style.fontSize = 12;
            l.style.flexGrow = 1;
            row.Add(l);

            var dd = new DropdownField { choices = choices, index = Mathf.Clamp(index, 0, Mathf.Max(0, choices.Count - 1)) };
            dd.style.width = 220; dd.style.height = 30; dd.style.fontSize = 12;
            dd.RegisterValueChangedCallback(e =>
            {
                int ix = choices.IndexOf(e.newValue);
                if (ix >= 0) onChange?.Invoke(ix);
            });
            StyleInner(dd);
            row.Add(dd);
            return row;
        }

        // ── Slider rows (label + live readout above the slider) ───────
        public static VisualElement IntSliderRow(string label, int min, int max, int value, string suffix, Action<int> onChange)
        {
            var wrap = new VisualElement();
            var readout = ReadoutLabel($"{label}  —  {value}{suffix}");
            wrap.Add(readout);

            var s = new SliderInt(min, max) { value = value, showInputField = true };
            s.style.marginBottom = 4;
            s.RegisterValueChangedCallback(e =>
            {
                readout.text = $"{label}  —  {e.newValue}{suffix}";
                onChange?.Invoke(e.newValue);
            });
            StyleInner(s);
            wrap.Add(s);
            return wrap;
        }

        public static VisualElement FloatSliderRow(string label, float min, float max, float value, string fmt, string suffix, Action<float> onChange)
        {
            var wrap = new VisualElement();
            var readout = ReadoutLabel($"{label}  —  {value.ToString(fmt)}{suffix}");
            wrap.Add(readout);

            var s = new Slider(min, max) { value = value, showInputField = true };
            s.style.marginBottom = 4;
            s.RegisterValueChangedCallback(e =>
            {
                readout.text = $"{label}  —  {e.newValue.ToString(fmt)}{suffix}";
                onChange?.Invoke(e.newValue);
            });
            StyleInner(s);
            wrap.Add(s);
            return wrap;
        }

        public static VisualElement PercentSliderRow(string label, int value, Action<int> onChange)
            => IntSliderRow(label, 0, 100, value, "%", onChange);

        private static Label ReadoutLabel(string text)
        {
            var l = new Label(text);
            l.style.color    = new StyleColor(T.TextSecondary);
            l.style.fontSize = 12;
            l.style.minHeight = 20;
            l.style.marginBottom = 3;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            return l;
        }

        // ════════════════════════════════════════════════════════════
        //  RESOLUTION / REFRESH-RATE HELPERS
        // ════════════════════════════════════════════════════════════
        private static void BuildResolutionDropdown(VisualElement p, Action rebuild)
        {
            var res = Screen.resolutions;
            var seen = new HashSet<long>();
            var dims = new List<Vector2Int>();
            foreach (var r in res)
            {
                long key = ((long)r.width << 32) | (uint)r.height;
                if (seen.Add(key)) dims.Add(new Vector2Int(r.width, r.height));
            }
            // Fallback when the platform reports nothing (e.g. some editor states).
            if (dims.Count == 0)
                dims.Add(new Vector2Int(Screen.width, Screen.height));

            var choices = new List<string>();
            int curIdx = 0;
            for (int i = 0; i < dims.Count; i++)
            {
                choices.Add($"{dims[i].x} × {dims[i].y}");
                if (dims[i].x == GameSettings.ResolutionWidth && dims[i].y == GameSettings.ResolutionHeight)
                    curIdx = i;
            }

            p.Add(DropdownRow("Resolution", choices, curIdx, i =>
            {
                GameSettings.ResolutionWidth  = dims[i].x;
                GameSettings.ResolutionHeight = dims[i].y;
                rebuild?.Invoke();
            }));
        }

        private static void BuildRefreshRateDropdown(VisualElement p, Action rebuild)
        {
            var res = Screen.resolutions;
            var rates = new SortedSet<int>();
            foreach (var r in res)
            {
                int hz = Mathf.RoundToInt((float)r.refreshRateRatio.value);
                if (hz > 0) rates.Add(hz);
            }
            if (rates.Count == 0)
                rates.Add(Mathf.Max(1, Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value)));

            // Zero is the monitor-following mode; explicit Hz values remain available
            // for players who want a fixed display mode or cap.
            var list = new List<int> { GameSettings.DEFAULT_REFRESH_RATE };
            list.AddRange(rates);
            var choices = new List<string>();
            int curIdx = 0;
            for (int i = 0; i < list.Count; i++)
            {
                choices.Add(i == 0 ? "Monitor (Auto)" : $"{list[i]} Hz");
                if (list[i] == GameSettings.RefreshRate) curIdx = i;
            }

            p.Add(DropdownRow("Refresh Rate", choices, curIdx, i =>
            {
                GameSettings.RefreshRate = list[i];
                rebuild?.Invoke();
            }));
        }

        // ════════════════════════════════════════════════════════════
        //  TEXT-COLOUR FIX FOR DARK BACKGROUNDS
        // ════════════════════════════════════════════════════════════
        /// <summary>
        /// Forces every text-rendering descendant of a slider / dropdown to use
        /// our theme colour. Unity's input controls are deep trees where `color`
        /// does not cascade onto the inner TextElement that draws glyphs.
        /// </summary>
        public static void StyleInner(VisualElement field)
        {
            if (field == null) return;

            void Apply(VisualElement root)
            {
                var input = root.Q(className: "unity-base-text-field__input")
                            ?? root.Q("unity-text-input");
                if (input != null)
                {
                    input.style.color           = new StyleColor(T.TextPrimary);
                    input.style.backgroundColor = new StyleColor(T.BgCard);
                    input.style.unityTextAlign  = TextAnchor.MiddleLeft;
                }
                root.Query<TextElement>().ForEach(te => te.style.color = new StyleColor(T.TextPrimary));
            }

            Apply(field);
            field.RegisterCallback<AttachToPanelEvent>(_ => Apply(field));
            field.RegisterCallback<GeometryChangedEvent>(_ => Apply(field));
            field.RegisterCallback<ChangeEvent<string>>(_ => Apply(field));
            field.RegisterCallback<ChangeEvent<int>>(_ => Apply(field));
            field.RegisterCallback<ChangeEvent<float>>(_ => Apply(field));
        }

        /// <summary>The name a keybind row shows (18.16.0-dev: pulled out of the row
        /// builder so the visible label and the "search by function" haystack can
        /// never drift apart again).</summary>
        private static string ActionName(InputAction a) => a switch
        {
            InputAction.ToggleFly => "Toggle Jetpack",
            InputAction.Ping      => "Ping Location",   // the ping at the crosshair
            _ => Prettify(a.ToString())
        };

        // ── Pretty-print enum / camelCase names → "Mouse Sensitivity" etc. ──
        private static string Prettify(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            var sb = new System.Text.StringBuilder(raw.Length + 4);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(raw[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
