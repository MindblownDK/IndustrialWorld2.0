// Assets/Scripts/VoxelEngine/UI/WorldInspectionHud.cs

using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Building;
using VoxelEngine.Building.Tiered;
using VoxelEngine.Combat;
using VoxelEngine.Core;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Materials;
using VoxelEngine.Power;
using VoxelEngine.Simulation;
using VoxelEngine.Transport;
using T = VoxelEngine.UI.UITheme;

namespace VoxelEngine.UI
{
    /// <summary>
    /// Premium top-left context overlay describing the block, machine, creature, or
    /// item currently under the crosshair. The overlay is informational only and
    /// never captures pointer input.
    /// </summary>
    public static class WorldInspectionHud
    {
        private const float ProbeInterval = 0.10f;
        // Match the modern 16 m build reach so what you can build at, you can read at.
        private const float ProbeDistance = 16f;
        private static readonly RaycastHit[] s_probeHits = new RaycastHit[128];

        private static VisualElement _uiRoot;
        private static VisualElement _card;
        private static Label _title;
        private static Label _detail;
        private static Inventory _repairInventory;   // 14.61.0 - welder cost readout
        private static VoxelEngine.Player.PlayerInteractionTool _interactionTool;
        private static Label _status;
        private static VisualElement _healthRow;
        private static VisualElement _healthFill;
        private static Label _healthLabel;
        private static float _nextProbe;
        private static string _lastSignature, _lastInventorySignature;
        private static ItemDefinition _lastInventoryDefinition;
        private static int _lastInventoryCount, _lastInventoryDurability, _lastInventoryMaxDurability;
        private static ItemStack _hoveredItem;
        private static bool _visible;

        private struct TargetInfo
        {
            public string title;
            public string detail;
            public string status;
            public float health01;
            public string healthText;
            public bool showHealth;
        }

        public static void EnsureMounted(VisualElement uiRoot)
        {
            if (uiRoot == null) return;
            bool cardComplete = _card != null && _title != null && _title.parent != null
                && _detail != null && _detail.parent != null
                && _status != null && _status.parent != null
                && _healthRow != null && _healthRow.parent != null
                && _healthFill != null && _healthFill.parent != null
                && _healthLabel != null && _healthLabel.parent != null;
            if (_uiRoot == uiRoot && cardComplete && _card.parent == uiRoot) return;
            _uiRoot = uiRoot;
            if (_card != null && _card.parent != null) _card.RemoveFromHierarchy();
            _card = null;
            _title = null;
            _detail = null;
            _status = null;
            _healthRow = null;
            _healthFill = null;
            _healthLabel = null;
            _hoveredItem = null;
            _lastInventorySignature = null;
            _lastInventoryDefinition = null;
            _nextProbe = 0f;

            // 9.16.0 field round — a remount builds a FRESH card at opacity 0. If the
            // static _visible flag survives from the old card (world reload, UI layer
            // rebuild), Show() early-returns and the new card never fades in — the
            // "works on first load, gone after reload" bug. Reset the visibility state
            // so the rebuilt card is shown by the next probe.
            _visible = false;
            _lastSignature = null;

            _card = new VisualElement { name = "WorldInspectionHud" };
            _card.style.position = Position.Absolute;
            _card.style.left = 16;
            _card.style.top = 18;
            _card.style.width = 310;
            _card.style.paddingLeft = 14;
            _card.style.paddingRight = 14;
            _card.style.paddingTop = 11;
            _card.style.paddingBottom = 11;
            _card.style.opacity = 0f;
            _card.style.translate = new StyleTranslate(new Translate(new Length(-10f, LengthUnit.Pixel), new Length(0f, LengthUnit.Pixel), 0f));
            _card.style.transitionProperty = new System.Collections.Generic.List<StylePropertyName> { "opacity", "translate" };
            _card.style.transitionDuration = new System.Collections.Generic.List<TimeValue>
            {
                new(0.13f, TimeUnit.Second),
                new(0.13f, TimeUnit.Second)
            };
            _card.pickingMode = PickingMode.Ignore;
            LcdHudTheme.ApplyChassis(_card, new Color(LcdHudTheme.Bezel.r, LcdHudTheme.Bezel.g, LcdHudTheme.Bezel.b, 0.96f), 3f);
            LcdHudTheme.AddAnimatedScanlines(_card, 3, 6f, 18f);
            uiRoot.Add(_card);
            // Step aside while machine/chest panels are open — never overlap them.
            // The callback hands the yield scheduler this HUD's own visibility, so
            // it can never fade a HIDDEN card back in (14.64.2).
            LcdHudTheme.YieldWhileBlocking(_card, 0f, () => _visible ? 1f : 0f);

            var headingRow = new VisualElement();
            headingRow.style.flexDirection = FlexDirection.Row;
            headingRow.style.alignItems = Align.Center;
            headingRow.pickingMode = PickingMode.Ignore;
            _card.Add(headingRow);

            var accent = new VisualElement();
            accent.style.width = 3;
            accent.style.height = 34;
            accent.style.marginRight = 10;
            accent.style.backgroundColor = new StyleColor(T.AccentCyan);
            accent.pickingMode = PickingMode.Ignore;
            T.Radius(accent, 2f);
            headingRow.Add(accent);

            var textColumn = new VisualElement();
            textColumn.style.flexGrow = 1;
            textColumn.pickingMode = PickingMode.Ignore;
            headingRow.Add(textColumn);

            _title = new Label("TARGET");
            _title.style.fontSize = 13;
            _title.style.unityFontStyleAndWeight = FontStyle.Bold;
            _title.style.letterSpacing = 0.5f;
            _title.style.color = new StyleColor(LcdHudTheme.Phosphor);
            _title.pickingMode = PickingMode.Ignore;
            textColumn.Add(_title);

            _detail = new Label();
            _detail.style.fontSize = 9;
            _detail.style.marginTop = 2;
            _detail.style.letterSpacing = 0.6f;
            _detail.style.color = new StyleColor(LcdHudTheme.Caption);
            _detail.pickingMode = PickingMode.Ignore;
            textColumn.Add(_detail);

            _status = new Label();
            _status.style.fontSize = 10;
            _status.style.marginTop = 8;
            _status.style.color = new StyleColor(LcdHudTheme.Phosphor);
            _status.style.whiteSpace = WhiteSpace.Normal;
            _status.pickingMode = PickingMode.Ignore;
            _card.Add(_status);

            _healthRow = new VisualElement();
            _healthRow.style.marginTop = 8;
            _healthRow.pickingMode = PickingMode.Ignore;
            _card.Add(_healthRow);

            var healthHeader = new VisualElement();
            healthHeader.style.flexDirection = FlexDirection.Row;
            healthHeader.pickingMode = PickingMode.Ignore;
            _healthRow.Add(healthHeader);

            var healthCaption = new Label("INTEGRITY");
            healthCaption.style.flexGrow = 1;
            healthCaption.style.fontSize = 8;
            healthCaption.style.letterSpacing = 1f;
            healthCaption.style.color = new StyleColor(T.TextMuted);
            healthCaption.pickingMode = PickingMode.Ignore;
            healthHeader.Add(healthCaption);

            _healthLabel = new Label();
            _healthLabel.style.fontSize = 8;
            _healthLabel.style.color = new StyleColor(T.TextSecondary);
            _healthLabel.pickingMode = PickingMode.Ignore;
            healthHeader.Add(_healthLabel);

            var healthTrack = new VisualElement();
            healthTrack.style.height = 5;
            healthTrack.style.marginTop = 4;
            healthTrack.style.backgroundColor = new StyleColor(T.BgSlot);
            healthTrack.pickingMode = PickingMode.Ignore;
            T.Radius(healthTrack, 3f);
            _healthRow.Add(healthTrack);

            _healthFill = new VisualElement();
            _healthFill.style.height = Length.Percent(100);
            _healthFill.style.backgroundColor = new StyleColor(T.AccentGreen);
            _healthFill.pickingMode = PickingMode.Ignore;
            T.Radius(_healthFill, 3f);
            healthTrack.Add(_healthFill);
        }

        /// <summary>Bottom edge of the target card in panel pixels, or 0 while
        /// it is hidden. The chat overlay sits under this card (14.21.0), and
        /// the card's height changes with its content - a status line can wrap,
        /// the integrity bar comes and goes - so the thing below it has to read
        /// the real measured edge rather than trust a magic number.</summary>
        public static float BottomEdge
        {
            get
            {
                if (_card == null || !_visible) return 0f;
                float bottom = _card.layout.yMax;
                return float.IsNaN(bottom) ? 0f : bottom;
            }
        }

        public static void BindInventoryItem(VisualElement element, ItemStack stack)
        {
            if (element == null || stack == null || stack.IsEmpty || stack.item == null) return;
            var snapshot = stack.Clone();
            void Activate()
            {
                _hoveredItem = snapshot;
                ShowInventoryItem(snapshot);
            }
            element.RegisterCallback<PointerEnterEvent>(_ => Activate());
            element.RegisterCallback<PointerMoveEvent>(_ => Activate());
            element.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (_hoveredItem == snapshot) _hoveredItem = null;
                Hide();
            });
        }

        public static void ClearInventoryHover()
        {
            _hoveredItem = null;
        }

        public static void Tick()
        {
            // Rebuild if Unity replaced the UIDocument root or a partial UI refresh
            // detached one of the HUD's child elements. The controller supplies its
            // current HUD layer before ticking; this also keeps reloads self-healing.
            if (_uiRoot != null && _uiRoot.panel != null
                && (_card == null || _card.parent != _uiRoot
                    || _title == null || _title.parent == null
                    || _detail == null || _detail.parent == null
                    || _status == null || _status.parent == null
                    || _healthFill == null || _healthFill.parent == null))
                EnsureMounted(_uiRoot);
            if (_card == null || _card.parent == null) return;
            // 14.64.0 — closing a UI OVER a hovered item never fires PointerLeave,
            // so the hover stuck and the card showed that item forever. With no
            // blocking UI open nothing can be hovered: drop the sticky hover.
            if (_hoveredItem != null && !UIState.IsBlocking)
                _hoveredItem = null;
            if (_hoveredItem != null && !_hoveredItem.IsEmpty)
            {
                ShowInventoryItem(_hoveredItem);
                return;
            }
            if (UIState.WorldInputBlocked)
            {
                Hide();
                return;
            }

            if (Time.unscaledTime < _nextProbe) return;
            _nextProbe = Time.unscaledTime + ProbeInterval;

            ResolveInteractionTool();
            if (_interactionTool != null && _interactionTool.TryGetCachedTargetHit(out var cachedHit)
                && TryResolve(cachedHit, out var cachedInfo))
            {
                Show(cachedInfo);
                return;
            }

            var camera = ResolveInspectionCamera();
            if (camera == null)
            {
                Hide();
                return;
            }

            Ray ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            // Probe along the WHOLE ray and take the first hit that resolves into
            // displayable info. Don't give up at the first collider: ghosts, held-tool
            // viewmodels and other transient blockers must never swallow the card when
            // the player has items or tools in hand.
            if (!TryResolveAlongRay(ray, out var info) && !TryResolveVoxelAlongRay(ray, out info))
            {
                Hide();
                return;
            }
            Show(info);
        }

        private static VoxelEngine.Player.PlayerInteractionTool ResolveInteractionTool()
        {
            if (_interactionTool != null && _interactionTool.isActiveAndEnabled
                && _interactionTool.gameObject.activeInHierarchy) return _interactionTool;
            _interactionTool = null;
            var player = Object.FindAnyObjectByType<VoxelEngine.Player.PlayerController>();
            if (player != null)
                _interactionTool = player.GetComponentInChildren<VoxelEngine.Player.PlayerInteractionTool>(true);
            return _interactionTool;
        }

        private static Camera ResolveInspectionCamera()
        {
            ResolveInteractionTool();
            var main = Camera.main;
            if (main != null && main.isActiveAndEnabled && main.gameObject.activeInHierarchy) return main;

            var player = Object.FindAnyObjectByType<VoxelEngine.Player.PlayerController>();
            if (player == null) return null;

            var interaction = _interactionTool;
            if (interaction != null && interaction.shootCamera != null
                && interaction.shootCamera.isActiveAndEnabled
                && interaction.shootCamera.gameObject.activeInHierarchy)
                return interaction.shootCamera;

            var cameras = player.GetComponentsInChildren<Camera>(true);
            foreach (var candidate in cameras)
                if (candidate != null && candidate.isActiveAndEnabled && candidate.gameObject.activeInHierarchy)
                    return candidate;
            return null;
        }

        /// <summary>Walks every hit along the ray (closest first), skipping player
        /// children and known transient rigs, and resolves the FIRST informative one.</summary>
        private static bool TryResolveAlongRay(Ray ray, out TargetInfo info)
        {
            int count = Physics.RaycastNonAlloc(ray, s_probeHits, ProbeDistance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 1; i < count; i++)
            {
                var value = s_probeHits[i];
                int j = i - 1;
                while (j >= 0 && s_probeHits[j].distance > value.distance)
                { s_probeHits[j + 1] = s_probeHits[j]; j--; }
                s_probeHits[j + 1] = value;
            }
            var camera = ResolveInspectionCamera();
            var localPlayer = camera != null
                ? camera.GetComponentInParent<VoxelEngine.Player.PlayerController>()
                : Object.FindAnyObjectByType<VoxelEngine.Player.PlayerController>();
            Transform playerRoot = localPlayer != null ? localPlayer.transform : null;

            for (int i = 0; i < count; i++)
            {
                var candidate = s_probeHits[i];
                if (candidate.collider == null) continue;
                if (playerRoot != null && candidate.collider.transform.IsChildOf(playerRoot)) continue;
                if (localPlayer != null && VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(candidate.collider, localPlayer.transform)) continue;
                if (IsRuntimeSystemCollider(candidate.collider)) continue;
                // Skip transient rigs: build ghosts, viewmodels, held items.
                string rootName = candidate.collider.transform.root.name;
                if (IsTransientRigName(rootName)) continue;

                if (TryResolve(candidate, out info)) return true;
            }
            info = default;
            return false;
        }

        /// <summary>Never present bootstrap/LOD/helper colliders as inspectable world blocks.</summary>
        private static bool IsRuntimeSystemCollider(Collider collider)
        {
            if (collider == null) return true;
            // The planet-LOD safety shell/core must never be inspected as a block — the
            // real target is the streamed voxel terrain behind it.
            if (collider.GetComponentInParent<VoxelEngine.Cosmos.PlanetSafetyCollider>() != null) return true;
            string ownName = collider.gameObject.name;
            string rootName = collider.transform.root != null ? collider.transform.root.name : string.Empty;
            return ownName.IndexOf("Bootstrap", System.StringComparison.OrdinalIgnoreCase) >= 0
                || (collider.transform == collider.transform.root
                    && rootName.IndexOf("Bootstrap", System.StringComparison.OrdinalIgnoreCase) >= 0)
                || ownName.IndexOf("OceanLOD", System.StringComparison.OrdinalIgnoreCase) >= 0
                || ownName.IndexOf("PlanetLOD", System.StringComparison.OrdinalIgnoreCase) >= 0
                || ownName.IndexOf("NativeSphericalWater", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsTransientRigName(string rootName)
        {
            if (string.IsNullOrEmpty(rootName)) return false;
            return rootName.StartsWith("GridGhost", System.StringComparison.Ordinal)
                || rootName.StartsWith("BuildGhost", System.StringComparison.Ordinal)
                || rootName.StartsWith("Viewmodel", System.StringComparison.Ordinal)
                || rootName.StartsWith("PipePrecisionLatticePreview", System.StringComparison.Ordinal)
                || rootName.StartsWith("LedStretchGhost", System.StringComparison.Ordinal);
        }

        private static string FindRuinDisplayName(Transform source)
        {
            Transform named = null;
            for (Transform cursor = source; cursor != null; cursor = cursor.parent)
            {
                string candidate = cursor.name;
                if (candidate.StartsWith("Ruin_", System.StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith("Ruin ", System.StringComparison.OrdinalIgnoreCase))
                    named = cursor;
                if (candidate.IndexOf("Bootstrap", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    break;
            }

            string raw = (named != null ? named.name : source != null ? source.name : "Ruin")
                .Replace("(Clone)", string.Empty).Trim();
            if (raw.StartsWith("Ruin_", System.StringComparison.OrdinalIgnoreCase))
                raw = raw.Substring("Ruin_".Length);
            raw = raw.Replace('_', ' ').Trim();
            return string.IsNullOrWhiteSpace(raw) ? "Ruin" : raw;
        }

        private static bool IsSceneryRock(Transform source)
        {
            for (Transform cursor = source; cursor != null; cursor = cursor.parent)
            {
                string name = cursor.name.Replace("(Clone)", string.Empty)
                    .Replace('_', ' ').Replace('-', ' ').Trim();
                if (name.IndexOf("rock", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("boulder", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static T CachedComponent<T>(Collider collider) where T : Component
        {
            if (_interactionTool != null && _interactionTool.CachedTargetCollider == collider)
            {
                var cached = _interactionTool.GetCachedTarget<T>() as T;
                if (cached != null) return cached;
            }
            return collider != null ? collider.GetComponentInParent<T>() : null;
        }

        private static bool TryResolve(RaycastHit hit, out TargetInfo info)
        {
            info = default;
            if (hit.collider == null) return false;

            // An instrument is the thing a player aims at to ask what a line is doing, so it
            // answers before any generic block text. Both readouts are live and culture-fixed.
            if (TryDescribeInstrument(hit, out info)) return true;

            var dronePort = CachedComponent<DronePort>(hit.collider);
            if (dronePort != null)
            {
                info.title = string.IsNullOrWhiteSpace(dronePort.portName) ? "DRONE PORT" : dronePort.portName.ToUpperInvariant();
                info.detail = dronePort.heavyLiftMode ? "LONG-DISTANCE FREIGHT · HEAVY LIFT" : "LONG-DISTANCE FREIGHT";
                string carrier = $"{dronePort.EffectivePayload} ITEMS / FLIGHT";
                string battery = $"BATTERY {dronePort.BatteryWh:0.0}/{dronePort.batteryCapacityWh:0.#} WH";
                info.status = dronePort.IsBlocked
                    ? $"CARGO HELD · {dronePort.CargoTypeCount} TYPES / {dronePort.CargoCount} ITEMS · {carrier} · {battery}"
                    : dronePort.IsInFlight && dronePort.CargoTypeCount > 0
                        ? $"IN TRANSIT · {dronePort.CargoTypeCount} TYPES / {dronePort.CargoCount} ITEMS · {carrier} · {battery}"
                        : dronePort.IsInFlight ? $"RETURNING EMPTY · {carrier} · {battery}"
                        : dronePort.IsCharging ? $"CHARGING · {carrier} · {battery}"
                        : dronePort.BatteryWh > 0.01f ? $"STORED · {carrier} · {battery}" : dronePort.IsPowered ? $"EMPTY · {carrier} · {battery}" : $"NO POWER · {carrier} · {battery}";
                info.status += $" · {dronePort.VehicleServiceStatus}";
                return true;
            }

            var solar = CachedComponent<GridSolarPanel>(hit.collider);
            if (solar != null)
            {
                info.title = string.IsNullOrWhiteSpace(solar.blockName) ? "SOLAR PANEL" : solar.blockName.ToUpperInvariant();
                info.detail = "GRID POWER · SOLAR";
                info.status = $"{solar.SunlightStatus} · {solar.CurrentOutput:0}/{solar.maxOutput:0} W";
                ApplyPlacedHealth(solar.GetComponentInParent<PlacedBlock>(), ref info);
                return true;
            }

            var tree = hit.collider.GetComponentInParent<VoxelEngine.Trees.Tree>();
            if (tree != null)
            {
                // Runtime scatter meshes keep their source asset names (for example
                // "summer01"). Inspection is a gameplay label, not an asset browser.
                info.title = "Tree";
                info.detail = "VEGETATION · HARVESTABLE";
                info.status = "Harvestable with Axe or Hands for Wood Logs";
                info.showHealth = tree.maxHp > 0;
                info.health01 = tree.maxHp > 0 ? Mathf.Clamp01(tree.hp / (float)tree.maxHp) : 0f;
                info.healthText = $"{Mathf.Max(0, tree.hp)}/{tree.maxHp}";
                return true;
            }

            var brokenPump = hit.collider.GetComponentInParent<VoxelEngine.Generation.BrokenJackPump>();
            if (brokenPump != null)
            {
                info.title = "RUINED JACK PUMP";
                info.detail = "PIRATE RELIC SITE · HARVESTABLE";
                info.status = "Break down for Iron Plates · Marks an Infinite Crude Oil Node";
                info.showHealth = true;
                info.health01 = Mathf.Clamp01(1f);
                info.healthText = "SALVAGEABLE";
                return true;
            }

            // Setup-authored ruins are parented beneath CosmosBootstrap at runtime. Resolve
            // their own authored identity before the generic root fallback so that internal
            // controller names can never leak into the player-facing inspection card.
            var ruinChest = hit.collider.GetComponentInParent<VoxelEngine.Exploration.RuinChest>();
            var ruinDrop = hit.collider.GetComponentInParent<VoxelEngine.Exploration.RuinBlockDrop>();
            if (ruinChest != null || ruinDrop != null)
            {
                bool hasAuthoredChestName = ruinChest != null
                    && !string.IsNullOrWhiteSpace(ruinChest.ruinName)
                    && !string.Equals(ruinChest.ruinName, "Ruin", System.StringComparison.OrdinalIgnoreCase);
                string ruinName = hasAuthoredChestName
                    ? ruinChest.ruinName
                    : FindRuinDisplayName(hit.collider.transform);
                info.title = ruinName.ToUpperInvariant();
                info.detail = ruinChest != null ? "RUIN CACHE" : "RUIN SALVAGE";
                if (ruinChest != null)
                    info.status = ruinChest.isLooted ? "Cache opened" : "Unsearched cache";
                else if (ruinDrop.salvage != null)
                    info.status = $"Salvage: {Mathf.Max(1, ruinDrop.count)} × {ruinDrop.salvage.displayName}";
                else
                    info.status = "Salvageable ruin structure";
                return true;
            }

            // Automated defense network — ammo, filter, auto/manual, HP.
            var defense = hit.collider.GetComponentInParent<Damageable>();
            if (defense != null && DefenseStatus.TryDescribe(defense, out var dInfo))
            {
                info.title = dInfo.title;
                info.detail = dInfo.detail;
                info.status = dInfo.isEmpty
                    ? $"EMPTY · {dInfo.status}"
                    : (dInfo.isLow ? $"LOW · {dInfo.status}" : dInfo.status);
                info.showHealth = dInfo.showHealth;
                info.health01 = dInfo.health01;
                info.healthText = dInfo.healthText;
                return true;
            }

            var conveyor = hit.collider.GetComponentInParent<ConveyorBelt>();
            if (conveyor != null)
            {
                var placed = conveyor.GetComponentInParent<PlacedBlock>();
                info.title = placed?.Item != null ? placed.Item.displayName : $"{conveyor.speed} Conveyor";
                info.detail = $"{conveyor.speed} · {conveyor.shape}".ToUpperInvariant();
                info.status = $"Items in transit: {conveyor.Items.Count}/{Mathf.Max(1, conveyor.maxItems)}";
                ApplyPlacedHealth(placed, ref info);
                return true;
            }

            var chute = hit.collider.GetComponentInParent<ConveyorChute>();
            if (chute != null)
            {
                var placed = chute.GetComponentInParent<PlacedBlock>();
                info.title = placed?.Item != null ? placed.Item.displayName : "Conveyor Chute";
                info.detail = $"CHUTE · {chute.shape}";
                info.status = $"Items descending: {chute.Items.Count}/{Mathf.Max(1, chute.maxItems)}";
                ApplyPlacedHealth(placed, ref info);
                return true;
            }

            var funnel = hit.collider.GetComponentInParent<Funnel>();
            if (funnel != null)
            {
                var placed = funnel.GetComponentInParent<PlacedBlock>();
                info.title = placed?.Item != null ? placed.Item.displayName : "Funnel";
                info.detail = $"FUNNEL · {funnel.Mode}".ToUpperInvariant();
                info.status = $"Buffered: {funnel.BufferedCount}/{Mathf.Max(1, funnel.bufferSize)}";
                ApplyPlacedHealth(placed, ref info);
                return true;
            }

            var splitter = hit.collider.GetComponentInParent<ConveyorSplitter>();
            if (splitter != null)
            {
                var placed = splitter.GetComponentInParent<PlacedBlock>();
                info.title = placed?.Item != null ? placed.Item.displayName : $"Conveyor Splitter {splitter.tier}";
                info.detail = $"SPLITTER · {splitter.tier} · {splitter.RoutingMode}".ToUpperInvariant();
                info.status = $"Buffered: {splitter.BufferedCount}/{Mathf.Max(1, splitter.bufferSize)} · Outputs: {splitter.ConnectedOutputCount}/{Mathf.Max(1, splitter.OutputCount)}";
                ApplyPlacedHealth(placed, ref info);
                return true;
            }

            var biofarm = CachedComponent<VoxelEngine.Building.Biofarm>(hit.collider);
            if (biofarm != null)
            {
                info.title = "Biofarm Oxygen Garden";
                info.detail = $"LIFE SUPPORT · {biofarm.Status.ToUpperInvariant()}";
                info.status = $"O₂ {biofarm.OxygenBuffer:0.#}/{biofarm.bufferCapacity:0.#} · BIOMASS {biofarm.BiomassTimeRemaining:0}s"
                    + (biofarm.LastOfflineOxygen > 0.01f ? $" · OFFLINE +{biofarm.LastOfflineOxygen:0.#} O₂" : "");
                return true;
            }

            var oilRefinery = CachedComponent<VoxelEngine.Crafting.OilRefinery>(hit.collider);
            if (oilRefinery != null)
            {
                info.title = "Oil Refinery";
                info.detail = oilRefinery.Current != null ? $"OIL REFINING · {oilRefinery.Current.name.ToUpperInvariant()}" : "OIL REFINING";
                info.status = $"{(oilRefinery.IsOnline ? "ONLINE" : "OFFLINE")} · BATCH {Mathf.Clamp01(oilRefinery.Progress01) * 100f:0}%"
                    + (oilRefinery.OfflineCatchUpCapped ? " · CATCH-UP CAPPED"
                        : oilRefinery.LastOfflineBatches > 0 ? $" · OFFLINE +{oilRefinery.LastOfflineBatches} BATCHES" : "");
                return true;
            }

            var distillation = CachedComponent<VoxelEngine.Crafting.DistillationPlant>(hit.collider);
            if (distillation != null)
            {
                info.title = "Distillation Plant";
                info.detail = "FRACTIONATION · OFF-GAS";
                info.status = $"Accumulation {distillation.OffGasStored:0.#}/{distillation.offGasBufferCapacity:0.#} units · Buffer pressure {distillation.OffGasPressure01 * 100f:0}%"
                    + (distillation.OffGasBackedUp ? " · BACK-PRESSURE" : distillation.OffGasStored > 0.01f ? " · awaiting gas line / flare" : " · clear")
                    + (distillation.OfflineCatchUpCapped ? " · CATCH-UP CAPPED"
                        : distillation.LastOfflineBatches > 0 ? $" · OFFLINE +{distillation.LastOfflineBatches} BATCHES" : "");
                return true;
            }

            var stationaryFlare = CachedComponent<VoxelEngine.Industrial.FlareStack>(hit.collider);
            if (stationaryFlare != null)
            {
                info.title = "Flare Stack";
                info.detail = "FLARE · " + stationaryFlare.Status.ToUpperInvariant();
                info.status = $"Burn {stationaryFlare.BurnLoad01 * 100f:0}% · Total {stationaryFlare.TotalBurnedLitres:0} L (gas {stationaryFlare.TotalGasBurnedLitres:0})";
                return true;
            }

            var waterTank = CachedComponent<VoxelEngine.Fluids.WaterTank>(hit.collider);
            if (waterTank != null)
            {
                info.title = $"{waterTank.liquidType.DisplayName()} Tank";
                info.detail = "FLUID STORAGE";
                info.status = $"{waterTank.StoredLitres:0.#}/{waterTank.capacityLitres:0.#} L";
                return true;
            }

            var gasTank = CachedComponent<VoxelEngine.Gas.GasTank>(hit.collider);
            if (gasTank != null)
            {
                info.title = $"{gasTank.EffectiveType} Tank";
                info.detail = "GAS STORAGE";
                info.status = $"{gasTank.storedAmount:0}/{gasTank.capacity:0} units";
                return true;
            }

            var chest = CachedComponent<VoxelEngine.Building.Chest>(hit.collider);
            if (chest != null && chest.container != null)
            {
                info.title = string.IsNullOrWhiteSpace(chest.displayName) ? "Chest" : chest.displayName;
                info.detail = "STORAGE";
                info.status = DescribeInventory(chest.container);
                return true;
            }

            var drawer = CachedComponent<VoxelEngine.Storage.StorageDrawer>(hit.collider);
            if (drawer != null)
            {
                info.title = drawer.GetComponent<PlacedBlock>()?.Item?.displayName ?? "Storage Drawer";
                info.detail = "STORAGE";
                info.status = drawer.storedItem != null
                    ? $"{drawer.storedItem.displayName}: {drawer.storedCount:N0}/{drawer.Capacity:N0}"
                    : "Empty";
                return true;
            }

            var cargoPad = CachedComponent<VoxelEngine.Transport.CargoLaunchPad>(hit.collider);
            if (cargoPad != null)
            {
                info.title = cargoPad.PadName;
                info.detail = $"INTERPLANETARY CARGO · {cargoPad.role.ToString().ToUpperInvariant()}";
                info.status = $"{cargoPad.Status} · HOLD {cargoPad.HeldItemCount} items · INBOUND " +
                    VoxelEngine.Transport.CargoFlightRegistry.CountInboundTo(cargoPad.PadName)
                    + $" · HANDOFF {cargoPad.handoffMode}: {cargoPad.HandoffStatus}";
                return true;
            }

            var groundPad = CachedComponent<VoxelEngine.Navigation.StaticRefuelPad>(hit.collider);
            if (groundPad != null)
            {
                info.title = string.IsNullOrWhiteSpace(groundPad.WaymarkLabel) ? "Refuel Pad" : groundPad.WaymarkLabel;
                info.detail = "WAYMARK · GROUND REFUEL";
                info.status = $"{(groundPad.WaymarkAcceptsTraffic ? "READY" : "OFFLINE")} · QUEUE {groundPad.QueueDepth}";
                return true;
            }

            bool usesTargetCache = _interactionTool != null
                && _interactionTool.CachedTargetCollider == hit.collider;
            var machine = usesTargetCache ? _interactionTool.GetCachedTarget<IMachine>() : null;
            if (!usesTargetCache)
            {
                var machineComponents = hit.collider.GetComponentsInParent<MonoBehaviour>(true);
                foreach (var behaviour in machineComponents)
                    if (behaviour is IMachine candidate) { machine = candidate; break; }
            }
            if (machine != null)
            {
                info.title = machine.MachineName;
                info.detail = "MACHINE";
                info.status = machine.IsOnline
                    ? $"{(machine.IsActive ? "Running" : "Idle")} · {machine.CurrentWattage:0} W"
                    : "Offline · no power";
                return true;
            }

            var powerNode = CachedComponent<PowerNode>(hit.collider);
            if (powerNode != null && CachedComponent<GridBlock>(hit.collider) == null)
            {
                info.title = hit.collider.GetComponentInParent<PlacedBlock>()?.Item?.displayName ?? powerNode.GetType().Name;
                info.detail = "POWER NETWORK";
                info.status = DescribePowerNode(powerNode);
                return true;
            }

            var gridBlock = CachedComponent<GridBlock>(hit.collider);
            if (gridBlock != null)
            {
                info.title = string.IsNullOrWhiteSpace(gridBlock.blockName) ? gridBlock.name : gridBlock.blockName;
                var connector = gridBlock as VoxelEngine.Navigation.GridConnectorBlock;
                info.detail = connector != null ? "GRID WAYMARK CONNECTOR" : "GRID BLOCK";
                info.status = DescribePower(gridBlock.gameObject);
                info.status = AppendGridSummary(gridBlock, info.status);
                if (gridBlock is VoxelEngine.GridSystem.GridDockingPort vehicleDock)
                    info.status = string.IsNullOrEmpty(info.status)
                        ? $"VEHICLE CARGO · {vehicleDock.DronePortServiceStatus}"
                        : $"{info.status} · VEHICLE CARGO · {vehicleDock.DronePortServiceStatus}";
                if (gridBlock is VoxelEngine.GridSystem.GridBiofarm gridBiofarm)
                {
                    info.detail = "GRID BIOFARM · LIFE SUPPORT";
                    string readout = $"O₂ {gridBiofarm.o2Stored:0.#}/{gridBiofarm.o2Capacity:0.#} · WATER {gridBiofarm.waterStored:0.#} · FUEL {gridBiofarm.BiomassTimeRemaining:0}s";
                    if (gridBiofarm.LastOfflineOxygen > 0.01f) readout += $" · OFFLINE +{gridBiofarm.LastOfflineOxygen:0.#} O₂";
                    info.status = string.IsNullOrEmpty(info.status) ? readout : $"{info.status} · {readout}";
                }
                if (gridBlock is VoxelEngine.GridSystem.GridSatellitePayload satellitePayload)
                {
                    info.detail = $"ORBITAL PAYLOAD · {satellitePayload.KindLabel}";
                    string blocked = satellitePayload.BlockedReason();
                    var body = blocked == null ? satellitePayload.ObservedBody : null;
                    string mode = $"{satellitePayload.RelayUpgradeLabel} ×{satellitePayload.RelayRangeMultiplier:0.#} · +{satellitePayload.RelayUpgradePowerDraw:0}W";
                    string relay = blocked == null
                        ? $"RELAY {mode} · {body?.DisplayName ?? "NO BODY"}"
                        : $"RELAY {mode} · {blocked}";
                    info.status = string.IsNullOrEmpty(info.status) ? relay : $"{info.status} · {relay}";
                }
                if (connector != null)
                {
                    string label = string.IsNullOrWhiteSpace(connector.WaymarkLabel) ? "UNNAMED" : connector.WaymarkLabel;
                    string waymark = $"WAYMARK {label} · QUEUE {connector.QueueDepth}";
                    info.status = string.IsNullOrEmpty(info.status) ? waymark : $"{info.status} · {waymark}";
                }
                info.status = AppendRouteStatus(gridBlock.Grid, info.status);
                var gpf = gridBlock.GetComponent<BlockPaint>();
                if (gpf != null && gpf.Finish != PaintFinishId.None)
                    info.status = string.IsNullOrEmpty(info.status)
                        ? $"Finish: {PaintFinishCatalog.DisplayName(gpf.Finish)}"
                        : $"{info.status} · {PaintFinishCatalog.DisplayName(gpf.Finish)}";
                info.showHealth = gridBlock.maxHP > 0f;
                info.health01 = gridBlock.maxHP > 0f ? Mathf.Clamp01(gridBlock.currentHP / gridBlock.maxHP) : 0f;
                info.healthText = $"{Mathf.Max(0f, gridBlock.currentHP):0}/{gridBlock.maxHP:0}";

                // 14.61.0 - repair cost while a WELDER is in hand: how much material
                // a full repair of this block takes, priced by the held welder.
                if (gridBlock.maxHP > 0f && gridBlock.currentHP < gridBlock.maxHP - 0.5f)
                {
                    var weldInv = _repairInventory != null ? _repairInventory
                        : (_repairInventory = UnityEngine.Object.FindAnyObjectByType<Inventory>());
                    var heldWelder = weldInv != null && !weldInv.ActiveStack.IsEmpty
                        ? weldInv.ActiveStack.item as WelderTool : null;
                    if (heldWelder != null && heldWelder.repairMaterial != null && heldWelder.hpPerMaterialUnit > 0f)
                    {
                        int units = Mathf.Max(1, Mathf.CeilToInt(
                            (gridBlock.maxHP - gridBlock.currentHP) / heldWelder.hpPerMaterialUnit));
                        string cost = $"REPAIR: {units} × {heldWelder.repairMaterial.displayName}";
                        info.status = string.IsNullOrEmpty(info.status) ? cost : $"{info.status} · {cost}";
                    }
                }

                // Live temperature once the plate is warm (9.30.0): lets the crew read
                // a landing pad or hull section before touching it.
                var thermal = gridBlock.Grid != null ? gridBlock.Grid.GetComponent<VoxelEngine.Thermal.GridThermalSystem>() : null;
                if (thermal != null)
                {
                    float temp = thermal.TemperatureOf(gridBlock);
                    var band = VoxelEngine.Thermal.ThermalRules.Band(gridBlock, temp);
                    if (band != VoxelEngine.Thermal.ThermalBand.Nominal)
                    {
                        string thermalText = $"{VoxelEngine.Thermal.ThermalRules.BandLabel(band)} {temp:0}°C";
                        info.status = string.IsNullOrEmpty(info.status) ? thermalText : $"{info.status} · {thermalText}";
                    }
                }
                return true;
            }

            var tiered = hit.collider.GetComponentInParent<PlacedTieredBlock>();
            if (tiered != null && tiered.definition != null)
            {
                int maximum = tiered.definition.GetStats(tiered.tier).hp;
                info.title = tiered.definition.displayName;
                info.detail = $"{tiered.tier} BUILDING".ToUpperInvariant();
                // Warn before the player knocks a leg out from under their base.
                info.status = StructuralLoadState.IsLoadBearing(tiered)
                    ? "LOAD-BEARING · other pieces rest on this"
                    : "Building Hammer construction piece";
                info.showHealth = maximum > 0;
                info.health01 = maximum > 0 ? Mathf.Clamp01(tiered.hp / (float)maximum) : 0f;
                info.healthText = $"{Mathf.Max(0, tiered.hp)}/{maximum}";
                return true;
            }

            // Asphalt reads as a road, not as a generic placed block: the shape word says what the
            // strip is doing here, the condition says what it is worth, and the run length is shown
            // because repair is priced by it — a player who cannot see how many cells share the wear
            // pool cannot predict what a repair will cost. Deliberately no name and no traffic count:
            // that is the road network readout, which the roadmap holds back until autopilot and
            // drone routing exist to consume it.
            var road = hit.collider.GetComponentInParent<VoxelEngine.Building.AsphaltRoad>();
            if (road != null && road.Run != null)
            {
                info.title = road.GetComponent<PlacedBlock>()?.Item?.displayName ?? "Asphalt Road";
                info.detail = road.ShapeLabel;
                float speedBonus = road.WalkSpeedMultiplier;
                string worth = Mathf.Approximately(speedBonus, 1f)
                    ? "no speed bonus"
                    : speedBonus > 1f
                        ? $"+{Mathf.RoundToInt((speedBonus - 1f) * 100f)}% on foot"
                        : $"{Mathf.RoundToInt((speedBonus - 1f) * 100f)}% on foot";
                info.status = road.IsSupported
                    ? $"{road.Run.ConditionLabel} · {worth} · {road.Run.BlockCount} cells share wear"
                    : "UNSUPPORTED · no surface";
                info.showHealth = true;
                info.health01 = 1f - road.Run.Wear01;
                info.healthText = $"SURFACE {Mathf.RoundToInt((1f - road.Run.Wear01) * 100f)}%";
                return true;
            }

            var placedBlock = hit.collider.GetComponentInParent<PlacedBlock>();
            if (placedBlock != null && placedBlock.Item != null)
            {
                info.title = placedBlock.Item.displayName;
                info.detail = string.IsNullOrWhiteSpace(placedBlock.Item.category)
                    ? "PLACED BLOCK"
                    : placedBlock.Item.category.ToUpperInvariant();
                info.status = DescribePower(placedBlock.gameObject);
                var heat = placedBlock.GetComponent<VoxelEngine.Thermal.PlacedBlockHeat>();
                if (heat != null)
                {
                    var band = VoxelEngine.Thermal.ThermalRules.Band(heat.TemperatureC);
                    if (band != VoxelEngine.Thermal.ThermalBand.Nominal)
                    {
                        string thermalText = $"{VoxelEngine.Thermal.ThermalRules.BandLabel(band)} {heat.TemperatureC:0}°C";
                        info.status = string.IsNullOrEmpty(info.status) ? thermalText : $"{info.status} · {thermalText}";
                    }
                }
                var pf = placedBlock.GetComponent<BlockPaint>();
                if (pf != null && pf.Finish != PaintFinishId.None)
                    info.status = string.IsNullOrEmpty(info.status)
                        ? $"Finish: {PaintFinishCatalog.DisplayName(pf.Finish)}"
                        : $"{info.status} · {PaintFinishCatalog.DisplayName(pf.Finish)}";
                ApplyPlacedHealth(placedBlock, ref info);
                return true;
            }

            var dropped = hit.collider.GetComponentInParent<DroppedItem>();
            if (dropped != null && dropped.stack != null && !dropped.stack.IsEmpty)
            {
                info.title = dropped.stack.item.displayName;
                info.detail = "DROPPED ITEM";
                info.status = $"Stack: {dropped.stack.count}";
                return true;
            }

            // Voxel asteroids are their own little worlds, so resolve them BEFORE the planet
            // voxel lookup and before the root-name fallback. Without this the label read
            // "SpaceAsteroidField" - the spawner the rocks are parented to - instead of the
            // material actually under the crosshair.
            var asteroid = hit.collider != null
                ? hit.collider.GetComponentInParent<VoxelEngine.Cosmos.AsteroidVoxelBody>()
                : null;
            if (asteroid != null)
            {
                Vector3 inside = hit.point - hit.normal.normalized * 0.45f;
                var astMat = asteroid.MaterialAt(inside);
                if (astMat == VoxelEngine.Materials.MaterialId.Air)
                    astMat = asteroid.MaterialAt(hit.point - hit.normal.normalized * 0.85f);

                var reg = ActiveWorld.Current?.MaterialRegistry;
                var astDef = reg != null ? reg.Get(astMat) : null;

                info.title = astDef != null && !string.IsNullOrWhiteSpace(astDef.displayName)
                    ? astDef.displayName
                    : astMat.ToString();
                info.detail = "ASTEROID";
                info.status = $"{asteroid.Remaining01 * 100f:0}% remaining · {hit.distance:0.0} m";
                return true;
            }

            if (IsSceneryRock(hit.collider.transform))
            {
                info.title = "Rocks";
                info.detail = "SCENERY";
                info.status = $"Distance: {hit.distance:0.0} m";
                return true;
            }

            var world = ActiveWorld.Current;
            if (world != null)
            {
                Vector3 samplePoint1 = hit.point - hit.normal.normalized * 0.55f;
                if (TryDescribeVoxel(world, world.WorldToVoxel(samplePoint1), out info)) return true;
                Vector3 samplePoint2 = hit.point - hit.normal.normalized * 0.25f;
                if (TryDescribeVoxel(world, world.WorldToVoxel(samplePoint2), out info)) return true;
                Vector3 samplePoint3 = hit.point - hit.normal.normalized * 0.85f;
                if (TryDescribeVoxel(world, world.WorldToVoxel(samplePoint3), out info)) return true;
            }

            // A terrain chunk without a resolved voxel should not become a meaningless root
            // object name; let the ray-marched voxel fallback below identify the real material.
            if (hit.collider.gameObject.name.StartsWith("Chunk_", System.StringComparison.Ordinal))
                return false;

            string fallback = hit.collider.transform.root.name;
            if (string.IsNullOrWhiteSpace(fallback)
                || fallback.IndexOf("Bootstrap", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            info.title = fallback.Replace("(Clone)", string.Empty).Trim();
            info.detail = "WORLD OBJECT";
            info.status = $"Distance: {hit.distance:0.0} m";
            return true;
        }

        private static bool TryResolveVoxelAlongRay(Ray ray, out TargetInfo info)
        {
            info = default;
            var world = ActiveWorld.Current;
            if (world == null) return false;

            Vector3Int lastVoxel = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            // A collider can be deferred for a newly streamed chunk while its voxel data is
            // already valid. Marching the short inspection reach keeps the top-left title alive
            // during that hand-off instead of flashing blank/no-object.
            for (float distance = 0.20f; distance <= ProbeDistance; distance += 0.25f)
            {
                Vector3Int voxelPosition = world.WorldToVoxel(ray.GetPoint(distance));
                if (voxelPosition == lastVoxel) continue;
                lastVoxel = voxelPosition;
                if (TryDescribeVoxel(world, voxelPosition, out info)) return true;
            }
            return false;
        }

        private static bool TryDescribeVoxel(IVoxelWorld world, Vector3Int voxelPosition, out TargetInfo info)
        {
            info = default;
            if (world == null) return false;
            Voxel voxel;
            if (world is VoxelEngine.Cosmos.SphereWorld sphere)
            {
                if (!sphere.TryGetVoxelReady(voxelPosition, out voxel)) return false;
            }
            else
            {
                voxel = world.GetVoxelWorld(voxelPosition);
            }
            if (voxel.density <= 0 && voxel.material == (byte)MaterialId.Air) return false;

            byte materialByte = voxel.material == (byte)MaterialId.LegacySolidFloor
                ? (byte)MaterialId.Stone
                : voxel.material;
            var definition = world.MaterialRegistry?.Get(materialByte);
            var materialId = (MaterialId)materialByte;
            // 9.16.0 field round — the material name ALWAYS resolves: authored display
            // name first, then the built-in name table (a registry can never be anonymous).
            info.title = definition != null && !string.IsNullOrWhiteSpace(definition.displayName)
                ? definition.displayName
                : MaterialRegistry.DefaultDisplayName(materialId);
            info.detail = "VOXEL MATERIAL";
            info.status = definition != null
                ? $"Hardness: {definition.hardness:0.0} · Mining tier: {definition.miningTier}"
                : $"Hardness: {MaterialRegistry.DefaultHardnessSafe(materialId):0.0} · Mining tier: {MaterialRegistry.DefaultMiningTierSafe(materialId)}";
            return true;
        }

        private static readonly System.Globalization.CultureInfo Fixed =
            System.Globalization.CultureInfo.InvariantCulture;

        /// <summary>
        /// Flow gauge and wattmeter readouts. One number per dial, one state word, all of it
        /// measured by Fluids/PipeTelemetry or Power/EnergyTelemetry - the HUD never invents a
        /// value and never formats with the player's culture.
        /// </summary>
        private static bool TryDescribeInstrument(RaycastHit hit, out TargetInfo info)
        {
            info = default;
            if (hit.collider == null) return false;

            var waterPipe = CachedComponent<VoxelEngine.Fluids.WaterPipe>(hit.collider);
            if (waterPipe != null && waterPipe.variant == VoxelEngine.Fluids.LiquidPipeVariant.FlowGauge)
            {
                VoxelEngine.Fluids.PipeSample sample = VoxelEngine.Fluids.PipeTelemetry.Sample(waterPipe);
                info.title = "FLOW GAUGE";
                info.detail = "INSTRUMENT - " + VoxelEngine.Fluids.PipeTelemetry.ServiceName(in sample).ToUpperInvariant();
                info.status = PipeInstrumentStatus(in sample);
                return true;
            }

            var gasPipe = CachedComponent<VoxelEngine.Gas.GasPipe>(hit.collider);
            if (gasPipe != null && gasPipe.variant == VoxelEngine.Fluids.LiquidPipeVariant.FlowGauge)
            {
                VoxelEngine.Fluids.PipeSample sample = VoxelEngine.Fluids.PipeTelemetry.Sample(gasPipe);
                info.title = "FLOW GAUGE";
                info.detail = "INSTRUMENT - " + VoxelEngine.Fluids.PipeTelemetry.ServiceName(in sample).ToUpperInvariant();
                info.status = PipeInstrumentStatus(in sample);
                return true;
            }

            var cable = CachedComponent<VoxelEngine.Power.PowerCable>(hit.collider);
            if (cable != null && cable.variant == VoxelEngine.Power.EnergyPipeVariant.Wattmeter)
            {
                VoxelEngine.Power.EnergySample sample = VoxelEngine.Power.EnergyTelemetry.Sample(cable);
                info.title = "WATTMETER";
                info.detail = "INSTRUMENT - ENERGY PIPE";
                info.status =
                    VoxelEngine.Power.EnergyTelemetry.StateLabel(sample.State)
                    + " · " + sample.Volts.ToString("0", Fixed) + " V"
                    + " · " + Watts(sample.Watts)
                    + " · LOAD " + sample.LoadPercent.ToString("0", Fixed) + " %"
                    + " · RATED " + Watts(sample.RatingWatts);
                return true;
            }

            return false;
        }

        private static string PipeInstrumentStatus(in VoxelEngine.Fluids.PipeSample sample)
        {
            string rated = sample.Liquid.HasValue
                ? "RATED " + sample.RatedLps.ToString("0.0", Fixed) + " L/s"
                : "RATED " + sample.RatedBar.ToString("0", Fixed) + " bar";
            return VoxelEngine.Fluids.PipeTelemetry.StateLabel(sample.State)
                + " · " + sample.PressureBar.ToString("0.00", Fixed) + " bar"
                + " (" + (sample.PressureBar * 100f).ToString("0", Fixed) + " kPa)"
                + " · " + sample.FlowLps.ToString("0.0", Fixed) + " L/s"
                + " · " + rated;
        }

        private static string Watts(float watts)
            => watts >= 1000f
                ? (watts / 1000f).ToString("0.0", Fixed) + " kW"
                : watts.ToString("0", Fixed) + " W";

        private static string DescribeInventory(IItemContainer container)
        {
            if (container == null) return string.Empty;
            var slots = container.Slots;
            int occupied = 0, items = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                var stack = slots[i];
                if (stack == null || stack.IsEmpty) continue;
                occupied++;
                items += stack.count;
            }
            return $"Inventory: {items:N0} items · {occupied}/{slots.Count} slots";
        }

        private static string AppendStatus(string status, string value)
            => string.IsNullOrEmpty(status) ? value : $"{status} · {value}";

        private static string DescribePowerNode(PowerNode node)
        {
            string status = node switch
            {
                PowerConsumer consumer => consumer.IsPowered
                    ? $"Powered · {consumer.wattsPerSecond:0} W demand"
                    : $"Unpowered · {consumer.wattsPerSecond:0} W demand",
                PowerGenerator generator => generator.isOn
                    ? $"Generating · {generator.wattsPerSecond:0} W"
                    : "Generator offline",
                _ => $"{node.Kind} · {node.neighbours.Count} links"
            };
            if (node.network != null && node.network.bottleneckWatts < float.MaxValue)
                status = AppendStatus(status, $"Bottleneck {node.network.bottleneckWatts:0} W");
            return status;
        }

        private static string AppendGridSummary(GridBlock block, string status)
        {
            if (block is GridBattery battery)
                status = AppendStatus(status, $"Battery {battery.storedWh:0}/{battery.capacityWh:0} Wh · {battery.TransferState}");
            if (block is VoxelEngine.Maritime.GridCustomEngine customEngine)
                status = AppendStatus(status, customEngine.StatusLine);
            if (block is VoxelEngine.Maritime.GridEngineWorks ew)
                status = AppendStatus(status, ew.StatusLine);
            if (block is VoxelEngine.Gas.GridFlareStack flare)
                status = AppendStatus(status, $"Flare {(flare.OxygenStarved ? "NO AIR" : flare.IsOpen ? "OPEN" : "SHUT")} · burn {flare.BurnLoad01 * 100f:0}% · gas {flare.TotalGasBurned:0} L");
            if (block is GridLiquidTank liquid)
            {
                status = AppendStatus(status, $"{liquid.liquidType.DisplayName()} {liquid.stored:0.#}/{liquid.capacity:0.#} L");
                // 21.7.0 — a residual fuel carries its temperature too, because "why is this
                // hull slow" is answered by the tank rather than by the engine.
                if (liquid.NeedsHeating)
                    status = AppendStatus(status,
                        VoxelEngine.Maritime.GridEngineWorks.Fmt(liquid.LiquidTemperatureC, "0.0")
                        + " °C · " + liquid.ThermalStateWord + " ("
                        + VoxelEngine.Maritime.GridEngineWorks.Fmt(liquid.FlowPercent, "0") + "% flow)");
            }
            if (block is GridGasTank gas)
                status = AppendStatus(status, $"{gas.gasType} {gas.stored:0}/{gas.capacity:0} units");
            if (block is IGridItemStore store && store.ItemStore != null)
                status = AppendStatus(status, DescribeInventory(store.ItemStore));
            var node = block.GetComponentInChildren<PowerNode>(true);
            if (node != null && string.IsNullOrEmpty(status)) status = DescribePowerNode(node);
            else if (node != null && node.network != null && node.network.bottleneckWatts < float.MaxValue)
                status = AppendStatus(status, $"Bottleneck {node.network.bottleneckWatts:0} W");
            return status;
        }

        private static string AppendRouteStatus(GridEntity grid, string status)
        {
            if (grid == null) return status;
            var route = grid.GetComponent<VoxelEngine.Navigation.GridRouteAutopilot>();
            return route != null && route.IsArmed
                ? AppendStatus(status, "AUTO ROUTE · " + route.StatusLine)
                : status;
        }

        private static void ShowInventoryItem(ItemStack stack)
        {
            if (stack == null || stack.IsEmpty || stack.item == null) return;
            var item = stack.item;
            int maxDurability = item is ToolItem tool ? tool.maxDurability : 0;
            if (ReferenceEquals(_lastInventoryDefinition, item) && _lastInventoryCount == stack.count
                && _lastInventoryDurability == stack.durability && _lastInventoryMaxDurability == maxDurability
                && ReferenceEquals(_lastSignature, _lastInventorySignature)) return;

            string detail = string.IsNullOrWhiteSpace(item.category)
                ? "INVENTORY ITEM"
                : item.category.ToUpperInvariant();
            string status = $"Stack: {stack.count}/{Mathf.Max(1, ItemStack.MaxItemsPerStack(item))} · Mass: {item.massPerUnit * stack.count:0.##}";
            if (maxDurability > 0)
                status += $" · Durability: {Mathf.Max(0, stack.durability)}/{maxDurability}";
            Show(new TargetInfo
            {
                title = item.displayName,
                detail = detail,
                status = status,
                showHealth = false
            });
            _lastInventoryDefinition = item;
            _lastInventoryCount = stack.count;
            _lastInventoryDurability = stack.durability;
            _lastInventoryMaxDurability = maxDurability;
            _lastInventorySignature = _lastSignature;
        }

        private static void ApplyPlacedHealth(PlacedBlock placed, ref TargetInfo info)
        {
            if (placed?.Item == null || placed.Item.blockHealth <= 0) return;
            info.showHealth = true;
            info.health01 = Mathf.Clamp01(placed.Hp / (float)placed.Item.blockHealth);
            info.healthText = $"{Mathf.Max(0, placed.Hp)}/{placed.Item.blockHealth}";
        }

        private static string DescribePower(GameObject target)
        {
            if (target == null) return string.Empty;
            var consumer = target.GetComponentInChildren<PowerConsumer>(true);
            if (consumer != null)
                return consumer.IsPowered
                    ? $"Powered · {consumer.wattsPerSecond:0} W demand"
                    : $"Unpowered · {consumer.wattsPerSecond:0} W demand";
            var generator = target.GetComponentInChildren<PowerGenerator>(true);
            if (generator != null)
                return generator.isOn
                    ? $"Generating · {generator.wattsPerSecond:0} W"
                    : "Generator offline";
            return string.Empty;
        }

        private static void Show(TargetInfo info)
        {
            if (_card == null || _title == null || _detail == null || _status == null
                || _healthRow == null || _healthFill == null || _healthLabel == null) return;
            string signature = $"{info.title}|{info.detail}|{info.status}|{info.healthText}";
            if (signature != _lastSignature)
            {
                _lastSignature = signature;
                _title.text = info.title;
                _detail.text = info.detail;
                _status.text = info.status;
                _status.style.display = string.IsNullOrWhiteSpace(info.status) ? DisplayStyle.None : DisplayStyle.Flex;
                _healthRow.style.display = info.showHealth ? DisplayStyle.Flex : DisplayStyle.None;
                if (info.showHealth)
                {
                    _healthFill.style.width = new StyleLength(new Length(info.health01 * 100f, LengthUnit.Percent));
                    _healthFill.style.backgroundColor = new StyleColor(Color.Lerp(T.AccentRed, T.AccentGreen, info.health01));
                    _healthLabel.text = info.healthText;
                }
            }

            if (_visible) return;
            _visible = true;
            _card.style.opacity = 1f;
            _card.style.translate = new StyleTranslate(new Translate(new Length(0f, LengthUnit.Pixel), new Length(0f, LengthUnit.Pixel), 0f));
        }

        public static void Hide()
        {
            if (_card == null || !_visible) return;
            _visible = false;
            _lastSignature = null;
            _card.style.opacity = 0f;
            _card.style.translate = new StyleTranslate(new Translate(new Length(-10f, LengthUnit.Pixel), new Length(0f, LengthUnit.Pixel), 0f));
        }
    }
}
