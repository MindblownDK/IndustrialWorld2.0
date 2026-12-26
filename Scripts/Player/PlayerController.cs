// Assets/Scripts/VoxelEngine/Player/PlayerController.cs
//
// Smooth FPS character controller with:
//   • WASD + mouse look (sensitivity / FOV / invertY from GameSettings)
//   • Responsive momentum movement, air steering, buffered jumps and bunny-hops
//   • Separate rebindable Slide and hold-to-Crouch actions
//   • Momentum-based SLIDE: sprinting into Slide adds a low-friction burst while
//     preserving carry; release Slide to end it (or jump straight out of the slide).
//   • ADVANCED TRAVERSAL: a MANTLE pulls the body up a ledge it is running into, a WALL
//     JUMP in mid-air pushes off a steep surface it is touching, and a WALLRUN carries the
//     body's speed ALONG such a surface while it sinks slowly. All three read the same
//     steep-surface rule (the complement of walkable ground) as every other probe in this
//     file, and all three are off while flying, swimming or walking a hull.
//   • Jetpack 6DOF flight (toggleable via the ToggleFly / Jetpack key while wearing a fueled jetpack).
//
// Uses CharacterController for collision so it works on the voxel terrain meshes.

using UnityEngine;
using VoxelEngine.Settings;
using VoxelEngine.Cosmos;
using VoxelEngine.Environment;
using InputAction = VoxelEngine.Settings.InputAction;
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace VoxelEngine.Player
{
    [RequireComponent(typeof(CharacterController))]
    public class PlayerController : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        [Header("Developer Testing")]
        [Tooltip("Development-build test flag: the player takes no damage while this is on.")]
        public bool infiniteHealth = false;
#endif
        /// <summary>Development-only live damage-bypass flag, read by PlayerStats.</summary>
        public static bool InfiniteHealth { get; private set; }

        [Header("Movement")]
        [Tooltip("Horizontal walk speed (m/s).")]
        public float walkSpeed = 6.0f;
        [Tooltip("Multiplier applied to walk speed while Sprint is held. Research bonuses remain additive.")]
        public float sprintMultiplier = 1.85f;
        [Tooltip("Multiplier while crouched (and not sliding).")]
        public float crouchMultiplier = 0.45f;
        [Tooltip("Directional ground-acceleration coefficient. Input adds velocity along its wish direction instead of replacing carried momentum.")]
        public float groundAcceleration = 12f;
        [Tooltip("Ground input can build speed up to this multiple of the current wish speed; faster carried momentum is preserved.")]
        public float groundSpeedCapMultiplier = 1.35f;
        [Tooltip("Directional air-acceleration coefficient. Higher values give stronger air-strafing without erasing momentum.")]
        public float airAcceleration = 6.5f;
        [Tooltip("Air input can build speed up to this multiple of the current wish speed; faster carried momentum is preserved.")]
        public float airSpeedCapMultiplier = 2f;
        [Tooltip("Ground friction applied with no movement input. Ice uses its separate low-friction value.")]
        public float groundFriction = 10f;
        [Tooltip("Ground traction (m/s²) that removes sideways drift while steering on non-ice surfaces.")]
        public float groundTraction = 48f;

        [Header("Ice Movement")]
        [Tooltip("Ground friction used when standing on Ice voxels. Lower values keep momentum and create a slippery glide.")]
        public float iceGroundFriction = 0.85f;
        [Tooltip("Multiplier applied to ground acceleration on Ice voxels. Lower values make steering/braking less instant.")]
        [Range(0.05f, 1f)] public float iceAccelerationMultiplier = 0.28f;
        [Tooltip("Slide friction multiplier while sliding on Ice voxels.")]
        [Range(0.05f, 1f)] public float iceSlideFrictionMultiplier = 0.35f;

        [Header("Terrain Support")]
        [Tooltip("Small clearance kept between the controller feet and terrain to prevent uphill mesh penetration.")]
        [Range(0.01f, 0.20f)] public float terrainFootClearance = 0.06f;
        [Tooltip("Distance ahead of the player sampled for a walkable uphill surface.")]
        [Range(0.25f, 1.50f)] public float uphillProbeDistance = 0.80f;
        [Tooltip("Largest natural uphill rise the controller may assist in one movement frame.")]
        [Range(0.20f, 1.50f)] public float maxUphillAssistRise = 0.90f;
        [Tooltip("Minimum local-up component of a surface normal that counts as walkable terrain.")]
        [Range(0.05f, 0.95f)] public float walkableGroundNormalMin = 0.18f;

        // Footing settle (14.24.1). These are the downward half of the footing
        // solve and are deliberately constants, not inspector fields: they are a
        // correctness guard against upward drift, not a feel knob.
        /// <summary>Hover below this is left alone, so the lift and settle halves cannot buzz.</summary>
        private const float FootSettleDeadband = 0.005f;
        /// <summary>Largest hover treated as a footing error. Anything taller is a real fall.</summary>
        private const float MaxFootSettle = 0.35f;
        /// <summary>How fast a hover is given back, in metres per second.</summary>
        private const float FootSettleSpeed = 3f;
        /// <summary>Lift above which the footing recovery counts as catching a fall
        /// and cancels downward velocity. Below it the ground stick is left intact.</summary>
        private const float MinRecoveryToCancelFall = 0.02f;
        /// <summary>17.27.0-dev - how far a PLANTED player may sit from its exact
        /// clearance before the footing solve touches it at all, in either direction.
        /// Inside the band the body is a fixed point; a stationary player can no longer
        /// be pumped up and down by millimetre noise in the sampled ground.</summary>
        private const float PlantedFootingDeadband = 0.02f;

        /// <summary>17.27.7-dev: how far below the feet walkable ground still counts as "this
        /// was a probe blip, not a fall". Seams between chunk meshes, the lip of a placed block
        /// and the apex of a terrain cone all make the normal probe (33 cm) miss for a frame
        /// while the ground is still a hand's width away; handing the body back to gravity for
        /// that frame is how a standing player ends up in a lift-and-settle cycle. Ledges are
        /// metres, not centimetres, so this reach stays below one.</summary>
        private const float PlantedGroundBlipReach = 0.60f;
        /// <summary>17.27.0-dev - smallest footing movement worth handing to the eye as a
        /// step. Real steps are centimetres; maintenance is millimetres, and feeding that
        /// into the camera and decaying it back out was a bob in its own right.</summary>
        private const float CameraStepCompensationMinimum = 0.03f;

        // ── Standing on a moving deck (14.26.0) ──────────────────────────
        //
        // A CharacterController is not a rigidbody and Unity will not carry one on a
        // moving platform: the deck slides out from under the capsule and the player
        // is left behind, which on a ship under way reads as being thrown off the
        // back. This was true in single-player long before any of it was networked -
        // it just never came up, because a hull only does it while actually moving.
        //
        // The fix is to remember where the player stood in the DECK'S OWN frame and
        // put them back there each frame before they move themselves. That is an
        // absolute solve, like the footing recovery: the anchor is re-measured from
        // the live transform every frame, so it has a fixed point and cannot
        // accumulate. Rotation is carried too, otherwise a turning ship swings the
        // player's view around with the hull.

        /// <summary>How far below the feet a deck is still considered underfoot.</summary>
        private const float CarryProbeDepth = 0.45f;
        /// <summary>A single frame's carry larger than this is a teleport, not a ride -
        /// a warp jump or a floating-origin re-anchor. Let go rather than be dragged.</summary>
        private const float MaxCarryStep = 15f;

        private VoxelEngine.GridSystem.GridEntity _carryGrid;
        private Vector3 _carryLocalPosition;
        private Quaternion _carryGridRotation = Quaternion.identity;
        private bool _hasCarryAnchor;
        private readonly RaycastHit[] _carryProbeHits = new RaycastHit[16];

        [Header("Jump / Gravity")]
        [Tooltip("Maximum jump height while Jump is held.")]
        public float jumpHeight = 1.65f;
        public float gravity = -22f;
        [Tooltip("Gravity multiplier while rising with Jump held. The launch impulse is matched to preserve jumpHeight.")]
        public float jumpHoldGravityMultiplier = 1.25f;
        [Tooltip("Gravity multiplier while rising after Jump is released; higher values create a quick short-hop cut.")]
        public float jumpReleaseGravityMultiplier = 2f;
        [Tooltip("Lets the player initiate a jump for a short window after walking off a ledge.")]
        public float coyoteTime = 0.20f;
        [Tooltip("A jump press is remembered briefly before the player lands.")]
        public float jumpBufferTime = 0.22f;
        [Tooltip("Holding Jump automatically triggers the next jump on landing for bunny-hops.")]
        public bool autoBunnyHop = true;

        [Header("Fall Damage")]
        [Tooltip("Downward impact speed along local gravity before fall damage starts.")]
        public float fallDamageStartSpeed = 16f;
        [Tooltip("Downward impact speed that is roughly lethal at 100 HP.")]
        public float fallDamageLethalSpeed = 40f;
        [Tooltip("Damage curve exponent. Higher values make small falls gentler and big falls harsher.")]
        public float fallDamageExponent = 1.35f;

        // 17.26.1-dev - THE SHIPPED BODY.
        //
        // The player was a little short next to everything he builds, so the
        // standing body is 10 cm taller and the camera rides 9 cm higher with it.
        // These two numbers are the design value for the character: a scene or
        // prefab that still carries the old serialized 1.85/1.65 is raised to them
        // at wake (see Awake), because a stale copy of the previous body is the
        // only reason a taller player would not show up after the update.
        public const float ShippedStandHeight    = 1.95f;
        public const float ShippedStandEyeHeight = 1.74f;

        [Header("Crouch / Slide (momentum-based)")]
        [Tooltip("Stand-up height of the controller (raised to the shipped body height at wake).")]
        public float standHeight = ShippedStandHeight;
        [Tooltip("Crouched height of the controller (camera lowers proportionally).")]
        public float crouchHeight = 1.20f;
        [Tooltip("Initial slide boost added along the current momentum, limited by slideSpeedCap.")]
        public float slideBoost = 5.0f;
        [Tooltip("Friction during a slide. Lower values keep the glide alive longer.")]
        public float slideFriction = 0.7f;
        [Tooltip("If horizontal speed drops below this during a slide, the slide ends.")]
        public float slideEndSpeed = 2.5f;
        [Tooltip("Minimum horizontal speed required to start a slide while sprinting.")]
        public float slideMinSpeed = 6.5f;
        [Tooltip("Maximum horizontal speed gained by a slide start. Higher momentum is never clamped down.")]
        public float slideSpeedCap = 18f;
        [Tooltip("Maximum slide-direction steering, in degrees per second.")]
        public float slideSteerRate = 180f;

        // ── Advanced traversal (17.28.0-dev) ─────────────────────────────────
        // Two moves that turn a blocked route into a route: a MANTLE pulls the body up a
        // ledge it is running into, and a WALL JUMP pushes off a wall in mid-air. Both are
        // switches, both are on the ground or just off it only, and neither touches
        // walking, the momentum slide, water or the jetpack.
        [Tooltip("Running into a knee-to-chest-high ledge pulls you up onto it.")]
        public bool  mantleEnabled = true;
        [Tooltip("Highest ledge a mantle can reach, in metres above the feet. Terrain is " +
                 "built from 1 m blocks, so anything at or above 1.0 clears one whole block.")]
        [Range(0.5f, 2.0f)] public float mantleMaxHeight = 1.35f;
        [Tooltip("Lowest ledge a mantle bothers with. Below this the uphill step assist " +
                 "already walks you up and a pull-up would only add motion.")]
        [Range(0.1f, 1.0f)] public float mantleMinHeight = 0.45f;
        [Tooltip("How far past the capsule surface the wall probe reaches, in metres. This is " +
                 "also how far the body may be from a face and still pull up on its top.")]
        [Range(0.25f, 1.5f)] public float mantleProbeDistance = 0.75f;
        [Tooltip("Seconds a pull-up takes. Long enough to read as a climb, short enough " +
                 "that the player never waits for it.")]
        [Range(0.1f, 1.2f)] public float mantleDuration = 0.38f;

        [Tooltip("Press Jump in mid-air while touching a wall to push off it.")]
        public bool  wallJumpEnabled = true;
        [Tooltip("How high a wall jump lifts you, in metres. Deliberately under a standing " +
                 "jump, so the ground jump stays the stronger move.")]
        [Range(0.4f, 2.0f)] public float wallJumpHeight = 1.15f;
        [Tooltip("How hard a wall jump pushes you away from the wall, in m/s.")]
        [Range(1f, 12f)] public float wallJumpPushSpeed = 4.5f;
        [Tooltip("Consecutive wall jumps allowed before touching down again.")]
        [Range(1, 6)] public int   maxWallJumps = 2;

        [Tooltip("Run along a wall you are touching to keep your speed and lose height slowly.")]
        public bool  wallRunEnabled = true;
        [Tooltip("Horizontal speed along the wall, in m/s, needed to start a run. A plain run " +
                 "reaches it; anything slower is a hop against a wall, not a run along one.")]
        [Range(2f, 14f)] public float wallRunMinSpeed = 5.5f;
        [Tooltip("How fast a running body sinks, in m/s. A run SLOWS a fall - it never reverses " +
                 "one, so the wall jump stays the only way up a wall.")]
        [Range(0f, 6f)] public float wallRunDescent = 1.6f;

        [Header("Fly Mode")]
        public float flySpeed = 14f;
        public float flySprintMultiplier = 3f;

        [Header("Camera")]
        [Tooltip("Local Y position of the camera while standing (raised to the shipped eye height at wake).")]
        public float standEyeHeight  = ShippedStandEyeHeight;
        [Tooltip("Local Y position of the camera while crouching/sliding.")]
        public float crouchEyeHeight = 0.9f;
        public Transform cameraPivot;
        public Camera playerCamera;

        // ===== runtime state =====
        private CharacterController _cc;
        private float _yaw, _pitch;
        // Full orientation quaternion used ONLY in fly mode (6DOF: yaw/pitch/roll accumulate).
        // Walk mode ignores this and uses (_yaw, radial-up) as before.
        private Quaternion _flyRotation = Quaternion.identity;
        private Vector3 _velocity;          // includes Y in walk mode; in fly mode XYZ
        private MagneticBoots _boots;       // 14.61.0 - grid carry/stick/reference
        private bool   _grounded;
        private bool   _planted;             // last frame's planted verdict (see the blip grace)
        private bool   _wasGrounded;
        private bool   _onIce;
        // Asphalt underfoot (9.41.0). Kept as a reference as well as a flag so the same probe that
        // decides the speed bonus is the one that bills the road for the traffic — a road cannot
        // be worn by a player who got no benefit from it, or vice versa.
        private VoxelEngine.Building.AsphaltRoad _road;
        private bool    _onRoad;
        private Vector3 _lastRoadSamplePosition;
        private float  _lastAirDownSpeed;
        private float  _lastGroundedTime;
        private float  _jumpBufferTimer;
        private bool   _variableJumpActive;
        private bool   _crouched;
        private bool   _sliding;
        private bool   _sprinting;
        private bool   _mantling;               // a committed pull-up owns the body
        private Vector3 _mantleStartPos;
        private Vector3 _mantleForwardDir;
        private float  _mantleForwardDelta;
        private float  _mantleUpDelta;
        private float  _mantleElapsed;
        private float  _mantleDuration;
        private float  _lastMantleAt = -999f;
        private Vector3 _wallNormal;            // last wall this body was pressed against
        private float  _wallContactAt = -999f;
        private float  _lastWallJumpAt = -999f;
        private int    _wallJumpsUsed;
        private bool   _wallRunning;           // a live run owns the body's descent
        private UnityEngine.CollisionFlags _lastMoveFlags;
        private float  _smoothedEyeHeight;
        private float  _cameraStepOffset;
        private float  _jetpackBoostCharge;

        // Spawn/respawn fall-damage immunity window (set by PlayerSpawner at handover).
        private float _spawnGraceUntil;

        /// <summary>Grants temporary immunity to fall damage (spawn settle grace).</summary>
        public void BeginSpawnGrace(float seconds = 2.5f)
        {
            _spawnGraceUntil = Time.time + Mathf.Max(0.5f, seconds);
        }
        // Reused by the mantle's landing test, which asks whether the capsule fits where the
        // pull-up would leave it. Allocated once: a mantle is rare and the probe never runs
        // outside a pull-up candidate.
        private readonly Collider[] _traversalOverlaps = new Collider[16];
        // Reused by terrain support probes to avoid per-frame raycast allocations.
        // 14.24.1: 12 was not enough. This probe runs on EVERY layer and the ray is
        // over 3 m long, so inside a base or a forest the buffer overflowed - and an
        // overflowed RaycastNonAlloc returns an ARBITRARY subset, not the nearest
        // ones, so the ground itself could be the hit that got dropped. The footing
        // solve then went blind exactly where the player most needed it held down.
        private readonly RaycastHit[] _terrainProbeHits = new RaycastHit[32];

        /// <summary>18.16.0-dev - buffer for the ping aim probe. Its own array so a
        /// ping can never disturb a traversal or footing probe mid-frame.</summary>
        private readonly RaycastHit[] _pingProbeHits = new RaycastHit[16];

        // ===== Editor inspector helpers (for the in-inspector toggle button) =====
        [HideInInspector] public bool inspectorFlyToggle;

        // ===== movement-state exposure (read by HeldToolView / animations) =====
        public bool IsGrounded => _grounded;
        public bool IsCrouched => _crouched;
        public bool IsSliding => _sliding;
        public bool IsSprinting => _sprinting;
        /// <summary>True during a pull-up: movement input is suspended and the body follows
        /// a short scripted arc. Exposed so avatars and hooks can play along.</summary>
        public bool IsMantling => _mantling;
        /// <summary>True while running along a wall: the body keeps its speed and sinks at
        /// `wallRunDescent` instead of falling at gravity.</summary>
        public bool IsWallRunning => _wallRunning;
        public bool IsFlying => inspectorFlyToggle;
        private bool _isMounted;
        private int _suppressFlyToggleFrame = -1;

        /// <summary>True while riding a mount: locomotion is suspended, but mouse-look + camera stay live.</summary>
        public bool IsMounted
        {
            get => _isMounted;
            set
            {
                if (_isMounted && !value)
                    SuppressFlyToggleThisFrame();
                _isMounted = value;
            }
        }

        /// <summary>True whenever the player occupies any cockpit, helm, ship console, turret or mount.</summary>
        public bool IsInAnySeatOrMount =>
            _isMounted
            || VoxelEngine.GridSystem.GridCockpit.AnyPilotSeatActive
            || VoxelEngine.Combat.Artillery.ActiveArtilleryCockpit != null;

        /// <summary>Prevents the shared 'F' key from toggling jetpack flight on the frame a seat or mount exits.</summary>
        public void SuppressFlyToggleThisFrame()
        {
            _suppressFlyToggleFrame = Time.frameCount;
        }

        public static readonly System.Collections.Generic.List<PlayerController> Active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry() => Active.Clear();

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            // Exiting a cockpit/helm/console re-enables PlayerController mid-frame while 'F' is pressed:
            // suppress ToggleFly on that exact frame so dismounting never flips jetpack flight.
            _suppressFlyToggleFrame = Time.frameCount;
        }

        private void OnDisable() => Active.Remove(this);
        public Vector3 Velocity => _velocity;
        public float LastAirDownSpeed => _lastAirDownSpeed;

        /// <summary>Zero the internal velocity (used when mounting / dismounting a mount).</summary>
        public void ResetVelocity() => _velocity = Vector3.zero;

        /// <summary>14.61.0 - overwrite the internal velocity. Used when leaving a
        /// cockpit so the player inherits the ship's velocity instead of stopping
        /// dead in space while the hull sails on.</summary>
        public void SetVelocity(Vector3 worldVelocity) => _velocity = worldVelocity;

        /// <summary>14.61.0 - external yaw carry (magnetic boots): the deck turned
        /// under the player, so the player's heading turns with it.</summary>
        public void AddExternalYaw(float degrees) => _yaw += degrees;

        // 14.65.2 - frame-follow state for REL-locked jetpack flight: the reference
        // grid's transform pose last frame, so the player can ride the hull's ACTUAL
        // frame motion (including its interpolation-off stepping at speed) instead of
        // integrating smoothly past it.
        private VoxelEngine.GridSystem.GridEntity _flyFollowGrid;
        private Vector3 _flyFollowLastPos;
        private bool _hasFlyFollowPose;

        /// <summary>14.65.2 - seat exit with nothing to stand on: turn the jetpack on
        /// so the freshly locked relative dampeners hold formation with the hull from
        /// the very first frame, instead of handing the crewman to gravity while the
        /// ship burns away. No flight permission (no jetpack / dry tanks / atmosphere
        /// rules) means no change - the exit stays a plain step-out.</summary>
        public void AutoEnableFlightForSeatExit()
        {
            if (GameSettings.FlyMode) return;
            if (!HasFlightPermission()) return;
            // A standing surface within reach keeps the walk update: the deck carry
            // and the boots own a crewman who steps out onto his own hull. Casting
            // from inside the player's own capsule ignores it (boots probe precedent).
            Vector3 up = UpVec;
            if (Physics.SphereCast(transform.position + up * 0.4f, 0.35f, -up, out _, 3.5f,
                                   ~0, QueryTriggerInteraction.Ignore)) return;
            GameSettings.FlyMode = true;
            _flyRotation = transform.rotation;   // start 6DOF from the current pose (no snap)
        }

        /// <summary>14.62.0 — the player's PERSONAL inertia dampeners (default ON).
        /// ON: the jetpack brakes toward its reference (world rest or a grid) and the
        /// magnetic boots carry you with a deck you stand on. OFF: pure Newtonian
        /// drift — thrust only ADDS velocity, nothing brakes, and the boot carry
        /// disengages. Whether you follow a ship is decided by THIS switch, never by
        /// the ship's own dampener state.</summary>
        public bool DampenersOn { get; private set; } = true;

        /// <summary>Apply an external velocity impulse (e.g. a Karkadann charge knockback). Decays via normal friction.</summary>
        public void ApplyImpulse(Vector3 worldImpulse) => _velocity += worldImpulse;

        // Petrify (Basilisk gaze): temporary movement slow.
        private float _petrifySlow;
        private float _petrifyTimer;
        private float PetrifySpeedMul => _petrifyTimer > 0f ? Mathf.Max(0.1f, 1f - _petrifySlow) : 1f;
        /// <summary>Apply a temporary movement slow (e.g. a Basilisk's petrifying gaze). slowFraction 0=none, 1=frozen.</summary>
        public void ApplyPetrify(float slowFraction, float duration)
        {
            _petrifySlow   = Mathf.Max(_petrifySlow, Mathf.Clamp01(slowFraction));
            _petrifyTimer  = Mathf.Max(_petrifyTimer, duration);
        }

        private void Awake()
        {
            _cc = GetComponent<CharacterController>();
            UpgradeSerializedLocomotionDefaults();
            _lastGroundedTime = -999f;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // Inspector testing can seed the developer preference once; after that
            // GameSettings is the source of truth for the development-only toggle.
            if (infiniteHealth) VoxelEngine.Settings.GameSettings.InfiniteHealth = true;
            InfiniteHealth = VoxelEngine.Settings.GameSettings.InfiniteHealth;
            infiniteHealth = InfiniteHealth;
#else
            InfiniteHealth = false;
#endif
            // 17.26.1-dev: the shipped body height is a floor, so the taller player
            // reaches worlds whose prefab still holds the previous body. The camera
            // eye follows a cowering serialized value the same way, but only upward.
            standHeight = Mathf.Max(standHeight, ShippedStandHeight);
            standEyeHeight = Mathf.Max(standEyeHeight, ShippedStandEyeHeight);
            _cc.height = standHeight;
            _cc.center = new Vector3(0, standHeight * 0.5f, 0);
            // On spherical bodies the terrain has hills/mountains in every direction. The default
            // slopeLimit (45°) blocks the player from walking up slopes → "stuck". Raise it so the
            // player can traverse any natural terrain angle on a planet surface.
            _cc.slopeLimit = 85f;
            _cc.stepOffset = 0.6f;
            // Ensure water/equipment trackers exist for movement-state checks.
            if (GetComponent<PlayerWaterState>() == null) gameObject.AddComponent<PlayerWaterState>();
            if (GetComponent<PlayerEquipment>() == null) gameObject.AddComponent<PlayerEquipment>();
            // 14.52.0 - collisions hurt: grids and other players, victim-side.
            if (GetComponent<PlayerImpactDamage>() == null) gameObject.AddComponent<PlayerImpactDamage>();
            // 14.61.0 - magnetic boots: ride grids while walking, hull-stick in
            // low-g, and the jetpack dampeners' moving reference frame.
            if (GetComponent<MagneticBoots>() == null) gameObject.AddComponent<MagneticBoots>();
            _boots = GetComponent<MagneticBoots>();
            if (GetComponent<LiquidContactEffects>() == null) gameObject.AddComponent<LiquidContactEffects>();
            _smoothedEyeHeight = standEyeHeight;

            if (cameraPivot == null)
            {
                var pivotGo = new GameObject("CameraPivot");
                pivotGo.transform.SetParent(transform, false);
                pivotGo.transform.localPosition = new Vector3(0, standEyeHeight, 0);
                cameraPivot = pivotGo.transform;
            }
            if (playerCamera == null)
            {
                playerCamera = GetComponentInChildren<Camera>();
                if (playerCamera == null)
                {
                    var camGo = new GameObject("PlayerCamera");
                    camGo.transform.SetParent(cameraPivot, false);
                    playerCamera = camGo.AddComponent<Camera>();
                    playerCamera.tag = "MainCamera";
                    camGo.AddComponent<AudioListener>();
                    camGo.AddComponent<UnderwaterEffect>();

                }
                else if (playerCamera.transform.parent != cameraPivot)
                {
                    playerCamera.transform.SetParent(cameraPivot, false);
                    playerCamera.transform.localPosition = Vector3.zero;
                    playerCamera.transform.localRotation = Quaternion.identity;
                }
            }
            // Ensure underwater effect exists on the camera (ALWAYS runs).
            if (playerCamera != null && playerCamera.GetComponent<UnderwaterEffect>() == null)
                playerCamera.gameObject.AddComponent<UnderwaterEffect>();

            // Camera screenshake / FOV feedback for ship acceleration.
            if (playerCamera != null && playerCamera.GetComponent<CameraFeedback>() == null)
                playerCamera.gameObject.AddComponent<CameraFeedback>();

            _yaw = transform.eulerAngles.y;
            _pitch = 0f;
            ApplyFov();
            GameSettings.OnChanged += ApplyFov;
        }

        /// <summary>Unity keeps serialized public field values when script defaults change.
        /// Upgrade only the untouched previous defaults so tuned player prefabs stay intact.</summary>
        private void UpgradeSerializedLocomotionDefaults()
        {
            if (Mathf.Approximately(walkSpeed, 5.5f)) walkSpeed = 6.0f;
            if (Mathf.Approximately(sprintMultiplier, 1.6f)) sprintMultiplier = 1.85f;
            if (Mathf.Approximately(groundAcceleration, 18f)) groundAcceleration = 12f;
            if (Mathf.Approximately(airAcceleration, 4f)) airAcceleration = 6.5f;
            if (Mathf.Approximately(groundFriction, 4.5f)) groundFriction = 10f; // 17.7.0-dev default
            if (Mathf.Approximately(jumpHeight, 1.4f) || Mathf.Approximately(jumpHeight, 1.55f))
                jumpHeight = 1.65f;
            if (Mathf.Approximately(coyoteTime, 0.12f) || Mathf.Approximately(coyoteTime, 0.16f))
                coyoteTime = 0.20f;
            if (Mathf.Approximately(jumpBufferTime, 0.16f)) jumpBufferTime = 0.22f;
            if (Mathf.Approximately(slideBoost, 4f)) slideBoost = 5f;
            if (Mathf.Approximately(slideFriction, 1.6f)) slideFriction = 0.7f;
            if (Mathf.Approximately(slideEndSpeed, 3f)) slideEndSpeed = 2.5f;
            if (Mathf.Approximately(slideMinSpeed, 6f)) slideMinSpeed = 6.5f;

            // 17.28.0-dev - ADVANCED TRAVERSAL ARRIVES SWITCHED ON IN OLD PREFABS.
            //
            // Unity writes the default value of a field it has never seen into a component
            // that was serialized before the field existed - FALSE for a bool, 0 for a
            // float. The mantle and wall-jump switches are new, so any player prefab saved
            // by an earlier build carries both as OFF, and the two features would ship
            // silently disabled in exactly the prefab the game spawns. The marker below is
            // written once per player object; after that the inspector is the truth and
            // nothing here is applied again.
            if (_traversalMigration < 1)
            {
                _traversalMigration = 1;
                mantleEnabled = true;
                wallJumpEnabled = true;
                if (mantleMaxHeight <= 0f) mantleMaxHeight = 1.35f;
                if (mantleMinHeight <= 0f) mantleMinHeight = 0.45f;
                if (mantleProbeDistance <= 0f) mantleProbeDistance = 0.75f;
                if (mantleDuration <= 0f) mantleDuration = 0.38f;
                if (wallJumpHeight <= 0f) wallJumpHeight = 1.15f;
                if (wallJumpPushSpeed <= 0f) wallJumpPushSpeed = 4.5f;
                if (maxWallJumps <= 0) maxWallJumps = 2;
            }
            // 17.29.0-dev - THE WALLRUN ARRIVES THE SAME WAY, one step later, on a prefab that
            // has already been through the block above. The marker only ever moves forward, so
            // a body that was migrated to 1 gets exactly the new fields and nothing else.
            if (_traversalMigration < 2)
            {
                _traversalMigration = 2;
                wallRunEnabled = true;
                if (wallRunMinSpeed <= 0f) wallRunMinSpeed = 5.5f;
                if (wallRunDescent <= 0f) wallRunDescent = 1.6f;
            }
        }

        /// <summary>One-time marker for fields added after this prefab was written: it records
        /// the last migration step this body has been through, and each block above runs once.</summary>
        [SerializeField, HideInInspector] private int _traversalMigration;

        private void OnDestroy() => GameSettings.OnChanged -= ApplyFov;

        private void Start()
        {
            // Lock cursor immediately so the player can look around without first opening a menu.
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible   = false;
        }

        private void ApplyFov()
        {
            if (playerCamera != null) playerCamera.fieldOfView = GameSettings.Fov;
        }

        // ============================================================
        //                          MAIN LOOP
        // ============================================================
        private void Update()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            InfiniteHealth = VoxelEngine.Settings.GameSettings.InfiniteHealth;
            infiniteHealth = InfiniteHealth;
#else
            InfiniteHealth = false;
#endif
            // If the spawner hasn't finished placing us yet, freeze entirely (no input, no gravity).
            // Prevents falling-through-ungenerated-chunks AND prevents the player taking
            // control before the saved position has been restored.
            if (PlayerSpawner.Instance != null && !PlayerSpawner.Instance.ReadyForPlayerControl)
            {
                _velocity = Vector3.zero;
                return;
            }

            // UI gating (multiplayer-ready: the world never freezes — only a HARD pause
            // stops the player, and only because the pause menu zeroes timeScale):
            //   • HARD pause (pause menu / death screen) → old behaviour: full freeze.
            //   • Soft UI (inventory, machine panels, wheels, …) → KEEPS SIMULATING:
            //     gravity, inertial damping and jetpack flight/fuel drain continue
            //     while you browse; only INPUT is silenced (movement/thrust keys and
            //     mouse-look belong to the UI now).
            if (VoxelEngine.UI.UIState.IsHardPause)
            {
                _velocity = Vector3.zero;
                _sliding = false;
                _jumpBufferTimer = 0f;
                _variableJumpActive = false;
                return;
            }
            bool softUiOpen = VoxelEngine.UI.UIState.IsBlocking;

            if (!softUiOpen) UpdateLook();
            else { _sliding = false; }   // no slide tricks while browsing a menu

            // Team ping (18.16.0): a shout at the crosshair, silenced by the same
            // gate as every other action key - browsing a menu is not a shout.
            if (!softUiOpen && !VoxelEngine.UI.ChatOverlay.IsTyping) UpdatePingInput();

            // Petrify slow decay (Basilisk gaze, etc.).
            if (_petrifyTimer > 0f) { _petrifyTimer -= Time.deltaTime; if (_petrifyTimer <= 0f) _petrifySlow = 0f; }

            // While riding a mount, the mount drives movement — suspend our own locomotion
            // (but keep mouse-look + camera height so the rider can look around).
            // A soft UI (inventory, machine panel, …) no longer freezes ANY of this:
            // FlyUpdate/WalkUpdate keep running with input silenced (GetMoveInput and
            // the held-key gates return zero while a UI is blocking), so gravity,
            // inertial damping and jetpack fuel drain all continue behind the menu —
            // hovering mid-air with the inventory open burns H₂ exactly like it should.
            if (!IsMounted)
            {
                if (!VoxelEngine.UI.UIState.TextInputActive)
                    UpdateFlyToggle();   // no jetpack toggling mid-search-typing

                if (GameSettings.FlyMode && !HasFlightPermission())
                {
                    GameSettings.FlyMode = false;
                    _yaw = transform.rotation.eulerAngles.y;
                    var equipment = GetComponent<PlayerEquipment>();
                    var jets = equipment != null ? equipment.GetJetpackSummary() : PlayerEquipment.JetpackSummary.Empty;
                    string why = jets.anyPack && !string.IsNullOrEmpty(jets.offlineReason)
                        ? jets.offlineReason
                        : "No jetpack equipped";
                    VoxelEngine.UI.BuildFeedbackHud.Show("Flight Offline", why, null, Color.yellow);
                }

                // Boots first: the hull's motion lands in the same frame as the
                // player's own move, so a walking crewman never slides on deck.
                HandleDampenerInput();
                _boots?.Tick(Time.deltaTime);

                if (GameSettings.FlyMode) FlyUpdate();
                else                      WalkUpdate();

                // 14.64.0 — the boots re-anchor AFTER the frame's own movement, so
                // next frame's carry never drags the player back over his own step.
                _boots?.CaptureAnchor();
            }

            UpdateCameraHeight();
        }

        // ----- shared: mouse look + fly-mode toggle key -----
        private void UpdateLook()
        {
            // Standard FPS look: the camera always follows the mouse while playing
            // (no button to hold). The cursor stays locked & hidden during play and
            // is only freed by UIState when a menu opens (handled above).
            if (Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }

            Vector2 d = GetMouseDelta();
            float sens = GameSettings.MouseSensitivity;
            float invert = GameSettings.InvertY ? -1f : 1f;

            if (GameSettings.FlyMode)
            {
                // ── 6DOF flight look ─────────────────────────────────────
                // Mouse X = yaw about LOCAL up, Mouse Y = pitch about LOCAL right.
                float yaw   = d.x * sens;
                float pitch = -d.y * sens * invert;
                // Q / E = roll about LOCAL forward (the classic jetpack roll).
                float roll  = 0f;
                if (GameSettings.IsHeld(InputAction.RollLeft))  roll += 1f;
                if (GameSettings.IsHeld(InputAction.RollRight)) roll -= 1f;
                roll *= sens * 1.5f; // a touch snappier than look so it feels deliberate
                // Apply around LOCAL axes of the current orientation → no gimbal weirdness.
                _flyRotation = _flyRotation * Quaternion.Euler(pitch, yaw, roll);
                transform.rotation        = _flyRotation;
                // Body now carries the full orientation (pitch + roll too), so the camera pivot
                // stays at identity — no double-applying of pitch.
                cameraPivot.localRotation = Quaternion.identity;
                return;
            }

            // ── Walk-mode look (unchanged): yaw + radial reorientation, camera pitch ──
            _yaw   += d.x * sens;
            _pitch -= d.y * sens * invert;
            _pitch = Mathf.Clamp(_pitch, -89f, 89f);

            // Radial reorientation: yaw stays, but the body's local +Y aligns to the
            // active gravity "up" (world-up on flat worlds → identity rotation, unchanged).
            transform.rotation       = Quaternion.FromToRotation(Vector3.up, UpVec) * Quaternion.Euler(0, _yaw, 0);
            cameraPivot.localRotation= Quaternion.Euler(_pitch, 0, 0);
        }

        /// <summary>18.16.0-dev - the ping key. The aim point is resolved here, on
        /// the player's own machine against the crosshair, and handed to PingSync.
        /// No authority rides along, so the host only re-checks the gross range
        /// rather than re-simulating the shot.</summary>
        private void UpdatePingInput()
        {
            if (!GameSettings.WasPressed(InputAction.Ping)) return;
            VoxelEngine.Networking.PingSync.Ping(ResolvePingPoint());
        }

        /// <summary>The point a ping is planted on: the first thing the crosshair
        /// meets, or a spot in the air 60 m out when it meets nothing - looking at
        /// the sky is a legitimate place to point a team.</summary>
        private Vector3 ResolvePingPoint()
        {
            var cam = playerCamera != null ? playerCamera : Camera.main;
            if (cam == null) return transform.position + transform.forward * 20f;

            Ray ray = new Ray(cam.transform.position, cam.transform.forward);
            Vector3 point = ray.origin + ray.direction * 60f;   // nothing hit: shout at the air
            float best = float.MaxValue;
            int count = Physics.RaycastNonAlloc(ray, _pingProbeHits, 400f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var hit = _pingProbeHits[i];
                if (hit.collider == null || hit.distance <= 0.01f) continue;
                // Our own body sits under the camera - never ping the inside of it.
                if (hit.collider.transform.IsChildOf(transform)) continue;
                if (hit.distance >= best) continue;
                best = hit.distance;
                point = hit.point;
            }
            return point;
        }

        private bool HasFlightPermission()
        {
            var equipment = GetComponent<PlayerEquipment>();
            return equipment != null && equipment.HasUsableJetpack;
        }

        private void UpdateFlyToggle()
        {
            if (IsInAnySeatOrMount || Time.frameCount == _suppressFlyToggleFrame)
                return;

            if (GameSettings.WasPressed(InputAction.ToggleFly))
            {
                // Flight requires an equipped, fueled jetpack suited to the local atmosphere.
                var equipment = GetComponent<PlayerEquipment>();
                bool equippedNow = equipment != null && equipment.TryQuickEquipActiveJetpack();
                bool allowed = HasFlightPermission();
                if (allowed)
                {
                    bool turningOn = !GameSettings.FlyMode;
                    GameSettings.FlyMode = !GameSettings.FlyMode;
                    if (turningOn)
                        _flyRotation = transform.rotation;           // start 6DOF from current pose (no snap)
                    else
                        _yaw = transform.rotation.eulerAngles.y;     // carry heading back into walk mode
                }
                else
                {
                    var jets = equipment != null ? equipment.GetJetpackSummary() : PlayerEquipment.JetpackSummary.Empty;
                    string detail;
                    if (jets.anyPack && !string.IsNullOrEmpty(jets.offlineReason))
                        detail = jets.offlineReason; // e.g. "No atmosphere — engine can't ignite here"
                    else
                        detail = equippedNow ? "Jetpack equipped, but it cannot fly here" : "Equip a fueled jetpack in one of the two slots.";
                    VoxelEngine.UI.BuildFeedbackHud.Show("Flight Locked", detail, null, Color.yellow);
                    Debug.Log("[Player] Flight is locked. " + detail);
                }
            }
        }

        // ============================================================
        //                          WALK MODE
        // ============================================================
        private void WalkUpdate()
        {
            float dt = Time.deltaTime;
            Vector3 up = UpVec;   // world-up on flat worlds; radial surface normal on spheres

            // -- ground check --
            // CRITICAL for spheres: CharacterController.isGrounded checks ground using WORLD-DOWN,
            // which only hits the sphere's surface near the "top" pole. Everywhere else it reports
            // not-grounded → the player slips toward the bottom pole (world-downhill). When radial
            // gravity is active we override the ground check with a RADIAL-DOWN raycast so the
            // player sticks to the surface anywhere on the planet.
            if (GravityProvider.IsRadial)
                _grounded = CheckRadialGround(up);
            else
                _grounded = _cc.isGrounded;

            // A near-foot ray can still see the surface during the first takeoff
            // frames. Upward velocity means the jump has left the ground; do not
            // refresh coyote time until a later descent/landing.
            if (_grounded && VerticalSpeed(up) > 0.05f)
                _grounded = false;
            if (_grounded) _variableJumpActive = false;

            float downSpeed = Mathf.Max(0f, -VerticalSpeed(up));
            if (!_grounded) _lastAirDownSpeed = Mathf.Max(_lastAirDownSpeed, downSpeed);
            if (_grounded && !_wasGrounded)
            {
                ApplyFallDamage(_lastAirDownSpeed);
                _lastAirDownSpeed = 0f;
            }
            _wasGrounded = _grounded;

            _onIce = _grounded && IceFrictionUtility.IsIceBelow(transform.position + up * 0.15f, up, 0.75f);
            UpdateRoadContact(up, dt);
            if (_grounded) _lastGroundedTime = Time.time;
            // A wall-jump budget is a ladder with rungs: the ground refills it.
            if (_grounded) _wallJumpsUsed = 0;
            bool canCoyote = (Time.time - _lastGroundedTime) <= coyoteTime;

            // -- input direction --
            Vector2 wish = GetMoveInput();
            // Build wish direction from local axes, then PROJECT onto the tangent plane
            // (perpendicular to radial up). Without this, transform.forward on a tilted player
            // has a small radial component that pushes the capsule INTO the terrain → "stuck".
            Vector3 wishDir = transform.right * wish.x + transform.forward * wish.y;
            wishDir = Vector3.ProjectOnPlane(wishDir, up);
            if (wishDir.sqrMagnitude > 0.001f) wishDir = wishDir.normalized;

            // -- independent crouch / slide controls --
            bool uiLocked = VoxelEngine.UI.UIState.IsBlocking || VoxelEngine.UI.UIState.TextInputActive;
            bool crouchHeld = !uiLocked && GameSettings.IsHeld(InputAction.Crouch);
            bool sprintHeld = !uiLocked && GameSettings.IsHeld(InputAction.Sprint);
            bool slideHeld = !uiLocked && GameSettings.IsHeld(InputAction.Slide);
            bool slidePressed = !uiLocked && GameSettings.WasPressed(InputAction.Slide);
            bool jumpPressed = !uiLocked && GameSettings.WasPressed(InputAction.Jump);
            bool jumpHeld = !uiLocked && GameSettings.IsHeld(InputAction.Jump);
            UpdateCrouchSlide(slidePressed, slideHeld, crouchHeld, sprintHeld, up, dt);

            // -- pull-up onto a ledge (17.28.0-dev) --
            // Asked BEFORE this frame's move, because a committed mantle owns the body: the
            // capsule must not also be driven by walking velocity in the same frame, and the
            // walk step (friction, gravity, the ascent probe, the footing solve) has nothing
            // to add to a scripted arc.
            if (_mantling || TryStartMantle(up, wishDir))
            {
                UpdateMantle(up, dt);
                return;
            }

            // -- target horizontal speed --
            float speedMul = 1f;
            if (_sliding)            speedMul = 1f;                     // velocity decay handles it
            else if (_crouched)      speedMul = crouchMultiplier;
            // Keep research sprint bonuses additive while applying the faster locomotion baseline.
            var playerStats = PlayerStats.Instance;
            float effSprint = playerStats != null
                ? Mathf.Min(5f, playerStats.SprintMultiplier
                    + Mathf.Max(0f, sprintMultiplier - playerStats.baseSprintMultiplier))
                : sprintMultiplier;
            // Sprint is available whenever held.
            bool canSprint = sprintHeld;
            _sprinting = canSprint && wish.y > 0.1f && !_sliding;
            if (canSprint && wish.y > 0.1f)
                speedMul = effSprint;

            // Asphalt is worth something on foot: the same strip that gives a rig traction gives a
            // walker a longer stride. The number lives on the road's run, not here, so the feet and
            // the tyres always read the same wear curve.
            float roadMul = _onRoad ? _road.WalkSpeedMultiplier : 1f;
            float targetSpeed = walkSpeed * speedMul * PetrifySpeedMul * roadMul;
            // Horizontal velocity lives on the local ground plane (perp to `up`).
            Vector3 horiz = Vector3.ProjectOnPlane(_velocity, up);

            if (_sliding)
            {
                // Slide steering rotates the existing tangent velocity instead of
                // replacing it, so the slide keeps its speed and its radial-up frame.
                float slideSpeed = horiz.magnitude;
                if (slideSpeed > 0.001f && wishDir.sqrMagnitude > 0.001f)
                {
                    float maxTurn = Mathf.Max(0f, slideSteerRate) * Mathf.Deg2Rad * dt;
                    Vector3 slideDirection = Vector3.RotateTowards(
                        horiz / slideSpeed, wishDir, maxTurn, 0f);
                    horiz = slideDirection * slideSpeed;
                }

                float activeSlideFriction = _onIce
                    ? slideFriction * iceSlideFrictionMultiplier
                    : slideFriction;
                horiz *= Mathf.Exp(-Mathf.Max(0f, activeSlideFriction) * dt);

                // Slide is a held action, separate from Crouch. Releasing it or
                // running out of momentum ends the state without deleting velocity.
                if (!slideHeld || horiz.magnitude < slideEndSpeed)
                {
                    _sliding = false;
                    _crouched = crouchHeld;
                }
            }
            else
            {
                // 14.64.1 — WEIGHTLESS ON FOOT: no meaningful gravity, no boots on a
                // hull, no ground — there is nothing to push against, so walking
                // input must not steer you through open space. You coast (Newtonian)
                // until the jetpack, a hull underfoot or gravity takes over.
                bool weightlessDrift = !_grounded
                    && GravVec.magnitude < 0.5f
                    && (_boots == null || !_boots.Engaged);
                if (!weightlessDrift && _grounded)
                {
                    if (wishDir.sqrMagnitude < 0.01f)
                    {
                        // No-input friction is exponential and frame-rate independent.
                        float activeFriction = _onIce ? iceGroundFriction : groundFriction;
                        horiz *= Mathf.Exp(-Mathf.Max(0f, activeFriction) * dt);
                        if (horiz.sqrMagnitude < 0.0004f) horiz = Vector3.zero;
                    }
                    else
                    {
                        float maxGroundSpeed = Mathf.Max(
                            horiz.magnitude,
                            targetSpeed * Mathf.Max(1f, groundSpeedCapMultiplier));
                        if (_onIce)
                        {
                            // Ice deliberately keeps the low-grip, momentum-first response.
                            float iceAcceleration = groundAcceleration * iceAccelerationMultiplier;
                            horiz = AccelerateAlongWish(horiz, wishDir, targetSpeed, iceAcceleration, dt);
                        }
                        else
                        {
                            // On ordinary ground, keep speed along the requested direction
                            // but quickly scrub sideways drift for a planted, responsive feel.
                            float alongSpeed = Vector3.Dot(horiz, wishDir);
                            Vector3 lateral = horiz - wishDir * alongSpeed;
                            lateral = Vector3.MoveTowards(
                                lateral, Vector3.zero, Mathf.Max(0f, groundTraction) * dt);
                            Vector3 alongVelocity = wishDir * alongSpeed;
                            alongVelocity = AccelerateAlongWish(
                                alongVelocity, wishDir, targetSpeed, groundAcceleration, dt);
                            horiz = alongVelocity + lateral;
                        }

                        if (horiz.sqrMagnitude > maxGroundSpeed * maxGroundSpeed)
                            horiz = horiz.normalized * maxGroundSpeed;
                    }
                }
                else if (!weightlessDrift && wishDir.sqrMagnitude > 0.001f)
                {
                    // Air steering adds only the missing component along the input.
                    // It never lerps away inherited/slide momentum, and the cap only
                    // limits speed newly built by air input (not existing carry).
                    float maxAirSpeed = Mathf.Max(
                        horiz.magnitude,
                        targetSpeed * Mathf.Max(1f, airSpeedCapMultiplier));
                    horiz = AccelerateAlongWish(horiz, wishDir, targetSpeed, airAcceleration, dt);
                    if (horiz.sqrMagnitude > maxAirSpeed * maxAirSpeed)
                        horiz = horiz.normalized * maxAirSpeed;
                }
            }

            // Write horizontal back, preserving the vertical (along-up) component.
            _velocity = horiz + Vector3.Project(_velocity, up);

            // -- buffered jump / bunny-hop (allowed while sliding) --
            // A press slightly before landing is buffered; holding Jump opts into
            // automatic bunny-hops. Plain crouch still blocks a standing jump.
            if (jumpPressed)
                _jumpBufferTimer = Mathf.Max(0f, jumpBufferTime);
            else
                _jumpBufferTimer = Mathf.Max(0f, _jumpBufferTimer - dt);

            bool jumpRequested = jumpPressed || _jumpBufferTimer > 0f || (autoBunnyHop && jumpHeld);
            bool jumpAllowed = canCoyote && (!_crouched || _sliding);
            bool groundJumpFired = jumpRequested && jumpAllowed;
            if (groundJumpFired)
            {
                float heldGravityMultiplier = Mathf.Max(1f, jumpHoldGravityMultiplier);
                float launchGravity = GravVec.magnitude * heldGravityMultiplier;
                _velocity = Vector3.ProjectOnPlane(_velocity, up)
                    + up * Mathf.Sqrt(2f * launchGravity * Mathf.Max(0f, jumpHeight));
                _lastGroundedTime = -999f; // consume coyote
                _jumpBufferTimer = 0f;
                _variableJumpActive = true;
                _grounded = false;
                _planted = false;
                _hasCarryAnchor = false;
                _carryGrid = null;

                // Slide-jump keeps all tangent momentum, ends the slide, and restores
                // standing height so the airborne capsule does not stay crouched.
                if (_sliding)
                {
                    _sliding  = false;
                    _crouched = false;
                }
            }
            else if (_crouched && !_sliding)
            {
                // Do not queue a crouch-blocked press and fire it after standing up.
                _jumpBufferTimer = 0f;
            }

            // -- wall jump (17.28.0-dev) --
            // Reached only when the GROUND jump did not fire: airborne, past coyote, and the
            // controller has just been stopped by a steep surface. A fresh press only - a
            // buffered or held jump must not spend wall contacts the player never asked for -
            // and a frame that just launched a ground jump never launches a wall jump too.
            if (jumpPressed && !groundJumpFired) TryWallJump(up);

            // -- voxel water swim (voxel-style) --
            // While submerged: WASD swims in the look direction, Space rises,
            // Crouch dives. With no swim input the player slowly sinks, so water/oil
            // feels physical instead of freezing the character in place.
            //
            // Old bug: only had gentle upward push + heavy Y-drag, so the player
            // could only sink with no way to swim forward. Now movement.input
            // drives a 3D swim velocity along the camera-forward, matching the
            // look angle (you can dive at a downward angle by looking down).
            var waterState = GetComponent<PlayerWaterState>();
            bool inWater = waterState != null && waterState.IsSwimming;
            // 17.27.0-dev - THE STANDING BOB, second pass.
            //
            // Round 2 took gravity and the ground stick away from a planted player, which
            // killed the big 2 m/s cycle but not the bob: the footing solve below was still
            // the only writer of vertical position, and it acted on EVERY millimetre. Its
            // lift half had a 1 mm threshold, its settle half a 5 mm one, and the ground it
            // samples is a voxel mesh whose ray hit wanders by a millimetre or two as the
            // ray origin moves with the solve it is feeding. Lift, drift, settle, lift - a
            // limit cycle the player sees as a standing bob on terrain and on foundations
            // alike. A planted player is now measured against a CENTIMETRE band on both
            // halves, so standing still is a fixed point instead of a loop. A real overlap
            // (terrain streamed in under the feet, a restored body inside a block) and a
            // real drop (a ledge under the feet) are both still recovered at full speed.
            bool planted = false;
            if (inWater)
            {
                // A run is a run on a wall, not through water: the swim branch owns the body.
                _wallRunning = false;
                float surfY = waterState.WaterSurfaceY;
                // Use the real local voxel-liquid depth. A mined or player-filled pool can be
                // above/below the global sea shell, so sea-radius math alone would trap swimmers.
                float depth = GravityProvider.IsRadial
                    ? waterState.WaterDepth * 1.8f
                    : (surfY - transform.position.y);

                // ── Build 3D swim direction using camera look ────────────────
                Vector3 camFwd = cameraPivot != null
                    ? cameraPivot.forward
                    : transform.forward;
                Vector3 camRight = cameraPivot != null
                    ? cameraPivot.right
                    : transform.right;

                Vector3 radialUp = GravityProvider.IsRadial ? UpVec : Vector3.up;
                bool wantsUp = jumpHeld;
                bool wantsDown = crouchHeld;
                Vector3 swimDir = (camFwd * wish.y + camRight * wish.x);
                if (wantsUp)   swimDir += radialUp;
                if (wantsDown) swimDir -= radialUp;

                bool hasSwimInput = swimDir.sqrMagnitude > 0.001f;
                if (hasSwimInput) swimDir.Normalize();

                // ── Swim speed (slower than walking, doubled while sprinting) ─
                float swimSpeed = walkSpeed * 0.65f * waterState.SwimSpeedScale; // per-liquid drag (9.16.0 Part 3)
                if (sprintHeld) swimSpeed *= 1.4f;
                Vector3 wishVel = swimDir * swimSpeed;
                if (!hasSwimInput) wishVel = -radialUp * 0.85f;

                // Smoothly accelerate toward the wish velocity in all 3 axes.
                _velocity = Vector3.Lerp(_velocity, wishVel, 1f - Mathf.Exp(-6f * dt));

                // Natural buoyancy: if the player gives horizontal input but no
                // vertical input, add a small sinking bias instead of hovering frozen.
                if (hasSwimInput && !wantsUp && !wantsDown)
                    _velocity -= radialUp * (0.35f * dt);

                // Per-liquid buoyancy bias: oils sink, light fuel floats (9.16.0 Part 3).
                _velocity -= radialUp * (waterState.BuoyancyBias * dt);

                // Hard caps along vertical/radial axis so swimming is always controllable
                float vertSpd = Vector3.Dot(_velocity, radialUp);
                if (vertSpd < -3.8f) _velocity += radialUp * (-3.8f - vertSpd);
                if (vertSpd >  3.2f) _velocity += radialUp * ( 3.2f - vertSpd);

                // Jump-out: when the player presses Jump and is at/near the
                // surface AND moving up, give a small boost so they pop out.
                if (jumpPressed && depth < 0.5f && vertSpd > 0)
                {
                    _velocity -= radialUp * vertSpd;
                    _velocity += radialUp * Mathf.Sqrt(-2f * gravity * 0.55f);
                }
            }
            else
            {
                // 17.26.1-dev - THE STANDING BOB.
                //
                // A planted player used to be a two-force fight. The ground stick pushed
                // the capsule 2 m/s into the surface EVERY frame, while the footing solve
                // lifted it back to its clearance; gravity slipped in on any frame the
                // stick's velocity test missed (the stick only re-arms while the radial
                // speed is negative, so a frame spent above zero sends the feet down a few
                // millimetres again). The result was a per-frame up/down cycle - the fast
                // bob the player saw both on natural ground and on placed foundations,
                // because both are just "a surface underfoot".
                //
                // Neither force has any work to do when nobody is asking to move: contact
                // is already established and the footing solve owns the clearance. So with
                // no movement input, and nothing else driving the body (magnetic boots own
                // their own attachment), the radial velocity is simply held at zero and the
                // capsule stands perfectly still. Walking, jumping, water and the boots are
                // all untouched.
                bool noIntentToMove = wishDir.sqrMagnitude < 0.001f
                    && !groundJumpFired
                    && !_variableJumpActive
                    && VerticalSpeed(up) <= 0.05f
                    && (_boots == null || !_boots.Engaged);
                planted = _grounded && noIntentToMove;
                // 17.27.7-dev: HOLD PLANTED ACROSS A GROUND BLIP. The ground probe under a
                // standing player can miss for a single frame - a seam between chunk meshes,
                // the lip of a placed block, the apex of a terrain cone - and while the planted
                // treatment is off, gravity and the stick are back, so the footing solve lifts
                // the body straight after and the eye rides the pair. That is the bob that
                // survived the previous two rounds: not a solver that never settles, but a
                // verdict that flickers. A player who is asking for nothing, is not rising, and
                // was planted a moment ago stays planted across the blip.
                //
                // The test is GROUND, not time: the next half metre under the feet must still
                // be walkable. A blip is a probe that missed a surface a hand's width below;
                // stepping off a ledge is a surface that is not there at all, so falling keeps
                // working exactly as it did - a time grace alone would have floated a player
                // for a fifth of a second off every cliff.
                if (!planted && noIntentToMove && _planted
                    && VerticalSpeed(up) <= 0.05f
                    && WalkableGroundWithin(up, PlantedGroundBlipReach))
                    planted = true;
                _planted = planted;

                // -- wallrun (17.29.0-dev) --
                // Asked here, next to the other vertical verdicts: a run owns the body's
                // DESCENT and nothing else, so the horizontal half of the step above stays
                // exactly as it was (air steering already preserves and steers momentum).
                UpdateWallRun(up, wishDir);

                if (planted)
                {
                    _velocity = Vector3.ProjectOnPlane(_velocity, up);
                }
                // Radial gravity: apply along `up`; small downward stick when grounded.
                else if (_grounded && VerticalSpeed(up) < 0f)
                {
                    _velocity = Vector3.ProjectOnPlane(_velocity, up) + up * (-2f);
                }
                // 17.29.0-dev - A WALLRUN REPLACES GRAVITY WITH A SINK, and only that. The
                // clamp is one-sided by construction: it is reached only while the body is
                // DESCENDING, so a jump or a wall jump above the sink rate falls through to the
                // gravity branch below and is never touched. A run can therefore slow a fall
                // and can never add height - the two-rung wall jump stays the only way up.
                else if (_wallRunning && VerticalSpeed(up) <= 0f)
                {
                    float sink = Mathf.Max(0f, wallRunDescent);
                    float vertical = VerticalSpeed(up);
                    if (vertical < -sink)
                        _velocity += up * (Mathf.MoveTowards(vertical, -sink, WallRunDescentEase * dt) - vertical);
                }
                else
                {
                    Vector3 gravityThisFrame = GravVec;
                    if (_variableJumpActive && VerticalSpeed(up) > 0f)
                    {
                        float heldGravity = Mathf.Max(1f, jumpHoldGravityMultiplier);
                        float releasedGravity = Mathf.Max(heldGravity, jumpReleaseGravityMultiplier);
                        gravityThisFrame *= jumpHeld ? heldGravity : releasedGravity;
                    }
                    _velocity += gravityThisFrame * dt;
                }
            }

            // Probe slightly ahead before the horizontal move. This gives the
            // CharacterController a controlled lift onto natural mountain terrain
            // instead of allowing its downward stick velocity to push into a slope.
            if (!inWater && _grounded && VerticalSpeed(up) <= 0.05f && wishDir.sqrMagnitude > 0.001f)
                AssistTerrainAscent(up, wishDir, Mathf.Max(0.04f, horiz.magnitude * dt));

            // ── Re-entry / terrain-clip safety ──────────────────────────
            // Cap the INWARD radial speed near the active body. Without this, a player
            // restored from a bad save (or clipped through the terrain) accelerates to
            // hundreds of m/s toward the core and tunnels straight through the planet.
            // 24 m/s sits BELOW the lethal fall threshold (28 m/s), so even a worst-case
            // restored fall is survivable instead of being an instant death loop.
            var activeBody = GravityProvider.ActiveBody;
            if (activeBody != null)
            {
                Vector3 toCore = activeBody.transform.position - transform.position;
                float dist = toCore.magnitude;
                if (dist > 1f && dist < activeBody.SurfaceRadius * 2.5f)
                {
                    Vector3 radialIn = toCore / dist;
                    float inwardSpeed = Vector3.Dot(_velocity, radialIn);
                    const float maxFallSpeed = 24f;
                    if (inwardSpeed > maxFallSpeed)
                        _velocity -= radialIn * (inwardSpeed - maxFallSpeed);
                }
            }

            // -- carry --
            // Before the player moves themselves, move them with whatever they are
            // standing on. Doing it in this order keeps the two independent: the deck
            // contributes its motion, the player contributes theirs, and neither is
            // measured through the other.
            // 14.64.0 — ONE carry system at a time: when the magnetic boots are
            // engaged (zero-g hull walking) THEY own the deck carry. Running this
            // legacy carry as well moved the player twice per frame — the jitter
            // while standing on grids.
            if (_boots == null || !_boots.Engaged)
                ApplyDeckCarry(up);

            // -- move --
            // 14.24.1: the old "small radial anti-stick lift" added a FLAT 1.5 cm
            // along up every grounded frame on a sphere. That is a per-FRAME
            // nudge, not a per-second one - 0.9 m/s at 60 fps - and the footing
            // recovery below could only ever push UP, so nothing gave it back.
            // Standing still, the player slowly climbed off the planet until the
            // ground check lost the surface. Anti-stick is now the job of the
            // footing recovery, which solves to an absolute clearance in BOTH
            // directions and therefore has a fixed point instead of a drift.
            // 17.26.0-dev - a planted player stays planted. The move is measured so
            // any sideways creep the CharacterController invents on its own (surface
            // slide under the standing stick) is given straight back; only a still
            // player is touched, and never while a deck or the boots are carrying him.
            Vector3 beforeWalkMove = transform.position;
            Vector3 intendedHoriz = Vector3.ProjectOnPlane(_velocity, up);
            _cc.Move(_velocity * dt);
            // What did the controller actually run into this frame? Only a resolved side
            // collision counts as touching a wall (see UpdateWallContact).
            _lastMoveFlags = _cc.collisionFlags;
            UpdateWallContact(up);
            if (!inWater)
                SuppressStandingSlide(up, beforeWalkMove, intendedHoriz, wish, dt);

            if (!inWater)
                RecoverTerrainFooting(up, planted);

            // Re-anchor LAST, once the final position for this frame is settled, so
            // next frame's carry is measured from where the player actually ended up.
            if (_boots == null || !_boots.Engaged)
                UpdateDeckAnchor(up, inWater);
            else
                _hasCarryAnchor = false;   // boots own the anchor this frame
        }

        // ============================================================
        //     ADVANCED TRAVERSAL — MANTLE & WALL JUMP (17.28.0-dev)
        // ============================================================
        //
        // Two moves that turn a blocked route into a route. Both are deliberately narrow, and
        // both are built out of questions the rest of this controller already asks:
        //
        //   * A WALL IS THE EXACT COMPLEMENT OF WALKABLE GROUND. Every ground probe in this
        //     file accepts a surface only when its normal sits inside the walkable cone
        //     (IsWalkableGroundCollider, dot > 0.45). A traversal surface is the same test
        //     read the other way round, so a slope the player can stand on is never mistaken
        //     for a wall, and a wall is never mistaken for ground.
        //   * A MANTLE ENDS WHERE THE PLAYER COULD HAVE STOOD. The landing is the same
        //     walkable-ground question the ground check asks (TryGetWalkableGround) plus a
        //     capsule test at the pose he will arrive in. Anywhere he cannot stand is
        //     somewhere he cannot mantle to.
        //   * THE LADDER INTO THE AIR DOES NOT CHANGE. A standing jump is still the strongest
        //     launch, a pull-up is slower than a jump, and the wall-jump budget refills only
        //     on landing. Nothing here adds speed to walking, sliding, water or the jetpack.
        //
        // The ledge fix of 17.27.9-dev is what makes this stand on solid ground: the footing
        // solve already trusts the RIM of a capsule, so a player left at the edge of a
        // mantle's landing is planted there instead of slid back off it.

        /// <summary>Seconds a completed pull-up waits before the next one may start.</summary>
        private const float MantleCooldown = 0.35f;
        /// <summary>How far above the wanted ledge the landing probe starts, in metres.</summary>
        private const float MantleLedgeProbeRise = 0.25f;
        /// <summary>Fastest descent a pull-up will grab at, in m/s. Kept BELOW
        /// fallDamageStartSpeed (16 m/s) on purpose: a mantle must never be a way to cancel a
        /// hard landing.</summary>
        private const float MantleMaxDescentSpeed = 12f;
        /// <summary>How long a wall touch stays valid for a wall jump, in seconds.</summary>
        private const float WallContactWindow = 0.25f;
        /// <summary>Shortest gap between two wall jumps, in seconds.</summary>
        private const float WallJumpCooldown = 0.18f;
        /// <summary>The normal cone that separates a wall from ground: the complement of the
        /// walkable cone every ground probe accepts.</summary>
        private const float WallSteepDot = 0.45f;
        /// <summary>How much of the input has to point ALONG the wall for a wallrun. 0.2 is
        /// about 78 degrees off the wall's surface - the body is travelling along it, not
        /// throwing itself at it (that is the wall jump's job).</summary>
        private const float WallRunSteerMin = 0.2f;
        /// <summary>Share of `wallRunMinSpeed` a live run may fall to before it ends: start
        /// strict, release loose, so a run at the edge of its own threshold cannot flicker.</summary>
        private const float WallRunReleaseFraction = 0.8f;
        /// <summary>How fast a run eases its descent into `wallRunDescent`, in m/s^2. About half
        /// of gravity, so the fall slows into the run instead of snapping out of it.</summary>
        private const float WallRunDescentEase = 12f;

        /// <summary>
        /// Walking into a ledge: is there a wall to touch, and a walkable top just above the
        /// feet that the body actually fits on? Everything a pull-up needs is decided HERE, so
        /// a commit is never half-possible - if this returns false the body is untouched.
        /// Two inset distances are tried, so a thin ledge in front of a taller wall still
        /// gives a perch on its edge instead of being refused outright.
        /// </summary>
        private bool TryStartMantle(Vector3 up, Vector3 wishDir)
        {
            if (!mantleEnabled || _cc == null) return false;
            if (Time.time - _lastMantleAt < MantleCooldown) return false;
            // Only a body the controller has actually been STOPPED by counts as "walked into
            // a ledge": the flag comes from the move of the frame before, so walking on open
            // ground costs one comparison and never a ray.
            if ((_lastMoveFlags & UnityEngine.CollisionFlags.Sides) == 0) return false;
            // Walking INTO something, not idling beside it: no input, no pull-up.
            if (wishDir.sqrMagnitude < 0.01f) return false;
            // Rising: a jump already reaches higher than a mantle can, so let the jump finish
            // instead of stealing its frame.
            if (VerticalSpeed(up) > 0.5f) return false;
            if (VerticalSpeed(up) < -MantleMaxDescentSpeed) return false;
            // The boots own the body on a hull, and a magnetic grip is not a ledge.
            if (_boots != null && _boots.Engaged) return false;

            float maxHeight = Mathf.Max(0.35f, mantleMaxHeight);
            float minHeight = Mathf.Clamp(mantleMinHeight, 0.05f, maxHeight - 0.05f);
            Vector3 dir = wishDir.normalized;
            if (!FindTraversalWall(up, dir, out RaycastHit wall)) return false;

            float inset = Mathf.Clamp(_cc.radius * 0.9f, 0.22f, 0.60f);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                // The column to land in: the face the body is against, pushed past it by the
                // inset. `dir` is horizontal, so the dot below is the horizontal distance to
                // the face - the wall hit's own height never enters the maths, and the probe
                // band is therefore measured from the FEET like every other ground probe.
                float faceDistance = Vector3.Dot(wall.point - transform.position, dir);
                Vector3 column = transform.position + dir * (faceDistance + inset);
                if (TryGetWalkableGround(
                        column, up, maxHeight + MantleLedgeProbeRise, maxHeight + 0.15f, out RaycastHit ledge))
                {
                    float ledgeHeight = Vector3.Dot(ledge.point - transform.position, up);
                    if (ledgeHeight >= minHeight && ledgeHeight <= maxHeight)
                    {
                        Vector3 target = ledge.point + up * Mathf.Clamp(terrainFootClearance, 0.01f, 0.20f);
                        if (MantleTargetClear(up, target))
                        {
                            BeginMantle(up, dir, target);
                            return true;
                        }
                    }
                }
                inset *= 0.5f;   // perch on the very edge rather than refuse the ledge
            }
            return false;
        }

        /// <summary>Commits the pull-up. From here the arc owns the body until it lands.</summary>
        private void BeginMantle(Vector3 up, Vector3 dir, Vector3 target)
        {
            _mantling = true;
            _mantleStartPos = transform.position;
            _mantleForwardDir = dir;
            _mantleForwardDelta = Vector3.Dot(target - _mantleStartPos, dir);
            _mantleUpDelta = Vector3.Dot(target - _mantleStartPos, up);
            _mantleElapsed = 0f;
            _mantleDuration = Mathf.Clamp(mantleDuration, 0.10f, 1.20f);

            // A pull-up ends a slide, a wallrun and the buffered jump: the body is busy.
            _sliding = false;
            _wallRunning = false;
            _variableJumpActive = false;
            _jumpBufferTimer = 0f;
            _wallContactAt = -999f;

            // Enter the arc at the pace the player arrived with, so a running mantle walks
            // straight off the ledge instead of stalling on top of it.
            float carry = Mathf.Clamp(
                Vector3.ProjectOnPlane(_velocity, up).magnitude, 1.5f, Mathf.Max(1.5f, walkSpeed * 2.5f));
            _velocity = dir * carry;
        }

        /// <summary>
        /// Advances a committed pull-up and hands the body back when it is over. The arc rises
        /// first and moves in second, so a mantle reads as a climb rather than a teleport, and
        /// the eye is compensated for the height actually travelled exactly as a step is.
        /// </summary>
        private void UpdateMantle(Vector3 up, float dt)
        {
            if (_cc == null) { _mantling = false; return; }

            _mantleElapsed += dt;
            float t = Mathf.Clamp01(_mantleElapsed / Mathf.Max(0.10f, _mantleDuration));
            float rise = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t * 1.35f));
            float step = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.30f) / 0.70f));
            Vector3 wanted = _mantleStartPos
                + up * (_mantleUpDelta * rise)
                + _mantleForwardDir * (_mantleForwardDelta * step);

            Vector3 before = transform.position;
            _cc.Move(wanted - transform.position);
            float climbed = Vector3.Dot(transform.position - before, up);
            if (climbed > CameraStepCompensationMinimum)
                _cameraStepOffset = Mathf.Clamp(_cameraStepOffset - climbed, -0.35f, 0.35f);

            if (t < 1f) return;

            _mantling = false;
            _lastMantleAt = Time.time;
            _lastMoveFlags = UnityEngine.CollisionFlags.None;
            _wallContactAt = -999f;
            _wallJumpsUsed = 0;
            _jumpBufferTimer = 0f;
            _variableJumpActive = false;

            // Land ON the ledge: the same absolute footing solve every other move ends with
            // puts the feet at the clearance they stand at, so the walk step takes over from a
            // body that is already standing rather than from one hovering over its landing.
            RecoverTerrainFooting(up, true);
            _grounded = true;
            _wasGrounded = true;
            _lastGroundedTime = Time.time;
            _lastAirDownSpeed = 0f;   // the pull-up ate the last of the descent
        }

        /// <summary>
        /// Is the landing pose free? A ledge can be walkable at the surface and still
        /// unstandable - a one-block step against a three-block wall is a walkable top with a
        /// wall through the space above it. The capsule is tested where it will END UP, at the
        /// radius and height the body will arrive with, so a pull-up is never committed into a
        /// block and the scripted move never has to fight one.
        /// </summary>
        private bool MantleTargetClear(Vector3 up, Vector3 target)
        {
            // The body the overlap is modelled on is the REAL one, lifted just off the
            // surface and with only its sweep radius slimmed, so a capsule lying flush against
            // the wall it just climbed can neither refuse its own landing nor be refused by
            // the ground it is landing on.
            float bodyRadius = Mathf.Max(0.12f, _cc.radius);
            float radius = Mathf.Max(0.12f, bodyRadius * 0.95f);
            float height = Mathf.Max(0.50f, _cc.height);
            float lift = 0.05f;   // five centimetres off the surface: mesh noise cannot refuse a real landing
            Vector3 bottom = target + up * (bodyRadius + lift);
            Vector3 top = target + up * Mathf.Max(bodyRadius + lift, height - bodyRadius - lift);
            int count = Physics.OverlapCapsuleNonAlloc(
                bottom, top, radius, _traversalOverlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var collider = _traversalOverlaps[i];
                if (collider == null) continue;
                if (collider.transform == transform || collider.transform.IsChildOf(transform)
                    || transform.IsChildOf(collider.transform)) continue;
                if (IsLiquidSurfaceCollider(collider)) continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// A reach of `radius + mantleProbeDistance` in front of the body at two heights (shin
        /// and chest), asking for the NEAREST surface that is too steep to stand on. Two heights
        /// because a ledge worth climbing usually sits below the chest ray; nearest because that
        /// is the surface the body is actually against. Ground - and anything liquid - is not a
        /// wall.
        /// </summary>
        private bool FindTraversalWall(Vector3 up, Vector3 dir, out RaycastHit wall)
        {
            wall = default;
            if (_cc == null) return false;
            if (dir.sqrMagnitude < 0.0001f) return false;
            dir = dir.normalized;

            float reach = _cc.radius + Mathf.Max(0.05f, mantleProbeDistance);
            float shinHeight = Mathf.Clamp(_cc.height * 0.30f, 0.35f, 0.80f);
            float chestHeight = Mathf.Clamp(_cc.height * 0.62f, shinHeight + 0.05f, 1.60f);
            float best = float.PositiveInfinity;

            for (int pass = 0; pass < 2; pass++)
            {
                Vector3 origin = transform.position + up * (pass == 0 ? shinHeight : chestHeight);
                int count = Physics.RaycastNonAlloc(
                    origin, dir, _terrainProbeHits, reach, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    var hit = _terrainProbeHits[i];
                    if (hit.collider == null) continue;
                    if (hit.collider.transform == transform || hit.collider.transform.IsChildOf(transform)
                        || transform.IsChildOf(hit.collider.transform)) continue;
                    if (IsLiquidSurfaceCollider(hit.collider)) continue;
                    if (Vector3.Dot(hit.normal, up) > WallSteepDot) continue;
                    if (hit.distance >= best) continue;
                    best = hit.distance;
                    wall = hit;
                }
            }
            return best < float.PositiveInfinity;
        }

        /// <summary>
        /// Records the wall this body has just been stopped by, for the wall jump. It runs
        /// AFTER the CharacterController has resolved the frame's move, so "touching" means
        /// the controller actually collided with a side - not that something happens to be in
        /// front of the player - and the probe is then only used to name that surface.
        /// </summary>
        private void UpdateWallContact(Vector3 up)
        {
            if (!wallJumpEnabled || _cc == null) return;
            if ((_lastMoveFlags & UnityEngine.CollisionFlags.Sides) == 0) return;

            Vector3 dir = Vector3.ProjectOnPlane(_velocity, up);
            if (dir.sqrMagnitude < 0.01f) dir = Vector3.ProjectOnPlane(transform.forward, up);
            if (dir.sqrMagnitude < 0.0001f) return;
            if (!FindTraversalWall(up, dir.normalized, out RaycastHit wall)) return;

            _wallNormal = wall.normal;
            _wallContactAt = Time.time;
        }

        /// <summary>
        /// A wall jump, if this frame is a fresh press while a wall is still in reach. The push
        /// is away from the wall PLUS whatever pace the body already had ALONG it, so the move
        /// redirects momentum instead of deleting it; the part of the old velocity that went
        /// into the wall is dropped, because the wall had already stopped it.
        /// </summary>
        private bool TryWallJump(Vector3 up)
        {
            if (!wallJumpEnabled || _cc == null) return false;
            if (_grounded) return false;                                            // that is a ground jump
            if (_wallJumpsUsed >= Mathf.Max(1, maxWallJumps)) return false;          // out of rungs
            if (Time.time - _wallContactAt > WallContactWindow) return false;        // not touching
            if (Time.time - _lastWallJumpAt < WallJumpCooldown) return false;
            if (_boots != null && _boots.Engaged) return false;                      // the hull is not a wall

            Vector3 away = Vector3.ProjectOnPlane(_wallNormal, up);
            if (away.sqrMagnitude < 0.0001f) return false;
            away.Normalize();

            Vector3 horiz = Vector3.ProjectOnPlane(_velocity, up);
            float intoWall = Vector3.Dot(horiz, -away);
            if (intoWall > 0f) horiz += away * intoWall;

            float launchGravity = GravVec.magnitude * Mathf.Max(1f, jumpHoldGravityMultiplier);
            _velocity = horiz
                + away * Mathf.Max(1f, wallJumpPushSpeed)
                + up * Mathf.Sqrt(2f * launchGravity * Mathf.Max(0.10f, wallJumpHeight));

            _wallJumpsUsed++;
            _lastWallJumpAt = Time.time;
            _wallContactAt = -999f;      // one push per touch: the next one needs a new wall
            _wallRunning = false;        // the push leaves the wall; a new run needs a new touch
            _jumpBufferTimer = 0f;
            _lastGroundedTime = -999f;   // no coyote left - this WAS the airborne move
            _variableJumpActive = true;
            _sliding = false;
            _crouched = false;
            return true;
        }

        /// <summary>
        /// THE WALLRUN, end to end. A body that was stopped by a wall, is steering ALONG it, and
        /// arrives with real momentum runs along it instead of bouncing off it: it keeps its
        /// speed, and the gravity branch above lets it sink at `wallRunDescent` rather than at
        /// gravity. Every question it asks is one the wall jump already asks - the same recorded
        /// side collision, the same steep-surface rule, and the same measurement of what the body
        /// is doing ALONG the wall rather than INTO it - so the two moves can never disagree
        /// about where a wall is, and the pair reads as one system rather than two.
        ///
        /// A run ends for exactly four reasons: the wall is gone, the input stops, the speed
        /// drops, or the ground comes back. It has no timer on purpose - it is a way to CROSS
        /// something, not a resource to spend, and the only thing it can do to the player's
        /// height is slow a descent.
        /// </summary>
        private void UpdateWallRun(Vector3 up, Vector3 wishDir)
        {
            Vector3 normal = Vector3.ProjectOnPlane(_wallNormal, up);
            Vector3 tangent = Vector3.zero;
            float alongSpeed = 0f;
            bool steeringAlong = false;
            if (normal.sqrMagnitude > 0.0001f)
            {
                normal.Normalize();
                Vector3 horiz = Vector3.ProjectOnPlane(_velocity, up);
                // The run is what the wall did NOT stop: the part of the frame's motion that
                // already lies in the wall's own plane.
                tangent = horiz - normal * Vector3.Dot(horiz, normal);
                alongSpeed = tangent.magnitude;
                if (alongSpeed > 0.001f)
                {
                    tangent /= alongSpeed;
                    steeringAlong = wishDir.sqrMagnitude > 0.01f
                        && Vector3.Dot(wishDir, tangent) >= WallRunSteerMin;
                }
            }

            // Off the ground, off the hull, and somewhere gravity exists: a run is a slower way
            // DOWN, so weightlessness has nothing for it to slow and the boots own a hull.
            bool allowed = !_grounded && !_mantling
                && (_boots == null || !_boots.Engaged)
                && GravVec.magnitude >= 0.5f;

            if (!_wallRunning)
            {
                if (!wallRunEnabled || !allowed) return;
                // Start on the CONTACT, not on a probe: the controller has to have been stopped
                // by this surface. Running itself may then continue on the probe alone, below.
                if (Time.time - _wallContactAt > WallContactWindow) return;
                if (!steeringAlong || alongSpeed < Mathf.Max(0.5f, wallRunMinSpeed)) return;
                _wallRunning = true;
                return;
            }

            // A body moving EXACTLY parallel to a wall stops reporting a side collision, and a
            // run that ended by itself after a quarter of a second of clean running would be a
            // bug wearing a rule's clothes. So a live run asks the probe as well, and ends when
            // the wall is measurably gone rather than when the controller stops pushing.
            bool wallBeside = Time.time - _wallContactAt <= WallContactWindow;
            if (!wallBeside && normal.sqrMagnitude > 0.0001f
                && FindTraversalWall(up, -normal, out RaycastHit beside))
            {
                // The same probe keeps the TOUCH alive, so the wall jump stays available to a
                // runner: run a wall, then push off it at the corner without letting go.
                wallBeside = true;
                _wallNormal = beside.normal;
                _wallContactAt = Time.time;
            }

            float release = Mathf.Max(0.5f, wallRunMinSpeed) * WallRunReleaseFraction;
            if (!allowed || !wallBeside || !steeringAlong || alongSpeed < release)
                _wallRunning = false;
        }

        // ── standing-slide guard (17.26.0-dev) ──────────────────────────

        /// <summary>Horizontal speed below which a player with no input counts as
        /// STANDING for the slide guard. Above it the player is moving on purpose and
        /// the guard stays out of the way.</summary>
        private const float PlantedSlideMaxSpeed = 0.35f;
        /// <summary>Slide smaller than this (per frame) is measurement noise, not creep.</summary>
        private const float PlantedSlideEpsilon = 0.0002f;
        /// <summary>Most horizontal correction returned in one frame (metres), so the
        /// guard can never fight a legitimate push, knock or moving deck.</summary>
        private const float PlantedSlideMaxCorrection = 0.03f;

        /// <summary>
        /// Cancels the sideways creep that a CharacterController adds to a STILL player.
        ///
        /// The grounded stick pushes the capsule 2 m/s along the local up every frame, and
        /// Move() responds to that by sliding the capsule along whatever surface it is on.
        /// On voxel terrain - a stair-step of slightly tilted cells - that slide is sideways
        /// motion the player never asked for, produced as POSITION rather than velocity, so
        /// friction has nothing to remove and the player drifts across the ground on their
        /// own ("floats sideways on land").
        ///
        /// The guard measures the horizontal displacement of this frame's Move, subtracts
        /// the displacement the player's own velocity intended, and hands the remainder
        /// back. It only ever runs for a grounded player with no movement input, no slide,
        /// no deck carry and no engaged magnetic boots, so walking, knockback, ice, slopes
        /// and moving hulls are all untouched.
        /// </summary>
        private void SuppressStandingSlide(Vector3 up, Vector3 beforeMove, Vector3 intendedHoriz,
            Vector2 wish, float dt)
        {
            if (!_grounded || _sliding || _crouched) return;
            if (IsMounted || inspectorFlyToggle) return;
            if (_hasCarryAnchor) return;                       // a moving deck owns this move
            if (_boots != null && _boots.Engaged) return;      // ...and so do the boots
            if (wish.sqrMagnitude > 0.0001f) return;           // the player is walking
            if (intendedHoriz.sqrMagnitude > PlantedSlideMaxSpeed * PlantedSlideMaxSpeed) return;
            if (up.sqrMagnitude < 0.0001f) return;
            up = up.normalized;

            Vector3 actual = transform.position - beforeMove;
            Vector3 intended = intendedHoriz * dt;
            Vector3 slide = actual - intended;

            // 17.27.9-dev - AND THE DESCENT. On ordinary ground the sideways half is the whole
            // story, which is why this guard only ever projected the displacement onto the
            // ground plane. At a LEDGE the capsule rests on its rim, and the contact there is
            // diagonal: part of what a downward push resolves into is straight DOWN, so the
            // player creeps off the lip a few millimetres a frame - slow, silent, and exactly
            // "standing on a little ledge and sliding down". A planted player is a fixed point,
            // so for a planted body the downward half of the unintended displacement is handed
            // back as well. Only the descent: a rise is a jump, a lift or a launch and is never
            // the still-player artifact this guard exists for.
            if (_planted)
            {
                float alongUp = Vector3.Dot(slide, up);
                if (alongUp < 0f) slide -= up * alongUp;
            }
            else
            {
                slide = Vector3.ProjectOnPlane(slide, up);
            }
            if (slide.sqrMagnitude < PlantedSlideEpsilon * PlantedSlideEpsilon) return;
            // Cap the correction per frame: what this removes is creep measured in
            // centimetres per second, so the cap is never reached in normal play -
            // it exists so nothing else can ever be swallowed by this guard.
            float maxStep = PlantedSlideMaxCorrection * (dt > 0f ? dt * 60f : 1f);
            _cc.Move(-Vector3.ClampMagnitude(slide, Mathf.Max(0.001f, maxStep)));
        }

        // ── moving decks ────────────────────────────────────────────────

        /// <summary>Put the player back where they stood in the deck's own frame.</summary>
        private void ApplyDeckCarry(Vector3 up)
        {
            if (!_hasCarryAnchor) return;
            if (_carryGrid == null) { _hasCarryAnchor = false; return; }

            var deck = _carryGrid.transform;
            Vector3 delta = deck.TransformPoint(_carryLocalPosition) - transform.position;

            float step = delta.magnitude;
            if (step > MaxCarryStep)
            {
                // The hull jumped. Dragging the player across a warp would be worse
                // than letting them go; the deck will pick them up again next frame.
                _hasCarryAnchor = false;
                return;
            }
            if (step > 0.0001f) _cc.Move(delta);

            // Carry the heading too. Only the component of the hull's turn about the
            // player's own up is applied - a ship pitching should not tip the camera.
            float turn = YawDeltaAbout(_carryGridRotation, deck.rotation, up);
            if (Mathf.Abs(turn) > 0.0001f)
            {
                _yaw += turn;
                transform.rotation = Quaternion.FromToRotation(Vector3.up, UpVec)
                                     * Quaternion.Euler(0, _yaw, 0);
            }
        }

        /// <summary>Work out which deck is underfoot now and record the player's pose in
        /// its frame. Clearing the anchor when there is no deck is what stops a player
        /// who has stepped off from being yanked back by a ship that has left.</summary>
        private void UpdateDeckAnchor(Vector3 up, bool inWater)
        {
            if (inWater || !_grounded || _variableJumpActive || VerticalSpeed(up) > 0.05f)
            {
                _carryGrid = null;
                _hasCarryAnchor = false;
                return;
            }
            _carryGrid = FindDeckBelow(up);
            if (_carryGrid == null)
            {
                _hasCarryAnchor = false;
                return;
            }

            var deck = _carryGrid.transform;
            _carryLocalPosition = deck.InverseTransformPoint(transform.position);
            _carryGridRotation = deck.rotation;
            _hasCarryAnchor = true;
        }

        private VoxelEngine.GridSystem.GridEntity FindDeckBelow(Vector3 up)
        {
            if (_cc == null || up.sqrMagnitude < 0.0001f) return null;
            up.Normalize();

            // Start just above the feet so the capsule's own collider is behind the ray.
            Vector3 origin = transform.position + up * 0.12f;
            float distance = 0.12f + CarryProbeDepth;
            int count = Physics.RaycastNonAlloc(origin, -up, _carryProbeHits, distance, ~0,
                QueryTriggerInteraction.Ignore);

            VoxelEngine.GridSystem.GridEntity best = null;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = _carryProbeHits[i];
                var collider = hit.collider;
                if (collider == null || hit.distance >= bestDistance) continue;
                if (collider.transform == transform || collider.transform.IsChildOf(transform)) continue;

                var grid = collider.GetComponentInParent<VoxelEngine.GridSystem.GridEntity>();
                if (grid == null) continue;

                bestDistance = hit.distance;
                best = grid;
            }
            return best;
        }

        /// <summary>The rotation from a to b, reduced to a signed angle about one axis.</summary>
        private static float YawDeltaAbout(Quaternion a, Quaternion b, Vector3 axis)
        {
            if (axis.sqrMagnitude < 0.0001f) return 0f;
            axis.Normalize();

            // Compare a reference direction carried through both rotations, flattened
            // onto the plane the player actually turns in. Reading Euler angles off a
            // delta quaternion is unreliable near the poles; this is not.
            Vector3 from = Vector3.ProjectOnPlane(a * Vector3.forward, axis);
            Vector3 to = Vector3.ProjectOnPlane(b * Vector3.forward, axis);
            if (from.sqrMagnitude < 0.0001f || to.sqrMagnitude < 0.0001f)
            {
                from = Vector3.ProjectOnPlane(a * Vector3.up, axis);
                to = Vector3.ProjectOnPlane(b * Vector3.up, axis);
                if (from.sqrMagnitude < 0.0001f || to.sqrMagnitude < 0.0001f) return 0f;
            }
            return Vector3.SignedAngle(from, to, axis);
        }

        private void ApplyFallDamage(float impactDownSpeed)
        {
            // Spawn grace: physics settle / chunk-streaming timing at spawn (or respawn)
            // must never insta-kill the player with a bogus impact. 2.5 s of immunity.
            if (Time.time < _spawnGraceUntil) return;
            if (impactDownSpeed <= fallDamageStartSpeed) return;
            var waterState = GetComponent<PlayerWaterState>();
            if (waterState != null && waterState.IsSwimming) return;
            var stats = PlayerStats.Instance != null ? PlayerStats.Instance : GetComponent<PlayerStats>();
            if (stats == null) return;

            float span = Mathf.Max(0.1f, fallDamageLethalSpeed - fallDamageStartSpeed);
            float severity = Mathf.Clamp01((impactDownSpeed - fallDamageStartSpeed) / span);
            float damage = Mathf.Pow(severity, Mathf.Max(0.1f, fallDamageExponent)) * stats.MaxHealth;
            if (damage <= 0.1f) return;

            var equipment = GetComponent<PlayerEquipment>();
            if (equipment != null) damage *= equipment.FallDamageMultiplier;

            stats.TakeDamage(damage);
            VoxelEngine.UI.BuildFeedbackHud.Show(
                "Hard Landing",
                $"-{damage:0} HP · impact {impactDownSpeed:0.0} m/s",
                null,
                new Color(0.95f, 0.25f, 0.18f));
        }

        private void UpdateCrouchSlide(bool slidePressed, bool slideHeld, bool crouchHeld,
            bool sprintHeld, Vector3 up, float dt)
        {
            Vector3 horiz = Vector3.ProjectOnPlane(_velocity, up);
            bool canStartSlide = slidePressed && slideHeld && !_sliding && sprintHeld && _grounded
                && horiz.magnitude >= Mathf.Max(0f, slideMinSpeed);
            if (canStartSlide)
            {
                _sliding = true;
                Vector3 direction = horiz.normalized;
                float boost = Mathf.Min(
                    Mathf.Max(0f, slideBoost),
                    Mathf.Max(0f, slideSpeedCap - horiz.magnitude));
                horiz += direction * boost;
                _velocity = horiz + Vector3.Project(_velocity, up);
            }

            // Crouch and Slide are independent: C changes the stance, while the
            // held Slide action only crouches as a consequence of an active slide.
            _crouched = crouchHeld || _sliding;
            float targetH = _crouched ? crouchHeight : standHeight;
            _cc.height = Mathf.MoveTowards(_cc.height, targetH, 9f * dt);
            _cc.center = new Vector3(0, _cc.height * 0.5f, 0);
        }

        /// <summary>Adds velocity only along the requested tangent direction. Existing
        /// sideways or faster momentum is retained for deliberate air-strafe chaining.</summary>
        private static Vector3 AccelerateAlongWish(Vector3 velocity, Vector3 wishDirection,
            float wishSpeed, float acceleration, float dt)
        {
            if (wishDirection.sqrMagnitude < 0.0001f || wishSpeed <= 0f || acceleration <= 0f || dt <= 0f)
                return velocity;

            wishDirection.Normalize();
            float currentSpeed = Vector3.Dot(velocity, wishDirection);
            float addSpeed = wishSpeed - currentSpeed;
            if (addSpeed <= 0f) return velocity;

            float accelerationSpeed = Mathf.Min(addSpeed, acceleration * wishSpeed * dt);
            return velocity + wishDirection * accelerationSpeed;
        }

        // ============================================================
        //                          FLY MODE
        // ============================================================
        // Rate-limit for jetpack offline toasts so a dry pack doesn't spam every frame.
        private float _nextJetpackFeedbackTime;

        /// <summary>Personal dampener key (Z by default, rebindable): tap toggles the
        /// player's own dampeners; Ctrl+tap locks/unlocks the grid under the crosshair
        /// as the RELATIVE dampener target — match ITS velocity instead of braking
        /// toward world rest (works at any range, not just the 14 m proximity scan).</summary>
        private void HandleDampenerInput()
        {
            if (VoxelEngine.UI.UIState.IsBlocking || VoxelEngine.UI.UIState.TextInputActive) return;
            if (!GameSettings.WasPressed(InputAction.Dampeners)) return;

            if (VoxelEngine.GridSystem.GridInput.Ctrl)
            {
                _boots?.ToggleReferenceLock();
                return;
            }

            DampenersOn = !DampenersOn;
            VoxelEngine.UI.BuildFeedbackHud.Show("Dampeners",
                DampenersOn ? "Personal dampeners ON" : "Personal dampeners OFF — Newtonian drift",
                null, DampenersOn ? new Color(0.35f, 0.90f, 0.80f) : new Color(1f, 0.70f, 0.25f));
        }

        /// <summary>14.64.3 — seat exits turn the personal dampeners ON so the
        /// "relative no matter what" exit contract actually holds: the fresh grid
        /// lock is useless if the pilot steps out in Newtonian drift.</summary>
        public void ForceDampenersOn()
        {
            if (DampenersOn) return;
            DampenersOn = true;
            VoxelEngine.UI.BuildFeedbackHud.Show("Dampeners",
                "Personal dampeners ON", null, new Color(0.35f, 0.90f, 0.80f));
        }

        private void FlyUpdate()
        {
            float dt = Time.deltaTime;
            Vector2 wish = GetMoveInput();

            // 6DOF movement relative to the body's full orientation (includes pitch + roll).
            //   WASD   = forward/left/back/right
            //   Space = up, C = down (relative to where you're looking/rolled)
            //   Q / E = roll (handled in the fly-look branch)
            Vector3 wishDir = transform.right * wish.x + transform.forward * wish.y;
            bool uiLocked = VoxelEngine.UI.UIState.IsBlocking || VoxelEngine.UI.UIState.TextInputActive;
            if (!uiLocked && GameSettings.IsHeld(InputAction.Up)) wishDir += transform.up;
            if (!uiLocked && GameSettings.IsHeld(InputAction.Crouch)) wishDir -= transform.up;

            var equipment = GetComponent<PlayerEquipment>();

            // Fuel/charge accounting: drain while flying; cut flight immediately when no
            // valid, fueled jetpack remains (no atmosphere / dry tanks / unequipped pack).
            var jets = equipment != null ? equipment.GetJetpackSummary() : PlayerEquipment.JetpackSummary.Empty;
            if (equipment == null || !jets.canFly)
            {
                CutJetpackFlight(jets.offlineReason);
                return;
            }

            bool boosting = jets.canBoost && !uiLocked && GameSettings.IsHeld(InputAction.Sprint);
            bool fueled = equipment.TryConsumeFlightFuel(dt, boosting);
            if (!fueled)
            {
                CutJetpackFlight("Out of fuel — fill Portable H₂ Tanks / Batteries / Cells");
                return;
            }

            float packSpeed = jets.speedMul > 0f ? jets.speedMul : 1f;
            float packBoost = jets.boostMul > 0f ? jets.boostMul : 1f;
            var pack = jets.drivePack;
            if (pack != null && pack.family == VoxelEngine.Items.JetpackFamily.HydrogenBoost)
            {
                // Hydrogen boost packs spool briefly instead of instantly hitting max
                // thrust. The ramp is deliberately short so controls stay responsive.
                float targetCharge = boosting ? 1f : 0f;
                float rate = boosting ? 3.2f : 5.5f;
                _jetpackBoostCharge = Mathf.MoveTowards(_jetpackBoostCharge, targetCharge, rate * dt);
            }
            else
            {
                _jetpackBoostCharge = boosting ? 1f : 0f;
            }
            float boostFactor = boosting ? Mathf.Lerp(1f, packBoost, _jetpackBoostCharge) : 1f;
            float spd = flySpeed * packSpeed * (boosting ? flySprintMultiplier * boostFactor : 1f);
            if (equipment != null) spd *= equipment.JetpackSpeedMultiplier;
            Vector3 wishVel = wishDir.sqrMagnitude > 0.0001f ? wishDir.normalized * spd : Vector3.zero;

            // Inertial-dampener feel: smooth toward target, no gravity in fly mode.
            // 14.61.0 - the dampeners null velocity RELATIVE TO THE NEAREST GRID,
            // not the world: hovering beside a cruising ship means matching its
            // speed. Far from any grid the reference is zero (world rest), which
            // is exactly the old behaviour.
            Vector3 dampRef = _boots != null ? _boots.FlyReferenceVelocity(transform.position) : Vector3.zero;
            if (DampenersOn)
            {
                // 14.62.0 — damp in REFERENCE space. The old form lerped toward
                // (wishVel + dampRef), which chases an ACCELERATING reference with
                // first-order lag — a ship under thrust slowly pulled away from the
                // hovering player. Subtract the reference, damp the RELATIVE velocity
                // toward the stick input, add the reference back: the reference is
                // tracked exactly, with zero lag, while control feel inside that
                // frame is unchanged.
                Vector3 relative = _velocity - dampRef;
                relative = Vector3.Lerp(relative, wishVel, 1f - Mathf.Exp(-12f * dt));
                _velocity = relative + dampRef;
            }
            else
            {
                // Dampeners OFF: honest Newtonian flight. Thrust only ADDS velocity,
                // nothing ever brakes — and NOTHING fights gravity either (14.63.0):
                // with the dampeners dead there is no automatic hover, so near a
                // planet you fall unless you thrust against the pull yourself.
                _velocity += GravVec * dt;
                if (wishDir.sqrMagnitude > 0.0001f)
                    _velocity += wishDir.normalized * (spd * 2.2f) * dt;
                // 14.64.3 — the safety ceiling is a RELATIVE speed. Clamping the
                // WORLD speed to 240 m/s instantly braked a pilot who stepped out
                // of a 2500 m/s cockpit, so the hull sailed away and the leash cut
                // the fresh relative lock seconds later. The ceiling now applies to
                // the velocity relative to the dampener reference (the ship); far
                // from any grid the reference is zero and nothing changes.
                Vector3 relVel = _velocity - dampRef;
                if (relVel.sqrMagnitude > 240f * 240f)
                    _velocity = dampRef + relVel.normalized * 240f;
            }

            // 14.65.2 - frame-follow. Above 30 m/s a grid's rigidbody runs without
            // interpolation (14.65.0): its transform advances in whole physics steps
            // (22.7 m per step at 1134 m/s) while the player integrates per render
            // frame. Integrating in WORLD space made the hull wobble a full step
            // around the station-keeping player - unreadable at speed, and the
            // cockpit prompt never stayed under the crosshair. While the dampeners
            // hold a grid reference, ride the hull's ACTUAL frame motion and
            // integrate only the RELATIVE velocity on top: the pair renders rock
            // solid no matter how the hull steps.
            Vector3 frameMove = _velocity * dt;
            var followGrid = (DampenersOn && _boots != null) ? _boots.ActiveReferenceGrid : null;
            if (followGrid != null && followGrid.Body != null && !followGrid.Body.isKinematic)
            {
                Vector3 refPos = followGrid.transform.position;
                if (_hasFlyFollowPose && _flyFollowGrid == followGrid)
                {
                    Vector3 refDelta = refPos - _flyFollowLastPos;
                    Vector3 expected = dampRef * dt;
                    // Trust the hull's frame motion only when it is in the same
                    // ballpark as its velocity claims: an origin shift (which already
                    // moved this player with the world) or any other teleport falls
                    // back to plain integration for that one frame.
                    float tolerance = Mathf.Max(40f, dampRef.magnitude * Time.fixedDeltaTime * 4f);
                    if ((refDelta - expected).sqrMagnitude <= tolerance * tolerance
                        && Time.time - VoxelEngine.Cosmos.SpaceOrigin.LastJoltTime > 0.25f)
                        frameMove = refDelta + (_velocity - dampRef) * dt;
                }
                _flyFollowGrid = followGrid;
                _flyFollowLastPos = refPos;
                _hasFlyFollowPose = true;
            }
            else
            {
                _hasFlyFollowPose = false;
                _flyFollowGrid = null;
            }
            _cc.Move(frameMove);
        }

        /// <summary>Kill fly-mode with a single, rate-limited explanation toast.</summary>
        private void CutJetpackFlight(string reason)
        {
            GameSettings.FlyMode = false;
            _velocity = Vector3.zero;
            _yaw = transform.rotation.eulerAngles.y;
            if (Time.unscaledTime < _nextJetpackFeedbackTime) return;
            _nextJetpackFeedbackTime = Time.unscaledTime + 1.5f;
            if (string.IsNullOrEmpty(reason)) reason = "Jetpack offline";
            VoxelEngine.UI.BuildFeedbackHud.Show("Jetpack Offline", reason, null, new Color(1f, 0.7f, 0.25f));
        }

        // ============================================================
        //                       CAMERA HEIGHT
        // ============================================================
        private void UpdateCameraHeight()
        {
            float target = (_crouched || _sliding) ? crouchEyeHeight : standEyeHeight;
            float transitionSpeed = _sliding ? 12f : 6f;
            _smoothedEyeHeight = Mathf.MoveTowards(
                _smoothedEyeHeight, target, transitionSpeed * Time.deltaTime);
            _cameraStepOffset = Mathf.Lerp(_cameraStepOffset, 0f, 1f - Mathf.Exp(-14f * Time.deltaTime));
            if (Mathf.Abs(_cameraStepOffset) < 0.0005f) _cameraStepOffset = 0f;
            cameraPivot.localPosition = new Vector3(0, _smoothedEyeHeight + _cameraStepOffset, 0);
        }

        // ============================================================
        //                       INPUT HELPERS
        // ============================================================
        private static Vector2 GetMoveInput()
        {
            // Any blocking UI owns the keyboard — physics keeps running, but the
            // player's movement keys are silenced (so typing/search never steers).
            if (VoxelEngine.UI.UIState.IsBlocking || VoxelEngine.UI.UIState.TextInputActive) return Vector2.zero;
            float x = (GameSettings.IsHeld(InputAction.Right) ? 1 : 0) - (GameSettings.IsHeld(InputAction.Left) ? 1 : 0);
            float y = (GameSettings.IsHeld(InputAction.Forward) ? 1 : 0) - (GameSettings.IsHeld(InputAction.Back) ? 1 : 0);
            return new Vector2(x, y);
        }


        private static Vector2 GetMouseDelta()
        {
#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.delta.ReadValue() : Vector2.zero;
#else
            return new Vector2(Input.GetAxisRaw("Mouse X") * 10f, Input.GetAxisRaw("Mouse Y") * 10f);
#endif
        }

        // ── Radial-gravity helpers ──────────────────────────────────
        // When no spherical body is active, GravityProvider reports world-up, so every
        // expression below reduces EXACTLY to the original flat-world math (up == +Y).
        // When a CelestialBody is active, "up" becomes the radial surface normal and the
        // player reorients to stand upright on the sphere — gravity, jump and horizontal
        // movement all operate on the local ground plane (perpendicular to `up`).
        private Vector3 UpVec => _boots != null && _boots.OverrideActive
            ? _boots.UpDirection
            : GravityProvider.GetUp(transform.position);

        // Real-space N-body gravity: inverse-square pulls from the star + every body.
        // On a planet it behaves exactly like the old radial gravity; in deep space it
        // is ~0 so the player floats (the jetpack / a ship is required to move out there).
        private Vector3 GravVec => _boots != null && _boots.OverrideActive
            ? _boots.GravityOverride
            : GravityProvider.GetGravity(transform.position);

        /// <summary>
        /// Re-express this controller's velocity when the scene reference frame changes
        /// (leaving/entering a body's gravity well). Cosmic velocity is conserved.
        /// </summary>
        public void AddFrameVelocityDelta(Vector3 deltaMps)
        {
            _velocity += deltaMps;
        }

        /// <summary>The vertical (along-up) component of velocity, as a signed scalar.</summary>
        private float VerticalSpeed(Vector3 up) => Vector3.Dot(_velocity, up);

        /// <summary>
        /// Raises the capsule just enough to meet a walkable mountain surface sampled
        /// ahead of the player. This is deliberately capped so cliffs remain cliffs.
        /// </summary>
        private void AssistTerrainAscent(Vector3 up, Vector3 wishDirection, float travelDistance)
        {
            if (_cc == null || wishDirection.sqrMagnitude < 0.0001f) return;

            float footClearance = Mathf.Clamp(terrainFootClearance, 0.01f, 0.20f);
            float maxRise = Mathf.Max(0.20f, maxUphillAssistRise);
            float maxProbe = Mathf.Max(0.25f, uphillProbeDistance);
            Vector3 dir = wishDirection.normalized;
            float probeDistance = Mathf.Clamp(
                travelDistance + _cc.radius * 0.45f,
                0.18f,
                maxProbe);

            // Do not lift the player upward when walking into a steep hole wall or corner.
            float wallCheckHeight = Mathf.Clamp(_cc.stepOffset + 0.14f, 0.42f, 0.62f);
            Vector3 wallOrigin = transform.position + up * wallCheckHeight;
            float wallCheckDist = _cc.radius + probeDistance + 0.06f;
            int wallHits = Physics.RaycastNonAlloc(wallOrigin, dir, _terrainProbeHits, wallCheckDist, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < wallHits; i++)
            {
                var wh = _terrainProbeHits[i];
                if (wh.collider == null) continue;
                if (wh.collider.transform == transform || wh.collider.transform.IsChildOf(transform) || transform.IsChildOf(wh.collider.transform)) continue;
                if (IsLiquidSurfaceCollider(wh.collider)) continue;
                if (Vector3.Dot(wh.normal, up) < 0.48f)
                    return;
            }

            Vector3 ahead = transform.position + dir * probeDistance;
            if (!TryGetWalkableGround(ahead, up, maxRise + 0.08f, maxRise + footClearance, out var hit)) return;

            float rise = Vector3.Dot(hit.point - transform.position, up) + footClearance;
            if (rise <= footClearance * 0.5f || rise > maxRise) return;

            // Ensure the rise corresponds to a walkable slope or low step rather than an upper hole rim.
            float horizDist = Vector3.ProjectOnPlane(hit.point - transform.position, up).magnitude;
            if (rise > horizDist * 1.35f + 0.14f) return;

            // Proportionally lift by the fraction of the probe distance covered this frame
            // so the capsule never snaps into the air before reaching a slope.
            float stepFraction = Mathf.Clamp01((travelDistance * 1.15f) / Mathf.Max(0.18f, probeDistance));
            float maxFrameLift = Mathf.Min(rise, Mathf.Max(rise * stepFraction, 4.2f * Time.deltaTime));
            maxFrameLift = Mathf.Min(maxFrameLift, 0.10f);
            if (maxFrameLift <= 0.001f) return;

            AddSmoothLift(up, maxFrameLift);
            if (VerticalSpeed(up) < 0f)
                _velocity = Vector3.ProjectOnPlane(_velocity, up);
        }

        private void AddSmoothLift(Vector3 up, float lift)
        {
            if (lift <= 0.0001f || _cc == null) return;
            Vector3 before = transform.position;
            _cc.Move(up * lift);
            float movedUp = Vector3.Dot(transform.position - before, up);
            // 17.27.0-dev: only a REAL step hands the eye a compensation offset. A few
            // millimetres of maintenance were being written into the camera every frame
            // and decayed straight back out, which is a bob generator even when the body
            // itself is still.
            if (movedUp > CameraStepCompensationMinimum)
                _cameraStepOffset = Mathf.Clamp(_cameraStepOffset - movedUp, -0.35f, 0.35f);
        }

        /// <summary>
        /// Holds the capsule at a fixed clearance above the walkable ground after a
        /// move: lifts it out of a terrain mesh it was nudged into, and settles it
        /// back down when it ends up hovering. This runs after collision resolution
        /// so uphill traversal stays smooth without snapping the player upward while
        /// airborne.
        ///
        /// 14.24.1 - the settle half is new and is what makes this safe. The solve is
        /// ABSOLUTE: the target is always "feet exactly footClearance above the
        /// ground", measured fresh each frame, so it has a fixed point. The old
        /// lift-only version had no fixed point at all - any upward nudge from
        /// elsewhere in the move pipeline simply stayed, and a per-frame nudge
        /// accumulated into a slow climb off the planet.
        /// </summary>
        private void RecoverTerrainFooting(Vector3 up, bool planted = false)
        {
            if (_cc == null) return;
            if (!_grounded && VerticalSpeed(up) > 0.05f) return;

            float footClearance = Mathf.Clamp(terrainFootClearance, 0.01f, 0.20f);
            float maxRise = Mathf.Max(0.20f, maxUphillAssistRise);
            float recoveryBelow = Mathf.Max(0.35f, maxRise);
            // Probe only from ankle height (0.20 m above feet) so concave hole corners
            // or ledges above the feet are never mistaken for underfoot ground.
            if (!TryGetWalkableGround(transform.position, up, 0.20f, recoveryBelow, out var hit)) return;

            float feetAboveGround = Vector3.Dot(transform.position - hit.point, up);
            float correction = footClearance - feetAboveGround;   // + lift, - settle

            // 17.27.0-dev: a planted player is left alone inside a centimetre band on
            // both halves of the solve. See the note in the walk update: a stationary
            // body must be a fixed point, not a limit cycle between lift and settle.
            float band = planted ? PlantedFootingDeadband : 0f;

            if (correction > 0.001f + band)
            {
                // Recover a bad overlap smoothly rather than snapping up in a single frame.
                float maxStepUp = Mathf.Max(0.02f, 5.0f * Time.deltaTime);
                float applied = Mathf.Min(correction, Mathf.Min(0.18f, maxStepUp));
                AddSmoothLift(up, applied);

                // Only a REAL recovery cancels the fall. A sub-centimetre maintenance
                // nudge used to wipe the downward stick velocity too, which meant the
                // one force holding the player on the ground was deleted on most
                // frames - the other half of the 14.24.1 climb. Keep the stick.
                if (correction > MinRecoveryToCancelFall && VerticalSpeed(up) < 0f)
                    _velocity = Vector3.ProjectOnPlane(_velocity, up);
                _grounded = true;
                return;
            }

            // Hovering. The deadband is wider on this side than the 1 mm lift band
            // so the two halves can never buzz against each other.
            if (correction > -(FootSettleDeadband + band)) return;
            if (!_grounded) return;                       // genuinely airborne: gravity owns it
            if (VerticalSpeed(up) > 0.01f) return;        // jumping or launched: leave it alone

            float hover = -correction;
            if (hover > MaxFootSettle) return;            // a real drop, not a hover

            // Rate-capped so stepping off a low ledge still reads as a step down
            // rather than a snap, but the target it converges to is absolute.
            float step = Mathf.Max(FootSettleDeadband, FootSettleSpeed * Time.deltaTime);
            float settleAmount = Mathf.Min(hover, step);
            Vector3 beforeSettle = transform.position;
            _cc.Move(-up * settleAmount);
            float movedDown = Vector3.Dot(beforeSettle - transform.position, up);
            // 17.27.7-dev: a planted player does not take a step, so the eye is never handed a
            // step compensation. While planted the camera height is exactly the smoothed eye
            // height - a constant for a body that is not moving, which is what makes "stand
            // still and the view is still" an invariant rather than a hope.
            if (!planted && movedDown > CameraStepCompensationMinimum)
                _cameraStepOffset = Mathf.Clamp(_cameraStepOffset + movedDown, -0.35f, 0.35f);
            _grounded = true;
        }

        private bool TryGetWalkableGround(Vector3 feetPosition, Vector3 up, float belowFeet, out RaycastHit bestHit)
        {
            float maxRise = Mathf.Max(0.20f, maxUphillAssistRise);
            float probeHeight = Mathf.Min(maxRise + 0.10f, Mathf.Max(0.45f, _cc != null ? _cc.height * 0.42f : 0.65f));
            return TryGetWalkableGround(feetPosition, up, probeHeight, belowFeet, out bestHit);
        }

        private bool TryGetWalkableGround(Vector3 feetPosition, Vector3 up, float aboveFeet, float belowFeet, out RaycastHit bestHit)
        {
            bestHit = default;
            if (_cc == null || up.sqrMagnitude < 0.0001f) return false;

            up.Normalize();
            float probeHeight = Mathf.Max(0.08f, aboveFeet);
            Vector3 origin = feetPosition + up * probeHeight;
            float distance = probeHeight + Mathf.Max(0.1f, belowFeet);
            int count = Physics.RaycastNonAlloc(origin, -up, _terrainProbeHits, distance, ~0, QueryTriggerInteraction.Ignore);
            float bestDistance = float.PositiveInfinity;

            for (int i = 0; i < count; i++)
            {
                var hit = _terrainProbeHits[i];
                var collider = hit.collider;
                if (collider == null) continue;
                if (collider.transform == transform || collider.transform.IsChildOf(transform) || transform.IsChildOf(collider.transform)) continue;
                if (IsLiquidSurfaceCollider(collider)) continue;
                if (Vector3.Dot(hit.normal, up) < Mathf.Clamp(walkableGroundNormalMin, 0.05f, 0.95f)) continue;
                float heightRelFeet = Vector3.Dot(hit.point - feetPosition, up);
                if (heightRelFeet > probeHeight - 0.02f) continue;
                if (hit.distance >= bestDistance) continue;

                bestDistance = hit.distance;
                bestHit = hit;
            }

            return bestDistance < float.PositiveInfinity;
        }

        private static bool IsLiquidSurfaceCollider(Collider collider)
        {
            if (collider == null) return false;
            string name = collider.gameObject.name;
            return name.IndexOf("LiquidSurface", System.StringComparison.OrdinalIgnoreCase) >= 0
                   || name.IndexOf("WaterSurface", System.StringComparison.OrdinalIgnoreCase) >= 0
                   || name.IndexOf("Ocean", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Resolves the asphalt underfoot and bills it for the distance actually walked this frame.
        /// One probe serves both halves on purpose: a road that gives no speed bonus must not wear,
        /// and a road that wears must have given the bonus, so the two can never disagree.
        /// Mirrors the ice probe above it — same shape, same budget, no physics query.
        /// </summary>
        private void UpdateRoadContact(Vector3 up, float dt)
        {
            if (!_grounded || IsMounted || inspectorFlyToggle)
            {
                _onRoad = false;
                _road = null;
                _lastRoadSamplePosition = transform.position;
                return;
            }

            bool found = VoxelEngine.Environment.RoadSurfaceUtility.TryGetRoadBelow(
                transform.position + up * 0.15f, up, 0.75f, out var road);
            _onRoad = found && road != null && road.IsSupported;
            _road = _onRoad ? road : null;

            if (!_onRoad)
            {
                _lastRoadSamplePosition = transform.position;
                return;
            }

            // Bill the run for ground covered along the surface, ignoring the radial component so
            // standing on a slope is not mistaken for walking up it.
            Vector3 delta = transform.position - _lastRoadSamplePosition;
            _lastRoadSamplePosition = transform.position;
            float metres = Vector3.ProjectOnPlane(delta, up).magnitude;
            // A teleport, a respawn or a frame hitch must not read as a kilometre of traffic.
            if (metres > 4f || dt <= 0f) return;
            road.RegisterTraffic(metres, road.FootLoad);
        }

        /// <summary>
        /// Radial ground check for spherical bodies. Casts a ray RADIAL-DOWN (along -up) from the
        /// player's base; if it hits terrain within a small distance, the player is grounded.
        /// This replaces CharacterController.isGrounded (which only works world-down) so the
        /// player can walk on ANY part of a planet — top, side, or bottom — without sliding off.
        /// </summary>
        private bool CheckRadialGround(Vector3 up)
        {
            if (_cc == null) return false;
            float checkDist = Mathf.Max(0.32f, terrainFootClearance + 0.24f);

            // 17.27.7-dev: the ray half of this test used to accept ANY hit and only asked
            // that something was there. Its origin sits inside the player's own capsule, so
            // the player's own collider could answer "ground" (the sweep below has always
            // filtered that out), and it accepted a liquid surface or a wall face - neither of
            // which is ground a still player can be standing on. A wrong verdict here is a
            // gravity pulse under a standing body: the same bob class the planted blip grace
            // closes. Both halves now ask one question: is there WALKABLE ground under the
            // feet that is neither me nor water?
            if (WalkableGroundWithin(up, checkDist + 0.03f)) return true;

            float sphereRadius = Mathf.Max(0.12f, _cc.radius * 0.72f);
            Vector3 sphereOrigin = transform.position + up * (sphereRadius + 0.12f);
            int count = Physics.SphereCastNonAlloc(
                sphereOrigin, sphereRadius, -up, _terrainProbeHits, checkDist, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var hit = _terrainProbeHits[i];
                if (IsWalkableGroundCollider(hit.collider, up, hit.normal)) return true;
            }
            return false;
        }

        /// <summary>Is there walkable ground within <paramref name="distance"/> below the feet?
        /// The probe both the ground check and the planted blip test ask.
        ///
        /// 17.27.9-dev - THE RIM COUNTS. A capsule standing on a LEDGE is held up by its RIM,
        /// not by its axis: the player balanced on the lip of a one-block step has the surface
        /// under the outer edge of the capsule and empty air under its centre, so a single
        /// straight-down ray from the middle of the body reports NO GROUND while the player is
        /// visibly, solidly standing. Everything downstream of that false "airborne" is the
        /// reported bug: with no ground, the planted treatment never engages, the ground stick
        /// and gravity come back, and the capsule gets pushed down into the very edge that is
        /// holding it - so a still player creeps off a small ledge and slides down the face.
        /// The same ray is therefore asked from a ring of points out at the capsule's own
        /// radius. The axis probe is still first and still wins: on ordinary ground this costs
        /// exactly the one ray it always did, and the ring runs only when the axis misses.</summary>
        private bool WalkableGroundWithin(Vector3 up, float distance)
        {
            if (_cc == null) return false;
            if (up.sqrMagnitude < 0.0001f) return false;
            up = up.normalized;
            float reach = Mathf.Max(0.05f, distance);
            Vector3 origin = transform.position + up * 0.08f;
            if (RayFindsWalkableGround(origin, -up, reach, up)) return true;

            float rim = Mathf.Max(0.12f, _cc.radius * 0.72f);
            SurfaceBasis(up, out Vector3 tangent, out Vector3 bitangent);
            if (RayFindsWalkableGround(origin + tangent   * rim, -up, reach, up)) return true;
            if (RayFindsWalkableGround(origin - tangent   * rim, -up, reach, up)) return true;
            if (RayFindsWalkableGround(origin + bitangent * rim, -up, reach, up)) return true;
            if (RayFindsWalkableGround(origin - bitangent * rim, -up, reach, up)) return true;
            return false;
        }

        /// <summary>One downward ray, one question: walkable ground at the end of it?</summary>
        private bool RayFindsWalkableGround(Vector3 origin, Vector3 direction, float distance, Vector3 up)
        {
            int rays = Physics.RaycastNonAlloc(
                origin, direction, _terrainProbeHits, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < rays; i++)
            {
                var hit = _terrainProbeHits[i];
                if (IsWalkableGroundCollider(hit.collider, up, hit.normal)) return true;
            }
            return false;
        }

        /// <summary>Two unit vectors perpendicular to `up`, for probes that need a ring or a
        /// side offset rather than a single axis. Falls back through the axes so a degenerate
        /// up never produces a zero vector.</summary>
        private void SurfaceBasis(Vector3 up, out Vector3 tangent, out Vector3 bitangent)
        {
            tangent = Vector3.ProjectOnPlane(transform.forward, up);
            if (tangent.sqrMagnitude < 0.0001f) tangent = Vector3.ProjectOnPlane(Vector3.forward, up);
            if (tangent.sqrMagnitude < 0.0001f) tangent = Vector3.ProjectOnPlane(Vector3.right, up);
            tangent = tangent.sqrMagnitude < 0.0001f ? Vector3.right : tangent.normalized;
            bitangent = Vector3.Cross(up, tangent).normalized;
        }

        /// <summary>May this collider hold the player up? Never the player's own rig, never a
        /// liquid surface, and never a surface that is not up-ish - a wall beside the feet, an
        /// underside, the side of a block.</summary>
        private bool IsWalkableGroundCollider(Collider collider, Vector3 up, Vector3 normal)
        {
            if (collider == null) return false;
            if (collider.transform == transform || collider.transform.IsChildOf(transform)
                || transform.IsChildOf(collider.transform)) return false;
            if (IsLiquidSurfaceCollider(collider)) return false;
            return Vector3.Dot(normal, up) > 0.45f;
        }
    }
}
