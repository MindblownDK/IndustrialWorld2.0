// Assets/Scripts/VoxelEngine/Fluids/FluidNetwork.cs
using System.Collections.Generic;
using VoxelEngine.Items;

namespace VoxelEngine.Fluids
{
    /// <summary>
    /// One connected component of fluid nodes. Bottleneck = lowest pipe maxFlowLps.
    /// </summary>
    public class FluidNetwork
    {
        public readonly List<FluidNode> nodes = new();
        public float bottleneckLps;

        public void Recompute()
        {
            bottleneckLps = float.PositiveInfinity;
            foreach (var n in nodes)
                if (n is WaterPipe p && p.maxFlowLps < bottleneckLps)
                    bottleneckLps = p.maxFlowLps;
            if (float.IsInfinity(bottleneckLps)) bottleneckLps = 0f;

            // 21.2.1: what the glass cores show. Tanks and pumps are the only members that
            // know what is actually in the run, so the cargo is read off them here and
            // stamped onto the pipes once per rebuild. No pipe is ever polled per frame,
            // and a pipe keeps its core until the network changes again.
            LiquidType? cargo = null;
            bool charged = false;
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n is WaterTank tank)
                {
                    if (!cargo.HasValue) cargo = tank.liquidType;
                    if (!tank.IsEmpty) charged = true;
                }
                else if (n is WaterPump pump && !cargo.HasValue)
                {
                    cargo = pump.liquidType;
                }
            }

            bool moving = charged && bottleneckLps > 0f;
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i] is WaterPipe pipe) pipe.SetCarriedFluid(cargo, moving);
        }
    }
}
