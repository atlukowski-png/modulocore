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
        public static float LastRefreshStreamingMs { get; private set; }
        public static float LastCollisionRangeMs { get; private set; }
        public static float LastSaveProcessingMs { get; private set; }
        public static float LastSaveSnapshotQueueMs { get; private set; }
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
        public static float AverageStreamingMs { get; private set; }
        public static float PeakStreamingMs { get; private set; }
        public static float AverageRefreshStreamingMs { get; private set; }
        public static float PeakRefreshStreamingMs { get; private set; }
        public static float AverageCollisionRangeMs { get; private set; }
        public static float PeakCollisionRangeMs { get; private set; }
        public static float AverageSaveProcessingMs { get; private set; }
        public static float PeakSaveProcessingMs { get; private set; }
        public static float AverageSaveSnapshotQueueMs { get; private set; }
        public static float PeakSaveSnapshotQueueMs { get; private set; }
        public static float AverageChunkProcessingMs { get; private set; }
        public static float PeakChunkProcessingMs { get; private set; }
        public static float AverageDirtyRebuildMs { get; private set; }
        public static float PeakDirtyRebuildMs { get; private set; }
        public static float AverageTerrainFillMs { get; private set; }
        public static float PeakTerrainFillMs { get; private set; }
        public static float AverageShapeClassificationMs { get; private set; }
        public static float PeakShapeClassificationMs { get; private set; }
        public static float AverageChunkGenerationWorkMs { get; private set; }
        public static float PeakChunkGenerationWorkMs { get; private set; }
        public static float AverageSnapshotRestoreMs { get; private set; }
        public static float PeakSnapshotRestoreMs { get; private set; }
        public static float AverageMeshBuildWorkMs { get; private set; }
        public static float PeakMeshBuildWorkMs { get; private set; }
        public static float AverageColliderUpdateMs { get; private set; }
        public static float PeakColliderUpdateMs { get; private set; }
        public static float AverageColumnCombineMs { get; private set; }
        public static float PeakColumnCombineMs { get; private set; }

        // Largest single chunk/mesh operation observed during the last one-second window.
        public static float PeakChunkGenerationMs { get; private set; }
        public static float PeakMeshBuildMs { get; private set; }
        public static float ChunkLoadsPerSecond { get; private set; }
        public static float ChunkRebuildsPerSecond { get; private set; }

        public static bool SingleMaterialTerrainRendering { get; private set; }
        public static int LoadedChunks { get; private set; }
        public static int RenderedChunks { get; private set; }
        public static int RenderColumnGroups { get; private set; }
        public static int EmptyChunks => LoadedChunks - RenderedChunks;
        public static bool LastUsedSolidChunkFastPath { get; private set; }
        public static int ActiveColliders { get; private set; }
        public static int LoadQueueCount { get; private set; }
        public static int DirtyQueueCount { get; private set; }
        public static int PendingSaveCount { get; private set; }
        public static int SurfaceCacheCount { get; private set; }
        public static int LastGreedySourceFaces { get; private set; }
        public static int LastGreedyQuads { get; private set; }
        public static int LastGreedyVerticesSaved { get; private set; }
        public static int LastGreedyTrianglesSaved { get; private set; }
        public static float ChunkLoadIntervalMs { get; private set; }
        public static float DirtyRebuildIntervalMs { get; private set; }
        public static float MinimumChunkWorkSpacingMs { get; private set; }

        public static void SetSingleMaterialTerrainRendering(bool enabled)
        {
            SingleMaterialTerrainRendering = enabled;
        }

        public static void ConfigureWorkPacing(
            float loadIntervalSeconds, float rebuildIntervalSeconds, float minimumSpacingSeconds)
        {
            ChunkLoadIntervalMs = loadIntervalSeconds * 1000f;
            DirtyRebuildIntervalMs = rebuildIntervalSeconds * 1000f;
            MinimumChunkWorkSpacingMs = minimumSpacingSeconds * 1000f;
        }

        public static int WaterCellUpdatesLastTick { get; private set; }
        public static int WaterQueuedCellCount { get; private set; }
        public static int WaterCellUpdateBudget { get; private set; }
        public static int WaterMeshQueueCount { get; private set; }
        public static float WaterSimulationMilliseconds { get; private set; }
        public static int WaterTopologyCells { get; private set; }
        public static int WaterTopologyRegions { get; private set; }
        public static int WaterTopologyOpenings { get; private set; }
        public static int WaterTopologyMergeNodes { get; private set; }
        public static float WaterTopologyRebuildMilliseconds { get; private set; }
        public static int WaterTopologyRebuildCount { get; private set; }
        public static int WaterLedgerAccounts { get; private set; }
        public static int WaterReservoirAccounts { get; private set; }
        public static int WaterPendingOverflowAccounts { get; private set; }
        public static long WaterStoredUnits { get; private set; }
        public static long WaterConservationErrorUnits { get; private set; }

        public static void RecordWaterLedger(
            int accounts, int reservoirs, int pending,
            long storedUnits, long conservationErrorUnits)
        {
            WaterLedgerAccounts = accounts;
            WaterReservoirAccounts = reservoirs;
            WaterPendingOverflowAccounts = pending;
            WaterStoredUnits = storedUnits;
            WaterConservationErrorUnits = conservationErrorUnits;
        }

        public static void RecordWaterTopology(
            int cells, int regions, int openings, int mergeNodes, float milliseconds)
        {
            WaterTopologyCells = cells;
            WaterTopologyRegions = regions;
            WaterTopologyOpenings = openings;
            WaterTopologyMergeNodes = mergeNodes;
            WaterTopologyRebuildMilliseconds = milliseconds;
            WaterTopologyRebuildCount++;
        }

        public static void RecordWaterSimulation(
            int processedCells, int queuedCells, int updateBudget,
            float milliseconds, int dirtyWaterMeshes)
        {
            WaterCellUpdatesLastTick = processedCells;
            WaterQueuedCellCount = queuedCells;
            WaterCellUpdateBudget = updateBudget;
            WaterSimulationMilliseconds = milliseconds;
            WaterMeshQueueCount = dirtyWaterMeshes;
        }

        private static long _frameStart;
        private static float _frameStreamingMs;
        private static float _frameRefreshStreamingMs;
        private static float _frameCollisionRangeMs;
        private static float _frameSaveProcessingMs;
        private static float _frameSaveSnapshotQueueMs;
        private static float _frameChunkProcessingMs;
        private static float _frameDirtyRebuildMs;
        private static float _frameTerrainFillMs;
        private static float _frameShapeClassificationMs;
        private static float _frameChunkGenerationMs;
        private static float _frameSnapshotRestoreMs;
        private static float _frameMeshBuildMs;
        private static float _frameColliderUpdateMs;
        private static float _frameColumnCombineMs;
        private static float _frameMaxChunkGenerationMs;
        private static float _frameMaxMeshBuildMs;
        private static int _frameChunkLoads;
        private static int _frameChunkRebuilds;

        private static float _windowElapsed;
        private static int _windowFrames;
        private static float _sumWorld;
        private static float _sumStreaming, _peakStreaming;
        private static float _sumRefreshStreaming, _peakRefreshStreaming;
        private static float _sumCollisionRange, _peakCollisionRange;
        private static float _sumSave, _peakSave;
        private static float _sumSaveSnapshotQueue, _peakSaveSnapshotQueue;
        private static float _sumChunkProcessing, _peakChunkProcessing;
        private static float _sumDirty, _peakDirty;
        private static float _sumTerrain, _peakTerrain;
        private static float _sumShape, _peakShape;
        private static float _sumChunkGenerationWork, _peakChunkGenerationWork;
        private static float _sumSnapshotRestore, _peakSnapshotRestore;
        private static float _sumMeshWork, _peakMeshWork;
        private static float _sumColliderUpdate, _peakColliderUpdate;
        private static float _sumColumnCombine, _peakColumnCombine;
        private static float _windowWorldPeak;
        private static float _windowChunkGenerationPeak;
        private static float _windowMeshBuildPeak;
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
            _frameRefreshStreamingMs = 0f;
            _frameCollisionRangeMs = 0f;
            _frameSaveProcessingMs = 0f;
            _frameSaveSnapshotQueueMs = 0f;
            _frameChunkProcessingMs = 0f;
            _frameDirtyRebuildMs = 0f;
            _frameTerrainFillMs = 0f;
            _frameShapeClassificationMs = 0f;
            _frameChunkGenerationMs = 0f;
            _frameSnapshotRestoreMs = 0f;
            _frameMeshBuildMs = 0f;
            _frameColliderUpdateMs = 0f;
            _frameColumnCombineMs = 0f;
            _frameMaxChunkGenerationMs = 0f;
            _frameMaxMeshBuildMs = 0f;
            _frameChunkLoads = 0;
            _frameChunkRebuilds = 0;
        }

        public static void RecordStreamingMs(float value) => _frameStreamingMs += value;
        public static void RecordRefreshStreamingMs(float value) => _frameRefreshStreamingMs += value;
        public static void RecordCollisionRangeMs(float value) => _frameCollisionRangeMs += value;
        public static void RecordSaveProcessingMs(float value) => _frameSaveProcessingMs += value;
        public static void RecordSaveSnapshotQueueMs(float value) => _frameSaveSnapshotQueueMs += value;
        public static void RecordChunkProcessingMs(float value) => _frameChunkProcessingMs += value;
        public static void RecordDirtyRebuildMs(float value) => _frameDirtyRebuildMs += value;
        public static void RecordTerrainFillMs(float value) => _frameTerrainFillMs += value;
        public static void RecordShapeClassificationMs(float value) => _frameShapeClassificationMs += value;
        public static void RecordSnapshotRestoreMs(float value) => _frameSnapshotRestoreMs += value;

        public static void RecordChunkGenerated(float milliseconds)
        {
            _frameChunkGenerationMs += milliseconds;
            _frameChunkLoads++;
            if (milliseconds > _frameMaxChunkGenerationMs)
                _frameMaxChunkGenerationMs = milliseconds;
        }

        public static void RecordMeshBuild(
            float milliseconds,
            int greedySourceFaces,
            int greedyQuads,
            int greedyVerticesSaved,
            int greedyTrianglesSaved,
            bool usedSolidChunkFastPath)
        {
            _frameMeshBuildMs += milliseconds;
            _frameChunkRebuilds++;
            if (milliseconds > _frameMaxMeshBuildMs)
                _frameMaxMeshBuildMs = milliseconds;

            LastGreedySourceFaces = greedySourceFaces;
            LastGreedyQuads = greedyQuads;
            LastGreedyVerticesSaved = greedyVerticesSaved;
            LastGreedyTrianglesSaved = greedyTrianglesSaved;
            LastUsedSolidChunkFastPath = usedSolidChunkFastPath;
        }

        public static void RecordColliderUpdateMs(float milliseconds) =>
            _frameColliderUpdateMs += milliseconds;

        public static void RecordColumnCombineMs(float milliseconds) =>
            _frameColumnCombineMs += milliseconds;

        private static void Accumulate(float value, ref float sum, ref float peak)
        {
            sum += value;
            if (value > peak)
                peak = value;
        }

        public static void EndFrame(
            float unscaledDeltaTime,
            int loadedChunks,
            int renderedChunks,
            int renderColumnGroups,
            int activeColliders,
            int loadQueueCount,
            int dirtyQueueCount,
            int pendingSaveCount,
            int surfaceCacheCount)
        {
            LastWorldUpdateMs = ElapsedMilliseconds(_frameStart);
            LastStreamingMs = _frameStreamingMs;
            LastRefreshStreamingMs = _frameRefreshStreamingMs;
            LastCollisionRangeMs = _frameCollisionRangeMs;
            LastSaveProcessingMs = _frameSaveProcessingMs;
            LastSaveSnapshotQueueMs = _frameSaveSnapshotQueueMs;
            LastChunkProcessingMs = _frameChunkProcessingMs;
            LastDirtyRebuildMs = _frameDirtyRebuildMs;
            LastTerrainFillMs = _frameTerrainFillMs;
            LastShapeClassificationMs = _frameShapeClassificationMs;
            LastChunkGenerationMs = _frameChunkGenerationMs;
            LastSnapshotRestoreMs = _frameSnapshotRestoreMs;
            LastMeshBuildMs = _frameMeshBuildMs;
            LastColliderUpdateMs = _frameColliderUpdateMs;

            LoadedChunks = loadedChunks;
            RenderedChunks = renderedChunks;
            RenderColumnGroups = renderColumnGroups;
            ActiveColliders = activeColliders;
            LoadQueueCount = loadQueueCount;
            DirtyQueueCount = dirtyQueueCount;
            PendingSaveCount = pendingSaveCount;
            SurfaceCacheCount = surfaceCacheCount;

            Accumulate(LastWorldUpdateMs, ref _sumWorld, ref _windowWorldPeak);
            Accumulate(LastStreamingMs, ref _sumStreaming, ref _peakStreaming);
            Accumulate(LastRefreshStreamingMs, ref _sumRefreshStreaming, ref _peakRefreshStreaming);
            Accumulate(LastCollisionRangeMs, ref _sumCollisionRange, ref _peakCollisionRange);
            Accumulate(LastSaveProcessingMs, ref _sumSave, ref _peakSave);
            Accumulate(LastSaveSnapshotQueueMs, ref _sumSaveSnapshotQueue, ref _peakSaveSnapshotQueue);
            Accumulate(LastChunkProcessingMs, ref _sumChunkProcessing, ref _peakChunkProcessing);
            Accumulate(LastDirtyRebuildMs, ref _sumDirty, ref _peakDirty);
            Accumulate(LastTerrainFillMs, ref _sumTerrain, ref _peakTerrain);
            Accumulate(LastShapeClassificationMs, ref _sumShape, ref _peakShape);
            Accumulate(LastChunkGenerationMs, ref _sumChunkGenerationWork, ref _peakChunkGenerationWork);
            Accumulate(LastSnapshotRestoreMs, ref _sumSnapshotRestore, ref _peakSnapshotRestore);
            Accumulate(LastMeshBuildMs, ref _sumMeshWork, ref _peakMeshWork);
            Accumulate(LastColliderUpdateMs, ref _sumColliderUpdate, ref _peakColliderUpdate);
            Accumulate(_frameColumnCombineMs, ref _sumColumnCombine, ref _peakColumnCombine);

            _windowElapsed += unscaledDeltaTime > 0f ? unscaledDeltaTime : 0f;
            _windowFrames++;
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

            AverageWorldUpdateMs = _windowFrames > 0 ? _sumWorld / _windowFrames : 0f;
            PeakWorldUpdateMs = _windowWorldPeak;

            AverageStreamingMs = _sumStreaming / _windowFrames;
            PeakStreamingMs = _peakStreaming;
            AverageRefreshStreamingMs = _sumRefreshStreaming / _windowFrames;
            PeakRefreshStreamingMs = _peakRefreshStreaming;
            AverageCollisionRangeMs = _sumCollisionRange / _windowFrames;
            PeakCollisionRangeMs = _peakCollisionRange;

            AverageSaveProcessingMs = _sumSave / _windowFrames;
            PeakSaveProcessingMs = _peakSave;
            AverageSaveSnapshotQueueMs = _sumSaveSnapshotQueue / _windowFrames;
            PeakSaveSnapshotQueueMs = _peakSaveSnapshotQueue;
            AverageChunkProcessingMs = _sumChunkProcessing / _windowFrames;
            PeakChunkProcessingMs = _peakChunkProcessing;
            AverageDirtyRebuildMs = _sumDirty / _windowFrames;
            PeakDirtyRebuildMs = _peakDirty;
            AverageTerrainFillMs = _sumTerrain / _windowFrames;
            PeakTerrainFillMs = _peakTerrain;
            AverageShapeClassificationMs = _sumShape / _windowFrames;
            PeakShapeClassificationMs = _peakShape;
            AverageChunkGenerationWorkMs = _sumChunkGenerationWork / _windowFrames;
            PeakChunkGenerationWorkMs = _peakChunkGenerationWork;
            AverageSnapshotRestoreMs = _sumSnapshotRestore / _windowFrames;
            PeakSnapshotRestoreMs = _peakSnapshotRestore;
            AverageMeshBuildWorkMs = _sumMeshWork / _windowFrames;
            PeakMeshBuildWorkMs = _peakMeshWork;
            AverageColliderUpdateMs = _sumColliderUpdate / _windowFrames;
            PeakColliderUpdateMs = _peakColliderUpdate;
            AverageColumnCombineMs = _sumColumnCombine / _windowFrames;
            PeakColumnCombineMs = _peakColumnCombine;

            PeakChunkGenerationMs = _windowChunkGenerationPeak;
            PeakMeshBuildMs = _windowMeshBuildPeak;
            ChunkLoadsPerSecond = _windowChunkLoads / _windowElapsed;
            ChunkRebuildsPerSecond = _windowChunkRebuilds / _windowElapsed;

            _windowElapsed = 0f;
            _windowFrames = 0;
            _sumWorld = 0f;
            _sumStreaming = _peakStreaming = 0f;
            _sumRefreshStreaming = _peakRefreshStreaming = 0f;
            _sumCollisionRange = _peakCollisionRange = 0f;
            _sumSave = _peakSave = 0f;
            _sumSaveSnapshotQueue = _peakSaveSnapshotQueue = 0f;
            _sumChunkProcessing = _peakChunkProcessing = 0f;
            _sumDirty = _peakDirty = 0f;
            _sumTerrain = _peakTerrain = 0f;
            _sumShape = _peakShape = 0f;
            _sumChunkGenerationWork = _peakChunkGenerationWork = 0f;
            _sumSnapshotRestore = _peakSnapshotRestore = 0f;
            _sumMeshWork = _peakMeshWork = 0f;
            _sumColliderUpdate = _peakColliderUpdate = 0f;
            _sumColumnCombine = _peakColumnCombine = 0f;
            _windowWorldPeak = 0f;
            _windowChunkGenerationPeak = 0f;
            _windowMeshBuildPeak = 0f;
            _windowChunkLoads = 0;
            _windowChunkRebuilds = 0;
        }
    }
}
