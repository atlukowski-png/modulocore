namespace Reclaim.Game
{
    /// <summary>Small shaped-recipe book for the 2x2 player crafting grid.</summary>
    public static class CraftingRecipeBook
    {
        private sealed class Recipe
        {
            public readonly ItemKind[] Inputs;
            public readonly ItemKind Output;
            public readonly int OutputCount;

            public Recipe(ItemKind[] inputs, ItemKind output, int outputCount)
            {
                Inputs = inputs;
                Output = output;
                OutputCount = outputCount;
            }
        }

        private static readonly Recipe[] Recipes =
        {
            // A single log in any 2x2 cell -> four planks.
            new Recipe(new[] { ItemKind.WoodBlock, ItemKind.None, ItemKind.None, ItemKind.None }, ItemKind.PlanksBlock, 4),
            new Recipe(new[] { ItemKind.None, ItemKind.WoodBlock, ItemKind.None, ItemKind.None }, ItemKind.PlanksBlock, 4),
            new Recipe(new[] { ItemKind.None, ItemKind.None, ItemKind.WoodBlock, ItemKind.None }, ItemKind.PlanksBlock, 4),
            new Recipe(new[] { ItemKind.None, ItemKind.None, ItemKind.None, ItemKind.WoodBlock }, ItemKind.PlanksBlock, 4),

            // Two planks in a line -> four sticks. Both axes and offsets are supported.
            new Recipe(new[] { ItemKind.PlanksBlock, ItemKind.None, ItemKind.PlanksBlock, ItemKind.None }, ItemKind.Stick, 4),
            new Recipe(new[] { ItemKind.None, ItemKind.PlanksBlock, ItemKind.None, ItemKind.PlanksBlock }, ItemKind.Stick, 4),
            new Recipe(new[] { ItemKind.PlanksBlock, ItemKind.PlanksBlock, ItemKind.None, ItemKind.None }, ItemKind.Stick, 4),
            new Recipe(new[] { ItemKind.None, ItemKind.None, ItemKind.PlanksBlock, ItemKind.PlanksBlock }, ItemKind.Stick, 4),

            // A 2x2 stone square -> four bricks.
            new Recipe(new[]
            {
                ItemKind.StoneBlock, ItemKind.StoneBlock,
                ItemKind.StoneBlock, ItemKind.StoneBlock
            }, ItemKind.BrickBlock, 4),

            // Two gunpowder beside two sand -> two dynamite blocks (either row order).
            new Recipe(new[]
            {
                ItemKind.Gunpowder, ItemKind.Gunpowder,
                ItemKind.SandBlock, ItemKind.SandBlock
            }, ItemKind.DynamiteBlock, 2),
            new Recipe(new[]
            {
                ItemKind.SandBlock, ItemKind.SandBlock,
                ItemKind.Gunpowder, ItemKind.Gunpowder
            }, ItemKind.DynamiteBlock, 2),

            // Two metal ingots and gunpowder -> twelve 9mm rounds.
            new Recipe(new[]
            {
                ItemKind.MetalIngot, ItemKind.MetalIngot,
                ItemKind.Gunpowder, ItemKind.None
            }, ItemKind.Ammo9mm, 12),
            new Recipe(new[]
            {
                ItemKind.MetalIngot, ItemKind.MetalIngot,
                ItemKind.None, ItemKind.Gunpowder
            }, ItemKind.Ammo9mm, 12),
            new Recipe(new[]
            {
                ItemKind.Gunpowder, ItemKind.None,
                ItemKind.MetalIngot, ItemKind.MetalIngot
            }, ItemKind.Ammo9mm, 12),
            new Recipe(new[]
            {
                ItemKind.None, ItemKind.Gunpowder,
                ItemKind.MetalIngot, ItemKind.MetalIngot
            }, ItemKind.Ammo9mm, 12)
        };

        public static bool TryMatch(
            ItemStack[] grid,
            out ItemStack output,
            out int[] consumed)
        {
            output = ItemStack.Empty;
            consumed = new int[4];
            if (grid == null || grid.Length != 4)
                return false;

            for (int recipeIndex = 0; recipeIndex < Recipes.Length; recipeIndex++)
            {
                Recipe recipe = Recipes[recipeIndex];
                bool matches = true;

                for (int i = 0; i < 4; i++)
                {
                    ItemKind required = recipe.Inputs[i];
                    if (required == ItemKind.None)
                    {
                        if (!grid[i].IsEmpty)
                        {
                            matches = false;
                            break;
                        }

                        continue;
                    }

                    if (grid[i].Item != required || grid[i].Count < 1)
                    {
                        matches = false;
                        break;
                    }
                }

                if (!matches)
                    continue;

                for (int i = 0; i < 4; i++)
                    consumed[i] = recipe.Inputs[i] == ItemKind.None ? 0 : 1;

                output = new ItemStack(recipe.Output, recipe.OutputCount);
                return true;
            }

            return false;
        }
    }
}
