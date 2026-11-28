// Assets/Scripts/VoxelEngine/Transport/DroneNetwork.cs
using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Building;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Navigation;

namespace VoxelEngine.Transport
{
    /// <summary>
    /// Owns the drone ports: pairing, dispatch and delivery.
    ///
    /// This is the long-distance half of logistics. <see cref="LogisticsNetwork"/> answers a
    /// request instantly if a provider is within 48 m; anything further away was previously
    /// unreachable. A pair of <see cref="DronePort"/>s bridges that gap by flying items over
    /// real time, so distance still costs something.
    ///
    /// The pass is deliberately demand-driven and runs from the DESTINATION end: a port looks
    /// at what the requesters around it still want after the local network has done its work,
    /// then asks the other ports whether their local providers can cover the difference. That
    /// ordering means a drone is only ever launched against a real shortfall, and stock that
    /// could have been supplied locally never takes a flight it did not need.
    ///
    /// Mirrors the LogisticsNetwork design: one singleton on a timer, explicit registration,
    /// and transfers metered rather than instantaneous.
    /// </summary>
    [DefaultExecutionOrder(61)]
    public class DroneNetwork : MonoBehaviour
    {
        public static DroneNetwork Instance { get; private set; }

        /// <summary>Seconds between dispatch passes. Slower than the chest network: a flight is an event, not a trickle.</summary>
        public const float TickInterval = 2f;

        private readonly List<DronePort> _ports = new();

        // Scratch lists reused every pass so a busy network does not allocate per tick.
        private readonly List<Chest> _localProviders  = new();
        private readonly List<Chest> _localRequesters = new();
        private readonly List<Chest> _remoteProviders = new();
        private readonly List<Chest> _remoteRequesters = new();
        private readonly List<ItemStack> _launchManifest = new();
        private readonly List<ItemStack> _retryManifest = new();
        private readonly List<ItemDefinition> _seenManifestItems = new();

        /// <summary>Flights launched by the last pass. Read by the port UI.</summary>
        public int LastPassDispatched { get; private set; }

        public static void EnsureInstance()
        {
            if (Instance != null) return;
            var existing = FindAnyObjectByType<DroneNetwork>();
            if (existing != null) { Instance = existing; return; }
            var go = new GameObject("DroneNetwork");
            Instance = go.AddComponent<DroneNetwork>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ── Registration ────────────────────────────────────────────────────

        public void Register(DronePort port)
        {
            if (port == null || _ports.Contains(port)) return;
            _ports.Add(port);
        }

        public void Unregister(DronePort port)
        {
            if (port == null) return;
            _ports.Remove(port);
        }

        public int PortCount { get { Prune(); return _ports.Count; } }

        /// <summary>
        /// Live view of the registered ports, for readers that need the whole network rather
        /// than a count - the logistics map draws every route from this. Pruned first so a
        /// reader never sees a destroyed port.
        /// </summary>
        public IReadOnlyList<DronePort> Ports { get { Prune(); return _ports; } }

        // ── Tick ────────────────────────────────────────────────────────────

        private float _timer;

        private void Update()
        {
            float dt = Time.deltaTime;

            // Flights advance every frame, independent of the dispatch timer, so a landing is
            // never delayed by up to a whole tick.
            AdvanceFlights(dt);

            _timer += dt;
            if (_timer < TickInterval) return;
            float tick = _timer;
            _timer = 0f;
            Prune();
            foreach (var port in _ports) port?.RechargeDocked(tick);
            ServiceDockedVehicles();
            RunDispatchPass();
        }

        /// <summary>
        /// A physically docked vehicle can exchange its configured cargo with local Provider
        /// chests. The existing logistics transfer routine owns the item move; this pass only
        /// finds the nearest loaded Drone Port and meters the work on the network's two-second tick.
        /// </summary>
        private void ServiceDockedVehicles()
        {
            for (int i = 0; i < _ports.Count; i++) _ports[i]?.BeginVehicleServicePass();
            var docks = GridDockingPort.RegisteredPorts;
            float rangeSqr = DronePort.ServiceRadius * DronePort.ServiceRadius;

            for (int i = 0; i < docks.Count; i++)
            {
                var dock = docks[i];
                if (dock == null) continue;
                if (!dock.isActiveAndEnabled)
                {
                    dock.ReportDronePortService("DOCK OFFLINE");
                    continue;
                }
                if (!dock.IsDocked)
                {
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("NOT DOCKED");
                    continue;
                }
                if (!dock.autoExport)
                {
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("AUTO EXPORT OFF");
                    continue;
                }
                if (dock.Grid == null)
                {
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("NO VEHICLE GRID");
                    continue;
                }

                DronePort nearest = null, nearestLoaded = null;
                float nearestSq = rangeSqr, loadedSq = rangeSqr;
                for (int p = 0; p < _ports.Count; p++)
                {
                    var candidate = _ports[p];
                    if (candidate == null) continue;
                    float distanceSq = (candidate.NetworkPosition - dock.transform.position).sqrMagnitude;
                    if (distanceSq <= nearestSq)
                    {
                        nearestSq = distanceSq;
                        nearest = candidate;
                    }
                    if (candidate.IsLoaded && candidate.IsPowered && distanceSq <= loadedSq)
                    {
                        loadedSq = distanceSq;
                        nearestLoaded = candidate;
                    }
                }
                var port = nearestLoaded != null ? nearestLoaded : nearest;
                if (port == null)
                {
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("NO DRONE PORT IN RANGE");
                    continue;
                }
                if (!port.IsLoaded)
                {
                    port.RecordVehicleService(0, false);
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("DRONE PORT OFFLINE");
                    continue;
                }
                if (!port.IsPowered)
                {
                    port.RecordVehicleService(0, false);
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("DRONE PORT UNPOWERED");
                    continue;
                }

                var autopilot = dock.Grid.GetComponent<GridRouteAutopilot>();
                if (autopilot == null)
                {
                    port.RecordVehicleService(0, false);
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("ENABLE AUTOPILOT CARGO");
                    continue;
                }
                CargoStopMode cargoMode = autopilot.CargoModeAt(null, port.NetworkPosition);
                bool unload = cargoMode == CargoStopMode.Unload;
                bool load = cargoMode == CargoStopMode.Load;
                if (!unload && !load)
                {
                    port.RecordVehicleService(0, false);
                    dock.ResetDronePortService();
                    dock.ReportDronePortService("CARGO OFF AT THIS STOP");
                    continue;
                }

                dock.BeginDronePortService(autopilot, port, cargoMode);
                bool unloadComplete = !unload || dock.VehicleUnloadComplete;
                bool loadComplete = !load || dock.VehicleLoadComplete;
                LogisticsNetwork.EnsureInstance();
                var logistics = LogisticsNetwork.Instance;
                int moved = 0;
                if (port.vehicleItemsPerSecond <= 0f)
                {
                    dock.ReportDronePortService("VEHICLE SERVICE RATE IS ZERO");
                    port.RecordVehicleService(0, false);
                    continue;
                }
                int budget = Mathf.Clamp(Mathf.CeilToInt(port.vehicleItemsPerSecond * TickInterval), 1, 64);
                if (!unloadComplete)
                {
                    moved = logistics.TransferCargoAt(dock.Grid, port.NetworkPosition, false, budget, out bool more, waitForSource: true);
                    unloadComplete = !more;
                }
                else if (!loadComplete)
                {
                    moved = logistics.TransferCargoAt(dock.Grid, port.NetworkPosition, true, budget, out bool more, waitForSource: true);
                    // Source stock with nothing moved means the vehicle hold is full: loading is done.
                    loadComplete = !more || moved == 0;
                }
                dock.ReportVehicleCargoOperations(unloadComplete, loadComplete);
                port.RecordVehicleService(moved, true);
                dock.ReportDronePortService(moved > 0
                    ? $"{port.portName} · {moved} ITEMS / TICK"
                    : !unloadComplete ? $"{port.portName} · UNLOADING"
                    : !loadComplete ? $"{port.portName} · LOADING"
                    : $"{port.portName} · READY");
            }

            for (int i = 0; i < _ports.Count; i++) _ports[i]?.FinishVehicleServicePass();
        }

        /// <summary>
        /// Move every airborne drone along, and unload the ones that land. Cargo is inserted
        /// into the destination's local requesters; anything they cannot take is returned to
        /// the destination's own providers so a payload is never destroyed.
        /// </summary>
        private void AdvanceFlights(float dt)
        {
            Prune();
            foreach (var port in _ports)
            {
                if (port == null || !port.TickFlight(dt)) continue;

                var destination = port.CurrentPartner;
                if (destination == null || port.CargoManifest.Count == 0)
                {
                    port.BeginReturnLeg(0);
                    continue;
                }

                int delivered = 0;
                _retryManifest.Clear();
                foreach (var cargo in port.CargoManifest)
                {
                    int count = cargo.count;
                    int placed = Deliver(destination, cargo.item, count);
                    int leftover = count - placed;
                    if (leftover > 0) placed += StoreLeftover(destination, cargo.item, leftover);
                    delivered += placed;
                    leftover = count - placed;
                    if (leftover <= 0) continue;

                    port.CollectLocalChests(_remoteProviders, _remoteRequesters);
                    int returned = StoreAcross(_remoteProviders, cargo.item, leftover);
                    if (returned < leftover) returned += StoreAcross(_remoteRequesters, cargo.item, leftover - returned);
                    if (returned < leftover) _retryManifest.Add(new ItemStack(cargo.item, leftover - returned));
                }

                if (_retryManifest.Count > 0)
                {
                    Debug.LogWarning("[DroneNetwork] " + port.portName +
                                     " could not unload its full manifest at either end; cargo will retry.");
                    port.HoldManifest(_retryManifest);
                    continue;
                }

                port.BeginReturnLeg(delivered);
            }
        }

        /// <summary>Fill the destination's requesters with the payload, nearest first.</summary>
        private int Deliver(DronePort destination, ItemDefinition item, int count)
        {
            destination.CollectLocalChests(_remoteProviders, _remoteRequesters);

            int delivered = 0;
            foreach (var chest in _remoteRequesters)
            {
                if (delivered >= count) break;
                if (chest == null || chest.container == null) continue;

                int shortfall = chest.ShortfallOf(item);
                if (shortfall <= 0) continue;

                int want = Mathf.Min(shortfall, count - delivered);
                delivered += InsertCounted(chest, item, want);
            }
            return delivered;
        }

        /// <summary>Last resort at the destination: park the remainder in any local chest with room.</summary>
        private int StoreLeftover(DronePort destination, ItemDefinition item, int count)
            => StoreAcross(_remoteProviders, item, count);

        /// <summary>Push as much of an item as will fit into the given chests.</summary>
        private static int StoreAcross(List<Chest> chests, ItemDefinition item, int count)
        {
            int stored = 0;
            foreach (var chest in chests)
            {
                if (stored >= count) break;
                if (chest == null || chest.container == null) continue;
                stored += InsertCounted(chest, item, count - stored);
            }
            return stored;
        }

        /// <summary>
        /// Insert and report what was actually accepted, counted by identity. The container's
        /// own CountOf compares by reference, so it would miscount the moment two assets
        /// describe the same item.
        /// </summary>
        private static int InsertCounted(Chest chest, ItemDefinition item, int count)
        {
            if (count <= 0) return 0;
            int before = CountOf(chest.container, item);
            chest.container.Insert(new ItemStack(item, count));
            return Mathf.Max(0, CountOf(chest.container, item) - before);
        }

        // ── Dispatch pass ───────────────────────────────────────────────────

        /// <summary>
        /// Look for unmet demand at every idle port and launch a drone to cover it. Public so
        /// the UI can force a pass without waiting for the timer.
        /// </summary>
        public void RunDispatchPass()
        {
            Prune();
            LastPassDispatched = 0;
            if (_ports.Count < 2) return;

            foreach (var destination in _ports)
            {
                if (destination == null || destination.IsInFlight) continue;
                if (!destination.IsLoaded) continue;   // its chests are not in memory to fill

                destination.CollectLocalChests(_localProviders, _localRequesters);
                if (_localRequesters.Count == 0) continue;

                if (TryServeDemand(destination)) LastPassDispatched++;
            }
        }

        /// <summary>
        /// Find unmet remote demand and load a capacity-bounded mixed-item manifest from
        /// the nearest provider port. Returns true if a drone left the ground.
        /// </summary>
        private bool TryServeDemand(DronePort destination)
        {
            foreach (var chest in _localRequesters)
            {
                if (chest == null) continue;

                foreach (var item in chest.Requests)
                {
                    if (item == null) continue;

                    int shortfall = chest.ShortfallOf(item);
                    if (shortfall <= 0) continue;

                    // The local wireless network gets first refusal. Only what it cannot
                    // cover is worth a flight.
                    var logistics = LogisticsNetwork.Instance;
                    if (logistics != null && logistics.AvailableFor(chest, item) > 0) continue;

                    if (TryLaunchFor(destination, item)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Launch from the nearest in-range, idle, powered port whose local providers hold
        /// <paramref name="item"/>. The cargo is removed from the source chests at takeoff, so
        /// it exists in exactly one place for the whole flight.
        /// </summary>
        private bool TryLaunchFor(DronePort destination, ItemDefinition item)
        {
            DronePort best = null;
            float bestSqr = float.MaxValue, bestTripSeconds = 0f;
            Vector3 origin = destination.NetworkPosition;

            foreach (var source in _ports)
            {
                if (source == null || source == destination) continue;
                if (source.IsInFlight) continue;
                // A streamed-out port cannot see its chests, so it cannot load a payload.
                // Its link stays registered; it simply cannot be the source right now.
                if (!source.IsLoaded) continue;

                float sqr = (source.NetworkPosition - origin).sqrMagnitude;
                float range = Mathf.Min(source.linkRange, destination.linkRange);
                if (sqr > range * range) continue;
                if (sqr >= bestSqr) continue;
                float tripSeconds = Mathf.Max(0.1f, source.RoundTripSeconds(destination));
                if (!source.CanDispatch(tripSeconds)) continue;

                source.CollectLocalChests(_remoteProviders, _remoteRequesters);
                if (AvailableAcross(_remoteProviders, item) <= 0) continue;

                bestSqr = sqr;
                bestTripSeconds = tripSeconds;
                best = source;
            }

            if (best == null) return false;

            // The destination port pays the power cost of receiving, so it must be powered too.
            if (!destination.IsPowered) return false;

            best.CollectLocalChests(_remoteProviders, _remoteRequesters);
            _launchManifest.Clear();
            int remaining = best.EffectivePayload;
            Chest firstSource = null;
            var logistics = LogisticsNetwork.Instance;
            _seenManifestItems.Clear();
            foreach (var chest in _localRequesters)
            {
                if (chest == null) continue;
                foreach (var request in chest.Requests)
                {
                    if (request == null || _seenManifestItems.Contains(request)) continue;
                    _seenManifestItems.Add(request);
                    int wanted = 0;
                    foreach (var requester in _localRequesters)
                    {
                        if (requester == null || !RequestsItem(requester, request)) continue;
                        int shortfall = requester.ShortfallOf(request);
                        if (shortfall > 0 && (logistics == null || logistics.AvailableFor(requester, request) <= 0))
                            wanted += shortfall;
                    }
                    AddManifestCargo(_remoteProviders, request, wanted, ref remaining, ref firstSource);
                    if (remaining <= 0) break;
                }
                if (remaining <= 0) break;
            }
            if (_launchManifest.Count == 0) return false;

            Vector3 from = firstSource != null ? firstSource.transform.position : best.NetworkPosition;
            Vector3 to = PredictDeliveryPoint(destination, _launchManifest[0].item);
            return best.Dispatch(destination, _launchManifest, bestTripSeconds, from, to);
        }

        private static bool RequestsItem(Chest chest, ItemDefinition item)
        {
            var requests = chest.Requests;
            for (int i = 0; i < requests.Count; i++)
                if (requests[i] == item) return true;
            return false;
        }

        private void AddManifestCargo(List<Chest> providers, ItemDefinition item, int wanted,
                                      ref int remaining, ref Chest firstSource)
        {
            if (remaining <= 0 || wanted <= 0) return;
            int count = Mathf.Min(remaining, Mathf.Min(wanted, AvailableAcross(providers, item)));
            if (count <= 0) return;
            int loaded = TakeFrom(providers, item, count, out var source);
            if (loaded <= 0) return;

            ItemStack stack = null;
            foreach (var cargo in _launchManifest)
                if (cargo.item == item) { stack = cargo; break; }
            if (stack == null) _launchManifest.Add(new ItemStack(item, loaded));
            else stack.count += loaded;
            remaining -= loaded;
            if (firstSource == null) firstSource = source;
        }

        /// <summary>Total of an item across a set of chests, matched by identity.</summary>
        private static int AvailableAcross(List<Chest> chests, ItemDefinition item)
        {
            int total = 0;
            foreach (var chest in chests)
            {
                if (chest == null || chest.container == null) continue;
                total += CountOf(chest.container, item);
            }
            return total;
        }

        /// <summary>
        /// Remove up to <paramref name="count"/> of an item from the given chests and report
        /// how much was actually taken. Each chest's OWN item instance is removed, because
        /// ItemContainer.Remove matches by reference.
        /// </summary>
        private static int TakeFrom(List<Chest> chests, ItemDefinition item, int count, out Chest firstSource)
        {
            firstSource = null;
            int taken = 0;
            foreach (var chest in chests)
            {
                if (taken >= count) break;
                if (chest == null || chest.container == null) continue;

                var stocked = FindStocked(chest.container, item);
                if (stocked == null) continue;

                int have = CountOf(chest.container, stocked);
                if (have <= 0) continue;

                int want = Mathf.Min(have, count - taken);
                chest.container.Remove(stocked, want);
                if (firstSource == null) firstSource = chest;   // where the drone visibly lifts off
                taken += want;
            }
            return taken;
        }

        /// <summary>
        /// The chest the payload will most likely land in, used as the drone's visual target.
        /// Only a prediction: the real delivery is decided on landing, so if the situation has
        /// changed by then the items still go wherever they fit. Falls back to the port.
        /// </summary>
        private Vector3 PredictDeliveryPoint(DronePort destination, ItemDefinition item)
        {
            destination.CollectLocalChests(_remoteProviders, _remoteRequesters);
            foreach (var chest in _remoteRequesters)
            {
                if (chest == null || chest.container == null) continue;
                if (chest.ShortfallOf(item) > 0) return chest.transform.position;
            }
            return destination.NetworkPosition;
        }

        /// <summary>The container's own asset instance for an item that matches by identity.</summary>
        private static ItemDefinition FindStocked(ItemContainer container, ItemDefinition item)
        {
            if (container == null || item == null) return null;
            for (int i = 0; i < container.Size; i++)
            {
                var slot = container.GetSlot(i);
                if (!slot.IsEmpty && ItemIdentity.Same(slot.item, item)) return slot.item;
            }
            return null;
        }

        /// <summary>Total count of an item in a container, matched by identity not reference.</summary>
        private static int CountOf(ItemContainer container, ItemDefinition item)
        {
            if (container == null || item == null) return 0;
            int total = 0;
            for (int i = 0; i < container.Size; i++)
            {
                var slot = container.GetSlot(i);
                if (slot.IsEmpty || !ItemIdentity.Same(slot.item, item)) continue;
                total += slot.count;
            }
            return total;
        }

        private void Prune()
        {
            for (int i = _ports.Count - 1; i >= 0; i--)
                if (_ports[i] == null) _ports.RemoveAt(i);
        }

        /// <summary>
        /// How much of an item could reach <paramref name="chest"/> by DRONE: stock held by
        /// providers around any port that links to a port serving this chest. The chest panel
        /// uses it so an item that is genuinely on its way is not reported as unavailable
        /// merely because no provider is within the 48 m wireless radius.
        /// </summary>
        public int AvailableByDroneFor(Chest chest, ItemDefinition item)
        {
            if (chest == null || item == null) return 0;
            Prune();
            if (_ports.Count < 2) return 0;

            float serviceSqr = DronePort.ServiceRadius * DronePort.ServiceRadius;
            int total = 0;

            foreach (var local in _ports)
            {
                if (local == null) continue;
                // Is this port close enough to serve the chest at all?
                if ((local.NetworkPosition - chest.transform.position).sqrMagnitude > serviceSqr) continue;

                foreach (var remote in _ports)
                {
                    if (remote == null || remote == local) continue;
                    float range = Mathf.Min(local.linkRange, remote.linkRange);
                    if ((remote.NetworkPosition - local.NetworkPosition).sqrMagnitude > range * range) continue;
                    if (!remote.IsLoaded) continue;   // its chests are not in memory to count

                    remote.CollectLocalChests(_remoteProviders, _remoteRequesters);
                    total += AvailableAcross(_remoteProviders, item);
                }
            }
            return total;
        }

        /// <summary>Ports within linking range of <paramref name="port"/>. Used by the UI.</summary>
        public int LinkedPortCount(DronePort port) => LinkStatus(port).total;

        /// <summary>
        /// A breakdown of the ports linked to <paramref name="port"/>: how many there are in
        /// total, how many of those have no power, and how many are currently streamed out.
        /// The UI needs the breakdown so "linked but nothing happens" can name its own cause
        /// instead of leaving the player guessing.
        /// </summary>
        public (int total, int unpowered, int dormant) LinkStatus(DronePort port)
        {
            if (port == null) return (0, 0, 0);
            Prune();

            int total = 0, unpowered = 0, dormant = 0;
            foreach (var other in _ports)
            {
                if (other == null || other == port) continue;
                float range = Mathf.Min(port.linkRange, other.linkRange);
                if ((other.NetworkPosition - port.NetworkPosition).sqrMagnitude > range * range) continue;

                total++;
                if (!other.IsPowered) unpowered++;
                else if (!other.IsLoaded) dormant++;
            }
            return (total, unpowered, dormant);
        }
    }
}
