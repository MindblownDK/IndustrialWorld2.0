// Assets/Scripts/VoxelEngine/Power/EnergyTelemetry.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║        THE ONE ENERGY INSTRUMENT AUTHORITY (21.4.0)              ║
// ║                                                                  ║
// ║  A wattmeter has to read the line it is fitted to, so both of its ║
// ║  numbers come out of state the power system already owns:         ║
// ║                                                                  ║
// ║   WATTAGE  the larger of the network's own produced and consumed   ║
// ║            watts for this tick - the energy actually moving on     ║
// ║            the bus this conduit belongs to.                        ║
// ║                                                                  ║
// ║   VOLTAGE  the tier's nominal bus voltage (ElectricalPipeDefinition ║
// ║            .nominalVolts, with a built-in fallback per tier name)   ║
// ║            less a 12% droop across the conduit's own rating, which  ║
// ║            is conductor loss expressed as volts instead of as a     ║
// ║            magic number. No source, no volts.                       ║
// ║                                                                  ║
// ║  Nothing here is randomised, sampled from Time, or eased - the      ║
// ║  needle does the easing, this reports the truth.                    ║
// ╚══════════════════════════════════════════════════════════════════╝

using UnityEngine;
using VoxelEngine.Rendering;

namespace VoxelEngine.Power
{
    /// <summary>One honest instrument sample for an energy conduit.</summary>
    public struct EnergySample
    {
        public float Volts;
        public float Watts;
        public float RatingWatts;
        public float LoadPercent;
        public InstrumentState State;
    }

    public static class EnergyTelemetry
    {
        /// <summary>Droop across the conduit's own rating, as a fraction of nominal volts.</summary>
        private const float LoadDroop = 0.12f;

        /// <summary>Below this the bus is carrying nothing worth showing.</summary>
        private const float IdleWatts = 1f;

        public static EnergySample Sample(PowerCable cable)
        {
            var sample = new EnergySample();
            if (cable == null)
            {
                sample.State = InstrumentState.NoSource;
                return sample;
            }

            ElectricalPipeDefinition definition = cable.wire;
            sample.RatingWatts = definition != null ? Mathf.Max(1f, definition.capacityWatts) : 10000f;

            PowerNetwork network = cable.network;
            float produced = network != null ? network.producedThisTick : 0f;
            float consumed = network != null ? network.consumedThisTick : 0f;
            // Either direction is the bus moving energy: a bank charging draws more than the
            // load, a loaded bus serves more than it generates in the same tick.
            sample.Watts = Mathf.Max(produced, consumed);

            if (network == null || (produced <= 0.01f && consumed <= 0.01f))
            {
                sample.Volts = 0f;
                sample.LoadPercent = 0f;
                sample.State = InstrumentState.NoSource;
                return sample;
            }

            float load01 = Mathf.Clamp01(sample.Watts / sample.RatingWatts);
            sample.LoadPercent = load01 * 100f;
            sample.Volts = NominalVolts(definition) * (1f - LoadDroop * load01);

            sample.State = sample.Watts > sample.RatingWatts ? InstrumentState.Overload
                : sample.Watts < IdleWatts ? InstrumentState.Idle
                : InstrumentState.Live;
            return sample;
        }

        /// <summary>
        /// Nominal bus voltage for a tier. The definition's own field wins; the tier name is
        /// the fallback, so an asset authored before this field existed still reads sensibly.
        /// </summary>
        public static float NominalVolts(ElectricalPipeDefinition definition)
        {
            if (definition != null && definition.nominalVolts > 0f) return definition.nominalVolts;

            string tier = EnergyPipeMeshBuilder.NormalizeTier(definition != null ? definition.displayName : null);
            switch (tier)
            {
                case "superconductor": return 6600f;
                case "gold": return 1100f;
                case "iron": return 690f;
                default: return 400f;   // copper LV bus
            }
        }

        /// <summary>Status pip colour for a state.</summary>
        public static MeterLamp LampFor(InstrumentState state)
            => state == InstrumentState.Overload ? MeterLamp.Amber
                : state == InstrumentState.Live ? MeterLamp.Emerald
                : MeterLamp.Slate;

        /// <summary>Human state word for the inspection card.</summary>
        public static string StateLabel(InstrumentState state)
        {
            switch (state)
            {
                case InstrumentState.Live: return "LIVE";
                case InstrumentState.Idle: return "IDLE";
                case InstrumentState.NoSource: return "NO SOURCE";
                case InstrumentState.Overload: return "OVERLOAD";
                default: return "IDLE";
            }
        }
    }
}
