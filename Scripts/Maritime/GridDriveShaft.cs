// Assets/Scripts/VoxelEngine/Maritime/GridDriveShaft.cs
//
// Drive Shaft — the torque conduit. Passes torque linearly from an engine
// toward a propeller, gearbox or generator. If the shaft is disabled or
// destroyed, torque stops flowing downstream (handled by the Broken flag
// in MechanicalPropagationJob).

using UnityEngine;

namespace VoxelEngine.Maritime
{
    public class GridDriveShaft : MaritimeBlockBase
    {
        public override MechanicalNodeType NodeType => MechanicalNodeType.Shaft;

        [Header("Shaft")]
        [Tooltip("Max RPM this shaft can handle before shearing (visual only for now).")]
        public float maxSafeRPM = 3000f;

        /// <summary>Current RPM passing through (written back by ApplyResults).</summary>
        public float CurrentRPM { get; private set; }

        private Transform _coupling;
        private Transform _bodySpin;
        private Quaternion _bodySpinBase = Quaternion.identity;
        private Renderer _couplingRenderer;
        private Renderer _bodyRenderer;
        private bool _visualBuilt;
        private float _phase;
        private float _visualRpm;

        // Same readable-rotation cap the engine rig uses, so a shaft at engine speed
        // reads as a fast blur-free spin and never strobes backwards on a 60 Hz display.
        private const float VisualRevPerSecCap = 2.6f;

        public override void OnPlaced()
        {
            base.OnPlaced();
            if (string.IsNullOrEmpty(blockName) || blockName == "Armor Block")
                blockName = "Drive Shaft";
            EnsureCouplingVisual();
        }

        /// <summary>
        /// Cosmetic only. A shaft used to receive CurrentRPM and never move, so a fully
        /// plumbed drivetrain looked dead while the engine beside it turned. This adds one
        /// knurled coupling collar at the output end and turns it at the RPM the
        /// propagation job reports - no simulation is read or written here.
        /// </summary>
        private void EnsureCouplingVisual()
        {
            if (_visualBuilt) return;
            _visualBuilt = true;

            _bodyRenderer = GetComponentInChildren<MeshRenderer>(true);

            // Spin the shaft's own spline mesh as well as the collar, so the part the
            // player actually sees turning is the part the drivetrain drives. It is only
            // safe when that mesh's pivot already sits on the block centre - a mesh offset
            // from the centre would orbit the block instead of rotating about its axis.
            if (_bodyRenderer != null && _bodyRenderer.transform != transform)
            {
                Transform body = _bodyRenderer.transform;
                if (body.localPosition.sqrMagnitude <= 0.0004f)
                {
                    _bodySpin = body;
                    _bodySpinBase = body.localRotation;
                }
            }

            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "ShaftCoupling";
            go.layer = gameObject.layer;
            var primCollider = go.GetComponent<Collider>();
            if (primCollider != null) { primCollider.enabled = false; Destroy(primCollider); }

            float cs = EffectiveCellSize > 0.0001f ? EffectiveCellSize : 0.5f;
            var t = go.transform;
            t.SetParent(transform, false);
            // A Unity cylinder primitive is 1 unit of diameter and 2 units long, so the
            // scale below is diameter/length, not a multiplier on the cell: at 1.12 * cs
            // the collar was a cell-sized drum swallowing the whole hub. This hugs the
            // shaft: roughly a fifth of a cell across, half a cell long.
            t.localPosition = new Vector3(0f, 0f, cs * 0.30f);
            t.localScale = new Vector3(cs * 0.22f, cs * 0.16f, cs * 0.22f);
            // A primitive cylinder runs along local Y; tilt it onto the block's local Z
            // shaft line once, then spin about its own axis in Update.
            _coupling = t;
            _coupling.localRotation = CouplingPose(0f);

            _couplingRenderer = go.GetComponent<MeshRenderer>();
            if (_couplingRenderer != null && _bodyRenderer != null)
                _couplingRenderer.sharedMaterial = _bodyRenderer.sharedMaterial;
        }

        private static Quaternion CouplingPose(float phaseRad)
            => Quaternion.Euler(90f, 0f, 0f) * Quaternion.AngleAxis(phaseRad * Mathf.Rad2Deg, Vector3.up);

        private void Update()
        {
            if (!_visualBuilt) EnsureCouplingVisual();
            if (_coupling == null) return;

            // Off screen costs nothing: the renderer already knows, so no camera lookup
            // and no allocation happen on the render frame.
            if (_couplingRenderer != null && !_couplingRenderer.isVisible
                && (_bodyRenderer == null || !_bodyRenderer.isVisible)) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            if (dt > 0.05f) dt = 0.05f;

            float target = Enabled ? Mathf.Clamp(CurrentRPM, 0f, maxSafeRPM * 2f) : 0f;
            _visualRpm = Mathf.MoveTowards(_visualRpm, target,
                (target > _visualRpm ? 2600f : 900f) * dt);

            float revPerSec = _visualRpm * (1f / 60f);
            if (revPerSec > VisualRevPerSecCap) revPerSec = VisualRevPerSecCap;
            _phase += dt * revPerSec * Mathf.PI * 2f;
            if (_phase > Mathf.PI * 200f) _phase -= Mathf.PI * 200f;

            _coupling.localRotation = CouplingPose(_phase);
            if (_bodySpin != null)
                _bodySpin.localRotation = _bodySpinBase * Quaternion.AngleAxis(_phase * Mathf.Rad2Deg, Vector3.forward);
        }

        public override void PopulateMaritimeNode(ref MechanicalNode node)
        {
            node.MaxRPM = maxSafeRPM;
            node.GearRatio = 1f; // direct pass-through
        }

        public override void RefreshMaritimeNode(ref MechanicalNode node, float throttle)
        {
            // A disabled shaft severs the chain.
            if (!Enabled)
                node.SetFlag(MechanicalFlags.Broken);
            else
                node.ClearFlag(MechanicalFlags.Broken);
        }

        public override void ApplyResults(in MechanicalNode node)
        {
            CurrentRPM = node.CurrentRPM;
        }
    }
}
