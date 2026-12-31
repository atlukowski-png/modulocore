using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>Compact solid/air snapshot of a centered 3x3x3 voxel neighborhood.</summary>
    public readonly struct VoxelNeighborhood3x3x3
    {
        private const int CellCount = 27;
        private readonly uint _solidBits;

        private VoxelNeighborhood3x3x3(uint solidBits)
        {
            _solidBits = solidBits & ((1u << CellCount) - 1u);
        }

        public bool IsSolid(int offsetX, int offsetY, int offsetZ)
        {
            if (offsetX < -1 || offsetX > 1 ||
                offsetY < -1 || offsetY > 1 ||
                offsetZ < -1 || offsetZ > 1)
                return false;

            int bit = ((offsetY + 1) * 3 + (offsetZ + 1)) * 3 + offsetX + 1;
            return (_solidBits & (1u << bit)) != 0u;
        }

        public static VoxelNeighborhood3x3x3 Capture(
            int worldX, int worldY, int worldZ,
            Func<int, int, int, VoxelType> sampleVoxel)
        {
            if (sampleVoxel == null)
                throw new ArgumentNullException(nameof(sampleVoxel));

            uint bits = 0u;
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                if (!VoxelConstants.IsSolid(sampleVoxel(worldX + x, worldY + y, worldZ + z)))
                    continue;
                int bit = ((y + 1) * 3 + (z + 1)) * 3 + x + 1;
                bits |= 1u << bit;
            }
            return new VoxelNeighborhood3x3x3(bits);
        }
    }

    /// <summary>
    /// Fixed local rules converting a 3x3x3 occupancy pattern into generated hammer
    /// geometry. The result is stored in ChunkData and is not inferred by the mesher.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        // Four columns meeting each voxel corner, ordered SW, SE, NE, NW.
        private static readonly Vector2Int[,] CornerColumns =
        {
            { new Vector2Int(-1, -1), new Vector2Int(0, -1), new Vector2Int(-1, 0), new Vector2Int(0, 0) },
            { new Vector2Int(0, -1), new Vector2Int(1, -1), new Vector2Int(0, 0), new Vector2Int(1, 0) },
            { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(0, 1), new Vector2Int(1, 1) },
            { new Vector2Int(-1, 0), new Vector2Int(0, 0), new Vector2Int(-1, 1), new Vector2Int(0, 1) }
        };

        public static VoxelHammerState Classify(VoxelNeighborhood3x3x3 neighborhood)
        {
            if (!neighborhood.IsSolid(0, 0, 0))
                return VoxelHammerState.FullBlock;

            bool aboveSolid = neighborhood.IsSolid(0, 1, 0);
            bool belowSolid = neighborhood.IsSolid(0, -1, 0);
            if (aboveSolid == belowSolid)
                return VoxelHammerState.FullBlock;

            bool ceiling = aboveSolid;
            if (!HasHorizontalSupport(neighborhood))
                return ceiling ? VoxelHammerState.HalfSlabTop : VoxelHammerState.HalfSlabBottom;

            if (!TryGetCornerHeight(neighborhood, 0, ceiling, out int sw) ||
                !TryGetCornerHeight(neighborhood, 1, ceiling, out int se) ||
                !TryGetCornerHeight(neighborhood, 2, ceiling, out int ne) ||
                !TryGetCornerHeight(neighborhood, 3, ceiling, out int nw))
                return VoxelHammerState.FullBlock;

            bool flatFloor = !ceiling &&
                sw == 2 && se == 2 && ne == 2 && nw == 2;
            bool flatCeiling = ceiling &&
                sw == 0 && se == 0 && ne == 0 && nw == 0;

            // A diagonal step can put every shared floor corner at the voxel's
            // bottom ring (or every ceiling corner at its top ring). Encoding that
            // as a packed ramp collapses the entire voxel to zero volume. Keep the
            // voxel solid instead; single-corner and edge ramps remain valid.
            bool collapsedFloor = !ceiling &&
                sw == 0 && se == 0 && ne == 0 && nw == 0;
            bool collapsedCeiling = ceiling &&
                sw == 2 && se == 2 && ne == 2 && nw == 2;

            if (flatFloor || flatCeiling || collapsedFloor || collapsedCeiling)
                return VoxelHammerState.FullBlock;

            return ceiling
                ? VoxelHammerStateEncoding.PackCeiling(sw, se, ne, nw)
                : VoxelHammerStateEncoding.PackFloor(sw, se, ne, nw);
        }

        private static bool HasHorizontalSupport(VoxelNeighborhood3x3x3 n)
        {
            // All eight surrounding X/Z columns count, including diagonal/cave-side support.
            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                if (x == 0 && z == 0) continue;
                for (int y = -1; y <= 1; y++)
                    if (n.IsSolid(x, y, z)) return true;
            }
            return false;
        }

        private static bool TryGetCornerHeight(
            VoxelNeighborhood3x3x3 n, int corner, bool ceiling, out int encoded)
        {
            Vector2Int p0 = CornerColumns[corner, 0];
            Vector2Int p1 = CornerColumns[corner, 1];
            Vector2Int p2 = CornerColumns[corner, 2];
            Vector2Int p3 = CornerColumns[corner, 3];
            // A lattice corner may deform only when all four incident X/Z
            // columns contain a real solid voxel that reaches this local height
            // neighborhood. Air is not a neutral virtual support.
            int supportCount = 0;
            if (HasColumnSupport(n, p0.x, p0.y)) supportCount++;
            if (HasColumnSupport(n, p1.x, p1.y)) supportCount++;
            if (HasColumnSupport(n, p2.x, p2.y)) supportCount++;
            if (HasColumnSupport(n, p3.x, p3.y)) supportCount++;

            if (supportCount < 4)
            {
                // Keep the original cube corner. Only its deformation is removed;
                // other corners of this voxel remain independently classifiable.
                encoded = ceiling ? 0 : 2;
                return true;
            }

            int a = GetColumnLevel(n, p0.x, p0.y, ceiling);
            int b = GetColumnLevel(n, p1.x, p1.y, ceiling);
            int c = GetColumnLevel(n, p2.x, p2.y, ceiling);
            int d = GetColumnLevel(n, p3.x, p3.y, ceiling);

            int min = Math.Min(Math.Min(a, b), Math.Min(c, d));
            int max = Math.Max(Math.Max(a, b), Math.Max(c, d));
            if (max - min > 1)
            {
                encoded = 0;
                return false;
            }

            // A shared floor vertex is the lowest compatible height across its
            // four incident columns. A shared cave-ceiling vertex is the highest.
            // Median averaging invents unsupported half-voxel vertices and makes
            // neighboring slopes disagree about their common corner.
            int sharedLevel = ceiling ? max : min;
            encoded = Mathf.Clamp(sharedLevel * 2, 0, 2);
            return true;
        }

        private static bool HasColumnSupport(
            VoxelNeighborhood3x3x3 n, int x, int z)
        {
            return n.IsSolid(x, -1, z) ||
                   n.IsSolid(x, 0, z) ||
                   n.IsSolid(x, 1, z);
        }

        private static int GetColumnLevel(VoxelNeighborhood3x3x3 n, int x, int z, bool ceiling)
        {
            bool below = n.IsSolid(x, -1, z);
            bool at = n.IsSolid(x, 0, z);
            bool above = n.IsSolid(x, 1, z);
            if (!ceiling)
            {
                // Floor levels: lower=0, same=1, higher=2; empty columns are neutral.
                if (above) return 2;
                if (at) return 1;
                if (below) return 0;
                return 1;
            }

            // Ceiling levels: lower=-1, same=0, higher=1; empty columns are neutral.
            if (below) return -1;
            if (at) return 0;
            if (above) return 1;
            return 0;
        }

    }
}
