using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// One 16-cubed chunk stores solid voxel IDs, independent hammer states and
    /// a compact Minecraft-style water state for each cell.
    /// </summary>
    public sealed class ChunkData
    {
        private readonly byte[] _voxels;
        private readonly byte[] _hammerStates;
        private readonly byte[] _waterStates;
        private int _waterVoxelCount;
        private int _nonAirVoxelCount;

        public bool HasWater => _waterVoxelCount > 0;
        public int WaterCellCount => _waterVoxelCount;
        public bool IsEmpty => _nonAirVoxelCount == 0 && _waterVoxelCount == 0;
        public bool IsCompletelySolid =>
            _nonAirVoxelCount == VoxelConstants.ChunkVolume && _waterVoxelCount == 0;
        public Vector3Int Coordinate { get; }
        public Vector3Int WorldOrigin => Coordinate * VoxelConstants.ChunkSize;
        public int VoxelCount => _voxels.Length;

        public ChunkData(Vector3Int coordinate)
        {
            Coordinate = coordinate;
            _voxels = new byte[VoxelConstants.ChunkVolume];
            _hammerStates = new byte[VoxelConstants.ChunkVolume];
            _waterStates = new byte[VoxelConstants.ChunkVolume];
        }

        public VoxelType Get(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            byte solid = _voxels[index];
            return solid == (byte)VoxelType.Air && _waterStates[index] != VoxelWaterState.Empty
                ? VoxelType.Water
                : (VoxelType)solid;
        }

        public VoxelType GetSolidVoxelType(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return (VoxelType)_voxels[VoxelConstants.GetIndex(x, y, z)];
        }

        public byte GetWaterState(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return _waterStates[VoxelConstants.GetIndex(x, y, z)];
        }

        // Compatibility accessor for existing UI/debug callers; values are now states, not volume.
        public byte GetWaterAmount(int x, int y, int z) => GetWaterState(x, y, z);

        public bool Set(int x, int y, int z, VoxelType type)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);

            if (type == VoxelType.Water)
            {
                if (_voxels[index] != (byte)VoxelType.Air)
                    return false;
                return SetWaterState(x, y, z, VoxelWaterState.Source);
            }

            byte previousValue = _voxels[index];
            if (type == VoxelType.Air && previousValue == (byte)VoxelType.Air)
                return SetWaterState(x, y, z, VoxelWaterState.Empty);

            byte value = (byte)type;
            if (previousValue == value)
                return false;

            if (_waterStates[index] != VoxelWaterState.Empty)
            {
                _waterStates[index] = VoxelWaterState.Empty;
                _waterVoxelCount--;
            }

            if (previousValue != (byte)VoxelType.Air)
                _nonAirVoxelCount--;
            if (value != (byte)VoxelType.Air)
                _nonAirVoxelCount++;

            _voxels[index] = value;
            _hammerStates[index] = (byte)VoxelHammerState.FullBlock;
            return true;
        }

        public bool SetWaterState(int x, int y, int z, byte state)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            if (_voxels[index] != (byte)VoxelType.Air)
                return false;

            if (state > VoxelWaterState.Maximum)
                state = VoxelWaterState.FromLegacyAmount(state);

            byte previous = _waterStates[index];
            if (previous == state)
                return false;

            if (previous == VoxelWaterState.Empty && state != VoxelWaterState.Empty)
                _waterVoxelCount++;
            else if (previous != VoxelWaterState.Empty && state == VoxelWaterState.Empty)
                _waterVoxelCount--;

            _waterStates[index] = state;
            return true;
        }

        // Legacy compatibility wrapper. New simulation code must use discrete states.
        public bool SetWaterAmount(int x, int y, int z, byte amount) =>
            SetWaterState(x, y, z, VoxelWaterState.FromLegacyAmount(amount));

        public VoxelHammerState GetHammerState(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return (VoxelHammerState)_hammerStates[VoxelConstants.GetIndex(x, y, z)];
        }

        public bool SetHammerState(int x, int y, int z, VoxelHammerState state)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            byte rawState = (byte)state;
            byte value = rawState < (byte)VoxelHammerState.Count
                ? (byte)VoxelHammerStateEncoding.ToVertexOnly(state)
                : (byte)VoxelHammerState.FullBlock;
            if (_hammerStates[index] == value)
                return false;
            _hammerStates[index] = value;
            return true;
        }

        public byte[] CopyRawData()
        {
            byte[] copy = (byte[])_voxels.Clone();
            for (int i = 0; i < copy.Length; i++)
            {
                if (copy[i] == (byte)VoxelType.Air &&
                    _waterStates[i] != VoxelWaterState.Empty)
                    copy[i] = (byte)VoxelType.Water;
            }
            return copy;
        }

        public void LoadRawData(byte[] data)
        {
            if (data == null || data.Length != VoxelConstants.ChunkVolume)
                throw new ArgumentException(
                    "A legacy chunk snapshot must contain 4096 voxel bytes.", nameof(data));

            Buffer.BlockCopy(data, 0, _voxels, 0, _voxels.Length);
            Array.Clear(_hammerStates, 0, _hammerStates.Length);
            Array.Clear(_waterStates, 0, _waterStates.Length);
            RecountVoxelCountsAndMigrateWater();
        }

        /// <summary>v5 stores terrain, hammer shape, and discrete water state planes.</summary>
        public byte[] CopySnapshotData()
        {
            byte[] snapshot = new byte[VoxelConstants.ChunkVolume * 3];
            Buffer.BlockCopy(_voxels, 0, snapshot, 0, _voxels.Length);
            Buffer.BlockCopy(_hammerStates, 0, snapshot, _voxels.Length, _hammerStates.Length);
            Buffer.BlockCopy(_waterStates, 0, snapshot, _voxels.Length * 2, _waterStates.Length);
            return snapshot;
        }

        public void LoadSnapshotData(byte[] data)
        {
            if (data == null ||
                (data.Length != VoxelConstants.ChunkVolume &&
                 data.Length != VoxelConstants.ChunkVolume * 2 &&
                 data.Length != VoxelConstants.ChunkVolume * 3))
            {
                throw new ArgumentException(
                    "A chunk snapshot must contain 4096, 8192 or 12288 bytes.", nameof(data));
            }

            Buffer.BlockCopy(data, 0, _voxels, 0, _voxels.Length);
            Array.Clear(_hammerStates, 0, _hammerStates.Length);
            Array.Clear(_waterStates, 0, _waterStates.Length);

            if (data.Length >= VoxelConstants.ChunkVolume * 2)
            {
                Buffer.BlockCopy(
                    data, _voxels.Length, _hammerStates, 0, _hammerStates.Length);
            }

            if (data.Length == VoxelConstants.ChunkVolume * 3)
            {
                Buffer.BlockCopy(
                    data, _voxels.Length * 2, _waterStates, 0, _waterStates.Length);
            }

            RecountVoxelCountsAndMigrateWater();

            for (int i = 0; i < _hammerStates.Length; i++)
            {
                if (_hammerStates[i] >= (byte)VoxelHammerState.Count ||
                    _voxels[i] == (byte)VoxelType.Air)
                {
                    _hammerStates[i] = (byte)VoxelHammerState.FullBlock;
                }
                else
                {
                    _hammerStates[i] = (byte)VoxelHammerStateEncoding.ToVertexOnly(
                        (VoxelHammerState)_hammerStates[i]);
                }
            }
        }

        private void RecountVoxelCountsAndMigrateWater()
        {
            _nonAirVoxelCount = 0;
            _waterVoxelCount = 0;

            for (int i = 0; i < _voxels.Length; i++)
            {
                byte voxel = _voxels[i];
                if (voxel == (byte)VoxelType.Water)
                {
                    _voxels[i] = (byte)VoxelType.Air;
                    _waterStates[i] = VoxelWaterState.Source;
                    voxel = (byte)VoxelType.Air;
                }

                if (_waterStates[i] > VoxelWaterState.Maximum)
                    _waterStates[i] = VoxelWaterState.FromLegacyAmount(_waterStates[i]);

                if (voxel != (byte)VoxelType.Air)
                {
                    _nonAirVoxelCount++;
                    _waterStates[i] = VoxelWaterState.Empty;
                }
                else if (_waterStates[i] != VoxelWaterState.Empty)
                {
                    _waterVoxelCount++;
                }
            }
        }

        private static void ValidateLocalCoordinate(int x, int y, int z)
        {
            if ((uint)x >= VoxelConstants.ChunkSize ||
                (uint)y >= VoxelConstants.ChunkSize ||
                (uint)z >= VoxelConstants.ChunkSize)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(x), $"Local voxel coordinate ({x}, {y}, {z}) is outside a chunk.");
            }
        }
    }
}