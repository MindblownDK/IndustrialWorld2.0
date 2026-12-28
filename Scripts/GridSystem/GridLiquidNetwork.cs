// Assets/Scripts/VoxelEngine/GridSystem/GridLiquidNetwork.cs
//
// Registry/topology for grid liquids. There is ONE pipe system: the normal/static
// WaterPipe component can be placed onto a grid and then counts as that grid's
// liquid conduit. Liquid transfer is topology-based: a producer/consumer must
// touch a connected pipe run that reaches a compatible tank.
//
// v5.63.1-dev — FIX: liquid pipes ↔ liquid tanks now reliably connect at 5 squares:
//   • Increased buffers (12→32), widened detail-pipe proximity (2.25→3.25m),
//     bodyRange 2×→3× so face-touch tanks always link.
//   • Corridor radiusScale 1.6→2.2 + brute-force cardinal fallback scanning ALL
//     grid tanks within 5 cells of any visited pipe (mirrors gas fix).

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Networks;

namespace VoxelEngine.GridSystem
{
    public class GridLiquidNetwork : MonoBehaviour
    {
        private static GridLiquidNetwork _instance;
        public static GridLiquidNetwork Instance
        {
            get
            {
                if (_instance == null)
                {
                    var go = new GameObject("GridLiquidNetwork");
                    _instance = go.AddComponent<GridLiquidNetwork>();
                    DontDestroyOnLoad(go);
                }
                return _instance;
            }
        }

        private readonly Dictionary<GridEntity, List<GridLiquidTank>> _tanks = new();

        private void Awake()
        {
            if (_instance != null && _instance != this) { Destroy(gameObject); return; }
            _instance = this;
        }

        public void RegisterTank(GridEntity grid, GridLiquidTank tank)
        {
            if (grid == null || tank == null) return;
            if (!_tanks.TryGetValue(grid, out var list)) { list = new List<GridLiquidTank>(); _tanks[grid] = list; }
            if (!list.Contains(tank)) list.Add(tank);
        }

        public void UnregisterTank(GridEntity grid, GridLiquidTank tank)
        {
            if (grid != null && _tanks.TryGetValue(grid, out var list)) list.Remove(tank);
        }

        public bool HasPipes(GridEntity grid)
        {
            if (grid == null) return false;
            foreach (var block in grid.AllBlocks)
                if (IsLiquidPipe(block)) return true;
            return false;
        }

        public IReadOnlyList<GridLiquidTank> GetTanks(GridEntity grid)
            => _tanks.TryGetValue(grid, out var list) ? list : System.Array.Empty<GridLiquidTank>();

        public List<GridLiquidTank> GetTanks(GridEntity grid, LiquidType type)
        {
            var result = new List<GridLiquidTank>();
            foreach (var t in GetTanks(grid)) if (t != null && t.liquidType == type) result.Add(t);
            return result;
        }

        public float AvailableLiquidFor(GridBlock endpoint, LiquidType type)
        {
            float total = 0f;
            var tanks = CachedTanks(endpoint, type, requireExistingType: true);
            for (int i = 0; i < tanks.Count; i++)
            {
                GridLiquidTank tank = tanks[i];
                if (!IsDrawableNow(tank, type, requireType: true)) continue;
                total += Mathf.Max(0f, tank.stored);
            }
            var classic = ClassicTanks(endpoint, type, forDraw: true);
            for (int i = 0; i < classic.Count; i++) total += Mathf.Max(0f, classic[i].StoredLitres);
            return total;
        }

        public float SpaceForLiquidFrom(GridBlock endpoint, LiquidType type)
        {
            float total = 0f;
            var tanks = CachedTanks(endpoint, type, requireExistingType: false);
            for (int i = 0; i < tanks.Count; i++)
            {
                GridLiquidTank tank = tanks[i];
                if (!IsDrawableNow(tank, type, requireType: false)) continue;
                total += Mathf.Max(0f, tank.capacity - tank.stored);
            }
            var classic = ClassicTanks(endpoint, type, forDraw: false);
            for (int i = 0; i < classic.Count; i++)
                total += Mathf.Max(0f, classic[i].capacityLitres - classic[i].StoredLitres);
            return total;
        }

        private static readonly Dictionary<long, (float time, List<GridLiquidTank> tanks)> s_tankCache = new();

        /// <summary>
        /// One answered plumbing question, held until the plumbing actually changes. A grid
        /// pipe is its own GridBlock, so a per-endpoint time-to-live cache was re-walking the
        /// whole hull once per pipe per service per tick - which is where fifteen thousand
        /// overlap probes in a single frame came from. An answer now remembers which blocks
        /// it covers, so every other pipe on the same run reads it instead of repeating it.
        /// </summary>
        private sealed class Plumbing
        {
            public GridEntity Grid;
            public LiquidType Type;
            public bool RequireExistingType;
            public readonly List<GridLiquidTank> Tanks = new List<GridLiquidTank>(8);
            public readonly List<VoxelEngine.Fluids.WaterTank> Classic =
                new List<VoxelEngine.Fluids.WaterTank>(4);
            public readonly HashSet<GridBlock> Members = new HashSet<GridBlock>();
        }

        private static readonly List<Plumbing> s_plumbing = new List<Plumbing>(8);
        private static readonly List<GridLiquidTank> s_noTanks = new List<GridLiquidTank>(0);
        private static readonly List<VoxelEngine.Fluids.WaterTank> s_noClassic =
            new List<VoxelEngine.Fluids.WaterTank>(0);
        private static readonly Dictionary<GridBlock, VoxelEngine.Fluids.WaterPipe> s_pipeOfBlock =
            new Dictionary<GridBlock, VoxelEngine.Fluids.WaterPipe>(64);
        private static long TankCacheKey(GridBlock endpoint, LiquidType type, bool forOutput)
        {
            var id = endpoint != null ? endpoint.GetEntityId().GetHashCode() : 0;
            return ((long)id << 16) ^ ((long)(int)type << 1) ^ (forOutput ? 1L : 0L);
        }
        /// <summary>
        /// The plumbing changed - a pipe, tank, machine or port was placed, rotated or
        /// removed. This is the ONLY thing that invalidates reachability, so the walks below
        /// run on a topology change and never on a frame.
        /// </summary>
        public void SetDirty()
        {
            s_tankCache.Clear();
            s_bridgeCache.Clear();
            s_plumbing.Clear();
            s_pipeOfBlock.Clear();
        }

        /// <summary>Play Mode without domain reload must not keep any plumbing answer alive.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_tankCache.Clear();
            s_bridgeCache.Clear();
            s_plumbing.Clear();
            s_pipeOfBlock.Clear();
            s_visitedPipes.Clear();
            s_walkedPipes.Clear();
            s_classicSeeds.Clear();
            s_classicVisited.Clear();
            s_classicQueue.Clear();
        }

        /// <summary>A pipe block joined the hull. Registered once, on enable.</summary>
        public static void NotePipe(GridBlock block, VoxelEngine.Fluids.WaterPipe pipe)
        {
            if (block != null && pipe != null) s_pipeOfBlock[block] = pipe;
        }

        /// <summary>A pipe block left the hull.</summary>
        public static void ForgetPipe(GridBlock block)
        {
            if (block != null) s_pipeOfBlock.Remove(block);
        }

        public float DrawLiquidFor(GridBlock endpoint, LiquidType type, float litres)
        {
            // 14.28.1: a client must not move fluid. The host owns a ship's contents
            // and replicates them; a client running its own transfers mutates state the
            // host never agreed to - and because an empty tank adopts the type of
            // whatever is pushed into it, that showed up as two players fighting over a
            // tank's liquid type, each machine's local plumbing overwriting the other's
            // choice. Returning zero is honest here: on this machine, nothing moved.
            if (VoxelEngine.Networking.NetworkSession.Mode
                == VoxelEngine.Networking.SessionMode.Client) return 0f;
            if (litres <= 0f) return 0f;
            float drawn = 0f;
            var tanks = CachedTanks(endpoint, type, requireExistingType: true);
            for (int i = 0; i < tanks.Count; i++)
            {
                if (drawn >= litres) break;
                GridLiquidTank tank = tanks[i];
                if (!IsDrawableNow(tank, type, requireType: true)) continue;
                // 21.7.0 — a cold residual fuel pours at a trickle through the same valve,
                // so a piped main feels the tank's temperature instead of the tank being a
                // bottomless bucket. Every other liquid answers 1 and nothing changes.
                float cap = tank.FlowCap01;
                if (cap <= 0f) continue;
                drawn += tank.Remove((litres - drawn) * cap);
            }
            if (drawn < litres)
            {
                var bridged = ClassicTanks(endpoint, type, forDraw: true);
                for (int i = 0; i < bridged.Count; i++)
                {
                    if (drawn >= litres) break;
                    drawn += bridged[i].TakeSome(type, litres - drawn);
                }
            }
            return drawn;
        }

        public float FillLiquidFrom(GridBlock endpoint, LiquidType type, float litres)
        {
            // 14.28.1: a client must not move fluid. The host owns a ship's contents
            // and replicates them; a client running its own transfers mutates state the
            // host never agreed to - and because an empty tank adopts the type of
            // whatever is pushed into it, that showed up as two players fighting over a
            // tank's liquid type, each machine's local plumbing overwriting the other's
            // choice. Returning zero is honest here: on this machine, nothing moved.
            if (VoxelEngine.Networking.NetworkSession.Mode
                == VoxelEngine.Networking.SessionMode.Client) return 0f;
            if (litres <= 0f) return 0f;
            float filled = 0f;
            var tanks = CachedTanks(endpoint, type, requireExistingType: false);
            for (int i = 0; i < tanks.Count; i++)
            {
                if (filled >= litres) break;
                GridLiquidTank tank = tanks[i];
                if (!IsDrawableNow(tank, type, requireType: false)) continue;
                if (tank.liquidType != type && tank.stored > 0.001f) continue;
                if (tank.stored <= 0.001f) tank.liquidType = type;
                filled += tank.Add(litres - filled);
            }
            if (filled < litres)
            {
                var bridged = ClassicTanks(endpoint, type, forDraw: false);
                for (int i = 0; i < bridged.Count; i++)
                {
                    if (filled >= litres) break;
                    filled += bridged[i].AddSome(type, litres - filled);
                }
            }
            // If tanks are full and liquid is combustible, dump surplus to reachable flare stacks
            if (filled < litres && type.IsCombustible())
            {
                filled += DumpToFlares(endpoint, type, litres - filled);
            }
            return filled;
        }

        private const int ClassicWalkCap = 512;
        private static readonly List<Vector3> s_classicSeeds = new(8);
        private static readonly HashSet<VoxelEngine.Fluids.WaterPipe> s_classicVisited = new();
        private static readonly Queue<VoxelEngine.Fluids.WaterPipe> s_classicQueue = new();
        private static readonly Collider[] s_classicProbe = new Collider[32];

        // No time-to-live: the bridge answer is cleared by SetDirty along with everything else.
        private static readonly Dictionary<long, (float time, List<VoxelEngine.Fluids.WaterTank> tanks)> s_bridgeCache = new();

        private static void CollectBridgedClassicTanks(GridBlock endpoint, LiquidType type,
            bool forDraw, List<VoxelEngine.Fluids.WaterTank> outTanks)
        {
            outTanks.Clear();
            if (endpoint == null) return;

            long key = ((long)endpoint.GetEntityId().GetHashCode() << 8) ^ (((long)(int)type << 1) | (forDraw ? 1L : 0L));
            if (s_bridgeCache.TryGetValue(key, out var cached))
            {
                // A destroyed tank is dropped without a lambda: this runs off the frame path,
                // but a per-call closure is still a per-call allocation.
                for (int i = cached.tanks.Count - 1; i >= 0; i--)
                    if (cached.tanks[i] == null) cached.tanks.RemoveAt(i);
                for (int i = 0; i < cached.tanks.Count; i++) outTanks.Add(cached.tanks[i]);
                return;
            }

            var fresh = new List<VoxelEngine.Fluids.WaterTank>(8);
            CollectBridgedClassicTanksUncached(endpoint, type, forDraw, fresh);
            s_bridgeCache[key] = (Time.time, fresh);
            for (int i = 0; i < fresh.Count; i++) outTanks.Add(fresh[i]);
        }

        private static void CollectBridgedClassicTanksUncached(GridBlock endpoint, LiquidType type,
            bool forDraw, List<VoxelEngine.Fluids.WaterTank> outTanks)
        {
            float cs = endpoint.Grid != null ? endpoint.Grid.gridSize.CellSize() : 2.5f;
            s_classicSeeds.Clear();
            foreach (Transform child in endpoint.transform.GetComponentsInChildren<Transform>(true))
            {
                if (s_classicSeeds.Count >= 4) break;
                if (child == null || child == endpoint.transform) continue;
                bool liquidPort = false;
                for (int i = 0; i < VoxelEngine.Maritime.MaritimePorts.LiquidPrefixes.Length; i++)
                {
                    if (child.name.StartsWith(VoxelEngine.Maritime.MaritimePorts.LiquidPrefixes[i], System.StringComparison.Ordinal)) { liquidPort = true; break; }
                }
                if (liquidPort) s_classicSeeds.Add(child.position);
            }
            s_classicSeeds.Add(endpoint.transform.position);

            s_classicVisited.Clear();
            s_classicQueue.Clear();
            for (int c = 0; c < s_classicSeeds.Count; c++)
            {
                float radius = c < s_classicSeeds.Count - 1 ? cs * 1.6f : endpoint.EffectiveCellSize * 1.35f;
#if UNITY_EDITOR
                VoxelEngine.Fluids.PipeFlowDriver.NoteProbe();
#endif
                int hitCount = Physics.OverlapSphereNonAlloc(s_classicSeeds[c], radius, s_classicProbe, ~0, QueryTriggerInteraction.Collide);
                for (int i = 0; i < hitCount; i++)
                {
                    var col = s_classicProbe[i];
                    if (col == null) continue;
                    if (!col.TryGetComponent(out VoxelEngine.Fluids.WaterPipe pipe))
                        pipe = col.GetComponentInParent<VoxelEngine.Fluids.WaterPipe>();
                    if (pipe != null && s_classicVisited.Add(pipe)) s_classicQueue.Enqueue(pipe);
                }
            }

            int walked = 0;
            while (s_classicQueue.Count > 0 && walked++ < ClassicWalkCap)
            {
                var pipe = s_classicQueue.Dequeue();
                ProbeClassicTankCorridor(pipe, type, forDraw, outTanks);
                var neighbours = pipe.neighbours;
                if (neighbours == null) continue;
                foreach (var node in neighbours)
                {
                    if (node is VoxelEngine.Fluids.WaterPipe nextPipe)
                    {
                        if (s_classicVisited.Add(nextPipe)) s_classicQueue.Enqueue(nextPipe);
                    }
                    else if (node is VoxelEngine.Fluids.WaterTank tank)
                    {
                        TryAddBridgedTank(tank, type, forDraw, outTanks);
                    }
                }
            }
        }

        private static readonly Collider[] s_classicRowProbe = new Collider[32];

        private static void TryAddBridgedTank(VoxelEngine.Fluids.WaterTank tank, LiquidType type,
            bool forDraw, List<VoxelEngine.Fluids.WaterTank> outTanks)
        {
            if (tank == null || outTanks.Contains(tank)) return;
            bool usable = forDraw
                ? tank.liquidType == type && tank.StoredLitres > 0.001f
                : tank.IsEmpty || tank.liquidType == type;
            if (usable) outTanks.Add(tank);
        }

        private static LiquidType s_corridorType;
        private static bool s_corridorForDraw;
        private static List<VoxelEngine.Fluids.WaterTank> s_corridorOut;
        private static readonly System.Func<Collider, bool> s_corridorVisit = VisitClassicCorridor;

        private static bool VisitClassicCorridor(Collider col)
        {
            if (col == null) return false;
            if (!col.TryGetComponent(out VoxelEngine.Fluids.WaterTank tank))
                tank = col.GetComponentInParent<VoxelEngine.Fluids.WaterTank>();
            if (tank != null) TryAddBridgedTank(tank, s_corridorType, s_corridorForDraw, s_corridorOut);
            return false;
        }

        private static void ProbeClassicTankCorridor(VoxelEngine.Fluids.WaterPipe pipe, LiquidType type,
            bool forDraw, List<VoxelEngine.Fluids.WaterTank> outTanks)
        {
            if (pipe == null) return;
            var block = pipe.GetGridBlock();
            float step = block != null && block.Grid != null
                ? block.Grid.gridSize.CellSize()
                : PipeAdjacency.DefaultGridSize;
            Transform frame = block != null && block.Grid != null ? block.Grid.transform : null;
            // A static handler, not a closure: the old lambda allocated a delegate and a
            // capture object per pipe per walk, and the two GetComponent calls per collider
            // - both mostly failing - are what filled the editor log's null-miss counter.
            s_corridorType = type;
            s_corridorForDraw = forDraw;
            s_corridorOut = outTanks;
            PipeAdjacency.ProbeCardinal(pipe.transform.position, frame, step, 5,
                s_classicRowProbe, s_corridorVisit, radiusScale: 2.2f);
        }

        private static readonly List<Vector3> s_endpointPoints = new(8);

        /// <summary>
        /// The answer for this endpoint, built on first ask and then shared by every block on
        /// the same run. Returns the answer's own list - no copy, no shared scratch buffer, so
        /// a readout can never see a buffer another readout is halfway through refilling.
        /// </summary>
        private static Plumbing ResolvePlumbing(GridBlock endpoint, LiquidType type, bool requireExistingType)
        {
            if (endpoint == null) return null;
            GridEntity grid = endpoint.Grid;
            for (int i = 0; i < s_plumbing.Count; i++)
            {
                Plumbing known = s_plumbing[i];
                if (known.Type != type || known.RequireExistingType != requireExistingType) continue;
                if (!ReferenceEquals(known.Grid, grid)) continue;
                if (!known.Members.Contains(endpoint)) continue;
                return known;
            }

            var answer = new Plumbing
            {
                Grid = grid,
                Type = type,
                RequireExistingType = requireExistingType
            };
            answer.Members.Add(endpoint);
            s_walkedPipes.Clear();
            foreach (var tank in ConnectedTanks(endpoint, type, requireExistingType))
            {
                if (tank == null) continue;
                answer.Tanks.Add(tank);
                if (tank.TryGetComponent(out GridBlock block)) answer.Members.Add(block);
            }
            for (int i = 0; i < s_walkedPipes.Count; i++) answer.Members.Add(s_walkedPipes[i]);

            // The bridged world tanks are part of the same answer: a hull run can draw through
            // its own pipes into a tank that is not a grid block, and that corridor walk is
            // the single most expensive thing in the plumbing system. It runs here, once per
            // run per topology change, and never inside a readout.
            CollectBridgedClassicTanks(endpoint, type, requireExistingType, answer.Classic);

            s_plumbing.Add(answer);
            return answer;
        }

        /// <summary>
        /// Is this tank usable for this service right now? Reachability is the cached part;
        /// the tank's own state is read at the moment of the transfer, so a drained, retyped,
        /// disabled or stockpiled tank drops out immediately instead of at the next rebuild.
        /// </summary>
        private static bool IsDrawableNow(GridLiquidTank tank, LiquidType type, bool requireType)
        {
            if (tank == null || !tank.Enabled) return false;
            if (tank.mode == GridTankMode.Stockpile) return false;
            if (requireType) return tank.liquidType == type;
            return tank.liquidType == type || tank.stored <= 0.001f;
        }

        private static List<GridLiquidTank> CachedTanks(GridBlock endpoint, LiquidType type,
            bool requireExistingType)
        {
            var answer = ResolvePlumbing(endpoint, type, requireExistingType);
            return answer != null ? answer.Tanks : s_noTanks;
        }

        /// <summary>The bridged world tanks of the endpoint's run, walked once per topology.</summary>
        private static List<VoxelEngine.Fluids.WaterTank> ClassicTanks(GridBlock endpoint,
            LiquidType type, bool forDraw)
        {
            var answer = ResolvePlumbing(endpoint, type, forDraw);
            return answer != null ? answer.Classic : s_noClassic;
        }

        /// <summary>Pipe blocks the last component walk visited, so an answer knows its run.</summary>
        private static readonly List<GridBlock> s_walkedPipes = new List<GridBlock>(64);
        private static readonly HashSet<GridBlock> s_visitedPipes = new HashSet<GridBlock>();

        private static IEnumerable<GridLiquidTank> ConnectedTanks(GridBlock endpoint, LiquidType type, bool requireExistingType)
        {
            var grid = endpoint != null ? endpoint.Grid : null;
            if (grid == null) yield break;

            float cs = grid.gridSize.CellSize();
            var visitedPipes = s_visitedPipes;
            visitedPipes.Clear();
            var yieldedTanks = new HashSet<GridLiquidTank>();
            var corridorTanks = new List<GridLiquidTank>(4);
            var queue = new Queue<GridBlock>();

            void SeedPipe(GridBlock pipe)
            {
                if (pipe == null || WrenchBlacklist.IsBlocked(endpoint.gameObject, pipe.gameObject)
                    || !visitedPipes.Add(pipe)) return;
                queue.Enqueue(pipe);
                s_walkedPipes.Add(pipe);
            }

            CollectPlumbingPoints(endpoint, s_endpointPoints);
            foreach (var adjacent in UnifiedGridTopology.AdjacentBlocks(grid, endpoint))
                if (IsLiquidPipe(adjacent) && BlocksAreLiquidLinked(endpoint, adjacent, cs, s_endpointPoints))
                    SeedPipe(adjacent);
            foreach (var pipe in grid.AllBlocks)
            {
                if (pipe == null || !IsLiquidPipe(pipe)) continue;
                if (BlocksAreLiquidLinked(endpoint, pipe, cs, s_endpointPoints)) SeedPipe(pipe);
            }

            while (queue.Count > 0)
            {
                var pipeBlock = queue.Dequeue();

                foreach (var adjacent in UnifiedGridTopology.AdjacentBlocks(grid, pipeBlock))
                {
                    if (IsLiquidPipe(adjacent)
                        && !WrenchBlacklist.IsBlocked(pipeBlock.gameObject, adjacent.gameObject)
                        && visitedPipes.Add(adjacent)) { queue.Enqueue(adjacent); s_walkedPipes.Add(adjacent); }
                }
                foreach (var pipe in ProximityBlocks(grid, pipeBlock, cs, liquidOnly: true))
                {
                    if (!AreDetailPipesCardinalLinked(grid, pipeBlock, pipe)) continue;
                    if (!WrenchBlacklist.IsBlocked(pipeBlock.gameObject, pipe.gameObject)
                        && visitedPipes.Add(pipe)) { queue.Enqueue(pipe); s_walkedPipes.Add(pipe); }
                }

                foreach (var adjacent in UnifiedGridTopology.AdjacentBlocks(grid, pipeBlock))
                {
                    if (adjacent is GridLiquidTank tank && tank.Enabled && tank.mode != GridTankMode.Stockpile
                        && !WrenchBlacklist.IsBlocked(pipeBlock.gameObject, tank.gameObject))
                    {
                        bool typeOk = tank.liquidType == type || (!requireExistingType && tank.stored <= 0.001f);
                        if (typeOk && PipeReachesTank(pipeBlock, tank, cs) && yieldedTanks.Add(tank))
                            yield return tank;
                    }
                }
                foreach (var maybeTank in ProximityBlocks(grid, pipeBlock, cs, liquidOnly: false))
                {
                    if (maybeTank is not GridLiquidTank tank || !tank.Enabled || tank.mode == GridTankMode.Stockpile
                        || WrenchBlacklist.IsBlocked(pipeBlock.gameObject, tank.gameObject)) continue;
                    bool typeOk = tank.liquidType == type || (!requireExistingType && tank.stored <= 0.001f);
                    if (typeOk && PipeReachesTank(pipeBlock, tank, cs) && yieldedTanks.Add(tank))
                        yield return tank;
                }
                ProbeGridTankCorridor(pipeBlock, type, requireExistingType, yieldedTanks, corridorTanks);
                for (int i = 0; i < corridorTanks.Count; i++)
                    yield return corridorTanks[i];
            }

            // ── Brute-force 5-cell cardinal fallback for liquid tanks
            if (visitedPipes.Count > 0)
            {
                float smallStep = GridSize.Small.CellSize();
                foreach (var block in grid.AllBlocks)
                {
                    if (block is not GridLiquidTank tank || !tank.Enabled || tank.mode == GridTankMode.Stockpile) continue;
                    if (yieldedTanks.Contains(tank)) continue;
                    bool typeOk = tank.liquidType == type || (!requireExistingType && tank.stored <= 0.001f);
                    if (!typeOk) continue;
                    foreach (var pipe in visitedPipes)
                    {
                        if (PipeReachesTank(pipe, tank, smallStep))
                        {
                            if (yieldedTanks.Add(tank)) yield return tank;
                            break;
                        }
                    }
                }
            }
        }

        private static readonly Collider[] s_liquidProbe = new Collider[32];
        private static readonly List<GridBlock> s_proximityResult = new(32);

        /// <summary>
        /// 19.0.6 - every cell a multi-cell machine occupies, not just its anchor pivot, so a
        /// pipe run can be plumbed into ANY exterior face of a 3x3x5 engine. Reuses the
        /// entity's own footprint registry instead of re-deriving a shape.
        /// </summary>
        private static void CollectPlumbingPoints(GridBlock endpoint, List<Vector3> points)
        {
            points.Clear();
            if (endpoint == null) return;
            Vector3 pivot = endpoint.transform.position;
            points.Add(pivot);
            var grid = endpoint.Grid;
            if (grid == null) return;
            foreach (var cell in grid.OccupiedCells)
            {
                if (cell.Value != endpoint) continue;
                Vector3 cellWorld = grid.GridToWorld(cell.Key);
                if ((cellWorld - pivot).sqrMagnitude > 0.0001f) points.Add(cellWorld);
            }
            if (endpoint is VoxelEngine.Maritime.GridCustomEngine engine)
            {
                s_footprintOffsets.Clear();
                VoxelEngine.Maritime.GridEngineWorks.AppendFootprintOffsets(
                    engine.Scale, engine.transform.localRotation, s_footprintOffsets);
                Vector3Int anchorCell = engine.GridPos;
                for (int i = 0; i < s_footprintOffsets.Count; i++)
                {
                    Vector3 cellWorld = grid.GridToWorld(anchorCell + s_footprintOffsets[i]);
                    bool duplicate = false;
                    for (int j = 0; j < points.Count; j++)
                    {
                        if ((points[j] - cellWorld).sqrMagnitude <= 0.0001f) { duplicate = true; break; }
                    }
                    if (!duplicate) points.Add(cellWorld);
                }
            }
        }

        private static readonly List<Vector3Int> s_footprintOffsets = new(32);
        private static readonly List<Vector3> s_plumbingPoints = new(8);

        public static bool BlocksAreLiquidLinked(GridBlock endpoint, GridBlock pipe, float cs)
        {
            CollectPlumbingPoints(endpoint, s_plumbingPoints);
            return BlocksAreLiquidLinked(endpoint, pipe, cs, s_plumbingPoints);
        }

        /// <summary>
        /// True when these two blocks are really plumbed together. 21.3.1 replaced the old
        /// proximity radii (a liquid port within 2.5 cells, a machine body within 3 cells) with
        /// the one rule that describes a connection: an OPEN FLANGE of the pipe must sit on the
        /// socket and leave along its normal, or sit on one face of a grid cell and run straight
        /// into it. Those radii were why a pipe lying sideways against a tank wall - never mated
        /// to anything - still drawn liquid out of that tank.
        /// </summary>
        private static bool BlocksAreLiquidLinked(GridBlock endpoint, GridBlock pipe, float cs, List<Vector3> points)
        {
            if (endpoint == null || pipe == null) return false;

            var water = pipe.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (water != null)
            {
                // 21.4.1: two pipes are one run only when they are joined flange to flange.
                // A cell-centre proximity guess broke a real chain into islands - a 1 m
                // segment puts its far port exactly one cell from its own pivot, so no
                // segment ever "reached" the next one and nothing arrived at the engine.
                var endpointPipe = endpoint != null
                    ? endpoint.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true)
                    : null;
                if (endpointPipe != null)
                    return VoxelEngine.Fluids.PipeSnap.PipesMated(endpointPipe, water);

                // A flange seated flat on one of the target's own exterior faces, or plugged
                // into one of its own cells, or on an authored socket.
                if (VoxelEngine.Fluids.PipeSnap.FlangeMeetsBlockFace(water, points, cs)) return true;
                for (int i = 0; i < points.Count; i++)
                    if (VoxelEngine.Fluids.PipeSnap.IsPluggedIntoCell(water, points[i], cs)) return true;
                return PipeMatesPublishedPort(water, endpoint);
            }

            // A non-pipe member (a flare stack): it has to be its own cell against one of the
            // endpoint's cells. Nothing connects across open air.
            return BlocksTouch(endpoint, pipe);
        }

        /// <summary>True when any open flange of this pipe is plugged into a named port of the target.</summary>
        private static bool PipeMatesPublishedPort(VoxelEngine.Fluids.WaterPipe water, GridBlock target)
        {
            if (water == null || target == null) return false;
            Transform root = target.transform;
            Vector3 rootPos = root.position;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || child == root) continue;
                if (!NameHasPrefix(child.name, VoxelEngine.Maritime.MaritimePorts.LiquidPrefixes)) continue;
                Vector3 fallback = child.position - rootPos;
                Vector3 outward = VoxelEngine.Maritime.MaritimePorts.PortOutwardWorld(child,
                    fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.up);
                // An authored facing that came out inverted would make a correctly seated
                // pipe read as "not mated" and silently starve the machine it feeds.
                // Tanks retain their legacy position-based facing correction. Engine ports
                // are authored with MaritimePortFacing and must keep that published normal.
                if (target is not VoxelEngine.Maritime.GridCustomEngine
                    && fallback.sqrMagnitude > 1e-6f && Vector3.Dot(outward, fallback) < 0f)
                    outward = -outward;
                // 21.7.1 — the mouth the seat used, or the answer would differ from the snap.
                Vector3 mouth = VoxelEngine.Maritime.MaritimePorts.SocketMouth(target, child, outward);
                if (VoxelEngine.Fluids.PipeSnap.IsPluggedIntoSocket(water, mouth, outward)) return true;
            }
            return false;
        }

        private static bool NameHasPrefix(string name, string[] prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Length; i++)
                if (name.StartsWith(prefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>True when the two blocks occupy touching cells of the same grid.</summary>
        private static bool BlocksTouch(GridBlock a, GridBlock b)
        {
            if (a == null || b == null) return false;
            var grid = a.Grid;
            if (grid == null || b.Grid != grid) return false;
            float cs = grid.gridSize.CellSize();
            float step2 = cs * cs * 1.35f;

            foreach (var cellA in grid.OccupiedCells)
            {
                if (cellA.Value != a) continue;
                Vector3 wa = grid.GridToWorld(cellA.Key);
                foreach (var cellB in grid.OccupiedCells)
                {
                    if (cellB.Value != b) continue;
                    if ((grid.GridToWorld(cellB.Key) - wa).sqrMagnitude <= step2) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// True when this pipe is genuinely plumbed into the tank: either plugged onto one of
        /// the tank's published liquid ports, or plugged straight into one of its cell faces.
        /// </summary>
        private static bool PipeReachesTank(GridBlock pipeBlock, GridBlock tank, float cs)
        {
            if (pipeBlock == null || tank == null) return false;
            var water = pipeBlock.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            if (water == null) return false;
            if (PipeMatesPublishedPort(water, tank)) return true;

            var grid = tank.Grid;
            if (grid != null)
            {
                foreach (var cell in grid.OccupiedCells)
                {
                    if (cell.Value != tank) continue;
                    if (VoxelEngine.Fluids.PipeSnap.IsPluggedIntoCell(water, grid.GridToWorld(cell.Key), cs))
                        return true;
                }
                return false;
            }
            return VoxelEngine.Fluids.PipeSnap.IsPluggedIntoCell(water, tank.transform.position, cs);
        }

        /// <summary>
        /// 19.0.6 - the tanks an endpoint can actually reach through pipes. One resolver for
        /// both the transfer itself and every panel that lists what is plumbed in, so a
        /// reachable tank can never disagree with what the UI claims.
        /// </summary>
        public void CollectConnectedTanks(GridBlock endpoint, LiquidType type, List<GridLiquidTank> dst)
        {
            dst.Clear();
            if (endpoint == null || endpoint.Grid == null) return;
            var tanks = CachedTanks(endpoint, type, requireExistingType: false);
            for (int i = 0; i < tanks.Count; i++)
            {
                GridLiquidTank tank = tanks[i];
                if (tank == null) continue;
                // An empty tank carries no type, so it used to answer for every service at
                // once: one 0 L hull tank rendered as a fuel row AND a coolant row, which is
                // the phantom third tank in the supply bay. Only a tank that actually holds
                // this service is listed; an unassigned tank is the player's to fill.
                if (tank.liquidType != type) continue;
                // A multi-cell corridor scan can reach the same vessel through two of its
                // faces, so dedupe by instance before the panel ever sees the list.
                if (dst.Contains(tank)) continue;
                dst.Add(tank);
            }
        }

        private static IEnumerable<GridBlock> ProximityBlocks(GridEntity grid, GridBlock origin, float cs, bool liquidOnly)
        {
            s_proximityResult.Clear();
            if (grid == null || origin == null) yield break;
            float originCell = origin.EffectiveCellSize;
            bool isDetail = origin.IsPrecisionAttachment;
            // liquidOnly means this is a pipe↔pipe search. The search covers a
            // five-cell direct cardinal run; corners require an actual pipe block.
            float radius = liquidOnly
                ? (isDetail
                    ? Mathf.Max(GridSize.Large.CellSize() * 1.5f, 3.25f)
                    : Mathf.Max(originCell, GridSize.Small.CellSize()) * 2.0f)
                : (isDetail
                    ? Mathf.Max(GridSize.Large.CellSize() * 1.5f, 3.25f)
                    : Mathf.Max(originCell, GridSize.Small.CellSize()) * 2.0f);
#if UNITY_EDITOR
            VoxelEngine.Fluids.PipeFlowDriver.NoteProbe();
#endif
            int hitCount = Physics.OverlapSphereNonAlloc(origin.transform.position, radius, s_liquidProbe, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hitCount; i++)
            {
                var col = s_liquidProbe[i];
                if (col == null) continue;
                if (!col.TryGetComponent(out GridBlock block))
                    block = col.GetComponentInParent<GridBlock>();
                if (block == null || block == origin || block.Grid != grid) continue;
                if (liquidOnly && !IsLiquidPipe(block)) continue;
                if (s_proximityResult.Contains(block)) continue;
                s_proximityResult.Add(block);
            }
            for (int i = 0; i < s_proximityResult.Count; i++)
                yield return s_proximityResult[i];
        }

        private static readonly Collider[] s_gridTankRowProbe = new Collider[32];

        private static void ProbeGridTankCorridor(GridBlock pipeBlock, LiquidType type,
            bool requireExistingType, HashSet<GridLiquidTank> yieldedTanks, List<GridLiquidTank> newlyLinked)
        {
            newlyLinked?.Clear();
            if (pipeBlock == null) return;
            float detail = GridSize.Small.CellSize();
            const int maxCells = 5;
            Transform frame = pipeBlock.Grid != null ? pipeBlock.Grid.transform : null;
            PipeAdjacency.ProbeCardinal(pipeBlock.transform.position, frame, detail, maxCells,
                s_gridTankRowProbe, col =>
                {
                    var tank = col.GetComponent<GridLiquidTank>();
                    if (tank == null) tank = col.GetComponentInParent<GridLiquidTank>();
                    if (tank != null && tank.Enabled && tank.mode != GridTankMode.Stockpile && !yieldedTanks.Contains(tank))
                    {
                        bool typeOk = tank.liquidType == type || (!requireExistingType && tank.stored <= 0.001f);
                        bool portAligned = PipeReachesTank(pipeBlock, tank, detail);
                        if (typeOk && portAligned && yieldedTanks.Add(tank)) newlyLinked?.Add(tank);
                    }
                    return false;
                }, radiusScale: 2.2f);
        }

        private static bool AreDetailPipesCardinalLinked(GridEntity grid, GridBlock a, GridBlock b)
        {
            if (grid == null || a == null || b == null) return false;
            float detail = GridSize.Small.CellSize();
            Vector3 localDelta = grid.transform.InverseTransformVector(b.transform.position - a.transform.position);
            return PipeAdjacency.IsCoplanarPipeLinkDelta(localDelta, detail, 5f, detail * 0.18f);
        }

        /// <summary>
        /// 21.3.1: this used to accept any named tank port within FIVE cells along a cardinal
        /// line, which is how a pipe parked far from a tank still counted as plumbed to it. It
        /// now accepts only a flange genuinely plugged onto the port, so the corridor shortcut
        /// is gone and every connection is a physical one.
        /// </summary>
        private static bool IsTankPortWithinDetailLink(GridEntity grid, GridBlock pipe, GridBlock tank,
            string[] portPrefixes, float detailStep)
            => PipeReachesTank(pipe, tank, detailStep > 0.0001f ? detailStep : GridSize.Small.CellSize());

        /// <summary>
        /// Is this block a liquid pipe? Answered from the registry a pipe fills on enable,
        /// and from ONE cached resolve otherwise - never from a fresh child scan inside a
        /// walk. A block that is not a pipe remembers that too, until the plumbing changes.
        /// </summary>
        private static bool IsLiquidPipe(GridBlock block)
        {
            if (block == null) return false;
            // A stored null is a real answer - "not a pipe" - and it stays answered until
            // SetDirty. Re-resolving it would repeat the child scan this cache exists to avoid.
            if (s_pipeOfBlock.TryGetValue(block, out VoxelEngine.Fluids.WaterPipe cached))
                return cached != null;

            if (block.TryGetComponent(out VoxelEngine.Fluids.WaterPipe own))
            {
                s_pipeOfBlock[block] = own;
                return true;
            }
            var found = block.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true);
            s_pipeOfBlock[block] = found;
            return found != null;
        }

        /// <summary>True when a flare stack reachable from this endpoint can destroy liquid right now.</summary>
        public bool HasFlareFor(GridBlock endpoint, LiquidType type)
        {
            if (endpoint == null || endpoint.Grid == null || !type.IsCombustible()) return false;
            foreach (var flare in ConnectedFlares(endpoint))
                if (flare != null && flare.Enabled && flare.AcceptsLiquid(type)) return true;
            return false;
        }

        public float DumpLiquid(GridBlock endpoint, LiquidType type, float litres) => DumpToFlares(endpoint, type, litres);

        private float DumpToFlares(GridBlock endpoint, LiquidType type, float litres)
        {
            if (litres <= 0.0001f || !type.IsCombustible()) return 0f;
            float dumped = 0f;
            foreach (var flare in ConnectedFlares(endpoint))
            {
                if (dumped >= litres) break;
                if (flare != null && flare.Enabled)
                    dumped += flare.AcceptLiquid(type, litres - dumped);
            }
            return dumped;
        }

        public IEnumerable<VoxelEngine.Gas.GridFlareStack> ConnectedFlares(GridBlock endpoint)
        {
            var grid = endpoint != null ? endpoint.Grid : null;
            if (grid == null) yield break;

            float cs = grid.gridSize.CellSize();
            foreach (var block in grid.AllBlocks)
            {
                if (block is VoxelEngine.Gas.GridFlareStack flare && flare.Enabled)
                {
                    if (BlocksAreLiquidLinked(endpoint, flare, cs))
                        yield return flare;
                }
            }
        }
    }
}
