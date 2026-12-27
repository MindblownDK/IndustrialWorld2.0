// Assets/Scripts/VoxelEngine/Fluids/PipeTelemetry.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║        THE ONE PIPE INSTRUMENT AUTHORITY (21.4.0)                ║
// ║                                                                  ║
// ║  A gauge is only worth fitting if its numbers are real, so every  ║
// ║  value here is either measured or derived from state the game     ║
// ║  already owns. Nothing is randomised, nothing is eased, and       ║
// ║  nothing is invented to look busy.                                ║
// ║                                                                  ║
// ║   FLOW      litres actually moving on the run, measured as the    ║
// ║             change in the connected storage between two slow      ║
// ║             ticks over the time between them. A still line reads  ║
// ║             still, because a still line moves nothing.            ║
// ║                                                                  ║
// ║   PRESSURE  liquid: hydrostatic head of the connected tanks        ║
// ║             (rho * g * h, with rho from LiquidType's own density   ║
// ║             table) plus the velocity head of a powered pump.      ║
// ║             gas: storage fill referred to the line's own rated     ║
// ║             pressure (GasPipe.maxPressure).                       ║
// ║                                                                  ║
// ║  Both readings only ever move when the storage or the pump state   ║
// ║  actually moves, which is what makes them trustworthy.            ║
// ╚══════════════════════════════════════════════════════════════════╝

using UnityEngine;
using VoxelEngine.Gas;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Maritime;
using VoxelEngine.Rendering;

namespace VoxelEngine.Fluids
{
    /// <summary>One honest instrument sample for a liquid or gas run.</summary>
    public struct PipeSample
    {
        public float FlowLps;
        public float RatedLps;
        public float RatedBar;
        public float PressureBar;
        public bool HasCargo;
        public InstrumentState State;
        public LiquidType? Liquid;
        public GasType? Gas;

        /// <summary>Open flange either mated or plugged into a real socket.</summary>
        public bool Plumbed;
    }

    public static class PipeTelemetry
    {
        /// <summary>One standard bulk gas tank. Grid gas storage is referred to this.</summary>
        private const float StandardGasTankUnits = 1000f;

        private const float Gravity = 9.80665f;

        /// <summary>No reading below this counts as flow - a gauge must not twitch on noise.</summary>
        private const float FlowDeadbandLps = 0.35f;

        private static readonly System.Collections.Generic.List<GridLiquidTank> s_tanks =
            new System.Collections.Generic.List<GridLiquidTank>(8);

        /// <summary>
        /// One snapshot of one run, reused by every gauge standing on it for the whole slow
        /// tick. A tank walk is the expensive part of a truthful reading - the heads, the
        /// litres and the source test all fall out of the same walk - so a run of twelve
        /// gauges on one tank used to do twelve walks and now does one.
        /// </summary>
        private sealed class Run
        {
            public FluidNetwork Net;
            public GridBlock Block;
            public LiquidType Type;
            public bool Built;
            public bool HasSource;
            public float Litres;
            public float PumpQ;
            public float PumpRho;
            public readonly float[] SurfaceY = new float[16];
            public readonly float[] SurfaceRho = new float[16];
            public int Surfaces;
        }

        private static readonly System.Collections.Generic.List<Run> s_runs =
            new System.Collections.Generic.List<Run>(8);
        private static int s_liveRuns;

        private struct ServiceHit
        {
            public GridBlock Block;
            public LiquidType Liquid;
            public GasType Gas;
            public float Litres;
            public bool Found;
            /// <summary>Gas answers and liquid answers live in one list but never mix.</summary>
            public bool GasSlot;
        }

        private static readonly System.Collections.Generic.List<ServiceHit> s_serviceHits =
            new System.Collections.Generic.List<ServiceHit>(8);
        private static int s_liveHits;

        /// <summary>
        /// Opens one slow tick. Every cached run is stale until something asks for it again,
        /// so a tank that has just been drained is never read from last tick's snapshot.
        /// Called by Fluids/PipeFlowDriver before it refreshes cargo or samples a gauge.
        /// </summary>
        public static void BeginTick()
        {
            s_liveRuns = 0;
            s_liveHits = 0;
        }

        private static Run AcquireRun(WaterPipe pipe, LiquidType type)
        {
            FluidNetwork net = pipe.network;
            GridBlock block = pipe.GetGridBlock();
            for (int i = 0; i < s_liveRuns; i++)
            {
                Run live = s_runs[i];
                if (live.Type != type) continue;
                if (!ReferenceEquals(live.Net, net) || !ReferenceEquals(live.Block, block)) continue;
                return live;
            }

            Run run;
            if (s_liveRuns < s_runs.Count) run = s_runs[s_liveRuns];
            else { run = new Run(); s_runs.Add(run); }
            s_liveRuns++;

            run.Net = net;
            run.Block = block;
            run.Type = type;
            run.Built = false;
            BuildRun(run);
            return run;
        }

        private static void BuildRun(Run run)
        {
            run.Built = true;
            run.HasSource = false;
            run.Litres = 0f;
            run.PumpQ = 0f;
            run.PumpRho = 0f;
            run.Surfaces = 0;

            if (run.Net != null && run.Net.nodes != null)
            {
                for (int i = 0; i < run.Net.nodes.Count; i++)
                {
                    var node = run.Net.nodes[i];
                    if (node is WaterTank tank)
                    {
                        run.Litres += tank.water;
                        if (tank.water <= 0.001f || tank.liquidType != run.Type) continue;
                        run.HasSource = true;
                        Push(run, SurfaceY(tank.transform, tank.Fill01), Rho(tank.liquidType));
                    }
                    else if (node is WaterPump pump && pump.IsPowered)
                    {
                        run.HasSource = true;
                        run.PumpQ += pump.outputLps;
                        run.PumpRho += pump.outputLps * Rho(pump.liquidType);
                    }
                }
            }

            if (run.Block == null) return;
            var gridNetwork = GridLiquidNetwork.Instance;
            if (gridNetwork == null) return;

            // The litres come from the one reachability resolver, once.
            run.Litres += gridNetwork.AvailableLiquidFor(run.Block, run.Type);
            s_tanks.Clear();
            gridNetwork.CollectConnectedTanks(run.Block, run.Type, s_tanks);
            for (int i = 0; i < s_tanks.Count; i++)
            {
                GridLiquidTank tank = s_tanks[i];
                if (tank == null || tank.stored <= 0.001f) continue;
                float height = Mathf.Max(0.25f, tank.EffectiveCellSize);
                float surface = tank.transform.position.y + (tank.Fill01 - 0.5f) * height;
                run.HasSource = true;
                Push(run, surface, Rho(tank.liquidType));
            }
            s_tanks.Clear();
        }

        private static void Push(Run run, float surfaceY, float rho)
        {
            if (run.Surfaces >= run.SurfaceY.Length) return;
            run.SurfaceY[run.Surfaces] = surfaceY;
            run.SurfaceRho[run.Surfaces] = rho;
            run.Surfaces++;
        }

        private static float Rho(LiquidType type) => 1000f * Mathf.Max(0.5f, type.DensityKgPerL());

        /// <summary>
        /// What a grid endpoint could draw of any service, answered once per endpoint per
        /// slow tick. The cargo scan used to ask for seven liquid types in turn and pay for a
        /// hull walk each time; one memo turns that into one sweep and six lookups.
        /// </summary>
        public static bool TryReadGridService(GridBlock block, out LiquidType type, out float litres)
        {
            type = LiquidType.Water;
            litres = 0f;
            if (block == null) return false;

            for (int i = 0; i < s_liveHits; i++)
            {
                ServiceHit live = s_serviceHits[i];
                if (live.GasSlot || !ReferenceEquals(live.Block, block)) continue;
                type = live.Liquid;
                litres = live.Litres;
                return live.Found;
            }

            var gridNetwork = GridLiquidNetwork.Instance;
            bool found = false;
            if (gridNetwork != null)
            {
                for (int t = 0; t < LiquidServices.Length; t++)
                {
                    float available = gridNetwork.AvailableLiquidFor(block, LiquidServices[t]);
                    if (available <= 0.01f) continue;
                    type = LiquidServices[t];
                    litres = available;
                    found = true;
                    break;
                }
            }

            StoreHit(block, type, GasType.Steam, litres, found, false);
            return found;
        }

        /// <summary>The gas twin: one sweep of the four services per endpoint per tick.</summary>
        public static bool TryReadGridGas(GridBlock block, out GasType type, out float stored)
        {
            type = GasType.Steam;
            stored = 0f;
            if (block == null) return false;

            for (int i = 0; i < s_liveHits; i++)
            {
                ServiceHit live = s_serviceHits[i];
                if (!live.GasSlot || !ReferenceEquals(live.Block, block)) continue;
                type = live.Gas;
                stored = live.Litres;
                return live.Found;
            }

            var gridNetwork = GridGasNetwork.Instance;
            bool found = false;
            if (gridNetwork != null)
            {
                for (int t = 0; t < GasServices.Length; t++)
                {
                    float available = gridNetwork.AvailableGasFor(block, GasServices[t]);
                    if (available <= 0.01f) continue;
                    type = GasServices[t];
                    stored = available;
                    found = true;
                    break;
                }
            }

            StoreHit(block, LiquidType.Water, type, stored, found, true);
            return found;
        }

        /// <summary>The seven liquids a hull tank can hold, tried in order by the cargo scan.</summary>
        private static readonly LiquidType[] LiquidServices =
        {
            LiquidType.Water,
            LiquidType.Diesel,
            LiquidType.CrudeOil,
            LiquidType.MarineGasOil,
            LiquidType.MarineEngineCoolant,
            LiquidType.HeavyFuelOil,
            LiquidType.RefinedOil
        };

        private static readonly GasType[] GasServices =
        {
            GasType.Steam,
            GasType.Hydrogen,
            GasType.Oxygen,
            GasType.ExhaustGas
        };

        // ── Liquid ──────────────────────────────────────────────────────────

        public static PipeSample Sample(WaterPipe pipe)
        {
            var sample = new PipeSample();
            if (pipe == null) return sample;

            sample.Liquid = pipe.carriedFluid;
            sample.HasCargo = pipe.carriedFluid.HasValue;
            sample.RatedLps = RatedLps(pipe);

            // One walk of the run per slow tick, shared by every gauge standing on it.
            Run run = sample.HasCargo ? AcquireRun(pipe, pipe.carriedFluid.Value) : null;
            sample.Plumbed = run != null && run.HasSource;

            float litres = run != null ? run.Litres : 0f;
            sample.FlowLps = MeasureFlow(litres, ref pipe.meterVolume, ref pipe.meterStamp);
            if (!sample.HasCargo || !pipe.flowing) sample.FlowLps = 0f;
            if (sample.FlowLps < FlowDeadbandLps) sample.FlowLps = 0f;

            sample.PressureBar = PressureBar(pipe, run);
            sample.State = ResolveLiquidState(pipe, in sample);
            return sample;
        }

        private static InstrumentState ResolveLiquidState(WaterPipe pipe, in PipeSample sample)
        {
            if (PipeRupture.IsLeaking(pipe)) return InstrumentState.Ruptured;
            if (!sample.HasCargo) return InstrumentState.Empty;
            if (sample.FlowLps > 0f) return InstrumentState.Flowing;
            if (sample.PressureBar >= 0.08f) return InstrumentState.Pressurized;
            return InstrumentState.Static;
        }

        private static float RatedLps(WaterPipe pipe)
            => pipe.network != null && pipe.network.bottleneckLps > 0f
                ? pipe.network.bottleneckLps
                : pipe.maxFlowLps;

        /// <summary>
        /// Hydrostatic head of every tank on the run, plus the velocity head of a powered
        /// pump. Read off the shared run snapshot, so this is a short float loop per gauge and
        /// never a network walk. A tank is a box the size of its own transform, so its surface
        /// height is its fill fraction across that height - real geometry, real density table.
        /// </summary>
        private static float PressureBar(WaterPipe pipe, Run run)
        {
            if (run == null || run.Surfaces == 0 && run.PumpQ <= 0f) return 0f;
            float gaugeY = pipe.transform.position.y;
            float bar = 0f;
            for (int i = 0; i < run.Surfaces; i++)
                bar += HeadBar(run.SurfaceRho[i], run.SurfaceY[i], gaugeY);
            bar += PumpBar(run.PumpQ, run.PumpRho, pipe.family);
            return bar;
        }

        /// <summary>World Y of the liquid surface inside a tank, from its own scale and fill.</summary>
        private static float SurfaceY(Transform tank, float fill01)
        {
            float height = Mathf.Clamp(Mathf.Abs(tank.lossyScale.y), 0.3f, 8f);
            return tank.position.y + (fill01 - 0.5f) * height;
        }

        private static float HeadBar(float rho, float surfaceY, float gaugeY)
        {
            float head = surfaceY - gaugeY;
            if (head <= 0f) return 0f;
            return rho * Gravity * head / 100000f;
        }

        /// <summary>
        /// Delivery head of a powered pump: its own rated output through the pipe's own bore,
        /// v = Q / A, converted to pressure. Small, but it is the real thing that moves.
        /// </summary>
        private static float PumpBar(float outputLps, float weightedRho, PipeFamily family)
        {
            if (outputLps <= 0f) return 0f;
            float radius = LiquidPipeMeshBuilder.BarrelRadiusFor(family);
            float area = Mathf.PI * radius * radius;
            if (area <= 1e-6f) return 0f;
            float velocity = (outputLps / 1000f) / area;
            float rho = weightedRho / outputLps;
            return rho * (velocity * velocity) * 0.5f / 100000f;
        }

        // ── Gas ─────────────────────────────────────────────────────────────

        public static PipeSample Sample(GasPipe pipe)
        {
            var sample = new PipeSample();
            if (pipe == null) return sample;

            sample.Gas = pipe.carriedGas;
            sample.HasCargo = pipe.carriedGas.HasValue;
            sample.RatedLps = pipe.maxPressure;
            sample.RatedBar = pipe.maxPressure;
            sample.Plumbed = pipe.HasMatedPort() || HasGasSource(pipe);

            float stored, capacity;
            MeasureGas(pipe, out stored, out capacity);

            sample.FlowLps = MeasureFlow(stored, ref pipe.meterVolume, ref pipe.meterStamp);
            if (!sample.HasCargo || !pipe.flowing) sample.FlowLps = 0f;
            if (sample.FlowLps < FlowDeadbandLps) sample.FlowLps = 0f;

            // Fill referred to the line's own rated pressure. A standard bulk tank is the
            // reference unit, so a full 1000-unit tank reads at the pipe's rating.
            float fill01 = capacity > 1f
                ? Mathf.Clamp01(stored / capacity)
                : Mathf.Clamp01(stored / StandardGasTankUnits);
            sample.PressureBar = fill01 * Mathf.Max(0.1f, pipe.maxPressure);

            sample.State = PipeRupture.IsLeaking(pipe) ? InstrumentState.Ruptured
                : !sample.HasCargo ? InstrumentState.Empty
                : sample.FlowLps > 0f ? InstrumentState.Flowing
                : sample.PressureBar >= 0.5f ? InstrumentState.Pressurized
                : InstrumentState.Static;
            return sample;
        }

        private static bool HasGasSource(GasPipe pipe)
        {
            var network = GasNetwork.Instance;
            if (network == null) return false;
            for (int i = 0; i < GasServices.Length; i++)
            {
                GasTank tank = network.FindTankNear(pipe.transform.position, GasServices[i], false, 4f);
                if (tank == null || tank.storedAmount <= 0.001f) continue;
                if (pipe.IsPlumbedTo(tank)) return true;
            }
            return false;
        }

        /// <summary>Stored units and capacity this run is actually plugged into.</summary>
        private static void MeasureGas(GasPipe pipe, out float stored, out float capacity)
        {
            stored = 0f;
            capacity = 0f;

            var network = GasNetwork.Instance;
            if (network != null)
            {
                for (int i = 0; i < GasServices.Length; i++)
                {
                    GasTank tank = network.FindTankNear(pipe.transform.position, GasServices[i], false, 4f);
                    if (tank == null || !pipe.IsPlumbedTo(tank)) continue;
                    stored += tank.storedAmount;
                    capacity += tank.capacity;
                }
            }

            GridBlock block = pipe.GetGridBlock();
            if (block == null || !pipe.carriedGas.HasValue) return;
            var gridNetwork = GridGasNetwork.Instance;
            if (gridNetwork == null) return;
            stored += MemoGas(block, pipe.carriedGas.Value);
        }

        /// <summary>Stored units at one endpoint, asked once per slow tick.</summary>
        private static float MemoGas(GridBlock block, GasType type)
        {
            for (int i = 0; i < s_liveHits; i++)
            {
                ServiceHit hit = s_serviceHits[i];
                if (!hit.GasSlot || !ReferenceEquals(hit.Block, block) || hit.Gas != type) continue;
                return hit.Litres;
            }

            var gridNetwork = GridGasNetwork.Instance;
            float stored = gridNetwork != null ? gridNetwork.AvailableGasFor(block, type) : 0f;
            StoreHit(block, LiquidType.Water, type, stored, stored > 0.01f, true);
            return stored;
        }

        private static void StoreHit(GridBlock block, LiquidType liquid, GasType gas,
            float litres, bool found, bool gasSlot)
        {
            ServiceHit hit = s_liveHits < s_serviceHits.Count ? s_serviceHits[s_liveHits] : new ServiceHit();
            if (s_liveHits >= s_serviceHits.Count) s_serviceHits.Add(hit);
            hit.Block = block;
            hit.Liquid = liquid;
            hit.Gas = gas;
            hit.Litres = litres;
            hit.Found = found;
            hit.GasSlot = gasSlot;
            s_serviceHits[s_liveHits] = hit;
            s_liveHits++;
        }

        // ── Shared ──────────────────────────────────────────────────────────

        /// <summary>
        /// Rate in litres per second from the change in storage since the previous slow tick.
        /// Rises and falls are both movement, so a run being filled reads like a run being
        /// drawn from - which is exactly what the pipe is doing either way.
        /// </summary>
        private static float MeasureFlow(float volume, ref float previousVolume, ref float previousStamp)
        {
            float now = Time.unscaledTime;
            float dt = now - previousStamp;
            float rate = 0f;
            if (previousStamp > 0f && dt > 0.05f)
                rate = Mathf.Abs(volume - previousVolume) / dt;

            previousVolume = volume;
            previousStamp = now;
            return rate;
        }

        /// <summary>Human state word for the inspection card.</summary>
        public static string StateLabel(InstrumentState state)
        {
            switch (state)
            {
                case InstrumentState.Empty: return "EMPTY";
                case InstrumentState.Static: return "STATIC";
                case InstrumentState.Pressurized: return "PRESSURIZED";
                case InstrumentState.Flowing: return "FLOWING";
                case InstrumentState.Ruptured: return "RUPTURED";
                case InstrumentState.Live: return "LIVE";
                case InstrumentState.Idle: return "IDLE";
                case InstrumentState.NoSource: return "NO SOURCE";
                case InstrumentState.Overload: return "OVERLOAD";
                default: return "UNKNOWN";
            }
        }

        /// <summary>Service name for the card, from what the run is actually carrying.</summary>
        public static string ServiceName(in PipeSample sample)
        {
            if (sample.Liquid.HasValue) return sample.Liquid.Value.DisplayName();
            if (sample.Gas.HasValue) return GasName(sample.Gas.Value);
            return "NO CARGO";
        }

        private static string GasName(GasType gas)
        {
            switch (gas)
            {
                case GasType.Steam: return "Steam";
                case GasType.Hydrogen: return "Hydrogen";
                case GasType.Oxygen: return "Oxygen";
                case GasType.ExhaustGas: return "Exhaust Gas";
                default: return "No Gas";
            }
        }
    }
}
