using System;

namespace Reclaim.FactorySim
{
    public static class FactoryConstants
    {
        public const float TickIntervalSeconds = 0.1f;
        public const int LayerVerticalSpacing = 16;
        public const int MinimumLayerIndex = -2;
        public const int MaximumLayerIndex = 2;
        public const int MinerProductionIntervalTicks = 10;
        public const int ConveyorBufferCapacity = 1;
        public const int StorageContainerCapacity = 256;
        public const int SmelterInputCapacity = 1;
        public const int SmelterProcessingIntervalTicks = 30;
    }

    public enum CardinalDir : byte
    {
        North = 0, East = 1, South = 2, West = 3
    }

    public static class CardinalDirections
    {
        public static CardinalDir Opposite(CardinalDir direction) =>
            (CardinalDir)(((int)direction + 2) & 3);

        public static CardinalDir RotateClockwise(CardinalDir direction) =>
            (CardinalDir)(((int)direction + 1) & 3);

        public static int ToYawDegrees(CardinalDir direction) =>
            ((int)direction) * 90;
    }

    public enum ItemType : byte
    {
        None = 0,
        RawOre = 1,
        RefinedAlloy = 2,
        PowerCell = 3,
        AmmoPack = 4,
        IronOre = 5,
        IronIngot = 6
    }

    public enum BuildingType : byte
    {
        InfiniteDrill = 0,
        ConveyorBelt = 1,
        PowerGenerator = 2,
        LayerElevator = 3,
        ExportTerminal = 4,
        DefenseTurret = 5,
        InfiniteIronOreNode = 6,
        Miner = 7,
        StorageContainer = 8,
        Smelter = 9
    }

    /// <summary>Legacy 2.5D position for layer-based factory logistics.</summary>
    public readonly struct GridPos2D : IEquatable<GridPos2D>
    {
        public readonly int X;
        public readonly int Z;
        public readonly int Layer;

        public GridPos2D(int x, int z, int layer)
        {
            X = x;
            Z = z;
            Layer = layer;
        }

        public GridPos2D Step(CardinalDir dir) => dir switch
        {
            CardinalDir.North => new GridPos2D(X, Z + 1, Layer),
            CardinalDir.East => new GridPos2D(X + 1, Z, Layer),
            CardinalDir.South => new GridPos2D(X, Z - 1, Layer),
            CardinalDir.West => new GridPos2D(X - 1, Z, Layer),
            _ => this
        };

        public GridPos2D ToLayer(int targetLayer) => new GridPos2D(X, Z, targetLayer);
        public bool Equals(GridPos2D other) => X == other.X && Z == other.Z && Layer == other.Layer;
        public override bool Equals(object obj) => obj is GridPos2D other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Z, Layer);
        public override string ToString() => $"({X}, {Z}, L{Layer})";
    }

    /// <summary>Integer-aligned world cell; Y is the voxel plane assigned to its factory layer.</summary>
    public readonly struct GridPos3D : IEquatable<GridPos3D>, IComparable<GridPos3D>
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public GridPos3D(int x, int y, int z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public GridPos3D Step(CardinalDir direction)
        {
            switch (direction)
            {
                case CardinalDir.North: return new GridPos3D(X, Y, Z + 1);
                case CardinalDir.East: return new GridPos3D(X + 1, Y, Z);
                case CardinalDir.South: return new GridPos3D(X, Y, Z - 1);
                case CardinalDir.West: return new GridPos3D(X - 1, Y, Z);
                default: return this;
            }
        }

        public bool Equals(GridPos3D other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is GridPos3D other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);

        public int CompareTo(GridPos3D other)
        {
            int x = X.CompareTo(other.X);
            if (x != 0) return x;
            int y = Y.CompareTo(other.Y);
            return y != 0 ? y : Z.CompareTo(other.Z);
        }

        public override string ToString() => $"({X}, {Y}, {Z})";
    }
}
