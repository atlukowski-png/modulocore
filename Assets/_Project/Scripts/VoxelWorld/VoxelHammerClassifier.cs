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
    /// Vertices shared by fewer than five solid voxels set a bit in an 8-bit mask.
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


    /// <summary>
    /// Narrow, deterministic shape-transition overrides. Add each future edge case
    /// as a separate pattern here; keep the base eight-vertex lookup unchanged.
    /// </summary>
    public static class VoxelHammerTransitionRules
    {
        // Cardinal directions are ordered North, East, South, West.
        private static readonly int[] DirectionX = { 0, 1, 0, -1 };
        private static readonly int[] DirectionZ = { 1, 0, -1, 0 };

        // Literal 3x3x3 occupancy stencil. Index order is [Y layer, Z row, X column].
        // 0 = air, 1 = solid, 2 = wildcard.
        private static readonly byte[,,] FullBlockCornerOccupancyPattern =
            new byte[3, 3, 3]
            {
                {
                    { 1, 1, 2 },
                    { 1, 1, 1 },
                    { 2, 1, 1 }
                },
                {
                    { 1, 1, 1 },
                    { 1, 1, 1 },
                    { 0, 1, 1 }
                },
                {
                    { 2, 2, 2 },
                    { 0, 2, 2 },
                    { 2, 0, 2 }
                }
            };

        /// <summary>
        /// Matches the supplied FullBlock-centred occupancy pattern. Neighbor
        /// hammer states are deliberately ignored; occupancy identifies the two
        /// side cells and shared corner. All horizontal dihedral transforms and
        /// the vertical mirror for cave ceilings are tested.
        /// </summary>
        public static bool TryBuildFullBlockOccupancyCornerTransition(
            int centerX, int centerY, int centerZ,
            Func<int, int, int, bool> isSolid,
            Func<int, int, int, VoxelHammerState> getBaseState,
            Func<int, int, int, VoxelHammerState> getEffectiveState,
            out VoxelHammerState centerShape,
            out VoxelHammerState xNeighborShape,
            out VoxelHammerState zNeighborShape,
            out int xNeighborOffset,
            out int zNeighborOffset)
        {
            centerShape = VoxelHammerState.FullBlock;
            xNeighborShape = VoxelHammerState.FullBlock;
            zNeighborShape = VoxelHammerState.FullBlock;
            xNeighborOffset = 0;
            zNeighborOffset = 0;

            if (isSolid == null || getBaseState == null || getEffectiveState == null ||
                !isSolid(centerX, centerY, centerZ) ||
                getBaseState(centerX, centerY, centerZ) != VoxelHammerState.FullBlock)
                return false;

            bool found = false;
            bool matchedCeiling = false;
            int matchedDiagonalX = 0;
            int matchedDiagonalZ = 0;

            for (int verticalMirror = 0; verticalMirror < 2; verticalMirror++)
            for (int reflectX = 0; reflectX < 2; reflectX++)
            for (int rotation = 0; rotation < 4; rotation++)
            {
                bool ceiling = verticalMirror != 0;
                if (!MatchesFullBlockCornerOccupancyPattern(
                        centerX, centerY, centerZ, isSolid,
                        reflectX != 0, rotation, ceiling))
                    continue;

                TransformPatternOffset(-1, 1, reflectX != 0, rotation,
                    out int diagonalX, out int diagonalZ);

                // Floor version: above center must be air or a point triangle.
                // Ceiling mirror: below center must be air or a point triangle.
                int guardY = centerY + (ceiling ? -1 : 1);
                if (isSolid(centerX, guardY, centerZ) &&
                    !IsPointTriangle(getEffectiveState(centerX, guardY, centerZ), ceiling))
                    continue;

                if (found &&
                    (matchedCeiling != ceiling ||
                     matchedDiagonalX != diagonalX ||
                     matchedDiagonalZ != diagonalZ))
                {
                    // Wildcards can permit multiple transforms. Reject ambiguity
                    // rather than selecting one based on iteration order.
                    return false;
                }

                found = true;
                matchedCeiling = ceiling;
                matchedDiagonalX = diagonalX;
                matchedDiagonalZ = diagonalZ;
            }

            if (!found ||
                (matchedDiagonalX != -1 && matchedDiagonalX != 1) ||
                (matchedDiagonalZ != -1 && matchedDiagonalZ != 1))
                return false;

            int centerCornerX = matchedDiagonalX < 0 ? 0 : 1;
            int centerCornerZ = matchedDiagonalZ < 0 ? 0 : 1;
            int centerCorner = GetCornerIndex(centerCornerX, centerCornerZ);

            int xNeighborCorner = GetCornerIndex(
                matchedDiagonalX < 0 ? 1 : 0, centerCornerZ);
            int zNeighborCorner = GetCornerIndex(
                centerCornerX, matchedDiagonalZ < 0 ? 1 : 0);

            centerShape = GetInnerCornerState(matchedCeiling, centerCorner);
            xNeighborShape = GetOuterCornerState(matchedCeiling, xNeighborCorner);
            zNeighborShape = GetOuterCornerState(matchedCeiling, zNeighborCorner);
            xNeighborOffset = matchedDiagonalX;
            zNeighborOffset = matchedDiagonalZ;

            return centerShape != VoxelHammerState.FullBlock &&
                   xNeighborShape != VoxelHammerState.FullBlock &&
                   zNeighborShape != VoxelHammerState.FullBlock;
        }

        private static bool MatchesFullBlockCornerOccupancyPattern(
            int centerX, int centerY, int centerZ,
            Func<int, int, int, bool> isSolid,
            bool reflectX, int rotation, bool verticalMirror)
        {
            for (int sourceY = -1; sourceY <= 1; sourceY++)
            for (int sourceZ = -1; sourceZ <= 1; sourceZ++)
            for (int sourceX = -1; sourceX <= 1; sourceX++)
            {
                byte expected = FullBlockCornerOccupancyPattern[
                    sourceY + 1, sourceZ + 1, sourceX + 1];
                if (expected == 2)
                    continue;

                TransformPatternOffset(sourceX, sourceZ, reflectX, rotation,
                    out int offsetX, out int offsetZ);
                int offsetY = verticalMirror ? -sourceY : sourceY;
                bool solid = isSolid(
                    centerX + offsetX, centerY + offsetY, centerZ + offsetZ);

                if (expected == 1 ? !solid : solid)
                    return false;
            }

            return true;
        }

        private static void TransformPatternOffset(
            int sourceX, int sourceZ, bool reflectX, int rotation,
            out int transformedX, out int transformedZ)
        {
            int x = reflectX ? -sourceX : sourceX;
            int z = sourceZ;
            switch (rotation & 3)
            {
                case 0: transformedX = x;  transformedZ = z;  return;
                case 1: transformedX = -z; transformedZ = x;  return;
                case 2: transformedX = -x; transformedZ = -z; return;
                default: transformedX = z; transformedZ = -x; return;
            }
        }

        private static bool IsPointTriangle(VoxelHammerState state, bool ceiling)
        {
            int value = (byte)state;
            if (ceiling)
            {
                if (value >= (int)VoxelHammerState.RampCeilingOuterNorthEast &&
                    value <= (int)VoxelHammerState.RampCeilingOuterNorthWest)
                    return true;
                if (!VoxelHammerStateEncoding.IsPackedCeiling(state))
                    return false;
            }
            else
            {
                if (value >= (int)VoxelHammerState.RampOuterNorthEast &&
                    value <= (int)VoxelHammerState.RampOuterNorthWest)
                    return true;
                if (!VoxelHammerStateEncoding.IsPackedFloor(state))
                    return false;
            }

            VoxelHammerStateEncoding.Decode(
                state, out int sw, out int se, out int ne, out int nw);
            int zeroCount = (sw == 0 ? 1 : 0) + (se == 0 ? 1 : 0) +
                            (ne == 0 ? 1 : 0) + (nw == 0 ? 1 : 0);
            int fullCount = (sw == 2 ? 1 : 0) + (se == 2 ? 1 : 0) +
                            (ne == 2 ? 1 : 0) + (nw == 2 ? 1 : 0);
            int halfCount = (sw == 1 ? 1 : 0) + (se == 1 ? 1 : 0) +
                            (ne == 1 ? 1 : 0) + (nw == 1 ? 1 : 0);

            // A packed point triangle has one extreme corner and three at the
            // opposite extreme. Accept either polarity to account for ceiling encoding.
            return halfCount == 0 &&
                   ((zeroCount == 3 && fullCount == 1) ||
                    (zeroCount == 1 && fullCount == 3));
        }

        /// <summary>
        /// Matches an ascending three-cell corner sequence:
        /// A = exposed inner/L corner; B = solid cell beside A; C = cardinal
        /// ramp directly above B, rising in the A-to-B direction.
        ///
        /// A -> cardinal ramp; B -> inner/L corner; C -> outer/point triangle.
        /// This pattern is mirrored for cave ceilings.
        /// </summary>
        public static bool TryBuildAscendingCornerTransition(
            int anchorX, int anchorY, int anchorZ, int direction,
            Func<int, int, int, bool> isSolid,
            Func<int, int, int, VoxelHammerState> getBaseState,
            out VoxelHammerState anchorShape,
            out VoxelHammerState lowerShape,
            out VoxelHammerState upperShape)
        {
            anchorShape = VoxelHammerState.FullBlock;
            lowerShape = VoxelHammerState.FullBlock;
            upperShape = VoxelHammerState.FullBlock;

            if ((uint)direction >= 4u || isSolid == null || getBaseState == null)
                return false;

            int dx = DirectionX[direction];
            int dz = DirectionZ[direction];
            int lowerX = anchorX + dx;
            int lowerY = anchorY;
            int lowerZ = anchorZ + dz;
            int upperX = lowerX;
            int upperY = lowerY + 1;
            int upperZ = lowerZ;

            if (!isSolid(lowerX, lowerY, lowerZ) ||
                getBaseState(lowerX, lowerY, lowerZ) != VoxelHammerState.FullBlock)
                return false;

            VoxelHammerState anchorBase = getBaseState(anchorX, anchorY, anchorZ);
            VoxelHammerState upperBase = getBaseState(upperX, upperY, upperZ);

            if (!TryGetInnerCorner(anchorBase, out bool ceiling, out int anchorCorner) ||
                !TryGetCardinalRamp(upperBase, out bool upperCeiling, out int upperDirection) ||
                ceiling != upperCeiling || upperDirection != direction)
                return false;

            GetCornerCoordinates(anchorCorner, out int anchorCornerX, out int anchorCornerZ);
            if (!IsCornerOnDirectionEdge(anchorCornerX, anchorCornerZ, direction))
                return false;

            // Translate the shared A/B world vertex to B/C-local coordinates.
            int lowerCornerX = anchorCornerX - dx;
            int lowerCornerZ = anchorCornerZ - dz;
            if ((uint)lowerCornerX > 1u || (uint)lowerCornerZ > 1u)
                return false;

            int sharedCorner = GetCornerIndex(lowerCornerX, lowerCornerZ);
            int oppositeDirection = (direction + 2) & 3;

            anchorShape = GetCardinalRampState(ceiling, oppositeDirection);
            lowerShape = GetInnerCornerState(ceiling, sharedCorner);
            upperShape = GetOuterCornerState(ceiling, sharedCorner);
            return anchorShape != VoxelHammerState.FullBlock &&
                   lowerShape != VoxelHammerState.FullBlock &&
                   upperShape != VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// Matches two perpendicular cardinal ramps whose high edges both face the
        /// same exposed FullBlock. Both ramps become point/outer corners at the shared
        /// world vertex; the FullBlock becomes the matching inner/L corner.
        /// The same mapping is mirrored for cave ceilings.
        /// </summary>
        public static bool TryBuildTwoCardinalRampConvergence(
            int centerX, int centerY, int centerZ,
            int firstDirection, int secondDirection,
            Func<int, int, int, bool> isSolid,
            Func<int, int, int, VoxelHammerState> getBaseState,
            out VoxelHammerState centerShape,
            out VoxelHammerState firstRampShape,
            out VoxelHammerState secondRampShape)
        {
            centerShape = VoxelHammerState.FullBlock;
            firstRampShape = VoxelHammerState.FullBlock;
            secondRampShape = VoxelHammerState.FullBlock;

            if ((uint)firstDirection >= 4u ||
                (uint)secondDirection >= 4u ||
                firstDirection == secondDirection ||
                isSolid == null || getBaseState == null)
                return false;

            int directionDifference = Math.Abs(firstDirection - secondDirection);
            if (directionDifference != 1 && directionDifference != 3)
                return false;

            // The center is the junction FullBlock, not necessarily a classified
            // exposed floor/ceiling itself. Its two neighboring ramp states establish
            // the surface orientation. Requiring vertical exposure on the center
            // rejects valid wall-junction cases where it is enclosed above/below.
            if (!isSolid(centerX, centerY, centerZ) ||
                getBaseState(centerX, centerY, centerZ) != VoxelHammerState.FullBlock)
                return false;

            int firstDx = DirectionX[firstDirection];
            int firstDz = DirectionZ[firstDirection];
            int secondDx = DirectionX[secondDirection];
            int secondDz = DirectionZ[secondDirection];
            int firstX = centerX - firstDx;
            int firstZ = centerZ - firstDz;
            int secondX = centerX - secondDx;
            int secondZ = centerZ - secondDz;

            if (!isSolid(firstX, centerY, firstZ) ||
                !isSolid(secondX, centerY, secondZ) ||
                !TryGetCardinalRamp(
                    getBaseState(firstX, centerY, firstZ),
                    out bool firstCeiling, out int firstRampDirection) ||
                !TryGetCardinalRamp(
                    getBaseState(secondX, centerY, secondZ),
                    out bool secondCeiling, out int secondRampDirection) ||
                firstRampDirection != firstDirection ||
                secondRampDirection != secondDirection ||
                firstCeiling != secondCeiling)
                return false;

            bool ceiling = firstCeiling;

            // Incoming East meets the center's west edge; incoming North meets
            // the center's south edge. The perpendicular pair defines one corner.
            int centerCornerX =
                firstDirection == 1 || secondDirection == 1 ? 0 : 1;
            int centerCornerZ =
                firstDirection == 0 || secondDirection == 0 ? 0 : 1;
            int centerCorner = GetCornerIndex(centerCornerX, centerCornerZ);

            // Move the shared world-space vertex into each ramp's local coordinates.
            int firstCornerX = centerCornerX + firstDx;
            int firstCornerZ = centerCornerZ + firstDz;
            int secondCornerX = centerCornerX + secondDx;
            int secondCornerZ = centerCornerZ + secondDz;
            if ((uint)firstCornerX > 1u || (uint)firstCornerZ > 1u ||
                (uint)secondCornerX > 1u || (uint)secondCornerZ > 1u)
                return false;

            centerShape = GetInnerCornerState(ceiling, centerCorner);
            firstRampShape = GetOuterCornerState(
                ceiling, GetCornerIndex(firstCornerX, firstCornerZ));
            secondRampShape = GetOuterCornerState(
                ceiling, GetCornerIndex(secondCornerX, secondCornerZ));
            return centerShape != VoxelHammerState.FullBlock &&
                   firstRampShape != VoxelHammerState.FullBlock &&
                   secondRampShape != VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// Matches one cardinal ramp and one inner/L corner whose raised-facing
        /// directions converge on the same exposed FullBlock. Both neighbors become
        /// point/outer corners and the center becomes the shared inner/L corner.
        /// The mapping is mirrored for cave ceilings.
        /// </summary>
        public static bool TryBuildCardinalRampInnerCornerConvergence(
            int centerX, int centerY, int centerZ,
            int firstDirection, int secondDirection,
            bool rampOnFirstSide,
            Func<int, int, int, bool> isSolid,
            Func<int, int, int, VoxelHammerState> getBaseState,
            out VoxelHammerState centerShape,
            out VoxelHammerState firstNeighborShape,
            out VoxelHammerState secondNeighborShape)
        {
            centerShape = VoxelHammerState.FullBlock;
            firstNeighborShape = VoxelHammerState.FullBlock;
            secondNeighborShape = VoxelHammerState.FullBlock;

            if ((uint)firstDirection >= 4u ||
                (uint)secondDirection >= 4u ||
                firstDirection == secondDirection ||
                isSolid == null || getBaseState == null)
                return false;

            int directionDifference = Math.Abs(firstDirection - secondDirection);
            if (directionDifference != 1 && directionDifference != 3)
                return false;

            // The center is the solid FullBlock junction, not necessarily an exposed
            // floor/ceiling candidate. The two neighboring shapes define orientation.
            if (!isSolid(centerX, centerY, centerZ) ||
                getBaseState(centerX, centerY, centerZ) != VoxelHammerState.FullBlock)
                return false;

            int firstDx = DirectionX[firstDirection];
            int firstDz = DirectionZ[firstDirection];
            int secondDx = DirectionX[secondDirection];
            int secondDz = DirectionZ[secondDirection];
            int firstX = centerX - firstDx;
            int firstZ = centerZ - firstDz;
            int secondX = centerX - secondDx;
            int secondZ = centerZ - secondDz;

            if (!isSolid(firstX, centerY, firstZ) ||
                !isSolid(secondX, centerY, secondZ))
                return false;

            VoxelHammerState firstState = getBaseState(firstX, centerY, firstZ);
            VoxelHammerState secondState = getBaseState(secondX, centerY, secondZ);

            bool firstIsRamp = TryGetCardinalRamp(
                firstState, out bool firstRampCeiling, out int firstRampDirection);
            bool secondIsRamp = TryGetCardinalRamp(
                secondState, out bool secondRampCeiling, out int secondRampDirection);
            bool firstIsInner = TryGetInnerCorner(
                firstState, out bool firstInnerCeiling, out int firstInnerCorner);
            bool secondIsInner = TryGetInnerCorner(
                secondState, out bool secondInnerCeiling, out int secondInnerCorner);

            int centerCornerX =
                firstDirection == 1 || secondDirection == 1 ? 0 : 1;
            int centerCornerZ =
                firstDirection == 0 || secondDirection == 0 ? 0 : 1;
            int centerCorner = GetCornerIndex(centerCornerX, centerCornerZ);

            int firstCornerX = centerCornerX + firstDx;
            int firstCornerZ = centerCornerZ + firstDz;
            int secondCornerX = centerCornerX + secondDx;
            int secondCornerZ = centerCornerZ + secondDz;
            if ((uint)firstCornerX > 1u || (uint)firstCornerZ > 1u ||
                (uint)secondCornerX > 1u || (uint)secondCornerZ > 1u)
                return false;

            int firstSharedCorner = GetCornerIndex(firstCornerX, firstCornerZ);
            int secondSharedCorner = GetCornerIndex(secondCornerX, secondCornerZ);
            bool ceiling;

            if (rampOnFirstSide)
            {
                // Binary A: ramp -> FullBlock <- L.
                if (!firstIsRamp || firstIsInner ||
                    secondIsRamp || !secondIsInner ||
                    firstRampDirection != firstDirection ||
                    firstRampCeiling != secondInnerCeiling ||
                    secondInnerCorner != secondSharedCorner)
                    return false;
                ceiling = firstRampCeiling;
            }
            else
            {
                // Binary B: L -> FullBlock <- ramp.
                if (firstIsRamp || !firstIsInner ||
                    !secondIsRamp || secondIsInner ||
                    secondRampDirection != secondDirection ||
                    secondRampCeiling != firstInnerCeiling ||
                    firstInnerCorner != firstSharedCorner)
                    return false;
                ceiling = secondRampCeiling;
            }

            centerShape = GetInnerCornerState(ceiling, centerCorner);
            firstNeighborShape = GetOuterCornerState(ceiling, firstSharedCorner);
            secondNeighborShape = GetOuterCornerState(ceiling, secondSharedCorner);
            return centerShape != VoxelHammerState.FullBlock &&
                   firstNeighborShape != VoxelHammerState.FullBlock &&
                   secondNeighborShape != VoxelHammerState.FullBlock;
        }

        public static bool TryBuildDiagonal45Transition(
            int southWestX, int y, int southWestZ,
            bool lDiagonalSouthWestToNorthEast,
            Func<int, int, int, bool> isSolid,
            Func<int, int, int, VoxelHammerState> getBaseState,
            out VoxelHammerState southWestShape,
            out VoxelHammerState southEastShape,
            out VoxelHammerState northWestShape,
            out VoxelHammerState northEastShape)
        {
            southWestShape = VoxelHammerState.FullBlock;
            southEastShape = VoxelHammerState.FullBlock;
            northWestShape = VoxelHammerState.FullBlock;
            northEastShape = VoxelHammerState.FullBlock;

            if (isSolid == null || getBaseState == null)
                return false;

            int eastX = southWestX + 1;
            int northZ = southWestZ + 1;

            VoxelHammerState sw = getBaseState(southWestX, y, southWestZ);
            VoxelHammerState se = getBaseState(eastX, y, southWestZ);
            VoxelHammerState nw = getBaseState(southWestX, y, northZ);
            VoxelHammerState ne = getBaseState(eastX, y, northZ);

            // All four cells must belong to the same exposed floor or ceiling.
            if (!TryGetExposedSurfaceOrientation(
                    southWestX, y, southWestZ, isSolid, out bool ceiling) ||
                !TryGetExposedSurfaceOrientation(
                    eastX, y, southWestZ, isSolid, out bool seCeiling) ||
                !TryGetExposedSurfaceOrientation(
                    southWestX, y, northZ, isSolid, out bool nwCeiling) ||
                !TryGetExposedSurfaceOrientation(
                    eastX, y, northZ, isSolid, out bool neCeiling) ||
                ceiling != seCeiling || ceiling != nwCeiling || ceiling != neCeiling)
                return false;

            if (lDiagonalSouthWestToNorthEast)
            {
                // SW inner NE + NE inner SW meet at the center vertex.
                if (!IsInnerCornerAt(sw, ceiling, 6) ||
                    !IsInnerCornerAt(ne, ceiling, 4) ||
                    se != VoxelHammerState.FullBlock ||
                    nw != VoxelHammerState.FullBlock)
                    return false;

                southWestShape = GetOuterCornerState(ceiling, 6);
                northEastShape = GetOuterCornerState(ceiling, 4);
                southEastShape = GetInnerCornerState(ceiling, 7);
                northWestShape = GetInnerCornerState(ceiling, 5);
            }
            else
            {
                // SE inner NW + NW inner SE meet at the center vertex.
                if (!IsInnerCornerAt(se, ceiling, 7) ||
                    !IsInnerCornerAt(nw, ceiling, 5) ||
                    sw != VoxelHammerState.FullBlock ||
                    ne != VoxelHammerState.FullBlock)
                    return false;

                southEastShape = GetOuterCornerState(ceiling, 7);
                northWestShape = GetOuterCornerState(ceiling, 5);
                southWestShape = GetInnerCornerState(ceiling, 6);
                northEastShape = GetInnerCornerState(ceiling, 4);
            }

            return true;
        }

        private static bool TryGetExposedSurfaceOrientation(
            int x, int y, int z,
            Func<int, int, int, bool> isSolid,
            out bool ceiling)
        {
            ceiling = false;
            if (!isSolid(x, y, z))
                return false;

            bool above = isSolid(x, y + 1, z);
            bool below = isSolid(x, y - 1, z);
            if (above == below)
                return false;

            ceiling = above;
            return true;
        }

        private static bool IsInnerCornerAt(
            VoxelHammerState state, bool expectedCeiling, int expectedCorner)
        {
            return TryGetInnerCorner(state, out bool ceiling, out int corner) &&
                   ceiling == expectedCeiling &&
                   corner == expectedCorner;
        }

        public static bool IsFloorOrCeilingInnerCorner(VoxelHammerState state)
        {
            int value = (byte)state;
            return (value >= (int)VoxelHammerState.RampInnerNorthEast &&
                    value <= (int)VoxelHammerState.RampInnerNorthWest) ||
                   (value >= (int)VoxelHammerState.RampCeilingInnerNorthEast &&
                    value <= (int)VoxelHammerState.RampCeilingInnerNorthWest);
        }

        private static bool TryGetInnerCorner(
            VoxelHammerState state, out bool ceiling, out int cornerIndex)
        {
            ceiling = false;
            switch (state)
            {
                case VoxelHammerState.RampInnerNorthEast: cornerIndex = 6; return true;
                case VoxelHammerState.RampInnerSouthEast: cornerIndex = 5; return true;
                case VoxelHammerState.RampInnerSouthWest: cornerIndex = 4; return true;
                case VoxelHammerState.RampInnerNorthWest: cornerIndex = 7; return true;
                case VoxelHammerState.RampCeilingInnerNorthEast: ceiling = true; cornerIndex = 6; return true;
                case VoxelHammerState.RampCeilingInnerSouthEast: ceiling = true; cornerIndex = 5; return true;
                case VoxelHammerState.RampCeilingInnerSouthWest: ceiling = true; cornerIndex = 4; return true;
                case VoxelHammerState.RampCeilingInnerNorthWest: ceiling = true; cornerIndex = 7; return true;
                default: cornerIndex = -1; return false;
            }
        }

        private static bool TryGetCardinalRamp(
            VoxelHammerState state, out bool ceiling, out int direction)
        {
            ceiling = false;
            switch (state)
            {
                case VoxelHammerState.RampNorth: direction = 0; return true;
                case VoxelHammerState.RampEast: direction = 1; return true;
                case VoxelHammerState.RampSouth: direction = 2; return true;
                case VoxelHammerState.RampWest: direction = 3; return true;
                case VoxelHammerState.RampCeilingNorth: ceiling = true; direction = 0; return true;
                case VoxelHammerState.RampCeilingEast: ceiling = true; direction = 1; return true;
                case VoxelHammerState.RampCeilingSouth: ceiling = true; direction = 2; return true;
                case VoxelHammerState.RampCeilingWest: ceiling = true; direction = 3; return true;
                default: direction = -1; return false;
            }
        }

        private static bool IsCornerOnDirectionEdge(int x, int z, int direction)
        {
            switch (direction)
            {
                case 0: return z == 1;
                case 1: return x == 1;
                case 2: return z == 0;
                default: return x == 0;
            }
        }

        private static void GetCornerCoordinates(int cornerIndex, out int x, out int z)
        {
            switch (cornerIndex)
            {
                case 4: x = 0; z = 0; return;
                case 5: x = 1; z = 0; return;
                case 6: x = 1; z = 1; return;
                default: x = 0; z = 1; return;
            }
        }

        private static int GetCornerIndex(int x, int z)
        {
            if (z == 0) return x == 0 ? 4 : 5;
            return x == 0 ? 7 : 6;
        }

        private static VoxelHammerState GetCardinalRampState(bool ceiling, int direction)
        {
            return (VoxelHammerState)((ceiling ? 7 : 3) + direction);
        }

        private static VoxelHammerState GetInnerCornerState(bool ceiling, int cornerIndex)
        {
            if (ceiling)
            {
                switch (cornerIndex)
                {
                    case 4: return VoxelHammerState.RampCeilingInnerSouthWest;
                    case 5: return VoxelHammerState.RampCeilingInnerSouthEast;
                    case 6: return VoxelHammerState.RampCeilingInnerNorthEast;
                    default: return VoxelHammerState.RampCeilingInnerNorthWest;
                }
            }

            switch (cornerIndex)
            {
                case 4: return VoxelHammerState.RampInnerSouthWest;
                case 5: return VoxelHammerState.RampInnerSouthEast;
                case 6: return VoxelHammerState.RampInnerNorthEast;
                default: return VoxelHammerState.RampInnerNorthWest;
            }
        }

        private static VoxelHammerState GetOuterCornerState(bool ceiling, int cornerIndex)
        {
            if (ceiling)
            {
                switch (cornerIndex)
                {
                    case 4: return VoxelHammerState.RampCeilingOuterNorthEast;
                    case 5: return VoxelHammerState.RampCeilingOuterNorthWest;
                    case 6: return VoxelHammerState.RampCeilingOuterSouthWest;
                    default: return VoxelHammerState.RampCeilingOuterSouthEast;
                }
            }

            switch (cornerIndex)
            {
                case 4: return VoxelHammerState.RampOuterNorthEast;
                case 5: return VoxelHammerState.RampOuterNorthWest;
                case 6: return VoxelHammerState.RampOuterSouthWest;
                default: return VoxelHammerState.RampOuterSouthEast;
            }
        }
    }
}
