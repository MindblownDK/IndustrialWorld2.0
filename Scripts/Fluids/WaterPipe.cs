// Assets/Scripts/VoxelEngine/Fluids/WaterPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║            LIQUID PIPE SEGMENT (21.2.1 shape cutover)             ║
// ║                                                                  ║
// ║  Flow still belongs to FluidNetwork / FluidNetworkManager, and    ║
// ║  reachability still belongs to GridLiquidNetwork on a grid and    ║
// ║  FluidNetworkManager off it. This component is only the identity  ║
// ║  those authorities read plus the body it draws.                   ║
// ║                                                                  ║
// ║  This component OWNS the object's visuals. Anything left over     ║
// ║  from an older authoring pass - the arm builder, its "PipeVisuals" ║
// ║  child, a stretched cube - is destroyed here on spawn, so a       ║
// ║  prefab authored years ago fixes itself without being rebuilt.     ║
// ╚══════════════════════════════════════════════════════════════════╝

using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    public class WaterPipe : FluidNode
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

        /// <summary>Liquid this run currently carries. Assigned by the network, never per frame.</summary>
        [System.NonSerialized] public LiquidType? carriedFluid;
        /// <summary>True while the run is actually moving cargo, which animates the core.</summary>
        [System.NonSerialized] public bool flowing;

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
            // Order is not ours to choose: a legacy builder on this prefab runs its own
            // Awake before or after this one, and it used to destroy every mesh child that
            // was not its own - which is this body. It now retires itself on a shape pipe
            // (see PipeVisualBuilder), and whatever else an old prefab carries is removed
            // here, so the body is created last and nothing can take it away again.
            EnsureBody();
            PurgeLegacyVisuals();
            RebuildVisuals();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            // A pooled, re-enabled or re-parented pipe can arrive without a body. Cheap
            // guard: two null checks when everything is already in place.
            if (_filter == null || _filter.sharedMesh == null)
            {
                EnsureBody();
                PurgeLegacyVisuals();
                RebuildVisuals();
            }
        }

        private void OnDestroy() => SetFlow(false);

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
                go.layer = gameObject.layer;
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
        /// before the shaped body existed. A child that carries real behaviour is left alone.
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
        /// other end of the run. Nothing here samples a network and nothing runs on a frame -
        /// a pipe changes colour only when it is built or re-shaped, and it owns no material.
        /// </summary>
        private void ApplyMaterials()
        {
            if (_renderer == null) return;

            Material[] mats = LiquidPipeMeshBuilder.GetSharedMaterials(family, isGlass);
            if (mats != null) _renderer.sharedMaterials = mats;
            _renderer.enabled = true;
        }

        // ── Glass cargo core ─────────────────────────────────────────────────

        /// <summary>
        /// The liquid currently inside this run, and whether it is moving. Called by
        /// FluidNetwork when a network is rebuilt - never from a frame - so the glass core
        /// costs nothing until the cargo actually changes.
        /// </summary>
        public void SetCarriedFluid(LiquidType? fluid, bool moving)
        {
            if (!isGlass) return;
            if (carriedFluid == fluid && flowing == moving) return;
            carriedFluid = fluid;
            flowing = moving;
            ApplyCore();
        }

        /// <summary>
        /// Empty pipes stay clearly hollow: no core at all, so the barrel reads as a clean
        /// glass tube. A loaded pipe shows a calm tinted core; a moving one scrolls the
        /// shared streak map through it.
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
            LiquidPipeMeshBuilder.FlowTicker.SetFlowing(_coreMaterial, on);
            _flowRegistered = on;
        }

        // ── Collider ─────────────────────────────────────────────────────────

        /// <summary>
        /// The hit box follows the body, so a 5 m run is 5 m of collider and a fitting is
        /// only as big as the fitting. Placement blocking, wrenching and raycasts all read
        /// this one box, which is why it is derived from the mesh instead of the prefab.
        /// </summary>
        private void SyncCollider()
        {
            if (_box == null || _filter == null || _filter.sharedMesh == null) return;

            Bounds b = _filter.sharedMesh.bounds;
            _box.center = b.center;
            _box.size = new Vector3(
                Mathf.Max(0.22f, b.size.x),
                Mathf.Max(0.22f, b.size.y),
                Mathf.Max(0.22f, b.size.z));
            _box.isTrigger = false;
            _box.enabled = true;
        }
    }
}
