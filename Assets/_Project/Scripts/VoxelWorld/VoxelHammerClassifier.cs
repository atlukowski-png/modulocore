using System;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Per-voxel face-profile classifier. Six direct face neighbors determine
    /// whether a side is Air or Solid. Twelve edge-diagonal neighbors determine
    /// whether a transition is needed along each cube edge. The two faces meeting
    /// at an edge must agree before that edge can collapse into a ramp triangle.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        public const int OccupancyGridSize = VoxelConstants.ChunkSize + 2;
        public const int OccupancySampleCount =
            OccupancyGridSize * OccupancyGridSize * OccupancyGridSize;

        // Signature bits 0..5: +X, -X, +Y, -Y, +Z, -Z.
        // Bits 6..17: XY (++,+-,-+,--), XZ (++,+-,-+,--), YZ (++,+-,-+,--).
        // Offsets use the 18x18x18 occupancy-halo layout.
        private static readonly int[] NeighborOffsets =
        {
            1, -1, 324, -324, 18, -18,
            325, -323, 323, -325,
            19, -17, 17, -19,
            342, 306, -306, -342
        };

        // Cube edges are numbered as follows:
        // 0: 0-1, 1: 3-2, 2: 4-5, 3: 7-6,
        // 4: 0-4, 5: 1-5, 6: 3-7, 7: 2-6,
        // 8: 0-3, 9: 1-2, 10: 4-7, 11: 5-6.
        // Each edge is shared by exactly two faces. Its edge-diagonal cell is
        // one of the twelve diagonal occupancy samples.
        private static readonly byte[] EdgeFaceA =
            { 3, 3, 2, 2, 1, 0, 1, 0, 1, 0, 1, 0 };
        private static readonly byte[] EdgeFaceB =
            { 5, 4, 5, 4, 5, 5, 4, 4, 3, 3, 2, 2 };
        private static readonly byte[] EdgeDiagonalBit =
            { 17, 16, 15, 14, 13, 11, 12, 10, 9, 7, 8, 6 };

        // The edge's local bit position in the four-edge profile for each face.
        private static readonly byte[] EdgeFaceALocalBit =
            { 0, 2, 2, 0, 2, 0, 0, 2, 3, 3, 1, 1 };
        private static readonly byte[] EdgeFaceBLocalBit =
            { 3, 3, 1, 1, 0, 2, 2, 0, 3, 1, 3, 1 };

        // Face order matches ChunkMesher: +X, -X, +Y, -Y, +Z, -Z.
        // Each four-bit profile follows that face's perimeter edge order.
        private static readonly byte[][] FaceEdgeIndices =
        {
            new byte[] { 5, 11, 7, 9 },
            new byte[] { 6, 10, 4, 8 },
            new byte[] { 3, 11, 2, 10 },
            new byte[] { 0, 9, 1, 8 },
            new byte[] { 7, 3, 6, 1 },
            new byte[] { 4, 2, 5, 0 }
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
        /// Four-bit transition-edge profile for each cube face. A face whose
        /// direct neighbor is Air must have profile zero: it remains a full quad.
        /// A solid-facing face can request a transition along an edge when the
        /// edge-diagonal voxel outside that face is Air. Both faces sharing that
        /// cube edge must request the same transition.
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

            public byte GetProfile(int face)
            {
                switch (face)
                {
                    case 0: return PositiveX;
                    case 1: return NegativeX;
                    case 2: return PositiveY;
                    case 3: return NegativeY;
                    case 4: return PositiveZ;
                    case 5: return NegativeZ;
                    default: throw new ArgumentOutOfRangeException(nameof(face));
                }
            }
        }

        /// <summary>
        /// Coordinates are local voxel coordinates -1 through 16. The halo
        /// covers every face and edge-diagonal neighbor at chunk boundaries.
        /// </summary>
        public static int GetOccupancyIndex(int localX, int localY, int localZ)
        {
            int x = localX + 1;
            int y = localY + 1;
            int z = localZ + 1;
            return x + z * OccupancyGridSize + y * OccupancyGridSize * OccupancyGridSize;
        }

        /// <summary>
        /// Build the six face profiles directly from occupancy. If neighboring
        /// faces disagree about an edge transition, the returned profiles expose
        /// that disagreement and the resolver rejects the combination.
        /// </summary>
        public static VoxelFaceProfiles BuildFaceProfiles(
            byte[] occupancy, int x, int y, int z)
        {
            ValidateOccupancy(occupancy);
            uint neighborhood = BuildNeighborhoodSignature(occupancy, x, y, z);
            BuildFaceProfiles(neighborhood, out VoxelFaceProfiles profiles, out _);
            return profiles;
        }

        /// <summary>
        /// Resolve one solid voxel. The six face neighbors are read first; most
        /// interior or unsupported cells stop there. Only a supported floor or
        /// ceiling candidate reads the twelve edge-diagonal neighbors.
        /// </summary>
        public static VoxelHammerState ResolveHammerStateFromFaceProfiles(
            byte[] occupancy, int x, int y, int z)
        {
            ValidateOccupancy(occupancy);
            int center = GetOccupancyIndex(x, y, z);
            byte faceNeighbors = BuildFaceNeighborMask(occupancy, center);
            if (!IsFaceNeighborhoodCandidate(faceNeighbors))
                return VoxelHammerState.FullBlock;

            uint neighborhood = faceNeighbors;
            for (int bit = 6; bit < NeighborOffsets.Length; bit++)
            {
                if (occupancy[center + NeighborOffsets[bit]] != 0)
                    neighborhood |= 1u << bit;
            }

            if (!BuildFaceProfiles(
                    neighborhood,
                    out VoxelFaceProfiles profiles,
                    out ushort transitioningEdges))
                return VoxelHammerState.FullBlock;

            return ResolveFaceProfiles(faceNeighbors, profiles, transitioningEdges);
        }

        private static bool BuildFaceProfiles(
            uint neighborhood,
            out VoxelFaceProfiles profiles,
            out ushort transitioningEdges)
        {
            byte positiveX = 0;
            byte negativeX = 0;
            byte positiveY = 0;
            byte negativeY = 0;
            byte positiveZ = 0;
            byte negativeZ = 0;
            transitioningEdges = 0;
            bool consistent = true;

            for (int edge = 0; edge < EdgeFaceA.Length; edge++)
            {
                int faceA = EdgeFaceA[edge];
                int faceB = EdgeFaceB[edge];
                bool faceASolid = (neighborhood & (1u << faceA)) != 0;
                bool faceBSolid = (neighborhood & (1u << faceB)) != 0;
                bool diagonalAir =
                    (neighborhood & (1u << EdgeDiagonalBit[edge])) == 0;

                // A solid-facing face requests a transition at this edge when
                // the edge-diagonal cell is Air. An Air-facing face always asks
                // for a full quad, so it cannot request a triangular cut here.
                bool requestA = faceASolid && diagonalAir;
                bool requestB = faceBSolid && diagonalAir;
                if (requestA != requestB)
                {
                    consistent = false;
                    continue;
                }

                if (!requestA)
                    continue;

                transitioningEdges |= (ushort)(1 << edge);
                SetFaceProfileBit(
                    faceA, EdgeFaceALocalBit[edge],
                    ref positiveX, ref negativeX,
                    ref positiveY, ref negativeY,
                    ref positiveZ, ref negativeZ);
                SetFaceProfileBit(
                    faceB, EdgeFaceBLocalBit[edge],
                    ref positiveX, ref negativeX,
                    ref positiveY, ref negativeY,
                    ref positiveZ, ref negativeZ);
            }

            profiles = new VoxelFaceProfiles(
                positiveX, negativeX, positiveY,
                negativeY, positiveZ, negativeZ);
            return consistent;
        }

        private static void SetFaceProfileBit(
            int face, int localBit,
            ref byte positiveX, ref byte negativeX,
            ref byte positiveY, ref byte negativeY,
            ref byte positiveZ, ref byte negativeZ)
        {
            byte bit = (byte)(1 << localBit);
            switch (face)
            {
                case 0: positiveX |= bit; break;
                case 1: negativeX |= bit; break;
                case 2: positiveY |= bit; break;
                case 3: negativeY |= bit; break;
                case 4: positiveZ |= bit; break;
                case 5: negativeZ |= bit; break;
            }
        }

        private static bool IsFaceNeighborhoodCandidate(byte faceNeighbors)
        {
            if (faceNeighbors == 0 || faceNeighbors == 0x3F)
                return false;

            bool floorFacing =
                (faceNeighbors & (1 << 3)) != 0 &&
                (faceNeighbors & (1 << 2)) == 0;
            bool ceilingFacing =
                (faceNeighbors & (1 << 2)) != 0 &&
                (faceNeighbors & (1 << 3)) == 0;
            if (!floorFacing && !ceilingFacing)
                return false;

            // A vertical transition edge is shared by one X face and one Z
            // face. At least one solid neighbor on each axis is required.
            bool hasSolidX = (faceNeighbors & 0x03) != 0;
            bool hasSolidZ = (faceNeighbors & 0x30) != 0;
            return hasSolidX && hasSolidZ;
        }

        private static VoxelHammerState ResolveFaceProfiles(
            byte faceNeighbors,
            VoxelFaceProfiles profiles,
            ushort transitioningEdges)
        {
            bool floorFacing =
                (faceNeighbors & (1 << 3)) != 0 &&
                (faceNeighbors & (1 << 2)) == 0;
            bool ceilingFacing =
                (faceNeighbors & (1 << 2)) != 0 &&
                (faceNeighbors & (1 << 3)) == 0;
            if (!floorFacing && !ceilingFacing)
                return VoxelHammerState.FullBlock;

            // Confirm that both incident faces carry the same profile bit for
            // every cube edge. This keeps the six face profiles watertight.
            for (int edge = 0; edge < EdgeFaceA.Length; edge++)
            {
                bool profileA =
                    (profiles.GetProfile(EdgeFaceA[edge]) &
                     (1 << EdgeFaceALocalBit[edge])) != 0;
                bool profileB =
                    (profiles.GetProfile(EdgeFaceB[edge]) &
                     (1 << EdgeFaceBLocalBit[edge])) != 0;
                if (profileA != profileB)
                    return VoxelHammerState.FullBlock;
            }

            // Existing generated packed shapes collapse only the four vertical
            // cube edges 0-4, 1-5, 2-6, and 3-7. Any horizontal-edge request
            // (top/bottom perimeter) is unsupported and safely stays FullBlock.
            const ushort verticalEdgeMask =
                (1 << 4) | (1 << 5) | (1 << 6) | (1 << 7);
            if ((transitioningEdges & ~verticalEdgeMask) != 0)
                return VoxelHammerState.FullBlock;

            // Edge IDs map to the surface-corner order SW, SE, NE, NW:
            // edge 0-4 -> SW, 1-5 -> SE, 2-6 -> NE, 3-7 -> NW.
            byte surfaceProfile = 0;
            if ((transitioningEdges & (1 << 4)) != 0) surfaceProfile |= 1 << 0;
            if ((transitioningEdges & (1 << 5)) != 0) surfaceProfile |= 1 << 1;
            if ((transitioningEdges & (1 << 7)) != 0) surfaceProfile |= 1 << 2;
            if ((transitioningEdges & (1 << 6)) != 0) surfaceProfile |= 1 << 3;

            int count = CountSetBits(surfaceProfile);
            if (count < 1 || count > 3)
                return VoxelHammerState.FullBlock;

            byte lookupIndex = floorFacing
                ? (byte)(surfaceProfile << 4)
                : surfaceProfile;
            VoxelHammerState state =
                (VoxelHammerState)FaceProfileCombinationToHammerState[lookupIndex];

            // Unsupported patterns, including opposite-only and unconnected
            // transitions, remain FullBlock through the baked lookup.
            return state;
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

        private static uint BuildNeighborhoodSignature(byte[] occupancy, int x, int y, int z)
        {
            int center = GetOccupancyIndex(x, y, z);
            uint signature = BuildFaceNeighborMask(occupancy, center);
            for (int bit = 6; bit < NeighborOffsets.Length; bit++)
            {
                if (occupancy[center + NeighborOffsets[bit]] != 0)
                    signature |= 1u << bit;
            }
            return signature;
        }

        private static void ValidateOccupancy(byte[] occupancy)
        {
            if (occupancy == null || occupancy.Length < OccupancySampleCount)
                throw new ArgumentException(
                    "The occupancy halo must contain 18x18x18 samples.",
                    nameof(occupancy));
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
