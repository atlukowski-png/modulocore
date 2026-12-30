using System;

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
    /// Baked vertex-mask classifier. Each of the voxel's eight geometric vertices
    /// is checked against the eight voxels that share that world-space vertex.
    /// Vertices shared by fewer than four solid voxels set a bit in an 8-bit mask.
    /// The mask selects a pre-authored hammer shape from a complete 256-entry table.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        private const int MinimumSharedSolidVoxels = 4;
        private const byte BottomRingMask = 0x0F;
        private const byte TopRingMask = 0xF0;

        // Each byte is an existing VoxelHammerState value. The only non-full-block
        // masks are the 15 bottom-ring patterns and 15 top-ring patterns that the
        // current shape library can represent. Opposite diagonal pairs use the
        // existing packed four-corner states. Mixed-ring masks are intentionally
        // FullBlock because the current library has no closed two-sided shape.
        // This is baked data: no corner averaging, ranking, or heuristic runs here.
        private static readonly byte[] BakedHammerStateByVertexMask =
        {
              0,  21,  20,   9,  19, 128,   8,  24,  22,  10, 168,  25,   7,  26,  23,   2, // 0x00-0x0f
             13,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x10-0x1f
             12,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x20-0x2f
              3,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x30-0x3f
             11,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x40-0x4f
             87,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x50-0x5f
              6,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x60-0x6f
             16,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x70-0x7f
             14,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x80-0x8f
              4,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0x90-0x9f
             47,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0xa0-0xaf
             17,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0xb0-0xbf
              5,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0xc0-0xcf
             18,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0xd0-0xdf
             15,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0, // 0xe0-0xef
              1,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0 // 0xf0-0xff
        };

        public static VoxelHammerState Classify(VoxelNeighborhood3x3x3 neighborhood)
        {
            if (!neighborhood.IsSolid(0, 0, 0))
                return VoxelHammerState.FullBlock;

            bool aboveSolid = neighborhood.IsSolid(0, 1, 0);
            bool belowSolid = neighborhood.IsSolid(0, -1, 0);
            // Only a single exposed vertical surface is eligible: floor or ceiling.
            if (aboveSolid == belowSolid)
                return VoxelHammerState.FullBlock;

            byte deformationMask = BuildVertexDeformationMask(neighborhood);

            // A floor may deform its top ring; a cave ceiling may deform its
            // bottom ring. If support checks flag both rings, this voxel needs a
            // two-sided shape that the current closed shape library does not have.
            if (aboveSolid && (deformationMask & TopRingMask) != 0)
                return VoxelHammerState.FullBlock;
            if (!aboveSolid && (deformationMask & BottomRingMask) != 0)
                return VoxelHammerState.FullBlock;

            return (VoxelHammerState)BakedHammerStateByVertexMask[deformationMask];
        }

        /// <summary>
        /// Bit order matches ChunkMesher.CreateShapeCorners exactly:
        /// bottom SW, SE, NE, NW = bits 0..3; top SW, SE, NE, NW = bits 4..7.
        /// A vertex is marked for deformation when fewer than four of the eight
        /// surrounding voxels sharing that world-space vertex are solid.
        /// </summary>
        private static byte BuildVertexDeformationMask(VoxelNeighborhood3x3x3 n)
        {
            byte mask = 0;
            for (int vertex = 0; vertex < 8; vertex++)
            {
                bool xHigh = vertex == 1 || vertex == 2 || vertex == 5 || vertex == 6;
                bool yHigh = vertex >= 4;
                bool zHigh = vertex == 2 || vertex == 3 || vertex == 6 || vertex == 7;

                int minX = xHigh ? 0 : -1;
                int minY = yHigh ? 0 : -1;
                int minZ = zHigh ? 0 : -1;
                int supportCount = 0;

                for (int y = minY; y <= minY + 1; y++)
                for (int z = minZ; z <= minZ + 1; z++)
                for (int x = minX; x <= minX + 1; x++)
                    if (n.IsSolid(x, y, z))
                        supportCount++;

                if (supportCount < MinimumSharedSolidVoxels)
                    mask |= (byte)(1 << vertex);
            }

            return mask;
        }
    }
}