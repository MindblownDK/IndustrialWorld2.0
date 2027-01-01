// Assets/Scripts/VoxelEngine/Fluids/WaterPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║            LIQUID PIPE SEGMENT (21.3.0)                          ║
// ║                                                                  ║
// ║  Flow still belongs to FluidNetwork / FluidNetworkManager, and    ║
// ║  reachability still belongs to GridLiquidNetwork on a grid and    ║
// ║  FluidNetworkManager off it. This component is only the identity  ║
// ║  those authorities read plus the body it draws.                   ║
// ║                                                                  ║
// ║  This component OWNS the object's visuals. Anything left over     ║
// ║  from an older authoring pass is destroyed here on spawn, so a    ║
// ║  prefab authored years ago fixes itself without being rebuilt.    ║
// ║                                                                  ║
// ║  It also publishes the two things the rest of the system asks a    ║
// ║  pipe for: its open ports (placement snapping) and what it is      ║
// ║  carrying (glass cargo and the burst when it is severed).          ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Maritime;
using VoxelEngine.Rendering;

namespace VoxelEngine.Fluids
{
    public class WaterPipe : FluidNode, IInstrumentSource
    {
        public override FluidNodeKind Kind => FluidNodeKind.Pipe;

        [Header("Flow")]
        public float maxFlowLps = 50f;

        [Header("Shape")]
        [Tooltip("Fitting this segment was placed as. Driven by LiquidPipeSelection.")]
        public LiquidPipeVariant variant = LiquidPipeVariant.Straight;
        [Tooltip("Straight-run length in whole metres (1-5). Ignored by fittings.")]
        public int straightLength = LiquidPipeDefinition.MinStraightSteps;
        [Tooltip("Which service band this pipe carries. Liquid pipes are Liquid.")]
        public PipeFamily family = PipeFamily.Liquid;
        [Tooltip("Glass pipes draw a borosilicate barrel with the carried liquid visible inside.")]
        public bool isGlass = false;

        /// <summary>Liquid this run currently carries. Resolved by the shared pipe ticker.</summary>
        [System.NonSerialized] public LiquidType? carriedFluid;
        /// <summary>True while the run is fed by a non-empty source, which animates the core.</summary>
        [System.NonSerialized] public bool flowing;

        // Instrument memory. The gauge owns no state of its own: the flow reading is the
        // change in stored litres between two slow ticks, so the previous sample and its
        // timestamp live on the pipe and die with it.
        [System.NonSerialized] public float meterVolume;
        [System.NonSerialized] public float meterStamp;

        /// <summary>Every placed liquid pipe, so snapping and leaks never need a physics query.</summary>
        public static readonly List<WaterPipe> All = new List<WaterPipe>(64);

        private const string BodyName = "PipeBody";
        private const string CoreName = "PipeCore";
        private const string PointersName = "GaugePointers";

        private Transform _body;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private BoxCollider _box;

        private Transform _core;
        private MeshFilter _coreFilter;
        private MeshRenderer _coreRenderer;
        private Material _coreMaterial;
        private bool _flowRegistered;
        private InstrumentNeedle _gauge;
        // Resolved once, on wake. GetComponentInParent per readout was a per-frame lookup on
        // every pipe in the world - and a miss on the parent is what the editor reports as a
        // null-component error, thousands of times a frame.
        private GridBlock _gridBlock;

        private void Awake()
        {
            // Order is not ours to choose: a legacy builder on this prefab runs its own
            // Awake before or after this one, and it used to destroy every mesh child that
            // was not its own - which is this body. It now retires itself on a shape pipe,
            // and whatever else an old prefab carries is removed here.
            EnsureBody();
            PurgeLegacyVisuals();
            RebuildVisuals();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            if (_filter == null || _filter.sharedMesh == null)
            {
                EnsureBody();
                PurgeLegacyVisuals();
                RebuildVisuals();
            }
            SyncCollider();
            // Registration and its topology notification share one seam. A placement ghost
            // returns immediately; a real pipe is visible to snap/network/manifold owners now,
            // rather than waiting for Start to make good a missed registration.
            EnsureRegistered();
        }

        /// <summary>
        /// A grid pipe is instantiated and reparented inside one frame, which is also the frame
        /// in which the placement ghost exists. The ghost flag is global, so a real pipe enabled
        /// inside that window used to skip registration for good - it was placed, meshed and
        /// visible, but absent from <see cref="All"/>, so no snap, network walk or cargo reader
        /// could ever see it. Start runs after the window has closed and makes good on it.
        /// </summary>
        private void Start() => EnsureRegistered();

        /// <summary>Idempotent: puts a live pipe into every registry it belongs to.</summary>
        public void EnsureRegistered()
        {
            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return;
            if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform)) return;
            bool registeredNow = !All.Contains(this);
            if (registeredNow)
            {
                All.Add(this);
                GridLiquidNetwork.Instance?.SetDirty();
            }
            if (_gridBlock == null) _gridBlock = ResolveGridBlock();
            if (_gridBlock != null) GridLiquidNetwork.NotePipe(_gridBlock, this);
            FluidNetworkManager.EnsureInstance();
            FluidNetworkManager.Instance?.Register(this);
            if (registeredNow) NotifyPlumbingChanged();
        }

        private void NotifyPlumbingChanged()
        {
            if (!isActiveAndEnabled
                || VoxelEngine.Building.BuildSystem.IsCreatingGhost
                || VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform)) return;
            PipeSnap.NotifyTopologyChanged();
            GridLiquidNetwork.Instance?.SetDirty();
            GridCustomEngine.NotifyPlumbingTopologyChanged(transform.position,
                GridSize.Small.CellSize() * 5.15f + 0.25f);
            if (All.Contains(this)) ManifoldBundles.NotifyPipeChanged(this);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Collider[] removedColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < removedColliders.Length; i++)
                if (removedColliders[i] != null) removedColliders[i].enabled = false;
            All.Remove(this);
            if (_gridBlock != null) GridLiquidNetwork.ForgetPipe(_gridBlock);
            GridLiquidNetwork.Instance?.SetDirty();
            VoxelEngine.Maritime.ManifoldBundles.NotifySevered(this);
            PipeSnap.NotifyTopologyChanged();
            GridCustomEngine.NotifyPlumbingTopologyChanged(transform.position,
                GridSize.Small.CellSize() * 5.15f + 0.25f);
        }

        private void OnDestroy()
        {
            SetFlow(false);
            All.Remove(this);
            DestroyInstrument();
            PipeRupture.NotifySevered(this);
            // 21.7.5 - OnDestroy is the one seam every removal path passes through
            // (dismantle, delete, grid teardown). Release a variable port this pipe
            // was seated on when no other live pipe is mated to it, so its marker
            // can never strand the port locked (the stuck red circle bug).
            VoxelEngine.Maritime.MaritimeVariablePorts.ReleaseOrphanedPortsFor(this);
        }

        /// <summary>Play Mode without domain reload must not keep the registry alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => All.Clear();

        // ── Shape ────────────────────────────────────────────────────────────

        /// <summary>
        /// Applies a wheel selection and redraws in one call. Every placement path that
        /// stamps a shape goes through here, so no caller has to remember which of
        /// "set the fields" and "rebuild the body" it still owes.
        /// </summary>
        public void ApplyShape(LiquidPipeVariant shape, int length)
        {
            variant = shape;
            straightLength = length;
            family = PipeFamily.Liquid;
            EnsureBody();
            PurgeLegacyVisuals();
            RebuildVisuals();
            // RebuildVisuals is the single notification seam for placement, rotation and
            // restore; it also invalidates the cached PipePose clearance verdict.
        }

        /// <summary>
        /// Rebuilds the body from <see cref="variant"/> and <see cref="straightLength"/>.
        /// Cheap on purpose: the mesh and the materials are shared caches, so a rebuild
        /// after a wheel change assigns references and allocates nothing.
        /// </summary>
        public void RebuildVisuals()
        {
            EnsureBody();
            if (_filter == null) return;

            _filter.sharedMesh = LiquidPipeMeshBuilder.GetSharedMesh(variant, straightLength, family, isGlass);
            ApplyMaterials();
            ApplyCore();
            SyncCollider();
            SyncInstrument();
            if (All.Contains(this)) NotifyPlumbingChanged();
        }

        private void EnsureBody()
        {
            EnsureBodyCollider();
            if (_body != null && _filter != null && _renderer != null) return;

            _body = transform.Find(BodyName);
            if (_body == null)
            {
                var go = new GameObject(BodyName);
                go.transform.SetParent(transform, false);
                _body = go.transform;
            }

            _filter = _body.GetComponent<MeshFilter>();
            if (_filter == null) _filter = _body.gameObject.AddComponent<MeshFilter>();

            _renderer = _body.GetComponent<MeshRenderer>();
            if (_renderer == null) _renderer = _body.gameObject.AddComponent<MeshRenderer>();
            _body.gameObject.layer = gameObject.layer;
        }

        /// <summary>The one physical body collider owned by the pipe. Visual primitives and
        /// retired pipe arms may have their own colliders, but those are not pipe bodies and
        /// must never be re-enabled by OnEnable.</summary>
        private void EnsureBodyCollider()
        {
            if (_box == null) _box = GetComponent<BoxCollider>();
            if (_box == null) _box = gameObject.AddComponent<BoxCollider>();
        }

        /// <summary>
        /// Removes everything this object is not allowed to draw: the retired arm builder,
        /// the "PipeVisuals" root it spawned, and any mesh child baked into the prefab
        /// before the shaped body existed. A child with real behaviour is left alone.
        /// </summary>
        private void PurgeLegacyVisuals()
        {
            var builders = GetComponentsInChildren<VoxelEngine.Networks.PipeVisualBuilder>(true);
            for (int i = 0; i < builders.Length; i++)
            {
                var builder = builders[i];
                if (builder == null) continue;
                builder.enabled = false;
                Destroy(builder);
            }

            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                if (child == null) continue;
                if (_body != null && child == _body) continue;
                if (_core != null && child == _core) continue;
                if (child.name != "PipeVisuals" && !IsBareMeshChild(child)) continue;
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }
        }

        private static bool IsBareMeshChild(Transform child)
        {
            var components = child.GetComponents<Component>();
            bool hasMesh = false;
            for (int i = 0; i < components.Length; i++)
            {
                Component c = components[i];
                if (c == null) continue;
                if (c is MeshFilter || c is MeshRenderer)
                {
                    hasMesh = true;
                    continue;
                }
                if (c is Transform) continue;
                return false; // authored something with a job of its own: keep it
            }
            return hasMesh;
        }

        // ── Materials ────────────────────────────────────────────────────────

        /// <summary>
        /// Assigns the four shared materials. The band is the SERVICE band: a pipe carries a
        /// family, not a fluid, because the fluid is known to the tank or the consumer at the
        /// other end of the run. Nothing here samples a network and nothing runs on a frame.
        /// </summary>
        private void ApplyMaterials()
        {
            if (_renderer == null) return;

            Material[] mats = LiquidPipeMeshBuilder.GetSharedMaterials(family, isGlass);
            if (mats != null) _renderer.sharedMaterials = mats;
            _renderer.enabled = true;
        }

        // ── Cargo ────────────────────────────────────────────────────────────

        /// <summary>
        /// Re-reads the cargo on every placed glass pipe. Driven by PipeFlowDriver's slow
        /// tick, so a tank filling or emptying shows up within half a second without any
        /// network event to hang it on, and without a single pipe owning an Update.
        /// </summary>
        public static void RefreshCarriedCargo()
        {
            for (int i = 0; i < All.Count; i++)
            {
                var pipe = All[i];
                if (pipe == null || !pipe.isGlass) continue;
                pipe.ResolveCargo();
            }
        }

        private void ResolveCargo()
        {
            LiquidType? fluid = null;
            bool charged = false;
            ScanSources(ref fluid, ref charged);
            SetCarriedFluid(fluid, charged);
        }

        /// <summary>
        /// Finds what this run is fed with and whether anything is in it. World runs read the
        /// tanks and pumps on their own FluidNetwork; hull runs ask GridLiquidNetwork, because
        /// a grid tank is a GridBlock and never appears in a FluidNetwork at all.
        /// </summary>
        private void ScanSources(ref LiquidType? fluid, ref bool charged)
        {
            if (network != null && network.nodes != null)
            {
                for (int i = 0; i < network.nodes.Count; i++)
                {
                    var node = network.nodes[i];
                    if (node is WaterTank tank)
                    {
                        if (!fluid.HasValue) fluid = tank.liquidType;
                        if (!tank.IsEmpty) { charged = true; return; }
                    }
                    else if (node is WaterPump pump && !fluid.HasValue)
                    {
                        fluid = pump.liquidType;
                    }
                }
            }

            // One sweep per endpoint per slow tick, shared with the instruments, instead of
            // seven hull walks per glass pipe. This is the single hottest read in the pipe
            // system and it used to run for every segment on every tick.
            GridBlock gridBlock = GetGridBlock();
            if (gridBlock == null) return;
            if (!PipeTelemetry.TryReadGridService(gridBlock, out LiquidType found, out float litres)) return;
            if (litres <= 0.01f) return;
            fluid = found;
            charged = true;
        }

        internal GridBlock GetGridBlock()
        {
            if (_gridBlock == null) _gridBlock = ResolveGridBlock();
            return _gridBlock;
        }

        private GridBlock ResolveGridBlock()
        {
            if (TryGetComponent(out GridBlock own)) return own;
            return GetComponentInParent<GridBlock>();
        }

        /// <summary>
        /// The liquid currently inside this run, and whether it is moving. Called by the shared
        /// ticker and by every placement/restore seam - never from a frame.
        /// </summary>
        public void SetCarriedFluid(LiquidType? fluid, bool moving)
        {
            if (carriedFluid == fluid && flowing == moving) return;
            carriedFluid = fluid;
            flowing = moving;
            if (isGlass) ApplyCore();
            // A service change re-tints the hardware plugged onto this run and rebuilds no
            // geometry: the shared material cache answers, so this costs three references.
            VoxelEngine.Maritime.ManifoldBundles.NotifyServiceChanged(this);
        }

        /// <summary>True when this run is holding live cargo - the rupture precondition.</summary>
        public bool HasLiveCargo()
        {
            // Only glass pipes are re-read on the slow tick, so a solid run has to answer
            // this question for itself the moment it is severed.
            if (!carriedFluid.HasValue) ResolveCargo();
            return carriedFluid.HasValue && flowing;
        }

        /// <summary>
        /// Takes up to <paramref name="litres"/> of this run's cargo for a leak, from whichever
        /// authority owns the source. Returns what was actually drawn.
        /// </summary>
        public float TryDrawLeak(float litres)
        {
            if (litres <= 0f) return 0f;
            float drawn = 0f;

            if (network != null && network.nodes != null)
            {
                for (int i = 0; i < network.nodes.Count && drawn < litres; i++)
                {
                    if (!(network.nodes[i] is WaterTank tank) || tank.IsEmpty) continue;
                    if (carriedFluid.HasValue && tank.liquidType != carriedFluid.Value) continue;
                    drawn += tank.TakeSome(tank.liquidType, litres - drawn);
                }
            }

            if (drawn < litres)
            {
                var gridNetwork = GridLiquidNetwork.Instance;
                var gridBlock = GetGridBlock();
                if (gridNetwork != null && gridBlock != null)
                {
                    LiquidType type = carriedFluid.HasValue ? carriedFluid.Value : LiquidType.Water;
                    if (gridNetwork.AvailableLiquidFor(gridBlock, type) > 0.01f)
                        drawn += gridNetwork.DrawLiquidFor(gridBlock, type, litres - drawn);
                }
            }

            if (drawn > 0f) SetCarriedFluid(carriedFluid, true);
            return drawn;
        }

        // ── Glass cargo core ─────────────────────────────────────────────────

        /// <summary>
        /// Empty pipes stay unmistakably hollow: no core at all, so the barrel reads as a clean
        /// glass tube. A loaded pipe shows a calm tinted core; a fed one drifts the shared
        /// cargo map along the run.
        /// </summary>
        private void ApplyCore()
        {
            if (!isGlass)
            {
                RemoveCore();
                return;
            }

            EnsureCore();
            if (_coreFilter == null || _coreRenderer == null) return;

            _coreFilter.sharedMesh = LiquidPipeMeshBuilder.GetSharedCoreMesh(variant, straightLength, family);

            Material material = LiquidPipeMeshBuilder.GetSharedCoreMaterial(carriedFluid, flowing);
            if (material == null)
            {
                SetFlow(false);
                _coreMaterial = null;
                _coreRenderer.sharedMaterial = null;
                _coreRenderer.enabled = false;
                return;
            }

            if (_coreMaterial != material)
            {
                SetFlow(false);
                _coreMaterial = material;
                _coreRenderer.sharedMaterial = material;
            }
            _coreRenderer.enabled = true;
            SetFlow(flowing);
        }

        private void EnsureCore()
        {
            if (_core != null && _coreFilter != null && _coreRenderer != null) return;

            _core = transform.Find(CoreName);
            if (_core == null)
            {
                var go = new GameObject(CoreName);
                go.transform.SetParent(transform, false);
                _core = go.transform;
            }
            _core.gameObject.layer = gameObject.layer;

            _coreFilter = _core.GetComponent<MeshFilter>();
            if (_coreFilter == null) _coreFilter = _core.gameObject.AddComponent<MeshFilter>();

            _coreRenderer = _core.GetComponent<MeshRenderer>();
            if (_coreRenderer == null) _coreRenderer = _core.gameObject.AddComponent<MeshRenderer>();
            _coreRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _coreRenderer.receiveShadows = false;
        }

        private void RemoveCore()
        {
            SetFlow(false);
            _coreMaterial = null;
            if (_core != null)
            {
                _core.gameObject.SetActive(false);
                Destroy(_core.gameObject);
                _core = null;
            }
            _coreFilter = null;
            _coreRenderer = null;
        }

        private void SetFlow(bool on)
        {
            if (on == _flowRegistered) return;
            if (_coreMaterial == null)
            {
                _flowRegistered = false;
                return;
            }
            PipeFlowDriver.SetFlowing(_coreMaterial, on);
            _flowRegistered = on;
        }

        // ── Instrument ───────────────────────────────────────────────────────

        /// <summary>
        /// The gauge fitting mounts a pointer head; every other fitting tears one down. The
        /// pointers are children of the body, so they follow the pipe and are removed with it,
        /// and they are driven by the shared pipe ticker - never by an Update of their own.
        /// </summary>
        private void SyncInstrument()
        {
            if (variant != LiquidPipeVariant.FlowGauge)
            {
                DestroyInstrument();
                return;
            }
            if (_body == null) return;
            // A ghost gets the printed face and the pane, never the moving parts.
            if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform))
            {
                DestroyInstrument();
                return;
            }
            if (!LiquidPipeMeshBuilder.TryGetGaugeDial(family,
                    out Vector3 pivot, out Vector3 normal, out float primaryLength, out float secondaryLength))
                return;

            if (_gauge == null)
            {
                _gauge = InstrumentNeedle.Attach(_body, PointersName, pivot, pivot, normal,
                    primaryLength, secondaryLength,
                    InstrumentFace.PressureFullScale(family == PipeFamily.Gas),
                    InstrumentFace.FlowFullScale(family == PipeFamily.Gas));
            }
            if (_gauge != null) _gauge.Source = this;
        }

        private void DestroyInstrument()
        {
            if (_gauge == null) return;
            _gauge.Detach();
            _gauge = null;
        }

        /// <summary>
        /// Live instrument sample. Polled on the slow tick by the shared instrument driver.
        /// Both numbers come from Fluids/PipeTelemetry, which only ever reports movement it
        /// actually measured, so a still line reads still and a ruptured one reads ruptured.
        /// </summary>
        public InstrumentReadout ReadInstrument()
        {
            PipeSample sample = PipeTelemetry.Sample(this);
            return new InstrumentReadout
            {
                Primary = sample.PressureBar,
                Secondary = sample.FlowLps,
                State = sample.State
            };
        }

        /// <summary>True when at least one of this run's own ports really meets another pipe.</summary>
        public bool HasMatedPort()
        {
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(this, p, out Vector3 position, out _, out _)) continue;
                if (PipeSnap.IsPortMated(position, this)) return true;
            }
            return false;
        }

        // ── Collider ─────────────────────────────────────────────────────────

        /// <summary>
        /// The hit box follows the body, so a 5 m run is 5 m of collider and a fitting is
        /// only as big as the fitting. Placement blocking, wrenching and raycasts all read
        /// this one box, which is why it is derived from the mesh instead of the prefab.
        /// </summary>
        private void SyncCollider()
        {
            EnsureBodyCollider();
            if (_filter == null || _filter.sharedMesh == null)
            {
                _box.enabled = isActiveAndEnabled;
                return;
            }

            Bounds b = _filter.sharedMesh.bounds;
            _box.center = b.center;
            _box.size = new Vector3(
                Mathf.Max(0.22f, b.size.x),
                Mathf.Max(0.22f, b.size.y),
                Mathf.Max(0.22f, b.size.z));
            _box.isTrigger = false;
            _box.enabled = isActiveAndEnabled;
        }
    }
}
