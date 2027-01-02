using Unity.Profiling;
using UnityEngine;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    /// <summary>
    /// Screenshot-friendly runtime performance panel. F3 toggles the panel.
    /// Project timings show one-second averages and peaks to avoid misleading idle-frame zeros.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RuntimeStatsWindow : MonoBehaviour
    {
        private const float RefreshInterval = 0.20f;
        private const float PanelWidth = 790f;
        private const float PanelHeight = 503f;
        private const float LineHeight = 21f;

        private bool _visible = true;
        private float _refreshElapsed;
        private float _fpsElapsed;
        private int _fpsFrames;
        private int _fps;
        private GUIStyle _headerStyle;
        private GUIStyle _bodyStyle;
        private GUIStyle _footerStyle;
        private readonly string[] _lines = new string[20];

        private ProfilerRecorder _mainThread;
        private ProfilerRecorder _renderThread;
        private ProfilerRecorder _gpuFrameTime;
        private ProfilerRecorder _gcAllocated;
        private ProfilerRecorder _gcUsed;
        private ProfilerRecorder _systemUsed;
        private ProfilerRecorder _drawCalls;
        private ProfilerRecorder _batches;
        private ProfilerRecorder _setPassCalls;
        private ProfilerRecorder _triangles;
        private ProfilerRecorder _vertices;
        private VoxelWorldManager _worldManager;

        private void OnEnable()
        {
            _mainThread = StartRecorder(ProfilerCategory.Internal, "Main Thread");
            _renderThread = StartRecorder(ProfilerCategory.Internal, "Render Thread");
            _gpuFrameTime = StartRecorder(ProfilerCategory.Render, "GPU Frame Time");
            _gcAllocated = StartRecorder(ProfilerCategory.Memory, "GC Allocated In Frame");
            _gcUsed = StartRecorder(ProfilerCategory.Memory, "GC Used Memory");
            _systemUsed = StartRecorder(ProfilerCategory.Memory, "System Used Memory");
            _drawCalls = StartRecorder(ProfilerCategory.Render, "Draw Calls Count");
            _batches = StartRecorder(ProfilerCategory.Render, "Batches Count");
            _setPassCalls = StartRecorder(ProfilerCategory.Render, "SetPass Calls Count");
            _triangles = StartRecorder(ProfilerCategory.Render, "Triangles Count");
            _vertices = StartRecorder(ProfilerCategory.Render, "Vertices Count");
            _worldManager = FindFirstObjectByType<VoxelWorldManager>();
            RefreshLines();
        }

        private static ProfilerRecorder StartRecorder(ProfilerCategory category, string counterName)
        {
            try
            {
                return ProfilerRecorder.StartNew(category, counterName, 1);
            }
            catch
            {
                return default;
            }
        }

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0f)
            {
                _fpsFrames++;
                _fpsElapsed += Time.unscaledDeltaTime;
                if (_fpsElapsed >= 0.5f)
                {
                    _fps = Mathf.RoundToInt(_fpsFrames / _fpsElapsed);
                    _fpsFrames = 0;
                    _fpsElapsed = 0f;
                }
            }

            _refreshElapsed += Time.unscaledDeltaTime;
            if (_refreshElapsed >= RefreshInterval)
            {
                _refreshElapsed = 0f;
                RefreshLines();
            }
        }

        private void RefreshLines()
        {
            float frameMs = Time.unscaledDeltaTime * 1000f;
            _lines[0] = $"FRAME       {_fps,4} FPS | {frameMs:F2} ms | World avg/peak {VoxelWorldDiagnostics.AverageWorldUpdateMs:F2}/{VoxelWorldDiagnostics.PeakWorldUpdateMs:F2} ms";
            _lines[1] = $"THREADS     Main {FormatTime(_mainThread)} | Render {FormatTime(_renderThread)} | GPU {FormatTime(_gpuFrameTime)}";
            _lines[2] = $"MEMORY      GC/frame {FormatBytes(_gcAllocated)} | GC used {FormatBytes(_gcUsed)} | System {FormatBytes(_systemUsed)}";
            _lines[3] = $"RENDER      Draws {FormatCount(_drawCalls)} | Batches {FormatCount(_batches)} | SetPass {FormatCount(_setPassCalls)}";
            _lines[4] = $"GEOMETRY    Tris {FormatCount(_triangles)} | Verts {FormatCount(_vertices)}";
            _lines[5] = $"WORLD       Chunks {VoxelWorldDiagnostics.LoadedChunks} | Rendered {VoxelWorldDiagnostics.RenderedChunks} | Air {VoxelWorldDiagnostics.EmptyChunks} | Colliders {VoxelWorldDiagnostics.ActiveColliders} | LoadQ {VoxelWorldDiagnostics.LoadQueueCount} | Dirty {VoxelWorldDiagnostics.DirtyQueueCount}";
            _lines[6] = $"THROUGHPUT  Loads {VoxelWorldDiagnostics.ChunkLoadsPerSecond:F1}/s | Rebuilds {VoxelWorldDiagnostics.ChunkRebuildsPerSecond:F1}/s | Cache {VoxelWorldDiagnostics.SurfaceCacheCount:N0} cols";
            _lines[7] = $"STREAM avg/peak  Update {VoxelWorldDiagnostics.AverageStreamingMs:F3}/{VoxelWorldDiagnostics.PeakStreamingMs:F3} | Refresh {VoxelWorldDiagnostics.AverageRefreshStreamingMs:F3}/{VoxelWorldDiagnostics.PeakRefreshStreamingMs:F3} | Collider scan {VoxelWorldDiagnostics.AverageCollisionRangeMs:F3}/{VoxelWorldDiagnostics.PeakCollisionRangeMs:F3}";
            _lines[8] = $"WORK avg/peak    Save {VoxelWorldDiagnostics.AverageSaveProcessingMs:F3}/{VoxelWorldDiagnostics.PeakSaveProcessingMs:F3} | Chunk process {VoxelWorldDiagnostics.AverageChunkProcessingMs:F3}/{VoxelWorldDiagnostics.PeakChunkProcessingMs:F3} | Dirty {VoxelWorldDiagnostics.AverageDirtyRebuildMs:F3}/{VoxelWorldDiagnostics.PeakDirtyRebuildMs:F3}";
            _lines[9] = $"GEN avg/peak     Total {VoxelWorldDiagnostics.AverageChunkGenerationWorkMs:F3}/{VoxelWorldDiagnostics.PeakChunkGenerationWorkMs:F3} | Terrain {VoxelWorldDiagnostics.AverageTerrainFillMs:F3}/{VoxelWorldDiagnostics.PeakTerrainFillMs:F3} | Shape {VoxelWorldDiagnostics.AverageShapeClassificationMs:F3}/{VoxelWorldDiagnostics.PeakShapeClassificationMs:F3}";
            _lines[10] = $"MESH/PHYS avg/peak  Mesh {VoxelWorldDiagnostics.AverageMeshBuildWorkMs:F3}/{VoxelWorldDiagnostics.PeakMeshBuildWorkMs:F3} | Collider ops {VoxelWorldDiagnostics.AverageColliderUpdateMs:F3}/{VoxelWorldDiagnostics.PeakColliderUpdateMs:F3}";
            _lines[11] = $"ONE OP peak  Chunk gen {VoxelWorldDiagnostics.PeakChunkGenerationMs:F3} ms | Mesh build {VoxelWorldDiagnostics.PeakMeshBuildMs:F3} ms | Save snapshot {VoxelWorldDiagnostics.AverageSaveSnapshotQueueMs:F3}/{VoxelWorldDiagnostics.PeakSaveSnapshotQueueMs:F3} | Restore {VoxelWorldDiagnostics.AverageSnapshotRestoreMs:F3}/{VoxelWorldDiagnostics.PeakSnapshotRestoreMs:F3}";
            _lines[12] = $"QUEUE PACE  Load every {VoxelWorldDiagnostics.ChunkLoadIntervalMs:F0} ms | Dirty rebuild every {VoxelWorldDiagnostics.DirtyRebuildIntervalMs:F0} ms | Minimum gap {VoxelWorldDiagnostics.MinimumChunkWorkSpacingMs:F0} ms";
            _lines[13] = $"GREEDY MESH Faces {VoxelWorldDiagnostics.LastGreedySourceFaces:N0} -> quads {VoxelWorldDiagnostics.LastGreedyQuads:N0} | Saved ~{VoxelWorldDiagnostics.LastGreedyVerticesSaved:N0} verts / {VoxelWorldDiagnostics.LastGreedyTrianglesSaved:N0} tris | Solid-chunk fast path {(VoxelWorldDiagnostics.LastUsedSolidChunkFastPath ? "YES" : "no")}";
            _lines[14] = $"DRAW MODE   Terrain texture-array material {(VoxelWorldDiagnostics.SingleMaterialTerrainRendering ? "ACTIVE: 1 material / 1 submesh per chunk" : "OFF: legacy material submeshes")} | Water remains separate";
            _lines[15] = $"COLUMN BATCH  Render groups {VoxelWorldDiagnostics.RenderColumnGroups:N0} | vertical chunks consolidated by X/Z | Combine avg/peak {VoxelWorldDiagnostics.AverageColumnCombineMs:F3}/{VoxelWorldDiagnostics.PeakColumnCombineMs:F3} ms";
            _lines[16] = $"BINARY/BURST  {(ChunkMesher.LastBurstJobUsed ? "JOB COMPLETED" : "SCALAR FALLBACK")} | Burst setting {(ChunkMesher.LastBurstCompilerEnabled ? "ON" : "OFF")} | Rows {ChunkMesher.LastBurstTaskCount:N0} | Job span {ChunkMesher.LastBurstJobMilliseconds:F3} ms | Visible cells {ChunkMesher.LastBinaryVisibleFaces:N0}";
            _lines[17] = _worldManager != null
                ? $"LOD TREE  {_worldManager.FullDetailRadiusChunks * 2 + 1}x{_worldManager.FullDetailRadiusChunks * 2 + 1} full | L1 +10 L2 +10 L3 +20 L4 +20 L5 +30 L6 edge | Regions {_worldManager.DistantTileCount:N0} Holds {_worldManager.PendingDistantTileHandoffCount:N0} NearQ {_worldManager.PriorityDistantTileQueueCount:N0} FarQ {_worldManager.DistantTileQueueCount - _worldManager.PriorityDistantTileQueueCount:N0} | Active {(_worldManager.IsDistantTileBuildActive ? _worldManager.DistantTileBuildProgress.ToString("P0") : "no")} | Work {_worldManager.LastDistantTileBuildMilliseconds:F2}ms"
                : "LOD TREE  World manager not available";
            _lines[18] = _worldManager != null
                ? $"HANDOFF  3x3 {(_worldManager.IsPriorityNeighborhoodReady ? "READY" : "loading")} | Q {_worldManager.PriorityChunkQueueCount:N0} | LOD {_worldManager.DirtyDistantTileCount:N0} | Hold {_worldManager.DeferredChunkUnloadCount:N0}"
                : "PRIORITY    World manager not available";
            _lines[19] = $"WATER LEDGER  Accounts {VoxelWorldDiagnostics.WaterLedgerAccounts:N0} | Reservoirs {VoxelWorldDiagnostics.WaterReservoirAccounts:N0} | Pending {VoxelWorldDiagnostics.WaterPendingOverflowAccounts:N0} | Stored {VoxelWorldDiagnostics.WaterStoredUnits / (double)VoxelWaterLedger.UnitsPerVoxel:F3} vox | Audit {VoxelWorldDiagnostics.WaterConservationErrorUnits} units | Topology regions {VoxelWorldDiagnostics.WaterTopologyRegions:N0}";
        }

        private static string FormatTime(ProfilerRecorder recorder)
        {
            return recorder.Valid
                ? (recorder.LastValue / 1000000f).ToString("F2") + " ms"
                : "n/a";
        }

        private static string FormatBytes(ProfilerRecorder recorder)
        {
            if (!recorder.Valid || recorder.LastValue < 0)
                return "n/a";

            double bytes = recorder.LastValue;
            if (bytes >= 1024d * 1024d * 1024d)
                return (bytes / (1024d * 1024d * 1024d)).ToString("F2") + " GB";
            if (bytes >= 1024d * 1024d)
                return (bytes / (1024d * 1024d)).ToString("F1") + " MB";
            return (bytes / 1024d).ToString("F1") + " KB";
        }

        private static string FormatCount(ProfilerRecorder recorder)
        {
            return recorder.Valid && recorder.LastValue >= 0
                ? recorder.LastValue.ToString("N0")
                : "n/a";
        }

        private void OnGUI()
        {
            Event current = Event.current;
            if (current.type == EventType.KeyDown && current.keyCode == KeyCode.F3)
            {
                _visible = !_visible;
                current.Use();
            }

            if (!_visible)
                return;

            EnsureStyles();

            Rect panel = new Rect(12f, 12f, PanelWidth, PanelHeight);
            Color previous = GUI.color;
            GUI.color = new Color(0.025f, 0.035f, 0.045f, 0.90f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(panel.x + 12f, panel.y + 8f, PanelWidth - 24f, 24f),
                "PROJECT RECLAIM  /  RUNTIME DIAGNOSTICS     [F3] hide", _headerStyle);

            for (int i = 0; i < _lines.Length; i++)
            {
                GUI.Label(
                    new Rect(panel.x + 12f, panel.y + 36f + i * LineHeight,
                        PanelWidth - 24f, LineHeight),
                    _lines[i], _bodyStyle);
            }

            GUI.Label(
                new Rect(panel.x + 12f, panel.y + PanelHeight - 23f,
                    PanelWidth - 24f, 18f),
                "Capture after 5 seconds of stationary play, then after 10-15 seconds of continuous movement.",
                _footerStyle);
            GUI.color = previous;
        }

        private void EnsureStyles()
        {
            if (_headerStyle != null)
                return;

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            _headerStyle.normal.textColor = new Color(0.72f, 0.88f, 1f);

            _bodyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            _bodyStyle.normal.textColor = Color.white;

            _footerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Italic,
                alignment = TextAnchor.MiddleLeft
            };
            _footerStyle.normal.textColor = new Color(0.72f, 0.78f, 0.84f);
        }

        private void OnDisable()
        {
            DisposeRecorder(ref _mainThread);
            DisposeRecorder(ref _renderThread);
            DisposeRecorder(ref _gpuFrameTime);
            DisposeRecorder(ref _gcAllocated);
            DisposeRecorder(ref _gcUsed);
            DisposeRecorder(ref _systemUsed);
            DisposeRecorder(ref _drawCalls);
            DisposeRecorder(ref _batches);
            DisposeRecorder(ref _setPassCalls);
            DisposeRecorder(ref _triangles);
            DisposeRecorder(ref _vertices);
        }

        private static void DisposeRecorder(ref ProfilerRecorder recorder)
        {
            if (recorder.Valid)
                recorder.Dispose();
            recorder = default;
        }
    }
}
