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
        RampWest = 6,
        RampCeilingNorth = 7,
        RampCeilingEast = 8,
        RampCeilingSouth = 9,
        RampCeilingWest = 10,
        RampInnerNorthEast = 11,
        RampInnerSouthEast = 12,
        RampInnerSouthWest = 13,
        RampInnerNorthWest = 14,
        RampOuterNorthEast = 15,
        RampOuterSouthEast = 16,
        RampOuterSouthWest = 17,
        RampOuterNorthWest = 18,
        RampCeilingInnerNorthEast = 19,
        RampCeilingInnerSouthEast = 20,
        RampCeilingInnerSouthWest = 21,
        RampCeilingInnerNorthWest = 22,
        RampCeilingOuterNorthEast = 23,
        RampCeilingOuterSouthEast = 24,
        RampCeilingOuterSouthWest = 25,
        RampCeilingOuterNorthWest = 26,

        // Packed generated surface corner layouts. Each state stores four
        // endpoint codes in SW, SE, NE, NW order. New generated states use only
        // 0 or 2, which select the original bottom/top cube-corner positions.
        // Code 1 is retained only to read older snapshots and is normalized
        // before a packed state is stored or rendered.
        PackedFloorCornerStart = 27,
        PackedCeilingCornerStart = 108,
        Count = 189
    }

    public static class VoxelHammerStateEncoding
    {
        public const int ManualStateCount = (int)VoxelHammerState.PackedFloorCornerStart;
        public const int PackedPatternCount = 81;

        public static VoxelHammerState PackFloor(int southWest, int southEast, int northEast, int northWest)
        {
            return (VoxelHammerState)((int)VoxelHammerState.PackedFloorCornerStart +
                Encode(southWest, southEast, northEast, northWest));
        }

        public static VoxelHammerState PackCeiling(int southWest, int southEast, int northEast, int northWest)
        {
            return (VoxelHammerState)((int)VoxelHammerState.PackedCeilingCornerStart +
                Encode(southWest, southEast, northEast, northWest));
        }

        public static bool IsPackedFloor(VoxelHammerState state)
        {
            int value = (byte)state;
            return value >= (int)VoxelHammerState.PackedFloorCornerStart &&
                   value < (int)VoxelHammerState.PackedCeilingCornerStart;
        }

        public static bool IsPackedCeiling(VoxelHammerState state)
        {
            int value = (byte)state;
            return value >= (int)VoxelHammerState.PackedCeilingCornerStart &&
                   value < (int)VoxelHammerState.Count;
        }

        public static void Decode(VoxelHammerState state,
            out int southWest, out int southEast, out int northEast, out int northWest)
        {
            int value = (byte)state;
            int packed = IsPackedCeiling(state)
                ? value - (int)VoxelHammerState.PackedCeilingCornerStart
                : value - (int)VoxelHammerState.PackedFloorCornerStart;

            southWest = packed % 3;
            packed /= 3;
            southEast = packed % 3;
            packed /= 3;
            northEast = packed % 3;
            packed /= 3;
            northWest = packed % 3;
        }

        /// <summary>
        /// Converts packed states from the former half-height encoding to the
        /// eight-original-corner encoding. Floor midpoint codes move to the
        /// lower endpoint; ceiling midpoint codes move to the upper endpoint.
        /// </summary>
        public static VoxelHammerState ToVertexOnly(VoxelHammerState state)
        {
            if (IsPackedFloor(state))
            {
                Decode(state, out int sw, out int se, out int ne, out int nw);
                return PackFloor(
                    sw == 2 ? 2 : 0,
                    se == 2 ? 2 : 0,
                    ne == 2 ? 2 : 0,
                    nw == 2 ? 2 : 0);
            }

            if (IsPackedCeiling(state))
            {
                Decode(state, out int sw, out int se, out int ne, out int nw);
                return PackCeiling(
                    sw == 0 ? 0 : 2,
                    se == 0 ? 0 : 2,
                    ne == 0 ? 0 : 2,
                    nw == 0 ? 0 : 2);
            }

            return state;
        }

        private static int Encode(int southWest, int southEast, int northEast, int northWest)
        {
            southWest = ClampCorner(southWest);
            southEast = ClampCorner(southEast);
            northEast = ClampCorner(northEast);
            northWest = ClampCorner(northWest);
            return southWest + southEast * 3 + northEast * 9 + northWest * 27;
        }

        private static int ClampCorner(int value) => value < 0 ? 0 : (value > 2 ? 2 : value);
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
