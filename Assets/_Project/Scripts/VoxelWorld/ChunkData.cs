using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>CPU-side voxel storage for one 16-cubed chunk.</summary>
    public sealed class ChunkData
    {
        private readonly byte[] _voxels;

        public Vector3Int Coordinate { get; }
        public Vector3Int WorldOrigin => Coordinate * VoxelConstants.ChunkSize;
        public int VoxelCount => _voxels.Length;

        public ChunkData(Vector3Int coordinate)
        {
            Coordinate = coordinate;
            _voxels = new byte[VoxelConstants.ChunkVolume];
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
            if (_voxels[index] == value)
                return false;

            _voxels[index] = value;
            return true;
        }

        public byte[] CopyRawData() => (byte[])_voxels.Clone();

        public void LoadRawData(byte[] data)
        {
            if (data == null || data.Length != VoxelConstants.ChunkVolume)
                throw new ArgumentException("A chunk snapshot must contain exactly 4096 bytes.", nameof(data));

            Buffer.BlockCopy(data, 0, _voxels, 0, _voxels.Length);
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
