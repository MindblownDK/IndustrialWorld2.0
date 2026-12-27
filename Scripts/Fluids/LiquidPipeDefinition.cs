// Assets/Scripts/VoxelEngine/Fluids/LiquidPipeDefinition.cs
//
// One liquid/gas pipe material spec — the liquid-side twin of
// Power/ElectricalPipeDefinition. Holds nothing but the numbers the mesh builder
// and the topology owners both need, so a placed pipe is defined by its
// definition + variant + length and nothing else.

using UnityEngine;
using VoxelEngine.Items;
using VoxelEngine.Maritime;

namespace VoxelEngine.Fluids
{
    /// <summary>
    /// A pipe tier (steel, copper, armoured marine...). The family field is the
    /// strict port rule: a Liquid pipe may only ever mate with a liquid port and a
    /// Gas pipe only with a gas port, which is the rule the grid networks already
    /// enforce at the topology level.
    /// </summary>
    [CreateAssetMenu(menuName = "Voxel Engine/Fluids/Liquid Pipe Definition", fileName = "Pipe_Liquid")]
    public class LiquidPipeDefinition : ScriptableObject
    {
        public string displayName = "Steel Liquid Pipe";

        [Tooltip("Strict service rule. Reuses the same PipeFamily the maritime variable ports use, so a pipe and a port agree on what may mate with them.")]
        public PipeFamily family = PipeFamily.Liquid;

        [Tooltip("Fluid this tier is painted for. Only drives the band collar tint; the placed block decides what actually flows.")]
        public LiquidType defaultFluid = LiquidType.Water;

        [Tooltip("Visual tint of placed pipes of this tier.")]
        public Color tint = new Color(0.62f, 0.64f, 0.67f);

        [Tooltip("Distance at which adjacent pipes and machine ports auto-connect.")]
        public float connectRadius = 1.6f;

        // Barrel radius is NOT authored per definition any more: the mesh builder owns the
        // two service diameters (LiquidPipeMeshBuilder.BarrelRadiusFor) so a liquid main and
        // a gas line can never disagree with the fittings drawn around them.

        /// <summary>Discrete straight-run lengths the V + scroll contract steps through, in metres.</summary>
        public const int MinStraightSteps = 1;
        public const int MaxStraightSteps = 5;

        /// <summary>Straight-run length for a step count, clamped to the contract.</summary>
        public static float StraightLengthFor(int steps)
            => Mathf.Clamp(steps, MinStraightSteps, MaxStraightSteps);

        /// <summary>Band collar tint for a fluid, muted and never glowing.</summary>
        public static Color BandColorFor(LiquidType fluid)
        {
            switch (fluid)
            {
                case LiquidType.HeavyFuelOil:
                case LiquidType.MarineGasOil:
                case LiquidType.LiquidFuel:
                case LiquidType.CrudeOil:
                case LiquidType.RefinedOil:
                case LiquidType.Diesel:
                    return new Color(0.52f, 0.38f, 0.16f); // amber-ochre: fuel / hydrocarbon
                case LiquidType.MarineEngineCoolant:
                    return new Color(0.22f, 0.42f, 0.40f); // desaturated teal: marine coolant
                case LiquidType.Water:
                default:
                    return new Color(0.30f, 0.44f, 0.58f); // steel-blue: water
            }
        }

        /// <summary>Band collar tint for a service family, used when no fluid is known yet.</summary>
        public static Color BandColorFor(PipeFamily service)
            => service == PipeFamily.Gas
                ? new Color(0.40f, 0.47f, 0.52f)   // slate / silver-cyan: gas
                : new Color(0.30f, 0.44f, 0.58f);  // steel-blue: any liquid
    }
}
