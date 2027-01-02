using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Stores compressed chunk snapshots outside the project folder. World seed is part
    /// of the directory and file header so one seed cannot silently load another world.
    /// </summary>
    public sealed class ChunkSaveStore
    {
        private const int FileMagic = 0x52434C4D; // RCLM
        private const int FileVersion = 5;
        private const int WaterLedgerMagic = 0x574C4447; // WLDG
        private const int WaterLedgerVersion = 1;
        private readonly string _worldDirectory;
        private readonly int _worldSeed;

        public string WorldDirectory => _worldDirectory;

        public static string GetWorldDirectory(int worldSeed) =>
            Path.Combine(
                Application.persistentDataPath,
                "ProjectReclaim",
                $"World_{worldSeed}");

        public ChunkSaveStore(int worldSeed)
        {
            _worldSeed = worldSeed;
            _worldDirectory = GetWorldDirectory(worldSeed);
            Directory.CreateDirectory(_worldDirectory);
        }

        public bool HasChunk(Vector3Int coordinate)
        {
            return File.Exists(GetChunkPath(coordinate));
        }

        public bool TryLoadChunk(Vector3Int coordinate, out byte[] voxelData)
        {
            return TryLoadChunk(coordinate, out voxelData, out _);
        }

        public bool TryLoadChunk(
            Vector3Int coordinate, out byte[] voxelData, out int snapshotVersion)
        {
            voxelData = null;
            snapshotVersion = 0;
            string path = GetChunkPath(coordinate);
            if (!File.Exists(path))
                return false;

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(stream))
                {
                    int magic = reader.ReadInt32();
                    int version = reader.ReadInt32();
                    if (magic != FileMagic ||
                        (version < 1 || version > FileVersion) ||
                        reader.ReadInt32() != _worldSeed ||
                        reader.ReadInt32() != coordinate.x ||
                        reader.ReadInt32() != coordinate.y ||
                        reader.ReadInt32() != coordinate.z)
                    {
                        Debug.LogWarning($"Project Reclaim: ignored incompatible chunk save {path}");
                        return false;
                    }

                    int rawLength = reader.ReadInt32();
                    uint checksum = reader.ReadUInt32();
                    int compressedLength = reader.ReadInt32();

                    bool validRawLength =
                        rawLength == VoxelConstants.ChunkVolume ||
                        (version >= 2 && rawLength == VoxelConstants.ChunkVolume * 2) ||
                        (version >= 3 && rawLength == VoxelConstants.ChunkVolume * 3);
                    if (!validRawLength || compressedLength <= 0 ||
                        compressedLength > 1024 * 1024 ||
                        compressedLength > stream.Length - stream.Position)
                    {
                        Debug.LogWarning($"Project Reclaim: ignored invalid chunk save {path}");
                        return false;
                    }

                    byte[] compressed = reader.ReadBytes(compressedLength);
                    if (compressed.Length != compressedLength)
                        return false;

                    using (var input = new MemoryStream(compressed))
                    using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                    using (var output = new MemoryStream(rawLength))
                    {
                        gzip.CopyTo(output);
                        byte[] result = output.ToArray();
                        if (result.Length != rawLength || ComputeChecksum(result) != checksum)
                        {
                            Debug.LogWarning($"Project Reclaim: chunk save checksum failed for {path}");
                            return false;
                        }

                        // v3 stored 0..255 liquid volumes in its third plane.
                        // v5 stores discrete Minecraft-style states in that plane.
                        if (version < 5 && result.Length == VoxelConstants.ChunkVolume * 3)
                        {
                            int waterOffset = VoxelConstants.ChunkVolume * 2;
                            int sourceIndex = -1;
                            int sourceY = int.MinValue;
                            int sourceAmount = -1;
                            for (int i = 0; i < VoxelConstants.ChunkVolume; i++)
                            {
                                byte amount = result[waterOffset + i];
                                byte solid = result[i];
                                if (amount == 0 ||
                                    (solid != (byte)VoxelType.Air && solid != (byte)VoxelType.Water))
                                {
                                    result[waterOffset + i] = VoxelWaterState.Empty;
                                    continue;
                                }

                                result[waterOffset + i] =
                                    VoxelWaterState.FromLegacyAmount(amount);
                                int y = i / (VoxelConstants.ChunkSize * VoxelConstants.ChunkSize);
                                if (y > sourceY || (y == sourceY && amount > sourceAmount))
                                {
                                    sourceIndex = i;
                                    sourceY = y;
                                    sourceAmount = amount;
                                }
                            }

                            // Old per-cell snapshots did not record source identity.
                            // Promote one highest wet cell per saved chunk to a source.
                            if (sourceIndex >= 0)
                                result[waterOffset + sourceIndex] = VoxelWaterState.Source;
                        }

                        voxelData = result;
                        snapshotVersion = version;
                        return true;
                    }
                }
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is InvalidDataException ||
                exception is EndOfStreamException ||
                exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Project Reclaim: could not read chunk save {path}: {exception.Message}");
                return false;
            }
        }

        public void SaveChunk(Vector3Int coordinate, byte[] voxelData)
        {
            if (voxelData == null ||
                (voxelData.Length != VoxelConstants.ChunkVolume &&
                 voxelData.Length != VoxelConstants.ChunkVolume * 2 &&
                 voxelData.Length != VoxelConstants.ChunkVolume * 3))
                throw new ArgumentException("Chunk snapshots must contain 4096, 8192 or 12288 bytes.", nameof(voxelData));

            Directory.CreateDirectory(_worldDirectory);

            byte[] compressed;
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress, true))
                    gzip.Write(voxelData, 0, voxelData.Length);
                compressed = output.ToArray();
            }

            string path = GetChunkPath(coordinate);
            string temporaryPath = path + ".tmp";

            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FileMagic);
                writer.Write(FileVersion);
                writer.Write(_worldSeed);
                writer.Write(coordinate.x);
                writer.Write(coordinate.y);
                writer.Write(coordinate.z);
                writer.Write(voxelData.Length);
                writer.Write(ComputeChecksum(voxelData));
                writer.Write(compressed.Length);
                writer.Write(compressed);
                writer.Flush();
                stream.Flush(true);
            }

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temporaryPath, path, null);
                }
                catch (PlatformNotSupportedException)
                {
                    ReplaceWithMove(temporaryPath, path);
                }
                catch (IOException)
                {
                    ReplaceWithMove(temporaryPath, path);
                }
            }
            else
            {
                File.Move(temporaryPath, path);
            }
        }


        public bool TryLoadWaterLedger(out byte[] ledgerData)
        {
            ledgerData = null;
            string path = GetWaterLedgerPath();
            if (!File.Exists(path)) return false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != WaterLedgerMagic ||
                        reader.ReadInt32() != WaterLedgerVersion ||
                        reader.ReadInt32() != _worldSeed) return false;
                    int rawLength = reader.ReadInt32();
                    uint checksum = reader.ReadUInt32();
                    int compressedLength = reader.ReadInt32();
                    if (rawLength <= 0 || rawLength > 256 * 1024 * 1024 ||
                        compressedLength <= 0 || compressedLength > stream.Length - stream.Position)
                        return false;
                    byte[] compressed = reader.ReadBytes(compressedLength);
                    if (compressed.Length != compressedLength) return false;
                    using (var input = new MemoryStream(compressed))
                    using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                    using (var output = new MemoryStream(rawLength))
                    {
                        gzip.CopyTo(output);
                        byte[] result = output.ToArray();
                        if (result.Length != rawLength || ComputeChecksum(result) != checksum)
                            return false;
                        ledgerData = result;
                        return true;
                    }
                }
            }
            catch (Exception exception) when (
                exception is IOException || exception is InvalidDataException ||
                exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Project Reclaim: could not read water ledger {path}: {exception.Message}");
                return false;
            }
        }

        private string GetWaterLedgerPath() =>
            Path.Combine(_worldDirectory, "water_ledger.vwl");

        private string GetChunkPath(Vector3Int coordinate) =>
            Path.Combine(
                _worldDirectory,
                $"chunk_{coordinate.x}_{coordinate.y}_{coordinate.z}.vxc");

        private static void ReplaceWithMove(string temporaryPath, string path)
        {
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temporaryPath, path);
        }

        private static uint ComputeChecksum(byte[] data)
        {
            const uint offsetBasis = 2166136261;
            const uint prime = 16777619;
            uint hash = offsetBasis;

            for (int i = 0; i < data.Length; i++)
            {
                hash ^= data[i];
                hash *= prime;
            }

            return hash;
        }
    }
}
