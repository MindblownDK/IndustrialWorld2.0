// Assets/Scripts/VoxelEngine/Fluids/WaterPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║            LIQUID PIPE SEGMENT (21.2.0 shape cutover)             ║
// ║                                                                  ║
// ║  Flow still belongs to FluidNetwork / FluidNetworkManager, and    ║
// ║  reachability still belongs to GridLiquidNetwork on a grid and    ║
// ║  FluidNetworkManager off it. This component is only the identity  ║
// ║  those authorities read plus the body it draws.                   ║
// ║                                                                  ║
// ║  21.2.0 retired the arm visual: the pipe draws the fitting the    ║
// ║  wheel selected (Fluids/LiquidPipeMeshBuilder) instead of a cube  ║
// ║  that grew arms toward anything it could smell. One mesh and one  ║
// ║  four-material set are shared by every pipe of the same shape, so  ║
// ║  a pipe owns neither and removing one destroys nothing.           ║
// ╚══════════════════════════════════════════════════════════════════╝

using UnityEngine;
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
        [Tooltip("Glass pipes draw a lighter shell so two runs of one tier are told apart.")]
        public bool isGlass = false;

        private static readonly Color ShellSolid = new Color(0.62f, 0.64f, 0.67f);
        private static readonly Color ShellGlass = new Color(0.74f, 0.85f, 0.92f);

        private Transform _body;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private BoxCollider _box;

        private void Awake()
        {
            // Prefabs authored before this round still carry the arm builder. Disable it
            // first so it cannot paint this frame, then drop it - a placed pipe must never
            // draw a second, arm-shaped body underneath its fitted one.
            var legacy = GetComponent<VoxelEngine.Networks.PipeVisualBuilder>();
            if (legacy != null)
            {
                legacy.enabled = false;
                Destroy(legacy);
            }

            EnsureBody();
            RebuildVisuals();
        }

        private void EnsureBody()
        {
            if (_body != null) return;

            _body = transform.Find("PipeBody");
            if (_body == null)
            {
                var go = new GameObject("PipeBody");
                go.transform.SetParent(transform, false);
                go.layer = gameObject.layer;
                _body = go.transform;
            }

            _filter = _body.GetComponent<MeshFilter>();
            if (_filter == null) _filter = _body.gameObject.AddComponent<MeshFilter>();

            _renderer = _body.GetComponent<MeshRenderer>();
            if (_renderer == null) _renderer = _body.gameObject.AddComponent<MeshRenderer>();

            if (_box == null) _box = GetComponent<BoxCollider>();
        }

        /// <summary>
        /// Rebuilds the body from <see cref="variant"/> and <see cref="straightLength"/>.
        /// Cheap on purpose: the mesh and the four materials are shared caches, so a
        /// rebuild after a wheel change assigns references and allocates nothing.
        /// </summary>
        public void RebuildVisuals()
        {
            EnsureBody();
            if (_filter == null) return;

            _filter.sharedMesh = LiquidPipeMeshBuilder.GetSharedMesh(variant, straightLength);
            ApplyMaterials();
            SyncCollider();
        }

        /// <summary>
        /// Assigns the four shared materials. The band is the SERVICE band: a pipe carries a
        /// family, not a fluid, because the fluid is known to the tank or the consumer at
        /// the other end of the run and never to the segment. Nothing here samples a network
        /// and nothing here runs on a frame - a pipe changes colour only when it is built or
        /// re-shaped, and it never owns a material of its own.
        /// </summary>
        private void ApplyMaterials()
        {
            if (_renderer == null) return;

            Material[] mats = isGlass
                ? LiquidPipeMeshBuilder.GetSharedMaterials(ShellGlass, LiquidPipeDefinition.BandColorFor(family))
                : LiquidPipeMeshBuilder.GetSharedMaterials(family);
            if (mats != null) _renderer.sharedMaterials = mats;
            _renderer.enabled = true;
        }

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
