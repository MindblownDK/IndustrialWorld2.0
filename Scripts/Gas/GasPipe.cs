// Assets/Scripts/VoxelEngine/Gas/GasPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║              UNIVERSAL GAS PIPE SEGMENT (21.3.0)                  ║
// ║                                                                  ║
// ║  Carries steam, hydrogen and oxygen between machines. Reachability ║
// ║  belongs to GasNetwork off a grid and GridGasNetwork on one, and   ║
// ║  neither is touched here: this component is the identity those two ║
// ║  authorities read plus the body it draws.                         ║
// ║                                                                  ║
// ║  Gas draws the SAME seven fittings as the liquid pipe on a slim    ║
// ║  barrel. It owns the object's visuals, destroys any visual an      ║
// ║  older prefab still carries, and publishes its open ports and its  ║
// ║  cargo to the placement snap, the glass core and the burst.        ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.Fluids;
using VoxelEngine.GridSystem;
using VoxelEngine.Maritime;
using VoxelEngine.Rendering;

namespace VoxelEngine.Gas
{
    [RequireComponent(typeof(PlacedBlock))]
    public class GasPipe : MonoBehaviour, IInstrumentSource
    {
        [Header("Flow")]
        [Tooltip("Max pressure this pipe can handle (arbitrary units).")]
        public float maxPressure = 100f;
        [Tooltip("World-space search radius for other pipes. Capped at one detail " +
                 "cell (≈0.5 m) by the topology manager so pipes can't reach across gaps.")]
        public float connectRadius = 1.5f;

        [Header("Shape")]
        [Tooltip("Fitting this segment was placed as. Driven by LiquidPipeSelection.")]
        public LiquidPipeVariant variant = LiquidPipeVariant.Straight;
        [Tooltip("Straight-run length in whole metres (1-5). Ignored by fittings.")]
        public int straightLength = LiquidPipeDefinition.MinStraightSteps;
        [Tooltip("Gas pipes carry the gas port rule. Liquid pipes are Liquid.")]
        public PipeFamily family = PipeFamily.Gas;
        [Tooltip("Render as a borosilicate barrel with the carried gas visible inside.")]
        public bool isGlass = false;

        /// <summary>Gas this run currently carries. Resolved by the shared pipe ticker.</summary>
        [System.NonSerialized] public GasType? carriedGas;
        /// <summary>True while the run is fed by a non-empty source, which animates the core.</summary>
        [System.NonSerialized] public bool flowing;

        // Instrument memory: the flow reading is the change in stored gas between two slow
        // ticks, so the previous sample and its timestamp live on the pipe and die with it.
        [System.NonSerialized] public float meterVolume;
        [System.NonSerialized] public float meterStamp;

        [System.NonSerialized] public List<GasPipe> neighbours = new();

        /// <summary>Every placed gas pipe, so snapping and leaks never need a physics query.</summary>
        public static readonly List<GasPipe> All = new List<GasPipe>(32);

        private const string BodyName = "PipeBody";
        private const string CoreName = "PipeCore";
        private const string PointersName = "GaugePointers";

        private static readonly GasType[] ServiceTypes =
        {
            GasType.Steam,
            GasType.Hydrogen,
            GasType.Oxygen,
            GasType.ExhaustGas
        };

        private Transform _body;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private BoxCollider _box;

        private Transform _core;
        private MeshFilter _coreFilter;
        private MeshRenderer _coreRenderer;
        private Material _coreMaterial;
        private InstrumentNeedle _gauge;
        // Resolved once, on wake, so a readout never does a parent lookup per tick.
        private GridBlock _gridBlock;
        private bool _flowRegistered;

        private void Awake()
        {
            // Same contract as the liquid pipe: this component owns the visuals, and the
            // retired arm builder is removed before it can take the shaped body away.
            EnsureBody();
            PurgeLegacyVisuals();
            RebuildVisuals();
        }

        private void OnEnable()
        {
            if (_filter == null || _filter.sharedMesh == null)
            {
                EnsureBody();
                PurgeLegacyVisuals();
                RebuildVisuals();
            }
            SyncCollider();
            // Use the same registration seam as liquid pipes: ghosts stay unregistered,
            // while a real pipe notifies snap, network and manifold owners immediately.
            EnsureRegistered();
        }

        /// <summary>
        /// A grid pipe is instantiated and reparented inside the same frame the placement ghost
        /// exists, and the ghost flag is global: a real pipe enabled in that window used to skip
        /// registration for good and stay invisible to every snap and network walk. Start runs
        /// after the window closes, so it is where the registration is made good.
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
                GridGasNetwork.Instance?.SetDirty();
            }
            if (_gridBlock == null) _gridBlock = ResolveGridBlock();
            GasNetwork.EnsureInstance();
            GasNetwork.Instance?.Register(this);
            if (registeredNow) NotifyPlumbingChanged();
        }

        private void NotifyPlumbingChanged()
        {
            if (!isActiveAndEnabled
                || VoxelEngine.Building.BuildSystem.IsCreatingGhost
                || VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform)) return;
            VoxelEngine.Fluids.PipeSnap.NotifyTopologyChanged();
            GridGasNetwork.Instance?.SetDirty();
            GridCustomEngine.NotifyPlumbingTopologyChanged(transform.position,
                GridSize.Small.CellSize() * 5.15f + 0.25f);
            if (All.Contains(this)) ManifoldBundles.NotifyPipeChanged(this);
        }

        private void OnDisable()
        {
            Collider[] removedColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < removedColliders.Length; i++)
                if (removedColliders[i] != null) removedColliders[i].enabled = false;
            All.Remove(this);
            GasNetwork.Instance?.Unregister(this);
            GridGasNetwork.Instance?.SetDirty();
            VoxelEngine.Maritime.ManifoldBundles.NotifySevered(this);
            VoxelEngine.Fluids.PipeSnap.NotifyTopologyChanged();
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
        /// Applies a wheel selection and redraws in one call, so no placement path has to
        /// remember which of "set the fields" and "rebuild the body" it still owes.
        /// </summary>
        public void ApplyShape(LiquidPipeVariant shape, int length)
        {
            variant = shape;
            straightLength = length;
            family = PipeFamily.Gas;
            EnsureBody();
            PurgeLegacyVisuals();
            RebuildVisuals();
            // RebuildVisuals owns the single placement/rotation/restore notification.
        }

        /// <summary>
        /// Rebuilds the body from <see cref="variant"/> and <see cref="straightLength"/>.
        /// The mesh and the materials are shared caches, so this assigns references and
        /// allocates nothing.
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
                return false;
            }
            return hasMesh;
        }

        // ── Materials ────────────────────────────────────────────────────────

        private void ApplyMaterials()
        {
            if (_renderer == null) return;

            Material[] mats = LiquidPipeMeshBuilder.GetSharedMaterials(family, isGlass);
            if (mats != null) _renderer.sharedMaterials = mats;
            _renderer.enabled = true;
        }

        // ── Cargo ────────────────────────────────────────────────────────────

        /// <summary>
        /// Re-reads the cargo on every placed glass gas pipe. Driven by PipeFlowDriver's slow
        /// tick, so no gas pipe ever owns an Update.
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
            GasType? gas = null;
            bool charged = false;
            ScanSources(ref gas, ref charged);
            SetCarriedFluid(gas, charged);
        }

        /// <summary>
        /// Finds what this run is fed with. Off a grid the nearest gas tank on the network
        /// knows its own type; on a grid GridGasNetwork is the one authority asked.
        /// </summary>
        // ── Instrument ───────────────────────────────────────────────────────

        /// <summary>
        /// The gauge fitting mounts a pointer head; every other fitting tears one down. The
        /// pointers follow the body, die with it, and are driven by the shared pipe ticker.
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
        /// Live instrument sample. Polled on the slow tick by the shared instrument driver;
        /// both numbers come from Fluids/PipeTelemetry, which only reports measured movement.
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

        /// <summary>True when one of this pipe's open flanges is plugged onto a gas socket of the target.</summary>
        internal bool IsPlumbedTo(Component target)
        {
            if (target == null) return false;
            Transform root = target.transform;
            Vector3 rootPosition = root.position;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                string name = child.name;
                bool gasPort = false;
                for (int i = 0; i < VoxelEngine.Maritime.MaritimePorts.GasPrefixes.Length; i++)
                {
                    if (name.StartsWith(VoxelEngine.Maritime.MaritimePorts.GasPrefixes[i],
                        System.StringComparison.Ordinal)) { gasPort = true; break; }
                }
                if (!gasPort) continue;
                Vector3 fallback = child.position - rootPosition;
                Vector3 outward = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(child,
                    fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.up);
                // 21.7.1 — the mouth the seat used, or the answer would differ from the snap.
                var socketBlock = root.GetComponentInParent<VoxelEngine.GridSystem.GridBlock>();
                Vector3 mouth = VoxelEngine.Maritime.MaritimePorts.SocketMouth(socketBlock, child, outward);
                if (PipeSnap.IsPluggedIntoSocket(this, mouth, outward)) return true;
            }
            return false;
        }

        /// <summary>True when at least one of this pipe's own ports really meets another pipe.</summary>
        public bool HasMatedPort()
        {
            for (int p = 0; p < PipeSnap.MaxPorts; p++)
            {
                if (!PipeSnap.TryGetPortPose(this, p, out Vector3 position, out _, out _)) continue;
                if (PipeSnap.IsPortMated(position, this)) return true;
            }
            return false;
        }

        private void ScanSources(ref GasType? gas, ref bool charged)
        {
            var network = GasNetwork.Instance;
            if (network != null)
            {
                for (int i = 0; i < ServiceTypes.Length; i++)
                {
                    var tank = network.FindTankNear(transform.position, ServiceTypes[i], false, 4f);
                    if (tank == null) continue;
                    // 21.3.1: that search is a radius, and a radius is not a connection. A tank
                    // only lights this run when the run is genuinely plumbed - plugged onto the
                    // tank's own gas socket, or mated flange to flange somewhere along itself.
                    // A pipe lying against a tank wall now carries nothing, which is the whole
                    // point of the change.
                    if (!IsPlumbedTo(tank) && !HasMatedPort()) continue;
                    if (!gas.HasValue) gas = tank.EffectiveType;
                    if (tank.storedAmount > 0.001f) { charged = true; return; }
                }
            }

            // One sweep per endpoint per slow tick, shared with the instruments.
            GridBlock gridBlock = GetGridBlock();
            if (gridBlock == null) return;
            if (!VoxelEngine.Fluids.PipeTelemetry.TryReadGridGas(gridBlock, out GasType found, out float stored)) return;
            if (stored <= 0.01f) return;
            gas = found;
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
        /// The gas currently inside this run, and whether it is moving. Called by the shared
        /// ticker and by every placement/restore seam - never from a frame.
        /// </summary>
        public void SetCarriedFluid(GasType? gas, bool moving)
        {
            if (carriedGas == gas && flowing == moving) return;
            carriedGas = gas;
            flowing = moving;
            if (isGlass) ApplyCore();
            // A service change re-tints the hardware on this run in place. No mesh work.
            VoxelEngine.Maritime.ManifoldBundles.NotifyServiceChanged(this);
        }

        /// <summary>True when this run is holding live cargo - the rupture precondition.</summary>
        public bool HasLiveCargo()
        {
            if (!carriedGas.HasValue) ResolveCargo();
            return carriedGas.HasValue && flowing;
        }

        /// <summary>
        /// Takes up to <paramref name="litres"/> of this run's cargo for a leak. Returns what
        /// was actually drawn, so a burst really empties the tank it is fed by.
        /// </summary>
        public float TryDrawLeak(float litres)
        {
            if (litres <= 0f) return 0f;
            float drawn = 0f;

            var network = GasNetwork.Instance;
            if (network != null)
            {
                for (int i = 0; i < ServiceTypes.Length && drawn < litres; i++)
                {
                    GasType type = carriedGas.HasValue ? carriedGas.Value : ServiceTypes[i];
                    var tank = network.FindTankNear(transform.position, type, false, 4f);
                    if (tank == null) continue;
                    drawn += tank.TryTake(type, litres - drawn);
                    break;
                }
            }

            if (drawn < litres)
            {
                var gridNetwork = GridGasNetwork.Instance;
                var gridBlock = GetGridBlock();
                if (gridNetwork != null && gridBlock != null)
                {
                    GasType type = carriedGas.HasValue ? carriedGas.Value : GasType.Steam;
                    if (gridNetwork.AvailableGasFor(gridBlock, type) > 0.01f)
                        drawn += gridNetwork.DrawGasFor(gridBlock, type, litres - drawn);
                }
            }

            if (drawn > 0f) SetCarriedFluid(carriedGas, true);
            return drawn;
        }

        // ── Glass cargo core ─────────────────────────────────────────────────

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

            Material material = LiquidPipeMeshBuilder.GetSharedGasCoreMaterial(carriedGas, flowing);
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

        // ── Collider ─────────────────────────────────────────────────────────

        /// <summary>The hit box follows the body, so a run is as long as the run.</summary>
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
                Mathf.Max(0.20f, b.size.x),
                Mathf.Max(0.20f, b.size.y),
                Mathf.Max(0.20f, b.size.z));
            _box.isTrigger = false;
            _box.enabled = isActiveAndEnabled;
        }
    }
}
