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
            for (int i = 0; i < CardinalDirections.Length; i++)
            {
                Vector3Int direction = CardinalDirections[i];
                if (VoxelConstants.IsSolid(sampleWorldVoxel(position + direction)))
                    continue;

                if (openCount == 0) openA = direction;
                else if (openCount == 1) openB = direction;
                openCount++;
            }

            // A bounded diagonal notch defines an inner corner even when one
            // of the other two cardinal sides is also open. Test it before the
            // one-sided wedge and two-sided outer-corner fallbacks.
            if (TryClassifyInnerCorner(
                    position, sampleWorldVoxel, ceiling, out VoxelHammerState innerState))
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
            if (sampleWorldVoxel == null)
                throw new ArgumentNullException(nameof(sampleWorldVoxel));

            state = VoxelHammerState.FullBlock;
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(position)))
                return false;

            int holeCount = 0;
            Vector3Int holeA = default;
            Vector3Int holeB = default;
            Vector3Int surfaceDiagonalOffset = ceiling ? Down : Up;
            CountDiagonalHole(position, North, East, surfaceDiagonalOffset, sampleWorldVoxel,
                ref holeCount, ref holeA, ref holeB);
            CountDiagonalHole(position, East, South, surfaceDiagonalOffset, sampleWorldVoxel,
                ref holeCount, ref holeA, ref holeB);
            CountDiagonalHole(position, South, West, surfaceDiagonalOffset, sampleWorldVoxel,
                ref holeCount, ref holeA, ref holeB);
            CountDiagonalHole(position, West, North, surfaceDiagonalOffset, sampleWorldVoxel,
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
            Vector3Int surfaceDiagonalOffset,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            ref int holeCount,
            ref Vector3Int holeA,
            ref Vector3Int holeB)
        {
            // A missing diagonal is an inner-corner candidate only when
            // both cardinal voxels that border that diagonal are occupied.
            // The two opposite cardinal directions are deliberately irrelevant.
            Vector3Int diagonalOffset = first + second;
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(position + first)) ||
                !VoxelConstants.IsSolid(sampleWorldVoxel(position + second)) ||
                VoxelConstants.IsSolid(sampleWorldVoxel(position + diagonalOffset)) ||
                // The cut corner must be clear through the entire exposed-side
                // 2x2 patch. The diagonal cell alone is not enough: either
                // cardinal side-neighbor in the next layer can still occupy
                // part of the bevel and make the inner corner intersect solid.
                VoxelConstants.IsSolid(sampleWorldVoxel(
                    position + first + surfaceDiagonalOffset)) ||
                VoxelConstants.IsSolid(sampleWorldVoxel(
                    position + second + surfaceDiagonalOffset)) ||
                VoxelConstants.IsSolid(sampleWorldVoxel(
                    position + diagonalOffset + surfaceDiagonalOffset)))
                return;

            holeCount++;
            holeA = first;
            holeB = second;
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
        public static byte GetKeptVertexMask(VoxelHammerState state)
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
            byte keptVertices = GetKeptVertexMask(state);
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

            return faceMask;
        }

        public static int CountFaceCorners(byte faceMask)
        {
            int count = 0;
            for (int bit = 0; bit < 4; bit++)
                if ((faceMask & (1 << bit)) != 0)
                    count++;
            return count;
        }

        public static bool IsCeilingFacing(VoxelHammerState state)
        {
            if (VoxelHammerStateEncoding.IsPackedCeiling(state) ||
                state == VoxelHammerState.HalfSlabTop)
                return true;

            return TryGetRuleShape(
                state, out _, out _, out _, out bool ceiling) && ceiling;
        }
    }
}
