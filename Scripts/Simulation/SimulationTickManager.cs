// Assets/Scripts/VoxelEngine/Simulation/SimulationTickManager.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║  INDUSTRIAL WORLD — CENTRALIZED SIMULATION TICK MANAGER         ║
// ║  Drives all IMachine and ITransportTickable blocks on a fixed-  ║
// ║  interval tick instead of per-frame Update(). Configurable tick  ║
// ║  rate, auto-register on enable/disable, distance-based culling  ║
// ║  for performance. Transport blocks (conveyors, chutes, funnels) ║
// ║  use the lighter ITransportTickable contract.                    ║
// ╚══════════════════════════════════════════════════════════════════╝
//
// 18.17.2-dev audit pass. The manager itself was one of the steady costs it was
// built to remove, in four places:
//
//   * the player was looked up with GameObject.FindGameObjectWithTag every tick,
//     and the "is there a player" test read Camera.main - two scene searches per
//     tick, on a manager whose whole job is to avoid scene searches;
//   * the catch-up loop paid back a hitch as a burst of ticks, so one long frame
//     (a chunk stream, a save) queued up to dozens of machine ticks into the next
//     one and the hitch fed itself;
//   * sleepCheckInterval was declared, documented and never read, so the distance
//     test ran for every machine on every tick even though machine positions move
//     by centimetres per second;
//   * a destroyed block was tested with `machine == null` on an interface, which
//     compares references and never sees a destroyed MonoBehaviour - the dead
//     entries were ticked and never removed.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Player;

namespace VoxelEngine.Simulation
{
    /// <summary>
    /// Centralized tick driver for all <see cref="IMachine"/> and
    /// <see cref="ITransportTickable"/> implementations.
    /// Blocks register on enable and unregister on disable. Each frame the
    /// manager accumulates time and fires the appropriate tick callback at
    /// a fixed interval, avoiding Update() spam across hundreds of blocks.
    ///
    /// Blocks beyond <see cref="simulationRadius"/> meters from the player sleep.
    /// A sleeping block is re-tested every <see cref="sleepCheckInterval"/> ticks
    /// rather than every tick, because a machine that is out of range stays out of
    /// range for far longer than one tick.
    /// </summary>
    public class SimulationTickManager : MonoBehaviour
    {
        public static SimulationTickManager Instance { get; private set; }

        [Header("Tick Rate")]
        [Tooltip("How many simulation ticks per second. 10 = one tick every 100ms.")]
        public float tickRate = 10f;

        [Header("Performance")]
        [Tooltip("Machines beyond this distance from the player are not ticked. 0 = no culling.")]
        public float simulationRadius = 120f;

        [Tooltip("Minimum ticks before a sleeping machine is checked for range again.")]
        public int sleepCheckInterval = 50;

        [Tooltip("Most ticks one frame may run to repay a hitch. A longer stall is dropped " +
                 "rather than paid back as a burst, so a bad frame cannot cascade.")]
        public int maxCatchUpTicks = 4;

        /// <summary>One registered block: a machine, a transport, or both callbacks.</summary>
        private sealed class Entry
        {
            public MonoBehaviour Owner;
            public IMachine Machine;
            public ITransportTickable Transport;
            public bool Asleep;
            public int NextRangeCheckTick;
        }

        private readonly List<Entry> _entries = new List<Entry>(768);
        private readonly Dictionary<IMachine, Entry> _machineByContract = new(256);
        private readonly Dictionary<ITransportTickable, Entry> _transportByContract = new(512);

        private float _tickAccum;
        private int _tickCount;

        // Cached player transform. Resolved through PlayerStats (already the single
        // player authority) and only re-searched once a second while it is missing.
        private Transform _player;
        private float _nextPlayerResolveAt;

        // ── Lifecycle ─────────────────────────────────────────────────

        public static void EnsureInstance()
        {
            if (Instance != null) return;
            var go = new GameObject("SimulationTickManager");
            Instance = go.AddComponent<SimulationTickManager>();
            DontDestroyOnLoad(go);
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ── Registration ──────────────────────────────────────────────

        /// <summary>Register a machine for simulation ticks. Call from OnEnable().</summary>
        public void Register(IMachine machine, MonoBehaviour owner)
        {
            if (machine == null || owner == null || _machineByContract.ContainsKey(machine)) return;
            var entry = new Entry { Owner = owner, Machine = machine };
            _entries.Add(entry);
            _machineByContract[machine] = entry;
        }

        /// <summary>Unregister a machine. Call from OnDisable().</summary>
        public void Unregister(IMachine machine)
        {
            if (machine == null || !_machineByContract.TryGetValue(machine, out var entry)) return;
            _machineByContract.Remove(machine);
            _entries.Remove(entry);
        }

        /// <summary>Register a transport block for simulation ticks. Call from OnEnable().</summary>
        public void RegisterTransport(ITransportTickable transport, MonoBehaviour owner)
        {
            if (transport == null || owner == null || _transportByContract.ContainsKey(transport)) return;
            var entry = new Entry { Owner = owner, Transport = transport };
            _entries.Add(entry);
            _transportByContract[transport] = entry;
        }

        /// <summary>Unregister a transport block. Call from OnDisable().</summary>
        public void UnregisterTransport(ITransportTickable transport)
        {
            if (transport == null || !_transportByContract.TryGetValue(transport, out var entry)) return;
            _transportByContract.Remove(transport);
            _entries.Remove(entry);
        }

        // ── Tick Loop ─────────────────────────────────────────────────

        private void Update()
        {
            if (tickRate <= 0f) return;

            float interval = 1f / tickRate;
            _tickAccum += Mathf.Min(Time.deltaTime, 0.5f);

            // Drop the debt rather than repay it: a hitch of half a second is not a
            // reason to run fifty machine ticks inside the next frame.
            float ceiling = interval * Mathf.Max(1, maxCatchUpTicks);
            if (_tickAccum > ceiling) _tickAccum = ceiling;

            while (_tickAccum >= interval)
            {
                _tickAccum -= interval;
                TickAll(interval);
                _tickCount++;
            }
        }

        private void TickAll(float dt)
        {
            bool culling = simulationRadius > 0f;
            Vector3 playerPos = Vector3.zero;
            float radiusSqr = float.MaxValue;
            if (culling)
            {
                radiusSqr = simulationRadius * simulationRadius;
                Transform player = ResolvePlayer();
                // No player yet (main menu, loading, dedicated host): everything ticks.
                if (player == null) culling = false;
                else playerPos = player.position;
            }

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry entry = _entries[i];

                // Unity's == is a liveness test; the interface reference is not.
                if (entry.Owner == null)
                {
                    RemoveEntryAt(i, entry);
                    continue;
                }

                if (culling)
                {
                    if (_tickCount >= entry.NextRangeCheckTick)
                    {
                        entry.Asleep = (entry.Owner.transform.position - playerPos).sqrMagnitude > radiusSqr;
                        entry.NextRangeCheckTick = _tickCount + Mathf.Max(1, sleepCheckInterval);
                    }
                    if (entry.Asleep) continue;
                }

                entry.Machine?.SimulationTick(dt);
                entry.Transport?.TransportTick(dt);
            }
        }

        private void RemoveEntryAt(int index, Entry entry)
        {
            _entries.RemoveAt(index);
            if (entry.Machine != null) _machineByContract.Remove(entry.Machine);
            if (entry.Transport != null) _transportByContract.Remove(entry.Transport);
        }

        /// <summary>
        /// The player transform, cached. One tag search a second while nothing has
        /// spawned is cheap; one per tick, forever, is what this manager exists to stop.
        /// </summary>
        private Transform ResolvePlayer()
        {
            if (_player != null) return _player;
            float now = Time.unscaledTime;
            if (now < _nextPlayerResolveAt) return null;
            _nextPlayerResolveAt = now + 1f;

            var stats = PlayerStats.Instance;
            _player = stats != null ? stats.transform : null;
            if (_player == null)
            {
                var go = GameObject.FindGameObjectWithTag("Player");
                if (go != null) _player = go.transform;
            }
            return _player;
        }

        // ── Timing / Diagnostics ──────────────────────────────────────

        /// <summary>Configured seconds between simulation ticks.</summary>
        public float TickIntervalSeconds => tickRate > 0f ? 1f / tickRate : 0f;

        /// <summary>
        /// Seconds elapsed since the most recent simulation tick. Transport visuals
        /// can use this as a small interpolation lead without running full logic in Update().
        /// </summary>
        public float TimeSinceLastTick => _tickAccum;

        /// <summary>0-1 interpolation alpha since the last simulation tick.</summary>
        public float TickAlpha01
        {
            get
            {
                float interval = TickIntervalSeconds;
                if (interval <= 0f) return 0f;
                return Mathf.Clamp01(_tickAccum / interval);
            }
        }

        /// <summary>Total registered machines (including sleeping ones).</summary>
        public int MachineCount => _machineByContract.Count;

        /// <summary>Total registered transport blocks (including sleeping ones).</summary>
        public int TransportCount => _transportByContract.Count;

        /// <summary>Total ticks elapsed since scene load.</summary>
        public int TickCount => _tickCount;
    }
}
