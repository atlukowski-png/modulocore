using System.Diagnostics;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Low-overhead per-frame telemetry for chunk streaming and mesh generation.
    /// The GUI presentation lives in Reclaim.Game; this class stays in the world layer.
    /// </summary>
    public static class VoxelWorldDiagnostics
    {
        public static float LastWorldUpdateMs { get; private set; }
        public static float LastStreamingMs { get; private set; }
        public static float LastSaveProcessingMs { get; private set; }
        public static float LastChunkProcessingMs { get; private set; }
        public static float LastDirtyRebuildMs { get; private set; }
        public static float LastTerrainFillMs { get; private set; }
        public static float LastShapeClassificationMs { get; private set; }
        public static float LastChunkGenerationMs { get; private set; }
        public static float LastSnapshotRestoreMs { get; private set; }
        public static float LastMeshBuildMs { get; private set; }
        public static float LastColliderUpdateMs { get; private set; }

        public static float AverageWorldUpdateMs { get; private set; }
        public static float PeakWorldUpdateMs { get; private set; }
        public static float PeakChunkGenerationMs { get; private set; }
        public static float PeakMeshBuildMs { get; private set; }
        public static float ChunkLoadsPerSecond { get; private set; }
        public static float ChunkRebuildsPerSecond { get; private set; }

        public static int LoadedChunks { get; private set; }
        public static int ActiveColliders { get; private set; }
        public static int LoadQueueCount { get; private set; }
        public static int DirtyQueueCount { get; private set; }
        public static int PendingSaveCount { get; private set; }
        public static int SurfaceCacheCount { get; private set; }

        private static long _frameStart;
        private static float _frameStreamingMs;
        private static float _frameSaveProcessingMs;
        private static float _frameChunkProcessingMs;
        private static float _frameDirtyRebuildMs;
        private static float _frameTerrainFillMs;
        private static float _frameShapeClassificationMs;
        private static float _frameChunkGenerationMs;
        private static float _frameSnapshotRestoreMs;
        private static float _frameMeshBuildMs;
        private static float _frameColliderUpdateMs;
        private static float _frameMaxChunkGenerationMs;
        private static float _frameMaxMeshBuildMs;
        private static int _frameChunkLoads;
        private static int _frameChunkRebuilds;

        private static float _windowElapsed;
        private static float _windowWorldSum;
        private static float _windowWorldPeak;
        private static float _windowChunkGenerationPeak;
        private static float _windowMeshBuildPeak;
        private static int _windowFrames;
        private static int _windowChunkLoads;
        private static int _windowChunkRebuilds;

        public static long StartTimer() => Stopwatch.GetTimestamp();

        public static float ElapsedMilliseconds(long startTimestamp)
        {
            long elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
            return elapsedTicks * (1000f / Stopwatch.Frequency);
        }

        public static void BeginFrame()
        {
            _frameStart = Stopwatch.GetTimestamp();
            _frameStreamingMs = 0f;
            _frameSaveProcessingMs = 0f;
            _frameChunkProcessingMs = 0f;
            _frameDirtyRebuildMs = 0f;
            _frameTerrainFillMs = 0f;
            _frameShapeClassificationMs = 0f;
            _frameChunkGenerationMs = 0f;
            _frameSnapshotRestoreMs = 0f;
            _frameMeshBuildMs = 0f;
            _frameColliderUpdateMs = 0f;
            _frameMaxChunkGenerationMs = 0f;
            _frameMaxMeshBuildMs = 0f;
            _frameChunkLoads = 0;
            _frameChunkRebuilds = 0;
        }

        public static void RecordStreamingMs(float value) => _frameStreamingMs += value;
        public static void RecordSaveProcessingMs(float value) => _frameSaveProcessingMs += value;
        public static void RecordChunkProcessingMs(float value) => _frameChunkProcessingMs += value;
        public static void RecordDirtyRebuildMs(float value) => _frameDirtyRebuildMs += value;
        public static void RecordTerrainFillMs(float value) => _frameTerrainFillMs += value;
        public static void RecordShapeClassificationMs(float value) => _frameShapeClassificationMs += value;

        public static void RecordSnapshotRestoreMs(float value) =>
            _frameSnapshotRestoreMs += value;

        public static void RecordChunkGenerated(float milliseconds)
        {
            _frameChunkGenerationMs += milliseconds;
            _frameChunkLoads++;
            if (milliseconds > _frameMaxChunkGenerationMs)
                _frameMaxChunkGenerationMs = milliseconds;
        }

        public static void RecordMeshBuild(float milliseconds)
        {
            _frameMeshBuildMs += milliseconds;
            _frameChunkRebuilds++;
            if (milliseconds > _frameMaxMeshBuildMs)
                _frameMaxMeshBuildMs = milliseconds;
        }

        public static void RecordColliderUpdateMs(float milliseconds) =>
            _frameColliderUpdateMs += milliseconds;

        public static void EndFrame(
            float unscaledDeltaTime,
            int loadedChunks,
            int activeColliders,
            int loadQueueCount,
            int dirtyQueueCount,
            int pendingSaveCount,
            int surfaceCacheCount)
        {
            LastWorldUpdateMs = ElapsedMilliseconds(_frameStart);
            LastStreamingMs = _frameStreamingMs;
            LastSaveProcessingMs = _frameSaveProcessingMs;
            LastChunkProcessingMs = _frameChunkProcessingMs;
            LastDirtyRebuildMs = _frameDirtyRebuildMs;
            LastTerrainFillMs = _frameTerrainFillMs;
            LastShapeClassificationMs = _frameShapeClassificationMs;
            LastChunkGenerationMs = _frameChunkGenerationMs;
            LastSnapshotRestoreMs = _frameSnapshotRestoreMs;
            LastMeshBuildMs = _frameMeshBuildMs;
            LastColliderUpdateMs = _frameColliderUpdateMs;

            LoadedChunks = loadedChunks;
            ActiveColliders = activeColliders;
            LoadQueueCount = loadQueueCount;
            DirtyQueueCount = dirtyQueueCount;
            PendingSaveCount = pendingSaveCount;
            SurfaceCacheCount = surfaceCacheCount;

            float delta = unscaledDeltaTime > 0f ? unscaledDeltaTime : 0f;
            _windowElapsed += delta;
            _windowFrames++;
            _windowWorldSum += LastWorldUpdateMs;
            if (LastWorldUpdateMs > _windowWorldPeak)
                _windowWorldPeak = LastWorldUpdateMs;
            if (_frameMaxChunkGenerationMs > _windowChunkGenerationPeak)
                _windowChunkGenerationPeak = _frameMaxChunkGenerationMs;
            if (_frameMaxMeshBuildMs > _windowMeshBuildPeak)
                _windowMeshBuildPeak = _frameMaxMeshBuildMs;
            _windowChunkLoads += _frameChunkLoads;
            _windowChunkRebuilds += _frameChunkRebuilds;

            if (_windowElapsed < 1f)
                return;

            AverageWorldUpdateMs = _windowFrames > 0
                ? _windowWorldSum / _windowFrames : 0f;
            PeakWorldUpdateMs = _windowWorldPeak;
            PeakChunkGenerationMs = _windowChunkGenerationPeak;
            PeakMeshBuildMs = _windowMeshBuildPeak;
            ChunkLoadsPerSecond = _windowChunkLoads / _windowElapsed;
            ChunkRebuildsPerSecond = _windowChunkRebuilds / _windowElapsed;

            _windowElapsed = 0f;
            _windowWorldSum = 0f;
            _windowWorldPeak = 0f;
            _windowChunkGenerationPeak = 0f;
            _windowMeshBuildPeak = 0f;
            _windowFrames = 0;
            _windowChunkLoads = 0;
            _windowChunkRebuilds = 0;
        }
    }
}
