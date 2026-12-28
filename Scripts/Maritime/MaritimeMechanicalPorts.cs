// Assets/Scripts/VoxelEngine/Maritime/MaritimeMechanicalPorts.cs
//
// Shared mechanical-port contract for maritime drivetrains. Placement, snapping,
// and the propulsion graph all use the same authored port locations/directions so
// a visually connected shaft is also a logically valid connection.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;

namespace VoxelEngine.Maritime
{
    public enum MechanicalPortRole : byte
    {
        Input = 0,
        Output = 1,
        Bidirectional = 2,
    }

    public struct MechanicalPort
    {
        public MechanicalPortRole Role;
        public Vector3 LocalPosition;
        public Vector3 LocalOutward;
        public Vector3 WorldPosition;
        public Vector3 WorldOutward;
        public string Name;
    }

    /// <summary>
    /// Resolves named shaft/rotation ports and validates face-to-face mechanical
    /// connections. Gearboxes and drive shafts are bidirectional carriers: whichever
    /// connected side receives rotation becomes their input for that live chain.
    /// </summary>
    public static class MaritimeMechanicalPorts
    {
        private const float FacingDotThreshold = -0.55f;

        public static bool TryFindNearestPort(GridBlock owner, Vector3 nearPoint, out MechanicalPort port)
        {
            port = default;
            if (owner == null) return false;
            var ports = new List<MechanicalPort>(4);
            CollectPorts(owner.transform, owner, owner.EffectiveCellSize, ports);
            if (ports.Count == 0) return false;

            float best = float.PositiveInfinity;
            for (int i = 0; i < ports.Count; i++)
            {
                float distance = (ports[i].WorldPosition - nearPoint).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                port = ports[i];
            }
            return best < float.PositiveInfinity;
        }

        /// <summary>
        /// Selects an attachment port from a held item prefab that can mate with
        /// <paramref name="targetRole"/>. The returned position/direction are in
        /// prefab-root local space and can be used to build an exact world pose.
        /// </summary>
        public static bool TryGetPlacementPort(GridBlockItem item, MechanicalPortRole targetRole,
            out Vector3 localPosition, out Vector3 localOutward, out MechanicalPortRole role)
        {
            localPosition = Vector3.zero;
            localOutward = Vector3.forward;
            role = MechanicalPortRole.Bidirectional;
            if (item == null || item.blockPrefab == null) return false;

            var block = item.blockPrefab.GetComponentInChildren<GridBlock>(true);
            float cellSize = item.gridSize.CellSize();
            var ports = new List<MechanicalPort>(4);
            CollectPorts(item.blockPrefab.transform, block, cellSize, ports);
            if (ports.Count == 0) return false;

            int bestIndex = -1;
            int bestScore = int.MinValue;
            for (int i = 0; i < ports.Count; i++)
            {
                if (!RolesCanMate(targetRole, ports[i].Role) && !RolesCanMate(ports[i].Role, targetRole))
                    continue;

                int score = RolePreference(targetRole, ports[i].Role);
                // Stable tie-break: prefer the port farther from the root, which
                // keeps long shafts/extensions visually continuous.
                score += Mathf.RoundToInt(ports[i].LocalPosition.sqrMagnitude * 10f);
                if (score <= bestScore) continue;
                bestScore = score;
                bestIndex = i;
            }

            if (bestIndex < 0) return false;
            var best = ports[bestIndex];
            localPosition = best.LocalPosition;
            localOutward = best.LocalOutward;
            role = best.Role;
            return true;
        }

        /// <summary>Builds a stable world rotation that points a held port directly back into a target port.</summary>
        public static Quaternion BuildAttachmentRotation(Vector3 placedPortLocalOutward,
            Vector3 desiredWorldOutward, Vector3 preferredWorldUp)
        {
            Vector3 localOut = placedPortLocalOutward.sqrMagnitude > 0.0001f
                ? placedPortLocalOutward.normalized
                : Vector3.forward;
            Vector3 desiredOut = desiredWorldOutward.sqrMagnitude > 0.0001f
                ? desiredWorldOutward.normalized
                : Vector3.forward;

            Quaternion align = Quaternion.FromToRotation(localOut, desiredOut);
            Vector3 currentUp = align * Vector3.up;
            Vector3 desiredUp = Vector3.ProjectOnPlane(preferredWorldUp, desiredOut);
            if (desiredUp.sqrMagnitude < 0.0001f)
                desiredUp = Vector3.ProjectOnPlane(Vector3.up, desiredOut);
            if (desiredUp.sqrMagnitude < 0.0001f)
                return align;

            float twist = Vector3.SignedAngle(currentUp, desiredUp.normalized, desiredOut);
            return Quaternion.AngleAxis(twist, desiredOut) * align;
        }

        public static bool CanConnect(GridBlock a, GridBlock b, float cellSize)
        {
            if (a == null || b == null) return false;
            var aPorts = new List<MechanicalPort>(4);
            var bPorts = new List<MechanicalPort>(4);
            CollectPorts(a.transform, a, cellSize, aPorts);
            CollectPorts(b.transform, b, cellSize, bPorts);
            return FindCompatiblePair(aPorts, bPorts, cellSize, false,
                a is GridCustomEngine || b is GridCustomEngine);
        }

        /// <summary>True only when rotation may travel from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static bool CanTransfer(GridBlock from, GridBlock to, float cellSize)
        {
            if (from == null || to == null) return false;
            var fromPorts = new List<MechanicalPort>(4);
            var toPorts = new List<MechanicalPort>(4);
            CollectPorts(from.transform, from, cellSize, fromPorts);
            CollectPorts(to.transform, to, cellSize, toPorts);
            return FindCompatiblePair(fromPorts, toPorts, cellSize, true,
                from is GridCustomEngine || to is GridCustomEngine);
        }

        public static Vector3Int SnapToCardinalAxis(Vector3 localDirection)
        {
            if (localDirection.sqrMagnitude < 0.0001f) return Vector3Int.zero;
            float x = Mathf.Abs(localDirection.x);
            float y = Mathf.Abs(localDirection.y);
            float z = Mathf.Abs(localDirection.z);
            if (x >= y && x >= z) return localDirection.x >= 0f ? Vector3Int.right : Vector3Int.left;
            if (y >= x && y >= z) return localDirection.y >= 0f ? Vector3Int.up : Vector3Int.down;
            return localDirection.z >= 0f ? new Vector3Int(0, 0, 1) : new Vector3Int(0, 0, -1);
        }

        /// <summary>
        /// Resolves the physical shaft axis of a carrier from its opposing mechanical
        /// ports. This keeps belt validation correct for both modern Z-axis shafts and
        /// legacy components whose authored shaft runs on another local axis.
        /// </summary>
        public static bool TryGetCarrierAxis(GridBlock owner, out Vector3 worldAxis)
        {
            worldAxis = Vector3.forward;
            if (owner == null) return false;

            var ports = new List<MechanicalPort>(4);
            CollectPorts(owner.transform, owner, owner.EffectiveCellSize, ports);
            if (ports.Count >= 2)
            {
                float bestDistance = 0f;
                Vector3 bestAxis = Vector3.zero;
                for (int i = 0; i < ports.Count; i++)
                {
                    for (int j = i + 1; j < ports.Count; j++)
                    {
                        // Opposite ports identify the axis; a same-side pair on a
                        // multi-port block must never be mistaken for a shaft line.
                        if (Vector3.Dot(ports[i].WorldOutward, ports[j].WorldOutward) > -0.55f)
                            continue;
                        Vector3 delta = ports[j].WorldPosition - ports[i].WorldPosition;
                        float distance = delta.sqrMagnitude;
                        if (distance <= bestDistance || distance < 0.0001f) continue;
                        bestDistance = distance;
                        bestAxis = delta.normalized;
                    }
                }
                if (bestAxis.sqrMagnitude > 0.0001f)
                {
                    worldAxis = bestAxis;
                    return true;
                }
            }

            Vector3 fallback = owner.transform.forward;
            if (fallback.sqrMagnitude < 0.0001f) return false;
            worldAxis = fallback.normalized;
            return true;
        }

        private static bool FindCompatiblePair(List<MechanicalPort> aPorts, List<MechanicalPort> bPorts,
            float cellSize, bool requireAtoB, bool enginePair = false)
        {
            float maxDistance = Mathf.Max(0.18f, cellSize * 0.42f);
            float maxDistanceSqr = maxDistance * maxDistance;
            // A custom engine is several cells tall, so its output boss sits well above
            // a one-cell shaft sitting on the deck. For pairs that include an engine the
            // faces only have to be square to each other and roughly on the same seam;
            // requiring a tight centre-to-centre distance is what kept every shaft
            // clamped to an engine face out of the chain.
            float engineAlongSqr = (cellSize * 1.25f) * (cellSize * 1.25f);
            float enginePerp = cellSize * 2.5f;
            for (int i = 0; i < aPorts.Count; i++)
            {
                for (int j = 0; j < bPorts.Count; j++)
                {
                    var a = aPorts[i];
                    var b = bPorts[j];
                    if (Vector3.Dot(a.WorldOutward, b.WorldOutward) > FacingDotThreshold) continue;

                    Vector3 sep = a.WorldPosition - b.WorldPosition;
                    if (enginePair)
                    {
                        Vector3 axis = a.WorldOutward.sqrMagnitude > 0.0001f
                            ? a.WorldOutward.normalized : Vector3.forward;
                        float along = Vector3.Dot(sep, axis);
                        Vector3 perp = sep - axis * along;
                        if (along * along > engineAlongSqr || perp.sqrMagnitude > enginePerp * enginePerp) continue;
                    }
                    else if (sep.sqrMagnitude > maxDistanceSqr) continue;

                    if (requireAtoB)
                    {
                        if (RolesCanMate(a.Role, b.Role)) return true;
                    }
                    else if (RolesCanMate(a.Role, b.Role) || RolesCanMate(b.Role, a.Role))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool RolesCanMate(MechanicalPortRole from, MechanicalPortRole to)
        {
            bool canSend = from == MechanicalPortRole.Output || from == MechanicalPortRole.Bidirectional;
            bool canReceive = to == MechanicalPortRole.Input || to == MechanicalPortRole.Bidirectional;
            return canSend && canReceive;
        }

        private static int RolePreference(MechanicalPortRole target, MechanicalPortRole candidate)
        {
            if (target == MechanicalPortRole.Output && candidate == MechanicalPortRole.Input) return 30;
            if (target == MechanicalPortRole.Input && candidate == MechanicalPortRole.Output) return 30;
            if (target == MechanicalPortRole.Bidirectional && candidate == MechanicalPortRole.Bidirectional) return 25;
            if (candidate == MechanicalPortRole.Bidirectional) return 20;
            return 10;
        }

        private static void CollectPorts(Transform root, GridBlock owner, float cellSize, List<MechanicalPort> ports)
        {
            ports.Clear();
            if (root == null) return;

            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                if (!TryGetRole(child.name, out var role)) continue;
                if (IsBidirectionalCarrier(owner)) role = MechanicalPortRole.Bidirectional;

                Vector3 localPosition = root.InverseTransformPoint(child.position);
                Vector3 fallbackLocalOutward = (Vector3)SnapToCardinalAxis(localPosition);
                if (fallbackLocalOutward.sqrMagnitude < 0.0001f) fallbackLocalOutward = Vector3.forward;
                Vector3 worldOutward = MaritimePorts.PortOutwardWorld(child, root.TransformDirection(fallbackLocalOutward));
                Vector3 localOutward = root.InverseTransformDirection(worldOutward).normalized;
                ports.Add(new MechanicalPort
                {
                    Role = role,
                    LocalPosition = localPosition,
                    LocalOutward = localOutward,
                    WorldPosition = child.position,
                    WorldOutward = worldOutward.normalized,
                    Name = child.name
                });
            }

            if (ports.Count == 0)
                AddFallbackPorts(root, owner, cellSize, ports);
        }

        private static bool TryGetRole(string name, out MechanicalPortRole role)
        {
            role = MechanicalPortRole.Bidirectional;
            if (string.IsNullOrEmpty(name)) return false;

            if (name.StartsWith("Port_ShaftIO", System.StringComparison.Ordinal)
                || name.StartsWith("Port_ShaftIO_", System.StringComparison.Ordinal)
                || name.StartsWith("Propeller mount point", System.StringComparison.Ordinal))
            {
                role = MechanicalPortRole.Bidirectional;
                return true;
            }
            if (name.StartsWith("Port_ShaftInput", System.StringComparison.Ordinal)
                || name.StartsWith("Port_RotationInput", System.StringComparison.Ordinal)
                || name.StartsWith("Rotation input point", System.StringComparison.Ordinal))
            {
                role = MechanicalPortRole.Input;
                return true;
            }
            if (name.StartsWith("Port_ShaftOutput", System.StringComparison.Ordinal)
                || name.StartsWith("Port_RotationOutput", System.StringComparison.Ordinal))
            {
                role = MechanicalPortRole.Output;
                return true;
            }
            return false;
        }

        private static bool IsBidirectionalCarrier(GridBlock owner)
        {
            return owner is GridDriveShaft
                || owner is GridShaftHousing
                || owner is GridGearbox;
        }

        private static void AddFallbackPorts(Transform root, GridBlock owner, float cellSize, List<MechanicalPort> ports)
        {
            if (owner == null) return;
            float y = 0f;
            if (owner is GridDriveShaft || owner is GridShaftHousing) y = cellSize * 0.015f;

            if (owner is GridDriveShaft || owner is GridShaftHousing || owner is GridGearbox)
            {
                AddFallback(root, ports, new Vector3(0f, y, -cellSize * 0.50f), Vector3.back, MechanicalPortRole.Bidirectional);
                AddFallback(root, ports, new Vector3(0f, y, cellSize * 0.50f), Vector3.forward, MechanicalPortRole.Bidirectional);
                return;
            }
            if (owner is GridMaritimeGenerator)
            {
                AddFallback(root, ports, new Vector3(0f, cellSize * 0.02f, -cellSize * 0.72f), Vector3.back, MechanicalPortRole.Input);
                return;
            }
            if (owner is GridPropeller)
            {
                AddFallback(root, ports, new Vector3(0f, 0f, -cellSize * 0.50f), Vector3.back, MechanicalPortRole.Input);
                return;
            }
            if (owner is GridCustomEngine engine)
                PublishEngineFacePorts(root, engine, cellSize, ports);
        }

        /// <summary>
        /// A custom engine authors no port markers of its own, so its mechanical sockets
        /// are derived from its footprint: one output boss at the centre of every exterior
        /// face except the deck it stands on. The old single port sat <c>fp.z * 0.5</c>
        /// cells from the anchor, which for a 3x3x5 is two cells INSIDE the hull, so no
        /// shaft bolted to any exterior cell could ever pass the pairing test and the whole
        /// drivetrain downstream stayed dead.
        /// </summary>
        private static void PublishEngineFacePorts(Transform root, GridCustomEngine engine,
            float cellSize, List<MechanicalPort> ports)
        {
            Vector3Int sz = GridEngineWorks.GetFootprintSize(engine.Scale);
            if (sz.x <= 0 || sz.y <= 0 || sz.z <= 0) return;

            // Footprint cells run X/Z centred on the anchor cell and Y upward from it, so
            // the exterior face centres are half a cell outside the outermost cell row.
            Vector3 footprintCentre = GridEngineWorks.GetFootprintCenterOffset(engine.Scale) * cellSize;
            float cx = footprintCentre.x;
            float cz = footprintCentre.z;
            float cy = (sz.y - 1) * 0.5f * cellSize;
            // Mount the sockets on the crankshaft, not on the middle of the bounding box.
            // The rig grounds itself on the deck, so the hub ends up wherever the model's
            // own proportions put it; reading the crank group's height is what makes a
            // shaft line up with the six-bolt hub on all four tiers instead of riding the
            // top edge of the flywheel.
            Transform crank = FindCrankPivot(root);
            if (crank != null) cy = root.InverseTransformPoint(crank.position).y;
            float hx = sz.x * 0.5f * cellSize;
            float hz = sz.z * 0.5f * cellSize;
            float yTop = (sz.y - 0.5f) * cellSize;

            AddFallback(root, ports, new Vector3(cx, cy, cz + hz), Vector3.forward, MechanicalPortRole.Output);
            AddFallback(root, ports, new Vector3(cx, cy, cz - hz), Vector3.back, MechanicalPortRole.Output);
            AddFallback(root, ports, new Vector3(cx + hx, cy, cz), Vector3.right, MechanicalPortRole.Output);
            AddFallback(root, ports, new Vector3(cx - hx, cy, cz), Vector3.left, MechanicalPortRole.Output);
            AddFallback(root, ports, new Vector3(cx, yTop, cz), Vector3.up, MechanicalPortRole.Output);
        }

        /// <summary>The engine rig's crankshaft group, or null on a rig that has none.</summary>
        private static Transform FindCrankPivot(Transform root)
        {
            if (root == null) return null;
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].name == "CrankPivot") return all[i];
            return null;
        }

        private static void AddFallback(Transform root, List<MechanicalPort> ports,
            Vector3 localPosition, Vector3 localOutward, MechanicalPortRole role)
        {
            ports.Add(new MechanicalPort
            {
                Role = role,
                LocalPosition = localPosition,
                LocalOutward = localOutward.normalized,
                WorldPosition = root.TransformPoint(localPosition),
                WorldOutward = root.TransformDirection(localOutward).normalized,
                Name = "Fallback"
            });
        }
    }
}
