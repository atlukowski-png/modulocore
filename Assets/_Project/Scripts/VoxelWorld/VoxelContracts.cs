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
        PackedFloorCornerStart = 27,
        PackedCeilingCornerStart = 108,
        Count = 189
    }

    /// <summary>
    /// Minecraft-style discrete water states stored per air cell:
    /// 0=dry, 1..7=horizontal flow levels (1 is strongest), 8=source,
    /// 9..16=falling flow, 17=full-height flowing water (not an infinite source).
    /// </summary>
    public static class VoxelWaterState
    {
        public const byte Empty = 0;
        public const byte Source = 8;
        public const byte FallingBase = 9;
        public const byte FullFlowing = 17;
        public const byte Maximum = FullFlowing;
        public const int MaximumHorizontalLevel = 7;

        public static bool IsFalling(byte state) =>
            state >= FallingBase && state < FullFlowing;

        public static bool IsFullFlowing(byte state) => state == FullFlowing;

        public static int GetFlowLevel(byte state)
        {
            if (state == Source || state == FullFlowing) return 0;
            if (IsFalling(state)) return state - FallingBase;
            return state >= 1 && state <= MaximumHorizontalLevel
                ? state : MaximumHorizontalLevel + 1;
        }

        public static byte MakeFalling(int flowLevel) =>
            (byte)(FallingBase + (flowLevel < 0 ? 0 :
                flowLevel > MaximumHorizontalLevel ? MaximumHorizontalLevel : flowLevel));

        public static byte MakeHorizontal(int level) =>
            (byte)(level < 1 ? 1 :
                level > MaximumHorizontalLevel ? MaximumHorizontalLevel : level);

        public static float GetSurfaceHeight(byte state)
        {
            if (state == Source || IsFalling(state) || IsFullFlowing(state)) return 1f;
            return state >= 1 && state <= MaximumHorizontalLevel
                ? 1f - state / 8f : 0f;
        }

        /// <summary>Converts the former 0..255 volume byte to a discrete flow state.</summary>
        public static byte FromLegacyAmount(byte amount)
        {
            if (amount == 0) return Empty;
            int level = 8 - (int)System.Math.Round(amount / 255d * 7d);
            return MakeHorizontal(level);
        }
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