// Assets/Scripts/VoxelEngine/GridSystem/ProcessingRecipeRunner.cs
//
// Wires a grid machine's data sources (cargo containers for items, liquid tanks
// for fluids) into the shared ProcessingExecutor so grid machines run the exact
// same recipes as their stationary counterparts.

using System.Collections.Generic;
using VoxelEngine.Crafting;
using VoxelEngine.Items;

namespace VoxelEngine.GridSystem
{
    /// <summary>Per-tick view of a grid's processing resources (items in cargo, fluids in tanks).</summary>
    public struct GridProcessingContext
    {
        private readonly GridEntity _grid;
        private readonly GridBlock _endpoint;

        public GridProcessingContext(GridEntity grid, GridBlock endpoint = null)
        {
            _grid = grid;
            _endpoint = endpoint;
        }

        private void FillCargo(List<ItemContainer> list)
        {
            list.Clear();
            if (_grid == null) return;
            if (GridItemNetwork.Instance != null)
            {
                var connected = GridItemNetwork.Instance.GetConnectedContainers(_grid);
                for (int i = 0; i < connected.Count; i++)
                {
                    var c = connected[i];
                    if (c != null && c.container != null) list.Add(c.container);
                }
            }
            else
            {
                foreach (var block in _grid.AllBlocks)
                    if (block is GridCargoContainer c && c.container != null) list.Add(c.container);
            }
        }

        private List<ItemContainer> Cargo()
        {
            var list = new List<ItemContainer>();
            FillCargo(list);
            return list;
        }

        public ProcessingRecipe FindRunnable(List<ProcessingRecipe> recipes)
        {
            if (recipes == null || _grid == null) return null;
            var cargo = Cargo();
            var fluids = new GridFluidStore(_grid, _endpoint);
            return FindRunnable(recipes, null, cargo, fluids);
        }

        /// <summary>Zero-allocation recipe scan reusing caller-owned cargo and fluid buffers.</summary>
        public ProcessingRecipe FindRunnable(List<ProcessingRecipe> recipes, ProcessingRecipe selectedRecipe,
            List<ItemContainer> cargoBuffer, IFluidStore fluids)
        {
            if (_grid == null || cargoBuffer == null || fluids == null) return null;
            FillCargo(cargoBuffer);
            if (selectedRecipe != null)
                return ProcessingExecutor.CanRun(selectedRecipe, cargoBuffer, cargoBuffer, fluids)
                    ? selectedRecipe : null;
            if (recipes == null) return null;
            for (int i = 0; i < recipes.Count; i++)
            {
                var r = recipes[i];
                if (r != null && ProcessingExecutor.CanRun(r, cargoBuffer, cargoBuffer, fluids)) return r;
            }
            return null;
        }

        public bool Run(ProcessingRecipe r)
        {
            if (r == null || _grid == null) return false;
            var cargo = Cargo();
            var fluids = new GridFluidStore(_grid, _endpoint);
            return ProcessingExecutor.Run(r, cargo, cargo, fluids);
        }

        /// <summary>Zero-allocation batch execution reusing caller-owned cargo and fluid buffers.</summary>
        public bool Run(ProcessingRecipe r, List<ItemContainer> cargoBuffer, IFluidStore fluids)
        {
            if (r == null || _grid == null || cargoBuffer == null || fluids == null) return false;
            FillCargo(cargoBuffer);
            return ProcessingExecutor.Run(r, cargoBuffer, cargoBuffer, fluids);
        }
    }
}
