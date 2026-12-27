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
            sample.Plumbed = pipe.HasMatedPort() || HasWorldSource(pipe);

            float litres = StoredLitres(pipe);
            sample.FlowLps = MeasureFlow(litres, ref pipe.meterVolume, ref pipe.meterStamp);
            if (!sample.HasCargo || !pipe.flowing) sample.FlowLps = 0f;
            if (sample.FlowLps < FlowDeadbandLps) sample.FlowLps = 0f;

            sample.PressureBar = PressureBar(pipe);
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

        private static bool HasWorldSource(WaterPipe pipe)
        {
            if (pipe.network == null || pipe.network.nodes == null) return false;
            for (int i = 0; i < pipe.network.nodes.Count; i++)
            {
                var node = pipe.network.nodes[i];
                if (node is WaterTank tank && !tank.IsEmpty) return true;
                if (node is WaterPump pump && pump.IsPowered) return true;
            }
            return false;
        }

        /// <summary>Litres on the whole run: world tanks plus whatever the grid accepts.</summary>
        private static float StoredLitres(WaterPipe pipe)
        {
            float litres = 0f;
            if (pipe.network != null && pipe.network.nodes != null)
            {
                for (int i = 0; i < pipe.network.nodes.Count; i++)
                {
                    if (pipe.network.nodes[i] is WaterTank tank) litres += tank.water;
                }
            }

            var gridNetwork = GridLiquidNetwork.Instance;
            GridBlock block = pipe.GetGridBlock();
            if (gridNetwork != null && block != null && pipe.carriedFluid.HasValue)
                litres += gridNetwork.AvailableLiquidFor(block, pipe.carriedFluid.Value);
            return litres;
        }

        /// <summary>
        /// Hydrostatic head of every connected tank, plus the velocity head of a powered
        /// pump. A tank is a box the size of its own transform, so its surface height is
        /// its fill fraction across that height - real geometry, real density table.
        /// </summary>
        private static float PressureBar(WaterPipe pipe)
        {
            float gaugeY = pipe.transform.position.y;
            float bar = 0f;

            if (pipe.network != null && pipe.network.nodes != null)
            {
                for (int i = 0; i < pipe.network.nodes.Count; i++)
                {
                    var node = pipe.network.nodes[i];
                    if (node is WaterTank tank)
                    {
                        if (tank.water <= 0.001f) continue;
                        if (pipe.carriedFluid.HasValue && tank.liquidType != pipe.carriedFluid.Value) continue;
                        bar += HeadBar(tank.liquidType, SurfaceY(tank.transform, tank.Fill01), gaugeY);
                    }
                    else if (node is WaterPump pump && pump.IsPowered)
                    {
                        bar += PumpBar(pump.liquidType, pump.outputLps, pipe.family);
                    }
                }
            }

            // Grid tanks: same head model, using the tank block's own cell and fill.
            var gridNetwork = GridLiquidNetwork.Instance;
            GridBlock block = pipe.GetGridBlock();
            if (gridNetwork != null && block != null && pipe.carriedFluid.HasValue)
            {
                s_tanks.Clear();
                gridNetwork.CollectConnectedTanks(block, pipe.carriedFluid.Value, s_tanks);
                for (int i = 0; i < s_tanks.Count; i++)
                {
                    GridLiquidTank tank = s_tanks[i];
                    if (tank == null) continue;
                    float height = Mathf.Max(0.25f, tank.EffectiveCellSize);
                    float surface = tank.transform.position.y + (tank.Fill01 - 0.5f) * height;
                    bar += HeadBar(tank.liquidType, surface, gaugeY);
                }
                s_tanks.Clear();
            }

            return bar;
        }

        /// <summary>World Y of the liquid surface inside a tank, from its own scale and fill.</summary>
        private static float SurfaceY(Transform tank, float fill01)
        {
            float height = Mathf.Clamp(Mathf.Abs(tank.lossyScale.y), 0.3f, 8f);
            return tank.position.y + (fill01 - 0.5f) * height;
        }

        private static float HeadBar(LiquidType type, float surfaceY, float gaugeY)
        {
            float head = surfaceY - gaugeY;
            if (head <= 0f) return 0f;
            float rho = 1000f * Mathf.Max(0.5f, type.DensityKgPerL());
            return rho * Gravity * head / 100000f;
        }

        /// <summary>
        /// Delivery head of a powered pump: its own rated output through the pipe's own bore,
        /// v = Q / A, converted to pressure. Small, but it is the real thing that moves.
        /// </summary>
        private static float PumpBar(LiquidType type, float outputLps, PipeFamily family)
        {
            if (outputLps <= 0f) return 0f;
            float radius = LiquidPipeMeshBuilder.BarrelRadiusFor(family);
            float area = Mathf.PI * radius * radius;
            if (area <= 1e-6f) return 0f;
            float velocity = (outputLps / 1000f) / area;
            float rho = 1000f * Mathf.Max(0.5f, type.DensityKgPerL());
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

            var gridNetwork = GridGasNetwork.Instance;
            GridBlock block = pipe.GetGridBlock();
            if (gridNetwork != null && block != null && pipe.carriedGas.HasValue)
                stored += gridNetwork.AvailableGasFor(block, pipe.carriedGas.Value);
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
