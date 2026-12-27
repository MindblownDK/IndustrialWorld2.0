// Assets/Scripts/VoxelEngine/Gas/GasPipe.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║              UNIVERSAL GAS PIPE SEGMENT (21.2.0)                  ║
// ║                                                                  ║
// ║  Carries steam, hydrogen and oxygen between machines. Reachability ║
// ║  belongs to GasNetwork off a grid and GridGasNetwork on one, and   ║
// ║  neither is touched here: this component is the identity those two ║
// ║  authorities read plus the body it draws.                         ║
// ║                                                                  ║
// ║  21.2.0 draws gas on the SAME seven fittings as the liquid pipe -  ║
// ║  one variant set, one mesh builder, one material set. Gas differs  ║
// ║  only by its port rule (PipeFamily.Gas) and its slate band.        ║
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
        [Tooltip("Render as a lighter glass shell with the carried gas visible through it.")]
        public bool isGlass = false;

        [System.NonSerialized] public List<GasPipe> neighbours = new();

        private static readonly Color ShellSolid = new Color(0.66f, 0.60f, 0.44f);
        private static readonly Color ShellGlass = new Color(0.80f, 0.78f, 0.62f);

        private Transform _body;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private BoxCollider _box;

        private void Awake()
        {
            // The arm visual retired in 21.2.0. Prefabs authored before this round still
            // carry the builder; disable it so it cannot paint this frame, then drop it.
            var legacy = GetComponent<VoxelEngine.Networks.PipeVisualBuilder>();
            if (legacy != null)
            {
                legacy.enabled = false;
                Destroy(legacy);
            }

            EnsureBody();
            RebuildVisuals();
        }

        private void OnEnable()
        {
            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return;
            GasNetwork.EnsureInstance();
            GasNetwork.Instance?.Register(this);
        }
        private void OnDisable() => GasNetwork.Instance?.Unregister(this);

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
        /// The mesh and the four materials are shared caches, so this assigns references
        /// and allocates nothing.
        /// </summary>
        public void RebuildVisuals()
        {
            EnsureBody();
            if (_filter == null) return;

            _filter.sharedMesh = LiquidPipeMeshBuilder.GetSharedMesh(variant, straightLength);
            ApplyMaterials();
            SyncCollider();
        }

        private void ApplyMaterials()
        {
            if (_renderer == null) return;

            Material[] mats = isGlass
                ? LiquidPipeMeshBuilder.GetSharedMaterials(ShellGlass, BandTint())
                : LiquidPipeMeshBuilder.GetSharedMaterials(family);
            if (mats != null) _renderer.sharedMaterials = mats;
            _renderer.enabled = true;
        }

        private static Color BandTint() => LiquidPipeDefinition.BandColorFor(PipeFamily.Gas);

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
