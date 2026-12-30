namespace Reclaim.VoxelWorld
{
    public enum VoxelType : byte
    {
        Air = 0,
        NaturalStone = 1,
        DeepRock = 2,
        AlienChitin = 3,
        FactoryFloor = 4,
        FactoryWall = 5,
        OreVein = 6,
        Dirt = 7,
        Grass = 8,
        Sand = 9,
        Gravel = 10,
        Wood = 11,
        Planks = 12,
        Brick = 13,
        Dynamite = 14,
        InfiniteIronOreNode = 15,
        Miner = 16,
        ConveyorBelt = 17,
        StorageContainer = 18,
        Water = 19,
        Smelter = 20
    }

    /// <summary>
    /// Terraria-style hammer states stored separately from the block's VoxelType.
    /// </summary>
    public enum VoxelHammerState : byte
    {
        FullBlock = 0,
        HalfSlabBottom = 1,
        HalfSlabTop = 2,
        RampNorth = 3,
        RampEast = 4,
        RampSouth = 5,
        RampWest = 6
    }

    public static class VoxelConstants
    {
        public const int ChunkSize = 16;
        public const int ChunkVolume = ChunkSize * ChunkSize * ChunkSize;
        public const int LayerHeight = ChunkSize;

        public static bool IsSolid(VoxelType type) =>
            type != VoxelType.Air && type != VoxelType.Water;

        public static bool IsTerrainForming(VoxelType type) =>
            type == VoxelType.NaturalStone ||
            type == VoxelType.DeepRock ||
            type == VoxelType.Dirt ||
            type == VoxelType.Grass ||
            type == VoxelType.Sand ||
            type == VoxelType.Gravel;

        public static bool IsIndustrial(VoxelType type) =>
            type == VoxelType.FactoryFloor || type == VoxelType.FactoryWall;

        public static int GetIndex(int x, int y, int z) =>
            x + (z * ChunkSize) + (y * ChunkSize * ChunkSize);
    }
}
