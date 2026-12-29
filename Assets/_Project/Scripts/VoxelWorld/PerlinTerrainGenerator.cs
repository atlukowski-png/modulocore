using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>Seeded rolling surface plus a noisy underground chamber.</summary>
    public sealed class PerlinTerrainGenerator
    {
        private readonly int _seed;
        private readonly float _noiseScale;
        private readonly int _baseHeight;
        private readonly int _heightRange;

        public PerlinTerrainGenerator(
            int seed, float noiseScale = 0.045f, int baseHeight = 2, int heightRange = 9)
        {
            _seed = seed;
            _noiseScale = Mathf.Max(0.001f, noiseScale);
            _baseHeight = baseHeight;
            _heightRange = Mathf.Max(1, heightRange);
        }

        public int GetSurfaceHeight(int worldX, int worldZ)
        {
            float offsetX = _seed * 0.173f;
            float offsetZ = _seed * 0.317f;
            float sample = Mathf.PerlinNoise(
                (worldX + offsetX) * _noiseScale,
                (worldZ + offsetZ) * _noiseScale);
            return _baseHeight + Mathf.FloorToInt(sample * _heightRange);
        }

        public VoxelType Sample(int worldX, int worldY, int worldZ)
        {
            if (worldY > GetSurfaceHeight(worldX, worldZ))
                return VoxelType.Air;

            float dx = (worldX - 32f) / 14f;
            float dz = (worldZ - 32f) / 14f;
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

            return worldY <= -9 ? VoxelType.DeepRock : VoxelType.NaturalStone;
        }
    }
}
