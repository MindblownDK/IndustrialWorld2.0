// Assets/Scripts/VoxelEngine/Building/BuildSystem.cs
//
// Handles ghost preview + placement. Singleton attached to the player.
// Toggle grid-snap with the BuildToggleGrid keybind (default G).

using UnityEngine;
using VoxelEngine.Core;
using VoxelEngine.Cosmos;
using VoxelEngine.Items;
using VoxelEngine.Settings;
using VoxelEngine.Transport;
using VoxelEngine.GridSystem;
using InputAction = VoxelEngine.Settings.InputAction;

namespace VoxelEngine.Building
{
    public class BuildSystem : MonoBehaviour
    {
        public static BuildSystem Instance { get; private set; }
        public static bool IsCreatingGhost { get; private set; }

        [Header("Refs")]
        public Camera shootCamera;
        public Inventory inventory;

        [Header("Tuning")]
        /// <summary>Build raycast reach. Older player prefabs serialized the legacy
        /// 8 m value — Awake() raises any stale value to the modern reach.</summary>
        public float reach = 16f;

        /// <summary>The modern build reach (m). Anything shorter is treated as a stale
        /// serialized value from an older player prefab and auto-upgraded in Awake().</summary>
        public const float BuildReach = 16f;

        /// <summary>How far the aim is followed when it finds no surface inside build
        /// reach. Long enough to find the beach, the far bank or the hillside the player
        /// is actually looking at, so the ghost can be shown standing on it.</summary>
        private const float AimAssistReach = 220f;

        /// <summary>
        /// How far a surface's normal may lean from gravity and still count as a FACE. 0.72 is
        /// about forty-four degrees from vertical: walls, cliff faces and steep banks are
        /// faces; dunes, floors and gentle slopes are not (17.48.0-dev, was 0.55).
        /// </summary>
        private const float FaceVerticalDot = 0.72f;
        /// <summary>Seconds between "no target" HUD reminders while the aim stays empty.</summary>
        private const float AimHintCooldown = 6f;

        private const float InteriorLatticeSpacing = 1f;
        public bool  gridSnap = true;

        /// <summary>17.44.1-dev: the lattice switch, readable by the assist card so the
        /// player can see G's state instead of having to remember it.</summary>
        public static bool GridSnapActive { get; private set; } = true;
        public float gridSize = 1f;
        public float ghostAlpha = 0.5f;

        [Header("Rotation")]
        public float yawStep = 90f;

        // Runtime
        private GameObject _ghost;
        private BlockItem  _ghostItem;
        private VoxelEngine.Simulation.ConveyorBelt _ghostConveyor;
        private Material   _ghostMaterialValid;
        private Material   _ghostMaterialInvalid;
        // 17.27.0-dev: amber means "no target yet" - the crosshair is not on a surface
        // within building reach. It is NOT a refusal, and it must not be painted red.
        private Material   _ghostMaterialPending;
        // The ghost tints as plain colours, kept beside the materials so the emission
        // pulse never has to read a tint back out of a shader property (17.50.0-dev).
        private static readonly Color s_ghostTintValid = new(0.4f, 0.9f, 0.5f, 1f);
        private static readonly Color s_ghostTintInvalid = new(0.95f, 0.35f, 0.3f, 1f);
        private static readonly Color s_ghostTintPending = new(0.96f, 0.78f, 0.24f, 1f);
        // Renderer material arrays are allocated by Unity when reassigned. Remember
        // the active ghost tint so a stable valid/invalid preview does not rebuild
        // those arrays every frame.
        private Material   _appliedGhostMaterial;
        private Vector3Int _rotSteps { get => PlacementOptions.RotationSteps; set => PlacementOptions.SetRotationSteps(value); }
        private GridPrecisionLatticePreview _precisionLattice;
        private StaticSurfaceLatticePreview _staticSurfaceLattice;
        private PlacedBlock _surfaceAttachmentHost;
        private VoxelEngine.Building.Tiered.PlacedTieredBlock _deckSnapHost;
        private StaticSurfaceLatticePose _surfaceLatticePose;
        private readonly System.Collections.Generic.List<Vector3> _pipeGhostLinks = new(1);
        private VoxelEngine.Networks.PipeVisualBuilder _pipeGhostVisual;
        private EntityId _pipeGhostTargetId;
        private Vector3 _pipeGhostLastPosition = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        private int _pipeGhostSeenTopologyVersion = -1;
        private static readonly Collider[] s_pipeGhostProbe = new Collider[32];
        private static readonly RaycastHit[] s_buildRaycastProbe = new RaycastHit[64];
        private static readonly Collider[] s_staticAnchorProbe = new Collider[32];
        private static readonly Collider[] s_placementOverlapProbe = new Collider[64];
        // 18.7.1-dev: conduit end joints. One probe answers "is this plug already taken"
        // and the other is the magnet that pulls a fresh pipe onto a nearby free end.
        private static readonly Collider[] s_pipeEndpointProbe = new Collider[16];
        private static readonly Collider[] s_conduitMagnetProbe = new Collider[64];
        private const float ConduitMagnetRadius = 1.6f;
        private const float ConduitJointRadius = 0.16f;
        // 18.7.2-dev: set while the pose came from a conduit joint, so the placement probe
        // forgives the two collars that necessarily share the joint point. Without it a
        // flush joint is refused for touching its neighbour, which is what a joint IS.
        private bool _conduitJointActive;
        private Vector3 _conduitJointPoint;
        private static readonly Collider[] s_wallSnapProbe = new Collider[128];
        private static readonly RaycastHit[] s_wallDeckSupportProbe = new RaycastHit[32];
        private readonly System.Collections.Generic.List<Collider> _staticSnapColliders = new(8);
        private readonly System.Collections.Generic.List<VoxelEngine.Building.Tiered.PlacedTieredBlock> _wallSnapHosts = new(16);
        private readonly System.Collections.Generic.List<TieredWallProjection> _wallSnapCandidates = new(16);
        private readonly System.Collections.Generic.Dictionary<BlockItem, StaticPlacementPrefabProfile> _staticPlacementProfiles = new();

        // ── Placement patterns, lock and juice (17.44.0-dev) ──────────
        private readonly System.Collections.Generic.List<PlacementCell> _plannedCells = new(PlacementOptions.MaxCells);
        private readonly System.Collections.Generic.List<GameObject> _patternGhosts = new(12);
        private readonly System.Collections.Generic.List<VoxelEngine.Simulation.ConveyorBelt> _patternGhostBelts = new(12);
        private BlockItem _patternGhostItem;
        private bool _plannedValid = true;
        private bool _patternActive;
        private Vector3 _patternAnchorPosition;
        private Quaternion _patternAnchorRotation = Quaternion.identity;
        // The frame the run was started in. The aim can leave the wall mid-drag, and a run
        // that re-resolved its axes halfway through would bend under the player's hand.
        private PlacementFrame _patternAnchorFrame;

        // ── 17.50.0-dev: A PLAN'S PLANE IS STATED BY THE PATTERN, NEVER GUESSED. ────
        // DECK is flat: side + depth, in the gravity plane, at the anchor's height. WALL is
        // vertical: one horizontal run + up. No aimed face, no remembered face and no
        // nearest-piece probe gets a vote any more - that voting is exactly how DECK and
        // WALL ended up doing the same thing and a deck could no longer be laid flat.
        // _patternStanding is kept only as the short answer to "is the armed plan a wall".
        private bool _patternStanding;
        private Vector3 _patternPlaneNormal = Vector3.up;

        // The two horizontal candidate axes of an armed plan, resolved once at the press
        // from the anchor frame (or the anchor block, or local gravity - in that order).
        // A DECK uses both. A WALL uses one of them as its run, and which one is the run
        // may turn while the player walks around the anchor (see UpdateWallRunFromView),
        // so turning a wall from side to depth never needs a restart.
        private Vector3 _planUp = Vector3.up;
        private Vector3 _planSide = Vector3.right;
        private Vector3 _planDepth = Vector3.forward;
        private bool _hasPlanAxes;
        private bool _wallRunIsDepth;

        // The axes and cell spacing the last built plan actually used, kept only so the
        // assist card can state the plan's size (for example DECK 4 x 3) honestly.
        private Vector3 _planAxisA = Vector3.right;
        private Vector3 _planAxisB = Vector3.forward;
        private float _planSpacingA = 1f;
        private float _planSpacingB = 1f;

        // The last pose the crosshair produced that was actually buildable - used when the
        // aim leaves every surface inside reach, so the ghost stays where a click can land
        // instead of being thrown onto ground tens of metres away (17.47.5-dev).
        private bool _hasLastAim;
        private Vector3 _lastAimPoint;
        private Quaternion _lastAimRotation = Quaternion.identity;
        private int _patternSignature = -1;
        private Vector3 _lastSnapCell = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        private bool _buildWasHeld;

        // ── 17.45.0-dev: a run never refuses its own cells ─────────────────────
        // A block's collider is not always its footprint. One machine carries a proximity
        // volume twice its own size, so the probe at the NEXT cell's centre lands inside
        // the block the run placed a moment ago and refuses it - which is precisely
        // "place one, the next is gone, the third is there". The blocks a single gesture
        // places are remembered here for the length of that gesture and are never treated
        // as obstacles by it; everything that stood on the site before the click still is.
        private readonly System.Collections.Generic.HashSet<PlacedBlock> _runPlaced = new();
        private PlacedBlock _lastPlacedBlock;
        /// <summary>Set the moment the player turns the ghost by hand. A manually turned
        /// block keeps its heading; an untouched one inherits its neighbour's.</summary>
        private bool _rotationManual;
        /// <summary>True when this frame's aim resolved a real placement frame.</summary>
        private bool _frameResolvedThisFrame;
        // A full plan must always be drawable: a four-by-four deck is sixteen cells, and a
        // cap below that silently truncated the deck to its first rows (17.46.1-dev).
        private const int MaxPatternPreviews = PlacementOptions.MaxCells;

        private sealed class StaticPlacementPrefabProfile
        {
            public Collider[] colliders;
            public Renderer[] renderers;
            public bool isThinConduit;
            public bool isPortalPiece;
            public bool isSurfaceAttachment;
            public bool usesInteriorLattice;
            public Vector3 portalHalfExtents;
            public bool usesDedicatedSnap;
            // 17.19.0-dev: the prefab carries PlacementPivotAnchor - the root
            // pivot IS the block position, no bounds-derived lift or recentering.
            public bool anchorAtPivot;
        }

        private struct StaticSurfaceLatticePose
        {
            public bool valid;
            public Vector3 center;
            public Vector3 axisU;
            public Vector3 axisV;
            public float halfU;
            public float halfV;
            public float spacing;
            public bool usesSharedGridOrigin;
            public Vector3 sharedGridOrigin;
        }

        private struct TieredWallProjection
        {
            public float minUp;
            public float maxUp;
            public float minU;
            public float maxU;
            public float minV;
            public float maxV;
        }

        /// <summary>Set while a port snap is rejected because the engine's service
        /// port of that type is already at capacity. The ghost tints red and placement
        /// is blocked with a message instead of silently falling through to a free
        /// detail-lattice pipe (which would bypass the per-engine cap).</summary>
        private static bool s_portCapBlocked;
        // Set by the ghost when a socket seat would leave the run's body INSIDE the block it is
        // being plugged into (a wheel rotation can point a pipe into a tank). The click reads it,
        // so a red ghost is also a refused click.
        private static bool s_socketBodyInside;
        // Set by the ghost when the run's body would stand inside the block it is aimed at, on a
        // seat that is not a socket: a machine or tank is a hollow volume, so having nothing for
        // the swept solid probe to hit inside it is not the same as having room in there.
        private static bool s_pipeBodyInsideHost;
        private static string s_portCapReason;
        private static string s_portCapPipeFamily;
        private static int s_previewPortService;
        private static bool s_previewTankPort;
        private static VoxelEngine.GridSystem.GridTankPortFamily s_previewTankPortFamily;
        private float _portCapFeedbackAt;       // throttle bottom-right toast while aiming
        private const float PortCapFeedbackInterval = 1.2f;

        // Ghost-port preview ring (shown on the engine hull while the player aims
        // at a surface that will create a variable port) so the port collar is
        // visible BEFORE they click — fixes "ports isn't showing 100% of the time".
        private Transform _ghostPortRing;
        private Renderer _ghostPortRingRenderer;
        private Material _ghostPortRingMat;

        public static bool HoldingBlock { get; private set; }
        public static string HeldBlockName { get; private set; } = string.Empty;
        public static Vector3Int RotationSteps => PlacementOptions.RotationSteps;

        // ── Placement assist state (17.44.0-dev) ─────────────────────────
        // Read by the top-right card. These mirror what the hologram is doing RIGHT
        // NOW; they are written once per frame by SyncGhostStatics, never by the UI.
        public static VoxelEngine.Items.BlockItem HeldBlockItem { get; private set; }
        public static Quaternion GhostRotation { get; private set; } = Quaternion.identity;
        public static Vector3 GhostPosition { get; private set; }
        /// <summary>
        /// 17.44.8-dev: where the CROSSHAIR says the block goes, before any run moves the
        /// hologram. A run needs this: while a run is armed the hologram stands at the tip
        /// of it, so reading the ghost transform back would feed the tip in as the next
        /// target and the run would collapse to one cell every other frame. This is the
        /// aim, and only the aim.
        /// </summary>
        /// <summary>
        /// The point the crosshair actually landed on this frame, before any snapping.
        /// A wall aim snaps the ghost to the FOOT of the wall, so the snapped pose carries no
        /// height at all; a plan that fills a vertical face has to measure from this instead.
        /// </summary>
        public static Vector3 GhostSurfacePoint { get; private set; }
        /// <summary>The surface normal under the crosshair this frame.</summary>
        public static Vector3 GhostSurfaceNormal { get; private set; } = Vector3.up;
        /// <summary>True when the aimed surface is a face rather than the ground.</summary>
        public static bool GhostSurfaceIsVertical { get; private set; }

        /// <summary>The collider the crosshair landed on this frame, before any snapping.</summary>
        public static Collider GhostSurfaceCollider { get; private set; }

        public static Vector3 GhostAimPosition { get; private set; }
        public static Quaternion GhostAimRotation { get; private set; } = Quaternion.identity;
        public static Vector3 GhostUp { get; private set; } = Vector3.up;
        public static bool GhostValid { get; private set; }
        /// <summary>True when the heading came from the aimed structure or from Ctrl.</summary>
        public static bool GhostAligned { get; private set; }
        public static string GhostFrameLabel { get; private set; } = string.Empty;
        public static PlacementFrame GhostFrame { get; private set; }
        /// <summary>Cells the current run will lay, anchor included. 0 when no run is armed.</summary>
        public static int PatternPreviewCount { get; private set; }

        /// <summary>The armed plan's plane in words: "FLAT · SIDE + DEPTH" for a deck,
        /// "VERTICAL · SIDE + UP" or "VERTICAL · DEPTH + UP" for a wall. Empty between runs.</summary>
        public static string PatternPlaneLabel { get; private set; } = string.Empty;

        /// <summary>The armed plan's size in cells along its two stated axes, anchor
        /// included. A span or a pillar reports its length as (n, 1).</summary>
        public static Vector2Int PatternPlanSize { get; private set; }

        /// <summary>The held block's measured model size in its own root space, so the
        /// assist card can draw the block's real proportions instead of a generic cube.</summary>
        public static Vector3 GhostBlockSize { get; private set; } = Vector3.one;

        /// <summary>
        /// True while a pattern owns the build click. The interaction tool reads this and
        /// stands aside, so one press never places a block AND starts a run.
        /// </summary>
        /// <summary>
        /// True while a BUILD PATTERN is going to answer the build click. PlayerInteractionTool
        /// stands aside on this flag, so it must be exactly as wide as the pattern path:
        ///
        /// 17.44.4-dev - it used to include the locked case. A frozen hologram cannot arm a
        /// run (the lock owns the pose), so with a pattern selected and a block frozen the
        /// click was claimed by the pattern and then refused by it, and nothing happened at
        /// all: no single block, no run, and a perfectly green hologram. The lock is now
        /// excluded here, which hands the click back to <see cref="TryPlace"/>'s own frozen
        /// branch - the one that needs no crosshair at all.
        /// </summary>
        public static bool PatternOwnsClick =>
            HoldingBlock && PlacementOptions.IsMultiPlace
            && PlacementOptions.IsPatternEligible(HeldBlockItem)
            && !PlacementLock.IsLocked
            && !VoxelEngine.UI.RadialWheelController.AnyOpen;

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;

            if (GetComponent<VoxelEngine.Simulation.ConveyorShapeWheel>() == null)
                gameObject.AddComponent<VoxelEngine.Simulation.ConveyorShapeWheel>();
            if (GetComponent<VoxelEngine.Simulation.RoadSurfaceWheel>() == null)
                gameObject.AddComponent<VoxelEngine.Simulation.RoadSurfaceWheel>();
            if (GetComponent<VoxelEngine.UI.EnergyPipeShapeWheel>() == null)
                gameObject.AddComponent<VoxelEngine.UI.EnergyPipeShapeWheel>();
            if (GetComponent<VoxelEngine.UI.DataPipeShapeWheel>() == null)
                gameObject.AddComponent<VoxelEngine.UI.DataPipeShapeWheel>();
            // 21.1.1: the liquid/gas pipe dial rides the same host as the other build
            // wheels. Without this it had no component, no Update and therefore no dial
            // and no prompt - the seven fittings were unreachable while holding a pipe.
            if (GetComponent<VoxelEngine.UI.LiquidPipeShapeWheel>() == null)
                gameObject.AddComponent<VoxelEngine.UI.LiquidPipeShapeWheel>();
            // 17.44.0-dev: blocks with no shape variants of their own finally have a
            // build wheel - the placement ring (pattern + lattice step).
            if (GetComponent<VoxelEngine.UI.PlacementWheel>() == null)
                gameObject.AddComponent<VoxelEngine.UI.PlacementWheel>();

            // Create translucent ghost materials.
            _ghostMaterialValid   = MakeGhostMaterial(new Color(0.4f, 0.9f, 0.5f, ghostAlpha));
            _ghostMaterialInvalid = MakeGhostMaterial(new Color(0.95f, 0.35f, 0.3f, ghostAlpha));
            _ghostMaterialPending = MakeGhostMaterial(new Color(0.96f, 0.78f, 0.24f, ghostAlpha));

            // Older player prefabs serialized the short 8 m build reach — upgrade it.
            if (reach < BuildReach) reach = BuildReach;
        }

        private void Update()
        {
            // Serialized refs can go stale when a player rig is duplicated, a
            // scene is re-wired or a prefab is re-imported. Recover them the
            // same way the interaction tool and the grid builder do, or the
            // ghost preview would vanish silently while placement - which
            // finds its own refs - kept working (the 14.32 ghost report).
            if (shootCamera == null) shootCamera = Camera.main;
            if (inventory == null) inventory = GetComponentInParent<Inventory>();

            bool buildWheelHeld = GameSettings.IsHeld(InputAction.BuildWheel)
                || GameSettings.IsHeld(InputAction.PlacementWheel)
                || VoxelEngine.UI.RadialWheelController.AnyOpen;
            if (VoxelEngine.UI.UIState.IsBlocking && !buildWheelHeld)
            {
                HoldingBlock = false;
                HeldBlockName = string.Empty;
                HideGhost();
                return;
            }

            // Toggle grid mode.
            if (GameSettings.WasPressed(InputAction.BuildToggleGrid))
                gridSnap = !gridSnap;
            GridSnapActive = gridSnap;

            if (inventory != null && !inventory.ActiveStack.IsEmpty
                && inventory.ActiveStack.item is BlockItem)
                HandleRotationInput();
            PulseGhostMaterials();

            UpdateGhost();

            // 17.44.0-dev placement pass. Order matters: the lock overrides the aim,
            // the statics describe the final pose, and the pattern drags from it.
            HandlePlacementLock();
            SyncGhostStatics();
            HandlePlacementPattern();
            _buildWasHeld = GameSettings.IsHeld(InputAction.Build);

            // Quarry placement preview
            UpdateQuarryPreview();
        }

        // ---------- Ghost ----------
        // One console line per STATE CHANGE (never per frame). The preview used
        // to fail with complete silence: an item without a prefab, a missing
        // inventory ref or an aim ray that finds nothing all look identical to
        // the player - "no ghost". These traces name the gate that ate it, so
        // a one-line console report pins any future regression exactly.
        private string _ghostTraceState;
        private float _ghostNoHitSince = -1f;
        private bool _ghostNoHitLogged;
        private static readonly System.Collections.Generic.HashSet<BlockItem> s_noPrefabWarned = new();

        private static void TryAutoResolveMissingPrefab(BlockItem block)
        {
            if (block == null || block.placedPrefab != null) return;
#if UNITY_EDITOR
            string strippedName = (block.name ?? "").StartsWith("Block_") ? block.name.Substring(6) : block.name;
            string[] candidatePaths =
            {
                $"Assets/VoxelEngineAssets/Prefabs/Machines/{strippedName}.prefab",
                $"Assets/VoxelEngineAssets/Farming/Prefabs/{strippedName}.prefab",
                $"Assets/VoxelEngineAssets/Factory/Prefabs/{strippedName}.prefab",
                $"Assets/VoxelEngineAssets/Prefabs/{strippedName}.prefab"
            };
            for (int i = 0; i < candidatePaths.Length; i++)
            {
                var pf = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(candidatePaths[i]);
                if (pf != null)
                {
                    block.placedPrefab = pf;
                    UnityEditor.EditorUtility.SetDirty(block);
                    return;
                }
            }
            string[] guids = UnityEditor.AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/VoxelEngineAssets" });
            for (int i = 0; i < guids.Length; i++)
            {
                var pf = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(UnityEditor.AssetDatabase.GUIDToAssetPath(guids[i]));
                if (pf == null) continue;
                var pb = pf.GetComponent<PlacedBlock>();
                if (pb != null && pb.Item == block)
                {
                    block.placedPrefab = pf;
                    UnityEditor.EditorUtility.SetDirty(block);
                    return;
                }
            }
#endif
        }

        /// <summary>17.27.0-dev - one polite line explaining an aim with no surface, at
        /// most every few seconds, so a pending (amber) ghost never looks like a bug and a
        /// far surface is not mistaken for an unreachable refusal.</summary>
        private void ShowAimHint(BlockItem block, float surfaceDistance)
        {
            if (Time.unscaledTime < _nextAimHint) return;
            _nextAimHint = Time.unscaledTime + AimHintCooldown;

            string name = block != null && !string.IsNullOrEmpty(block.displayName)
                ? block.displayName
                : "this block";
            if (surfaceDistance > 0f)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Too far to build",
                    $"'{name}' is aimed at ground {surfaceDistance:0} m away. Building reach is {reach:0} m - walk closer.",
                    block != null ? block.icon : null, new Color(0.96f, 0.78f, 0.24f));
                return;
            }
            VoxelEngine.UI.BuildFeedbackHud.Show("No surface in view",
                $"Point the crosshair at ground or a structure within {reach:0} m to place '{name}'.",
                block != null ? block.icon : null, new Color(0.96f, 0.78f, 0.24f));
        }

        private float _nextAimHint;

        /// <summary>17.27.7-dev - WHY the placement verdict refused. The verdict itself is a
        /// boolean that tints the ghost, and a red ghost on its own is indistinguishable from a
        /// broken placement system: a machine aimed at your own feet, a cell with a pipe in it
        /// and a cell between two buildings all looked identical. Every other refusal in this
        /// file already explains itself - "Too far to build", "No surface in view", "Cannot
        /// pave", "Port already connected" - the static path was the one that stayed silent.</summary>
        public enum PlacementRefusal
        {
            None,
            StandingHere,      // the builder's own capsule is in the way
            GroundTooSteep,    // a road cell that will not grade
            AlreadyThere,      // a placed block, a frame or a conduit already occupies the cell
            NoRoom,            // the probe found something solid in the volume
            NotOnMachineFace,  // a grid item aimed at a machine, but not on a face or an open port
            PipeBlocked,       // a pipe run whose barrel would pass through something solid
            PipeOverlap        // a pipe run that would cross another pipe, not meet it
        }

        /// <summary>
        /// The ghost currently being previewed, or null. Public so the systems a ghost carries
        /// can tell "this is a preview" from "this is placed": an instrument on a ghost must
        /// not register itself, and a clearance test must never treat a ghost as a wall.
        /// </summary>
        public static Transform GhostRoot { get; private set; }

        /// <summary>True when <paramref name="t"/> is the live placement ghost or inside it.</summary>
        public static bool IsGhostHierarchy(Transform t)
        {
            Transform root = GhostRoot;
            if (root == null || t == null) return false;
            return t == root || t.IsChildOf(root);
        }

        private PlacementRefusal _lastRefusalHinted = PlacementRefusal.None;
        private float _nextRefusalHint;
        private const float RefusalHintCooldown = 6f;
        // A forced refusal (a discrete click that failed) still may not repeat the SAME card
        // more than once per 1.5 s: six clicks on a blocked joint used to stack six identical
        // cards, which read as six different problems.
        private PlacementRefusal _lastForcedRefusal = PlacementRefusal.None;
        private float _nextForcedRefusal;
        private const float RefusalRepeatCooldown = 1.5f;

        private static string RefusalTitle(PlacementRefusal reason) => reason switch
        {
            PlacementRefusal.StandingHere => "You are in the way",
            PlacementRefusal.GroundTooSteep => "Ground too steep",
            PlacementRefusal.AlreadyThere => "Cell already built",
            PlacementRefusal.NoRoom => "No room here",
            PlacementRefusal.NotOnMachineFace => "Not a machine face",
            PlacementRefusal.PipeBlocked => "BLOCKED",
            PlacementRefusal.PipeOverlap => "BLOCKED - PIPE OVERLAP",
            _ => "Cannot place here"
        };

        private static string RefusalDetail(PlacementRefusal reason) => reason switch
        {
            PlacementRefusal.StandingHere => "You are standing where it goes. Step back, then place it.",
            PlacementRefusal.GroundTooSteep => "The ground under this cell is too steep to take it. Flatten the site first.",
            PlacementRefusal.AlreadyThere => "Another structure or conduit already occupies this cell.",
            PlacementRefusal.NoRoom => "Something solid is in the way - a machine, a building, a pipe or another player.",
            PlacementRefusal.PipeBlocked => "The run would pass through a hull, a machine or the ground. Rotate it or move it clear.",
            PlacementRefusal.PipeOverlap => "This run would cross another pipe. Two pipes may only meet flange to flange at an open port - turn it round or pick a free port.",
            PlacementRefusal.NotOnMachineFace => "Aim at the machine's face or at one of its open ports.",
            _ => "This cell is not available."
        };

        /// <summary>One polite line for a refused placement, on the same cadence as the aim
        /// hint (a ghost left red for ten seconds is one message, not one per frame). A click
        /// always answers - that is the one moment the player is asking a direct question.</summary>
        private void ShowPlacementRefusal(BlockItem block, PlacementRefusal reason, bool force)
        {
            if (reason == PlacementRefusal.None) return;
            if (reason == _lastForcedRefusal && Time.unscaledTime < _nextForcedRefusal) return;
            _lastForcedRefusal = reason;
            _nextForcedRefusal = Time.unscaledTime + RefusalRepeatCooldown;
            if (!force)
            {
                if (reason == _lastRefusalHinted && Time.unscaledTime < _nextRefusalHint) return;
                _nextRefusalHint = Time.unscaledTime + RefusalHintCooldown;
            }
            _lastRefusalHinted = reason;
            VoxelEngine.UI.BuildFeedbackHud.Show(RefusalTitle(reason), RefusalDetail(reason),
                block != null ? block.icon : null, new Color(0.90f, 0.45f, 0.25f));
        }

        private void TraceGhost(string state)
        {
            if (_ghostTraceState == state) return;
            _ghostTraceState = state;
            Debug.Log("[Build] preview: " + state);
        }

        /// <summary>
        /// 17.45.0-dev: A PILLAR HAS TO BE BUILDABLE BY LOOKING UP.
        ///
        /// The aim is only published when the crosshair lands on a surface. Looking at open
        /// sky publishes nothing, so the aim the run measures its drag against stays where
        /// the last surface was - the vertical count never grew and PILLAR laid one block
        /// however far the player pushed. While a pillar run is armed, an empty aim is
        /// published along the view ray instead, so tilting the camera up grows the stack
        /// and tilting it down shortens it. Nothing else changes: a pillar still rises along
        /// gravity from its anchor, never along the camera.
        /// </summary>
        private void PublishSkyAimForPillar(Ray ray)
        {
            if (!_patternActive) return;
            if (PlacementOptions.Pattern != PlacementPattern.Pillar) return;
            GhostAimPosition = ray.GetPoint(Mathf.Max(4f, reach));
        }

        private void UpdateGhost()
        {
            // Per-frame placement-assist flags: this frame has not resolved a frame yet,
            // and no heading has been inherited yet.
            _frameResolvedThisFrame = false;
            GhostAligned = false;
            // A frame with no surface under the crosshair must not keep last frame's answer:
            // a stale "this is a wall face" would measure a deck against a wall the player
            // has already looked away from (17.47.1-dev).
            GhostSurfaceIsVertical = false;
            GhostSurfaceNormal = Vector3.zero;
            GhostSurfaceCollider = null;

            if (inventory == null)
            {
                HoldingBlock = false; HeldBlockName = string.Empty; HideGhost();
                TraceGhost("no inventory reference (and none found on the rig)");
                return;
            }
            var stack = inventory.ActiveStack;
            if (stack.IsEmpty || !(stack.item is BlockItem block))
            {
                HoldingBlock = false; HeldBlockName = string.Empty; HideGhost();
                TraceGhost(stack.IsEmpty || stack.item == null
                    ? "empty hand"
                    : $"'{stack.item.displayName}' is not a placeable block");
                return;
            }
            if (block.placedPrefab == null)
                TryAutoResolveMissingPrefab(block);
            if (block.placedPrefab == null)
            {
                HoldingBlock = false; HeldBlockName = string.Empty; HideGhost();
                TraceGhost("'" + block.displayName + "' has no block prefab - re-run Tools > Voxel Engine > Voxel Engine Setup");
                if (s_noPrefabWarned.Add(block))
                    VoxelEngine.UI.BuildFeedbackHud.Show("Not placeable",
                        "'" + block.displayName + "' has no block prefab. Re-run Tools > Voxel Engine > Voxel Engine Setup to reconnect it.",
                        block.icon, Color.yellow);
                return;
            }
            HoldingBlock = true;
            HeldBlockName = block.displayName;
            if (_ghost == null || _ghostItem != block)
            {
                if (_ghost != null) Destroy(_ghost);
                GhostRoot = null;
                try
                {
                    IsCreatingGhost = true;
                    _ghost = Instantiate(block.placedPrefab);
                }
                finally
                {
                    IsCreatingGhost = false;
                }
                _ghost.name = "BuildGhost";
                GhostRoot = _ghost.transform;
                _ghostItem = block;
                _ghostConveyor = _ghost.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
                if (_ghostConveyor != null)
                {
                    var mode = VoxelEngine.Simulation.ConveyorShapeWheel.GetMode(_ghostConveyor.speed);
                    _ghostConveyor.SetBuildShape(InitialConveyorGhostShape(mode));
                }
                PlacementOptions.ApplyItemDefaultPattern(block != null ? block.defaultPlacementPattern : -1);   // 18.14.0-dev
                _rotationManual = false;
                _pipeGhostVisual = null;
                _pipeGhostTargetId = EntityId.None;
                _pipeGhostLastPosition = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                _pipeGhostLinks.Clear();
                _appliedGhostMaterial = null;
                EnsureGhostVisual(_ghost, block);
                StripGhost(_ghost, _ghostMaterialValid);
                _appliedGhostMaterial = null;
                TraceGhost("showing '" + block.displayName + "'");
            }

            var ghostCable = _ghost != null ? _ghost.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) : null;
            if (ghostCable != null)
            {
                if (ghostCable.variant != VoxelEngine.Power.EnergyPipeSelection.Variant || ghostCable.straightLength != VoxelEngine.Power.EnergyPipeSelection.StraightLength)
                {
                    ghostCable.variant = VoxelEngine.Power.EnergyPipeSelection.Variant;
                    ghostCable.straightLength = VoxelEngine.Power.EnergyPipeSelection.StraightLength;
                    ghostCable.RebuildVisuals();
                    StripGhost(_ghost, _appliedGhostMaterial ?? _ghostMaterialValid);
                }
            }

            // Data Pipe ghost (14.41.0): same shape-preview contract as the
            // energy pipe, driven by its own wheel selection.
            var ghostDataPipe = _ghost != null ? _ghost.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) : null;
            if (ghostDataPipe != null)
            {
                if (ghostDataPipe.variant != VoxelEngine.Networks.DataPipeSelection.Variant
                    || ghostDataPipe.straightLength != VoxelEngine.Networks.DataPipeSelection.StraightLength)
                {
                    ghostDataPipe.variant = VoxelEngine.Networks.DataPipeSelection.Variant;
                    ghostDataPipe.straightLength = VoxelEngine.Networks.DataPipeSelection.StraightLength;
                    ghostDataPipe.RebuildVisuals();
                    StripGhost(_ghost, _appliedGhostMaterial ?? _ghostMaterialValid);
                }
            }

            // Liquid / gas pipe shape (21.2.1): the ghost is the fitting that will be
            // placed. ApplyShape stamps the wheel selection AND redraws the body in one
            // call, and it first removes every visual a prefab authored before the shaped
            // body existed still carries - that leftover geometry was the green cube and
            // the bunch of overlapping rings the preview used to show. StripGhost runs
            // again afterwards because the rebuild assigns the real service materials.
            var ghostWaterPipe = _ghost != null ? _ghost.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) : null;
            if (ghostWaterPipe != null)
            {
                if (ghostWaterPipe.variant != VoxelEngine.Fluids.LiquidPipeSelection.Variant
                    || ghostWaterPipe.straightLength != VoxelEngine.Fluids.LiquidPipeSelection.StraightLength
                    || ghostWaterPipe.family != VoxelEngine.Maritime.PipeFamily.Liquid)
                {
                    ghostWaterPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                        VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
                    StripGhost(_ghost, _appliedGhostMaterial ?? _ghostMaterialValid);
                }
            }

            var ghostGasPipe = _ghost != null ? _ghost.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) : null;
            if (ghostGasPipe != null)
            {
                if (ghostGasPipe.variant != VoxelEngine.Fluids.LiquidPipeSelection.Variant
                    || ghostGasPipe.straightLength != VoxelEngine.Fluids.LiquidPipeSelection.StraightLength
                    || ghostGasPipe.family != VoxelEngine.Maritime.PipeFamily.Gas)
                {
                    ghostGasPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                        VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
                    StripGhost(_ghost, _appliedGhostMaterial ?? _ghostMaterialValid);
                }
            }

            var ray = shootCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0));
            HideGhostPortRing();
            HideStaticSurfaceLattice();

            if (!TryRaycastIgnoringSelf(ray, out var hit, reach))
            {
                if (_ghostConveyor != null)
                {
                    var mode = VoxelEngine.Simulation.ConveyorShapeWheel.GetMode(_ghostConveyor.speed);
                    SetConveyorGhostShape(_ghost, _ghostConveyor, InitialConveyorGhostShape(mode),
                        _appliedGhostMaterial ?? _ghostMaterialValid);
                }

                // Aiming at the sky is a normal flicker in and out of this
                // state; a ray that NEVER finds ground while placement still
                // works is the silent-ghost signature, so only the persistent
                // version earns a trace line.
                if (_ghostNoHitSince < 0f) _ghostNoHitSince = Time.unscaledTime;
                else if (!_ghostNoHitLogged && Time.unscaledTime - _ghostNoHitSince > 1f)
                {
                    _ghostNoHitLogged = true;
                    TraceGhost("aim ray finds no surface (persistent) while holding '" + block.displayName + "'");
                }
                // The ray slipped between the thin pipe visuals (their arms/caps are
                // collider-free — only the small hub box is ray-hittable). Gripping
                // the nearest pipe hub along the aim shows the continuation/branch
                // ghost instead of nothing; clicking places exactly this cell.
                if (IsUnifiedPipe(block) && TryChainAim(block, ray,
                        out GridEntity chainGrid, out Vector3Int chainPos,
                        out Vector3Int chainHost, out Vector3Int chainFace, out bool chainCanPlace,
                        out Vector3 chainSeatWorld, out Quaternion chainSeatRotation))
                {
                    _ghost.SetActive(true);
                    ShowPrecisionLattice(chainGrid, chainHost, chainFace);

                    var chainVisual = _ghost.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
                    if (chainVisual != null)
                        chainVisual.gridSize = GridSize.Small.CellSize();

                    Vector3 chainLocal = (Vector3)chainPos * GridSize.Small.CellSize();
                    Vector3 chainWorld = chainSeatWorld.sqrMagnitude > 1e-6f
                        ? chainSeatWorld
                        : chainGrid.transform.TransformPoint(chainLocal);
                    Quaternion chainRot = chainSeatWorld.sqrMagnitude > 1e-6f
                        ? chainSeatRotation
                        : chainGrid.transform.rotation
                            * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                    _ghost.transform.SetPositionAndRotation(chainWorld, chainRot);
                    ConfigurePipeGhostConnection(block, chainGrid, chainWorld, GridSize.Small.CellSize());
                    ApplyGhostMaterialIfChanged(chainCanPlace ? _ghostMaterialValid : _ghostMaterialInvalid);
                    return;
                }
                // 17.27.0-dev - "NO TARGET" IS NOT "FORBIDDEN".
                //
                // This branch used to hang the machine in the air at 40% of the reach in
                // the INVALID colour. Aiming over a beach at eye level - ground below the
                // crosshair, sea beyond it - put a big red quarry in the sky, which reads
                // as a broken placement system rather than "the crosshair is not on
                // anything". The aim is now followed far past building reach: if there is
                // a surface out there the ghost is stood ON it (walk closer and it turns
                // green), and only a genuinely empty aim keeps the preview floating - in
                // the pending colour, with the reason on the HUD.
                _ghost.SetActive(true);
                HidePrecisionLattice();
                PublishSkyAimForPillar(ray);

                // ── 17.50.0-dev: AN EMPTY AIM HAS NO FACE TO REMEMBER. ───────────────
                // This branch used to keep a DECK (and then a WALL) glued to the plane of
                // the last vertical face the crosshair had touched, so aiming up past a
                // wall kept the ghost on that wall. It is also why a deck kept standing
                // up: the remembered face outlived the gesture that earned it. A deck is
                // flat and a wall is vertical by PATTERN now, and an armed run measures
                // its aim on its own stated plane in HandlePlacementPattern - so an empty
                // aim simply falls through to the last buildable pose below.

                // ── 17.47.5-dev: THE LAST BUILDABLE AIM BEATS DISTANT GROUND. ────────
                // Glancing up from a spot the player can build on used to fling the ghost onto
                // the first surface within two hundred metres, so a single block read as
                // "invalid" while the player was standing on perfectly good ground. The ghost
                // stays at the last pose a click could have landed on, in the pending colour.
                var aimCamera = shootCamera != null ? shootCamera : Camera.main;
                bool lastAimNearby = _hasLastAim && aimCamera != null
                    && Vector3.Distance(_lastAimPoint, aimCamera.transform.position) <= reach;
                if (lastAimNearby)
                {
                    _ghost.transform.SetPositionAndRotation(_lastAimPoint, _lastAimRotation);
                    GhostAimPosition = _lastAimPoint;
                    GhostAimRotation = _lastAimRotation;
                    GhostSurfaceNormal = Vector3.up;
                    GhostSurfaceIsVertical = false;
                    ApplyGhostMaterialIfChanged(_ghostMaterialPending);
                    ShowAimHint(block, -1f);
                    return;
                }

                if (TryRaycastIgnoringSelf(ray, out var farHit, AimAssistReach) && farHit.collider != null)
                {
                    Quaternion farRotation = GravityProvider.GetSurfaceRotation(farHit.point)
                        * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                    _ghost.transform.SetPositionAndRotation(farHit.point, farRotation);
                    ApplyGhostMaterialIfChanged(_ghostMaterialPending);
                    ShowAimHint(block, Vector3.Distance(farHit.point, shootCamera.transform.position));
                    return;
                }

                float previewDistance = Mathf.Clamp(reach * 0.4f, 2f, 4f);
                Vector3 previewPosition = ray.GetPoint(previewDistance);
                Quaternion previewRotation = GravityProvider.GetSurfaceRotation(previewPosition)
                    * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                _ghost.transform.SetPositionAndRotation(previewPosition, previewRotation);
                ApplyGhostMaterialIfChanged(_ghostMaterialPending);
                ShowAimHint(block, -1f);
                return;
            }
            _ghostNoHitSince = -1f;
            _ghostNoHitLogged = false;
            _ghost.SetActive(true);

            var targetGrid = hit.collider != null ? hit.collider.GetComponentInParent<GridEntity>() : null;
            if (targetGrid != null && IsUnifiedPipe(block))
            {
                // The socket snap resets these when it runs; the pipe-end seat below does not
                // call it, so the per-frame flags are cleared here for both.
                s_portCapBlocked = false;
                s_portCapReason = null;
                s_portCapPipeFamily = null;
                s_socketBodyInside = false;
                s_pipeBodyInsideHost = false;
                // Initialised: the port-cap branch below legitimately leaves the lattice cells
                // alone, and a declared-but-unassigned out target reached from that branch is a
                // CS0165 at every later read.
                Vector3Int precisionPos = default, hostStructuralPos = default, faceAxis = default;
                Vector3 ghostPortWorldPos = default; Vector3 ghostPortOutWorld = default;
                bool showGhostPort = false;
                Color ghostPortColor = Color.white;

                // 21.6.1: A PLACED RUN'S OPEN FLANGE IS A SOCKET, AND IT IS SOLVED FROM THE
                // FLANGE. This runs before the machine-socket snap and before the Detail lattice,
                // because the lattice is a 0.5 m grid and a flange is not: rounding a mated joint
                // onto a cell is exactly what seated the old ghost half a cell inside the run it
                // had just gripped (a 1 m segment's origin cell + 1 = its mid-barrel).
                bool snappedToPipeEnd = TryResolveGridPipeEndPose(block, targetGrid, hit,
                    out VoxelEngine.Fluids.PipeSnap.PipePose pipePose, out Vector3Int pipeCell,
                    out Vector3Int pipeHostCell, out Vector3 pipeAnchorLocal);
                if (!snappedToPipeEnd)
                    // A pipe is 0.25 m across and a hull collider is not: aiming at a flange
                    // usually hits the plating BEHIND it. Ask the registry for the nearest open
                    // flange to the aim point anyway, so a missed ray can never fall through to
                    // the 0.5 m lattice and seat the pipe inside its neighbour.
                    snappedToPipeEnd = TryResolveGridPipeEndPoseFromAim(block, targetGrid, hit,
                        out pipePose, out pipeCell, out pipeHostCell, out pipeAnchorLocal);

                Vector3Int socketCell = default;
                Vector3Int socketHostCell = default;
                Vector3Int socketFace = default;
                Vector3 anchorLocal = default;
                Vector3 previewPortLocal = default;
                Vector3 previewOutLocal = default;
                bool previewIsNew = false;
                string portFeedback = null;
                bool snappedToPort = false;
                if (snappedToPipeEnd)
                {
                    precisionPos = pipeCell;
                    hostStructuralPos = pipeHostCell;
                    faceAxis = UnifiedGridTopology.SnapFaceAxis(targetGrid, pipePose.AnchorNormal);
                    if (faceAxis == Vector3Int.zero) faceAxis = UnifiedGridTopology.SnapFaceAxis(targetGrid, hit.normal);
                }
                else
                {
                    snappedToPort = TryGetMaritimePortSnap(targetGrid, block, hit, ray, commit: false,
                            out socketCell, out socketHostCell, out socketFace,
                            out anchorLocal, out portFeedback,
                            out previewPortLocal, out previewOutLocal, out previewIsNew);
                    if (previewIsNew) { precisionPos = socketCell; hostStructuralPos = socketHostCell; faceAxis = socketFace; }
                }
                if (previewIsNew)
                {
                    var targetBlock = hit.collider.GetComponentInParent<GridBlock>();
                    if (targetBlock != null)
                    {
                        ghostPortWorldPos = targetBlock.transform.TransformPoint(previewPortLocal);
                        ghostPortOutWorld = targetBlock.transform.TransformDirection(previewOutLocal).normalized;
                        showGhostPort = true;
                        ghostPortColor = s_portCapBlocked
                            ? new Color(0.95f, 0.25f, 0.20f)
                            : s_previewTankPort
                                ? VoxelEngine.GridSystem.GridTankVariablePorts.ColorFor(s_previewTankPortFamily)
                                : VoxelEngine.Maritime.MaritimeVariablePorts.ColorFor(
                                    (VoxelEngine.Maritime.PortService)s_previewPortService);
                    }
                }

                // Over-cap aim: the engine refuses another port of this service. Show
                // the pipe at the aim point in RED and surface a toast instead of
                // silently falling through (which used to let players bypass the cap).
                bool validPrecision;
                if (s_portCapBlocked) validPrecision = false;
                else if (snappedToPipeEnd)
                    // One verdict, from the pose itself: the swept body against every solid AND
                    // every placed pipe, with only a flush opposing-flange joint allowed.
                    validPrecision = pipePose.Valid && PipeCellFree(targetGrid, pipeCell);
                else if (snappedToPort) validPrecision = true;
                else if (IsAimedAtPipe(hit, out _)) validPrecision = false;
                else
                {
                    validPrecision = UnifiedGridTopology.TryGetDetailPlacement(
                        targetGrid, hit, out precisionPos, out hostStructuralPos, out faceAxis);
                    // ...and then the same swept clearance the seated pose gets. A lattice cell
                    // that reads free because it is an EMPTY cell can still be one a pipe already
                    // occupies. That gap is what let a grid ghost glow green while sitting half a
                    // metre inside a placed run - cell occupancy is not clearance.
                    if (validPrecision) validPrecision = PipeLatticePoseClear(block, targetGrid, precisionPos);
                }
                ShowPrecisionLattice(targetGrid, hostStructuralPos, faceAxis);

                var pipeVisual = _ghost.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
                if (pipeVisual != null)
                    pipeVisual.gridSize = GridSize.Small.CellSize();

                Vector3 localPosition = snappedToPipeEnd
                    ? pipeAnchorLocal
                    : snappedToPort
                        ? anchorLocal
                        : s_portCapBlocked
                            ? targetGrid.transform.InverseTransformPoint(hit.point)
                            : (Vector3)precisionPos * GridSize.Small.CellSize();
                Vector3 worldPosition = targetGrid.transform.TransformPoint(localPosition);
                Quaternion worldRotation = snappedToPipeEnd
                    ? pipePose.Rotation
                    : targetGrid.transform.rotation
                        * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);

                // A socket seat answers one question - is the mouth free - and the sweep behind it
                // excludes the socket's own block. So the wheel could roll a pipe until its body
                // sat inside the tank and the ghost stayed green. The body has to leave the socket
                // face, on the rotation the click will actually use.
                if (snappedToPort && !snappedToPipeEnd)
                {
                    var socketFamily = PipeFamilyOf(block);
                    if (socketFamily.HasValue)
                    {
                        // The socket's own outward when the snap published one, else the face the
                        // ray hit: either way the run's body has to leave that plane, on the
                        // rotation the click will use. Without this, rolling the wheel points the
                        // barrel into the block and the ghost stays green.
                        bool havePortOut = ghostPortOutWorld.sqrMagnitude > 1e-6f;
                        Vector3 planePoint = havePortOut ? ghostPortWorldPos : hit.point;
                        Vector3 planeOut = havePortOut ? ghostPortOutWorld : hit.normal;
                        if (!VoxelEngine.Fluids.PipeSnap.BodyClearsSocketPlane(socketFamily.Value,
                                VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                                Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                                    VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                                    VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps),
                                worldPosition, worldRotation, planePoint, planeOut))
                        {
                            s_socketBodyInside = true;
                            validPrecision = false;
                        }
                    }
                }

                // 21.6.3 — A MACHINE IS A VOLUME, NOT A SHELL. A hull tank is hollow: the swept
                // solid probe walks the run's own capsule volume and finds nothing at all in a
                // tank's belly, so a pipe laid inside one read green and the click dropped it in
                // there. The block's own bounds are the answer, and they are the one thing that
                // does not care how the hull is cut up. (The socket seat is judged by the plane
                // test above instead: its mouth plate legitimately sits ON the surface.)
                if (validPrecision && !snappedToPipeEnd && !snappedToPort
                    && PipeBodyInsideHost(hit, block, worldPosition, worldRotation))
                {
                    s_pipeBodyInsideHost = true;
                    validPrecision = false;
                }

                _ghost.transform.SetPositionAndRotation(worldPosition, worldRotation);
                ConfigurePipeGhostConnection(block, targetGrid, worldPosition, GridSize.Small.CellSize());
                ApplyGhostMaterialIfChanged(validPrecision ? _ghostMaterialValid : _ghostMaterialInvalid);
                if (!validPrecision && !s_portCapBlocked)
                    ShowPlacementRefusal(block,
                        s_pipeBodyInsideHost
                            ? PlacementRefusal.PipeBlocked
                            : snappedToPipeEnd || _latticePipeOverlap
                                ? PlacementRefusal.PipeOverlap
                                : PlacementRefusal.NotOnMachineFace,
                        force: false);
#if UNITY_EDITOR
                IsAimedAtPipe(hit, out Component ghostAimedPipe);
                VoxelEngine.Fluids.PipeSnap.PipeSnapDiagnostics.Report(true, snappedToPipeEnd, in pipePose,
                    ghostAimedPipe, VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength, worldPosition, worldRotation);
#endif

                if (showGhostPort) ShowGhostPortRing(ghostPortWorldPos, ghostPortOutWorld, ghostPortColor);
                if (s_portCapBlocked && Time.unscaledTime - _portCapFeedbackAt >= PortCapFeedbackInterval)
                {
                    _portCapFeedbackAt = Time.unscaledTime;
                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        $"{s_portCapPipeFamily} pipe reached",
                        s_portCapReason ?? "Port already connected",
                        block.icon, new Color(0.90f, 0.30f, 0.20f));
                }
                return;
            }
            HidePrecisionLattice();

            if (_ghostConveyor != null)
                SetConveyorGhostShape(_ghost, _ghostConveyor,
                    ResolveConveyorBuildShape(_ghostConveyor, hit),
                    _appliedGhostMaterial ?? _ghostMaterialValid);

            // The raw aim, published before anything snaps it: a deck filling a wall face
            // needs the height of the crosshair, which every snap below discards.
            GhostSurfacePoint = hit.point;
            GhostSurfaceCollider = hit.collider;
            GhostSurfaceNormal = hit.normal.sqrMagnitude > 0.0001f ? hit.normal.normalized : Vector3.up;
            {
                Vector3 localUp = GravityProvider.GetUp(hit.point);
                // Published for the HUD only. Since 17.50.0-dev no pattern reads a
                // remembered face: DECK is flat and WALL is vertical by selection, so a
                // face the crosshair touched seconds ago can never stand a deck up.
                GhostSurfaceIsVertical =
                    Mathf.Abs(Vector3.Dot(GhostSurfaceNormal, localUp.normalized)) < FaceVerticalDot;
            }

            ComputePlacementPose(hit, block, out Vector3 pos, out Quaternion rot);
            ShowStaticSurfaceLattice();
            _ghost.transform.SetPositionAndRotation(pos, rot);
            // The aim, published before any pattern drags the hologram somewhere else.
            GhostAimPosition = pos;
            GhostAimRotation = rot;
            if (IsUnifiedPipe(block))
                ConfigurePipeGhostConnection(block, null, pos, Mathf.Max(0.01f, gridSize));

            bool valid = IsPlacementValid(pos, block, rot, out var refusal);
            ApplyGhostMaterialIfChanged(valid ? _ghostMaterialValid : _ghostMaterialInvalid);
            if (!valid) ShowPlacementRefusal(block, refusal, force: false);
            else { _hasLastAim = true; _lastAimPoint = pos; _lastAimRotation = rot; }
        }

        private void UpdateQuarryPreview()
        {
            if (_ghost == null || _ghostItem == null) { Quarry.HidePlacementPreview(); return; }
            var block = _ghostItem;
            if (block.placedPrefab == null) { Quarry.HidePlacementPreview(); return; }
            var q = block.placedPrefab.GetComponent<Quarry>();
            if (q == null) { Quarry.HidePlacementPreview(); return; }
            Quarry.ShowPlacementPreview(_ghost.transform.position, _ghost.transform.rotation, q.defaultSize, q.forwardOffset);
        }

        private void HideGhost()
        {
            HoldingBlock = false;
            HeldBlockName = string.Empty;
            if (_ghost != null) { Destroy(_ghost); _ghost = null; _ghostItem = null; GhostRoot = null; }
            _ghostConveyor = null;
            PlacementOptions.ApplyItemDefaultPattern(-1);   // 18.14.0-dev: nothing held, no item default
            _appliedGhostMaterial = null;
            HidePrecisionLattice();
            HideStaticSurfaceLattice();
            HideGhostPortRing();
            Quarry.HidePlacementPreview();

            // Placement assist state belongs to the ghost; it must die with it.
            CancelPattern();
            PlacementLattice.Hide();
            HeldBlockItem = null;
            GhostValid = false;
            GhostAligned = false;
            GhostFrame = default;
            GhostFrameLabel = string.Empty;
            PatternPreviewCount = 0;
        }

        private void OnDisable()
        {
            HoldingBlock = false;
            HeldBlockName = string.Empty;
            HideGhost();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _patternGhosts.Count; i++)
                if (_patternGhosts[i] != null) Destroy(_patternGhosts[i]);
            _patternGhosts.Clear();
            _patternGhostBelts.Clear();
            PlacementLock.Unlock();
            if (_ghostPortRing != null) Destroy(_ghostPortRing.gameObject);
            if (_staticSurfaceLattice != null) Destroy(_staticSurfaceLattice.gameObject);
        }

        private void HandleRotationInput()
        {
            // 17.44.0-dev: an open dial owns Ctrl + scroll (it turns the wheel over to the
            // placement ring). Spinning the ghost underneath it would fight the gesture.
            if (VoxelEngine.UI.RadialWheelController.AnyOpen) return;

            if (GameSettings.WasPressed(InputAction.BuildRotate))
            {
                bool resetHeld = GridInput.Ctrl;
                bool back = GridInput.Shift;
                if (resetHeld)
                {
                    // Ctrl + R is the way home: every axis back to the surface default.
                    _rotSteps = Vector3Int.zero;
                    _rotationManual = false;
                    VoxelEngine.UI.BuildFeedbackHud.Show("Rotation reset",
                        "The block faces the way the surface does again. Turn it with " +
                        GameSettings.GetKey(InputAction.BuildRotate) + " to override that.",
                        null, VoxelEngine.UI.UITheme.AccentTeal);
                }
                else
                {
                    int step = back ? -1 : 1;
                    PlacementOptions.Rotate(1, step);
                    _rotationManual = true;
                    // A frozen hologram turns in place: the lock owns the pose now.
                    if (PlacementLock.IsLocked)
                        PlacementLock.Rotate(Quaternion.Euler(0f, step * 90f, 0f));
                    PlacementFeedback.Snap(PlacementLock.IsLocked ? PlacementLock.Position : GhostPosition, 1);
                }
                }

            float scroll = GridInput.Scroll;
            bool ctrl = GridInput.Ctrl;
            bool shift = GridInput.Shift;
            if (Mathf.Abs(scroll) < 0.01f) return;
            if (!ctrl && !shift) return;

            int dir = scroll > 0 ? 1 : -1;
            if (ctrl && shift) PlacementOptions.Rotate(2, dir);
            else if (ctrl) PlacementOptions.Rotate(1, dir);
            else if (shift) PlacementOptions.Rotate(0, dir);
            _rotationManual = true;
            // A wheel turn is a rotation step like any other: it clicks, throttled by
            // PlacementFeedback itself, so pitch and roll are audible steps (17.50.0-dev).
            PlacementFeedback.Snap(PlacementLock.IsLocked ? PlacementLock.Position : GhostPosition, 1);

            if (PlacementLock.IsLocked)
            {
                Quaternion delta = ctrl && shift ? Quaternion.Euler(0f, 0f, dir * 90f)
                    : ctrl ? Quaternion.Euler(0f, dir * 90f, 0f)
                    : Quaternion.Euler(dir * 90f, 0f, 0f);
                PlacementLock.Rotate(delta);
            }
        }

        private static bool IsUnifiedPipe(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return false;
            return block.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null
                || block.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                || block.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
        }

        // ════════════════════════════════════════════════════════════════
        //  MARITIME PORT SNAP (liquids + gases)
        //  Pipes pulled toward a named service port on the targeted machine snap
        //  onto the exact Detail-lattice cell that hosts the port — regardless of
        //  grid mode and regardless of how far the machine's visual model overhangs
        //  its origin cell. LIQUID pipes snap ONLY to liquid ports (fuel, coolant,
        //  liquid IO — incl. the liquid tank's Port_LiquidIO); GAS pipes snap ONLY
        //  to gas ports (engine oxygen intake, the exhaust pipe's gas tap, generic
        //  gas IO, steam heat). Rotation stays player-controlled + auto-shaped by
        //  the pipe network builder, only the position is magnetised.
        // ════════════════════════════════════════════════════════════════
        private static bool TryGetMaritimePortSnap(GridEntity grid, BlockItem item, RaycastHit hit, Ray aimRay,
            bool commit, out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal, out string feedback)
        {
            return TryGetMaritimePortSnap(grid, item, hit, aimRay, commit,
                out precisionPos, out hostStructuralPos, out faceAxis, out anchorLocal, out feedback,
                out _, out _, out _);
        }

        // Full overload — used by the ghost preview so it can draw a port collar
        // on the hull BEFORE the player commits to placement.
        private static bool TryGetMaritimePortSnap(GridEntity grid, BlockItem item, RaycastHit hit, Ray aimRay,
            bool commit, out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal, out string feedback,
            out Vector3 newPortLocalPos, out Vector3 newPortOutLocal, out bool portIsNew)
        {
            precisionPos = default;
            hostStructuralPos = default;
            faceAxis = default;
            anchorLocal = default;
            feedback = null;
            newPortLocalPos = default;
            newPortOutLocal = default;
            portIsNew = false;
            s_portCapBlocked = false;
            s_portCapReason = null;
            s_portCapPipeFamily = null;
            s_previewPortService = 0;
            s_previewTankPort = false;
            s_previewTankPortFamily = VoxelEngine.GridSystem.GridTankPortFamily.Liquid;
            if (grid == null || item == null || item.placedPrefab == null || hit.collider == null) return false;

            // Route by the HELD pipe type — liquid pipes to liquid ports, gas pipes to
            // gas ports, item pipes to item ports (the fuel port doesn't take steam hoses).
            string[] prefixes;
            VoxelEngine.Maritime.PipeFamily family;
            string familyLabel;
            if (item.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null)
            {
                prefixes = VoxelEngine.Maritime.MaritimePorts.LiquidPrefixes;
                family = VoxelEngine.Maritime.PipeFamily.Liquid;
                familyLabel = "Liquid";
            }
            else if (item.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
            {
                prefixes = VoxelEngine.Maritime.MaritimePorts.GasPrefixes;
                family = VoxelEngine.Maritime.PipeFamily.Gas;
                familyLabel = "Gas";
            }
            else if (item.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null)
            {
                prefixes = VoxelEngine.Maritime.MaritimePorts.ItemPrefixes;
                family = VoxelEngine.Maritime.PipeFamily.Item;
                familyLabel = "Item";
            }
            else return false;

            var targetBlock = hit.collider.GetComponentInParent<GridBlock>();
            if (targetBlock == null || targetBlock.Grid != grid) return false;

            float small = GridSize.Small.CellSize();

            // Grid gas/liquid tanks use the same variable-port UX as maritime
            // engines: aim at the tank hull with the matching pipe, preview a colored
            // port ring, then install a dynamic Port_*_V and seat the pipe on the
            // Detail lattice just outside it.
            if (TryGetGridTankVariablePortSnap(grid, targetBlock, family, hit, commit,
                    out feedback, out precisionPos, out hostStructuralPos, out faceAxis,
                    out anchorLocal, out Vector3 tankPortLocal, out Vector3 tankOutLocal,
                    out bool tankPortIsNew, out VoxelEngine.GridSystem.GridTankPortFamily tankFamily))
            {
                newPortLocalPos = tankPortLocal;
                newPortOutLocal = tankOutLocal;
                portIsNew = tankPortIsNew;
                s_previewTankPort = true;
                s_previewTankPortFamily = tankFamily;
                return true;
            }
            // The big machine hitboxes reach far past their ports (an MGO fuel port
            // can sit ~4m inside the collider surface), so the snap radius must span
            // machine internals — not just the port's own overhang.
            float maxSnap = Mathf.Max(small * 3.5f, grid.gridSize.CellSize() * 2.0f);

            // TWO picks, hit-proximity first, aim-ray second. The ray pick covers the
            // case the hit-distance pick cannot: the player aims ACROSS the machine at
            // a port buried deep inside the hull, where the surface hit point sits
            // metres from the port. Buried ports lie past the hull along the aim, so
            // accept ray candidates up to maxSnap beyond the hit distance — far-side
            // ports (the ray would tunnel clean through the machine) stay rejected.
            Transform best = VoxelEngine.Maritime.MaritimePorts.FindNearest(
                targetBlock.transform, prefixes, hit.point, maxSnap);
            if (best == null)
            {
                best = VoxelEngine.Maritime.MaritimePorts.FindNearestToRay(
                    targetBlock.transform, prefixes, aimRay, maxLineDistance: 0.45f,
                    maxRayT: hit.distance + maxSnap);
            }
            if (best != null && IsRuntimeVariablePort(best))
            {
                Vector3 outWorldPreview = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(best, hit.normal);
                newPortLocalPos = targetBlock.transform.InverseTransformPoint(best.position);
                newPortOutLocal = targetBlock.transform.InverseTransformDirection(outWorldPreview).normalized;
                portIsNew = true;
                s_portCapBlocked = true;
                s_portCapReason = "Variable port already has a pipe";
                s_portCapPipeFamily = familyLabel;
                return false;
            }
            if (best == null)
            {
                // No authored/dynamic port near the aim. Install (or re-snap to) a
                // color-coded VARIABLE service port right where the player is aiming —
                // "connect from anywhere". The port is born on the hull surface, so the
                // pipe can never end up buried inside the engine body. The planner
                // decides which service the held pipe family maps to and whether this
                // engine tier offers it (fuel/coolant/oxygen on HFO+MGO; oxygen+item on
                // the Crude engine).
                bool ok = TryGetVariablePortSnap(grid, targetBlock, family, hit, commit, out feedback,
                    out precisionPos, out hostStructuralPos, out faceAxis, out anchorLocal,
                    out Vector3 vpLocal, out Vector3 voLocal, out bool vpIsNew, out int vpService);
                if (vpIsNew)
                {
                    newPortLocalPos = vpLocal;
                    newPortOutLocal = voLocal;
                    portIsNew = true;
                    s_previewPortService = vpService;
                }
                if (s_portCapBlocked) s_portCapPipeFamily = familyLabel;
                return ok;
            }

            // Anchor = the seat for the pipe hub. Snug half-cell plug on surface ports;
            // for ports authored metres INSIDE the engine hull (MGO fuel/coolant/O₂)
            // SeatAnchorOutsideMachineShell finds the machine's own collider surface
            // along the port's authored facing (reverse ray) and seats half a cell
            // beyond it — the pipe lands just OUTSIDE the engine like a free-placed
            // pipe beside it.
            Vector3 local = grid.transform.InverseTransformPoint(best.position);

            Vector3 hostLocal = grid.transform.InverseTransformPoint(targetBlock.transform.position);
            Vector3 offsetOut = (local - hostLocal).normalized;
            Vector3 fallbackWorld = offsetOut.sqrMagnitude > 0.0001f
                ? grid.transform.TransformDirection(offsetOut)
                : hit.normal;
            Vector3 outWorld = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(best, fallbackWorld);
            Vector3 outLocal = grid.transform.InverseTransformDirection(outWorld).normalized;
            anchorLocal = SeatAnchorOutsideMachineShell(targetBlock, grid, local, outLocal, small);
            // The Detail-lattice cell the pipe CLAIMS follows the hub: on surface ports
            // this is the cell just beyond the port face (same as before); when the seat
            // was pushed out past the hull the occupancy lives where the hub actually is.
            Vector3 cellPos = anchorLocal + outLocal * (small * 0.25f);
            precisionPos = new Vector3Int(
                Mathf.FloorToInt(cellPos.x / small + 0.5f),
                Mathf.FloorToInt(cellPos.y / small + 0.5f),
                Mathf.FloorToInt(cellPos.z / small + 0.5f));
            hostStructuralPos = targetBlock.GridPos;

            // Outward face axis — prefer the port's true authored facing; fallback:
            // dominant grid-space direction from the machine's origin toward the port.
            faceAxis = UnifiedGridTopology.SnapFaceAxis(grid, outWorld);
            if (faceAxis == Vector3Int.zero)
                faceAxis = offsetOut.sqrMagnitude > 0.0001f
                    ? UnifiedGridTopology.SnapFaceAxis(grid, grid.transform.TransformDirection(offsetOut))
                    : UnifiedGridTopology.SnapFaceAxis(grid, hit.normal);

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layer != null && layer.CanPlace(precisionPos)) return true;
            // Facing cell taken — port snap fails, let placement fall through
            // to normal grid placement. NEVER fall back to the port's own cell
            // (it sits inside the engine body and makes the pipe render inside).
            return false;
        }

        // ════════════════════════════════════════════════════════════════
        //  PIPE HUB SEATING — simple full-cell offset
        //  The pipe hub sits exactly one full Detail cell outward from the
        //  port's own position, along the port's authored facing direction.
        //  This guarantees the pipe body is completely outside the engine
        //  body, even for deep-buried ports (MGO fuel/coolant/O₂).
        //  The widened proximity range (2.5× cell) ensures the pipe is still
        //  found as connected to the engine despite the full-cell gap.
        //  ⚠ Do NOT use collider-dependent reverse raycasting — complex
        //  banded hitboxes (MGO slim/full-width bands) make it unreliable.
        // ════════════════════════════════════════════════════════════════
        /// <summary>
        /// Compute the pipe-hub seat for a port. Always sits one full Detail cell (0.5 m)
        /// outward from the port position along its outward facing. Simple, reliable,
        /// and guaranteed outside the engine body regardless of collider geometry.
        /// Expressed in GRID-LOCAL space.
        /// </summary>
        private static Vector3 SeatAnchorOutsideMachineShell(
            GridBlock machine, GridEntity grid, Vector3 portLocal, Vector3 outLocal, float small)
        {
            // 1.4 Detail cells outward from the authored port — comfortably outside
            // the engine body and visibly proud of the hull so the player can see the
            // hub and chain the next pipe onto it. (Variable service ports seat from
            // the actual hull surface and are the preferred, always-outside path.)
            return portLocal + outLocal * (small * 1.4f);
        }

        // ════════════════════════════════════════════════════════════════
        //  VARIABLE SERVICE PORT SNAP
        //  Player aims at the body of a liquid HFO/MGO engine with no authored
        //  port nearby → a color-coded service port (fuel/coolant/oxygen) is
        //  installed at the surface hit and the pipe snaps onto it. Ghost calls
        //  with commit=false to preview the seat without mutating the engine;
        //  placement calls with commit=true to actually install the port. Both
        //  run identical geometry so ghost ≡ placed.
        // ════════════════════════════════════════════════════════════════
        private static bool IsRuntimeVariablePort(Transform port)
        {
            return port != null && port.name.EndsWith("_V", System.StringComparison.Ordinal);
        }

        /// <summary>True when the aim point sits on the stack's own gas tap flange (or on a
        /// port already installed there), which always stays connectable no matter how many
        /// runs the block carries — the player must be able to reach the fitting they aimed at.</summary>
        private static bool AimedAtStackTap(VoxelEngine.Maritime.GridExhaustPipe stack, RaycastHit hit)
        {
            if (stack == null) return false;
            float reach = GridSize.Small.CellSize() * 1.5f;
            var near = VoxelEngine.Maritime.MaritimePorts.FindNearest(stack.transform,
                VoxelEngine.Maritime.MaritimePorts.GasPrefixes, hit.point, reach);
            return near != null;
        }

        private static bool TryGetGridTankVariablePortSnap(GridEntity grid, GridBlock targetBlock,
            VoxelEngine.Maritime.PipeFamily pipeFamily, RaycastHit hit, bool commit, out string feedback,
            out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal, out Vector3 portLocalPos, out Vector3 portOutLocal,
            out bool portIsNew, out VoxelEngine.GridSystem.GridTankPortFamily tankFamily)
        {
            feedback = null;
            precisionPos = default;
            hostStructuralPos = default;
            faceAxis = default;
            anchorLocal = default;
            portLocalPos = default;
            portOutLocal = default;
            portIsNew = false;
            tankFamily = VoxelEngine.GridSystem.GridTankPortFamily.Liquid;

            if (grid == null || targetBlock == null || targetBlock.Grid != grid) return false;
            if (pipeFamily == VoxelEngine.Maritime.PipeFamily.Liquid)
            {
                if (targetBlock is not VoxelEngine.GridSystem.GridLiquidTank
                    && targetBlock is not VoxelEngine.GridSystem.GridBiofarm
                    && targetBlock is not VoxelEngine.GridSystem.GridFarmPlotBase
                    && targetBlock is not VoxelEngine.GridSystem.GridAutoTreeFarm
                    && targetBlock is not VoxelEngine.GridSystem.GridH2O2Generator) return false;
                tankFamily = VoxelEngine.GridSystem.GridTankPortFamily.Liquid;
            }
            else if (pipeFamily == VoxelEngine.Maritime.PipeFamily.Gas)
            {
                if (targetBlock is not VoxelEngine.GridSystem.GridGasTank
                    && targetBlock is not VoxelEngine.GridSystem.GridCryobed
                    && targetBlock is not VoxelEngine.GridSystem.GridBiofarm
                    && targetBlock is not VoxelEngine.GridSystem.GridH2O2Generator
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
                tankFamily = VoxelEngine.GridSystem.GridTankPortFamily.Gas;
            }
            else return false;

            float small = GridSize.Small.CellSize();
            faceAxis = UnifiedGridTopology.SnapFaceAxis(grid, hit.normal);
            if (faceAxis == Vector3Int.zero) faceAxis = Vector3Int.up;
            Vector3 outLocal = new Vector3(faceAxis.x, faceAxis.y, faceAxis.z).normalized;
            Vector3 outWorld = grid.transform.TransformDirection(outLocal).normalized;

            Vector3 rawSeatGridLocal = grid.transform.InverseTransformPoint(hit.point + outWorld * (small * 0.55f));
            precisionPos = new Vector3Int(
                Mathf.FloorToInt(rawSeatGridLocal.x / small + 0.5f),
                Mathf.FloorToInt(rawSeatGridLocal.y / small + 0.5f),
                Mathf.FloorToInt(rawSeatGridLocal.z / small + 0.5f));
            anchorLocal = (Vector3)precisionPos * small;
            hostStructuralPos = targetBlock.IsPrecisionAttachment ? targetBlock.PrecisionHostGridPos : targetBlock.GridPos;

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layer != null && !layer.CanPlace(precisionPos)) return false;

            Vector3 seatWorld = grid.transform.TransformPoint(anchorLocal);
            Vector3 portWorld = seatWorld - outWorld * (small * 0.55f + 0.02f);
            portLocalPos = targetBlock.transform.InverseTransformPoint(portWorld);
            portOutLocal = targetBlock.transform.InverseTransformDirection(outWorld).normalized;
            if (portOutLocal.sqrMagnitude < 0.0001f) portOutLocal = Vector3.up;

            var ports = targetBlock.GetComponent<VoxelEngine.GridSystem.GridTankVariablePorts>();
            portIsNew = true;
            if (commit)
            {
                if (ports == null) ports = targetBlock.gameObject.AddComponent<VoxelEngine.GridSystem.GridTankVariablePorts>();
                ports.AddPort(tankFamily, portLocalPos, portOutLocal);
            }

            feedback = VoxelEngine.GridSystem.GridTankVariablePorts.LabelFor(tankFamily) + " installed";
            return true;
        }

        private static bool TryGetVariablePortSnap(GridEntity grid, GridBlock targetBlock,
            VoxelEngine.Maritime.PipeFamily family, RaycastHit hit, bool commit, out string feedback,
            out Vector3Int precisionPos, out Vector3Int hostStructuralPos, out Vector3Int faceAxis,
            out Vector3 anchorLocal)
        {
            return TryGetVariablePortSnap(grid, targetBlock, family, hit, commit, out feedback,
                out precisionPos, out hostStructuralPos, out faceAxis, out anchorLocal,
                out _, out _, out _, out _);
        }

        private static bool TryGetVariablePortSnap(GridEntity grid, GridBlock targetBlock,
            VoxelEngine.Maritime.PipeFamily family, RaycastHit hit, bool commit, out string feedback,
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

            var engine = targetBlock as VoxelEngine.Maritime.GridCustomEngine;
            if (engine == null || engine.Grid != grid) return false;

            float small = GridSize.Small.CellSize();
            var plan = VoxelEngine.Maritime.MaritimePortPlanner.PlanPipe(
                grid, engine, family, hit.point, hit.normal, small);

            if (plan.atCap)
            {
                int max = VoxelEngine.Maritime.MaritimeVariablePorts.MaxFor(plan.service);
                feedback = $"{VoxelEngine.Maritime.MaritimeVariablePorts.LabelFor(plan.service)} already connected (max {max})";
                s_portCapBlocked = true;
                s_portCapReason = feedback;
                return false;
            }
            if (!plan.ok) return false;

            // Expose the planned port to the caller so the ghost preview can draw
            // a color-coded collar on the hull before the player clicks.
            portLocalPos = plan.portLocal;
            portOutLocal = plan.outLocal;
            portIsNew = !plan.reusesExisting;
            portService = (int)plan.service;

            // Snap the pipe hub onto the DETAIL lattice cell just outside the surface.
            precisionPos = new Vector3Int(
                Mathf.FloorToInt(plan.seatGridLocal.x / small + 0.5f),
                Mathf.FloorToInt(plan.seatGridLocal.y / small + 0.5f),
                Mathf.FloorToInt(plan.seatGridLocal.z / small + 0.5f));
            anchorLocal = (Vector3)precisionPos * small;
            hostStructuralPos = engine.GridPos;
            faceAxis = plan.faceAxis;

            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>();
            if (layer != null && !layer.CanPlace(precisionPos)) return false;

            if (commit && !plan.reusesExisting)
            {
                var vports = engine.GetComponent<VoxelEngine.Maritime.MaritimeVariablePorts>();
                if (vports == null) vports = engine.gameObject.AddComponent<VoxelEngine.Maritime.MaritimeVariablePorts>();
                vports.AddPort(plan.service, plan.portLocal, plan.outLocal);
            }

            feedback = plan.reusesExisting
                ? $"Connected to {VoxelEngine.Maritime.MaritimeVariablePorts.LabelFor(plan.service)}"
                : $"{VoxelEngine.Maritime.MaritimeVariablePorts.LabelFor(plan.service)} installed";
            return true;
        }

        private System.Collections.Generic.List<Vector3> ProvidePipeGhostLinks() => _pipeGhostLinks;

        private void ConfigurePipeGhostConnection(BlockItem block, GridEntity grid, Vector3 ghostPosition, float cellSize)
        {
            if (_ghost == null || block == null) return;
            var visual = _ghost.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
            if (visual == null) return;

            bool itemPipe = block.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null;
            bool gasPipe = block.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null;
            bool liquidPipe = block.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
            // A snapped ghost is stationary for most rendered frames. Reuse the last
            // target until its cell or pipe topology actually changes instead of
            // scanning every grid block / physics collider at display frame rate.
            if (visual == _pipeGhostVisual
                && (ghostPosition - _pipeGhostLastPosition).sqrMagnitude <= 0.0001f
                && _pipeGhostSeenTopologyVersion == VoxelEngine.Networks.PipeVisualBuilder.TopologyVersion)
                return;

            MonoBehaviour best = null;
            float bestDistance = float.MaxValue;

            void Consider(MonoBehaviour candidate)
            {
                if (candidate == null || candidate.transform.IsChildOf(_ghost.transform)) return;
                Vector3 worldDelta = candidate.transform.position - ghostPosition;
                Vector3 alignmentDelta = grid != null
                    ? grid.transform.InverseTransformVector(worldDelta)
                    // Static/surface-aligned pipes use their own local XYZ frame.
                    // World axes broke vertical/side runs after pipes were rotated.
                    : candidate.transform.InverseTransformVector(worldDelta);
                if (!VoxelEngine.Networks.PipeAdjacency.IsCoplanarPipeLinkDelta(
                        alignmentDelta, cellSize, 5f, cellSize * 0.18f)) return;
                float distance = worldDelta.sqrMagnitude;
                if (distance >= bestDistance) return;
                bestDistance = distance;
                best = candidate;
            }

            if (grid != null)
            {
                foreach (var gridBlock in grid.AllBlocks)
                {
                    if (gridBlock == null) continue;
                    if (itemPipe) Consider(gridBlock.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true));
                    else if (gasPipe) Consider(gridBlock.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true));
                    else if (liquidPipe) Consider(gridBlock.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true));
                }
            }
            else
            {
                int hitCount = Physics.OverlapSphereNonAlloc(ghostPosition, cellSize * 5f + cellSize * 0.4f,
                    s_pipeGhostProbe, ~0, QueryTriggerInteraction.Collide);
                for (int i = 0; i < hitCount; i++)
                {
                    var hit = s_pipeGhostProbe[i];
                    s_pipeGhostProbe[i] = null;
                    if (hit == null) continue;
                    MonoBehaviour candidate = null;
                    if (itemPipe) candidate = hit.GetComponentInParent<VoxelEngine.Transport.ItemPipe>();
                    else if (gasPipe) candidate = hit.GetComponentInParent<VoxelEngine.Gas.GasPipe>();
                    else if (liquidPipe) candidate = hit.GetComponentInParent<VoxelEngine.Fluids.WaterPipe>();
                    // Duplicate colliders from a single pipe are harmless here: Consider
                    // keeps only the nearest valid direct neighbour without allocating a set.
                    if (candidate != null) Consider(candidate);
                }
            }

            EntityId targetId = best != null ? best.GetEntityId() : EntityId.None;
            Vector3 targetPosition = best != null ? best.transform.position : default;
            bool ghostMovedWithTarget = targetId != EntityId.None
                && (ghostPosition - _pipeGhostLastPosition).sqrMagnitude > 0.0001f;
            bool changed = visual != _pipeGhostVisual || targetId != _pipeGhostTargetId
                || ghostMovedWithTarget
                || (_pipeGhostLinks.Count > 0 && (targetPosition - _pipeGhostLinks[0]).sqrMagnitude > 0.0001f);
            _pipeGhostVisual = visual;
            _pipeGhostTargetId = targetId;
            _pipeGhostLastPosition = ghostPosition;
            _pipeGhostSeenTopologyVersion = VoxelEngine.Networks.PipeVisualBuilder.TopologyVersion;
            _pipeGhostLinks.Clear();
            if (best != null) _pipeGhostLinks.Add(targetPosition);
            visual.gridSize = cellSize;
            visual.neighbourPositionsProvider = ProvidePipeGhostLinks;
            if (changed) visual.ForceRebuild();
        }

        private void ShowPrecisionLattice(GridEntity grid, Vector3Int hostStructuralPos, Vector3Int faceAxis)
        {
            if (_precisionLattice == null)
            {
                var preview = new GameObject("PipePrecisionLatticePreview");
                _precisionLattice = preview.AddComponent<GridPrecisionLatticePreview>();
            }
            _precisionLattice.Show(grid, hostStructuralPos, faceAxis);
        }

        private void HidePrecisionLattice()
        {
            if (_precisionLattice != null) _precisionLattice.Hide();
        }

        private void ShowStaticSurfaceLattice()
        {
            if (!_surfaceLatticePose.valid) return;
            if (_staticSurfaceLattice == null)
            {
                var preview = new GameObject("StaticSurfaceLatticePreview");
                _staticSurfaceLattice = preview.AddComponent<StaticSurfaceLatticePreview>();
            }
            if (_surfaceLatticePose.usesSharedGridOrigin)
                _staticSurfaceLattice.ShowAligned(_surfaceLatticePose.center, _surfaceLatticePose.axisU,
                    _surfaceLatticePose.axisV, _surfaceLatticePose.halfU,
                    _surfaceLatticePose.halfV, _surfaceLatticePose.spacing,
                    _surfaceLatticePose.sharedGridOrigin);
            else
                _staticSurfaceLattice.Show(_surfaceLatticePose.center, _surfaceLatticePose.axisU,
                    _surfaceLatticePose.axisV, _surfaceLatticePose.halfU,
                    _surfaceLatticePose.halfV, _surfaceLatticePose.spacing);
        }

        private void HideStaticSurfaceLattice()
        {
            _surfaceLatticePose = default;
            if (_staticSurfaceLattice != null) _staticSurfaceLattice.Hide();
        }

        // ── Ghost port ring ──────────────────────────────────────────
        // Draws a color-coded disc on the engine hull while the player
        // aims at a surface that will create a new variable port. This
        // makes the port visible BEFORE placement, fixing "ports aren't
        // showing 100% of the time".
        private void ShowGhostPortRing(Vector3 worldPos, Vector3 outWorld, Color color)
        {
            if (_ghostPortRing == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                _ghostPortRingMat = new Material(sh)
                {
                    color = color
                };
                if (_ghostPortRingMat.HasProperty("_BaseColor")) _ghostPortRingMat.SetColor("_BaseColor", color);
                if (_ghostPortRingMat.HasProperty("_Metallic")) _ghostPortRingMat.SetFloat("_Metallic", 0.35f);
                if (_ghostPortRingMat.HasProperty("_Smoothness")) _ghostPortRingMat.SetFloat("_Smoothness", 0.6f);

                var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(go.GetComponent<Collider>());
                go.transform.localScale = new Vector3(0.24f, 0.03f, 0.24f);
                _ghostPortRingRenderer = go.GetComponent<Renderer>();
                _ghostPortRing = go.transform;
            }
            _ghostPortRing.gameObject.SetActive(true);
            _ghostPortRing.position = worldPos + outWorld * 0.02f;
            Vector3 guide = Mathf.Abs(Vector3.Dot(outWorld, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            _ghostPortRing.rotation = Quaternion.LookRotation(outWorld, guide) * Quaternion.Euler(90f, 0f, 0f);
            if (_ghostPortRingMat != null)
            {
                Color em = color * 0.9f;
                _ghostPortRingMat.color = color;
                if (_ghostPortRingMat.HasProperty("_BaseColor")) _ghostPortRingMat.SetColor("_BaseColor", color);
                if (_ghostPortRingMat.HasProperty("_EmissionColor"))
                {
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

        public bool TryPlace(BlockItem block, RaycastHit hit, Vector3 viewDir)
        {
            // RAILS ARE LAID, NOT PLACED (12.2.0). A hand-placed rail cell would have no
            // links, no junction logic and no ballast bed - a dead cell that looks like
            // track and blocks the corridor tool. The Rail Layer drag is the only way
            // in, and it says so rather than silently refusing.
            if (block != null && block.placedPrefab != null
                && block.placedPrefab.GetComponentInChildren<VoxelEngine.Building.RailTrack>(true) != null)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Rails need the laying tool",
                    "Hold the Rail Layer and drag a run. A rail placed by hand would " +
                    "have no links, no junctions and no ballast bed.",
                    block.icon, Color.yellow);
                return false;
            }

            if (block == null || block.placedPrefab == null)
                return false;

            // 17.44.0-dev: a frozen hologram commits where it is, not where the crosshair
            // moved to - and it does not need anything under the crosshair at all, which
            // is the whole point of freezing it and walking around the machine. This sits
            // above the aim raycast so looking at the sky cannot cancel a locked build.
            if (PlacementLock.Matches(block))
            {
                if (!IsPlacementValid(PlacementLock.Position, block, PlacementLock.Rotation, out var lockRefusal))
                {
                    ShowPlacementRefusal(block, lockRefusal, force: true);
                    PlacementFeedback.Refused(PlacementLock.Position);
                    return false;
                }
                if (!CommitPlacement(block, PlacementLock.Position, PlacementLock.Rotation, hit))
                    return false;
                PlacementFeedback.Placed(PlacementLock.Position, 1);
                return true;
            }

            // Preview and commit must use the same filtered camera ray. PlayerInteractionTool
            // also raycasts for UI dispatch, but its trigger/liquid filters are deliberately
            // different; trusting that hit made the placed pose diverge from the visible ghost.
            if (shootCamera != null)
            {
                Ray placementRay = shootCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                if (!TryRaycastIgnoringSelf(placementRay, out hit, reach))
                    return false;
                viewDir = placementRay.direction;
            }
            if (hit.collider == null)
                return false;

            var targetGrid = hit.collider.GetComponentInParent<GridEntity>();
            if (targetGrid != null && IsUnifiedPipe(block))
            {
                // Rebuild the aim ray from the camera so port selection can match the
                // ray-line the player is actually aiming along (buried engine ports).
                Vector3 rayOrigin = shootCamera != null
                    ? shootCamera.transform.position
                    : hit.point - viewDir.normalized * 0.5f;
                var aimRay = new Ray(rayOrigin, viewDir.normalized);
                if (TryPlaceUnifiedPipe(block, targetGrid, hit, aimRay)) return true;
                // Hit-based math failed (hit in a gap between the machine's colliders,
                // occupied Detail cell, ...) — try the chain continuation on the same
                // aim so a pipe run STILL grows when clicking its open end.
                return TryPlaceUnifiedPipeChain(block, aimRay);
            }

            ComputePlacementPose(hit, block, out Vector3 pos, out Quaternion rot);
            if (!IsPlacementValid(pos, block, rot, out var refusal))
            {
                // A click is a direct question and always gets an answer; the road's own
                // toast says more than the generic line, so it is not doubled up.
                bool roadSpoke = false;
                if (VoxelEngine.Building.RoadPaver.IsRoadBlock(block))
                {
                    var band = VoxelEngine.Building.RoadPaver.EvaluateCell(block, pos, rot, out _);
                    if (band != VoxelEngine.Building.AsphaltRoad.GradeBand.Smooth
                        && band != VoxelEngine.Building.AsphaltRoad.GradeBand.Rough)
                    {
                        roadSpoke = true;
                        VoxelEngine.UI.BuildFeedbackHud.Show("Cannot pave",
                            VoxelEngine.Building.AsphaltRoad.DescribeSite(band), block.icon, Color.yellow);
                    }
                }
                if (!roadSpoke) ShowPlacementRefusal(block, refusal, force: true);
                return false;
            }

            return CommitPlacement(block, pos, rot, hit);
        }

        /// <summary>
        /// 17.44.0-dev: the commit half of <see cref="TryPlace"/>, split out so a run of
        /// cells uses the exact same path as a single click - same scatter clearing, same
        /// belt/pipe reconfiguration, same collision fallback, same network announce. If
        /// the two paths could differ, a run would eventually place blocks that a single
        /// click refuses.
        /// </summary>
        private bool CommitPlacement(BlockItem block, Vector3 pos, Quaternion rot, RaycastHit hit,
            bool hasHitContext = true, bool playFeedback = true)
        {
            if (block == null || block.placedPrefab == null) return false;

            var go = Instantiate(block.placedPrefab, pos, rot);
            go.name = block.displayName;

            // 17.19.0-dev: a block that claims ground removes the biome scatter
            // intersecting it. Scatter no longer refuses placements (it is
            // decoration, not structure), so it must also never be left standing
            // inside the new machine. Trees record their harvest through their
            // own OnDestroy, so the stumps stay removed across save/load.
            ClearScatterInsidePlaced(go);

            var placedBelt = go.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
            if (placedBelt != null)
            {
                placedBelt.SetBuildShape(hasHitContext
                    ? ResolveConveyorBuildShape(placedBelt, hit)
                    : ResolveRunBeltShape(placedBelt));
            }

            var placedCable = go.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true);
            if (placedCable != null)
            {
                placedCable.variant = VoxelEngine.Power.EnergyPipeSelection.Variant;
                placedCable.straightLength = VoxelEngine.Power.EnergyPipeSelection.StraightLength;
                placedCable.RebuildVisuals();
                VoxelEngine.Power.PowerCable.RefreshNearbyCables(pos, 6f);
            }

            var placedDataPipe = go.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true);
            if (placedDataPipe != null)
            {
                placedDataPipe.variant = VoxelEngine.Networks.DataPipeSelection.Variant;
                placedDataPipe.straightLength = VoxelEngine.Networks.DataPipeSelection.StraightLength;
                placedDataPipe.RebuildVisuals();
                VoxelEngine.Networks.DataCable.RefreshNearbyDataCables(pos, 6f);
            }

            // Liquid / gas pipe shape (21.2.0): what the ghost showed is what drops. The
            // block is stamped before it is announced, so the first frame of its life
            // already draws the chosen fitting at the chosen length.
            var placedWaterPipe = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (placedWaterPipe != null)
            {
                // One call stamps the selection and redraws, so a ground-placed pipe can
                // never keep the default shape it was built with a frame earlier.
                placedWaterPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
            }
            var placedGasPipe = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
            if (placedGasPipe != null)
            {
                placedGasPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
            }

            var placedRoad = go.GetComponentInChildren<VoxelEngine.Building.AsphaltRoad>(true);
            if (placedRoad != null) placedRoad.RefreshAfterPlacement();

            // Make sure it has a solid collider for future interaction raycasts.
            // Replacement stations may contain only a trigger or disabled collider;
            // fit a fallback to the visible model instead of leaving an interaction
            // gap or a unit box at a stale prefab pivot.
            bool placedStation = go.GetComponentInChildren<VoxelEngine.Crafting.CraftingStation>(true) != null;
            Collider[] authoredColliders = go.GetComponentsInChildren<Collider>(true);
            bool hasEnabledSolidCollider = false;
            for (int i = 0; i < authoredColliders.Length; i++)
            {
                var authoredCollider = authoredColliders[i];
                if (authoredCollider != null && authoredCollider.enabled && !authoredCollider.isTrigger
                    && authoredCollider.gameObject.activeInHierarchy)
                {
                    hasEnabledSolidCollider = true;
                    break;
                }
            }
            if (!hasEnabledSolidCollider && (placedStation || authoredColliders.Length == 0))
            {
                var fallbackCollider = go.AddComponent<BoxCollider>();
                if (placedStation && TryGetRendererBoundsInRoot(go.transform, out Bounds visibleBounds))
                {
                    fallbackCollider.center = visibleBounds.center;
                    Vector3 size = visibleBounds.size;
                    size.x = Mathf.Max(0.15f, size.x);
                    size.y = Mathf.Max(0.15f, size.y);
                    size.z = Mathf.Max(0.15f, size.z);
                    fallbackCollider.size = size;
                }
            }

            var pb = go.GetComponent<PlacedBlock>();
            if (pb == null) pb = go.AddComponent<PlacedBlock>();
            _lastPlacedBlock = pb;
            pb.Item   = block;
            pb.Hp     = block.blockHealth;
            pb.onGrid = gridSnap;
            pb.ownerId = VoxelEngine.Networking.NetworkSession.LocalPlayerId ?? "";

            var payloadReceiver = go.GetComponentInChildren<IPlacedBlockPayloadReceiver>();
            if (payloadReceiver != null && inventory != null)
                payloadReceiver.ApplyPlacedPayload(inventory.ActiveStack);

            // Power pipes/nodes register during Instantiate, before all placement
            // payload has settled. Force one topology refresh after the final pose.
            if (go.GetComponentInChildren<VoxelEngine.Power.PowerNode>(true) != null)
                VoxelEngine.Power.PowerNetworkManager.Instance?.SetDirty();

            // Apply optional texture/material override at runtime.
            if (block.placedMaterial != null || block.texture != null)
            {
                var tex = go.AddComponent<BlockTexturizer>();
                tex.overrideMaterial = block.placedMaterial;
                tex.overrideTexture  = block.texture;
            }

            // Placement is now final and the collider is registered at its snapped
            // pose, so refresh this belt and its neighbours immediately instead of
            // waiting for the periodic connection scan.
            placedBelt?.RefreshTopologyImmediate();
            // Multiplayer: the authority point for item-block placement (14.9.0).
            VoxelEngine.Networking.BlockSync.AnnouncePlaced(pb);

            // One block, one thud and one breath of dust. A run passes playFeedback: false
            // and announces itself once, so ten cells sound like one gesture.
            if (playFeedback) PlacementFeedback.Placed(pos, 1);
            return true;
        }

        // ══════════════════════════════════════════════════════════════════
        //  17.44.0-dev — PLACEMENT FEEL
        //  Alignment, the frozen hologram, runs, and the juice that tells
        //  the player all three are working.
        // ══════════════════════════════════════════════════════════════════

        /// <summary>
        /// Refines a static block's pose inside the frame of what it is aimed at. Only
        /// plain structural blocks take part: anything with a dedicated snap of its own
        /// (conduits, cabled pipes, roads, portal pieces, mounted decals and pivot-anchored
        /// prefabs) owns its pose and is deliberately left untouched.
        /// </summary>
        private void RefineStaticPose(RaycastHit hit, BlockItem block, ref Vector3 pos, ref Quaternion rot)
        {
            if (block == null || hit.collider == null) return;
            var profile = GetStaticPlacementPrefabProfile(block);
            if (profile == null) return;
            // 17.44.2-dev: interior-lattice machines (batteries, furnaces, stations) were
            // excluded from the whole refinement pass, so Ctrl did nothing at all for them
            // and their heading never agreed with the row they were built beside. Their own
            // lattice still owns the POSITION; the frame now owns only the heading.
            bool ownLattice = profile.usesInteriorLattice;
            if (profile.usesDedicatedSnap || profile.isThinConduit || profile.isSurfaceAttachment
                || profile.isPortalPiece || profile.anchorAtPivot)
                return;
            if (VoxelEngine.Building.RoadPaver.IsRoadBlock(block)) return;

            // 17.44.10-dev: THE LATTICE IS LEVEL. Its up used to be the hit normal, so a run
            // laid on a dune was built in a plane tilted with the sand: a "straight" line of
            // blocks climbed away from the player and a "rectangular" deck came out as a
            // skewed staircase. A floor, a dune or a slope is still DOWN as far as a lattice
            // is concerned - only a wall or a ceiling genuinely has its own up.
            Vector3 gravityUp = GravityProvider.GetUp(pos);
            if (gravityUp.sqrMagnitude < 0.0001f) gravityUp = Vector3.up;
            gravityUp.Normalize();

            Vector3 normal = hit.normal.sqrMagnitude > 0.0001f ? hit.normal.normalized : gravityUp;
            Vector3 surfaceUp = Vector3.Dot(normal, gravityUp) > 0.72f ? gravityUp : normal;
            var frame = ResolvePlacementFrame(hit.collider, pos, surfaceUp);
            GhostFrame = frame;
            GhostFrameLabel = frame.label;
            _frameResolvedThisFrame = true;

            // The lattice only quantises where a lattice exists. Natural ground keeps the
            // surface-flush seat it earned in 17.26.0, and a run laid on it is spread by
            // the block's own footprint rather than rounded into the terrain.
            //
            // Ctrl is the exception, and it is the whole point of it: "line me up" has to
            // work when the player is standing beside a wall without aiming at it, and it
            // has to work with the optional grid switched off. G still means "quantise,
            // always"; Ctrl means "quantise onto the thing I am lining up with".
            bool aimedLattice = HasStaticPlacementLatticeHost(hit.collider);
            // 17.50.0-dev: Ctrl quantises onto the RESOLVED frame, whichever layer that
            // frame came from. Aimed at (or standing beside) a structure, the frame is that
            // structure's - the component layer. Out on open ground the frame is the local
            // gravity tangent with a stable world heading - the global layer, so two
            // foundations laid far apart with Ctrl held still meet square. Ctrl used to
            // require a structure frame, so on open ground it lined up with nothing.
            if (!ownLattice && ((gridSnap && aimedLattice) || GridInput.Ctrl))
            {
                float step = PlacementOptions.StepMetres;
                if (step > 0f)
                {
                    Vector3 quantised = PlacementAlign.Quantise(pos, frame, step);
                    if (quantised != pos)
                    {
                        pos = quantised;
                        if (GridInput.Ctrl) GhostAligned = true;
                    }
                }
            }

            // Predictability: a second wall beside the first should face the same way
            // without the player turning it again. Only while the heading is untouched.
            if (!_rotationManual)
            {
                Quaternion inherited = PlacementAlign.InheritRotation(hit.collider, block, rot);
                if (inherited != rot) { rot = inherited; GhostAligned = true; }
            }

            // Ctrl is the alignment modifier, exactly as the brief asks: hold it and the
            // heading snaps onto the aimed structure's cardinals. This still applies after
            // a manual turn - a deliberately pitched or rolled block is left alone by
            // AlignRotation itself, so only the heading is ever touched.
            // 17.44.2-dev: an UNTOUCHED heading now always agrees with the frame, not only
            // while Ctrl is held. A ghost that kept the world tangent's heading while
            // standing on another structure's lattice is what produced a machine sitting at
            // an odd angle beside a square row of them - and, once frozen, a pose the player
            // could not explain. A heading the player turned by hand is still left alone.
            // 17.44.11-dev: align on Ctrl, or when the block is being built AGAINST something.
            // Aligning an untouched ghost to whatever frame happened to resolve is what made
            // the hologram visibly re-orient itself as the player swept the crosshair over
            // open ground: the frame flickers between the world tangent and a neighbour, and
            // the heading followed it. Open ground keeps the heading it had.
            if (GridInput.Ctrl || frame.fromStructure)
            {
                Quaternion aligned = PlacementAlign.AlignRotation(rot, frame);
                if (aligned != rot) { rot = aligned; GhostAligned = true; }
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  17.44.1-dev — ALIGNMENT AT A DISTANCE
        //  Ctrl used to line the ghost up with whatever the crosshair was on.
        //  Standing beside a wall and aiming at the grass in front of it
        //  therefore lined up with nothing, which read as "Ctrl does not work
        //  unless I am right on top of another block" - or, if the aim was on a
        //  block, as "Ctrl only works with G on".
        // ══════════════════════════════════════════════════════════════════

        /// <summary>Far enough to line up with the wall beside you, close enough that a
        /// distant factory never grabs the ghost.</summary>
        private const float StructureSearchRadius = 8f;

        private static readonly Collider[] s_structureProbe = new Collider[64];
        private PlacementFrame _nearbyFrame;
        private Vector3 _nearbyFrameAnchor;
        private float _nearbyFrameExpiry;

        /// <summary>
        /// The frame the ghost is being placed in: first what the aim hit, then - when the
        /// aim found nothing but ground - the nearest structure within arm's reach of it.
        /// </summary>
        private PlacementFrame ResolvePlacementFrame(Collider aimed, Vector3 at, Vector3 surfaceUp)
        {
            var frame = PlacementAlign.Resolve(aimed, surfaceUp, at);
            if (frame.fromStructure) return frame;
            return TryResolveNearbyStructureFrame(at, surfaceUp, out var nearby) ? nearby : frame;
        }

        /// <summary>
        /// The frame of the nearest placed structure around the ghost, cached for a tenth of
        /// a second so the probe costs nothing while the player drags a run.
        /// </summary>
        private bool TryResolveNearbyStructureFrame(Vector3 at, Vector3 surfaceUp, out PlacementFrame frame)
        {
            frame = default;
            if (!GridInput.Ctrl && !gridSnap) return false;

            if (Time.unscaledTime < _nearbyFrameExpiry && (at - _nearbyFrameAnchor).sqrMagnitude < 0.36f)
            {
                frame = _nearbyFrame;
                return frame.fromStructure;
            }

            _nearbyFrameAnchor = at;
            _nearbyFrameExpiry = Time.unscaledTime + 0.12f;
            _nearbyFrame = default;

            Transform best = null;
            string bestLabel = "BLOCK";
            float bestDistance = float.MaxValue;

            int count = Physics.OverlapSphereNonAlloc(at, StructureSearchRadius, s_structureProbe,
                ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var collider = s_structureProbe[i];
                if (collider == null) continue;

                Transform host = null;
                string label = "BLOCK";
                var placed = collider.GetComponentInParent<PlacedBlock>();
                if (placed != null) host = placed.transform;
                else
                {
                    var tiered = collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
                    if (tiered != null) { host = tiered.transform; label = "DECK"; }
                }
                if (host == null) continue;

                float distance = (host.position - at).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = host;
                bestLabel = label;
            }

            if (best == null) return false;
            frame = PlacementAlign.Host(best, surfaceUp, bestLabel);
            _nearbyFrame = frame;
            return frame.fromStructure;
        }

        /// <summary>
        /// Freeze / release the hologram (BuildLock, V by default) and apply nudges.
        /// Runs after the aim so a locked pose always wins.
        /// </summary>
        private void HandlePlacementLock()
        {
            if (!HoldingBlock || _ghost == null || _ghostItem == null)
            {
                if (PlacementLock.IsLocked) PlacementLock.Unlock();
                return;
            }

            if (GameSettings.WasPressed(InputAction.BuildLock))
            {
                if (PlacementLock.Matches(_ghostItem)) PlacementLock.Unlock();
                // Capture the transform the player is looking at RIGHT NOW. The published
                // statics are one frame behind, and freezing onto a pose the ghost has
                // already left is how a frozen hologram could appear to jump or turn.
                else if (GhostValid) PlacementLock.Lock(_ghostItem,
                    _ghost.transform.position, _ghost.transform.rotation,
                    GhostFrame.valid ? GhostFrame : PlacementFrame.FromUp(
                        _ghost.transform.position, GravityProvider.GetUp(_ghost.transform.position),
                        "LOCK", false));
                else
                    VoxelEngine.UI.BuildFeedbackHud.Show("Nothing to freeze",
                        "The hologram has to be on a valid cell before it can be locked.",
                        _ghostItem.icon, VoxelEngine.UI.UITheme.AccentAmber);
            }

            if (!PlacementLock.IsLocked || !PlacementLock.Matches(_ghostItem)) return;

            // 17.45.0-dev: a nudge is a LATTICE step - one axis of the frozen pose, chosen by
            // whichever axis that screen direction points at, so it can never zigzag. Shift
            // moves a whole cell of this block's own row (its measured pitch), which is how a
            // frozen machine is dropped exactly where the next one in a run would sit.
            Vector3 nudgePitch = PatternPitch(_ghostItem, PlacementLock.Rotation,
                PlacementLock.Frame.valid ? PlacementLock.Frame : GhostFrame);
            PlacementLock.Tick(_ghostItem, Mathf.Max(0.25f, PlacementOptions.StepMetres), nudgePitch,
                shootCamera != null ? shootCamera.transform : null);

            // The frozen pose IS the preview from here on.
            _ghost.SetActive(true);
            _ghost.transform.SetPositionAndRotation(PlacementLock.Position, PlacementLock.Rotation);
            GhostAimPosition = PlacementLock.Position;
            GhostAimRotation = PlacementLock.Rotation;
            if (PlacementLock.Position != GhostPosition)
                PlacementFeedback.Snap(PlacementLock.Position, 1);

            bool valid = IsPlacementValid(PlacementLock.Position, _ghostItem, PlacementLock.Rotation,
                out var refusal);
            ApplyGhostMaterialIfChanged(valid ? _ghostMaterialValid : _ghostMaterialInvalid);
            if (!valid) ShowPlacementRefusal(_ghostItem, refusal, force: false);
        }

        /// <summary>
        /// Publishes the pose the hologram actually ended up in, for the assist card and
        /// the lattice. Also fires the snap clink when the cell changes.
        /// </summary>
        private void SyncGhostStatics()
        {
            GridSnapActive = gridSnap;
            if (_ghost == null || _ghostItem == null)
            {
                // 17.44.1-dev: the assist card reads HeldBlockItem, so it has to be
                // cleared here as well as in HideGhost - an empty hand must put the
                // card away, not leave the last block's pose on screen.
                HeldBlockItem = null;
                GhostValid = false;
                GhostAligned = false;
                GhostFrame = default;
                GhostFrameLabel = string.Empty;
                PatternPreviewCount = 0;
                GhostAimPosition = GhostPosition;
                PlacementLattice.Hide();
                return;
            }

            HeldBlockItem = _ghostItem;
            GhostBlockSize = FootprintSize(_ghostItem);
            GhostPosition = _ghost.transform.position;
            GhostRotation = _ghost.transform.rotation;
            GhostValid = _appliedGhostMaterial == _ghostMaterialValid;
            if (!_frameResolvedThisFrame)
            {
                GhostFrame = PlacementFrame.FromUp(GhostPosition, GravityProvider.GetUp(GhostPosition),
                    "GROUND", false);
                GhostFrameLabel = GhostFrame.label;
            }
            GhostUp = GhostFrame.valid ? GhostFrame.up : GravityProvider.GetUp(GhostPosition);

            // A clink when the hologram changes CELL, not when it moves a millimetre: the
            // sound marks a snap point, and marking every frame would be a rattle.
            if (GhostValid && gridSnap && !PlacementLock.IsLocked)
            {
                float step = Mathf.Max(0.25f, PlacementOptions.StepMetres);
                Vector3 cell = new(Mathf.Round(GhostPosition.x / step), Mathf.Round(GhostPosition.y / step),
                    Mathf.Round(GhostPosition.z / step));
                if (cell != _lastSnapCell)
                {
                    if (_lastSnapCell.x < float.PositiveInfinity) PlacementFeedback.Snap(GhostPosition);
                    _lastSnapCell = cell;
                }
            }

            bool showLattice = gridSnap && PlacementOptions.StepMetres > 0f
                && PlacementOptions.IsPatternEligible(_ghostItem);
            if (showLattice)
            {
                // The lattice IS the alignment guide: cyan on the plain lattice, green the
                // moment Ctrl or a neighbouring structure is lining the ghost up, red when
                // the cell refuses. One surface, three answers, no extra geometry.
                Color tint = !GhostValid
                    ? new Color(0.92f, 0.34f, 0.24f, 0.13f)
                    : GhostAligned
                        ? new Color(0.30f, 0.95f, 0.55f, 0.22f)
                        : new Color(0.30f, 0.80f, 0.96f, 0.16f);
                PlacementLattice.Show(GhostPosition, GhostFrame, PlacementOptions.StepMetres, tint);
            }
            else PlacementLattice.Hide();
        }

        /// <summary>
        /// 17.44.1-dev: how far apart a run's cells sit. The lattice says where a cell
        /// STARTS; it says nothing about how much room the block standing on it needs. A
        /// 2.4 m machine stepped 1 m overlaps its neighbour by 1.4 m, which is what made a
        /// run of foundations or machinery read as one clump of ghosts.
        ///
        /// The measurement goes through the same prefab projection helper the snap code
        /// uses. Measuring a prefab with <c>Collider.bounds</c> looks equivalent and is not:
        /// a prefab asset is not in the physics world, so those bounds come back empty and
        /// the footprint silently collapses to the lattice. That is exactly how a fix for
        /// this could pass review and change nothing on screen.
        /// </summary>
        private Vector3 PatternPitch(BlockItem block, Quaternion rotation, in PlacementFrame frame)
        {
            float lattice = Mathf.Max(0.25f, PlacementOptions.StepMetres);
            Vector3 axisRight = frame.valid ? frame.right : Vector3.right;
            Vector3 axisUp = frame.valid ? frame.up : Vector3.up;
            Vector3 axisForward = frame.valid ? frame.forward : Vector3.forward;

            if (block != null && block == _pitchBlock && rotation == _pitchRotation
                && Mathf.Approximately(lattice, _pitchLattice)
                && axisRight == _pitchAxisRight && axisForward == _pitchAxisForward)
                return _pitchValue;

            var pitch = new Vector3(lattice, lattice, lattice);
            if (block != null && block.placedPrefab != null)
            {
                var profile = GetStaticPlacementPrefabProfile(block);
                if (profile != null)
                {
                    pitch.x = Mathf.Clamp(FrameExtent(block, profile, rotation, axisRight), lattice, MaxPatternPitch);
                    pitch.y = Mathf.Clamp(FrameExtent(block, profile, rotation, axisUp), lattice, MaxPatternPitch);
                    pitch.z = Mathf.Clamp(FrameExtent(block, profile, rotation, axisForward), lattice, MaxPatternPitch);
                }
            }

            // 2 cm of air: flushed cells touch, never interpenetrate.
            var value = pitch + Vector3.one * PatternGap;

            _pitchBlock = block;
            _pitchRotation = rotation;
            _pitchLattice = lattice;
            _pitchAxisRight = axisRight;
            _pitchAxisForward = axisForward;
            _pitchValue = value;
            return value;
        }

        private BlockItem _pitchBlock;
        private Quaternion _pitchRotation;
        private float _pitchLattice = -1f;
        private Vector3 _pitchAxisRight = Vector3.right;
        private Vector3 _pitchAxisForward = Vector3.forward;
        private Vector3 _pitchValue = Vector3.one;

        private const float PatternGap = 0.02f;

        /// <summary>The widest a run cell is ever pitched, whatever a prefab claims.</summary>
        private const float MaxPatternPitch = 6f;

        /// <summary>
        /// The block's own extent along one frame axis, in metres - measured from the VISIBLE
        /// model in the prefab's root space, cached once per item.
        ///
        /// 17.44.11-dev: this walked every collider in the prefab on every call, and a
        /// prefab's collider set is not its footprint: one machine reported 4.9 m, 5.6 m and
        /// 24.5 m on different axes, which is how a one-metre nudge and a four-cell deck both
        /// came out wrong. Renderer bounds are the model the player sees, they are valid on a
        /// prefab asset, and they cost one transform per call once cached.
        /// </summary>
        private float FrameExtent(BlockItem block, StaticPlacementPrefabProfile profile,
            Quaternion rotation, Vector3 axis)
        {
            if (block == null || block.placedPrefab == null) return 0f;

            if (!_footprintCache.TryGetValue(block, out Vector3 size))
            {
                size = Vector3.zero;
                if (TryGetPrefabModelBounds(block.placedPrefab, out Bounds visible))
                    size = visible.size;

                // 17.44.15-dev: THE WIDEST OF MODEL AND SOLID. Cells are spaced by this size
                // and each cell is checked by a probe at its own centre, so if a collider
                // reaches further than the mesh the next cell's centre lands INSIDE the
                // previous machine and the probe refuses it - which is precisely the run
                // that draws seven cells and builds four. A collider is only trusted up to
                // twice the model plus half a metre: one machine reports a twenty-four metre
                // collider, which is a proximity volume, not a footprint.
                var prefab = block.placedPrefab;
                var colliders = prefab.GetComponentsInChildren<Collider>(true);
                if (colliders != null && colliders.Length > 0)
                {
                    Vector3 solid = Vector3.zero;
                    if (TryGetPrefabColliderProjectionRange(prefab, colliders, Quaternion.identity,
                            Vector3.right, out float minX, out float maxX))
                        solid.x = maxX - minX;
                    if (TryGetPrefabColliderProjectionRange(prefab, colliders, Quaternion.identity,
                            Vector3.up, out float minY, out float maxY))
                        solid.y = maxY - minY;
                    if (TryGetPrefabColliderProjectionRange(prefab, colliders, Quaternion.identity,
                            Vector3.forward, out float minZ, out float maxZ))
                        solid.z = maxZ - minZ;

                    // The loop index is deliberately not called "axis": this method's
                    // parameter already owns that name, and a nested declaration of it is a
                    // compile error (CS0136).
                    for (int component = 0; component < 3; component++)
                    {
                        float model = component == 0 ? size.x : component == 1 ? size.y : size.z;
                        float limit = model > 0.0001f ? model * 2f + 0.5f : 12f;
                        if (solid[component] > limit)
                            solid[component] = model > 0.0001f ? model : limit;
                    }
                    size = Vector3.Max(size, solid);
                }

                if (size.sqrMagnitude < 0.0001f) size = Vector3.one;
                _footprintCache[block] = size;
            }

            // Project the root-space box onto the axis, exactly as a rotated box would.
            Vector3 x = rotation * Vector3.right;
            Vector3 y = rotation * Vector3.up;
            Vector3 z = rotation * Vector3.forward;
            float extent = Mathf.Abs(Vector3.Dot(axis, x)) * size.x
                         + Mathf.Abs(Vector3.Dot(axis, y)) * size.y
                         + Mathf.Abs(Vector3.Dot(axis, z)) * size.z;
            return float.IsNaN(extent) || float.IsInfinity(extent) ? 0f : extent;
        }

        /// <summary>The block's measured root-space model size, for the assist card. Goes
        /// through <see cref="FrameExtent"/> once so it shares the footprint cache.</summary>
        private Vector3 FootprintSize(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return Vector3.one;
            if (_footprintCache.TryGetValue(block, out Vector3 cached)) return cached;
            FrameExtent(block, GetStaticPlacementPrefabProfile(block), Quaternion.identity, Vector3.right);
            return _footprintCache.TryGetValue(block, out cached) ? cached : Vector3.one;
        }

        private readonly System.Collections.Generic.Dictionary<BlockItem, Vector3> _footprintCache = new();

        /// <summary>
        /// Press, drag, release: SPAN / PILLAR / DECK / WALL. The press drops the anchor, the drag
        /// grows the plan, the release builds it. SINGLE never enters this method's body, so
        /// the classic click-to-place path is untouched.
        /// </summary>
        private void HandlePlacementPattern()
        {
            var block = _ghostItem;
            bool wantsRun = block != null
                            && _ghost != null
                            && PlacementOptions.IsMultiPlace
                            && PlacementOptions.IsPatternEligible(block)
                            && !PlacementLock.IsLocked
                            && !VoxelEngine.UI.RadialWheelController.AnyOpen;

            if (!wantsRun)
            {
                if (_patternActive) CancelPattern();
                // A frozen hologram cannot drag a run, and a multi-pattern selected while
                // frozen used to do nothing at all, silently. Say why, once per press.
                if (PlacementLock.IsLocked && GameSettings.WasPressed(InputAction.Build)
                    && PlacementOptions.IsMultiPlace && PlacementOptions.IsPatternEligible(block))
                    VoxelEngine.UI.BuildFeedbackHud.Show("Hologram is frozen",
                        "A frozen hologram places one block. Release the lock with " +
                        GameSettings.GetKey(InputAction.BuildLock) + " to lay a run.",
                        null, VoxelEngine.UI.UITheme.AccentAmber);
                return;
            }

            if (_ghostConveyor != null)
                SetConveyorGhostShape(_ghost, _ghostConveyor, ResolveRunBeltShape(_ghostConveyor),
                    _appliedGhostMaterial ?? _ghostMaterialValid);

            bool held = GameSettings.IsHeld(InputAction.Build);

            if (!_patternActive)
            {
                // 17.44.6-dev: a press EDGE arms even when the level check cannot see it
                // (a click shorter than a frame, or an input backend that reports the press
                // and the release together). Without this, a quick click in a pattern mode
                // could be claimed by the pattern and never answer it.
                bool pressed = GameSettings.WasPressed(InputAction.Build);
                bool pressedEdge = held && !_buildWasHeld;

                // 17.44.7-dev: arm on a freshly computed answer, not on the published
                // GhostValid flag. That flag only says which material the ghost is wearing,
                // and a ghost can be wearing the valid material for a frame while the probe
                // that matters refuses the cell - which read as "the run silently does not
                // exist" while a single click, which re-checks for itself, still worked.
                // The refusal itself is not needed here: the ghost is already wearing the
                // invalid tint and the toast has already said why, so the reason is discarded.
                bool armable = false;
                if (_ghost != null)
                    armable = IsPlacementValid(GhostAimPosition, block, GhostAimRotation, out _);
                if (!((pressedEdge || pressed) && armable))
                {
                    // A press on a cell the click would refuse arms nothing; the ghost is
                    // already red and the refusal toast already explains why.
                    return;
                }

                _patternActive = true;
                _patternAnchorPosition = GhostAimPosition;
                _patternAnchorRotation = GhostAimRotation;
                _patternAnchorFrame = GhostFrame;
                ResolvePlanAxes();

                // 17.50.0-dev: the anchor keeps the ghost's own rotation, wall included. The
                // wall pattern used to re-pose its cells to face the camera heading, which
                // quietly turned machines the player had already oriented by hand. A wall is
                // a sheet of the block AS AIMED, laid along a stated run and up - the player
                // turns the block, the pattern only multiplies it.

                _patternSignature = -1;
                PlacementFeedback.Snap(GhostPosition, 1);
                return;
            }

            float step = Mathf.Max(0.25f, PlacementOptions.StepMetres);
            int budget = Mathf.Min(PlacementOptions.MaxCells, Mathf.Max(1, AvailableCount(block)));

            // ── 17.50.0-dev: EVERY PATTERN STATES ITS OWN PLANE. ─────────────────────
            // DECK: side + depth in the gravity plane, measured where the view ray meets
            // that flat plane through the anchor - so it grows forward and back exactly
            // as it grows left and right, and no surface under the crosshair can stand it
            // up. WALL: the current run axis + gravity up, measured where the ray meets
            // that vertical sheet; the run may turn from side to depth mid-gesture when
            // the player walks around the anchor, with no restart. SPAN and PILLAR keep
            // the aim and pitch rules they already had.
            if (PlacementOptions.Pattern == PlacementPattern.Wall) UpdateWallRunFromView();

            Vector3 pitch;
            var plane = default(DeckPlane);

            if (PlacementOptions.Pattern == PlacementPattern.Pillar)
            {
                // A pillar rises along gravity, so its cells are spaced by this block's
                // height along gravity - not along a borrowed frame's up (17.45.0-dev).
                pitch = PatternPitch(block, _patternAnchorRotation,
                    PlacementFrame.FromUp(_patternAnchorPosition,
                        GravityProvider.GetUp(_patternAnchorPosition), "PILLAR", false));
                _patternAim = GhostAimPosition;
                _patternStanding = false;
                _patternPlaneNormal = _planUp;
                PatternPlaneLabel = "STACK · UP";
            }
            else if (PlacementOptions.Pattern == PlacementPattern.Wall && _hasPlanAxes)
            {
                Vector3 run = WallRunAxis();
                Vector3 wallNormal = WallPlaneNormal();
                pitch = PlanPitch(block, _patternAnchorRotation, run, _planUp, wallNormal);
                plane = new DeckPlane
                {
                    valid = true,
                    axisA = run,
                    axisB = _planUp,
                    pitchA = pitch.x,
                    pitchB = pitch.y,
                };
                _planAxisA = run;
                _planAxisB = _planUp;
                _planSpacingA = Mathf.Max(step, plane.pitchA) * 1.04f + 0.12f;
                _planSpacingB = Mathf.Max(step, plane.pitchB) * 1.04f + 0.12f;
                _patternAim = StandingAimPoint();
                _patternStanding = true;
                _patternPlaneNormal = wallNormal;
                PatternPlaneLabel = _wallRunIsDepth
                    ? "VERTICAL · DEPTH + UP"
                    : "VERTICAL · SIDE + UP";
            }
            else if (PlacementOptions.Pattern == PlacementPattern.Deck && _hasPlanAxes)
            {
                pitch = PlanPitch(block, _patternAnchorRotation, _planSide, _planUp, _planDepth);
                plane = new DeckPlane
                {
                    valid = true,
                    axisA = _planSide,
                    axisB = _planDepth,
                    pitchA = pitch.x,
                    pitchB = pitch.z,
                };
                _planAxisA = _planSide;
                _planAxisB = _planDepth;
                _planSpacingA = Mathf.Max(step, plane.pitchA) * 1.04f + 0.12f;
                _planSpacingB = Mathf.Max(step, plane.pitchB) * 1.04f + 0.12f;
                _patternAim = FlatAimPoint();
                _patternStanding = false;
                _patternPlaneNormal = _planUp;
                PatternPlaneLabel = "FLAT · SIDE + DEPTH";
            }
            else
            {
                // SPAN - and the belt-and-braces path if plan axes ever failed to resolve,
                // where the planner's own pattern-stated fallback takes over.
                pitch = PatternPitch(block, _patternAnchorRotation, _patternAnchorFrame);
                _patternAim = GhostAimPosition;
                _patternStanding = PlacementOptions.Pattern == PlacementPattern.Wall;
                _patternPlaneNormal = _planUp;
                PatternPlaneLabel = PlacementOptions.Pattern == PlacementPattern.Span
                    ? "LINE"
                    : PlacementOptions.PatternName(PlacementOptions.Pattern);
            }
            PatternStandsUp = _patternStanding;

            int planned = PlacementPatternPlanner.Build(
                PlacementOptions.Pattern, _patternAnchorFrame,
                _patternAnchorPosition, _patternAnchorRotation,
                _patternAim, step, pitch, budget, _plannedCells, plane);
            PatternPreviewCount = planned;
            PublishPlanSize(planned);

            // 17.45.0-dev: a plan on OPEN GROUND is seated as ONE rigid move (see
            // SeatPlanOnGround), so a deck stays square on a dune and a pillar is never
            // pushed back down onto the ground it was built to rise from.
            //
            // A WALL is never seated: dropping a vertical sheet's cells onto the ground
            // under them would fold it flat. Every other pattern keeps its seating.
            if (!_patternAnchorFrame.fromStructure && !PlanStandsUp())
                SeatPlanOnGround(_plannedCells, block);

            ShowPatternPreview(_plannedCells, block);

            // 17.44.3-dev: while a run is armed the hologram IS the tip of it. The player
            // drags with the ghost, and a run that leaves the ghost hovering at the
            // crosshair while separate previews appear behind it reads as a ghost that
            // "does not make it" to where the block lands - especially with a machine whose
            // model is much bigger than one lattice cell.
            if (planned > 0)
            {
                var tip = _plannedCells[planned - 1];
                _ghost.SetActive(true);
                _ghost.transform.SetPositionAndRotation(tip.position, tip.rotation);
            }

            if (held) return;

            // 17.44.7-dev: a run that planned nothing still commits its anchor. A click in
            // a pattern mode must never be able to do nothing at all.
            if (_plannedCells.Count == 0)
            {
                _plannedCells.Add(new PlacementCell
                {
                    position = _patternAnchorPosition,
                    rotation = _patternAnchorRotation,
                });
                PatternPreviewCount = 1;
            }

            // Released: build the plan, anchor first.
            int built = CommitRun(block);
            CancelPattern();
            if (built > 0) PlacementFeedback.Placed(_patternAnchorPosition, built);
        }

        /// <summary>Positions the run's preview bodies. Rebuilt only when the plan changes.</summary>
        private void ShowPatternPreview(System.Collections.Generic.List<PlacementCell> cells, BlockItem block)
        {
            if (cells == null || block == null || block.placedPrefab == null) return;

            // ── 17.44.3-dev: THE POOL BELONGS TO ONE ITEM ─────────────────────────
            // The preview bodies used to be created once and reused forever, so a run of
            // batteries was drawn with whatever block the player had spanned before - the
            // previews showed the last block, the commit built the right one. The pool is
            // now tied to the item it was built from and is thrown away when that changes.
            if (_patternGhostItem != block)
            {
                for (int i = 0; i < _patternGhosts.Count; i++)
                    if (_patternGhosts[i] != null) Destroy(_patternGhosts[i]);
                _patternGhosts.Clear();
                _patternGhostBelts.Clear();
                _patternGhostItem = block;
                _patternSignature = -1;
            }

            // The LAST cell of a run is drawn by the hologram itself (see
            // HandlePlacementPattern), so the pool only ever carries the cells behind it.
            int wanted = Mathf.Clamp(cells.Count - 1, 0, MaxPatternPreviews);
            int signature = wanted * 92821;
            for (int i = 0; i < wanted; i++)
                signature = signature * 31 + Mathf.RoundToInt(
                    cells[i].position.x * 10f + cells[i].position.y * 97f + cells[i].position.z * 769f);
            var runShape = _ghostConveyor != null
                ? ResolveRunBeltShape(_ghostConveyor)
                : VoxelEngine.Simulation.ConveyorShape.Straight;
            if (_ghostConveyor != null) signature = signature * 31 + (int)runShape;
            if (signature == _patternSignature) return;
            _patternSignature = signature;

            // One validity pass per PLAN, not per frame: a full placement probe per preview
            // cell ran twelve times a frame while the player dragged, which cost roughly
            // forty frames a second on a busy field (17.44.11-dev).
            _plannedValid = true;
            for (int i = 0; i < wanted; i++)
            {
                _surfaceAttachmentHost = null;
                _deckSnapHost = null;
                if (IsPlacementValid(cells[i].position, block, cells[i].rotation, out _))
                    continue;
                _plannedValid = false;
                break;
            }

            while (_patternGhosts.Count < Mathf.Min(wanted, MaxPatternPreviews))
            {
                GameObject preview;
                try
                {
                    IsCreatingGhost = true;
                    preview = Instantiate(block.placedPrefab);
                }
                finally
                {
                    IsCreatingGhost = false;
                }
                if (preview == null) break;
                preview.name = "BuildRunGhost";
                _patternGhosts.Add(preview);
                _patternGhostBelts.Add(_ghostConveyor != null
                    ? preview.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true) : null);
                EnsureGhostVisual(preview, block);
                StripGhost(preview, _ghostMaterialValid);
            }

            for (int i = 0; i < _patternGhosts.Count; i++)
            {
                var ghost = _patternGhosts[i];
                if (ghost == null) continue;
                bool used = i < wanted;
                if (ghost.activeSelf != used) ghost.SetActive(used);
                if (!used) continue;
                if (_ghostConveyor != null)
                    SetConveyorGhostShape(ghost, _patternGhostBelts[i], runShape,
                        _plannedValid ? _ghostMaterialValid : _ghostMaterialInvalid);
                ghost.transform.SetPositionAndRotation(cells[i].position, cells[i].rotation);
                ApplyGhostMaterialIfChangedTo(ghost, _plannedValid ? _ghostMaterialValid : _ghostMaterialInvalid);
            }
        }

        /// <summary>
        /// Seats a whole floor plan on the surface under it as ONE rigid move, leaving cell 0
        /// (the anchor, already seated by the aim) untouched.
        ///
        /// 17.45.0-dev: this used to drop every cell onto the ground under its OWN centre.
        /// Two things were wrong with that. A PILLAR was seated too, so a vertical stack of
        /// six cells was pushed down onto the floor beneath it and collapsed into one block
        /// - "no blocks can be placed upwards". And a DECK was seated cell by cell, so on a
        /// dune every slab found a different height and the rectangle came out as a ragged,
        /// lopsided scatter instead of a deck. A floor plan is rigid: the whole plan moves
        /// by the single highest seat under it, so a deck stays flat, square and level, and
        /// the cells keep the exact spacing the planner gave them.
        ///
        /// A plan with nothing under it at all is left exactly where the aim put it.
        /// </summary>
        /// <summary>
        /// True when the current plan is a VERTICAL plane - a deck dragged up a face rather
        /// than across the ground. Such a plan is never re-seated onto the floor.
        /// </summary>
        /// <summary>The aim this frame's plan was measured against.</summary>
        private Vector3 _patternAim;

        /// <summary>
        /// True while the armed plan is a WALL - the only standing pattern since
        /// 17.50.0-dev. A DECK is flat by selection, so nothing has to infer this from
        /// whatever surface happened to be under the crosshair.
        /// </summary>
        public static bool PatternStandsUp { get; private set; }

        /// <summary>
        /// Resolves the armed gesture's two horizontal candidate axes and its up. The
        /// pattern alone decides how they are used; this method only agrees on which
        /// way "side", "depth" and "up" are for the anchor the press landed on.
        /// </summary>
        /// <summary>
        /// The two horizontal axes a flat or vertical plan may use, in a stated order of
        /// trust: the anchor frame when it stands on gravity (a structure the player is
        /// lining up with), then the anchor block's own heading, then the local gravity
        /// tangent. Both axes are flattened onto the gravity plane and squared to each
        /// other, so a frame borrowed from a vertical surface can never hand a DECK a
        /// vertical axis - that borrowed frame is what stood decks up.
        /// </summary>
        private static bool TryPlanAxes(Vector3 at, Quaternion anchorRotation,
            in PlacementFrame frame, out Vector3 side, out Vector3 depth, out Vector3 up)
        {
            up = GravityProvider.GetUp(at);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            up.Normalize();
            side = Vector3.right;
            depth = Vector3.forward;

            for (int source = 0; source < 3; source++)
            {
                Vector3 a;
                Vector3 b;
                if (source == 0)
                {
                    if (!frame.valid || Vector3.Dot(frame.up, up) <= 0.72f) continue;
                    a = frame.right;
                    b = frame.forward;
                }
                else if (source == 1)
                {
                    a = anchorRotation * Vector3.right;
                    b = anchorRotation * Vector3.forward;
                }
                else
                {
                    var ground = PlacementFrame.FromUp(at, up, "PLAN", false);
                    a = ground.right;
                    b = ground.forward;
                }

                a = Vector3.ProjectOnPlane(a, up);
                b = Vector3.ProjectOnPlane(b, up);
                if (a.sqrMagnitude < 0.0001f) continue;
                side = a.normalized;

                depth = b.sqrMagnitude > 0.0001f
                    ? b - side * Vector3.Dot(b, side)
                    : Vector3.zero;
                if (depth.sqrMagnitude < 0.0001f) depth = Vector3.Cross(side, up);
                if (depth.sqrMagnitude < 0.0001f) continue;
                depth.Normalize();
                if (b.sqrMagnitude > 0.0001f && Vector3.Dot(depth, b) < 0f) depth = -depth;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Resolves the armed plan's axes at the press and picks a wall's first run: the
        /// sheet the camera is actually facing. From the front of a block that is side +
        /// up; from its side, depth + up. The run is NOT frozen - see
        /// <see cref="UpdateWallRunFromView"/>.
        /// </summary>
        private void ResolvePlanAxes()
        {
            _hasPlanAxes = TryPlanAxes(_patternAnchorPosition, _patternAnchorRotation,
                _patternAnchorFrame, out _planSide, out _planDepth, out _planUp);
            if (!_hasPlanAxes)
            {
                _planSide = Vector3.right;
                _planDepth = Vector3.forward;
                _planUp = Vector3.up;
                _hasPlanAxes = true;
            }

            _patternStanding = PlacementOptions.Pattern == PlacementPattern.Wall;
            _patternPlaneNormal = _planUp;
            _wallRunIsDepth = false;

            if (_patternStanding)
            {
                var camera = shootCamera != null ? shootCamera : Camera.main;
                Vector3 camForward = camera != null
                    ? Vector3.ProjectOnPlane(camera.transform.forward, _planUp)
                    : Vector3.zero;
                if (camForward.sqrMagnitude > 0.0001f)
                {
                    camForward.Normalize();
                    float sideScore = Mathf.Abs(Vector3.Dot(camForward, _planDepth));
                    float depthScore = Mathf.Abs(Vector3.Dot(camForward, _planSide));
                    _wallRunIsDepth = depthScore > sideScore;
                }
                _patternPlaneNormal = WallPlaneNormal();
            }

            PatternStandsUp = _patternStanding;
            PatternPlanSize = new Vector2Int(1, 1);
            PatternPlaneLabel = PlacementOptions.Pattern switch
            {
                PlacementPattern.Deck => "FLAT · SIDE + DEPTH",
                PlacementPattern.Wall => _wallRunIsDepth
                    ? "VERTICAL · DEPTH + UP"
                    : "VERTICAL · SIDE + UP",
                PlacementPattern.Pillar => "STACK · UP",
                PlacementPattern.Span => "LINE",
                _ => string.Empty,
            };
        }

        /// <summary>The horizontal axis a wall currently runs along.</summary>
        private Vector3 WallRunAxis() => _wallRunIsDepth ? _planDepth : _planSide;

        /// <summary>The axis a wall faces along (the normal of its sheet).</summary>
        private Vector3 WallPlaneNormal() => _wallRunIsDepth ? _planSide : _planDepth;

        /// <summary>
        /// Lets a wall's run turn while the gesture is still held. The run is whichever
        /// sheet the camera faces; when the player walks around the anchor far enough
        /// that the OTHER sheet is the one facing them - with a dead band around the
        /// diagonal so it can never flicker - the run turns with a snap click and a new
        /// plane label on the assist card. No release, no restart: start a wall at the
        /// front of a block, step to its side, and the same drag now runs in depth.
        /// </summary>
        private void UpdateWallRunFromView()
        {
            if (!_patternActive || !_hasPlanAxes) return;
            var camera = shootCamera != null ? shootCamera : Camera.main;
            if (camera == null) return;

            Vector3 camForward = Vector3.ProjectOnPlane(camera.transform.forward, _planUp);
            if (camForward.sqrMagnitude < 0.04f) return;
            camForward.Normalize();

            float sideScore = Mathf.Abs(Vector3.Dot(camForward, _planDepth));
            float depthScore = Mathf.Abs(Vector3.Dot(camForward, _planSide));
            float current = _wallRunIsDepth ? depthScore : sideScore;
            float other = _wallRunIsDepth ? sideScore : depthScore;
            if (other > current + 0.18f && other > 0.55f)
            {
                _wallRunIsDepth = !_wallRunIsDepth;
                _patternPlaneNormal = WallPlaneNormal();
                _patternSignature = -1;
                PlacementFeedback.Snap(_patternAnchorPosition, 1);
            }
        }

        /// <summary>
        /// The block's own extent along three stated axes, read as (x, y, z) in the
        /// caller's order. Measured along the axes themselves, so a block deeper than
        /// it is wide can never pitch a plan's width by its depth.
        /// </summary>
        private Vector3 PlanPitch(BlockItem block, Quaternion rotation,
            Vector3 axisX, Vector3 axisY, Vector3 axisZ)
        {
            float lattice = Mathf.Max(0.25f, PlacementOptions.StepMetres);
            var profile = GetStaticPlacementPrefabProfile(block);
            return new Vector3(
                Mathf.Clamp(FrameExtent(block, profile, rotation, axisX), lattice, MaxPatternPitch),
                Mathf.Clamp(FrameExtent(block, profile, rotation, axisY), lattice, MaxPatternPitch),
                Mathf.Clamp(FrameExtent(block, profile, rotation, axisZ), lattice, MaxPatternPitch))
                + Vector3.one * PatternGap;
        }

        /// <summary>States the built plan's size in cells for the assist card, measured
        /// from the cells themselves so the card can never disagree with the preview.</summary>
        private void PublishPlanSize(int planned)
        {
            if (planned <= 0)
            {
                PatternPlanSize = Vector2Int.zero;
                return;
            }

            var pattern = PlacementOptions.Pattern;
            if (pattern != PlacementPattern.Deck && pattern != PlacementPattern.Wall)
            {
                PatternPlanSize = new Vector2Int(planned, 1);
                return;
            }

            float maxA = 0f;
            float maxB = 0f;
            for (int i = 0; i < _plannedCells.Count; i++)
            {
                Vector3 d = _plannedCells[i].position - _patternAnchorPosition;
                maxA = Mathf.Max(maxA, Mathf.Abs(Vector3.Dot(d, _planAxisA)));
                maxB = Mathf.Max(maxB, Mathf.Abs(Vector3.Dot(d, _planAxisB)));
            }
            int countA = Mathf.Clamp(
                Mathf.RoundToInt(maxA / Mathf.Max(0.01f, _planSpacingA)) + 1,
                1, PlacementOptions.MaxDeckSide);
            int countB = Mathf.Clamp(
                Mathf.RoundToInt(maxB / Mathf.Max(0.01f, _planSpacingB)) + 1,
                1, PlacementOptions.MaxDeckSide);
            PatternPlanSize = new Vector2Int(countA, countB);
        }

        /// <summary>
        /// Where the crosshair meets the DECK's flat plane: the gravity plane through
        /// the anchor. A deck dragged past the edge of a platform, a shoreline or the
        /// horizon keeps growing forward, back and sideways on that plane instead of
        /// stopping where the last surface ran out - and because the plane is flat by
        /// construction, the aim can never measure height into a deck.
        /// </summary>
        private Vector3 FlatAimPoint()
        {
            var camera = shootCamera != null ? shootCamera : Camera.main;
            if (camera == null) return GhostAimPosition;

            var ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            var plane = new UnityEngine.Plane(_planUp, _patternAnchorPosition);
            float limit = Mathf.Max(12f, reach) * 3f;
            if (plane.Raycast(ray, out float enter) && enter > 0f)
                return ray.GetPoint(Mathf.Min(enter, limit));
            return GhostAimPosition;
        }

        /// <summary>
        /// Where the crosshair meets the WALL's own vertical sheet through the anchor:
        /// the current run axis and gravity up. The crosshair can be on the ground, on
        /// the wall or in the sky and the drag still reads as run + height - and when
        /// the run turns mid-gesture, this sheet turns with it.
        /// </summary>
        private Vector3 StandingAimPoint()
        {
            var camera = shootCamera != null ? shootCamera : Camera.main;
            if (camera == null) return GhostAimPosition;

            var ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            Vector3 normal = _hasPlanAxes ? WallPlaneNormal() : _patternPlaneNormal;
            var plane = new UnityEngine.Plane(normal, _patternAnchorPosition);
            float limit = Mathf.Max(12f, reach) * 3f;
            if (plane.Raycast(ray, out float enter) && enter > 0f)
                return ray.GetPoint(Mathf.Min(enter, limit));
            return ray.GetPoint(Mathf.Max(4f, reach));
        }

        /// <summary>Only a WALL stands. A plan that stands is never re-seated onto
        /// the floor under it; every other pattern keeps its ground seating.</summary>
        private bool PlanStandsUp()
            => PlacementOptions.Pattern == PlacementPattern.Wall;

        private void SeatPlanOnGround(System.Collections.Generic.List<PlacementCell> cells, BlockItem block)
        {
            if (cells == null || block == null || cells.Count <= 1) return;

            // A pillar is a vertical stack along gravity, never a floor plan.
            if (PlacementOptions.Pattern == PlacementPattern.Pillar) return;

            var profile = GetStaticPlacementPrefabProfile(block);
            bool pivotAnchored = profile != null && profile.anchorAtPivot;
            float clearance = StaticPlacementSurfaceOffset(block, pivotAnchored);

            // 17.45.2-dev: FOLLOW GROUND is the player's choice on the placement wheel, and
            // when it is on every cell drops onto the surface under it. Both seatings used to
            // be applied at different times with no way to choose, so the same gesture came
            // out flat on one site and draped on the next.
            if (PlacementOptions.Seat == PlacementSeat.FollowGround)
            {
                SeatCellsIndividually(cells, block, clearance);
                return;
            }

            Vector3 up = GravityProvider.GetUp(_patternAnchorPosition);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            up.Normalize();

            // The deepest ground drop of any cell decides the whole plan, so the cell over
            // the highest ground is the one that ends up resting on it and no cell sinks.
            float lift = float.NegativeInfinity;
            int found = 0;
            for (int i = 1; i < cells.Count; i++)
            {
                var probe = new Ray(cells[i].position + up * 4f, -up);
                if (!TryRaycastIgnoringSelf(probe, out var ground, 12f)) continue;

                Vector3 normal = ground.normal.sqrMagnitude > 0.0001f ? ground.normal.normalized : up;
                Vector3 seated = ground.point + normal * clearance;
                float delta = Vector3.Dot(seated - cells[i].position, up);
                if (delta < -4f || delta > 4f) continue;   // a cliff, not a seat
                if (delta > lift) lift = delta;
                found++;
            }
            if (found == 0 || float.IsNegativeInfinity(lift) || Mathf.Abs(lift) < 0.001f) return;

            // One offset, along the plan's own up: the rectangle never deforms.
            for (int i = 1; i < cells.Count; i++)
            {
                var cell = cells[i];
                cell.position += up * lift;
                cells[i] = cell;
            }
        }

        /// <summary>
        /// Drops every cell onto the ground under its OWN centre - the draped seating a deck,
        /// a foundation run or a rail bed wants on a slope. A cell whose seat the click would
        /// refuse keeps its planned position, so the preview never draws a cell that cannot
        /// be built because of the drop.
        /// </summary>
        private void SeatCellsIndividually(System.Collections.Generic.List<PlacementCell> cells, BlockItem block,
            float clearance)
        {
            for (int i = 1; i < cells.Count; i++)
            {
                var cell = cells[i];
                Vector3 up = GravityProvider.GetUp(cell.position);
                if (up.sqrMagnitude < 0.0001f) continue;
                up.Normalize();

                var probe = new Ray(cell.position + up * 4f, -up);
                if (!TryRaycastIgnoringSelf(probe, out var ground, 12f)) continue;

                Vector3 normal = ground.normal.sqrMagnitude > 0.0001f ? ground.normal.normalized : up;
                Vector3 seated = ground.point + normal * clearance;
                if (Mathf.Abs(Vector3.Dot(seated - cell.position, up)) > 4f) continue;

                _surfaceAttachmentHost = null;
                _deckSnapHost = null;
                if (!IsPlacementValid(seated, block, cell.rotation, out _)) continue;

                cell.position = seated;
                cells[i] = cell;
            }
        }

        /// <summary>Re-tints one preview body without touching the hologram's own material.</summary>
        private void ApplyGhostMaterialIfChangedTo(GameObject body, Material material)
        {
            if (body == null || material == null) return;
            var renderers = body.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || renderer.sharedMaterial == material) continue;
                renderer.sharedMaterial = material;
            }
        }

        /// <summary>Ends an armed run and puts its preview bodies away.</summary>
        private void CancelPattern()
        {
            _patternActive = false;
            _patternStanding = false;
            _patternPlaneNormal = Vector3.up;
            _hasPlanAxes = false;
            _wallRunIsDepth = false;
            PatternStandsUp = false;
            PatternPlaneLabel = string.Empty;
            PatternPlanSize = Vector2Int.zero;
            _patternSignature = -1;
            PatternPreviewCount = 0;
            for (int i = 0; i < _patternGhosts.Count; i++)
            {
                var ghost = _patternGhosts[i];
                if (ghost != null && ghost.activeSelf) ghost.SetActive(false);
            }
        }

        /// <summary>Validates and builds every cell of the plan that the player can pay for.</summary>
        private int CommitRun(BlockItem block)
        {
            if (block == null || _plannedCells.Count == 0) return 0;

            // Nothing in the pack and no network to draw from: a run must not mint blocks.
            int budget = AvailableCount(block);
            if (budget <= 0)
            {
                VoxelEngine.UI.BuildFeedbackHud.Show("Out of " + block.displayName,
                    "The run needs more blocks than you are carrying.",
                    block.icon, VoxelEngine.UI.UITheme.AccentAmber);
                return 0;
            }

            int placed = 0;
            var firstRefusal = PlacementRefusal.NoRoom;
            bool hasRefusal = false;

            // 17.45.0-dev: cells placed by THIS gesture are never obstacles to it (see
            // _runPlaced), so a run is judged only against the site as the player found it.
            _runPlaced.Clear();
            for (int i = 0; i < _plannedCells.Count && placed < budget; i++)
            {
                _surfaceAttachmentHost = null;
                _deckSnapHost = null;
                if (!IsPlacementValid(_plannedCells[i].position, block, _plannedCells[i].rotation, out var cellRefusal))
                {
                    // 17.44.4-dev: a run that places nothing used to report "No room" no
                    // matter why - the one message that is never actionable. The first
                    // real refusal is carried out instead.
                    if (!hasRefusal) { firstRefusal = cellRefusal; hasRefusal = true; }
                    continue;
                }
                _lastPlacedBlock = null;
                if (!CommitPlacement(block, _plannedCells[i].position, _plannedCells[i].rotation,
                        default, hasHitContext: false, playFeedback: false))
                    continue;
                placed++;
                // Every cell this gesture has just built is passable to the rest of it.
                if (_lastPlacedBlock != null) _runPlaced.Add(_lastPlacedBlock);
            }

            try
            {
                if (placed == 0)
                {
                    ShowPlacementRefusal(block, hasRefusal ? firstRefusal : PlacementRefusal.NoRoom, force: true);
                    PlacementFeedback.Refused(_patternAnchorPosition);
                    return 0;
                }

                ConsumePlaced(block, placed);
                VoxelEngine.UI.BuildFeedbackHud.ShowBlockPlaced(block.displayName, block, placed);
                return placed;
            }
            finally
            {
                _runPlaced.Clear();
                _lastPlacedBlock = null;
            }
        }

        /// <summary>How many copies of this block the player can actually lay right now.</summary>
        private int AvailableCount(BlockItem block)
        {
            if (block == null) return 0;
            int have = inventory != null ? inventory.container.CountOf(block) : 0;
            if (have > 0) return have;

            // Build-from-network keeps working exactly as it does for a single click.
            var research = VoxelEngine.Research.ResearchManager.Instance;
            if (research == null || !research.IsUnlocked("res_build_from_network")) return 0;
            var ui = VoxelEngine.UI.GameUIController.Instance;
            var rack = ui != null ? ui.GetActiveWirelessRack() : null;
            return rack != null && rack.IsOnline ? PlacementOptions.MaxCells : 0;
        }

        /// <summary>Takes the blocks a run used, from the pack first and the network second.</summary>
        private void ConsumePlaced(BlockItem block, int count)
        {
            if (block == null || count <= 0) return;
            int taken = inventory != null ? inventory.container.Remove(block, count) : 0;
            int remaining = count - taken;
            if (remaining <= 0) return;

            var research = VoxelEngine.Research.ResearchManager.Instance;
            if (research == null || !research.IsUnlocked("res_build_from_network")) return;
            var ui = VoxelEngine.UI.GameUIController.Instance;
            var rack = ui != null ? ui.GetActiveWirelessRack() : null;
            if (rack == null || !rack.IsOnline) return;
            rack.NetworkExtract(block.itemId, remaining);
        }

        /// <summary>
        /// Attaches existing pipe items to the unified Detail lattice. The pipe keeps
        /// its normal static-world behavior everywhere else, while this path gives it
        /// a real GridBlock address so physics, networks, and persistence move together.
        /// </summary>
        private bool TryPlaceUnifiedPipe(BlockItem item, GridEntity grid, RaycastHit hit, Ray aimRay)
        {
            if (item == null || item.placedPrefab == null || grid == null) return false;
            Vector3Int precisionPos, hostStructuralPos;
            Vector3? seatAnchorLocal = null;
            Quaternion? seatRotation = null;
            string detail;

            // 21.6.1 — THE POSE THAT WAS DRAWN IS THE POSE THAT DROPS. A placed run owns the
            // seat and hands back both halves of it, position AND rotation; the pose's own
            // clearance verdict is what refuses the click, so a green ghost cannot be refused
            // and a red one cannot be placed.
            if (TryResolveGridPipeEndPose(item, grid, hit,
                    out VoxelEngine.Fluids.PipeSnap.PipePose pipePose, out Vector3Int pipeCell,
                    out Vector3Int pipeHost, out Vector3 pipeAnchorLocal))
            {
                if (!pipePose.Valid)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                        pipePose.BlockReason ?? "PIPE OVERLAP", item.icon, item.iconTint);
                    return false;
                }
                if (!PipeCellFree(grid, pipeCell)) return false;
                precisionPos = pipeCell;
                hostStructuralPos = pipeHost;
                seatAnchorLocal = pipeAnchorLocal;
                seatRotation = pipePose.Rotation;
                detail = $"{item.displayName} · mated to run";
            }
            else if (IsAimedAtPipe(hit, out _))
            {
                // Aimed at a run but no open flange was in reach: never fall into the lattice,
                // which is the path that used to seat the pipe inside the neighbour.
                VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                    "Aim at an open flange", item.icon, item.iconTint);
                return false;
            }
            else
            {
                bool snappedToPort = TryGetMaritimePortSnap(grid, item, hit, aimRay, commit: true,
                    out precisionPos, out hostStructuralPos, out _, out Vector3 anchorLocal, out string portFeedback);
                if (snappedToPort && s_socketBodyInside)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                        "That run would sit inside the block: rotate it to leave the socket",
                        item.icon, item.iconTint);
                    return false;
                }
                // The engine already has its fill of this service — refuse the placement
                // outright (with a message) instead of dropping a free pipe that would
                // sneak past the per-engine cap.
                if (!snappedToPort && s_portCapBlocked)
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show(
                        "Port Full", s_portCapReason ?? "Engine service port already connected",
                        item.icon, item.iconTint);
                    return false;
                }
                if (!snappedToPort
                    && !UnifiedGridTopology.TryGetDetailPlacement(grid, hit,
                        out precisionPos, out hostStructuralPos, out _)) return false;
                // Same hard rule as the ghost: an empty cell is not a clear cell. Without this
                // the ghost could refuse while the click still dropped the pipe inside the run.
                if (!snappedToPort && !PipeLatticePoseClear(item, grid, precisionPos))
                {
                    VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                        "This run would cross another pipe there", item.icon, item.iconTint);
                    return false;
                }
                // The ghost's verdict, asked again by the click. A red ghost that still drops
                // is the one failure mode this whole file exists to prevent.
                if (!snappedToPort)
                {
                    float hostCell = GridSize.Small.CellSize();
                    Vector3 cellWorld = grid.transform.TransformPoint((Vector3)precisionPos * hostCell);
                    Quaternion cellRotation = grid.transform.rotation
                        * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                    if (PipeBodyInsideHost(hit, item, cellWorld, cellRotation))
                    {
                        VoxelEngine.UI.BuildFeedbackHud.Show("Placement Blocked",
                            "That run would sit inside the machine: aim at a free face",
                            item.icon, item.iconTint);
                        return false;
                    }
                }
                if (snappedToPort) seatAnchorLocal = anchorLocal;

                // A freshly installed variable service port announces itself; a rejected
                // over-cap attempt never reaches here (placement fails earlier).
                detail = !string.IsNullOrEmpty(portFeedback)
                    ? portFeedback
                    : $"{item.displayName} · Detail lattice";
            }

            var block = PlaceOnDetailLattice(item, grid, precisionPos, hostStructuralPos,
                seatAnchorLocal, seatRotation);
            if (block == null) return false;

            VoxelEngine.UI.BuildFeedbackHud.Show("Pipe Attached", detail, item.icon, item.iconTint);
            return true;
        }

        /// <summary>
        /// Public entry for the RAY-MISS click path (PlayerInteractionTool): extending a
        /// pipe run by aiming at its open end must work even when the camera ray slips
        /// between the thin arm/cap visuals and hits nothing at all. The ghost preview
        /// computes the same cell via <see cref="TryChainAim"/>, so ghost ≡ placed.
        /// </summary>
        public bool TryPlaceUnifiedPipeChain(BlockItem item, Ray aimRay)
        {
            if (!TryChainAim(item, aimRay,
                    out GridEntity grid, out Vector3Int precisionPos,
                    out Vector3Int hostStructuralPos, out _, out bool canPlace,
                    out Vector3 seatWorld, out Quaternion seatRotation))
                return false;
            if (!canPlace) return false;

            Vector3? seatAnchor = seatWorld.sqrMagnitude > 1e-6f
                ? (Vector3?)grid.transform.InverseTransformPoint(seatWorld)
                : null;
            Quaternion? seatRot = seatWorld.sqrMagnitude > 1e-6f ? (Quaternion?)seatRotation : null;
            var block = PlaceOnDetailLattice(item, grid, precisionPos, hostStructuralPos, seatAnchor, seatRot);
            if (block == null) return false;

            VoxelEngine.UI.BuildFeedbackHud.Show(
                "Pipe Attached", $"{item.displayName} · Detail lattice", item.icon, item.iconTint);
            return true;
        }

        /// <summary>
        /// The shared tail of every unified-pipe placement: claim the Detail cell, spawn
        /// + register the pipe, optionally re-seat it on a port anchor, refresh visuals
        /// and all pipe networks immediately. Returns the placed block, or null when the
        /// cell was occupied / the layer rejected the add.
        /// </summary>
        private GridBlock PlaceOnDetailLattice(BlockItem item, GridEntity grid,
            Vector3Int precisionPos, Vector3Int hostStructuralPos, Vector3? portAnchorLocal,
            Quaternion? seatRotation = null)
        {
            var layer = grid.GetComponent<GridPrecisionAttachmentLayer>()
                ?? grid.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
            if (!layer.CanPlace(precisionPos)) return null;

            var go = Instantiate(item.placedPrefab);
            var block = go.GetComponent<GridBlock>() ?? go.AddComponent<GridBlock>();
            block.SourceItem = item;
            block.blockName = item.displayName;
            block.maxHP = item.blockHealth;
            block.currentHP = item.blockHealth;

            var placed = go.GetComponent<PlacedBlock>() ?? go.AddComponent<PlacedBlock>();
            placed.Item = item;
            placed.Hp = item.blockHealth;
            placed.onGrid = true;
            placed.ownerId = VoxelEngine.Networking.NetworkSession.LocalPlayerId ?? "";

            Quaternion worldRotation = grid.transform.rotation
                * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            Quaternion localRotation = Quaternion.Inverse(grid.transform.rotation) * worldRotation;
            if (!layer.AddBlock(precisionPos, hostStructuralPos, block, localRotation))
            {
                Destroy(go);
                return null;
            }

            // Port-snapped pipes sit exactly on the port object — centred like the
            // ghost showed — not merely rounded onto the Detail cell.
            if (portAnchorLocal.HasValue)
                block.transform.localPosition = portAnchorLocal.Value;
            // A mated joint also fixes the fitting's heading: the entry flange faces the flange
            // it is bolted to, so the wheel's yaw cannot spin a seated pipe out of its seal.
            if (seatRotation.HasValue)
                block.transform.localRotation = Quaternion.Inverse(grid.transform.rotation) * seatRotation.Value;

            var placedCable = go.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true);
            if (placedCable != null)
            {
                placedCable.variant = VoxelEngine.Power.EnergyPipeSelection.Variant;
                placedCable.straightLength = VoxelEngine.Power.EnergyPipeSelection.StraightLength;
                placedCable.RebuildVisuals();
                VoxelEngine.Power.PowerCable.RefreshNearbyCables(block.transform.position, 6f);
            }

            var placedDataPipe = go.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true);
            if (placedDataPipe != null)
            {
                placedDataPipe.variant = VoxelEngine.Networks.DataPipeSelection.Variant;
                placedDataPipe.straightLength = VoxelEngine.Networks.DataPipeSelection.StraightLength;
                placedDataPipe.RebuildVisuals();
                VoxelEngine.Networks.DataCable.RefreshNearbyDataCables(block.transform.position, 6f);
            }

            // Liquid / gas pipe shape (21.2.0): the grid-mounted half of the same
            // contract. A pipe on a hull frame is the same shaped block as one on the
            // ground - only the authority that owns its reachability differs.
            bool shapePipe = false;
            var placedWaterPipe = go.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (placedWaterPipe != null)
            {
                placedWaterPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
                shapePipe = true;
            }
            var placedGasPipe = go.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true);
            if (placedGasPipe != null)
            {
                placedGasPipe.ApplyShape(VoxelEngine.Fluids.LiquidPipeSelection.Variant,
                    VoxelEngine.Fluids.LiquidPipeSelection.StraightLength);
                shapePipe = true;
            }

            // Grid-mounted pipes link on the Detail lattice step (carried over from
            // the retired static placement fork) and refresh visuals + all pipe
            // networks immediately instead of waiting for their polling cadence.
            // A shape pipe owns its body. Rebuilding the retired arm builder here painted
            // a plain round pipe straight over the fitting the wheel had selected.
            var pipeVisual = shapePipe
                ? null
                : go.GetComponentInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
            if (pipeVisual != null)
            {
                pipeVisual.gridSize = GridSize.Small.CellSize();
                pipeVisual.ForceRebuild();
            }
            Vector3 topologyPosition = block.transform.position;
            float topologyRadius = pipeVisual != null
                ? Mathf.Max(0.5f, pipeVisual.gridSize) * 5.15f + 0.25f
                : 3f;
            VoxelEngine.Transport.ItemPipeNetwork.Instance?.SetDirty(topologyPosition);
            VoxelEngine.Gas.GasNetwork.Instance?.SetDirty(topologyPosition);
            VoxelEngine.Fluids.FluidNetworkManager.Instance?.SetDirty(topologyPosition);
            VoxelEngine.GridSystem.GridLiquidNetwork.Instance?.SetDirty();
            VoxelEngine.GridSystem.GridGasNetwork.Instance?.SetDirty();
            VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(topologyPosition, topologyRadius);
            return block;
        }

        // ════════════════════════════════════════════════════════════════
        //  PIPE CHAIN AIM (ray-miss continuation)
        //  Pipe ARMS and end-caps are collider-free visuals; the only ray-hit
        //  target on a pipe is the small hub box. Aiming at the open end of a
        //  run in open space therefore finds NOTHING — no ghost, no placement.
        //  ChainAim forgives the aim: a fat sphere-cast along the view ray
        //  grips the nearest held-type pipe hub and computes the Detail cell
        //  one step from it — along the run axis when aiming past the tip
        //  (continuation), or sideways when aiming at its side (branch).
        // ════════════════════════════════════════════════════════════════
        private static readonly RaycastHit[] s_chainBuffer = new RaycastHit[16];

        // ════════════════════════════════════════════════════════════════
        //  PIPE-ON-PIPE SEAT (21.6.1)
        //  A held pipe aimed at a placed run is seated on that run's nearest
        //  OPEN flange by PipeSnap's own pose solve: the entry flange lands
        //  ON the flange and the barrel leaves along its normal. The Detail
        //  cell is then only the OCCUPANCY claim - the cell the solved entry
        //  origin falls in - so the 0.5 m lattice can never pull a mated
        //  joint into the pipe it just bolted onto.
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// Seat a held liquid or gas pipe on the nearest open flange of a placed run on this
        /// grid. False (and nothing changes) when the aim is not a pipe aim at all - the
        /// machine-socket snap and the Detail lattice then run exactly as they always did.
        /// </summary>
        /// <summary>
        /// The same seat, resolved from the AIM POINT against the registry instead of from what
        /// the ray happened to hit. Aiming at a flange on a hull hits the plating behind it nine
        /// times out of ten, and the old code treated "the ray did not hit a pipe" as "there is no
        /// pipe here" and fell through to the 0.5 m lattice.
        /// </summary>
        private bool TryResolveGridPipeEndPoseFromAim(BlockItem item, GridEntity grid, RaycastHit hit,
            out VoxelEngine.Fluids.PipeSnap.PipePose pose, out Vector3Int precisionPos,
            out Vector3Int hostStructuralPos, out Vector3 anchorLocal)
        {
            pose = default;
            precisionPos = default;
            hostStructuralPos = default;
            anchorLocal = default;
            var family = PipeFamilyOf(item);
            if (!family.HasValue || grid == null) return false;

            int rollSteps = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);

            // aimed: null - the registry scan is the whole point of this entry point.
            if (!VoxelEngine.Fluids.PipeSnap.TryResolvePipePose(family.Value, variant, steps, hit.point,
                    null, rollSteps, ~0, transform.root, out pose)) return false;
            if (pose.Mode != VoxelEngine.Fluids.PipeSnap.PipeSnapMode.PipeEnd) return false;

            var mateComponent = pose.Mate as Component;
            GridBlock mateBlock = mateComponent != null
                ? mateComponent.GetComponentInParent<GridBlock>()
                : null;
            if (mateBlock == null || mateBlock.Grid != grid) return false;

            float cell = GridSize.Small.CellSize();
            anchorLocal = grid.transform.InverseTransformPoint(pose.Position);
            precisionPos = new Vector3Int(
                Mathf.RoundToInt(anchorLocal.x / cell),
                Mathf.RoundToInt(anchorLocal.y / cell),
                Mathf.RoundToInt(anchorLocal.z / cell));
            hostStructuralPos = mateBlock.IsPrecisionAttachment
                ? mateBlock.PrecisionHostGridPos
                : mateBlock.GridPos;
            return true;
        }

        private bool _latticePipeOverlap;

        /// <summary>
        /// The swept clearance of a lattice pose, for the grid ghost that did NOT seat on a flange.
        /// Ground and hull now answer "would this body cross a pipe?" with the same call; the only
        /// difference is which system asked.
        /// </summary>
        private bool PipeLatticePoseClear(BlockItem item, GridEntity grid, Vector3Int precisionPos)
        {
            _latticePipeOverlap = false;
            var family = PipeFamilyOf(item);
            if (!family.HasValue || grid == null) return true;

            int rollSteps = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
            Vector3 worldPosition = grid.transform.TransformPoint((Vector3)precisionPos * GridSize.Small.CellSize());
            Quaternion worldRotation = grid.transform.rotation
                * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            bool clear = VoxelEngine.Fluids.PipeSnap.ClearanceCached(family.Value, variant, steps,
                worldPosition, worldRotation, ~0, transform.root, false, null);
            _latticePipeOverlap = !clear;
            return clear;
        }

        private bool TryResolveGridPipeEndPose(BlockItem item, GridEntity grid, RaycastHit hit,
            out VoxelEngine.Fluids.PipeSnap.PipePose pose, out Vector3Int precisionPos,
            out Vector3Int hostStructuralPos, out Vector3 anchorLocal)
        {
            pose = default;
            precisionPos = default;
            hostStructuralPos = default;
            anchorLocal = default;
            var family = PipeFamilyOf(item);
            if (!family.HasValue || grid == null) return false;

            IsAimedAtPipe(hit, out Component aimedComponent);
            Object aimed = family.Value == VoxelEngine.Maritime.PipeFamily.Gas
                ? (Object)(aimedComponent as VoxelEngine.Gas.GasPipe)
                : (Object)(aimedComponent as VoxelEngine.Fluids.WaterPipe);

            int rollSteps = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);

            if (!VoxelEngine.Fluids.PipeSnap.TryResolvePipePose(family.Value, variant, steps, hit.point,
                    aimed, rollSteps, ~0, transform.root, out pose)) return false;
            if (pose.Mode != VoxelEngine.Fluids.PipeSnap.PipeSnapMode.PipeEnd) return false;

            // The run has to live on the grid the new pipe is being claimed on.
            var mateComponent = pose.Mate as Component;
            GridBlock mateBlock = mateComponent != null
                ? mateComponent.GetComponentInParent<GridBlock>()
                : null;
            if (mateBlock == null || mateBlock.Grid != grid) return false;

            float cell = GridSize.Small.CellSize();
            anchorLocal = grid.transform.InverseTransformPoint(pose.Position);
            precisionPos = new Vector3Int(
                Mathf.RoundToInt(anchorLocal.x / cell),
                Mathf.RoundToInt(anchorLocal.y / cell),
                Mathf.RoundToInt(anchorLocal.z / cell));
            hostStructuralPos = mateBlock.IsPrecisionAttachment
                ? mateBlock.PrecisionHostGridPos
                : mateBlock.GridPos;
            return true;
        }

        /// <summary>True when the Detail cell a pipe would claim is still free.</summary>
        private static bool PipeCellFree(GridEntity grid, Vector3Int precisionPos)
        {
            if (grid == null) return false;
            var layer = grid.PrecisionAttachments;
            return layer == null || layer.CanPlace(precisionPos);
        }

        // ---------- "a machine is a volume, not a shell" ----------

        /// <summary>What a placed block offers the volume rule: its extent, and whether it takes pipe.</summary>
        private struct HostVolume
        {
            public Bounds Bounds;
            /// <summary>True when the hierarchy publishes a fluid port: a tank or a machine.</summary>
            public bool Machine;
        }

        private static readonly System.Collections.Generic.Dictionary<Transform, HostVolume> s_hostBounds =
            new System.Collections.Generic.Dictionary<Transform, HostVolume>(32);
        private static readonly System.Collections.Generic.List<Vector3> s_bodyProbe =
            new System.Collections.Generic.List<Vector3>(8);

        /// <summary>
        /// The volume a placed block occupies: its solid colliders unioned, or its renderers when
        /// the colliders are triggers. Cached per block, because a ghost asks this every frame and
        /// a placed hull does not move. A machine bulkhead made of thirty thin plates is still one
        /// volume, and that volume is what a pipe may not stand inside.
        /// </summary>
        private static bool HostBounds(Transform root, out HostVolume volume)
        {
            volume = default;
            if (root == null) return false;
            if (s_hostBounds.TryGetValue(root, out HostVolume cached))
            {
                if (root != null && cached.Bounds.size.sqrMagnitude > 1e-6f) { volume = cached; return true; }
                s_hostBounds.Remove(root);
            }
            Bounds bounds = default;
            if (s_hostBounds.Count > 512) s_hostBounds.Clear();

            bool any = false;
            var colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] == null || colliders[i].isTrigger || !colliders[i].enabled) continue;
                if (!any) { bounds = colliders[i].bounds; any = true; }
                else bounds.Encapsulate(colliders[i].bounds);
            }
            if (!any)
            {
                var renderers = root.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null || !renderers[i].enabled) continue;
                    if (!any) { bounds = renderers[i].bounds; any = true; }
                    else bounds.Encapsulate(renderers[i].bounds);
                }
            }
            if (!any || bounds.size.sqrMagnitude <= 1e-6f) return false;
            volume = new HostVolume
            {
                Bounds = bounds,
                // A machine or a tank is the thing this rule is about. Hull plating is a block
                // too, and the Detail lattice deliberately puts pipes in cells that share its
                // volume, so a block that publishes no fluid port is left to the solid probe.
                Machine = root.GetComponentInChildren<VoxelEngine.Maritime.MaritimePortFacing>(true) != null
                    || root.GetComponentInChildren<VoxelEngine.Maritime.MaritimeVariablePorts>(true) != null
                    || root.GetComponentInChildren<VoxelEngine.GridSystem.GridTankVariablePorts>(true) != null,
            };
            s_hostBounds[root] = volume;
            return true;
        }

        /// <summary>
        /// True when any part of the held run would stand inside the volume of the block it is
        /// being placed against. This is the guard a swept collider probe cannot be: a tank is
        /// hollow, so the inside of one contains nothing for that probe to hit, and a pipe laid
        /// in a hull tank's belly therefore passed every collider test there is. The hull's own
        /// bounds have no such gap. Grinding the box in by two centimetres keeps trim, brackets
        /// and paint from being mistaken for the vessel itself.
        /// </summary>
        private static bool PipeBodyInsideHost(RaycastHit hit, BlockItem block, Vector3 worldPos,
            Quaternion worldRot)
        {
            var family = PipeFamilyOf(block);
            if (!family.HasValue || hit.collider == null) return false;

            var hitGridBlock = hit.collider.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
            var hitPlacedBlock = hitGridBlock == null ? hit.collider.GetComponentInParent<PlacedBlock>() : null;
            Transform host = hitGridBlock != null ? hitGridBlock.transform
                : hitPlacedBlock != null ? hitPlacedBlock.transform
                : null;
            // Terrain, a bare hull plate or a prop has no machine volume to stand inside: the
            // swept solid probe already owns that question.
            return PipeBodyInsideHost(family.Value, host, worldPos, worldRot);
        }

        /// <summary>
        /// The same host-volume test, by family and block root, so `GridSystem/GridBuilder` can
        /// ask it too: a hull ghost and a world ghost are judged by one rule.
        /// </summary>
        public static bool PipeBodyInsideHost(VoxelEngine.Maritime.PipeFamily family, Transform host,
            Vector3 worldPos, Quaternion worldRot)
        {
            if (host == null) return false;
            if (!HostBounds(host, out HostVolume volume) || !volume.Machine) return false;
            Bounds bounds = volume.Bounds;
            bounds.Expand(-0.02f);
            if (bounds.size.x <= 0f || bounds.size.y <= 0f || bounds.size.z <= 0f) return false;

            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
            var caps = VoxelEngine.Fluids.LiquidPipeMeshBuilder.CapsuleSet(family, variant, steps);
            if (caps == null) return false;

            // Five samples per capsule: the two ends, the middle and two quarter points. A
            // segment can cross a convex box with both ends outside it, so the ends alone are
            // not an answer.
            for (int i = 0; i < caps.Length; i++)
            {
                Vector3 a = worldPos + worldRot * caps[i].A;
                Vector3 b = worldPos + worldRot * caps[i].B;
                s_bodyProbe.Clear();
                s_bodyProbe.Add(a);
                s_bodyProbe.Add(Vector3.Lerp(a, b, 0.25f));
                s_bodyProbe.Add(Vector3.Lerp(a, b, 0.5f));
                s_bodyProbe.Add(Vector3.Lerp(a, b, 0.75f));
                s_bodyProbe.Add(b);
                for (int k = 0; k < s_bodyProbe.Count; k++)
                    if (bounds.Contains(s_bodyProbe[k])) return true;
            }
            return false;
        }

        /// <summary>The fluid pipe under the crosshair, if the ray hit one.</summary>
        private static bool IsAimedAtPipe(RaycastHit hit, out Component pipe)
        {
            pipe = null;
            if (hit.collider == null) return false;
            pipe = hit.collider.GetComponentInParent<VoxelEngine.Fluids.WaterPipe>();
            if (pipe != null) return true;
            pipe = hit.collider.GetComponentInParent<VoxelEngine.Gas.GasPipe>();
            return pipe != null;
        }

        /// <summary>
        /// Find the chain-continuation cell from the pipe hub closest to the aim ray.
        /// Shared by the ghost preview and <see cref="TryPlaceUnifiedPipeChain"/> so the
        /// previewed cell is exactly the placed one. <paramref name="canPlace"/> reports
        /// whether the computed cell is free of other pipes and structural blocks — the
        /// ghost tints red on false instead of hiding.
        /// </summary>
        private bool TryChainAim(BlockItem item, Ray aimRay,
            out GridEntity grid, out Vector3Int precisionPos, out Vector3Int hostStructuralPos,
            out Vector3Int faceAxis, out bool canPlace,
            out Vector3 seatWorld, out Quaternion seatRotation)
        {
            grid = null;
            precisionPos = hostStructuralPos = faceAxis = default;
            canPlace = false;
            seatWorld = default;
            seatRotation = default;
            if (item == null || item.placedPrefab == null) return false;

            bool itemPipe = item.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null;
            bool gasPipe = !itemPipe && item.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null;
            bool liquidPipe = !itemPipe && !gasPipe
                && item.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
            if (!itemPipe && !gasPipe && !liquidPipe) return false;

            int hitCount = Physics.SphereCastNonAlloc(aimRay, 0.45f, s_chainBuffer,
                reach, ~0, QueryTriggerInteraction.Ignore);
            Transform selfRoot = transform.root;
            GridBlock best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                var h = s_chainBuffer[i];
                if (h.collider == null) continue;
                if (selfRoot != null && h.collider.transform.IsChildOf(selfRoot)) continue;
                var gb = h.collider.GetComponentInParent<GridBlock>();
                if (gb == null || !gb.IsPrecisionAttachment || gb.Grid == null) continue;
                // Chain only onto the SAME pipe family — item/gas/liquid never mix.
                bool sameFamily =
                    (itemPipe && gb.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null)
                    || (gasPipe && gb.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
                    || (liquidPipe && gb.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null);
                if (!sameFamily) continue;
                if (h.distance < bestDist) { bestDist = h.distance; best = gb; }
            }
            if (best == null) return false;

            grid = best.Grid;
            Vector3 hubWorld = best.transform.position;

            // Approach vector: from the hub toward where the aim ray passes it.
            // Prominent sideways approach ⇒ branch cell; nearly head-on (aiming past
            // the pipe into space) ⇒ walk the run FORWARD along the view ray's
            // dominant grid axis — the classic "aim at the tip to continue" motion.
            float t = Mathf.Max(0f, Vector3.Dot(hubWorld - aimRay.origin, aimRay.direction));
            Vector3 approach = aimRay.GetPoint(t);
            Vector3 perp = approach - hubWorld;
            Vector3 axisWorld = perp.magnitude < 0.15f ? aimRay.direction : perp;
            faceAxis = UnifiedGridTopology.SnapFaceAxis(grid, axisWorld);
            if (faceAxis == Vector3Int.zero) faceAxis = Vector3Int.up;

            // 21.6.1 — WALK TO THE OPEN FLANGE, NOT TO THE NEXT CELL. `PrecisionGridPos + one
            // cell` is the origin cell of the grabbed run plus 0.5 m, which on a 1 m segment is
            // its mid-barrel: the continuation was seated inside the pipe it continued. The
            // solve below asks PipeSnap for the run's nearest OPEN flange to the aim and takes
            // that pose verbatim; the Detail cell is then only where the entry origin lands.
            precisionPos = best.PrecisionGridPos + faceAxis;
            hostStructuralPos = best.PrecisionHostGridPos;

            bool seatResolved = false;
            int chainRoll = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var chainVariant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int chainSteps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
            if (liquidPipe || gasPipe)
            {
                var chainFamily = gasPipe
                    ? VoxelEngine.Maritime.PipeFamily.Gas
                    : VoxelEngine.Maritime.PipeFamily.Liquid;
                // The aimed RUN, not its block: the resolve needs the pipe component that
                // owns the ports.
                Object chainAimed = gasPipe
                    ? (Object)best.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true)
                    : (Object)best.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
                if (VoxelEngine.Fluids.PipeSnap.TryResolvePipePose(chainFamily, chainVariant, chainSteps,
                        approach, chainAimed, chainRoll, ~0, selfRoot,
                        out VoxelEngine.Fluids.PipeSnap.PipePose chainPose)
                    && chainPose.Mode == VoxelEngine.Fluids.PipeSnap.PipeSnapMode.PipeEnd)
                {
                    float chainCell = GridSize.Small.CellSize();
                    Vector3 chainLocal = grid.transform.InverseTransformPoint(chainPose.Position);
                    precisionPos = new Vector3Int(
                        Mathf.RoundToInt(chainLocal.x / chainCell),
                        Mathf.RoundToInt(chainLocal.y / chainCell),
                        Mathf.RoundToInt(chainLocal.z / chainCell));
                    seatWorld = chainPose.Position;
                    seatRotation = chainPose.Rotation;
                    seatResolved = true;
                    if (!chainPose.Valid)
                    {
                        canPlace = false;
                        return true;
                    }
                }
            }

            var layer = grid.PrecisionAttachments;
            bool free = layer == null || layer.CanPlace(precisionPos);
            // The chain ghost falls back to a lattice cell when the aimed run has no open flange
            // in reach. That cell is an OCCUPANCY answer, not a clearance one, so ask PipeSnap
            // before the ghost promises a green ghost it cannot honour on click.
            if (free && !seatResolved) free = PipeLatticePoseClear(item, grid, precisionPos);
            if (free)
            {
                // Chained cells must not dive into a structural block (mirrors the
                // guard in UnifiedGridTopology.TryGetDetailPlacement).
                Vector3 localPosition = (Vector3)precisionPos * GridSize.Small.CellSize();
                float large = GridSize.Large.CellSize();
                Vector3Int structuralCell = new(
                    Mathf.RoundToInt(localPosition.x / large),
                    Mathf.RoundToInt(localPosition.y / large),
                    Mathf.RoundToInt(localPosition.z / large));
                free = grid.GetBlock(structuralCell) == null;
            }
            canPlace = free;
            return true;
        }

        // ---------- Placement math ----------

        /// <summary>
        /// Full placement pose (position + rotation). Wind turbine parts snap to
        /// their exact socket pose — including rotation, so blades arrive in the
        /// correct 120° slot orientation and can never be placed wrong. Everything
        /// else falls back to the classic position + player-controlled yaw.
        /// </summary>
        /// <summary>
        /// The pose a static block will land in. The core chain below owns the snap
        /// hierarchy; the refinement pass then places the result inside the aimed
        /// structure's frame (17.44.0-dev) so follow-up blocks line up.
        /// </summary>
        private void ComputePlacementPose(RaycastHit hit, BlockItem block, out Vector3 pos, out Quaternion rot)
        {
            // 21.3.0: magnetic endpoint snapping. Aiming near the open flange of an existing
            // liquid or gas pipe seats the new segment's entry face exactly on that port with
            // its barrel along the port's outward normal, and the rotate key spins it around
            // the same axis. The ghost and the commit both come through here, so the preview
            // IS the pose that drops - no offset on click. This precedes every other snap so
            // a mated flange never loses to a face or deck guess.
            if (TryComputePipeEndpointPose(hit, block, out pos, out rot)) return;

            ComputePlacementPoseCore(hit, block, out pos, out rot);
            RefineStaticPose(hit, block, ref pos, ref rot);

            // 21.6.3 — a pipe aimed at a machine is judged against the machine's VOLUME, not
            // against its surfaces (see PipeBodyInsideHost). Remembered against this exact pose,
            // because the clearance call that follows has no raycast and a pattern cell dragged
            // somewhere else must not inherit this aim's verdict.
            _pipeBodyInsideHost = PipeFamilyOf(block).HasValue
                && PipeBodyInsideHost(hit, block, pos, rot);
            _pipeBodyInsidePose = pos;
            _pipeBodyInsideRotation = rot;
        }

        /// <summary>
        /// Seats a pipe on the nearest open pipe port, if the aim is close enough to one.
        /// False for everything that is not a liquid or gas pipe, and for an aim that is not
        /// near an open flange - the caller then falls through to the ordinary pose rules.
        /// </summary>
        private bool TryComputePipeEndpointPose(RaycastHit hit, BlockItem block, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = default;
            var family = PipeFamilyOf(block);
            if (!family.HasValue) return false;

            // The roll key carries no axis of its own once a pipe is mated, so all three step
            // counts fold into one spin about the port axis.
            int rollSteps = _rotSteps.x + _rotSteps.y + _rotSteps.z;
            var variant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
            int steps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
            IsAimedAtPipe(hit, out Component aimedComponent);
            Object aimed = family.Value == VoxelEngine.Maritime.PipeFamily.Gas
                ? (Object)(aimedComponent as VoxelEngine.Gas.GasPipe)
                : (Object)(aimedComponent as VoxelEngine.Fluids.WaterPipe);

            // 21.6.1 — the SAME solve the grid path uses, so ground and hull plumbing seat a
            // flange the same way: entry flange on the open port, barrel along its normal.
            bool snapped = VoxelEngine.Fluids.PipeSnap.TryResolvePipePose(family.Value, variant, steps,
                hit.point, aimed, rollSteps, ~0, transform.root,
                out VoxelEngine.Fluids.PipeSnap.PipePose pose);
            if (snapped)
            {
                pos = pose.Position;
                rot = pose.Rotation;
            }
            // Remembered for IsPlacementValid: a mated segment is allowed to touch exactly the
            // pipe it mated onto, and its entry plate is allowed to sit on the seat.
            _pipeSnapMate = snapped ? pose.Mate : null;
            _pipeSnapSeated = snapped;
            s_socketBodyInside = false;   // a ground run has no socket face to hide behind
            s_pipeBodyInsideHost = false;
#if UNITY_EDITOR
            VoxelEngine.Fluids.PipeSnap.PipeSnapDiagnostics.Report(false, snapped, in pose, aimed,
                variant, steps, pos, rot);
#endif
            return snapped;
        }

        private Object _pipeSnapMate;
        private bool _pipeSnapSeated;
        // The aim's "would this run stand inside the machine it is aimed at" answer, with the
        // pose it was measured on. A pipe whose barrel is in a hollow tank's belly has nothing
        // for the solid probe to find, so the answer cannot be recomputed from the pose alone.
        private bool _pipeBodyInsideHost;
        private Vector3 _pipeBodyInsidePose;
        private Quaternion _pipeBodyInsideRotation;

        /// <summary>
        /// The service a held block belongs to, read from the prefab's own pipe component.
        /// Null for every block that is not a liquid or gas pipe.
        /// </summary>
        private static VoxelEngine.Maritime.PipeFamily? PipeFamilyOf(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return null;
            if (block.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null)
                return VoxelEngine.Maritime.PipeFamily.Liquid;
            if (block.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
                return VoxelEngine.Maritime.PipeFamily.Gas;
            return null;
        }

        private void ComputePlacementPoseCore(RaycastHit hit, BlockItem block, out Vector3 pos, out Quaternion rot)
        {
            _surfaceAttachmentHost = null;
            _deckSnapHost = null;
            _surfaceLatticePose = default;
            _conduitJointActive = false;

            if (TryGetStaticPipeSnapPose(hit, block, out pos, out rot))
                return;
            // Roads go first among the surface snaps: a road cell anchors to the strip it is
            // extending (so a run stays continuous around a planet) and drops onto the ground
            // under itself rather than onto whatever the aim ray happened to hit.
            if (VoxelEngine.Building.RoadPaver.IsRoadBlock(block)
                && VoxelEngine.Building.RoadPaver.TryComputePose(hit, block, out pos, out rot))
                return;

            // Pipes, cables and compact wire terminals can mount directly to every
            // usable static face. This must precede the factory fallback, whose old
            // centre-to-centre offset put terminal boxes inside large/odd machines.
            if (TryGetStaticSurfaceAttachmentPose(hit, block, out pos, out rot,
                    out var attachmentHost, out var lattice))
            {
                _surfaceAttachmentHost = attachmentHost;
                _surfaceLatticePose = lattice;
                return;
            }

            if (TryGetFactorySnapPose(hit, block, out pos, out rot))
                return;

            // If the player aims directly at a BuildHammer wall, find the deck below
            // the face on the player's side and route the pose through the same deck
            // footprint solver used when the floor itself is targeted. This keeps
            // furniture grounded while letting its collider meet the wall snugly.
            if (TryGetTieredWallDeckSnapPose(hit, block, out pos, out rot, out _deckSnapHost))
                return;

            if (TryGetDeckSnapPose(hit, block, out pos, out rot, out _deckSnapHost))
                return;

            if (block != null && block.placedPrefab != null &&
                VoxelEngine.Power.Wind.WindTurbineController.TryGetSnapPoint(block.placedPrefab, hit, out pos, out rot))
                return;

            // Static blocks with a real footprint must not use the one-metre
            // centre-grid fallback when the player is aiming at another static block.
            // Resolve their collider faces first so a 5 m frame, or any future large
            // authored prefab, lands flush instead of one metre inside its neighbour.
            if (TryGetStaticPlacedBlockEdgeSnapPose(hit, block, out pos, out rot))
                return;

            pos = ComputePlacementPosition(hit, block);
            rot = GravityProvider.GetSurfaceRotation(pos) * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            ApplyPortalSurfaceSupport(hit, block, rot, ref pos);
        }

        /// <summary>
        /// Static items sit on a foundation, floor, or station deck using their real
        /// support footprint. Nearby tiered walls can pull ordinary furniture and
        /// storage flush to the wall without changing the placement rotation. BuildHammer
        /// placement is a separate path and is intentionally unaffected.
        /// </summary>
        private bool TryGetDeckSnapPose(RaycastHit hit, BlockItem held, out Vector3 pos, out Quaternion rot,
            out VoxelEngine.Building.Tiered.PlacedTieredBlock deckHost)
        {
            pos = default;
            rot = default;
            deckHost = null;
            // Deck support is a semantic snap, not the optional free-world grid.
            if (held == null || held.placedPrefab == null || hit.collider == null)
                return false;

            var deck = hit.collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
            if (deck == null || deck.definition == null || !IsDeckFamily(deck.definition.family))
                return false;

            Vector3 up = deck.transform.up;
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            up.Normalize();
            if (Vector3.Dot(hit.normal, up) < 0.55f) return false;

            var profile = GetStaticPlacementPrefabProfile(held);
            if (profile.usesDedicatedSnap && !CanUseDedicatedPlacementOnDeck(held, hit))
                return false;
            bool useInteriorLattice = profile.usesInteriorLattice;
            float spacing = useInteriorLattice
                ? InteriorLatticeSpacing
                : Mathf.Max(0.25f, gridSize);

            Vector3 deckForward = Vector3.ProjectOnPlane(deck.transform.forward, up);
            if (deckForward.sqrMagnitude < 0.0001f) deckForward = Vector3.ProjectOnPlane(deck.transform.right, up);
            if (deckForward.sqrMagnitude < 0.0001f) return false;
            deckForward.Normalize();
            rot = Quaternion.LookRotation(deckForward, up) * Quaternion.Euler(0f, _rotSteps.y * 90f, 0f);

            if (!TryGetComponentColliderProjectionRange(deck, up, out _, out float deckTop))
                deckTop = Vector3.Dot(hit.point, up);

            float lift = spacing * 0.5f;
            bool station = held.placedPrefab.GetComponentInChildren<VoxelEngine.Crafting.CraftingStation>(true) != null;
            Vector3 right = Vector3.Cross(up, deckForward).normalized;
            Vector3 forward = Vector3.Cross(right, up).normalized;
            float heldMinUp = 0f, heldMaxUp = 0f, heldMinU = 0f, heldMaxU = 0f, heldMinV = 0f, heldMaxV = 0f;
            bool hasUpColliderBounds = TryGetPrefabColliderProjectionRange(
                held.placedPrefab, profile.colliders, rot, up, out heldMinUp, out heldMaxUp);
            bool hasUColliderBounds = TryGetPrefabColliderProjectionRange(
                held.placedPrefab, profile.colliders, rot, right, out heldMinU, out heldMaxU);
            bool hasVColliderBounds = TryGetPrefabColliderProjectionRange(
                held.placedPrefab, profile.colliders, rot, forward, out heldMinV, out heldMaxV);
            bool hasColliderFootprint = hasUpColliderBounds && hasUColliderBounds && hasVColliderBounds;
            bool hasPlacementFootprint = hasColliderFootprint;
            float footprintCenterU = 0f, footprintCenterV = 0f;

            if (hasColliderFootprint)
            {
                // Authored colliders are the placement authority when measurable. For
                // Crafting Bench and Assembler this respects Thomas's centered child
                // transforms and correctly sized BoxColliders instead of re-centering
                // the pose from a renderer's mesh bounds.
                lift = -heldMinUp;
                footprintCenterU = (heldMinU + heldMaxU) * 0.5f;
                footprintCenterV = (heldMinV + heldMaxV) * 0.5f;
            }
            else if (station
                && TryGetPrefabRendererProjectionRange(held.placedPrefab, profile.renderers, rot, up,
                    out float visualMinUp, out float visualMaxUp)
                && TryGetPrefabRendererProjectionRange(held.placedPrefab, profile.renderers, rot, right,
                    out float visualMinU, out float visualMaxU)
                && TryGetPrefabRendererProjectionRange(held.placedPrefab, profile.renderers, rot, forward,
                    out float visualMinV, out float visualMaxV))
            {
                // Renderer bounds are a fallback only for stations with no complete
                // solid-collider footprint; they keep legacy/custom pivots placeable.
                lift = -visualMinUp;
                heldMinUp = visualMinUp;
                heldMaxUp = visualMaxUp;
                heldMinU = visualMinU;
                heldMaxU = visualMaxU;
                heldMinV = visualMinV;
                heldMaxV = visualMaxV;
                footprintCenterU = (visualMinU + visualMaxU) * 0.5f;
                footprintCenterV = (visualMinV + visualMaxV) * 0.5f;
                hasPlacementFootprint = true;
            }
            else if (hasUpColliderBounds)
            {
                lift = -heldMinUp;
            }

            // 17.19.0-dev: pivot-anchored prefabs place root-on-support. No
            // bounds lift, no footprint recentering: the authored model decides
            // where it sits by where the artist put it relative to the root, so
            // a model parented at local zero lands exactly at the block position.
            if (profile.anchorAtPivot)
            {
                lift = 0f;
                footprintCenterU = 0f;
                footprintCenterV = 0f;
            }

            Vector3 origin = deck.transform.position;
            float originU = Vector3.Dot(origin, right);
            float originV = Vector3.Dot(origin, forward);

            // Building modules are 7.5 m wide. Resetting a 1 m grid at each
            // deck pivot shifts the phase by 0.5 m across adjacent modules.
            // Ordinary stationary items use the same shared construction origin
            // on every deck, so their cells line up across the whole building.
            Vector3 sharedGridOrigin = useInteriorLattice
                ? GetSharedInteriorLatticeOrigin()
                : origin;
            float sharedOriginU = Vector3.Dot(sharedGridOrigin, right);
            float sharedOriginV = Vector3.Dot(sharedGridOrigin, forward);
            float hitU = Vector3.Dot(hit.point, right);
            float hitV = Vector3.Dot(hit.point, forward);
            float snapU = sharedOriginU
                + Mathf.Round((hitU - sharedOriginU) / spacing) * spacing
                - footprintCenterU - originU;
            float snapV = sharedOriginV
                + Mathf.Round((hitV - sharedOriginV) / spacing) * spacing
                - footprintCenterV - originV;

            float deckMinU = 0f, deckMaxU = 0f, deckMinV = 0f, deckMaxV = 0f;
            bool hasDeckBounds = TryGetComponentColliderProjectionRange(deck, right, out deckMinU, out deckMaxU)
                && TryGetComponentColliderProjectionRange(deck, forward, out deckMinV, out deckMaxV);
            if (hasDeckBounds)
            {
                if (useInteriorLattice)
                {
                    // Keep edge placements on the same shared cell wherever at least
                    // one full-footprint cell fits; only use a continuous clamp when
                    // the authored footprint leaves no legal lattice cell on this deck.
                    snapU = ClampFootprintToDeckOnLattice(originU + snapU, deckMinU, deckMaxU,
                        heldMinU, heldMaxU, sharedOriginU - footprintCenterU, spacing) - originU;
                    snapV = ClampFootprintToDeckOnLattice(originV + snapV, deckMinV, deckMaxV,
                        heldMinV, heldMaxV, sharedOriginV - footprintCenterV, spacing) - originV;
                }
                else if (hasPlacementFootprint)
                {
                    // Clamp the collider/visual footprint, not just the prefab pivot,
                    // to the deck. Oversized items are centered rather than pushed
                    // arbitrarily over one edge.
                    snapU = ClampFootprintToDeck(originU + snapU, deckMinU, deckMaxU, heldMinU, heldMaxU) - originU;
                    snapV = ClampFootprintToDeck(originV + snapV, deckMinV, deckMaxV, heldMinV, heldMaxV) - originV;
                }
                else
                {
                    snapU = Mathf.Clamp(originU + snapU, deckMinU, deckMaxU) - originU;
                    snapV = Mathf.Clamp(originV + snapV, deckMinV, deckMaxV) - originV;
                }
            }

            Vector3 planar = origin + right * snapU + forward * snapV;
            pos = planar - up * Vector3.Dot(planar, up) + up * (deckTop + lift + 0.001f);

            if (useInteriorLattice && hasDeckBounds)
            {
                _surfaceLatticePose = new StaticSurfaceLatticePose
                {
                    valid = true,
                    center = right * ((deckMinU + deckMaxU) * 0.5f)
                        + forward * ((deckMinV + deckMaxV) * 0.5f)
                        + up * (deckTop + 0.006f),
                    axisU = right,
                    axisV = forward,
                    halfU = (deckMaxU - deckMinU) * 0.5f,
                    halfV = (deckMaxV - deckMinV) * 0.5f,
                    spacing = spacing,
                    usesSharedGridOrigin = true,
                    sharedGridOrigin = sharedGridOrigin
                };
            }

            // Factory modules have their own port/shape contracts. They may use this
            // deck support fallback where safe, but wall nudging is limited to ordinary
            // static prefabs so belts and their authored lane spacing remain unchanged.
            bool hasDedicatedPrefabPlacement = profile.usesDedicatedSnap || profile.isPortalPiece
                || held.placedPrefab.GetComponent<VoxelEngine.Power.Wind.WindTurbinePart>() != null;
            if (!hasDedicatedPrefabPlacement && hasPlacementFootprint && hasDeckBounds)
            {
                // Keep wall attraction local: an aimed centre placement must not
                // jump across a room to the perimeter.
                float wallSearchDistance = Mathf.Clamp(Mathf.Max(0.25f, gridSize * 0.5f), 0.25f, 0.75f);
                SnapFootprintTowardTieredWalls(ref pos, deck, up, right, forward,
                    heldMinUp, heldMaxUp, heldMinU, heldMaxU, heldMinV, heldMaxV,
                    deckMinU, deckMaxU, deckMinV, deckMaxV, wallSearchDistance);
            }

            deckHost = deck;
            return true;
        }

        private bool TryGetTieredWallDeckSnapPose(RaycastHit wallHit, BlockItem held,
            out Vector3 pos, out Quaternion rot,
            out VoxelEngine.Building.Tiered.PlacedTieredBlock deckHost)
        {
            pos = default;
            rot = default;
            deckHost = null;
            if (held == null || held.placedPrefab == null || wallHit.collider == null)
                return false;

            var wall = wallHit.collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
            if (wall == null || wall.definition == null || !IsWallSnapFamily(wall.definition.family))
                return false;

            var profile = GetStaticPlacementPrefabProfile(held);
            // Specialty placement owns its own wall contracts (ports, belts, roads,
            // portals and turbine sockets must never be pulled by a furniture snap).
            if (profile.usesDedicatedSnap || profile.isPortalPiece
                || held.placedPrefab.GetComponent<VoxelEngine.Power.Wind.WindTurbinePart>() != null)
                return false;

            Vector3 up = wall.transform.up;
            if (up.sqrMagnitude < 0.0001f) up = GravityProvider.GetUp(wallHit.point);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            up.Normalize();
            if (Mathf.Abs(Vector3.Dot(wallHit.normal.normalized, up)) > 0.55f)
                return false; // only a vertical wall face can lead to its supporting deck

            Vector3 outward = Vector3.ProjectOnPlane(wallHit.normal, up);
            if (outward.sqrMagnitude < 0.0001f) return false;
            outward.Normalize();

            // Start just beyond the actual collider face so the downward support ray
            // lands on the room/foundation side rather than travelling through the wall.
            // The incoming hit is already on the wall collider's outward face; a
            // short step clears contact without pushing the probe far from the wall.
            Vector3 probeOrigin = wallHit.point + outward * 0.12f + up * 0.08f;
            int hitCount = Physics.RaycastNonAlloc(new Ray(probeOrigin, -up), s_wallDeckSupportProbe,
                10f, ~0, QueryTriggerInteraction.Ignore);

            bool foundSupport = false;
            float bestDistance = float.PositiveInfinity;
            RaycastHit deckHit = default;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit candidateHit = s_wallDeckSupportProbe[i];
                s_wallDeckSupportProbe[i] = default;
                if (candidateHit.collider == null || Vector3.Dot(candidateHit.normal, up) < 0.55f)
                    continue;

                var candidateDeck = candidateHit.collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
                if (candidateDeck == null || candidateDeck.definition == null
                    || !IsDeckFamily(candidateDeck.definition.family))
                    continue;

                if (candidateHit.distance >= bestDistance) continue;
                bestDistance = candidateHit.distance;
                deckHit = candidateHit;
                foundSupport = true;
            }

            if (!foundSupport) return false;
            return TryGetDeckSnapPose(deckHit, held, out pos, out rot, out deckHost);
        }

        private static Vector3 GetSharedInteriorLatticeOrigin()
        {
            // Match the construction grid's stable world/body anchor rather than
            // the transform pivot of whichever floor panel happens to be targeted.
            return GravityProvider.IsRadial && GravityProvider.ActiveBody != null
                ? GravityProvider.ActiveBody.transform.position
                : Vector3.zero;
        }

        private static float ClampFootprintToDeckOnLattice(float desiredRoot, float deckMin, float deckMax,
            float footprintMin, float footprintMax, float latticeRootOrigin, float spacing)
        {
            float fitMin = deckMin - footprintMin;
            float fitMax = deckMax - footprintMax;
            if (fitMin > fitMax)
                return (deckMin + deckMax - footprintMin - footprintMax) * 0.5f;

            float minIndex = Mathf.Ceil((fitMin - latticeRootOrigin) / spacing - 0.0001f);
            float maxIndex = Mathf.Floor((fitMax - latticeRootOrigin) / spacing + 0.0001f);
            if (minIndex <= maxIndex)
            {
                float desiredIndex = Mathf.Round((desiredRoot - latticeRootOrigin) / spacing);
                return latticeRootOrigin + Mathf.Clamp(desiredIndex, minIndex, maxIndex) * spacing;
            }

            // Extremely narrow/oversized surfaces can have no full-footprint grid cell.
            return Mathf.Clamp(desiredRoot, fitMin, fitMax);
        }

        private static float ClampFootprintToDeck(float desiredRoot, float deckMin, float deckMax,
            float footprintMin, float footprintMax)
        {
            float fitMin = deckMin - footprintMin;
            float fitMax = deckMax - footprintMax;
            if (fitMin <= fitMax) return Mathf.Clamp(desiredRoot, fitMin, fitMax);
            return (deckMin + deckMax - footprintMin - footprintMax) * 0.5f;
        }

        private static bool CanUseDedicatedPlacementOnDeck(BlockItem held, RaycastHit hit)
        {
            if (held == null || held.placedPrefab == null || IsThinConduitPlacement(held)
                || VoxelEngine.Building.RoadPaver.IsRoadBlock(held))
                return false;

            var prefab = held.placedPrefab;
            var belt = prefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
            if (belt != null)
            {
                // Factory-to-factory snaps run before this deck fallback. On a deck,
                // keep the selected belt shape and only correct its support height.
                return true;
            }

            return prefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorChute>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.Funnel>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.CompactVoltageStation>(true) != null;
        }

        private void SnapFootprintTowardTieredWalls(ref Vector3 position,
            VoxelEngine.Building.Tiered.PlacedTieredBlock deck, Vector3 up, Vector3 right, Vector3 forward,
            float heldMinUp, float heldMaxUp, float heldMinU, float heldMaxU, float heldMinV, float heldMaxV,
            float deckMinU, float deckMaxU, float deckMinV, float deckMaxV, float maxSnapDistance)
        {
            if (deck == null) return;

            float halfU = Mathf.Max(0.01f, (heldMaxU - heldMinU) * 0.5f);
            float halfV = Mathf.Max(0.01f, (heldMaxV - heldMinV) * 0.5f);
            float halfUp = Mathf.Max(0.2f, (heldMaxUp - heldMinUp) * 0.5f + 0.15f);
            Vector3 probeCenter = position
                + right * ((heldMinU + heldMaxU) * 0.5f)
                + forward * ((heldMinV + heldMaxV) * 0.5f)
                + up * ((heldMinUp + heldMaxUp) * 0.5f);
            Vector3 probeHalfExtents = new Vector3(halfU + maxSnapDistance, halfUp, halfV + maxSnapDistance);
            Quaternion probeRotation = Quaternion.LookRotation(forward, up);
            int count = Physics.OverlapBoxNonAlloc(probeCenter, probeHalfExtents, s_wallSnapProbe,
                probeRotation, ~0, QueryTriggerInteraction.Ignore);

            _wallSnapHosts.Clear();
            _wallSnapCandidates.Clear();
            for (int i = 0; i < count; i++)
            {
                var collider = s_wallSnapProbe[i];
                s_wallSnapProbe[i] = null;
                if (collider == null || collider.isTrigger) continue;

                var wall = collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
                if (wall == null || wall == deck || wall.definition == null
                    || !IsWallSnapFamily(wall.definition.family) || _wallSnapHosts.Contains(wall))
                    continue;

                _wallSnapHosts.Add(wall);
                if (!TryGetComponentColliderProjectionRanges(wall, up, right, forward,
                        out float minUp, out float maxUp,
                        out float minU, out float maxU, out float minV, out float maxV))
                    continue;

                _wallSnapCandidates.Add(new TieredWallProjection
                {
                    minUp = minUp,
                    maxUp = maxUp,
                    minU = minU,
                    maxU = maxU,
                    minV = minV,
                    maxV = maxV
                });
            }

            // Snap one horizontal axis at a time so a corner can constrain both
            // dimensions while keeping the item's tangent position and orientation.
            for (int pass = 0; pass < 2; pass++)
            {
                bool snapU = pass == 0;
                float bestDelta = 0f;
                bool found = false;
                float itemMinUp = Vector3.Dot(position, up) + heldMinUp;
                float itemMaxUp = Vector3.Dot(position, up) + heldMaxUp;

                for (int i = 0; i < _wallSnapCandidates.Count; i++)
                {
                    var candidate = _wallSnapCandidates[i];
                    float wallSpanU = candidate.maxU - candidate.minU;
                    float wallSpanV = candidate.maxV - candidate.minV;
                    float thinSpan = Mathf.Min(wallSpanU, wallSpanV);
                    float longSpan = Mathf.Max(wallSpanU, wallSpanV);
                    if (thinSpan > 0.9f || longSpan < 0.75f) continue;

                    bool wallNormalIsU = wallSpanU < wallSpanV;
                    if (wallNormalIsU != snapU) continue;
                    if (itemMaxUp <= candidate.minUp + 0.001f || itemMinUp >= candidate.maxUp - 0.001f)
                        continue;

                    Vector3 axis = snapU ? right : forward;
                    Vector3 tangent = snapU ? forward : right;
                    float heldMinAxis = snapU ? heldMinU : heldMinV;
                    float heldMaxAxis = snapU ? heldMaxU : heldMaxV;
                    float heldMinTangent = snapU ? heldMinV : heldMinU;
                    float heldMaxTangent = snapU ? heldMaxV : heldMaxU;
                    float wallMinAxis = snapU ? candidate.minU : candidate.minV;
                    float wallMaxAxis = snapU ? candidate.maxU : candidate.maxV;
                    float wallMinTangent = snapU ? candidate.minV : candidate.minU;
                    float wallMaxTangent = snapU ? candidate.maxV : candidate.maxU;

                    float itemMinTangent = Vector3.Dot(position, tangent) + heldMinTangent;
                    float itemMaxTangent = Vector3.Dot(position, tangent) + heldMaxTangent;
                    if (itemMaxTangent <= wallMinTangent + 0.001f
                        || itemMinTangent >= wallMaxTangent - 0.001f)
                        continue;

                    float currentRoot = Vector3.Dot(position, axis);
                    float itemCenter = currentRoot + (heldMinAxis + heldMaxAxis) * 0.5f;
                    float wallCenter = (wallMinAxis + wallMaxAxis) * 0.5f;
                    float negativeSideRoot = wallMinAxis - 0.002f - heldMaxAxis;
                    float positiveSideRoot = wallMaxAxis + 0.002f - heldMinAxis;
                    float targetRoot;
                    if (itemCenter < wallCenter - 0.001f) targetRoot = negativeSideRoot;
                    else if (itemCenter > wallCenter + 0.001f) targetRoot = positiveSideRoot;
                    else targetRoot = Mathf.Abs(negativeSideRoot - currentRoot) <= Mathf.Abs(positiveSideRoot - currentRoot)
                            ? negativeSideRoot : positiveSideRoot;

                    float delta = targetRoot - currentRoot;
                    float axisDeckMin = snapU ? deckMinU : deckMinV;
                    float axisDeckMax = snapU ? deckMaxU : deckMaxV;
                    if (Mathf.Abs(delta) > maxSnapDistance
                        || targetRoot + heldMinAxis < axisDeckMin - 0.001f
                        || targetRoot + heldMaxAxis > axisDeckMax + 0.001f)
                        continue;

                    if (!found || Mathf.Abs(delta) < Mathf.Abs(bestDelta))
                    {
                        bestDelta = delta;
                        found = true;
                    }
                }

                if (found) position += (snapU ? right : forward) * bestDelta;
            }
        }

        private static bool IsWallSnapFamily(VoxelEngine.Building.Tiered.BuildFamily family)
        {
            switch (family)
            {
                case VoxelEngine.Building.Tiered.BuildFamily.Wall:
                case VoxelEngine.Building.Tiered.BuildFamily.Doorway:
                case VoxelEngine.Building.Tiered.BuildFamily.Window:
                case VoxelEngine.Building.Tiered.BuildFamily.HalfWall:
                case VoxelEngine.Building.Tiered.BuildFamily.StationHull:
                case VoxelEngine.Building.Tiered.BuildFamily.StationCorridor:
                case VoxelEngine.Building.Tiered.BuildFamily.StationJunction:
                case VoxelEngine.Building.Tiered.BuildFamily.StationWindow:
                case VoxelEngine.Building.Tiered.BuildFamily.StationAirlock:
                case VoxelEngine.Building.Tiered.BuildFamily.StationDock:
                case VoxelEngine.Building.Tiered.BuildFamily.StationDome:
                case VoxelEngine.Building.Tiered.BuildFamily.WallFrame:
                case VoxelEngine.Building.Tiered.BuildFamily.WindowPane:
                case VoxelEngine.Building.Tiered.BuildFamily.Railing:
                case VoxelEngine.Building.Tiered.BuildFamily.TriangularWall:
                case VoxelEngine.Building.Tiered.BuildFamily.TriangularWallInverted:
                case VoxelEngine.Building.Tiered.BuildFamily.CompoundWall:
                case VoxelEngine.Building.Tiered.BuildFamily.GateFrame:
                case VoxelEngine.Building.Tiered.BuildFamily.BigGateFrame:
                    return true;
                default:
                    return false;
            }
        }

        private bool TryGetComponentColliderProjectionRanges(Component host,
            Vector3 normalUp, Vector3 normalU, Vector3 normalV,
            out float minUp, out float maxUp, out float minU, out float maxU, out float minV, out float maxV)
        {
            minUp = minU = minV = float.PositiveInfinity;
            maxUp = maxU = maxV = float.NegativeInfinity;
            bool any = false;
            if (host == null) return false;

            _staticSnapColliders.Clear();
            host.GetComponentsInChildren<Collider>(true, _staticSnapColliders);
            for (int i = 0; i < _staticSnapColliders.Count; i++)
            {
                var collider = _staticSnapColliders[i];
                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy || collider.isTrigger)
                    continue;
                EncapsulateWorldColliderProjection(collider, normalUp, ref any, ref minUp, ref maxUp);
                EncapsulateWorldColliderProjection(collider, normalU, ref any, ref minU, ref maxU);
                EncapsulateWorldColliderProjection(collider, normalV, ref any, ref minV, ref maxV);
            }
            return any;
        }

        private static bool IsDeckFamily(VoxelEngine.Building.Tiered.BuildFamily family)
        {
            return family == VoxelEngine.Building.Tiered.BuildFamily.Foundation
                || family == VoxelEngine.Building.Tiered.BuildFamily.Floor
                || family == VoxelEngine.Building.Tiered.BuildFamily.FloorHatch
                || family == VoxelEngine.Building.Tiered.BuildFamily.StationFloor;
        }

        private bool TryGetComponentColliderProjectionRange(Component host, Vector3 normal, out float min, out float max)
        {
            min = float.PositiveInfinity;
            max = float.NegativeInfinity;
            bool any = false;
            if (host == null) return false;
            _staticSnapColliders.Clear();
            host.GetComponentsInChildren<Collider>(true, _staticSnapColliders);
            for (int i = 0; i < _staticSnapColliders.Count; i++)
            {
                var collider = _staticSnapColliders[i];
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                EncapsulateWorldColliderProjection(collider, normal, ref any, ref min, ref max);
            }
            return any;
        }

        /// <summary>
        /// Utility pieces are mounted onto a clicked static face, not placed from the
        /// target's centre. This produces a readable one-metre face lattice on large
        /// or irregular machines and keeps the held collider fully outside the host.
        /// </summary>
        private bool TryGetStaticSurfaceAttachmentPose(RaycastHit hit, BlockItem held,
            out Vector3 pos, out Quaternion rot, out PlacedBlock host, out StaticSurfaceLatticePose lattice)
        {
            pos = default;
            rot = default;
            host = null;
            lattice = default;
            if (held == null || held.placedPrefab == null || hit.collider == null) return false;

            var profile = GetStaticPlacementPrefabProfile(held);
            if (!profile.isSurfaceAttachment) return false;
            // Existing power cables retain their established cardinal extension
            // path below in TryGetFactorySnapPose; mounting one onto its own thin
            // face would make a cable run fold back into the host instead.
            if (held.placedPrefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null
                && hit.collider.GetComponentInParent<VoxelEngine.Power.PowerCable>() != null)
                return false;
            // Same rule for data pipes (14.41.0): pipe-on-pipe goes through the
            // endpoint snap in TryGetFactorySnapPose, never surface mounting.
            if (held.placedPrefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null
                && hit.collider.GetComponentInParent<VoxelEngine.Networks.DataCable>() != null)
                return false;
            host = hit.collider.GetComponentInParent<PlacedBlock>();
            if (host == null || host.GetComponentInParent<GridEntity>() != null)
            {
                host = null;
                return false;
            }

            Vector3 normal = SnapOutwardNormal(host.transform, hit.normal);
            if (normal.sqrMagnitude < 0.0001f)
            {
                host = null;
                return false;
            }
            normal.Normalize();

            // Local +Y is the mount normal for compact connectors and utility pipe
            // prefabs. The target supplies a stable tangent direction even on a
            // sloped/radial surface; player rotation cycles around the mounted face.
            Vector3 axisV = Vector3.ProjectOnPlane(host.transform.up, normal);
            if (axisV.sqrMagnitude < 0.0001f) axisV = Vector3.ProjectOnPlane(host.transform.forward, normal);
            if (axisV.sqrMagnitude < 0.0001f) axisV = Vector3.ProjectOnPlane(Vector3.forward, normal);
            if (axisV.sqrMagnitude < 0.0001f) axisV = Vector3.ProjectOnPlane(Vector3.right, normal);
            if (axisV.sqrMagnitude < 0.0001f)
            {
                host = null;
                return false;
            }
            axisV.Normalize();
            Vector3 axisU = Vector3.Cross(axisV, normal).normalized;
            axisV = Vector3.Cross(normal, axisU).normalized;
            bool isEnergyPipe = held.placedPrefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null
                || held.placedPrefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null;
            if (isEnergyPipe)
            {
                // For Energy Pipes attaching to a machine face:
                // Base orientation points forward straight out along normal.
                // _rotSteps enables rotating 90° along all axes (straight out, up, down, left, right).
                rot = Quaternion.LookRotation(normal, axisV) * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            }
            else
            {
                rot = Quaternion.LookRotation(axisV, normal) * Quaternion.Euler(0f, _rotSteps.y * 90f, 0f);
            }

            if (!TryGetPlacedBlockColliderProjectionRange(host, normal, out _, out float hostMaxNormal)
                || !TryGetPlacedBlockColliderProjectionRange(host, axisU, out float hostMinU, out float hostMaxU)
                || !TryGetPlacedBlockColliderProjectionRange(host, axisV, out float hostMinV, out float hostMaxV)
                || !TryGetPrefabColliderProjectionRange(held.placedPrefab, profile.colliders, rot, normal,
                    out float heldMinNormal, out _)
                || !TryGetPrefabColliderProjectionRange(held.placedPrefab, profile.colliders, rot, axisU,
                    out float heldMinU, out float heldMaxU)
                || !TryGetPrefabColliderProjectionRange(held.placedPrefab, profile.colliders, rot, axisV,
                    out float heldMinV, out float heldMaxV))
            {
                host = null;
                return false;
            }

            const float clearance = 0.002f;
            float spacing = Mathf.Max(0.25f, gridSize);
            float originU = Vector3.Dot(host.transform.position, axisU);
            float originV = Vector3.Dot(host.transform.position, axisV);
            float rootU = SnapSurfaceLatticeCoordinate(Vector3.Dot(hit.point, axisU), originU,
                hostMinU - heldMinU + clearance, hostMaxU - heldMaxU - clearance, spacing);
            float rootV = SnapSurfaceLatticeCoordinate(Vector3.Dot(hit.point, axisV), originV,
                hostMinV - heldMinV + clearance, hostMaxV - heldMaxV - clearance, spacing);
            float rootNormal = hostMaxNormal - heldMinNormal + clearance;
            pos = axisU * rootU + axisV * rootV + normal * rootNormal;

            lattice = new StaticSurfaceLatticePose
            {
                valid = true,
                center = axisU * ((hostMinU + hostMaxU) * 0.5f)
                    + axisV * ((hostMinV + hostMaxV) * 0.5f)
                    + normal * (hostMaxNormal + 0.006f),
                axisU = axisU,
                axisV = axisV,
                halfU = (hostMaxU - hostMinU) * 0.5f,
                halfV = (hostMaxV - hostMinV) * 0.5f,
                spacing = spacing
            };
            return true;
        }

        private static float SnapSurfaceLatticeCoordinate(float wanted, float origin,
            float minimum, float maximum, float spacing)
        {
            if (minimum > maximum) return Mathf.Clamp(wanted, maximum, minimum);
            int minStep = Mathf.CeilToInt((minimum - origin) / spacing);
            int maxStep = Mathf.FloorToInt((maximum - origin) / spacing);
            if (minStep > maxStep) return Mathf.Clamp(wanted, minimum, maximum);
            int step = Mathf.RoundToInt((wanted - origin) / spacing);
            step = Mathf.Clamp(step, minStep, maxStep);
            return origin + step * spacing;
        }

        /// <summary>Portal roots sit at their collider centre, unlike ordinary
        /// floor blocks. Align their true support plane to terrain so a 5 m frame
        /// stands on the ground rather than sinking half of its height below it.</summary>
        private void ApplyPortalSurfaceSupport(RaycastHit hit, BlockItem block, Quaternion rot, ref Vector3 pos)
        {
            if (block == null || block.placedPrefab == null || hit.collider == null) return;
            var profile = GetStaticPlacementPrefabProfile(block);
            if (!profile.isPortalPiece) return;
            Vector3 normal = hit.normal.sqrMagnitude > 0.0001f
                ? hit.normal.normalized
                : GravityProvider.GetUp(hit.point).normalized;
            if (!TryGetPrefabColliderProjectionRange(block.placedPrefab, profile.colliders, rot, normal,
                    out float heldMin, out _)) return;
            const float clearance = 0.002f;
            float desiredNormal = Vector3.Dot(hit.point, normal) - heldMin + clearance;
            pos += normal * (desiredNormal - Vector3.Dot(pos, normal));
        }

        /// <summary>
        /// Static pipes have their own local XYZ frame (especially on spherical terrain).
        /// Clicking an existing pipe face therefore extends the held matching pipe exactly
        /// one local cell along X/Y/Z instead of world-grid rounding into a different plane.
        /// </summary>
        private bool TryGetStaticPipeSnapPose(RaycastHit hit, BlockItem held, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = default;
            if (held == null || held.placedPrefab == null || hit.collider == null || !IsUnifiedPipe(held)) return false;

            MonoBehaviour target = hit.collider.GetComponentInParent<VoxelEngine.Transport.ItemPipe>();
            if (target == null) target = hit.collider.GetComponentInParent<VoxelEngine.Gas.GasPipe>();
            if (target == null) target = hit.collider.GetComponentInParent<VoxelEngine.Fluids.WaterPipe>();
            if (target == null || target.GetComponentInParent<GridEntity>() != null) return false;
            if (!IsMatchingStaticPipeFamily(held, target)) return false;

            Vector3 localHit = target.transform.InverseTransformPoint(hit.point);
            if (localHit.sqrMagnitude < 0.0001f)
                localHit = target.transform.InverseTransformDirection(hit.normal);
            Vector3 localAxis = NearestLocalCardinal(localHit);
            if (localAxis.sqrMagnitude < 0.0001f) return false;

            float step = Mathf.Max(0.01f, gridSize);
            pos = target.transform.position + target.transform.TransformDirection(localAxis).normalized * step;
            rot = target.transform.rotation * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
            return true;
        }

        /// <summary>
        /// Snap an ordinary static block to the clicked face of a large static placed
        /// block. Grid spacing is deliberately not part of this calculation: the two
        /// collider support planes determine the offset, so authored 1 m, 5 m, or
        /// asymmetric prefabs all meet edge-to-edge under their resolved rotations.
        /// Pipes, roads, conveyor/power factory parts and busbars retain their own
        /// connection rules, which are evaluated before this general fallback.
        /// </summary>
        private bool TryGetStaticPlacedBlockEdgeSnapPose(
            RaycastHit hit, BlockItem held, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = default;
            if (!gridSnap || held == null || held.placedPrefab == null || hit.collider == null)
                return false;
            var heldProfile = GetStaticPlacementPrefabProfile(held);
            if (heldProfile.usesDedicatedSnap) return false;

            var target = hit.collider.GetComponentInParent<PlacedBlock>();
            if (target == null || target.GetComponentInParent<GridEntity>() != null)
                return false;
            if (hit.collider.GetComponentInParent<VoxelEngine.Power.PowerBusbar>() != null)
                return false;

            Vector3 normal = SnapOutwardNormal(target.transform, hit.normal);
            if (normal.sqrMagnitude < 0.0001f) return false;
            normal.Normalize();

            // A static neighbour is the orientation authority. This keeps the new
            // piece co-planar with it on planets and preserves player rotation steps
            // as a deliberate 90-degree override.
            rot = target.transform.rotation
                * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);

            if (!TryGetPlacedBlockColliderProjectionRange(target, normal, out float targetMin, out float targetMax)
                || !TryGetPrefabColliderProjectionRange(held.placedPrefab, heldProfile.colliders, rot, normal, out float heldMin, out float heldMax))
                return false;

            // Keep the familiar one-metre lattice for small static blocks. A large
            // footprint along the clicked face is where centre-grid rounding could
            // previously put the new object inside the target.
            float largeThreshold = Mathf.Max(1.05f, Mathf.Max(0.01f, gridSize) + 0.05f);
            if (targetMax - targetMin <= largeThreshold && heldMax - heldMin <= largeThreshold)
                return false;

            // Root origins share the clicked face's tangent plane; only the normal
            // coordinate comes from the collider support distances. The 1 mm gap
            // avoids a physics contact being interpreted as an overlap while remaining
            // visually and portal-grid-wise flush.
            const float contactClearance = 0.001f;
            float rootNormal = targetMax - heldMin + contactClearance;
            pos = Vector3.ProjectOnPlane(target.transform.position, normal) + normal * rootNormal;
            return true;
        }

        /// <summary>
        /// Prefab classification is immutable during a play session. Cache it once per
        /// held item instead of walking the same prefab hierarchy every ghost frame.
        /// </summary>
        private StaticPlacementPrefabProfile GetStaticPlacementPrefabProfile(BlockItem held)
        {
            if (_staticPlacementProfiles.TryGetValue(held, out var profile)) return profile;

            var prefab = held != null ? held.placedPrefab : null;
            bool isThinConduit = prefab != null && IsThinConduitPlacement(held);
            bool isPortalPiece = prefab != null
                && (prefab.GetComponent<VoxelEngine.Building.PortalFrameBlock>() != null
                 || prefab.GetComponent<VoxelEngine.Building.PortalControllerBlock>() != null);
            bool isSurfaceAttachment = prefab != null
                && (isThinConduit
                 || prefab.GetComponentInChildren<VoxelEngine.Simulation.CompactVoltageStation>(true) != null);
            bool hasTieredBuildPiece = prefab != null
                && (prefab.GetComponentInChildren<VoxelEngine.Building.Tiered.PlacedTieredBlock>(true) != null
                    || prefab.GetComponentInChildren<VoxelEngine.Building.Tiered.BuildSocket>(true) != null);
            bool hasDynamicBody = prefab != null && prefab.GetComponentInChildren<Rigidbody>(true) != null;
            bool hasDedicatedStaticPart = prefab != null
                && prefab.GetComponentInChildren<VoxelEngine.Power.Wind.WindTurbinePart>(true) != null;
            bool usesDedicatedSnap = prefab == null
                || isThinConduit
                || VoxelEngine.Building.RoadPaver.IsRoadBlock(held)
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorChute>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.Funnel>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Simulation.CompactVoltageStation>(true) != null;
            profile = new StaticPlacementPrefabProfile
            {
                colliders = prefab != null ? prefab.GetComponentsInChildren<Collider>(true) : System.Array.Empty<Collider>(),
                renderers = prefab != null ? prefab.GetComponentsInChildren<Renderer>(true) : System.Array.Empty<Renderer>(),
                isThinConduit = isThinConduit,
                isPortalPiece = isPortalPiece,
                isSurfaceAttachment = isSurfaceAttachment,
                usesInteriorLattice = prefab != null && !usesDedicatedSnap && !isPortalPiece
                    && !hasTieredBuildPiece && !hasDynamicBody && !hasDedicatedStaticPart,
                portalHalfExtents = isPortalPiece ? PortalPieceHalfExtents(prefab) : Vector3.zero,
                usesDedicatedSnap = usesDedicatedSnap,
                anchorAtPivot = prefab != null
                    && prefab.GetComponentInChildren<VoxelEngine.Building.PlacementPivotAnchor>(true) != null
            };
            _staticPlacementProfiles[held] = profile;
            return profile;
        }

        /// <summary>
        /// Gets the actual support interval of all enabled colliders on a placed
        /// static block along <paramref name="normal"/>. Box, sphere and capsule
        /// colliders retain their oriented/scaled geometry; mesh colliders use their
        /// transformed mesh bounds as a conservative enclosing support volume.
        /// </summary>
        private bool TryGetPlacedBlockColliderProjectionRange(
            PlacedBlock placed, Vector3 normal, out float min, out float max)
        {
            min = float.PositiveInfinity;
            max = float.NegativeInfinity;
            bool any = false;
            if (placed == null) return false;

            _staticSnapColliders.Clear();
            placed.GetComponentsInChildren<Collider>(true, _staticSnapColliders);
            for (int i = 0; i < _staticSnapColliders.Count; i++)
            {
                var collider = _staticSnapColliders[i];
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                EncapsulateWorldColliderProjection(collider, normal, ref any, ref min, ref max);
            }
            return any;
        }

        /// <summary>Projection bounds of a prefab's visible renderer geometry in
        /// its placed orientation. Used to anchor replacement station art whose
        /// collider/root pivot is absent or does not match the visible model.</summary>
        private static bool TryGetPrefabRendererProjectionRange(
            GameObject prefab, Renderer[] renderers, Quaternion rootRotation, Vector3 normal,
            out float min, out float max)
        {
            min = float.PositiveInfinity;
            max = float.NegativeInfinity;
            bool any = false;
            if (prefab == null || renderers == null) return false;

            Transform root = prefab.transform;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                Bounds local = renderer.localBounds;
                Vector3 center = local.center;
                Vector3 extents = local.extents;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 localPoint = center + new Vector3(
                        (corner & 1) == 0 ? -extents.x : extents.x,
                        (corner & 2) == 0 ? -extents.y : extents.y,
                        (corner & 4) == 0 ? -extents.z : extents.z);
                    Vector3 prefabWorldPoint = renderer.transform.TransformPoint(localPoint);
                    Vector3 rootLocal = root.InverseTransformPoint(prefabWorldPoint);
                    Vector3 placedPoint = rootRotation * Vector3.Scale(rootLocal, root.localScale);
                    float projection = Vector3.Dot(placedPoint, normal);
                    if (projection < min) min = projection;
                    if (projection > max) max = projection;
                    any = true;
                }
            }
            return any;
        }

        /// <summary>
        /// Gets the support interval a prefab's enabled colliders will occupy when
        /// instantiated at the world origin with <paramref name="rootRotation"/>.
        /// This is intentionally calculated from prefab-local collider geometry rather
        /// than Collider.bounds, which is not a reliable placed-world extent for an
        /// asset and loses the intended rotation.
        /// </summary>
        private static bool TryGetPrefabColliderProjectionRange(
            GameObject prefab, Collider[] colliders, Quaternion rootRotation, Vector3 normal, out float min, out float max)
        {
            min = float.PositiveInfinity;
            max = float.NegativeInfinity;
            bool any = false;
            if (prefab == null) return false;

            Transform root = prefab.transform;
            Vector3 ToPlacedPoint(Vector3 prefabWorldPoint)
            {
                Vector3 rootLocal = root.InverseTransformPoint(prefabWorldPoint);
                return rootRotation * Vector3.Scale(rootLocal, root.localScale);
            }
            Vector3 ToPlacedVector(Vector3 prefabWorldVector)
            {
                Vector3 rootLocal = root.InverseTransformVector(prefabWorldVector);
                return rootRotation * Vector3.Scale(rootLocal, root.localScale);
            }

            if (colliders == null) return false;
            for (int i = 0; i < colliders.Length; i++)
            {
                var collider = colliders[i];
                if (collider == null || !collider.enabled || collider.isTrigger) continue;

                if (collider is BoxCollider box)
                {
                    Vector3 center = ToPlacedPoint(box.transform.TransformPoint(box.center));
                    Vector3 halfX = ToPlacedVector(box.transform.TransformVector(Vector3.right * box.size.x * 0.5f));
                    Vector3 halfY = ToPlacedVector(box.transform.TransformVector(Vector3.up * box.size.y * 0.5f));
                    Vector3 halfZ = ToPlacedVector(box.transform.TransformVector(Vector3.forward * box.size.z * 0.5f));
                    EncapsulateProjectedBox(center, halfX, halfY, halfZ, normal, ref any, ref min, ref max);
                    continue;
                }

                if (collider is SphereCollider sphere)
                {
                    Vector3 center = ToPlacedPoint(sphere.transform.TransformPoint(sphere.center));
                    Vector3 radiusX = ToPlacedVector(sphere.transform.TransformVector(Vector3.right * sphere.radius));
                    Vector3 radiusY = ToPlacedVector(sphere.transform.TransformVector(Vector3.up * sphere.radius));
                    Vector3 radiusZ = ToPlacedVector(sphere.transform.TransformVector(Vector3.forward * sphere.radius));
                    EncapsulateProjectedSphere(center, radiusX, radiusY, radiusZ, normal, ref any, ref min, ref max);
                    continue;
                }

                if (collider is CapsuleCollider capsule)
                {
                    EncapsulatePrefabCapsuleProjection(capsule, ToPlacedPoint, ToPlacedVector, normal, ref any, ref min, ref max);
                    continue;
                }

                if (collider is MeshCollider mesh && mesh.sharedMesh != null)
                {
                    Bounds bounds = mesh.sharedMesh.bounds;
                    Vector3 center = ToPlacedPoint(mesh.transform.TransformPoint(bounds.center));
                    Vector3 halfX = ToPlacedVector(mesh.transform.TransformVector(Vector3.right * bounds.extents.x));
                    Vector3 halfY = ToPlacedVector(mesh.transform.TransformVector(Vector3.up * bounds.extents.y));
                    Vector3 halfZ = ToPlacedVector(mesh.transform.TransformVector(Vector3.forward * bounds.extents.z));
                    EncapsulateProjectedBox(center, halfX, halfY, halfZ, normal, ref any, ref min, ref max);
                }
            }
            return any;
        }

        private static void EncapsulateWorldColliderProjection(
            Collider collider, Vector3 normal, ref bool any, ref float min, ref float max)
        {
            if (collider is BoxCollider box)
            {
                Vector3 center = box.transform.TransformPoint(box.center);
                Vector3 halfX = box.transform.TransformVector(Vector3.right * box.size.x * 0.5f);
                Vector3 halfY = box.transform.TransformVector(Vector3.up * box.size.y * 0.5f);
                Vector3 halfZ = box.transform.TransformVector(Vector3.forward * box.size.z * 0.5f);
                EncapsulateProjectedBox(center, halfX, halfY, halfZ, normal, ref any, ref min, ref max);
                return;
            }

            if (collider is SphereCollider sphere)
            {
                Vector3 center = sphere.transform.TransformPoint(sphere.center);
                Vector3 radiusX = sphere.transform.TransformVector(Vector3.right * sphere.radius);
                Vector3 radiusY = sphere.transform.TransformVector(Vector3.up * sphere.radius);
                Vector3 radiusZ = sphere.transform.TransformVector(Vector3.forward * sphere.radius);
                EncapsulateProjectedSphere(center, radiusX, radiusY, radiusZ, normal, ref any, ref min, ref max);
                return;
            }

            if (collider is CapsuleCollider capsule)
            {
                EncapsulateWorldCapsuleProjection(capsule, normal, ref any, ref min, ref max);
                return;
            }

            if (collider is MeshCollider mesh && mesh.sharedMesh != null)
            {
                Bounds bounds = mesh.sharedMesh.bounds;
                Vector3 center = mesh.transform.TransformPoint(bounds.center);
                Vector3 halfX = mesh.transform.TransformVector(Vector3.right * bounds.extents.x);
                Vector3 halfY = mesh.transform.TransformVector(Vector3.up * bounds.extents.y);
                Vector3 halfZ = mesh.transform.TransformVector(Vector3.forward * bounds.extents.z);
                EncapsulateProjectedBox(center, halfX, halfY, halfZ, normal, ref any, ref min, ref max);
                return;
            }

            // Unknown collider subclasses still receive a safe support range. This
            // fallback is conservative for rotated shapes, preferring a tiny visual
            // gap to ever placing a large prefab inside an existing static block.
            Bounds fallback = collider.bounds;
            float centerProjection = Vector3.Dot(normal, fallback.center);
            float extent = Mathf.Abs(normal.x) * fallback.extents.x
                + Mathf.Abs(normal.y) * fallback.extents.y
                + Mathf.Abs(normal.z) * fallback.extents.z;
            EncapsulateProjection(centerProjection - extent, centerProjection + extent, ref any, ref min, ref max);
        }

        private static void EncapsulateProjectedBox(
            Vector3 center, Vector3 halfX, Vector3 halfY, Vector3 halfZ, Vector3 normal,
            ref bool any, ref float min, ref float max)
        {
            float centerProjection = Vector3.Dot(normal, center);
            float extent = Mathf.Abs(Vector3.Dot(normal, halfX))
                + Mathf.Abs(Vector3.Dot(normal, halfY))
                + Mathf.Abs(Vector3.Dot(normal, halfZ));
            EncapsulateProjection(centerProjection - extent, centerProjection + extent, ref any, ref min, ref max);
        }

        private static void EncapsulateProjectedSphere(
            Vector3 center, Vector3 radiusX, Vector3 radiusY, Vector3 radiusZ, Vector3 normal,
            ref bool any, ref float min, ref float max)
        {
            float centerProjection = Vector3.Dot(normal, center);
            // Physics scales SphereCollider by its largest transform axis. Match that
            // conservative physical volume instead of treating a non-uniformly scaled
            // sphere as an ellipsoid that could underestimate its support plane.
            float extent = Mathf.Max(radiusX.magnitude, Mathf.Max(radiusY.magnitude, radiusZ.magnitude));
            EncapsulateProjection(centerProjection - extent, centerProjection + extent, ref any, ref min, ref max);
        }

        private static void EncapsulateWorldCapsuleProjection(
            CapsuleCollider capsule, Vector3 normal, ref bool any, ref float min, ref float max)
        {
            Vector3 ToWorldPoint(Vector3 localPoint) => capsule.transform.TransformPoint(localPoint);
            Vector3 ToWorldVector(Vector3 localVector) => capsule.transform.TransformVector(localVector);
            EncapsulateCapsuleProjection(capsule, ToWorldPoint, ToWorldVector, normal, ref any, ref min, ref max);
        }

        private static void EncapsulatePrefabCapsuleProjection(
            CapsuleCollider capsule, System.Func<Vector3, Vector3> toPlacedPoint,
            System.Func<Vector3, Vector3> toPlacedVector, Vector3 normal,
            ref bool any, ref float min, ref float max)
        {
            EncapsulateCapsuleProjection(capsule, toPlacedPoint, toPlacedVector, normal, ref any, ref min, ref max);
        }

        private static void EncapsulateCapsuleProjection(
            CapsuleCollider capsule, System.Func<Vector3, Vector3> toPoint,
            System.Func<Vector3, Vector3> toVector, Vector3 normal,
            ref bool any, ref float min, ref float max)
        {
            Vector3 axis = capsule.direction == 0 ? Vector3.right
                : capsule.direction == 2 ? Vector3.forward : Vector3.up;
            Vector3 center = toPoint(capsule.center);
            Vector3 axisWorld = toVector(axis);
            float axisLength = axisWorld.magnitude;
            if (axisLength < 0.0001f) return;

            float lineHalf = Mathf.Max(0f, capsule.height * 0.5f - capsule.radius) * axisLength;
            Vector3 radiusX = toVector(Vector3.right * capsule.radius);
            Vector3 radiusY = toVector(Vector3.up * capsule.radius);
            Vector3 radiusZ = toVector(Vector3.forward * capsule.radius);
            float capExtent = Mathf.Sqrt(
                Mathf.Pow(Vector3.Dot(normal, radiusX), 2f)
                + Mathf.Pow(Vector3.Dot(normal, radiusY), 2f)
                + Mathf.Pow(Vector3.Dot(normal, radiusZ), 2f));
            float extent = Mathf.Abs(Vector3.Dot(normal, axisWorld.normalized)) * lineHalf + capExtent;
            float centerProjection = Vector3.Dot(normal, center);
            EncapsulateProjection(centerProjection - extent, centerProjection + extent, ref any, ref min, ref max);
        }

        private static void EncapsulateProjection(float lower, float upper, ref bool any, ref float min, ref float max)
        {
            if (!any)
            {
                min = lower;
                max = upper;
                any = true;
                return;
            }
            min = Mathf.Min(min, lower);
            max = Mathf.Max(max, upper);
        }

        private static bool IsMatchingStaticPipeFamily(BlockItem held, MonoBehaviour target)
        {
            if (held == null || held.placedPrefab == null || target == null) return false;
            bool item = held.placedPrefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null;
            bool gas = held.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null;
            bool liquid = held.placedPrefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null;
            return (item && target is VoxelEngine.Transport.ItemPipe)
                || (gas && target is VoxelEngine.Gas.GasPipe)
                || (liquid && target is VoxelEngine.Fluids.WaterPipe);
        }

        private bool TryGetFactorySnapPose(RaycastHit hit, BlockItem block, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = default;
            if (block == null || block.placedPrefab == null || hit.collider == null) return false;

            var placingBeltComponent = block.placedPrefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorBelt>(true);
            bool placingBelt = placingBeltComponent != null;
            bool placingChute = block.placedPrefab.GetComponentInChildren<VoxelEngine.Simulation.ConveyorChute>(true) != null;
            bool placingFunnel = block.placedPrefab.GetComponentInChildren<VoxelEngine.Simulation.Funnel>(true) != null;
            bool placingPowerPipe = block.placedPrefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null;
            bool placingDataPipe = block.placedPrefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null;
            bool placingCompactPower = block.placedPrefab.GetComponentInChildren<VoxelEngine.Simulation.CompactVoltageStation>(true) != null;
            if (!placingBelt && !placingChute && !placingFunnel && !placingPowerPipe && !placingDataPipe && !placingCompactPower) return false;
            var selectedConveyorShape = placingBelt
                ? ResolveConveyorBuildShape(placingBeltComponent, hit)
                : VoxelEngine.Simulation.ConveyorShape.Straight;

            float factorySpacing = Mathf.Max(gridSize, 1f);
            var targetBelt = hit.collider.GetComponentInParent<VoxelEngine.Simulation.ConveyorBelt>();
            if (placingBelt && targetBelt != null)
            {
                var placingShape = selectedConveyorShape;
                if (!targetBelt.autoShape)
                {
                    rot = targetBelt.transform.rotation;
                    Vector3 localEntry = ConveyorLocalEntryOffset(placingShape);
                    pos = targetBelt.GetExitSocketPosition() - rot * localEntry;
                    return true;
                }
                if (placingShape == VoxelEngine.Simulation.ConveyorShape.RampUp)
                {
                    pos = targetBelt.transform.position + targetBelt.transform.forward * factorySpacing;
                    rot = targetBelt.transform.rotation;
                    return true;
                }
                if (placingShape == VoxelEngine.Simulation.ConveyorShape.RampDown)
                {
                    pos = targetBelt.transform.position
                        + targetBelt.transform.forward * factorySpacing
                        - targetBelt.transform.up * factorySpacing;
                    rot = targetBelt.transform.rotation;
                    return true;
                }
                if (placingShape == VoxelEngine.Simulation.ConveyorShape.VerticalUp
                    || placingShape == VoxelEngine.Simulation.ConveyorShape.VerticalDown)
                {
                    rot = targetBelt.transform.rotation;
                    Vector3 localEntry = ConveyorLocalEntryOffset(placingShape);
                    pos = targetBelt.GetExitSocketPosition() - rot * localEntry;
                    return true;
                }

                Vector3 localHit = targetBelt.transform.InverseTransformPoint(hit.point);
                Vector3 snapDirection;
                bool sideSnap = Mathf.Abs(localHit.x) > Mathf.Abs(localHit.z);
                if (sideSnap)
                    snapDirection = targetBelt.transform.right * Mathf.Sign(Mathf.Approximately(localHit.x, 0f) ? 1f : localHit.x);
                else
                    snapDirection = targetBelt.transform.forward * Mathf.Sign(Mathf.Approximately(localHit.z, 0f) ? 1f : localHit.z);

                // Keep belts level. Rotation remains player-controlled so side
                // placement can create a parallel lane, feed into the target belt,
                // or make a clean turn with the BuildRotate key.
                pos = targetBelt.transform.position + snapDirection.normalized * Mathf.Max(gridSize, 1f);
                rot = targetBelt.transform.rotation * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                return true;
            }

            if (placingChute && targetBelt != null)
            {
                Vector3 beltUp = targetBelt.transform.up;
                float normalHeight = Vector3.Dot(hit.normal.normalized, beltUp);
                float localHeight = Vector3.Dot(hit.point - targetBelt.transform.position, beltUp);
                bool snapAbove = normalHeight > 0.45f
                    || (Mathf.Abs(normalHeight) <= 0.45f && localHeight > 0.30f);
                float verticalSign = snapAbove ? 1f : -1f;
                pos = targetBelt.transform.position + beltUp * verticalSign * factorySpacing;
                rot = targetBelt.transform.rotation;
                return true;
            }

            if (placingFunnel && targetBelt != null)
            {
                pos = targetBelt.transform.position - targetBelt.transform.forward * factorySpacing;
                rot = targetBelt.transform.rotation;
                return true;
            }

            if (placingBelt && (selectedConveyorShape == VoxelEngine.Simulation.ConveyorShape.VerticalUp
                                || selectedConveyorShape == VoxelEngine.Simulation.ConveyorShape.VerticalDown))
            {
                var targetPorts = hit.collider.GetComponentInParent<PortConfig>();
                if (TryGetVerticalItemPortSnap(targetPorts, hit, factorySpacing, out pos, out rot))
                    return true;
            }

            if (placingChute)
            {
                var targetPorts = hit.collider.GetComponentInParent<PortConfig>();
                if (TryGetVerticalItemPortSnap(targetPorts, hit, factorySpacing, out pos, out rot))
                    return true;
            }

            var targetChute = hit.collider.GetComponentInParent<VoxelEngine.Simulation.ConveyorChute>();
            if (placingBelt && targetChute != null)
            {
                Vector3 localHit = targetChute.transform.InverseTransformPoint(hit.point);
                float verticalSign = localHit.y < 0f ? -1f : 1f;
                pos = targetChute.transform.position + targetChute.transform.up * verticalSign * factorySpacing;
                rot = targetChute.transform.rotation;
                return true;
            }

            if (placingChute && targetChute != null)
            {
                Vector3 localHit = targetChute.transform.InverseTransformPoint(hit.point);
                float verticalSign = localHit.y < 0f ? -1f : 1f;
                pos = targetChute.transform.position + targetChute.transform.up * verticalSign * factorySpacing;
                rot = targetChute.transform.rotation;
                return true;
            }

            var targetFunnel = hit.collider.GetComponentInParent<VoxelEngine.Simulation.Funnel>();
            if (placingFunnel && TryGetInventoryLikeAnchor(hit, out var inventoryAnchor))
            {
                Vector3 outward = SnapOutwardNormal(inventoryAnchor.transform, hit.normal);
                pos = inventoryAnchor.transform.position + outward * factorySpacing;
                Vector3 up = GravityProvider.GetUp(pos);
                Vector3 forward = Vector3.ProjectOnPlane(outward, up);
                if (forward.sqrMagnitude < 0.001f) forward = Vector3.ProjectOnPlane(inventoryAnchor.transform.forward, up);
                if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
                rot = Quaternion.LookRotation(forward.normalized, up);
                return true;
            }

            if (!placingFunnel && targetFunnel != null && IsInventoryLikePlacement(block))
            {
                Vector3 inventoryDir = targetFunnel.transform.TransformDirection(targetFunnel.inventoryDirection.normalized);
                pos = targetFunnel.transform.position + inventoryDir * factorySpacing;
                rot = targetFunnel.transform.rotation;
                return true;
            }

            var targetPowerNode = hit.collider.GetComponentInParent<VoxelEngine.Power.PowerNode>();
            if (placingCompactPower && targetPowerNode != null)
            {
                Vector3 normal = hit.normal.sqrMagnitude > 0.001f ? hit.normal.normalized : (hit.point - targetPowerNode.transform.position).normalized;
                if (normal.sqrMagnitude < 0.001f) normal = targetPowerNode.transform.forward;
                float spacing = Mathf.Max(gridSize, 1f);
                pos = targetPowerNode.transform.position + normal * spacing;
                Vector3 up = VoxelEngine.Cosmos.GravityProvider.GetUp(pos);
                Vector3 forward = Vector3.ProjectOnPlane(-normal, up);
                if (forward.sqrMagnitude < 0.001f) forward = Vector3.ProjectOnPlane(targetPowerNode.transform.forward, up);
                if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
                rot = Quaternion.LookRotation(forward.normalized, up) * Quaternion.Euler(_rotSteps.x * 90f, _rotSteps.y * 90f, _rotSteps.z * 90f);
                return true;
            }

            var targetPipe = hit.collider.GetComponentInParent<VoxelEngine.Power.PowerCable>();
            if (placingPowerPipe && targetPipe != null)
            {
                // 18.7.1-dev: only a FREE end is a target. Every joined end already has a
                // pipe on it, and snapping the next one onto that shared point laid it
                // straight through its neighbour - which the placement check then refused
                // as "cell already built", the exact report from the Dev branch.
                // No free end left on this pipe means it is fully plugged. Fall through so
                // the ground magnet below can still continue a run that ends nearby.
                if (TryGetFreeConduitEndpoint(targetPipe.transform, targetPipe.variant,
                        targetPipe.straightLength, hit.point, out var freeEnd))
                {
                    pos = BuildConduitAttachPose(freeEnd,
                        VoxelEngine.Power.EnergyPipeSelection.Variant,
                        VoxelEngine.Power.EnergyPipeSelection.StraightLength,
                        _rotSteps, out rot);
                    _conduitJointActive = true;
                    _conduitJointPoint = freeEnd.Position;
                    return true;
                }
            }

            // Data pipe → data pipe (14.41.0): identical endpoint snap, driven
            // by the data pipe's own wheel selection. Plug meets plug.
            var targetDataPipe = hit.collider.GetComponentInParent<VoxelEngine.Networks.DataCable>();
            if (placingDataPipe && targetDataPipe != null)
            {
                if (TryGetFreeConduitEndpoint(targetDataPipe.transform, targetDataPipe.variant,
                        targetDataPipe.straightLength, hit.point, out var freeDataEnd))
                {
                    pos = BuildConduitAttachPose(freeDataEnd,
                        VoxelEngine.Networks.DataPipeSelection.Variant,
                        VoxelEngine.Networks.DataPipeSelection.StraightLength,
                        _rotSteps, out rot);
                    _conduitJointActive = true;
                    _conduitJointPoint = freeDataEnd.Position;
                    return true;
                }
            }

            // 18.7.1-dev: a pipe run is built by clicking the ground next to the pipe you
            // just laid, not by hitting a 6 cm cable with the crosshair. Without this the
            // ground click took the raw terrain hit point, so each segment in a run sat at
            // its own height. A nearby free end now wins over the ground.
            if (TryGetNearbyConduitEndpointPose(hit, block, out pos, out rot))
                return true;

            return false;
        }

        /// <summary>One conduit socket in world space, ready to hang the next fitting on.</summary>
        private readonly struct ConduitEndpoint
        {
            public readonly Vector3 Position;
            public readonly Vector3 Normal;
            public readonly Vector3 Up;

            public ConduitEndpoint(Vector3 position, Vector3 normal, Vector3 up)
            {
                Position = position;
                Normal = normal;
                Up = up;
            }
        }

        /// <summary>
        /// The nearest socket of <paramref name="owner"/> that nothing is plugged into yet.
        /// An end that already carries a fitting is skipped, so a run grows outwards instead
        /// of laying a second pipe over the first.
        /// </summary>
        private static bool TryGetFreeConduitEndpoint(Transform owner, VoxelEngine.Power.EnergyPipeVariant variant,
            int straightLength, Vector3 aimPoint, out ConduitEndpoint endpoint)
        {
            endpoint = default;
            if (owner == null) return false;

            var local = VoxelEngine.Power.EnergyPipeMeshBuilder.GetLocalEndpoints(variant, straightLength);
            float best = float.MaxValue;
            bool found = false;
            for (int i = 0; i < local.Count; i++)
            {
                Vector3 world = owner.TransformPoint(local[i].Position);
                if (ConduitEndpointIsClaimed(world, owner)) continue;
                float d = (world - aimPoint).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                endpoint = new ConduitEndpoint(
                    world,
                    owner.TransformDirection(local[i].Normal).normalized,
                    owner.TransformDirection(local[i].Up).normalized);
                found = true;
            }
            return found;
        }

        /// <summary>
        /// True when the held conduit would be laid on top of another conduit running the
        /// same way - the same fitting placed twice - as opposed to joining one. Distance
        /// alone cannot tell those apart, because a straight continuation is deliberately
        /// rooted on the socket it plugs into.
        /// </summary>
        private static bool ConduitWouldDuplicate(Vector3 pos, Quaternion rot, bool energy)
        {
            Vector3 heading = rot * Vector3.forward;
            int count = Physics.OverlapSphereNonAlloc(pos, 0.30f, s_placementOverlapProbe,
                ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var col = s_placementOverlapProbe[i];
                s_placementOverlapProbe[i] = null;
                if (col == null || col.isTrigger) continue;

                Transform other = null;
                if (energy)
                {
                    var cable = col.GetComponentInParent<VoxelEngine.Power.PowerCable>();
                    if (cable != null) other = cable.transform;
                }
                else
                {
                    var data = col.GetComponentInParent<VoxelEngine.Networks.DataCable>();
                    if (data != null) other = data.transform;
                }
                if (other == null) continue;
                if ((other.position - pos).sqrMagnitude >= 0.25f * 0.25f) continue;
                // Same spot and same heading: the same pipe, twice. Anything else that
                // meets us here is a joint.
                if (Vector3.Dot(heading, other.forward) > 0.9f) return true;
            }
            return false;
        }

        /// <summary>
        /// True when the aim point sits past the free end rather than beside it. This is what
        /// makes the ground magnet mean "continue this run" and nothing else.
        /// </summary>
        private static bool AimsBeyondConduitEnd(in ConduitEndpoint endpoint, Vector3 aimPoint)
        {
            Vector3 toAim = aimPoint - endpoint.Position;
            if (toAim.sqrMagnitude < 0.0001f) return true;
            return Vector3.Dot(toAim.normalized, endpoint.Normal) >= 0.15f;
        }

        /// <summary>True when a conduit other than <paramref name="owner"/> already occupies this socket.</summary>
        private static bool ConduitEndpointIsClaimed(Vector3 worldPoint, Transform owner)
        {
            int count = Physics.OverlapSphereNonAlloc(worldPoint, ConduitJointRadius, s_pipeEndpointProbe,
                ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var col = s_pipeEndpointProbe[i];
                s_pipeEndpointProbe[i] = null;
                if (col == null) continue;

                var energy = col.GetComponentInParent<VoxelEngine.Power.PowerCable>();
                if (energy != null && energy.transform != owner) return true;

                var data = col.GetComponentInParent<VoxelEngine.Networks.DataCable>();
                if (data != null && data.transform != owner) return true;
            }
            return false;
        }

        /// <summary>
        /// Pose for a held conduit whose entry socket is seated on <paramref name="endpoint"/>.
        /// Shared by both conduit families so an energy pipe and a data pipe can never drift
        /// apart on how a joint is built.
        /// </summary>
        private static Vector3 BuildConduitAttachPose(in ConduitEndpoint endpoint,
            VoxelEngine.Power.EnergyPipeVariant heldVariant, int heldLength, Vector3 rotSteps, out Quaternion rot)
        {
            Quaternion alignRot = Quaternion.LookRotation(endpoint.Normal, endpoint.Up);
            rot = alignRot * Quaternion.Euler(rotSteps.x * 90f, rotSteps.y * 90f, rotSteps.z * 90f);

            var heldEndpoints = VoxelEngine.Power.EnergyPipeMeshBuilder.GetLocalEndpoints(heldVariant, heldLength);
            Vector3 heldEntryLocal = heldEndpoints.Count > 0 ? heldEndpoints[0].Position : Vector3.zero;
            return endpoint.Position - rot * heldEntryLocal;
        }

        /// <summary>
        /// Continuation magnet for conduits laid on natural ground. Aiming at the ground near
        /// an existing pipe's free end snaps to that end, so a run stays one flush line at one
        /// height instead of a staircase of segments each seated at its own terrain hit point.
        /// Decks, walls, machines and placed blocks are excluded - they own their own lattice
        /// and reach this code through the surface-attachment and deck snaps above.
        /// </summary>
        private bool TryGetNearbyConduitEndpointPose(RaycastHit hit, BlockItem block, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = default;
            if (block == null || block.placedPrefab == null || hit.collider == null) return false;
            if (HasStaticPlacementLatticeHost(hit.collider)) return false;

            var heldEnergy = block.placedPrefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true);
            var heldData = heldEnergy == null
                ? block.placedPrefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true)
                : null;
            if (heldEnergy == null && heldData == null) return false;

            int count = Physics.OverlapSphereNonAlloc(hit.point, ConduitMagnetRadius, s_conduitMagnetProbe,
                ~0, QueryTriggerInteraction.Ignore);
            ConduitEndpoint bestEndpoint = default;
            float bestDist = float.MaxValue;
            bool bestBeyond = false;
            bool found = false;

            // Two candidates are good enough to continue a run: an end the crosshair is
            // aimed PAST (a clean extension), and an end the crosshair is basically ON
            // (within a fitting's width) - a player standing over a joint and clicking the
            // ground next to it means "carry on from here". A clean extension always beats
            // an accidental neighbour, and distance breaks the tie, so a parallel line laid
            // a metre to the side is still its own line.
            const float OnTheEnd = 0.6f;

            for (int i = 0; i < count; i++)
            {
                var col = s_conduitMagnetProbe[i];
                s_conduitMagnetProbe[i] = null;
                if (col == null) continue;

                Transform owner;
                VoxelEngine.Power.EnergyPipeVariant variant;
                int length;
                if (heldEnergy != null)
                {
                    var cable = col.GetComponentInParent<VoxelEngine.Power.PowerCable>();
                    if (cable == null) continue;
                    owner = cable.transform;
                    variant = cable.variant;
                    length = cable.straightLength;
                }
                else
                {
                    var dataCable = col.GetComponentInParent<VoxelEngine.Networks.DataCable>();
                    if (dataCable == null) continue;
                    owner = dataCable.transform;
                    variant = dataCable.variant;
                    length = dataCable.straightLength;
                }

                if (!TryGetFreeConduitEndpoint(owner, variant, length, hit.point, out var candidate)) continue;

                bool beyond = AimsBeyondConduitEnd(candidate, hit.point);
                float d = (candidate.Position - hit.point).sqrMagnitude;
                if (!beyond && d > OnTheEnd * OnTheEnd) continue;

                if (found)
                {
                    if (bestBeyond != beyond)
                    {
                        // Keep the clean extension over a neighbour that merely happens
                        // to be within reach of the crosshair.
                        if (bestBeyond) continue;
                    }
                    else if (d >= bestDist) continue;
                }

                bestDist = d;
                bestBeyond = beyond;
                bestEndpoint = candidate;
                found = true;
            }

            if (!found) return false;

            pos = heldEnergy != null
                ? BuildConduitAttachPose(bestEndpoint, VoxelEngine.Power.EnergyPipeSelection.Variant,
                    VoxelEngine.Power.EnergyPipeSelection.StraightLength, _rotSteps, out rot)
                : BuildConduitAttachPose(bestEndpoint, VoxelEngine.Networks.DataPipeSelection.Variant,
                    VoxelEngine.Networks.DataPipeSelection.StraightLength, _rotSteps, out rot);
            _conduitJointActive = true;
            _conduitJointPoint = bestEndpoint.Position;
            return true;
        }

        private static VoxelEngine.Simulation.ConveyorShape InitialConveyorGhostShape(
            VoxelEngine.Simulation.ConveyorBuildMode mode) => mode switch
        {
            VoxelEngine.Simulation.ConveyorBuildMode.Ramp => VoxelEngine.Simulation.ConveyorShape.RampUp,
            VoxelEngine.Simulation.ConveyorBuildMode.Vertical => VoxelEngine.Simulation.ConveyorShape.VerticalUp,
            _ => VoxelEngine.Simulation.ConveyorShape.Straight
        };

        private void SetConveyorGhostShape(GameObject ghost, VoxelEngine.Simulation.ConveyorBelt belt,
            VoxelEngine.Simulation.ConveyorShape shape, Material material)
        {
            bool automatic = shape == VoxelEngine.Simulation.ConveyorShape.Straight;
            if (ghost == null || belt == null || (belt.shape == shape && belt.autoShape == automatic)) return;
            belt.SetBuildShape(shape);
            StripGhost(ghost, material);
            if (ghost == _ghost) _appliedGhostMaterial = null;
        }

        /// <summary>
        /// 17.44.0-dev: a run is laid along one axis of the lattice, so flat runs stay straight
        /// and PILLAR runs climb; a diagonal inside a straight run would leave a gap.
        /// </summary>
        private static VoxelEngine.Simulation.ConveyorShape ResolveRunBeltShape(
            VoxelEngine.Simulation.ConveyorBelt belt)
        {
            if (belt == null) return VoxelEngine.Simulation.ConveyorShape.Straight;
            var mode = VoxelEngine.Simulation.ConveyorShapeWheel.GetMode(belt.speed);
            if (mode == VoxelEngine.Simulation.ConveyorBuildMode.Straight)
                return VoxelEngine.Simulation.ConveyorShape.Straight;
            if (PlacementOptions.Pattern != PlacementPattern.Pillar)
                return VoxelEngine.Simulation.ConveyorShape.Straight;
            return mode == VoxelEngine.Simulation.ConveyorBuildMode.Ramp
                ? VoxelEngine.Simulation.ConveyorShape.RampUp
                : VoxelEngine.Simulation.ConveyorShape.VerticalUp;
        }

        private static VoxelEngine.Simulation.ConveyorShape ResolveConveyorBuildShape(
            VoxelEngine.Simulation.ConveyorBelt belt,
            RaycastHit hit)
        {
            if (belt == null) return VoxelEngine.Simulation.ConveyorShape.Straight;
            var mode = VoxelEngine.Simulation.ConveyorShapeWheel.GetMode(belt.speed);
            if (mode == VoxelEngine.Simulation.ConveyorBuildMode.Straight)
                return VoxelEngine.Simulation.ConveyorShape.Straight;

            Transform reference = null;
            var targetBelt = hit.collider != null ? hit.collider.GetComponentInParent<VoxelEngine.Simulation.ConveyorBelt>() : null;
            if (targetBelt != null) reference = targetBelt.transform;
            if (reference == null)
            {
                var targetChute = hit.collider != null ? hit.collider.GetComponentInParent<VoxelEngine.Simulation.ConveyorChute>() : null;
                if (targetChute != null) reference = targetChute.transform;
            }
            if (reference == null)
            {
                var ports = hit.collider != null ? hit.collider.GetComponentInParent<PortConfig>() : null;
                if (ports != null) reference = ports.transform;
            }

            Vector3 up = reference != null ? reference.up : GravityProvider.GetUp(hit.point);
            Vector3 origin = reference != null ? reference.position : hit.point;
            float normalHeight = Vector3.Dot(hit.normal.normalized, up);
            float localHeight = Vector3.Dot(hit.point - origin, up);
            bool upward = normalHeight > 0.45f
                || (Mathf.Abs(normalHeight) <= 0.45f && localHeight > 0.30f);

            if (mode == VoxelEngine.Simulation.ConveyorBuildMode.Ramp)
                return upward ? VoxelEngine.Simulation.ConveyorShape.RampUp : VoxelEngine.Simulation.ConveyorShape.RampDown;
            return upward ? VoxelEngine.Simulation.ConveyorShape.VerticalUp : VoxelEngine.Simulation.ConveyorShape.VerticalDown;
        }

        private static Vector3 ConveyorLocalEntryOffset(VoxelEngine.Simulation.ConveyorShape shape)
        {
            return shape switch
            {
                VoxelEngine.Simulation.ConveyorShape.RampUp => new Vector3(0f, 0f, -0.5f),
                VoxelEngine.Simulation.ConveyorShape.RampDown => new Vector3(0f, 1f, -0.5f),
                VoxelEngine.Simulation.ConveyorShape.VerticalUp => Vector3.zero,
                VoxelEngine.Simulation.ConveyorShape.VerticalDown => Vector3.up,
                _ => Vector3.back * 0.5f
            };
        }

        private static bool TryGetVerticalItemPortSnap(
            PortConfig ports,
            RaycastHit hit,
            float spacing,
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = default;
            if (ports == null) return false;

            bool found = false;
            CubeFace selectedFace = CubeFace.PosY;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < 2; i++)
            {
                CubeFace face = i == 0 ? CubeFace.PosY : CubeFace.NegY;
                if (!ports.IsFaceEnabled(face) || ports.GetDirection(face) == PortDirection.None) continue;
                float distance = (ports.FaceWorldPoint(face) - hit.point).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                selectedFace = face;
                found = true;
            }

            if (!found) return false;
            Vector3 normal = ports.FaceNormal(selectedFace).normalized;
            position = ports.transform.position + normal * spacing;
            rotation = ports.transform.rotation;
            return true;
        }

        private static Vector3 NearestLocalCardinal(Vector3 local)
        {
            float ax = Mathf.Abs(local.x), ay = Mathf.Abs(local.y), az = Mathf.Abs(local.z);
            if (ax >= ay && ax >= az) return new Vector3(Mathf.Sign(Mathf.Approximately(local.x, 0f) ? 1f : local.x), 0f, 0f);
            if (ay >= ax && ay >= az) return new Vector3(0f, Mathf.Sign(Mathf.Approximately(local.y, 0f) ? 1f : local.y), 0f);
            return new Vector3(0f, 0f, Mathf.Sign(Mathf.Approximately(local.z, 0f) ? 1f : local.z));
        }

        private static bool IsInventoryLikePlacement(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return false;
            var behaviours = block.placedPrefab.GetComponentsInChildren<MonoBehaviour>(true);
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null) continue;
                if (behaviour is VoxelEngine.Transport.IInventoryInterface
                    || behaviour is VoxelEngine.Transport.IItemPortHost
                    || behaviour is VoxelEngine.Building.Chest)
                    return true;
            }
            return false;
        }

        private static bool TryGetInventoryLikeAnchor(RaycastHit hit, out MonoBehaviour anchor)
        {
            anchor = null;
            if (hit.collider == null) return false;
            var behaviours = hit.collider.GetComponentsInParent<MonoBehaviour>(true);
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null) continue;
                if (behaviour is VoxelEngine.Transport.IInventoryInterface
                    || behaviour is VoxelEngine.Transport.IItemPortHost
                    || behaviour is VoxelEngine.Building.Chest)
                {
                    anchor = behaviour;
                    return true;
                }
            }
            return false;
        }

        private static Vector3 SnapOutwardNormal(Transform target, Vector3 hitNormal)
        {
            if (target == null) return hitNormal.sqrMagnitude > 0.001f ? hitNormal.normalized : Vector3.forward;
            Vector3 local = target.InverseTransformDirection(hitNormal.sqrMagnitude > 0.001f ? hitNormal.normalized : target.forward);
            Vector3 cardinal = NearestLocalCardinal(local);
            return target.TransformDirection(cardinal).normalized;
        }

        private Vector3 ComputePlacementPosition(RaycastHit hit, BlockItem block)
        {

            // ── BUSBAR SNAP ─────────────────────────────────────────────────
            // If the player is placing a Power Busbar AND looking at the END
            // face of an existing busbar, snap the ghost to that busbar's tip
            // so consecutive bars line up perfectly into one long run. This
            // makes "extend the bus" feel like a single intuitive gesture.
            // For any other case we fall through to the normal grid-snap below.
            var existingBus = hit.collider != null
                ? hit.collider.GetComponentInParent<VoxelEngine.Power.PowerBusbar>()
                : null;
            if (existingBus != null && block != null && block.placedPrefab != null &&
                block.placedPrefab.GetComponent<VoxelEngine.Power.PowerBusbar>() != null)
            {
                var snapPos = TrySnapToBusbarEnd(existingBus, hit);
                if (snapPos.HasValue) return snapPos.Value;
            }

            // 17.19.0-dev: pivot-anchored prefabs (PlacementPivotAnchor) put the
            // ROOT on the support surface instead of the cell centre, so a model
            // authored from local zero appears exactly where the block is placed.
            bool pivotAnchored = block != null && GetStaticPlacementPrefabProfile(block).anchorAtPivot;

            // 17.26.0-dev - SURFACE-FLUSH PLACEMENT ON NATURAL GROUND.
            //
            // The 1 m world-axis lattice below only means something where a lattice
            // actually exists: a foundation, a tiered deck, or another static block.
            // Aimed at raw voxel terrain it rounded X/Y/Z independently of the
            // surface, so the ghost dropped up to half a metre INTO the ground - and
            // the support probe in IsPlacementValid then found terrain inside the
            // block and refused the click. "Snaps too far down, and most of the time
            // it is unplaceable" was exactly that pair of behaviours.
            //
            // On natural ground the aimed surface decides the pose: the block is
            // seated so the LOWEST POINT of its own authored colliders touches the
            // hit surface (a 1 m cube lands exactly as it always did; a machine that
            // is 2.4 m tall around its pivot now stands ON the ground instead of
            // being buried to its middle). The lattice still governs decks, tiered
            // pieces and placements against existing static blocks.
            if (!HasStaticPlacementLatticeHost(hit.collider))
            {
                Vector3 flush = ComputeSurfaceFlushPlacement(hit, block, pivotAnchored);

                // 17.44.2-dev: ground placement lines up with the structure it is being
                // built next to. Surface-flush seating used to be the END of the story for
                // raw terrain, so a block laid on grass 4 m from a row of machines kept the
                // world tangent's heading and offsets while the row had its own - which is
                // why lining up only ever worked when the crosshair was already on a block.
                // The flush seat still decides the HEIGHT; the neighbour's lattice decides
                // where the block sits across the ground.
                if (TryGetNearbyPlacedBlockSnap(hit, flush, gridSize, out var lined)
                    && (gridSnap || GridInput.Ctrl))
                {
                    Vector3 up = GravityProvider.GetUp(lined);
                    float height = Vector3.Dot(flush, up);
                    return lined + up * (height - Vector3.Dot(lined, up));
                }
                return flush;
            }

            // Free placement = hit point pushed along surface normal by half block size.
            Vector3 free = pivotAnchored
                ? hit.point + hit.normal * 0.02f
                : hit.point + hit.normal * (gridSize * 0.5f);
            if (!gridSnap) return free;

            // Snap to grid. Push from the hit surface along the normal.
            float gs = gridSize;
            Vector3 raw = hit.point + hit.normal * (gs * 0.5f);

            // On spherical planets, world-axis rounding creates visible height drift between
            // neighboring placed machines/containers/pipes because each placement rounds X/Y/Z
            // independently instead of following the local tangent plane. If a nearby static
            // placed block already exists, use it as a local placement anchor so follow-up
            // placements stay on the same tangent-frame lattice.
            if (TryGetNearbyPlacedBlockSnap(hit, raw, gs, out var anchoredSnap))
            {
                // The tangent lattice resolves cell centres like the world-axis
                // grid; anchored roots drop half a cell along the local up so
                // they rest on the same support plane.
                if (pivotAnchored)
                    anchoredSnap -= GravityProvider.GetUp(anchoredSnap) * (gs * 0.5f);
                return anchoredSnap;
            }

            Vector3 snapped = new Vector3(
                Mathf.Round(raw.x / gs) * gs,
                Mathf.Round(raw.y / gs) * gs,
                Mathf.Round(raw.z / gs) * gs
            );

            // If the snapped position is inside the hit object, push one more grid step.
            float distToHit = Vector3.Dot(snapped - hit.point, hit.normal);
            if (distToHit < gs * 0.1f)
                snapped += hit.normal * gs;

            if (pivotAnchored)
                snapped -= GravityProvider.GetUp(snapped) * (gs * 0.5f);

            return snapped;
        }

        /// <summary>
        /// 17.26.0-dev: true when the aimed collider belongs to a player-made lattice -
        /// a static placed block, a tiered construction piece or a movable grid. Those
        /// surfaces decide their own lattice and keep the historical 1 m grid snap;
        /// raw voxel terrain does not, and gets the surface-flush pose instead.
        /// </summary>
        private static bool HasStaticPlacementLatticeHost(Collider collider)
        {
            if (collider == null) return false;
            if (collider.GetComponentInParent<PlacedBlock>() != null) return true;
            if (collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>() != null) return true;
            if (collider.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>() != null) return true;
            return false;
        }

        /// <summary>
        /// 17.26.0-dev: sit a static block on the surface the player aimed at, with no
        /// world-axis rounding. The offset along the surface normal is the prefab's own
        /// footprint: the distance from its root pivot down to its lowest authored
        /// collider, so any prefab - centred pivot or bottom-at-zero - lands ON the
        /// ground rather than inside it.
        /// </summary>
        private Vector3 ComputeSurfaceFlushPlacement(RaycastHit hit, BlockItem block, bool pivotAnchored)
        {
            Vector3 normal = hit.normal.sqrMagnitude > 0.0001f
                ? hit.normal.normalized
                : GravityProvider.GetUp(hit.point);
            return hit.point + normal * StaticPlacementSurfaceOffset(block, pivotAnchored);
        }

        /// <summary>Clearance above the aimed surface, measured from the prefab's own
        /// collider footprint (see <see cref="ComputeSurfaceFlushPlacement"/>).</summary>
        private float StaticPlacementSurfaceOffset(BlockItem block, bool pivotAnchored)
        {
            const float SurfaceClearance = 0.02f;
            if (pivotAnchored) return SurfaceClearance;
            var profile = block != null ? GetStaticPlacementPrefabProfile(block) : null;
            if (block != null && block.placedPrefab != null && profile != null
                && TryGetPrefabColliderProjectionRange(block.placedPrefab, profile.colliders,
                    Quaternion.identity, Vector3.up, out float minLocalY, out _))
                return Mathf.Clamp(-minLocalY, 0f, 8f) + SurfaceClearance;
            return Mathf.Max(0.05f, gridSize * 0.5f) + SurfaceClearance;
        }

        /// <summary>
        /// Smart placement target for a new busbar near an existing one.
        ///
        ///   • Click the TIP face → snap to tip-to-tip continuation
        ///     (centres exactly <c>busLength</c> apart so the bars form
        ///     one perfectly continuous run).
        ///   • Click any SIDE face → snap to a parallel bar one grid
        ///     cell out along the clicked face's normal (so two busbars
        ///     side-by-side without overlapping).
        ///
        /// Either way the result is guaranteed to clear the existing
        /// bar's stretched collider, preventing the "busbar inside
        /// busbar" overlap the user reported.
        /// </summary>
        private Vector3? TrySnapToBusbarEnd(VoxelEngine.Power.PowerBusbar existing,
                                            RaycastHit hit)
        {
            if (existing == null) return null;

            // Convert the bus axis to world space (busbars are placed with
            // identity rotation in the current build flow, so transform.right /
            // transform.up / transform.forward all align with world axes).
            Vector3 axisWorld = existing.busAxis switch
            {
                VoxelEngine.Power.PowerBusbar.BusAxis.X => existing.transform.right,
                VoxelEngine.Power.PowerBusbar.BusAxis.Y => existing.transform.up,
                _                                       => existing.transform.forward,
            };

            Vector3 hitNormal = hit.normal.normalized;
            float alignment   = Vector3.Dot(hitNormal, axisWorld);

            // TIP face → tip-to-tip snap.
            if (Mathf.Abs(alignment) >= 0.6f)
            {
                float sign = Mathf.Sign(alignment);
                return existing.transform.position + axisWorld * sign * existing.busLength;
            }

            // SIDE face → parallel snap, one grid cell out along the face normal.
            //
            // We round the face normal to the nearest cardinal axis (in case the
            // physics raycast returned a slightly off normal) and offset by exactly
            // one grid cell so the new bar runs parallel to the existing one with
            // a clean 1 m gap between their centres.
            Vector3 perpAxis = NearestCardinal(hitNormal);
            if (perpAxis.sqrMagnitude < 0.01f) return null;
            return existing.transform.position + perpAxis * Mathf.Max(gridSize, 1f);
        }

        private static Vector3 NearestCardinal(Vector3 v)
        {
            float ax = Mathf.Abs(v.x), ay = Mathf.Abs(v.y), az = Mathf.Abs(v.z);
            if (ax >= ay && ax >= az) return new Vector3(Mathf.Sign(v.x), 0, 0);
            if (ay >= ax && ay >= az) return new Vector3(0, Mathf.Sign(v.y), 0);
            return new Vector3(0, 0, Mathf.Sign(v.z));
        }

        private bool TryGetNearbyPlacedBlockSnap(RaycastHit hit, Vector3 raw, float spacing, out Vector3 snapped)
        {
            snapped = default;
            if (!GravityProvider.IsRadial || GravityProvider.ActiveBody == null) return false;

            var anchor = FindStaticPlacementAnchor(hit, spacing);
            if (anchor == null) return false;

            Vector3 up = anchor.up;
            if (up.sqrMagnitude < 0.0001f) up = GravityProvider.GetUp(anchor.position);
            up = up.normalized;

            Vector3 forward = Vector3.ProjectOnPlane(anchor.forward, up);
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.ProjectOnPlane(GravityProvider.GetSurfaceRotation(anchor.position) * Vector3.forward, up);
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.ProjectOnPlane(Vector3.forward, up);
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.ProjectOnPlane(Vector3.right, up);
            forward = forward.normalized;
            Vector3 right = Vector3.Cross(forward, up).normalized;
            forward = Vector3.Cross(up, right).normalized;

            Vector3 delta = raw - anchor.position;
            float localX = Mathf.Round(Vector3.Dot(delta, right) / spacing) * spacing;
            float localY = Mathf.Round(Vector3.Dot(delta, up) / spacing) * spacing;
            float localZ = Mathf.Round(Vector3.Dot(delta, forward) / spacing) * spacing;
            snapped = anchor.position + right * localX + up * localY + forward * localZ;
            return true;
        }

        private Transform FindStaticPlacementAnchor(RaycastHit hit, float spacing)
        {
            Transform best = null;
            float bestDistance = float.MaxValue;

            ConsiderStaticPlacementAnchor(hit.collider != null ? hit.collider.GetComponentInParent<PlacedBlock>() : null,
                hit.point, ref best, ref bestDistance);
            if (best != null) return best;

            // 17.44.2-dev: a structure two cells away is still "the one I am lining up
            // with". Two metres only found a neighbour the crosshair was already touching,
            // which made line-up look like it needed the player to be on top of the wall.
            float searchRadius = Mathf.Max(spacing * 1.75f, GridInput.Ctrl ? 12f : 6f);
            int count = Physics.OverlapSphereNonAlloc(hit.point, searchRadius, s_staticAnchorProbe,
                ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                ConsiderStaticPlacementAnchor(s_staticAnchorProbe[i] != null
                    ? s_staticAnchorProbe[i].GetComponentInParent<PlacedBlock>() : null,
                    hit.point, ref best, ref bestDistance);

            // A packed factory can exceed the reusable probe. Preserve the old exhaustive
            // result in that rare case instead of silently picking a worse local anchor.
            if (count >= s_staticAnchorProbe.Length)
            {
                var overflow = Physics.OverlapSphere(hit.point, searchRadius, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < overflow.Length; i++)
                    ConsiderStaticPlacementAnchor(overflow[i] != null
                        ? overflow[i].GetComponentInParent<PlacedBlock>() : null,
                        hit.point, ref best, ref bestDistance);
            }
            return best;
        }

        private static void ConsiderStaticPlacementAnchor(PlacedBlock placed, Vector3 hitPoint,
            ref Transform best, ref float bestDistance)
        {
            if (placed == null || placed.GetComponentInParent<GridEntity>() != null) return;
            float distance = (placed.transform.position - hitPoint).sqrMagnitude;
            if (distance >= bestDistance) return;
            bestDistance = distance;
            best = placed.transform;
        }

        private bool TryRaycastIgnoringSelf(Ray ray, out RaycastHit hit, float maxDistance)
        {
            int count = Physics.RaycastNonAlloc(ray, s_buildRaycastProbe, maxDistance,
                ~0, QueryTriggerInteraction.Ignore);

            // NonAlloc deliberately makes no ordering guarantee when its buffer fills,
            // so retain the exhaustive legacy query in that rare dense-factory case.
            if (count >= s_buildRaycastProbe.Length)
            {
                var overflow = Physics.RaycastAll(ray, maxDistance, ~0, QueryTriggerInteraction.Ignore);
                return TryGetNearestBuildRaycastHit(overflow, overflow.Length, out hit);
            }

            return TryGetNearestBuildRaycastHit(s_buildRaycastProbe, count, out hit);
        }

        private bool TryGetNearestBuildRaycastHit(RaycastHit[] hits, int count, out RaycastHit hit)
        {
            Transform selfRoot = transform.root;
            float closest = float.MaxValue;
            hit = default;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var candidate = hits[i];
                if (candidate.collider == null || candidate.distance >= closest) continue;
                if (selfRoot != null && candidate.collider.transform.IsChildOf(selfRoot)) continue;
                if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(candidate.collider, transform)) continue;
                closest = candidate.distance;
                hit = candidate;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// Verdict on a fully resolved placement pose. Takes the rotation as well as the position
        /// because a road cell is judged by its own frame, not by the local surface frame: a strip
        /// anchored to an existing road on a slope inherits that road's rotation, and grading it
        /// against the surface rotation instead would let the ghost and the click disagree.
        /// </summary>
        private bool IsPlacementValid(Vector3 pos, BlockItem block, Quaternion rot, out PlacementRefusal refusal)
        {
            refusal = PlacementRefusal.None;
            // Never place inside the player — a proper capsule column test, not a flat
            // distance check: blocks spawning between the player's feet used to launch
            // them upwards. Player pivot ≈ feet, capsule ≈ 1.9 m tall.
            Vector3 feet = transform.position;
            Vector3 surfaceUp = GravityProvider.GetUp(pos);
            if (surfaceUp.sqrMagnitude < 0.0001f) surfaceUp = Vector3.up;
            surfaceUp.Normalize();
            Vector3 relativeToPlayer = pos - feet;
            Vector3 planarOffset = Vector3.ProjectOnPlane(relativeToPlayer, surfaceUp);
            float playerHeightOffset = Vector3.Dot(relativeToPlayer, surfaceUp);
            bool insideColumn = planarOffset.sqrMagnitude < 0.65f * 0.65f;
            bool withinHeight = playerHeightOffset > -0.4f && playerHeightOffset < 2.05f;
            if (insideColumn && withinHeight)
            {
                refusal = PlacementRefusal.StandingHere;
                return false;
            }

            // 21.3.0: a pipe is a solid shaped object, so it is judged along its whole run
            // instead of by a probe box at the pivot - the reason a rotated pipe would clip
            // straight through a hull and still read as valid. Pipes never block pipes and the
            // flange zone at each port is skipped, so flush face-to-face mating stays legal.
            var pipeFamily = PipeFamilyOf(block);
            if (pipeFamily.HasValue)
            {
                // The aim already answered this one: a hull tank is hollow, so no collider is
                // there to refuse a barrel laid in its belly. Only the pose that was aimed at
                // carries the answer - a pattern cell elsewhere keeps its own clearance.
                if (_pipeBodyInsideHost
                    && (pos - _pipeBodyInsidePose).sqrMagnitude < 1e-4f
                    && Quaternion.Angle(rot, _pipeBodyInsideRotation) < 1f)
                {
                    refusal = PlacementRefusal.PipeBlocked;
                    return false;
                }
                int pipeSteps = Mathf.Clamp(VoxelEngine.Fluids.LiquidPipeSelection.StraightLength,
                    VoxelEngine.Fluids.LiquidPipeDefinition.MinStraightSteps,
                    VoxelEngine.Fluids.LiquidPipeDefinition.MaxStraightSteps);
                var pipeVariant = VoxelEngine.Fluids.LiquidPipeSelection.Variant;
                // 21.4.1: the blanket "pipes never block pipes" bypass is gone. The probe
                // walks the fitting's own capsule volume (flange plates included) and then
                // measures the new run against every placed pipe, so a side stab, a barrel
                // crossed mid-run or a body buried in a tank is refused instead of drawn.
                bool blocked = VoxelEngine.Fluids.PipeSnap.IsBlocked(pipeFamily.Value, pipeVariant, pipeSteps,
                    pos, rot, ~0, transform.root, _pipeSnapMate, _pipeSnapSeated);
                if (blocked)
                {
                    bool overlapsPipe = VoxelEngine.Fluids.PipeSnap.OverlapsPipe(pipeFamily.Value, pipeVariant,
                        pipeSteps, pos, rot, _pipeSnapMate, _pipeSnapSeated);
                    refusal = overlapsPipe ? PlacementRefusal.PipeOverlap : PlacementRefusal.PipeBlocked;
                    return false;
                }
            }

            // Only actual conduits use the tight placement volume/terrain exception.
            // allowStacking is a broader content flag (many ordinary foundations use it),
            // so treating every stackable item as a thin pipe let structural blocks bury
            // existing pipes inside their volume.
            var placementProfile = block != null ? GetStaticPlacementPrefabProfile(block) : null;
            bool isThin = placementProfile != null && placementProfile.isThinConduit;
            // A road is a surface overlay, not a structure: it is 8 cm thick and it DRAPES onto the
            // terrain, so it always overlaps the ground it was laid on. Judging it by the structural
            // rule would refuse every placement. It is still refused on top of another placed block
            // (allowStacking is false), and grading — not overlap — is what decides whether the
            // ground may take it.
            bool isSurfaceOverlay = VoxelEngine.Building.RoadPaver.IsRoadBlock(block);
            // 17.44.0-dev: SOFT CLEARANCE. A decorative item may brush past another
            // decorative item, so railing meets trim meets lamp without a refusal. Hard
            // clearance is the default and is untouched: machines still cannot share a
            // cell with anything.
            bool isSoft = block != null && block.softClearance;
            float checkSize = isSurfaceOverlay ? 0.12f : (isThin ? 0.18f : (isSoft ? 0.34f : 0.42f));

            // A road is judged by its GRADE, not by its overlap: it drapes on terrain by design, so
            // the overlap test below is relaxed for it and the ground gets the deciding word. Both
            // the build ghost and the commit come through here, so the ghost goes red on exactly the
            // cells the click will refuse, and the paver's own gate reads the same band.
            if (isSurfaceOverlay)
            {
                var grade = VoxelEngine.Building.RoadPaver.EvaluateCell(block, pos, rot, out _);
                if (grade != VoxelEngine.Building.AsphaltRoad.GradeBand.Smooth
                    && grade != VoxelEngine.Building.AsphaltRoad.GradeBand.Rough)
                {
                    refusal = PlacementRefusal.GroundTooSteep;
                    return false;
                }
            }

            // Portal pieces (12.39.5-dev) are 5 m cells: the small centre probe below
            // cannot see a partial overlap between two of them, so frames could be
            // planted inside each other. Portal-sourced blocks get a real volume test
            // against other placed blocks — flush neighbours (touching, not
            // interpenetrating) still pass, and terrain stays permissive so a ring
            // can kiss a slope without being refused.
            if (placementProfile != null && placementProfile.isPortalPiece
                && HasPlacedBlockVolumeOverlap(pos, placementProfile.portalHalfExtents * 0.94f, rot))
            {
                refusal = PlacementRefusal.AlreadyThere;
                return false;
            }

            // 18.7.2-dev: CONDUIT DUPLICATE GUARD, judged by overlap rather than by root
            // distance. Two pipes butted end to end SHARE a joint, so the new pipe's root
            // lands exactly on the old pipe's root - and the old "roots closer than 25 cm"
            // test therefore refused every single continuation with "Cell already built".
            // A conduit is only a duplicate when it sits on the same spot AND runs the same
            // way; a fitting butted on backwards, or an elbow meeting it at a corner, is a
            // joint and is allowed.
            if (isThin && block != null && block.placedPrefab != null)
            {
                bool heldEnergyCable = block.placedPrefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null;
                bool heldDataCable = !heldEnergyCable
                    && block.placedPrefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null;
                if ((heldEnergyCable || heldDataCable) && ConduitWouldDuplicate(pos, rot, heldEnergyCable))
                {
                    refusal = PlacementRefusal.AlreadyThere;
                    return false;
                }
            }

            var surfaceAttachmentHost = placementProfile != null && placementProfile.isSurfaceAttachment
                ? _surfaceAttachmentHost : null;
            if (placementProfile != null && placementProfile.usesInteriorLattice
                && TryGetInteriorLatticeProbe(pos, rot, block, placementProfile,
                    out Vector3 probeCenter, out Vector3 probeHalfExtents))
            {
                // Validate the prefab's authored collider footprint, not a small box
                // around its root. The root-centred probe can test a volume unrelated
                // to the station's actual collision geometry and tint a clear floor
                // placement red. A 1 cm inset treats support contact as contact while
                // retaining the real solid-volume rejection.
                if (IsPlacementProbeClear(probeCenter, probeHalfExtents, rot,
                        isThin, isSurfaceOverlay, isSoft, block, surfaceAttachmentHost, _deckSnapHost,
                        allowAdjacentCoplanarDecks: true))
                    return true;
                refusal = PlacementRefusal.NoRoom;
                return false;
            }

            if (IsPlacementProbeClear(pos, Vector3.one * checkSize, Quaternion.identity,
                    isThin, isSurfaceOverlay, isSoft, block, surfaceAttachmentHost, _deckSnapHost,
                    allowAdjacentCoplanarDecks: false))
                return true;
            refusal = PlacementRefusal.NoRoom;
            return false;
        }

        private static bool TryGetInteriorLatticeProbe(Vector3 rootPosition, Quaternion rootRotation,
            BlockItem block, StaticPlacementPrefabProfile profile, out Vector3 center, out Vector3 halfExtents)
        {
            center = rootPosition;
            halfExtents = Vector3.zero;
            if (block == null || block.placedPrefab == null || profile == null || profile.colliders == null)
                return false;

            Vector3 axisX = rootRotation * Vector3.right;
            Vector3 axisY = rootRotation * Vector3.up;
            Vector3 axisZ = rootRotation * Vector3.forward;
            if (!TryGetPrefabColliderProjectionRange(block.placedPrefab, profile.colliders,
                    rootRotation, axisX, out float minX, out float maxX)
                || !TryGetPrefabColliderProjectionRange(block.placedPrefab, profile.colliders,
                    rootRotation, axisY, out float minY, out float maxY)
                || !TryGetPrefabColliderProjectionRange(block.placedPrefab, profile.colliders,
                    rootRotation, axisZ, out float minZ, out float maxZ))
                return false;

            float midX = (minX + maxX) * 0.5f;
            float midY = (minY + maxY) * 0.5f;
            float midZ = (minZ + maxZ) * 0.5f;
            center = rootPosition + axisX * midX + axisY * midY + axisZ * midZ;

            const float contactInset = 0.01f;
            halfExtents = new Vector3(
                Mathf.Max(0.001f, (maxX - minX) * 0.5f - contactInset),
                Mathf.Max(0.001f, (maxY - minY) * 0.5f - contactInset),
                Mathf.Max(0.001f, (maxZ - minZ) * 0.5f - contactInset));
            return true;
        }

        /// <summary>Allocation-free portal volume guard for the every-frame ghost verdict.
        /// The array overflow path retains correctness in exceptionally dense factories.</summary>
        private static bool HasPlacedBlockVolumeOverlap(Vector3 center, Vector3 halfExtents, Quaternion rotation)
        {
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, s_placementOverlapProbe,
                rotation, ~0, QueryTriggerInteraction.UseGlobal);
            for (int i = 0; i < count; i++)
            {
                var collider = s_placementOverlapProbe[i];
                if (collider != null && !collider.isTrigger
                    && collider.GetComponentInParent<PlacedBlock>() != null)
                    return true;
            }
            if (count < s_placementOverlapProbe.Length) return false;

            foreach (var collider in Physics.OverlapBox(center, halfExtents, rotation))
            {
                if (collider != null && !collider.isTrigger
                    && collider.GetComponentInParent<PlacedBlock>() != null)
                    return true;
            }
            return false;
        }

        /// <summary>Preserves the old structural placement verdict while avoiding an
        /// allocating OverlapBox every ghost frame under normal collider density.</summary>
        private bool IsPlacementProbeClear(Vector3 center, Vector3 halfExtents, Quaternion orientation,
            bool isThin, bool isSurfaceOverlay, bool isSoft, BlockItem block, PlacedBlock surfaceAttachmentHost,
            VoxelEngine.Building.Tiered.PlacedTieredBlock deckSnapHost, bool allowAdjacentCoplanarDecks)
        {
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, s_placementOverlapProbe,
                orientation, ~0, QueryTriggerInteraction.UseGlobal);
            for (int i = 0; i < count; i++)
                if (!IsPlacementProbeColliderAllowed(s_placementOverlapProbe[i], isThin, isSurfaceOverlay, isSoft,
                        block, surfaceAttachmentHost, deckSnapHost, allowAdjacentCoplanarDecks))
                    return false;
            if (count < s_placementOverlapProbe.Length) return true;

            foreach (var collider in Physics.OverlapBox(center, halfExtents, orientation,
                         ~0, QueryTriggerInteraction.UseGlobal))
                if (!IsPlacementProbeColliderAllowed(collider, isThin, isSurfaceOverlay, isSoft,
                        block, surfaceAttachmentHost, deckSnapHost, allowAdjacentCoplanarDecks))
                    return false;
            return true;
        }

        /// <summary>17.19.0-dev: destroy the scatter props intersecting a freshly
        /// placed block's collider bounds. Non-scatter colliders are ignored.</summary>
        private static void ClearScatterInsidePlaced(GameObject placed)
        {
            if (placed == null) return;
            var bounds = default(Bounds);
            bool any = false;
            foreach (var col in placed.GetComponentsInChildren<Collider>(true))
            {
                if (!any) { bounds = col.bounds; any = true; }
                else bounds.Encapsulate(col.bounds);
            }
            if (!any)
            {
                foreach (var ren in placed.GetComponentsInChildren<Renderer>(true))
                {
                    if (!any) { bounds = ren.bounds; any = true; }
                    else bounds.Encapsulate(ren.bounds);
                }
            }
            if (!any) return;
            VoxelEngine.Scattering.ScatterClear.ClearInBox(bounds.center, bounds.extents, Quaternion.identity);
        }

        private bool IsPlacementProbeColliderAllowed(Collider collider,
            bool isThin, bool isSurfaceOverlay, bool isSoft, BlockItem block, PlacedBlock surfaceAttachmentHost,
            VoxelEngine.Building.Tiered.PlacedTieredBlock deckSnapHost, bool allowAdjacentCoplanarDecks)
        {
            if (collider == null || collider.isTrigger) return true;
            // 18.7.2-dev: a conduit joint is two fittings on one socket. The collars overlap
            // there by design, so they are not an obstacle to each other.
            if (_conduitJointActive && collider.bounds.SqrDistance(_conduitJointPoint) < 0.01f
                && (collider.GetComponentInParent<VoxelEngine.Power.PowerCable>() != null
                    || collider.GetComponentInParent<VoxelEngine.Networks.DataCable>() != null))
                return true;
            var tiered = collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>();
            // A deck-snapped item may span several flush floor pieces. Their coplanar
            // deck volumes are one support surface, not obstacles; higher/angled decks
            // and all tiered walls or other structural families remain blockers.
            if (tiered != null && IsSupportingDeckContact(tiered, deckSnapHost, allowAdjacentCoplanarDecks))
                return true;
            var placed = collider.GetComponentInParent<PlacedBlock>();
            // 17.45.0-dev: a block this gesture placed must never refuse the rest of the
            // gesture. Cells are spaced by the measured footprint, but a collider that
            // reaches past its model put the next cell's centre inside its neighbour and
            // every second cell of a run was skipped. Own-run blocks are passable; the
            // same block seen from a later click is an obstacle again.
            if (placed != null && _runPlaced.Count > 0 && _runPlaced.Contains(placed)) return true;
            // A mounted utility piece intentionally touches only the face it was
            // snapped to. The support-plane pose guarantees it sits outside that
            // host; all other structures and conduits remain collision blockers.
            if (placed != null && placed == surfaceAttachmentHost) return true;
            // Placed blocks retain their established stacking contract.
            // 17.44.0-dev: soft-versus-soft is allowed on top of it, so decoration can
            // share an edge with the thing it decorates. Soft versus hard never is.
            if (placed != null)
            {
                if (isSoft && placed.Item != null && placed.Item.softClearance) return true;
                return block != null && block.allowStacking;
            }
            // 17.19.0-dev: biome scatter (trees, rocks, props under a chunk's
            // __scatter holder) is decoration, never structure - it must not
            // refuse a placement. This is what blocked the quarry in any lightly
            // wooded or rocky mining area. The committing placement clears the
            // scatter its own footprint overlaps, and the quarry additionally
            // clears its whole mining area at startup.
            if (VoxelEngine.Scattering.ScatterClear.IsScatterCollider(collider)) return true;
            // Thin conduits and draped roads may overlap static world geometry.
            if (isThin || isSurfaceOverlay) return true;

            // 17.27.0-dev - NATURAL GROUND IS NOT AN OBSTACLE.
            //
            // The old tail of this chain allowed only colliders that carried a
            // rigidbody, which made every static surface a blocker - including the
            // raw voxel terrain the player is standing on. Aiming a machine at
            // natural ground tinted the ghost red and refused the click, while the
            // same machine placed happily on a base. The seated pose already keeps
            // the prefab above the surface (ComputeSurfaceFlushPlacement), so the
            // probe only has to answer "is a STRUCTURE here"; terrain, cliffs and
            // static scenery answer no. This is the same allowance law the grid
            // builder applies, so the two placement paths finally agree.
            if (collider.attachedRigidbody == null
                && collider.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>() == null
                && collider.GetComponentInParent<PlacedBlock>() == null
                && collider.GetComponentInParent<VoxelEngine.Building.Tiered.PlacedTieredBlock>() == null)
            {
                // ...but a BODY is not scenery. A CharacterController carries no
                // rigidbody, so "no rigidbody" alone would let a block be placed inside
                // another player: the builder's own capsule is allowed, everyone else's
                // still refuses.
                var otherPlayer = collider.GetComponentInParent<VoxelEngine.Player.PlayerController>();
                if (otherPlayer == null
                    || VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(collider, transform))
                    return true;
                return false;
            }

            // The builder's own capsule never blocks the cell he is aiming at.
            if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(collider, transform)) return true;

            if (collider.attachedRigidbody != null && !collider.attachedRigidbody.isKinematic)
                return false;
            return collider.attachedRigidbody != null;
        }

        private bool IsSupportingDeckContact(
            VoxelEngine.Building.Tiered.PlacedTieredBlock candidate,
            VoxelEngine.Building.Tiered.PlacedTieredBlock support,
            bool allowAdjacentCoplanarDecks)
        {
            if (candidate == null || support == null) return false;
            if (candidate == support) return true;
            if (!allowAdjacentCoplanarDecks || candidate.definition == null || support.definition == null
                || !IsDeckFamily(candidate.definition.family) || !IsDeckFamily(support.definition.family))
                return false;

            Vector3 supportUp = support.transform.up;
            if (supportUp.sqrMagnitude < 0.0001f) supportUp = Vector3.up;
            supportUp.Normalize();
            Vector3 candidateUp = candidate.transform.up;
            if (candidateUp.sqrMagnitude < 0.0001f) return false;
            candidateUp.Normalize();
            if (Vector3.Dot(candidateUp, supportUp) < 0.98f) return false;

            if (!TryGetComponentColliderProjectionRange(candidate, supportUp, out _, out float candidateTop)
                || !TryGetComponentColliderProjectionRange(support, supportUp, out _, out float supportTop))
                return false;

            // Only floor pieces on the same plane are one support surface. Allow a
            // centimetre of authored/physics rounding in either direction, but keep
            // materially higher or lower neighboring decks as collision blockers.
            return Mathf.Abs(candidateTop - supportTop) <= 0.01f;
        }

        private static bool IsThinConduitPlacement(BlockItem block)
        {
            if (block == null || block.placedPrefab == null) return false;
            var prefab = block.placedPrefab;
            return prefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null
                || prefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null;
        }

        /// <summary>Union of the placed prefab's BoxColliders, as root-relative half
        /// extents — the placement volume for the portal-piece overlap test. Prefab
        /// assets carry identity world poses, so local measures read directly.</summary>
        private static Vector3 PortalPieceHalfExtents(GameObject prefab)
        {
            var bounds = new Bounds(Vector3.zero, Vector3.zero);
            bool any = false;
            foreach (var box in prefab.GetComponentsInChildren<BoxCollider>(true))
            {
                var t = box.transform;
                Vector3 center = t.position + t.rotation * Vector3.Scale(box.center, t.lossyScale);
                Vector3 size = Vector3.Scale(box.size, t.lossyScale);
                if (!any) { bounds = new Bounds(center, size); any = true; }
                else
                {
                    bounds.Encapsulate(center - size * 0.5f);
                    bounds.Encapsulate(center + size * 0.5f);
                }
            }
            return any ? bounds.extents : Vector3.one * 0.42f;
        }

        private static bool IsConduitCollider(Collider collider)
        {
            if (collider == null) return false;
            return collider.GetComponentInParent<VoxelEngine.Transport.ItemPipe>() != null
                || collider.GetComponentInParent<VoxelEngine.Gas.GasPipe>() != null
                || collider.GetComponentInParent<VoxelEngine.Fluids.WaterPipe>() != null
                || collider.GetComponentInParent<VoxelEngine.Power.PowerCable>() != null
                || collider.GetComponentInParent<VoxelEngine.Networks.DataCable>() != null;
        }

        // ---------- Remote ghost replicas (14.16.0) ----------
        // Another player's building preview, mirrored by PlayerAvatar. Built here
        // so the strip logic and the IsCreatingGhost guard stay in one place.
        private static Material _remoteGhostMaterial;

        /// <summary>Instantiate a translucent, simulation-dead replica of a block's
        /// placed prefab for another player's building preview. Cyan, so it never
        /// reads as the local player's own (green/red) ghost.</summary>
        public static GameObject CreateRemoteGhost(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            GameObject prefab = null;
            float fallbackCubeScale = 0f;

            if (itemId.StartsWith("tiered:", System.StringComparison.Ordinal))
            {
                if (System.Enum.TryParse<VoxelEngine.Building.Tiered.BuildFamily>(
                    itemId.Substring(7), out var fam))
                {
                    var reg = VoxelEngine.Building.Tiered.BuildSystemV2.Instance != null
                        ? VoxelEngine.Building.Tiered.BuildSystemV2.Instance.registry
                        : null;
                    if (reg == null)
                        reg = Resources.Load<VoxelEngine.Building.Tiered.TieredBlockRegistry>("TieredBlockRegistry");
                    var def = reg != null ? reg.Get(fam) : null;
                    if (def != null)
                        prefab = def.GetPrefab(VoxelEngine.Building.Tiered.BuildTier.Wood);
                }
            }
            else
            {
                var persistence = VoxelEngine.Persistence.WorldStatePersistence.Instance;
                var item = persistence != null ? persistence.FindItemById(itemId) : null;
                if (item is BlockItem block && block.placedPrefab != null)
                {
                    prefab = block.placedPrefab;
                }
                else if (item is VoxelEngine.GridSystem.GridBlockItem gridBlock)
                {
                    if (gridBlock.blockPrefab != null)
                        prefab = gridBlock.blockPrefab;
                    else
                        fallbackCubeScale = gridBlock.gridSize == VoxelEngine.GridSystem.GridSize.Small ? 0.5f : 2.5f;
                }
            }

            if (prefab == null && fallbackCubeScale <= 0f) return null;
            if (_remoteGhostMaterial == null)
                _remoteGhostMaterial = MakeGhostMaterial(new Color(0.35f, 0.75f, 0.95f, 0.32f));
            GameObject ghost;
            try
            {
                IsCreatingGhost = true;
                if (prefab != null)
                {
                    ghost = Instantiate(prefab);
                }
                else
                {
                    ghost = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    ghost.transform.localScale = Vector3.one * fallbackCubeScale;
                }
            }
            finally { IsCreatingGhost = false; }
            ghost.name = "RemoteBuildGhost";
            StripGhost(ghost, _remoteGhostMaterial);
            return ghost;
        }

        /// <summary>What the local ghost shows right now - for the network mirror.
        /// False whenever no preview is on screen.</summary>
        public bool TryGetGhostState(out string itemId, out Vector3 position, out Quaternion rotation)
        {
            itemId = null; position = default; rotation = default;
            if (_ghost != null && _ghostItem != null && _ghost.activeSelf)
            {
                itemId = _ghostItem.itemId;
                var t = _ghost.transform;
                position = t.position;
                rotation = t.rotation;
                return true;
            }
            var gridBuilder = VoxelEngine.GridSystem.GridBuilder.Instance;
            if (gridBuilder != null && gridBuilder.TryGetGhostState(out itemId, out position, out rotation))
                return true;
            var v2 = VoxelEngine.Building.Tiered.BuildSystemV2.Instance;
            if (v2 != null && v2.TryGetGhostState(out itemId, out position, out rotation))
                return true;
            return false;
        }

        // ---------- Ghost material helpers ----------
        /// <summary>
        /// The visible model's bounds in the prefab root's own space.
        ///
        /// 17.44.12-dev: this cannot use <see cref="TryGetRendererBoundsInRoot"/>, which skips
        /// any renderer whose <c>gameObject.activeInHierarchy</c> is false - and on a PREFAB
        /// ASSET that is every renderer, because a prefab asset is not in a scene. The bounds
        /// came back empty, the footprint silently fell back to a one-metre cube, and every
        /// run of machines was spaced one metre apart and overlapping. Activation is none of
        /// our business here: an authored prefab's model is its model whether or not the
        /// asset is instantiated.
        /// </summary>
        private static bool TryGetPrefabModelBounds(GameObject prefab, out Bounds bounds)
        {
            bounds = default;
            if (prefab == null) return false;

            Transform root = prefab.transform;
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled) continue;

                Bounds local = renderer.localBounds;
                if (local.size.sqrMagnitude < 1e-8f) continue;   // a renderer with no geometry

                Vector3 center = local.center;
                Vector3 extents = local.extents;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = center + new Vector3(
                        (corner & 1) == 0 ? -extents.x : extents.x,
                        (corner & 2) == 0 ? -extents.y : extents.y,
                        (corner & 4) == 0 ? -extents.z : extents.z);
                    Vector3 rootPoint = root.InverseTransformPoint(renderer.transform.TransformPoint(point));
                    if (!any) { bounds = new Bounds(rootPoint, Vector3.zero); any = true; }
                    else bounds.Encapsulate(rootPoint);
                }
            }
            return any;
        }

        private static bool TryGetRendererBoundsInRoot(Transform root, out Bounds bounds)
        {
            bounds = default;
            if (root == null) return false;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                Bounds local = renderer.localBounds;
                Vector3 center = local.center;
                Vector3 extents = local.extents;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = center + new Vector3(
                        (corner & 1) == 0 ? -extents.x : extents.x,
                        (corner & 2) == 0 ? -extents.y : extents.y,
                        (corner & 4) == 0 ? -extents.z : extents.z);
                    Vector3 rootPoint = root.InverseTransformPoint(renderer.transform.TransformPoint(point));
                    if (!any)
                    {
                        bounds = new Bounds(rootPoint, Vector3.zero);
                        any = true;
                    }
                    else bounds.Encapsulate(rootPoint);
                }
            }
            return any;
        }

        private static Material MakeGhostMaterial(Color color)
        {
            // Canonical URP transparent state (keyword + tags + blend + queue)
            // lives in one shared helper - see RuntimeMaterials. The hand-rolled
            // float-only version could land in a half-switched material state
            // that newer URP render paths reject without drawing or complaining.
            var material = VoxelEngine.Rendering.RuntimeMaterials.MakeTranslucentLit(color);

            // 17.50.0-dev: a hologram should look projected, not painted. The emission
            // channel carries a slow breathing glow (see PulseGhostMaterials) so a
            // preview reads as live light at a glance. Every write is guarded - a
            // shader without the property simply keeps the old flat ghost.
            if (material != null && material.HasProperty("_EmissionColor"))
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor",
                    new Color(color.r, color.g, color.b, 1f) * 0.32f);
            }
            return material;
        }

        /// <summary>Breathes the hologram materials' emission in sync, run previews
        /// included. Alpha never moves: validity must read the same all cycle long.</summary>
        private void PulseGhostMaterials()
        {
            float pulse = 0.30f + 0.12f * Mathf.Sin(Time.unscaledTime * 2.4f);
            PulseGhostMaterial(_ghostMaterialValid, s_ghostTintValid, pulse);
            PulseGhostMaterial(_ghostMaterialInvalid, s_ghostTintInvalid, pulse);
            PulseGhostMaterial(_ghostMaterialPending, s_ghostTintPending, pulse);
        }

        private static void PulseGhostMaterial(Material material, Color tint, float intensity)
        {
            if (material == null || !material.HasProperty("_EmissionColor")) return;
            material.SetColor("_EmissionColor",
                new Color(tint.r, tint.g, tint.b, 1f) * intensity);
        }

        private void EnsureGhostVisual(GameObject root, BlockItem block)
        {
            if (root == null) return;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy)
                    return;
            }

            // A shape pipe always builds its own body in Awake, so a 1x1 stand-in cube
            // here would only ever hide the fitting behind a green box.
            if (root.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null
                || root.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
                return;

            // Some replacement prefabs carry only scripts/colliders (or have every
            // renderer disabled). Keep the placement preview legible as a bounds
            // proxy; never add this stand-in to the actual placed prefab.
            var fallback = GameObject.CreatePrimitive(PrimitiveType.Cube);
            fallback.name = "BuildGhostFallback";
            fallback.transform.SetParent(root.transform, false);
            Vector3Int grid = block != null ? block.gridSize : Vector3Int.one;
            fallback.transform.localScale = new Vector3(
                Mathf.Max(0.35f, grid.x), Mathf.Max(0.35f, grid.y), Mathf.Max(0.35f, grid.z));
            var fallbackCollider = fallback.GetComponent<Collider>();
            if (fallbackCollider != null) fallbackCollider.enabled = false;
            var fallbackRenderer = fallback.GetComponent<Renderer>();
            if (fallbackRenderer != null)
            {
                fallbackRenderer.sharedMaterial = _ghostMaterialValid;
                fallbackRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                fallbackRenderer.receiveShadows = false;
            }
        }

        private static void StripGhost(GameObject root, Material mat)
        {
            foreach (var col in root.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (var rb  in root.GetComponentsInChildren<Rigidbody>(true)) rb.isKinematic = true;

            // Placement previews must never participate in simulation. Instantiating
            // the real prefab briefly runs OnEnable before colliders are stripped;
            // disabling logistical/powered behaviours here prevents existing belts
            // from caching the ghost as a valid consumer and deleting items into it.
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                if (mb is VoxelEngine.Building.AsphaltRoad ||
                    mb is VoxelEngine.Simulation.IItemConsumer ||
                    mb is VoxelEngine.Simulation.IItemProvider ||
                    mb is VoxelEngine.Simulation.IMachine ||
                    mb is VoxelEngine.Transport.ItemPipe ||
                    mb is VoxelEngine.Networks.DataCable ||
                    mb is VoxelEngine.Gas.GasPipe ||
                    mb is VoxelEngine.Fluids.FluidNode ||
                    mb is VoxelEngine.Networks.PipeVisualBuilder ||
                    mb is VoxelEngine.GridSystem.IBeaconSource ||
                    mb is VoxelEngine.GridSystem.GridBlock ||
                    mb is VoxelEngine.Building.Tiered.PlacedTieredBlock ||
                    mb is VoxelEngine.Building.Tiered.BuildSocket ||
                    mb.GetType().Namespace == "VoxelEngine.Simulation")
                {
                    mb.enabled = false;
                }
            }
            foreach (var tm in root.GetComponentsInChildren<TextMesh>(true))
            {
                if (tm == null) continue;
                var mr = tm.GetComponent<MeshRenderer>();
                if (mr != null) mr.enabled = false;
            }

            // 17.45.0-dev: A PREVIEW IS NOT A PLACEMENT. Combat behaviours were never
            // silenced here, so an explosive's own fuse started on the hologram the instant
            // a bomb was held - and five seconds later the ghost detonated in mid-air, took
            // the crater with it and left the player placing bombs into the hole. Anything
            // damageable, anything with a fuse and any light it switched on is switched off
            // for the preview; the real bomb is only ever armed by CommitPlacement.
            foreach (var damageable in root.GetComponentsInChildren<VoxelEngine.Combat.Damageable>(true))
            {
                if (damageable != null) damageable.enabled = false;
            }
            foreach (var lightSource in root.GetComponentsInChildren<Light>(true))
            {
                if (lightSource != null) lightSource.enabled = false;
            }

            ApplyGhostMaterial(root, mat);
        }
        private void ApplyGhostMaterialIfChanged(Material mat)
        {
            if (_ghost == null || mat == null || _appliedGhostMaterial == mat) return;
            ApplyGhostMaterial(_ghost, mat);
            _appliedGhostMaterial = mat;
        }

        private static void ApplyGhostMaterial(GameObject root, Material mat)
        {
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var arr = new Material[r.sharedMaterials.Length];
                for (int i = 0; i < arr.Length; i++) arr[i] = mat;
                r.sharedMaterials = arr;
            }
        }
    }

    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class StaticSurfaceLatticePreview : MonoBehaviour
    {
        private readonly System.Collections.Generic.List<Vector3> _vertices = new(64);
        private readonly System.Collections.Generic.List<int> _indices = new(64);
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Material _material;

        private void Awake() => EnsureObjects();

        /// <summary>Draws a small cyan placement lattice directly above the selected
        /// static collider face. The supplied basis is world-space and orthonormal.</summary>
        public void Show(Vector3 center, Vector3 axisU, Vector3 axisV,
            float halfU, float halfV, float spacing)
            => ShowCore(center, axisU, axisV, halfU, halfV, spacing, Vector3.zero, false);

        /// <summary>Draws floor cells on exact coordinates shared by adjacent deck panels.</summary>
        public void ShowAligned(Vector3 center, Vector3 axisU, Vector3 axisV,
            float halfU, float halfV, float spacing, Vector3 sharedGridOrigin)
            => ShowCore(center, axisU, axisV, halfU, halfV, spacing, sharedGridOrigin, true);

        private void ShowCore(Vector3 center, Vector3 axisU, Vector3 axisV,
            float halfU, float halfV, float spacing, Vector3 sharedGridOrigin, bool alignToSharedGrid)
        {
            if (halfU <= 0.001f || halfV <= 0.001f || spacing <= 0.001f)
            {
                Hide();
                return;
            }

            EnsureObjects();
            transform.SetParent(null, true);
            transform.position = Vector3.zero;
            transform.rotation = Quaternion.identity;

            axisU = axisU.sqrMagnitude > 0.0001f ? axisU.normalized : Vector3.right;
            axisV = Vector3.ProjectOnPlane(axisV, axisU);
            if (axisV.sqrMagnitude <= 0.0001f) axisV = Vector3.Cross(axisU, Vector3.up);
            if (axisV.sqrMagnitude <= 0.0001f) axisV = Vector3.Cross(axisU, Vector3.forward);
            axisV.Normalize();

            _vertices.Clear();
            _indices.Clear();
            if (alignToSharedGrid)
            {
                float centerU = Vector3.Dot(center, axisU);
                float centerV = Vector3.Dot(center, axisV);
                float originU = Vector3.Dot(sharedGridOrigin, axisU);
                float originV = Vector3.Dot(sharedGridOrigin, axisV);
                float minU = centerU - halfU, maxU = centerU + halfU;
                float minV = centerV - halfV, maxV = centerV + halfV;
                float u = originU + Mathf.Ceil((minU - originU) / spacing - 0.0001f) * spacing;
                float v = originV + Mathf.Ceil((minV - originV) / spacing - 0.0001f) * spacing;
                for (int i = 0; i < 64 && u <= maxU + 0.001f; i++, u += spacing)
                    AddLine(center + axisU * (u - centerU) - axisV * halfV,
                        center + axisU * (u - centerU) + axisV * halfV);
                for (int i = 0; i < 64 && v <= maxV + 0.001f; i++, v += spacing)
                    AddLine(center + axisV * (v - centerV) - axisU * halfU,
                        center + axisV * (v - centerV) + axisU * halfU);
            }
            else
            {
                // Surface-mounted utilities keep their existing face-centered preview.
                int divisionsU = Mathf.Clamp(Mathf.RoundToInt((halfU * 2f) / spacing), 1, 64);
                int divisionsV = Mathf.Clamp(Mathf.RoundToInt((halfV * 2f) / spacing), 1, 64);
                float stepU = (halfU * 2f) / divisionsU;
                float stepV = (halfV * 2f) / divisionsV;
                for (int i = 0; i <= divisionsU; i++)
                {
                    float offset = -halfU + i * stepU;
                    AddLine(center + axisU * offset - axisV * halfV,
                        center + axisU * offset + axisV * halfV);
                }
                for (int i = 0; i <= divisionsV; i++)
                {
                    float offset = -halfV + i * stepV;
                    AddLine(center + axisV * offset - axisU * halfU,
                        center + axisV * offset + axisU * halfU);
                }
            }

            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetIndices(_indices, MeshTopology.Lines, 0, true);
            _mesh.RecalculateBounds();
            _filter.sharedMesh = _mesh;
            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        private void AddLine(Vector3 a, Vector3 b)
        {
            int first = _vertices.Count;
            _vertices.Add(a);
            _vertices.Add(b);
            _indices.Add(first);
            _indices.Add(first + 1);
        }

        private void EnsureObjects()
        {
            if (!_filter)
            {
                _filter = GetComponent<MeshFilter>();
                if (!_filter) _filter = gameObject.AddComponent<MeshFilter>();
            }
            if (!_renderer)
            {
                _renderer = GetComponent<MeshRenderer>();
                if (!_renderer) _renderer = gameObject.AddComponent<MeshRenderer>();
            }
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "StaticSurfaceLatticeMesh", hideFlags = HideFlags.HideAndDontSave };
                _filter.sharedMesh = _mesh;
            }
            if (_material == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Universal Render Pipeline/Lit")
                    ?? Shader.Find("Standard");
                _material = new Material(shader)
                {
                    name = "StaticSurfaceLatticeMaterial",
                    color = new Color(0.12f, 0.78f, 1f, 0.94f),
                    hideFlags = HideFlags.HideAndDontSave,
                    renderQueue = 3100
                };
                if (_material.HasProperty("_BaseColor")) _material.SetColor("_BaseColor", _material.color);
                if (_material.HasProperty("_EmissionColor"))
                {
                    _material.EnableKeyword("_EMISSION");
                    _material.SetColor("_EmissionColor", new Color(0.05f, 0.48f, 0.90f) * 1.45f);
                }
                _renderer.sharedMaterial = _material;
                _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _renderer.receiveShadows = false;
            }
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }
    }
}
