// Assets/Scripts/VoxelEngine/GridSystem/GridBuilder.cs
//
// GridBuilder with grid size selection when creating a new ship.
// v5.62.3-dev — Door top-face edge placement stands upright instead of lying flat.
// v5.63.0-dev — FIX: maritime variable ports now work in grid builder:
//   • Liquid/Gas/Item pipes aiming at HFO/MGO engines get color-coded variable
//     port preview (ghost ring) that follows the pipe ghost and is grid-bound.
//   • Port ghost is anchored to the engine chassis (block transform), not the
//     Rigidbody root, fixing the "port at end of rigidbody far from chassis" bug.
//   • Ghost port ring visibility 100%: preview shows BEFORE click via
//     MaritimePortPlanner, seat is detail-lattice snapped, placement commits port.
//   • GridBuilder now handles PipeFamily detection and per-engine caps with
//     user feedback.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.Cosmos;
using VoxelEngine.Items;
using VoxelEngine.Settings;
using VoxelEngine.Maritime;
using InputAction = VoxelEngine.Settings.InputAction;

namespace VoxelEngine.GridSystem
{
    public class GridBuilder : MonoBehaviour
    {
        [Header("Refs")]
        public Camera buildCamera;
        public Inventory inventory;
        public float reach = 16f;
        public const float BuildReach = 16f;

        [Header("Ghost")]
        public Color ghostColor = new Color(0.3f, 0.8f, 1f, 0.3f);

        [Header("Grid Size Selection")]
        public GridSize defaultGridSize = GridSize.Large;

        private GameObject _ghost;
        private GridBlockItem _ghostItem;
        private Material _ghostMat;
        private bool _ghostIsShapeVariant;
        private EngineWorksMeshBuilder.EngineWorksStationRig _ghostStationRig;
        private EngineWorksRig _ghostEngineRig;
        private int _ghostEngineSpecHash;
        // Which cockpit shell the preview was built with. A cockpit is one item with two
        // hulls, so the ghost has to rebuild when the wheel arms the other one.
        private int _ghostShell = -1;
        private int _ghostWindowPaneStyle = -1;
        private int _ghostWindowShape = -1;
        private GridPrecisionLatticePreview _precisionLattice;

        // ── Ghost port ring (variable service port preview) ─────────
        private Transform _ghostPortRing;
        private Renderer _ghostPortRingRenderer;
        private Material _ghostPortRingMat;
        private static bool s_portCapBlocked;
        private static string s_portCapReason;
        private static string s_portCapPipeFamily;
        private static int s_previewPortService;
        private float _portCapFeedbackAt;
        private const float PortCapFeedbackInterval = 1.2f;

        private bool _ledStretchArmed;
        private GridEntity _ledStretchGrid;
        private Vector3Int _ledStretchStart;
        private Vector3Int _ledStretchMountAxis;
        private Vector3 _ledStretchStartSurfaceOffset;
        private int _lastLedStripCost = 1;
        private GridBlockItem _ledStretchItem;
        private GameObject _ledStretchGhost;
        private Material _ledStretchGhostMat;

        private Vector3Int _rotSteps { get => PlacementOptions.RotationSteps; set => PlacementOptions.SetRotationSteps(value); }

        private readonly List<Vector3Int> _gridPatternPlan = new(PlacementOptions.MaxCells);
        private readonly List<Vector3Int> _gridPatternDesiredPlan = new(PlacementOptions.MaxCells);
        private readonly HashSet<Vector3Int> _gridPatternConnected = new();
        private readonly List<GameObject> _gridPatternGhostPool = new(PlacementOptions.MaxCells - 1);
        private readonly Dictionary<GameObject, MeshRenderer[]> _gridPatternGhostRenderers = new();
        private readonly bool[] _gridPatternCellValid = new bool[PlacementOptions.MaxCells];
        private Material _gridPatternInvalidGhostMat;
        private GridBlockItem _gridPatternGhostSourceItem;
        private GameObject _gridPatternGhostSourceObject;
        private string _gridPatternGhostSourceName;
        private bool _gridPatternActive;
        private bool _gridPatternLocked;
        private bool _gridPatternLockNeedsBuildRelease;
        private bool _gridPatternBuildWasHeld;
        private int _gridPatternNudgeIntent;
        private float _nextGridPatternNudge;
        private GridEntity _gridPatternGrid;
        private GridBlockItem _gridPatternItem;
        private PlacementPattern _gridPatternMode;
        private Vector3Int _gridPatternAnchor;
        private Vector3Int _gridPatternTarget;
        private Vector3Int _gridPatternRotationSteps;
        private VoxelEngine.UI.GridShapeVariant _gridPatternShape;
        private bool _gridPatternContextSupported;
        private string _gridPatternReason;
        private int _gridPatternPreviewCount;
        private int _gridPatternClearCount;
        private int _gridPatternDesiredCount;
        private int _gridCarriedStock;
        private int _gridWirelessStock;
        private Vector2Int _gridPatternDimensions = Vector2Int.one;
        private string _gridPatternPlaneLabel;
        private bool _gridPatternStockCapped;
        private GridBlockItem _gridStockItem;
        private float _nextGridStockRefresh;

        public static GridBuilder Instance { get; private set; }
        public bool GridPatternGestureActive => _gridPatternActive;
        public bool GridPatternBuildHeld => _gridPatternActive && GameSettings.IsHeld(InputAction.Build);
        public bool GridPatternLocked => _gridPatternActive && _gridPatternLocked;
        public bool GridPatternContextSupported => _gridPatternContextSupported;
        public string GridPatternReason => _gridPatternReason ?? string.Empty;
        public int GridPatternPreviewCount => _gridPatternPreviewCount;
        public int GridPatternClearCount => _gridPatternClearCount;
        public int GridPatternDesiredCount => _gridPatternDesiredCount;
        public int GridPatternCarriedStock => _gridCarriedStock;
        public int GridPatternWirelessStock => _gridWirelessStock;
        public int GridPatternAvailableStock => _gridCarriedStock + _gridWirelessStock;
        public Vector2Int GridPatternDimensions => _gridPatternDimensions;
        public string GridPatternPlaneLabel => _gridPatternPlaneLabel ?? string.Empty;
        public bool GridPatternStockCapped => _gridPatternStockCapped;

        public static bool HoldingGridBlock { get; private set; }
        public static string HeldBlockName { get; private set; } = "";
        public static Vector3Int RotationSteps => PlacementOptions.RotationSteps;

        /// <summary>What the local grid-block ghost shows right now - for the network mirror.</summary>
        public bool TryGetGhostState(out string itemId, out Vector3 position, out Quaternion rotation)
        {
            itemId = null; position = default; rotation = default;
            if (_ghost == null || _ghostItem == null || !_ghost.activeSelf) return false;
            itemId = _ghostItem.itemId;
            var t = _ghost.transform;
            position = t.position;
            rotation = t.rotation;
            return true;
        }

        private static bool IsShapeVariantItem(GridBlockItem item)
        {
            return item != null && item.SupportsShapeVariants;
        }

        private void OnEnable()
        {
            if (Instance == null || Instance == this) Instance = this;
            PlacementOptions.Changed += OnPlacementOptionsChanged;
        }

        private void Start()
        {
            if (buildCamera == null) buildCamera = Camera.main;
            if (inventory == null) inventory = GetComponentInParent<Inventory>();
            if (reach < BuildReach) reach = BuildReach;
        }

        private void OnDisable()
        {
            PlacementOptions.Changed -= OnPlacementOptionsChanged;
            CancelGridPattern();
            HideGhost();
            HideLedStretchGhost();
            HideGhostPortRing();
            if (Instance == this) Instance = null;
            HoldingGridBlock = false;
            HeldBlockName = string.Empty;
        }

        private void OnDestroy()
        {
            DisposeGhostProceduralRigs();
            if (_ghostPortRing != null) Destroy(_ghostPortRing.gameObject);
            for (int i = 0; i < _gridPatternGhostPool.Count; i++)
                if (_gridPatternGhostPool[i] != null) Destroy(_gridPatternGhostPool[i]);
            _gridPatternGhostPool.Clear();
            if (_gridPatternInvalidGhostMat != null) Destroy(_gridPatternInvalidGhostMat);
        }

        private void Update()
        {
            if (VoxelEngine.UI.UIState.WorldInputBlocked)
            {
                CancelGridPattern();
                HoldingGridBlock = false;
                HideGhost();
                HidePrecisionLattice();
                HideGhostPortRing();
                return;
            }
            if (inventory == null)
            {
                CancelGridPattern();
                HoldingGridBlock = false;
                HideGhost();
                HidePrecisionLattice();
                HideGhostPortRing();
                TraceGhost("no inventory reference (and none found on the rig)");
                return;
            }

            var stack = inventory.ActiveStack;
            if (stack.IsEmpty || !(stack.item is GridBlockItem gbi))
            {
                CancelGridPattern();
                HoldingGridBlock = false;
                HideGhost();
                HidePrecisionLattice();
                HideGhostPortRing();
                CancelLedStretch(false);
                TraceGhost(stack.IsEmpty || stack.item == null
                    ? "empty hand"
                    : $"'{stack.item.displayName}' is not a grid block");
                return;
            }

            if (_gridPatternActive && (_gridPatternItem != gbi
                || PlacementOptions.Pattern != _gridPatternMode
                || _rotSteps != _gridPatternRotationSteps
                || VoxelEngine.UI.GridShapeWheel.CurrentShape != _gridPatternShape
                || GameSettings.IsHeld(InputAction.BuildWheel)
                || GameSettings.IsHeld(InputAction.PlacementWheel)))
                CancelGridPattern();

            HoldingGridBlock = true;
            HeldBlockName = gbi.displayName;
            RefreshGridPatternStock(gbi, force: false);
            if (_gridPatternActive && GameSettings.WasPressed(InputAction.BuildLock))
                ToggleGridPatternLock();
            if (_gridPatternActive && _gridPatternLocked)
            {
                UpdateFrozenGridPattern(gbi);
                return;
            }
            if (!_gridPatternActive)
            {
                _gridPatternContextSupported = false;
                _gridPatternReason = PlacementOptions.Pattern == PlacementPattern.Single
                    ? string.Empty
                    : GridPatternItemRestrictionReason(gbi);
                if (PlacementOptions.Pattern != PlacementPattern.Single
                    && string.IsNullOrEmpty(_gridPatternReason))
                    _gridPatternReason = "Aim at a matching native-size grid";
            }
            if (!_gridPatternActive && !GameSettings.IsHeld(InputAction.BuildWheel)
                && !GameSettings.IsHeld(InputAction.PlacementWheel)
                && !VoxelEngine.UI.RadialWheelController.AnyOpen)
                HandleRotationInput();

            if (_ledStretchArmed && IsLedStripItem(gbi) && (GameSettings.WasPressed(InputAction.Mine) || GameSettings.WasPressed(InputAction.Pause)))
            {
                CancelLedStretch(true);
                return;
            }

            var ray = buildCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0));
            bool hasHit = TryRaycastIgnoringSelf(ray, out var hit, reach);
            // Belt placement surfaces are trigger-only so they never influence ship
            // physics or ordinary interaction. When holding a shaft/housing, include
            // that dedicated trigger raycast and let the player aim at the belt itself.
            if (MechanicalBeltNetwork.IsBeltTakeoffItem(gbi)
                && TryRaycastMechanicalBeltSurface(ray, reach, out var beltHit)
                && (!hasHit || beltHit.distance <= hit.distance + 0.015f))
            {
                hit = beltHit;
                hasHit = true;
            }
            // Tires never free-place: they snap onto a wheel hub's mount socket, and the
            // ghost is drawn at that socket so the preview is the placement (13.0.0).
            if (GridWheelMount.IsTireItem(gbi))
            {
                HandleTirePlacement(gbi, ray, hit, hasHit);
                return;
            }

            if (!hasHit)
            {
                if (_gridPatternActive && _gridPatternGrid != null && _gridPatternItem == gbi
                    && PlacementOptions.Pattern == _gridPatternMode)
                {
                    HideLedStretchGhost();
                    HidePrecisionLattice();
                    HideGhostPortRing();
                    float aimDistance = Mathf.Max(reach,
                        _gridPatternGrid.gridSize.CellSize() * PlacementOptions.MaxRun);
                    Vector3Int targetCell = AimGridCellFromRay(
                        _gridPatternGrid, ray, _gridPatternAnchor, aimDistance);
                    Quaternion patternRotation = GridPatternRotation(_gridPatternGrid);
                    UpdateGridPatternPlan(_gridPatternGrid, gbi, targetCell, patternRotation, forceStock: false);
                    if (GridPatternBuildReleased())
                    {
                        UpdateGridPatternPlan(_gridPatternGrid, gbi, targetCell, patternRotation, forceStock: true);
                        CommitGridPattern();
                    }
                    return;
                }

                if (_gridPatternActive) CancelGridPattern();
                HideGhost();
                HideLedStretchGhost();
                HidePrecisionLattice();
                HideGhostPortRing();
                _gridPatternContextSupported = false;
                _gridPatternReason = PlacementOptions.Pattern == PlacementPattern.Single
                    ? string.Empty : GridPatternItemRestrictionReason(gbi);
                if (PlacementOptions.Pattern != PlacementPattern.Single
                    && string.IsNullOrEmpty(_gridPatternReason))
                    _gridPatternReason = "Aim at a matching native-size grid";
                // Aiming past everything is normal for a moment; never finding
                // ground while placement still works is the silent-ghost
                // signature, so only the persistent version earns a trace.
                if (_ghostNoHitSince < 0f) _ghostNoHitSince = Time.unscaledTime;
                else if (!_ghostNoHitLogged && Time.unscaledTime - _ghostNoHitSince > 1f)
                {
                    _ghostNoHitLogged = true;
                    TraceGhost($"aim ray finds no surface (persistent) while holding '{gbi.displayName}'");
                }
                return;
            }
            _ghostNoHitSince = -1f;
            _ghostNoHitLogged = false;

            GridEntity targetGrid = hit.collider.GetComponentInParent<GridEntity>();
            bool gridPatternFallbackAim = _gridPatternActive && _gridPatternGrid != null
                && _gridPatternItem == gbi && PlacementOptions.Pattern == _gridPatternMode
                && targetGrid == null;
            if (gridPatternFallbackAim) targetGrid = _gridPatternGrid;
            var beltPlacementSurface = hit.collider != null
                ? hit.collider.GetComponent<MechanicalBeltPlacementSurface>()
                : null;
            bool aimingBeltTakeoff = beltPlacementSurface != null && MechanicalBeltNetwork.IsBeltTakeoffItem(gbi);
            if (_gridPatternActive && (aimingBeltTakeoff
                || targetGrid != null && (targetGrid != _gridPatternGrid || targetGrid.gridSize != gbi.gridSize)))
                CancelGridPattern();
            // Reset per-frame cap flag
            s_portCapBlocked = false;
            s_portCapReason = null;
            s_portCapPipeFamily = null;

            // ── Precision path (small blocks onto large grid) ─────
            if (!aimingBeltTakeoff
                && targetGrid != null
                && targetGrid.gridSize == GridSize.Large
                && gbi.gridSize == GridSize.Small)
            {
                if (PlacementOptions.Pattern != PlacementPattern.Single)
                {
                    _gridPatternContextSupported = false;
                    _gridPatternReason = "Precision attachments stay single";
                }
                HandlePrecisionAttachment(gbi, targetGrid, hit, ray);
                return;
            }
            HidePrecisionLattice();
            HideGhostPortRing();

            Vector3Int gridPos;
            Vector3 worldPos;
            Quaternion rotation = Quaternion.identity;

            bool blockedBySizeRule = targetGrid != null
                && targetGrid.gridSize == GridSize.Small
                && gbi.gridSize == GridSize.Large;
            if (blockedBySizeRule)
            {
                if (PlacementOptions.Pattern != PlacementPattern.Single)
                    _gridPatternReason = "Use a grid of the block's native size";
                HideGhost();
                HideGhostPortRing();
                return;
            }

            var targetedBlock = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
            bool placingTurbo = IsTurbochargerItem(gbi, out var turboTier);
            bool portSnapped = false;

            GridEntity attachGrid;
            if (aimingBeltTakeoff)
            {
                if (!beltPlacementSurface.TryGetShaftPlacement(gbi, hit.point,
                        out attachGrid, out gridPos, out worldPos, out rotation, out string beltFailure))
                {
                    HideGhost();
                    HideGhostPortRing();
                    if (GameSettings.WasPressed(InputAction.Build))
                        VoxelEngine.UI.BuildFeedbackHud.Show("Belt Take-off Blocked", beltFailure ?? "No usable shaft cell on this belt.", gbi.icon, Color.red);
                    return;
                }

                targetGrid = attachGrid;
                // This is an exact belt-axis snap: retain the authoritative pulley
                // rotation and skip ordinary neighbour / player-rotation placement.
                portSnapped = true;
            }
            else
            {
                attachGrid = (targetGrid != null && targetGrid.gridSize == gbi.gridSize)
                    ? targetGrid
                    : FindNearbyGrid(hit.point, gbi.gridSize,
                        allowPatternAssist: PlacementOptions.Pattern != PlacementPattern.Single
                            && string.IsNullOrEmpty(GridPatternItemRestrictionReason(gbi)));

                if (attachGrid != null)
                {
                    if (_gridPatternActive && attachGrid != _gridPatternGrid)
                        CancelGridPattern();
                    bool patternTarget = PlacementOptions.Pattern != PlacementPattern.Single
                        && CanUseGridCellPattern(gbi, attachGrid, false,
                            placingTurbo, aimingBeltTakeoff, out _);
                    float cs = gbi.gridSize.CellSize();
                    Vector3 probe = gridPatternFallbackAim
                        ? hit.point
                        : hit.point + hit.normal * (cs * 0.5f);
                    gridPos = attachGrid.WorldToGrid(probe);
                    if (!attachGrid.CanPlace(gridPos))
                    {
                        Vector3Int outerCell = attachGrid.WorldToGrid(hit.point + hit.normal * cs);
                        if (attachGrid.CanPlace(outerCell)) gridPos = outerCell;
                        else if (!patternTarget) { HideGhost(); HideGhostPortRing(); return; }
                        else gridPos = outerCell;
                    }
                    targetGrid = attachGrid;
                    worldPos = attachGrid.GridToWorld(gridPos);
                    rotation = attachGrid.transform.rotation;

                    if (!placingTurbo && targetedBlock != null)
                        portSnapped = TryApplyMaritimePortSnap(gbi, attachGrid, targetedBlock, hit, ref gridPos, ref worldPos, ref rotation);
                    // A Grid Window's final orientation is applied below. Defer its
                    // connection test until the complete rotated footprint is known.
                    if (!portSnapped && !IsGridWindowItem(gbi) && !attachGrid.HasNeighbor(gridPos)
                        && !patternTarget)
                    { HideGhost(); HideGhostPortRing(); return; }
                }
                else
                {
                    if (_gridPatternActive) CancelGridPattern();
                    float cs = gbi.gridSize.CellSize();
                    Vector3 planetCenter = GravityProvider.ActiveBody.transform.position;
                    Vector3 toPoint = hit.point - planetCenter;
                    float altitude = toPoint.magnitude;
                    Vector3 up = toPoint.normalized;
                    float snappedAlt = Mathf.Ceil(altitude / cs) * cs + cs * 0.5f;
                    Vector3 forward = Vector3.Cross(up, Vector3.right);
                    if (forward.sqrMagnitude < 0.001f)
                        forward = Vector3.Cross(up, Vector3.forward);
                    forward = forward.normalized;
                    Vector3 right = Vector3.Cross(forward, up).normalized;
                    Vector3 tangentOffset = hit.point - planetCenter - up * Vector3.Dot(toPoint, up);
                    float localX = Vector3.Dot(tangentOffset, right);
                    float localZ = Vector3.Dot(tangentOffset, forward);
                    localX = Mathf.Round(localX / cs) * cs;
                    localZ = Mathf.Round(localZ / cs) * cs;
                    worldPos = planetCenter + up * snappedAlt + right * localX + forward * localZ;
                    gridPos = Vector3Int.zero;
                    targetGrid = null;
                    rotation = BuildSurfacePlacementRotation(worldPos, hit.normal);
                }
            }

            if (gbi.gridSize == GridSize.Large
                && targetGrid != null
                && targetedBlock != null
                && targetedBlock.IsPrecisionAttachment
                && !portSnapped)
            {
                var precision = targetGrid.GetComponent<GridPrecisionAttachmentLayer>();
                if ((precision == null || !precision.CanPlaceStructuralBlock(gridPos))
                    && !(_gridPatternActive && targetGrid == _gridPatternGrid))
                {
                    HideGhost();
                    HideGhostPortRing();
                    if (GameSettings.WasPressed(InputAction.Build))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Needs Structural Support",
                            "Extend detail blocks to the structural block face and clear its volume",
                            gbi.icon,
                            Color.red);
                    }
                    return;
                }
            }

            // Structural blocks may not engulf a detail attachment that happens to
            // sit in the target large cell. This catches grid pipes even when the
            // player aims at a neighbouring hull block rather than directly at the pipe.
            if (gbi.gridSize == GridSize.Large && targetGrid != null && !portSnapped && !placingTurbo
                && !IsGridWindowItem(gbi))
            {
                var precision = targetGrid.PrecisionAttachments;
                bool patternCandidate = PlacementOptions.Pattern != PlacementPattern.Single
                    && CanUseGridCellPattern(gbi, targetGrid, portSnapped, placingTurbo,
                        aimingBeltTakeoff, out _);
                if (precision != null && precision.HasStructuralVolumeConflict(gridPos) && !patternCandidate)
                {
                    HideGhost();
                    HideGhostPortRing();
                    if (GameSettings.WasPressed(InputAction.Build))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Detail Volume Occupied",
                            "Remove or reroute the pipe/detail block before placing structure here",
                            gbi.icon,
                            Color.red);
                    }
                    return;
                }
            }

            if (placingTurbo)
            {
                if (!TryFindTurboAttachment(targetGrid, gridPos, turboTier, out var engine))
                {
                    if (targetGrid != null && targetedBlock != null && TrySnapTurboToEngine(gbi, targetGrid, hit, out var snappedPos, out engine))
                    {
                        gridPos = snappedPos;
                        worldPos = targetGrid.GridToWorld(gridPos);
                    }
                    else
                    {
                        HideGhost();
                        HideGhostPortRing();
                        return;
                    }
                }
                rotation = GetTurboAttachmentRotation(targetGrid, gridPos, engine);
            }
            else if (IsDoorItem(gbi) && targetGrid != null)
            {
                if (!TryAdjustDoorPlacementToEdge(gbi, targetGrid, hit, ref gridPos, ref worldPos, ref rotation))
                {
                    HideGhost();
                    HideGhostPortRing();
                    return;
                }
            }
            else if (!portSnapped)
            {
                rotation *= Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            }

            bool windowFootprintInvalid = false;
            if (targetGrid != null && (IsGridWindowItem(gbi) || IsCockpitItem(gbi)) && !portSnapped)
            {
                Quaternion localItemRotation = Quaternion.Inverse(targetGrid.transform.rotation) * rotation;
                CollectSelectedMultiCellOffsets(gbi, localItemRotation, _multiCellOffsets);

                // When placing a 2x2x2 cockpit against a narrow chassis or deck, automatically shift
                // the anchor within the 2x2x2 pocket if the raw corner cell overlaps adjacent hull blocks.
                if (IsCockpitItem(gbi) && _multiCellOffsets.Count > 0 && !targetGrid.CanPlaceOffsets(gridPos, _multiCellOffsets))
                {
                    if (TryResolveMultiCellAnchor(targetGrid, gridPos, _multiCellOffsets, out Vector3Int resolvedAnchor))
                    {
                        gridPos = resolvedAnchor;
                        worldPos = targetGrid.GridToWorld(gridPos);
                    }
                }

                bool clear = targetGrid.CanPlaceOffsets(gridPos, _multiCellOffsets);
                bool connected = targetGrid.HasNeighborForOffsets(gridPos, _multiCellOffsets);
                var precision = targetGrid.PrecisionAttachments;
                bool precisionClear = precision == null || !HasPrecisionFootprintConflict(precision, gridPos, _multiCellOffsets);
                windowFootprintInvalid = !clear || !connected || !precisionClear;
                if (windowFootprintInvalid && GameSettings.WasPressed(InputAction.Build))
                {
                    string label = IsCockpitItem(gbi) ? "Cockpit Footprint Blocked" : "Window Footprint Blocked";
                    string reason = !clear
                        ? "The block footprint overlaps an occupied structural cell"
                        : !precisionClear
                            ? "A precision detail block overlaps part of the footprint"
                            : "The block footprint must touch the existing grid";
                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        label,
                        reason,
                        gbi.icon,
                        Color.red);
                }
            }

            if (IsLedStripItem(gbi))
            {
                if (HandleLedStripStretch(gbi, targetGrid, gridPos, worldPos, rotation, hit))
                    inventory.container.Remove(gbi, Mathf.Max(1, _lastLedStripCost));
                return;
            }
            CancelLedStretch(false);

            // Ground-clearance is only a ROOT-grid operation. Once a block joins an
            // existing structural grid, its position must remain the exact lattice cell;
            // lifting it against a tall landing-gear/visual collider makes that first block
            // sit a few centimetres above every later neighbour.
            bool keepExactAttachmentPose = portSnapped || placingTurbo;
            if (targetGrid == null)
            {
                LiftPoseOutOfGround(gbi, hit, ref worldPos, rotation);
            }
            else if (!keepExactAttachmentPose)
            {
                worldPos = targetGrid.GridToWorld(gridPos);
            }

            bool placementObstructed = PlacementObstructed(gbi, targetGrid, worldPos, rotation);
            ReportObstructionBlocker(placementObstructed);
            if (placementObstructed && GameSettings.WasPressed(InputAction.Build))
            {
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    "Placement Blocked",
                    _obstructionBlocker != null
                        ? "Blocked by " + _obstructionBlocker
                        : "Blocked by a construct or yourself",
                    gbi.icon,
                    Color.red);
            }

            // If port cap blocked, tint red
            if (s_portCapBlocked)
            {
                ShowGhost(gbi, worldPos, rotation, valid: false);
                if (Time.unscaledTime - _portCapFeedbackAt >= PortCapFeedbackInterval)
                {
                    _portCapFeedbackAt = Time.unscaledTime;
                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        $"{s_portCapPipeFamily} pipe reached",
                        s_portCapReason ?? "Port already connected",
                        gbi.icon,
                        new Color(0.90f, 0.30f, 0.20f));
                }
                return;
            }

            bool placementValid = !placementObstructed && !windowFootprintInvalid;
            ShowGhost(gbi, worldPos, rotation, valid: placementValid);

            bool patternEligible = CanUseGridCellPattern(gbi, targetGrid, portSnapped,
                placingTurbo, aimingBeltTakeoff, out string patternReason);
            if (_gridPatternActive && (!patternEligible || targetGrid != _gridPatternGrid
                || _gridPatternItem != gbi || _gridPatternMode != PlacementOptions.Pattern))
                CancelGridPattern();
            _gridPatternContextSupported = PlacementOptions.Pattern != PlacementPattern.Single && patternEligible;
            _gridPatternReason = PlacementOptions.Pattern == PlacementPattern.Single || patternEligible
                ? string.Empty : patternReason;

            if (PlacementOptions.Pattern != PlacementPattern.Single && patternEligible)
            {
                if (_gridPatternActive)
                {
                    UpdateGridPatternPlan(targetGrid, gbi, gridPos, rotation, forceStock: false);
                    if (GridPatternBuildReleased())
                    {
                        UpdateGridPatternPlan(targetGrid, gbi, gridPos, rotation, forceStock: true);
                        CommitGridPattern();
                    }
                    return;
                }

                if (GameSettings.WasPressed(InputAction.Build))
                {
                    BeginGridPattern(targetGrid, gbi, gridPos);
                    UpdateGridPatternPlan(targetGrid, gbi, gridPos, rotation, forceStock: false);
                    if (!GameSettings.IsHeld(InputAction.Build))
                    {
                        UpdateGridPatternPlan(targetGrid, gbi, gridPos, rotation, forceStock: true);
                        CommitGridPattern();
                    }
                    return;
                }

                return;
            }

            if (GameSettings.WasPressed(InputAction.Build) && placementValid
                && TryPlaceBlock(gbi, targetGrid, gridPos, worldPos, rotation, keepExactAttachmentPose))
            {
                inventory.container.Remove(gbi, 1);
            }
        }

        private void OnPlacementOptionsChanged()
        {
            _nextGridStockRefresh = 0f;
            if (_gridPatternActive && PlacementOptions.Pattern != _gridPatternMode)
                CancelGridPattern();
        }

        private string GridPatternItemRestrictionReason(GridBlockItem item)
        {
            if (item == null) return "No grid block selected";
            if (GridWheelMount.IsTireItem(item)) return "Tires snap to wheel hubs";
            if (IsGridWindowItem(item)) return "Windows use a multi-cell footprint";
            if (IsCockpitItem(item)) return "Cockpits use a multi-cell footprint";
            if (IsDoorItem(item)) return "Doors use custom edge placement";
            if (IsLedStripItem(item)) return "LED strips stretch along a custom path";
            if (IsTurbochargerItem(item, out _)) return "Turbochargers use engine slots";
            if (IsPipeItem(item, out _) || GetMaritimePortSnapKind(item) != MaritimePortSnapKind.None)
                return "Ports and pipes use authored snaps";
            if (item.blockPrefab != null
                && item.blockPrefab.GetComponentInChildren<GridDockingPort>(true) != null)
                return "Docking ports use a custom snap";
            if (MechanicalBeltNetwork.IsBeltTakeoffItem(item)) return "Belt take-offs use shaft alignment";
            return string.Empty;
        }

        private bool CanUseGridCellPattern(GridBlockItem item, GridEntity grid, bool portSnapped,
            bool placingTurbo, bool aimingBeltTakeoff, out string reason)
        {
            reason = GridPatternItemRestrictionReason(item);
            if (!string.IsNullOrEmpty(reason)) return false;
            if (grid == null)
            {
                reason = "Pattern placement needs an existing grid";
                return false;
            }
            if (item == null || grid.gridSize != item.gridSize)
            {
                reason = "Precision and cross-size placement stay single";
                return false;
            }
            if (portSnapped)
            {
                reason = "Authored port snaps stay single";
                return false;
            }
            if (placingTurbo)
            {
                reason = "Turbochargers use engine slots";
                return false;
            }
            if (aimingBeltTakeoff)
            {
                reason = "Belt take-offs use shaft alignment";
                return false;
            }
            return true;
        }

        private void BeginGridPattern(GridEntity grid, GridBlockItem item, Vector3Int anchor)
        {
            if (grid == null || item == null) return;
            _gridPatternActive = true;
            _gridPatternLocked = false;
            _gridPatternLockNeedsBuildRelease = false;
            _gridPatternNudgeIntent = 0;
            _gridPatternGrid = grid;
            _gridPatternItem = item;
            _gridPatternMode = PlacementOptions.Pattern;
            _gridPatternAnchor = anchor;
            _gridPatternTarget = anchor;
            _gridPatternBuildWasHeld = GameSettings.IsHeld(InputAction.Build);
            _gridPatternRotationSteps = _rotSteps;
            _gridPatternShape = VoxelEngine.UI.GridShapeWheel.CurrentShape;
            _gridPatternContextSupported = true;
            _gridPatternReason = string.Empty;
        }

        private bool GridPatternBuildReleased()
        {
            bool buildHeld = GameSettings.IsHeld(InputAction.Build);
            bool released = _gridPatternBuildWasHeld && !buildHeld;
            _gridPatternBuildWasHeld = buildHeld;
            return released;
        }

        private void ToggleGridPatternLock()
        {
            _gridPatternLocked = !_gridPatternLocked;
            _gridPatternLockNeedsBuildRelease = _gridPatternLocked
                && GameSettings.IsHeld(InputAction.Build);
            _gridPatternBuildWasHeld = GameSettings.IsHeld(InputAction.Build);
            _gridPatternNudgeIntent = 0;

            if (_gridPatternLocked)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Grid Pattern Frozen",
                    "Arrow keys nudge the whole plan one native cell. Ctrl + Up/Down moves it vertically. Right-click to place.",
                    _gridPatternItem != null ? _gridPatternItem.icon : null,
                    VoxelEngine.UI.UITheme.AccentGold);
            }
            else
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Grid Pattern Unfrozen",
                    "Move the aim to reshape the plan, or right-click to place it.",
                    _gridPatternItem != null ? _gridPatternItem.icon : null,
                    VoxelEngine.UI.UITheme.AccentCyan);
            }
        }

        private void UpdateFrozenGridPattern(GridBlockItem item)
        {
            if (_gridPatternGrid == null || item == null || item != _gridPatternItem)
            {
                CancelGridPattern();
                HideGhost();
                return;
            }

            HideLedStretchGhost();
            HidePrecisionLattice();
            HideGhostPortRing();
            TickGridPatternNudge();
            Quaternion rotation = GridPatternRotation(_gridPatternGrid);
            UpdateGridPatternPlan(_gridPatternGrid, item, _gridPatternTarget, rotation, forceStock: false);

            if (_gridPatternLockNeedsBuildRelease)
            {
                if (!GameSettings.IsHeld(InputAction.Build))
                {
                    _gridPatternLockNeedsBuildRelease = false;
                    _gridPatternBuildWasHeld = false;
                }
                return;
            }

            if (GameSettings.WasPressed(InputAction.Build))
            {
                UpdateGridPatternPlan(_gridPatternGrid, item, _gridPatternTarget,
                    rotation, forceStock: true);
                CommitGridPattern();
            }
        }

        private void TickGridPatternNudge()
        {
            if (!_gridPatternLocked || _gridPatternGrid == null) return;
            Vector2 axis = ReadGridPatternArrowAxis();
            if (axis.sqrMagnitude < 0.01f)
            {
                _gridPatternNudgeIntent = 0;
                return;
            }

            Vector3Int offset;
            int intent;
            if (GridInput.Ctrl)
            {
                if (Mathf.Abs(axis.x) >= Mathf.Abs(axis.y)) return;
                int sign = axis.y > 0f ? 1 : -1;
                offset = Vector3Int.up * sign;
                intent = sign > 0 ? 3 : -3;
            }
            else if (Mathf.Abs(axis.x) >= Mathf.Abs(axis.y))
            {
                int sign = axis.x > 0f ? 1 : -1;
                offset = Vector3Int.right * sign;
                intent = sign > 0 ? 1 : -1;
            }
            else
            {
                int sign = axis.y > 0f ? 1 : -1;
                offset = Vector3Int.forward * sign;
                intent = sign > 0 ? 2 : -2;
            }

            bool freshPress = intent != _gridPatternNudgeIntent;
            _gridPatternNudgeIntent = intent;
            if (freshPress)
            {
                _nextGridPatternNudge = Time.unscaledTime + 0.32f;
            }
            else
            {
                if (Time.unscaledTime < _nextGridPatternNudge) return;
                _nextGridPatternNudge = Time.unscaledTime + 0.14f;
            }

            _gridPatternAnchor += offset;
            _gridPatternTarget += offset;
            PlacementFeedback.Snap(_gridPatternGrid.GridToWorld(_gridPatternAnchor), 1);
        }

        private static Vector2 ReadGridPatternArrowAxis()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null) return Vector2.zero;
            float x = (keyboard.rightArrowKey.isPressed ? 1f : 0f)
                - (keyboard.leftArrowKey.isPressed ? 1f : 0f);
            float y = (keyboard.upArrowKey.isPressed ? 1f : 0f)
                - (keyboard.downArrowKey.isPressed ? 1f : 0f);
            return new Vector2(x, y);
#else
            float x = (Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
            float y = (Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            return new Vector2(x, y);
#endif
        }

        private Quaternion GridPatternRotation(GridEntity grid)
        {
            if (grid == null) return Quaternion.identity;
            Quaternion rotation = grid.transform.rotation;
            rotation *= Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            return rotation;
        }

        private static Vector3Int AimGridCellFromRay(GridEntity grid, Ray ray,
            Vector3Int anchor, float aimDistance)
        {
            if (grid == null) return anchor;
            Vector3 anchorWorld = grid.GridToWorld(anchor);
            float anchorAlongRay = Mathf.Max(0f, Vector3.Dot(anchorWorld - ray.origin, ray.direction));
            float targetDistance = Mathf.Max(anchorAlongRay, aimDistance);
            return grid.WorldToGrid(ray.GetPoint(targetDistance));
        }

        private void RefreshGridPatternStock(GridBlockItem item, bool force)
        {
            if (item == null || inventory == null || inventory.container == null) return;
            if (PlacementOptions.Pattern == PlacementPattern.Single && !_gridPatternActive)
            {
                _gridStockItem = item;
                _gridCarriedStock = 0;
                _gridWirelessStock = 0;
                return;
            }
            if (!force && _gridStockItem == item && Time.unscaledTime < _nextGridStockRefresh) return;

            _gridStockItem = item;
            _nextGridStockRefresh = Time.unscaledTime + 0.15f;
            _gridCarriedStock = Mathf.Max(0, inventory.container.CountOf(item));
            _gridWirelessStock = 0;

            var research = VoxelEngine.Research.ResearchManager.Instance;
            if (research == null || !research.IsUnlocked("res_build_from_network")
                || string.IsNullOrEmpty(item.itemId)) return;

            var rack = GetAccessibleWirelessRack();
            if (rack != null && rack.IsOnline)
                _gridWirelessStock = Mathf.Max(0, rack.NetworkCount(item.itemId));
        }

        private VoxelEngine.Storage.ServerRack GetAccessibleWirelessRack()
        {
            if (inventory == null) return null;
            var ui = VoxelEngine.UI.GameUIController.Instance;
            var rack = ui != null
                ? ui.GetActiveWirelessRack()
                : VoxelEngine.Storage.WirelessStorageAccess.TryGetRack(
                    inventory,
                    inventory.transform.position,
                    VoxelEngine.Networking.NetworkSession.LocalPlayerId ?? string.Empty);
            return rack != null && rack.IsOnline ? rack : null;
        }

        private void UpdateGridPatternPlan(GridEntity grid, GridBlockItem item, Vector3Int target,
            Quaternion rotation, bool forceStock)
        {
            if (!_gridPatternActive || grid == null || item == null
                || grid != _gridPatternGrid || item != _gridPatternItem)
            {
                CancelGridPattern();
                return;
            }

            _gridPatternContextSupported = true;
            _gridPatternReason = string.Empty;
            _gridPatternTarget = target;
            RefreshGridPatternStock(item, forceStock);

            _gridPatternDesiredCount = GridPlacementPatternPlanner.Build(
                _gridPatternMode, _gridPatternAnchor, target, PlacementOptions.MaxCells,
                _gridPatternDesiredPlan, out _, out _);

            int available = Mathf.Max(0, _gridCarriedStock + _gridWirelessStock);
            int affordableBudget = Mathf.Clamp(available, 0, PlacementOptions.MaxCells);
            int previewBudget = Mathf.Max(1, affordableBudget);
            _gridPatternPreviewCount = GridPlacementPatternPlanner.Build(
                _gridPatternMode, _gridPatternAnchor, target, previewBudget,
                _gridPatternPlan, out _gridPatternDimensions, out _gridPatternPlaneLabel);
            _gridPatternStockCapped = _gridPatternDesiredCount > affordableBudget;

            _gridPatternConnected.Clear();
            _gridPatternClearCount = 0;
            System.Array.Clear(_gridPatternCellValid, 0, _gridPatternCellValid.Length);
            for (int i = 0; i < _gridPatternPreviewCount; i++)
            {
                Vector3Int cell = _gridPatternPlan[i];
                bool valid = available > 0 && IsGridPatternCellClear(item, grid, cell, rotation);
                _gridPatternCellValid[i] = valid;
                if (!valid) continue;
                _gridPatternClearCount++;
                _gridPatternConnected.Add(cell);
            }

            ShowGridPatternPreview(grid, item, rotation);
        }

        private bool IsGridPatternCellClear(GridBlockItem item, GridEntity grid,
            Vector3Int cell, Quaternion rotation)
        {
            if (grid == null || !grid.CanPlace(cell) || IsCellReservedByLedStrip(grid, cell)) return false;

            var precision = grid.PrecisionAttachments;
            if (grid.gridSize == GridSize.Large && precision != null
                && precision.HasStructuralVolumeConflict(cell)) return false;

            bool supported = grid.HasNeighbor(cell);
            if (!supported && precision != null)
                supported = precision.CanPlaceStructuralBlock(cell);
            if (!supported)
            {
                for (int i = 0; i < Neighbours6.Length; i++)
                {
                    if (!_gridPatternConnected.Contains(cell + Neighbours6[i])) continue;
                    supported = true;
                    break;
                }
            }
            if (!supported) return false;

            return !PlacementObstructed(item, grid, grid.GridToWorld(cell), rotation);
        }

        private bool IsGridPatternCellCommitValid(GridBlockItem item, GridEntity grid,
            Vector3Int cell, Quaternion rotation)
        {
            if (grid == null || !grid.CanPlace(cell) || IsCellReservedByLedStrip(grid, cell)) return false;
            var precision = grid.PrecisionAttachments;
            if (grid.gridSize == GridSize.Large && precision != null
                && precision.HasStructuralVolumeConflict(cell)) return false;

            bool supported = grid.HasNeighbor(cell)
                || precision != null && precision.CanPlaceStructuralBlock(cell);
            return supported && !PlacementObstructed(item, grid, grid.GridToWorld(cell), rotation);
        }

        private void ShowGridPatternPreview(GridEntity grid, GridBlockItem item, Quaternion rotation)
        {
            if (_ghost == null || grid == null || _gridPatternPreviewCount <= 0) return;
            EnsureGridPatternGhostPool(item, _gridPatternPreviewCount);
            EnsureGridPatternGhostMaterials();

            for (int i = 0; i < _gridPatternPreviewCount; i++)
            {
                GameObject preview = i == 0 ? _ghost : _gridPatternGhostPool[i - 1];
                if (preview == null) continue;
                preview.SetActive(true);
                preview.transform.SetPositionAndRotation(grid.GridToWorld(_gridPatternPlan[i]), rotation);
                ApplyGridPatternGhostMaterial(preview, _gridPatternCellValid[i]);
            }
            for (int i = Mathf.Max(0, _gridPatternPreviewCount - 1); i < _gridPatternGhostPool.Count; i++)
                if (_gridPatternGhostPool[i] != null) _gridPatternGhostPool[i].SetActive(false);
        }

        private void EnsureGridPatternGhostPool(GridBlockItem item, int previewCount)
        {
            if (_ghost == null) return;
            bool sourceChanged = _gridPatternGhostSourceItem != item
                || _gridPatternGhostSourceObject != _ghost
                || _gridPatternGhostSourceName != _ghost.name;
            if (sourceChanged)
            {
                for (int i = 0; i < _gridPatternGhostPool.Count; i++)
                    if (_gridPatternGhostPool[i] != null) Destroy(_gridPatternGhostPool[i]);
                _gridPatternGhostPool.Clear();
                _gridPatternGhostRenderers.Clear();
                _gridPatternGhostSourceItem = item;
                _gridPatternGhostSourceObject = _ghost;
                _gridPatternGhostSourceName = _ghost.name;
            }

            int needed = Mathf.Max(0, previewCount - 1);
            while (_gridPatternGhostPool.Count < needed)
            {
                bool sourceActive = _ghost.activeSelf;
                _ghost.SetActive(false);
                GameObject clone = Instantiate(_ghost);
                _ghost.SetActive(sourceActive);
                clone.name = "GridPatternGhost";
                clone.SetActive(false);
                PrepareGridPatternGhost(clone);
                _gridPatternGhostPool.Add(clone);
            }
        }

        private void PrepareGridPatternGhost(GameObject preview)
        {
            if (preview == null) return;
            foreach (var collider in preview.GetComponentsInChildren<Collider>(true))
                if (collider != null) collider.enabled = false;
            foreach (var behaviour in preview.GetComponentsInChildren<Behaviour>(true))
            {
                if (behaviour == null || behaviour is GridGhostOrientation
                    || behaviour is GridShapeVariantBlock) continue;
                behaviour.enabled = false;
            }
            foreach (var text in preview.GetComponentsInChildren<TextMesh>(true))
            {
                if (text == null) continue;
                var renderer = text.GetComponent<MeshRenderer>();
                if (renderer != null && !GridGhostOrientation.IsMarker(renderer)) renderer.enabled = false;
            }
        }

        private void EnsureGridPatternGhostMaterials()
        {
            BuildGhostMaterial();
            if (_gridPatternInvalidGhostMat == null)
            {
                _gridPatternInvalidGhostMat = VoxelEngine.Rendering.RuntimeMaterials.MakeTranslucentLit(
                    new Color(1f, 0.3f, 0.3f, 0.35f));
                _gridPatternInvalidGhostMat.name = "GridBuilder_PatternInvalidGhost";
            }
            SetGridPatternMaterialColor(_ghostMat, ghostColor);
            SetGridPatternMaterialColor(_gridPatternInvalidGhostMat, new Color(1f, 0.3f, 0.3f, 0.35f));
        }

        private static void SetGridPatternMaterialColor(Material material, Color color)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            material.color = color;
        }

        private MeshRenderer[] GetGridPatternGhostRenderers(GameObject preview)
        {
            if (preview == null) return System.Array.Empty<MeshRenderer>();
            if (_gridPatternGhostRenderers.TryGetValue(preview, out var cached)) return cached;

            var source = preview.GetComponentsInChildren<MeshRenderer>(true);
            var renderers = new List<MeshRenderer>(source.Length);
            for (int i = 0; i < source.Length; i++)
            {
                MeshRenderer renderer = source[i];
                if (renderer == null || GridGhostOrientation.IsMarker(renderer)
                    || renderer.GetComponent<TextMesh>() != null) continue;
                renderers.Add(renderer);
            }

            cached = renderers.ToArray();
            _gridPatternGhostRenderers[preview] = cached;
            return cached;
        }

        private void ApplyGridPatternGhostMaterial(GameObject preview, bool valid)
        {
            if (preview == null) return;
            Material material = valid ? _ghostMat : _gridPatternInvalidGhostMat;
            MeshRenderer[] renderers = GetGridPatternGhostRenderers(preview);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer renderer = renderers[i];
                if (renderer == null) continue;
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private void CommitGridPattern()
        {
            if (!_gridPatternActive) return;
            GridEntity grid = _gridPatternGrid;
            GridBlockItem item = _gridPatternItem;
            if (grid == null || item == null || PlacementOptions.Pattern != _gridPatternMode)
            {
                CancelGridPattern();
                HideGhost();
                return;
            }

            int requested = _gridPatternClearCount;
            if (requested <= 0)
            {
                bool noStock = _gridCarriedStock + _gridWirelessStock <= 0;
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    noStock ? "No Blocks Available" : "Placement Blocked",
                    noStock ? "Carry the block or connect to an authorized storage network"
                        : "No planned cells are clear and supported",
                    item.icon,
                    Color.red);
                CancelGridPattern();
                HideGhost();
                return;
            }

            int carriedReserved = inventory != null && inventory.container != null
                ? inventory.container.Remove(item, requested) : 0;
            int wirelessReserved = 0;
            VoxelEngine.Storage.ServerRack rack = null;
            var research = VoxelEngine.Research.ResearchManager.Instance;
            if (carriedReserved < requested && research != null
                && research.IsUnlocked("res_build_from_network") && !string.IsNullOrEmpty(item.itemId))
            {
                rack = GetAccessibleWirelessRack();
                if (rack != null)
                    wirelessReserved = rack.NetworkExtract(item.itemId, requested - carriedReserved);
            }

            int reserved = carriedReserved + wirelessReserved;
            if (reserved <= 0)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    "No Blocks Available",
                    "The carried or authorized network stock changed before release",
                    item.icon,
                    Color.red);
                CancelGridPattern();
                HideGhost();
                return;
            }

            Quaternion rotation = GridPatternRotation(grid);
            int placed = 0;
            int remainingCarried = carriedReserved;
            int remainingWireless = wirelessReserved;
            for (int i = 0; i < _gridPatternPreviewCount; i++)
            {
                if (!_gridPatternCellValid[i]) continue;
                if (remainingCarried <= 0 && remainingWireless <= 0) break;

                bool fromCarried = remainingCarried > 0;
                if (fromCarried) remainingCarried--;
                else remainingWireless--;

                Vector3Int cell = _gridPatternPlan[i];
                bool committed = IsGridPatternCellCommitValid(item, grid, cell, rotation)
                    && TryPlaceBlock(item, grid, cell, grid.GridToWorld(cell), rotation,
                        keepExactAttachmentPose: false, showFeedback: false);
                if (committed)
                {
                    placed++;
                    continue;
                }

                RefundGridPatternStock(item, 1, fromCarried, rack);
            }

            if (remainingCarried > 0) RefundGridPatternStock(item, remainingCarried, true, rack);
            if (remainingWireless > 0) RefundGridPatternStock(item, remainingWireless, false, rack);

            if (placed > 0)
                VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(item.displayName, item, placed);
            else
                VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                    "The cells changed before they could be committed", item.icon, Color.red);

            CancelGridPattern();
            HideGhost();
        }

        private void RefundGridPatternStock(GridBlockItem item, int count, bool fromCarried,
            VoxelEngine.Storage.ServerRack rack)
        {
            if (item == null || count <= 0) return;
            if (!fromCarried && rack != null)
                count = rack.NetworkInsert(item, count);
            if (count <= 0) return;

            if (inventory != null && inventory.container != null)
            {
                var leftover = inventory.container.Insert(new ItemStack(item, count));
                if (leftover == null || leftover.count <= 0) return;
                DroppedItem.Spawn(leftover, transform.position + Vector3.up * 0.6f, Vector3.up);
                return;
            }

            DroppedItem.Spawn(new ItemStack(item, count), transform.position + Vector3.up * 0.6f, Vector3.up);
        }

        private void CancelGridPattern()
        {
            _gridPatternActive = false;
            _gridPatternLocked = false;
            _gridPatternLockNeedsBuildRelease = false;
            _gridPatternBuildWasHeld = false;
            _gridPatternNudgeIntent = 0;
            _gridPatternGrid = null;
            _gridPatternItem = null;
            _gridPatternTarget = Vector3Int.zero;
            _gridPatternPreviewCount = 0;
            _gridPatternClearCount = 0;
            _gridPatternDesiredCount = 0;
            _gridPatternStockCapped = false;
            _gridPatternDimensions = Vector2Int.one;
            _gridPatternPlaneLabel = string.Empty;
            _gridPatternContextSupported = false;
            _gridPatternReason = string.Empty;
            _gridPatternConnected.Clear();
            HideGridPatternGhosts();
        }

        private void HideGridPatternGhosts()
        {
            for (int i = 0; i < _gridPatternGhostPool.Count; i++)
                if (_gridPatternGhostPool[i] != null) _gridPatternGhostPool[i].SetActive(false);
        }

        // ── Wheel tire snapping (13.0.0) ──────────────────────────────────
        private float _tireFeedbackAt;

        /// <summary>
        /// Drives the held tire's ghost onto the hub socket the player is aiming at and
        /// commits the fitting on click. Nothing here touches the lattice: a tire is an
        /// attachment on the hub, which is what lets a 5x5 carcass hang outside the cell
        /// it is driven from.
        /// </summary>
        private void HandleTirePlacement(GridBlockItem item, Ray ray, RaycastHit hit, bool hasHit)
        {
            HidePrecisionLattice();
            HideGhostPortRing();
            HideLedStretchGhost();
            CancelLedStretch(false);

            var snap = GridWheelMount.FindSnap(item, ray, hit, hasHit);
            bool pressed = GameSettings.WasPressed(InputAction.Build);

            if (snap.Hub == null)
            {
                HideGhost();
                if (pressed) ShowTireFeedback("No Hub In Range", snap.Reason ?? "Aim at a wheel hub", item, false);
                return;
            }

            ShowGhost(item, snap.Position, snap.Rotation, valid: snap.Valid);
            if (!pressed) return;

            if (!snap.Valid)
            {
                ShowTireFeedback("Cannot Fit Tire", snap.Reason ?? "Hub is not available", item, false);
                return;
            }

            if (GridWheelMount.Commit(in snap, item))
            {
                inventory.container.Remove(item, 1);
                ShowTireFeedback("Tire Fitted", $"{item.displayName} mounted on {snap.Hub.blockName}", item, true);
            }
            else
            {
                ShowTireFeedback("Cannot Fit Tire", "The hub refused this tire", item, false);
            }
        }

        private void ShowTireFeedback(string title, string message, GridBlockItem item, bool positive)
        {
            if (Time.unscaledTime - _tireFeedbackAt < 0.35f) return;
            _tireFeedbackAt = Time.unscaledTime;
            VoxelEngine.UI.BuildFeedbackHud.Show(title, message, item != null ? item.icon : null,
                positive ? new Color(0.35f, 0.85f, 0.55f) : new Color(0.90f, 0.30f, 0.20f));
        }

        private bool TryRaycastIgnoringSelf(Ray ray, out RaycastHit hit, float maxDistance)
        {
            var hits = Physics.RaycastAll(ray, maxDistance, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            Transform selfRoot = transform.root;
            for (int i = 0; i < hits.Length; i++)
            {
                var candidate = hits[i];
                if (candidate.collider == null) continue;
                if (selfRoot != null && candidate.collider.transform.IsChildOf(selfRoot)) continue;
                if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(candidate.collider, transform)) continue;
                hit = candidate;
                return true;
            }
            hit = default;
            return false;
        }

        /// <summary>
        /// Belt take-off surfaces are trigger colliders so they do not participate in
        /// vehicle physics or ordinary interactions. Query them only while a held
        /// shaft/housing needs an exact in-belt placement target.
        /// </summary>
        private bool TryRaycastMechanicalBeltSurface(Ray ray, float maxDistance, out RaycastHit hit)
        {
            var hits = Physics.RaycastAll(ray, maxDistance, ~0, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            Transform selfRoot = transform.root;
            for (int i = 0; i < hits.Length; i++)
            {
                var candidate = hits[i];
                if (candidate.collider == null) continue;
                if (selfRoot != null && candidate.collider.transform.IsChildOf(selfRoot)) continue;
                if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(candidate.collider, transform)) continue;
                if (candidate.collider.GetComponent<MechanicalBeltPlacementSurface>() == null) continue;
                hit = candidate;
                return true;
            }
            hit = default;
            return false;
        }

        // ── Ground-clearance lift ─────────────────────────────────────
        private static readonly System.Collections.Generic.Dictionary<GridBlockItem, Bounds> s_prefabLocalBounds = new();
        private static readonly Collider[] s_obstructionProbe = new Collider[16];
        /// <summary>What refused the last obstruction probe. Named on screen by the
        /// refusal HUD and once in the console, so "Placement Blocked" is never a
        /// silent verdict.</summary>
        private string _obstructionBlocker;
        /// <summary>Last blocker name already written to the console (null = clear).</summary>
        private string _reportedBlocker;

        private bool PlacementObstructed(GridBlockItem item, GridEntity grid, Vector3 worldPos, Quaternion rotation)
        {
            _obstructionBlocker = null;
            if (item == null) return false;
            Bounds local = GetPrefabLocalBounds(item);
            Vector3 center = worldPos + rotation * local.center;
            Vector3 halfExtents = local.extents * 0.88f;
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, s_obstructionProbe,
                rotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var col = s_obstructionProbe[i];
                if (col == null || !col.enabled) continue;
                if (IsPlacementObstructionIgnored(col, grid)) continue;
                _obstructionBlocker = NameOfBlocker(col);
                return true;
            }
            return false;
        }

        /// <summary>Who a grid block is NOT allowed to be built through.
        /// 17.26.1-dev: this is the same law the static builder applies - the check
        /// used to reject every collider that did not belong to the target grid,
        /// which included the raw voxel terrain, the builder's own body and every
        /// scatter prop. Aiming a grid block at natural ground therefore showed a
        /// permanently red ghost and refused the click: the very first block of a
        /// new base could never be placed. Only real structures block now.</summary>
        private bool IsPlacementObstructionIgnored(Collider col, GridEntity grid)
        {
            if (col == null || !col.enabled || col.isTrigger) return true;

            // The held ghost and the builder's own visuals live under this root.
            var selfRoot = transform.root;
            if (selfRoot != null && col.transform.IsChildOf(selfRoot)) return true;

            // The builder's own capsule never blocks the cell he is aiming at - the
            // block he is holding is usually held over his own feet on a downcast aim.
            if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(col, transform)) return true;

            // Biome scatter (trees, rocks, props) is decoration, never structure.
            if (VoxelEngine.Scattering.ScatterClear.IsScatterCollider(col)) return true;

            // Neighbours of the grid being extended are the lattice itself.
            if (grid != null && col.GetComponentInParent<GridEntity>() == grid) return true;

            // Another player is a body, not scenery (the builder's own was exempted above).
            if (col.GetComponentInParent<VoxelEngine.Player.PlayerController>() != null) return false;

            // Natural world geometry and static scenery carry no rigidbody and belong
            // to no lattice host. The pose was already seated on the surface by
            // LiftPoseOutOfGround and the lattice owns the layout, so raw terrain must
            // never read as "obstructed". Static scenery (ruins, cliffs) is scenery for
            // the same reason - it is not a construct, and a base built against it is
            // meant to be buildable.
            if (col.attachedRigidbody == null
                && col.GetComponentInParent<GridEntity>() == null
                && col.GetComponentInParent<VoxelEngine.Building.PlacedBlock>() == null
                && col.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>() == null)
                return true;

            return false;
        }

        /// <summary>One console line while a placement stays refused, naming the collider
        /// that owns the refusal. The state lives outside the ghost tracer on purpose:
        /// that tracer speaks once per ghost STATE, and a per-frame blocker line would
        /// drown the log. Cleared as soon as the verdict clears, so a later refusal
        /// reports again.</summary>
        private void ReportObstructionBlocker(bool obstructed)
        {
            if (!obstructed)
            {
                _reportedBlocker = null;
                return;
            }
            if (_reportedBlocker == _obstructionBlocker) return;
            _reportedBlocker = _obstructionBlocker;
            Debug.Log("[Grid] placement refused by " + (_obstructionBlocker ?? "an unnamed collider"));
        }

        private static string NameOfBlocker(Collider col)
        {
            if (col == null) return "unknown";
            var root = col.transform.root;
            if (root != null && root != col.transform)
                return root.name + "/" + col.name;
            return col.name;
        }

        private static void LiftPoseOutOfGround(GridBlockItem item, RaycastHit hit, ref Vector3 worldPos, Quaternion rotation)
        {
            if (item == null) return;
            Vector3 up = hit.normal.sqrMagnitude > 0.0001f
                ? hit.normal.normalized
                : GravityProvider.GetUp(hit.point);

            Bounds local = GetPrefabLocalBounds(item);
            Vector3 center = local.center;
            Vector3 ext = local.extents;
            float lowest = float.MaxValue;
            for (int xi = -1; xi <= 1; xi += 2)
            for (int yi = -1; yi <= 1; yi += 2)
            for (int zi = -1; zi <= 1; zi += 2)
            {
                Vector3 cornerWorld = worldPos + rotation * (center + new Vector3(ext.x * xi, ext.y * yi, ext.z * zi));
                float heightAlongUp = Vector3.Dot(cornerWorld - hit.point, up);
                if (heightAlongUp < lowest) lowest = heightAlongUp;
            }
            if (lowest < 0.02f) worldPos += up * (0.02f - lowest);
        }

        private readonly List<Vector3Int> _multiCellOffsets = new(8);

        private static void CollectSelectedMultiCellOffsets(GridBlockItem item, Quaternion localRotation, List<Vector3Int> offsets)
        {
            if (offsets == null) return;
            offsets.Clear();
            if (item == null) return;

            if (IsGridWindowItem(item))
            {
                if (GridWindowBlock.TryGetAdditionalFootprintOffset(
                        (int)GridWindowBlock.SelectedWindowShape, localRotation, out Vector3Int extra))
                    offsets.Add(extra);
            }
            else if (IsCockpitItem(item))
            {
                CockpitShellBuilder.AppendAdditionalFootprintOffsets(
                    CockpitShellBuilder.SelectedStyle, localRotation, offsets);
            }
            else if (item.itemId == VoxelEngine.Maritime.CustomEngineItems.ItemId)
            {
                var scale = VoxelEngine.Maritime.EngineScale.Small;
                var inv = VoxelEngine.UI.GameUIController.Instance != null ? VoxelEngine.UI.GameUIController.Instance.inventory : null;
                var held = inv != null ? inv.ActiveStack : null;
                if (held != null && held.payload is VoxelEngine.Maritime.CustomEnginePayload cep)
                    scale = cep.spec.scale;
                VoxelEngine.Maritime.GridEngineWorks.AppendFootprintOffsets(scale, localRotation, offsets);
            }
        }

        private static bool HasPrecisionFootprintConflict(
            GridPrecisionAttachmentLayer precision,
            Vector3Int anchor,
            IReadOnlyList<Vector3Int> extraOffsets)
        {
            if (precision == null) return false;
            if (precision.HasStructuralVolumeConflict(anchor)) return true;
            if (extraOffsets == null) return false;
            for (int i = 0; i < extraOffsets.Count; i++)
                if (precision.HasStructuralVolumeConflict(anchor + extraOffsets[i]))
                    return true;
            return false;
        }

        private static bool TryResolveMultiCellAnchor(
            GridEntity grid,
            Vector3Int aimedCell,
            IReadOnlyList<Vector3Int> extraOffsets,
            out Vector3Int resolvedAnchor)
        {
            resolvedAnchor = aimedCell;
            if (grid == null || extraOffsets == null) return false;

            // Every candidate anchor shift -extraOffsets[i] keeps aimedCell inside the placed 2x2x2 block!
            for (int i = 0; i < extraOffsets.Count; i++)
            {
                Vector3Int candidate = aimedCell - extraOffsets[i];
                if (!grid.CanPlaceOffsets(candidate, extraOffsets)) continue;
                if (!grid.HasNeighborForOffsets(candidate, extraOffsets)) continue;
                var precision = grid.PrecisionAttachments;
                if (precision != null && HasPrecisionFootprintConflict(precision, candidate, extraOffsets))
                    continue;
                resolvedAnchor = candidate;
                return true;
            }
            return false;
        }

        private static Bounds GetPrefabLocalBounds(GridBlockItem item)
        {
            if (item == null) return new Bounds(Vector3.zero, Vector3.one);
            var prefab = item.blockPrefab;
            if (prefab != null && prefab.GetComponent<GridWindowBlock>() != null)
            {
                return GridWindowBlock.LocalBoundsForShape(
                    (int)GridWindowBlock.SelectedWindowShape, item.gridSize.CellSize());
            }
            if (prefab != null && prefab.GetComponent<GridCockpit>() != null)
            {
                return CockpitShellBuilder.LocalBoundsForStyle(
                    CockpitShellBuilder.SelectedStyle, item.gridSize.CellSize());
            }

            if (s_prefabLocalBounds.TryGetValue(item, out var cached)) return cached;
            Bounds b;
            if (prefab != null)
            {
                var renderers = prefab.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length > 0)
                {
                    b = renderers[0].bounds;
                    for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
                    if (prefab.transform.position.sqrMagnitude > 0.0001f)
                        b.center -= prefab.transform.position;
                    s_prefabLocalBounds[item] = b;
                    return b;
                }
            }
            float half = item.gridSize.CellSize() * 0.5f;
            b = new Bounds(Vector3.zero, new Vector3(half * 2f, half * 2f, half * 2f));
            s_prefabLocalBounds[item] = b;
            return b;
        }

        // ─────────────────────────────────────────────────────────────
        //  PRECISION ATTACHMENT (including variable maritime ports)
        // ─────────────────────────────────────────────────────────────
        /// <summary>
        /// 21.6.1: seat a held fluid pipe on the nearest OPEN flange of a placed run on this
        /// grid. Pure resolve - the caller draws and commits the same pose. False when the aim
        /// is not at a run of the held pipe's own family.
        /// </summary>
        private bool TryResolvePlacedPipeSeat(GridBlockItem item, PipeFamily family, GridEntity grid,
            RaycastHit hit, out VoxelEngine.Fluids.PipeSnap.PipePose pose, out Vector3Int precisionPos,
            out Vector3Int hostStructuralPos, out Vector3Int faceAxis, out Vector3 anchorLocal)
        {
            pose = default;
            precisionPos = default;
            hostStructuralPos = default;
            faceAxis = default;
            anchorLocal = default;
            if (item == null || grid == null) return false;

            // Only a fluid pipe seats on a fluid pipe.
            if (family != PipeFamily.Liquid && family != PipeFamily.Gas) return false;
            var hitBlock = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
            if (hitBlock == null) return false;

            // What the ray hit, when it hit the run at all. A flange is 0.58 m across and sits on
            // a 1 m barrel whose collider is a hull-scale box: aiming at the flange usually hits
            // the plating BEHIND it, and requiring an aimed component treated that as "no pipe
            // here" and dropped the ghost onto the 0.5 m lattice. The registry scan below finds
            // the flange from the aim point in that case instead.
            Object aimed = family == PipeFamily.Gas
                ? (Object)hitBlock.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true)
                : (Object)hitBlock.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);

            int rollSteps = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
            if (!VoxelEngine.Fluids.PipeSnap.TryResolvePipePose(family, variant, steps, hit.point,
                    aimed, rollSteps, ~0, transform.root, out pose)) return false;
            if (pose.Mode != VoxelEngine.Fluids.PipeSnap.PipeSnapMode.PipeEnd) return false;

            float cell = GridSize.Small.CellSize();
            anchorLocal = grid.transform.InverseTransformPoint(pose.Position);
            precisionPos = new Vector3Int(
                Mathf.RoundToInt(anchorLocal.x / cell),
                Mathf.RoundToInt(anchorLocal.y / cell),
                Mathf.RoundToInt(anchorLocal.z / cell));
            hostStructuralPos = hitBlock.IsPrecisionAttachment ? hitBlock.PrecisionHostGridPos : hitBlock.GridPos;
            faceAxis = SnapMountAxis(grid, pose.AnchorNormal);
            return true;
        }

        /// <summary>
        /// Ghost and commit for a pipe seated on a placed run: one pose, one verdict. The
        /// commit is refused on the pose's own swept-clearance answer, so a green ghost is
        /// always placeable and a red one never is.
        /// </summary>
        private void HandlePlacedPipeSeat(GridBlockItem item, PipeFamily family, GridEntity grid,
            VoxelEngine.Fluids.PipeSnap.PipePose pose, Vector3Int precisionPos,
            Vector3Int hostStructuralPos, Vector3Int faceAxis, Vector3 anchorLocal)
        {
            HideGhostPortRing();
            ShowPrecisionLattice(grid, hostStructuralPos, faceAxis);

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            bool cellFree = layer == null || layer.CanPlace(precisionPos);
            bool valid = pose.Valid && cellFree;

            Vector3 worldPos = grid.transform.TransformPoint(anchorLocal);
            ShowGhost(item, worldPos, pose.Rotation, valid: valid);
#if UNITY_EDITOR
            VoxelEngine.Fluids.PipeSnap.PipeSnapDiagnostics.Report(true, true, in pose, null,
                VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                VoxelEngine.Fluids.LiquidPipeSelection.StraightLength, worldPos, pose.Rotation);
#endif

            if (!GameSettings.WasPressed(InputAction.Build)) return;
            if (!valid)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                    pose.BlockReason ?? (cellFree ? "BLOCKED - PIPE OVERLAP" : "Detail cell occupied"),
                    item.icon, Color.red);
                return;
            }

            layer ??= grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
            var block = CreatePrecisionBlock(item);
            if (block == null) return;
            Quaternion localRot = Quaternion.Inverse(grid.transform.rotation) * pose.Rotation;
            if (!layer.AddBlock(precisionPos, hostStructuralPos, block, localRot))
            {
                Destroy(block.gameObject);
                return;
            }
            block.transform.localPosition = anchorLocal;
            block.transform.localRotation = localRot;

            var pv = block.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
            if (pv != null) { pv.gridSize = GridSize.Small.CellSize(); pv.ForceRebuild(); }
            Vector3 topologyPosition = block.transform.position;
            GridLiquidNetwork.Instance?.SetDirty();
            GridGasNetwork.Instance?.SetDirty();
            VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(
                topologyPosition, GridSize.Small.CellSize() * 5.15f + 0.25f);
            inventory.container.Remove(item, 1);
            VoxelEngine.UI.BuildFeedbackHud.Show("Pipe Attached",
                family == PipeFamily.Gas ? "Gas pipe · mated to run" : "Liquid pipe · mated to run",
                item.icon, item.iconTint);
        }

        private void HandlePrecisionAttachment(GridBlockItem item, GridEntity grid, RaycastHit hit, Ray ray)
        {
            if (item == null || grid == null) return;
            if (!grid.AllowsAccess(VoxelEngine.Networking.NetworkSession.LocalPlayerId))
            {
                HideGhost();
                HideGhostPortRing();
                if (GameSettings.WasPressed(InputAction.Build))
                    VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast("Grid Build Blocked", grid.ownerId, grid.AccessShare);
                return;
            }

            // ── Variable port path for pipes on engines ─────────────
            if (IsPipeItem(item, out var family))
            {
                var hitBlock = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
                // A ray directly on a placed run is an extension request, not a request to
                // create another socket on its host. Resolve PipePose first; its own Valid,
                // EndpointDistance and AxialOverlap fields remain the commit gate.
                bool hitPlacedRun = hitBlock != null && (family == PipeFamily.Gas
                    ? hitBlock.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                    : family == PipeFamily.Liquid
                        ? hitBlock.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null
                        : false);
                if (hitPlacedRun && TryResolvePlacedPipeSeat(item, family, grid, hit,
                    out VoxelEngine.Fluids.PipeSnap.PipePose earlyPose,
                    out Vector3Int earlyCell, out Vector3Int earlyHost, out Vector3Int earlyFace,
                    out Vector3 earlyAnchor))
                {
                    HandlePlacedPipeSeat(item, family, grid, earlyPose, earlyCell, earlyHost, earlyFace, earlyAnchor);
                    return;
                }
                if (TryGetGridTankVariablePortSnap(grid, hitBlock, family, hit, false,
                        out string tankFeedback,
                        out Vector3Int tankPrecisionPos, out Vector3Int tankHostStructuralPos, out Vector3Int tankFaceAxis,
                        out Vector3 tankAnchorLocal, out Vector3 tankPortLocalPos, out Vector3 tankPortOutLocal,
                        out GridTankPortFamily tankPortFamily))
                {
                    ShowPrecisionLattice(grid, tankHostStructuralPos, tankFaceAxis);
                    Vector3 worldPos = grid.transform.TransformPoint(tankAnchorLocal);
                    Quaternion rotation = grid.transform.rotation * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                    // 21.6.0 — this ghost used to be stamped valid no matter what, and the
                    // commit was gated on the detail cell alone. The seat cell is a different
                    // half-metre cell from the pipe already on that socket, so a second pipe
                    // could be seated with its rear flange halfway down the first one while
                    // the preview read green. The verdict is now the same swept-volume rule
                    // the world path uses, memoised against the ghost pose.
                    // The socket sweep excludes this block's own colliders, so it can only answer
                    // "is the mouth free". A wheel rotation that points the run INTO the tank used
                    // to read green and place a pipe inside it. The body must leave the socket
                    // face - the same test the ground and flange seats use.
                    Vector3 socketPoint = worldPos;
                    Vector3 socketOutward = hitBlock != null
                        ? hitBlock.transform.TransformDirection(tankPortOutLocal)
                        : grid.transform.TransformDirection(tankPortOutLocal);
                    bool bodyOutboard = VoxelEngine.Fluids.PipeSnap.BodyClearsSocketPlane(family,
                        VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                        Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                            VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                            VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps),
                        worldPos, rotation, socketPoint, socketOutward);
                    bool pipeFits = PipeFitsAt(family, worldPos, rotation, hitBlock) && bodyOutboard;
                    if (!pipeFits)
                    {
                        s_portCapBlocked = true;
                        s_portCapReason = bodyOutboard
                            ? "That socket already carries a pipe, or the run would telescope into one."
                            : "That run would sit inside the block: rotate it to leave the socket";
                        s_portCapPipeFamily = family == PipeFamily.Gas ? "Gas" : "Liquid";
                    }
                    ShowGhost(item, worldPos, rotation, valid: pipeFits);
                    ShowGhostPortRingForBlockColor(hitBlock, tankPortLocalPos, tankPortOutLocal,
                        pipeFits ? GridTankVariablePorts.ColorFor(tankPortFamily) : Color.red);

                    if (GameSettings.WasPressed(InputAction.Build))
                    {
                        if (!pipeFits)
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "BLOCKED - PIPE OVERLAP", item.icon, Color.red);
                            return;
                        }
                        bool commitSnapped = TryGetGridTankVariablePortSnap(grid, hitBlock, family, hit, true,
                            out string commitFeedback,
                            out Vector3Int cPrec, out Vector3Int cHost, out Vector3Int cFace,
                            out Vector3 cAnchor, out Vector3 cPortLocal, out Vector3 cPortOut, out GridTankPortFamily cFamily);
                        if (!commitSnapped) return;
                        var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
                        if (layer == null) layer = grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
                        if (!layer.CanPlace(cPrec))
                        {
                            VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "Detail cell occupied", item.icon, Color.red);
                            return;
                        }
                        var block = CreatePrecisionBlock(item);
                        if (block == null) return;
                        GridTankVariablePorts tankPorts = hitBlock.GetComponent<GridTankVariablePorts>();
                        bool createdTankRegistry = tankPorts == null;
                        if (createdTankRegistry) tankPorts = hitBlock.gameObject.AddComponent<GridTankVariablePorts>();
                        int oldPortCount = tankPorts.CountPorts(cFamily);
                        Transform newTankPort = tankPorts.AddPort(cFamily, cPortLocal, cPortOut);
                        if (newTankPort == null)
                        {
                            if (createdTankRegistry) Destroy(tankPorts);
                            Destroy(block.gameObject);
                            return;
                        }
                        Quaternion localRot = Quaternion.Inverse(grid.transform.rotation) * rotation;
                        if (!layer.AddBlock(cPrec, cHost, block, localRot))
                        {
                            if (tankPorts.CountPorts(cFamily) > oldPortCount) tankPorts.RemovePort(newTankPort);
                            if (createdTankRegistry && !tankPorts.HasRecords) Destroy(tankPorts);
                            Destroy(block.gameObject);
                            return;
                        }
                        block.transform.localPosition = cAnchor;
                        var pv = block.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
                        if (pv != null) { pv.gridSize = GridSize.Small.CellSize(); pv.ForceRebuild(); }
                        Vector3 topologyPosition = block.transform.position;
                        GridLiquidNetwork.Instance?.SetDirty();
                        GridGasNetwork.Instance?.SetDirty();
                        VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(
                            topologyPosition, GridSize.Small.CellSize() * 5.15f + 0.25f);
                        inventory.container.Remove(item, 1);
                        VoxelEngine.UI.BuildFeedbackHud.Show("Pipe Attached", commitFeedback ?? $"{item.displayName} · {GridTankVariablePorts.LabelFor(cFamily)}", item.icon, item.iconTint);
                    }
                    return;
                }
                // A block whose gas/liquid port is full must refuse the pipe — but only when
                // the aim point is not on a fitting that is still free. The exhaust stack is
                // the case that used to be impossible: its authored tap flange matched the
                // "tank port in use" test, so nothing could ever be snapped onto it.
                if (IsMatchingTankBlockForPipe(hitBlock, family)
                    && !AimedAtFreeGasTap(hitBlock, family, hit))
                {
                    if (TryResolvePlacedPipeSeat(item, family, grid, hit,
                        out VoxelEngine.Fluids.PipeSnap.PipePose tankPose,
                        out Vector3Int tankCell, out Vector3Int tankHost, out Vector3Int tankFace,
                        out Vector3 tankAnchor))
                    {
                        HandlePlacedPipeSeat(item, family, grid, tankPose, tankCell, tankHost, tankFace, tankAnchor);
                        return;
                    }
                    HideGhost();
                    HideGhostPortRing();
                    if (GameSettings.WasPressed(InputAction.Build))
                        VoxelEngine.UI.BuildFeedbackHud.Show("Port Occupied", "That variable tank port already has a pipe", item.icon, Color.red);
                    return;
                }

                if (hitBlock is GridCustomEngine engine)
                {
                    HandleEngineVariablePortAttachment(item, family, grid, hit, engine);
                    return;
                }

                // 21.6.1 — A PLACED RUN'S OPEN FLANGE IS A SOCKET. Seat the held pipe on it
                // from the flange's own pose (entry flange on the flange, barrel along its
                // normal), or refuse. This has to happen before the standard precision path
                // below, whose `hitBlock.PrecisionGridPos + faceAxis` is the hit pipe's own
                // origin cell plus 0.5 m - the mid-barrel of a 1 m segment, which is exactly
                // where the old ghost used to end up sitting inside the run it gripped.
                if (TryResolvePlacedPipeSeat(item, family, grid, hit,
                        out VoxelEngine.Fluids.PipeSnap.PipePose seatPose,
                        out Vector3Int seatCell, out Vector3Int seatHost, out Vector3Int seatFace,
                        out Vector3 seatAnchorLocal))
                {
                    HandlePlacedPipeSeat(item, family, grid, seatPose, seatCell, seatHost, seatFace, seatAnchorLocal);
                    return;
                }
            }

            // ── Standard precision placement ────────────────────────
            Vector3Int faceAxisStd = SnapMountAxis(grid, hit.normal);
            Vector3 localNormal = ((Vector3)faceAxisStd).normalized;
            var hitBlockStd = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
            bool attachingToPrecisionBlock = hitBlockStd != null
                && hitBlockStd.Grid == grid
                && hitBlockStd.IsPrecisionAttachment;

            Vector3Int precisionPosStd;
            if (attachingToPrecisionBlock)
            {
                precisionPosStd = hitBlockStd.PrecisionGridPos + faceAxisStd;
            }
            else
            {
                float smallCellSize = GridSize.Small.CellSize();
                Vector3 localCenter = grid.transform.InverseTransformPoint(hit.point)
                    + localNormal * (smallCellSize * 0.5f);
                precisionPosStd = new Vector3Int(
                    Mathf.RoundToInt(localCenter.x / smallCellSize),
                    Mathf.RoundToInt(localCenter.y / smallCellSize),
                    Mathf.RoundToInt(localCenter.z / smallCellSize));
            }

            Vector3Int largeCell = hitBlockStd != null && hitBlockStd.Grid == grid
                ? (hitBlockStd.IsPrecisionAttachment ? hitBlockStd.PrecisionHostGridPos : hitBlockStd.GridPos)
                : grid.WorldToGrid(hit.point - hit.normal * 0.02f);
            ShowPrecisionLattice(grid, largeCell, faceAxisStd);

            var layerStd = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layerStd == null) layerStd = grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();

            Vector3 localPosition = (Vector3)precisionPosStd * GridSize.Small.CellSize();
            Vector3Int occupiedLargeCell = new(
                Mathf.RoundToInt(localPosition.x / GridSize.Large.CellSize()),
                Mathf.RoundToInt(localPosition.y / GridSize.Large.CellSize()),
                Mathf.RoundToInt(localPosition.z / GridSize.Large.CellSize()));

            bool supported = attachingToPrecisionBlock
                ? layerStd.HasNeighbor(precisionPosStd)
                : hitBlockStd != null && hitBlockStd.Grid == grid;
            bool overlapsLargeCell = attachingToPrecisionBlock
                && grid.GetBlock(occupiedLargeCell) != null;
            bool valid = supported
                && layerStd.CanPlace(precisionPosStd)
                && !overlapsLargeCell;

            Quaternion rotationStd = grid.transform.rotation
                * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            Vector3 worldPosition = grid.transform.TransformPoint(localPosition);

            // A pipe is never judged by cell occupancy alone. This path used to hand back a GREEN
            // ghost for a lattice cell that was empty but sat inside a placed run, and the click
            // committed it: the pipe's own swept body has to fit, on the same ClearanceCached call
            // the world path makes.
            bool pipeLatticeFree = true;
            bool pipeBodyInHost = false;
            if (valid && IsPipeItem(item, out PipeFamily stdPipeFamily)
                && stdPipeFamily != PipeFamily.Item)
            {
                pipeLatticeFree = PipeLatticeFitsAt(stdPipeFamily, worldPosition, rotationStd);
                // 21.6.3 - and a machine or tank is a VOLUME, not a shell. A hollow hull has
                // nothing inside it for the swept solid probe to hit, so a run dropped in a
                // tank's belly used to read clear and commit. One rule with the world ghost: no
                // part of the run may stand inside the volume of the block it is placed against
                // (`BuildSystem.PipeBodyInsideHost`).
                if (pipeLatticeFree)
                    pipeBodyInHost = VoxelEngine.Building.BuildSystem.PipeBodyInsideHost(
                        stdPipeFamily,
                        hitBlockStd != null ? hitBlockStd.transform : null,
                        worldPosition, rotationStd);
                pipeLatticeFree &= !pipeBodyInHost;
            }
            valid &= pipeLatticeFree;
#if UNITY_EDITOR
            if (IsPipeItem(item, out PipeFamily stdReportFamily) && stdReportFamily != PipeFamily.Item)
            {
                var cellPose = default(VoxelEngine.Fluids.PipeSnap.PipePose);
                VoxelEngine.Fluids.PipeSnap.PipeSnapDiagnostics.Report(true, false, in cellPose, null,
                    VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength, worldPosition, rotationStd);
            }
#endif

            if (valid) ShowGhost(item, worldPosition, rotationStd, valid: true);
            else HideGhost();

            if (!GameSettings.WasPressed(InputAction.Build)) return;
            if (!valid)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show(
                    "Precision Placement Blocked",
                    !pipeLatticeFree
                        ? pipeBodyInHost
                            ? "BLOCKED - INSIDE THE MACHINE · this run would sit in the block it is aimed at"
                            : "BLOCKED - PIPE OVERLAP · this run would cross another pipe"
                        : supported ? "That Detail lattice cell is occupied" : "Attach to a Structural face or another Detail block",
                    item.icon,
                    Color.red);
                return;
            }

            GridBlock blockStd;
            if (item.blockPrefab != null)
            {
                var instance = Instantiate(item.blockPrefab);
                blockStd = instance.GetComponent<GridBlock>();
                if (blockStd == null) blockStd = instance.AddComponent<GridBlock>();
            }
            else
            {
                blockStd = GridBlock.CreateBlock<GridBlock>("Precision Block", GridSize.Small, item.iconTint);
            }

            blockStd.blockName = item.displayName;
            blockStd.BlockMass = item.blockMass;
            blockStd.maxHP = item.blockHP;
            blockStd.SourceItem = item;
            if (IsShapeVariantItem(item))
            {
                var shapeVisual = blockStd.GetComponent<GridShapeVariantBlock>();
                if (shapeVisual == null) shapeVisual = blockStd.gameObject.AddComponent<GridShapeVariantBlock>();
                shapeVisual.Configure(VoxelEngine.UI.GridShapeWheel.CurrentShape, GridSize.Small);
            }

            Quaternion localRotation = Quaternion.Inverse(grid.transform.rotation) * rotationStd;
            if (!layerStd.AddBlock(precisionPosStd, largeCell, blockStd, localRotation))
            {
                Destroy(blockStd.gameObject);
                return;
            }

            inventory.container.Remove(item, 1);
            VoxelEngine.UI.BuildFeedbackHud.Show(
                "Precision Attached",
                $"{item.displayName} · 5×5 large-face lattice",
                item.icon,
                item.iconTint);
        }

        /// <summary>Ghost and commit for a custom engine's planned service fitting.</summary>
        private void HandleEngineVariablePortAttachment(GridBlockItem item, PipeFamily family,
            GridEntity grid, RaycastHit hit, GridCustomEngine engine)
        {
            if (TryGetGridVariablePortSnap(grid, engine, family, hit, false,
                out string feedback, out Vector3Int precisionPos, out Vector3Int hostStructuralPos,
                out Vector3Int faceAxis, out Vector3 anchorLocal, out Vector3 portLocalPos,
                out Vector3 portOutLocal, out _, out int portService))
            {
                ShowPrecisionLattice(grid, hostStructuralPos, faceAxis);
                Vector3 worldPos = grid.transform.TransformPoint(anchorLocal);
                Quaternion rotation = grid.transform.rotation * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                // The planned anchor and PipeSnap both use SocketMouth, not the raw locator.
                Vector3 socketPoint = worldPos;
                Vector3 socketOutward = engine.transform.TransformDirection(portOutLocal).normalized;
                int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                    VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                    VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
                bool bodyOutboard = VoxelEngine.Fluids.PipeSnap.BodyClearsSocketPlane(family,
                    VoxelEngine.Fluids.LiquidPipeSelection.Variant, steps,
                    worldPos, rotation, socketPoint, socketOutward);
                bool pipeFits = PipeFitsAt(family, worldPos, rotation, engine) && bodyOutboard;
                ShowGhost(item, worldPos, rotation, valid: pipeFits);
                ShowGhostPortRingForBlockColor(engine, portLocalPos, portOutLocal,
                    pipeFits ? MaritimeVariablePorts.ColorFor((PortService)portService) : Color.red);
                if (!GameSettings.WasPressed(InputAction.Build)) return;
                if (!pipeFits)
                {
                    s_portCapBlocked = true;
                    s_portCapReason = bodyOutboard
                        ? "That socket already carries a pipe, or the run would telescope into one."
                        : "That run would sit inside the engine: rotate it to leave the socket";
                    s_portCapPipeFamily = family == PipeFamily.Gas ? "Gas" : "Liquid";
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "BLOCKED - PIPE OVERLAP", item.icon, Color.red);
                    return;
                }

                bool commitSnapped = TryGetGridVariablePortSnap(grid, engine, family, hit, true,
                    out string commitFeedback, out Vector3Int cPrec, out Vector3Int cHost, out Vector3Int cFace,
                    out Vector3 cAnchor, out Vector3 cPortLocal, out Vector3 cPortOut,
                    out bool cPortIsNew, out int cPortService);
                if (!commitSnapped) return;
                var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
                if (layer == null) layer = grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
                if (!layer.CanPlace(cPrec))
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "Detail cell occupied", item.icon, Color.red);
                    return;
                }
                var block = CreatePrecisionBlock(item);
                if (block == null) return;

                MaritimeVariablePorts vports = null;
                Transform newPort = null;
                bool createdRegistry = false;
                int oldPortCount = 0;
                if (cPortIsNew)
                {
                    vports = engine.GetComponent<MaritimeVariablePorts>();
                    createdRegistry = vports == null;
                    if (createdRegistry) vports = engine.gameObject.AddComponent<MaritimeVariablePorts>();
                    oldPortCount = vports.Count((PortService)cPortService);
                    newPort = vports.AddPort((PortService)cPortService, cPortLocal, cPortOut);
                    if (newPort == null)
                    {
                        if (createdRegistry) Destroy(vports);
                        Destroy(block.gameObject);
                        return;
                    }
                }
                Quaternion localRot = Quaternion.Inverse(grid.transform.rotation) * rotation;
                if (!layer.AddBlock(cPrec, cHost, block, localRot))
                {
                    // Remove only the port this transaction added. If it created the
                    // registry too, an empty registry is rollback debris and goes with it.
                    if (vports != null && vports.Count((PortService)cPortService) > oldPortCount)
                        vports.RemovePort(newPort);
                    if (createdRegistry && vports != null && !vports.HasRecords) Destroy(vports);
                    Destroy(block.gameObject);
                    return;
                }
                block.transform.localPosition = cAnchor;
                var pv = block.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
                if (pv != null) { pv.gridSize = GridSize.Small.CellSize(); pv.ForceRebuild(); }
                Vector3 topologyPosition = block.transform.position;
                GridLiquidNetwork.Instance?.SetDirty();
                GridGasNetwork.Instance?.SetDirty();
                VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(
                    topologyPosition, GridSize.Small.CellSize() * 5.15f + 0.25f);
                inventory.container.Remove(item, 1);
#if UNITY_EDITOR
                engine.LogEnginePipeEvent("placement:" + block.GetEntityId());
#endif
                VoxelEngine.UI.BuildFeedbackHud.Show("Pipe Attached",
                    commitFeedback ?? $"{item.displayName} · {MaritimeVariablePorts.LabelFor((PortService)cPortService)}",
                    item.icon, item.iconTint);
                return;
            }

            if (s_portCapBlocked)
            {
                // An occupied socket must not hide the open end of the run already attached
                // to it. Try the real PipePose extension before showing the cap refusal.
                if (TryResolvePlacedPipeSeat(item, family, grid, hit,
                    out VoxelEngine.Fluids.PipeSnap.PipePose capPose,
                    out Vector3Int capCell, out Vector3Int capHost, out Vector3Int capFace,
                    out Vector3 capAnchor))
                {
                    HandlePlacedPipeSeat(item, family, grid, capPose, capCell, capHost, capFace, capAnchor);
                    return;
                }
                HideGhost();
                HideGhostPortRing();
                if (GameSettings.WasPressed(InputAction.Build))
                    VoxelEngine.UI.BuildFeedbackHud.Show("Port Occupied", s_portCapReason ?? feedback, item.icon, Color.red);
                return;
            }

            // A run already seated on this engine remains extendable through the normal
            // PipePose path even when no new variable service can be installed.
            if (TryResolvePlacedPipeSeat(item, family, grid, hit,
                out VoxelEngine.Fluids.PipeSnap.PipePose seatPose,
                out Vector3Int seatCell, out Vector3Int seatHost, out Vector3Int seatFace,
                out Vector3 seatAnchorLocal))
            {
                HandlePlacedPipeSeat(item, family, grid, seatPose, seatCell, seatHost, seatFace, seatAnchorLocal);
                return;
            }
            HideGhost();
            HideGhostPortRing();
        }

        private GridBlock CreatePrecisionBlock(GridBlockItem item)
        {
            GridBlock block;
            if (item.blockPrefab != null)
            {
                var instance = Instantiate(item.blockPrefab);
                block = instance.GetComponent<GridBlock>();
                if (block == null) block = instance.AddComponent<GridBlock>();
            }
            else
            {
                block = GridBlock.CreateBlock<GridBlock>("Precision Block", GridSize.Small, item.iconTint);
            }
            block.blockName = item.displayName;
            block.BlockMass = item.blockMass;
            block.maxHP = item.blockHP;
            block.SourceItem = item;

            if (IsShapeVariantItem(item))
            {
                var shapeVisual = block.GetComponent<GridShapeVariantBlock>();
                if (shapeVisual == null) shapeVisual = block.gameObject.AddComponent<GridShapeVariantBlock>();
                shapeVisual.Configure(VoxelEngine.UI.GridShapeWheel.CurrentShape, GridSize.Small);
            }
            return block;
        }

        private void ShowPrecisionLattice(GridEntity grid, Vector3Int largeCell, Vector3Int faceAxis)
        {
            if (_precisionLattice == null)
            {
                var preview = new GameObject("GridPrecisionLatticePreview");
                _precisionLattice = preview.AddComponent<GridPrecisionLatticePreview>();
            }
            _precisionLattice.Show(grid, largeCell, faceAxis);
        }

        private void HidePrecisionLattice()
        {
            if (_precisionLattice != null) _precisionLattice.Hide();
        }

        // ── Variable port helpers ──────────────────────────────────
        private bool IsPipeItem(GridBlockItem item, out PipeFamily family)
        {
            family = PipeFamily.Liquid;
            if (item == null || item.blockPrefab == null) return false;
            if (item.blockPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null) { family = PipeFamily.Liquid; return true; }
            if (item.blockPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null) { family = PipeFamily.Gas; return true; }
            if (item.blockPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null) { family = PipeFamily.Item; return true; }
            string id = (item.itemId ?? string.Empty).ToLowerInvariant();
            string displayName = (item.displayName ?? string.Empty).ToLowerInvariant();
            // Grid item IDs share the generic GItem_ prefix; require an actual pipe token
            // before normalizing separators so ordinary blocks never enter this fallback.
            if (!id.Contains("pipe") && !displayName.Contains("pipe")) return false;
            string normalizedId = id.Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty);
            string normalizedName = displayName.Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty);
            if (normalizedId.Contains("liquidpipe") || normalizedName.Contains("liquidpipe")
                || normalizedId.Contains("waterpipe") || normalizedName.Contains("waterpipe"))
            {
                family = PipeFamily.Liquid;
                return true;
            }
            if (normalizedId.Contains("gaspipe") || normalizedName.Contains("gaspipe"))
            {
                family = PipeFamily.Gas;
                return true;
            }
            if (normalizedId.Contains("itempipe") || normalizedName.Contains("itempipe"))
            {
                family = PipeFamily.Item;
                return true;
            }
            return false;
        }

        private static Vector3Int RoundHalfUp(Vector3 v) => new(
            Mathf.FloorToInt(v.x + 0.5f),
            Mathf.FloorToInt(v.y + 0.5f),
            Mathf.FloorToInt(v.z + 0.5f));

        private bool TryGetGridVariablePortSnap(GridEntity grid, GridBlock targetBlock,
            PipeFamily family, RaycastHit hit, bool commit, out string feedback,
            out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal,
            out Vector3 portLocalPos, out Vector3 portOutLocal, out bool portIsNew, out int portService)
        {
            precisionPos = default;
            hostStructuralPos = default;
            faceAxis = default;
            anchorLocal = default;
            feedback = null;
            portLocalPos = default;
            portOutLocal = default;
            portIsNew = false;
            portService = 0;

            var engine = targetBlock as GridCustomEngine;
            if (engine == null || engine.Grid != grid) return false;

            float small = GridSize.Small.CellSize();
            var plan = MaritimePortPlanner.PlanPipe(grid, engine, family, hit.point, hit.normal, small);

            if (plan.atCap)
            {
                int max = MaritimeVariablePorts.MaxFor(plan.service);
                feedback = $"{MaritimeVariablePorts.LabelFor(plan.service)} already connected (max {max})";
                s_portCapBlocked = true;
                s_portCapReason = feedback;
                s_portCapPipeFamily = family == PipeFamily.Gas ? "Gas" : family == PipeFamily.Liquid ? "Liquid" : "Item";
                s_previewPortService = (int)plan.service;
                // Provide dummy port preview so ring appears red at engine surface
                portLocalPos = plan.portLocal;
                portOutLocal = plan.outLocal;
                portService = (int)plan.service;
                hostStructuralPos = engine.GridPos;
                faceAxis = plan.faceAxis;
                return false;
            }
            if (!plan.ok) return false;

            portLocalPos = plan.portLocal;
            portOutLocal = plan.outLocal;
            portIsNew = !plan.reusesExisting;
            portService = (int)plan.service;

            precisionPos = new Vector3Int(
                Mathf.FloorToInt(plan.seatGridLocal.x / small + 0.5f),
                Mathf.FloorToInt(plan.seatGridLocal.y / small + 0.5f),
                Mathf.FloorToInt(plan.seatGridLocal.z / small + 0.5f));
            anchorLocal = plan.anchorGridLocal;
            hostStructuralPos = engine.GridPos;
            faceAxis = plan.faceAxis;

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layer != null && !layer.CanPlace(precisionPos)) return false;

            // Commit is a pure plan here. The caller creates the port only after the pipe
            // object exists, so a failed lattice placement cannot orphan a variable port.
            feedback = plan.reusesExisting
                ? $"Connected to {MaritimeVariablePorts.LabelFor(plan.service)}"
                : $"{MaritimeVariablePorts.LabelFor(plan.service)} installed";
            s_previewPortService = (int)plan.service;
            return true;
        }

        /// <summary>True when the aim point sits on the block's own gas tap flange (or on a
        /// port already installed there), which always stays connectable no matter how many
        /// runs the block carries — the player must be able to reach the fitting they aimed at.</summary>
        /// <summary>True when the aim point is a gas tap that can still take the pipe: the
        /// stack's own flange while no run hangs off it. Everything else is "occupied".</summary>
        private static bool AimedAtFreeGasTap(GridBlock block, PipeFamily family, RaycastHit hit)
        {
            if (block == null || family != PipeFamily.Gas) return false;
            if (block is not VoxelEngine.Maritime.GridExhaustPipe stack) return false;
            return !stack.IsGasRunAttached && AimedAtStackTap(stack, hit);
        }

        private static bool AimedAtStackTap(VoxelEngine.Maritime.GridExhaustPipe stack, RaycastHit hit)
        {
            if (stack == null) return false;
            float reach = GridSize.Small.CellSize() * 1.5f;
            var near = VoxelEngine.Maritime.MaritimePorts.FindNearest(stack.transform,
                VoxelEngine.Maritime.MaritimePorts.GasPrefixes, hit.point, reach);
            return near != null;
        }

        private static bool IsMatchingTankBlockForPipe(GridBlock block, PipeFamily family)
        {
            // The exhaust stack's gas tap is a tank-side endpoint like any other: without
            // it a capture line can only be built while the stack is actively venting.
            return (family == PipeFamily.Liquid && (block is GridLiquidTank || block is GridBiofarm
                                                    || block is GridFarmPlotBase || block is GridAutoTreeFarm
                                                    || block is GridH2O2Generator))
                || (family == PipeFamily.Gas && (block is GridGasTank || block is GridCryobed || block is GridBiofarm
                                                 || block is GridH2O2Generator || block is VoxelEngine.Maritime.GridExhaustPipe));
        }

        private bool TryGetGridTankVariablePortSnap(GridEntity grid, GridBlock targetBlock,
            PipeFamily pipeFamily, RaycastHit hit, bool commit, out string feedback,
            out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal, out Vector3 portLocalPos, out Vector3 portOutLocal,
            out GridTankPortFamily tankFamily)
        {
            feedback = null;
            precisionPos = default;
            hostStructuralPos = default;
            faceAxis = default;
            anchorLocal = default;
            portLocalPos = default;
            portOutLocal = default;
            tankFamily = GridTankPortFamily.Liquid;

            if (grid == null || targetBlock == null || targetBlock.Grid != grid) return false;
            if (pipeFamily == PipeFamily.Liquid)
            {
                if (targetBlock is not GridLiquidTank
                    && targetBlock is not GridBiofarm
                    && targetBlock is not GridFarmPlotBase
                    && targetBlock is not GridAutoTreeFarm
                    && targetBlock is not GridH2O2Generator) return false;
                tankFamily = GridTankPortFamily.Liquid;
            }
            else if (pipeFamily == PipeFamily.Gas)
            {
                if (targetBlock is not GridGasTank
                    && targetBlock is not GridCryobed
                    && targetBlock is not GridBiofarm
                    && targetBlock is not GridH2O2Generator
                    && targetBlock is not VoxelEngine.Maritime.GridExhaustPipe
                    && targetBlock is not VoxelEngine.Gas.GasVent) return false;
                if (targetBlock is VoxelEngine.Maritime.GridExhaustPipe stack
                    && stack.IsGasRunAttached
                    && !AimedAtStackTap(stack, hit))
                {
                    feedback = "Exhaust gas tap already connected (max 1)";
                    s_portCapBlocked = true;
                    s_portCapReason = feedback;
                    s_portCapPipeFamily = "Gas";
                    return false;
                }
                tankFamily = GridTankPortFamily.Gas;
            }
            else return false;

            float small = GridSize.Small.CellSize();
            faceAxis = SnapMountAxis(grid, hit.normal);
            if (faceAxis == Vector3Int.zero) faceAxis = Vector3Int.up;
            Vector3 outGridLocal = new Vector3(faceAxis.x, faceAxis.y, faceAxis.z).normalized;
            Vector3 outWorld = grid.transform.TransformDirection(outGridLocal).normalized;

            Vector3 rawSeatGridLocal = grid.transform.InverseTransformPoint(hit.point + outWorld * (small * 0.55f));
            precisionPos = new Vector3Int(
                Mathf.FloorToInt(rawSeatGridLocal.x / small + 0.5f),
                Mathf.FloorToInt(rawSeatGridLocal.y / small + 0.5f),
                Mathf.FloorToInt(rawSeatGridLocal.z / small + 0.5f));
            anchorLocal = (Vector3)precisionPos * small;
            hostStructuralPos = targetBlock.IsPrecisionAttachment
                ? targetBlock.PrecisionHostGridPos
                : targetBlock.GridPos;

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layer != null && !layer.CanPlace(precisionPos)) return false;

            Vector3 seatWorld = grid.transform.TransformPoint(anchorLocal);
            Vector3 portWorld = seatWorld - outWorld * (small * 0.55f + 0.02f);
            Vector3 mouthWorld = VoxelEngine.Maritime.MaritimePorts.SocketMouth(targetBlock, portWorld, outWorld);
            anchorLocal = grid.transform.InverseTransformPoint(mouthWorld);
            portLocalPos = targetBlock.transform.InverseTransformPoint(portWorld);
            portOutLocal = targetBlock.transform.InverseTransformDirection(outWorld).normalized;
            if (portOutLocal.sqrMagnitude < 0.0001f) portOutLocal = Vector3.up;

            // 21.6.0 — a port that already has a pipe flange seated on it offers nothing. It
            // is a joint, not a socket: only the placed pipe's own far open flange stays
            // available to extend the run from.
            if (VoxelEngine.Fluids.PipeSnap.IsPortMated(mouthWorld, null))
            {
                feedback = "This socket already carries a pipe";
                s_portCapBlocked = true;
                s_portCapReason = feedback;
                s_portCapPipeFamily = tankFamily == GridTankPortFamily.Gas ? "Gas" : "Liquid";
                return false;
            }

            // As with engine ports, the commit caller owns creation and rollback. Previewing
            // or a failed AddBlock never leaves a tank variable-port record behind.
            feedback = GridTankVariablePorts.LabelFor(tankFamily) + " installed";
            return true;
        }

        private void ShowGhostPortRingForBlockColor(GridBlock block, Vector3 portLocalPos, Vector3 portOutLocal, Color color)
        {
            if (block == null) return;
            Vector3 worldPos = block.transform.TransformPoint(portLocalPos);
            Vector3 outWorld = block.transform.TransformDirection(portOutLocal).normalized;
            if (outWorld.sqrMagnitude < 0.0001f) outWorld = block.transform.up;
            ShowGhostPortRing(worldPos, outWorld, color);
        }

        private void ShowGhostPortRingForBlock(GridBlock block, Vector3 portLocalPos, Vector3 portOutLocal, bool isBlocked, int service = 0)
        {
            if (block == null) return;
            Vector3 worldPos = block.transform.TransformPoint(portLocalPos);
            Vector3 outWorld = block.transform.TransformDirection(portOutLocal).normalized;
            if (outWorld.sqrMagnitude < 0.0001f) outWorld = block.transform.up;
            Color col = isBlocked
                ? new Color(0.95f, 0.25f, 0.20f)
                : MaritimeVariablePorts.ColorFor((PortService)service);
            ShowGhostPortRing(worldPos, outWorld, col);
        }

        private void ShowGhostPortRing(Vector3 worldPos, Vector3 outWorld, Color color)
        {
            if (_ghostPortRing == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                _ghostPortRingMat = new Material(sh);
                _ghostPortRingMat.name = "GridBuilder_GhostPortRing";
                if (_ghostPortRingMat.HasProperty("_BaseColor")) _ghostPortRingMat.SetColor("_BaseColor", color);
                _ghostPortRingMat.color = color;
                if (_ghostPortRingMat.HasProperty("_Metallic")) _ghostPortRingMat.SetFloat("_Metallic", 0.35f);
                if (_ghostPortRingMat.HasProperty("_Smoothness")) _ghostPortRingMat.SetFloat("_Smoothness", 0.6f);
                var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                go.name = "GridGhostPortRing";
                var col = go.GetComponent<Collider>(); if (col != null) Destroy(col);
                _ghostPortRingRenderer = go.GetComponent<Renderer>();
                _ghostPortRingRenderer.sharedMaterial = _ghostPortRingMat;
                _ghostPortRing = go.transform;
                _ghostPortRing.localScale = new Vector3(0.32f, 0.04f, 0.32f);
            }
            _ghostPortRing.gameObject.SetActive(true);
            // Place slightly outside hull so it reads as bolted, anchored to chassis (block transform), not Rigidbody root
            _ghostPortRing.position = worldPos + outWorld * 0.02f;
            Vector3 guide = Vector3.Cross(outWorld, Vector3.up);
            if (guide.sqrMagnitude < 0.0001f) guide = Vector3.Cross(outWorld, Vector3.forward);
            if (guide.sqrMagnitude < 0.0001f) guide = Vector3.right;
            _ghostPortRing.rotation = Quaternion.LookRotation(outWorld, guide) * Quaternion.Euler(90f, 0f, 0f);
            if (_ghostPortRingMat != null)
            {
                _ghostPortRingMat.color = color;
                if (_ghostPortRingMat.HasProperty("_BaseColor")) _ghostPortRingMat.SetColor("_BaseColor", color);
                if (_ghostPortRingMat.HasProperty("_EmissionColor"))
                {
                    Color em = color * 0.6f;
                    em.a = 1f;
                    _ghostPortRingMat.EnableKeyword("_EMISSION");
                    _ghostPortRingMat.SetColor("_EmissionColor", em);
                }
                _ghostPortRingRenderer.sharedMaterial = _ghostPortRingMat;
            }
        }

        private void HideGhostPortRing()
        {
            if (_ghostPortRing != null) _ghostPortRing.gameObject.SetActive(false);
        }

        // ── Remaining helpers (unchanged) ──────────────────────────
        private bool TryPlaceBlock(GridBlockItem item, GridEntity grid, Vector3Int gridPos, Vector3 worldPos,
            Quaternion rotation, bool keepExactAttachmentPose, bool showFeedback = true)
        {
            if (grid != null && !grid.AllowsAccess(VoxelEngine.Networking.NetworkSession.LocalPlayerId))
            {
                if (showFeedback)
                    VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast("Grid Build Blocked", grid.ownerId, grid.AccessShare);
                return false;
            }
            if (grid != null && item != null && item.gridSize == GridSize.Large && !keepExactAttachmentPose)
            {
                Quaternion localRotation = Quaternion.Inverse(grid.transform.rotation) * rotation;
                CollectSelectedMultiCellOffsets(item, localRotation, _multiCellOffsets);
                bool detailConflict = grid.PrecisionAttachments != null
                    && HasPrecisionFootprintConflict(grid.PrecisionAttachments, gridPos, _multiCellOffsets);
                if (detailConflict)
                {
                    if (showFeedback)
                        VoxelEngine.UI.BuildFeedbackHud.Show("Detail Volume Occupied", "Clear the pipe/detail block from the full structural footprint before placing here", item.icon, Color.red);
                    return false;
                }
            }

            if (grid != null && item != null && (IsGridWindowItem(item) || IsCockpitItem(item) || item.itemId == VoxelEngine.Maritime.CustomEngineItems.ItemId))
            {
                Quaternion localRotation = Quaternion.Inverse(grid.transform.rotation) * rotation;
                CollectSelectedMultiCellOffsets(item, localRotation, _multiCellOffsets);
                if (!grid.CanPlaceOffsets(gridPos, _multiCellOffsets)
                    || !grid.HasNeighborForOffsets(gridPos, _multiCellOffsets))
                {
                    if (showFeedback)
                    {
                        string title = IsCockpitItem(item) ? "Cockpit Footprint Blocked"
                            : item.itemId == VoxelEngine.Maritime.CustomEngineItems.ItemId ? "Engine Footprint Blocked"
                            : "Window Footprint Blocked";
                        VoxelEngine.UI.BuildFeedbackHud.Show(title,
                            "The block footprint is occupied or does not touch the grid",
                            item.icon, Color.red);
                    }
                    return false;
                }
            }

            if (grid != null && IsCellReservedByLedStrip(grid, gridPos))
            {
                if (showFeedback)
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "LED strip path reserves this cell", item != null ? item.icon : null, Color.red);
                return false;
            }

            if (IsTurbochargerItem(item, out var turboTier))
            {
                if (!TryFindTurboAttachment(grid, gridPos, turboTier, out var engine))
                    return false;
                rotation = GetTurboAttachmentRotation(grid, gridPos, engine);
            }

            bool creatingUnifiedDetailRoot = grid == null && item.gridSize == GridSize.Small;
            bool createdNewGrid = false;
            if (grid == null)
            {
                grid = GridEntity.Create(worldPos, GridSize.Large, rotation);
                grid.ownerId = VoxelEngine.Networking.NetworkSession.LocalPlayerId ?? "";
                grid.accessMode = (int)VoxelEngine.Networking.AccessShareMode.Team;
                if (grid.Body != null) grid.Body.isKinematic = true;
                createdNewGrid = true;
                gridPos = Vector3Int.zero;
            }

            GridBlock block;
            if (item.blockPrefab != null)
            {
                var go = Instantiate(item.blockPrefab);
                go.transform.rotation = rotation;
                block = go.GetComponent<GridBlock>();
                if (block == null) block = go.AddComponent<GridBlock>();
            }
            else
            {
                block = GridBlock.CreateBlock<GridBlock>("Block", item.gridSize, item.iconTint);
                block.transform.rotation = rotation;
            }

            block.blockName = item.displayName;
            block.BlockMass = item.blockMass;
            block.maxHP = item.blockHP;
            block.SourceItem = item;

            // The shell armed on the build wheel is what gets bolted down.
            if (block is GridCockpit cockpitBlock)
                CockpitShellBuilder.SetShell(cockpitBlock, CockpitShellBuilder.SelectedStyle);
            if (block is GridWindowBlock windowBlock)
            {
                windowBlock.SetWindowShape((int)GridWindowBlock.SelectedWindowShape);
                windowBlock.SetPaneStyle(GridWindowBlock.SelectedPaneStyle);
            }

            if (IsShapeVariantItem(item))
            {
                var shapeVisual = block.GetComponent<GridShapeVariantBlock>();
                if (shapeVisual == null) shapeVisual = block.gameObject.AddComponent<GridShapeVariantBlock>();
                shapeVisual.Configure(VoxelEngine.UI.GridShapeWheel.CurrentShape, item.gridSize);
            }

            // 19.0.0: Apply CustomEnginePayload from the held ItemStack BEFORE Grid.TryAddBlock
            // so multi-block footprint registration matches the engine's real EngineScale!
            if (block is VoxelEngine.Maritime.GridCustomEngine customEng)
            {
                var heldStack = inventory != null ? inventory.ActiveStack : null;
                if (heldStack != null && heldStack.payload is VoxelEngine.Maritime.CustomEnginePayload cePayload)
                    customEng.ApplyPayload(cePayload);
                else
                    customEng.ApplyPayload(new VoxelEngine.Maritime.CustomEnginePayload { spec = VoxelEngine.Maritime.EngineWorksSpec.Default });
            }

            if (creatingUnifiedDetailRoot)
            {
                var precisionLayer = grid.GetComponent<GridPrecisionAttachmentLayer>();
                if (precisionLayer == null) precisionLayer = grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
                Quaternion localRotation = Quaternion.Inverse(grid.transform.rotation) * rotation;
                if (!precisionLayer.AddBlock(Vector3Int.zero, Vector3Int.zero, block, localRotation))
                {
                    Destroy(block.gameObject);
                    Destroy(grid.gameObject);
                    return false;
                }
            }
            else
            {
                if (!grid.TryAddBlock(gridPos, block))
                {
                    Destroy(block.gameObject);
                    if (createdNewGrid) Destroy(grid.gameObject);
                    if (showFeedback)
                        VoxelEngine.UI.BuildFeedbackHud.Show(
                            "Placement Blocked",
                            "The selected block footprint is occupied",
                            item != null ? item.icon : null,
                            Color.red);
                    return false;
                }

                // Normal structural placement is always cell-centred. Only explicitly
                // port-snapped machinery/turbo attachments may retain a non-lattice root
                // pose, because their authored port offsets are authoritative.
                block.transform.position = keepExactAttachmentPose
                    ? worldPos
                    : grid.GridToWorld(gridPos);
                block.transform.rotation = rotation;
            }

            if (showFeedback) VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(item.displayName, item, 1);
            if (createdNewGrid && grid.Body != null)
                StartCoroutine(ReenableGridPhysicsNextFixed(grid));
            return true;
        }

        private System.Collections.IEnumerator ReenableGridPhysicsNextFixed(GridEntity grid)
        {
            yield return new WaitForFixedUpdate();
            if (grid != null && grid.Body != null)
                grid.Body.isKinematic = false;
        }

        private static Quaternion BuildSurfacePlacementRotation(Vector3 position, Vector3 hitNormal)
        {
            Vector3 radialUp = GravityProvider.GetUp(position);
            Vector3 preferredUp = hitNormal.sqrMagnitude > 0.0001f ? hitNormal.normalized : radialUp;
            if (Vector3.Dot(preferredUp, radialUp) < 0.35f)
                preferredUp = radialUp;
            Vector3 forward = Vector3.ProjectOnPlane(Vector3.forward, preferredUp);
            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.ProjectOnPlane(Vector3.right, preferredUp);
            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.Cross(preferredUp, Vector3.up);
            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.Cross(preferredUp, Vector3.forward);
            forward.Normalize();
            return Quaternion.LookRotation(forward, preferredUp);
        }

        private bool IsLedStripItem(GridBlockItem item)
        {
            if (item == null) return false;
            if (item.blockPrefab != null && item.blockPrefab.GetComponentInChildren<VoxelEngine.Simulation.LEDStrip>(true) != null)
                return true;
            string id = (item.itemId ?? string.Empty).ToLowerInvariant();
            string name = (item.displayName ?? string.Empty).ToLowerInvariant();
            return id.Contains("ledstrip") || id.Contains("led_strip") || name.Contains("led strip");
        }

        private bool IsDoorItem(GridBlockItem item)
        {
            if (item == null) return false;
            if (item.blockPrefab != null && item.blockPrefab.GetComponentInChildren<GridSlidingDoor>(true) != null)
                return true;
            string id = (item.itemId ?? string.Empty).ToLowerInvariant();
            string name = (item.displayName ?? string.Empty).ToLowerInvariant();
            return id.Contains("slidingdoor") || id.Contains("vaultdoor") || name.Contains("sliding door") || name.Contains("vault door");
        }

        private bool TryAdjustDoorPlacementToEdge(GridBlockItem item, GridEntity grid, RaycastHit hit, ref Vector3Int gridPos, ref Vector3 worldPos, ref Quaternion rotation)
        {
            if (item == null || grid == null) return false;
            Vector3Int mountAxis = SnapMountAxis(grid, hit.normal);
            var hostBlock = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
            bool edgeMountedFromTopOrBottom = false;
            if (Mathf.Abs(mountAxis.y) > 0 && hostBlock != null && hostBlock.Grid == grid)
            {
                int verticalSign = mountAxis.y >= 0 ? 1 : -1;
                float cellSize = grid.gridSize.CellSize();
                Vector3 localHit = grid.transform.InverseTransformPoint(hit.point)
                                 - new Vector3(hostBlock.GridPos.x, hostBlock.GridPos.y, hostBlock.GridPos.z) * cellSize;
                if (Mathf.Abs(localHit.x) >= Mathf.Abs(localHit.z))
                    mountAxis = new Vector3Int(localHit.x >= 0f ? 1 : -1, 0, 0);
                else
                    mountAxis = new Vector3Int(0, 0, localHit.z >= 0f ? 1 : -1);
                gridPos = hostBlock.GridPos + mountAxis + new Vector3Int(0, verticalSign, 0);
                worldPos = grid.GridToWorld(gridPos);
                edgeMountedFromTopOrBottom = true;
            }
            if (!grid.CanPlace(gridPos)) return false;
            if (!edgeMountedFromTopOrBottom && !grid.HasNeighbor(gridPos)) return false;
            Vector3 outward = grid.transform.TransformDirection(new Vector3(mountAxis.x, mountAxis.y, mountAxis.z));
            if (outward.sqrMagnitude < 0.0001f) outward = hit.normal;
            rotation = BuildDoorSurfaceRotation(grid, outward);
            return true;
        }

        private static Quaternion BuildDoorSurfaceRotation(GridEntity grid, Vector3 worldNormal)
        {
            if (grid == null) return Quaternion.identity;
            Vector3 normal = worldNormal.sqrMagnitude > 0.0001f ? worldNormal.normalized : grid.transform.forward;
            Vector3 up = Vector3.ProjectOnPlane(grid.transform.up, normal);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.ProjectOnPlane(grid.transform.forward, normal);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            return Quaternion.LookRotation(normal, up.normalized);
        }

        private bool HandleLedStripStretch(GridBlockItem item, GridEntity grid, Vector3Int gridPos, Vector3 worldPos, Quaternion rotation, RaycastHit hit)
        {
            if (_ledStretchArmed && (_ledStretchItem != item || _ledStretchGrid == null))
                CancelLedStretch(false);

            if (!_ledStretchArmed)
            {
                HideGhost();
                if (grid != null)
                {
                    float previewCellSize = item.gridSize.CellSize();
                    Vector3Int previewMountAxis = SnapMountAxis(grid, hit.normal);
                    Vector3 previewSurfaceOffset = ComputeSurfaceHitOffset(grid, gridPos, previewMountAxis, hit);
                    Vector3 previewDir = DefaultLedAxis(previewMountAxis);
                    Quaternion previewRotation = BuildLedSurfaceRotation(grid, previewDir, previewMountAxis);
                    float previewSurfaceOffsetY = -previewCellSize * 0.5f + Mathf.Max(0.0025f, previewCellSize * 0.004f);
                    float previewLateral = ComputeLedLateralOffset(previewDir, previewMountAxis, previewSurfaceOffset, previewCellSize, item.gridSize == GridSize.Large ? 0.18f : 0.045f);
                    ShowLedStretchGhost(grid.GridToWorld(gridPos), previewCellSize, previewRotation, item.gridSize, new Vector3(0f, previewSurfaceOffsetY, previewLateral));
                }
                else
                {
                    HideLedStretchGhost();
                }

                if (!GameSettings.WasPressed(InputAction.Build)) return false;
                if (grid == null)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("LED Strip", "Aim at an existing grid to select first corner.", item.icon, item.iconTint);
                    return false;
                }
                if (!grid.AllowsAccess(VoxelEngine.Networking.NetworkSession.LocalPlayerId))
                {
                    VoxelEngine.Networking.SharedOwnership.ShowAccessDeniedToast("Grid Build Blocked", grid.ownerId, grid.AccessShare);
                    return false;
                }

                _ledStretchArmed = true;
                _ledStretchGrid = grid;
                _ledStretchStart = gridPos;
                _ledStretchMountAxis = SnapMountAxis(grid, hit.normal);
                _ledStretchStartSurfaceOffset = ComputeSurfaceHitOffset(grid, gridPos, _ledStretchMountAxis, hit);
                _ledStretchItem = item;
                VoxelEngine.UI.BuildFeedbackHud.Show("LED Strip", "First corner set. Aim second corner and right-click.", item.icon, item.iconTint);
                return false;
            }

            if (grid != _ledStretchGrid)
            {
                HideGhost();
                HideLedStretchGhost();
                if (GameSettings.WasPressed(InputAction.Build))
                    VoxelEngine.UI.BuildFeedbackHud.Show("LED Strip", "Second corner must be on the same grid.", item.icon, Color.red);
                return false;
            }

            Vector3Int end = SnapLedEnd(_ledStretchStart, gridPos, _ledStretchMountAxis);
            Vector3Int delta = end - _ledStretchStart;
            Vector3 localDir = new Vector3(delta.x, delta.y, delta.z);
            if (localDir.sqrMagnitude < 0.0001f)
                localDir = DefaultLedAxis(_ledStretchMountAxis);
            localDir = Vector3.ProjectOnPlane(localDir, new Vector3(_ledStretchMountAxis.x, _ledStretchMountAxis.y, _ledStretchMountAxis.z));
            if (localDir.sqrMagnitude < 0.0001f)
                localDir = DefaultLedAxis(_ledStretchMountAxis);
            localDir.Normalize();

            float cs = item.gridSize.CellSize();
            float centerDistance = Vector3.Distance(_ledStretchGrid.GridToWorld(_ledStretchStart), _ledStretchGrid.GridToWorld(end));
            float length = Mathf.Max(cs, centerDistance + cs);
            Quaternion stripRotation = BuildLedSurfaceRotation(_ledStretchGrid, localDir, _ledStretchMountAxis);
            Vector3 startWorld = _ledStretchGrid.GridToWorld(_ledStretchStart);
            float surfaceOffset = -cs * 0.5f + Mathf.Max(0.0025f, cs * 0.004f);
            float lateralOffset = ComputeLedLateralOffset(localDir, _ledStretchMountAxis, _ledStretchStartSurfaceOffset, cs, item.gridSize == GridSize.Large ? 0.18f : 0.045f);
            Vector3 ledLocalOffset = new Vector3(centerDistance * 0.5f, surfaceOffset, lateralOffset);
            int cellsNeeded = LedCellsNeeded(_ledStretchStart, end);

            HideGhost();
            ShowLedStretchGhost(startWorld, length, stripRotation, item.gridSize, ledLocalOffset);

            if (!GameSettings.WasPressed(InputAction.Build)) return false;

            if (inventory == null || inventory.container == null || inventory.container.CountOf(item) < cellsNeeded)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Need More LED Strips", $"Requires {cellsNeeded} items for this length", item.icon, Color.red);
                return false;
            }
            if (!IsLedStripPathClear(_ledStretchGrid, _ledStretchStart, end))
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("LED Path Blocked", "Clear the cells along the strip path first", item.icon, Color.red);
                return false;
            }

            _lastLedStripCost = cellsNeeded;
            if (!TryPlaceLedStrip(item, _ledStretchGrid, _ledStretchStart, stripRotation, length, ledLocalOffset))
                return false;

            CancelLedStretch(false);
            return true;
        }

        private static Vector3Int SnapLedEnd(Vector3Int start, Vector3Int rawEnd, Vector3Int mountAxis)
        {
            Vector3Int d = rawEnd - start;
            int ax = mountAxis.x != 0 ? -1 : Mathf.Abs(d.x);
            int ay = mountAxis.y != 0 ? -1 : Mathf.Abs(d.y);
            int az = mountAxis.z != 0 ? -1 : Mathf.Abs(d.z);
            if (ax >= ay && ax >= az) return new Vector3Int(rawEnd.x, start.y, start.z);
            if (ay >= ax && ay >= az) return new Vector3Int(start.x, rawEnd.y, start.z);
            if (az >= ax && az >= ay) return new Vector3Int(start.x, start.y, rawEnd.z);
            Vector3 fallback = DefaultLedAxis(mountAxis);
            return start + new Vector3Int(Mathf.RoundToInt(fallback.x), Mathf.RoundToInt(fallback.y), Mathf.RoundToInt(fallback.z));
        }

        private static Vector3Int SnapMountAxis(GridEntity grid, Vector3 worldNormal)
        {
            if (grid == null || worldNormal.sqrMagnitude < 0.0001f) return Vector3Int.up;
            Vector3 local = grid.transform.InverseTransformDirection(worldNormal.normalized);
            float ax = Mathf.Abs(local.x);
            float ay = Mathf.Abs(local.y);
            float az = Mathf.Abs(local.z);
            if (ax >= ay && ax >= az) return new Vector3Int(local.x >= 0f ? 1 : -1, 0, 0);
            if (ay >= ax && ay >= az) return new Vector3Int(0, local.y >= 0f ? 1 : -1, 0);
            return new Vector3Int(0, 0, local.z >= 0f ? 1 : -1);
        }

        private static Vector3 DefaultLedAxis(Vector3Int mountAxis)
        {
            if (mountAxis.x == 0) return Vector3.right;
            if (mountAxis.z == 0) return Vector3.forward;
            return Vector3.up;
        }

        private static Quaternion BuildLedSurfaceRotation(GridEntity grid, Vector3 localDirection, Vector3Int mountAxis)
        {
            Vector3 localNormal = new Vector3(mountAxis.x, mountAxis.y, mountAxis.z);
            if (localNormal.sqrMagnitude < 0.0001f) localNormal = Vector3.up;
            if (localDirection.sqrMagnitude < 0.0001f) localDirection = DefaultLedAxis(mountAxis);
            localDirection = Vector3.ProjectOnPlane(localDirection.normalized, localNormal.normalized);
            if (localDirection.sqrMagnitude < 0.0001f) localDirection = DefaultLedAxis(mountAxis);

            Vector3 right = grid != null ? grid.transform.TransformDirection(localDirection.normalized) : localDirection.normalized;
            Vector3 up = grid != null ? grid.transform.TransformDirection(localNormal.normalized) : localNormal.normalized;
            Vector3 forward = Vector3.Cross(right, up);
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            return Quaternion.LookRotation(forward.normalized, up.normalized);
        }

        private static Vector3 ComputeSurfaceHitOffset(GridEntity grid, Vector3Int placementPos, Vector3Int mountAxis, RaycastHit hit)
        {
            if (grid == null) return Vector3.zero;
            float cs = grid.gridSize.CellSize();
            var hitBlock = hit.collider != null ? hit.collider.GetComponentInParent<GridBlock>() : null;
            Vector3Int surfaceCell = hitBlock != null && hitBlock.Grid == grid
                ? hitBlock.GridPos
                : placementPos - mountAxis;
            return grid.transform.InverseTransformPoint(hit.point) - new Vector3(surfaceCell.x, surfaceCell.y, surfaceCell.z) * cs;
        }

        private static float ComputeLedLateralOffset(Vector3 localDirection, Vector3Int mountAxis, Vector3 hitOffset, float cellSize, float stripWidth)
        {
            Vector3 normal = new Vector3(mountAxis.x, mountAxis.y, mountAxis.z).normalized;
            Vector3 lateral = Vector3.Cross(localDirection.normalized, normal);
            if (lateral.sqrMagnitude < 0.0001f) return 0f;
            float raw = Vector3.Dot(hitOffset, lateral.normalized);
            float edgeThreshold = cellSize * 0.24f;
            float edgeOffset = Mathf.Max(0f, cellSize * 0.5f - stripWidth * 0.5f - 0.006f);
            if (Mathf.Abs(raw) < edgeThreshold) return 0f;
            return Mathf.Sign(raw) * edgeOffset;
        }

        private static int LedCellsNeeded(Vector3Int start, Vector3Int end)
        {
            Vector3Int d = end - start;
            return Mathf.Max(1, Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z)) + 1);
        }

        private bool TryPlaceLedStrip(GridBlockItem item, GridEntity grid, Vector3Int startPos, Quaternion rotation, float length, Vector3 localOffset)
        {
            if (item == null || grid == null) return false;
            if (!grid.CanPlace(startPos)) return false;
            if (IsCellReservedByLedStrip(grid, startPos)) return false;

            GridBlock block;
            if (item.blockPrefab != null)
            {
                var go = Instantiate(item.blockPrefab);
                go.transform.rotation = rotation;
                block = go.GetComponent<GridBlock>();
                if (block == null) block = go.AddComponent<GridBlock>();
            }
            else
            {
                block = GridBlock.CreateBlock<GridBlock>("LED Strip", item.gridSize, item.iconTint);
                block.transform.rotation = rotation;
            }

            block.blockName = item.displayName;
            block.BlockMass = item.blockMass;
            block.maxHP = item.blockHP;
            block.SourceItem = item;
            var strip = block.GetComponentInChildren<VoxelEngine.Simulation.LEDStrip>(true);
            if (strip != null)
            {
                strip.SetStretch(length, localOffset);
                strip.wattsDraw = Mathf.Max(strip.wattsDraw, Mathf.Lerp(5f, 20f, Mathf.Clamp01(length / 10f)));
            }

            if (!grid.TryAddBlock(startPos, block))
            {
                Destroy(block.gameObject);
                VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked", "The LED strip start cell is occupied", item.icon, Color.red);
                return false;
            }
            VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(item.displayName, item, Mathf.Max(1, _lastLedStripCost));
            return true;
        }

        private bool IsLedStripPathClear(GridEntity grid, Vector3Int start, Vector3Int end)
        {
            if (grid == null) return false;
            Vector3Int d = end - start;
            int steps = Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z));
            Vector3Int step = steps <= 0 ? Vector3Int.zero : new Vector3Int(
                d.x == 0 ? 0 : d.x / Mathf.Abs(d.x),
                d.y == 0 ? 0 : d.y / Mathf.Abs(d.y),
                d.z == 0 ? 0 : d.z / Mathf.Abs(d.z));

            for (int i = 0; i <= steps; i++)
            {
                Vector3Int p = start + step * i;
                if (!grid.CanPlace(p)) return false;
                if (IsCellReservedByLedStrip(grid, p)) return false;
            }
            return true;
        }

        private bool IsCellReservedByLedStrip(GridEntity grid, Vector3Int gridPos)
        {
            if (grid == null) return false;
            float cellSize = grid.gridSize.CellSize();
            foreach (var kv in grid.Blocks)
            {
                var block = kv.Value;
                if (block == null) continue;
                var strip = block.GetComponent<VoxelEngine.Simulation.LEDStrip>();
                if (strip == null) continue;
                if (strip.CoversGridCell(gridPos, cellSize)) return true;
            }
            return false;
        }

        private enum MaritimePortSnapKind
        {
            None,
            Exhaust,
            ShaftDriven,
            Fluid
        }

        private bool IsTurbochargerItem(GridBlockItem item, out TurboTier tier)
        {
            tier = TurboTier.Small;
            if (item == null) return false;
            if (item.blockPrefab != null)
            {
                var turbo = item.blockPrefab.GetComponent<GridTurbocharger>();
                if (turbo == null) turbo = item.blockPrefab.GetComponentInChildren<GridTurbocharger>(true);
                if (turbo != null) { tier = turbo.tier; return true; }
            }
            string id = (item.itemId ?? string.Empty).ToLowerInvariant();
            string display = (item.displayName ?? string.Empty).ToLowerInvariant();
            if (!id.Contains("turbocharger") && !display.Contains("turbocharger")) return false;
            tier = id.Contains("large") || display.Contains("large") ? TurboTier.Large : TurboTier.Small;
            return true;
        }

        private MaritimePortSnapKind GetMaritimePortSnapKind(GridBlockItem item)
        {
            if (item == null || item.blockPrefab == null) return MaritimePortSnapKind.None;
            if (item.blockPrefab.GetComponentInChildren<GridExhaustPipe>(true) != null)
                return MaritimePortSnapKind.Exhaust;
            // 21.3.1: liquid and gas pipes snap their ENTRY FLANGE onto an authored tank or
            // engine port on grids too, so hull plumbing feels the same as ground plumbing
            // instead of dropping a cell short of the socket.
            if (IsPipeItem(item, out PipeFamily fluidFamily) && fluidFamily != PipeFamily.Item)
                return MaritimePortSnapKind.Fluid;
            if (item.blockPrefab.GetComponentInChildren<GridCustomEngine>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridDriveShaft>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridShaftHousing>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridRotationTransfer>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridGearbox>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridMaritimeGenerator>(true) != null
                || item.blockPrefab.GetComponentInChildren<GridPropeller>(true) != null)
                return MaritimePortSnapKind.ShaftDriven;
            return MaritimePortSnapKind.None;
        }

        /// <summary>
        /// Aligns a held shaft/gearbox/generator/propeller by mating its own
        /// mechanical port directly to the clicked target port. Root placement is
        /// derived from both port offsets, so visual shafts form one clean centreline
        /// instead of sitting a cell-length outside an engine or raised above it.
        /// </summary>
        private bool TryApplyMechanicalPortSnap(GridBlockItem item, GridEntity grid, GridBlock hitBlock, RaycastHit hit,
            ref Vector3Int gridPos, ref Vector3 worldPos, ref Quaternion rotation)
        {
            if (!MaritimeMechanicalPorts.TryFindNearestPort(hitBlock, hit.point, out var targetPort)) return false;
            if (!MaritimeMechanicalPorts.TryGetPlacementPort(item, targetPort.Role,
                    out Vector3 placedPortLocalPosition, out Vector3 placedPortLocalOutward, out _))
                return false;

            Vector3 desiredPlacedOutward = -targetPort.WorldOutward;
            rotation = MaritimeMechanicalPorts.BuildAttachmentRotation(
                placedPortLocalOutward,
                desiredPlacedOutward,
                grid.transform.up);

            // A mechanical mate fixes the port direction, not the machine's roll.
            // Let every existing build-rotation gesture twist the snapped block around
            // the shared shaft axis so a gearbox/engine can be turned right-side-up
            // without breaking the port-to-port seal.
            int twistSteps = (_rotSteps.x + _rotSteps.y + _rotSteps.z) & 3;
            if (twistSteps != 0)
                rotation = Quaternion.AngleAxis(twistSteps * 90f, desiredPlacedOutward) * rotation;
            worldPos = targetPort.WorldPosition - rotation * placedPortLocalPosition;

            Vector3Int outwardAxis = MaritimeMechanicalPorts.SnapToCardinalAxis(
                grid.transform.InverseTransformDirection(targetPort.WorldOutward));
            Vector3Int snappedCell = grid.WorldToGrid(worldPos);
            if (snappedCell == hitBlock.GridPos && outwardAxis != Vector3Int.zero)
                snappedCell = hitBlock.GridPos + outwardAxis;
            if (!grid.CanPlace(snappedCell))
            {
                if (outwardAxis == Vector3Int.zero) return false;
                snappedCell = hitBlock.GridPos + outwardAxis;
                if (!grid.CanPlace(snappedCell)) return false;
            }

            gridPos = snappedCell;
            return true;
        }

        private bool TryApplyMaritimePortSnap(GridBlockItem item, GridEntity grid, GridBlock hitBlock, RaycastHit hit,
            ref Vector3Int gridPos, ref Vector3 worldPos, ref Quaternion rotation)
        {
            if (item == null || grid == null || hitBlock == null) return false;
            MaritimePortSnapKind kind = GetMaritimePortSnapKind(item);
            if (kind == MaritimePortSnapKind.None) return false;

            if (kind == MaritimePortSnapKind.ShaftDriven)
                return TryApplyMechanicalPortSnap(item, grid, hitBlock, hit, ref gridPos, ref worldPos, ref rotation);

            if (kind == MaritimePortSnapKind.Fluid)
                return TryApplyFluidPortSnap(item, grid, hitBlock, hit, ref gridPos, ref worldPos, ref rotation);

            // Exhaust pipes retain their existing single-port snap path.
            if (!TryFindNearestNamedPort(hitBlock.transform, MaritimePorts.ExhaustOutputPrefixes, hit.point, out var port))
            {
                var gasPipe = hitBlock.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
                if (gasPipe == null) gasPipe = hitBlock.GetComponentInParent<VoxelEngine.Gas.GasPipe>();
                if (gasPipe == null) return false;
                port = gasPipe.transform;
            }

            float cs = grid.gridSize.CellSize();
            Vector3 fallbackAxisWorld = hitBlock.transform.TransformDirection(
                (Vector3)SnapToCardinalAxis(hitBlock.transform.InverseTransformPoint(port.position)));
            Vector3 outWorld = MaritimePorts.PortOutwardWorld(port, fallbackAxisWorld);
            Vector3 gridLocalPort = grid.transform.InverseTransformPoint(port.position);
            Vector3 outGridLocal = grid.transform.InverseTransformDirection(outWorld);
            Vector3Int outAxis = SnapToCardinalAxis(outGridLocal);
            Vector3Int snappedCell = RoundHalfUp((gridLocalPort + (Vector3)outAxis * (cs * 0.55f)) / cs);
            if (outAxis != Vector3Int.zero && snappedCell == hitBlock.GridPos)
                snappedCell = hitBlock.GridPos + outAxis;
            if (!grid.CanPlace(snappedCell)) return false;

            gridPos = snappedCell;
            worldPos = port.position;
            Vector3 upAxis = Mathf.Abs(Vector3.Dot(outWorld, grid.transform.up)) > 0.95f
                ? grid.transform.forward
                : grid.transform.up;
            rotation = Quaternion.LookRotation(outWorld, upAxis.normalized);
            return true;
        }

        /// <summary>
        /// Puts a held liquid or gas pipe's entry flange dead on the nearest authored
        /// <c>Port_LiquidIO_*</c> / <c>Port_GasIO_*</c> socket of the block under the cursor,
        /// with the barrel running straight out along that socket's own outward normal and the
        /// block one cell further out. Ghost and commit share this pose, so the preview is the
        /// pose that drops.
        /// </summary>
        private bool TryApplyFluidPortSnap(GridBlockItem item, GridEntity grid, GridBlock hitBlock, RaycastHit hit,
            ref Vector3Int gridPos, ref Vector3 worldPos, ref Quaternion rotation)
        {
            if (item == null || grid == null || hitBlock == null) return false;
            if (!IsPipeItem(item, out PipeFamily family) || family == PipeFamily.Item) return false;

            string[] prefixes = family == PipeFamily.Gas
                ? MaritimePorts.GasPrefixes
                : MaritimePorts.LiquidPrefixes;

            if (!TryFindNearestNamedPort(hitBlock.transform, prefixes, hit.point, out Transform port))
                return false;

            float cs = grid.gridSize.CellSize();
            Vector3 fallbackAxisWorld = hitBlock.transform.TransformDirection(
                (Vector3)SnapToCardinalAxis(hitBlock.transform.InverseTransformPoint(port.position)));
            Vector3 outWorld = MaritimePorts.PortOutwardWorld(port, fallbackAxisWorld);
            if (outWorld.sqrMagnitude < 1e-6f) return false;
            // 21.4.1: a socket normal must point AWAY from the block that owns it. An authored
            // facing that came out inverted used to lay the whole run back through the tank
            // wall; the direction is taken from the host's own geometry before it is used.
            if (hitBlock is not GridCustomEngine
                && Vector3.Dot(outWorld, port.position - hitBlock.transform.position) < 0f)
                outWorld = -outWorld;

            Vector3 gridLocalPort = grid.transform.InverseTransformPoint(port.position);
            Vector3Int outAxis = SnapToCardinalAxis(grid.transform.InverseTransformDirection(outWorld));
            if (outAxis == Vector3Int.zero) return false;

            Vector3Int snappedCell = RoundHalfUp((gridLocalPort + (Vector3)outAxis * (cs * 0.55f)) / cs);
            if (snappedCell == hitBlock.GridPos) snappedCell = hitBlock.GridPos + outAxis;
            if (!grid.CanPlace(snappedCell)) return false;

            Vector3 upAxis = Mathf.Abs(Vector3.Dot(outWorld, grid.transform.up)) > 0.95f
                ? grid.transform.forward
                : grid.transform.up;
            Quaternion seatRotation = Quaternion.LookRotation(outWorld, upAxis.normalized);

            // 21.4.1: the same solid clearance the world path uses. The seated flange plate is
            // skipped because that face IS the seat; everything behind it - barrel, elbows,
            // gauge housing - has to fit in the space it is about to occupy.
            if (!PipeFitsAt(family, port.position, seatRotation, hitBlock)) return false;

            gridPos = snappedCell;
            worldPos = port.position;
            rotation = seatRotation;
            return true;
        }

        /// <summary>
        /// True when the held pipe's own swept volume fits where the socket pose puts it.
        /// Shared by the grid socket snap and the variable-port plan so a hull pipe and a
        /// world pipe are judged by one rule.
        /// </summary>
        private static bool PipeFitsAt(PipeFamily family, Vector3 position, Quaternion rotation, GridBlock host)
        {
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = VoxelEngine.Fluids.LiquidPipeSelection.StraightLength;
            // Cached against the pose: a held ghost re-asks this every frame, and the answer
            // cannot change until the pose, the shape or the pipe count does.
            return VoxelEngine.Fluids.PipeSnap.ClearanceCached(family, variant, steps, position, rotation,
                ~0, host != null ? host.transform : null, true);
        }

        /// <summary>
        /// The swept clearance of a LATTICE pose, for a held pipe that did not seat on a flange.
        /// selfRoot is null on purpose: the previous form passed the hit block, which skipped the
        /// very run the new pipe was about to be dropped into.
        /// </summary>
        private static bool PipeLatticeFitsAt(PipeFamily family, Vector3 position, Quaternion rotation)
        {
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = VoxelEngine.Fluids.LiquidPipeSelection.StraightLength;
            return VoxelEngine.Fluids.PipeSnap.ClearanceCached(family, variant, steps, position, rotation,
                ~0, null, false, null);
        }

        private bool TryFindNearestNamedPort(Transform root, string[] names, Vector3 hitPoint, out Transform port)
        {
            port = null;
            if (root == null || names == null || names.Length == 0) return false;
            float best = float.MaxValue;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                string childName = child.name;
                for (int i = 0; i < names.Length; i++)
                {
                    if (!childName.StartsWith(names[i], System.StringComparison.Ordinal)) continue;
                    float d = (child.position - hitPoint).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        port = child;
                    }
                    break;
                }
            }
            return port != null;
        }

        private static Vector3Int SnapToCardinalAxis(Vector3 localOffset)
        {
            if (localOffset.sqrMagnitude < 0.0001f) return Vector3Int.zero;
            float ax = Mathf.Abs(localOffset.x);
            float ay = Mathf.Abs(localOffset.y);
            float az = Mathf.Abs(localOffset.z);
            if (ax >= ay && ax >= az) return localOffset.x >= 0f ? Vector3Int.right : Vector3Int.left;
            if (ay >= ax && ay >= az) return localOffset.y >= 0f ? Vector3Int.up : Vector3Int.down;
            return localOffset.z >= 0f ? new Vector3Int(0, 0, 1) : new Vector3Int(0, 0, -1);
        }

        private bool TryFindTurboAttachment(GridEntity grid, Vector3Int gridPos,
            TurboTier turboTier, out GridCustomEngine engine)
        {
            engine = null;
            if (grid == null || !grid.CanPlace(gridPos)) return false;
            foreach (var off in Neighbours6)
            {
                if (grid.GetBlock(gridPos + off) is GridCustomEngine candidate)
                { engine = candidate; return true; }
            }
            return false;
        }

        private bool TrySnapTurboToEngine(GridBlockItem item, GridEntity grid, RaycastHit hit,
            out Vector3Int turboGridPos, out GridCustomEngine engine)
        {
            turboGridPos = default;
            engine = null;
            if (item == null || grid == null || hit.collider == null) return false;
            if (!IsTurbochargerItem(item, out _)) return false;
            var hitBlock = hit.collider.GetComponentInParent<GridBlock>();
            if (hitBlock is not GridCustomEngine targetEngine || targetEngine.Grid != grid) return false;
            foreach (var off in Neighbours6)
            {
                var slotPos = targetEngine.GridPos + off;
                if (grid.CanPlace(slotPos)) { turboGridPos = slotPos; engine = targetEngine; return true; }
            }
            return false;
        }

        private static readonly Vector3Int[] Neighbours6 =
        {
            new Vector3Int( 1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int( 0, 1, 0), new Vector3Int( 0,-1, 0),
            new Vector3Int( 0, 0, 1), new Vector3Int( 0, 0,-1),
        };

        private Quaternion GetTurboAttachmentRotation(GridEntity grid, Vector3Int turboGridPos,
            GridCustomEngine engine)
        {
            if (grid == null || engine == null) return Quaternion.identity;
            Vector3 engineWorld = grid.GridToWorld(engine.GridPos);
            Vector3 turboWorld = grid.GridToWorld(turboGridPos);
            Vector3 outward = turboWorld - engineWorld;
            if (outward.sqrMagnitude < 0.0001f)
                outward = grid.transform.TransformDirection(new Vector3(
                    turboGridPos.x - engine.GridPos.x, turboGridPos.y - engine.GridPos.y, turboGridPos.z - engine.GridPos.z));
            outward = outward.sqrMagnitude > 0.0001f ? outward.normalized : grid.transform.up;
            Vector3 forward = Vector3.ProjectOnPlane(engine.transform.forward, outward);
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.ProjectOnPlane(grid.transform.forward, outward);
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.Cross(outward, grid.transform.right);
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            return Quaternion.LookRotation(forward, outward);
        }

        private void HandleRotationInput()
        {
            float scroll = GridInput.Scroll;
            bool ctrl  = GridInput.Ctrl;
            bool shift = GridInput.Shift;
            if (Mathf.Abs(scroll) < 0.01f) return;
            if (!ctrl && !shift) return;
            int dir = scroll > 0 ? 1 : -1;
            if (ctrl && shift)      PlacementOptions.Rotate(2, dir);
            else if (ctrl)          PlacementOptions.Rotate(1, dir);
            else if (shift)         PlacementOptions.Rotate(0, dir);
        }

        private GridEntity FindNearbyGrid(Vector3 worldPoint, GridSize size, bool allowPatternAssist = false)
        {
            float cs = size.CellSize();
            GridEntity best = null;
            if (!allowPatternAssist)
            {
                float bestDistance = cs * 0.9f;
                var grids = GridEntity.Active;
                for (int gi = 0; gi < grids.Count; gi++)
                {
                    var ge = grids[gi];
                    if (ge == null || ge.gridSize != size) continue;
                    Vector3Int gp = ge.WorldToGrid(worldPoint);
                    if (!ge.HasNeighbor(gp) && ge.GetBlock(gp) == null) continue;
                    float distance = Vector3.Distance(worldPoint, ge.GridToWorld(gp));
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    best = ge;
                }
                return best;
            }

            // Pattern aiming often lands on nearby terrain or empty space beside the
            // construct. Search a small native-cell neighborhood instead of requiring the
            // crosshair point to sit within one cell of a block center.
            const int searchCells = 3;
            float bestDistanceSqr = cs * cs * searchCells * searchCells;
            var activeGrids = GridEntity.Active;
            for (int gi = 0; gi < activeGrids.Count; gi++)
            {
                var ge = activeGrids[gi];
                if (ge == null || ge.gridSize != size) continue;
                Vector3Int centerCell = ge.WorldToGrid(worldPoint);
                for (int x = -searchCells; x <= searchCells; x++)
                for (int y = -searchCells; y <= searchCells; y++)
                for (int z = -searchCells; z <= searchCells; z++)
                {
                    Vector3Int cell = centerCell + new Vector3Int(x, y, z);
                    if (ge.GetBlock(cell) == null) continue;
                    float distanceSqr = (worldPoint - ge.GridToWorld(cell)).sqrMagnitude;
                    if (distanceSqr >= bestDistanceSqr) continue;
                    bestDistanceSqr = distanceSqr;
                    best = ge;
                }
            }
            return best;
        }

        // One console line per STATE CHANGE (never per frame), mirroring the
        // static BuildSystem tracer. A grid ghost that vanishes silently -
        // blocked UI, a lost inventory ref, an aim ray that never lands - is
        // indistinguishable from "no ghost" to the player; these traces name
        // the gate that ate it.
        private string _ghostTraceState;
        private float _ghostNoHitSince = -1f;
        private bool _ghostNoHitLogged;

        private void TraceGhost(string state)
        {
            if (_ghostTraceState == state) return;
            _ghostTraceState = state;
            Debug.Log("[Grid] preview: " + state);
        }

        private void ShowGhost(GridBlockItem item, Vector3 pos, Quaternion rotation, bool valid = true)
        {
            bool isShapeItem = IsShapeVariantItem(item);
            var currentShape = VoxelEngine.UI.GridShapeWheel.CurrentShape;
            bool useShapeGhost = isShapeItem && currentShape != VoxelEngine.UI.GridShapeVariant.Cube;

            bool needsRebuild = _ghost == null || _ghostItem != item;
            if (!needsRebuild && useShapeGhost && _ghostIsShapeVariant)
            {
                string expectedName = "GridGhost_" + currentShape.ToString();
                if (_ghost == null || _ghost.name != expectedName)
                    needsRebuild = true;
            }
            if (!needsRebuild && _ghost != null && _ghostIsShapeVariant != useShapeGhost)
                needsRebuild = true;
            if (!needsRebuild && _ghost != null && IsCockpitItem(item)
                && _ghostShell != CockpitShellBuilder.SelectedStyle)
                needsRebuild = true;
            if (!needsRebuild && _ghost != null && IsGridWindowItem(item)
                && (_ghostWindowPaneStyle != GridWindowBlock.SelectedPaneStyle
                    || _ghostWindowShape != (int)GridWindowBlock.SelectedWindowShape))
                needsRebuild = true;
            if (!needsRebuild && _ghost != null && IsCustomEngineItem(item)
                && ComputeHeldCustomEngineHash() != _ghostEngineSpecHash)
                needsRebuild = true;

            if (needsRebuild)
            {
                DisposeGhostProceduralRigs();
                if (_ghost != null) Destroy(_ghost);
                _ghost = null;
                _ghostItem = item;
                _ghostIsShapeVariant = useShapeGhost;

                if (useShapeGhost)
                {
                    _ghost = BuildShapeGhost(currentShape, item.gridSize);
                    _ghost.name = "GridGhost_" + currentShape.ToString();
                }
                else
                {
                    if (item.blockPrefab != null)
                    {
                        _ghost = Instantiate(item.blockPrefab);
                    }
                    else
                    {
                        _ghost = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        _ghost.transform.localScale = Vector3.one * item.gridSize.CellSize();
                    }
                    _ghost.name = "GridGhost";
                    _ghostWindowPaneStyle = -1;
                    _ghostWindowShape = -1;
                    var windowPreview = _ghost.GetComponent<GridWindowBlock>();
                    if (windowPreview != null)
                    {
                        _ghostWindowShape = (int)GridWindowBlock.SelectedWindowShape;
                        _ghostWindowPaneStyle = GridWindowBlock.SelectedPaneStyle;
                        windowPreview.SetWindowShape(_ghostWindowShape);
                        windowPreview.SetPaneStyle(_ghostWindowPaneStyle);
                    }
                    foreach (var c in _ghost.GetComponentsInChildren<Collider>()) Destroy(c);

                    // A ghost is a picture of a shape, not a working machine. Every block
                    // behaviour is switched off BEFORE it is destroyed (Destroy is deferred
                    // to the end of the frame, so a screen would otherwise still run its
                    // Start and build a whole page of text inside the ghost), and every
                    // text mesh the prefab carries is removed outright: tinted with the
                    // ghost material, a page of glyphs reads as noise crawling over the
                    // block - and on a screen ghost it was the page itself.
                    foreach (var screen in _ghost.GetComponentsInChildren<VoxelEngine.Building.RailDisplayScreen>(true))
                    {
                        screen.enabled = false;
                        Destroy(screen);
                    }
                    foreach (var b in _ghost.GetComponentsInChildren<GridBlock>(true))
                    {
                        b.enabled = false;
                        Destroy(b);
                    }
                    foreach (var t in _ghost.GetComponentsInChildren<TextMesh>(true))
                    {
                        var tr = t.GetComponent<MeshRenderer>();
                        if (tr != null) tr.enabled = false;
                        Destroy(t.gameObject);
                    }

                    // The preview wears the shell the wheel armed, and the FRONT marker is
                    // measured after this so it lands on the nose of that shell.
                    _ghostShell = -1;
                    if (IsCockpitItem(item))
                    {
                        _ghostShell = CockpitShellBuilder.SelectedStyle;
                        CockpitShellBuilder.ApplyShell(_ghost, _ghostShell);
                    }
                    else if (IsEngineWorksItem(item))
                    {
                        // GridEngineWorks.OnEnable() disables the base cube and spawns its station rig,
                        // which OnDisable() destroys when GridBlock is removed from the ghost.
                        // Rebuild the procedural station directly on the ghost so placement shows the real silhouette.
                        _ghostStationRig = EngineWorksMeshBuilder.BuildStation(
                            _ghost.transform, _ghost.layer, item.gridSize.CellSize());
                    }
                    else if (IsCustomEngineItem(item))
                    {
                        BuildCustomEngineGhostVisual(_ghost, item);
                    }
                }
                BuildGhostMaterial();
            }

            if (_ghost == null) return;
            BuildGhostMaterial();
            ApplyGhostMaterialToRenderers(valid);

            _ghost.SetActive(true);
            _ghost.transform.position = pos;
            _ghost.transform.rotation = rotation;

            // 17.35.1-dev: a block with a FRONT says where its front is while it is still a
            // ghost. Screens are the reason - a panel facing into a wall is a mistake you
            // only notice after it is built - and the marker lives on the preview object,
            // so it can never end up in a saved construct.
            GridGhostOrientation.Attach(_ghost, HasFrontFace(item));

            TraceGhost("showing '" + item.displayName + "'");
        }

        private static bool IsCockpitItem(GridBlockItem item)
            => item != null && item.blockPrefab != null
               && item.blockPrefab.GetComponentInChildren<VoxelEngine.GridSystem.GridCockpit>(true) != null;

        private static bool IsGridWindowItem(GridBlockItem item)
            => item != null && item.blockPrefab != null
               && item.blockPrefab.GetComponentInChildren<GridWindowBlock>(true) != null;

        private static bool IsEngineWorksItem(GridBlockItem item)
            => item != null && item.blockPrefab != null
               && item.blockPrefab.GetComponentInChildren<GridEngineWorks>(true) != null;

        private static bool IsCustomEngineItem(GridBlockItem item)
            => item != null && item.blockPrefab != null
               && item.blockPrefab.GetComponentInChildren<GridCustomEngine>(true) != null;

        private int ComputeHeldCustomEngineHash()
        {
            var inv = inventory != null ? inventory : (VoxelEngine.UI.GameUIController.Instance != null ? VoxelEngine.UI.GameUIController.Instance.inventory : null);
            var held = inv != null ? inv.ActiveStack : null;
            EngineWorksSpec s = (held != null && held.payload is CustomEnginePayload cep)
                ? cep.spec : EngineWorksSpec.Default;
            unchecked
            {
                int h = 17;
                h = h * 31 + (int)s.scale;
                h = h * 31 + (int)s.config;
                h = h * 31 + s.cylinders;
                h = h * 31 + (int)s.cooling;
                h = h * 31 + (int)s.boreStroke;
                h = h * 31 + Mathf.RoundToInt(s.intakeLitres * 10f);
                return h;
            }
        }

        private void BuildCustomEngineGhostVisual(GameObject ghost, GridBlockItem item)
        {
            var inv = inventory != null ? inventory : (VoxelEngine.UI.GameUIController.Instance != null ? VoxelEngine.UI.GameUIController.Instance.inventory : null);
            var held = inv != null ? inv.ActiveStack : null;
            EngineWorksSpec s = (held != null && held.payload is CustomEnginePayload cep)
                ? cep.spec : EngineWorksSpec.Default;
            _ghostEngineSpecHash = ComputeHeldCustomEngineHash();
            var air = VoxelEngine.Thermal.CombustionAir.Fail();
            var sheet = GridEngineWorks.Evaluate(in s, in air);
            float cs = item.gridSize.CellSize();
            float visScale = GridEngineWorks.GetVisualScale(s.scale);
            _ghostEngineRig = EngineWorksMeshBuilder.Build(
                in s, in sheet, false, 0f, ghost.transform, ghost.layer,
                uniformScale: visScale, restRootY: 0f, deckClearanceY: -cs * 0.48f);
            if (_ghostEngineRig != null && _ghostEngineRig.Root != null)
            {
                float minY = float.PositiveInfinity;
                var mrs = _ghostEngineRig.Root.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < mrs.Length; i++)
                {
                    var mf = mrs[i].GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    Bounds mb = mf.sharedMesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 wp = mrs[i].transform.TransformPoint(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                        Vector3 lp = ghost.transform.InverseTransformPoint(wp);
                        if (lp.y < minY) minY = lp.y;
                    }
                }
                if (!float.IsInfinity(minY) && !float.IsNaN(minY))
                {
                    Vector3 p = _ghostEngineRig.Root.transform.localPosition;
                    p.y += (-cs * 0.50f) - minY;
                    _ghostEngineRig.Root.transform.localPosition = p;
                }
            }
        }

        private void DisposeGhostProceduralRigs()
        {
            _ghostStationRig?.Dispose();
            _ghostStationRig = null;
            _ghostEngineRig?.Dispose();
            _ghostEngineRig = null;
            _ghostEngineSpecHash = 0;
        }

        /// <summary>Does this item's block have a face that has to point somewhere? Screens
        /// do; their glass is on -Z and the whole panel is unreadable from behind.</summary>
        private static bool HasFrontFace(GridBlockItem item)
        {
            if (item == null || item.blockPrefab == null) return false;
            return item.blockPrefab.GetComponent<GridScreenBlock>() != null
                || item.blockPrefab.GetComponent<VoxelEngine.GridSystem.GridCockpit>() != null
                || item.blockPrefab.GetComponent<GridEngineWorks>() != null;
        }

        private GameObject BuildShapeGhost(VoxelEngine.UI.GridShapeVariant shape, GridSize size)
        {
            var ghost = new GameObject("GridGhostShape");
            var shapeVisual = ghost.AddComponent<GridShapeVariantBlock>();
            shapeVisual.Configure(shape, size, createCollider: false);
            return ghost;
        }

        private void BuildGhostMaterial()
        {
            if (_ghostMat != null) return;
            // Canonical URP transparent state (keyword + tags + blend + queue)
            // lives in one shared helper - see RuntimeMaterials. The hand-rolled
            // float-only version could land in a half-switched material state
            // that newer URP render paths reject without drawing or complaining.
            _ghostMat = VoxelEngine.Rendering.RuntimeMaterials.MakeTranslucentLit(ghostColor);
        }

        private void ApplyGhostMaterialToRenderers(bool valid = true)
        {
            if (_ghost == null || _ghostMat == null) return;
            Color c = valid ? ghostColor : new Color(1f, 0.3f, 0.3f, 0.35f);
            if (_ghostMat.HasProperty("_BaseColor")) _ghostMat.SetColor("_BaseColor", c);
            _ghostMat.color = c;
            foreach (var r in _ghost.GetComponentsInChildren<MeshRenderer>())
            {
                // The orientation marker is not part of the block: tinting it would turn a
                // sign that says FRONT into another translucent copy of the shape.
                if (GridGhostOrientation.IsMarker(r)) continue;
                // Nor is any text: a glyph quad under a translucent lit material is a
                // smear, and it is what made a ghost look like it was covered in noise.
                if (r.GetComponent<TextMesh>() != null) continue;
                r.sharedMaterial = _ghostMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private void ShowLedStretchGhost(Vector3 startWorld, float length, Quaternion rotation, GridSize size, Vector3 localOffset)
        {
            if (_ledStretchGhost == null)
            {
                _ledStretchGhost = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _ledStretchGhost.name = "LEDStripStretchGhost";
                var col = _ledStretchGhost.GetComponent<Collider>();
                if (col != null) Destroy(col);
            }
            if (_ledStretchGhostMat == null)
            {
                _ledStretchGhostMat = VoxelEngine.Rendering.RuntimeMaterials.MakeTranslucentLit(new Color(0.18f, 0.72f, 0.88f, 0.38f));
                _ledStretchGhostMat.name = "LEDStripStretchGhost_Mat";
                if (_ledStretchGhostMat.HasProperty("_EmissionColor")) _ledStretchGhostMat.SetColor("_EmissionColor", new Color(0.18f, 0.72f, 0.88f) * 0.9f);
                _ledStretchGhostMat.EnableKeyword("_EMISSION");
            }

            float width = size == GridSize.Large ? 0.18f : 0.045f;
            _ledStretchGhost.SetActive(true);
            _ledStretchGhost.transform.position = startWorld + rotation * (localOffset + new Vector3(0f, width * 0.5f, 0f));
            _ledStretchGhost.transform.rotation = rotation;
            _ledStretchGhost.transform.localScale = new Vector3(length, width, width);
            var renderer = _ledStretchGhost.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = _ledStretchGhostMat;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private void HideLedStretchGhost()
        {
            if (_ledStretchGhost != null) _ledStretchGhost.SetActive(false);
        }

        private void CancelLedStretch(bool showFeedback)
        {
            if (showFeedback && _ledStretchArmed)
                VoxelEngine.UI.BuildFeedbackHud.Show("LED Strip", "Corner placement cancelled", null, Color.gray);
            _ledStretchArmed = false;
            _ledStretchGrid = null;
            _ledStretchItem = null;
            HideLedStretchGhost();
        }

        private void HideGhost()
        {
            if (_ghost != null) _ghost.SetActive(false);
            HideGridPatternGhosts();
        }
    }
}
