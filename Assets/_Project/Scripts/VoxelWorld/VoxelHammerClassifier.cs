using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Per-voxel hammer classification based on the original terrain occupancy.
    /// The direction convention matches the reference rules: North is -Z,
    /// East is +X, South is +Z, West is -X, and Y is up.
    /// </summary>
    public static class VoxelHammerClassifier
    {
        private enum RuleShapeKind : byte
        {
            Wedge,
            OuterCorner,
            InnerCorner
        }

        private static readonly Vector3Int Up = Vector3Int.up;
        private static readonly Vector3Int Down = Vector3Int.down;
        private static readonly Vector3Int North = new Vector3Int(0, 0, -1);
        private static readonly Vector3Int East = new Vector3Int(1, 0, 0);
        private static readonly Vector3Int South = new Vector3Int(0, 0, 1);
        private static readonly Vector3Int West = new Vector3Int(-1, 0, 0);
        private static readonly Vector3Int[] CardinalDirections = { North, East, South, West };

        // Hammer geometry is immutable for each state. Build its vertex and face
        // masks once instead of reconstructing them for every voxel/face during
        // chunk classification, exposure rollback, and meshing.
        private static readonly byte[] KeptVertexMaskByState = BuildKeptVertexMaskCache();
        private static readonly byte[,] FaceCornerMaskByState = BuildFaceCornerMaskCache();
        private static readonly byte[] FaceCornerCountByMask =
        {
            0, 1, 1, 2,
            1, 2, 2, 3,
            1, 2, 2, 3,
            2, 3, 3, 4
        };
        private static readonly bool[] CeilingFacingByState = BuildCeilingFacingCache();

        /// <summary>
        /// Implements the reference base_state rules. The sampler must report
        /// original voxel occupancy and must not inspect already-hammered geometry.
        /// </summary>
        public static VoxelHammerState ClassifyBaseState(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            if (sampleWorldVoxel == null)
                throw new ArgumentNullException(nameof(sampleWorldVoxel));

            if (!VoxelConstants.IsSolid(sampleWorldVoxel(position)))
                return VoxelHammerState.FullBlock;

            bool above = VoxelConstants.IsSolid(sampleWorldVoxel(position + Up));
            bool below = VoxelConstants.IsSolid(sampleWorldVoxel(position + Down));

            // Both solid: buried/wall voxel. Both air: isolated or one-thick layer.
            if (above == below)
                return VoxelHammerState.FullBlock;

            bool ceiling = !below;
            int openCount = 0;
            Vector3Int openA = default;
            Vector3Int openB = default;
            byte cardinalSolidMask = 0;
            for (int i = 0; i < CardinalDirections.Length; i++)
            {
                Vector3Int direction = CardinalDirections[i];
                if (VoxelConstants.IsSolid(sampleWorldVoxel(position + direction)))
                {
                    cardinalSolidMask |= (byte)(1 << i);
                    continue;
                }

                if (openCount == 0) openA = direction;
                else if (openCount == 1) openB = direction;
                openCount++;
            }

            // Reuse the four cardinal occupancy samples already collected above.
            // The inner-corner test previously sampled these same neighbors again
            // for each of the four diagonal pairs.
            if (TryClassifyInnerCornerFromCardinalMask(
                    position, sampleWorldVoxel, null, ceiling, cardinalSolidMask,
                    out VoxelHammerState innerState))
                return innerState;

            if (openCount == 1)
                return GetWedgeState(openA, ceiling);

            if (openCount == 2 && Dot(openA, openB) == 0)
                return GetOuterCornerState(openA, openB, ceiling);

            return VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// Finds the single diagonal air notch bounded by its two cardinal
        /// neighbors. The other two cardinal sides do not constrain an inner
        /// corner and may be either solid or open.
        /// </summary>
        public static bool TryClassifyInnerCorner(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            bool ceiling,
            out VoxelHammerState state)
        {
            return TryClassifyInnerCorner(
                position, sampleWorldVoxel, null, ceiling, out state);
        }

        /// <summary>
        /// Shape-aware inner-corner classification. Neighbor cells are tested at
        /// the exact shared cube vertex, so a ramp or corner only counts as solid
        /// when its retained mesh actually reaches that vertex.
        /// </summary>
        public static bool TryClassifyInnerCorner(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            bool ceiling,
            out VoxelHammerState state)
        {
            if (sampleWorldVoxel == null)
                throw new ArgumentNullException(nameof(sampleWorldVoxel));

            state = VoxelHammerState.FullBlock;
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(position)))
                return false;

            byte cardinalSolidMask = 0;
            for (int i = 0; i < CardinalDirections.Length; i++)
            {
                if (VoxelConstants.IsSolid(sampleWorldVoxel(position + CardinalDirections[i])))
                    cardinalSolidMask |= (byte)(1 << i);
            }

            return TryClassifyInnerCornerFromCardinalMask(
                position, sampleWorldVoxel, sampleWorldHammerState, ceiling,
                cardinalSolidMask, out state);
        }

        private static bool TryClassifyInnerCornerFromCardinalMask(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            bool ceiling,
            byte cardinalSolidMask,
            out VoxelHammerState state)
        {
            state = VoxelHammerState.FullBlock;
            int holeCount = 0;
            Vector3Int holeA = default;
            Vector3Int holeB = default;
            Vector3Int surfaceDiagonalOffset = ceiling ? Down : Up;

            CountDiagonalHole(position, North, East,
                (cardinalSolidMask & 0x1) != 0, (cardinalSolidMask & 0x2) != 0,
                surfaceDiagonalOffset, ceiling, sampleWorldVoxel, sampleWorldHammerState,
                ref holeCount, ref holeA, ref holeB);
            if (holeCount > 1)
                return false;

            CountDiagonalHole(position, East, South,
                (cardinalSolidMask & 0x2) != 0, (cardinalSolidMask & 0x4) != 0,
                surfaceDiagonalOffset, ceiling, sampleWorldVoxel, sampleWorldHammerState,
                ref holeCount, ref holeA, ref holeB);
            if (holeCount > 1)
                return false;

            CountDiagonalHole(position, South, West,
                (cardinalSolidMask & 0x4) != 0, (cardinalSolidMask & 0x8) != 0,
                surfaceDiagonalOffset, ceiling, sampleWorldVoxel, sampleWorldHammerState,
                ref holeCount, ref holeA, ref holeB);
            if (holeCount > 1)
                return false;

            CountDiagonalHole(position, West, North,
                (cardinalSolidMask & 0x8) != 0, (cardinalSolidMask & 0x1) != 0,
                surfaceDiagonalOffset, ceiling, sampleWorldVoxel, sampleWorldHammerState,
                ref holeCount, ref holeA, ref holeB);

            if (holeCount != 1)
                return false;

            state = GetInnerCornerState(holeA, holeB, ceiling);
            return state != VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// True only for the four-point tetrahedral corner ("point triangle")
        /// geometry. Cardinal ramps and seven-corner inner corners do not qualify.
        /// </summary>
        public static bool IsPointTriangleState(VoxelHammerState state)
        {
            if (VoxelHammerStateEncoding.IsPackedFloor(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                return (sw == 2 ? 1 : 0) + (se == 2 ? 1 : 0) +
                       (ne == 2 ? 1 : 0) + (nw == 2 ? 1 : 0) == 1;
            }

            if (VoxelHammerStateEncoding.IsPackedCeiling(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                return (sw == 0 ? 1 : 0) + (se == 0 ? 1 : 0) +
                       (ne == 0 ? 1 : 0) + (nw == 0 ? 1 : 0) == 1;
            }

            switch (state)
            {
                case VoxelHammerState.RampOuterNorthEast:
                case VoxelHammerState.RampOuterSouthEast:
                case VoxelHammerState.RampOuterSouthWest:
                case VoxelHammerState.RampOuterNorthWest:
                case VoxelHammerState.RampCeilingOuterNorthEast:
                case VoxelHammerState.RampCeilingOuterSouthEast:
                case VoxelHammerState.RampCeilingOuterSouthWest:
                case VoxelHammerState.RampCeilingOuterNorthWest:
                    return true;
                default:
                    return false;
            }
        }

        private static void CountDiagonalHole(
            Vector3Int position,
            Vector3Int first,
            Vector3Int second,
            bool firstCardinalSolid,
            bool secondCardinalSolid,
            Vector3Int surfaceDiagonalOffset,
            bool ceiling,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            ref int holeCount,
            ref Vector3Int holeA,
            ref Vector3Int holeB)
        {
            // All tests are made at the same world-space corner, but with the
            // corresponding local vertex in each neighboring voxel.
            Vector3Int diagonalOffset = first + second;
            Vector3Int firstCellCorner = new Vector3Int(
                second.x - first.x, 0, second.z - first.z);
            Vector3Int secondCellCorner = new Vector3Int(
                first.x - second.x, 0, first.z - second.z);
            Vector3Int diagonalCellCorner = new Vector3Int(
                -first.x - second.x, 0, -first.z - second.z);

            // The two cardinal neighbors must be occupied, but do not require
            // either one's individual mesh to retain this exact vertex here.
            // Their occupancy was sampled once by the caller and is passed in.
            // Actual shared-face coverage is validated symmetrically later.
            if (!firstCardinalSolid || !secondCardinalSolid)
                return;

            // The diagonal opening must remain clear at the shared corner. A
            // shaped diagonal neighbor counts only if its mesh actually reaches it.
            bool sameLayerUpperCorner = !ceiling;
            if (IsShapeCornerOccupied(
                    position + diagonalOffset, diagonalCellCorner, sameLayerUpperCorner,
                    sampleWorldVoxel, sampleWorldHammerState))
                return;

            // The matching corner in the layer across the exposed face must also
            // be clear. A shaped neighbor blocks this only if its mesh retains
            // the exact shared vertex; full blocks always block it.
            bool exposedLayerUpperCorner = ceiling;
            if (IsShapeCornerOccupied(
                    position + first + surfaceDiagonalOffset, firstCellCorner,
                    exposedLayerUpperCorner, sampleWorldVoxel, sampleWorldHammerState) ||
                IsShapeCornerOccupied(
                    position + second + surfaceDiagonalOffset, secondCellCorner,
                    exposedLayerUpperCorner, sampleWorldVoxel, sampleWorldHammerState) ||
                IsShapeCornerOccupied(
                    position + diagonalOffset + surfaceDiagonalOffset, diagonalCellCorner,
                    exposedLayerUpperCorner, sampleWorldVoxel, sampleWorldHammerState))
                return;

            holeCount++;
            holeA = first;
            holeB = second;
        }

        private static bool IsShapeCornerOccupied(
            Vector3Int cellPosition,
            Vector3Int horizontalCornerDirection,
            bool upperCorner,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(cellPosition)))
                return false;

            // Keep the old conservative behavior for callers that supply raw
            // occupancy only. The world pipeline supplies resolved hammer states.
            if (sampleWorldHammerState == null)
                return true;

            int vertexIndex =
                (horizontalCornerDirection.x > 0 ? 1 : 0) |
                (upperCorner ? 1 << 1 : 0) |
                (horizontalCornerDirection.z > 0 ? 1 << 2 : 0);
            byte keptVertices = GetKeptVertexMask(sampleWorldHammerState(cellPosition));
            return (keptVertices & (1 << vertexIndex)) != 0;
        }

        private static int Dot(Vector3Int a, Vector3Int b) =>
            a.x * b.x + a.y * b.y + a.z * b.z;

        private static bool IsPair(
            Vector3Int a, Vector3Int b, Vector3Int first, Vector3Int second) =>
            (a == first && b == second) || (a == second && b == first);

        private static VoxelHammerState GetWedgeState(
            Vector3Int openSide, bool ceiling)
        {
            // Ramp enum directions describe the high edge in Unity's +Z North
            // convention. The reference's open side is the opposite edge.
            // Floor ramps rise away from the open side. A ceiling ramp is
            // the vertical inverse: its underside rises toward the open side,
            // so its high-edge enum direction is the opposite of the floor state.
            if (openSide == North)
                return ceiling ? VoxelHammerState.RampCeilingSouth : VoxelHammerState.RampNorth;
            if (openSide == East)
                return ceiling ? VoxelHammerState.RampCeilingEast : VoxelHammerState.RampWest;
            if (openSide == South)
                return ceiling ? VoxelHammerState.RampCeilingNorth : VoxelHammerState.RampSouth;
            if (openSide == West)
                return ceiling ? VoxelHammerState.RampCeilingWest : VoxelHammerState.RampEast;
            return VoxelHammerState.FullBlock;
        }

        private static VoxelHammerState GetOuterCornerState(
            Vector3Int first, Vector3Int second, bool ceiling)
        {
            // The reference uses North=-Z. Translate its open-side pair to the
            // existing enum's +Z North naming without mirroring the geometry.
            if (IsPair(first, second, North, East))
                return ceiling
                    ? VoxelHammerState.RampCeilingOuterSouthEast
                    : VoxelHammerState.RampOuterSouthEast;
            if (IsPair(first, second, East, South))
                return ceiling
                    ? VoxelHammerState.RampCeilingOuterNorthEast
                    : VoxelHammerState.RampOuterNorthEast;
            if (IsPair(first, second, South, West))
                return ceiling
                    ? VoxelHammerState.RampCeilingOuterNorthWest
                    : VoxelHammerState.RampOuterNorthWest;
            if (IsPair(first, second, West, North))
                return ceiling
                    ? VoxelHammerState.RampCeilingOuterSouthWest
                    : VoxelHammerState.RampOuterSouthWest;
            return VoxelHammerState.FullBlock;
        }

        private static VoxelHammerState GetInnerCornerState(
            Vector3Int first, Vector3Int second, bool ceiling)
        {
            if (IsPair(first, second, North, East))
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerSouthEast
                    : VoxelHammerState.RampInnerSouthEast;
            if (IsPair(first, second, East, South))
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerNorthEast
                    : VoxelHammerState.RampInnerNorthEast;
            if (IsPair(first, second, South, West))
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerNorthWest
                    : VoxelHammerState.RampInnerNorthWest;
            if (IsPair(first, second, West, North))
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerSouthWest
                    : VoxelHammerState.RampInnerSouthWest;
            return VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// Returns the original cube-corner vertices retained by a hammer state.
        /// Vertex index bits are X=1, Y=2, Z=4; zero is the negative side.
        /// </summary>
        /// <summary>
        /// Returns the original cube-corner vertices retained by a hammer state.
        /// Vertex index bits are X=1, Y=2, Z=4; zero is the negative side.
        /// </summary>
        public static byte GetKeptVertexMask(VoxelHammerState state)
        {
            int stateIndex = (byte)state;
            return (uint)stateIndex < (uint)KeptVertexMaskByState.Length
                ? KeptVertexMaskByState[stateIndex]
                : byte.MaxValue;
        }

        private static byte ComputeKeptVertexMask(VoxelHammerState state)
        {
            if (state == VoxelHammerState.FullBlock)
                return byte.MaxValue;

            // Half slabs retain only the cube-corner ring on their outer side.
            // Their side faces therefore cannot fully cover a three-corner face.
            if (state == VoxelHammerState.HalfSlabBottom)
                return 0x33; // bottom SW, SE, NE, NW
            if (state == VoxelHammerState.HalfSlabTop)
                return 0xCC; // top SW, SE, NE, NW

            if (VoxelHammerStateEncoding.IsPackedFloor(state) ||
                VoxelHammerStateEncoding.IsPackedCeiling(state))
                return GetPackedKeptVertexMask(state);

            if (!TryGetRuleShape(
                    state, out RuleShapeKind kind,
                    out Vector3Int first, out Vector3Int second,
                    out bool ceiling))
                return byte.MaxValue;

            byte kept = 0;
            for (int z = 0; z <= 1; z++)
            for (int y = 0; y <= 1; y++)
            for (int x = 0; x <= 1; x++)
            {
                int signedX = x == 1 ? 1 : -1;
                int signedY = y == 1 ? 1 : -1;
                int signedZ = z == 1 ? 1 : -1;
                bool onFirst = signedX * first.x + signedZ * first.z == 1;
                bool onSecond = signedX * second.x + signedZ * second.z == 1;
                bool keep;

                switch (kind)
                {
                    case RuleShapeKind.Wedge:
                        keep = !(y == 1 && onFirst);
                        break;
                    case RuleShapeKind.InnerCorner:
                        keep = !(y == 1 && onFirst && onSecond);
                        break;
                    default:
                        keep = y == 1
                            ? !(onFirst || onSecond)
                            : !(onFirst && onSecond);
                        break;
                }

                if (!keep)
                    continue;

                int finalY = ceiling ? 1 - y : y;
                int vertexIndex = x | (finalY << 1) | (z << 2);
                kept |= (byte)(1 << vertexIndex);
            }

            return kept;
        }

        private static byte GetPackedKeptVertexMask(VoxelHammerState state)
        {
            VoxelHammerStateEncoding.Decode(
                state, out int sw, out int se, out int ne, out int nw);
            bool ceiling = VoxelHammerStateEncoding.IsPackedCeiling(state);
            byte kept = 0;

            AddPackedCorner(ref kept, 0, 0, sw, ceiling);
            AddPackedCorner(ref kept, 1, 0, se, ceiling);
            AddPackedCorner(ref kept, 1, 1, ne, ceiling);
            AddPackedCorner(ref kept, 0, 1, nw, ceiling);
            return kept;
        }

        private static void AddPackedCorner(
            ref byte kept, int x, int z, int encodedHeight, bool ceiling)
        {
            int bottomIndex = x | (z << 2);
            int topIndex = bottomIndex | (1 << 1);
            if (ceiling)
            {
                kept |= (byte)(1 << topIndex);
                if (encodedHeight == 0)
                    kept |= (byte)(1 << bottomIndex);
            }
            else
            {
                kept |= (byte)(1 << bottomIndex);
                if (encodedHeight == 2)
                    kept |= (byte)(1 << topIndex);
            }
        }

        private static bool TryGetRuleShape(
            VoxelHammerState state,
            out RuleShapeKind kind,
            out Vector3Int first,
            out Vector3Int second,
            out bool ceiling)
        {
            ceiling = false;

            switch (state)
            {
                // Cardinal enum names describe the high edge. The corresponding
                // open side is the opposite direction in the reference rules.
                case VoxelHammerState.RampNorth: kind = RuleShapeKind.Wedge; first = North; second = default; return true;
                case VoxelHammerState.RampEast: kind = RuleShapeKind.Wedge; first = West; second = default; return true;
                case VoxelHammerState.RampSouth: kind = RuleShapeKind.Wedge; first = South; second = default; return true;
                case VoxelHammerState.RampWest: kind = RuleShapeKind.Wedge; first = East; second = default; return true;
                // Ceiling ramp geometry collapses its bottom edge on the
                // enum's high-edge side, so its face mask uses that same side.
                case VoxelHammerState.RampCeilingNorth: kind = RuleShapeKind.Wedge; first = South; second = default; ceiling = true; return true;
                case VoxelHammerState.RampCeilingEast: kind = RuleShapeKind.Wedge; first = East; second = default; ceiling = true; return true;
                case VoxelHammerState.RampCeilingSouth: kind = RuleShapeKind.Wedge; first = North; second = default; ceiling = true; return true;
                case VoxelHammerState.RampCeilingWest: kind = RuleShapeKind.Wedge; first = West; second = default; ceiling = true; return true;

                // Unity enum suffixes use North=+Z; the rule directions use North=-Z.
                case VoxelHammerState.RampInnerNorthEast: kind = RuleShapeKind.InnerCorner; first = South; second = East; return true;
                case VoxelHammerState.RampInnerSouthEast: kind = RuleShapeKind.InnerCorner; first = North; second = East; return true;
                case VoxelHammerState.RampInnerSouthWest: kind = RuleShapeKind.InnerCorner; first = North; second = West; return true;
                case VoxelHammerState.RampInnerNorthWest: kind = RuleShapeKind.InnerCorner; first = South; second = West; return true;
                case VoxelHammerState.RampOuterNorthEast: kind = RuleShapeKind.OuterCorner; first = South; second = East; return true;
                case VoxelHammerState.RampOuterSouthEast: kind = RuleShapeKind.OuterCorner; first = North; second = East; return true;
                case VoxelHammerState.RampOuterSouthWest: kind = RuleShapeKind.OuterCorner; first = North; second = West; return true;
                case VoxelHammerState.RampOuterNorthWest: kind = RuleShapeKind.OuterCorner; first = South; second = West; return true;

                case VoxelHammerState.RampCeilingInnerNorthEast: kind = RuleShapeKind.InnerCorner; first = South; second = East; ceiling = true; return true;
                case VoxelHammerState.RampCeilingInnerSouthEast: kind = RuleShapeKind.InnerCorner; first = North; second = East; ceiling = true; return true;
                case VoxelHammerState.RampCeilingInnerSouthWest: kind = RuleShapeKind.InnerCorner; first = North; second = West; ceiling = true; return true;
                case VoxelHammerState.RampCeilingInnerNorthWest: kind = RuleShapeKind.InnerCorner; first = South; second = West; ceiling = true; return true;
                case VoxelHammerState.RampCeilingOuterNorthEast: kind = RuleShapeKind.OuterCorner; first = South; second = East; ceiling = true; return true;
                case VoxelHammerState.RampCeilingOuterSouthEast: kind = RuleShapeKind.OuterCorner; first = North; second = East; ceiling = true; return true;
                case VoxelHammerState.RampCeilingOuterSouthWest: kind = RuleShapeKind.OuterCorner; first = North; second = West; ceiling = true; return true;
                case VoxelHammerState.RampCeilingOuterNorthWest: kind = RuleShapeKind.OuterCorner; first = South; second = West; ceiling = true; return true;

                default:
                    kind = RuleShapeKind.Wedge;
                    first = second = default;
                    return false;
            }
        }

        /// <summary>
        /// Returns a four-bit coverage mask for one axis-aligned cube face. The
        /// projected coordinates use ascending remaining axes, so a face and its
        /// opposite neighbor can be compared directly in their shared plane.
        /// </summary>
        public static byte GetFaceCornerMask(
            VoxelHammerState state, Vector3Int direction)
        {
            int axis = direction.x != 0 ? 0 : direction.y != 0 ? 1 : direction.z != 0 ? 2 : -1;
            if (axis < 0)
                return 0;

            int expected = direction.x + direction.y + direction.z > 0 ? 1 : 0;
            int stateIndex = (byte)state;
            if ((uint)stateIndex >= (uint)VoxelHammerState.Count)
                stateIndex = (int)VoxelHammerState.FullBlock;

            return FaceCornerMaskByState[stateIndex, axis * 2 + expected];
        }

        public static int CountFaceCorners(byte faceMask) =>
            FaceCornerCountByMask[faceMask & 0x0F];

        public static bool IsCeilingFacing(VoxelHammerState state)
        {
            int stateIndex = (byte)state;
            return (uint)stateIndex < (uint)CeilingFacingByState.Length &&
                   CeilingFacingByState[stateIndex];
        }

        private static byte[] BuildKeptVertexMaskCache()
        {
            var masks = new byte[(int)VoxelHammerState.Count];
            for (int state = 0; state < masks.Length; state++)
                masks[state] = ComputeKeptVertexMask((VoxelHammerState)state);
            return masks;
        }

        private static byte[,] BuildFaceCornerMaskCache()
        {
            var masks = new byte[(int)VoxelHammerState.Count, 6];
            for (int state = 0; state < masks.GetLength(0); state++)
            {
                byte keptVertices = KeptVertexMaskByState[state];
                for (int axis = 0; axis < 3; axis++)
                for (int expected = 0; expected <= 1; expected++)
                {
                    byte faceMask = 0;
                    for (int vertex = 0; vertex < 8; vertex++)
                    {
                        if ((keptVertices & (1 << vertex)) == 0)
                            continue;

                        int x = vertex & 1;
                        int y = (vertex >> 1) & 1;
                        int z = (vertex >> 2) & 1;
                        int normalCoordinate = axis == 0 ? x : axis == 1 ? y : z;
                        if (normalCoordinate != expected)
                            continue;

                        int firstProjected = axis == 0 ? y : x;
                        int secondProjected = axis == 2 ? y : z;
                        int projectedIndex = firstProjected | (secondProjected << 1);
                        faceMask |= (byte)(1 << projectedIndex);
                    }

                    masks[state, axis * 2 + expected] = faceMask;
                }
            }

            return masks;
        }

        private static bool[] BuildCeilingFacingCache()
        {
            var facing = new bool[(int)VoxelHammerState.Count];
            for (int state = 0; state < facing.Length; state++)
            {
                VoxelHammerState hammerState = (VoxelHammerState)state;
                facing[state] =
                    VoxelHammerStateEncoding.IsPackedCeiling(hammerState) ||
                    hammerState == VoxelHammerState.HalfSlabTop ||
                    (TryGetRuleShape(
                        hammerState, out _, out _, out _, out bool ceiling) && ceiling);
            }

            return facing;
        }
    }
}
