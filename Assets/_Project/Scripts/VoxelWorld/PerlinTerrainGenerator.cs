using UnityEngine;

namespace Reclaim.VoxelWorld
{
    public enum TerrainBiome : byte
    {
        Plains = 0,
        Mountains = 1,
        Ocean = 2,
        River = 3
    }

    /// <summary>
    /// Seeded biome terrain. Plains average at voxel Y=15 (the build plane is Y=16),
    /// mountain ridges rise above the plains, and oceans/rivers fill to a common waterline.
    /// </summary>
    public sealed class PerlinTerrainGenerator
    {
        public const int SeaLevel = 15;

        private readonly int _seed;
        private readonly float _noiseScale;
        private readonly int _baseHeight;
        private readonly int _heightRange;
        private readonly int _spawnX;
        private readonly int _spawnZ;

        public PerlinTerrainGenerator(
            int seed,
            float noiseScale = 0.045f,
            int baseHeight = 15,
            int heightRange = 2,
            int spawnX = 32,
            int spawnZ = 32)
        {
            _seed = seed;
            _noiseScale = Mathf.Max(0.001f, noiseScale);
            _baseHeight = baseHeight;
            _heightRange = Mathf.Clamp(heightRange, 1, 5);
            _spawnX = spawnX;
            _spawnZ = spawnZ;
        }

        public TerrainBiome GetBiome(int worldX, int worldZ)
        {
            int dx = worldX - _spawnX;
            int dz = worldZ - _spawnZ;

            // Keep the initial reclamation site buildable and mostly level.
            if (dx * dx + dz * dz <= 40 * 40)
                return TerrainBiome.Plains;

            float continental = Mathf.PerlinNoise(
                (worldX + _seed * 11.73f) * 0.00135f,
                (worldZ - _seed * 7.91f) * 0.00135f);
            if (continental > 0.715f)
                return TerrainBiome.Ocean;

            float mountainField = Mathf.PerlinNoise(
                (worldX - _seed * 5.37f) * 0.0032f,
                (worldZ + _seed * 9.17f) * 0.0032f);
            if (mountainField > 0.705f && continental < 0.70f)
                return TerrainBiome.Mountains;

            // Warp a lower-frequency noise contour into sinuous connected river channels.
            float warpX = (Mathf.PerlinNoise(
                (worldX + _seed * 2.9f) * 0.0014f,
                (worldZ - _seed * 4.1f) * 0.0014f) - 0.5f) * 36f;
            float warpZ = (Mathf.PerlinNoise(
                (worldX - _seed * 3.7f) * 0.0014f,
                (worldZ + _seed * 6.3f) * 0.0014f) - 0.5f) * 36f;
            float riverField = Mathf.PerlinNoise(
                (worldX + warpX + _seed * 1.13f) * 0.0052f,
                (worldZ + warpZ - _seed * 1.71f) * 0.0052f);
            if (Mathf.Abs(riverField - 0.5f) < 0.018f)
                return TerrainBiome.River;

            return TerrainBiome.Plains;
        }

        public int GetSurfaceHeight(int worldX, int worldZ)
        {
            int spawnDx = worldX - _spawnX;
            int spawnDz = worldZ - _spawnZ;
            if (spawnDx * spawnDx + spawnDz * spawnDz <= 40 * 40)
                return _baseHeight;

            TerrainBiome biome = GetBiome(worldX, worldZ);
            float broad = Mathf.PerlinNoise(
                (worldX + _seed * 0.173f) * Mathf.Max(0.002f, _noiseScale * 0.35f),
                (worldZ + _seed * 0.317f) * Mathf.Max(0.002f, _noiseScale * 0.35f));
            float detail = Mathf.PerlinNoise(
                (worldX - _seed * 0.53f) * 0.018f,
                (worldZ + _seed * 0.41f) * 0.018f);

            switch (biome)
            {
                case TerrainBiome.Mountains:
                {
                    float mountainField = Mathf.PerlinNoise(
                        (worldX - _seed * 5.37f) * 0.0032f,
                        (worldZ + _seed * 9.17f) * 0.0032f);
                    float ridge = Mathf.InverseLerp(0.69f, 0.99f, mountainField);
                    float peaks = Mathf.Pow(Mathf.Clamp01(ridge), 1.7f) * 22f;
                    float shoulders = detail * 4f;
                    return _baseHeight + 5 + Mathf.RoundToInt(peaks + shoulders);
                }
                case TerrainBiome.Ocean:
                    return _baseHeight - 8 + Mathf.FloorToInt(broad * 4f);
                case TerrainBiome.River:
                    return _baseHeight - 4 + Mathf.FloorToInt(detail * 3f);
                default:
                    int variation = Mathf.RoundToInt((broad - 0.5f) * _heightRange);
                    return _baseHeight + variation;
            }
        }

        /// <summary>
        /// Classifies only exact, non-overlapping neighborhood patterns.
        /// Floors inspect the air band at the voxel's own Y; cave ceilings inspect
        /// the mirrored air band immediately below the ceiling block.
        /// </summary>
        public VoxelHammerState GetHammerState(
            int worldX, int worldY, int worldZ,
            System.Func<int, int, int, VoxelType> sampleVoxel = null)
        {
            if (sampleVoxel == null)
                sampleVoxel = Sample;

            VoxelType current = sampleVoxel(worldX, worldY, worldZ);
            if (!VoxelConstants.IsSolid(current))
                return VoxelHammerState.FullBlock;

            TerrainBiome biome = GetBiome(worldX, worldZ);
            if (biome == TerrainBiome.Ocean || biome == TerrainBiome.River)
                return VoxelHammerState.FullBlock;

            bool aboveSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY + 1, worldZ));
            bool belowSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY - 1, worldZ));
            bool floorSurface = !aboveSolid && belowSolid;
            bool caveCeiling = !belowSolid && aboveSolid;
            if (!floorSurface && !caveCeiling)
                return VoxelHammerState.FullBlock;

            int airBandY = caveCeiling ? worldY - 1 : worldY;
            int airMask = BuildAirMask(worldX, airBandY, worldZ, sampleVoxel);

            // Exterior corner: precisely three air cells in an L:
            // one diagonal and its two neighboring cardinal cells. The other five
            // horizontal neighbors are solid. This is tested before any ramp rule.
            if (TryGetExactCornerState(airMask, caveCeiling, out VoxelHammerState corner))
                return corner;

            // Interior corner: exactly one diagonal air cell and seven solid neighbors.
            if (TryGetExactInteriorCornerState(airMask, caveCeiling, out corner))
                return corner;

            // Straight ramp: precisely one cardinal air cell and the two diagonals
            // beside it. The remaining five horizontal neighbors must all be solid.
            // The three open cells must be a supported one-voxel landing strip.
            if (TryGetExactEdgeAirSide(airMask, out int airSide) &&
                HasFlatOneVoxelLanding(worldX, worldY, worldZ, airSide, caveCeiling, sampleVoxel))
            {
                int highSide = OppositeCardinal(airSide);
                return GetDirectionalRamp(highSide, caveCeiling);
            }

            // With no cardinal neighbors, supported floors become bottom slabs and
            // supported cave ceilings become top slabs.
            int cardinalSolidMask = BuildCardinalSolidMask(
                worldX, airBandY, worldZ, sampleVoxel);
            if (cardinalSolidMask == 0)
                return caveCeiling
                    ? VoxelHammerState.HalfSlabTop
                    : VoxelHammerState.HalfSlabBottom;

            return VoxelHammerState.FullBlock;
        }

        // Eight-bit mask around the voxel:
        // N=1, E=2, S=4, W=8, NE=16, SE=32, SW=64, NW=128.
        private static int BuildAirMask(
            int worldX, int worldY, int worldZ,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int mask = 0;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ + 1))) mask |= 1;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX + 1, worldY, worldZ))) mask |= 2;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ - 1))) mask |= 4;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX - 1, worldY, worldZ))) mask |= 8;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX + 1, worldY, worldZ + 1))) mask |= 16;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX + 1, worldY, worldZ - 1))) mask |= 32;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX - 1, worldY, worldZ - 1))) mask |= 64;
            if (!VoxelConstants.IsSolid(sampleVoxel(worldX - 1, worldY, worldZ + 1))) mask |= 128;
            return mask;
        }

        private static int BuildCardinalSolidMask(
            int worldX, int worldY, int worldZ,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int mask = 0;
            if (VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ + 1))) mask |= 1;
            if (VoxelConstants.IsSolid(sampleVoxel(worldX + 1, worldY, worldZ))) mask |= 2;
            if (VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ - 1))) mask |= 4;
            if (VoxelConstants.IsSolid(sampleVoxel(worldX - 1, worldY, worldZ))) mask |= 8;
            return mask;
        }

        private static bool TryGetExactCornerState(
            int airMask, bool ceiling, out VoxelHammerState state)
        {
            switch (airMask)
            {
                // Exterior: one diagonal and its two adjacent cardinal air cells.
                case 19:  state = ceiling ? VoxelHammerState.RampCeilingOuterNorthEast : VoxelHammerState.RampOuterNorthEast; return true;
                case 38:  state = ceiling ? VoxelHammerState.RampCeilingOuterSouthEast : VoxelHammerState.RampOuterSouthEast; return true;
                case 76:  state = ceiling ? VoxelHammerState.RampCeilingOuterSouthWest : VoxelHammerState.RampOuterSouthWest; return true;
                case 137: state = ceiling ? VoxelHammerState.RampCeilingOuterNorthWest : VoxelHammerState.RampOuterNorthWest; return true;
                default:
                    state = VoxelHammerState.FullBlock;
                    return false;
            }
        }

        private static bool TryGetExactInteriorCornerState(
            int airMask, bool ceiling, out VoxelHammerState state)
        {
            switch (airMask)
            {
                // Interior: one diagonal air cell; the other seven neighbors are solid.
                case 16: state = ceiling ? VoxelHammerState.RampCeilingInnerNorthEast : VoxelHammerState.RampInnerNorthEast; return true;
                case 32: state = ceiling ? VoxelHammerState.RampCeilingInnerSouthEast : VoxelHammerState.RampInnerSouthEast; return true;
                case 64: state = ceiling ? VoxelHammerState.RampCeilingInnerSouthWest : VoxelHammerState.RampInnerSouthWest; return true;
                case 128: state = ceiling ? VoxelHammerState.RampCeilingInnerNorthWest : VoxelHammerState.RampInnerNorthWest; return true;
                default:
                    state = VoxelHammerState.FullBlock;
                    return false;
            }
        }

        private static bool TryGetExactEdgeAirSide(int airMask, out int side)
        {
            switch (airMask)
            {
                case 145: side = 0; return true; // North + NE + NW
                case 50:  side = 1; return true; // East + NE + SE
                case 100: side = 2; return true; // South + SE + SW
                case 200: side = 3; return true; // West + SW + NW
                default:
                    side = -1;
                    return false;
            }
        }

        private static bool HasFlatOneVoxelLanding(
            int worldX, int worldY, int worldZ, int airSide, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int[,] offsets = GetEdgeOffsets(airSide);
            int landingY = ceiling ? worldY + 1 : worldY - 1;
            for (int i = 0; i < 3; i++)
            {
                int x = worldX + offsets[i, 0];
                int z = worldZ + offsets[i, 1];

                if (!HasOneStepSupportAt(x, z, worldY, ceiling, sampleVoxel))
                    return false;

                // Reject a ramp if any cell in its landing strip would itself be a ramp.
                if (WouldBeRampCandidate(x, landingY, z, ceiling, sampleVoxel))
                    return false;
            }

            return true;
        }

        private static bool WouldBeRampCandidate(
            int worldX, int worldY, int worldZ, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            bool aboveSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY + 1, worldZ));
            bool belowSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY - 1, worldZ));
            if (ceiling ? (belowSolid || !aboveSolid) : (aboveSolid || !belowSolid))
                return false;

            int airBandY = ceiling ? worldY - 1 : worldY;
            int mask = BuildAirMask(worldX, airBandY, worldZ, sampleVoxel);
            if (!TryGetExactEdgeAirSide(mask, out int side))
                return false;

            int[,] offsets = GetEdgeOffsets(side);
            for (int i = 0; i < 3; i++)
            {
                int x = worldX + offsets[i, 0];
                int z = worldZ + offsets[i, 1];
                if (!HasOneStepSupportAt(x, z, worldY, ceiling, sampleVoxel))
                    return false;
            }

            return true;
        }

        private static bool HasOneStepSupportAt(
            int worldX, int worldZ, int worldY, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            if (!ceiling)
            {
                // Floor landing cell is solid at y-1, open at y, and has no overhang at y+1.
                return VoxelConstants.IsSolid(sampleVoxel(worldX, worldY - 1, worldZ)) &&
                       !VoxelConstants.IsSolid(sampleVoxel(worldX, worldY + 1, worldZ));
            }

            // Ceiling landing cell is open at y and solid at y+1.
            return !VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ)) &&
                   VoxelConstants.IsSolid(sampleVoxel(worldX, worldY + 1, worldZ));
        }

        private static int[,] GetEdgeOffsets(int side)
        {
            switch (side)
            {
                case 0: return new[,] { { 0, 1 }, { 1, 1 }, { -1, 1 } }; // North row
                case 1: return new[,] { { 1, 0 }, { 1, 1 }, { 1, -1 } }; // East row
                case 2: return new[,] { { 0, -1 }, { 1, -1 }, { -1, -1 } }; // South row
                default: return new[,] { { -1, 0 }, { -1, -1 }, { -1, 1 } }; // West row
            }
        }

        private static int OppositeCardinal(int side) => (side + 2) & 3;

        private static VoxelHammerState GetDirectionalRamp(int highSide, bool ceiling)
        {
            if (ceiling)
            {
                switch (highSide)
                {
                    case 0: return VoxelHammerState.RampCeilingNorth;
                    case 1: return VoxelHammerState.RampCeilingEast;
                    case 2: return VoxelHammerState.RampCeilingSouth;
                    default: return VoxelHammerState.RampCeilingWest;
                }
            }

            switch (highSide)
            {
                case 0: return VoxelHammerState.RampNorth;
                case 1: return VoxelHammerState.RampEast;
                case 2: return VoxelHammerState.RampSouth;
                default: return VoxelHammerState.RampWest;
            }
        }

        public VoxelType Sample(int worldX, int worldY, int worldZ)
        {
            TerrainBiome biome = GetBiome(worldX, worldZ);
            int surfaceHeight = GetSurfaceHeight(worldX, worldZ);

            if (worldY > surfaceHeight)
            {
                if ((biome == TerrainBiome.Ocean || biome == TerrainBiome.River) &&
                    worldY <= SeaLevel)
                    return VoxelType.Water;

                return VoxelType.Air;
            }

            float dx = (worldX - _spawnX) / 14f;
            float dz = (worldZ - _spawnZ) / 14f;
            float dy = (worldY + 24f) / 5.5f;
            float chamberShape = dx * dx + dz * dz + dy * dy;

            if (worldY >= -30 && worldY <= -18 && chamberShape < 1f)
            {
                float caveNoise = Mathf.PerlinNoise(
                    (worldX + _seed * 0.11f) * 0.13f,
                    (worldZ - _seed * 0.07f) * 0.13f);
                if (caveNoise > 0.29f)
                    return VoxelType.Air;
            }

            if (worldY == surfaceHeight)
            {
                switch (biome)
                {
                    case TerrainBiome.Plains:
                        return VoxelType.Grass;
                    case TerrainBiome.Ocean:
                        return VoxelType.Sand;
                    case TerrainBiome.River:
                        return VoxelType.Gravel;
                    case TerrainBiome.Mountains:
                        return VoxelType.NaturalStone;
                }
            }

            if (biome == TerrainBiome.Mountains)
                return worldY <= -9 ? VoxelType.DeepRock : VoxelType.NaturalStone;

            if (biome == TerrainBiome.Ocean || biome == TerrainBiome.River)
            {
                if (worldY >= surfaceHeight - 2)
                    return biome == TerrainBiome.Ocean ? VoxelType.Sand : VoxelType.Gravel;
            }
            else if (worldY >= surfaceHeight - 2)
            {
                return VoxelType.Dirt;
            }

            return worldY <= -9 ? VoxelType.DeepRock : VoxelType.NaturalStone;
        }
    }
}