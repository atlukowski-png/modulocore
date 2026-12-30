using UnityEngine;

namespace Reclaim.VoxelWorld
{
    public enum TerrainBiome : byte
    {
        Flatlands = 0,
        RollingHills = 1
    }

    /// <summary>
    /// Generates broad, seed-based flatland terraces and rolling-hill regions.
    /// Flat terrace tops align with chunk-bottom factory layers and vary from
    /// two layers below sea level to two layers above it. Rolling hills form
    /// continuous transitions between those terraces and broad wavy regions.
    /// Every decision is sampled in global world coordinates, never per chunk.
    /// </summary>
    public sealed class PerlinTerrainGenerator
    {
        public const int SeaLevel = 15;
        public const int LayersPerTerrace = VoxelConstants.ChunkSize;
        public const int MaximumRegionLayerOffset = 2;

        private const float LayerTransitionStart = 0.22f;
        private const float LayerTransitionEnd = 0.48f;
        private const float SpawnFlatRadius = 40f;
        private const float SpawnBlendRadius = 180f;
        private const float SurfaceTransitionEpsilon = 0.001f;

        private readonly int _seed;
        private readonly int _baseHeight;
        private readonly int _spawnX;
        private readonly int _spawnZ;
        private readonly float _flatRegionFrequency;
        private readonly float _rollingBiomeFrequency;
        private readonly float _rollingHillAmplitude;
        private readonly float[] _seedOffsetCache = new float[32];

        private struct SurfaceProfile
        {
            public TerrainBiome Biome;
            public float Height;
        }

        private static readonly Vector2Int[] SurfaceNeighborOffsets =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0),
            new Vector2Int(0, -1), new Vector2Int(-1, 0),
            new Vector2Int(1, 1), new Vector2Int(1, -1),
            new Vector2Int(-1, -1), new Vector2Int(-1, 1)
        };

        public PerlinTerrainGenerator(
            int seed,
            int baseHeight = SeaLevel,
            int spawnX = 32,
            int spawnZ = 32,
            float flatRegionScale = 550f,
            float rollingBiomeScale = 337.5f,
            float rollingHillAmplitude = 5.5f)
        {
            _seed = seed;
            _baseHeight = baseHeight;
            _spawnX = spawnX;
            _spawnZ = spawnZ;
            _flatRegionFrequency = 1f / Mathf.Max(500f, flatRegionScale);
            _rollingBiomeFrequency = 1f / Mathf.Max(300f, rollingBiomeScale);
            _rollingHillAmplitude = Mathf.Clamp(rollingHillAmplitude, 0f, 12f);
            for (int i = 0; i < _seedOffsetCache.Length; i++)
                _seedOffsetCache[i] = GetSeedOffset(i);
        }

        public TerrainBiome GetBiome(int worldX, int worldZ) =>
            GetSurfaceProfile(worldX, worldZ).Biome;

        public int GetSurfaceHeight(int worldX, int worldZ) =>
            Mathf.RoundToInt(GetSurfaceProfile(worldX, worldZ).Height);

        /// <summary>
        /// Samples one voxel using a surface height already computed for its X/Z column.
        /// Chunk generation uses this to avoid repeating biome and hill noise for all
        /// sixteen vertical voxels in the same column.
        /// </summary>
        public VoxelType SampleAtHeight(int worldX, int worldY, int worldZ, int surfaceHeight)
        {
            if (worldY > surfaceHeight)
                return VoxelType.Air;

            // The cave only exists in this vertical band. Avoid its distance and
            // noise calculations for the other thirteen-plus Y levels in a column.
            if (worldY >= -30 && worldY <= -18)
            {
                float dx = (worldX - _spawnX) / 14f;
                float dz = (worldZ - _spawnZ) / 14f;
                float dy = (worldY + 24f) / 5.5f;
                float chamberShape = dx * dx + dz * dz + dy * dy;
                if (chamberShape < 1f &&
                    SampleNoise(worldX, worldZ, 0.13f, 9) > 0.29f)
                    return VoxelType.Air;
            }

            if (worldY == surfaceHeight)
                return VoxelType.Grass;
            if (worldY >= surfaceHeight - 2)
                return VoxelType.Dirt;
            return worldY <= -9 ? VoxelType.DeepRock : VoxelType.NaturalStone;
        }

        private SurfaceProfile GetSurfaceProfile(int worldX, int worldZ)
        {
            float spawnDistance = Vector2.Distance(
                new Vector2(worldX, worldZ),
                new Vector2(_spawnX, _spawnZ));

            if (spawnDistance <= SpawnFlatRadius)
            {
                return new SurfaceProfile
                {
                    Biome = TerrainBiome.Flatlands,
                    Height = _baseHeight
                };
            }

            // This low-frequency field assigns flat regions a discrete layer.
            // Its continuous value is also the bridge height between adjacent terraces.
            float regionNoise = SampleNoise(
                worldX, worldZ, _flatRegionFrequency, 1);
            float continuousLayer = (regionNoise - 0.5f) * 8f;
            continuousLayer = Mathf.Clamp(
                continuousLayer, -MaximumRegionLayerOffset, MaximumRegionLayerOffset);

            int flatLayer = Mathf.Clamp(
                Mathf.RoundToInt(continuousLayer),
                -MaximumRegionLayerOffset,
                MaximumRegionLayerOffset);
            float distanceFromFlatCenter = Mathf.Abs(continuousLayer - flatLayer);

            // Terrace centers are genuinely flat. The transition weight rises
            // towards the midpoint between layer counts and reaches one there.
            float layerTransition = Mathf.SmoothStep(
                0f, 1f,
                Mathf.InverseLerp(
                    LayerTransitionStart, LayerTransitionEnd, distanceFromFlatCenter));

            // A separate broad mask creates large rolling-hill regions.
            float biomeField = SampleNoise(
                worldX, worldZ, _rollingBiomeFrequency, 2);
            float broadHillWeight = Mathf.SmoothStep(
                0f, 1f, Mathf.InverseLerp(0.60f, 0.76f, biomeField));

            float rollingWeight = Mathf.Max(layerTransition, broadHillWeight);
            float flatHeight = _baseHeight + flatLayer * LayersPerTerrace;
            float height = flatHeight;
            if (rollingWeight > 0f)
            {
                float continuousRegionalHeight =
                    _baseHeight + continuousLayer * LayersPerTerrace;
                float hillShape = GetRollingHillShape(worldX, worldZ);
                float rollingHeight =
                    continuousRegionalHeight + hillShape * _rollingHillAmplitude;
                height = Mathf.Lerp(flatHeight, rollingHeight, rollingWeight);
            }

            // Fade the protected spawn plateau into the regional terrain over a
            // broad radius, rather than ending the flat disk with a hard circular wall.
            float spawnBlend = 1f - Mathf.SmoothStep(
                0f, 1f, Mathf.InverseLerp(
                    SpawnFlatRadius, SpawnBlendRadius, spawnDistance));
            height = Mathf.Lerp(height, _baseHeight, spawnBlend);

            // Current terrain supports five regional layer bands, sea level +/- 2.
            height = Mathf.Clamp(
                height,
                _baseHeight - MaximumRegionLayerOffset * LayersPerTerrace,
                _baseHeight + MaximumRegionLayerOffset * LayersPerTerrace);

            bool isRolling =
                rollingWeight > SurfaceTransitionEpsilon ||
                spawnBlend > SurfaceTransitionEpsilon;

            return new SurfaceProfile
            {
                Biome = isRolling ? TerrainBiome.RollingHills : TerrainBiome.Flatlands,
                Height = height
            };
        }

        /// <summary>
        /// Long sine-like swells are domain-warped by broad Perlin noise, then
        /// softened with an oblique second wave and natural low-amplitude variation.
        /// </summary>
        private float GetRollingHillShape(int worldX, int worldZ)
        {
            float warpX = (SampleNoise(worldX, worldZ, 0.0054f, 3) - 0.5f) * 65f;
            float warpZ = (SampleNoise(worldX, worldZ, 0.0054f, 4) - 0.5f) * 65f;

            float x = worldX + warpX;
            float z = worldZ + warpZ;
            float phaseA = x * 0.0168f + z * 0.0066f +
                           GetSeedPhase(5) * 6.2831853f;
            float phaseB = z * 0.0204f - x * 0.0074f +
                           GetSeedPhase(6) * 6.2831853f;

            float broadVariation = SampleNoise(worldX, worldZ, 0.0088f, 7) - 0.5f;
            float fineVariation = SampleNoise(worldX, worldZ, 0.026f, 8) - 0.5f;

            return Mathf.Sin(phaseA) * 0.58f +
                   Mathf.Sin(phaseB) * 0.27f +
                   broadVariation * 0.48f +
                   fineVariation * 0.12f;
        }

        private float SampleNoise(int worldX, int worldZ, float frequency, int salt)
        {
            float offsetX = _seedOffsetCache[salt * 2 + 1];
            float offsetZ = _seedOffsetCache[salt * 2 + 2];
            return Mathf.PerlinNoise(
                (worldX + offsetX) * frequency,
                (worldZ + offsetZ) * frequency);
        }

        /// <summary>
        /// Hash the full 32-bit seed into bounded offsets so large random New World
        /// seeds retain useful Perlin precision.
        /// </summary>
        private float GetSeedOffset(int salt)
        {
            unchecked
            {
                uint hash = (uint)_seed ^ ((uint)(salt + 1) * 0x9E3779B9u);
                hash ^= hash >> 16;
                hash *= 0x7FEB352Du;
                hash ^= hash >> 15;
                hash *= 0x846CA68Bu;
                hash ^= hash >> 16;
                return (hash & 0x00FFFFFFu) / 65536f;
            }
        }

        private float GetSeedPhase(int salt) => _seedOffsetCache[salt] / 256f;

        public VoxelHammerState GetHammerState(
            int worldX, int worldY, int worldZ,
            System.Func<int, int, int, VoxelType> sampleVoxel = null)
        {
            if (sampleVoxel == null)
                sampleVoxel = Sample;

            if (!VoxelConstants.IsSolid(sampleVoxel(worldX, worldY, worldZ)))
                return VoxelHammerState.FullBlock;

            bool aboveSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY + 1, worldZ));
            bool belowSolid = VoxelConstants.IsSolid(sampleVoxel(worldX, worldY - 1, worldZ));
            if (aboveSolid == belowSolid)
                return VoxelHammerState.FullBlock;

            return GetHammerStateForSurface(
                worldX, worldY, worldZ, aboveSolid, sampleVoxel);
        }

        /// <summary>
        /// Classifies a voxel already known by the caller to be solid with exactly
        /// one solid vertical neighbor. The chunk builder uses direct local reads for
        /// that inexpensive exposure test, avoiding delegate calls for interior voxels.
        /// </summary>
        public VoxelHammerState GetHammerStateForSurface(
            int worldX, int worldY, int worldZ, bool caveCeiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            if (sampleVoxel == null)
                sampleVoxel = Sample;

            if (!HasSurfaceNeighborWithinOneStep(
                    worldX, worldY, worldZ, caveCeiling, sampleVoxel))
                return caveCeiling
                    ? VoxelHammerState.HalfSlabTop
                    : VoxelHammerState.HalfSlabBottom;

            int southWest = GetSurfaceCornerHeight(worldX, worldY, worldZ, 0, caveCeiling, sampleVoxel);
            int southEast = GetSurfaceCornerHeight(worldX, worldY, worldZ, 1, caveCeiling, sampleVoxel);
            int northEast = GetSurfaceCornerHeight(worldX, worldY, worldZ, 2, caveCeiling, sampleVoxel);
            int northWest = GetSurfaceCornerHeight(worldX, worldY, worldZ, 3, caveCeiling, sampleVoxel);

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

        private static bool HasSurfaceNeighborWithinOneStep(
            int worldX, int worldY, int worldZ, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            for (int i = 0; i < SurfaceNeighborOffsets.Length; i++)
            {
                Vector2Int offset = SurfaceNeighborOffsets[i];
                int x = worldX + offset.x;
                int z = worldZ + offset.y;

                // The three candidate surface heights overlap vertically. Read each
                // voxel once instead of resampling the same above/below cells repeatedly.
                bool yMinus2 = VoxelConstants.IsSolid(sampleVoxel(x, worldY - 2, z));
                bool yMinus1 = VoxelConstants.IsSolid(sampleVoxel(x, worldY - 1, z));
                bool yZero = VoxelConstants.IsSolid(sampleVoxel(x, worldY, z));
                bool yPlus1 = VoxelConstants.IsSolid(sampleVoxel(x, worldY + 1, z));
                bool yPlus2 = VoxelConstants.IsSolid(sampleVoxel(x, worldY + 2, z));

                bool hasSurface = ceiling
                    ? (yMinus1 && !yMinus2 && yZero) ||
                      (yZero && !yMinus1 && yPlus1) ||
                      (yPlus1 && !yZero && yPlus2)
                    : (yMinus1 && !yZero && yMinus2) ||
                      (yZero && !yPlus1 && yMinus1) ||
                      (yPlus1 && !yPlus2 && yZero);
                if (hasSurface)
                    return true;
            }

            return false;
        }

        private static int GetSurfaceCornerHeight(
            int worldX, int worldY, int worldZ, int corner,
            bool ceiling, System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            int vertexX = worldX;
            int vertexZ = worldZ;
            switch (corner)
            {
                case 0: break;
                case 1: vertexX++; break;
                case 2: vertexX++; vertexZ++; break;
                case 3: vertexZ++; break;
            }

            if (!TryGetSharedSurfaceVertexHeight(
                    vertexX, vertexZ, worldY, ceiling, sampleVoxel, out int sharedY))
                return ceiling ? 0 : 1;

            return Mathf.Clamp(sharedY - worldY, 0, 1);
        }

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

            if (at && !above && below)
            {
                surfaceY = referenceY + 1;
                return true;
            }

            bool oneBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));
            bool twoBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 2, columnZ));
            if (!at && oneBelow && twoBelow)
            {
                surfaceY = referenceY;
                return true;
            }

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

            if (at && !below && above)
            {
                undersideY = referenceY;
                return true;
            }

            bool oneBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 1, columnZ));
            bool twoBelow = VoxelConstants.IsSolid(sampleVoxel(columnX, referenceY - 2, columnZ));
            if (at && oneBelow && !twoBelow)
            {
                undersideY = referenceY - 1;
                return true;
            }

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
            int surfaceHeight = GetSurfaceHeight(worldX, worldZ);
            return SampleAtHeight(worldX, worldY, worldZ, surfaceHeight);
        }
    }
}
