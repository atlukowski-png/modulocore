using System;

namespace Reclaim.FactorySim
{
    public static class FactoryConstants
    {
        public const float TickIntervalSeconds = 0.1f;
        public const int VoxelsPerLayer = 4;
    }

    public enum CardinalDir : byte
    {
        North = 0, East = 1, South = 2, West = 3
    }

    public enum ItemType : byte
    {
        None = 0, RawOre = 1, RefinedAlloy = 2, PowerCell = 3, AmmoPack = 4
    }

    public enum BuildingType : byte
    {
        InfiniteDrill = 0, ConveyorBelt = 1, PowerGenerator = 2,
        LayerElevator = 3, ExportTerminal = 4, DefenseTurret = 5
    }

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
}
