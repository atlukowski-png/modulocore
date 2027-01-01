using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// One 16-cubed chunk stores voxel type bytes and independent hammer-state bytes.
    /// Shape variants therefore do not consume block IDs.
    /// </summary>
    public sealed class ChunkData
    {
        private readonly byte[] _voxels;
        private readonly byte[] _hammerStates;
        private int _waterVoxelCount;
        private int _nonAirVoxelCount;

        public bool HasWater => _waterVoxelCount > 0;
        public bool IsEmpty => _nonAirVoxelCount == 0;
        public bool IsCompletelySolid => _nonAirVoxelCount == VoxelConstants.ChunkVolume && _waterVoxelCount == 0;
        public Vector3Int Coordinate { get; }
        public Vector3Int WorldOrigin => Coordinate * VoxelConstants.ChunkSize;
        public int VoxelCount => _voxels.Length;

        public ChunkData(Vector3Int coordinate)
        {
            Coordinate = coordinate;
            _voxels = new byte[VoxelConstants.ChunkVolume];
            _hammerStates = new byte[VoxelConstants.ChunkVolume];
        }

        public VoxelType Get(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return (VoxelType)_voxels[VoxelConstants.GetIndex(x, y, z)];
        }

        public bool Set(int x, int y, int z, VoxelType type)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            byte value = (byte)type;
            byte previousValue = _voxels[index];
            bool changed = previousValue != value;
            bool shapeReset = changed && _hammerStates[index] != (byte)VoxelHammerState.FullBlock;
            if (!changed && !shapeReset)
                return false;

            _voxels[index] = value;
            if (changed)
            {
                if (previousValue != (byte)VoxelType.Air) _nonAirVoxelCount--;
                if (value != (byte)VoxelType.Air) _nonAirVoxelCount++;
                if (previousValue == (byte)VoxelType.Water) _waterVoxelCount--;
                if (value == (byte)VoxelType.Water) _waterVoxelCount++;
                _hammerStates[index] = (byte)VoxelHammerState.FullBlock;
            }
            return true;
        }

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

        /// <summary>Legacy type-only snapshot API; hammer states default to full blocks.</summary>
        public byte[] CopyRawData() => (byte[])_voxels.Clone();

        public void LoadRawData(byte[] data)
        {
            if (data == null || data.Length != VoxelConstants.ChunkVolume)
                throw new ArgumentException("A legacy chunk snapshot must contain 4096 voxel bytes.", nameof(data));
            Buffer.BlockCopy(data, 0, _voxels, 0, _voxels.Length);
            Array.Clear(_hammerStates, 0, _hammerStates.Length);
            RecountVoxelCounts();
        }

        /// <summary>8192-byte payload: voxel types followed by hammer states; accepts legacy 4096-byte payloads.</summary>
        public byte[] CopySnapshotData()
        {
            byte[] snapshot = new byte[VoxelConstants.ChunkVolume * 2];
            Buffer.BlockCopy(_voxels, 0, snapshot, 0, _voxels.Length);
            Buffer.BlockCopy(_hammerStates, 0, snapshot, _voxels.Length, _hammerStates.Length);
            return snapshot;
        }

        public void LoadSnapshotData(byte[] data)
        {
            if (data == null ||
                (data.Length != VoxelConstants.ChunkVolume &&
                 data.Length != VoxelConstants.ChunkVolume * 2))
                throw new ArgumentException("A chunk snapshot must contain 4096 or 8192 bytes.", nameof(data));

            Buffer.BlockCopy(data, 0, _voxels, 0, _voxels.Length);
            if (data.Length == VoxelConstants.ChunkVolume)
            {
                Array.Clear(_hammerStates, 0, _hammerStates.Length);
                RecountVoxelCounts();
                return;
            }

            Buffer.BlockCopy(data, _voxels.Length, _hammerStates, 0, _hammerStates.Length);
            for (int i = 0; i < _hammerStates.Length; i++)
            {
                if (_hammerStates[i] >= (byte)VoxelHammerState.Count ||
                    _voxels[i] == (byte)VoxelType.Air ||
                    _voxels[i] == (byte)VoxelType.Water)
                {
                    _hammerStates[i] = (byte)VoxelHammerState.FullBlock;
                }
                else
                {
                    _hammerStates[i] = (byte)VoxelHammerStateEncoding.ToVertexOnly(
                        (VoxelHammerState)_hammerStates[i]);
                }
            }
            RecountVoxelCounts();
        }

        private void RecountVoxelCounts()
        {
            _nonAirVoxelCount = 0;
            _waterVoxelCount = 0;
            for (int i = 0; i < _voxels.Length; i++)
            {
                byte voxel = _voxels[i];
                if (voxel != (byte)VoxelType.Air) _nonAirVoxelCount++;
                if (voxel == (byte)VoxelType.Water) _waterVoxelCount++;
            }
        }

        private static void ValidateLocalCoordinate(int x, int y, int z)
        {
            if ((uint)x >= VoxelConstants.ChunkSize ||
                (uint)y >= VoxelConstants.ChunkSize ||
                (uint)z >= VoxelConstants.ChunkSize)
                throw new ArgumentOutOfRangeException(
                    nameof(x), $"Local voxel coordinate ({x}, {y}, {z}) is outside a chunk.");
        }
    }
}
