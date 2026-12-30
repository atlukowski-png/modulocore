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
        /// Creates a shared-corner surface for one-step terrain transitions.
        /// Every grid vertex is evaluated from the same four surrounding columns,
        /// so all cells meeting at that vertex receive exactly the same world-space height.
        /// </summary>
        public VoxelHammerState GetHammerState(
            int worldX, int worldY, int worldZ,
            System.Func<int, int, int, VoxelType> sampleVoxel = null)
        {
            if (sampleVoxel == null)
                sampleVoxel = Sample;

            if (!VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ)))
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

            // No horizontal same-height neighbors: preserve the requested isolated slab.
            // A slab edge is a deliberate half-step, not a one-voxel ramp transition.
            if (!HasSurfaceNeighborWithinOneStep(
                    worldX, worldY, worldZ, caveCeiling, sampleVoxel))
                return caveCeiling
                    ? VoxelHammerState.HalfSlabTop
                    : VoxelHammerState.HalfSlabBottom;

            // Surface corners are ordered SW, SE, NE, NW. Each value is 0 or 1
            // voxel above the current block's base. The same grid point is sampled
            // identically by every adjacent cell, including across chunk boundaries.
            int southWest = GetSurfaceCornerHeight(
                worldX, worldY, worldZ, 0, caveCeiling, sampleVoxel);
            int southEast = GetSurfaceCornerHeight(
                worldX, worldY, worldZ, 1, caveCeiling, sampleVoxel);
            int northEast = GetSurfaceCornerHeight(
                worldX, worldY, worldZ, 2, caveCeiling, sampleVoxel);
            int northWest = GetSurfaceCornerHeight(
                worldX, worldY, worldZ, 3, caveCeiling, sampleVoxel);

            if (!caveCeiling)
            {
                if (southWest == 1 && southEast == 1 && northEast == 1 && northWest == 1)
                    return VoxelHammerState.FullBlock;

                return VoxelHammerStateEncoding.PackFloor(
                    southWest * 2, southEast * 2, northEast * 2, northWest * 2);
            }

            if (southWest == 0 && southEast == 0 && northEast == 0 && northWest == 0)
                return VoxelHammerState.FullBlock;

            return VoxelHammerStateEncoding.PackCeiling(
                southWest * 2, southEast * 2, northEast * 2, northWest * 2);
        }

        /// <summary>
        /// A surface is isolated only when none of its eight neighboring columns has
        /// a supported exposed floor/ceiling within one voxel. This prevents an isolated
        /// one-voxel high or low point from becoming a half slab against a nearby ramp.
        /// </summary>
        private static bool HasSurfaceNeighborWithinOneStep(
            int worldX, int worldY, int worldZ, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int[,] offsets =
            {
                { 0, 1 }, { 1, 0 }, { 0, -1 }, { -1, 0 },
                { 1, 1 }, { 1, -1 }, { -1, -1 }, { -1, 1 }
            };

            for (int i = 0; i < 8; i++)
            {
                int x = worldX + offsets[i, 0];
                int z = worldZ + offsets[i, 1];
                for (int step = -1; step <= 1; step++)
                {
                    int y = worldY + step;
                    bool at = VoxelConstants.IsSolid(sampleVoxel(x, y, z));
                    bool below = VoxelConstants.IsSolid(sampleVoxel(x, y - 1, z));
                    bool above = VoxelConstants.IsSolid(sampleVoxel(x, y + 1, z));

                    if (ceiling ? (at && !below && above) : (at && !above && below))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns the local Y value for a surface corner. Invalid, unsupported, overhung,
        /// or more-than-one-voxel transitions stay square at this corner.
        /// </summary>
        private static int GetSurfaceCornerHeight(
            int worldX, int worldY, int worldZ, int corner,
            bool ceiling, System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int vertexX = worldX;
            int vertexZ = worldZ;
            switch (corner)
            {
                case 0: break; // SW
                case 1: vertexX++; break; // SE
                case 2: vertexX++; vertexZ++; break; // NE
                case 3: vertexZ++; break; // NW
            }

            if (!TryGetSharedSurfaceVertexHeight(
                    vertexX, vertexZ, worldY, ceiling, sampleVoxel, out int sharedY))
                return ceiling ? 0 : 1;

            return Mathf.Clamp(sharedY - worldY, 0, 1);
        }

        /// <summary>
        /// A grid vertex belongs to four columns. For floors use the lowest valid
        /// top surface; for ceilings use the highest valid underside. This is the
        /// critical shared-edge rule that prevents neighboring ramps/corners from
        /// disagreeing about their seam.
        /// </summary>
        private static bool TryGetSharedSurfaceVertexHeight(
            int vertexX, int vertexZ, int referenceY, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel,
            out int sharedHeight)
        {
            int a, b, c, d;
            bool validA, validB, validC, validD;
            if (!ceiling)
            {
                validA = TryGetFloorSurfaceHeight(vertexX - 1, vertexZ - 1, referenceY, sampleVoxel, out a);
                validB = TryGetFloorSurfaceHeight(vertexX, vertexZ - 1, referenceY, sampleVoxel, out b);
                validC = TryGetFloorSurfaceHeight(vertexX, vertexZ, referenceY, sampleVoxel, out c);
                validD = TryGetFloorSurfaceHeight(vertexX - 1, vertexZ, referenceY, sampleVoxel, out d);
            }
            else
            {
                validA = TryGetCeilingSurfaceHeight(vertexX - 1, vertexZ - 1, referenceY, sampleVoxel, out a);
                validB = TryGetCeilingSurfaceHeight(vertexX, vertexZ - 1, referenceY, sampleVoxel, out b);
                validC = TryGetCeilingSurfaceHeight(vertexX, vertexZ, referenceY, sampleVoxel, out c);
                validD = TryGetCeilingSurfaceHeight(vertexX - 1, vertexZ, referenceY, sampleVoxel, out d);
            }

            if (!(validA && validB && validC && validD))
            {
                sharedHeight = referenceY + (ceiling ? 0 : 1);
                return false;
            }

            int minimum = Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d));
            int maximum = Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, d));
            if (maximum - minimum > 1)
            {
                sharedHeight = referenceY + (ceiling ? 0 : 1);
                return false;
            }

            sharedHeight = ceiling ? maximum : minimum;
            return true;
        }

        private static bool TryGetFloorSurfaceHeight(
            int columnX, int columnZ, int referenceY,
            System.Func<int, int, int, VoxelType> sampleVoxel,
            out int surfaceY)
        {
            bool at = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY, columnZ));
            bool above = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY + 1, columnZ));
            bool below = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));

            // Surface is at referenceY + 1.
            if (at && !above && below)
            {
                surfaceY = referenceY + 1;
                return true;
            }

            // Surface is one step lower, at referenceY.
            bool oneBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));
            bool twoBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 2, columnZ));
            if (!at && oneBelow && twoBelow)
            {
                surfaceY = referenceY;
                return true;
            }

            // Surface is one step higher, at referenceY + 2.
            bool oneAbove = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY + 1, columnZ));
            bool twoAbove = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY + 2, columnZ));
            if (at && oneAbove && !twoAbove)
            {
                surfaceY = referenceY + 2;
                return true;
            }

            surfaceY = referenceY + 1;
            return false;
        }

        private static bool TryGetCeilingSurfaceHeight(
            int columnX, int columnZ, int referenceY,
            System.Func<int, int, int, VoxelType> sampleVoxel,
            out int undersideY)
        {
            bool at = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY, columnZ));
            bool below = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));
            bool above = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY + 1, columnZ));

            // Underside is at referenceY.
            if (at && !below && above)
            {
                undersideY = referenceY;
                return true;
            }

            // Underside is one step lower, at referenceY - 1.
            bool oneBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));
            bool twoBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 2, columnZ));
            if (at && oneBelow && !twoBelow)
            {
                undersideY = referenceY - 1;
                return true;
            }

            // Underside is one step higher, at referenceY + 1.
            bool twoAbove = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY + 2, columnZ));
            if (!at && !below && above && twoAbove)
            {
                undersideY = referenceY + 1;
                return true;
            }

            undersideY = referenceY;
            return false;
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