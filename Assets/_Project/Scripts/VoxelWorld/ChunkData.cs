using System;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// One 16-cubed chunk stores solid voxel IDs, independent hammer states and
    /// one byte of conserved liquid volume per cell. Water is an overlay, not a block ID.
    /// </summary>
    public sealed class ChunkData
    {
        private readonly byte[] _voxels;
        private readonly byte[] _hammerStates;
        private readonly byte[] _waterAmounts;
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
            _waterAmounts = new byte[VoxelConstants.ChunkVolume];
        }

        /// <summary>
        /// Returns the solid block type, or Water for a wet cell with no solid block.
        /// A shaped solid can therefore contain water without losing its block identity.
        /// </summary>
        public VoxelType Get(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            byte solid = _voxels[index];
            return solid == (byte)VoxelType.Air && _waterAmounts[index] > 0
                ? VoxelType.Water
                : (VoxelType)solid;
        }

        /// <summary>Returns the underlying solid block identity without the water overlay.</summary>
        public VoxelType GetSolidVoxelType(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return (VoxelType)_voxels[VoxelConstants.GetIndex(x, y, z)];
        }

        public byte GetWaterAmount(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            return _waterAmounts[VoxelConstants.GetIndex(x, y, z)];
        }

        /// <summary>
        /// Sets a voxel's solid identity. Setting Water creates a full water cell;
        /// removing a water-only cell empties it. Removing a solid preserves any
        /// liquid stored in its carved-out hammer volume.
        /// </summary>
        public bool Set(int x, int y, int z, VoxelType type)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);

            if (type == VoxelType.Water)
            {
                bool solidChanged = _voxels[index] != (byte)VoxelType.Air;
                bool waterChanged = _waterAmounts[index] != byte.MaxValue;
                if (!solidChanged && !waterChanged)
                    return false;

                if (solidChanged)
                    _nonAirVoxelCount--;
                if (_waterAmounts[index] == 0)
                    _waterVoxelCount++;

                _voxels[index] = (byte)VoxelType.Air;
                _waterAmounts[index] = byte.MaxValue;
                _hammerStates[index] = (byte)VoxelHammerState.FullBlock;
                return true;
            }

            byte previousValue = _voxels[index];
            if (type == VoxelType.Air && previousValue == (byte)VoxelType.Air)
            {
                // Explicitly setting Air on a water-only cell keeps the old removal
                // behavior. Air edits on carved solids preserve their water overlay.
                if (_waterAmounts[index] == 0)
                    return false;
                _waterAmounts[index] = 0;
                _waterVoxelCount--;
                return true;
            }

            byte value = (byte)type;
            if (previousValue == value)
                return false;

            if (previousValue != (byte)VoxelType.Air)
                _nonAirVoxelCount--;
            if (value != (byte)VoxelType.Air)
                _nonAirVoxelCount++;

            _voxels[index] = value;
            _hammerStates[index] = (byte)VoxelHammerState.FullBlock;
            return true;
        }

        /// <summary>Changes only liquid quantity. Callers must enforce shape capacity.</summary>
        public bool SetWaterAmount(int x, int y, int z, byte amount)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            byte previous = _waterAmounts[index];
            if (previous == amount)
                return false;

            if (previous == 0 && amount > 0)
                _waterVoxelCount++;
            else if (previous > 0 && amount == 0)
                _waterVoxelCount--;

            _waterAmounts[index] = amount;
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

        /// <summary>
        /// Legacy type-only snapshot API. Wet air cells are written as Water markers
        /// so older callers retain the previous visible representation.
        /// </summary>
        public byte[] CopyRawData()
        {
            byte[] copy = (byte[])_voxels.Clone();
            for (int i = 0; i < copy.Length; i++)
            {
                if (copy[i] == (byte)VoxelType.Air && _waterAmounts[i] > 0)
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
            Array.Clear(_waterAmounts, 0, _waterAmounts.Length);
            RecountVoxelCountsAndMigrateWater();
        }

        /// <summary>v4 contains terrain and hammer shape only; water lives in the ledger.</summary>
        public byte[] CopySnapshotData()
        {
            byte[] snapshot = new byte[VoxelConstants.ChunkVolume * 2];
            Buffer.BlockCopy(_voxels, 0, snapshot, 0, _voxels.Length);
            Buffer.BlockCopy(_hammerStates, 0, snapshot, _voxels.Length, _hammerStates.Length);
            return snapshot;
        }

        public bool ClearLegacyWaterAmounts()
        {
            bool hadLegacy = false;
            for (int i = 0; i < _waterAmounts.Length; i++)
                if (_waterAmounts[i] > 0) { hadLegacy = true; break; }
            Array.Clear(_waterAmounts, 0, _waterAmounts.Length);
            _waterVoxelCount = 0;
            return hadLegacy;
        }

        public void ClearLegacyWaterAmount(int x, int y, int z)
        {
            ValidateLocalCoordinate(x, y, z);
            int index = VoxelConstants.GetIndex(x, y, z);
            if (_waterAmounts[index] > 0) _waterVoxelCount--;
            _waterAmounts[index] = 0;
        }

        public void SetDerivedWaterCellCount(int count)
        {
            _waterVoxelCount = Math.Max(0, Math.Min(VoxelConstants.ChunkVolume, count));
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
            Array.Clear(_waterAmounts, 0, _waterAmounts.Length);

            if (data.Length >= VoxelConstants.ChunkVolume * 2)
            {
                Buffer.BlockCopy(
                    data, _voxels.Length, _hammerStates, 0, _hammerStates.Length);
            }

            if (data.Length == VoxelConstants.ChunkVolume * 3)
            {
                Buffer.BlockCopy(
                    data, _voxels.Length * 2, _waterAmounts, 0, _waterAmounts.Length);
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
                    if (_waterAmounts[i] == 0)
                        _waterAmounts[i] = byte.MaxValue;
                    voxel = (byte)VoxelType.Air;
                }

                if (voxel != (byte)VoxelType.Air)
                    _nonAirVoxelCount++;
                if (_waterAmounts[i] > 0)
                    _waterVoxelCount++;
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
