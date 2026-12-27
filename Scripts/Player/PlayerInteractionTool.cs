// Assets/Scripts/VoxelEngine/Player/PlayerInteractionTool.cs
//
// Replaces the old PickaxeTool. Routes LMB / RMB based on what's in the player's
// active hotbar slot AND what their crosshair is on.

using UnityEngine;
using System.Collections.Generic;
using VoxelEngine.Building;
using VoxelEngine.Building.Tiered;
using VoxelEngine.Core;
using VoxelEngine.Crafting;
using VoxelEngine.Items;
using VoxelEngine.Materials;
using VoxelEngine.Maritime;
using VoxelEngine.Modification;
using VoxelEngine.Networks;
using VoxelEngine.Settings;
using VoxelEngine.Trees;
using InputAction = VoxelEngine.Settings.InputAction;
using Tree        = VoxelEngine.Trees.Tree;

namespace VoxelEngine.Player
{
    public class PlayerInteractionTool : MonoBehaviour
    {
        [Header("Refs")]
        public Camera shootCamera;
        public VoxelEngine.Core.IVoxelWorld world;
        public MaterialRegistry registry;
        public Inventory inventory;

        [Header("Tuning")]
        public float reach = 8f;
        [Tooltip("Bare-hand mining stats — used when no pickaxe is held.")]
        public float handStrength = 25f;
        public float handBrushRadius = 1.0f;
        public int   handTier = 0;
        public float handFireRate = 2.5f;

        private float _nextHit;
        private ToolFeedback _feedback;
        private Collider _targetCollider, _promptCollider;
        private RaycastHit _targetHit;
        private bool _hasTargetHit;
        private static readonly RaycastHit[] s_interactionHits = new RaycastHit[128];
        private readonly List<Component> _targetComponents = new(32), _targetComponentsScratch = new(16);
        private readonly Dictionary<System.Type, Component> _targetCache = new(32);
        private string _promptKey, _drawbridgePromptAction;
        private int _promptState;

        // Lazy-init wrench runtime — only created the first time the player swings a wrench.
        private WrenchInteraction _wrench;
        // Two-click shaft pulley workflow for the consumable Mechanical Belt item.
        private MechanicalBeltInteraction _mechanicalBelt;

        private void Awake()
        {
            SyncActiveWorld();
            if (shootCamera== null) shootCamera= Camera.main;
            if (inventory  == null) inventory  = GetComponentInParent<Inventory>();
            if (registry   == null) registry   = Object.FindAnyObjectByType<MaterialRegistry>();
            if (shootCamera != null)
            {
                _feedback = shootCamera.GetComponent<ToolFeedback>();
                if (_feedback == null) _feedback = shootCamera.gameObject.AddComponent<ToolFeedback>();
            // Grid builder for ship/vehicle construction.
            if (GetComponent<VoxelEngine.GridSystem.GridBuilder>() == null)
            {
                var gb = gameObject.AddComponent<VoxelEngine.GridSystem.GridBuilder>();
                gb.buildCamera = shootCamera;
                gb.inventory = inventory;
            }
            }
        }

        /// <summary>Always route mining to the currently active spherical world, never a disabled legacy flat-world reference.</summary>
        private void SyncActiveWorld()
        {
            var active = VoxelEngine.Core.ActiveWorld.Current;
            if (active != null && !object.ReferenceEquals(world, active))
            {
                world = active;
                registry = active.MaterialRegistry;
                return;
            }
            if (world == null) world = active;
            if (registry == null && world != null) registry = world.MaterialRegistry;
        }

        private bool TryEquipActiveArmor()
        {
            if (inventory == null) return false;
            var armorStack = inventory.ActiveStack;
            if (armorStack == null || armorStack.IsEmpty || armorStack.item is not VoxelEngine.Combat.ArmorItem armor)
                return false;

            var equipment = inventory.GetComponent<VoxelEngine.Player.PlayerEquipment>();
            if (equipment == null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Armor", "Equipment slots are unavailable.", armor.icon, Color.yellow);
                return true;
            }

            var armorSlots = equipment.ArmorSlots;
            // Armor upgrades live on each ItemStack. Preserve all per-instance state
            // while returning the previously worn piece and equipping the new one.
            var currentStack = armorSlots.GetSlot(0);
            if (currentStack != null && !currentStack.IsEmpty)
            {
                armorSlots.SetSlot(0, new VoxelEngine.Items.ItemStack());
                var leftover = inventory.container.Insert(currentStack.Clone());
                if (leftover != null && !leftover.IsEmpty)
                    VoxelEngine.Items.DroppedItem.Spawn(leftover, transform.position + Vector3.up * 0.6f, Vector3.up);
            }

            armorSlots.SetSlot(0, new VoxelEngine.Items.ItemStack
            {
                item = armor,
                count = 1,
                durability = armorStack.durability,
                charge = armorStack.charge,
                payload = armorStack.payload,
            });
            inventory.container.SetSlot(inventory.activeHotbarIndex, new VoxelEngine.Items.ItemStack());
            inventory.container.RaiseChanged();
            VoxelEngine.UI.BuildFeedbackHud.Show("Equipped", armor.displayName, armor.icon, new Color(0.4f, 0.8f, 1f));
            return true;
        }

        private bool TryConsumeHeldFood(ItemStack stack)
        {
            if (stack == null || stack.IsEmpty || stack.item is not VoxelEngine.Farming.FoodItem food)
                return false;

            var stats = inventory != null ? inventory.GetComponent<VoxelEngine.Player.PlayerStats>() : null;
            if (stats == null) stats = GetComponentInParent<VoxelEngine.Player.PlayerStats>();
            if (stats == null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Food", "Player stats are unavailable.", food.icon, Color.yellow);
                return true;
            }

            float hungerGain = Mathf.Min(NonNegativeFinite(food.hungerRestore),
                Mathf.Max(0f, stats.MaxHunger - stats.Hunger));
            float healthGain = Mathf.Min(NonNegativeFinite(food.healthRestore),
                Mathf.Max(0f, stats.MaxHealth - stats.Health));
            if (hungerGain <= 0.001f && healthGain <= 0.001f)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Not hungry", "You are already satisfied; the food was not consumed.",
                    food.icon, new Color(0.85f, 0.60f, 0.15f));
                return true;
            }

            if (inventory == null || inventory.container == null || inventory.container.Remove(food, 1) < 1)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Food", "Could not remove the food from your inventory.",
                    food.icon, Color.yellow);
                return true;
            }

            if (hungerGain > 0f) stats.Feed(hungerGain);
            if (healthGain > 0f) stats.Heal(healthGain);

            var restored = new System.Collections.Generic.List<string>(2);
            if (hungerGain > 0.001f) restored.Add($"+{hungerGain:0.#} hunger");
            if (healthGain > 0.001f) restored.Add($"+{healthGain:0.#} HP");
            VoxelEngine.UI.BuildFeedbackHud.Show($"Ate {food.displayName}", string.Join(" · ", restored),
                food.icon, new Color(0.85f, 0.60f, 0.15f));
            return true;
        }

        private static float NonNegativeFinite(float value)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? 0f : Mathf.Max(0f, value);
        }

        public Collider CachedTargetCollider => _targetCollider;

        public T GetCachedTarget<T>() where T : class => GetTarget<T>();

        public bool TryGetCachedTargetHit(out RaycastHit hit)
        {
            hit = _targetHit;
            return isActiveAndEnabled && gameObject.activeInHierarchy && _hasTargetHit && _targetCollider != null;
        }

        private void ResolveTarget(Collider collider)
        {
            if (_targetCollider == collider) return;
            _targetCollider = collider;
            _targetComponents.Clear();
            _targetCache.Clear();
            for (var t = collider != null ? collider.transform : null; t != null; t = t.parent)
            {
                _targetComponentsScratch.Clear();
                t.GetComponents(_targetComponentsScratch);
                _targetComponents.AddRange(_targetComponentsScratch);
            }
        }

        private BridgeSpan GetAimedBridgeSpan()
        {
            var post = GetTarget<IndustrialWorld.Building.BridgeControlTarget>();
            if (post != null && post.Span != null && post.Span.CanOpen) return post.Span;
            var deck = GetTarget<AsphaltRoad>();
            return deck != null ? deck.Span : null;
        }

        private T GetTarget<T>() where T : class
        {
            var type = typeof(T);
            if (!_targetCache.TryGetValue(type, out var component))
            {
                component = null;
                for (int i = 0; i < _targetComponents.Count; i++)
                    if (_targetComponents[i] is T) { component = _targetComponents[i]; break; }
                _targetCache.Add(type, component);
            }
            return component as T;
        }

        private bool PromptChanged(Collider target, string key, int state)
        {
            bool changed = _promptCollider != target || _promptState != state
                || !string.Equals(_promptKey, key, System.StringComparison.Ordinal);
            _promptCollider = target;
            _promptKey = key;
            _promptState = state;
            return changed;
        }

        private void ShowPrompt(Collider target, string key, string action, int state = 0)
        {
            PromptChanged(target, key, state);
            VoxelEngine.UI.InteractionHud.Show(key, action);
        }

        private void Update()
        {
            // Shield blocking (14.37.0) resolves FIRST, before any early-out:
            // whatever stops the tool this frame must also lower the shield,
            // or a stale "blocking" would keep eating damage with a menu open.
            TickShieldBlock();
            if (VoxelEngine.UI.UIState.WorldInputBlocked) return;
            IsGrinding = false; // reset each frame — HandleGrind sets it true when active
            SyncActiveWorld();
            if (inventory  == null) inventory  = GetComponentInParent<Inventory>();
            if (registry   == null) registry   = Object.FindAnyObjectByType<MaterialRegistry>();
            // NOTE the deliberate absence of `world` here.
            //
            // This used to read `world == null || ...`, which meant the whole interaction
            // tool switched off in deep space - there is no planet voxel world out there.
            // That is why asteroids did nothing when hit: the asteroid branch further down
            // was unreachable, because Update returned before ever casting a ray.
            //
            // The planet-only paths below still guard on `world` individually, so nothing
            // that genuinely needs terrain can run without it.
            if (shootCamera == null || inventory == null) return;
            if (registry == null) registry = ResolveRegistry();

            bool mineHeld  = GameSettings.IsHeld (InputAction.Mine);
            bool mineDown  = GameSettings.WasPressed(InputAction.Mine);
            bool buildHeld = GameSettings.IsHeld (InputAction.Build);
            bool buildDown = GameSettings.WasPressed(InputAction.Build);

            // Wrench owns its own per-frame tick (selection timeout + indicator follow)
            // so call it BEFORE the early-out — otherwise a player holding the wrench
            // but not pressing any button never sees their selection time-out.
            if (_wrench != null) _wrench.Tick();
            if (_mechanicalBelt != null) _mechanicalBelt.Tick(inventory, shootCamera);

            var ray = shootCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0));
            // 17.44.9-dev: a placeable block is aimed with the BUILD reach, not the
            // interaction reach. The interaction reach is sized for reaching a machine's
            // panel; placing a machine three metres further away is normal, and the click
            // used to be refused because this ray - the one that hands the hit to
            // BuildSystem - stopped short of it.
            float rayLength = reach;
            if (inventory != null && !inventory.ActiveStack.IsEmpty
                && inventory.ActiveStack.item is BlockItem)
                rayLength = Mathf.Max(reach, VoxelEngine.Building.BuildSystem.BuildReach);
            bool hasHit = TryRaycastIgnoringSelf(ray, out var hit, rayLength);
            ResolveTarget(hasHit ? hit.collider : null);
            _hasTargetHit = hasHit;
            if (hasHit) _targetHit = hit;

            // ── ROAD PAVER — owns its per-frame tick ahead of every button early-out below,
            //    because between the two clicks NOTHING is held and the plan still has to redraw
            //    its ghost every frame.
            if (TryTickRoadPaver(hit, hasHit, mineDown, buildDown, buildHeld,
                                 ReadScrollY())) return;

            // ── RAIL LAYER — same reasoning as the paver: the plan lives between two clicks,
            //    so it needs a tick that runs before any button early-out below.
            if (TryTickRailLayer(hit, hasHit, mineDown, buildDown, ReadScrollY())) return;

            // Food use is self-targeted: consume on RMB before any raycast-dependent
            // branch so aiming into open air does not suppress eating.
            if (buildDown && TryConsumeHeldFood(inventory.ActiveStack)) return;

            // ── INTERACTION HUD (Context Prompts) ──
            if (hasHit && !VoxelEngine.UI.UIState.IsBlocking)
            {
                var cockpit = GetTarget<VoxelEngine.GridSystem.GridCockpit>();
                if (cockpit != null && cockpit.Pilot == null)
                {
                    string key = GameSettings.GetKey(InputAction.EnterCockpit);
                    ShowPrompt(hit.collider, key, "Enter Cockpit");

                    if (GameSettings.WasPressed(InputAction.EnterCockpit))
                    {
                        var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                        if (pc != null) cockpit.Enter(pc);
                    }
                    // Swallow input if we interacted? No, cockpits usually exclusive.
                    // But we want to hide it if we are looking at something else.
                }
                else
                {
                    // Mountable creature (horse): look at it and press the cockpit key to ride.
                    var horse = GetTarget<VoxelEngine.Fauna.RideableAnimal>();
                    if (horse != null && horse.Rider == null)
                    {
                        ShowPrompt(hit.collider, "H / RMB", "Mount Horse");
                        if (GameSettings.WasPressed(InputAction.EnterCockpit))
                        {
                            var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                            if (pc != null) horse.Enter(pc);
                        }
                    }
                    else
                    {
                        // Defense pieces: look prompt + H opens the shared defense panel.
                        // Artillery also offers RMB cockpit entry (handled below).
                        var defenseHit = GetTarget<VoxelEngine.Combat.Damageable>();
                        if (defenseHit != null &&
                            VoxelEngine.Combat.DefenseStatus.TryGetLookPrompt(defenseHit, out string defPrompt) &&
                            !VoxelEngine.UI.UIState.WorldInputBlocked)
                        {
                            bool isArtillery = defenseHit is VoxelEngine.Combat.Artillery ||
                                               GetTarget<VoxelEngine.Combat.Artillery>() != null;
                            string key = isArtillery ? "H" : "RMB";
                            ShowPrompt(hit.collider, key, defPrompt);
                            if (isArtillery && GameSettings.WasPressed(InputAction.EnterCockpit))
                            {
                                var art = defenseHit as VoxelEngine.Combat.Artillery
                                       ?? GetTarget<VoxelEngine.Combat.Artillery>();
                                if (art != null) VoxelEngine.UI.GameUIController.Instance?.OpenDefense(art);
                            }
                        }
                        // Drawbridges: aim at a deck and the interact key swings it — with or
                        // without the road paver in hand. The builder's binding is defensible for
                        // the player who laid the crossing; a ship's captain at the helm of a
                        // vessel asking for the channel is exactly who this prompt is for
                        // (9.44.2-dev). Also reached while the paver is held but idle: the paver's
                        // own interact branch above runs first on the same frame and handles the
                        // press, so the two paths can never double-handle one key.
                        else
                        {
                            var aimedSpan = GetAimedBridgeSpan();
                            if (aimedSpan != null && aimedSpan.CanOpen)
                            {
                                string bridgeKey = GameSettings.GetKey(InputAction.Interact);
                                bool shift = IsShiftHeld();
                                int bridgeState = (shift ? 1 : 0) | (aimedSpan.AutomationEnabled ? 2 : 0)
                                    | (aimedSpan.WantsOpen ? 4 : 0);
                                string automationLabel = aimedSpan.AutomationLabel ?? string.Empty;
                                bridgeState = unchecked(bridgeState * 397 ^ automationLabel.GetHashCode());
                                if (PromptChanged(hit.collider, bridgeKey, bridgeState))
                                    _drawbridgePromptAction = shift
                                        ? (aimedSpan.AutomationEnabled ? "Set Manual Control" : "Enable Automatic Control")
                                        : (aimedSpan.WantsOpen ? "Close Drawbridge" : "Open Drawbridge")
                                          + " · " + automationLabel + " · Shift: control mode";
                                VoxelEngine.UI.InteractionHud.Show(bridgeKey, _drawbridgePromptAction);
                                if (GameSettings.WasPressed(InputAction.Interact))
                                {
                                    OperateDrawbridge(aimedSpan, null);
                                }
                            }
                            else
                            {
                                _promptCollider = null; VoxelEngine.UI.InteractionHud.Hide();
                            }
                        }
                    }
                }
            }
            else
            {
                _promptCollider = null; VoxelEngine.UI.InteractionHud.Hide();
            }

            if (!mineHeld && !buildHeld && !buildDown) return;

            // Placement owns RMB whenever a placeable block is selected. This gate is
            // deliberately before every UI/seat interaction so aiming at a machine,
            // terminal, battery, turret, or screen never opens its UI underneath a
            // build attempt. GridBuilder handles GridBlockItem placement in parallel.
            if (buildDown && hasHit && TryHandleHeldBlockPlacement(hit, ray)) return;

            // RMB on a rideable horse mounts it (takes priority only when the player
            // is not trying to build on that surface).
            if (buildDown && hasHit)
            {
                var rmbHorse = GetTarget<VoxelEngine.Fauna.RideableAnimal>();
                if (rmbHorse != null && rmbHorse.Rider == null)
                {
                    var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                    if (pc != null && !pc.IsMounted) rmbHorse.Enter(pc);
                    return;
                }
            }

            // RMB an artillery -> enter cockpit. RMB a turret / flamethrower -> open defense panel.
            if (buildDown && hasHit)
            {
                var artRmb = GetTarget<VoxelEngine.Combat.Artillery>();
                if (artRmb != null && !VoxelEngine.UI.UIState.WorldInputBlocked)
                {
                    var pcRmb = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                    if (pcRmb != null) artRmb.EnterCockpit(pcRmb);
                    return;
                }
                var flameRmb = GetTarget<VoxelEngine.Combat.FlamethrowerTurret>();
                if (flameRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(flameRmb);
                    return;
                }
                var mortarRmb = GetTarget<VoxelEngine.Combat.MortarTurret>();
                if (mortarRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(mortarRmb);
                    return;
                }
                var giantRmb = GetTarget<VoxelEngine.Combat.GiantShellTurret>();
                if (giantRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(giantRmb);
                    return;
                }
                var aaRmb = GetTarget<VoxelEngine.Combat.AntiAirTurret>();
                if (aaRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(aaRmb);
                    return;
                }
                var energyRmb = GetTarget<VoxelEngine.Combat.EnergyRelicTurret>();
                if (energyRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(energyRmb);
                    return;
                }
                var turretRmb = GetTarget<VoxelEngine.Combat.Turret>();
                if (turretRmb != null)
                {
                    VoxelEngine.UI.GameUIController.Instance?.OpenDefense(turretRmb);
                    return;
                }
            }

            var heldStack = inventory.ActiveStack;

            // ── MECHANICAL BELT dispatch — RMB shaft → RMB shaft creates one
            // persistent belt link. Shift+RMB a shaft removes/refunds its belts.
            // Consume this input before generic grid UI so clicking a shaft never
            // opens its panel while the player is routing a drivetrain.
            if (!heldStack.IsEmpty && heldStack.item is MechanicalBeltItem mechanicalBelt)
            {
                if (buildDown)
                {
                    _mechanicalBelt ??= new MechanicalBeltInteraction();
                    if (hasHit) _mechanicalBelt.OnUse(hit, inventory, mechanicalBelt, IsShiftHeld());
                    else _mechanicalBelt.OnMiss(mechanicalBelt);
                    _nextHit = Time.time + 0.12f;
                    return;
                }
                if (mineHeld || buildHeld) return;
            }

            // ── WEAPON dispatch — LMB attacks with melee/ranged/thrown weapons, even when
            //    aiming at open sky (each mode does its own hit detection). ──
            if (mineHeld && !heldStack.IsEmpty && heldStack.item is VoxelEngine.Combat.WeaponItem wep
                && Time.time >= _nextHit)
            {
                HandleWeaponAttack(wep, ray);
                _nextHit = Time.time + Mathf.Max(0.1f, wep.attackCooldown);
                return;
            }

            // ── PAINT TOOL — LMB paints looked-at block; RMB cycles finish; Shift+RMB clears. ──
            if (!heldStack.IsEmpty && heldStack.item is PaintToolItem)
            {
                if (buildDown && Time.time >= _nextHit)
                {
                    if (IsShiftHeld())
                    {
                        if (hasHit)
                        {
                            if (!CanModifyHitOwnership(hit.collider))
                            {
                                _nextHit = Time.time + 0.2f;
                                return;
                            }
                            var host = GetTarget<Component>();
                            VoxelEngine.Building.BlockPaint.TryPaint(host, VoxelEngine.Building.PaintFinishId.None);
                        }
                        VoxelEngine.UI.BuildFeedbackHud.Show("Paint", "Cleared finish", null, Color.white);
                    }
                    else
                    {
                        PaintToolItem.Cycle(1);
                        VoxelEngine.UI.BuildFeedbackHud.Show("Paint", PaintToolItem.SelectedName, null, PaintToolItem.SelectedColor);
                    }
                    _nextHit = Time.time + 0.12f;
                    return;
                }

                if (mineDown && hasHit && Time.time >= _nextHit)
                {
                    if (!CanModifyHitOwnership(hit.collider))
                    {
                        _nextHit = Time.time + 0.25f;
                        return;
                    }
                    PaintToolItem.EnsureSelected();
                    var host = GetTarget<Component>();
                    bool ok = VoxelEngine.Building.BlockPaint.TryPaint(host, PaintToolItem.SelectedFinish);
                    if (ok)
                    {
                        GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Painted",
                            PaintToolItem.SelectedName,
                            null,
                            PaintToolItem.SelectedColor);
                        ConsumeDurability(heldStack);
                    }
                    else
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Paint", "Nothing paintable here", null, Color.yellow);
                    }
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, ((PaintToolItem)heldStack.item).fireRate);
                    return;
                }

                // Swallow held clicks so paint tool never mines/places by accident.
                if (mineHeld || buildHeld) return;
            }

            // Armor is a self-targeted equipment action. Resolve it before the
            // raycast early-out so RMB equips it while aiming into open air.
            if (buildDown && TryEquipActiveArmor()) return;

            if (!hasHit)
            {
                // A player in range with open air behind them: the physics ray
                // found nothing because avatars carry no colliders (14.35.0).
                // Every held item - and the bare fist - lands this swing.
                if (mineHeld && Time.time >= _nextHit)
                {
                    ResolveMeleeProfile(heldStack, out float skyDmg, out float skyRange,
                        out float skyRate, out var skyType);
                    if (VoxelEngine.Networking.PlayerCombat.TryFindAvatarHit(
                            ray, skyRange, 0.35f, out var skyAvatar, out var skyPoint, out _))
                    {
                        GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                        VoxelEngine.Networking.PlayerCombat.RequestDamage(
                            skyAvatar, skyDmg, skyType, skyPoint, ray.direction, skyRange);
                        if (!heldStack.IsEmpty && heldStack.item is ToolItem) ConsumeDurability(heldStack);
                        _nextHit = Time.time + 1f / Mathf.Max(0.1f, skyRate);
                        return;
                    }
                    VoxelEngine.Networking.PlayerCombat.LogSwingMiss(ray, skyRange);
                }

                // Mining tools still play their swing when aimed at the sky (nothing to hit).
                if (mineHeld && Time.time >= _nextHit
                    && !heldStack.IsEmpty && heldStack.item is ToolItem mt
                    && (mt.toolType == ToolType.Pickaxe || mt.toolType == ToolType.Axe))
                {
                    GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, mt.fireRate);
                    return;
                }
                // Unified pipes: extending a run by aiming at its open end has to work
                // even when the camera ray slips between the thin arm/cap visuals and
                // hits nothing at all. The BuildSystem ghost previews this exact chain
                // cell right now, so clicking here places what the player sees.
                if ((buildDown || buildHeld) && Time.time >= _nextHit
                    && !inventory.ActiveStack.IsEmpty
                    && inventory.ActiveStack.item is BlockItem heldPipe
                    && IsUnifiedPipeItem(heldPipe)
                    && BuildSystem.Instance != null
                    && BuildSystem.Instance.TryPlaceUnifiedPipeChain(heldPipe, ray))
                {
                    int takenPipe = inventory.container.Remove(heldPipe, 1);
                    if (takenPipe == 0) TryNetworkConsume(heldPipe, 1);
                    VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(heldPipe.displayName, heldPipe, 1);
                    _nextHit = Time.time + 0.2f;
                }
                return;
            }

            // ── WRENCH dispatch — short-circuits all other tool behaviour. ──
            //   LMB = connect/select  •  RMB = disconnect  •  Shift modifies both
            if (!heldStack.IsEmpty && heldStack.item is WrenchTool)
            {
                if (_wrench == null) _wrench = new WrenchInteraction();
                if (mineDown)  { _wrench.OnUse(hit, this);    _nextHit = Time.time + 0.15f; return; }
                if (buildDown) { _wrench.OnAltUse(hit);        _nextHit = Time.time + 0.15f; return; }
                // Holding either button without a fresh press: swallow input so the
                // wrench never accidentally mines a block or places a phantom item.
                if (mineHeld || buildHeld) return;
            }

            // While the Building Hammer has an active family, RMB belongs exclusively
            // to BuildSystemV2 placement. Prevent the generic interaction path from
            // opening or toggling the object underneath the placement ghost.
            if (!heldStack.IsEmpty && heldStack.item is Hammer
                && HammerBuildWheel.Instance != null && HammerBuildWheel.Instance.ActiveFamily.HasValue
                && (buildDown || buildHeld))
                return;

            // ── Storage drawer direct interaction ─────────────────────
            var drawer = GetTarget<VoxelEngine.Storage.StorageDrawer>();
            if (drawer != null && IsFrontHit(drawer.transform, hit))
            {
                if (mineDown && Time.time >= _nextHit)
                {
                    int amount = 1;
                    if (IsShiftHeld() && drawer.storedItem != null)
                        amount = Mathf.Max(VoxelEngine.Storage.StorageDrawer.DefaultBaseStackSize, ItemStack.MaxItemsPerStack(drawer.storedItem));
                    drawer.TryPlayerExtract(inventory, amount);
                    _nextHit = Time.time + 0.12f;
                    return;
                }
                if (buildDown && Time.time >= _nextHit)
                {
                    bool shiftHeld = IsShiftHeld();
                    if (!inventory.ActiveStack.IsEmpty)
                    {
                        bool moved = false;
                        if (shiftHeld)
                        {
                            var controller = VoxelEngine.Storage.StorageDrawerController.FindNearest(drawer.transform.position);
                            if (controller != null)
                            {
                                controller.RefreshLinks();
                                moved = controller.TryPlayerInsert(inventory, true, drawer.transform.position, requireExistingMatch: true);
                            }
                        }
                        if (!moved) drawer.TryPlayerInsert(inventory, shiftHeld);
                        _nextHit = Time.time + 0.12f;
                    }
                    else
                    {
                        UI.GameUIController.Instance?.OpenMachine(drawer);
                    }
                    return;
                }
                // The drawer front is an interaction face, not a mining face.
                // To break the drawer, hit any side/back face instead.
                if (mineHeld || buildHeld) return;
            }

            // ── Drawer controller direct insertion ───────────────────
            var drawerController = GetTarget<VoxelEngine.Storage.StorageDrawerController>();
            if (drawerController != null && buildDown && Time.time >= _nextHit && IsFrontHit(drawerController.transform, hit))
            {
                bool shiftHeld = IsShiftHeld();
                if (!inventory.ActiveStack.IsEmpty)
                {
                    drawerController.RefreshLinks();
                    drawerController.TryPlayerInsert(inventory, shiftHeld, drawerController.transform.position);
                    _nextHit = Time.time + 0.12f;
                }
                else
                {
                    UI.GameUIController.Instance?.OpenMachine(drawerController);
                }
                return;
            }

            // ---------- LMB ----------
            if (mineHeld)
            {
                if (Time.time < _nextHit) return;

                // 0) Another player? EVERYTHING attacks now (14.35.0) - fists,
                // pickaxes, torches, a raw fish. Avatars carry no colliders, so
                // they are swept analytically; the nearest physical surface still
                // wins, so a wall in front of the victim keeps absorbing the swing.
                ResolveMeleeProfile(heldStack, out float meleeDmg, out float meleeRange,
                    out float meleeRate, out var meleeType);
                if (VoxelEngine.Networking.PlayerCombat.TryFindAvatarHit(
                        ray, meleeRange, 0.35f, out var punchedAvatar, out var punchPoint, out var punchDist)
                    && punchDist < hit.distance)
                {
                    GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                    VoxelEngine.Networking.PlayerCombat.RequestDamage(
                        punchedAvatar, meleeDmg, meleeType, punchPoint, ray.direction, meleeRange);
                    if (!heldStack.IsEmpty && heldStack.item is ToolItem) ConsumeDurability(heldStack);
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, meleeRate);
                    return;
                }
                VoxelEngine.Networking.PlayerCombat.LogSwingMiss(ray, meleeRange);

                // 1) Tree?
                var tree = GetTarget<Tree>();
                if (tree != null) { HitTree(tree); return; }

                // 1b) Space asteroid? Rocks are VOXEL BODIES as of 11.27.0, not damageable
                // props - carve them like terrain instead of dealing damage to them.
                var asteroidBody = GetTarget<VoxelEngine.Cosmos.AsteroidVoxelBody>();
                if (asteroidBody != null)
                {
                    MineAsteroid(asteroidBody, ray, hit);
                    return;
                }

                var ruinedPump = GetTarget<VoxelEngine.Generation.BrokenJackPump>();
                if (ruinedPump != null)
                {
                    int dmg = (int)handStrength;
                    if (!inventory.ActiveStack.IsEmpty && inventory.ActiveStack.item is ToolItem rpTool)
                        dmg = (int)rpTool.strength;
                    ruinedPump.TakeDamage(new VoxelEngine.Combat.DamageEvent { amount = dmg, point = hit.point, direction = ray.direction });
                    _nextHit = Time.time + 0.15f;
                    return;
                }

                // Grid block breaking — resolver tolerates colliders sitting on child
                // visuals (maritime machinery, screens) instead of the block root.
                var gridBlock = ResolveGridBlockFromHit(hit);
                if (gridBlock != null)
                {
                    var grindStack = inventory.ActiveStack;
                    // 14.61.0 - welder first: the constructive twin of the grinder.
                    if (!grindStack.IsEmpty && grindStack.item is VoxelEngine.GridSystem.WelderTool welder)
                    {
                        HandleWeld(gridBlock, welder, hit);
                        return;
                    }
                    if (!grindStack.IsEmpty && grindStack.item is Hammer
                        && HammerBuildWheel.Instance != null && HammerBuildWheel.Instance.IsRepairMode)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Use a Welder",
                            "Hammer repair is for tiered building pieces and static BlockItems. Ship/grid blocks use the Welder.",
                            null, new Color(0.20f, 0.85f, 0.75f));
                        _nextHit = Time.time + 0.5f;
                        return;
                    }
                    if (!grindStack.IsEmpty && grindStack.item is VoxelEngine.GridSystem.GrinderTool grinder)
                    {
                        HandleGrind(gridBlock, grinder, hit);
                        return;
                    }
                    // Any other tool (or bare hands) damages the block so maritime
                    // blocks and screens can be broken exactly like any other structure.
                    HitGridBlockWithTool(gridBlock, hit);
                    return;
                }

                // Wild crop?
                var wildCrop = GetTarget<VoxelEngine.Farming.WildCrop>();
                if (wildCrop != null)
                {
                    int dmg = (int)handStrength;
                    float rate = handFireRate;
                    var wStack = inventory.ActiveStack;
                    if (!wStack.IsEmpty && wStack.item is ToolItem wt) { dmg = (int)wt.strength; rate = wt.fireRate; }
                    wildCrop.Hit(dmg, inventory);
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
                    return;
                }

                // 2a) Placed TIERED block?
                var tiered = GetTarget<PlacedTieredBlock>();
                if (tiered != null) { HitTieredBlock(tiered, hit); return; }

                // 2b) Placed legacy block?
                var placed = GetTarget<PlacedBlock>();
                if (placed != null) { BreakPlaced(placed, hit); return; }

                // 2c) A creature or any other damageable (14.35.0)? Any held
                // item is a weapon now - the profile above already decided the
                // numbers. Checked AFTER trees, grid blocks and placed blocks so
                // every working tool keeps doing its job first, and gated on
                // melee reach so a distant animal never eats a mining swing.
                var meleeTarget = GetTarget<VoxelEngine.Combat.IDamageable>();
                if (meleeTarget != null && meleeTarget.IsAlive)
                {
                    if (hit.distance <= meleeRange)
                    {
                        GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                        meleeTarget.TakeDamage(new VoxelEngine.Combat.DamageEvent {
                            amount = meleeDmg, type = meleeType,
                            point = hit.point, direction = ray.direction, source = gameObject });
                        if (!heldStack.IsEmpty && heldStack.item is ToolItem) ConsumeDurability(heldStack);
                        _nextHit = Time.time + 1f / Mathf.Max(0.1f, meleeRate);
                    }
                    return;   // never carve the terrain through a creature
                }

                // 2d) Non-tree, non-crop biome scatter prop (bushes, shrubs, small rocks, reeds, etc.)?
                var scatterProp = GetTarget<VoxelEngine.Scattering.ScatterHarvestTracker>();
                if (scatterProp != null && !scatterProp.isTree)
                {
                    int dmg = Mathf.Max(10, (int)handStrength);
                    float rate = handFireRate;
                    var sStack = inventory.ActiveStack;
                    if (!sStack.IsEmpty && sStack.item is ToolItem st)
                    {
                        dmg = Mathf.Max(10, (int)st.strength);
                        rate = st.fireRate;
                    }
                    GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                    scatterProp.HitProp(dmg);
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
                    return;
                }

                // 3) Voxel terrain.
                MineVoxel(ray, hit);
                return;
            }

            // ---------- RMB ----------
            var heldForPlace = inventory.ActiveStack;
            if (buildDown && !heldForPlace.IsEmpty && heldForPlace.item != null)
            {
                string heldId = heldForPlace.item.itemId ?? string.Empty;
                if (heldId == "hv_wire" || heldId.EndsWith("_lv_wire", System.StringComparison.OrdinalIgnoreCase))
                    return; // HighVoltageWireTool owns manual wire clicks.
            }

            if (buildDown)
            {
                // 0) Liquid Canister RMB. The canister exchanges liquid with the
                //    infinity jack pump, the water pump, the marine pump and grid
                //    liquid tanks, and scoops from liquid pools. Any other target
                //    falls through to the normal handlers untouched.
                var stackRmb = inventory.ActiveStack;
                if (!stackRmb.IsEmpty && stackRmb.item is LiquidCanister)
                {
                    if (!IsHoldingGridBlock())
                    {
                        // (a) Jack pump — fills the canister from the machine's own crude
                        //     tank (11.0.0-dev: the well holds liquid, not barrels).
                        var canJack = GetTarget<VoxelEngine.Crafting.Pumpjack>();
                        if (canJack != null)
                        {
                            if (canJack.TryFillCanister(stackRmb))
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                    $"Filled with {VoxelEngine.Items.LiquidType.CrudeOil.DisplayName()}", null,
                                    new Color(0.4f, 0.8f, 1f));
                            else
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                    "The jack pump only fills crude oil into a matching canister", null,
                                    new Color(1f, 0.6f, 0.2f));
                            inventory.container.RaiseChanged();
                            return;
                        }

                        // (b) World water pump — pour one click into its internal buffer.
                        var canPump = GetTarget<VoxelEngine.Fluids.WaterPump>();
                        if (canPump != null)
                        {
                            var pumpCarried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(stackRmb);
                            if (pumpCarried != null && pumpCarried.Value != canPump.liquidType)
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                    $"The pump only accepts {canPump.liquidType.DisplayName()}", null,
                                    new Color(1f, 0.6f, 0.2f));
                            else if (canPump.TryPourCanister(stackRmb))
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Poured into the pump", null,
                                    new Color(0.4f, 0.8f, 1f));
                            else
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Pump buffer is full", null,
                                    new Color(1f, 0.6f, 0.2f));
                            inventory.container.RaiseChanged();
                            return;
                        }

                        // (c) Marine water pump (ships) — water only.
                        var canMarine = GetTarget<VoxelEngine.Maritime.GridMarineWaterPump>();
                        if (canMarine != null)
                        {
                            if (canMarine.TryPourCanister(stackRmb))
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Poured into the marine pump", null,
                                    new Color(0.4f, 0.8f, 1f));
                            else
                                VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                    "The marine pump only accepts water", null, new Color(1f, 0.6f, 0.2f));
                            inventory.container.RaiseChanged();
                            return;
                        }

                        // (d) Grid liquid tank — pour one click in; an EMPTY canister draws
                        //     one click of the tank's liquid instead.
                        var canTank = GetTarget<VoxelEngine.GridSystem.GridLiquidTank>();
                        if (canTank != null)
                        {
                            if (VoxelEngine.Items.LiquidCanister.CarriedLiquid(stackRmb) != null)
                            {
                                if (canTank.TryPourCanister(stackRmb))
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Poured into the tank", null,
                                        new Color(0.4f, 0.8f, 1f));
                                else
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                        "Tank is full or carries a different liquid", null,
                                        new Color(1f, 0.6f, 0.2f));
                            }
                            else
                            {
                                if (canTank.TryFillCanister(stackRmb))
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                        $"Filled with {canTank.liquidType.DisplayName()}", null,
                                        new Color(0.4f, 0.8f, 1f));
                                else
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Tank is empty", null,
                                        new Color(1f, 0.6f, 0.2f));
                            }
                            inventory.container.RaiseChanged();
                            return;
                        }
                    }

                    // (e) World target: RMB on a liquid pool scoops one click (500 ml) — the
                    //     first scoop fixes the canister's liquid, later scoops must match.
                    {
                        var carriedCan = VoxelEngine.Items.LiquidCanister.CarriedLiquid(stackRmb);
                        // Scooping needs terrain voxels; in deep space there is no world to
                        // scoop from, so skip rather than dereference a null world.
                        if (world == null) return;
                        var posCan = world.WorldToVoxel(hit.point + hit.normal * 0.5f);
                        VoxelEngine.Items.LiquidType? poolLiquid = carriedCan;
                        byte poolLevel = 0;
                        var fsmCan = VoxelEngine.Fluids.FluidSimManager.Instance;
                        if (fsmCan != null)
                        {
                            if (poolLiquid == null)
                            {
                                for (int liq = 0; liq < 7; liq++)
                                {
                                    var cand = (VoxelEngine.Items.LiquidType)liq;
                                    byte lv = fsmCan.LiquidLevelAt(posCan, cand);
                                    if (lv > 0) { poolLiquid = cand; poolLevel = lv; break; }
                                }
                            }
                            else
                            {
                                poolLevel = fsmCan.LiquidLevelAt(posCan, poolLiquid.Value);
                            }
                        }
                        if (poolLiquid != null && poolLevel > 0)
                        {
                            if (VoxelEngine.Items.LiquidCanister.IsFull(stackRmb))
                            {
                                if (Time.time >= _nextHit)
                                {
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Full — left-click to pour",
                                        null, new Color(1f, 0.6f, 0.2f));
                                    _nextHit = Time.time + 0.3f;
                                }
                                return;
                            }
                            byte takeLv = (byte)Mathf.Min(poolLevel, (byte)VoxelEngine.Items.LiquidCanister.LevelsPerClick);
                            if (fsmCan != null && fsmCan.TryDrainLiquidLevelAt(posCan, poolLiquid.Value, takeLv))
                            {
                                int mlCan = Mathf.Min(VoxelEngine.Items.LiquidCanister.PerClickMl,
                                    Mathf.RoundToInt(takeLv * VoxelEngine.Items.LiquidCanister.MlPerCellLevel));
                                VoxelEngine.Items.LiquidCanister.AddMl(stackRmb, poolLiquid.Value, mlCan);
                                inventory.container.RaiseChanged();
                                if (Time.time >= _nextHit)
                                {
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                        $"Scooped {poolLiquid.Value.DisplayName()}", null,
                                        new Color(0.4f, 0.8f, 1f));
                                    _nextHit = Time.time + 0.3f;
                                }
                            }
                            return;
                        }
                        if (carriedCan != null && fsmCan != null)
                        {
                            // Refuse only when ANOTHER liquid occupies this cell; a dry cell
                            // falls through so the click can reach the normal handlers.
                            bool otherLiquid = false;
                            for (int liq = 0; liq < 7; liq++)
                            {
                                var cand = (VoxelEngine.Items.LiquidType)liq;
                                if (cand == carriedCan.Value) continue;
                                if (fsmCan.LiquidLevelAt(posCan, cand) > 0) { otherLiquid = true; break; }
                            }
                            if (otherLiquid)
                            {
                                if (Time.time >= _nextHit)
                                {
                                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister",
                                        $"Already carries {carriedCan.Value.DisplayName()} — pour it out first", null,
                                        new Color(1f, 0.6f, 0.2f));
                                    _nextHit = Time.time + 0.3f;
                                }
                                return;
                            }
                        }
                        // Dry cell: fall through untouched.
                    }
                }

                // 0b2) Code Lock RMB (13.17.0) — fits the lock on a door, gate,
                // garage door or floor hatch. The lock item is consumed; setting
                // the code is the keypad's business afterwards.
                var stackCodeLock = inventory.ActiveStack;
                if (!stackCodeLock.IsEmpty && stackCodeLock.item is VoxelEngine.Items.CodeLockItem)
                {
                    var lockDoor = GetTarget<VoxelEngine.Building.Tiered.TieredDoor>();
                    var lockHatch = GetTarget<VoxelEngine.Building.Tiered.TieredHatch>();
                    GameObject lockHost = lockDoor != null ? lockDoor.gameObject
                        : lockHatch != null ? lockHatch.gameObject : null;
                    if (lockHost == null)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Code Lock", "Needs a door, gate or hatch",
                            null, new Color(1f, 0.6f, 0.2f));
                    }
                    else if (lockHost.GetComponentInChildren<VoxelEngine.Building.Tiered.CodeLock>(true) != null)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Code Lock", "Already fitted with a lock",
                            null, new Color(1f, 0.6f, 0.2f));
                    }
                    else
                    {
                        var lockPiece = lockHost.GetComponent<PlacedTieredBlock>();
                        if (lockPiece != null && !lockPiece.AllowsHammerAction())
                        {
                            VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                                "Code Lock Blocked", lockPiece.ownerId, VoxelEngine.Networking.AccessShareMode.Team);
                            _nextHit = Time.time + 0.3f;
                            return;
                        }
                        var fitted = VoxelEngine.Building.Tiered.CodeLock.Attach(lockHost);
                        inventory.container.Remove(stackCodeLock.item, 1);
                        VoxelEngine.UI.BuildFeedbackHud.Show("Code Lock", "Lock fitted",
                            null, new Color(0.55f, 0.80f, 0.35f));
                        // Straight into the keypad: a freshly mounted lock wants its code.
                        VoxelEngine.UI.CodeLockHud.ShowSet(fitted);
                    }
                    _nextHit = Time.time + 0.3f;
                    return;
                }

                // 0c) Geological Prospecting Scanner RMB — sub-surface acoustic radar probe.
                var stackScan = inventory.ActiveStack;
                if (!stackScan.IsEmpty && stackScan.item is ProspectingScanner scanner)
                {
                    PerformProspectingScan(scanner, hit.point, world, stackScan);
                    _nextHit = Time.time + 0.45f;
                    return;
                }

                // Blueprint data core — RMB to restore blueprint and unlock recipe (4.9.0)
                var blueprintStack = inventory.ActiveStack;
                if (!blueprintStack.IsEmpty && blueprintStack.item is VoxelEngine.Items.BlueprintDataCoreItem bpCore)
                {
                    if (bpCore.TryUnlock())
                    {
                        inventory.container.Remove(bpCore, 1);
                        VoxelEngine.UI.BuildFeedbackHud.Show($"Blueprint Restored", $"{bpCore.targetDisplayName} unlocked!", bpCore.icon, new Color(0.45f, 0.85f, 1f));
                    }
                    else
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show($"Already Unlocked", $"{bpCore.targetDisplayName} is already restored", bpCore.icon, Color.gray);
                    }
                    return;
                }

                // 18.9.0-dev — Milestone 11: Grid & Static Block interaction permissions.
                if (!CheckHitInteractionPermission(hit.collider))
                    return;

                // Planting box: plant, harvest, clear a lost crop, fertilize or water.
                // One block can hold nine crops, so the cell under the crosshair decides
                // which one the player is talking to.
                var plantBox = GetTarget<VoxelEngine.Farming.PlantBox>();
                if (plantBox != null)
                {
                    var heldBoxItem = inventory.ActiveStack;

                    // 1) A filled canister waters the bed by hand - the no-plumbing path.
                    if (!heldBoxItem.IsEmpty && heldBoxItem.item is VoxelEngine.Items.LiquidCanister)
                    {
                        var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(heldBoxItem);
                        if (carried != null && carried.Value == VoxelEngine.Items.LiquidType.Water)
                        {
                            int wantedMl = Mathf.RoundToInt(VoxelEngine.Items.LiquidCanister.LitresPerClick * 1000f);
                            if (VoxelEngine.Items.LiquidCanister.RemoveMl(heldBoxItem, wantedMl))
                            {
                                float added = plantBox.TryAddWater(wantedMl / 1000f);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Watered " + plantBox.BedName,
                                    "+" + added.ToString("0.0") + " L - " + (plantBox.Water01 * 100f).ToString("0") + "% full",
                                    heldBoxItem.item.icon,
                                    new Color(0.30f, 0.68f, 0.92f));
                                return;
                            }
                        }
                    }

                    // 2) A lost crop has to be cleared before anything else grows here.
                    if (plantBox.DeadCount > 0
                        && plantBox.TryClearDeadAt(hit.point, out string lostCrop))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Cleared Dead Crop",
                            lostCrop + " - right-click with a seed to replant",
                            null,
                            new Color(0.78f, 0.52f, 0.30f));
                        return;
                    }

                    // 3) Harvest whatever is ripe under the crosshair.
                    if (plantBox.ReadyCount > 0
                        && plantBox.TryHarvestAt(hit.point, inventory, out var boxHarvest))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Harvested",
                            "+" + boxHarvest.count + " " + (boxHarvest.item != null ? boxHarvest.item.displayName : "crop"),
                            boxHarvest.item != null ? boxHarvest.item.icon : null,
                            new Color(0.40f, 0.80f, 0.30f));
                        return;
                    }

                    // 4) Plant a seed or a sapling.
                    if (!heldBoxItem.IsEmpty && heldBoxItem.item != null)
                    {
                        int planted = plantBox.TryPlantAt(hit.point, heldBoxItem.item);
                        if (planted == -2)
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Needs a Large Bed",
                                "Trees only take root in a Large Plant Bed",
                                heldBoxItem.item.icon,
                                new Color(0.86f, 0.58f, 0.26f));
                            return;
                        }
                        if (planted >= 0)
                        {
                            inventory.container.Remove(heldBoxItem.item, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Planted",
                                heldBoxItem.item.displayName + " - "
                                    + (plantBox.IsIrrigated ? "Irrigated" : "Dry - water it or add a Sprinkler"),
                                heldBoxItem.item.icon,
                                new Color(0.40f, 0.75f, 0.30f));
                            return;
                        }

                        // 5) Fertilize a cell that is already growing.
                        if (plantBox.TryFertilizeAt(hit.point, heldBoxItem.item))
                        {
                            inventory.container.Remove(heldBoxItem.item, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Fertilized",
                                "Faster growth, one extra unit at harvest",
                                heldBoxItem.item.icon,
                                new Color(0.45f, 0.85f, 0.30f));
                            return;
                        }
                    }

                    // 6) Nothing to do by hand? Open the bed. An empty hand on a plot with
                    //    nothing ripe is a request for the panel, not for a toast - a farm
                    //    block the player cannot open is a defect (18.7.0-dev).
                    UI.GameUIController.Instance?.OpenMachine(plantBox);
                    return;
                }

                // Sprinkler: fill it by hand from a canister, or report its state.
                var sprinkler = GetTarget<VoxelEngine.Farming.Sprinkler>();
                if (sprinkler != null)
                {
                    var heldCanister = inventory.ActiveStack;
                    if (!heldCanister.IsEmpty && heldCanister.item is VoxelEngine.Items.LiquidCanister
                        && sprinkler.TryFillFromCanister(heldCanister, out float poured))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Filled Sprinkler",
                            "+" + poured.ToString("0.0") + " L - "
                                + (sprinkler.WaterFill01 * 100f).ToString("0") + "% full",
                            heldCanister.item.icon,
                            new Color(0.30f, 0.68f, 0.92f));
                        return;
                    }

                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        "Sprinkler",
                        sprinkler.Status + " - water "
                            + (sprinkler.WaterFill01 * 100f).ToString("0") + "%"
                            + (sprinkler.HasWaterSource ? " - plumbed" : " - fill with a Liquid Canister"),
                        null,
                        sprinkler.IsActive ? new Color(0.36f, 0.86f, 0.44f) : new Color(0.86f, 0.66f, 0.30f));
                    return;
                }

                // Farm plot: plant seed or harvest.
                var farmPlot = GetTarget<VoxelEngine.Farming.FarmPlot>();
                if (farmPlot != null)
                {
                    // A crop lost to drought has to be cleared before anything else grows here.
                    if (farmPlot.IsDead)
                    {
                        string lostCrop = farmPlot.CropName;
                        farmPlot.ClearCrop();
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Cleared Dead Crop",
                            lostCrop + " - right-click with a seed to replant",
                            null,
                            new Color(0.78f, 0.52f, 0.30f));
                        return;
                    }

                    // An Auto Farm Plot holds its own water, so a canister tops it up.
                    var heldPlotWater = inventory.ActiveStack;
                    if (farmPlot.waterCapacity > 0f && !heldPlotWater.IsEmpty
                        && heldPlotWater.item is VoxelEngine.Items.LiquidCanister)
                    {
                        var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(heldPlotWater);
                        if (carried != null && carried.Value == VoxelEngine.Items.LiquidType.Water)
                        {
                            int wantedMl = Mathf.RoundToInt(VoxelEngine.Items.LiquidCanister.LitresPerClick * 1000f);
                            if (VoxelEngine.Items.LiquidCanister.RemoveMl(heldPlotWater, wantedMl))
                            {
                                float added = farmPlot.TryAddWater(wantedMl / 1000f);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Watered Auto Farm Plot",
                                    "+" + added.ToString("0.0") + " L - "
                                        + (farmPlot.Water01 * 100f).ToString("0") + "% full",
                                    heldPlotWater.item.icon,
                                    new Color(0.30f, 0.68f, 0.92f));
                                return;
                            }
                        }
                    }

                    // Try harvest first.
                    if (farmPlot.growthProgress >= 1f) { farmPlot.TryHarvest(inventory); return; }
                    // Try plant seed.
                    var seedStack = inventory.ActiveStack;
                    if (!seedStack.IsEmpty && seedStack.item is VoxelEngine.Farming.SeedItem seed && seed.crop != null)
                    {
                        if (farmPlot.TryPlant(seed.crop))
                        {
                            inventory.container.Remove(seed, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show($"Planted {seed.crop.cropName}", "-1 seed", seed.icon, new Color(0.40f, 0.75f, 0.30f));
                        }
                    }
                    return;
                }

                // Seed planter: the one-metre tray. Harvest, plant, fertilize, or inspect -
                // the same four verbs as the sapling bed, in the order a player tries them.
                var seedPlanter = GetTarget<VoxelEngine.Farming.CropPlanter>();
                if (seedPlanter != null)
                {
                    // A dead tray keeps its crop so the player can see what was lost; the
                    // first right-click clears it, the next one plants.
                    if (seedPlanter.IsDead)
                    {
                        string lostCrop = seedPlanter.CropName;
                        seedPlanter.ClearCrop();
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Cleared Dead Crop",
                            lostCrop + " dried out - right-click with a seed to replant",
                            null,
                            new Color(0.78f, 0.52f, 0.30f));
                        return;
                    }

                    if (seedPlanter.IsReady)
                    {
                        seedPlanter.TryHarvest(inventory);
                        return;
                    }

                    var heldSeed = inventory.ActiveStack;
                    if (!heldSeed.IsEmpty && heldSeed.item is VoxelEngine.Farming.SeedItem heldSeedItem
                        && heldSeedItem.crop != null && seedPlanter.IsEmpty)
                    {
                        if (seedPlanter.TryPlant(heldSeedItem.crop))
                        {
                            inventory.container.Remove(heldSeedItem, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Planted " + heldSeedItem.crop.cropName,
                                seedPlanter.IsIrrigated ? "Irrigated" : "Dry - place a Sprinkler nearby",
                                heldSeedItem.icon,
                                new Color(0.40f, 0.75f, 0.30f));
                        }
                        return;
                    }

                    if (!heldSeed.IsEmpty && heldSeed.item != null
                        && seedPlanter.TryApplyFertilizer(heldSeed.item))
                    {
                        inventory.container.Remove(heldSeed.item, 1);
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Fertilized Planter",
                            "Faster growth, one extra unit at harvest",
                            heldSeed.item.icon,
                            new Color(0.45f, 0.85f, 0.30f));
                        return;
                    }

                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        "Seed Planter",
                        seedPlanter.IsEmpty
                            ? "Right-click with a seed to plant"
                            : seedPlanter.CropName + " - " + seedPlanter.StateLabel
                              + (seedPlanter.IsFertilized ? " - Fertilized" : "")
                              + (seedPlanter.autoDumpWhenRipe
                                    ? (seedPlanter.replantAfterPortHarvest
                                        ? " - Port armed, self-replanting"
                                        : " - Port armed")
                                    : ""),
                        null,
                        new Color(0.38f, 0.72f, 0.36f));
                    return;
                }

                // Tree farm plot (3x3 arboricultural timber planter): harvest, plant sapling, fertilize, or inspect.
                var treeFarmPlot = GetTarget<VoxelEngine.Farming.TreeFarmPlot>();
                if (treeFarmPlot != null)
                {
                    if (treeFarmPlot.IsMature)
                    {
                        if (treeFarmPlot.TryHarvest(inventory, out int logs, out int saps, out int bio))
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Timber Harvested",
                                $"+{logs} Wood Log, +{saps} Sapling{(bio > 0 ? $", +{bio} Biomass" : "")}",
                                treeFarmPlot.woodLogItem != null ? treeFarmPlot.woodLogItem.icon : null,
                                new Color(0.32f, 0.78f, 0.36f));
                        }
                        return;
                    }

                    var held = inventory.ActiveStack;
                    if (!held.IsEmpty && held.item != null)
                    {
                        if (!treeFarmPlot.HasTree && VoxelEngine.Farming.TreeFarmPlot.IsSaplingOrTreeSeed(held.item))
                        {
                            if (treeFarmPlot.TryPlant(held.item))
                            {
                                inventory.container.Remove(held.item, 1);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Planted Tree Sapling",
                                    treeFarmPlot.IsIrrigated ? "Irrigated (2.0x growth speed)" : "Growing (irrigate for 2.0x speed)",
                                    held.item.icon,
                                    new Color(0.32f, 0.78f, 0.36f));
                            }
                            return;
                        }
                        if (VoxelEngine.Farming.TreeFarmPlot.IsFertilizerOrBiomass(held.item) && !treeFarmPlot.isFertilized)
                        {
                            if (treeFarmPlot.TryApplyFertilizer(held.item))
                            {
                                inventory.container.Remove(held.item, 1);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Fertilized Tree Plot",
                                    "1.5x growth speed + bonus timber & biomass yield",
                                    held.item.icon,
                                    new Color(0.45f, 0.85f, 0.30f));
                            }
                            return;
                        }
                    }

                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        "Tree Farming Plot",
                        treeFarmPlot.HasTree
                            ? $"{treeFarmPlot.GrowthStageLabel} ({treeFarmPlot.growthProgress * 100f:0}%) • {(treeFarmPlot.IsIrrigated ? "Irrigated" : "Dry")} • {(treeFarmPlot.isFertilized ? "Fertilized" : "Standard Soil")}"
                            : "Right-click with a Tree Sapling to plant timber",
                        treeFarmPlot.saplingItem != null ? treeFarmPlot.saplingItem.icon : null,
                        new Color(0.38f, 0.72f, 0.36f));
                    return;
                }

                // Remember which block the local player is working with, so container
                // sync treats this client's edits here as player-driven (14.10.0).
                var interactedBlock = GetTarget<VoxelEngine.Building.PlacedBlock>();
                if (interactedBlock != null)
                    VoxelEngine.Networking.ContainerSync.NotifyLocalInteraction(interactedBlock);

                // Pickup dropped items from the world. In a client session the host
                // validates the claim first (18.10.0-dev); offline and host sessions
                // keep the immediate local path.
                var droppedItem = GetTarget<VoxelEngine.Items.DroppedItem>();
                if (droppedItem != null)
                {
                    if (!VoxelEngine.Networking.DropSync.TryRequestPickup(droppedItem, inventory))
                        droppedItem.TryPickup(inventory);
                    return;
                }

                // Code lock first: clicking the lock itself (or right beside it)
                // opens the keypad or the owner menu, never the door behind it.
                var codeLockHit = GetTarget<VoxelEngine.Building.Tiered.CodeLock>();
                if (codeLockHit == null)
                {
                    var lockCarrier = GetTarget<VoxelEngine.Building.Tiered.TieredDoor>() != null
                        ? GetTarget<VoxelEngine.Building.Tiered.TieredDoor>().GetComponentInChildren<VoxelEngine.Building.Tiered.CodeLock>()
                        : GetTarget<VoxelEngine.Building.Tiered.TieredHatch>() != null
                            ? GetTarget<VoxelEngine.Building.Tiered.TieredHatch>().GetComponentInChildren<VoxelEngine.Building.Tiered.CodeLock>()
                            : null;
                    if (lockCarrier != null
                        && (hit.point - lockCarrier.transform.position).sqrMagnitude < 0.6f * 0.6f)
                        codeLockHit = lockCarrier;
                }
                if (codeLockHit != null)
                {
                    var lockStats = inventory.GetComponent<VoxelEngine.Player.PlayerStats>();
                    if (!codeLockHit.HasCode) VoxelEngine.UI.CodeLockHud.ShowSet(codeLockHit);
                    else if (codeLockHit.IsAuthorized(VoxelEngine.Networking.PlayerIdentity.LocalId))
                        VoxelEngine.UI.CodeLockHud.ShowMenu(codeLockHit, inventory);
                    else VoxelEngine.UI.CodeLockHud.ShowEnter(codeLockHit, lockStats, null);
                    return;
                }

                var tieredDoor = GetTarget<VoxelEngine.Building.Tiered.TieredDoor>();
                if (tieredDoor != null)
                {
                    if (DeniedByCodeLock(tieredDoor.gameObject,
                        () => tieredDoor.Toggle(transform.position))) return;
                    tieredDoor.Toggle(transform.position);
                    return;
                }

                // Frames remain useful handles after their leaf has swung or
                // rolled out of reach. Clicking either jamb or the header of a
                // Wall Frame or a gate frame toggles the nearest fitted
                // overhead door or double gate at the same opening.
                var tieredPiece = GetTarget<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
                bool isDoorFrame = tieredPiece != null && tieredPiece.definition != null
                    && (tieredPiece.definition.family == VoxelEngine.Building.Tiered.BuildFamily.WallFrame
                        || tieredPiece.definition.family == VoxelEngine.Building.Tiered.BuildFamily.GateFrame
                        || tieredPiece.definition.family == VoxelEngine.Building.Tiered.BuildFamily.BigGateFrame);
                if (isDoorFrame)
                {
                    var nearby = Physics.OverlapSphere(tieredPiece.transform.position, 5.5f, ~0, QueryTriggerInteraction.Collide);
                    VoxelEngine.Building.Tiered.TieredDoor nearestGarage = null;
                    float nearestSqr = float.MaxValue;
                    for (int i = 0; i < nearby.Length; i++)
                    {
                        var garage = nearby[i] != null
                            ? nearby[i].GetComponentInParent<VoxelEngine.Building.Tiered.TieredDoor>()
                            : null;
                        if (garage == null || (!garage.opensUp && garage.doorPivotB == null)) continue;
                        float sqr = (garage.transform.position - tieredPiece.transform.position).sqrMagnitude;
                        if (sqr >= nearestSqr) continue;
                        nearestSqr = sqr;
                        nearestGarage = garage;
                    }
                    if (nearestGarage != null)
                    {
                        var frameDoor = nearestGarage;
                        if (DeniedByCodeLock(frameDoor.gameObject,
                            () => frameDoor.Toggle(transform.position))) return;
                        nearestGarage.Toggle(transform.position);
                        return;
                    }
                }

                // Floor hatches answer the same key as doors: the lid swings up and
                // the ladder unrolls through the opening.
                var tieredHatch = GetTarget<VoxelEngine.Building.Tiered.TieredHatch>();
                if (tieredHatch != null)
                {
                    if (DeniedByCodeLock(tieredHatch.gameObject,
                        () => tieredHatch.Toggle(transform.position))) return;
                    tieredHatch.Toggle(transform.position);
                    return;
                }

                // 1) Open container if looking at chest / furnace / crafting bench.
                var ruinChest = GetTarget<VoxelEngine.Exploration.RuinChest>();
                if (ruinChest != null) { ruinChest.Open(); return; }

                // Death loot bags (14.36.0): anyone may open one - the owner's
                // advantage is the beacon, never a lock.
                var lootBag = GetTarget<VoxelEngine.Items.DeathLootBag>();
                if (lootBag != null) { UI.GameUIController.Instance?.OpenLootBag(lootBag); return; }

                var chest = GetTarget<Chest>();
                if (chest != null) { UI.GameUIController.Instance?.OpenContainer(chest.container, chest); return; }

                // Rail consoles. Checked before the chest fallthrough below cannot apply,
                // and ordered train -> station -> switch because a train parked at a
                // platform overlaps both and the train is what the player aimed at.
                var cargoPad = GetTarget<VoxelEngine.Transport.CargoLaunchPad>();
                if (cargoPad != null) { VoxelEngine.UI.CargoPadHud.Open(cargoPad); return; }

                var pen = GetTarget<VoxelEngine.Farming.LivestockPen>();
                if (pen != null) { VoxelEngine.UI.LivestockPenHud.Open(pen); return; }

                var extractor = GetTarget<VoxelEngine.Building.DeepCoreExtractor>();
                if (extractor != null)
                {
                    extractor.EnsureContainers();
                    UI.GameUIController.Instance?.OpenContainer(extractor.output);
                    return;
                }

                var railStation = GetTarget<VoxelEngine.Building.RailStation>();
                if (railStation != null) { UI.GameUIController.Instance?.OpenMachine(railStation); return; }

                // Portal controller: name/code panel (12.39.0-dev).
                var portalCtrl = GetTarget<VoxelEngine.Building.PortalControllerBlock>();
                if (portalCtrl != null) { UI.GameUIController.Instance?.OpenMachine(portalCtrl); return; }

                var waterTower = GetTarget<VoxelEngine.Building.WaterTower>();
                if (waterTower != null) { UI.GameUIController.Instance?.OpenMachine(waterTower); return; }

                // Radar beacon settings (14.30.0): name, range and sharing.
                var radarBeacon = GetTarget<VoxelEngine.GridSystem.StationaryRadarBeacon>();
                if (radarBeacon != null) { UI.GameUIController.Instance?.OpenMachine(radarBeacon); return; }

                var scheduleBlock = GetTarget<VoxelEngine.GridSystem.GridTrainScheduleBlock>();
                if (scheduleBlock != null) { UI.GameUIController.Instance?.OpenMachine(scheduleBlock); return; }

                var engine = GetTarget<VoxelEngine.GridSystem.GridSteamEngine>();
                if (engine != null) { UI.GameUIController.Instance?.OpenMachine(engine); return; }

                var display = GetTarget<VoxelEngine.Building.RailDisplayScreen>();
                if (display != null) { UI.GameUIController.Instance?.OpenMachine(display); return; }

                // Coupler: one press attaches or releases, which is what a coupler lever does.
                var coupler = GetTarget<VoxelEngine.GridSystem.GridRailCoupler>();
                if (coupler != null)
                {
                    bool wasCoupled = coupler.IsCoupled;
                    if (wasCoupled)
                    {
                        coupler.Uncouple();
                        VoxelEngine.UI.BuildFeedbackHud.Show("Uncoupled", coupler.StatusLabel,
                            null, T_AccentAmber);
                    }
                    else if (coupler.TryCouple(out string why))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Coupled", coupler.StatusLabel,
                            null, T_AccentCyan);
                    }
                    else
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Cannot couple", why, null, T_AccentAmber);
                    }
                    return;
                }

                // Rail truck: the bogie console (12.2.0). Attach/detach moved INSIDE it,
                // next to the auto-snap setting, so the state and the control for the
                // state are on one screen instead of a toast and a hidden right-click.
                var railTruck = GetTarget<VoxelEngine.GridSystem.GridRailTruck>();
                if (railTruck != null)
                { UI.GameUIController.Instance?.OpenMachine(railTruck); return; }

                var railSignal = GetTarget<VoxelEngine.Building.RailSignal>();
                if (railSignal != null)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Rail signal", railSignal.StatusLabel,
                        null, railSignal.IsOccupied ? T_AccentAmber : T_AccentCyan);
                    return;
                }

                var railTrack = GetTarget<VoxelEngine.Building.RailTrack>();
                if (railTrack != null && railTrack.pieceKind == VoxelEngine.Building.RailPieceKind.Switch)
                { UI.GameUIController.Instance?.OpenMachine(railTrack); return; }

                // Piston Interaction: Right-click to toggle push/pull.
                var piston = GetTarget<VoxelEngine.GridSystem.GridPiston>();
                if (piston != null)
                {
                    piston.Toggle();
                    return;
                }

                // Lighting Control: if hit object is a light, select it for the UI.
                var lightCtrl = GetTarget<VoxelEngine.Power.VoxelLightController>();
                if (lightCtrl != null)
                {
                    VoxelEngine.UI.LightingManager.Instance?.SelectLight(lightCtrl);
                    return;
                }

                bool holdingPlaceable = !inventory.ActiveStack.IsEmpty
                    && (inventory.ActiveStack.item is BlockItem || inventory.ActiveStack.item is VoxelEngine.GridSystem.GridBlockItem);
                if (!holdingPlaceable)
                {
                    var cryobed = GetTarget<VoxelEngine.Building.Cryobed>();
                    if (cryobed != null) { VoxelEngine.UI.CryobedConfigHud.Open(cryobed); return; }
                    var gridCryobed = GetTarget<VoxelEngine.GridSystem.GridCryobed>();
                    if (gridCryobed != null) { VoxelEngine.UI.CryobedConfigHud.Open(gridCryobed); return; }
                }
                var bed = GetTarget<VoxelEngine.Building.Bed>();
                if (bed != null) { bed.ClaimAsSpawn(); return; }

                var lab = GetTarget<VoxelEngine.Research.ResearchLab>();
                if (lab == null)
                {
                    var placedLabBlock = GetTarget<PlacedBlock>();
                    if (placedLabBlock != null)
                        lab = placedLabBlock.GetComponentInChildren<VoxelEngine.Research.ResearchLab>(true);
                }
                if (lab != null)
                {
                    lab.EnsureContainers();
                    VoxelEngine.Research.ResearchUI.Instance?.Open(lab);
                    return;
                }

                var coalGen = GetTarget<VoxelEngine.Power.CoalGeneratorFuel>();
                if (coalGen != null) { UI.GameUIController.Instance?.OpenCoalGenerator(coalGen); return; }
                var legacyCoalPower = GetTarget<VoxelEngine.Power.PowerGenerator>();
                if (legacyCoalPower != null && legacyCoalPower.gameObject.name.ToLowerInvariant().Contains("coal"))
                {
                    coalGen = legacyCoalPower.GetComponent<VoxelEngine.Power.CoalGeneratorFuel>();
                    if (coalGen == null) coalGen = legacyCoalPower.gameObject.AddComponent<VoxelEngine.Power.CoalGeneratorFuel>();
                    UI.GameUIController.Instance?.OpenCoalGenerator(coalGen);
                    return;
                }

                var quarry = GetTarget<VoxelEngine.Transport.Quarry>();
                if (quarry != null) { UI.GameUIController.Instance?.OpenQuarry(quarry); return; }

                // A static refuel pad (9.36.0-dev) opens like any other world machine: the generic
                // opener's switch owns its panel, so nothing here needs a bespoke path — and a right
                // click stays free for building and mining on every other block.
                var refuelPad = GetTarget<VoxelEngine.Navigation.StaticRefuelPad>();
                if (refuelPad != null) { UI.GameUIController.Instance?.OpenMachine(refuelPad); return; }

                // Nuclear & Gas machines — generic opener.
                var reactor = GetTarget<VoxelEngine.Nuclear.ReactorCore>();
                if (reactor != null) { UI.GameUIController.Instance?.OpenMachine(reactor); return; }
                var turbine = GetTarget<VoxelEngine.Nuclear.SteamTurbine>();
                if (turbine != null) { UI.GameUIController.Instance?.OpenMachine(turbine); return; }
                var portReactor = GetTarget<VoxelEngine.Nuclear.PortableReactor>();
                if (portReactor != null) { UI.GameUIController.Instance?.OpenMachine(portReactor); return; }
                var uProcessor = GetTarget<VoxelEngine.Nuclear.UraniumProcessor>();
                if (uProcessor != null) { UI.GameUIController.Instance?.OpenMachine(uProcessor); return; }
                var reprocessor = GetTarget<VoxelEngine.Nuclear.WasteReprocessor>();
                if (reprocessor != null) { UI.GameUIController.Instance?.OpenMachine(reprocessor); return; }
                var electrolyser = GetTarget<VoxelEngine.Gas.Electrolyser>();
                if (electrolyser != null) { UI.GameUIController.Instance?.OpenMachine(electrolyser); return; }
                var hydroEngine = GetTarget<VoxelEngine.Gas.HydrogenEngine>();
                if (hydroEngine != null) { UI.GameUIController.Instance?.OpenMachine(hydroEngine); return; }
                var gasTank = GetTarget<VoxelEngine.Gas.GasTank>();
                var gridGas = GetTarget<VoxelEngine.GridSystem.GridGasTank>();
                if (gasTank != null || gridGas != null)
                {
                    // Holding a Portable Hydrogen Tank or a hydrogen jetpack →
                    // fill it from bulk H₂ (Shift = fill to 100%).
                    var active = inventory != null ? inventory.ActiveStack : null;
                    bool holdingPortable = active != null && !active.IsEmpty
                        && VoxelEngine.Items.HydrogenCanisterItem.IsPortableHydrogenTank(active.item);
                    var heldPack = active != null && !active.IsEmpty ? active.item as VoxelEngine.Items.JetpackItem : null;
                    bool holdingPack = heldPack != null && heldPack.UsesHydrogenEffective;
                    bool worldH2 = gasTank != null && gasTank.EffectiveType == VoxelEngine.Gas.GasType.Hydrogen && gasTank.storedAmount > 0f;
                    bool gridH2 = gridGas != null && gridGas.IsHydrogenMode && gridGas.stored > 0f;
                    if (holdingPortable && (worldH2 || gridH2))
                    {
                        float got = 0f;
                        if (IsShiftHeld())
                        {
                            // Fill completely in one action.
                            int space = VoxelEngine.Items.HydrogenCanisterItem.GetCapacityMl(active)
                                      - VoxelEngine.Items.HydrogenCanisterItem.GetStoredMl(active);
                            if (space > 0)
                            {
                                if (worldH2) got = gasTank.FillPortable(active, space);
                                else got = gridGas.FillPortable(active, space);
                            }
                        }
                        else
                        {
                            float rate = VoxelEngine.Items.HydrogenCanisterItem.DefaultFillRateMl(active.item);
                            if (worldH2) got = gasTank.FillPortable(active, rate);
                            else got = gridGas.FillPortable(active, rate);
                        }

                        if (got > 0f)
                        {
                            inventory.container.SetSlot(inventory.activeHotbarIndex, active);
                            inventory.container.RaiseChanged();
                            int stored = VoxelEngine.Items.HydrogenCanisterItem.GetStoredMl(active);
                            int cap = VoxelEngine.Items.HydrogenCanisterItem.GetCapacityMl(active);
                            string storedTxt = stored >= 1000 ? $"{stored/1000f:0.0} L" : $"{stored} ml";
                            string capTxt = cap >= 1000 ? $"{cap/1000f:0.0} L" : $"{cap} ml";
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Portable H₂ Tank",
                                $"+{got:0} ml  ·  {storedTxt} / {capTxt}",
                                null,
                                new Color(0.45f, 0.9f, 1f));
                        }
                        else
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show("Portable H₂ Tank", "Tank full or no hydrogen", null, Color.yellow);
                        }
                        return;
                    }

                    // Holding a hydrogen jetpack (Hydrogen Boost / Hybrid) → top up its tank.
                    if (holdingPack && (worldH2 || gridH2))
                    {
                        float got = 0f;
                        int packSpace = heldPack.HydrogenCapacityMl - VoxelEngine.Items.JetpackItem.GetH2Ml(active);
                        if (packSpace > 0)
                        {
                            float want = IsShiftHeld() ? packSpace : VoxelEngine.Items.HydrogenCanisterItem.DefaultFillRateMl(null);
                            got = worldH2 ? gasTank.FillJetpack(active, want) : gridGas.FillJetpack(active, want);
                        }

                        if (got > 0f)
                        {
                            inventory.container.SetSlot(inventory.activeHotbarIndex, active);
                            inventory.container.RaiseChanged();
                            int storedMl = VoxelEngine.Items.JetpackItem.GetH2Ml(active);
                            int capMl = heldPack.HydrogenCapacityMl;
                            string storedTxt = storedMl >= 1000 ? $"{storedMl/1000f:0.0} L" : $"{storedMl} ml";
                            string capTxt = capMl >= 1000 ? $"{capMl/1000f:0.0} L" : $"{capMl} ml";
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                heldPack.displayName,
                                $"H₂ +{got:0} ml  ·  {storedTxt} / {capTxt}",
                                heldPack.icon,
                                new Color(0.45f, 0.9f, 1f));
                        }
                        else
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show(heldPack.displayName, "Tank full or no hydrogen", heldPack.icon, Color.yellow);
                        }
                        return;
                    }

                    if (gasTank != null) { UI.GameUIController.Instance?.OpenMachine(gasTank); return; }
                    if (gridGas != null) { UI.GameUIController.Instance?.OpenMachine(gridGas); return; }
                }

                // Grid Battery: direct field charging mirrors world batteries. Holding a
                // rechargeable device consumes the interaction; Shift fills it as far as
                // the grid's stored energy permits instead of opening the battery panel.
                var gridBattery = GetTarget<VoxelEngine.GridSystem.GridBattery>();
                var activePowerStack = inventory != null ? inventory.ActiveStack : null;
                bool holdingRechargeable = activePowerStack != null && !activePowerStack.IsEmpty
                    && VoxelEngine.GridSystem.GridBattery.IsRechargeablePlayerItem(activePowerStack.item);
                bool holdingPlaceableForBattery = activePowerStack != null && !activePowerStack.IsEmpty
                    && (activePowerStack.item is BlockItem || activePowerStack.item is VoxelEngine.GridSystem.GridBlockItem);
                if (gridBattery != null)
                {
                    if (holdingRechargeable)
                    {
                        bool charged = gridBattery.TryChargeHandheld(activePowerStack, IsShiftHeld(),
                            out int added, out int stored, out int capacity);
                        if (charged)
                        {
                            inventory.container.SetSlot(inventory.activeHotbarIndex, activePowerStack);
                            inventory.container.RaiseChanged();
                            string current = stored >= 1000 ? $"{stored / 1000f:0.0} kWh" : $"{stored} Wh";
                            string max = capacity >= 1000 ? $"{capacity / 1000f:0.0} kWh" : $"{capacity} Wh";
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                activePowerStack.item.displayName,
                                $"⚡ +{added} Wh  ·  {current} / {max}",
                                activePowerStack.item.icon,
                                new Color(0.45f, 0.9f, 0.6f));
                        }
                        else
                        {
                            string detail = gridBattery.storedWh < 1f
                                ? "Grid battery has no stored energy"
                                : "Device is already full";
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                activePowerStack.item.displayName,
                                detail,
                                activePowerStack.item.icon,
                                Color.yellow);
                        }
                        return;
                    }

                    // A held placeable block belongs to the build path; never open a
                    // battery UI underneath a placement attempt.
                    if (!holdingPlaceableForBattery)
                    {
                        UI.GameUIController.Instance?.OpenMachine(gridBattery);
                        return;
                    }
                }

                // Portable Battery / power jetpack — fill from world Battery block (PowerBattery).
                var powerBattery = GetTarget<VoxelEngine.Power.PowerBattery>();
                var activeBattery = inventory != null ? inventory.ActiveStack : null;
                bool holdingBattery = activeBattery != null && !activeBattery.IsEmpty && VoxelEngine.Items.PortableBatteryItem.IsPortableBattery(activeBattery.item);
                var heldPowerPack = activeBattery != null && !activeBattery.IsEmpty ? activeBattery.item as VoxelEngine.Items.JetpackItem : null;
                bool holdingPowerPack = heldPowerPack != null && heldPowerPack.UsesPowerEffective;
                if (holdingPowerPack && powerBattery != null && powerBattery.charge > 10f)
                {
                    int space = heldPowerPack.PowerCapacityMl - VoxelEngine.Items.JetpackItem.GetPowerMl(activeBattery);
                    if (space > 0)
                    {
                        float want = Mathf.Min(space * 1f, powerBattery.charge);
                        // Power jetpacks sip a chunk per click; Shift tops the cell to 100%.
                        float took = IsShiftHeld() ? want : Mathf.Min(want, 400f);
                        int add = Mathf.RoundToInt(took);
                        if (add > 0)
                        {
                            VoxelEngine.Items.JetpackItem.AddPower(activeBattery, add);
                            powerBattery.charge = Mathf.Max(0f, powerBattery.charge - add);
                            inventory.container.SetSlot(inventory.activeHotbarIndex, activeBattery);
                            inventory.container.RaiseChanged();
                            int stored = VoxelEngine.Items.JetpackItem.GetPowerMl(activeBattery);
                            int cap = heldPowerPack.PowerCapacityMl;
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                heldPowerPack.displayName,
                                $"⚡ +{add} Wh  ·  {stored} / {cap} Wh",
                                heldPowerPack.icon,
                                new Color(0.45f, 0.9f, 0.6f));
                            return;
                        }
                    }
                    else
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(heldPowerPack.displayName, "Power cell already full", heldPowerPack.icon, Color.yellow);
                        return;
                    }
                }
                if (holdingBattery && powerBattery != null && powerBattery.charge > 10f)
                {
                    int space = VoxelEngine.Items.PortableBatteryItem.GetCapacityMl(activeBattery) - VoxelEngine.Items.PortableBatteryItem.GetStoredMl(activeBattery);
                    if (space > 0)
                    {
                        float want = Mathf.Min(space * 1f, powerBattery.charge);
                        float took = Mathf.Min(want, VoxelEngine.Items.PortableBatteryItem.DefaultFillRateMl(activeBattery.item));
                        if (IsShiftHeld()) took = want;
                        int add = Mathf.RoundToInt(took);
                        if (add > 0)
                        {
                            VoxelEngine.Items.PortableBatteryItem.TryAddMl(activeBattery, add);
                            powerBattery.charge = Mathf.Max(0f, powerBattery.charge - add);
                            inventory.container.SetSlot(inventory.activeHotbarIndex, activeBattery);
                            inventory.container.RaiseChanged();
                            int stored = VoxelEngine.Items.PortableBatteryItem.GetStoredMl(activeBattery);
                            int cap = VoxelEngine.Items.PortableBatteryItem.GetCapacityMl(activeBattery);
                            string storedTxt = stored >= 1000 ? $"{stored/1000f:0.0} kWh" : $"{stored} Wh";
                            string capTxt = cap >= 1000 ? $"{cap/1000f:0.0} kWh" : $"{cap} Wh";
                            VoxelEngine.UI.BuildFeedbackHud.Show("Portable Battery", $"⚡ +{add} Wh  ·  {storedTxt} / {capTxt}", null, new Color(0.45f, 0.75f, 0.95f));
                        }
                        else
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show("Portable Battery", "Battery full or no charge", null, Color.yellow);
                        }
                        return;
                    }
                }
                if (powerBattery != null) { UI.GameUIController.Instance?.OpenMachine(powerBattery); return; }

                var biofarm = GetTarget<VoxelEngine.Building.Biofarm>();
                if (biofarm != null) { UI.GameUIController.Instance?.OpenMachine(biofarm); return; }
                var liquidPump = GetTarget<VoxelEngine.Fluids.WaterPump>();
                if (liquidPump != null) { UI.GameUIController.Instance?.OpenMachine(liquidPump); return; }

                // Wind turbines — right-click ANY part (tower, nacelle, blade…) to open
                // the turbine dashboard (assembly checklist / output / condition).
                var windTurbine = GetTarget<VoxelEngine.Power.Wind.WindTurbineController>();
                if (windTurbine == null)
                {
                    var windPart = GetTarget<VoxelEngine.Power.Wind.WindTurbinePart>();
                    if (windPart != null) windTurbine = windPart.Controller;
                }
                if (windTurbine != null) { UI.GameUIController.Instance?.OpenMachine(windTurbine); return; }

                // Factory machines.
                var crusher = GetTarget<VoxelEngine.Simulation.Crusher>();
                if (crusher != null) { UI.GameUIController.Instance?.OpenMachine(crusher); return; }
                var oreWasher = GetTarget<VoxelEngine.Simulation.OreWasher>();
                if (oreWasher != null) { UI.GameUIController.Instance?.OpenMachine(oreWasher); return; }
                var foundry = GetTarget<VoxelEngine.Simulation.MetallurgicalFoundry>();
                if (foundry != null) { UI.GameUIController.Instance?.OpenMachine(foundry); return; }
                var assembler = GetTarget<VoxelEngine.Simulation.Assembler>();
                if (assembler != null) { UI.GameUIController.Instance?.OpenMachine(assembler); return; }
                var funnel = GetTarget<VoxelEngine.Simulation.Funnel>();
                if (funnel != null) { UI.GameUIController.Instance?.OpenMachine(funnel); return; }
                var receivingChute = GetTarget<VoxelEngine.Simulation.ReceivingChute>();
                if (receivingChute != null) { UI.GameUIController.Instance?.OpenMachine(receivingChute); return; }
                var biomassPress = GetTarget<VoxelEngine.Simulation.BiomassPress>();
                if (biomassPress != null) { UI.GameUIController.Instance?.OpenMachine(biomassPress); return; }
                var autoTreeFarm = GetTarget<VoxelEngine.Farming.AutoTreeFarm>();
                if (autoTreeFarm != null) { UI.GameUIController.Instance?.OpenMachine(autoTreeFarm); return; }
                var cropHarvester = GetTarget<VoxelEngine.Farming.Harvester>();
                if (cropHarvester != null)
                {
                    cropHarvester.EnsureOutputPublic();
                    UI.GameUIController.Instance?.OpenContainer(cropHarvester.Output);
                    return;
                }
                var splitter = GetTarget<VoxelEngine.Simulation.ConveyorSplitter>();
                if (splitter != null) { UI.GameUIController.Instance?.OpenMachine(splitter); return; }

                // Industrial fluid processors and local pollution cleanup.
                var carbonHarvester = GetTarget<VoxelEngine.Environment.AtmosphericCarbonHarvester>();
                if (carbonHarvester != null) { UI.GameUIController.Instance?.OpenMachine(carbonHarvester); return; }
                var jackPump = GetTarget<VoxelEngine.Crafting.Pumpjack>();
                if (jackPump != null) { UI.GameUIController.Instance?.OpenMachine(jackPump); return; }
                var oilRefinery = GetTarget<VoxelEngine.Crafting.OilRefinery>();
                if (oilRefinery != null) { UI.GameUIController.Instance?.OpenMachine(oilRefinery); return; }
                var plant = GetTarget<VoxelEngine.Crafting.DistillationPlant>();
                if (plant != null) { UI.GameUIController.Instance?.OpenMachine(plant); return; }
                var chemPlant = GetTarget<VoxelEngine.Industrial.StationaryChemicalPlant>();
                if (chemPlant != null) { UI.GameUIController.Instance?.OpenMachine(chemPlant); return; }
                var flareStack = GetTarget<VoxelEngine.Industrial.FlareStack>();
                if (flareStack != null) { UI.GameUIController.Instance?.OpenMachine(flareStack); return; }
                var cracker = GetTarget<VoxelEngine.Crafting.CatalyticCracker>();
                if (cracker != null) { UI.GameUIController.Instance?.OpenMachine(cracker); return; }

                // Grid (ship/vehicle) blocks that expose a UI panel. Cockpit is handled
                // separately via EnterCockpit, so we skip it here.
                // Holding a placeable block? Don't open the UI — let the GridBuilder
                // place the block instead (so you can build on existing blocks).
                bool holdingGridBlock = IsHoldingGridBlock();
                var gridBlock = GetTarget<VoxelEngine.GridSystem.GridBlock>();

                // Cockpit / control seats: right-click enters directly when not holding a grid block.
                if (!holdingGridBlock && gridBlock is VoxelEngine.GridSystem.GridCockpit cockpit)
                {
                    var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                    if (pc != null && cockpit.Pilot == null) cockpit.Enter(pc);
                    return;
                }
                // Helm / Ship Console: right-click enters the control seat.
                if (!holdingGridBlock && gridBlock is VoxelEngine.Maritime.GridHelm helm)
                {
                    var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                    if (pc != null) helm.Enter(pc);
                    return;
                }
                if (!holdingGridBlock && gridBlock is VoxelEngine.Maritime.GridShipConsole console)
                {
                    var pc = GetComponentInParent<VoxelEngine.Player.PlayerController>();
                    if (pc != null) console.Enter(pc);
                    return;
                }

                // Grid Screen Block: right-click opens the screen config panel before any generic grid UI path.
                if (!holdingGridBlock && gridBlock is VoxelEngine.GridSystem.GridScreenBlock screenBlock)
                {
                    VoxelEngine.GridSystem.UI.GridScreenConfigUI.Instance.Open(screenBlock);
                    return;
                }

                // Grid farm blocks: allow hand-watering with a Liquid Canister (and direct
                // hand-planting / fertilizing on a grid plot), then fall through to open the panel.
                if (!holdingGridBlock && gridBlock is VoxelEngine.GridSystem.GridFarmPlotBase gridFarmPlot)
                {
                    var heldGridItem = inventory.ActiveStack;
                    if (!heldGridItem.IsEmpty && heldGridItem.item is VoxelEngine.Items.LiquidCanister)
                    {
                        var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(heldGridItem);
                        if (carried != null && carried.Value == VoxelEngine.Items.LiquidType.Water
                            && gridFarmPlot.waterStored < gridFarmPlot.waterCapacity - 0.01f)
                        {
                            int wantedMl = Mathf.RoundToInt(VoxelEngine.Items.LiquidCanister.LitresPerClick * 1000f);
                            if (VoxelEngine.Items.LiquidCanister.RemoveMl(heldGridItem, wantedMl))
                            {
                                float added = gridFarmPlot.TryAddWater(wantedMl / 1000f);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Watered " + gridFarmPlot.blockName,
                                    "+" + added.ToString("0.0") + " L - " + (gridFarmPlot.Water01 * 100f).ToString("0") + "% full",
                                    heldGridItem.item.icon,
                                    new Color(0.30f, 0.68f, 0.92f));
                                return;
                            }
                        }
                    }
                    else if (!heldGridItem.IsEmpty && heldGridItem.item != null)
                    {
                        int plantedCell = gridFarmPlot.TryPlant(heldGridItem.item);
                        if (plantedCell >= 0)
                        {
                            inventory.container.Remove(heldGridItem.item, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Planted",
                                heldGridItem.item.displayName + " in " + gridFarmPlot.blockName + " (Cell #" + (plantedCell + 1) + ")",
                                heldGridItem.item.icon,
                                new Color(0.40f, 0.75f, 0.30f));
                            return;
                        }
                        if (plantedCell == -2)
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Tree Sapling",
                                "Saplings need a Large Farm Plot Box or Grid Automatic Tree Farm.",
                                heldGridItem.item.icon,
                                new Color(0.95f, 0.72f, 0.22f));
                            return;
                        }
                        if (gridFarmPlot.TryFertilize(heldGridItem.item))
                        {
                            inventory.container.Remove(heldGridItem.item, 1);
                            VoxelEngine.UI.BuildFeedbackHud.Show(
                                "Fertilized",
                                "Faster growth, one extra unit at harvest",
                                heldGridItem.item.icon,
                                new Color(0.45f, 0.85f, 0.30f));
                            return;
                        }
                    }
                }
                else if (!holdingGridBlock && gridBlock is VoxelEngine.GridSystem.GridAutoTreeFarm gridAutoTree)
                {
                    var heldTreeItem = inventory.ActiveStack;
                    if (!heldTreeItem.IsEmpty && heldTreeItem.item is VoxelEngine.Items.LiquidCanister)
                    {
                        var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(heldTreeItem);
                        if (carried != null && carried.Value == VoxelEngine.Items.LiquidType.Water
                            && gridAutoTree.waterStored < gridAutoTree.waterCapacity - 0.01f)
                        {
                            int wantedMl = Mathf.RoundToInt(VoxelEngine.Items.LiquidCanister.LitresPerClick * 1000f);
                            if (VoxelEngine.Items.LiquidCanister.RemoveMl(heldTreeItem, wantedMl))
                            {
                                float added = gridAutoTree.TryAddWater(wantedMl / 1000f);
                                VoxelEngine.UI.BuildFeedbackHud.Show(
                                    "Watered " + gridAutoTree.blockName,
                                    "+" + added.ToString("0.0") + " L - " + (gridAutoTree.Water01 * 100f).ToString("0") + "% full",
                                    heldTreeItem.item.icon,
                                    new Color(0.30f, 0.68f, 0.92f));
                                return;
                            }
                        }
                    }
                }

                if (!holdingGridBlock && gridBlock != null && GridBlockHasUI(gridBlock))
                {
                    UI.GameUIController.Instance?.OpenMachine(gridBlock);
                    return;
                }

                // Storage system.
                var storageDrawerController = GetTarget<VoxelEngine.Storage.StorageDrawerController>();
                if (storageDrawerController != null && IsFrontHit(storageDrawerController.transform, hit)) { UI.GameUIController.Instance?.OpenMachine(storageDrawerController); return; }
                var itemDisplay = GetTarget<VoxelEngine.Storage.StorageItemDisplayBlock>();
                if (itemDisplay != null) { UI.GameUIController.Instance?.OpenMachine(itemDisplay); return; }
                // Security Block (14.39.0): its own config panel opens for
                // everyone (read-only for non-owners) - the GUARD checks below
                // protect the data access points, not this panel.
                var securityBlock = GetTarget<VoxelEngine.Storage.SecurityBlock>();
                if (securityBlock != null) { VoxelEngine.UI.SecurityBlockHud.Open(securityBlock); return; }

                var storageTerminal = GetTarget<VoxelEngine.Storage.StorageTerminal>();
                if (storageTerminal != null)
                {
                    if (StorageAccessDenied(storageTerminal.ConnectedRack)) return;
                    UI.GameUIController.Instance?.OpenMachine(storageTerminal); return;
                }
                var serverRack = GetTarget<VoxelEngine.Storage.ServerRack>();
                if (serverRack != null)
                {
                    if (StorageAccessDeniedFor(serverRack)) return;
                    UI.GameUIController.Instance?.OpenMachine(serverRack); return;
                }
                var patternTerm = GetTarget<VoxelEngine.Storage.PatternTerminal>();
                if (patternTerm != null)
                {
                    if (StorageAccessDenied(patternTerm.ConnectedRack)) return;
                    UI.GameUIController.Instance?.OpenMachine(patternTerm); return;
                }
                var craftTerm = GetTarget<VoxelEngine.Storage.CraftingTerminal>();
                if (craftTerm != null)
                {
                    if (StorageAccessDenied(craftTerm.ConnectedRack)) return;
                    UI.GameUIController.Instance?.OpenMachine(craftTerm); return;
                }
                var exporter = GetTarget<VoxelEngine.Storage.StorageExporter>();
                if (exporter != null) { UI.GameUIController.Instance?.OpenMachine(exporter); return; }
                var importer = GetTarget<VoxelEngine.Storage.StorageImporter>();
                if (importer != null) { UI.GameUIController.Instance?.OpenMachine(importer); return; }
                var diskManip = GetTarget<VoxelEngine.Storage.DiskManipulator>();
                if (diskManip != null) { UI.GameUIController.Instance?.OpenMachine(diskManip); return; }
                var nasBlock = GetTarget<VoxelEngine.Storage.NASBlock>();
                if (nasBlock != null)
                {
                    // NAS shelves hold the disks - guarded via their network.
                    if (StorageAccessDeniedFor(nasBlock)) return;
                    UI.GameUIController.Instance?.OpenMachine(nasBlock); return;
                }
                var powerstation = GetTarget<VoxelEngine.Storage.Powerstation>();
                if (powerstation != null) { UI.GameUIController.Instance?.OpenMachine(powerstation); return; }
                // External Storage bridge (14.41.0): exposes network items, so
                // it honours the same Security Block gate as NAS and terminals.
                var externalStorage = GetTarget<VoxelEngine.Storage.ExternalStorageBlock>();
                if (externalStorage != null)
                {
                    if (StorageAccessDeniedFor(externalStorage)) return;
                    UI.GameUIController.Instance?.OpenMachine(externalStorage); return;
                }

                // Grand static Season Monitor observatory.
                var staticSeasonMonitor = GetTarget<VoxelEngine.Weather.StaticSeasonMonitor>();
                if (staticSeasonMonitor != null) { UI.GameUIController.Instance?.OpenMachine(staticSeasonMonitor); return; }

                // Drone Port: long-range logistics relay.
                var dronePort = GetTarget<VoxelEngine.Transport.DronePort>();
                if (dronePort != null) { UI.GameUIController.Instance?.OpenMachine(dronePort); return; }

                var electric = GetTarget<ElectricFurnace>();
                if (electric != null) { UI.GameUIController.Instance?.OpenElectricFurnace(electric); return; }

                var vStation = GetTarget<VoxelEngine.Simulation.IVoltageStation>();
                if (vStation != null && vStation is MonoBehaviour mb)
                {
                    UI.GameUIController.Instance?.OpenMachine(mb);
                    return;
                }

                var furnace = GetTarget<Furnace>();
                if (furnace != null) { UI.GameUIController.Instance?.OpenFurnace(furnace); return; }

                // The anvil-style upgrade station has its own transactional UI and
                // must be resolved before generic CraftingStation interaction.
                var armorUpgradeStation = GetTarget<VoxelEngine.Combat.ArmorUpgradeStation>();
                if (armorUpgradeStation != null)
                {
                    UI.GameUIController.Instance?.OpenArmorUpgradeStation(armorUpgradeStation);
                    return;
                }

                var station = GetTarget<CraftingStation>();
                if (station == null)
                {
                    var placedStationBlock = GetTarget<PlacedBlock>();
                    if (placedStationBlock != null)
                        station = placedStationBlock.GetComponentInChildren<CraftingStation>(true);
                }
                if (station != null) { UI.GameUIController.Instance?.OpenStation(station); return; }
            }

            if (buildHeld)
            {
                // 17.44.0-dev: while a placement pattern is armed, the run owns the build
                // click - BuildSystem anchors on press and commits on release. Placing a
                // single block here as well would double-charge and double-build.
                if (VoxelEngine.Building.BuildSystem.PatternOwnsClick) return;

                // Hold RMB to continuously place blocks.
                var stack = inventory.ActiveStack;
                if (stack.IsEmpty || !(stack.item is BlockItem block)) return;
                if (Time.time < _nextHit) return;
                bool aimingUnifiedPipeAtGrid = IsUnifiedPipeItem(block)
                    && GetTarget<VoxelEngine.GridSystem.GridEntity>() != null;
                bool placed = BuildSystem.Instance != null && BuildSystem.Instance.TryPlace(block, hit, ray.direction);
                if (placed)
                {
                    int taken = inventory.container.Remove(block, 1);
                    if (taken == 0) TryNetworkConsume(block, 1);
                    VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(block.displayName, block, 1);
                    _nextHit = Time.time + 0.2f;
                }
                else if (aimingUnifiedPipeAtGrid)
                {
                    _nextHit = Time.time + 0.15f;
                }
            }
        }


        private bool TryHandleHeldBlockPlacement(RaycastHit hit, Ray ray)
        {
            if (inventory == null || hit.collider == null) return false;
            var stack = inventory.ActiveStack;
            if (stack == null || stack.IsEmpty || stack.item == null) return false;

            // GridBuilder has its own ghost/precision-lattice placement path. Returning
            // true here only suppresses PlayerInteractionTool UI dispatch; it does not
            // consume the input or prevent GridBuilder.Update from committing the block.
            if (stack.item is VoxelEngine.GridSystem.GridBlockItem) return true;
            if (stack.item is not BlockItem block) return false;

            // 17.44.0-dev: a run in progress owns the click (see BuildSystem.HandlePlacementPattern).
            if (VoxelEngine.Building.BuildSystem.PatternOwnsClick) return true;

            // Storage drawer and controller FRONTS take RMB even when a placeable
            // block is held (14.42.0): the face is an insertion slot, so blocks
            // can be stored like any other item. Sides, top and back remain
            // perfectly valid build surfaces.
            var drawerFace = hit.collider.GetComponentInParent<VoxelEngine.Storage.StorageDrawer>();
            if (drawerFace != null && IsFrontHit(drawerFace.transform, hit)) return false;
            var drawerCtrlFace = hit.collider.GetComponentInParent<VoxelEngine.Storage.StorageDrawerController>();
            if (drawerCtrlFace != null && IsFrontHit(drawerCtrlFace.transform, hit)) return false;

            string heldId = block.itemId ?? string.Empty;
            if (heldId == "hv_wire" || heldId.EndsWith("_lv_wire", System.StringComparison.OrdinalIgnoreCase))
                return false; // HighVoltageWireTool owns its dedicated manual routing path.

            bool aimingUnifiedPipeAtGrid = IsUnifiedPipeItem(block)
                && hit.collider.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>() != null;
            if (Time.time >= _nextHit && BuildSystem.Instance != null
                && BuildSystem.Instance.TryPlace(block, hit, ray.direction))
            {
                int taken = inventory.container.Remove(block, 1);
                if (taken == 0) TryNetworkConsume(block, 1);
                VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(block.displayName, block, 1);
                _nextHit = Time.time + 0.2f;
            }
            else if (Time.time >= _nextHit && aimingUnifiedPipeAtGrid)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("DETAIL PIPE BLOCKED", "CHOOSE AN EMPTY 0.5 m LATTICE CELL", block.icon, Color.red);
                _nextHit = Time.time + 0.15f;
            }
            // Whether the pose was valid or not, a selected block owns the click.
            // This prevents an interaction panel from opening behind an attempted build.
            return true;
        }

        private bool CanModifyHitOwnership(Collider col)
        {
            if (col == null) return true;
            string me = VoxelEngine.Networking.NetworkSession.LocalPlayerId;

            var grid = col.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>();
            if (grid != null && !grid.AllowsAccess(me))
            {
                VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                    "Paint Blocked", grid.ownerId, grid.AccessShare);
                return false;
            }

            var tiered = col.GetComponentInParent<PlacedTieredBlock>();
            if (tiered != null && !tiered.AllowsHammerAction(me))
            {
                VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                    "Paint Blocked", tiered.ownerId, VoxelEngine.Networking.AccessShareMode.Team);
                return false;
            }

            var placed = col.GetComponentInParent<PlacedBlock>();
            if (placed != null && !placed.AllowsAccess(me))
            {
                VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                    "Paint Blocked", placed.ownerId, placed.AccessShare);
                return false;
            }

            return true;
        }

        private bool CheckHitInteractionPermission(Collider col)
        {
            if (col == null) return true;
            if (col.GetComponentInParent<VoxelEngine.Items.DroppedItem>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Items.DeathLootBag>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Exploration.RuinChest>() != null) return true;

            // Code locks, doors, gates, and hatches have their own keypad + team-bypass flow.
            if (col.GetComponentInParent<VoxelEngine.Building.Tiered.CodeLock>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Building.Tiered.TieredDoor>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Building.Tiered.TieredHatch>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>() != null) return true;

            // SecurityBlock opens read-only for visitors; storage network blocks are gated
            // by SecurityBlock (with raidable power) when connected to a rack.
            if (col.GetComponentInParent<VoxelEngine.Storage.SecurityBlock>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.StorageTerminal>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.ServerRack>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.PatternTerminal>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.CraftingTerminal>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.NASBlock>() != null) return true;
            if (col.GetComponentInParent<VoxelEngine.Storage.ExternalStorageBlock>() != null) return true;

            // Beds have their own teammate message inside Bed.ClaimAsSpawn.
            if (col.GetComponentInParent<VoxelEngine.Building.Bed>() != null) return true;

            string me = VoxelEngine.Networking.NetworkSession.LocalPlayerId;

            if (!IsHoldingGridBlock())
            {
                var hitGrid = col.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>();
                if (hitGrid != null && !hitGrid.AllowsAccess(me))
                {
                    var hitBlock = col.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
                    string label = hitBlock != null && !string.IsNullOrEmpty(hitBlock.blockName)
                        ? hitBlock.blockName
                        : "Grid Vessel";
                    VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                        label, hitGrid.ownerId, hitGrid.AccessShare);
                    return false;
                }
            }

            var placed = col.GetComponentInParent<PlacedBlock>();
            if (placed != null && !placed.AllowsAccess(me))
            {
                string label = placed.Item != null && !string.IsNullOrEmpty(placed.Item.displayName)
                    ? placed.Item.displayName
                    : "Block Locked";
                VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                    label, placed.ownerId, placed.AccessShare);
                return false;
            }

            return true;
        }

        /// <summary>
        /// True when a fitted, locked code lock stops this player from using the
        /// piece. In that case the keypad opens instead, and success both
        /// authorizes the player and performs the blocked action (13.17.0).
        /// </summary>
        private bool DeniedByCodeLock(GameObject pieceRoot, System.Action onGranted)
        {
            var fittedLock = pieceRoot != null
                ? pieceRoot.GetComponentInChildren<VoxelEngine.Building.Tiered.CodeLock>()
                : null;
            if (fittedLock == null) return false;
            // A mounted lock with no combination yet prompts for one; setting
            // it authorizes the setter and performs the blocked action.
            if (!fittedLock.HasCode)
            {
                VoxelEngine.UI.CodeLockHud.ShowSet(fittedLock, onGranted);
                return true;
            }
            if (fittedLock.AllowsUse(VoxelEngine.Networking.PlayerIdentity.LocalId)) return false;
            var lockStats = inventory.GetComponent<VoxelEngine.Player.PlayerStats>();
            VoxelEngine.UI.CodeLockHud.ShowEnter(fittedLock, lockStats, onGranted);
            return true;
        }

        private bool TryRaycastIgnoringSelf(Ray ray, out RaycastHit hit, float maxDistance)
        {
            int count = Physics.RaycastNonAlloc(ray, s_interactionHits, maxDistance, ~0, QueryTriggerInteraction.Collide);
            Transform selfRoot = transform.root;
            float nearest = float.PositiveInfinity;
            hit = default;
            for (int i = 0; i < count; i++)
            {
                var candidate = s_interactionHits[i];
                var collider = candidate.collider;
                if (collider == null || candidate.distance >= nearest) continue;
                if (selfRoot != null && collider.transform.IsChildOf(selfRoot)) continue;
                if (PlayerRaycastFilter.IsOwnPlayerCollider(collider, transform)) continue;
                // Keep the open Garage Door's barrel trigger as the sole trigger target.
                if (collider.isTrigger && collider.GetComponentInParent<VoxelEngine.Building.Tiered.TieredDoor>() == null) continue;
                if (IsLiquidSurfaceCollider(collider)) continue;
                if (collider.GetComponentInParent<VoxelEngine.Cosmos.PlanetSafetyCollider>() != null) continue;
                nearest = candidate.distance;
                hit = candidate;
            }
            return nearest < float.PositiveInfinity;
        }

        /// <summary>Liquid visuals must never intercept a mining/building ray.</summary>
        private static bool IsLiquidSurfaceCollider(Collider collider)
        {
            if (collider == null) return false;
            string name = collider.gameObject.name;
            return name.IndexOf("LiquidSurface", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("WaterSurface", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ProceduralWater", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Ocean", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsFrontHit(Transform blockTransform, RaycastHit hit)
        {
            if (blockTransform == null) return false;
            return Vector3.Dot(hit.normal.normalized, blockTransform.forward) > 0.55f;
        }

        /// <summary>Security Block gate (14.39.0, network-based since 14.40.0)
        /// for terminals: checks the controller the terminal is connected to.
        /// No network = nothing to guard.</summary>
        private static bool StorageAccessDenied(VoxelEngine.Storage.ServerRack rack)
        {
            var denier = VoxelEngine.Storage.SecurityBlock.DenierForRack(
                rack, VoxelEngine.Networking.NetworkSession.LocalPlayerId ?? "");
            if (denier == null) return false;
            VoxelEngine.Storage.SecurityBlock.ShowDeniedToast(denier);
            return true;
        }

        /// <summary>Security Block gate for data hardware (controller, NAS):
        /// resolves the device's own network and checks its guards.</summary>
        private static bool StorageAccessDeniedFor(Component storageDevice)
        {
            if (storageDevice == null) return false;
            var controller = VoxelEngine.Storage.StorageNetwork.ControllerOf(storageDevice);
            return StorageAccessDenied(controller);
        }

        private static void OperateDrawbridge(BridgeSpan span, Sprite icon)
        {
            if (IsShiftHeld())
            {
                span.SetAutomationEnabled(!span.AutomationEnabled);
                VoxelEngine.UI.BuildFeedbackHud.Show("Drawbridge · " + span.AutomationLabel,
                    span.AutomationEnabled
                        ? "Vessel detection enabled. Manual-open decks stay under your control."
                        : "Ship commands disabled. Any accepted swing finishes safely; interact to operate.",
                    icon, Color.white);
                return;
            }
            if (span.ToggleOpen(out string reason))
                VoxelEngine.UI.BuildFeedbackHud.Show(span.StatusLabel,
                    span.WantsOpen ? "Opening for shipping" : "Closing to traffic", icon, Color.white);
            else if (reason != null)
                VoxelEngine.UI.BuildFeedbackHud.Show("Drawbridge", reason, icon, Color.yellow);
        }

        private static bool IsShiftHeld()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
#else
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif
        }

        private static bool IsCtrlHeld()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed);
#else
            return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif
        }

        /// <summary>This frame's scroll-wheel delta, read the same dual-backend way `GridInput`
        /// reads it. Legacy `Input` is switched OFF in Player Settings for this project, so a bare
        /// `Input.mouseScrollDelta` here throws InvalidOperationException every frame.</summary>
        private static bool EscapePressed()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && kb.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }

        private static float ReadScrollY()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            return mouse != null ? mouse.scroll.ReadValue().y : 0f;
#else
            return Input.mouseScrollDelta.y;
#endif
        }

        private bool IsHoldingGridBlock()
        {
            if (inventory == null) return false;
            var stack = inventory.ActiveStack;
            return !stack.IsEmpty && stack.item is VoxelEngine.GridSystem.GridBlockItem;
        }

        /// <summary>
        /// Unified pipe placement: the existing pipe item remains the only item. When aimed
        /// at a Grid it is attached at Detail scale through the 0.5 m precision lattice;
        /// elsewhere the same item retains its normal static-world placement.
        /// </summary>
        private static bool IsUnifiedPipeItem(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return false;
            return block.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null
                || block.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                || block.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
        }

        /// <summary>
        /// Pulls <paramref name="count"/> of <paramref name="item"/> from the storage
        /// network through the player's selected Wireless Transmitter. No-op unless
        /// the research node "res_build_from_network" is unlocked AND a transmitter
        /// is online. Used by the place-block path so building a wall doesn't stop
        /// the moment the player's hotbar stack runs out.
        /// </summary>
        private void TryNetworkConsume(VoxelEngine.Items.ItemDefinition item, int count)
        {
            if (item == null || count <= 0) return;
            var rm = VoxelEngine.Research.ResearchManager.Instance;
            if (rm == null || !rm.IsUnlocked("res_build_from_network")) return;
            var ui = VoxelEngine.UI.GameUIController.Instance;
            var rack = ui != null ? ui.GetActiveWirelessRack() : null;
            if (rack == null || !rack.IsOnline) return;
            rack.NetworkExtract(item.itemId, count);
        }

        /// <summary>
        /// Universal melee profile (14.35.0): EVERYTHING the player holds - or
        /// bare fists - can strike a creature or another player. The item decides
        /// the numbers: weapons use their authored stats, tools hit at a fraction
        /// of their working strength, any other object is at least a club, and an
        /// empty hand is the weakest of all. Weapons keep their own dispatch; this
        /// profile serves every NON-weapon swing.
        /// </summary>
        private void ResolveMeleeProfile(ItemStack stack,
            out float damage, out float range, out float rate,
            out VoxelEngine.Combat.DamageType type)
        {
            type = VoxelEngine.Combat.DamageType.Melee;
            if (stack.IsEmpty || stack.item == null)
            {
                // 14.46.1: punch reach is measured from the CAMERA to the
                // target's replicated capsule - 2.1m only connected when the
                // players stood nose to nose, which read as "fists cannot
                // hit at all" in live play. 2.8m lands at honest arm's
                // length and stays well under every crafted weapon.
                damage = 4f; range = 2.8f; rate = handFireRate;   // the punch
                return;
            }
            if (stack.item is VoxelEngine.Combat.WeaponItem w)
            {
                damage = w.damage; range = Mathf.Max(0.5f, w.range);
                rate = 1f / Mathf.Max(0.1f, w.attackCooldown); type = w.damageType;
                return;
            }
            if (stack.item is ToolItem t)
            {
                // A pickaxe is a fearsome improvised weapon, but never a sword:
                // 30% of working strength keeps crafted weapons worth crafting.
                damage = Mathf.Max(4f, t.strength * 0.30f);
                range = 2.4f; rate = t.fireRate;
                return;
            }
            damage = 5f; range = 2.6f; rate = 2f;   // any held object is a club (reach: see punch note)
        }

        private void HitTree(Tree tree)
        {
            var stack = inventory.ActiveStack;
            ToolType used = ToolType.Other;
            int damage = (int)handStrength;
            float rate = handFireRate;
            if (!stack.IsEmpty && stack.item is ToolItem t)
            {
                used = t.toolType;
                damage = (int)t.strength;
                rate = t.fireRate;
                ConsumeDurability(stack);
            }
            bool wasAlive = tree != null && tree.hp > 0;
            int dealt = tree.Hit(damage, used);
            if (dealt > 0)
            {
                if (wasAlive && tree.hp <= 0)
                    VoxelEngine.Farming.WildTreeSaplingDrop.AwardSaplings(inventory);
                _feedback?.Trigger(tree.transform.position + Vector3.up * 1.2f, -shootCamera.transform.forward, new Color(0.45f, 0.30f, 0.16f));
                _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
            }
        }

        private void BreakPlaced(PlacedBlock placed, RaycastHit hit)
        {
            var stack = inventory.ActiveStack;
            var hammerWheel = HammerBuildWheel.Instance;
            if (!stack.IsEmpty && stack.item is Hammer && hammerWheel != null && hammerWheel.IsRepairMode)
            {
                if (BuildSystemV2.Instance != null && BuildSystemV2.Instance.TryRepair(placed))
                {
                    _feedback?.Trigger(hit.point, hit.normal, new Color(0.20f, 0.85f, 0.75f));
                    ConsumeDurability(stack);
                }
                else
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Repair unavailable",
                        "The target must be a damaged static BlockItem and you need its proportional repair materials.",
                        null, new Color(0.95f, 0.35f, 0.30f));
                }
                float hammerRate = stack.item is ToolItem repairTool ? repairTool.fireRate : handFireRate;
                _nextHit = Time.time + 1f / Mathf.Max(0.1f, hammerRate);
                return;
            }

            int damage = (int)handStrength;
            float rate = handFireRate;
            int  tier  = handTier;
            if (!stack.IsEmpty && stack.item is ToolItem t)
            {
                damage = (int)t.strength;
                rate   = t.fireRate;
                tier   = t.miningTier;
                ConsumeDurability(stack);
            }
            if (placed.Item != null && tier < placed.Item.miningTier) return; // can't break with this tool
            placed.Damage(damage, inventory);
            _feedback?.Trigger(hit.point, hit.normal, new Color(0.7f, 0.7f, 0.75f));
            _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
        }

        private void HitTieredBlock(PlacedTieredBlock tiered, RaycastHit hit)
        {
            var stack = inventory.ActiveStack;
            if (!stack.IsEmpty && stack.item is Hammer)
            {
                var wheel = HammerBuildWheel.Instance;
                if (wheel != null && wheel.IsRepairMode)
                {
                    if (BuildSystemV2.Instance != null && BuildSystemV2.Instance.TryRepair(tiered))
                    {
                        _feedback?.Trigger(hit.point, hit.normal, new Color(0.20f, 0.85f, 0.75f));
                        ConsumeDurability(stack);
                    }
                    else
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Repair unavailable",
                            "This piece must be damaged and you need its proportional repair materials.",
                            null, new Color(0.95f, 0.35f, 0.30f));
                    }
                    float repairRate = stack.item is ToolItem repairTool ? repairTool.fireRate : handFireRate;
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, repairRate);
                    return;
                }

                // Left-clicking the wheel centre explicitly arms upgrade mode.
                // 17.45.0-dev: the click takes the piece to the TIER THE PLAYER SELECTED on
                // the upgrade wheel (U), not one step up, and says why when it cannot.
                // Preserve the previous direct-upgrade fallback if the wheel is absent.
                if (wheel == null || wheel.IsUpgradeMode)
                {
                    var wanted = VoxelEngine.Building.Tiered.HammerTierSelection.Selected;
                    var build = BuildSystemV2.Instance;
                    if (build != null && build.TryUpgradeTo(tiered, wanted))
                    {
                        _feedback?.Trigger(hit.point, hit.normal, new Color(0.95f, 0.85f, 0.20f));
                        ConsumeDurability(stack);
                        _nextHit = Time.time + 1f / Mathf.Max(0.1f, ((ToolItem)stack.item).fireRate);
                    }
                    else if (tiered.tier >= wanted)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Already " +
                            VoxelEngine.Building.Tiered.HammerTierSelection.Name(tiered.tier),
                            "Pick a higher tier with " + VoxelEngine.Settings.GameSettings.GetKey(
                                VoxelEngine.Settings.InputAction.HammerTier) + ".",
                            null, new Color(0.85f, 0.85f, 0.90f));
                    }
                    else
                    {
                        var def = tiered.definition;
                        var cost = VoxelEngine.Building.Tiered.HammerTierSelection.CostToReach(def, wanted);
                        VoxelEngine.UI.BuildFeedbackHud.Show("Cannot upgrade to " +
                            VoxelEngine.Building.Tiered.HammerTierSelection.Name(wanted),
                            "Needs " + VoxelEngine.Building.Tiered.HammerTierSelection.Describe(cost) + ".",
                            null, new Color(0.95f, 0.35f, 0.30f));
                    }
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, ((ToolItem)stack.item).fireRate);
                }
                return;
            }

            // Otherwise, tool damages it (must meet mining-tier requirement).
            int damage = (int)handStrength;
            float rate = handFireRate;
            int  tier  = handTier;
            if (!stack.IsEmpty && stack.item is ToolItem t)
            {
                damage = (int)t.strength;
                rate   = t.fireRate;
                tier   = t.miningTier;
                ConsumeDurability(stack);
            }
            tiered.Damage(damage, tier, inventory);
            _feedback?.Trigger(hit.point, hit.normal, new Color(0.7f, 0.7f, 0.75f));
            _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
        }

        // ── COMBAT (Phase 1) — apply weapon damage to whatever IDamageable the crosshair hits. ──
        private static Material _effectMat;
        private static Material EffectMat
        {
            get
            {
                if (_effectMat == null)
                {
                    Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    _effectMat = new Material(sh);
                    _effectMat.color = new Color(1f, 0.85f, 0.35f);
                    if (_effectMat.HasProperty("_BaseColor")) _effectMat.SetColor("_BaseColor", new Color(1f, 0.85f, 0.35f));
                }
                return _effectMat;
            }
        }

        private static void MuzzleFlash(Vector3 pos)
        {
            var go = new GameObject("MuzzleFlash");
            go.transform.position = pos;
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(sphere.GetComponent<Collider>());
            sphere.transform.SetParent(go.transform, false);
            sphere.transform.localScale = Vector3.one * 0.14f;
            sphere.GetComponent<Renderer>().sharedMaterial = EffectMat;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point; light.color = new Color(1f, 0.7f, 0.35f); light.range = 6f; light.intensity = 6f;
            Object.Destroy(go, 0.07f);
        }

        private static void Tracer(Vector3 from, Vector3 to)
        {
            Vector3 dir = to - from;
            float len = dir.magnitude;
            if (len < 0.01f) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.position = (from + to) * 0.5f;
            go.transform.rotation = Quaternion.LookRotation(dir);
            go.transform.localScale = new Vector3(0.05f, 0.05f, len);
            go.GetComponent<Renderer>().sharedMaterial = EffectMat;
            Object.Destroy(go, 0.12f);
        }

        private bool TryFindMeleeDamageable(Ray ray, float distance, float radius,
            out VoxelEngine.Combat.IDamageable target, out RaycastHit targetHit)
        {
            target = null;
            targetHit = default;
            if (distance <= 0f) return false;

            var hits = Physics.SphereCastAll(ray, Mathf.Max(0.05f, radius), distance,
                ~0, QueryTriggerInteraction.Collide);
            if (hits == null || hits.Length == 0) return false;
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            Transform selfRoot = transform.root;
            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                var collider = hit.collider;
                if (collider == null) continue;
                if ((selfRoot != null && collider.transform.IsChildOf(selfRoot))
                    || VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(collider, transform))
                    continue;

                var candidate = collider.GetComponentInParent<VoxelEngine.Combat.IDamageable>();
                if (candidate != null && candidate.IsAlive)
                {
                    target = candidate;
                    targetHit = hit;
                    return true;
                }

                // A solid non-damageable object is a real blocker. Ignore unrelated
                // trigger volumes, but never allow the forgiving swing to hit through a wall.
                if (!collider.isTrigger) return false;
            }
            return false;
        }

        private void HandleWeaponAttack(VoxelEngine.Combat.WeaponItem weapon, Ray ray)
        {
            float dist = Mathf.Max(0.5f, weapon.range);

            if (weapon.attackMode == VoxelEngine.Combat.WeaponItem.AttackMode.Ranged)
            {
                // Ammo: spend one per shot if the weapon uses ammo. No ammo → no shot.
                if (weapon.ammoItem != null &&
                    inventory.container.Remove(weapon.ammoItem, Mathf.Max(1, weapon.ammoPerShot)) <= 0)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Empty", "Out of " + weapon.ammoItem.displayName, weapon.ammoItem.icon, Color.yellow);
                    return;
                }
                inventory.container.RaiseChanged();

                var hv = GetComponent<VoxelEngine.Player.HeldToolView>();
                Vector3 muzzle = hv != null ? hv.MuzzleWorldPosition : ray.origin + ray.direction * 0.6f;
                Vector3 impact = ray.origin + ray.direction * dist;
                bool physicsHit = TryRaycastIgnoringSelf(ray, out var hit, dist);
                float physicsDist = physicsHit ? hit.distance : float.MaxValue;

                // Other players (14.34.0): avatars carry no colliders by design, so
                // they are swept analytically. The nearest surface wins the bullet -
                // a player behind a wall can never be shot through it.
                if (VoxelEngine.Networking.PlayerCombat.TryFindAvatarHit(
                        ray, dist, 0.10f, out var shotAvatar, out var shotPoint, out var shotDist)
                    && shotDist < physicsDist)
                {
                    impact = shotPoint;
                    VoxelEngine.Networking.PlayerCombat.RequestDamage(
                        shotAvatar, weapon.damage, weapon.damageType, shotPoint, ray.direction, weapon.range);
                }
                else if (physicsHit)
                {
                    impact = hit.point;
                    var d = hit.collider.GetComponentInParent<VoxelEngine.Combat.IDamageable>();
                    if (d != null && d.IsAlive)
                        d.TakeDamage(new VoxelEngine.Combat.DamageEvent {
                            amount = weapon.damage, type = weapon.damageType,
                            point = hit.point, direction = ray.direction, source = gameObject });
                }
                MuzzleFlash(muzzle);
                Tracer(muzzle, impact);
                GetComponent<VoxelEngine.Player.HeldToolView>()?.DoRecoil();
                return;
            }

            if (weapon.attackMode == VoxelEngine.Combat.WeaponItem.AttackMode.Thrown)
            {
                Vector3 up = VoxelEngine.Cosmos.GravityProvider.GetUp(ray.origin);
                Vector3 origin = ray.origin + ray.direction * 1.2f;
                Vector3 throwVel = ray.direction * weapon.throwForce + up * 3.2f; // forward + upward arc
                VoxelEngine.Combat.BombProjectile.Spawn(origin, throwVel, gameObject, weapon.explosionMaterial,
                    weapon.explosionRadius, weapon.explosionDamage, weapon.fuseTime, weapon.voxelDamageRadius, weapon.explosionMaterial);
                GetComponent<VoxelEngine.Player.HeldToolView>()?.DoRecoil();
                inventory.container.Remove(weapon, 1);   // consumable: spend one grenade
                inventory.container.RaiseChanged();
                return;
            }


            // ── Melee: a short, forgiving sphere sweep catches moving creatures
            // without requiring a pixel-perfect crosshair. Nearest solid blockers
            // still stop the swing, so walls cannot be hit through.
            GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();

            VoxelEngine.Combat.IDamageable target = null;
            Vector3 hitPoint = ray.origin + ray.direction * dist;
            float meleeSweepRadius = Mathf.Clamp(dist * 0.12f, 0.28f, 0.42f);
            if (TryFindMeleeDamageable(ray, dist, meleeSweepRadius, out var sweptTarget, out var mHit))
            {
                target = sweptTarget;
                hitPoint = mHit.point;
            }
            // Other players (14.34.0): swept analytically because avatars carry
            // no colliders. The nearest body wins the swing.
            if (VoxelEngine.Networking.PlayerCombat.TryFindAvatarHit(
                    ray, dist, 0.35f, out var swingAvatar, out var swingPoint, out var swingDist))
            {
                float rivalDist = float.MaxValue;
                if (target != null && target is MonoBehaviour targetBody)
                    rivalDist = Vector3.Distance(targetBody.transform.position, ray.origin);
                if (swingDist <= rivalDist)
                {
                    VoxelEngine.Networking.PlayerCombat.RequestDamage(
                        swingAvatar, weapon.damage, weapon.damageType, swingPoint, ray.direction, weapon.range);
                    return;
                }
            }

            if (target != null && target.IsAlive)
                target.TakeDamage(new VoxelEngine.Combat.DamageEvent {
                    amount = weapon.damage, type = weapon.damageType,
                    point = hitPoint, direction = ray.direction, source = gameObject });
        }

        /// <summary>
        /// Carves a scoop out of a voxel asteroid and banks what came loose.
        ///
        /// Kept separate from planet mining because the two have genuinely different
        /// rules: an asteroid has no chunk streaming, no sea level, no biome, and its
        /// material lookup is a local array rather than a world query. Sharing one code
        /// path would mean threading "is this an asteroid" through all of that.
        /// </summary>
        private void MineAsteroid(VoxelEngine.Cosmos.AsteroidVoxelBody asteroid, Ray ray, RaycastHit hit)
        {
            if (inventory == null || inventory.container == null) return;

            var stack = inventory.ActiveStack;

            // Asteroids are voxels too (14.35.0): the pick alone carves them,
            // the same rule as planet terrain - no bare-handed rock eating in
            // deep space.
            if (stack.IsEmpty || !(stack.item is ToolItem tool) || tool.toolType != ToolType.Pickaxe)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Asteroid",
                    "Carving rock needs a pickaxe", null, Color.yellow);
                _nextHit = Time.time + 0.45f;
                return;
            }

            float strength = tool.strength;
            float radius = tool.brushRadius;
            float rate = tool.fireRate;
            int tier = tool.miningTier;

            // Bite just inside the surface, the same trick planet mining uses: a hit point
            // sits exactly ON the face, which rounds unpredictably to either side.
            Vector3 point = hit.point - hit.normal.normalized * 0.12f;

            var reg = registry != null ? registry : ResolveRegistry();

            // Under-tier tools still work, just badly - the same rule as planet mining, so
            // a player never hits an invisible hard lock out in space with no way back.
            var material = asteroid.MaterialAt(point);
            var def = reg != null ? reg.Get(material) : null;
            if (def != null && def.miningTier > tier)
            {
                int gap = def.miningTier - tier;
                radius = Mathf.Min(radius, 0.55f);
                rate = Mathf.Max(0.35f, rate * Mathf.Pow(0.55f, gap));
            }

            _asteroidYield.Clear();
            bool carved = asteroid.Carve(point, radius, _asteroidYield);

            if (!carved)
            {
                _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
                return;
            }

            foreach (var kv in _asteroidYield)
            {
                var itemDef = reg != null ? reg.Get(kv.Key) : null;
                var drop = itemDef != null ? itemDef.dropItem : null;
                if (drop == null) continue;

                int amount = Mathf.Max(1, kv.Value * Mathf.Max(1, itemDef.dropAmount));
                var leftover = inventory.container.Insert(new ItemStack(drop, amount));

                // A full pack drops the ore at the rock rather than voiding it.
                if (leftover != null && leftover.count > 0)
                    DroppedItem.Spawn(leftover, hit.point + hit.normal * 0.4f, hit.normal);
            }

            inventory.container.RaiseChanged();
            _feedback?.Trigger(hit.point, hit.normal, new Color(0.75f, 0.72f, 0.68f));
            ConsumeDurability(stack);
            _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
        }

        private readonly System.Collections.Generic.Dictionary<VoxelEngine.Materials.MaterialId, int>
            _asteroidYield = new();

        /// <summary>Falls back to a scene registry when no planet world is active.</summary>
        private VoxelEngine.Materials.MaterialRegistry ResolveRegistry()
        {
            if (registry != null) return registry;
            registry = Resources.Load<VoxelEngine.Materials.MaterialRegistry>("MaterialRegistry");
            if (registry == null)
            {
                var all = Resources.FindObjectsOfTypeAll<VoxelEngine.Materials.MaterialRegistry>();
                if (all != null && all.Length > 0) registry = all[0];
            }
            return registry;
        }

        private void MineVoxel(Ray ray, RaycastHit hit)
        {
            // Asteroids first, and BEFORE the world guard: a rock is its own little voxel
            // volume with no planet involved, so requiring ActiveWorld here would make
            // deep-space mining impossible - which is exactly what it used to be.
            var asteroid = hit.collider != null
                ? hit.collider.GetComponentInParent<VoxelEngine.Cosmos.AsteroidVoxelBody>()
                : null;
            if (asteroid != null)
            {
                MineAsteroid(asteroid, ray, hit);
                return;
            }

            if (world == null || registry == null || inventory == null || inventory.container == null) return;

            var stack = inventory.ActiveStack;

            // Liquid Canister: LMB pours one click (500 ml) into the world (scooping happens on RMB).
            if (!stack.IsEmpty && stack.item is LiquidCanister)
            {
                var carried = VoxelEngine.Items.LiquidCanister.CarriedLiquid(stack);
                if (carried == null)
                {
                    if (Time.time >= _nextHit)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Empty — right-click a liquid to scoop",
                            null, new Color(1f, 0.6f, 0.2f));
                        _nextHit = Time.time + 0.3f;
                    }
                    return;
                }
                var pos = world.WorldToVoxel(hit.point + hit.normal * 0.5f);
                var existing = world.GetVoxelWorld(pos);
                if (existing.density > 0)
                {
                    if (Time.time >= _nextHit)
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Canister", "Blocked — pour onto an open cell",
                            null, new Color(1f, 0.6f, 0.2f));
                        _nextHit = Time.time + 0.3f;
                    }
                    return;
                }
                VoxelEngine.Fluids.FluidSimManager.Instance?.PlaceLiquidAt(pos, carried.Value,
                    (byte)VoxelEngine.Items.LiquidCanister.LevelsPerClick);
                VoxelEngine.Items.LiquidCanister.RemoveMl(stack, VoxelEngine.Items.LiquidCanister.PerClickMl);
                inventory.container.RaiseChanged();
                if (Time.time >= _nextHit)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Canister", $"Poured {carried.Value.DisplayName()}",
                        null, new Color(0.4f, 0.8f, 1f));
                    _nextHit = Time.time + 0.3f;
                }
                return;
            }

            // Leveling Tool: special path — flatten terrain instead of mining it.
            if (!stack.IsEmpty && stack.item is LevelingTool lt)
            {
                Vector3 hitPos = hit.point;
                bool didFlatten = VoxelEngine.Modification.LevelingOp.ApplyAt(
                    world, registry, hitPos, lt.brushRadius, verticalReach: 6);
                if (!didFlatten)
                    Debug.Log("[LevelingTool] Target Y anchored at " + VoxelEngine.Modification.LevelingOp.TargetWorldY +
                              ". Click again on any surface within range to flatten to that height.");
                _feedback?.Trigger(hit.point, hit.normal, new Color(0.9f, 0.85f, 0.5f));
                ConsumeDurability(stack);
                _nextHit = Time.time + 1f / Mathf.Max(0.1f, lt.fireRate);
                return;
            }

            // The ground yields to the pick alone (14.35.0). Fists, axes, swords
            // and carried objects no longer carve voxels - real mining needs a
            // real pickaxe. The dedicated terrain tools (leveling tool above,
            // explosives, machines) keep their own paths; under-TIER pickaxes
            // still dig slowly below, exactly as before.
            if (stack.IsEmpty || !(stack.item is ToolItem pick) || pick.toolType != ToolType.Pickaxe)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Terrain",
                    "Digging needs a pickaxe", null, Color.yellow);
                _nextHit = Time.time + 0.45f;
                return;
            }

            float strength = pick.strength;
            float radius   = pick.brushRadius;
            float rate     = pick.fireRate;
            int   tier     = pick.miningTier;

            // Resolve a point just inside the terrain. Mesh hit normals are radial on planets,
            // so this stays reliable while mining from any latitude or while submerged.
            Vector3 miningPoint = hit.point;
            VoxelEditor.TryResolveMiningPoint(world, hit.point, hit.normal, ray.direction, out miningPoint);
            var hitVoxelPos = world.WorldToVoxel(miningPoint);
            var v = world.GetVoxelWorld(hitVoxelPos);
            if (v.density > 0)
            {
                var def = registry.Get(v.material);
                if (def != null && def.miningTier > tier)
                {
                    // Every solid remains breakable by hand or an under-tier tool. The tier
                    // requirement now controls efficiency instead of creating an invisible
                    // hard lock: correct tools stay fast, while improvised mining is deliberate
                    // and much slower with a smaller effective brush.
                    int tierGap = def.miningTier - tier;
                    strength = Mathf.Max(1f, strength * Mathf.Pow(0.22f, tierGap));
                    radius = Mathf.Min(radius, 0.65f);
                    rate = Mathf.Max(0.35f, rate * Mathf.Pow(0.55f, tierGap));
                }
            }

            var digResult = VoxelEditor.Subtract(world, registry, miningPoint, radius, strength, inventory);

            // ── Mining diagnostics (9.5.2) ──────────────────────────────────
            // If a swing changes NOTHING, name the exact blocker in one log line:
            // what the ray hit, the voxel under the brush, and every collider in a
            // short downward probe. This turns "mining stops at 0.5 m" reports into
            // a copy-pasteable root cause.
            if (!digResult.changed)
            {
                var probeDef = registry != null ? registry.Get(v.material) : null;
                var sbDiag = new System.Text.StringBuilder();
                sbDiag.Append("[Mining] Swing changed no voxels. ");
                sbDiag.Append($"rayHit='{hit.collider?.name}' ");
                sbDiag.Append($"voxel(density={v.density}, mat={v.material}, def={(probeDef != null ? probeDef.name : "null")}, ");
                sbDiag.Append($"mineable={(probeDef != null ? probeDef.isMineable.ToString() : "?")}, tier={(probeDef != null ? probeDef.miningTier : -1)} vs tool {tier}) ");
                var below = Physics.RaycastAll(new Ray(hit.point + hit.normal * 0.5f, -hit.normal), 4f, ~0, QueryTriggerInteraction.Ignore);
                sbDiag.Append("collidersBelow: ");
                foreach (var b in below)
                    if (b.collider != null) sbDiag.Append($"'{b.collider.name}'@{b.distance:0.00}m ");
                Debug.Log(sbDiag.ToString());
            }
            // Sample tint from the hit material.
            Color tint = new Color(0.85f, 0.78f, 0.6f);
            if (registry != null && v.density > 0)
            {
                var def = registry.Get(v.material);
                if (def != null) tint = def.color;
            }
            _feedback?.Trigger(hit.point, hit.normal, tint);

            // Material-aware mining impact SFX (3 pre-baked variants + pitch jitter
            // so repeated hits never sound identical).
            if (v.density > 0)
            {
                // Safe audio call (stubs may not implement MiningSfxForMaterial yet)
                try
                {
                    var msfx = VoxelEngine.FX.SfxLibrary.MiningSfxForMaterial(v.material);
                    // Note: Sfx is an enum, so we can't compare to null. We just attempt playback.
                    VoxelEngine.FX.AudioManager.PlayAt(
                        VoxelEngine.FX.SfxLibrary.GetVariant(msfx, 3),
                        hit.point, volume: 0.7f,
                        pitch: UnityEngine.Random.Range(0.92f, 1.08f), maxDistance: 22f);
                }
                catch { /* Audio system not fully implemented yet */ }
            }
            if (!stack.IsEmpty && stack.item is ToolItem) ConsumeDurability(stack);
            _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
        }

        // ── Road Paver ──────────────────────────────────────────────────
        private VoxelEngine.Building.RoadPaver _roadPaver;
        private RoadPaverTool _paverTool;
        private float _nextRoadRefusalReport;

        /// <summary>
        /// The paver owns this frame whenever it is held. Click to set each waypoint of a route and
        /// press the interact key to lay the whole corridor the ghost is showing. Ctrl+scroll
        /// changes the width in cells, Ctrl+Shift+scroll the corner radius. RMB lifts one cell
        /// back, Ctrl+RMB lifts the entire placed section. Hold B to pick the surface (asphalt road
        /// or stone pathway). Returns true when the paver consumed the frame so mining, placing and
        /// UI never run underneath it.
        /// </summary>
        // ── Rail layer state ─────────────────────────────────────────────────────
        private VoxelEngine.Building.RailPlan _railPlan;
        private bool _railPlanning;
        private Vector3 _railStart;
        /// <summary>Confirmed corners. The cursor supplies the provisional last point.</summary>
        private readonly System.Collections.Generic.List<Vector3> _railWaypoints = new(16);
        private readonly System.Collections.Generic.List<Vector3> _railPlanScratch = new(17);
        private int _railGauge = 1;
        private RailLayerTool _railTool;
        /// <summary>Half the formation width of the track prefab, measured off its sleeper so
        /// the ghost previews exactly as wide a deck as the commit lays.</summary>
        private float _railHalfWidth = 0.62f;

        /// <summary>The preview is two things - the ground ghost and the cost card - and they
        /// always appear and leave together, or one of them lingers into the next tool.</summary>
        private static void HideRailPreview()
        {
            VoxelEngine.Building.RailGhost.Hide();
            VoxelEngine.UI.RailCostHud.Hide();
        }

        /// <summary>
        /// Drag-to-lay track. Click once to set the start, again to commit.
        ///
        /// Returns true whenever the rail tool is held, so it owns the mouse for as long as
        /// it is out - the same contract the road paver uses, and what stops a commit click
        /// also landing as a mine or build action underneath.
        /// </summary>
        private bool TryTickRailLayer(RaycastHit hit, bool hasHit, bool mineDown,
                                      bool buildDown, float scrollY)
        {
            var held = inventory.ActiveStack;
            if (held.IsEmpty || !(held.item is RailLayerTool tool))
            {
                // Swapping away mid-plan drops it, or a stale start point survives into
                // whatever the player picks up next.
                _railPlanning = false;
                HideRailPreview();
                return false;
            }

            if (!ReferenceEquals(_railTool, tool))
            {
                _railTool = tool;
                _railGauge = Mathf.Clamp(tool.defaultGauge, 1, VoxelEngine.Building.RailCorridor.MaxGauge);
            }

            // Ctrl + scroll picks the gauge, matching the paver's width gesture.
            // IsCtrlHeld(), not Input.GetKey: legacy Input is switched OFF in Player Settings
            // for this project, so a bare Input call throws every frame. The guarded helper
            // already existed a few hundred lines up - I should have used it first time.
            if (Mathf.Abs(scrollY) > 0.01f && IsCtrlHeld())
            {
                int next = Mathf.Clamp(_railGauge + (scrollY > 0f ? 1 : -1),
                                       1, VoxelEngine.Building.RailCorridor.MaxGauge);
                if (next != _railGauge)
                {
                    _railGauge = next;
                    VoxelEngine.UI.BuildFeedbackHud.Show("Rail gauge",
                        _railGauge == 1 ? "Single track" : $"{_railGauge} parallel tracks",
                        null, T_AccentCyan);
                }
                return true;
            }

            // Right-click ADDS A CORNER rather than cancelling, so a player can chain turns
            // before committing. Cancelling moved to Escape, which is where a player already
            // expects "abandon what I am doing" to live.
            if (mineDown && _railPlanning && hasHit)
            {
                _railWaypoints.Add(hit.point);
                VoxelEngine.UI.BuildFeedbackHud.Show("Corner added",
                    $"{_railWaypoints.Count} points  ·  press E to lay, Escape to cancel",
                    null, T_AccentCyan);
                return true;
            }

            if (EscapePressed() && _railPlanning)
            {
                _railPlanning = false;
                _railWaypoints.Clear();
                HideRailPreview();
                VoxelEngine.UI.BuildFeedbackHud.Show("Rail run cancelled", "", null, T_AccentAmber);
                return true;
            }

            if (!hasHit)
            {
                HideRailPreview();
                return true;
            }

            // Redraw the preview every frame while a run is being aimed. Built from the
            // SAME plan the commit will use, so what is shown is what gets laid.
            if (_railPlanning)
            {
                float cell = PlanRailRun(tool, hit.point);
                VoxelEngine.Building.RailGhost.Show(_railPlan, _railHalfWidth);
                // The live bill: what this run would cost, climbing as the drag grows.
                VoxelEngine.UI.RailCostHud.Show(_railPlan, tool, _railGauge, cell);
            }
            else
            {
                HideRailPreview();
            }

            // Left-click starts a run. Once started it does nothing, so a mis-click cannot
            // silently commit a route the player was still shaping.
            if (buildDown && !_railPlanning)
            {
                _railWaypoints.Clear();
                _railWaypoints.Add(hit.point);
                _railStart = hit.point;
                _railPlanning = true;
                VoxelEngine.UI.BuildFeedbackHud.Show("Rail run started",
                    "Right-click to add corners  ·  E to lay  ·  Escape to cancel",
                    null, T_AccentCyan);
                return true;
            }

            // E commits, matching the interact key the player already uses to finish things.
            if (_railPlanning && VoxelEngine.Settings.GameSettings.WasPressed(
                    VoxelEngine.Settings.InputAction.Interact))
            {
                CommitRailRun(tool, hit.point);
                _railPlanning = false;
                _railWaypoints.Clear();
                HideRailPreview();
                return true;
            }

            return true;
        }

        /// <summary>
        /// Solves the run from the current start to <paramref name="end"/> and returns the
        /// cell size used.
        ///
        /// Shared by the ghost and the commit deliberately: a preview computed differently
        /// from the thing it previews can lie, and a tool that shows a green route then
        /// refuses it is worse than one with no preview at all.
        /// </summary>
        /// <summary>
        /// Finds a block item by id at runtime. Used to recover a tool asset that predates
        /// a field, so an upgrade does not leave a silently dead tool in the player's hands.
        /// </summary>
        private static BlockItem FindBlockItemById(string itemId)
        {
            foreach (var block in Resources.LoadAll<BlockItem>(""))
                if (block != null && block.itemId == itemId) return block;

            foreach (var block in Resources.FindObjectsOfTypeAll<BlockItem>())
                if (block != null && block.itemId == itemId) return block;

            return null;
        }

        /// <summary>Runtime counterpart of FindBlockItemById for plain items.</summary>
        private static ItemDefinition FindItemDefinitionById(string itemId)
        {
            foreach (var item in Resources.LoadAll<ItemDefinition>(""))
                if (item != null && item.itemId == itemId) return item;

            foreach (var item in Resources.FindObjectsOfTypeAll<ItemDefinition>())
                if (item != null && item.itemId == itemId) return item;

            return null;
        }

        private float PlanRailRun(RailLayerTool tool, Vector3 end)
        {
            float cell = 1f;
            float gradient = 0.34f;

            var template = tool.trackBlock != null && tool.trackBlock.placedPrefab != null
                ? tool.trackBlock.placedPrefab.GetComponentInChildren<VoxelEngine.Building.RailTrack>(true)
                : null;
            if (template != null)
            {
                cell = template.cellSize;
                gradient = template.maxGradientMetres;

                // Measure the deck off the prefab rather than trusting a constant: the
                // formation width is authored data (setup step 85), and a preview narrower
                // than the laid track teaches the player to aim wrong.
                var sleeper = template.transform.Find("Sleeper0");
                _railHalfWidth = sleeper != null
                    ? Mathf.Max(0.1f, sleeper.localScale.x * 0.5f)
                    : 0.62f;
            }

            Vector3 up = VoxelEngine.Cosmos.GravityProvider.GetUp(_railStart);

            // Confirmed corners plus the cursor as a provisional final point, so the ghost
            // previews the leg being aimed as part of the whole route rather than in
            // isolation - the corner fillet at the previous point depends on where this
            // leg is heading.
            _railPlanScratch.Clear();
            for (int i = 0; i < _railWaypoints.Count; i++) _railPlanScratch.Add(_railWaypoints[i]);

            // Drop a provisional point that has collapsed onto the last corner, or the
            // solver sees a zero-length leg and refuses a route that is actually fine.
            if (_railPlanScratch.Count == 0 ||
                (end - _railPlanScratch[_railPlanScratch.Count - 1]).sqrMagnitude > 0.04f)
            {
                _railPlanScratch.Add(end);
            }

            _railPlan = VoxelEngine.Building.RailCorridor.Plan(
                _railPlan, _railPlanScratch, _railGauge, cell, gradient, up);

            return cell;
        }

        private void CommitRailRun(RailLayerTool tool, Vector3 end)
        {
            if (tool == null) return;

            // Self-heal a tool asset authored before a field existed.
            //
            // This is the likeliest cause of the "nothing laid" reports: a Rail Layer
            // created by an earlier setup run has `trackBlock` null, the setup step only
            // repairs assets when it is re-run, and `Commit` then returned 0 silently. A
            // tool that can find its own block at runtime cannot be broken by upgrade order.
            if (tool.trackBlock == null)
            {
                tool.trackBlock = FindBlockItemById("railtrack");
                if (tool.trackBlock != null)
                    Debug.Log("[RailLayer] Recovered a missing track block reference at runtime.");
            }

            if (tool.trackBlock == null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Rail layer",
                    "No Rail Track block found.",
                    null, T_AccentAmber);
                return;
            }

            // THE BUG (12.1.0): a Rail Layer authored before the ballast fields existed kept
            // them null forever unless setup step 93 was re-run, and the commit then laid a
            // bare ladder with no stone bed - silently. The track block already healed itself
            // by id at runtime; the ballast now does the same, and if it STILL cannot resolve
            // the player is told, because a silent bed is exactly how this bug hid.
            if (tool.ballastBlock == null)
            {
                tool.ballastBlock = FindBlockItemById("railballast");
                if (tool.ballastBlock != null)
                    Debug.Log("[RailLayer] Recovered a missing ballast block reference at runtime.");
            }
            if (tool.ballastMaterial == null)
            {
                tool.ballastMaterial = FindItemDefinitionById("stone");
                if (tool.ballastMaterial != null)
                    Debug.Log("[RailLayer] Recovered a missing ballast material reference at runtime.");
            }
            if (tool.ballastBlock == null || tool.ballastBlock.placedPrefab == null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Rail layer",
                    "No Rail Ballast bed found - this run will lay without its stone bed. " +
                    "Re-run setup step 93 to author it.",
                    null, T_AccentAmber);
            }

            float cell = PlanRailRun(tool, end);

            if (!_railPlan.IsPlaceable)
            {
                // Say exactly why. A run that silently lays nothing is indistinguishable
                // from a broken tool.
                VoxelEngine.UI.BuildFeedbackHud.Show("Cannot lay this run",
                    _railPlan.Refusal ?? "No route.", null, T_AccentAmber);
                return;
            }

            // ── Cost ──
            // Charged BEFORE placing and counted against what the run will actually lay,
            // so a player is never billed for cells that were skipped as duplicates.
            int cells = _railPlan.CellCount;
            int trackNeeded = cells * Mathf.Max(1, tool.trackPerCell);
            int stoneNeeded = cells * Mathf.Max(0, tool.ballastPerCell);

            if (tool.trackItem != null)
            {
                int have = inventory.container.CountOf(tool.trackItem);
                if (have < trackNeeded)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Not enough track",
                        $"Need {trackNeeded} {tool.trackItem.displayName}, have {have}.",
                        null, T_AccentAmber);
                    return;
                }
            }

            if (tool.ballastMaterial != null && stoneNeeded > 0)
            {
                int have = inventory.container.CountOf(tool.ballastMaterial);
                if (have < stoneNeeded)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Not enough ballast",
                        $"Need {stoneNeeded} {tool.ballastMaterial.displayName} for the stone bed, have {have}.",
                        null, T_AccentAmber);
                    return;
                }
            }

            // Hand the ballast block to the corridor just before committing, so the
            // placement code does not need to know where it came from.
            VoxelEngine.Building.RailCorridor.BallastBlock = tool.ballastBlock;

            int placed = VoxelEngine.Building.RailCorridor.Commit(
                _railPlan, tool.trackBlock, cell, out int skipped);

            if (placed <= 0)
            {
                // Distinguish the two ways this can lay nothing. Reporting "already had
                // track" when the run simply failed is what made the last build so
                // confusing to debug.
                // Surface the corridor's own reason rather than inventing one.
                string why = VoxelEngine.Building.RailCorridor.LastCommitFailure;
                if (string.IsNullOrEmpty(why))
                {
                    why = skipped > 0
                        ? $"All {skipped} cells on that route already had track."
                        : $"Planned {_railPlan.CellCount} cells but none were placed.";
                }

                VoxelEngine.UI.BuildFeedbackHud.Show("Nothing laid", why, null, T_AccentAmber);
                Debug.LogWarning($"[RailLayer] {why} (planned {_railPlan.CellCount}, " +
                                 $"solved {_railPlan.SolvedCells}, missed ground {_railPlan.MissedGround}, " +
                                 $"blocked {_railPlan.BlockedCells}, skipped {skipped})");
                return;
            }

            // Charge only for what was actually placed.
            if (tool.trackItem != null)
            {
                inventory.container.Remove(tool.trackItem, placed * Mathf.Max(1, tool.trackPerCell));
            }
            if (tool.ballastMaterial != null && tool.ballastPerCell > 0)
            {
                // Re-bedded cells (old track that never got its stone bed) cost stone too:
                // the bed is laid under them by the same commit.
                int beds = placed + VoxelEngine.Building.RailCorridor.LastRebedded;
                inventory.container.Remove(tool.ballastMaterial, beds * tool.ballastPerCell);
            }
            inventory.container.RaiseChanged();

            ConsumeDurability(inventory.ActiveStack);

            string skipNote = skipped > 0 ? $"  ·  {skipped} already laid" : "";
            int rebedded = VoxelEngine.Building.RailCorridor.LastRebedded;
            string rebedNote = rebedded > 0 ? $"  ·  {rebedded} old cell(s) re-bedded" : "";
            int junctions = VoxelEngine.Building.RailCorridor.LastJunctionsFormed;
            string junctionNote = junctions > 0 ? $"  ·  {junctions} junction(s) formed" : "";

            VoxelEngine.UI.BuildFeedbackHud.Show("Rail laid",
                $"{placed} cells  ·  {_railGauge} track(s)  ·  " +
                $"{VoxelEngine.Building.RailCorridor.LastBallastPlaced} ballast" +
                $"{junctionNote}{skipNote}{rebedNote}",
                null, T_AccentCyan);
        }

        private static readonly Color T_AccentCyan = new Color(0.18f, 0.72f, 0.88f);
        private static readonly Color T_AccentAmber = new Color(0.92f, 0.60f, 0.12f);

        private bool TryTickRoadPaver(RaycastHit hit, bool hasHit, bool mineDown,
                                      bool buildDown, bool buildHeld, float scrollY)
        {
            var held = inventory.ActiveStack;
            if (held.IsEmpty || !(held.item is RoadPaverTool paver))
            {
                // Swapping away mid-plan must drop the plan, or the ghost quad survives into
                // whatever the player picks up next.
                if (_roadPaver != null && _roadPaver.IsPlanning) _roadPaver.CancelPlan();
                return false;
            }

            _roadPaver ??= new VoxelEngine.Building.RoadPaver();

            // Pick up the authored corner radius when a different paver is picked up. Tracked per
            // tool instance so the player's Ctrl+Shift+scroll choice survives while they hold it,
            // and a fresh tool still opens on its authored value.
            if (!ReferenceEquals(_paverTool, paver))
            {
                _paverTool = paver;
                _roadPaver.SetCornerRadius(paver.cornerRadiusCells);
            }

            // Choosing a surface owns the mouse: the click that releases the wheel must not land
            // as the first click of a plan underneath it.
            if (VoxelEngine.Simulation.RoadSurfaceWheel.IsAnyOpen) return true;

            var kind = VoxelEngine.Building.RoadSurfaceSelection.Kind;
            var block = kind == VoxelEngine.Building.RoadSurfaceKind.Pathway ? paver.pathBlock : paver.roadBlock;
            var material = kind == VoxelEngine.Building.RoadSurfaceKind.Pathway ? paver.pathMaterial : paver.pavingMaterial;
            // The third wheel card lays the SAME asphalt; what it changes is what the paver does
            // when that road reaches water. Set here rather than in the planning branch so it is
            // already correct by the time a plan commits.
            _roadPaver.CrossingsOpen = kind == VoxelEngine.Building.RoadSurfaceKind.Bridge;
            int pricePerCell = kind == VoxelEngine.Building.RoadSurfaceKind.Pathway ? paver.pathMaterialPerCell : paver.materialPerCell;

            // ── corner radius: Ctrl+Shift + scroll, in cells ──
            // Checked BEFORE width so the two gestures cannot fight over one notch: Shift picks
            // radius, plain Ctrl picks width. The radius is a request — the solver clamps it to the
            // tightest corner the chosen width can carry without collapsing its inside lane, and the
            // toast reports the radius actually in force so the player is never lied to.
            if (Mathf.Abs(scrollY) > 0.01f && IsCtrlHeld() && IsShiftHeld())
            {
                int before = _roadPaver.CornerRadiusCells;
                _roadPaver.SetCornerRadius(before + (scrollY > 0f ? 1 : -1));
                if (_roadPaver.CornerRadiusCells != before)
                {
                    var tpl = block != null && block.placedPrefab != null
                        ? block.placedPrefab.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true)
                        : null;
                    float cell = tpl != null ? Mathf.Max(0.1f, tpl.cellSize) : 1f;
                    float metres = _roadPaver.EffectiveCornerRadius(cell);
                    bool clamped = _roadPaver.CornerRadiusCells > 0
                                   && metres > _roadPaver.CornerRadiusCells * cell + 0.001f;
                    VoxelEngine.UI.BuildFeedbackHud.Show("Corner radius",
                        _roadPaver.CornerRadiusCells <= 0
                            ? "square corners"
                            : metres.ToString("0.0") + " m" + (clamped ? "  (tightest this width allows)" : ""),
                        block != null ? block.icon : null, Color.white);
                }
                return true;
            }

            // ── width: Ctrl + scroll, in cells of whatever is being paved ──
            if (Mathf.Abs(scrollY) > 0.01f && IsCtrlHeld())
            {
                int before = _roadPaver.Width;
                _roadPaver.SetWidth(before + (scrollY > 0f ? 1 : -1));
                if (_roadPaver.Width != before)
                    VoxelEngine.UI.BuildFeedbackHud.Show((block != null ? block.displayName : "Road") + " width",
                        _roadPaver.Width + (_roadPaver.Width == 1 ? " cell" : " cells"),
                        block != null ? block.icon : null, Color.white);
                return true;
            }

            // ── removal: RMB one cell, Ctrl+RMB the whole section ──
            if (buildHeld || buildDown)
            {
                if (_roadPaver.IsPlanning) _roadPaver.CancelPlan();
                bool ctrl = IsCtrlHeld();
                if (!buildDown && !ctrl && Time.time < _nextHit) return true;

                if (hasHit)
                {
                    bool did = ctrl
                        ? _roadPaver.RemoveRun(hit, paver, inventory, out _)
                        : _roadPaver.TryScrape(hit, paver, inventory);
                    if (did)
                    {
                        GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                        ConsumeDurability(held);
                        _nextHit = Time.time + 1f / Mathf.Max(0.1f, paver.fireRate);
                    }
                }
                return true;
            }

            if (block == null || block.placedPrefab == null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Road paver",
                    kind == VoxelEngine.Building.RoadSurfaceKind.Pathway
                        ? "No pathway block configured" : "No road block configured",
                    null, Color.yellow);
                return true;
            }

            // ── the plan: a polyline. First click starts it, every next click is a corner, the
            //    interact key lays the whole thing, Esc throws it away. ──
            if (EscapePressed() && _roadPaver.IsPlanning)
            {
                _roadPaver.CancelPlan();
                VoxelEngine.UI.BuildFeedbackHud.Show("Road plan", "Cancelled", null, Color.white);
                return true;
            }

            // ── Operating a drawbridge ──
            // Aimed at a deck that can open, the interact key swings it. Checked before the plan
            // branch and only while no plan is open, so the key that lays a road never also swings
            // a bridge out from under the player mid-plan. `swingWhy` rather than `why` because
            // `BeginPlan` below already declares `why` in this method's scope.
            if (GameSettings.WasPressed(InputAction.Interact) && !_roadPaver.IsPlanning && hasHit
                && hit.collider != null)
            {
                var aimedSpan = GetAimedBridgeSpan();
                if (aimedSpan != null && aimedSpan.CanOpen)
                {
                    OperateDrawbridge(aimedSpan, block.icon);
                    return true;
                }
            }

            if (mineDown)
            {
                if (!_roadPaver.IsPlanning)
                {
                    if (_roadPaver.BeginPlan(hit, hasHit, block, out string why))
                        VoxelEngine.UI.BuildFeedbackHud.Show("Road plan started",
                            "Click each corner · [" + GameSettings.GetKey(InputAction.Interact) + "] lay road · [Esc] cancel",
                            block.icon, Color.white);
                    else
                        ReportRoadRefusal(why);
                }
                else if (!_roadPaver.AddWaypoint(hit, hasHit, block, out string cornerWhy))
                {
                    ReportRoadRefusal(cornerWhy);
                }
                return true;
            }

            if (GameSettings.WasPressed(InputAction.Interact) && _roadPaver.IsPlanning)
            {
                _roadPaver.CommitPlan(block, paver, inventory, material, pricePerCell,
                                      out int laid, out string refusal);
                if (laid > 0)
                {
                    GetComponent<VoxelEngine.Player.HeldToolView>()?.DoSwing();
                    ConsumeDurability(held);
                    _nextHit = Time.time + 1f / Mathf.Max(0.1f, paver.fireRate);
                }
                else if (refusal != null) ReportRoadRefusal(refusal);
                return true;
            }

            if (_roadPaver.IsPlanning)
            {
                // Affordability is judged on what the CLICKED route costs; the ghost additionally
                // goes red when the live preview leg or the clicked route is unpavable.
                // The paver is handed the road block and not the tool, so the bridge block has to
                // be pushed in alongside it every frame the tool is held. Done here rather than
                // inside `UpdatePlan` so the paver keeps exactly one item parameter.
                _roadPaver.BridgeBlock = paver.bridgeBlock;
                _roadPaver.BridgeCostPerCell = paver.bridgeMaterialPerCell;
                _roadPaver.UpdatePlan(hit, hasHit, block, CanAffordRoadPlan(paver, material, inventory));
                if (_roadPaver.Refusal != null) ReportRoadRefusal(_roadPaver.Refusal);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the player can afford the committed road plan. Both pots are checked, not just
        /// the asphalt: a line that crosses water bills bridge material as well, and going red only
        /// once the interact key is pressed would be a refusal the player could have seen coming.
        /// </summary>
        private bool CanAffordRoadPlan(VoxelEngine.Items.RoadPaverTool paver,
                                       ItemDefinition material, Inventory inventory)
        {
            if (material == null || !_roadPaver.HasCommitWork) return false;
            if (inventory.CountOf(material) < _roadPaver.CommitCost) return false;
            int decks = _roadPaver.CommitBridgeCells;
            if (decks <= 0 || paver == null || paver.bridgeMaterial == null) return true;
            return inventory.CountOf(paver.bridgeMaterial) >= decks * Mathf.Max(1, paver.bridgeMaterialPerCell);
        }

        /// <summary>Refusals speak on their own throttle: while the ghost is red the reason would
        /// otherwise repaint the HUD every single frame.</summary>
        private void ReportRoadRefusal(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return;
            if (Time.time < _nextRoadRefusalReport) return;
            _nextRoadRefusalReport = Time.time + 0.8f;
            VoxelEngine.UI.BuildFeedbackHud.Show("Cannot pave here", reason, null, Color.yellow);
        }


        /// <summary>Shield blocking (14.37.0): holding a ShieldItem and the
        /// Build button (right mouse) raises it. State lives in the static
        /// ShieldBlock so PlayerStats and PlayerAvatar read one truth.</summary>
        private void TickShieldBlock()
        {
            bool canBlock = !VoxelEngine.UI.UIState.WorldInputBlocked && inventory != null;

            if (!canBlock)
            {
                VoxelEngine.Combat.ShieldBlock.Clear();
                return;
            }

            var stack = inventory.ActiveStack;
            if (stack == null || stack.IsEmpty || stack.item is not VoxelEngine.Combat.ShieldItem shield)
            {
                VoxelEngine.Combat.ShieldBlock.Clear();
                return;
            }

            bool raised = GameSettings.IsHeld(InputAction.Build);
            VoxelEngine.Combat.ShieldBlock.Set(raised, shield.blockReduction,
                stack, inventory, shield.durabilityPerBlockedHit);
        }

        private void ConsumeDurability(ItemStack stack)
        {
            stack.durability -= 1;
            if (stack.durability <= 0)
            {
                // Remove broken tool from the slot.
                var slot = inventory.container.GetSlot(inventory.activeHotbarIndex);
                if (slot == stack) inventory.container.SetSlot(inventory.activeHotbarIndex, new ItemStack());
            }
            inventory.container.RaiseChanged();
        }

        // ── Grid Grinder ────────────────────────────────────────────
        private VoxelEngine.GridSystem.GridBlock _grindTarget;
        private float _grindProgress;

        /// <summary>Grind progress 0-1 for the HUD progress bar.</summary>
        public float GrindProgress01 { get; private set; }
        public bool IsGrinding { get; private set; }

        private void HandleGrind(VoxelEngine.GridSystem.GridBlock block,
            VoxelEngine.GridSystem.GrinderTool grinder, RaycastHit hit)
        {
            if (block != null && block.Grid != null
                && !block.Grid.AllowsAccess(VoxelEngine.Networking.NetworkSession.LocalPlayerId))
            {
                _grindProgress = 0f;
                _grindTarget = null;
                GrindProgress01 = 0f;
                IsGrinding = false;
                VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast(
                    "Grinder Blocked", block.Grid.ownerId, block.Grid.AccessShare);
                _nextHit = Time.time + 0.35f;
                return;
            }
            if (_grindTarget != block) { _grindTarget = block; _grindProgress = 0f; }
            float grindTime = Mathf.Max(grinder.minGrindTime, grinder.baseGrindTime);
            _grindProgress += Time.deltaTime;
            GrindProgress01 = Mathf.Clamp01(_grindProgress / grindTime);
            IsGrinding = true;

            // Spark particles every 0.2s.
            if (Mathf.Repeat(_grindProgress, 0.2f) < Time.deltaTime)
                _feedback?.Trigger(hit.point, hit.normal, new Color(1f, 0.6f, 0.1f));

            if (_grindProgress >= grindTime)
            {
                _grindProgress = 0f; _grindTarget = null;
                GrindProgress01 = 0f; IsGrinding = false;

                // Return the block to the player as an item (SourceItem-first, so
                // renamed maritime blocks/screens resolve reliably), then remove it.
                ReturnGridBlockItemToPlayer(block, "Ground down");
                RemoveGridBlockFromGrid(block);

                ConsumeDurability(inventory.ActiveStack);
                _nextHit = Time.time + 0.3f;
            }
        }

        // ── Welding (14.61.0) ────────────────────────────────────────

        private float _weldMaterialDebt;   // fractional material owed for HP already restored
        private float _nextWeldNotice;

        /// <summary>Hold-LMB repair of a grid block: HP flows back at the welder's
        /// rate and is paid for in repair material as it accrues ("pay as you
        /// weld"). Welding stops the moment the material runs out, keeping every
        /// restored hit point honestly paid for.</summary>
        private void HandleWeld(VoxelEngine.GridSystem.GridBlock block,
            VoxelEngine.GridSystem.WelderTool welder, RaycastHit hit)
        {
            if (block == null || block.maxHP <= 0f) return;

            if (block.currentHP >= block.maxHP - 0.01f)
            {
                if (Time.time >= _nextWeldNotice)
                {
                    _nextWeldNotice = Time.time + 1.5f;
                    VoxelEngine.UI.BuildFeedbackHud.Show("Welder",
                        $"{block.blockName} is fully repaired.", null, new Color(0.30f, 0.90f, 1f));
                }
                return;
            }

            float missing = block.maxHP - block.currentHP;
            float amount = Mathf.Min(welder.repairHPPerSecond * Time.deltaTime, missing);
            if (amount <= 0f) return;

            // Material gate: accrue fractional debt; settle whole units from the
            // inventory the moment they come due. No material - no weld.
            if (welder.repairMaterial != null && welder.hpPerMaterialUnit > 0f)
            {
                float debtAfter = _weldMaterialDebt + amount / welder.hpPerMaterialUnit;
                int unitsDue = Mathf.FloorToInt(debtAfter);
                if (unitsDue > 0)
                {
                    if (inventory.CountOf(welder.repairMaterial) < unitsDue)
                    {
                        if (Time.time >= _nextWeldNotice)
                        {
                            _nextWeldNotice = Time.time + 1.5f;
                            VoxelEngine.UI.BuildFeedbackHud.Show("Welder",
                                $"Out of {welder.repairMaterial.displayName} — repairs need material.",
                                null, new Color(1f, 0.6f, 0.2f));
                        }
                        return;
                    }
                    inventory.container.Remove(welder.repairMaterial, unitsDue);
                    ConsumeDurability(inventory.ActiveStack);
                    debtAfter -= unitsDue;
                }
                _weldMaterialDebt = debtAfter;
            }

            block.Repair(amount);

            // Weld sparks every 0.2s - teal, so repair reads differently from grinding.
            if (Mathf.Repeat(Time.time, 0.2f) < Time.deltaTime)
                _feedback?.Trigger(hit.point, hit.normal, new Color(0.25f, 0.95f, 1f));
        }

        // ── Grid block breaking / item recovery ─────────────────────

        /// <summary>Resolve the GridBlock under the crosshair. Colliders on maritime
        /// machinery and screens often sit on child visuals instead of the block root,
        /// so walk up the hierarchy first; if the hit belongs to a grid but not a
        /// specific block collider, fall back to mapping the hit point to a grid cell.</summary>
        private VoxelEngine.GridSystem.GridBlock ResolveGridBlockFromHit(RaycastHit hit)
        {
            if (hit.collider == null) return null;

            var direct = hit.collider.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
            if (direct != null) return direct;

            var grid = hit.collider.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>();
            if (grid == null) return null;

            var pos = grid.WorldToGrid(hit.point);
            return grid.GetBlock(pos);
        }

        /// <summary>LMB fallback for grid blocks when no grinder is held: any tool
        /// (or bare hands) chips away at the block's HP so maritime machinery and
        /// screens can be broken and recovered like any other structure.</summary>
        private void HitGridBlockWithTool(VoxelEngine.GridSystem.GridBlock block, RaycastHit hit)
        {
            var stack = inventory.ActiveStack;
            int damage = (int)handStrength;
            float rate = handFireRate;
            if (!stack.IsEmpty && stack.item is ToolItem t)
            {
                damage = (int)t.strength;
                rate   = t.fireRate;
                ConsumeDurability(stack);
            }

            // Capture identity before Damage() potentially removes and destroys it.
            bool destroyed = block.Damage(damage);
            _feedback?.Trigger(hit.point, hit.normal, new Color(0.7f, 0.7f, 0.75f));

            if (destroyed) ReturnGridBlockItemToPlayer(block, "Broke down");
            _nextHit = Time.time + 1f / Mathf.Max(0.1f, rate);
        }

        /// <summary>Give the item that placed <paramref name="block"/> back to the
        /// player. Prefers the runtime SourceItem (set by GridBuilder at placement)
        /// because blocks are renamed on placement ("Screen (Small)", "Crude Engine"),
        /// then falls back to a normalized name search across GridBlockItem assets.</summary>
        private void ReturnGridBlockItemToPlayer(VoxelEngine.GridSystem.GridBlock block, string verb)
        {
            if (block == null) return;
            string blockName = block.blockName;

            // 19.0.0: Custom Engine returns the exact CustomEnginePayload ItemStack once (zero dupes).
            if (block is VoxelEngine.Maritime.GridCustomEngine customEngine)
            {
                var stack = customEngine.TryTakeReturnStack(block.SourceItem as VoxelEngine.GridSystem.GridBlockItem);
                if (stack != null && !stack.IsEmpty)
                {
                    var left = inventory.container.Insert(stack);
                    if (left != null && !left.IsEmpty)
                        VoxelEngine.Items.DroppedItem.Spawn(left, block.transform.position + Vector3.up * 0.6f, Vector3.up);
                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        $"{verb} {blockName}", $"+1 {VoxelEngine.Maritime.CustomEngineItems.DescribeStack(stack)}",
                        stack.item != null ? stack.item.icon : null, VoxelEngine.UI.UITheme.AccentOrange);
                }
                return;
            }

            VoxelEngine.GridSystem.GridBlockItem foundItem = block.SourceItem as VoxelEngine.GridSystem.GridBlockItem;

            if (foundItem == null)
            {
                string wanted = SimplifyBlockName(blockName);
                var allItems = Resources.FindObjectsOfTypeAll<VoxelEngine.GridSystem.GridBlockItem>();
                foreach (var gbi in allItems)
                {
                    if (gbi == null) continue;
                    if (SimplifyBlockName(gbi.displayName) == wanted
                        || SimplifyBlockName(gbi.itemId) == wanted
                        || SimplifyBlockName(gbi.name) == wanted)
                    {
                        foundItem = gbi;
                        break;
                    }
                }
            }

            if (foundItem != null)
            {
                inventory.Add(foundItem, 1);
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    $"{verb} {blockName}", $"+1 {foundItem.displayName}",
                    foundItem.icon, VoxelEngine.UI.UITheme.AccentOrange);
            }
            else
            {
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    $"{verb} {blockName}", "Block recovered",
                    null, VoxelEngine.UI.UITheme.AccentOrange);
            }
        }

        /// <summary>Remove a block from its owning grid, honouring the precision
        /// attachment layer (plain Grid.RemoveBlock silently fails for those).</summary>
        private static void RemoveGridBlockFromGrid(VoxelEngine.GridSystem.GridBlock block)
        {
            if (block == null) return;
            if (block.Grid != null)
            {
                if (block.IsPrecisionAttachment)
                    block.Grid.GetComponent<VoxelEngine.GridSystem.GridPrecisionAttachmentLayer>()
                        ?.RemoveBlock(block.PrecisionGridPos);
                else
                    block.Grid.RemoveBlock(block.GridPos);
            }
            else
            {
                Destroy(block.gameObject);
            }
        }

        /// <summary>Normalize a name for matching: lowercase, alphanumerics only.
        /// Bridges placement-renamed blocks ("Screen (Small)") and their item assets
        /// ("Screen_Small").</summary>
        private static string SimplifyBlockName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        private void PerformProspectingScan(ProspectingScanner scanner, Vector3 hitPoint, VoxelEngine.Core.IVoxelWorld world, ItemStack stack)
        {
            if (world == null || scanner == null) return;

            var body = VoxelEngine.Cosmos.GravityProvider.ActiveBody;
            Vector3 up = body != null ? body.UpAt(hitPoint) : Vector3.up;
            if (up.sqrMagnitude < 1e-4f) up = Vector3.up;
            Vector3 down = -up.normalized;
            Vector3 tangent = Vector3.Cross(down, Mathf.Abs(down.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            Vector3 bitangent = Vector3.Cross(down, tangent).normalized;

            float maxDepth = scanner.scanDepthMeters;
            float scanRad = scanner.scanRadiusMeters;

            var detected = new System.Collections.Generic.Dictionary<Materials.MaterialId, (float closestDepth, int count)>();
            var seen = new System.Collections.Generic.HashSet<Vector3Int>();

            for (float d = 1f; d <= maxDepth; d += 1f)
            {
                float radiusAtDepth = Mathf.Lerp(1.5f, scanRad, d / maxDepth);
                for (float u = -radiusAtDepth; u <= radiusAtDepth; u += 1.25f)
                {
                    for (float v = -radiusAtDepth; v <= radiusAtDepth; v += 1.25f)
                    {
                        if (u * u + v * v > radiusAtDepth * radiusAtDepth) continue;

                        Vector3 samplePos = hitPoint + down * d + tangent * u + bitangent * v;
                        Vector3Int vp = world.WorldToVoxel(samplePos);
                        if (seen.Contains(vp)) continue;
                        seen.Add(vp);

                        var voxel = world.GetVoxelWorld(vp);
                        if (voxel.IsSolid && GridSystem.GridOreDetector.IsOre(voxel.material))
                        {
                            var matId = (Materials.MaterialId)voxel.material;
                            if (!detected.ContainsKey(matId))
                            {
                                detected[matId] = (d, 1);
                            }
                            else
                            {
                                var existing = detected[matId];
                                detected[matId] = (Mathf.Min(existing.closestDepth, d), existing.count + 1);
                            }
                        }
                    }
                }
            }

            ConsumeDurability(stack);

            if (detected.Count == 0)
            {
                UI.BuildFeedbackHud.Show("Prospector", "No ore deposits within 24m depth.", scanner.icon, UI.UITheme.TextMuted);
                return;
            }

            // Find closest / richest deposit
            Materials.MaterialId bestMat = Materials.MaterialId.Air;
            float minDepth = 999f;
            int maxCount = 0;
            foreach (var kv in detected)
            {
                if (kv.Value.closestDepth < minDepth)
                {
                    minDepth = kv.Value.closestDepth;
                    bestMat = kv.Key;
                    maxCount = kv.Value.count;
                }
            }

            string oreName = GridSystem.GridOreDetector.OreDisplayName(bestMat);
            Color oreColor = GridSystem.GridOreDetector.OreDisplayColor(bestMat);
            string extra = detected.Count > 1 ? $" (+{detected.Count - 1} other veins)" : "";

            UI.BuildFeedbackHud.Show($"Prospector: {oreName}", $"{minDepth:0.0}m below • {maxCount} voxels{extra}", scanner.icon, oreColor);
        }

        // Which grid blocks open an interaction panel on the Interact key. Pure
        // structural blocks (armor, glass, pipes…) and the cockpit are excluded.
        private static bool GridBlockHasUI(VoxelEngine.GridSystem.GridBlock b)
        {
            // Maritime blocks — any MaritimeBlockBase EXCEPT Helm (Helm enters instead of UI).
            if (b is VoxelEngine.Maritime.MaritimeBlockBase
                && b is not VoxelEngine.Maritime.GridHelm
                && b is not VoxelEngine.Maritime.GridShipConsole) return true;
            if (b is VoxelEngine.Maritime.GridHullBlock) return true;
            if (b is VoxelEngine.Maritime.GridBilgePump) return true;
            if (b is VoxelEngine.Maritime.GridMarineWaterPump) return true;
            if (b is VoxelEngine.Maritime.GridEngineWorks) return true;

            return b is VoxelEngine.GridSystem.GridLiquidTank
                || b is VoxelEngine.GridSystem.GridGasTank
                || b is VoxelEngine.GridSystem.GridH2O2Generator
                || b is VoxelEngine.GridSystem.GridBiofarm
                || b is VoxelEngine.GridSystem.GridFarmPlotBase
                || b is VoxelEngine.GridSystem.GridAutoTreeFarm
                || b is VoxelEngine.GridSystem.GridCryobed
                || b is VoxelEngine.GridSystem.GridBattery
                || b is VoxelEngine.GridSystem.GridCargoContainer
                || b is VoxelEngine.GridSystem.GridCargoDropHatch
                || b is VoxelEngine.GridSystem.GridReceivingChute
                || b is VoxelEngine.GridSystem.GridWeapon
                || b is VoxelEngine.GridSystem.GridRefinery
                || b is VoxelEngine.GridSystem.GridChemicalPlant
                || b is VoxelEngine.GridSystem.GridPortableReactor
                || b is VoxelEngine.GridSystem.GridDockingPort
                || b is VoxelEngine.GridSystem.GridLandingGear
                || b is VoxelEngine.GridSystem.GridDrill
                || b is VoxelEngine.GridSystem.GridHydrogenEngine
                || b is VoxelEngine.GridSystem.GridElectricFurnace
                || b is VoxelEngine.GridSystem.GridBeacon
                || b is VoxelEngine.GridSystem.GridOreDetector
                || b is VoxelEngine.GridSystem.GridSlidingDoor
                || b is VoxelEngine.GridSystem.GridSingularityHarvester
                || b is VoxelEngine.GridSystem.GridContainmentVault
                || b is VoxelEngine.GridSystem.GridLocatorBlock
                || b is VoxelEngine.GridSystem.GridSeasonMonitor
                || b is VoxelEngine.Pressure.GridAirVent
                || b is VoxelEngine.Pressure.GridExhaustScrubber
                || b is VoxelEngine.Gas.GasVent
                || b is VoxelEngine.Navigation.GridRouteRecorder || b is VoxelEngine.Navigation.GridConnectorBlock
                || b is VoxelEngine.Simulation.GridLightBlock
                || b.GetComponent<VoxelEngine.Simulation.LEDStrip>() != null;
        }
    }
}
