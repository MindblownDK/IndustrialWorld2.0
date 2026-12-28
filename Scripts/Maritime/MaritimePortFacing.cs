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

        /// <summary>Idempotent: a port that already has a body keeps it.</summary>
        public void EnsureSocketCollider()
        {
            if (GetComponent<Collider>() != null) return;
            if (GetComponentInChildren<Collider>(true) != null) return;
            var socket = gameObject.AddComponent<SphereCollider>();
            socket.isTrigger = true;
            socket.radius = 0.10f;
            socket.center = Vector3.zero;
        }
    }
}
