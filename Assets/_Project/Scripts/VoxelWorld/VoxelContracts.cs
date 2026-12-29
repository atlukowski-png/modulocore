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
        OreVein = 6
    }

    public static class VoxelConstants
    {
        public const int ChunkSize = 16;
        public const int ChunkVolume = ChunkSize * ChunkSize * ChunkSize;
        public const int LayerHeight = 4;

        public static bool IsSolid(VoxelType type) => type != VoxelType.Air;
        public static bool IsTerrainForming(VoxelType type) =>
            type == VoxelType.NaturalStone || type == VoxelType.DeepRock;
        public static bool IsIndustrial(VoxelType type) =>
            type == VoxelType.FactoryFloor || type == VoxelType.FactoryWall;

        public static int GetIndex(int x, int y, int z) =>
            x + (z * ChunkSize) + (y * ChunkSize * ChunkSize);
    }
}
