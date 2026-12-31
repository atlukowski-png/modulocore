using System;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Two-pass terrain shape classifier. Pass one marks shared lattice vertices
    /// with five or more air neighbors. Pass two resolves each voxel's eight-bit
    /// vertex mask through a fixed 256-entry hammer-state lookup table.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        public const int OccupancyGridSize = VoxelConstants.ChunkSize + 2;
        public const int VertexGridSize = VoxelConstants.ChunkSize + 1;
        public const int OccupancySampleCount =
            OccupancyGridSize * OccupancyGridSize * OccupancyGridSize;
        public const int VertexCount = VertexGridSize * VertexGridSize * VertexGridSize;

        // Mask bits follow the mesher's corner order:
        // bottom SW, SE, NE, NW, then top SW, SE, NE, NW.
        //
        // The 24 non-zero entries cover one, two-adjacent, or three-connected
        // smoothed vertices on exactly one horizontal ring. Top-ring patterns
        // become packed floor states; bottom-ring patterns become packed ceiling
        // states. Flat faces, diagonal-only pairs, mixed top/bottom patterns and
        // all unlisted combinations remain FullBlock.
        //
        // Generated corners use only the voxel's original eight cube-corner
        // positions. A flagged top corner moves to its matching bottom endpoint;
        // a flagged bottom corner moves to its matching top endpoint. No
        // half-height control points are introduced.
        private static readonly byte[] VertexMaskToHammerState =
        {
            0, 110, 114, 116, 126, 0, 132, 134, 162, 164, 0, 170, 180, 182, 186, 0,
            105, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            101, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            99, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            89, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            83, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            81, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            53, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            51, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            45, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            35, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            33, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            29, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };

        /// <summary>
        /// Occupancy coordinates are local voxel coordinates from -1 through 16.
        /// The one-cell halo lets boundary vertices inspect all eight neighbors.
        /// </summary>
        public static int GetOccupancyIndex(int localX, int localY, int localZ)
        {
            int x = localX + 1;
            int y = localY + 1;
            int z = localZ + 1;
            return x + z * OccupancyGridSize + y * OccupancyGridSize * OccupancyGridSize;
        }

        /// <summary>Index a chunk-local lattice vertex in the 17-cubed flag grid.</summary>
        public static int GetVertexIndex(int x, int y, int z) =>
            x + z * VertexGridSize + y * VertexGridSize * VertexGridSize;

        /// <summary>
        /// PASS 1. occupancy contains 1 for solid and 0 for air. A shared vertex
        /// is flagged exactly when at least five of its eight incident voxels are air.
        /// </summary>
        public static void BuildVertexSmoothingFlags(byte[] occupancy, byte[] output)
        {
            if (occupancy == null || occupancy.Length < OccupancySampleCount)
                throw new ArgumentException("The occupancy halo must contain 18x18x18 samples.", nameof(occupancy));
            if (output == null || output.Length < VertexCount)
                throw new ArgumentException("The vertex flag buffer must contain 17x17x17 entries.", nameof(output));

            for (int y = 0; y < VertexGridSize; y++)
            for (int z = 0; z < VertexGridSize; z++)
            for (int x = 0; x < VertexGridSize; x++)
            {
                int solidCount =
                    occupancy[GetOccupancyIndex(x - 1, y - 1, z - 1)] +
                    occupancy[GetOccupancyIndex(x,     y - 1, z - 1)] +
                    occupancy[GetOccupancyIndex(x - 1, y,     z - 1)] +
                    occupancy[GetOccupancyIndex(x,     y,     z - 1)] +
                    occupancy[GetOccupancyIndex(x - 1, y - 1, z)] +
                    occupancy[GetOccupancyIndex(x,     y - 1, z)] +
                    occupancy[GetOccupancyIndex(x - 1, y,     z)] +
                    occupancy[GetOccupancyIndex(x,     y,     z)];

                output[GetVertexIndex(x, y, z)] = solidCount <= 3 ? (byte)1 : (byte)0;
            }
        }

        /// <summary>
        /// Gather the voxel's eight shared vertex flags in mesh-corner order:
        /// bottom SW, SE, NE, NW followed by top SW, SE, NE, NW.
        /// </summary>
        public static byte GetVoxelVertexMask(byte[] smoothingFlags, int x, int y, int z)
        {
            int x1 = x + 1;
            int y1 = y + 1;
            int z1 = z + 1;
            byte mask = 0;
            if (smoothingFlags[GetVertexIndex(x,  y,  z)] != 0) mask |= 1 << 0;
            if (smoothingFlags[GetVertexIndex(x1, y,  z)] != 0) mask |= 1 << 1;
            if (smoothingFlags[GetVertexIndex(x1, y,  z1)] != 0) mask |= 1 << 2;
            if (smoothingFlags[GetVertexIndex(x,  y,  z1)] != 0) mask |= 1 << 3;
            if (smoothingFlags[GetVertexIndex(x,  y1, z)] != 0) mask |= 1 << 4;
            if (smoothingFlags[GetVertexIndex(x1, y1, z)] != 0) mask |= 1 << 5;
            if (smoothingFlags[GetVertexIndex(x1, y1, z1)] != 0) mask |= 1 << 6;
            if (smoothingFlags[GetVertexIndex(x,  y1, z1)] != 0) mask |= 1 << 7;
            return mask;
        }

        /// <summary>PASS 2. Convert the eight vertex flags into their baked hammer state.</summary>
        public static VoxelHammerState ResolveHammerState(byte vertexMask) =>
            (VoxelHammerState)VertexMaskToHammerState[vertexMask];
    }
}
