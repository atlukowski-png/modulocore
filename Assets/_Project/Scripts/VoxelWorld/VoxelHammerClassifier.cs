using System;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Per-voxel hammer classifier driven by six face profiles. Each solid voxel
    /// checks the six face neighbors first, then reads the twelve edge-diagonal neighbors only for supported surface candidates,
    /// derives four-corner profiles for all six cube faces, and resolves only
    /// coherent, supported floor/ceiling patterns. Corner-diagonal cells are
    /// intentionally omitted, making the transition test conservative.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        public const int OccupancyGridSize = VoxelConstants.ChunkSize + 2;
        public const int OccupancySampleCount =
            OccupancyGridSize * OccupancyGridSize * OccupancyGridSize;

        // Signature bits 0..5: +X, -X, +Y, -Y, +Z, -Z.
        // Bits 6..17: XY (++,+-,-+,--), XZ (++,+-,-+,--), YZ (++,+-,-+,--).
        // Offsets use the linear 18x18x18 occupancy-halo layout.
        private static readonly int[] NeighborOffsets =
        {
            1, -1, 324, -324, 18, -18,
            325, -323, 323, -325,
            19, -17, 17, -19,
            342, 306, -306, -342
        };

        // For each cube corner (bottom SW, SE, NE, NW, then top SW, SE, NE, NW),
        // these are its three face-neighbors and three edge-diagonal neighbors.
        // Its all-three-axis corner-diagonal neighbor is deliberately not sampled.
        private static readonly uint[] CornerNeighborhoodMasks =
        {
            (1u << 1) | (1u << 3) | (1u << 5) | (1u << 9)  | (1u << 13) | (1u << 17),
            (1u << 0) | (1u << 3) | (1u << 5) | (1u << 7)  | (1u << 11) | (1u << 17),
            (1u << 0) | (1u << 3) | (1u << 4) | (1u << 7)  | (1u << 10) | (1u << 16),
            (1u << 1) | (1u << 3) | (1u << 4) | (1u << 9)  | (1u << 12) | (1u << 16),
            (1u << 1) | (1u << 2) | (1u << 5) | (1u << 8)  | (1u << 13) | (1u << 15),
            (1u << 0) | (1u << 2) | (1u << 5) | (1u << 6)  | (1u << 11) | (1u << 15),
            (1u << 0) | (1u << 2) | (1u << 4) | (1u << 6)  | (1u << 10) | (1u << 14),
            (1u << 1) | (1u << 2) | (1u << 4) | (1u << 8)  | (1u << 12) | (1u << 14)
        };

        // Face order and corner order match ChunkMesher: +X, -X, +Y, -Y, +Z, -Z.
        private static readonly int[][] FaceCornerIndices =
        {
            new[] { 1, 5, 6, 2 },
            new[] { 3, 7, 4, 0 },
            new[] { 7, 6, 5, 4 },
            new[] { 0, 1, 2, 3 },
            new[] { 2, 6, 7, 3 },
            new[] { 0, 4, 5, 1 }
        };

private static readonly byte[] FaceProfileCombinationToHammerState =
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
        /// One four-bit corner-transition profile per cube face. Bits follow that
        /// face's FaceCornerIndices order. A valid cube corner has the same value
        /// on all three faces that meet there.
        /// </summary>
        public readonly struct VoxelFaceProfiles
        {
            public readonly byte PositiveX;
            public readonly byte NegativeX;
            public readonly byte PositiveY;
            public readonly byte NegativeY;
            public readonly byte PositiveZ;
            public readonly byte NegativeZ;

            public VoxelFaceProfiles(
                byte positiveX, byte negativeX,
                byte positiveY, byte negativeY,
                byte positiveZ, byte negativeZ)
            {
                PositiveX = (byte)(positiveX & 0x0F);
                NegativeX = (byte)(negativeX & 0x0F);
                PositiveY = (byte)(positiveY & 0x0F);
                NegativeY = (byte)(negativeY & 0x0F);
                PositiveZ = (byte)(positiveZ & 0x0F);
                NegativeZ = (byte)(negativeZ & 0x0F);
            }
        }

        // Precompute all six-face projections so classification allocates nothing.
        private static readonly VoxelFaceProfiles[] FaceProfileLookup =
            BuildFaceProfileLookup();

        public static int GetOccupancyIndex(int localX, int localY, int localZ)
        {
            int x = localX + 1;
            int y = localY + 1;
            int z = localZ + 1;
            return x + z * OccupancyGridSize + y * OccupancyGridSize * OccupancyGridSize;
        }

        public static VoxelFaceProfiles BuildFaceProfiles(
            byte[] occupancy, int x, int y, int z)
        {
            ValidateOccupancy(occupancy);
            uint neighborhood = BuildNeighborhoodSignature(occupancy, x, y, z);
            byte transitions = BuildCornerTransitionMask(neighborhood);
            return FaceProfileLookup[transitions];
        }

        public static VoxelHammerState ResolveHammerStateFromFaceProfiles(
            byte[] occupancy, int x, int y, int z)
        {
            ValidateOccupancy(occupancy);
            int center = GetOccupancyIndex(x, y, z);

            // Stage one: read only the six direct face neighbors. Most solid
            // interior cells, isolated cells, and unsupported layouts stop here.
            byte faceNeighbors = BuildFaceNeighborMask(occupancy, center);
            if (!IsFaceNeighborhoodCandidate(faceNeighbors))
                return VoxelHammerState.FullBlock;

            // Stage two: only a supported surface-transition candidate needs the
            // twelve edge-diagonal samples to choose its triangular face profiles.
            uint neighborhood = faceNeighbors;
            for (int bit = 6; bit < NeighborOffsets.Length; bit++)
            {
                if (occupancy[center + NeighborOffsets[bit]] != 0)
                    neighborhood |= 1u << bit;
            }

            byte transitions = BuildCornerTransitionMask(neighborhood);
            VoxelFaceProfiles profiles = FaceProfileLookup[transitions];
            return ResolveFaceProfiles(neighborhood, profiles);
        }

        private static VoxelFaceProfiles[] BuildFaceProfileLookup()
        {
            var profiles = new VoxelFaceProfiles[256];
            for (int cornerMask = 0; cornerMask < profiles.Length; cornerMask++)
            {
                profiles[cornerMask] = new VoxelFaceProfiles(
                    BuildFaceProfile((byte)cornerMask, 0),
                    BuildFaceProfile((byte)cornerMask, 1),
                    BuildFaceProfile((byte)cornerMask, 2),
                    BuildFaceProfile((byte)cornerMask, 3),
                    BuildFaceProfile((byte)cornerMask, 4),
                    BuildFaceProfile((byte)cornerMask, 5));
            }
            return profiles;
        }

        private static byte BuildFaceProfile(byte cornerMask, int face)
        {
            int[] corners = FaceCornerIndices[face];
            byte profile = 0;
            for (int localCorner = 0; localCorner < 4; localCorner++)
            {
                if ((cornerMask & (1 << corners[localCorner])) != 0)
                    profile |= (byte)(1 << localCorner);
            }
            return profile;
        }

        private static void ValidateOccupancy(byte[] occupancy)
        {
            if (occupancy == null || occupancy.Length < OccupancySampleCount)
                throw new ArgumentException(
                    "The occupancy halo must contain 18x18x18 samples.",
                    nameof(occupancy));
        }

        private static uint BuildNeighborhoodSignature(
            byte[] occupancy, int x, int y, int z)
        {
            int center = GetOccupancyIndex(x, y, z);
            uint signature = 0u;
            for (int bit = 0; bit < NeighborOffsets.Length; bit++)
            {
                if (occupancy[center + NeighborOffsets[bit]] != 0)
                    signature |= 1u << bit;
            }
            return signature;
        }

        private static byte BuildFaceNeighborMask(byte[] occupancy, int center)
        {
            byte mask = 0;
            for (int face = 0; face < 6; face++)
            {
                if (occupancy[center + NeighborOffsets[face]] != 0)
                    mask |= (byte)(1 << face);
            }
            return mask;
        }

        private static bool IsFaceNeighborhoodCandidate(byte faceNeighbors)
        {
            if (faceNeighbors == 0 || faceNeighbors == 0x3F)
                return false;

            int horizontalSupportCount =
                CountSetBits((uint)(faceNeighbors & 0x33));
            if (horizontalSupportCount == 0 || horizontalSupportCount == 4)
                return false;

            bool floorFacing =
                (faceNeighbors & (1 << 3)) != 0 &&
                (faceNeighbors & (1 << 2)) == 0;
            bool ceilingFacing =
                (faceNeighbors & (1 << 2)) != 0 &&
                (faceNeighbors & (1 << 3)) == 0;
            return floorFacing || ceilingFacing;
        }

        private static byte BuildCornerTransitionMask(uint neighborhood)
        {
            byte mask = 0;
            for (int corner = 0; corner < CornerNeighborhoodMasks.Length; corner++)
            {
                // At least five of the six known face/edge neighbors must be air.
                // The omitted corner-diagonal cell cannot create a false positive.
                uint nearbySolid = neighborhood & CornerNeighborhoodMasks[corner];
                if (CountSetBits(nearbySolid) <= 1)
                    mask |= (byte)(1 << corner);
            }
            return mask;
        }

        private static VoxelHammerState ResolveFaceProfiles(
            uint neighborhood, VoxelFaceProfiles profiles)
        {
            byte faceNeighbors = (byte)(neighborhood & 0x3F);

            // No face-adjacent support means an isolated block: keep all six
            // faces as a normal FullBlock rather than interpreting air as a cut.
            if (faceNeighbors == 0 || faceNeighbors == 0x3F)
                return VoxelHammerState.FullBlock;

            // A directional horizontal transition needs both solid and air faces.
            int horizontalSupportCount =
                CountSetBits((uint)(faceNeighbors & 0x33));
            if (horizontalSupportCount == 0 || horizontalSupportCount == 4)
                return VoxelHammerState.FullBlock;

            // The top face stores corners in reverse ring order (NW, NE, SE, SW).
            byte topProfile = ReverseNibble(profiles.PositiveY);
            byte bottomProfile = profiles.NegativeY;

            bool floorFacing =
                (faceNeighbors & (1 << 3)) != 0 && // -Y solid support
                (faceNeighbors & (1 << 2)) == 0;  // +Y exposed air
            bool ceilingFacing =
                (faceNeighbors & (1 << 2)) != 0 && // +Y solid support
                (faceNeighbors & (1 << 3)) == 0;  // -Y exposed air

            if (floorFacing)
            {
                if (bottomProfile != 0 || !IsSupportedSurfaceProfile(topProfile))
                    return VoxelHammerState.FullBlock;

                byte combination = (byte)(topProfile << 4);
                if (!ProfilesMatch(profiles, FaceProfileLookup[combination]))
                    return VoxelHammerState.FullBlock;

                return (VoxelHammerState)FaceProfileCombinationToHammerState[combination];
            }

            if (ceilingFacing)
            {
                if (topProfile != 0 || !IsSupportedSurfaceProfile(bottomProfile))
                    return VoxelHammerState.FullBlock;

                byte combination = bottomProfile;
                if (!ProfilesMatch(profiles, FaceProfileLookup[combination]))
                    return VoxelHammerState.FullBlock;

                return (VoxelHammerState)FaceProfileCombinationToHammerState[combination];
            }

            return VoxelHammerState.FullBlock;
        }

        private static bool ProfilesMatch(
            VoxelFaceProfiles actual, VoxelFaceProfiles expected)
        {
            return actual.PositiveX == expected.PositiveX &&
                   actual.NegativeX == expected.NegativeX &&
                   actual.PositiveY == expected.PositiveY &&
                   actual.NegativeY == expected.NegativeY &&
                   actual.PositiveZ == expected.PositiveZ &&
                   actual.NegativeZ == expected.NegativeZ;
        }

        private static bool IsSupportedSurfaceProfile(byte profile)
        {
            int count = CountSetBits(profile);
            return count >= 1 && count <= 3;
        }

        private static byte ReverseNibble(byte value)
        {
            value &= 0x0F;
            return (byte)(
                ((value & 0x01) << 3) |
                ((value & 0x02) << 1) |
                ((value & 0x04) >> 1) |
                ((value & 0x08) >> 3));
        }

        private static int CountSetBits(uint value)
        {
            value = value - ((value >> 1) & 0x55555555u);
            value = (value & 0x33333333u) + ((value >> 2) & 0x33333333u);
            value = (value + (value >> 4)) & 0x0F0F0F0Fu;
            value += value >> 8;
            value += value >> 16;
            return (int)(value & 0x3Fu);
        }

        public static VoxelHammerState ResolveHammerState(byte profileCombination) =>
            (VoxelHammerState)FaceProfileCombinationToHammerState[profileCombination];
    }
}
