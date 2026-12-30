using UnityEngine;

namespace Reclaim.VoxelWorld
{
    public enum TerrainBiome : byte
    {
        Flatlands = 0,
        RollingHills = 1,
        Cliffs = 2
    }

    /// <summary>
    /// Deterministic per-column terrain data. SurfaceHeight is the ground surface;
    /// HighestSolidHeight also includes an upper cliff lip when one is generated.
    /// </summary>
    public readonly struct ColumnProfile
    {
        public readonly TerrainBiome Biome;
        public readonly int SurfaceHeight;
        public readonly int HighestSolidHeight;
        public readonly int CliffTopHeight;
        public readonly float CliffTangentX;
        public readonly float CliffTangentZ;
        public readonly float ArchCenter;
        public readonly float ArchHalfWidth;
        public readonly float ArchRise;
        public readonly bool HasCliffOverhang;
        public readonly bool HasArch;

        public ColumnProfile(
            TerrainBiome biome, int surfaceHeight, int cliffTopHeight,
            float cliffTangentX, float cliffTangentZ,
            float archCenter, float archHalfWidth, float archRise,
            bool hasCliffOverhang, bool hasArch)
        {
            Biome = biome;
            SurfaceHeight = surfaceHeight;
            CliffTopHeight = cliffTopHeight;
            HighestSolidHeight = hasCliffOverhang
                ? Mathf.Max(surfaceHeight, cliffTopHeight)
                : surfaceHeight;
            CliffTangentX = cliffTangentX;
            CliffTangentZ = cliffTangentZ;
            ArchCenter = archCenter;
            ArchHalfWidth = archHalfWidth;
            ArchRise = archRise;
            HasCliffOverhang = hasCliffOverhang;
            HasArch = hasArch;
        }
    }

    /// <summary>
    /// Generates broad chunk-aligned terraces, shorter warped transition fields,
    /// independent detail noise per terrace layer, supported cliff lips and shallow
    /// arch openings. A deterministic thermal pass transfers material downhill where
    /// neighbor height differences exceed a talus threshold; flat plateau interiors
    /// remain unchanged because they have no such differences.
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
        private const int TerrainProfileSampleStep = 4;
        private const float ArchSpacing = 52f;
        private const int MaximumSurfaceNeighborSearch = LayersPerTerrace * 2;

        // Four cardinal horizontal neighbors used when checking connected floor
        // and ceiling surfaces around a voxel.
        private static readonly Vector2Int[] SurfaceNeighborOffsets =
        {
            new Vector2Int(-1, 0),
            new Vector2Int(1, 0),
            new Vector2Int(0, -1),
            new Vector2Int(0, 1)
        };

        private readonly int _seed;
        private readonly int _baseHeight;
        private readonly int _spawnX;
        private readonly int _spawnZ;
        private readonly float _flatRegionFrequency;
        private readonly float _rollingBiomeFrequency;
        private readonly float _rollingHillAmplitude;
        private readonly float _layerWarpFrequency;
        private readonly float _layerWarpAmplitude;
        private readonly float _layerDetailFrequency;
        private readonly float _layerDetailAmplitude;
        private readonly float _cliffOverhangDepth;
        private readonly float _thermalErosionStrength;
        private readonly float _thermalErosionTalus;
        private readonly float[] _seedOffsetCache = new float[32];

        private struct BaseSurfaceProfile
        {
            public TerrainBiome Biome;
            public float Height;
            public float ContinuousLayer;
            public int FlatLayer;
            public float LayerTransitionWeight;
            public float BroadHillWeight;
            public float SpawnBlend;
        }

        public PerlinTerrainGenerator(
            int seed,
            int baseHeight = SeaLevel,
            int spawnX = 32,
            int spawnZ = 32,
            float flatRegionScale = 550f,
            float rollingBiomeScale = 337.5f,
            float rollingHillAmplitude = 5.5f,
            float layerWarpAmplitude = 1.15f,
            float layerDetailAmplitude = 3.4f,
            float cliffOverhangDepth = 13f,
            float thermalErosionStrength = 0.18f,
            float thermalErosionTalus = 1.35f)
        {
            _seed = seed;
            _baseHeight = baseHeight;
            _spawnX = spawnX;
            _spawnZ = spawnZ;
            _flatRegionFrequency = 1f / Mathf.Max(500f, flatRegionScale);
            _rollingBiomeFrequency = 1f / Mathf.Max(300f, rollingBiomeScale);
            _rollingHillAmplitude = Mathf.Clamp(rollingHillAmplitude, 0f, 12f);
            _layerWarpFrequency = 1f / 165f;
            _layerWarpAmplitude = Mathf.Clamp(layerWarpAmplitude, 0f, 2f);
            _layerDetailFrequency = 1f / 56f;
            _layerDetailAmplitude = Mathf.Clamp(layerDetailAmplitude, 0f, 5f);
            _cliffOverhangDepth = Mathf.Clamp(cliffOverhangDepth, 0f, 24f);
            _thermalErosionStrength = Mathf.Clamp(thermalErosionStrength, 0f, 0.5f);
            _thermalErosionTalus = Mathf.Clamp(thermalErosionTalus, 0f, 5f);

            for (int i = 0; i < _seedOffsetCache.Length; i++)
                _seedOffsetCache[i] = GetSeedOffset(i);
        }

        public TerrainBiome GetBiome(int worldX, int worldZ) =>
            GetColumnProfile(worldX, worldZ).Biome;

        public ColumnProfile GetColumnProfile(int worldX, int worldZ)
        {
            BaseSurfaceProfile center = GetBaseSurfaceProfile(worldX, worldZ);

            // Flat terrace interiors need no slope, erosion or cliff neighborhood
            // queries. Their surface stays exactly at the already-computed layer height.
            if (center.LayerTransitionWeight <= SurfaceTransitionEpsilon &&
                center.BroadHillWeight <= SurfaceTransitionEpsilon)
            {
                int flatHeight = Mathf.RoundToInt(center.Height);
                return new ColumnProfile(
                    center.Biome, flatHeight, flatHeight,
                    0f, 0f, 0f, 0f, 0f, false, false);
            }

            BaseSurfaceProfile west = GetBaseSurfaceProfile(
                worldX - TerrainProfileSampleStep, worldZ);
            BaseSurfaceProfile east = GetBaseSurfaceProfile(
                worldX + TerrainProfileSampleStep, worldZ);
            BaseSurfaceProfile south = GetBaseSurfaceProfile(
                worldX, worldZ - TerrainProfileSampleStep);
            BaseSurfaceProfile north = GetBaseSurfaceProfile(
                worldX, worldZ + TerrainProfileSampleStep);

            float sampleSpan = TerrainProfileSampleStep * 2f;
            float gradientX = (east.ContinuousLayer - west.ContinuousLayer) / sampleSpan;
            float gradientZ = (north.ContinuousLayer - south.ContinuousLayer) / sampleSpan;
            float gradientMagnitude = Mathf.Sqrt(
                gradientX * gradientX + gradientZ * gradientZ);
            float regionalVerticalSlope = gradientMagnitude * LayersPerTerrace;
            // The actual sampled surface includes independently blended per-layer
            // noise. Let that detail contribute to cliff strength as well, while the
            // regional gradient still determines the cliff edge and tangent direction.
            float heightGradientX = (east.Height - west.Height) / sampleSpan;
            float heightGradientZ = (north.Height - south.Height) / sampleSpan;
            float detailedSurfaceSlope = Mathf.Sqrt(
                heightGradientX * heightGradientX +
                heightGradientZ * heightGradientZ);
            float verticalSlope = Mathf.Max(
                regionalVerticalSlope, detailedSurfaceSlope);

            // Symmetric thermal transfers move material away from above-talus edges.
            // Flat terrace interiors are exactly unchanged because all four fluxes are zero.
            float erodedHeight = center.Height;
            if (_thermalErosionStrength > 0f && center.SpawnBlend < 0.98f)
            {
                erodedHeight += ThermalTransfer(center.Height, west.Height);
                erodedHeight += ThermalTransfer(center.Height, east.Height);
                erodedHeight += ThermalTransfer(center.Height, south.Height);
                erodedHeight += ThermalTransfer(center.Height, north.Height);
            }

            int surfaceHeight = Mathf.RoundToInt(erodedHeight);
            float cliffSlopeWeight = Mathf.SmoothStep(0.04f, 0.16f, verticalSlope);
            float cliffWeight = cliffSlopeWeight * center.LayerTransitionWeight *
                                (1f - center.BroadHillWeight * 0.72f) *
                                (1f - center.SpawnBlend);

            float layerFraction = center.ContinuousLayer - center.FlatLayer;
            bool nearTerraceBoundary =
                Mathf.Abs(layerFraction) > 0.015f &&
                (layerFraction >= 0f
                    ? center.FlatLayer < MaximumRegionLayerOffset
                    : center.FlatLayer > -MaximumRegionLayerOffset);

            // The cliff lip is built on both sides of the boundary. Its upper face
            // always follows the higher of the two adjacent terrace layers, so the
            // cap is rooted into that higher landmass instead of floating off its edge.
            float distanceToCliffEdge = float.PositiveInfinity;
            if (nearTerraceBoundary && gradientMagnitude > 0.0001f)
                distanceToCliffEdge = Mathf.Max(
                    0f, 0.5f - Mathf.Abs(layerFraction)) / gradientMagnitude;

            float cliffDepth = _cliffOverhangDepth *
                               Mathf.Lerp(0.55f, 1f, cliffWeight);
            bool hasOverhang =
                _cliffOverhangDepth > 0.1f &&
                nearTerraceBoundary &&
                cliffWeight > 0.43f &&
                distanceToCliffEdge < cliffDepth;

            float tangentX = 0f;
            float tangentZ = 0f;
            int cliffTopHeight = surfaceHeight;
            float archCenter = 0f;
            float archHalfWidth = 0f;
            float archRise = 0f;
            bool hasArch = false;

            if (hasOverhang)
            {
                tangentX = -gradientZ / gradientMagnitude;
                tangentZ = gradientX / gradientMagnitude;

                int higherLayer = Mathf.Clamp(
                    layerFraction >= 0f ? center.FlatLayer + 1 : center.FlatLayer,
                    -MaximumRegionLayerOffset,
                    MaximumRegionLayerOffset);
                float highTerraceHeight =
                    _baseHeight + higherLayer * LayersPerTerrace +
                    GetLayerDetailNoise(worldX, worldZ, higherLayer) *
                    center.LayerTransitionWeight * (1f - center.SpawnBlend);

                // If independently displaced terrace layers nearly collide, keep a
                // small positive lip rather than inverting or deleting the upper surface.
                float compressedTop = surfaceHeight + 3f + cliffWeight * 3f;
                float desiredTop = Mathf.Max(highTerraceHeight, compressedTop);
                float edgeT = Mathf.Clamp01(
                    distanceToCliffEdge / Mathf.Max(0.001f, cliffDepth));
                float roundedEdge = Mathf.SmoothStep(0f, 1f, edgeT);
                cliffTopHeight = Mathf.RoundToInt(
                    Mathf.Lerp(desiredTop, surfaceHeight + 1f, roundedEdge));

                if (cliffTopHeight > surfaceHeight + 2)
                {
                    float tangentCoordinate =
                        worldX * tangentX + worldZ * tangentZ;
                    float phase = _seedOffsetCache[25] * 0.0001f * ArchSpacing;
                    int segment = Mathf.FloorToInt(
                        (tangentCoordinate + phase) / ArchSpacing);
                    float segmentCoordinate = segment * ArchSpacing;

                    float centerJitter = SampleNoise(
                        segmentCoordinate, 17f, 0.083f, 13);
                    float archChance = SampleNoise(
                        segmentCoordinate, 71f, 0.037f, 14);

                    archCenter = segmentCoordinate + ArchSpacing * 0.5f -
                                 phase + (centerJitter - 0.5f) * 12f;
                    archHalfWidth = 7f + centerJitter * 4f;
                    archRise = Mathf.Min(
                        8f,
                        Mathf.Max(0f, cliffTopHeight - surfaceHeight - 3) * 0.82f);
                    hasArch = cliffWeight > 0.58f &&
                              archChance > 0.60f &&
                              archRise >= 3f;
                }
                else
                {
                    hasOverhang = false;
                }
            }

            TerrainBiome biome = hasOverhang ? TerrainBiome.Cliffs : center.Biome;
            return new ColumnProfile(
                biome, surfaceHeight, cliffTopHeight,
                tangentX, tangentZ, archCenter, archHalfWidth, archRise,
                hasOverhang, hasArch);
        }

        public int GetSurfaceHeight(int worldX, int worldZ) =>
            GetColumnProfile(worldX, worldZ).HighestSolidHeight;

        /// <summary>Compatibility path for older height-only callers.</summary>
        public VoxelType SampleAtHeight(int worldX, int worldY, int worldZ, int surfaceHeight)
        {
            ColumnProfile profile = GetColumnProfile(worldX, worldZ);
            if (profile.SurfaceHeight != surfaceHeight &&
                profile.HighestSolidHeight != surfaceHeight)
            {
                profile = new ColumnProfile(
                    profile.Biome, surfaceHeight, profile.CliffTopHeight,
                    profile.CliffTangentX, profile.CliffTangentZ,
                    profile.ArchCenter, profile.ArchHalfWidth, profile.ArchRise,
                    profile.HasCliffOverhang, profile.HasArch);
            }
            return SampleAtColumnProfile(worldX, worldY, worldZ, profile);
        }

        public VoxelType SampleAtColumnProfile(
            int worldX, int worldY, int worldZ, ColumnProfile profile)
        {
            if (worldY > profile.SurfaceHeight)
            {
                if (!profile.HasCliffOverhang || worldY > profile.CliffTopHeight)
                    return VoxelType.Air;

                if (profile.HasArch)
                {
                    float tangentCoordinate =
                        worldX * profile.CliffTangentX +
                        worldZ * profile.CliffTangentZ;
                    float normalized = Mathf.Abs(
                        tangentCoordinate - profile.ArchCenter) /
                        Mathf.Max(0.001f, profile.ArchHalfWidth);
                    if (normalized < 1f)
                    {
                        float archRoof = profile.SurfaceHeight + 1f +
                            profile.ArchRise * Mathf.Sqrt(
                                Mathf.Max(0f, 1f - normalized * normalized));
                        if (worldY < archRoof)
                            return VoxelType.Air;
                    }
                }

                return worldY >= profile.CliffTopHeight - 1
                    ? VoxelType.NaturalStone
                    : VoxelType.DeepRock;
            }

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

            if (worldY == profile.SurfaceHeight)
                return VoxelType.Grass;
            if (worldY >= profile.SurfaceHeight - 2)
                return VoxelType.Dirt;
            return worldY <= -9 ? VoxelType.DeepRock : VoxelType.NaturalStone;
        }

        private BaseSurfaceProfile GetBaseSurfaceProfile(int worldX, int worldZ)
        {
            float spawnDistance = Vector2.Distance(
                new Vector2(worldX, worldZ),
                new Vector2(_spawnX, _spawnZ));

            if (spawnDistance <= SpawnFlatRadius)
            {
                return new BaseSurfaceProfile
                {
                    Biome = TerrainBiome.Flatlands,
                    Height = _baseHeight,
                    ContinuousLayer = 0f,
                    FlatLayer = 0,
                    LayerTransitionWeight = 0f,
                    BroadHillWeight = 0f,
                    SpawnBlend = 1f
                };
            }

            float continuousLayer = GetContinuousLayerField(worldX, worldZ);
            int flatLayer = Mathf.Clamp(
                Mathf.RoundToInt(continuousLayer),
                -MaximumRegionLayerOffset,
                MaximumRegionLayerOffset);
            float distanceFromFlatCenter = Mathf.Abs(continuousLayer - flatLayer);

            float layerTransition = Mathf.SmoothStep(
                0f, 1f,
                Mathf.InverseLerp(
                    LayerTransitionStart, LayerTransitionEnd, distanceFromFlatCenter));

            float biomeField = SampleNoise(
                worldX, worldZ, _rollingBiomeFrequency, 2);
            float broadHillWeight = Mathf.SmoothStep(
                0f, 1f, Mathf.InverseLerp(0.60f, 0.76f, biomeField));

            float spawnBlend = 1f - Mathf.SmoothStep(
                0f, 1f, Mathf.InverseLerp(
                    SpawnFlatRadius, SpawnBlendRadius, spawnDistance));

            float detailWeight = Mathf.Max(layerTransition, broadHillWeight) *
                                 (1f - spawnBlend);
            // Blend between independent adjacent layer fields using the continuous
            // regional coordinate. This keeps the per-layer detail continuous where
            // the discrete flatLayer index changes at a terrace boundary.
            float layerDetail = GetBlendedLayerDetailNoise(
                worldX, worldZ, continuousLayer);
            float detailOffset = layerDetail * detailWeight;

            float flatHeight =
                _baseHeight + flatLayer * LayersPerTerrace + detailOffset;
            float continuousRegionalHeight =
                _baseHeight + continuousLayer * LayersPerTerrace + detailOffset;
            float rollingWeight = Mathf.Max(layerTransition, broadHillWeight);
            float height = flatHeight;
            if (rollingWeight > 0f)
            {
                float rollingHeight =
                    continuousRegionalHeight +
                    GetRollingHillShape(worldX, worldZ) * _rollingHillAmplitude;
                height = Mathf.Lerp(flatHeight, rollingHeight, rollingWeight);
            }

            height = Mathf.Lerp(height, _baseHeight, spawnBlend);
            height = Mathf.Clamp(
                height,
                _baseHeight - MaximumRegionLayerOffset * LayersPerTerrace,
                _baseHeight + MaximumRegionLayerOffset * LayersPerTerrace);

            bool isRolling =
                rollingWeight > SurfaceTransitionEpsilon ||
                spawnBlend > SurfaceTransitionEpsilon;

            return new BaseSurfaceProfile
            {
                Biome = isRolling ? TerrainBiome.RollingHills : TerrainBiome.Flatlands,
                Height = height,
                ContinuousLayer = continuousLayer,
                FlatLayer = flatLayer,
                LayerTransitionWeight = layerTransition,
                BroadHillWeight = broadHillWeight,
                SpawnBlend = spawnBlend
            };
        }

        private float GetContinuousLayerField(float worldX, float worldZ)
        {
            float regionNoise = SampleNoise(
                worldX, worldZ, _flatRegionFrequency, 1);
            float broadLayer = (regionNoise - 0.5f) * 8f;
            float layerWarp = (SampleNoise(
                worldX, worldZ, _layerWarpFrequency, 0) - 0.5f) *
                2f * _layerWarpAmplitude;

            return Mathf.Clamp(
                broadLayer + layerWarp,
                -MaximumRegionLayerOffset,
                MaximumRegionLayerOffset);
        }

        private float GetLayerDetailNoise(int worldX, int worldZ, int layer)
        {
            int salt = 10 + Mathf.Clamp(
                layer + MaximumRegionLayerOffset, 0, 4);
            return (SampleNoise(
                worldX, worldZ, _layerDetailFrequency, salt) - 0.5f) *
                2f * _layerDetailAmplitude;
        }


        private float GetBlendedLayerDetailNoise(
            int worldX, int worldZ, float continuousLayer)
        {
            int lowerLayer = Mathf.Clamp(
                Mathf.FloorToInt(continuousLayer),
                -MaximumRegionLayerOffset,
                MaximumRegionLayerOffset - 1);
            int upperLayer = Mathf.Min(
                MaximumRegionLayerOffset, lowerLayer + 1);
            float fraction = Mathf.Clamp01(continuousLayer - lowerLayer);
            float blend = Mathf.SmoothStep(0f, 1f, fraction);

            float lower = GetLayerDetailNoise(worldX, worldZ, lowerLayer);
            float upper = GetLayerDetailNoise(worldX, worldZ, upperLayer);
            return Mathf.Lerp(lower, upper, blend);
        }

        private float ThermalTransfer(float centerHeight, float neighborHeight)
        {
            float difference = centerHeight - neighborHeight;
            if (difference > _thermalErosionTalus)
                return -Mathf.Min(
                    0.70f,
                    (difference - _thermalErosionTalus) * _thermalErosionStrength);
            if (difference < -_thermalErosionTalus)
                return Mathf.Min(
                    0.70f,
                    (-difference - _thermalErosionTalus) * _thermalErosionStrength);
            return 0f;
        }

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

        private float SampleNoise(int worldX, int worldZ, float frequency, int salt) =>
            SampleNoise((float)worldX, (float)worldZ, frequency, salt);

        private float SampleNoise(float worldX, float worldZ, float frequency, int salt)
        {
            float offsetX = _seedOffsetCache[salt * 2 + 1];
            float offsetZ = _seedOffsetCache[salt * 2 + 2];
            return Mathf.PerlinNoise(
                (worldX + offsetX) * frequency,
                (worldZ + offsetZ) * frequency);
        }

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

            // A surface with no nearby horizontal surface remains a half slab. Search
            // beyond a one-block step so a steep cliff is not mistaken for an isolated
            // pillar merely because its neighboring surface is vertically distant.
            if (!HasSurfaceNeighborInVerticalRange(
                    worldX, worldY, worldZ, caveCeiling, sampleVoxel))
                return caveCeiling
                    ? VoxelHammerState.HalfSlabTop
                    : VoxelHammerState.HalfSlabBottom;

            // These corner shapes deform only one voxel vertically. If even one shared
            // vertex cannot be resolved from a coherent <=1-block neighborhood, keep
            // this cell full-sized; this makes a clean stepped cliff instead of a
            // degenerate wedge created from guessed corner heights.
            if (!TryGetSurfaceCornerHeight(worldX, worldY, worldZ, 0, caveCeiling, sampleVoxel, out int southWest) ||
                !TryGetSurfaceCornerHeight(worldX, worldY, worldZ, 1, caveCeiling, sampleVoxel, out int southEast) ||
                !TryGetSurfaceCornerHeight(worldX, worldY, worldZ, 2, caveCeiling, sampleVoxel, out int northEast) ||
                !TryGetSurfaceCornerHeight(worldX, worldY, worldZ, 3, caveCeiling, sampleVoxel, out int northWest))
                return VoxelHammerState.FullBlock;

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

        private static bool HasSurfaceNeighborInVerticalRange(
            int worldX, int worldY, int worldZ, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            for (int i = 0; i < SurfaceNeighborOffsets.Length; i++)
            {
                Vector2Int offset = SurfaceNeighborOffsets[i];
                int x = worldX + offset.x;
                int z = worldZ + offset.y;

                // Check the closest surface first. Flat terrain usually resolves at
                // offset zero; only a steep cliff needs a wider vertical search.
                for (int distance = 0;
                     distance <= MaximumSurfaceNeighborSearch;
                     distance++)
                {
                    if (HasSurfaceAtHeight(x, worldY + distance, z, ceiling, sampleVoxel))
                        return true;
                    if (distance > 0 &&
                        HasSurfaceAtHeight(x, worldY - distance, z, ceiling, sampleVoxel))
                        return true;
                }
            }

            return false;
        }

        private static bool HasSurfaceAtHeight(
            int x, int y, int z, bool ceiling,
            System.Func<int, int, int, VoxelType> sampleVoxel)
        {
            if (!VoxelConstants.IsSolid(sampleVoxel(x, y, z)))
                return false;

            bool belowSolid = VoxelConstants.IsSolid(sampleVoxel(x, y - 1, z));
            bool aboveSolid = VoxelConstants.IsSolid(sampleVoxel(x, y + 1, z));
            return ceiling
                ? !belowSolid && aboveSolid
                : !aboveSolid && belowSolid;
        }

        private static bool TryGetSurfaceCornerHeight(
            int worldX, int worldY, int worldZ, int corner,
            bool ceiling, System.Func<int, int, int, VoxelType> sampleVoxel,
            out int cornerHeight)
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
            {
                cornerHeight = 0;
                return false;
            }

            cornerHeight = Mathf.Clamp(sharedY - worldY, 0, 1);
            return true;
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
