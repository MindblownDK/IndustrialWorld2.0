// Assets/Scripts/VoxelEngine/GridSystem/GridEntity.cs
//
// The root component of a ship/vehicle. Manages the 3D block grid, physics,
// power distribution, thrust, and player control.
//
// Architecture:
//   GridEntity (Rigidbody, root GO)
//   └── GridBlock children at integer grid positions
//
// Power is grid-wide (no cables needed on ships) — all generators/consumers
// share a single power pool. Gas (hydrogen) still needs gas pipes.
//
// Built on 0.14.1-dev audio/UI base.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Cosmos;
using VoxelEngine.Environment;
using VoxelEngine.Maritime;

namespace VoxelEngine.GridSystem
{
    [RequireComponent(typeof(Rigidbody))]
    [DefaultExecutionOrder(0)] // runs AFTER MaritimePropulsionSystem (-20) so maritime power values are fresh
    public class GridEntity : MonoBehaviour
    {
        [Header("Grid")]
        public GridSize gridSize = GridSize.Large;

        [Header("Ownership & Access (18.9.0)")]
        [Tooltip("Stable player ID of the grid owner. Empty = legacy/unclaimed.")]
        public string ownerId = "";
        [Tooltip("0 = Private, 1 = Team (default), 2 = Global.")]
        public int accessMode = 1;

        public VoxelEngine.Networking.AccessShareMode AccessShare =>
            VoxelEngine.Networking.SharedOwnership.ClampMode(accessMode);

        public bool IsOwner(string playerId = null) =>
            VoxelEngine.Networking.SharedOwnership.IsOwner(ownerId, playerId);

        public bool AllowsAccess(string playerId = null) =>
            VoxelEngine.Networking.SharedOwnership.AllowsAccess(ownerId, accessMode, playerId);

        public void SetAccessMode(VoxelEngine.Networking.AccessShareMode mode)
        {
            accessMode = (int)mode;
            VoxelEngine.Networking.GridControlSync.Announce(this);
        }

        [Header("Physics")]
        [Tooltip("Extra gravity scale for grid physics. Ships are large/heavy objects and need a slightly stronger fall to feel grounded at game scale.")]
        public float gravityScale = 1.35f;

        // ── Block storage ──────────────────────────────────────────
        // Canonical block storage remains one entry per structural block (and anchor cell).
        private readonly Dictionary<Vector3Int, GridBlock> _blocks = new();
        // Cell occupancy is derived from each block's rotated footprint. It includes aliases
        // for multi-cell blocks without duplicating enumeration, mass, persistence or block count.
        private readonly Dictionary<Vector3Int, GridBlock> _occupiedCells = new();
        public IReadOnlyDictionary<Vector3Int, GridBlock> Blocks => _blocks;
        // Structural lattice only. Precision attachments use the small-cell lattice and are
        // enumerated through AllBlocks; their keys must never be aliased into this dictionary.
        public IReadOnlyDictionary<Vector3Int, GridBlock> OccupiedCells => _occupiedCells;
        public GridPrecisionAttachmentLayer PrecisionAttachments => GetComponent<GridPrecisionAttachmentLayer>();
        public int BlockCount => _blocks.Count + (PrecisionAttachments != null ? PrecisionAttachments.Count : 0);

        /// <summary>All blocks on the unified construct, regardless of authored block scale.</summary>
        public IEnumerable<GridBlock> AllBlocks
        {
            get
            {
                foreach (var block in _blocks.Values)
                    if (block != null) yield return block;
                var precision = PrecisionAttachments;
                if (precision == null) yield break;
                foreach (var block in precision.Blocks.Values)
                    if (block != null) yield return block;
            }
        }

        // ── Physics ────────────────────────────────────────────────
        private Rigidbody _rb;
        // Save restore keeps physics asleep for two fixed ticks so the restored
        // rotation cannot be overwritten by gravity, docking contact, or surface
        // alignment while blocks/colliders are still being reconstructed.
        private int _restorePoseTicks;
        private Vector3 _restorePosition;
        private Quaternion _restoreRotation;
        private Vector3 _restoreVelocity;
        private Vector3 _restoreAngularVelocity;
        // A short post-load clearance window keeps unanchored grids from settling a
        // few centimetres into terrain while physics contacts/colliders warm up.
        private int _restoreGroundClearanceTicks;
        private static readonly RaycastHit[] s_restoreGroundHits = new RaycastHit[64];
        private bool _touchingIce;
        private float _lastIceContactTime = -999f;
        private const float IceGridBrakeMultiplier = 0.18f;
        private const float IceContactGravityGrace = 2.0f;
        private const float IceRecoveryGravityMultiplier = 1.75f;
        public Rigidbody Body => _rb;

        /// <summary>Call after a teleport so the next physics tick does not treat the snap as acceleration.</summary>
        public void AcknowledgeWarpSnap()
        {
            if (_rb != null) _prevVelocity = _rb.linearVelocity;
        }

        // ── Power (grid-wide, no cables) ───────────────────────────
        public float PowerGenerated { get; private set; }
        public float PowerConsumed  { get; private set; }
        public float PowerBalance   => PowerGenerated - PowerConsumed;
        public bool  HasPower       => PowerBalance >= -0.1f;
        /// <summary>Fraction of non-battery grid demand supplied during the latest fixed tick.</summary>
        public float PowerAvailability01 { get; private set; } = 1f;
        /// <summary>Requested non-battery watts that could not be supplied this fixed tick.</summary>
        public float UnservedPowerWatts { get; private set; }

        // ── Power ledger, opened up (17.42.0-dev) ──────────────────
        // PowerGenerated/PowerConsumed mix battery transfer into the bus totals, which is
        // right for "is the grid powered" and wrong for "what is making power". A battery
        // discharging 255 W into a 255 W load used to read as GEN 255 / USE 255 on the
        // Power page - the battery is not a generator. These four figures keep the roles
        // apart so screens can show the truth.
        /// <summary>Watts produced by generators this tick (solar, reactors, engines, wind, steam).</summary>
        public float GeneratorWatts { get; private set; }
        /// <summary>Watts demanded by consumers this tick, excluding battery charging.</summary>
        public float LoadWatts { get; private set; }
        /// <summary>Watts flowing into batteries this tick.</summary>
        public float BatteryChargeWatts { get; private set; }
        /// <summary>Watts flowing out of batteries this tick.</summary>
        public float BatteryDischargeWatts { get; private set; }
        /// <summary>Rated maximum demand of every enabled consumer - what the load would
        /// draw at full tilt. Graph pages scale against it.</summary>
        public float MaxRequiredWatts { get; private set; }
        private readonly List<GridBattery> _batteryScratch = new(8);
        private readonly List<GridElectricalPropeller> _electricalPropellerScratch = new(8);

        // ── Gas storage (shared across grid) ───────────────────────
        public float HydrogenStored { get; set; }
        public float HydrogenCapacity { get; private set; }
        public float OxygenStored   { get; set; }
        /// <summary>17.42.0-dev - rated oxygen store, so screens can draw oxygen as a
        /// level instead of a bare number.</summary>
        public float OxygenCapacity { get; private set; }

        // ── Thrust ─────────────────────────────────────────────────
        public Vector3 ThrustInput { get; set; }
        public float   RotationYaw { get; set; }
        public float   RotationPitch { get; set; }
        public float   RotationRoll { get; set; }
        public bool    DampenersOn { get; set; } = true;

        /// <summary>14.62.0 — relative dampeners: when set, the dampeners brake toward
        /// THIS grid's velocity instead of world rest (pilot Ctrl+Z on a grid in
        /// sight). Cleared by Ctrl+Z again; dies silently with the target.</summary>
        [System.NonSerialized] public GridEntity DampenerReferenceGrid;

        /// <summary>Velocity the dampeners treat as "at rest" — the locked reference
        /// grid's linear velocity, or zero (world rest) when no lock is set.</summary>
        public Vector3 DampenerRestVelocity =>
            DampenerReferenceGrid != null && DampenerReferenceGrid != this
            && DampenerReferenceGrid.Body != null && !DampenerReferenceGrid.Body.isKinematic
                ? DampenerReferenceGrid.Body.linearVelocity   // kinematic = stale ghost speed; rest is zero
                : Vector3.zero;

        // Dedicated wheel channel: no synthetic cockpit input and no thruster commands.
        public IndustrialWorld.Navigation.RoadWheelAutopilot WheelAutopilot { get; set; }
        public bool WheelParkingBrake { get; private set; }
        public bool WheelControlHeld => WheelParkingBrake || (WheelAutopilot != null && WheelAutopilot.IsDriving);
        public float WheelThrottle => WheelControlHeld
            ? WheelParkingBrake ? 0f : WheelAutopilot.Throttle : ThrustInput.z;
        public float WheelBrake => WheelParkingBrake ? 1f
            : WheelAutopilot != null && WheelAutopilot.IsDriving ? WheelAutopilot.Brake : 0f;
        public Transform WheelFrame => WheelControlHeld && WheelAutopilot != null && WheelAutopilot.Frame != null
            ? WheelAutopilot.Frame : CurrentControlFrame;
        public int GroundedWheelCount { get; private set; }
        public Vector3 WheelGravity => CurrentGravityAcceleration();
        public void SetWheelParkingBrake(bool applied) => WheelParkingBrake = applied;
        public float WheelSteering(GridWheel wheel) => WheelControlHeld
            ? WheelParkingBrake || WheelAutopilot == null ? 0f : WheelAutopilot.SteeringFor(wheel)
            : wheel.isSteerable ? ThrustInput.x * wheel.steerAngle : 0f;

        // ── Autonomous flight (9.35.0-dev) ─────────────────────────────────
        // A commanded velocity for a ship with nobody in the seat. This is NOT a fake pilot: see
        // ApplyAutonomousFlightThrust, which is a sibling of the dampener channel and keeps
        // `IsControlled` false on purpose. Pretending a pilot exists would have handed an unmanned
        // shuttle the cockpit's camera, seat and tool privileges for free, and every "is somebody
        // aboard" rule in the game would have started lying.
        [System.ComponentModel.Browsable(false)]
        public bool AutonomousFlightActive { get; private set; }

        /// <summary>Velocity the autopilot is trying to reach, m/s, world space. Zero means "hold
        /// station here"; the dampener rule treats a commanded stop as a hold, like a seated pilot.</summary>
        public Vector3 AutonomousDesiredVelocity { get; private set; }

        /// <summary>Who is commanding the ship, for the HUD and the panels ("AUTO RUN — smelter leg").</summary>
        public string AutonomousFlightOwner { get; private set; }

        public bool LocalNavigationGravityCompensation { get; set; }

        /// <summary>Set by `GridRouteAutopilot` each tick. A command that stops being refreshed is a
        /// destroyed commander, not a decision to hover, so a heartbeat releases the ship: see
        /// `AUTONOMOUS_FLIGHT_STALE_SECONDS` in ApplyAutonomousFlightThrust's caller.</summary>
        public void SetAutonomousFlight(Vector3 desiredVelocity, string owner)
        {
            AutonomousDesiredVelocity = desiredVelocity;
            AutonomousFlightOwner = owner;
            AutonomousFlightActive = true;
            _autonomousFlightHeartbeat = Time.unscaledTime;
        }

        public void ClearAutonomousFlight()
        {
            if (!AutonomousFlightActive) return;
            AutonomousFlightActive = false;
            LocalNavigationGravityCompensation = false;
            AutonomousDesiredVelocity = Vector3.zero;
            AutonomousFlightOwner = null;
            _autoRotActive = false;
            _autoYaw = _autoPitch = _autoRoll = 0f;
        }

        float _autoYaw, _autoPitch, _autoRoll;
        bool _autoRotActive;

        /// <summary>Commanded turn rates, grid-local, same ±1 convention as the
        /// cockpit's RotationYaw/Pitch/Roll. Applied as gyro torque by
        /// ApplyAutonomousRotation for unmanned ships and for a seated autopilot
        /// cruise (the mouse is parked so it cannot fight the nose). Heartbeat-shared
        /// with the velocity command: a commander that stops refreshing releases everything.</summary>
        public void SetAutonomousRotation(float yaw, float pitch, float roll)
        {
            _autoYaw = yaw; _autoPitch = pitch; _autoRoll = roll;
            _autoRotActive = true;
            _autonomousFlightHeartbeat = Time.unscaledTime;
        }

        float _autonomousFlightHeartbeat;
        const float AUTONOMOUS_FLIGHT_STALE_SECONDS = 0.35f;
        /// <summary>True while an unpiloted, unlocked grid is autonomously cancelling drift.</summary>
        public bool AutonomousDampenersActive { get; private set; }
        /// <summary>True while an occupied cockpit is actively cancelling all grid velocity.</summary>
        public bool PilotDampenerHoldActive { get; private set; }
        /// <summary>Current local atmosphere/space state for HUDs and future flight systems.</summary>
        public AtmosphereSample CurrentAtmosphere => AtmosphereManager.Sample(transform.position);

        // ── Thrust feel ────────────────────────────────────────────
        // Thrust doesn't hit instantly; it spools up/down so heavy ships feel weighty.
        private Vector3 _smoothedThrustInput;
        private const float THRUST_SPOOL_RATE = 3.5f;

        // ── Camera feedback ────────────────────────────────────────
        private Vector3 _prevVelocity;

        /// <summary>Total max thrust (N) available along each of the 6 local directions —
        /// Fwd, Back, Right, Left, Up, Down — for the cockpit HUD readout.</summary>
        public (float fwd, float back, float right, float left, float up, float down) GetThrustByDirection()
        {
            float fwd=0,back=0,right=0,left=0,up=0,down=0;
            foreach (var block in AllBlocks)
            {
                if (!(block is GridThruster t)) continue;
                // Thruster pushes the ship along its local forward. Atmospheric engines
                // report their actual pressure-limited authority instead of full vacuum thrust.
                Vector3 d = CurrentControlFrame.InverseTransformDirection(t.transform.forward);
                float available = t.maxThrustN * (t.thrusterType == ThrusterType.Atmospheric
                    ? t.AtmosphericEfficiency
                    : 1f);
                if (d.z >  0.5f) fwd   += available;
                if (d.z < -0.5f) back  += available;
                if (d.x >  0.5f) right += available;
                if (d.x < -0.5f) left  += available;
                if (d.y >  0.5f) up    += available;
                if (d.y < -0.5f) down  += available;
            }
            return (fwd,back,right,left,up,down);
        }

        /// <summary>Tool groups the cockpit can select. Every drill on the
        /// ship acts as ONE "Drill" group and every weapon as ONE "Weapon" group — so the toolbar
        /// shows a single entry per type and firing it activates ALL blocks of that type at once.</summary>
        public enum ToolGroup { None = 0, Drill = 1, Weapon = 2 }

        /// <summary>Index of the currently selected tool group. Cycled in the cockpit with the
        /// scroll wheel; only blocks belonging to the selected group activate on click.</summary>
        public int SelectedToolIndex { get; set; }

        /// <summary>LMB = collect mined resources; RMB = "void" mode (faster mining, ore is
        /// destroyed instead of stored). Set by the cockpit each frame while the Drill group fires.</summary>
        public bool DrillVoidMode { get; set; }

        /// <summary>The distinct tool GROUPS present on this grid, in a stable order
        /// (Drill before Weapon). Drives the cockpit toolbar + scroll cycling.</summary>
        public System.Collections.Generic.List<ToolGroup> GetToolGroups()
        {
            bool hasDrill = false, hasWeapon = false;
            foreach (var block in AllBlocks)
            {
                if (block is GridDrill)  hasDrill  = true;
                else if (block is GridWeapon) hasWeapon = true;
            }
            var list = new System.Collections.Generic.List<ToolGroup>();
            if (hasDrill)  list.Add(ToolGroup.Drill);
            if (hasWeapon) list.Add(ToolGroup.Weapon);
            return list;
        }

        /// <summary>The currently-selected tool group (None if the ship has no tools).</summary>
        public ToolGroup SelectedGroup
        {
            get
            {
                var groups = GetToolGroups();
                if (groups.Count == 0) return ToolGroup.None;
                int idx = ((SelectedToolIndex % groups.Count) + groups.Count) % groups.Count;
                return groups[idx];
            }
        }

        /// <summary>Number of distinct tool groups — kept for the cockpit scroll cycle.</summary>
        public int ToolGroupCount => GetToolGroups().Count;

        /// <summary>Is the given drill/weapon block part of the player's currently-selected group?</summary>
        public bool IsSelectedTool(GridBlock b)
        {
            var g = SelectedGroup;
            if (g == ToolGroup.Drill)  return b is GridDrill;
            if (g == ToolGroup.Weapon) return b is GridWeapon;
            return false;
        }

        // Backwards-compat shim for older callers (HUD) that asked for the raw tool blocks.
        public System.Collections.Generic.List<GridBlock> GetFireTools()
        {
            var list = new System.Collections.Generic.List<GridBlock>();
            foreach (var block in AllBlocks)
                if (block is GridDrill || block is GridWeapon) list.Add(block);
            return list;
        }

        /// <summary>
        /// Re-express this grid's velocity when the scene reference frame changes
        /// (leaving/entering a planet's gravity well). Cosmic velocity is conserved;
        /// this is the real-space frame switch the SpaceOrigin applies to every body.
        /// </summary>
        public void AddFrameVelocityDelta(Vector3 deltaMps)
        {
            if (_rb != null)
            {
                _rb.linearVelocity += deltaMps;
                if (_restorePoseTicks > 0) _restoreVelocity += deltaMps;
            }
        }

        /// <summary>Set by the piloting cockpit each frame to drive thrusters + gyros.</summary>
        public void SetFlightInput(Vector3 thrust, float yaw, float pitch, float roll)
        {
            ThrustInput   = thrust;
            RotationYaw   = yaw;
            RotationPitch = pitch;
            RotationRoll  = roll;

            // 14.26.0: on a client this hull is flown by the host, so the stick has
            // to travel rather than be applied. No-op anywhere else.
            VoxelEngine.Networking.GridSync.AnnounceFlightInput(this, thrust, yaw, pitch, roll, DampenersOn);
        }

        // ── Control Seats ──────────────────────────────────────────
        public GridCockpit ActiveCockpit { get; set; }

        /// <summary>
        /// How many enabled warp drives the next jump spends. 0 means all of them.
        /// Remembered until the player changes it (confirm slider / drive panel).
        /// </summary>
        public int WarpDrivesToUse { get; set; }
        public Transform ActiveControlFrame { get; private set; }
        public Player.PlayerController ActiveControlPilot { get; private set; }
        // Both clauses below ask THIS machine whether somebody is sitting here, which
        // is the only question that existed before multiplayer. It is the wrong
        // question now and it broke two things at once (14.26.3): the host refused to
        // apply a guest's input, because no pilot was sitting in the host's own copy
        // of the cockpit, and a watching client drew a ship under full burn with cold
        // thrusters, because the flight model only lights a nozzle on a hull it
        // believes is being flown. The third clause asks the replicated seat table,
        // which has the same answer on every machine.
        public bool IsControlled => (ActiveCockpit != null && ActiveCockpit.Pilot != null)
                                 || (ActiveControlFrame != null && ActiveControlPilot != null)
                                 || RemotelyPiloted;

        // IsControlled is asked many times per frame by the flight model, and the
        // replicated answer has to confirm a cockpit still stands at the seated cell,
        // which means walking the hull. Once per frame is plenty - the seat table
        // cannot change in the middle of one.
        private int _pilotedFrame = -1;
        private bool _pilotedCache;

        private bool RemotelyPiloted
        {
            get
            {
                if (_pilotedFrame == Time.frameCount) return _pilotedCache;
                _pilotedFrame = Time.frameCount;
                _pilotedCache = VoxelEngine.Networking.GridSync.IsPiloted(this);
                return _pilotedCache;
            }
        }

        public void BeginExternalControl(Transform controlFrame, Player.PlayerController pilot)
        {
            ActiveControlFrame = controlFrame != null ? controlFrame : transform;
            ActiveControlPilot = pilot;
        }

        public void EndExternalControl(Transform controlFrame)
        {
            if (controlFrame != null && ActiveControlFrame != controlFrame) return;
            ActiveControlFrame = null;
            ActiveControlPilot = null;
            SetFlightInput(Vector3.zero, 0f, 0f, 0f);
            DrillVoidMode = false;
        }

        private Transform CurrentControlFrame => ActiveControlFrame != null
            ? ActiveControlFrame
            : (ActiveCockpit != null ? ActiveCockpit.FlightControlFrame : transform);

        public static readonly List<GridEntity> Active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry() => Active.Clear();

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
        }

        private void OnDisable() => Active.Remove(this);

        // ── Lifecycle ──────────────────────────────────────────────
        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            // Gravity is applied manually through ApplyGravity() so dampeners can cancel
            // the exact same acceleration and hold a ship perfectly still in hover.
            // Leaving Unity's built-in gravity enabled doubled gravity and made hovering drift down.
            _rb.useGravity = false;
            _rb.linearDamping = 0f;
            _rb.angularDamping = 1.5f;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            // 14.52.0 - real destruction: every grid judges its own crashes
            // (block damage, craters, FX) and tracks pose-delta velocity so
            // players can be hurt by kinematic replicas too.
            if (GetComponent<GridImpact>() == null) gameObject.AddComponent<GridImpact>();

            // Auto-attach the maritime propulsion system so EVERY grid gets buoyancy
            // + water interaction for free (harmless for ships in space — zero submergence = zero force).
            if (GetComponent<VoxelEngine.Maritime.MaritimePropulsionSystem>() == null)
                gameObject.AddComponent<VoxelEngine.Maritime.MaritimePropulsionSystem>();

            // Auto-attach the thermal simulation so EVERY grid heats from its own thruster
            // plumes, atmospheric entry and neighbouring exhaust. Previously only grids that
            // had a heat shield placed on them were simulated, so a thruster firing into a
            // plain hull never damaged anything. Idle grids cost nothing (sim early-outs).
            if (GetComponent<VoxelEngine.Thermal.GridThermalSystem>() == null)
                gameObject.AddComponent<VoxelEngine.Thermal.GridThermalSystem>();

            _prevVelocity = _rb.linearVelocity;
            if (SpaceOrigin.Instance != null)
                SpaceOrigin.Instance.RegisterRoot(transform);
        }

        private void FixedUpdate()
        {
            // 14.65.0 — interpolation is a LIE at speed. Interpolate renders the
            // hull up to one fixed step BEHIND its colliders: at 2500 m/s that is
            // a 50 m gap between the ship you SEE and the ship that physics tests,
            // so raycasts into the visual hull hit vacuum (no look-at card, no
            // welding, no block placement), an approaching player phases through
            // the picture and collides at the far end, and the boots' ground probe
            // misses the deck underfoot. Above 30 m/s the render snaps to the
            // physics truth; below 20 m/s the planetside smoothness returns.
            if (_rb != null && !_rb.isKinematic)
            {
                // While a pilot is seated inside this grid, the player camera rides the hull transform
                // directly: turning off interpolation above 30 m/s made the entire world & ship stutter
                // on every non-fixed render frame. Keep smooth interpolation active whenever piloted.
                if (IsControlled)
                {
                    if (_rb.interpolation != RigidbodyInterpolation.Interpolate)
                        _rb.interpolation = RigidbodyInterpolation.Interpolate;
                }
                else
                {
                    float speedSq = _rb.linearVelocity.sqrMagnitude;
                    if (_rb.interpolation == RigidbodyInterpolation.Interpolate)
                    {
                        if (speedSq > 900f) _rb.interpolation = RigidbodyInterpolation.None;
                    }
                    else if (speedSq < 400f)
                    {
                        _rb.interpolation = RigidbodyInterpolation.Interpolate;
                    }
                }
            }

            // 14.25.0 stopped a client simulating a grid by returning here outright.
            // That was too blunt and 14.26.1 undid it: the flight model does far more
            // than move the hull. It is also what recalculates power, which is what
            // the cockpit reads to decide whether the ship is flyable at all, and what
            // sets each thruster's output, which is what the plume particles read. A
            // client that skipped all of it saw an unpowered ship with dead thrusters
            // and locked controls.
            //
            // What actually has to be suppressed is MOTION, and that is already
            // handled a layer down: GridNetTag holds a client's rigidbody kinematic,
            // and Unity ignores AddForce and AddTorque on a kinematic body entirely.
            // So the systems all run and produce the right readings and the right
            // visuals, every force they ask for is discarded, and the hull's actual
            // position still comes from the host's pose stream alone. One authority
            // over where the ship IS; both machines agreeing about what it is DOING.
            bool drivenRemotely = VoxelEngine.Networking.NetworkSession.Mode
                                  == VoxelEngine.Networking.SessionMode.Client;

            if (_restorePoseTicks > 0 && _rb != null)
            {
                _rb.isKinematic = true;
                _rb.position = _restorePosition;
                _rb.rotation = _restoreRotation;
                transform.SetPositionAndRotation(_restorePosition, _restoreRotation);
                if (_restoreGroundClearanceTicks > 0)
                {
                    ResolvePersistentGroundClearance();
                    _restoreGroundClearanceTicks--;
                }
                _restorePoseTicks--;
                if (_restorePoseTicks == 0 && !drivenRemotely)
                {
                    _rb.isKinematic = false;
                    _rb.linearVelocity = _restoreVelocity;
                    _rb.angularVelocity = _restoreAngularVelocity;
                }
                return;
            }

            // Belt-and-braces: generated/loaded grids should never use Unity's built-in
            // gravity because this class applies planet gravity manually.
            if (_rb != null) _rb.useGravity = false;

            GroundedWheelCount = 0;
            foreach (var block in AllBlocks)
                if (block is GridWheel wheel && wheel.Enabled && wheel.IsGrounded) GroundedWheelCount++;
            if (WheelParkingBrake && (WheelAutopilot == null || !WheelAutopilot.isActiveAndEnabled)
                && IsControlled && ThrustInput.sqrMagnitude > 0.01f)
                WheelParkingBrake = false;
            if (WheelAutopilot != null && WheelAutopilot.isActiveAndEnabled)
                WheelAutopilot.TickControl(Time.fixedDeltaTime);
            var localNavigation = GetComponent<IndustrialWorld.Navigation.LocalRoutePilot>();
            if (localNavigation != null && localNavigation.isActiveAndEnabled)
                localNavigation.TickControl(Time.fixedDeltaTime);
            UpdatePower();
            if (localNavigation != null && localNavigation.IsActive && !HasPower)
                localNavigation.Stop("Power lost; control released. Water vessels coast.");
            if (WheelAutopilot != null && WheelAutopilot.IsDriving && !HasPower)
                WheelAutopilot.Park("Power unavailable; wheels braking. Re-engage explicitly.");
            _touchingIce = DetectIceContact();
            if (_touchingIce) _lastIceContactTime = Time.time;
            UpdateThrust();
            ApplyAtmosphericDrag();
            ApplyWeatherWind();
            UpdateDampeners();
            UpdateWheels();
            ApplyGravity();
            StabilizeGroundAlignment();
            if (_restoreGroundClearanceTicks > 0)
            {
                ResolvePersistentGroundClearance();
                _restoreGroundClearanceTicks--;
            }

            // Only feed real controlled thrust acceleration (never subtract planet gravity while
            // parked or station-keeping, which previously injected a fake 1.35 G shake continuously).
            if (_rb != null && IsControlled)
            {
                Vector3 acceleration = HasManualThrustInput()
                    ? (_rb.linearVelocity - _prevVelocity) / Time.fixedDeltaTime
                    : Vector3.zero;
                VoxelEngine.Player.CameraFeedback.Impulse(acceleration);
                _prevVelocity = _rb.linearVelocity;
            }
            else if (_rb != null)
            {
                _prevVelocity = _rb.linearVelocity;
            }
        }

        private void Update()
        {
            RefreshContentMass();
        }

        private Vector3 CurrentGravityAcceleration()
        {
            // Use the radial gravity system when a celestial body is active.
            // GravityProvider.GetGravity() returns the proper toward-core vector
            // with inverse-square falloff for spherical planets.
            if (GravityProvider.IsRadial)
            {
                return GravityProvider.GetGravity(transform.position) * Mathf.Max(0f, gravityScale);
            }
            // Flat-world fallback: classic downward gravity with atmosphere falloff.
            return Physics.gravity * AtmosphereManager.GetGravityMultiplier(transform.position) * Mathf.Max(0f, gravityScale);
        }

        /// <summary>
        /// Applies a light, mass-correct aerodynamic drag force only while atmospheric gas exists.
        /// This makes high-altitude coast behaviour naturally transition from air resistance to
        /// inertial vacuum drift without changing the deliberate dampener model.
        /// </summary>
        private void ApplyAtmosphericDrag()
        {
            if (_rb == null || _rb.isKinematic) return;

            AtmosphereSample atmosphere = CurrentAtmosphere;
            if (!atmosphere.HasAtmosphere || atmosphere.AirDensity <= 0.0001f) return;

            // Drag resists the grid's OWN motion through the air. The wind's push is applied
            // separately in ApplyWeatherWind (at a sail centre above the centre of mass, so a
            // gale can heel a hull); folding wind in here as well would double-count it.
            Vector3 relativeVelocity = _rb.linearVelocity;
            float speedSq = relativeVelocity.sqrMagnitude;
            if (speedSq <= 0.0025f) return;

            // A compact block-count area estimate gives every hull a stable drag profile without
            // expensive per-collider projections. ForceMode.Force correctly makes mass matter.
            float cellSize = gridSize.CellSize();
            float baseArea = Mathf.Max(1f, cellSize * cellSize * 0.55f);
            float frontalArea = baseArea * Mathf.Max(1f, BlockCount * 0.32f);
            const float DragCoefficient = 0.85f;
            float dragForce = 0.5f * atmosphere.AirDensity * speedSq * DragCoefficient * frontalArea;
            _rb.AddForce(-relativeVelocity.normalized * dragForce, ForceMode.Force);
        }

        /// <summary>
        /// Weather wind pushing on the hull. A storm shoves anything that is not tied down —
        /// but the force is a real aerodynamic force, so <see cref="ForceMode.Force"/> divides
        /// it by the grid's mass: a light scout skitters across the pad while a loaded freighter
        /// barely leans. Locked landing gear or a docked port anchors the grid completely.
        ///
        /// The force is applied at a sail centre ABOVE the centre of mass, so wind also heels
        /// and slowly weathervanes a hull instead of sliding it like a brick, and a floating
        /// grid additionally rides the wind-driven surface current.
        /// </summary>
        private void ApplyWeatherWind()
        {
            if (_rb == null || _rb.isKinematic) return;
            if (HasStationaryLock()) return;                      // tied down: the storm cannot move it

            var wind = WindField.Instance;
            if (wind == null) return;

            AtmosphereSample atmosphere = CurrentAtmosphere;
            if (!atmosphere.HasAtmosphere || atmosphere.AirDensity <= 0.0001f) return;

            // Wind blows ACROSS the surface: strip the radial component so a gust never
            // lifts or slams a grid straight down on a spherical world.
            Vector3 up = GravityProvider.GetUp(transform.position);
            Vector3 windVelocity = Vector3.ProjectOnPlane(wind.Current, up) * atmosphere.Density01;
            float windSpeed = windVelocity.magnitude;
            if (windSpeed < 0.25f) return;

            Vector3 windDir = windVelocity / windSpeed;
            float cellSize = gridSize.CellSize();

            // Sail area from the block budget — the same stable estimate the drag model uses,
            // so a big ship catches proportionally more wind than a two-block hopper.
            float sailArea = Mathf.Max(1f, cellSize * cellSize * 0.32f) * Mathf.Max(1f, BlockCount * 0.26f);
            const float SailCoefficient = 0.9f;
            float force = 0.5f * atmosphere.AirDensity * windSpeed * windSpeed * SailCoefficient * sailArea;

            // Hard ceiling at a fraction of the grid's weight: weather can rock, drag and drift
            // a ship, but a gust must never fling one into orbit.
            force = Mathf.Min(force, _rb.mass * 4.5f);

            Vector3 sailCentre = _rb.worldCenterOfMass + up * (cellSize * 0.55f);
            _rb.AddForceAtPosition(windDir * force, sailCentre, ForceMode.Force);

            // Gust buffeting: a light, bounded torque so a parked ship visibly shivers and
            // slowly weathervanes in a storm instead of standing perfectly still.
            float gust = Mathf.Clamp01((windSpeed - 4f) / 12f);
            if (gust > 0.001f)
            {
                Vector3 buffet = Vector3.Cross(up, windDir) * (force * cellSize * 0.05f * gust);
                _rb.AddTorque(buffet, ForceMode.Force);
            }

            // Floating grids also ride the wind-driven surface current — this is what makes a
            // moored-but-unlocked boat drift downwind on a stormy sea.
            float submergence = VoxelEngine.Maritime.WaterProbeSystem.GetSubmergence(
                _rb.worldCenterOfMass - up * (cellSize * 0.5f), cellSize * 0.6f);
            if (submergence > 0.05f)
            {
                float current = Mathf.Min(force * 0.6f * submergence, _rb.mass * 2.5f);
                _rb.AddForce(windDir * current, ForceMode.Force);
            }
        }

        /// <summary>Is a human pushing keys right now? Public because the autopilot has to answer the
        /// same question the dampeners do, and a second copy of that rule is how a ship ends up fighting
        /// its own pilot.</summary>
        public bool HasManualThrustInput()
        {
            return IsControlled && ThrustInput.sqrMagnitude > 0.01f;
        }

        private bool DetectIceContact()
        {
            Vector3 up = GravityProvider.GetUp(transform.position);
            int sampled = 0;
            foreach (var block in AllBlocks)
            {
                if (block == null) continue;
                sampled++;
                if (IceFrictionUtility.IsIceBelow(block.transform.position + up * 0.15f, up,
                        Mathf.Max(block.EffectiveCellSize * 0.75f, 0.75f)))
                    return true;
                if (sampled >= 16) break; // deterministic cheap sample cap for large ships
            }
            return IceFrictionUtility.IsIceBelow(transform.position + up * 0.15f, up, 1.25f);
        }

        private bool IsRecoveringFromIceContact()
        {
            return Time.time - _lastIceContactTime <= IceContactGravityGrace;
        }

        /// <summary>
        /// An occupied cockpit's dampeners are an explicit station-keeping command:
        /// no translation input means cancel the entire velocity vector, even on a
        /// planet. This is intentionally separate from unpiloted/hover authority.
        /// </summary>
        private bool ShouldPilotDampenerHold()
        {
            return DampenersOn && IsControlled && !HasManualThrustInput();
        }

        private bool ShouldDampenerHoldHover()
        {
            // A grid that has just skidded/tilted off ice must keep falling back
            // toward the planet. Hover-hold dampeners cancelling gravity here made
            // tilted grids drift upward and hang in the air.
            if (IsRecoveringFromIceContact()) return false;
            return DampenersOn && !HasManualThrustInput() && HasHoverAuthority();
        }

        private bool HasHoverAuthority()
        {
            Vector3 gravity = CurrentGravityAcceleration();
            if (gravity.sqrMagnitude < 0.0001f || _rb == null) return false;

            Vector3 antiGravity = -gravity.normalized;
            float availableLift = 0f;
            foreach (var block in AllBlocks)
            {
                if (block is not GridThruster thruster || !thruster.Enabled || !thruster.IsOperational) continue;
                float alignment = Vector3.Dot(thruster.PushDirection.normalized, antiGravity);
                if (alignment <= 0.35f) continue;

                float environmentalAuthority = thruster.thrusterType == ThrusterType.Atmospheric
                    ? thruster.AtmosphericEfficiency
                    : 1f;
                availableLift += thruster.maxThrustN * environmentalAuthority * alignment;
            }

            // Do not let a barely-operating atmospheric engine claim magical hover at
            // high altitude. A small reserve prevents an exact-force threshold from jittering.
            float requiredLift = _rb.mass * gravity.magnitude * 1.03f;
            return availableLift >= requiredLift;
        }

        /// <summary>True if a landing gear or docking port already owns a hard stationary lock.</summary>
        private bool HasStationaryLock()
        {
            foreach (var block in AllBlocks)
            {
                if (block is GridLandingGear gear && gear.IsLocked) return true;
                if (block is GridDockingPort dock && dock.IsDocked) return true;
            }
            return false;
        }

        /// <summary>
        /// Checks stored electricity/hydrogen or live generation for autonomous
        /// dampeners. An unpowered, fuel-less abandoned ship intentionally drifts.
        /// </summary>
        public bool HasAutonomousDampenerEnergy()
        {
            if (PowerGenerated > 0.01f) return true;
            foreach (var block in AllBlocks)
            {
                switch (block)
                {
                    case GridBattery battery when battery.storedWh > 0.1f:
                        return true;
                    case GridGasTank tank when tank.gasType == Gas.GasType.Hydrogen && tank.stored > 0.1f:
                        return true;
                    case GridHydrogenEngine hydrogenEngine when hydrogenEngine.internalHydrogen > 0.1f:
                        return true;
                    case GridH2O2Generator h2o2 when h2o2.h2Stored > 0.1f:
                        return true;
                }
            }
            return false;
        }

        /// <summary>Stops a restored ship from retaining stale saved drift when its dampeners have energy.</summary>
        public void StabilizeRestoredVelocityIfPossible()
        {
            if (_rb == null || _rb.isKinematic || !DampenersOn || HasStationaryLock() || !HasAutonomousDampenerEnergy()) return;
            _restoreVelocity = Vector3.zero;
            _restoreAngularVelocity = Vector3.zero;
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
        }

        private void ApplyGravity()
        {
            if (_rb == null) return;

            // A seated pilot's dampeners explicitly hold station: no translation input
            // means no gravity-axis drift on planets and no residual drift in space.
            if (ShouldPilotDampenerHold() || ShouldDampenerHoldHover()) return;

            Vector3 gravity = CurrentGravityAcceleration();
            if (IsRecoveringFromIceContact() && !IsControlled)
                gravity *= IceRecoveryGravityMultiplier;
            _rb.AddForce(gravity, ForceMode.Acceleration);
        }

        private readonly List<Vector3Int> _footprintScratch = new(8);

        // ── Block Management ────────────────────────────────────────
        public bool CanPlace(Vector3Int gridPos) => !_occupiedCells.ContainsKey(gridPos);

        /// <summary>Collects all rotated non-anchor cell offsets occupied by a multi-cell block.</summary>
        public static void CollectAdditionalFootprintOffsets(GridBlock block, Quaternion localRotation, List<Vector3Int> offsets)
        {
            if (offsets == null) return;
            offsets.Clear();
            if (block == null) return;

            if (block is GridWindowBlock window
                && GridWindowBlock.TryGetAdditionalFootprintOffset((int)window.windowShape, localRotation, out Vector3Int extra))
            {
                offsets.Add(extra);
            }
            else if (block is GridCockpit cockpit)
            {
                CockpitShellBuilder.AppendAdditionalFootprintOffsets(cockpit.shellStyle, localRotation, offsets);
            }
            else if (block is VoxelEngine.Maritime.GridCustomEngine customEngine)
            {
                VoxelEngine.Maritime.GridEngineWorks.AppendFootprintOffsets(customEngine.Scale, localRotation, offsets);
            }
        }

        /// <summary>Whether every cell in a proposed block footprint is clear.</summary>
        public bool CanPlaceFootprint(Vector3Int anchor, bool hasAdditionalCell, Vector3Int additionalOffset)
            => CanPlace(anchor) && (!hasAdditionalCell || CanPlace(anchor + additionalOffset));

        /// <summary>Whether anchor plus all extra footprint offsets are clear.</summary>
        public bool CanPlaceOffsets(Vector3Int anchor, IReadOnlyList<Vector3Int> extraOffsets)
        {
            if (!CanPlace(anchor)) return false;
            if (extraOffsets == null) return true;
            for (int i = 0; i < extraOffsets.Count; i++)
                if (!CanPlace(anchor + extraOffsets[i])) return false;
            return true;
        }

        /// <summary>True if any face-neighbour of this cell is occupied.</summary>
        public bool HasNeighbor(Vector3Int gridPos)
        {
            if (_blocks.Count == 0) return true; // first block always "connects"
            for (int i = 0; i < SixNeighbours.Length; i++)
                if (_occupiedCells.ContainsKey(gridPos + SixNeighbours[i])) return true;
            return false;
        }

        /// <summary>A multi-cell placement connects if any face of any footprint cell
        /// touches the existing structure.</summary>
        public bool HasNeighborForFootprint(Vector3Int anchor, bool hasAdditionalCell, Vector3Int additionalOffset)
        {
            if (_blocks.Count == 0) return true;
            if (HasNeighbor(anchor)) return true;
            return hasAdditionalCell && HasNeighbor(anchor + additionalOffset);
        }

        /// <summary>True if anchor or any extra footprint cell touches an existing block.</summary>
        public bool HasNeighborForOffsets(Vector3Int anchor, IReadOnlyList<Vector3Int> extraOffsets)
        {
            if (_blocks.Count == 0) return true;
            if (HasNeighbor(anchor)) return true;
            if (extraOffsets == null) return false;
            for (int i = 0; i < extraOffsets.Count; i++)
                if (HasNeighbor(anchor + extraOffsets[i])) return true;
            return false;
        }

        /// <summary>Tests the anchor and rotated extra cells for this block.</summary>
        public bool CanPlaceBlock(Vector3Int anchor, GridBlock block, Quaternion localRotation)
        {
            if (block == null || !CanPlace(anchor)) return false;
            CollectAdditionalFootprintOffsets(block, localRotation, _footprintScratch);
            return CanPlaceOffsets(anchor, _footprintScratch);
        }

        public bool TryAddBlock(Vector3Int gridPos, GridBlock block)
            => TryAddBlockInternal(gridPos, block, allowLegacyFootprintOverlap: false);

        /// <summary>Restores a saved block on load without destroying existing pre-17.43 ships
        /// whose blocks may sit adjacent to an upgraded 2x2x2 cockpit's expanded cells.</summary>
        public bool TryAddSavedBlock(Vector3Int gridPos, GridBlock block)
            => TryAddBlockInternal(gridPos, block, allowLegacyFootprintOverlap: true);

        private bool TryAddBlockInternal(Vector3Int gridPos, GridBlock block, bool allowLegacyFootprintOverlap)
        {
            if (block == null) return false;
            Quaternion localRotation = Quaternion.Inverse(transform.rotation) * block.transform.rotation;
            if (allowLegacyFootprintOverlap)
            {
                if (_blocks.ContainsKey(gridPos)) return false;
            }
            else if (!CanPlaceBlock(gridPos, block, localRotation))
            {
                return false;
            }

            _blocks[gridPos] = block;
            block.GridPos = gridPos;
            block.Grid = this;

            block.transform.SetParent(transform, true);
            float cs = gridSize.CellSize();
            block.transform.localPosition = new Vector3(gridPos.x, gridPos.y, gridPos.z) * cs;
            RegisterBlockFootprint(block, gridPos, block.transform.localRotation, allowLegacyFootprintOverlap);
            // Rotation is handled by the caller; do not reset localRotation here.

            if (block.GetComponentInChildren<Collider>(true) == null)
            {
                var box = block.gameObject.AddComponent<BoxCollider>();
                box.size = Vector3.one * cs;
            }

            RecalculateMass();
            block.OnPlaced();

            // Notify the maritime propulsion graph that the ship changed
            // (it lazily rebuilds next FixedUpdate — zero per-block work).
            NotifyMaritimeDirty();
            // A newly placed parallel shaft may sit inside an existing mechanical
            // belt run and therefore become an additional live take-off point.
            GetComponent<VoxelEngine.Maritime.MechanicalBeltNetwork>()?.NotifyGridTopologyChanged();
            // Tell pipe visuals the topology changed so they rebuild their arms
            // (event-driven — no continuous polling).
            VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(block.transform.position);
            // A new hull block can close (or open) a sealed compartment.
            GetComponent<VoxelEngine.Pressure.GridPressureSystem>()?.MarkDirty();
            // 14.29.0: a block a CLIENT just placed must reach the host - silent
            // everywhere else, including while a remote record is being applied.
            if (!allowLegacyFootprintOverlap)
                VoxelEngine.Networking.GridBuildSync.NotifyLocalPlaced(this, block);
            return true;
        }

        /// <summary>Compatibility wrapper for existing non-interactive callers.</summary>
        public void AddBlock(Vector3Int gridPos, GridBlock block)
        {
            if (!TryAddBlock(gridPos, block))
                Debug.LogWarning($"[Grid] Refused block '{(block != null ? block.name : "null")}' at occupied cell {gridPos}.");
        }

        private void RegisterBlockFootprint(GridBlock block, Vector3Int anchor, Quaternion localRotation,
            bool preserveExistingCanonicalBlocks = false)
        {
            if (block == null) return;
            _occupiedCells[anchor] = block;
            CollectAdditionalFootprintOffsets(block, localRotation, _footprintScratch);
            for (int i = 0; i < _footprintScratch.Count; i++)
            {
                Vector3Int cell = anchor + _footprintScratch[i];
                if (preserveExistingCanonicalBlocks && _blocks.ContainsKey(cell))
                    continue;
                _occupiedCells[cell] = block;
            }
        }

        private void UnregisterBlockFootprint(GridBlock block, Vector3Int anchor)
        {
            if (_occupiedCells.TryGetValue(anchor, out var anchorBlock) && anchorBlock == block)
                _occupiedCells.Remove(anchor);
            CollectAdditionalFootprintOffsets(block, block.transform.localRotation, _footprintScratch);
            for (int i = 0; i < _footprintScratch.Count; i++)
            {
                Vector3Int occupied = anchor + _footprintScratch[i];
                if (_occupiedCells.TryGetValue(occupied, out var extraBlock) && extraBlock == block)
                    _occupiedCells.Remove(occupied);
            }
        }

        public void RemoveBlock(Vector3Int gridPos)
        {
            if (!_occupiedCells.TryGetValue(gridPos, out var block) || block == null) return;
            Vector3Int anchor = block.GridPos;
            if (!_blocks.ContainsKey(anchor)) return;

            Vector3 formerPosition = block.transform.position;
            _blocks.Remove(anchor);
            UnregisterBlockFootprint(block, anchor);
            block.OnRemoved();
            Destroy(block.gameObject);
            RecalculateMass();

            NotifyMaritimeDirty();
            // Remove belt links whose pulley was just dismantled and refresh any
            // remaining belt take-offs before the next drivetrain graph rebuild.
            GetComponent<VoxelEngine.Maritime.MechanicalBeltNetwork>()?.NotifyGridTopologyChanged();
            VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(formerPosition);
            // 14.29.0: a removal a CLIENT performed must reach the host. Fired
            // before the empty-hull teardown below so the id is still resolvable.
            VoxelEngine.Networking.GridBuildSync.NotifyLocalRemoved(this, anchor, false, default);

            // Removing a wall can breach a room — re-solve pressure.
            GetComponent<VoxelEngine.Pressure.GridPressureSystem>()?.MarkDirty();

            if (_blocks.Count == 0 && (PrecisionAttachments == null || PrecisionAttachments.Count == 0))
            {
                Destroy(gameObject);
                return;
            }

            // 14.60.0 - structural integrity: a removal may have cut blocks loose
            // from the hull. 14.63.0 - disconnected islands no longer get dismantled:
            // they BREAK OFF as their own grid, keeping their blocks and momentum.
            if (!_pruningIslands) PruneDisconnectedIslands();
        }

        // Re-entry guard: island pruning removes blocks through RemoveBlock itself.
        private bool _pruningIslands;

        private static readonly Vector3Int[] SixNeighbours =
        {
            new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0),
            new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)
        };

        /// <summary>Flood-fills the block lattice (6-neighbour) after a removal.
        /// Every component not connected to the main hull BREAKS OFF AS ITS OWN GRID
        /// (14.63.0) - cut a bridge block and both halves keep existing, each with its
        /// own physics, the severed piece leaving with the velocity it had as part of
        /// the hull. The component that keeps THIS grid's identity is the one holding
        /// a cockpit; without one, the largest. Clients never split locally: their
        /// hulls are kinematic copies of the host's - the authoritative split happens
        /// on the host and arrives as the usual structure records (the changed
        /// original plus a brand-new hull).</summary>
        internal void PruneDisconnectedIslands()
        {
            if (VoxelEngine.Networking.NetworkSession.Mode == VoxelEngine.Networking.SessionMode.Client) return;
            if (_blocks.Count <= 1)
            {
                if (_blocks.Count == 0) PruneDisconnectedPrecisionIslands();
                return;
            }

            var remaining = new HashSet<Vector3Int>(_blocks.Keys);
            var components = new List<List<Vector3Int>>();
            var stack = new Stack<Vector3Int>();
            while (remaining.Count > 0)
            {
                var comp = new List<Vector3Int>();
                var e = remaining.GetEnumerator(); e.MoveNext();
                Vector3Int seed = e.Current;
                remaining.Remove(seed);
                stack.Push(seed);
                while (stack.Count > 0)
                {
                    Vector3Int cell = stack.Pop();
                    if (!_blocks.TryGetValue(cell, out var current) || current == null) continue;
                    comp.Add(cell);

                    CollectAdditionalFootprintOffsets(current, current.transform.localRotation, _footprintScratch);
                    for (int footprintIndex = 0; footprintIndex <= _footprintScratch.Count; footprintIndex++)
                    {
                        Vector3Int occupied = footprintIndex == 0 ? cell : cell + _footprintScratch[footprintIndex - 1];
                        for (int i = 0; i < SixNeighbours.Length; i++)
                        {
                            Vector3Int neighbourCell = occupied + SixNeighbours[i];
                            if (!_occupiedCells.TryGetValue(neighbourCell, out var neighbour) || neighbour == null
                                || neighbour == current)
                                continue;
                            Vector3Int neighbourAnchor = neighbour.GridPos;
                            if (remaining.Remove(neighbourAnchor)) stack.Push(neighbourAnchor);
                        }
                    }
                }
                components.Add(comp);
            }
            if (components.Count <= 1) return;

            int keep = SelectPrimaryIslandIndex(components);

            int broken = 0;
            int newGrids = 0;
            _pruningIslands = true;
            try
            {
                for (int c = 0; c < components.Count; c++)
                {
                    if (c == keep) continue;
                    var island = SplitIslandIntoGrid(components[c]);
                    if (island != null)
                    {
                        newGrids++;
                        broken += island.BlockCount;
                        island.EnsureDynamicAfterSplit();
                        VoxelEngine.Networking.GridBuildSync.NotifyHostGridChanged(island);
                    }
                }
            }
            finally { _pruningIslands = false; }

            if (newGrids > 0)
            {
                RecalculateMass();
                EnsureDynamicAfterSplit();
                VoxelEngine.Networking.GridBuildSync.NotifyHostGridChanged(this);
                if (!VoxelEngine.Networking.NetworkSession.IsDedicated)
                    VoxelEngine.UI.BuildFeedbackHud.Show("Structural Integrity",
                        newGrids == 1
                            ? (broken == 1 ? "1 block broke off as its own grid"
                                           : $"{broken} blocks broke off as their own grid")
                            : $"{broken} blocks broke off as {newGrids} separate grids",
                        null, new Color(1f, 0.7f, 0.25f));
            }
        }

        private int SelectPrimaryIslandIndex(List<List<Vector3Int>> components)
        {
            Vector3 up = GravityProvider.GetUp(transform.position);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            else up.Normalize();

            int bestIndex = 0;
            long bestScore = long.MinValue;
            float bestLowestAltitude = float.PositiveInfinity;

            for (int c = 0; c < components.Count; c++)
            {
                var comp = components[c];
                bool hasLock = false;
                bool hasCockpit = false;
                bool touchesGround = false;
                float lowestAlt = float.PositiveInfinity;

                for (int i = 0; i < comp.Count; i++)
                {
                    var b = GetBlock(comp[i]);
                    if (b == null) continue;
                    if (b is GridLandingGear gear && gear.IsLocked) hasLock = true;
                    if (b is GridDockingPort dock && dock.IsDocked) hasLock = true;
                    if (b.GetComponentInChildren<GridCockpit>() != null) hasCockpit = true;

                    Vector3 worldPos = b.transform.position;
                    float alt = Vector3.Dot(worldPos, up);
                    if (alt < lowestAlt) lowestAlt = alt;

                    if (!touchesGround && IsBlockTouchingWorldGround(b, up))
                        touchesGround = true;
                }

                long score = (long)comp.Count;
                if (touchesGround) score += 10_000L;
                if (hasCockpit) score += 100_000L;
                if (hasLock) score += 1_000_000L;

                if (score > bestScore || (score == bestScore && lowestAlt < bestLowestAltitude - 0.01f))
                {
                    bestScore = score;
                    bestLowestAltitude = lowestAlt;
                    bestIndex = c;
                }
            }

            return bestIndex;
        }

        private bool IsBlockTouchingWorldGround(GridBlock block, Vector3 up)
        {
            if (block == null) return false;
            float cs = Mathf.Max(0.25f, block.EffectiveCellSize);
            Vector3 origin = block.transform.position;
            float dist = cs * 0.72f;
            int hits = Physics.RaycastNonAlloc(origin, -up, s_restoreGroundHits, dist, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
            {
                var col = s_restoreGroundHits[i].collider;
                if (col == null || !col.enabled) continue;
                if (col.transform.IsChildOf(transform)) continue;
                if (col.GetComponentInParent<GridEntity>() != null) continue;
                if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(col, transform)) continue;
                var rb = col.attachedRigidbody;
                if (rb != null && !rb.isKinematic) continue;
                return true;
            }
            return false;
        }

        internal void EnsureDynamicAfterSplit()
        {
            if (_rb == null) return;
            if (VoxelEngine.Networking.NetworkSession.Mode == VoxelEngine.Networking.SessionMode.Client) return;

            bool hasLock = HasStationaryLock();
            if (!hasLock)
            {
                // Clean up any orphaned FixedJoint if the locked gear/dock was split onto another island.
                var joints = GetComponents<FixedJoint>();
                for (int i = 0; i < joints.Length; i++)
                    if (joints[i] != null) Destroy(joints[i]);

                var bogie = GetComponent<GridRailBogie>();
                var rails = GetComponent<VoxelEngine.Cosmos.OrbitalRails>();
                bool onRailOrOrbit = (bogie != null && bogie.IsOnRails) || (rails != null && rails.IsOnRails);
                if (!onRailOrOrbit)
                {
                    _rb.isKinematic = false;
                    _rb.WakeUp();
                }
            }
        }

        private void PruneDisconnectedPrecisionIslands()
        {
            var layer = PrecisionAttachments;
            if (layer == null || layer.Count <= 1) return;

            var remaining = new HashSet<Vector3Int>();
            foreach (var kv in layer.Blocks)
                if (kv.Value != null) remaining.Add(kv.Key);
            if (remaining.Count <= 1) return;

            var components = new List<List<Vector3Int>>();
            var stack = new Stack<Vector3Int>();
            while (remaining.Count > 0)
            {
                var comp = new List<Vector3Int>();
                var e = remaining.GetEnumerator(); e.MoveNext();
                Vector3Int seed = e.Current;
                remaining.Remove(seed);
                stack.Push(seed);
                while (stack.Count > 0)
                {
                    Vector3Int cell = stack.Pop();
                    comp.Add(cell);
                    for (int i = 0; i < SixNeighbours.Length; i++)
                    {
                        Vector3Int nb = cell + SixNeighbours[i];
                        if (remaining.Remove(nb)) stack.Push(nb);
                    }
                }
                components.Add(comp);
            }
            if (components.Count <= 1) return;

            Vector3 up = GravityProvider.GetUp(transform.position);
            if (up.sqrMagnitude < 0.0001f) up = Vector3.up;
            else up.Normalize();

            int keep = 0;
            long bestScore = long.MinValue;
            for (int c = 0; c < components.Count; c++)
            {
                var comp = components[c];
                bool touchesGround = false;
                for (int i = 0; i < comp.Count; i++)
                {
                    var b = layer.GetBlock(comp[i]);
                    if (b != null && IsBlockTouchingWorldGround(b, up)) { touchesGround = true; break; }
                }
                long score = comp.Count + (touchesGround ? 10_000L : 0L);
                if (score > bestScore) { bestScore = score; keep = c; }
            }

            _pruningIslands = true;
            try
            {
                for (int c = 0; c < components.Count; c++)
                {
                    if (c == keep) continue;
                    var island = SplitPrecisionIslandIntoGrid(layer, components[c]);
                    if (island != null)
                    {
                        island.EnsureDynamicAfterSplit();
                        VoxelEngine.Networking.GridBuildSync.NotifyHostGridChanged(island);
                    }
                }
            }
            finally { _pruningIslands = false; }

            RecalculateMass();
            EnsureDynamicAfterSplit();
            VoxelEngine.Networking.GridBuildSync.NotifyHostGridChanged(this);
        }

        private GridEntity SplitPrecisionIslandIntoGrid(GridPrecisionAttachmentLayer sourceLayer, List<Vector3Int> precisionCells)
        {
            if (sourceLayer == null || precisionCells == null || precisionCells.Count == 0) return null;
            Vector3Int baseCell = precisionCells[0];
            float smallSize = GridSize.Small.CellSize();
            Vector3 islandWorldPos = transform.TransformPoint((Vector3)baseCell * smallSize);
            Quaternion islandWorldRot = transform.rotation;

            var island = Create(islandWorldPos, GridSize.Large, islandWorldRot);
            island.ownerId = ownerId ?? "";
            island.accessMode = accessMode;
            island.gravityScale = gravityScale;
            island.DampenersOn = DampenersOn;
            var targetLayer = island.gameObject.AddComponent<GridPrecisionAttachmentLayer>();

            int moved = 0;
            for (int i = 0; i < precisionCells.Count; i++)
            {
                if (!sourceLayer.TryDetachBlockForSplit(precisionCells[i], out var block) || block == null) continue;
                Vector3Int relCell = precisionCells[i] - baseCell;
                Quaternion localRot = block.transform.localRotation;
                targetLayer.AttachSplitBlock(relCell, Vector3Int.zero, block, localRot);
                moved++;
            }
            if (moved == 0) { Destroy(island.gameObject); return null; }

            Physics.SyncTransforms();
            island.RecalculateMass();
            IgnoreSeamCollisions(island);
            if (_rb != null && !_rb.isKinematic && island.Body != null)
            {
                bool parentAtRest = _rb.linearVelocity.sqrMagnitude < 0.0025f
                                    && _rb.angularVelocity.sqrMagnitude < 0.0004f;
                if (!parentAtRest)
                {
                    island.Body.linearVelocity = _rb.GetPointVelocity(island.Body.worldCenterOfMass);
                    island.Body.angularVelocity = _rb.angularVelocity;
                }
            }
            if (island.Body != null) island.Body.WakeUp();
            return island;
        }

        /// <summary>Moves one disconnected component of blocks onto a brand-new
        /// GridEntity that shares this grid's frame (same origin, same rotation, same
        /// cell coordinates), so every block keeps its exact world pose - no popping,
        /// no re-snapping. The new hull inherits velocity at its own centre of mass
        /// (spin lever arm included) plus the hull's angular velocity: a severed bow
        /// keeps sailing, it does not freeze in space.</summary>
        private GridEntity SplitIslandIntoGrid(List<Vector3Int> cells)
        {
            // Use the first actual block cell in the island as the new grid's origin,
            // and initialize the Rigidbody with transform.rotation BEFORE adding
            // components so _rb.rotation and transform.rotation are identical from birth.
            Vector3Int baseCell = cells[0];
            float cellSize = gridSize.CellSize();
            Vector3 islandWorldPos = transform.TransformPoint((Vector3)baseCell * cellSize);
            Quaternion islandWorldRot = transform.rotation;

            var island = Create(islandWorldPos, gridSize, islandWorldRot);
            island.ownerId = ownerId ?? "";
            island.accessMode = accessMode;
            island.gravityScale = gravityScale;
            island.DampenersOn = DampenersOn;

            var cellSet = new HashSet<Vector3Int>(cells);
            int moved = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                if (!_blocks.TryGetValue(cells[i], out var block) || block == null) continue;
                Vector3Int cell = cells[i] - baseCell;
                Quaternion localRot = block.transform.localRotation;
                UnregisterBlockFootprint(block, cells[i]);
                _blocks.Remove(cells[i]);
                island._blocks[cell] = block;
                block.GridPos = cell;
                block.Grid = island;
                block.transform.SetParent(island.transform, false);
                block.transform.localPosition = (Vector3)cell * cellSize;
                block.transform.localRotation = localRot;
                island.RegisterBlockFootprint(block, cell, localRot);
                moved++;
            }
            if (moved == 0) { Destroy(island.gameObject); return null; }

            // Also move any precision attachments hosted on the split structural cells.
            var sourcePrecision = PrecisionAttachments;
            if (sourcePrecision != null && sourcePrecision.Count > 0)
            {
                List<Vector3Int> precisionToMove = null;
                foreach (var kv in sourcePrecision.Blocks)
                {
                    if (kv.Value != null && cellSet.Contains(kv.Value.PrecisionHostGridPos))
                        (precisionToMove ??= new List<Vector3Int>()).Add(kv.Key);
                }
                if (precisionToMove != null)
                {
                    var targetPrecision = island.GetComponent<GridPrecisionAttachmentLayer>()
                        ?? island.gameObject.AddComponent<GridPrecisionAttachmentLayer>();
                    int ratio = Mathf.RoundToInt(gridSize.CellSize() / GridSize.Small.CellSize());
                    Vector3Int precisionBaseOffset = baseCell * ratio;
                    for (int i = 0; i < precisionToMove.Count; i++)
                    {
                        Vector3Int pCell = precisionToMove[i];
                        if (!sourcePrecision.TryDetachBlockForSplit(pCell, out var pBlock) || pBlock == null) continue;
                        Quaternion pLocalRot = pBlock.transform.localRotation;
                        Vector3Int newHost = pBlock.PrecisionHostGridPos - baseCell;
                        targetPrecision.AttachSplitBlock(pCell - precisionBaseOffset, newHost, pBlock, pLocalRot);
                    }
                }
            }

            Physics.SyncTransforms();
            island.RecalculateMass();
            IgnoreSeamCollisions(island);

            // The same subsystem notifications any topology change performs, on BOTH hulls.
            NotifyMaritimeDirty();
            island.NotifyMaritimeDirty();
            GetComponent<VoxelEngine.Maritime.MechanicalBeltNetwork>()?.NotifyGridTopologyChanged();
            GetComponent<VoxelEngine.Pressure.GridPressureSystem>()?.MarkDirty();
            island.GetComponent<VoxelEngine.Pressure.GridPressureSystem>()?.MarkDirty();
            VoxelEngine.Networks.PipeVisualBuilder.NotifyTopologyChanged(island.transform.position);

            // Conservation of motion across the cut.
            if (_rb != null && !_rb.isKinematic && island.Body != null)
            {
                // 14.64.1 — a cut from a hull at REST stays at rest: residual
                // milli-rad/s wobble on the parent otherwise becomes a visible,
                // never-damped spin on the severed piece in zero-g.
                bool parentAtRest = _rb.linearVelocity.sqrMagnitude < 0.0025f
                                    && _rb.angularVelocity.sqrMagnitude < 0.0004f;
                if (!parentAtRest)
                {
                    island.Body.linearVelocity = _rb.GetPointVelocity(island.Body.worldCenterOfMass);
                    island.Body.angularVelocity = _rb.angularVelocity;
                }
            }
            // A freshly severed piece must immediately obey gravity — never start asleep.
            if (island.Body != null) island.Body.WakeUp();
            return island;
        }

        /// <summary>14.64.2 — the cut seam must not SHOVE. Freshly split colliders
        /// spawn in exact face contact with the parent blocks they were severed
        /// from, and PhysX answers that contact with a depenetration impulse; in
        /// zero-g one impulse is a spin that never damps — the "severed piece
        /// slowly rotates" bug survived every velocity fix because velocity was
        /// never the source. Collisions across the seam stay off for a short grace
        /// window while the pieces drift apart; everything else collides normally.</summary>
        private void IgnoreSeamCollisions(GridEntity island)
        {
            if (island == null) return;
            // Only ignore colliders that are in immediate face contact (within 4 cm)
            // at the moment of the split. Expanding by 1.2 * CellSize reached across
            // the 1-cell gap of a ground-out block and disabled collision with the
            // remaining blocks below, causing the cut-off piece to fall through the
            // parent grid and get shoved sideways.
            var islandCols = island.GetComponentsInChildren<Collider>(true);
            if (islandCols.Length == 0) return;
            Bounds seam = islandCols[0].bounds;
            for (int i = 1; i < islandCols.Length; i++)
                if (islandCols[i] != null) seam.Encapsulate(islandCols[i].bounds);
            seam.Expand(0.04f);

            var parentCols = GetComponentsInChildren<Collider>(true);
            var pairs = new List<(Collider a, Collider b)>();
            for (int p = 0; p < parentCols.Length; p++)
            {
                var pc = parentCols[p];
                if (pc == null || !pc.bounds.Intersects(seam)) continue;
                Bounds pb = pc.bounds;
                pb.Expand(0.04f);
                for (int i = 0; i < islandCols.Length; i++)
                {
                    var ic = islandCols[i];
                    if (ic == null || !ic.bounds.Intersects(pb)) continue;
                    Physics.IgnoreCollision(ic, pc, true);
                    pairs.Add((ic, pc));
                }
                if (pairs.Count > 8192) break; // the seam region is small; this is a fuse
            }
            if (pairs.Count > 0)
                island.StartCoroutine(RestoreSeamCollisions(pairs));
        }

        private static System.Collections.IEnumerator RestoreSeamCollisions(
            List<(Collider a, Collider b)> pairs)
        {
            // 14.64.3 — re-enabling on a TIMER re-armed the shove: a piece at rest
            // in zero-g is still flush against its old neighbors when the grace
            // expires, and the very first restored contact kicked it spinning
            // again. Each pair now re-enables only once it has genuinely separated
            // (>4 cm of daylight); pairs that stay flush simply stay ignored — a
            // piece resting in its own cut can never be shoved by it.
            var wait = new WaitForSeconds(0.5f);
            yield return wait;
            float deadline = Time.time + 120f;
            while (pairs.Count > 0 && Time.time < deadline)
            {
                for (int i = pairs.Count - 1; i >= 0; i--)
                {
                    var (a, b) = pairs[i];
                    if (a == null || b == null)
                    {
                        pairs.RemoveAt(i);
                        continue;
                    }
                    Vector3 pa = a.bounds.ClosestPoint(b.bounds.center);
                    Vector3 pb = b.bounds.ClosestPoint(pa);
                    if ((pa - pb).sqrMagnitude <= 0.0016f) continue; // still flush
                    if (a.enabled && b.enabled && a.gameObject.activeInHierarchy
                        && b.gameObject.activeInHierarchy)
                        Physics.IgnoreCollision(a, b, false);
                    pairs.RemoveAt(i);
                }
                yield return wait;
            }
        }

        /// <summary>Resolves either an anchor or an occupied footprint alias to its canonical block.</summary>
        public GridBlock GetBlock(Vector3Int gridPos)
        {
            _occupiedCells.TryGetValue(gridPos, out var block);
            return block;
        }

        // ── Maritime propulsion (buoyancy + mechanical network) ───────
        // Lazily cached; null if the ship has no MaritimePropulsionSystem.
        private MaritimePropulsionSystem _maritime;
        /// <summary>The maritime simulation for this ship (null if none attached).</summary>
        public MaritimePropulsionSystem Maritime
        {
            get
            {
                if (_maritime == null) _maritime = GetComponent<MaritimePropulsionSystem>();
                return _maritime;
            }
        }

        /// <summary>Tell the maritime graph the block layout changed (cheap if absent).</summary>
        private void NotifyMaritimeDirty()
        {
            if (_maritime == null) _maritime = GetComponent<MaritimePropulsionSystem>();
            _maritime?.MarkDirty();
        }

        public Vector3Int WorldToGrid(Vector3 worldPos)
        {
            Vector3 local = transform.InverseTransformPoint(worldPos);
            float cs = gridSize.CellSize();
            return new Vector3Int(
                Mathf.RoundToInt(local.x / cs),
                Mathf.RoundToInt(local.y / cs),
                Mathf.RoundToInt(local.z / cs));
        }

        public Vector3 GridToWorld(Vector3Int gridPos)
        {
            float cs = gridSize.CellSize();
            return transform.TransformPoint(new Vector3(gridPos.x, gridPos.y, gridPos.z) * cs);
        }

        /// <summary>
        /// Applies a saved movable-grid pose atomically. Physics stays kinematic for
        /// two fixed ticks while child blocks/colliders finish restoring, preventing
        /// a saved ship from snapping upright or receiving an unwanted torque.
        /// </summary>
        public void RestorePersistentPose(Vector3 position, Quaternion rotation,
            Vector3 velocity, Vector3 angularVelocity, bool applyGroundClearance = true)
        {
            float rotationLengthSqr = rotation.x * rotation.x + rotation.y * rotation.y
                                    + rotation.z * rotation.z + rotation.w * rotation.w;
            if (!IsFiniteQuaternion(rotation) || rotationLengthSqr < 0.0001f)
                rotation = GravityProvider.IsRadial
                    ? GravityProvider.GetSurfaceRotation(position)
                    : Quaternion.identity;
            rotation = rotation.normalized;

            bool isClient = VoxelEngine.Networking.NetworkSession.Mode
                            == VoxelEngine.Networking.SessionMode.Client;

            _restorePosition = position;
            _restoreRotation = rotation;
            _restoreVelocity = velocity;
            _restoreAngularVelocity = angularVelocity;
            _restorePoseTicks = isClient ? 0 : (applyGroundClearance ? 2 : 0);
            _restoreGroundClearanceTicks = (applyGroundClearance && !isClient && !VoxelEngine.Networking.GridSync.IsApplyingRemote) ? 12 : 0;

            transform.SetPositionAndRotation(position, rotation);
            if (_rb != null)
            {
                if (isClient || _restorePoseTicks > 0)
                    _rb.isKinematic = true;
                _rb.position = position;
                _rb.rotation = rotation;
                if (!isClient && _restorePoseTicks == 0 && !_rb.isKinematic)
                {
                    _rb.linearVelocity = velocity;
                    _rb.angularVelocity = angularVelocity;
                }
            }
        }

        /// <summary>
        /// Probes during the short post-load window after a saved grid's blocks and
        /// colliders have been recreated. It preserves the saved pose while lifting
        /// interpenetration out of the supporting terrain/dock before the grid settles
        /// visibly into the ground.
        /// </summary>
        public void ResolvePersistentGroundClearance()
        {
            if (_rb == null || BlockCount <= 0) return;
            if (VoxelEngine.Networking.NetworkSession.Mode == VoxelEngine.Networking.SessionMode.Client) return;
            if (VoxelEngine.Networking.GridSync.IsApplyingRemote) return;

            Vector3 posePosition = _restorePoseTicks > 0 ? _restorePosition : _rb.position;
            Vector3 up = GravityProvider.GetUp(posePosition);
            if (up.sqrMagnitude < 0.0001f)
                up = Physics.gravity.sqrMagnitude > 0.0001f ? -Physics.gravity.normalized : Vector3.up;
            else
                up.Normalize();

            Physics.SyncTransforms();
            float desiredClearance = Mathf.Max(0.025f, gridSize.CellSize() * 0.015f);
            // A restored large-grid hull can be more than half a cell below its saved
            // support point. Allow that correction, but still reject a lift approaching
            // a full cell so an unrelated raycast cannot teleport the grid.
            float maxLift = Mathf.Max(0.15f, gridSize.CellSize() * 0.85f);
            float neededLift = 0f;

            // The old 64-ray cap was applied in block insertion order. On a large grid,
            // that often meant probing upper machinery before ever reaching the parked
            // hull. Find the bottom block band first, then spend the same bounded ray
            // budget there.
            float lowestBlockBottom = float.PositiveInfinity;
            foreach (var block in AllBlocks)
            {
                if (block == null) continue;
                float cellSize = Mathf.Max(0.05f, block.EffectiveCellSize);
                float blockBottom = Vector3.Dot(block.transform.position, up) - cellSize * 0.5f;
                if (blockBottom < lowestBlockBottom) lowestBlockBottom = blockBottom;
            }
            if (float.IsInfinity(lowestBlockBottom)) return;

            float probeBand = Mathf.Max(0.5f, gridSize.CellSize() * 1.5f);
            int samples = 0;
            foreach (var block in AllBlocks)
            {
                if (block == null) continue;
                float cellSize = Mathf.Max(0.05f, block.EffectiveCellSize);
                float blockBottom = Vector3.Dot(block.transform.position, up) - cellSize * 0.5f;
                if (blockBottom > lowestBlockBottom + probeBand) continue;

                // Large machinery frequently has multiple fitted colliders. Probe all
                // colliders in the lowest hull band, so an upper collider cannot hide a
                // skid/block that is actually entering the ground.
                foreach (var collider in block.GetComponentsInChildren<Collider>(true))
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;

                    Bounds bounds = collider.bounds;
                    float supportExtent = Mathf.Abs(up.x) * bounds.extents.x
                        + Mathf.Abs(up.y) * bounds.extents.y
                        + Mathf.Abs(up.z) * bounds.extents.z;
                    Vector3 origin = bounds.center + up * (supportExtent + cellSize * 0.90f);
                    int hitCount = Physics.RaycastNonAlloc(origin, -up, s_restoreGroundHits,
                        supportExtent + cellSize * 3.0f, ~0, QueryTriggerInteraction.Ignore);

                    float nearestDistance = float.PositiveInfinity;
                    RaycastHit nearest = default;
                    for (int i = 0; i < hitCount; i++)
                    {
                        var hit = s_restoreGroundHits[i];
                        if (hit.collider == null || !hit.collider.enabled) continue;
                        if (hit.collider.transform.IsChildOf(transform)) continue;
                        if (VoxelEngine.Player.PlayerRaycastFilter.IsOwnPlayerCollider(hit.collider, transform)) continue;
                        if (hit.distance >= nearestDistance) continue;
                        nearestDistance = hit.distance;
                        nearest = hit;
                    }
                    if (nearest.collider == null) continue;

                    float bottomAlongUp = Vector3.Dot(bounds.center, up) - supportExtent;
                    float supportAlongUp = Vector3.Dot(nearest.point, up);
                    float clearance = bottomAlongUp - supportAlongUp;
                    if (clearance < desiredClearance)
                        neededLift = Mathf.Max(neededLift, desiredClearance - clearance);

                    if (++samples >= 64) break;
                }
                if (samples >= 64) break;
            }

            if (neededLift <= 0.0005f || neededLift > maxLift) return;
            Vector3 correctedPosition = posePosition + up * neededLift;
            if (_restorePoseTicks > 0) _restorePosition = correctedPosition;
            transform.SetPositionAndRotation(correctedPosition, _restoreRotation);
            _rb.position = correctedPosition;
            _rb.rotation = _restoreRotation;
            // Do not carry a downward contact impulse into the freshly corrected pose.
            if (_restorePoseTicks <= 0)
            {
                float downward = Vector3.Dot(_rb.linearVelocity, -up);
                if (downward > 0f) _rb.linearVelocity += up * downward;
            }
        }

        private static bool IsFiniteQuaternion(Quaternion value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y)
                && !float.IsNaN(value.z) && !float.IsNaN(value.w)
                && !float.IsInfinity(value.x) && !float.IsInfinity(value.y)
                && !float.IsInfinity(value.z) && !float.IsInfinity(value.w);
        }

        /// <summary>
        /// Approximate visual center of the grid (average of all block world positions).
        /// Used by the cockpit third-person camera to pivot around the ship.
        /// </summary>
        public Vector3 GetGridCenter()
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (var block in AllBlocks)
            {
                sum += block.transform.position;
                count++;
            }
            return count > 0 ? sum / count : transform.position;
        }

        /// <summary>Sum of every block's structural mass + its current content mass
        /// (cargo items, stored fluids, ammo). Drives the rigidbody mass so a loaded
        /// ship genuinely flies heavier.</summary>
        public float TotalMass { get; private set; }

        public void RecalculateMass()
        {
            if (_rb == null) return;
            float mass = 0f;
            Vector3 weightedPosSum = Vector3.zero;
            float totalWeightForCOM = 0f;

            foreach (var kv in _blocks)
            {
                if (kv.Value == null) continue;
                float m = Mathf.Max(kv.Value.TotalMass, MinimumRuntimeBlockMass(kv.Value));
                mass += m;
                weightedPosSum += kv.Value.transform.localPosition * m;
                totalWeightForCOM += m;
            }

            var precisionLayer = PrecisionAttachments;
            if (precisionLayer != null)
            {
                foreach (var kv in precisionLayer.Blocks)
                {
                    if (kv.Value == null) continue;
                    float m = Mathf.Max(1f, kv.Value.TotalMass);
                    mass += m;
                    weightedPosSum += kv.Value.transform.localPosition * m;
                    totalWeightForCOM += m;
                }
            }

            TotalMass = mass;
            _rb.mass = Mathf.Max(1f, mass);
            // Center of mass at average block local position prevents tipping on
            // uneven builds and keeps planet-surface alignment stable.
            if (totalWeightForCOM > 0.01f)
                _rb.centerOfMass = weightedPosSum / totalWeightForCOM;
            else
                _rb.centerOfMass = Vector3.zero;
        }

        private float MinimumRuntimeBlockMass(GridBlock block)
        {
            if (block == null) return 1f;
            bool small = gridSize == GridSize.Small;
            if (block is GridArmorBlock) return small ? 450f : 10000f;
            if (block is GridCockpit) return small ? 700f : 12000f;
            if (block is GridCargoContainer) return small ? 900f : 8500f;
            if (block is GridWheel wheel)
            {
                if (wheel.wheelSizeCells >= 5) return 12000f;
                if (wheel.wheelSizeCells >= 3) return 6500f;
                return 3200f;
            }
            return small ? 180f : 2500f;
        }

        // Content mass changes constantly (items dragged in/out, fluids filling).
        // Refresh at a light cadence so the ship's handling reflects its load.
        private float _massTimer;
        private void RefreshContentMass()
        {
            _massTimer += Time.deltaTime;
            if (_massTimer < 0.5f) return;
            _massTimer = 0f;
            RecalculateMass();
        }

        // ── Grid-Wide Power ────────────────────────────────────────
        private void UpdatePower()
        {
            // Power is resolved in one central pass so battery modes become deterministic:
            //   • explicit Discharge batteries can power loads immediately,
            //   • Recharge / Auto batteries can absorb genuine surplus,
            //   • a Discharge battery can intentionally feed a Recharge / Auto battery.
            //
            // MaritimePropulsionSystem runs before this method ([DefaultExecutionOrder(-20)])
            // so maritime generators' ApplyResults() has written GeneratedWatts/CurrentRPM
            // and the MaritimePropulsionSystem.ElectricityGenerated/ElectricityDemand totals
            // reflect the latest mechanical-simulation tick.
            float generatedWatts = 0f;
            float consumedWatts = 0f;
            float maxRequiredWatts = 0f;
            float h2Cap = 0f;
            float h2Stored = 0f;
            float o2Cap = 0f;
            float o2Stored = 0f;
            var batteries = _batteryScratch;
            batteries.Clear();
            var electricalPropellers = _electricalPropellerScratch;
            electricalPropellers.Clear();

            foreach (var block in AllBlocks)
            {
                if (block == null) continue;
                if (!block.Enabled)
                {
                    if (block is GridBattery disabledBattery) disabledBattery.BeginPowerTick();
                    continue;
                }

                if (block is GridBattery battery)
                {
                    battery.BeginPowerTick();
                    batteries.Add(battery);
                    continue;
                }

                generatedWatts += Mathf.Max(0f, block.PowerOutput);
                consumedWatts += Mathf.Max(0f, block.PowerDraw);
                maxRequiredWatts += Mathf.Max(0f, block.RatedPowerDraw);

                if (block is GridElectricalPropeller electricalPropeller)
                    electricalPropellers.Add(electricalPropeller);

                if (block is GridGasTank gasTank)
                {
                    if (gasTank.gasType == Gas.GasType.Hydrogen)
                    {
                        h2Cap += gasTank.capacity;
                        h2Stored += gasTank.stored;
                    }
                    else if (gasTank.gasType == Gas.GasType.Oxygen)
                    {
                        o2Cap += gasTank.capacity;
                        o2Stored += gasTank.stored;
                    }
                }
                else if (block is GridHydrogenEngine hydrogenEngine)
                {
                    h2Stored += hydrogenEngine.internalHydrogen;
                }
                else if (block is GridH2O2Generator h2o2)
                {
                    h2Stored += h2o2.h2Stored;
                    o2Stored += h2o2.o2Stored;
                }
            }

            // ── Maritime power ledger ─────────────────────────────────
            // Maritime generator output and electrical-propeller demand are already
            // exposed through each GridBlock's PowerOutput / PowerDraw and were
            // counted above. The propulsion-system totals remain telemetry only;
            // adding them again here would double-bill both sides of the power bus.
            var maritime = Maritime;

            // Log the independent block ledger beside the mechanical telemetry so
            // a validation run can spot any future accounting mismatch without
            // changing the actual power calculation.
            if ((Time.frameCount & 127) == 0 && Debug.isDebugBuild)
            {
                Debug.Log($"[{gameObject.name}] GRID POWER: gen={generatedWatts:F1}W draw={consumedWatts:F1}W " +
                    $"mechanicalTelemetry gen={maritime?.ElectricityGenerated ?? 0f:F1}W " +
                    $"demand={maritime?.ElectricityDemand ?? 0f:F1}W " +
                    $"batteries={_batteryScratch.Count}");
            }

            float dt = Mathf.Max(Time.fixedDeltaTime, 0.0001f);
            float remainingDemand = Mathf.Max(0f, consumedWatts - generatedWatts);
            float totalBatteryDischarge = 0f;
            float totalBatteryCharge = 0f;

            // 1) Meet real grid load.
            totalBatteryDischarge += SupplyDemandFromBatteries(batteries, GridBatteryMode.Discharge, ref remainingDemand, dt);
            totalBatteryDischarge += SupplyDemandFromBatteries(batteries, GridBatteryMode.Auto, ref remainingDemand, dt);

            // Resolve actual service level before any surplus is diverted into
            // battery charging. Electrical propellers use this next tick as their
            // delivered-power fraction, preventing a no-power/full-power oscillation.
            float suppliedConsumerWatts = Mathf.Max(0f, consumedWatts - remainingDemand);
            PowerAvailability01 = consumedWatts > 0.01f
                ? Mathf.Clamp01(suppliedConsumerWatts / consumedWatts)
                : 1f;
            UnservedPowerWatts = Mathf.Max(0f, remainingDemand);
            for (int i = 0; i < electricalPropellers.Count; i++)
                electricalPropellers[i]?.SetGridPowerAvailability(PowerAvailability01);

            // 2) Work out how much surplus can be used for charging.
            float externalSurplus = Mathf.Max(0f, generatedWatts - consumedWatts);
            float chargeDemand = BatteryChargeDemand(batteries, preferRechargeOnly: false, dt);

            // 3) Explicit Discharge batteries are allowed to push spare energy onto the bus
            //    specifically to charge other batteries.
            float forcedTransferDemand = Mathf.Max(0f, chargeDemand - externalSurplus);
            if (forcedTransferDemand > 0.01f)
            {
                float forcedTransfer = forcedTransferDemand;
                totalBatteryDischarge += SupplyDemandFromBatteries(batteries, GridBatteryMode.Discharge, ref forcedTransfer, dt);
                externalSurplus += forcedTransferDemand - forcedTransfer;
            }

            // 4) Prefer explicit Recharge batteries, then Auto batteries that did not already discharge.
            float availableChargeWatts = externalSurplus;
            totalBatteryCharge += ChargeBatteries(batteries, GridBatteryMode.Recharge, ref availableChargeWatts, dt);
            totalBatteryCharge += ChargeAutoBatteries(batteries, ref availableChargeWatts, dt);

            PowerGenerated = generatedWatts + totalBatteryDischarge;
            PowerConsumed = consumedWatts + totalBatteryCharge;
            // 17.42.0-dev - the ledger, opened up: generators, load, rated demand and the
            // battery flows stay separate so the Power and Graph pages can tell the truth.
            GeneratorWatts = generatedWatts;
            LoadWatts = consumedWatts;
            MaxRequiredWatts = maxRequiredWatts;
            BatteryChargeWatts = totalBatteryCharge;
            BatteryDischargeWatts = totalBatteryDischarge;
            HydrogenCapacity = h2Cap;
            HydrogenStored = h2Stored;
            OxygenStored = o2Stored;
            OxygenCapacity = o2Cap;
        }

        private static float SupplyDemandFromBatteries(List<GridBattery> batteries, GridBatteryMode mode,
            ref float remainingDemand, float dt)
        {
            if (remainingDemand <= 0.01f || batteries == null || batteries.Count == 0) return 0f;

            // Fair-share discharge: the demand is spread across every battery that can
            // still deliver, so packs drain TOGETHER instead of the first battery in the
            // list doing all the work while the rest sit idle.
            float delivered = 0f;
            var saturated = new HashSet<int>(batteries.Count);
            for (int round = 0; round < 8 && remainingDemand > 0.01f; round++)
            {
                int candidates = 0;
                for (int i = 0; i < batteries.Count; i++)
                {
                    var battery = batteries[i];
                    if (battery == null || battery.mode != mode || saturated.Contains(i)) continue;
                    if (battery.AvailableDischargeWatts(dt) > 0.01f) candidates++;
                    else saturated.Add(i);
                }
                if (candidates == 0) break;

                float share = remainingDemand / candidates;
                float deliveredThisRound = 0f;
                for (int i = 0; i < batteries.Count; i++)
                {
                    var battery = batteries[i];
                    if (battery == null || battery.mode != mode || saturated.Contains(i)) continue;
                    float sent = battery.DischargeToBus(share, dt);
                    deliveredThisRound += sent;
                    if (sent < share - 0.01f) saturated.Add(i); // rate-limited or nearly empty
                }
                delivered += deliveredThisRound;
                remainingDemand -= deliveredThisRound;
                if (deliveredThisRound < 0.01f) break;
            }

            return delivered;
        }

        private static float BatteryChargeDemand(List<GridBattery> batteries, bool preferRechargeOnly, float dt)
        {
            if (batteries == null || batteries.Count == 0) return 0f;

            float demand = 0f;
            for (int i = 0; i < batteries.Count; i++)
            {
                var battery = batteries[i];
                if (battery == null) continue;
                if (preferRechargeOnly)
                {
                    if (battery.mode != GridBatteryMode.Recharge) continue;
                }
                else if (battery.mode == GridBatteryMode.Discharge)
                {
                    continue;
                }

                demand += battery.AvailableChargeWatts(dt);
            }

            return demand;
        }

        private static float ChargeBatteries(List<GridBattery> batteries, GridBatteryMode mode,
            ref float availableWatts, float dt)
            => ChargeBatteriesFairShare(batteries, mode, skipDischargingAuto: false, ref availableWatts, dt);

        private static float ChargeAutoBatteries(List<GridBattery> batteries, ref float availableWatts, float dt)
            => ChargeBatteriesFairShare(batteries, GridBatteryMode.Auto, skipDischargingAuto: true, ref availableWatts, dt);

        /// <summary>
        /// Fair-share charging: surplus watts are split EQUALLY between every battery
        /// that can still accept charge — so a grid with several batteries tops them all
        /// up together instead of greedily charging only the first one in the list.
        /// Water-filling rounds re-offer leftover watts from full/rate-limited packs to
        /// the batteries that can still take more.
        /// </summary>
        private static float ChargeBatteriesFairShare(List<GridBattery> batteries, GridBatteryMode mode,
            bool skipDischargingAuto, ref float availableWatts, float dt)
        {
            if (availableWatts <= 0.01f || batteries == null || batteries.Count == 0) return 0f;

            float acceptedTotal = 0f;
            var saturated = new HashSet<int>(batteries.Count);
            for (int round = 0; round < 8 && availableWatts > 0.01f; round++)
            {
                int candidates = 0;
                for (int i = 0; i < batteries.Count; i++)
                {
                    var battery = batteries[i];
                    if (battery == null || battery.mode != mode || saturated.Contains(i)) continue;
                    if (skipDischargingAuto && battery.IsDischarging) { saturated.Add(i); continue; }
                    if (battery.AvailableChargeWatts(dt) > 0.01f) candidates++;
                    else saturated.Add(i);
                }
                if (candidates == 0) break;

                float share = availableWatts / candidates;
                float acceptedThisRound = 0f;
                for (int i = 0; i < batteries.Count; i++)
                {
                    var battery = batteries[i];
                    if (battery == null || battery.mode != mode || saturated.Contains(i)) continue;
                    float taken = battery.ChargeFromBus(share, dt);
                    acceptedThisRound += taken;
                    availableWatts -= taken;
                    if (taken < share - 0.01f) saturated.Add(i); // nearly full or rate-limited
                }
                acceptedTotal += acceptedThisRound;
                if (acceptedThisRound < 0.01f) break;
            }

            return acceptedTotal;
        }

        // Multiplier on raw thruster Newtons so SI-balanced ships fly responsively.
        private const float THRUST_GAIN = 1.0f;

        // ── Thrust Application ─────────────────────────────────────
        //
        // PER-DIRECTION thrust (grid systems style). The pilot's WASD/Space/Ctrl
        // input is expressed in COCKPIT-LOCAL axes (x=right, y=up, z=forward). For each
        // requested axis we sum ONLY the thrusters that actually push the ship that way,
        // then apply real force (N) → the ship moves exactly where the cockpit is facing
        // and is limited by how many thrusters point that way.
        //
        //   A thruster's flame ("particles") comes out its LOCAL -forward, so it PUSHES
        //   the ship along its LOCAL +forward. We classify each thruster by its push
        //   direction in the cockpit's frame.
        private void UpdateThrust()
        {
            // Reset all thruster visual/audio fractions; only the ones that actually fire
            // this frame will get a new value below.
            foreach (var block in AllBlocks)
                if (block is GridThruster t) t.ThrustFraction = 0f;

            if (WheelControlHeld)
            {
                _smoothedThrustInput = Vector3.zero;
                AutonomousDampenersActive = false;
                return;
            }
            // Cruise control (12.22.0-dev): a seated pilot with hands off the translation
            // stick lets a velocity command fly the ship; the instant the stick moves, the
            // pilot owns translation again and the command resumes on release. While the
            // command is live the autopilot also owns the gyros (12.28.1-dev) so the hull
            // can point its strongest thrust axis, or the warp cone, without fighting the
            // mouse. A stale command releases whether or not anyone is seated.
            if (AutonomousFlightActive && Time.unscaledTime - _autonomousFlightHeartbeat > AUTONOMOUS_FLIGHT_STALE_SECONDS)
                ClearAutonomousFlight();
            bool cruiseTranslating = IsControlled && AutonomousFlightActive && !HasManualThrustInput();

            if (!IsControlled)
            {
                // Decay any remaining smoothed input so the ship doesn't lurch when re-entered.
                _smoothedThrustInput = Vector3.MoveTowards(_smoothedThrustInput, Vector3.zero, THRUST_SPOOL_RATE * 2f * Time.fixedDeltaTime);

                // An autopilot command outranks the dampeners: it asks for a velocity, and the
                // dampeners then finish the job of settling the ship once that velocity is zero.
                if (AutonomousFlightActive)
                {
                    // A command that stops being refreshed is a crashed or destroyed commander, not a
                    // ship that decided to hover: release it, or the last instruction flies forever.
                    if (Time.unscaledTime - _autonomousFlightHeartbeat > AUTONOMOUS_FLIGHT_STALE_SECONDS)
                        ClearAutonomousFlight();
                    else
                    {
                        ApplyAutonomousFlightThrust();
                        ApplyAutonomousRotation();
                        return;
                    }
                }
                ApplyAutonomousDampenerThrust();
                return;
            }

            AutonomousDampenersActive = false;
            if (cruiseTranslating) ApplyAutonomousFlightThrust();
            // Autopilot owns the nose while the command is live, seated or not — otherwise a
            // piloted cruise never turns (mouse is parked) and warp legs never line up.
            bool autoOwnsRotation = AutonomousFlightActive && _autoRotActive && !HasManualThrustInput();
            if (autoOwnsRotation) ApplyAutonomousRotation();

            // Control-seat local frame (so "forward" = where the pilot is looking).
            Transform frame = CurrentControlFrame;

            // While the cruise owns translation the pilot's stick is idle by definition, so there is
            // no manual force to add. Gyros below stay with the mouse only when the autopilot
            // is not already turning the ship.
            if (!cruiseTranslating)
            {
                // Smooth the pilot's binary key input so thrust ramps up/down instead of
                // snapping instantly. This is the core of "feeling the mass" of the ship.
                Vector3 input = Vector3.MoveTowards(_smoothedThrustInput, ThrustInput, THRUST_SPOOL_RATE * Time.fixedDeltaTime);
                _smoothedThrustInput = input;

                // Accumulate world-space force from the thrusters that push each requested way.
                Vector3 worldForce = Vector3.zero;
                foreach (var block in AllBlocks)
                {
                    if (!(block is GridThruster thruster) || !thruster.IsOperational) continue;

                    // The direction this thruster pushes the ship, in the cockpit's local frame.
                    Vector3 pushLocal = frame.InverseTransformDirection(thruster.PushDirection);

                    // Does the pilot want thrust along this thruster's push axis?
                    float want =
                          pushLocal.x * Mathf.Clamp(input.x, -1f, 1f)
                        + pushLocal.y * Mathf.Clamp(input.y, -1f, 1f)
                        + pushLocal.z * Mathf.Clamp(input.z, -1f, 1f);

                    if (want <= 0.05f) continue; // this thruster doesn't help the requested move

                    float fraction = Mathf.Clamp01(want);
                    thruster.ThrustFraction = fraction;

                    // Consume this thruster's fuel/power + get its usable thrust (N), then push
                    // the ship along the thruster's real push direction (so it stays balanced).
                    float thrustN = thruster.AvailableThrust(input, this, fraction) * fraction;
                    worldForce += thruster.PushDirection * thrustN;
                }

                if (worldForce.sqrMagnitude > 0.0001f)
                {
                    // Real force in Newtons → ForceMode.Force divides by mass, so a heavy or
                    // lightly-thrusted ship genuinely struggles (no more "too much thrust").
                    _rb.AddForce(worldForce * THRUST_GAIN, ForceMode.Force);
                }
            }

            if (!autoOwnsRotation)
            {
                Vector3 rotInput = new Vector3(RotationPitch, RotationYaw, RotationRoll);
                // Rotational authority comes from installed, powered-on gyroscopes.
                // Bigger/heavier ships turn slower; adding more gyros restores authority.
                float gyroTorque = 0f;
                foreach (var block in AllBlocks)
                    if (block is GridGyroscope gy && gy.Enabled) gyroTorque += gy.torquePower;
                if (gyroTorque > 0f && rotInput.sqrMagnitude > 0.0001f)
                {
                    Vector3 worldTorque = frame.TransformDirection(rotInput);
                    float massFactor = 10000f / Mathf.Max(10000f, _rb.mass);
                    worldTorque *= gyroTorque * 0.0005f * massFactor;
                    _rb.AddTorque(worldTorque, ForceMode.Acceleration);
                }
            }
            // Angular damping lets the ship stop spinning cleanly when the pilot releases input.
            // On ice keep it lower so landed grids can skid/rotate instead of feeling glued.
            _rb.angularDamping = _touchingIce ? 0.6f : 3f;
        }

        /// <summary>
        /// Uses installed reverse-facing thrusters as visible, resource-consuming
        /// braking authority whenever an unpiloted ship is left unlocked with
        /// dampeners enabled. Residual velocity is finished by UpdateDampeners.
        /// </summary>
        /// <summary>Steers toward `AutonomousDesiredVelocity` using the same thrusters, the same
        /// per-thruster fuel and power accounting and the same `THRUST_GAIN` the pilot's keys drive, so
        /// an auto-run can never be better at flying than the pilot is. Authority follows the velocity
        /// error, which means a heavy ship with a weak drive accelerates like a heavy ship with a weak
        /// drive: the schedule bends to the physics, not the other way round.</summary>
        private void ApplyAutonomousFlightThrust()
        {
            if (_rb == null) { ClearAutonomousFlight(); return; }

            Vector3 velocity = _rb.linearVelocity;
            Vector3 error = AutonomousDesiredVelocity - velocity;
            if (LocalNavigationGravityCompensation)
            {
                // Local flight requests real force, including gravity support. Fuel is drawn exactly
                // once per commanded thruster below, never during the authority/preflight estimate.
                Vector3 remaining = (error * 0.5f - CurrentGravityAcceleration()) * _rb.mass;
                Vector3 applied = Vector3.zero;
                foreach (var block in AllBlocks)
                {
                    if (block is not GridThruster thruster || !thruster.IsOperational) continue;
                    float rating = IndustrialWorld.Navigation.LocalRoutePilot.RatedThrust(thruster);
                    if (rating <= 0f) continue;
                    Vector3 direction = thruster.PushDirection.normalized;
                    float fraction = Mathf.Clamp01(Vector3.Dot(remaining, direction) / rating);
                    if (fraction <= 0f) continue;
                    thruster.ThrustFraction = Mathf.Max(thruster.ThrustFraction, fraction);
                    Vector3 force = direction * thruster.AvailableThrust(Vector3.zero, this, fraction) * fraction;
                    applied += force;
                    remaining -= force;
                }
                if (applied.sqrMagnitude > 0.0001f) _rb.AddForce(applied * THRUST_GAIN, ForceMode.Force);
                AutonomousDampenersActive = true;
                return;
            }

            // Gravity is not the autopilot's problem: a climb is expressed as a vertical velocity, and
            // a commanded hold already has the dampener rule to settle it. Only cancel the gravity axis
            // when the command is "stay here", which is the case where fighting it would be pointless.
            if (!LocalNavigationGravityCompensation && AutonomousDesiredVelocity.sqrMagnitude < 0.01f)
            {
                Vector3 gravity = CurrentGravityAcceleration();
                if (gravity.sqrMagnitude > 0.0001f && !ShouldDampenerHoldHover())
                    error = Vector3.ProjectOnPlane(error, gravity.normalized);
            }

            float speedError = error.magnitude;
            if (speedError < 0.05f)
            {
                AutonomousDampenersActive = true;     // settled on the command; dampeners hold it now
                return;
            }

            Vector3 desiredDirection = error / speedError;
            // 12 m/s is roughly the error at which a mid-size ship wants everything it has got; below
            // that the drive eases on, which is what stops a loop sawtoothing across its own arrival
            // envelope instead of settling into it.
            float demand01 = Mathf.Clamp01(speedError / 12f);

            Vector3 worldForce = Vector3.zero;
            foreach (var block in AllBlocks)
            {
                if (block is not GridThruster thruster || !thruster.IsOperational) continue;
                float alignment = Vector3.Dot(thruster.PushDirection.normalized, desiredDirection);
                if (alignment <= 0.12f) continue;
                float fraction = Mathf.Clamp01(alignment * demand01);
                thruster.ThrustFraction = Mathf.Max(thruster.ThrustFraction, fraction);
                float thrust = thruster.AvailableThrust(Vector3.zero, this, fraction) * fraction;
                worldForce += thruster.PushDirection * thrust;
            }

            if (worldForce.sqrMagnitude > 0.0001f)
                _rb.AddForce(worldForce * THRUST_GAIN, ForceMode.Force);
            AutonomousDampenersActive = true;
        }

        /// <summary>Turns an unmanned ship from the autonomous rotation command, through
        /// the same installed gyroscopes, torque curve and angular damping the pilot's
        /// mouse drives — never better than the pilot is. Grid-local frame: commanders
        /// compute their rates against the grid's own axes, not any cockpit's.</summary>
        private void ApplyAutonomousRotation()
        {
            if (!_autoRotActive || _rb == null) return;
            _rb.angularDamping = _touchingIce ? 0.6f : 3f;
            Vector3 rotInput = new Vector3(_autoPitch, _autoYaw, _autoRoll);
            if (rotInput.sqrMagnitude < 0.0001f) return;
            float gyroTorque = 0f;
            foreach (var block in AllBlocks)
                if (block is GridGyroscope gy && gy.Enabled) gyroTorque += gy.torquePower;
            if (gyroTorque <= 0f) return;
            Vector3 worldTorque = transform.TransformDirection(rotInput);
            float massFactor = 10000f / Mathf.Max(10000f, _rb.mass);
            worldTorque *= gyroTorque * 0.0005f * massFactor;
            _rb.AddTorque(worldTorque, ForceMode.Acceleration);
        }

        private void ApplyAutonomousDampenerThrust()
        {
            AutonomousDampenersActive = false;
            if (_rb == null || !DampenersOn || HasStationaryLock() || !HasAutonomousDampenerEnergy()) return;

            // 14.62.0 — "at rest" can mean "matching that grid": every brake below
            // works on the velocity RELATIVE to the dampener reference, so a locked
            // ship station-keeps alongside a moving target instead of world-stopping.
            Vector3 velocity = _rb.linearVelocity - DampenerRestVelocity;
            Vector3 gravity = CurrentGravityAcceleration();
            // Unmanned ships fall. A seated/autopilot hold fights the full velocity
            // with thrusters, including the gravity axis — if they have no downward
            // thrusters they cannot hover, which is the honest answer.
            bool preserveGravityAxis = gravity.sqrMagnitude > 0.0001f
                && !IsControlled && !AutonomousFlightActive && !ShouldDampenerHoldHover();
            Vector3 brakeVelocity = preserveGravityAxis
                ? Vector3.ProjectOnPlane(velocity, gravity.normalized)
                : velocity;
            float speed = brakeVelocity.magnitude;
            if (speed < 0.005f)
            {
                AutonomousDampenersActive = true;
                return;
            }

            Vector3 desiredDirection = -brakeVelocity / speed;
            float demand01 = Mathf.Clamp01(speed / 3f);
            Vector3 brakingForce = Vector3.zero;
            foreach (var block in AllBlocks)
            {
                if (block is not GridThruster thruster || !thruster.IsOperational) continue;
                float alignment = Vector3.Dot(thruster.PushDirection.normalized, desiredDirection);
                if (alignment <= 0.15f) continue;
                float fraction = Mathf.Clamp01(alignment * demand01);
                thruster.ThrustFraction = Mathf.Max(thruster.ThrustFraction, fraction);
                float thrust = thruster.AvailableThrust(Vector3.zero, this, fraction) * fraction;
                brakingForce += thruster.PushDirection * thrust;
            }

            if (brakingForce.sqrMagnitude > 0.0001f)
                _rb.AddForce(brakingForce * THRUST_GAIN, ForceMode.Force);
            AutonomousDampenersActive = true;
        }

        // ── Inertia Dampeners ──────────────────────────────────────
        private void UpdateDampeners()
        {
            PilotDampenerHoldActive = false;
            if (WheelControlHeld) return; // ground brakes own this vehicle, not flight damping
            if (!DampenersOn || _rb == null) return;

            // An unpiloted grid only receives damping authority when it has stored
            // power/hydrogen or live generation. A seated pilot deliberately commands
            // station keeping, so pilot hold is reliable both over a planet and in vacuum.
            bool autonomous = !IsControlled;
            // An autopilot coasting toward a waypoint, or holding a ship at a pad, needs the same
            // decisive station-keeping a seated pilot gets. Without this the ship drifts off its own
            // arrival envelope and the loop never registers as having arrived.
            if (autonomous && !AutonomousDampenersActive && !AutonomousFlightActive) return;

            bool isThrusting = HasManualThrustInput() || (AutonomousFlightActive
                && AutonomousDesiredVelocity.sqrMagnitude > 0.01f);
            bool pilotHold = (IsControlled || AutonomousFlightActive) && !isThrusting;
            PilotDampenerHoldActive = pilotHold;

            if (HasStationaryLock()) return;

            // Unmanned idle already ran ApplyAutonomousDampenerThrust in UpdateThrust.
            // Seated / autopilot hold must use the same thruster path — they used to
            // cheat with a velocity snap.
            if (!isThrusting && (IsControlled || AutonomousFlightActive))
                ApplyAutonomousDampenerThrust();

            // Angular: gyros oppose spin. Never lerp angular velocity to zero —
            // a ship with no gyros keeps rotating.
            Vector3 angularVelocity = _rb.angularVelocity;
            if (!isThrusting && angularVelocity.sqrMagnitude > 0.0001f)
            {
                float gyroTorque = 0f;
                foreach (var block in AllBlocks)
                    if (block is GridGyroscope gy && gy.Enabled) gyroTorque += gy.torquePower;
                if (gyroTorque > 0f)
                {
                    float massFactor = 10000f / Mathf.Max(10000f, _rb.mass);
                    _rb.AddTorque(-angularVelocity * gyroTorque * 0.00015f * massFactor, ForceMode.Acceleration);
                }
            }
        }

        // ── Planet surface alignment for grounded grids ──────────────
        // Grids placed on a spherical planet should stay aligned to the local
        // surface normal instead of slowly tipping over. When the grid is grounded
        // (landing gear locked or low velocity near surface) and not piloted, we
        // gently slerp its up toward planet up.
        private float _alignTimer;
        private bool _alignmentSupportCached;
        /// <summary>True when something that is NOT this grid (terrain, another
        /// structure) sits within a short probe below the hull's centre of mass.</summary>
        private bool HasSupportBelow()
        {
            if (_rb == null) return false;
            Vector3 gravityDir = GravityProvider.GetGravity(transform.position);
            if (gravityDir.sqrMagnitude < 0.0001f) return false;
            gravityDir.Normalize();
            Vector3 up = -gravityDir;

            float lowestDot = float.PositiveInfinity;
            Vector3 lowestPos = _rb.worldCenterOfMass;
            float lowestCellSize = gridSize.CellSize();
            foreach (var block in AllBlocks)
            {
                if (block == null) continue;
                float d = Vector3.Dot(block.transform.position, up);
                if (d < lowestDot)
                {
                    lowestDot = d;
                    lowestPos = block.transform.position;
                    lowestCellSize = Mathf.Max(0.25f, block.EffectiveCellSize);
                }
            }

            float probe = lowestCellSize * 0.85f;
            var supportHits = Physics.RaycastAll(lowestPos, gravityDir, probe, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < supportHits.Length; i++)
            {
                var col = supportHits[i].collider;
                if (col == null) continue;
                if (col.GetComponentInParent<GridEntity>() != null) continue;
                var supportRb = col.attachedRigidbody;
                if (supportRb != null && !supportRb.isKinematic) continue;
                return true;
            }
            return false;
        }

        private void StabilizeGroundAlignment()
        {
            if (!GravityProvider.IsRadial) return;
            if (IsControlled) return;
            if (_rb == null) return;

            // Only stabilize when grounded-ish: landing gear locked, wheels grounded,
            // or low vertical velocity near surface
            bool anyLocked = false;
            bool anyGrounded = false;
            foreach (var block in AllBlocks)
            {
                if (block is GridLandingGear lg)
                {
                    if (lg.IsLocked) anyLocked = true;
                }
                if (block is GridWheel wh && wh.IsGrounded) anyGrounded = true;
            }

            float vertSpeed = 0f;
            Vector3 grav = CurrentGravityAcceleration();
            if (grav.sqrMagnitude > 0.0001f)
                vertSpeed = Mathf.Abs(Vector3.Dot(_rb.linearVelocity, grav.normalized));

            bool nearGround = vertSpeed < 0.5f && _rb.linearVelocity.magnitude < 1.5f;
            if (!anyLocked && !anyGrounded)
            {
                if (!nearGround)
                {
                    _alignTimer = 0f;
                    _alignmentSupportCached = false;
                    return;
                }

                // Support detection is the expensive part, so keep the 4 Hz probe;
                // apply the orientation correction every physics step. This removes
                // the visible quarter-second rotation pulses without making a quiet
                // free-floating hull follow the planet's up vector.
                _alignTimer += Time.fixedDeltaTime;
                if (_alignTimer >= 0.25f)
                {
                    _alignTimer = 0f;
                    _alignmentSupportCached = HasSupportBelow();
                }
                if (!_alignmentSupportCached) return;
            }
            else
            {
                _alignTimer = 0f;
                _alignmentSupportCached = true;
            }

            Vector3 planetUp = GravityProvider.GetUp(transform.position);
            if (planetUp.sqrMagnitude < 0.0001f) return;
            planetUp.Normalize();

            Vector3 currentUp = transform.up;
            float angle = Vector3.Angle(currentUp, planetUp);
            if (angle < 0.5f) return; // already aligned
            if (angle > 45f) return; // too far, don't snap (likely in flight)

            // Slerp toward surface-aligned rotation. Scale the legacy 8%-per-0.25s
            // correction to fixedDeltaTime so the total damping is unchanged while
            // grounded grids no longer receive a periodic visible rotation step.
            Vector3 currentForward = transform.forward;
            Vector3 desiredForward = Vector3.ProjectOnPlane(currentForward, planetUp);
            if (desiredForward.sqrMagnitude < 0.001f)
                desiredForward = Vector3.ProjectOnPlane(Vector3.forward, planetUp);
            if (desiredForward.sqrMagnitude < 0.001f)
                desiredForward = Vector3.ProjectOnPlane(Vector3.right, planetUp);
            desiredForward.Normalize();

            Quaternion desiredRot = Quaternion.LookRotation(desiredForward, planetUp);
            float dtScale = Mathf.Max(0f, Time.fixedDeltaTime / 0.25f);
            float correction = 1f - Mathf.Pow(1f - 0.08f, dtScale);
            _rb.MoveRotation(Quaternion.Slerp(_rb.rotation, desiredRot, correction));

            // Damp angular velocity at the same time-normalized rate.
            if (_rb.angularVelocity.magnitude > 0.1f)
                _rb.angularVelocity *= Mathf.Pow(0.85f, dtScale);
        }

        // ── Wheels ─────────────────────────────────────────────────
        private void UpdateWheels()
        {
            foreach (var block in AllBlocks)
            {
                if (block is GridWheel wheel)
                    wheel.UpdateWheel(this);
            }
        }

        public static GridEntity Create(Vector3 position, GridSize size, Quaternion? rotation = null)
        {
            Quaternion rot = rotation ?? Quaternion.identity;
            var go = new GameObject($"Grid_{size}_{Time.frameCount}");
            go.transform.SetPositionAndRotation(position, rot);
            var rb = go.AddComponent<Rigidbody>();
            rb.position = position;
            rb.rotation = rot;
            rb.mass = 1f;
            rb.useGravity = false;
            rb.linearDamping = 0f;
            rb.angularDamping = 1.5f;
            // 14.64.3 — depenetration is a correction, not a cannon: cap how fast
            // PhysX may shove a hull out of an overlap so a bad contact can never
            // launch or spin a grid.
            rb.maxDepenetrationVelocity = 2f;
            var entity = go.AddComponent<GridEntity>();
            entity.gridSize = size;
            return entity;
        }
    }
}
