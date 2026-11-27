// Assets/Scripts/VoxelEngine/Transport/CargoLaunchPad.cs
//
// THE INTERPLANETARY CARGO PAD — bulk freight between worlds.
//
// This is the missing tier of the logistics ladder. Everything built so far moves goods
// within one place:
//
//   Belts        - metres, inside a factory
//   Trains       - kilometres, across one planet's surface
//   Drone ports  - 400 m, point to point on one planet
//   Cargo pads   - BETWEEN BODIES
//
// Without this, a second planet is a place you visit rather than a place you can
// industrialise, because nothing you build there can feed anything you built at home.
//
// WHY THIS IS NOT A ROCKET VEHICLE
// The roadmap also lists a buildable multi-stage rocket. That is deliberately NOT what
// this is, and not what shipped here, because the game already has a way to fly to
// orbit: build a grid with thrusters and fly it. A separate rocket entity would be a
// second flying thing that is not a player-built grid, which is exactly the split the
// rail rework is being done to remove. Manned flight stays a grid you build.
//
// So a cargo pad handles the thing a piloted grid is BAD at: unattended, repeatable,
// scheduled bulk freight that keeps running while the player is somewhere else. The two
// answer different problems, which is what keeps both worth having.
//
// FLIGHTS ARE SIMULATED, NOT FLOWN
// A launch is a timer and a manifest, not a physics object. The same reasoning as trains
// walking a graph and satellites on analytic rails: a thing the player expects to keep
// working while they are elsewhere must not depend on being simulated. A cargo flight
// therefore completes whether or not either planet is loaded.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Cosmos;
using VoxelEngine.Items;

namespace VoxelEngine.Transport
{
    /// <summary>What a pad does with its hold.</summary>
    public enum PadRole
    {
        /// <summary>Loads its hold into outgoing flights.</summary>
        Send = 0,
        /// <summary>Receives incoming flights into its hold.</summary>
        Receive = 1,
    }

    public enum CargoPadHandoffMode { Off = 0, RailStation = 1, DroneNetwork = 2 }

    [System.Serializable]
    public sealed class CargoManifestItem
    {
        public ItemDefinition Item;
        public int Count;
        public CargoManifestItem(ItemDefinition item, int count) { Item = item; Count = count; }
    }

    /// <summary>A shipment and its mixed-item manifest in transit between two bodies.</summary>
    public class CargoFlight
    {
        public string OriginPad;
        public string DestinationPad;
        public string DestinationBody;
        public List<CargoManifestItem> Manifest = new();

        public ItemDefinition Item
        {
            get
            {
                for (int i = 0; i < Manifest.Count; i++)
                    if (Manifest[i] != null && Manifest[i].Count > 0 && Manifest[i].Item != null) return Manifest[i].Item;
                return null;
            }
        }
        public int Count
        {
            get
            {
                int total = 0;
                for (int i = 0; i < Manifest.Count; i++) total += Manifest[i]?.Count ?? 0;
                return total;
            }
        }

        /// <summary>Seconds of flight remaining.</summary>
        public float Remaining;
        public float Total;

        public float Progress01 => Total > 0f ? Mathf.Clamp01(1f - Remaining / Total) : 0f;
    }

    // RequireComponent rather than adding it in the setup step: this way an already
    // placed pad in an existing save gains routing on load, instead of only new ones
    // built after re-running setup.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(VoxelEngine.Building.PlacedBlock))]
    [RequireComponent(typeof(ItemPortRouting))]
    public class CargoLaunchPad : MonoBehaviour, IItemPortHost
    {
        [Header("Identity")]
        [Tooltip("Name other pads address. Matched by name, not by reference, so a pad " +
                 "can be demolished and rebuilt without breaking a route.")]
        [SerializeField] private string _padName = "";

        [Tooltip("Body this pad sits on. Resolved automatically on the surface it is built.")]
        [SerializeField] private string _bodyName = "";

        [Header("Operation")]
        public PadRole role = PadRole.Send;
        [Tooltip("On RECEIVE pads, forward held cargo into the nearest compatible train or drone-logistics buffer.")]
        public CargoPadHandoffMode handoffMode;

        [Tooltip("Pad this one ships to, by name. Only meaningful for a SEND pad.")]
        public string destinationPad = "";

        [Tooltip("Total items per launch across all item types. A pad waits for a full manifest.")]
        public int launchSize = 100;

        [Tooltip("Power drawn while fuelling a launch.")]
        public float powerDraw = 1500f;

        [Header("Hold")]
        public int holdSlots = 12;

        public ItemContainer Hold
        {
            get
            {
                _hold ??= new ItemContainer("Cargo Hold", Mathf.Max(1, holdSlots));
                return _hold;
            }
        }
        [SerializeField] private ItemContainer _hold;

        public string Status { get; private set; } = "Idle";
        public string HandoffStatus { get; private set; } = "Off";
        public int HeldItemCount
        {
            get
            {
                int total = 0;
                var hold = Hold;
                for (int i = 0; i < hold.Size; i++)
                {
                    var slot = hold.GetSlot(i);
                    if (slot != null && !slot.IsEmpty) total += slot.count;
                }
                return total;
            }
        }

        /// <summary>
        /// Role backing field. Changing the role flips which way the ports face, so the
        /// cached descriptor is dropped rather than left advertising the old direction.
        /// </summary>
        public PadRole Role
        {
            get => role;
            set
            {
                if (role == value) return;
                role = value;
                _portContainers = null;
            }
        }

        // ── Ports ────────────────────────────────────────────────────────────────
        // Without these a pad has to be hand-loaded, which breaks the whole point: the
        // pad is the last link in a chain that starts at a mine, so a factory must be
        // able to belt or pipe into it unattended.
        private PortConfig _portConfig;
        private ItemPortContainer[] _portContainers;

        public PortConfig PortConfig
        {
            get
            {
                if (_portConfig == null)
                {
                    _portConfig = GetComponent<PortConfig>();
                    if (_portConfig == null) _portConfig = gameObject.AddComponent<PortConfig>();
                    _portConfig.EnsureAllFaces();
                }
                return _portConfig;
            }
        }

        public IReadOnlyList<ItemPortContainer> GetPortContainers()
        {
            _portContainers ??= new ItemPortContainer[1];

            // Direction follows the pad's ROLE, and this one genuinely has to.
            //
            // A SEND pad is filled by belts and emptied by launches - if its hold were
            // also an output, a belt could drain the load it was accumulating and the pad
            // would never reach launch size. A RECEIVE pad is the exact mirror: filled by
            // arriving flights, emptied by belts into the factory.
            //
            // (The rail station can afford both directions because a train services it
            // through a separate path; a pad's launch is not a port operation.)
            bool sending = role == PadRole.Send;
            _portContainers[0] = new ItemPortContainer("Cargo Hold", Hold,
                canInput: sending, canOutput: !sending);
            return _portContainers;
        }

        // ── Registry ─────────────────────────────────────────────────────────────
        private static readonly List<CargoLaunchPad> s_all = new();
        public static IReadOnlyList<CargoLaunchPad> All => s_all;

        private void OnEnable()
        {
            if (!s_all.Contains(this)) s_all.Add(this);
            ResolveBody();
        }

        private void OnDisable() => s_all.Remove(this);

        public string PadName
        {
            get => string.IsNullOrWhiteSpace(_padName) ? FallbackName : _padName;
            set => _padName = string.IsNullOrWhiteSpace(value) ? "" : value.Trim();
        }

        public bool HasCustomName => !string.IsNullOrWhiteSpace(_padName);

        public string BodyName
        {
            get
            {
                if (string.IsNullOrEmpty(_bodyName)) ResolveBody();
                return string.IsNullOrEmpty(_bodyName) ? "Unknown" : _bodyName;
            }
        }

        private string FallbackName
        {
            get
            {
                Vector3 p = transform.position;
                return $"Pad {Mathf.RoundToInt(p.x)},{Mathf.RoundToInt(p.z)}";
            }
        }

        /// <summary>
        /// Records which body this pad was built on. Captured once at placement rather
        /// than sampled continuously: a pad is a fixed installation, and the active body
        /// changes as the PLAYER travels, so reading it live would make a pad think it had
        /// moved to whatever world its owner is currently standing on.
        /// </summary>
        private void ResolveBody()
        {
            if (!string.IsNullOrEmpty(_bodyName)) return;
            var body = GravityProvider.ActiveBody;
            if (body != null && body.settings != null) _bodyName = body.settings.bodyName;
        }

        /// <summary>Restores the recorded body after a load.</summary>
        public void SetBodyName(string bodyName)
        {
            if (!string.IsNullOrWhiteSpace(bodyName)) _bodyName = bodyName;
        }

        public static CargoLaunchPad Find(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            for (int i = 0; i < s_all.Count; i++)
            {
                var pad = s_all[i];
                if (pad != null && pad.PadName == name) return pad;
            }
            return null;
        }

        public static void CollectNames(List<string> results, CargoLaunchPad exclude = null)
        {
            results.Clear();
            for (int i = 0; i < s_all.Count; i++)
            {
                var pad = s_all[i];
                if (pad == null || pad == exclude) continue;
                string name = pad.PadName;
                if (!results.Contains(name)) results.Add(name);
            }
            results.Sort();
        }

        // ════════════════════════════════════════════════════════════════
        //  LAUNCHING
        // ════════════════════════════════════════════════════════════════

        private VoxelEngine.Power.PowerConsumer _power;
        private float _tick;

        private void Awake()
        {
            _power = GetComponent<VoxelEngine.Power.PowerConsumer>();
            if (_power != null) _power.wattsPerSecond = powerDraw * 0.1f;
        }

        private void Update()
        {
            // The flight registry is advanced from here so the feature needs no scene
            // wiring: if a pad exists anywhere, shipments are moving.
            CargoFlightRegistry.Tick(Time.deltaTime);

            _tick -= Time.deltaTime;
            if (_tick > 0f) return;
            _tick = 1f;

            if (role == PadRole.Receive)
            {
                int inbound = CargoFlightRegistry.CountInboundTo(PadName);
                Status = inbound > 0
                    ? $"Receiving  ·  {inbound} flight(s) inbound"
                    : "Receiving  ·  nothing inbound";
                TickHandoff();
                return;
            }

            TrySend();
        }

        private void TrySend()
        {
            if (string.IsNullOrWhiteSpace(destinationPad))
            {
                Status = "No destination set";
                return;
            }

            var target = Find(destinationPad);
            if (target == null)
            {
                Status = $"No pad named '{destinationPad}'";
                return;
            }

            if (target == this)
            {
                Status = "Destination is this pad";
                return;
            }

            bool hasPower = _power == null || _power.IsPowered;
            if (!hasPower)
            {
                Status = "No power";
                if (_power != null) _power.wattsPerSecond = powerDraw * 0.1f;
                return;
            }

            if (!TryTakeFullLoad(out var manifest))
            {
                Status = $"Loading · need {Mathf.Max(1, launchSize)} items in hold";
                if (_power != null) _power.wattsPerSecond = powerDraw * 0.1f;
                return;
            }

            if (_power != null) _power.wattsPerSecond = powerDraw;

            float seconds = CargoFlightRegistry.EstimateFlightSeconds(BodyName, target.BodyName);
            CargoFlightRegistry.Launch(new CargoFlight
            {
                OriginPad = PadName,
                DestinationPad = target.PadName,
                DestinationBody = target.BodyName,
                Manifest = manifest,
                Remaining = seconds,
                Total = seconds,
            });

            int total = 0;
            for (int i = 0; i < manifest.Count; i++) total += manifest[i].Count;
            Status = $"Launched {total} items · {manifest.Count} types to {target.PadName}";
        }

        /// <summary>Removes a complete mixed manifest only after the hold can fill it.</summary>
        private bool TryTakeFullLoad(out List<CargoManifestItem> manifest)
        {
            manifest = null;
            var hold = Hold;
            int remaining = Mathf.Max(1, launchSize), availableTotal = 0;
            for (int i = 0; i < hold.Size; i++)
            {
                var slot = hold.GetSlot(i);
                if (slot != null && !slot.IsEmpty) availableTotal += slot.count;
            }
            if (availableTotal < remaining) return false;

            manifest = new List<CargoManifestItem>(hold.Size);
            for (int i = 0; i < hold.Size && remaining > 0; i++)
            {
                var slot = hold.GetSlot(i);
                if (slot == null || slot.IsEmpty || slot.item == null) continue;
                var item = slot.item;
                int take = Mathf.Min(remaining, hold.CountOf(item));
                if (take <= 0) continue;
                int removed = hold.Remove(item, take);
                if (removed <= 0) continue;
                manifest.Add(new CargoManifestItem(item, removed));
                remaining -= removed;
            }

            if (remaining > 0)
            {
                for (int i = 0; i < manifest.Count; i++)
                    hold.Insert(new ItemStack(manifest[i].Item, manifest[i].Count));
                manifest = null;
                return false;
            }
            hold.RaiseChanged();
            return true;
        }

        private void TickHandoff()
        {
            if (handoffMode == CargoPadHandoffMode.Off)
            {
                HandoffStatus = "Off";
                return;
            }
            if (HeldItemCount == 0)
            {
                HandoffStatus = "No cargo to forward";
                return;
            }

            int moved = 0;
            const int budget = 20;
            if (handoffMode == CargoPadHandoffMode.RailStation)
            {
                VoxelEngine.Building.RailStation station = null;
                float bestSq = VoxelEngine.Transport.DronePort.ServiceRadius * VoxelEngine.Transport.DronePort.ServiceRadius;
                for (int i = 0; i < VoxelEngine.Building.RailStation.All.Count; i++)
                {
                    var candidate = VoxelEngine.Building.RailStation.All[i];
                    if (candidate == null || candidate.role != VoxelEngine.Building.StationRole.Load
                        || (candidate.filter != null && !HasHeldItem(candidate.filter))) continue;
                    float distance = (candidate.transform.position - transform.position).sqrMagnitude;
                    if (distance >= bestSq) continue;
                    bestSq = distance;
                    station = candidate;
                }
                if (station != null) moved = TransferHoldTo(station.Hold, budget, station.filter);
            }
            else if (handoffMode == CargoPadHandoffMode.DroneNetwork)
            {
                var network = VoxelEngine.Transport.LogisticsNetwork.Instance;
                if (network != null)
                {
                    foreach (var chest in network.AllChests)
                    {
                        if (moved >= budget) break;
                        if (chest == null || chest.container == null || !chest.SuppliesNetwork
                            || (chest.transform.position - transform.position).sqrMagnitude
                                > VoxelEngine.Transport.DronePort.ServiceRadius * VoxelEngine.Transport.DronePort.ServiceRadius) continue;
                        moved += TransferHoldTo(chest.container, budget - moved, null);
                    }
                }
            }

            HandoffStatus = moved > 0
                ? $"Forwarded {moved} items · {handoffMode}"
                : handoffMode == CargoPadHandoffMode.RailStation
                    ? "Waiting for matching LOAD station"
                    : "Waiting for nearby drone-network Provider chest";
        }

        private bool HasHeldItem(ItemDefinition item)
        {
            for (int i = 0; i < Hold.Size; i++)
            {
                var slot = Hold.GetSlot(i);
                if (slot != null && !slot.IsEmpty && slot.item == item) return true;
            }
            return false;
        }

        private int TransferHoldTo(ItemContainer destination, int budget, ItemDefinition filter)
        {
            if (destination == null || budget <= 0) return 0;
            int moved = 0;
            for (int i = 0; i < Hold.Size && moved < budget; i++)
            {
                var slot = Hold.GetSlot(i);
                if (slot == null || slot.IsEmpty || slot.item == null || (filter != null && slot.item != filter)) continue;
                int offeredCount = Mathf.Min(slot.count, budget - moved);
                var parcel = new ItemStack { item = slot.item, count = offeredCount, durability = slot.durability, payload = slot.payload };
                var leftover = destination.Insert(parcel);
                int accepted = offeredCount - (leftover?.count ?? 0);
                if (accepted > 0) moved += Hold.Remove(slot.item, accepted);
            }
            if (moved > 0)
            {
                Hold.RaiseChanged();
                destination.RaiseChanged();
            }
            return moved;
        }

        /// <summary>Puts a delivered shipment into this pad's hold.</summary>
        public int Deliver(ItemDefinition item, int count)
        {
            if (item == null || count <= 0) return 0;

            var leftover = Hold.Insert(new ItemStack { item = item, count = count });
            int stored = count - (leftover?.count ?? 0);
            if (stored > 0) Hold.RaiseChanged();
            return stored;
        }
    }
}
