// Assets/Scripts/VoxelEngine/Maritime/MaritimePortFacing.cs
//
// Tiny data tag on maritime attachment ports: the LOCAL direction (relative
// to the port's direct parent — always the machine/model root) a connecting
// block should attach FROM. Every port built by MaritimeMeshBuilder.Port()
// and the liquid-tank markers in Step 13 carry one, so snapping, ghost
// rotation and pipe visuals read TRUE authored port orientation instead of
// guessing an axis from a position offset (which mis-aimed ports that sit
// near a machine's centre line).

using UnityEngine;

namespace VoxelEngine.Maritime
{
    [DisallowMultipleComponent]
    public class MaritimePortFacing : MonoBehaviour
    {
        [Tooltip("Outward attach direction in the port's PARENT (machine root) space. +Z of the port container is aligned to this for mesh-builder ports.")]
        public Vector3 localOutward = Vector3.forward;

        /// <summary>
        /// A socket has to be findable, and the snap finds sockets with a physics query.
        /// Every port builder in the project strips the primitive colliders off its visual
        /// discs and nothing ever put one back, so no named port could be discovered at all:
        /// aiming a pipe at a port found nothing and the run fell back to the grid cell it
        /// stood in - a metre off a 2.5 m cell face, which is a pipe floating beside the hull
        /// it was meant to be bolted to. One trigger gives the socket a body without giving
        /// it a wall: the placement overlap rule skips triggers, so a port never blocks a
        /// placement, and the socket probe asks for triggers explicitly.
        /// </summary>
        private void Awake() => EnsureSocketCollider();

        private void OnEnable() => EnsureSocketCollider();

        /// <summary>Idempotent: a port keeps one usable trigger, including after an engine rebuild.</summary>
        public void EnsureSocketCollider()
        {
            // A disabled trigger must be re-enabled, not mistaken for a reason to skip creation.
            // Non-trigger primitive colliders are stale visual geometry after a rebuild: disable
            // them instead of letting them block pipe clearance. The port transform and every
            // live socket trigger stay intact, including on a port with an attached pipe.
            Collider[] existing = GetComponentsInChildren<Collider>(true);
            bool hasTrigger = false;
            for (int i = 0; i < existing.Length; i++)
            {
                Collider collider = existing[i];
                if (collider == null) continue;
                if (collider.isTrigger)
                {
                    collider.enabled = true;
                    hasTrigger = true;
                }
                else collider.enabled = false;
            }
            if (hasTrigger) return;
            var socket = gameObject.AddComponent<SphereCollider>();
            socket.isTrigger = true;
            socket.radius = 0.10f;
            socket.center = Vector3.zero;
        }
    }
}
