// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeSelection.cs
//
// Global selection state for the universal liquid/gas pipe: which shape variant is
// held and how long a straight run is stretched. This is the twin of
// Power/EnergyPipeSelection, deliberately identical in shape so BuildSystem and
// GridBuilder can read either one the same way.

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
                    return "INLINE VALVE / SIGHT-GLASS";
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
        }
    }
}
