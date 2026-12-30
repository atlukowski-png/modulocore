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

        // Each 16-bit entry stores both orientations for the same raw 8-bit mask:
        // low byte = floor state (top-ring bits), high byte = ceiling state
        // (bottom-ring bits). The opposite ring stays anchored for that orientation.
        // This is literal baked data; no corner averaging or runtime heuristics run here.
        private static readonly ushort[] BakedHammerStateByVertexMask =
        {
            0x0000, 0x1500, 0x1400, 0x0900, 0x1300, 0x8000, 0x0800, 0x1800, // 0x00-0x07
            0x1600, 0x0a00, 0xa800, 0x1900, 0x0700, 0x1a00, 0x1700, 0x0200, // 0x08-0x0f
            0x000d, 0x150d, 0x140d, 0x090d, 0x130d, 0x800d, 0x080d, 0x180d, // 0x10-0x17
            0x160d, 0x0a0d, 0xa80d, 0x190d, 0x070d, 0x1a0d, 0x170d, 0x020d, // 0x18-0x1f
            0x000c, 0x150c, 0x140c, 0x090c, 0x130c, 0x800c, 0x080c, 0x180c, // 0x20-0x27
            0x160c, 0x0a0c, 0xa80c, 0x190c, 0x070c, 0x1a0c, 0x170c, 0x020c, // 0x28-0x2f
            0x0003, 0x1503, 0x1403, 0x0903, 0x1303, 0x8003, 0x0803, 0x1803, // 0x30-0x37
            0x1603, 0x0a03, 0xa803, 0x1903, 0x0703, 0x1a03, 0x1703, 0x0203, // 0x38-0x3f
            0x000b, 0x150b, 0x140b, 0x090b, 0x130b, 0x800b, 0x080b, 0x180b, // 0x40-0x47
            0x160b, 0x0a0b, 0xa80b, 0x190b, 0x070b, 0x1a0b, 0x170b, 0x020b, // 0x48-0x4f
            0x0057, 0x1557, 0x1457, 0x0957, 0x1357, 0x8057, 0x0857, 0x1857, // 0x50-0x57
            0x1657, 0x0a57, 0xa857, 0x1957, 0x0757, 0x1a57, 0x1757, 0x0257, // 0x58-0x5f
            0x0006, 0x1506, 0x1406, 0x0906, 0x1306, 0x8006, 0x0806, 0x1806, // 0x60-0x67
            0x1606, 0x0a06, 0xa806, 0x1906, 0x0706, 0x1a06, 0x1706, 0x0206, // 0x68-0x6f
            0x0010, 0x1510, 0x1410, 0x0910, 0x1310, 0x8010, 0x0810, 0x1810, // 0x70-0x77
            0x1610, 0x0a10, 0xa810, 0x1910, 0x0710, 0x1a10, 0x1710, 0x0210, // 0x78-0x7f
            0x000e, 0x150e, 0x140e, 0x090e, 0x130e, 0x800e, 0x080e, 0x180e, // 0x80-0x87
            0x160e, 0x0a0e, 0xa80e, 0x190e, 0x070e, 0x1a0e, 0x170e, 0x020e, // 0x88-0x8f
            0x0004, 0x1504, 0x1404, 0x0904, 0x1304, 0x8004, 0x0804, 0x1804, // 0x90-0x97
            0x1604, 0x0a04, 0xa804, 0x1904, 0x0704, 0x1a04, 0x1704, 0x0204, // 0x98-0x9f
            0x002f, 0x152f, 0x142f, 0x092f, 0x132f, 0x802f, 0x082f, 0x182f, // 0xa0-0xa7
            0x162f, 0x0a2f, 0xa82f, 0x192f, 0x072f, 0x1a2f, 0x172f, 0x022f, // 0xa8-0xaf
            0x0011, 0x1511, 0x1411, 0x0911, 0x1311, 0x8011, 0x0811, 0x1811, // 0xb0-0xb7
            0x1611, 0x0a11, 0xa811, 0x1911, 0x0711, 0x1a11, 0x1711, 0x0211, // 0xb8-0xbf
            0x0005, 0x1505, 0x1405, 0x0905, 0x1305, 0x8005, 0x0805, 0x1805, // 0xc0-0xc7
            0x1605, 0x0a05, 0xa805, 0x1905, 0x0705, 0x1a05, 0x1705, 0x0205, // 0xc8-0xcf
            0x0012, 0x1512, 0x1412, 0x0912, 0x1312, 0x8012, 0x0812, 0x1812, // 0xd0-0xd7
            0x1612, 0x0a12, 0xa812, 0x1912, 0x0712, 0x1a12, 0x1712, 0x0212, // 0xd8-0xdf
            0x000f, 0x150f, 0x140f, 0x090f, 0x130f, 0x800f, 0x080f, 0x180f, // 0xe0-0xe7
            0x160f, 0x0a0f, 0xa80f, 0x190f, 0x070f, 0x1a0f, 0x170f, 0x020f, // 0xe8-0xef
            0x0001, 0x1501, 0x1401, 0x0901, 0x1301, 0x8001, 0x0801, 0x1801, // 0xf0-0xf7
            0x1601, 0x0a01, 0xa801, 0x1901, 0x0701, 0x1a01, 0x1701, 0x0201 // 0xf8-0xff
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
            ushort bakedStates = BakedHammerStateByVertexMask[deformationMask];

            // A floor deforms its exposed top ring and keeps the bottom anchored.
            // A cave ceiling deforms its exposed bottom ring and keeps the top
            // anchored. All eight support checks still contribute to the raw mask;
            // the table selects the orientation-specific result.
            byte selectedState = aboveSolid
                ? (byte)(bakedStates >> 8)
                : (byte)(bakedStates & 0xFF);
            return (VoxelHammerState)selectedState;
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