using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Cached free-volume and waterline tables for every hammer shape. A liquid byte
    /// represents 1/255 of a full voxel, so cut-away shapes have smaller capacities.
    /// </summary>
    public static class VoxelFluidGeometry
    {
        private const int ShapeCount = (int)VoxelHammerState.Count;
        private const int SampleResolution = 8;
        private const float Epsilon = 0.0001f;

        private static readonly Vector4[] SurfaceProfiles = new Vector4[ShapeCount];
        private static readonly bool[] CeilingProfiles = new bool[ShapeCount];
        private static readonly byte[] Capacities = new byte[ShapeCount];
        private static readonly byte[] SurfaceHeights = new byte[ShapeCount * 256];

        static VoxelFluidGeometry()
        {
            // Reuse one small curve buffer for every shape; the inverse lookup walks
            // the monotonic volume curve once instead of doing a 256x256 search.
            float[] volumeByHeight = new float[256];
            for (int stateIndex = 0; stateIndex < ShapeCount; stateIndex++)
            {
                VoxelHammerState state = (VoxelHammerState)stateIndex;
                SurfaceProfiles[stateIndex] =
                    ChunkMesher.GetWaterSurfaceProfile(state, out bool ceiling);
                CeilingProfiles[stateIndex] = ceiling;

                for (int heightIndex = 0; heightIndex < 256; heightIndex++)
                {
                    float waterline = heightIndex / 255f;
                    float total = 0f;
                    for (int z = 0; z < SampleResolution; z++)
                    for (int x = 0; x < SampleResolution; x++)
                    {
                        float sampleX = (x + 0.5f) / SampleResolution;
                        float sampleZ = (z + 0.5f) / SampleResolution;
                        float boundary = SampleSurfaceHeight(
                            SurfaceProfiles[stateIndex], sampleX, sampleZ);
                        total += ceiling
                            ? Mathf.Min(waterline, boundary)
                            : Mathf.Max(0f, waterline - boundary);
                    }
                    volumeByHeight[heightIndex] =
                        total / (SampleResolution * SampleResolution);
                }

                int capacity = Mathf.Clamp(
                    Mathf.RoundToInt(volumeByHeight[255] * 255f), 0, 255);
                Capacities[stateIndex] = (byte)capacity;

                int heightCursor = 0;
                for (int amount = 0; amount < 256; amount++)
                {
                    if (amount >= capacity)
                    {
                        SurfaceHeights[stateIndex * 256 + amount] = byte.MaxValue;
                        continue;
                    }

                    float targetVolume = amount / 255f;
                    while (heightCursor < 255 &&
                           volumeByHeight[heightCursor] < targetVolume)
                    {
                        heightCursor++;
                    }

                    int bestHeight = heightCursor;
                    if (heightCursor > 0 &&
                        Mathf.Abs(volumeByHeight[heightCursor - 1] - targetVolume) <=
                        Mathf.Abs(volumeByHeight[heightCursor] - targetVolume))
                    {
                        bestHeight = heightCursor - 1;
                    }

                    SurfaceHeights[stateIndex * 256 + amount] = (byte)bestHeight;
                }
            }
        }

        /// <summary>
        /// Forces the shape tables to initialize during world setup instead of the
        /// first live water tick, avoiding a one-time gameplay hitch.
        /// </summary>
        public static void WarmUp()
        {
        }

        public static byte GetCapacity(VoxelType voxelType, VoxelHammerState state)
        {
            if (!VoxelConstants.IsSolid(voxelType))
                return byte.MaxValue;

            int index = (byte)state;
            if ((uint)index >= ShapeCount)
                index = (int)VoxelHammerState.FullBlock;
            return Capacities[index];
        }

        /// <summary>Returns the local horizontal waterline in the range 0..1.</summary>
        public static float GetSurfaceHeight(
            VoxelType voxelType, VoxelHammerState state, byte amount)
        {
            if (!VoxelConstants.IsSolid(voxelType))
                return amount / 255f;

            int index = (byte)state;
            if ((uint)index >= ShapeCount)
                index = (int)VoxelHammerState.FullBlock;
            int capacity = Capacities[index];
            if (capacity == 0)
                return 0f;

            // An empty floor-shaped cell begins at its local floor height; an
            // empty ceiling-shaped cell begins at the cell bottom. Full ceiling
            // pockets top out against their roof instead of pretending to reach y=1.
            if (amount == 0)
                return CeilingProfiles[index]
                    ? 0f
                    : SampleSurfaceHeight(SurfaceProfiles[index], 0.5f, 0.5f);
            if (amount >= capacity && CeilingProfiles[index])
                return SampleSurfaceHeight(SurfaceProfiles[index], 0.5f, 0.5f);

            int clampedAmount = Mathf.Min(amount, capacity);
            return SurfaceHeights[index * 256 + clampedAmount] / 255f;
        }

        /// <summary>
        /// Gets the water level a dry destination presents at the face being entered.
        /// A floor-shaped ramp can be much lower at its entry edge than at its center;
        /// using its center height prevents shallow water from ever entering the ramp.
        /// </summary>
        public static float GetEntrySurfaceHeight(
            VoxelType voxelType,
            VoxelHammerState state,
            byte amount,
            Vector3Int direction)
        {
            if (amount > 0)
                return GetSurfaceHeight(voxelType, state, amount);

            if (!VoxelConstants.IsSolid(voxelType) || direction.y != 0)
                return 0f;

            int index = (byte)state;
            if ((uint)index >= ShapeCount)
                index = (int)VoxelHammerState.FullBlock;

            // Ceiling-shaped free volume opens from the cell bottom; only floor
            // shapes need their sloped lower boundary sampled at the entry face.
            if (CeilingProfiles[index])
                return 0f;

            float minimumHeight = 1f;
            const int samples = 8;
            for (int sample = 0; sample < samples; sample++)
            {
                float t = (sample + 0.5f) / samples;
                float x = direction.x > 0 ? 0f : direction.x < 0 ? 1f : t;
                float z = direction.z > 0 ? 0f : direction.z < 0 ? 1f : t;
                minimumHeight = Mathf.Min(
                    minimumHeight,
                    SampleSurfaceHeight(SurfaceProfiles[index], x, z));
            }

            return minimumHeight;
        }

        public static bool TryGetFluidInterval(
            VoxelType voxelType,
            VoxelHammerState state,
            byte amount,
            float x,
            float z,
            out float lower,
            out float upper)
        {
            lower = 0f;
            upper = 0f;
            if (amount == 0 || GetCapacity(voxelType, state) == 0)
                return false;

            float surface = GetSurfaceHeight(voxelType, state, amount);
            if (!VoxelConstants.IsSolid(voxelType))
            {
                upper = surface;
                return upper > Epsilon;
            }

            int index = (byte)state;
            if ((uint)index >= ShapeCount)
                index = (int)VoxelHammerState.FullBlock;
            float boundary = SampleSurfaceHeight(SurfaceProfiles[index], x, z);

            if (CeilingProfiles[index])
            {
                // Ceiling-shaped solids hold liquid below the roof profile.
                upper = Mathf.Min(surface, boundary);
            }
            else
            {
                // Floor-shaped solids hold liquid above their sloped surface.
                // The previous code set only the lower bound and left upper at zero,
                // making every non-ceiling shaped cell appear to contain no flowable
                // liquid even when its waterline was above the shape.
                lower = boundary;
                upper = surface;
            }

            return upper > lower + Epsilon;
        }

        /// <summary>Fraction of free voxel volume below a local horizontal surface.</summary>
        public static double GetFreeVolumeFractionAtHeight(
            VoxelType voxelType, VoxelHammerState state, double surfaceHeight)
        {
            double height = Math.Max(0d, Math.Min(1d, surfaceHeight));
            if (height <= 0d) return 0d;
            if (!VoxelConstants.IsSolid(voxelType)) return height;

            double volume = 0d;
            const int samples = 8;
            for (int z = 0; z < samples; z++)
            for (int x = 0; x < samples; x++)
            {
                float sx = (x + 0.5f) / samples;
                float sz = (z + 0.5f) / samples;
                if (!TryGetFreeInterval(voxelType, state, sx, sz,
                        out float lower, out float upper)) continue;
                double filled = Math.Max(0d, Math.Min(height, upper) - lower);
                if (filled > 0d) volume += filled;
            }
            return volume / (samples * samples);
        }

        public static bool TryGetFreeInterval(
            VoxelType voxelType,
            VoxelHammerState state,
            float x,
            float z,
            out float lower,
            out float upper)
        {
            lower = 0f;
            upper = 1f;
            if (!VoxelConstants.IsSolid(voxelType))
                return true;

            int index = (byte)state;
            if ((uint)index >= ShapeCount)
                index = (int)VoxelHammerState.FullBlock;
            if (Capacities[index] == 0)
            {
                upper = 0f;
                return false;
            }

            float boundary = SampleSurfaceHeight(SurfaceProfiles[index], x, z);
            if (CeilingProfiles[index])
                upper = boundary;
            else
                lower = boundary;

            return upper > lower + Epsilon;
        }

        /// <summary>
        /// Tests whether the source liquid has an open cardinal path into free volume
        /// in the destination. Unloaded chunks are handled by the caller as closed.
        /// </summary>
        public static bool CanFlowAcross(
            VoxelType sourceType,
            VoxelHammerState sourceState,
            byte sourceAmount,
            VoxelType destinationType,
            VoxelHammerState destinationState,
            Vector3Int direction)
        {
            if (sourceAmount == 0)
                return false;

            // Two unshaped air/liquid cells have no geometric face obstruction.
            if (!VoxelConstants.IsSolid(sourceType) &&
                !VoxelConstants.IsSolid(destinationType))
                return true;

            if (direction == Vector3Int.down)
            {
                for (int z = 0; z < 4; z++)
                for (int x = 0; x < 4; x++)
                {
                    float sx = (x + 0.5f) / 4f;
                    float sz = (z + 0.5f) / 4f;
                    if (!TryGetFluidInterval(
                            sourceType, sourceState, sourceAmount, sx, sz,
                            out float sourceLow, out float sourceHigh) ||
                        sourceLow > Epsilon || sourceHigh <= Epsilon)
                        continue;

                    if (TryGetFreeInterval(
                            destinationType, destinationState, sx, sz,
                            out float destinationLow, out float destinationHigh) &&
                        destinationLow < 1f - Epsilon &&
                        destinationHigh >= 1f - Epsilon)
                        return true;
                }
                return false;
            }

            if (direction.y != 0)
                return false;

            for (int sample = 0; sample < 8; sample++)
            {
                float t = (sample + 0.5f) / 8f;
                float sourceX = direction.x > 0 ? 1f : direction.x < 0 ? 0f : t;
                float sourceZ = direction.z > 0 ? 1f : direction.z < 0 ? 0f : t;
                float destinationX = direction.x > 0 ? 0f : direction.x < 0 ? 1f : t;
                float destinationZ = direction.z > 0 ? 0f : direction.z < 0 ? 1f : t;

                if (!TryGetFluidInterval(
                        sourceType, sourceState, sourceAmount, sourceX, sourceZ,
                        out float sourceLow, out float sourceHigh))
                    continue;

                if (TryGetFreeInterval(
                        destinationType, destinationState, destinationX, destinationZ,
                        out float destinationLow, out float destinationHigh) &&
                    sourceHigh > destinationLow + Epsilon &&
                    destinationHigh > sourceLow + Epsilon)
                    return true;
            }

            return false;
        }

        private static float SampleSurfaceHeight(Vector4 profile, float x, float z)
        {
            float south = Mathf.Lerp(profile.x, profile.y, x);
            float north = Mathf.Lerp(profile.w, profile.z, x);
            return Mathf.Lerp(north, south, z);
        }
    }
}
