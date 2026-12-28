// Assets/Scripts/VoxelEngine/Maritime/MaritimePorts.cs
//
// One source of truth for the named attachment-port locators the Maritime
// mesh builder puts on its machine models. Runtime code references these
// prefixes for snapping (Builder/BuildSystem), visual pipe arms (WaterPipe/
// GasPipe), network topology (GridLiquidNetwork) and machine consumption
// (engine oxygen feed) — never hard-code a prefix outside this file.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;

namespace VoxelEngine.Maritime
{
    public static class MaritimePorts
    {
        /// <summary>Liquid-only ports (fuel / coolant / generic liquid IO).
        /// Liquid pipes magnet onto these — and ONLY these. Steam moved to the
        /// gas family (it is a gas and belongs on GasPipe runs).</summary>
        public static readonly string[] LiquidPrefixes =
        {
            "Port_FuelInput", "Port_CoolantInput",
            "Port_LiquidInput", "Port_WaterInput", "Port_LiquidIO", "Port_WaterIO",
            "Port_WaterIntake", "Port_WaterOutlet",
        };

        /// <summary>Gas-only ports (oxygen feed, exhaust-gas tap, generic gas
        /// IO incl. steam). Gas pipes magnet onto these — and ONLY these.
        /// (The residual-heat steam port was removed by request — exhaust is
        /// the one and only hot-gas hookup.)</summary>
        public static readonly string[] GasPrefixes =
        {
            "Port_OxygenInput", "Port_OxygenOutput", "Port_ExhaustGasIO",
            "Port_ExhaustOutput", // an engine's own exhaust flange: a gas run may be led off it
            "Port_GasInput", "Port_GasOutput", "Port_GasIO",
            "Port_HydrogenInput", "Port_HydrogenOutput",
        };

        /// <summary>Item ports (solid-fuel intake on the Crude Inline-4, generic item IO).
        /// Item pipes magnet onto these.</summary>
        public static readonly string[] ItemPrefixes =
        {
            "Port_ItemIntake", "Port_ItemIO", "Port_ItemInput",
        };

        /// <summary>Engine exhaust outputs (exhaust pipes + gas taps snap here).</summary>
        public static readonly string[] ExhaustOutputPrefixes = { "Port_ExhaustOutput" };

        /// <summary>Shaft/rotation ports (drive shafts, gearboxes, generators, propellers).</summary>
        public static readonly string[] ShaftPrefixes =
        {
            "Port_ShaftOutput", "Port_ShaftInput", "Port_RotationInput", "Port_RotationOutput",
            "Port_RotationOutput_Straight", "Port_RotationOutput_Up", "Port_RotationOutput_Down",
            "Port_ShaftIO", "Propeller mount point 0", "Propeller mount point 1", "Rotation input point 0",
        };

        /// <summary>Nearest child transform under <paramref name="root"/> whose name starts
        /// with one of <paramref name="prefixes"/>. Returns null when none is within reach.</summary>
        public static Transform FindNearest(Transform root, string[] prefixes, Vector3 nearPoint,
            float maxDistance = float.PositiveInfinity)
        {
            if (root == null || prefixes == null) return null;
            Transform best = null;
            float bestDist = maxDistance * maxDistance;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                string childName = child.name;
                bool matches = false;
                for (int i = 0; i < prefixes.Length; i++)
                {
                    if (childName.StartsWith(prefixes[i], System.StringComparison.Ordinal)) { matches = true; break; }
                }
                if (!matches) continue;
                float d = (child.position - nearPoint).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = child; }
            }
            return best;
        }

        /// <summary>
        /// Aim-true port selection: nearest matching port to the AIM RAY LINE, not to a
        /// surface hit point. Deep ports (MGO fuel/coolant sit metres inside the engine
        /// hull) can be several metres from the hitbox face the player is aiming at, so
        /// pure hit-point proximity silently picks nothing; a ray-line pick selects the
        /// port the player is actually aiming across the machine at.
        /// Accepts ports within <paramref name="maxLineDistance"/> of the ray line and
        /// along-ray t in [0, <paramref name="maxRayT"/>]. Returns null when none qualify.
        /// </summary>
        public static Transform FindNearestToRay(Transform root, string[] prefixes, Ray ray,
            float maxLineDistance, float maxRayT = float.PositiveInfinity)
        {
            if (root == null || prefixes == null) return null;
            Transform best = null;
            float bestLineDistSqr = maxLineDistance * maxLineDistance;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                string childName = child.name;
                bool matches = false;
                for (int i = 0; i < prefixes.Length; i++)
                {
                    if (childName.StartsWith(prefixes[i], System.StringComparison.Ordinal)) { matches = true; break; }
                }
                if (!matches) continue;

                Vector3 toPort = child.position - ray.origin;
                float t = Vector3.Dot(toPort, ray.direction);
                if (t < 0f || t > maxRayT) continue;                     // behind camera / too far
                float lineDistSqr = (toPort - ray.direction * t).sqrMagnitude;
                if (lineDistSqr < bestLineDistSqr) { bestLineDistSqr = lineDistSqr; best = child; }
            }
            return best;
        }
        /// falling back to the block's own centre when it has no such port. This is what
        /// pipe visual arms should aim at — never the raw block centre when a named port
        /// exists, or arms visually skew through the machine body instead of towards it.</summary>
        public static Vector3 PortPositionOrCenter(GridBlock block, string[] prefixes, Vector3 fromPoint)
        {
            if (block == null) return fromPoint;
            var port = FindNearest(block.transform, prefixes, fromPoint);
            return port != null ? port.position : block.transform.position;
        }

        /// <summary>TRUE authored outward direction of a port in world space — read from its
        /// <see cref="MaritimePortFacing"/> tag (direction stored relative to the machine root,
        /// which every port is a direct child of). Falls back to the port transform's +Z when
        /// untagged, then to <paramref name="fallbackDir"/> when that is degenerate. Connectors
        /// must NEVER guess orientation from a position offset: ports near a machine's centre
        /// line (top exhaust collectors, deep fuel ports) silently mis-aim that way.</summary>
        public static Vector3 PortOutwardWorld(Transform port, Vector3 fallbackDir)
        {
            if (port != null)
            {
                var facing = port.GetComponent<MaritimePortFacing>();
                if (facing != null && facing.localOutward.sqrMagnitude > 0.0001f && port.parent != null)
                    return port.parent.TransformDirection(facing.localOutward.normalized).normalized;
                if (port.forward.sqrMagnitude > 0.0001f)
                    return port.forward.normalized;
            }
            return fallbackDir.sqrMagnitude > 0.0001f ? fallbackDir.normalized : Vector3.up;
        }

        // ── Where a socket actually is (21.7.1) ────────────────────────────────
        // A named socket is a locator, and a locator authored for one body size is not
        // the mouth of another: the liquid tank's markers sit 0.52 m off its axis while
        // its rendered body is 2.45 m across, so the marker is 0.705 m INSIDE the wall.
        // A pipe seated on that locator is buried in the hull it is meant to bolt to, and
        // every consumer below it - the snap seat, the hardware that dresses the joint and
        // the reachability test that decides the pipe reaches the tank - inherited the
        // error. One measurement answers all of them.

        /// <summary>A locator deeper than this inside its own body is not a mouth.</summary>
        private const float MaxSocketDepth = 0.20f;

        private static readonly Dictionary<GridBlock, Vector3> s_exteriorHalf =
            new Dictionary<GridBlock, Vector3>(32);

        /// <summary>Play Mode without domain reload must not keep a measured body alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetMeasurement()
        {
            s_exteriorHalf.Clear();
        }

        /// <summary>Drops one block's measured body after its procedural rig is rebuilt.</summary>
        public static void InvalidateBlock(GridBlock block)
        {
            if (block != null) s_exteriorHalf.Remove(block);
        }

        /// <summary>
        /// Half-extents of everything the block actually draws, in the block's own space,
        /// port locators excluded - they are markers, not hull. Cached per block: a block's
        /// geometry does not move once it is placed, and this is asked on a placement, a
        /// restore or a redraw, never on a frame.
        /// </summary>
        private static Vector3 ExteriorHalf(GridBlock block)
        {
            if (block == null) return Vector3.zero;
            if (s_exteriorHalf.TryGetValue(block, out Vector3 known)) return known;

            Vector3 half = Vector3.zero;
            Transform root = block.transform;
            Transform measurementRoot = root;
            if (block is GridCustomEngine engine && engine.VisualRoot != null)
                measurementRoot = engine.VisualRoot;
            MeshFilter[] filters = measurementRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter filter = filters[i];
                if (filter == null || filter.sharedMesh == null) continue;
                // Port collars, eyes, nipples and manifold hardware are fittings, not hull.
                // Excluding the whole hierarchy (not only a mesh named Port_*) also keeps
                // dynamic tank/engine collars from pushing SocketMouth out into the pipe.
                if (IsPortOrBundleHierarchy(filter.transform, root)) continue;
                if (!filter.gameObject.activeInHierarchy) continue;
                var renderer = filter.GetComponent<MeshRenderer>();
                if (renderer != null && !renderer.enabled) continue;

                Bounds mesh = filter.sharedMesh.bounds;
                Vector3 centre = mesh.center;
                Vector3 extents = mesh.extents;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = centre + new Vector3(
                        (c & 1) == 0 ? -extents.x : extents.x,
                        (c & 2) == 0 ? -extents.y : extents.y,
                        (c & 4) == 0 ? -extents.z : extents.z);
                    Vector3 local = root.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    half.x = Mathf.Max(half.x, Mathf.Abs(local.x));
                    half.y = Mathf.Max(half.y, Mathf.Abs(local.y));
                    half.z = Mathf.Max(half.z, Mathf.Abs(local.z));
                }
            }

            // A destroyed block leaves its key behind; the table is a cache, so it is simply
            // emptied rather than trimmed one dead entry at a time.
            if (s_exteriorHalf.Count > 512) s_exteriorHalf.Clear();
            s_exteriorHalf[block] = half;
            return half;
        }

        private static bool IsPortLocator(string name)
            => !string.IsNullOrEmpty(name) && name.StartsWith("Port_", System.StringComparison.Ordinal);

        private static bool IsPortOrBundleHierarchy(Transform node, Transform root)
        {
            for (Transform current = node; current != null; current = current.parent)
            {
                if (current == root) return false;
                if (current.GetComponent<MaritimePortFacing>() != null || IsPortLocator(current.name)
                    || current.name == "__ManifoldBundles") return true;
            }
            return false;
        }

        /// <summary>
        /// How far past a locator the block's own exterior wall lies, along a world direction.
        /// Zero or negative when the locator already stands proud of the body. Measured from
        /// the block's rendered geometry, never from a grid cell face: a 2.45 m tank in a
        /// 2.5 m cell has 25 mm of cell between its wall and the lattice, and a 1 m machine in
        /// that same cell has 0.75 m of it.
        /// </summary>
        public static float WallReach(GridBlock block, Transform port, Vector3 worldOutward)
            => port == null ? 0f : WallReach(block, port.position, worldOutward);

        /// <inheritdoc cref="WallReach(GridBlock,Transform,Vector3)"/>
        public static float WallReach(GridBlock block, Vector3 worldPoint, Vector3 worldOutward)
        {
            if (block == null) return 0f;
            Vector3 direction = worldOutward.sqrMagnitude > 1e-6f ? worldOutward.normalized : Vector3.up;
            Vector3 half = ExteriorHalf(block);
            if (half.sqrMagnitude < 1e-8f) return 0f;

            Vector3 localAxis = block.transform.InverseTransformDirection(direction).normalized;
            float support = Mathf.Abs(localAxis.x) * half.x
                          + Mathf.Abs(localAxis.y) * half.y
                          + Mathf.Abs(localAxis.z) * half.z;
            Vector3 localPoint = block.transform.InverseTransformPoint(worldPoint);
            return support - Vector3.Dot(localPoint, localAxis);
        }

        /// <summary>
        /// The point a pipe is really bolted to. The locator itself when it stands at or near
        /// the body's own surface, and the point where that surface meets the socket axis when
        /// it does not - so nothing can be seated inside the hull it is plumbed into.
        /// </summary>
        public static Vector3 SocketMouth(GridBlock block, Transform port, Vector3 worldOutward)
            => port == null ? Vector3.zero : SocketMouth(block, port.position, worldOutward);

        /// <summary>Same mouth measurement for a planned port that does not have a transform yet.</summary>
        public static Vector3 SocketMouth(GridBlock block, Vector3 portPosition, Vector3 worldOutward)
        {
            float reach = WallReach(block, portPosition, worldOutward);
            if (reach <= MaxSocketDepth) return portPosition;
            Vector3 direction = worldOutward.sqrMagnitude > 1e-6f ? worldOutward.normalized : Vector3.up;
            return portPosition + direction * reach;
        }
    }
}
