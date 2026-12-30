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
    /// independent two-scale Perlin height fields per terrace layer, supported cliff
    /// lips and shallow arch openings. A deterministic thermal pass transfers material
    /// downhill where neighbor height differences exceed a talus threshold; flat
    /// plateau interiors remain unchanged because their layer-noise mask is zero.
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
        private readonly float _layerFineDetailFrequency;
        private readonly float _layerDetailAmplitude;
        private readonly float _cliffOverhangDepth;
        private readonly float _thermalErosionStrength;
        private readonly float _thermalErosionTalus;
        // Salts 15-19 are reserved for the second Perlin octave of each terrace.
        private readonly float[] _seedOffsetCache = new float[48];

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
            float layerDetailAmplitude = 4.2f,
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
            _layerDetailFrequency = 1f / 78f;
            _layerFineDetailFrequency = 1f / 27f;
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

            // Deterministic winding caves are carved only well below the ground.
            // Global coordinates make tunnel paths continuous across chunk boundaries.
            if (IsSpaghettiCave(worldX, worldY, worldZ, profile))
                return VoxelType.Air;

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

        private bool IsSpaghettiCave(
            int worldX, int worldY, int worldZ, ColumnProfile profile)
        {
            const int minimumRoofThickness = 8;
            const int maximumCaveDepth = 42;
            const int minimumWorldY = -42;
            const float caveFrequency = 1f / 46f;
            const float tunnelTolerance = 0.052f;

            int depthBelowSurface = profile.SurfaceHeight - worldY;
            if (depthBelowSurface < minimumRoofThickness ||
                depthBelowSurface > maximumCaveDepth ||
                worldY < minimumWorldY)
                return false;

            int spawnDx = worldX - _spawnX;
            int spawnDz = worldZ - _spawnZ;
            if (spawnDx * spawnDx + spawnDz * spawnDz < 60 * 60)
                return false;

            // Three differently seeded Perlin projections are skewed through the
            // third world axis. Intersections of the two difference bands form
            // narrow winding 3D curves instead of broad cellular chambers.
            float x = worldX;
            float y = worldY;
            float z = worldZ;
            float fieldXY = SampleNoise(
                x + z * 0.31f, y - z * 0.23f, caveFrequency, 20);
            float fieldYZ = SampleNoise(
                y + x * 0.27f, z - x * 0.31f, caveFrequency, 21);
            float fieldZX = SampleNoise(
                z + y * 0.19f, x - y * 0.29f, caveFrequency, 22);

            float ridgeA = Mathf.Abs(fieldXY - fieldYZ);
            float ridgeB = Mathf.Abs(fieldYZ - fieldZX);
            return ridgeA < tunnelTolerance && ridgeB < tunnelTolerance;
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

            // Each terrace owns a different height field. Sample the two layers
            // surrounding the continuous regional coordinate independently, add
            // their own offsets to their own base elevations, then blend those
            // elevations. This changes the spacing and steepness of the transition;
            // a shared offset added to both sides would only move them together.
            int lowerLayer = Mathf.Clamp(
                Mathf.FloorToInt(continuousLayer),
                -MaximumRegionLayerOffset,
                MaximumRegionLayerOffset - 1);
            int upperLayer = Mathf.Min(
                MaximumRegionLayerOffset, lowerLayer + 1);
            float layerFraction = Mathf.Clamp01(continuousLayer - lowerLayer);
            float layerBlend = Mathf.SmoothStep(0f, 1f, layerFraction);

            float lowerLayerNoise = 0f;
            float upperLayerNoise = 0f;
            if (detailWeight > SurfaceTransitionEpsilon)
            {
                lowerLayerNoise = GetLayerDetailNoise(
                    worldX, worldZ, lowerLayer);
                upperLayerNoise = GetLayerDetailNoise(
                    worldX, worldZ, upperLayer);
            }

            float flatLayerNoise = flatLayer == lowerLayer
                ? lowerLayerNoise
                : upperLayerNoise;
            float flatHeight =
                _baseHeight + flatLayer * LayersPerTerrace +
                flatLayerNoise * detailWeight;
            float lowerLayerHeight =
                _baseHeight + lowerLayer * LayersPerTerrace +
                lowerLayerNoise * detailWeight;
            float upperLayerHeight =
                _baseHeight + upperLayer * LayersPerTerrace +
                upperLayerNoise * detailWeight;
            float continuousRegionalHeight = Mathf.Lerp(
                lowerLayerHeight, upperLayerHeight, layerBlend);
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
            int layerSlot = Mathf.Clamp(
                layer + MaximumRegionLayerOffset, 0, 4);
            int broadSalt = 10 + layerSlot;
            int fineSalt = 15 + layerSlot;

            // A broad layer-specific field sets the regional displacement; a
            // smaller, shorter-scale field breaks up long uniform cliff segments.
            float broad = SampleNoise(
                worldX, worldZ, _layerDetailFrequency, broadSalt) - 0.5f;
            float fine = SampleNoise(
                worldX, worldZ, _layerFineDetailFrequency, fineSalt) - 0.5f;
            return (broad * 0.72f + fine * 0.28f) *
                   2f * _layerDetailAmplitude;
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

        public VoxelType Sample(int worldX, int worldY, int worldZ)
        {
            int surfaceHeight = GetSurfaceHeight(worldX, worldZ);
            return SampleAtHeight(worldX, worldY, worldZ, surfaceHeight);
        }
    }
}
