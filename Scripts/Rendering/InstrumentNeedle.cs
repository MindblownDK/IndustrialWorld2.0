// Assets/Scripts/VoxelEngine/Rendering/InstrumentNeedle.cs
//
// One instrument's pointers. Built by the pipe or conduit that owns the dial, parented
// under that block's own visual body, and driven by Rendering/InstrumentDriver - so an
// instrument is two shared meshes and two shared materials, and it costs nothing until
// the slow tick tells it what to read.
//
// The pointers are children of the body, not of the shared mesh: a needle has to rotate,
// and rotating geometry baked into a cached mesh would mean one mesh per gauge.

using UnityEngine;
using UnityEngine.Rendering;

namespace VoxelEngine.Rendering
{
    public sealed class InstrumentNeedle : MonoBehaviour
    {
        /// <summary>Exponential ease rate, per second. High enough to feel mechanical.</summary>
        private const float EaseRate = 5.5f;

        /// <summary>The block this instrument is bolted to. Assigned at attach time.</summary>
        public IInstrumentSource Source;

        private Transform _primary;
        private Transform _secondary;
        private Quaternion _basis = Quaternion.identity;
        private float _primaryAngle = InstrumentFace.SweepMinDegrees;
        private float _secondaryAngle = InstrumentFace.SweepMinDegrees;
        private float _primaryTarget = InstrumentFace.SweepMinDegrees;
        private float _secondaryTarget = InstrumentFace.SweepMinDegrees;
        private float _primaryFullScale = 1f;
        private float _secondaryFullScale = 1f;
        private bool _registered;
        private float _writtenPrimary = float.NaN;
        private float _writtenSecondary = float.NaN;

        /// <summary>A pointer this close to its target has nothing left to draw.</summary>
        private const float SettledDegrees = 0.05f;

        /// <summary>
        /// Builds the pointer pair under <paramref name="parent"/>. Pivots and the dial
        /// normal are in the parent's local space, so a caller passes the exact numbers its
        /// mesh builder used for the dial face. Lengths are in metres.
        /// </summary>
        public static InstrumentNeedle Attach(Transform parent, string name,
            Vector3 pivotPrimary, Vector3 pivotSecondary, Vector3 dialNormal,
            float primaryLength, float secondaryLength,
            float primaryFullScale, float secondaryFullScale)
        {
            if (parent == null) return null;

            Transform existing = parent.Find(name);
            if (existing != null)
            {
                var reused = existing.GetComponent<InstrumentNeedle>();
                if (reused != null) return reused;
            }

            var go = new GameObject(name);
            var root = go.transform;
            root.SetParent(parent, false);
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;
            root.localScale = Vector3.one;

            var needle = go.AddComponent<InstrumentNeedle>();
            needle._primaryFullScale = Mathf.Max(1e-4f, primaryFullScale);
            needle._secondaryFullScale = Mathf.Max(1e-4f, secondaryFullScale);

            Vector3 axis = dialNormal.sqrMagnitude > 1e-6f ? dialNormal.normalized : Vector3.up;
            // Local +Z of a pointer maps to the dial normal, so the blade lies in the face.
            Vector3 seed = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
            needle._basis = Quaternion.LookRotation(axis, seed);

            needle._primary = needle.CreatePointer("Pointer_Primary", pivotPrimary, primaryLength, false);
            needle._secondary = needle.CreatePointer("Pointer_Secondary", pivotSecondary, secondaryLength, true);
            needle.ApplyRotation();
            needle._writtenPrimary = needle._primaryAngle;
            needle._writtenSecondary = needle._secondaryAngle;
            return needle;
        }

        private Transform CreatePointer(string name, Vector3 pivot, float length, bool amber)
        {
            var go = new GameObject(name);
            Transform t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = pivot;
            t.localRotation = Quaternion.identity;
            t.localScale = new Vector3(length, length, length);

            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = InstrumentFace.NeedleMesh();

            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = InstrumentFace.NeedleMaterial(amber);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            int layer = gameObject.layer;
            go.layer = layer;
            return t;
        }

        /// <summary>Re-samples the owning block. Slow tick only.</summary>
        public void SampleSource()
        {
            if (!(Source is Object unitySource) || unitySource == null) return;
            InstrumentReadout readout = Source.ReadInstrument();
            SetTargets(readout.Primary, readout.Secondary);
        }

        /// <summary>Sets raw values; the dial ranges do the normalising.</summary>
        public void SetTargets(float primary, float secondary)
        {
            _primaryTarget = InstrumentFace.AngleFor(primary / _primaryFullScale);
            _secondaryTarget = InstrumentFace.AngleFor(secondary / _secondaryFullScale);
        }

        /// <summary>
        /// Frame-rate independent exponential approach. Deliberately not a constant-speed
        /// lerp: a real movement is fast at the start of a swing and settles, and this can
        /// never overshoot into a wobble the way a spring can.
        /// </summary>
        public void Ease(float dt)
        {
            if (dt <= 0f) return;
            float k = 1f - Mathf.Exp(-EaseRate * dt);
            _primaryAngle = Mathf.Lerp(_primaryAngle, _primaryTarget, k);
            _secondaryAngle = Mathf.Lerp(_secondaryAngle, _secondaryTarget, k);
            // A settled pointer is a still pointer: it writes no transform at all, so a gauge
            // standing on a steady line costs an exp() and two compares per frame and nothing
            // else. It writes again the moment a reading moves.
            if (Mathf.Abs(_primaryAngle - _writtenPrimary) < SettledDegrees
                && Mathf.Abs(_secondaryAngle - _writtenSecondary) < SettledDegrees) return;
            ApplyRotation();
            _writtenPrimary = _primaryAngle;
            _writtenSecondary = _secondaryAngle;
        }

        private void ApplyRotation()
        {
            // The needle mesh points along +Y, so a reading of 90 degrees is no rotation.
            if (_primary != null)
                _primary.localRotation = _basis * Quaternion.AngleAxis(_primaryAngle - 90f, Vector3.forward);
            if (_secondary != null)
                _secondary.localRotation = _basis * Quaternion.AngleAxis(_secondaryAngle - 90f, Vector3.forward);
        }

        /// <summary>Tears the pointers down with the instrument. Shared art is never destroyed.</summary>
        public void Detach()
        {
            InstrumentDriver.Unregister(this);
            _registered = false;
            Source = null;
            if (gameObject == null) return;
            if (Application.isPlaying) Destroy(gameObject);
            else DestroyImmediate(gameObject);
        }

        private void OnEnable()
        {
            // A placement ghost carries its behaviours, and its pointers are mounted after the
            // instantiate flag has already been cleared - so both signals are checked. An
            // instrument on a ghost must never register, never sample and never start the
            // ticker: that preview follows the crosshair and is rebuilt on every wheel turn.
            if (VoxelEngine.Building.BuildSystem.IsCreatingGhost) return;
            if (VoxelEngine.Building.BuildSystem.IsGhostHierarchy(transform)) return;
            if (!Application.isPlaying) return;

            // One clock for the whole system: the pipe ticker already exists, so an instrument
            // asks it to start rather than bringing a second driver into the world. On a dry
            // line nothing is scrolling, and this is what keeps the pointers alive.
            VoxelEngine.Fluids.PipeFlowDriver.EnsureRunning();

            InstrumentDriver.Register(this);
            _registered = true;
        }

        private void OnDisable()
        {
            if (!_registered) return;
            InstrumentDriver.Unregister(this);
            _registered = false;
        }

        private void OnDestroy()
        {
            InstrumentDriver.Unregister(this);
            _registered = false;
        }
    }
}
