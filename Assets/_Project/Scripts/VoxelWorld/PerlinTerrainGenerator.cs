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
        /// Selects a hammer state for generated surface blocks. A one-voxel drop at a
        /// neighboring column becomes a ramp rising away from that lower neighbor.
        /// </summary>
        public VoxelHammerState GetHammerState(int worldX, int worldY, int worldZ)
        {
            if (worldY != GetSurfaceHeight(worldX, worldZ))
                return VoxelHammerState.FullBlock;

            TerrainBiome biome = GetBiome(worldX, worldZ);
            if (biome == TerrainBiome.Ocean || biome == TerrainBiome.River)
                return VoxelHammerState.FullBlock;

            if (GetSurfaceHeight(worldX, worldZ + 1) == worldY - 1)
                return VoxelHammerState.RampSouth;
            if (GetSurfaceHeight(worldX + 1, worldZ) == worldY - 1)
                return VoxelHammerState.RampWest;
            if (GetSurfaceHeight(worldX, worldZ - 1) == worldY - 1)
                return VoxelHammerState.RampNorth;
            if (GetSurfaceHeight(worldX - 1, worldZ) == worldY - 1)
                return VoxelHammerState.RampEast;

            return VoxelHammerState.FullBlock;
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