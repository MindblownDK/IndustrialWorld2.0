// Assets/Scripts/VoxelEngine/Gas/GasPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║              UNIVERSAL GAS PIPE SEGMENT (21.2.1)                  ║
// ║                                                                  ║
// ║  Carries steam, hydrogen and oxygen between machines. Reachability ║
// ║  belongs to GasNetwork off a grid and GridGasNetwork on one, and   ║
// ║  neither is touched here: this component is the identity those two ║
// ║  authorities read plus the body it draws.                         ║
// ║                                                                  ║
// ║  Gas draws the SAME seven fittings as the liquid pipe on a slim    ║
// ║  barrel: one variant set, one mesh builder, one material set. Gas  ║
// ║  differs by its port rule (PipeFamily.Gas), its slate band and its ║
// ║  half-width barrel. It owns the object's visuals and destroys any  ║
// ║  visual an older prefab still carries.                            ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.Fluids;
using VoxelEngine.Maritime;

namespace VoxelEngine.Gas
{
    [RequireComponent(typeof(PlacedBlock))]
    public class GasPipe : MonoBehaviour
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

        /// <summary>Gas this run currently carries. Assigned by the network, never per frame.</summary>
        [System.NonSerialized] public GasType? carriedGas;
        /// <summary>True while the run is actually moving cargo, which animates the core.</summary>
        [System.NonSerialized] public bool flowing;

        [System.NonSerialized] public List<GasPipe> neighbours = new();

        private const string BodyName = "PipeBody";
        private const string CoreName = "PipeCore";

        private Transform _body;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private BoxCollider _box;

        private Transform _core;
        private MeshFilter _coreFilter;
        private MeshRenderer _coreRenderer;
        private Material _coreMaterial;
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

            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return;
            GasNetwork.EnsureInstance();
            GasNetwork.Instance?.Register(this);
        }

        private void OnDisable() => GasNetwork.Instance?.Unregister(this);

        private void OnDestroy() => SetFlow(false);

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

            _filter.sharedMesh = LiquidPipeMeshBuilder.GetSharedMesh(variant, straightLength, family);
            ApplyMaterials();
            ApplyCore();
            SyncCollider();
        }

        private void EnsureBody()
        {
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

            if (_box == null) _box = GetComponent<BoxCollider>();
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

        // ── Glass cargo core ─────────────────────────────────────────────────

        /// <summary>
        /// The gas currently inside this run, and whether it is moving. Called by GasNetwork
        /// when a network is rebuilt - never from a frame - so the glass core costs nothing
        /// until the cargo actually changes.
        /// </summary>
        public void SetCarriedFluid(GasType? gas, bool moving)
        {
            if (!isGlass) return;
            if (carriedGas == gas && flowing == moving) return;
            carriedGas = gas;
            flowing = moving;
            ApplyCore();
        }

        /// <summary>
        /// An empty line stays clearly hollow. A loaded one shows a thin pale core, and a
        /// moving one drifts the shared streak map along the run.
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
            LiquidPipeMeshBuilder.FlowTicker.SetFlowing(_coreMaterial, on);
            _flowRegistered = on;
        }

        // ── Collider ─────────────────────────────────────────────────────────

        /// <summary>The hit box follows the body, so a run is as long as the run.</summary>
        private void SyncCollider()
        {
            if (_box == null || _filter == null || _filter.sharedMesh == null) return;

            Bounds b = _filter.sharedMesh.bounds;
            _box.center = b.center;
            _box.size = new Vector3(
                Mathf.Max(0.20f, b.size.x),
                Mathf.Max(0.20f, b.size.y),
                Mathf.Max(0.20f, b.size.z));
            _box.isTrigger = false;
            _box.enabled = true;
        }
    }
}
