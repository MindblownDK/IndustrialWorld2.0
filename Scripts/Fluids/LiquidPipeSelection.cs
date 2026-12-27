// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeSelection.cs
//
// Global selection state for the universal liquid/gas pipe: which shape variant is
// held and how long a straight run is stretched. This is the twin of
// Power/EnergyPipeSelection, deliberately identical in shape so BuildSystem and
// GridBuilder can read either one the same way.

using System.Collections.Generic;
using UnityEngine;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    /// <summary>
    /// Remembers the player's active pipe shape and straight length across tool and
    /// inventory switches. Purely player-facing state: no topology lives here, so the
    /// grid and world networks stay the only fluid authorities.
    /// </summary>
    public static class LiquidPipeSelection
    {
        // Which family a placed prefab belongs to, resolved once per prefab. Null means
        // "asked already, not a pipe". Keyed on the prefab reference itself, never on an
        // id: Object.GetInstanceID is obsolete in this Unity (and a recycled id could hand
        // a different prefab a stale answer). Same idiom as SurfaceSampler and the
        // ChunkScatter prefab caches. Cleared with the rest of the statics.
        private static readonly Dictionary<GameObject, PipeFamily?> s_prefabFamily =
            new Dictionary<GameObject, PipeFamily?>(8);

        public static LiquidPipeVariant Variant { get; set; } = LiquidPipeVariant.Straight;

        public static int StraightLength { get; set; } = LiquidPipeDefinition.MinStraightSteps;

        /// <summary>Which service the held pipe carries. Liquid and gas share one pipe;
        /// the family is what keeps their ports strict.</summary>
        public static PipeFamily Family { get; set; } = PipeFamily.Liquid;

        public static void AdjustLength(int delta)
        {
            StraightLength = Mathf.Clamp(StraightLength + delta,
                LiquidPipeDefinition.MinStraightSteps, LiquidPipeDefinition.MaxStraightSteps);
        }

        /// <summary>Straight-run length in metres for the current step count.</summary>
        public static float StraightLengthMetres => LiquidPipeDefinition.StraightLengthFor(StraightLength);

        public static bool IsStraight => Variant == LiquidPipeVariant.Straight;

        /// <summary>
        /// True when a placed prefab carries a liquid or gas pipe, and which family it is.
        /// Every liquid tier is authored on one WaterPipe prefab and every gas tier on one
        /// GasPipe prefab, so the prefab answers for the whole tier. The answer is cached
        /// per prefab: the callers ask this every frame while an item is held, and a
        /// component walk per frame to learn something that cannot change is wasted work.
        /// </summary>
        public static bool TryResolvePipeFamily(GameObject prefab, out PipeFamily family)
        {
            family = PipeFamily.Liquid;
            if (prefab == null) return false;

            PipeFamily? cached;
            if (s_prefabFamily.TryGetValue(prefab, out cached))
            {
                if (!cached.HasValue) return false;
                family = cached.Value;
                return true;
            }

            PipeFamily? resolved = null;
            if (prefab.GetComponentInChildren<WaterPipe>(true) != null)
                resolved = PipeFamily.Liquid;
            else if (prefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
                resolved = PipeFamily.Gas;

            s_prefabFamily[prefab] = resolved;
            if (!resolved.HasValue) return false;
            family = resolved.Value;
            return true;
        }

        public static string GetVariantDisplayName(LiquidPipeVariant v)
        {
            switch (v)
            {
                case LiquidPipeVariant.Straight:
                    return "STRAIGHT [" + ((int)StraightLengthMetres) + " m]";
                case LiquidPipeVariant.ElbowRight:
                    return "90° ELBOW (RIGHT)";
                case LiquidPipeVariant.ElbowUp:
                    return "90° RISER (UP)";
                case LiquidPipeVariant.Tee:
                    return "T-JUNCTION";
                case LiquidPipeVariant.Cross:
                    return "4-WAY CROSS";
                case LiquidPipeVariant.EndCap:
                    return "BOLTED END-CAP";
                case LiquidPipeVariant.ValveCoupler:
                    return "GATE VALVE";
                case LiquidPipeVariant.FlowGauge:
                    return "FLOW GAUGE";
                default:
                    return v.ToString().ToUpperInvariant();
            }
        }

        /// <summary>Play Mode without domain reload keeps statics alive, so the held
        /// shape must be reset explicitly on every subsystem registration.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetForPlayMode()
        {
            Variant = LiquidPipeVariant.Straight;
            StraightLength = LiquidPipeDefinition.MinStraightSteps;
            Family = PipeFamily.Liquid;
            s_prefabFamily.Clear();
        }
    }
}
