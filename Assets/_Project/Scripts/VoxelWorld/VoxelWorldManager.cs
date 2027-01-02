using System;
using System.Collections.Generic;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Streams a fixed vertical band of voxel chunks around a moving target. Terrain is
    /// deterministic from the world seed; edited chunk snapshots are restored from disk.
    /// </summary>
    public sealed class VoxelWorldManager : MonoBehaviour
    {
        public const string ActiveWorldSeedPreferenceKey = "ProjectReclaim.ActiveWorldSeed";
        [Header("World identity")]
        [SerializeField] private int worldSeed = 1798;
        [SerializeField] private int initialSpawnX = 32;
        [SerializeField] private int initialSpawnZ = 32;

        [Header("Vertical world range")]
        [SerializeField] private int lowestChunkY = -3;
        [SerializeField] private int highestChunkY = 2;

        [Header("Chunk and distance configuration (16 voxels per chunk)")]
        private int renderRadiusChunks = 128;
        private int unloadRadius = 5;
        [SerializeField, Min(1)] private int initialLoadRadius = 1;
        [SerializeField, Min(1)] private int collisionRadiusChunks = 2;

        [Header("Streaming budgets (overridden by the Resources settings asset)")]
        private int maxChunkWorkOperationsPerFrame = 4;
        private int distantTileWorkItemsPerFrame = 768;
        private float distantTileWorkBudgetMilliseconds = 1.25f;
        private int maxColumnRenderRebuildsPerFrame = 2;
        private float chunkWorkBudgetMilliseconds = 3f;
        private float chunkLoadIntervalSeconds = 0.001f;
        private float dirtyRebuildIntervalSeconds = 0.002f;
        private float minimumChunkWorkSpacingSeconds = 0.001f;
        private int priorityChunkWorkOperationsPerFrame = 8;
        private float priorityChunkWorkBudgetMilliseconds = 6f;

        private const int DistantRootTileSizeChunks = 512;
        private const int DistantMinimumTileSizeChunks = 16;

        [Header("Terrain regions")]
        [SerializeField, Min(500f)] private float flatRegionScale = 550f;
        [SerializeField, Min(300f)] private float rollingBiomeScale = 337.5f;
        [SerializeField, Range(0f, 12f)] private float rollingHillAmplitude = 5.5f;
        [SerializeField, Range(0f, 2f)] private float layerWarpAmplitude = 1.15f;
        [SerializeField, Range(0f, 5f)] private float layerDetailAmplitude = 4.2f;
        [SerializeField, Range(0f, 24f)] private float cliffOverhangDepth = 13f;
        [SerializeField, Range(0f, 0.5f)] private float thermalErosionStrength = 0.18f;
        [SerializeField, Range(0f, 5f)] private float thermalErosionTalus = 1.35f;

        [Header("Saving")]
        [SerializeField, Min(1f)] private float autosaveIntervalSeconds = 25f;
        [SerializeField, Min(1)] private int maxChunkSavesPerFrame = 1;

        [Header("Starter water (new terrain only)")]
        [SerializeField] private bool seedStarterWaterNearSpawn = true;
        [SerializeField, Min(1)] private int starterWaterRadius = 2;
        [SerializeField, Min(0)] private int starterWaterOffsetX = 8;
        [SerializeField] private int starterWaterOffsetZ;

        [Header("Water topology")]
        [SerializeField, Min(1)] private int maxWaterMeshRebuildsPerFrame = 2;
        [SerializeField] private bool drawWaterTopologyGizmos;
        private readonly VoxelWaterTopology _waterTopology = new VoxelWaterTopology();
        private readonly VoxelWaterLedger _waterLedger = new VoxelWaterLedger();
        private bool _waterTopologyDirty = true;
        private bool _waterLedgerDirty;

        private readonly Dictionary<Vector3Int, ChunkData> _chunks =
            new Dictionary<Vector3Int, ChunkData>();
        private readonly Dictionary<Vector3Int, ChunkRenderData> _renderData =
            new Dictionary<Vector3Int, ChunkRenderData>();
        private readonly Dictionary<Vector2Int, List<Vector3Int>> _columnChunks =
            new Dictionary<Vector2Int, List<Vector3Int>>();
        private readonly Dictionary<Vector2Int, ColumnRenderData> _columnRenderData =
            new Dictionary<Vector2Int, ColumnRenderData>();
        private readonly Dictionary<int, CombineInstance[]> _columnCombineScratch =
            new Dictionary<int, CombineInstance[]>();
        // Variable-sized quadtree leaves. Key = origin chunk X, span in chunks, origin chunk Z.
        private readonly Dictionary<Vector3Int, DistantTileRenderData> _distantTerrainTiles =
            new Dictionary<Vector3Int, DistantTileRenderData>();
        private readonly HashSet<Vector3Int> _desiredDistantTiles = new HashSet<Vector3Int>();
        // Player-adjacent boundary rebuilds run ahead of background LOD generation.
        private readonly Queue<Vector3Int> _priorityDistantTileQueue = new Queue<Vector3Int>();
        private readonly Queue<Vector3Int> _distantTileQueue = new Queue<Vector3Int>();
        private readonly List<Vector3Int> _priorityMissingDistantTilesScratch =
            new List<Vector3Int>(32);
        private readonly List<Vector3Int> _missingDistantTilesScratch = new List<Vector3Int>(128);
        private Vector2Int _lastDistantAssignmentCenter;
        private bool _hasLastDistantAssignmentCenter;
        private Vector2Int _previousDistantAssignmentCenter;
        private bool _distantAssignmentCenterChanged;
        private DistantTerrainMesher.BuildJob _activeDistantTileBuild;
        private Vector3Int _activeDistantTileKey;
        private Vector2Int _activeDistantTileBuildCenter;
        private bool _activeDistantTileBuildIsPriority;
        private readonly List<Vector3Int> _distantTilesToRemoveScratch = new List<Vector3Int>(128);
        private readonly HashSet<Vector3Int> _distantTilesToRetireSetScratch = new HashSet<Vector3Int>();
        // Distant LOD visibility uses 16-chunk microcells to resolve tile overlap locally
        // instead of comparing every old tile against every desired tile.
        private readonly Dictionary<Vector2Int, Vector3Int> _desiredDistantTileByMicroCell =
            new Dictionary<Vector2Int, Vector3Int>(512);
        private readonly Dictionary<Vector2Int, int> _pendingFallbackCountByMicroCell =
            new Dictionary<Vector2Int, int>(512);
        private readonly HashSet<Vector3Int> _checkedDesiredDistantTilesScratch =
            new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _deferredChunkUnloads = new HashSet<Vector3Int>();
        private readonly List<Vector3Int> _deferredChunkUnloadsScratch = new List<Vector3Int>(128);
        private readonly HashSet<Vector3Int> _dirtyDistantTiles = new HashSet<Vector3Int>();
        private readonly List<DistantTerrainMesher.SurfaceOverride> _distantSurfaceOverridesScratch =
            new List<DistantTerrainMesher.SurfaceOverride>(64);
        private readonly Dictionary<Vector2Int, DistantSurfaceOverrideData> _distantSurfaceOverrides =
            new Dictionary<Vector2Int, DistantSurfaceOverrideData>();
        private readonly HashSet<Vector2Int> _dirtyColumns = new HashSet<Vector2Int>();
        private readonly List<Vector3Int> _renderCoordinatesScratch = new List<Vector3Int>(1024);
        private readonly List<Vector2Int> _columnCoordinatesScratch = new List<Vector2Int>(256);
        private readonly HashSet<Vector3Int> _dirtyChunks = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _dirtyWaterChunks = new HashSet<Vector3Int>();
        // Maintained separately so the per-frame 3x3 priority check never scans
        // unrelated dirty chunks spread across the wider loaded area.
        private readonly HashSet<Vector3Int> _priorityDirtyChunks = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _modifiedChunks = new HashSet<Vector3Int>();
        // Saved chunks are excluded from the temporary procedural hammer-pattern marker.
        private readonly HashSet<Vector3Int> _chunksWithSavedData = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _desiredChunks = new HashSet<Vector3Int>();
        // The player's 3x3 horizontal neighborhood is isolated from the background
        // queue so distant streaming and unrelated rebuilds cannot get ahead of it.
        // Background streaming queue; player-neighborhood loads use the priority queue below.
        private readonly Queue<Vector3Int> _loadQueue = new Queue<Vector3Int>();
        private readonly Queue<Vector3Int> _priorityLoadQueue = new Queue<Vector3Int>();
        private readonly HashSet<Vector3Int> _knownEmptyChunkCoordinates =
            new HashSet<Vector3Int>();
        private readonly List<Vector3Int> _knownEmptyChunksToPruneScratch =
            new List<Vector3Int>(128);
        private readonly Dictionary<Vector3Int, byte[]> _pendingSaves =
            new Dictionary<Vector3Int, byte[]>();
        private readonly Dictionary<Vector2Int, ColumnProfile> _surfaceHeightCache =
            new Dictionary<Vector2Int, ColumnProfile>(512);
        private Vector2Int _surfaceCachePruneCenter;
        private bool _hasSurfaceCachePruneCenter;
        private readonly List<Vector2Int> _staleSurfaceColumns =
            new List<Vector2Int>(128);
        private readonly List<Vector3Int> _missingChunksScratch =
            new List<Vector3Int>(1024);
        private readonly List<Vector3Int> _chunksToUnloadScratch =
            new List<Vector3Int>(128);
        private readonly ColumnProfile[] _columnSurfaceScratch =
            new ColumnProfile[
                VoxelConstants.ChunkSize * VoxelConstants.ChunkSize];
        // Per-voxel hammer classification and triangle-face rollback scratch.
        private readonly byte[] _hammerBaseStateScratch =
            new byte[VoxelConstants.ChunkVolume];
        private readonly byte[] _hammerExposureRollbackScratch =
            new byte[VoxelConstants.ChunkVolume];
        private readonly Dictionary<Vector3Int, VoxelType> _shapeSampleCacheScratch =
            new Dictionary<Vector3Int, VoxelType>(512);
        // Reused neighbor-state cache. byte.MaxValue means the adjacent world cell
        // is Air/unknown for this exposure pass; valid hammer states are below 189.
        private readonly Dictionary<Vector3Int, byte> _hammerExposureNeighborStateCacheScratch =
            new Dictionary<Vector3Int, byte>(512);
        // Reference-rule directions: North=-Z, East=+X, South=+Z, West=-X.
        private static readonly Vector3Int[] HammerExposureDirections =
        {
            new Vector3Int(0, 0, -1), new Vector3Int(1, 0, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(-1, 0, 0),
            Vector3Int.up, Vector3Int.down
        };
        private readonly HashSet<Vector3Int> _hammerEditBaseTargetsScratch =
            new HashSet<Vector3Int>(16);
        private readonly HashSet<Vector3Int> _hammerEditTargetsScratch =
            new HashSet<Vector3Int>(128);
        private readonly HashSet<Vector3Int> _hammerEditQueryScratch =
            new HashSet<Vector3Int>(256);
        private readonly List<Vector3Int> _hammerEditOrderedTargetsScratch =
            new List<Vector3Int>(128);
        private readonly Dictionary<Vector3Int, VoxelType> _hammerEditVoxelScratch =
            new Dictionary<Vector3Int, VoxelType>(256);
        private readonly Dictionary<Vector3Int, VoxelHammerState> _hammerEditBaseStateScratch =
            new Dictionary<Vector3Int, VoxelHammerState>(256);
        private readonly Dictionary<Vector3Int, VoxelHammerState> _hammerEditCandidateStateScratch =
            new Dictionary<Vector3Int, VoxelHammerState>(128);
        private readonly Dictionary<Vector3Int, VoxelHammerState> _hammerEditFinalStateScratch =
            new Dictionary<Vector3Int, VoxelHammerState>(128);
        private Comparison<Vector3Int> _chunkLoadComparison;

        private PerlinTerrainGenerator _terrain;
        private ChunkSaveStore _saveStore;
        private VoxelWorldRenderSettings _worldRenderSettings;
        private Material[] _materials;
        private Material _terrainTextureArrayMaterial;
        private Material[] _terrainTextureArrayMaterials;
        private Texture2D[] _textures;
        private Texture2D[] _normalTextures;
        private Texture2DArray _terrainAlbedoArray;
        private Texture2DArray _terrainNormalArray;
        private Transform _streamingTarget;
        private Vector3Int _streamCenter;
        private int _activeChunkColliderCount;
        private float _nextChunkLoadTime;
        private float _nextDirtyRebuildTime;
        private float _nextChunkWorkTime;
        private bool _preferDirtyRebuild;
        private float _autosaveTimer;
        private bool _initialized;
        private bool _factoryLayerViewActive;
        private int _factoryLayerViewY;
        private bool _suspendColumnRebuilds;
        private bool _distantTileVisibilityDirty;
        private int _pendingDistantTileHandoffs;

        private sealed class DistantTileRenderData
        {
            public GameObject Root;
            public MeshFilter MeshFilter;
            public MeshRenderer MeshRenderer;
            public int LodLevel;
            public Vector2Int BuildCenter;
            public bool BuildReady;
            public bool FallbackVisible;
        }

        private readonly struct DistantSurfaceOverrideData
        {
            public readonly int BaseSurfaceY;
            public readonly int SurfaceY;
            public readonly VoxelType Type;

            public DistantSurfaceOverrideData(int baseSurfaceY, int surfaceY, VoxelType type)
            {
                BaseSurfaceY = baseSurfaceY;
                SurfaceY = surfaceY;
                Type = type;
            }
        }

        public bool IsReady { get; private set; }
        public int WorldSeed => worldSeed;
        public event Action<ChunkData> ChunkLoaded;
        public event Action<ChunkData> ChunkUnloading;
        public event Action<Vector3Int, VoxelType, VoxelType> VoxelChanged;
        public int LoadedChunkCount => _chunks.Count;
        public int PendingSaveCount => _pendingSaves.Count;
        public int DistantTileCount => _distantTerrainTiles.Count;
        public int PriorityChunkQueueCount => _priorityLoadQueue.Count;
        public bool IsPriorityNeighborhoodReady { get; private set; }
        public int FullDetailRadiusChunks => unloadRadius;
        public int NearVoxelDataRadiusChunks => unloadRadius;
        public int RenderRadiusChunks => renderRadiusChunks;
        public int DistantTileQueueCount =>
            _priorityDistantTileQueue.Count + _distantTileQueue.Count;
        public int DeferredChunkUnloadCount => _deferredChunkUnloads.Count;
        public int DirtyDistantTileCount => _dirtyDistantTiles.Count;
        public VoxelWaterTopology WaterTopology => _waterTopology;
        public VoxelWaterLedger WaterLedger => _waterLedger;
        public int PendingDistantTileHandoffCount => _pendingDistantTileHandoffs;
        public int PriorityDistantTileQueueCount => _priorityDistantTileQueue.Count;
        public bool IsDistantTileBuildActive => _activeDistantTileBuild != null;
        public float DistantTileBuildProgress =>
            _activeDistantTileBuild != null ? _activeDistantTileBuild.Progress : 0f;
        public float LastDistantTileBuildMilliseconds { get; private set; }
        public float RecommendedFarClipDistance =>
            Mathf.Max(500f, (renderRadiusChunks + 8) * VoxelConstants.ChunkSize * 1.41421356f);
        public string SaveDirectory => _saveStore != null ? _saveStore.WorldDirectory : string.Empty;

        private enum ChunkWorkKind : byte
        {
            None,
            Load,
            DirtyRebuild
        }

        private sealed class ChunkRenderData
        {
            public GameObject Root;
            public MeshFilter MeshFilter;
            public MeshRenderer MeshRenderer;
            public MeshCollider MeshCollider;
            public int LodLevel = -1;
            public GameObject WaterRoot;
            public MeshFilter WaterMeshFilter;
            public MeshRenderer WaterMeshRenderer;
        }

        /// <summary>
        /// One render group per horizontal chunk column. Vertical chunk meshes are
        /// combined here, while their source MeshColliders and water renderers stay local.
        /// </summary>
        private sealed class ColumnRenderData
        {
            public GameObject Root;
            public MeshFilter MeshFilter;
            public MeshRenderer MeshRenderer;
        }

        private void Start()
        {
            InitializeWorld();
        }

        /// <summary>
        /// Initializes and builds the player's 3x3 neighborhood before allowing the
        /// bootstrap to create the player. The wider near radius and distant field stream afterward.
        /// </summary>
        public void InitializeWorld()
        {
            if (_initialized)
                return;

            // The editor New World tool writes the active seed before re-entering Play Mode.
            // Keep the serialized seed as the default for projects without an override.
            worldSeed = PlayerPrefs.GetInt(ActiveWorldSeedPreferenceKey, worldSeed);
            _initialized = true;
            if (highestChunkY < lowestChunkY)
                highestChunkY = lowestChunkY;

            _worldRenderSettings = Resources.Load<VoxelWorldRenderSettings>(
                "ProjectReclaimWorldSettings");
            if (_worldRenderSettings != null)
            {
                unloadRadius = _worldRenderSettings.nearVoxelDataRadiusChunks;
                renderRadiusChunks = _worldRenderSettings.renderRadiusChunks;
                maxChunkWorkOperationsPerFrame = _worldRenderSettings.maxChunkWorkOperationsPerFrame;
                chunkWorkBudgetMilliseconds = _worldRenderSettings.chunkWorkBudgetMilliseconds;
                distantTileWorkItemsPerFrame = _worldRenderSettings.distantTileWorkItemsPerFrame;
                distantTileWorkBudgetMilliseconds = _worldRenderSettings.distantTileWorkBudgetMilliseconds;
                maxColumnRenderRebuildsPerFrame = _worldRenderSettings.maxColumnRenderRebuildsPerFrame;
                priorityChunkWorkOperationsPerFrame =
                    _worldRenderSettings.priorityChunkWorkOperationsPerFrame;
                priorityChunkWorkBudgetMilliseconds =
                    _worldRenderSettings.priorityChunkWorkBudgetMilliseconds;
                chunkLoadIntervalSeconds = _worldRenderSettings.chunkLoadIntervalSeconds;
                dirtyRebuildIntervalSeconds = _worldRenderSettings.dirtyRebuildIntervalSeconds;
                minimumChunkWorkSpacingSeconds = _worldRenderSettings.minimumChunkWorkSpacingSeconds;
            }

            unloadRadius = Mathf.Clamp(unloadRadius, 2, 512);
            renderRadiusChunks = Mathf.Max(unloadRadius + 1, renderRadiusChunks);
            initialLoadRadius = Mathf.Clamp(initialLoadRadius, 1, unloadRadius);
            collisionRadiusChunks = Mathf.Max(1, collisionRadiusChunks);
            maxChunkWorkOperationsPerFrame = Mathf.Clamp(maxChunkWorkOperationsPerFrame, 1, 8);
            distantTileWorkItemsPerFrame = Mathf.Clamp(distantTileWorkItemsPerFrame, 32, 4096);
            distantTileWorkBudgetMilliseconds = Mathf.Clamp(distantTileWorkBudgetMilliseconds, 0.25f, 4f);
            maxColumnRenderRebuildsPerFrame = Mathf.Clamp(maxColumnRenderRebuildsPerFrame, 1, 8);
            priorityChunkWorkOperationsPerFrame =
                Mathf.Clamp(priorityChunkWorkOperationsPerFrame, 1, 16);
            priorityChunkWorkBudgetMilliseconds =
                Mathf.Max(1f, priorityChunkWorkBudgetMilliseconds);
            chunkWorkBudgetMilliseconds = Mathf.Max(0.5f, chunkWorkBudgetMilliseconds);
            chunkLoadIntervalSeconds = Mathf.Max(0.001f, chunkLoadIntervalSeconds);
            dirtyRebuildIntervalSeconds = Mathf.Max(0.001f, dirtyRebuildIntervalSeconds);
            minimumChunkWorkSpacingSeconds = Mathf.Max(0.001f, minimumChunkWorkSpacingSeconds);
            _nextChunkLoadTime = Time.unscaledTime;
            _nextDirtyRebuildTime = Time.unscaledTime;
            _nextChunkWorkTime = Time.unscaledTime;
            _preferDirtyRebuild = false;
            maxChunkSavesPerFrame = Mathf.Max(1, maxChunkSavesPerFrame);
            maxWaterMeshRebuildsPerFrame = Mathf.Clamp(maxWaterMeshRebuildsPerFrame, 1, 8);
            VoxelWorldDiagnostics.ConfigureWorkPacing(
                chunkLoadIntervalSeconds,
                dirtyRebuildIntervalSeconds,
                minimumChunkWorkSpacingSeconds);

            _terrain = new PerlinTerrainGenerator(
                worldSeed, baseHeight: PerlinTerrainGenerator.SeaLevel,
                    spawnX: initialSpawnX, spawnZ: initialSpawnZ,
                    flatRegionScale: flatRegionScale,
                    rollingBiomeScale: rollingBiomeScale,
                    rollingHillAmplitude: rollingHillAmplitude,
                    layerWarpAmplitude: layerWarpAmplitude,
                    layerDetailAmplitude: layerDetailAmplitude,
                    cliffOverhangDepth: cliffOverhangDepth,
                    thermalErosionStrength: thermalErosionStrength,
                    thermalErosionTalus: thermalErosionTalus);
            _saveStore = new ChunkSaveStore(worldSeed);
            if (_saveStore.TryLoadWaterLedger(out byte[] ledgerData) &&
                !_waterLedger.TryDeserialize(ledgerData))
            {
                Debug.LogError(
                    "Project Reclaim: water ledger was invalid; legacy chunk water will be migrated where available.",
                    this);
            }
            VoxelFluidGeometry.WarmUp();
            _waterTopologyDirty = true;
            BuildMaterials();
            _autosaveTimer = autosaveIntervalSeconds;

            Vector3Int spawnChunk = WorldToChunkCoordinate(
                new Vector3Int(initialSpawnX, 0, initialSpawnZ));
            RefreshStreaming(spawnChunk, initialLoadRadius);

            Debug.Log(
                $"Project Reclaim: streaming world seed {worldSeed}. Chunk saves: {SaveDirectory}",
                this);
        }

        private void Update()
        {
            if (!_initialized)
                return;

            VoxelWorldDiagnostics.BeginFrame();

            long phaseTimer = VoxelWorldDiagnostics.StartTimer();
            UpdateStreamingCenter();
            VoxelWorldDiagnostics.RecordStreamingMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(phaseTimer));

            phaseTimer = VoxelWorldDiagnostics.StartTimer();
            ProcessPendingSaves(maxChunkSavesPerFrame);
            VoxelWorldDiagnostics.RecordSaveProcessingMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(phaseTimer));

            phaseTimer = VoxelWorldDiagnostics.StartTimer();
            ProcessChunkWork(out bool processedChunkLoads, out bool processedDirtyRebuilds);
            float chunkWorkMs = VoxelWorldDiagnostics.ElapsedMilliseconds(phaseTimer);
            if (processedChunkLoads)
                VoxelWorldDiagnostics.RecordChunkProcessingMs(chunkWorkMs);
            if (processedDirtyRebuilds)
                VoxelWorldDiagnostics.RecordDirtyRebuildMs(chunkWorkMs);

            ProcessWaterWork();
            PersistWaterLedgerIfDirty();
            ProcessDirtyColumnRenderRebuilds(maxColumnRenderRebuildsPerFrame);
            ProcessDistantTileQueue();
            if (_distantTileVisibilityDirty)
            {
                _distantTileVisibilityDirty = false;
                RefreshDistantTileVisibility();
            }
            ProcessDeferredChunkUnloads(4);

            IsPriorityNeighborhoodReady = IsPriorityNeighborhoodLoaded(_streamCenter);
            if (!IsReady && IsPriorityNeighborhoodReady)
                IsReady = true;

            _autosaveTimer -= Time.deltaTime;
            if (_autosaveTimer <= 0f)
            {
                phaseTimer = VoxelWorldDiagnostics.StartTimer();
                QueueModifiedChunksForSave();
                VoxelWorldDiagnostics.RecordSaveSnapshotQueueMs(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(phaseTimer));
                _autosaveTimer = Mathf.Max(1f, autosaveIntervalSeconds);
            }

            VoxelWorldDiagnostics.EndFrame(
                Time.unscaledDeltaTime,
                _chunks.Count,
                _renderData.Count,
                _columnRenderData.Count,
                _activeChunkColliderCount,
                _priorityLoadQueue.Count + _loadQueue.Count,
                _dirtyChunks.Count,
                _pendingSaves.Count,
                _surfaceHeightCache.Count);
        }

        /// <summary>Attach the player after the first spawn chunk has loaded.</summary>
        public void SetStreamingTarget(Transform target)
        {
            _streamingTarget = target;
            if (_initialized && target != null)
            {
                Vector3Int targetChunk = WorldToChunkCoordinate(
                    Vector3Int.FloorToInt(target.position));
                RefreshStreaming(targetChunk, unloadRadius);
            }
        }

        public Vector3 GetPlayerSpawnPosition()
        {
            if (_terrain == null)
                _terrain = new PerlinTerrainGenerator(
                    worldSeed, baseHeight: PerlinTerrainGenerator.SeaLevel,
                    spawnX: initialSpawnX, spawnZ: initialSpawnZ,
                    flatRegionScale: flatRegionScale,
                    rollingBiomeScale: rollingBiomeScale,
                    rollingHillAmplitude: rollingHillAmplitude,
                    layerWarpAmplitude: layerWarpAmplitude,
                    layerDetailAmplitude: layerDetailAmplitude,
                    cliffOverhangDepth: cliffOverhangDepth,
                    thermalErosionStrength: thermalErosionStrength,
                    thermalErosionTalus: thermalErosionTalus);

            int surface = _terrain.GetSurfaceHeight(initialSpawnX, initialSpawnZ);

            // Modified legacy chunks store full voxel snapshots. When the spawn column is
            // already loaded, stand on its actual highest solid voxel instead of assuming
            // the regenerated biome height, so existing worlds do not spawn the player
            // above their preserved terrain.
            Vector3Int spawnColumn = new Vector3Int(initialSpawnX, 0, initialSpawnZ);
            if (IsChunkLoadedAt(spawnColumn))
            {
                int highestY = highestChunkY * VoxelConstants.ChunkSize +
                               VoxelConstants.ChunkSize - 1;
                int lowestY = lowestChunkY * VoxelConstants.ChunkSize;
                for (int y = highestY; y >= lowestY; y--)
                {
                    VoxelType voxel = GetVoxel(new Vector3Int(initialSpawnX, y, initialSpawnZ));
                    if (!VoxelConstants.IsSolid(voxel))
                        continue;

                    surface = y;
                    break;
                }
            }

            return new Vector3(initialSpawnX + 0.5f, surface + 1.08f, initialSpawnZ + 0.5f);
        }

        public void SetFactoryLayerView(bool active, int supportWorldY)
        {
            if (_factoryLayerViewActive == active &&
                (!active || _factoryLayerViewY == supportWorldY))
                return;

            _factoryLayerViewActive = active;
            _factoryLayerViewY = supportWorldY;

            // Rebuild source meshes first, then each affected X/Z column once.
            _renderCoordinatesScratch.Clear();
            foreach (Vector3Int coordinate in _renderData.Keys)
                _renderCoordinatesScratch.Add(coordinate);

            _suspendColumnRebuilds = true;
            for (int i = 0; i < _renderCoordinatesScratch.Count; i++)
                RebuildChunk(_renderCoordinatesScratch[i]);
            _suspendColumnRebuilds = false;
            RebuildAllColumnRenderData();
            RefreshDistantTileVisibility();
        }

        public bool IsChunkLoadedAt(Vector3Int worldPosition) =>
            _chunks.ContainsKey(WorldToChunkCoordinate(worldPosition));

        public VoxelType GetVoxel(Vector3Int worldPosition)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return VoxelType.Air;
            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            VoxelType solid = chunk.GetSolidVoxelType(local.x, local.y, local.z);
            return solid == VoxelType.Air && GetWaterAmount(worldPosition) > 0
                ? VoxelType.Water : solid;
        }

        public VoxelHammerState GetHammerState(Vector3Int worldPosition)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return VoxelHammerState.FullBlock;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            return chunk.GetHammerState(local.x, local.y, local.z);
        }

        public byte GetWaterAmount(Vector3Int worldPosition)
        {
            if (_waterLedger.TryGetWaterAmount(worldPosition, out byte amount))
                return amount;
            return GetLegacyWaterAmount(worldPosition);
        }

        private byte GetLegacyWaterAmount(Vector3Int worldPosition)
        {
            Vector3Int coordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(coordinate, out ChunkData chunk)) return 0;
            Vector3Int local = WorldToLocalCoordinate(worldPosition, coordinate);
            return chunk.GetWaterAmount(local.x, local.y, local.z);
        }

        private bool IsWaterTopologySeed(Vector3Int position)
        {
            return _waterLedger.HasWaterAtPosition(position) ||
                   _waterLedger.HasPendingAdjacentTo(position) ||
                   GetLegacyWaterAmount(position) > 0;
        }


        /// <summary>
        /// Grid traversal raycast (Amanatides-Woo). It tests logical voxel cells directly,
        /// so mining and placement do not depend on MeshCollider cooking or face-hit rounding.
        /// </summary>
        public bool RaycastVoxels(
            Ray ray,
            float maxDistance,
            out Vector3Int hitVoxel,
            out Vector3Int previousEmptyVoxel,
            out Vector3Int hitNormal,
            out float hitDistance)
        {
            hitVoxel = default;
            previousEmptyVoxel = default;
            hitNormal = Vector3Int.zero;
            hitDistance = 0f;

            if (maxDistance <= 0f)
                return false;

            Vector3 direction = ray.direction.normalized;
            if (direction.sqrMagnitude < 0.99f)
                return false;

            Vector3Int cell = Vector3Int.FloorToInt(ray.origin);
            previousEmptyVoxel = cell;

            if (VoxelConstants.IsSolid(GetVoxel(cell)))
            {
                hitVoxel = cell;
                return true;
            }

            int stepX = direction.x > 0f ? 1 : (direction.x < 0f ? -1 : 0);
            int stepY = direction.y > 0f ? 1 : (direction.y < 0f ? -1 : 0);
            int stepZ = direction.z > 0f ? 1 : (direction.z < 0f ? -1 : 0);

            float infinity = float.PositiveInfinity;
            float deltaX = stepX == 0 ? infinity : Mathf.Abs(1f / direction.x);
            float deltaY = stepY == 0 ? infinity : Mathf.Abs(1f / direction.y);
            float deltaZ = stepZ == 0 ? infinity : Mathf.Abs(1f / direction.z);

            float maxX = stepX > 0
                ? (cell.x + 1f - ray.origin.x) / direction.x
                : (stepX < 0 ? (cell.x - ray.origin.x) / direction.x : infinity);
            float maxY = stepY > 0
                ? (cell.y + 1f - ray.origin.y) / direction.y
                : (stepY < 0 ? (cell.y - ray.origin.y) / direction.y : infinity);
            float maxZ = stepZ > 0
                ? (cell.z + 1f - ray.origin.z) / direction.z
                : (stepZ < 0 ? (cell.z - ray.origin.z) / direction.z : infinity);

            int maxSteps = Mathf.CeilToInt(maxDistance * 3f) + 4;
            for (int step = 0; step < maxSteps; step++)
            {
                previousEmptyVoxel = cell;

                if (maxX <= maxY && maxX <= maxZ)
                {
                    hitDistance = maxX;
                    if (hitDistance > maxDistance)
                        return false;

                    cell.x += stepX;
                    maxX += deltaX;
                    hitNormal = new Vector3Int(-stepX, 0, 0);
                }
                else if (maxY <= maxZ)
                {
                    hitDistance = maxY;
                    if (hitDistance > maxDistance)
                        return false;

                    cell.y += stepY;
                    maxY += deltaY;
                    hitNormal = new Vector3Int(0, -stepY, 0);
                }
                else
                {
                    hitDistance = maxZ;
                    if (hitDistance > maxDistance)
                        return false;

                    cell.z += stepZ;
                    maxZ += deltaZ;
                    hitNormal = new Vector3Int(0, 0, -stepZ);
                }

                if (VoxelConstants.IsSolid(GetVoxel(cell)))
                {
                    hitVoxel = cell;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns the shared chunk material used for a logical voxel type.</summary>
        public Material GetVoxelMaterial(VoxelType type)
        {
            if (_materials == null || _materials.Length < 15)
                return null;

            int materialIndex;
            switch (type)
            {
                case VoxelType.NaturalStone: materialIndex = 0; break;
                case VoxelType.DeepRock: materialIndex = 1; break;
                case VoxelType.AlienChitin:
                case VoxelType.OreVein: materialIndex = 2; break;
                case VoxelType.FactoryFloor:
                case VoxelType.FactoryWall: materialIndex = 3; break;
                case VoxelType.Dirt: materialIndex = 4; break;
                case VoxelType.Grass: materialIndex = 5; break;
                case VoxelType.Sand:
                case VoxelType.Gravel: materialIndex = 6; break;
                case VoxelType.Wood:
                case VoxelType.Planks: materialIndex = 7; break;
                case VoxelType.Brick: materialIndex = 8; break;
                case VoxelType.Dynamite: materialIndex = 9; break;
                case VoxelType.InfiniteIronOreNode: materialIndex = 10; break;
                case VoxelType.Miner: materialIndex = 11; break;
                case VoxelType.ConveyorBelt: materialIndex = 12; break;
                case VoxelType.StorageContainer: materialIndex = 13; break;
                case VoxelType.Water: materialIndex = 14; break;
                default: return null;
            }

            return _materials[materialIndex];
        }

        public bool TrySetVoxel(Vector3Int worldPosition, VoxelType type)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            bool createdChunk = false;
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
            {
                if (type == VoxelType.Air ||
                    Mathf.Max(
                        Mathf.Abs(chunkCoordinate.x - _streamCenter.x),
                        Mathf.Abs(chunkCoordinate.z - _streamCenter.z)) > unloadRadius)
                    return false;

                chunk = new ChunkData(chunkCoordinate);
                _knownEmptyChunkCoordinates.Remove(chunkCoordinate);
                _chunks.Add(chunkCoordinate, chunk);
                createdChunk = true;
            }

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            VoxelType previousType = GetVoxel(worldPosition);
            VoxelType previousSolidType = chunk.GetSolidVoxelType(local.x, local.y, local.z);
            byte previousWaterAmount = GetWaterAmount(worldPosition);

            if (type != VoxelType.Air &&
                type != VoxelType.Water &&
                previousSolidType == type)
                return false;

            // Explicit water-only removal is a sink. Solid edits are accounted
            // during topology repartition, with displaced volume retained as overflow.
            if (type == VoxelType.Air &&
                previousSolidType == VoxelType.Air && previousWaterAmount > 0)
            {
                long units = _waterLedger.TryGetCellVolumeUnits(
                    worldPosition, out long stored)
                    ? stored
                    : (previousWaterAmount * VoxelWaterLedger.UnitsPerVoxel + 127L) / 255L;
                _waterLedger.RemoveSinkAtCell(worldPosition, units);
                chunk.ClearLegacyWaterAmount(local.x, local.y, local.z);
                chunk.SetDerivedWaterCellCount(_waterLedger.GetChunkWaterCellCount(chunk));
                _waterLedgerDirty = true;
                MarkWaterMeshDirty(worldPosition);
                MarkWaterTopologyDirty();
                _modifiedChunks.Add(chunkCoordinate);
                VoxelChanged?.Invoke(worldPosition, previousType, VoxelType.Air);
                return true;
            }

            if (!chunk.Set(local.x, local.y, local.z, type))
                return false;

            if (type == VoxelType.Water && previousWaterAmount == 0)
            {
                _waterLedger.AddSourceAtCell(
                    worldPosition, VoxelWaterLedger.UnitsPerVoxel);
                chunk.ClearLegacyWaterAmount(local.x, local.y, local.z);
                _waterLedgerDirty = true;
                MarkWaterTopologyDirty();
            }

            VoxelType currentSolidType =
                chunk.GetSolidVoxelType(local.x, local.y, local.z);
            byte currentWaterAmount = GetWaterAmount(worldPosition);
            bool solidChanged = previousSolidType != currentSolidType;
            bool waterChanged = previousWaterAmount != currentWaterAmount;

            if (createdChunk)
            {
                MarkWaterTopologyDirty();
                ChunkLoaded?.Invoke(chunk);
            }

            _modifiedChunks.Add(chunkCoordinate);

            if (solidChanged)
            {
                MarkChunkDirty(chunkCoordinate);
                if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
                if (local.x == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.right);
                if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
                if (local.y == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.up);
                if (local.z == 0) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
                if (local.z == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
                RefreshDistantSurfaceOverride(worldPosition.x, worldPosition.z);
                MarkDistantTileDirtyForChunk(chunkCoordinate);

                // Only solid topology edits require the hammer classifier.
                RehammerEditedNeighborhood(worldPosition);
            }

            if (waterChanged || solidChanged)
            {
                MarkWaterMeshDirty(worldPosition);
                MarkWaterTopologyDirty();
            }

            VoxelChanged?.Invoke(worldPosition, previousType, GetVoxel(worldPosition));
            return true;
        }

        private bool TryDisplaceWaterForVoxelEdit(Vector3Int source, byte amount)
        {
            int availableRoom = 0;
            for (int i = 0; i < 6; i++)
            {
                Vector3Int destination = source + FluidEditDisplacementDirections[i];
                if (!IsChunkLoadedAt(destination))
                    continue;

                VoxelType type = GetVoxel(destination);
                VoxelHammerState shape = GetHammerState(destination);
                int capacity = VoxelFluidGeometry.GetCapacity(type, shape);
                int room = capacity - GetWaterAmount(destination);
                if (room > 0)
                    availableRoom += room;
            }

            // Preflight before moving any volume, so a rejected placement is atomic.
            if (availableRoom < amount)
                return false;

            byte remaining = amount;
            byte sourceAmount = GetWaterAmount(source);
            for (int i = 0; i < 6 && remaining > 0; i++)
            {
                Vector3Int destination = source + FluidEditDisplacementDirections[i];
                if (!IsChunkLoadedAt(destination))
                    continue;

                VoxelType type = GetVoxel(destination);
                VoxelHammerState shape = GetHammerState(destination);
                byte destinationAmount = GetWaterAmount(destination);
                int room = VoxelFluidGeometry.GetCapacity(type, shape) - destinationAmount;
                if (room <= 0)
                    continue;

                int transfer = Mathf.Min(remaining, room);
                if (!TryTransferWater(
                        source, destination,
                        sourceAmount, destinationAmount,
                        (byte)(sourceAmount - transfer),
                        (byte)(destinationAmount + transfer)))
                    return false;

                sourceAmount = (byte)(sourceAmount - transfer);
                remaining = (byte)(remaining - transfer);
            }

            return remaining == 0;
        }

        internal bool TryTransferWater(
            Vector3Int source,
            Vector3Int destination,
            byte expectedSourceAmount,
            byte expectedDestinationAmount,
            byte nextSourceAmount,
            byte nextDestinationAmount)
        {
            if (source == destination ||
                !TryGetLoadedChunkAndLocal(source, out ChunkData sourceChunk, out Vector3Int sourceLocal) ||
                !TryGetLoadedChunkAndLocal(destination, out ChunkData destinationChunk, out Vector3Int destinationLocal))
                return false;

            if (sourceChunk.GetWaterAmount(sourceLocal.x, sourceLocal.y, sourceLocal.z) != expectedSourceAmount ||
                destinationChunk.GetWaterAmount(destinationLocal.x, destinationLocal.y, destinationLocal.z) != expectedDestinationAmount ||
                expectedSourceAmount + expectedDestinationAmount !=
                    nextSourceAmount + nextDestinationAmount)
                return false;

            VoxelType destinationType =
                destinationChunk.Get(destinationLocal.x, destinationLocal.y, destinationLocal.z);
            VoxelHammerState destinationShape =
                destinationChunk.GetHammerState(destinationLocal.x, destinationLocal.y, destinationLocal.z);
            int destinationCapacity =
                VoxelFluidGeometry.GetCapacity(destinationType, destinationShape);
            if (nextDestinationAmount > destinationCapacity)
                return false;

            sourceChunk.SetWaterAmount(
                sourceLocal.x, sourceLocal.y, sourceLocal.z, nextSourceAmount);
            destinationChunk.SetWaterAmount(
                destinationLocal.x, destinationLocal.y, destinationLocal.z, nextDestinationAmount);

            Vector3Int sourceChunkCoordinate = WorldToChunkCoordinate(source);
            Vector3Int destinationChunkCoordinate = WorldToChunkCoordinate(destination);
            _modifiedChunks.Add(sourceChunkCoordinate);
            _modifiedChunks.Add(destinationChunkCoordinate);
            MarkWaterMeshDirty(source);
            MarkWaterMeshDirty(destination);
            return true;
        }

        private bool TryGetLoadedChunkAndLocal(
            Vector3Int worldPosition,
            out ChunkData chunk,
            out Vector3Int local)
        {
            Vector3Int coordinate = WorldToChunkCoordinate(worldPosition);
            if (_chunks.TryGetValue(coordinate, out chunk))
            {
                local = WorldToLocalCoordinate(worldPosition, coordinate);
                return true;
            }

            local = default;
            return false;
        }

        private static readonly Vector3Int[] FluidEditDisplacementDirections =
        {
            Vector3Int.down, Vector3Int.left, Vector3Int.right,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1), Vector3Int.up
        };

        private static int CompareHammerEditTargets(
            Vector3Int a, Vector3Int b)
        {
            int y = a.y.CompareTo(b.y);
            if (y != 0) return y;
            int z = a.z.CompareTo(b.z);
            if (z != 0) return z;
            return a.x.CompareTo(b.x);
        }

        /// <summary>
        /// Reclassifies the cells whose occupancy rules or triangular-face exposure
        /// can change after one voxel edit. This uses original voxel occupancy and
        /// applies all rollback decisions together, just like fresh chunk generation.
        /// </summary>
        private void RehammerEditedNeighborhood(Vector3Int changedPosition)
        {
            HashSet<Vector3Int> baseTargets = _hammerEditBaseTargetsScratch;
            HashSet<Vector3Int> targets = _hammerEditTargetsScratch;
            HashSet<Vector3Int> queries = _hammerEditQueryScratch;
            Dictionary<Vector3Int, VoxelType> voxelCache = _hammerEditVoxelScratch;
            Dictionary<Vector3Int, VoxelHammerState> baseStates = _hammerEditBaseStateScratch;
            Dictionary<Vector3Int, VoxelHammerState> candidateStates =
                _hammerEditCandidateStateScratch;
            Dictionary<Vector3Int, VoxelHammerState> finalStates =
                _hammerEditFinalStateScratch;

            baseTargets.Clear();
            targets.Clear();
            queries.Clear();
            voxelCache.Clear();
            baseStates.Clear();
            candidateStates.Clear();
            finalStates.Clear();

            // The classifier reads the changed cell itself, its vertical pair,
            // four cardinal neighbors, and four horizontal diagonal neighbors.
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                baseTargets.Add(changedPosition + new Vector3Int(dx, 0, dz));
            baseTargets.Add(changedPosition + Vector3Int.up);
            baseTargets.Add(changedPosition + Vector3Int.down);

            // A changed base shape can alter the exposure rollback of each
            // face-adjacent voxel. Include that one-ring as well.
            foreach (Vector3Int position in baseTargets)
            {
                targets.Add(position);
                for (int i = 0; i < HammerExposureDirections.Length; i++)
                    targets.Add(position + HammerExposureDirections[i]);
            }

            List<Vector3Int> orderedTargets = _hammerEditOrderedTargetsScratch;
            orderedTargets.Clear();
            foreach (Vector3Int position in targets)
                orderedTargets.Add(position);
            orderedTargets.Sort(CompareHammerEditTargets);

            // Every target's six face neighbors are needed for the triangle
            // coverage test. Its above cell is needed for the point-triangle
            // support exception used by the base-state classifier.
            foreach (Vector3Int position in targets)
            {
                queries.Add(position);
                queries.Add(position + Vector3Int.up);
                for (int i = 0; i < HammerExposureDirections.Length; i++)
                    queries.Add(position + HammerExposureDirections[i]);
            }

            Func<Vector3Int, VoxelType> sampleWorldVoxel =
                position => SampleWorldVoxelForHammerEdit(position, voxelCache);
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState = position =>
            {
                if (candidateStates.TryGetValue(
                        position, out VoxelHammerState snapshotState))
                    return snapshotState;
                if (baseStates.TryGetValue(position, out VoxelHammerState candidateState))
                    return candidateState;

                Vector3Int neighborChunkCoordinate = WorldToChunkCoordinate(position);
                if (_chunks.TryGetValue(
                        neighborChunkCoordinate, out ChunkData neighborChunk))
                {
                    Vector3Int neighborLocal =
                        WorldToLocalCoordinate(position, neighborChunkCoordinate);
                    return neighborChunk.GetHammerState(
                        neighborLocal.x, neighborLocal.y, neighborLocal.z);
                }

                return ClassifyUnloadedHammerNeighbor(position, sampleWorldVoxel);
            };

            // First compute unmodified base states for the complete query set.
            // Neighbor comparisons must not read states after exposure rollback.
            foreach (Vector3Int position in queries)
            {
                VoxelType voxel = sampleWorldVoxel(position);
                VoxelHammerState state = VoxelConstants.IsSolid(voxel)
                    ? VoxelHammerClassifier.ClassifyBaseState(position, sampleWorldVoxel)
                    : VoxelHammerState.FullBlock;
                baseStates[position] = state;
                candidateStates[position] = state;
            }

            // Apply the same point-triangle support exception as chunk generation.
            // The candidateStates dictionary is a stable snapshot of PASS 1 shapes;
            // do not let an earlier inner-corner conversion affect later neighbors.
            // An upper tetrahedron only contacts three corners, so a solid voxel
            // directly below it can still form an inner-corner notch.
            foreach (Vector3Int position in queries)
            {
                VoxelHammerState state = baseStates[position];
                if (state == VoxelHammerState.FullBlock &&
                    VoxelConstants.IsSolid(sampleWorldVoxel(position + Vector3Int.down)) &&
                    VoxelConstants.IsSolid(sampleWorldVoxel(position + Vector3Int.up)) &&
                    candidateStates.TryGetValue(
                        position + Vector3Int.up, out VoxelHammerState aboveState) &&
                    VoxelHammerClassifier.IsPointTriangleState(aboveState) &&
                    VoxelHammerClassifier.TryClassifyInnerCorner(
                        position, sampleWorldVoxel, sampleWorldHammerState, false,
                        out VoxelHammerState innerState))
                {
                    state = innerState;
                }

                baseStates[position] = state;
            }

            // Resolve open flat triangles across the entire query halo first.
            // This includes non-target neighbors used only as face coverage
            // providers, so adjacent cells see their updated FullBlock state.
            foreach (Vector3Int position in queries)
            {
                VoxelHammerState state = baseStates[position];
                if (state == VoxelHammerState.FullBlock ||
                    !VoxelConstants.IsSolid(sampleWorldVoxel(position)))
                    continue;

                Vector3Int surfaceDirection =
                    VoxelHammerClassifier.IsCeilingFacing(state)
                        ? Vector3Int.down
                        : Vector3Int.up;
                for (int faceIndex = 0;
                     faceIndex < HammerExposureDirections.Length;
                     faceIndex++)
                {
                    Vector3Int direction = HammerExposureDirections[faceIndex];
                    if (direction == surfaceDirection)
                        continue;

                    byte ownFace =
                        VoxelHammerClassifier.GetFaceCornerMask(state, direction);
                    if (VoxelHammerClassifier.CountFaceCorners(ownFace) != 3)
                        continue;

                    Vector3Int neighborPosition = position + direction;
                    Vector3Int neighborChunk = WorldToChunkCoordinate(neighborPosition);
                    if ((!_chunks.ContainsKey(neighborChunk) &&
                         _saveStore != null && _saveStore.HasChunk(neighborChunk)) ||
                        !VoxelConstants.IsSolid(sampleWorldVoxel(neighborPosition)))
                    {
                        baseStates[position] = VoxelHammerState.FullBlock;
                        break;
                    }
                }
            }

            foreach (Vector3Int position in queries)
                candidateStates[position] = baseStates[position];

            // Resolve triangle-to-triangle coverage against the unchanged candidate
            // snapshot. Rejections are collected in finalStates and committed together,
            // so mutually incompatible neighboring shapes cannot produce a
            // scan-order-dependent FullBlock/InnerCorner pair.
            foreach (Vector3Int position in orderedTargets)
            {
                VoxelHammerState state = candidateStates[position];
                if (!VoxelConstants.IsSolid(sampleWorldVoxel(position)) ||
                    state == VoxelHammerState.FullBlock)
                {
                    finalStates[position] = VoxelHammerState.FullBlock;
                    continue;
                }

                Vector3Int surfaceDirection =
                    VoxelHammerClassifier.IsCeilingFacing(state)
                        ? Vector3Int.down
                        : Vector3Int.up;
                bool rollback = false;

                for (int faceIndex = 0;
                     faceIndex < HammerExposureDirections.Length;
                     faceIndex++)
                {
                    Vector3Int direction = HammerExposureDirections[faceIndex];
                    if (direction == surfaceDirection)
                        continue;

                    byte ownFace =
                        VoxelHammerClassifier.GetFaceCornerMask(state, direction);
                    if (VoxelHammerClassifier.CountFaceCorners(ownFace) != 3)
                        continue;

                    Vector3Int neighborPosition = position + direction;
                    Vector3Int neighborChunk = WorldToChunkCoordinate(neighborPosition);

                    // Match chunk generation: an unloaded saved chunk is unknown,
                    // so do not assume that it supplies coverage for a triangle.
                    if ((!_chunks.ContainsKey(neighborChunk) &&
                         _saveStore != null && _saveStore.HasChunk(neighborChunk)) ||
                        !VoxelConstants.IsSolid(sampleWorldVoxel(neighborPosition)))
                    {
                        rollback = true;
                        break;
                    }

                    VoxelHammerState neighborState;
                    if (candidateStates.TryGetValue(
                            neighborPosition, out VoxelHammerState candidateNeighbor))
                    {
                        neighborState = candidateNeighbor;
                    }
                    else if (_chunks.TryGetValue(
                                 neighborChunk, out ChunkData neighborChunkData))
                    {
                        // Loaded chunks already store the resolved hammer state;
                        // do not re-create an unvalidated base candidate here.
                        Vector3Int neighborLocal =
                            WorldToLocalCoordinate(neighborPosition, neighborChunk);
                        neighborState = neighborChunkData.GetHammerState(
                            neighborLocal.x, neighborLocal.y, neighborLocal.z);
                    }
                    else
                    {
                        neighborState = ClassifyUnloadedHammerNeighbor(
                            neighborPosition, sampleWorldVoxel);
                    }

                    Vector3Int oppositeDirection = new Vector3Int(
                        -direction.x, -direction.y, -direction.z);
                    byte neighborFace =
                        VoxelHammerClassifier.GetFaceCornerMask(
                            neighborState, oppositeDirection);
                    if ((ownFace & neighborFace) != ownFace)
                    {
                        rollback = true;
                        break;
                    }
                }

                finalStates[position] = rollback
                    ? VoxelHammerState.FullBlock
                    : state;
            }

            // Commit all changed hammer states together. Mark each affected chunk
            // modified so its new geometry is included in the next save snapshot.
            foreach (KeyValuePair<Vector3Int, VoxelHammerState> entry in finalStates)
            {
                Vector3Int position = entry.Key;
                Vector3Int chunkCoordinate = WorldToChunkCoordinate(position);
                if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                    continue;

                Vector3Int local = WorldToLocalCoordinate(position, chunkCoordinate);
                if (!VoxelConstants.IsSolid(chunk.GetSolidVoxelType(local.x, local.y, local.z)) ||
                    !chunk.SetHammerState(
                        local.x, local.y, local.z, entry.Value))
                    continue;

                // A dry hammer cell can still open or close a face used by a
                // neighboring wet cell. Wake the full neighborhood and rebuild only
                // the chunk meshes that actually contain water.
                MarkWaterNeighborhoodDirty(position);
                MarkWaterTopologyDirty();

                _modifiedChunks.Add(chunkCoordinate);
                MarkChunkDirty(chunkCoordinate);
                if (local.x == 0)
                    MarkChunkDirty(chunkCoordinate + Vector3Int.left);
                if (local.x == VoxelConstants.ChunkSize - 1)
                    MarkChunkDirty(chunkCoordinate + Vector3Int.right);
                if (local.y == 0)
                    MarkChunkDirty(chunkCoordinate + Vector3Int.down);
                if (local.y == VoxelConstants.ChunkSize - 1)
                    MarkChunkDirty(chunkCoordinate + Vector3Int.up);
                if (local.z == 0)
                    MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
                if (local.z == VoxelConstants.ChunkSize - 1)
                    MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
            }
        }

        /// <summary>
        /// Samples current loaded occupancy, saved-but-unloaded chunks conservatively
        /// as solid, and otherwise the deterministic procedural terrain.
        /// </summary>
        private VoxelType SampleWorldVoxelForHammerEdit(
            Vector3Int worldPosition,
            Dictionary<Vector3Int, VoxelType> cache)
        {
            if (cache.TryGetValue(worldPosition, out VoxelType cached))
                return cached;

            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            VoxelType sampled;
            if (_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
            {
                Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
                sampled = chunk.Get(local.x, local.y, local.z);
            }
            else if (_saveStore != null && _saveStore.HasChunk(chunkCoordinate))
            {
                sampled = VoxelType.NaturalStone;
            }
            else if (_terrain != null)
            {
                ColumnProfile profile =
                    GetCachedColumnProfile(worldPosition.x, worldPosition.z);
                sampled = _terrain.SampleAtColumnProfile(
                    worldPosition.x, worldPosition.y, worldPosition.z, profile);
            }
            else
            {
                sampled = VoxelType.Air;
            }

            cache.Add(worldPosition, sampled);
            return sampled;
        }

        public bool TrySetHammerState(Vector3Int worldPosition, VoxelHammerState state)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return false;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            if (!VoxelConstants.IsSolid(chunk.Get(local.x, local.y, local.z)) ||
                !chunk.SetHammerState(local.x, local.y, local.z, state))
                return false;

            MarkWaterTopologyDirty();
            _modifiedChunks.Add(chunkCoordinate);
            MarkChunkDirty(chunkCoordinate);
            if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
            return true;
        }

        /// <summary>Immediately snapshots and writes all currently modified chunks.</summary>
        public void SaveNow()
        {
            if (!_initialized || _saveStore == null)
                return;

            if (_waterTopologyDirty)
                RebuildWaterTopologyAndLedger();
            PersistWaterLedgerIfDirty();
            if (_waterLedgerDirty) return;
            QueueModifiedChunksForSave();
            ProcessPendingSaves(int.MaxValue);
        }

        public static Vector3Int WorldToChunkCoordinate(Vector3Int worldPosition)
        {
            int size = VoxelConstants.ChunkSize;
            return new Vector3Int(
                Mathf.FloorToInt(worldPosition.x / (float)size),
                Mathf.FloorToInt(worldPosition.y / (float)size),
                Mathf.FloorToInt(worldPosition.z / (float)size));
        }

        public static Vector3Int WorldToLocalCoordinate(
            Vector3Int worldPosition, Vector3Int chunkCoordinate) =>
            worldPosition - chunkCoordinate * VoxelConstants.ChunkSize;

        private void UpdateStreamingCenter()
        {
            if (_streamingTarget == null)
                return;

            Vector3Int targetChunk = WorldToChunkCoordinate(
                Vector3Int.FloorToInt(_streamingTarget.position));

            if (targetChunk.x != _streamCenter.x || targetChunk.z != _streamCenter.z)
                RefreshStreaming(targetChunk, unloadRadius);
        }

        private void RefreshStreaming(Vector3Int center, int radius)
        {
            long refreshTimer = VoxelWorldDiagnostics.StartTimer();
            Vector3Int previousStreamCenter = _streamCenter;
            _streamCenter = new Vector3Int(center.x, 0, center.z);
            RefreshPriorityDirtyChunkAssignments();
            IsPriorityNeighborhoodReady = false;
            _desiredChunks.Clear();
            _deferredChunkUnloads.RemoveWhere(
                coordinate => Mathf.Abs(coordinate.x - _streamCenter.x) <= unloadRadius &&
                              Mathf.Abs(coordinate.z - _streamCenter.z) <= unloadRadius);
            _priorityLoadQueue.Clear();
            _loadQueue.Clear();
            PruneKnownEmptyChunks();

            List<Vector3Int> missing = _missingChunksScratch;
            missing.Clear();
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            for (int y = highestChunkY; y >= lowestChunkY; y--)
            {
                var coordinate = new Vector3Int(_streamCenter.x + x, y, _streamCenter.z + z);
                _desiredChunks.Add(coordinate);
                if (!_chunks.ContainsKey(coordinate) &&
                    !_knownEmptyChunkCoordinates.Contains(coordinate))
                    missing.Add(coordinate);
            }

            if (_chunkLoadComparison == null)
                _chunkLoadComparison = CompareChunkLoadPriority;
            missing.Sort(_chunkLoadComparison);

            foreach (Vector3Int coordinate in missing)
            {
                if (IsPriorityNeighborhoodChunk(coordinate))
                    _priorityLoadQueue.Enqueue(coordinate);
                else
                    _loadQueue.Enqueue(coordinate);
            }

            PruneSurfaceHeightCache();
            RefreshChunkLodAssignments();
            if (_streamingTarget != null)
                RefreshDistantTerrainAssignments();
            RefreshColumnRenderVisibility();
            UpdateChunkCollisionRange(previousStreamCenter, _streamCenter);
            UnloadDistantChunks();
            VoxelWorldDiagnostics.RecordRefreshStreamingMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(refreshTimer));
        }

        private bool IsPriorityNeighborhoodChunk(Vector3Int coordinate) =>
            Mathf.Abs(coordinate.x - _streamCenter.x) <= 1 &&
            Mathf.Abs(coordinate.z - _streamCenter.z) <= 1;

        private void RefreshPriorityDirtyChunkAssignments()
        {
            _priorityDirtyChunks.Clear();
            foreach (Vector3Int coordinate in _dirtyChunks)
            {
                if (_chunks.ContainsKey(coordinate) &&
                    IsPriorityNeighborhoodChunk(coordinate))
                    _priorityDirtyChunks.Add(coordinate);
            }
        }

        private void PruneKnownEmptyChunks()
        {
            _knownEmptyChunksToPruneScratch.Clear();
            foreach (Vector3Int coordinate in _knownEmptyChunkCoordinates)
            {
                if (Mathf.Abs(coordinate.x - _streamCenter.x) > unloadRadius ||
                    Mathf.Abs(coordinate.z - _streamCenter.z) > unloadRadius)
                    _knownEmptyChunksToPruneScratch.Add(coordinate);
            }

            for (int i = 0; i < _knownEmptyChunksToPruneScratch.Count; i++)
                _knownEmptyChunkCoordinates.Remove(_knownEmptyChunksToPruneScratch[i]);
        }

        private bool IsPriorityNeighborhoodLoaded(Vector3Int center)
        {
            if (_priorityLoadQueue.Count > 0)
                return false;

            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                Vector2Int column = new Vector2Int(center.x + x, center.z + z);
                for (int y = highestChunkY; y >= lowestChunkY; y--)
                {
                    Vector3Int coordinate = new Vector3Int(column.x, y, column.y);
                    if (!_chunks.ContainsKey(coordinate) &&
                        !_knownEmptyChunkCoordinates.Contains(coordinate))
                        return false;
                }

                if (_dirtyColumns.Contains(column))
                    return false;
            }

            return _priorityDirtyChunks.Count == 0;
        }

        private int GetChunkLodLevel(Vector3Int coordinate) => 0;













        private void RefreshChunkLodAssignments()
        {
            foreach (KeyValuePair<Vector3Int, ChunkRenderData> pair in _renderData)
            {
                if (pair.Value.LodLevel != GetChunkLodLevel(pair.Key))
                    MarkChunkDirty(pair.Key);
            }
        }

        private bool IsWithinRenderRadius(Vector2Int column) =>
            Mathf.Abs(column.x - _streamCenter.x) <= renderRadiusChunks &&
            Mathf.Abs(column.y - _streamCenter.z) <= renderRadiusChunks;

        private void RefreshColumnRenderVisibility()
        {
            foreach (KeyValuePair<Vector2Int, List<Vector3Int>> pair in _columnChunks)
            {
                bool visible = IsWithinRenderRadius(pair.Key);
                bool combined = _columnRenderData.TryGetValue(
                    pair.Key, out ColumnRenderData columnRender);

                if (combined && columnRender.MeshRenderer != null)
                    columnRender.MeshRenderer.enabled = visible;

                List<Vector3Int> coordinates = pair.Value;
                for (int i = 0; i < coordinates.Count; i++)
                {
                    if (!_renderData.TryGetValue(
                            coordinates[i], out ChunkRenderData source))
                        continue;

                    if (!combined && source.MeshRenderer != null)
                        source.MeshRenderer.enabled = visible;

                    if (source.WaterMeshRenderer != null)
                        source.WaterMeshRenderer.enabled =
                            visible && !_factoryLayerViewActive &&
                            source.WaterMeshFilter != null &&
                            source.WaterMeshFilter.sharedMesh != null;
                }
            }
        }

        private int CompareChunkLoadPriority(Vector3Int a, Vector3Int b)
        {
            int ax = a.x - _streamCenter.x;
            int az = a.z - _streamCenter.z;
            int bx = b.x - _streamCenter.x;
            int bz = b.z - _streamCenter.z;
            int distanceCompare = (ax * ax + az * az).CompareTo(bx * bx + bz * bz);
            if (distanceCompare != 0)
                return distanceCompare;
            return b.y.CompareTo(a.y); // Build surface chunks before deeper layers.
        }

        private ColumnProfile GetCachedColumnProfile(
            int worldX, int worldZ)
        {
            Vector2Int key = new Vector2Int(worldX, worldZ);
            if (_surfaceHeightCache.TryGetValue(
                    key, out ColumnProfile profile))
                return profile;

            profile = _terrain.GetColumnProfile(worldX, worldZ);
            _surfaceHeightCache.Add(key, profile);
            return profile;
        }

        private int GetCachedSurfaceHeight(int worldX, int worldZ) =>
            GetCachedColumnProfile(worldX, worldZ).HighestSolidHeight;

        private void PruneSurfaceHeightCache()
        {
            // The terrain profile cache is large but local. Scanning every cached
            // voxel-column on every one-chunk move is expensive, so prune after the
            // center has moved four chunks; the extra cache margin safely covers it.
            if (_hasSurfaceCachePruneCenter &&
                Mathf.Max(
                    Mathf.Abs(_streamCenter.x - _surfaceCachePruneCenter.x),
                    Mathf.Abs(_streamCenter.z - _surfaceCachePruneCenter.y)) < 4)
                return;

            _hasSurfaceCachePruneCenter = true;
            _surfaceCachePruneCenter = new Vector2Int(_streamCenter.x, _streamCenter.z);
            int retentionRadius = unloadRadius + 1;
            _staleSurfaceColumns.Clear();
            foreach (Vector2Int column in _surfaceHeightCache.Keys)
            {
                if (Mathf.Abs(column.x - _streamCenter.x) > retentionRadius ||
                    Mathf.Abs(column.y - _streamCenter.z) > retentionRadius)
                    _staleSurfaceColumns.Add(column);
            }

            for (int i = 0; i < _staleSurfaceColumns.Count; i++)
                _surfaceHeightCache.Remove(_staleSurfaceColumns[i]);
        }

        /// <summary>
        /// The player's 3x3 neighborhood has a dedicated burst phase. It bypasses the
        /// background pacing gate and runs before ordinary dirty rebuilds or distant loads.
        /// Background work remains time-budgeted so the urgent path cannot turn the 128-chunk
        /// view into a single giant synchronous loading job.
        /// </summary>
        private void ProcessChunkWork(out bool didLoad, out bool didRebuild)
        {
            didLoad = false;
            didRebuild = false;

            if (_priorityLoadQueue.Count > 0)
            {
                int priorityLoads = ProcessPriorityChunkLoads(
                    priorityChunkWorkOperationsPerFrame,
                    priorityChunkWorkBudgetMilliseconds);
                didLoad = priorityLoads > 0;
                _nextChunkWorkTime =
                    Time.unscaledTime + minimumChunkWorkSpacingSeconds;
                return;
            }

            int priorityRebuilds = ProcessPriorityDirtyChunks(
                priorityChunkWorkOperationsPerFrame,
                priorityChunkWorkBudgetMilliseconds);
            if (priorityRebuilds > 0)
            {
                didRebuild = true;
                _nextChunkWorkTime =
                    Time.unscaledTime + minimumChunkWorkSpacingSeconds;
                return;
            }

            float now = Time.unscaledTime;
            if (now < _nextChunkWorkTime)
                return;

            float workStart = Time.realtimeSinceStartup;
            int operations = 0;
            while (operations < maxChunkWorkOperationsPerFrame)
            {
                now = Time.unscaledTime;
                bool loadReady = _loadQueue.Count > 0 &&
                    (operations > 0 || now >= _nextChunkLoadTime);
                bool rebuildReady = _dirtyChunks.Count > 0 &&
                    (operations > 0 || now >= _nextDirtyRebuildTime);
                if (!loadReady && !rebuildReady)
                    break;

                bool processDirty = rebuildReady &&
                    (!loadReady || _preferDirtyRebuild);
                if (processDirty)
                {
                    ProcessDirtyChunks(1);
                    _nextDirtyRebuildTime = now + dirtyRebuildIntervalSeconds;
                    didRebuild = true;
                }
                else
                {
                    ProcessChunkLoads(1);
                    _nextChunkLoadTime = now + chunkLoadIntervalSeconds;
                    didLoad = true;
                }
                if (_loadQueue.Count > 0 && _dirtyChunks.Count > 0)
                    _preferDirtyRebuild = !processDirty;
                operations++;
                if ((Time.realtimeSinceStartup - workStart) * 1000f >=
                    chunkWorkBudgetMilliseconds)
                    break;
            }
            if (operations > 0)
                _nextChunkWorkTime = Time.unscaledTime + minimumChunkWorkSpacingSeconds;
        }

        private int ProcessPriorityChunkLoads(int operationBudget, float timeBudgetMilliseconds)
        {
            float workStart = Time.realtimeSinceStartup;
            int processed = 0;
            while (_priorityLoadQueue.Count > 0 && processed < operationBudget)
            {
                Vector3Int coordinate = _priorityLoadQueue.Dequeue();
                if (!_desiredChunks.Contains(coordinate) ||
                    _chunks.ContainsKey(coordinate) ||
                    _knownEmptyChunkCoordinates.Contains(coordinate))
                    continue;

                LoadChunk(coordinate);
                processed++;
                if ((Time.realtimeSinceStartup - workStart) * 1000f >=
                    timeBudgetMilliseconds)
                    break;
            }

            return processed;
        }

        private int ProcessPriorityDirtyChunks(int operationBudget, float timeBudgetMilliseconds)
        {
            float workStart = Time.realtimeSinceStartup;
            int rebuilt = 0;
            while (rebuilt < operationBudget &&
                   TryGetPriorityDirtyChunk(out Vector3Int coordinate))
            {
                _dirtyChunks.Remove(coordinate);
                _priorityDirtyChunks.Remove(coordinate);
                RebuildChunk(coordinate);
                rebuilt++;
                if ((Time.realtimeSinceStartup - workStart) * 1000f >=
                    timeBudgetMilliseconds)
                    break;
            }

            return rebuilt;
        }

        private bool TryGetPriorityDirtyChunk(out Vector3Int selected)
        {
            selected = default;
            bool found = false;
            int bestDistance = int.MaxValue;
            int bestVerticalDistance = int.MaxValue;

            foreach (Vector3Int candidate in _priorityDirtyChunks)
            {
                if (!_chunks.ContainsKey(candidate))
                    continue;

                int dx = candidate.x - _streamCenter.x;
                int dz = candidate.z - _streamCenter.z;
                int distance = dx * dx + dz * dz;
                int verticalDistance = Mathf.Abs(candidate.y - _streamCenter.y);
                if (!found || distance < bestDistance ||
                    (distance == bestDistance && verticalDistance < bestVerticalDistance))
                {
                    selected = candidate;
                    bestDistance = distance;
                    bestVerticalDistance = verticalDistance;
                    found = true;
                }
            }

            return found;
        }

        private void ProcessChunkLoads(int budget)
        {
            while (budget-- > 0 && _loadQueue.Count > 0)
            {
                Vector3Int coordinate = _loadQueue.Dequeue();

                if (!_desiredChunks.Contains(coordinate) ||
                    _chunks.ContainsKey(coordinate) ||
                    _knownEmptyChunkCoordinates.Contains(coordinate))
                    continue;

                LoadChunk(coordinate);
            }
        }

        private void LoadChunk(Vector3Int coordinate)
        {
            long chunkGenerationTimer = VoxelWorldDiagnostics.StartTimer();
            Vector3Int origin = coordinate * VoxelConstants.ChunkSize;
            long terrainFillTimer = VoxelWorldDiagnostics.StartTimer();

            // Compute the complete multi-layer profile once per X/Z column and reuse
            // it for all sixteen Y voxels. HighestSolidHeight includes cliff lips.
            ColumnProfile[] columnProfiles = _columnSurfaceScratch;
            int maximumSurfaceHeight = int.MinValue;
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                int worldX = origin.x + x;
                int worldZ = origin.z + z;
                ColumnProfile profile =
                    GetCachedColumnProfile(worldX, worldZ);
                columnProfiles[x + z * VoxelConstants.ChunkSize] = profile;
                if (profile.HighestSolidHeight > maximumSurfaceHeight)
                    maximumSurfaceHeight = profile.HighestSolidHeight;
            }

            bool hasSavedData = _pendingSaves.ContainsKey(coordinate) ||
                                (_saveStore != null && _saveStore.HasChunk(coordinate));
            if (maximumSurfaceHeight < origin.y && !hasSavedData)
            {
                // Remember proven-empty vertical chunks so the 3x3 readiness check
                // does not repeatedly regenerate the same empty space after recentering.
                _knownEmptyChunkCoordinates.Add(coordinate);
                VoxelWorldDiagnostics.RecordTerrainFillMs(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(terrainFillTimer));
                VoxelWorldDiagnostics.RecordChunkGenerated(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(chunkGenerationTimer));
                return;
            }

            var chunk = new ChunkData(coordinate);
            if (maximumSurfaceHeight >= origin.y)
            {
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                int worldX = origin.x + x;
                int worldY = origin.y + y;
                int worldZ = origin.z + z;
                ColumnProfile profile =
                    columnProfiles[x + z * VoxelConstants.ChunkSize];
                VoxelType voxel = _terrain.SampleAtColumnProfile(
                    worldX, worldY, worldZ, profile);
                if (voxel != VoxelType.Air)
                    chunk.Set(x, y, z, voxel);
            }
            }
            VoxelWorldDiagnostics.RecordTerrainFillMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(terrainFillTimer));

            if (!chunk.IsEmpty)
            {
                Dictionary<Vector3Int, VoxelType> sampleCache = _shapeSampleCacheScratch;
                sampleCache.Clear();
                Dictionary<Vector3Int, byte> neighborStateCache =
                    _hammerExposureNeighborStateCacheScratch;
                neighborStateCache.Clear();

                // All classification queries read original voxel occupancy. This
                // chunk is sampled directly; loaded neighbors are read from their
                // voxel arrays; unloaded procedural terrain is sampled deterministically.
                Func<Vector3Int, VoxelType> sampleWorldVoxel = worldPosition =>
                {
                    int localX = worldPosition.x - origin.x;
                    int localY = worldPosition.y - origin.y;
                    int localZ = worldPosition.z - origin.z;
                    if ((uint)localX < VoxelConstants.ChunkSize &&
                        (uint)localY < VoxelConstants.ChunkSize &&
                        (uint)localZ < VoxelConstants.ChunkSize)
                        return chunk.Get(localX, localY, localZ);

                    if (sampleCache.TryGetValue(worldPosition, out VoxelType cached))
                        return cached;

                    Vector3Int sampleChunk = WorldToChunkCoordinate(worldPosition);
                    VoxelType sampled;
                    if (_chunks.TryGetValue(sampleChunk, out ChunkData loadedNeighbor))
                    {
                        Vector3Int local = WorldToLocalCoordinate(worldPosition, sampleChunk);
                        sampled = loadedNeighbor.Get(local.x, local.y, local.z);
                    }
                    else if (_saveStore != null && _saveStore.HasChunk(sampleChunk))
                    {
                        // An unloaded saved chunk is unknown. Treat it as solid for
                        // up/down and cardinal classification so we never invent an
                        // exposed surface from procedural terrain behind the save.
                        sampled = VoxelType.NaturalStone;
                    }
                    else
                    {
                        ColumnProfile profile =
                            GetCachedColumnProfile(worldPosition.x, worldPosition.z);
                        sampled = _terrain.SampleAtColumnProfile(
                            worldPosition.x, worldPosition.y, worldPosition.z, profile);
                    }

                    sampleCache.Add(worldPosition, sampled);
                    return sampled;
                };

                long shapeClassificationTimer = VoxelWorldDiagnostics.StartTimer();
                byte[] baseStates = _hammerBaseStateScratch;
                byte[] rollback = _hammerExposureRollbackScratch;
                Array.Clear(baseStates, 0, baseStates.Length);
                Array.Clear(rollback, 0, rollback.Length);

                Func<Vector3Int, VoxelHammerState> sampleWorldHammerState = worldPosition =>
                {
                    int localX = worldPosition.x - origin.x;
                    int localY = worldPosition.y - origin.y;
                    int localZ = worldPosition.z - origin.z;
                    if ((uint)localX < VoxelConstants.ChunkSize &&
                        (uint)localY < VoxelConstants.ChunkSize &&
                        (uint)localZ < VoxelConstants.ChunkSize)
                    {
                        return (VoxelHammerState)rollback[
                            VoxelConstants.GetIndex(localX, localY, localZ)];
                    }

                    return TryGetHammerExposureNeighborState(
                            worldPosition, coordinate, rollback, sampleWorldVoxel,
                            neighborStateCache, out VoxelHammerState neighborState)
                        ? neighborState
                        : VoxelHammerState.FullBlock;
                };

                // PASS 1: apply the supplied per-voxel rules using original terrain.
                // Vertical occupancy is checked first, so buried cells and the middle
                // of a multi-block drop remain FullBlocks.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    if (!VoxelConstants.IsSolid(chunk.Get(x, y, z)))
                        continue;

                    Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                    baseStates[VoxelConstants.GetIndex(x, y, z)] =
                        (byte)VoxelHammerClassifier.ClassifyBaseState(
                            worldCell, sampleWorldVoxel);
                }

                // Keep the PASS 1 shapes stable while PASS 1B converts supported
                // lower blocks to inner corners. The rollback buffer is reused after
                // this pass for the ordinary exposure rollback markers.
                Array.Copy(baseStates, rollback, baseStates.Length);

                // PASS 1B: a solid voxel normally has no exposed floor when
                // both vertical neighbors are occupied. There is one geometric
                // exception: an upper tetrahedral point-triangle only touches the
                // lower voxel along three corners, so it must not count as a full
                // vertical cap. Re-evaluate the lower voxel's diagonal notch using
                // this actual shape before the face-exposure rollback pass.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    int index = VoxelConstants.GetIndex(x, y, z);
                    if (baseStates[index] != (byte)VoxelHammerState.FullBlock)
                        continue;

                    Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                    if (!VoxelConstants.IsSolid(
                            sampleWorldVoxel(worldCell + Vector3Int.down)))
                        continue;

                    Vector3Int abovePosition = worldCell + Vector3Int.up;
                    if (!TryGetHammerExposureNeighborState(
                            abovePosition, coordinate, rollback,
                            sampleWorldVoxel, neighborStateCache,
                            out VoxelHammerState aboveState) ||
                        !VoxelHammerClassifier.IsPointTriangleState(aboveState))
                        continue;

                    if (VoxelHammerClassifier.TryClassifyInnerCorner(
                            worldCell, sampleWorldVoxel, sampleWorldHammerState, false,
                            out VoxelHammerState innerState))
                        baseStates[index] = (byte)innerState;
                }

                Array.Clear(rollback, 0, rollback.Length);

                // PASS 2A: reject every non-surface triangular face that is
                // actually open to Air (or an unavailable saved chunk). Apply these
                // FullBlock rollbacks before checking neighboring shape coverage so
                // adjacent voxels see the block's resolved geometry, not its stale
                // candidate triangle.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    int index = VoxelConstants.GetIndex(x, y, z);
                    VoxelHammerState state = (VoxelHammerState)baseStates[index];
                    if (state == VoxelHammerState.FullBlock)
                        continue;

                    Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                    Vector3Int surfaceDirection =
                        VoxelHammerClassifier.IsCeilingFacing(state)
                            ? Vector3Int.down
                            : Vector3Int.up;

                    for (int faceIndex = 0; faceIndex < HammerExposureDirections.Length; faceIndex++)
                    {
                        Vector3Int direction = HammerExposureDirections[faceIndex];
                        if (direction == surfaceDirection)
                            continue;

                        byte ownFace = VoxelHammerClassifier.GetFaceCornerMask(state, direction);
                        if (VoxelHammerClassifier.CountFaceCorners(ownFace) != 3)
                            continue;

                        Vector3Int neighborPosition = worldCell + direction;
                        if (!TryGetHammerExposureNeighborState(
                                neighborPosition, coordinate, baseStates,
                                sampleWorldVoxel, neighborStateCache, out _))
                        {
                            rollback[index] = 1;
                            break;
                        }
                    }
                }

                // Publish first-stage FullBlocks into the working state field.
                // The following coverage pass therefore sees their full faces.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    int index = VoxelConstants.GetIndex(x, y, z);
                    if (rollback[index] != 0)
                        baseStates[index] = (byte)VoxelHammerState.FullBlock;
                }
                Array.Clear(rollback, 0, rollback.Length);

                // PASS 2B: validate all triangle-to-triangle coverage against the
                // same air-resolved candidate snapshot. Collect every rejection first;
                // applying them together keeps mutually incompatible neighbors symmetric
                // and makes the result independent of voxel scan order.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    int index = VoxelConstants.GetIndex(x, y, z);
                    VoxelHammerState state = (VoxelHammerState)baseStates[index];
                    if (state == VoxelHammerState.FullBlock)
                        continue;

                    Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                    Vector3Int surfaceDirection =
                        VoxelHammerClassifier.IsCeilingFacing(state)
                            ? Vector3Int.down
                            : Vector3Int.up;

                    for (int faceIndex = 0; faceIndex < HammerExposureDirections.Length; faceIndex++)
                    {
                        Vector3Int direction = HammerExposureDirections[faceIndex];
                        if (direction == surfaceDirection)
                            continue;

                        byte ownFace = VoxelHammerClassifier.GetFaceCornerMask(state, direction);
                        if (VoxelHammerClassifier.CountFaceCorners(ownFace) != 3)
                            continue;

                        Vector3Int neighborPosition = worldCell + direction;
                        if (!TryGetHammerExposureNeighborState(
                                neighborPosition, coordinate, baseStates,
                                sampleWorldVoxel, neighborStateCache,
                                out VoxelHammerState neighborState))
                        {
                            rollback[index] = 1;
                            break;
                        }

                        Vector3Int oppositeDirection = new Vector3Int(
                            -direction.x, -direction.y, -direction.z);
                        byte neighborFace =
                            VoxelHammerClassifier.GetFaceCornerMask(
                                neighborState, oppositeDirection);
                        if ((ownFace & neighborFace) != ownFace)
                        {
                            rollback[index] = 1;
                            break;
                        }
                    }
                }

                // Publish all PASS 2B rejections together after evaluating the
                // complete candidate field. Every member of an incompatible pair
                // therefore sees the other's original shaped face during validation.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    int index = VoxelConstants.GetIndex(x, y, z);
                    if (rollback[index] != 0)
                        baseStates[index] = (byte)VoxelHammerState.FullBlock;
                }

                // Persist the resolved working field directly.
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    if (!VoxelConstants.IsSolid(chunk.Get(x, y, z)))
                        continue;

                    int index = VoxelConstants.GetIndex(x, y, z);
                    chunk.SetHammerState(
                        x, y, z, (VoxelHammerState)baseStates[index]);
                }

                VoxelWorldDiagnostics.RecordShapeClassificationMs(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(shapeClassificationTimer));
            }

            // A not-yet-written unload snapshot takes precedence over the disk copy.
            long snapshotRestoreTimer = VoxelWorldDiagnostics.StartTimer();
            if (_pendingSaves.TryGetValue(coordinate, out byte[] pendingSnapshot))
                chunk.LoadSnapshotData(pendingSnapshot);
            else if (_saveStore.TryLoadChunk(coordinate, out byte[] savedSnapshot))
                chunk.LoadSnapshotData(savedSnapshot);
            VoxelWorldDiagnostics.RecordSnapshotRestoreMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(snapshotRestoreTimer));

            // Seed only unsaved procedural chunks. Existing saves and pending unload
            // snapshots always win, so returning to a world never recreates the pond
            // over a location the player has already edited.
            bool seededStarterWater = !hasSavedData && SeedStarterWater(chunk, coordinate);

            VoxelWorldDiagnostics.RecordChunkGenerated(
                VoxelWorldDiagnostics.ElapsedMilliseconds(chunkGenerationTimer));
            _knownEmptyChunkCoordinates.Remove(coordinate);
            _chunks.Add(coordinate, chunk);
            chunk.SetDerivedWaterCellCount(Math.Max(
                chunk.WaterCellCount, _waterLedger.GetChunkWaterCellCount(chunk)));
            if (seededStarterWater)
                _modifiedChunks.Add(coordinate);
            MarkWaterTopologyDirty();
            if (hasSavedData)
                _chunksWithSavedData.Add(coordinate);
            else
                _chunksWithSavedData.Remove(coordinate);

            if (hasSavedData)
            {
                Vector3Int savedOrigin = chunk.WorldOrigin;
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                    RefreshDistantSurfaceOverride(
                        savedOrigin.x + x, savedOrigin.z + z);
            }
            if (!chunk.IsEmpty)
            {
                ChunkRenderData render = CreateChunkRenderData(coordinate);
                _renderData.Add(coordinate, render);
                AddChunkToColumn(coordinate);
                RebuildChunk(coordinate);
            }
            ChunkLoaded?.Invoke(chunk);

            MarkChunkDirty(coordinate + Vector3Int.left);
            MarkChunkDirty(coordinate + Vector3Int.right);
            MarkChunkDirty(coordinate + Vector3Int.up);
            MarkChunkDirty(coordinate + Vector3Int.down);
            MarkChunkDirty(coordinate + new Vector3Int(0, 0, -1));
            MarkChunkDirty(coordinate + new Vector3Int(0, 0, 1));
        }

        /// <summary>
        /// Adds a small finite 5x5 starter pool near the protected spawn site.
        /// Water is placed in the air cells just above the generated ground; the
        /// normal active-cell solver takes over once the chunk is loaded.
        /// </summary>
        private bool SeedStarterWater(ChunkData chunk, Vector3Int chunkCoordinate)
        {
            if (!seedStarterWaterNearSpawn || chunk == null || _terrain == null)
                return false;

            int radius = Mathf.Clamp(starterWaterRadius, 1, 8);
            int centerX = initialSpawnX + starterWaterOffsetX;
            int centerZ = initialSpawnZ + starterWaterOffsetZ;
            Vector3Int origin = chunk.WorldOrigin;
            bool addedWater = false;

            for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int worldX = centerX + dx;
                int worldZ = centerZ + dz;
                int worldY = _terrain.GetSurfaceHeight(worldX, worldZ) + 1;
                Vector3Int waterPosition = new Vector3Int(worldX, worldY, worldZ);

                if (WorldToChunkCoordinate(waterPosition) != chunkCoordinate)
                    continue;

                Vector3Int local = WorldToLocalCoordinate(waterPosition, chunkCoordinate);
                if ((uint)local.y >= VoxelConstants.ChunkSize ||
                    chunk.GetSolidVoxelType(local.x, local.y, local.z) != VoxelType.Air ||
                    chunk.GetWaterAmount(local.x, local.y, local.z) != 0)
                    continue;

                addedWater |= chunk.SetWaterAmount(
                    local.x, local.y, local.z, byte.MaxValue);
            }

            return addedWater;
        }

        /// <summary>
        /// Resolve a neighboring voxel's base hammer state for triangle exposure.
        /// Procedural neighbors are classified from original occupancy even if
        /// their own chunk has already completed exposure rollback. Saved or
        /// player-modified neighbors retain their explicitly stored hammer state.
        /// An unloaded saved chunk is treated as open for this test, conservatively
        /// reverting the current triangle rather than assuming unseen coverage.
        /// </summary>
        private bool TryGetHammerExposureNeighborState(
            Vector3Int worldPosition,
            Vector3Int generatingChunkCoordinate,
            byte[] generatingChunkBaseStates,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Dictionary<Vector3Int, byte> stateCache,
            out VoxelHammerState state)
        {
            state = VoxelHammerState.FullBlock;

            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            if (chunkCoordinate == generatingChunkCoordinate)
            {
                if (!VoxelConstants.IsSolid(sampleWorldVoxel(worldPosition)))
                    return false;

                state = (VoxelHammerState)generatingChunkBaseStates[
                    VoxelConstants.GetIndex(local.x, local.y, local.z)];
                return true;
            }

            if (stateCache.TryGetValue(worldPosition, out byte cachedState))
            {
                if (cachedState == byte.MaxValue)
                    return false;

                state = (VoxelHammerState)cachedState;
                return true;
            }

            VoxelType neighborType;
            VoxelHammerState neighborState;
            if (_chunks.TryGetValue(chunkCoordinate, out ChunkData neighborChunk))
            {
                neighborType = neighborChunk.Get(local.x, local.y, local.z);
                if (!VoxelConstants.IsSolid(neighborType))
                {
                    stateCache[worldPosition] = byte.MaxValue;
                    return false;
                }

                // Loaded neighbors have already resolved their exposed
                // triangles, or retain explicit edited hammer states. Always use
                // the stored final state rather than reconstructing a stale candidate.
                neighborState = neighborChunk.GetHammerState(
                    local.x, local.y, local.z);
            }
            else
            {
                if (_saveStore != null && _saveStore.HasChunk(chunkCoordinate))
                {
                    stateCache[worldPosition] = byte.MaxValue;
                    return false;
                }

                neighborType = sampleWorldVoxel(worldPosition);
                if (!VoxelConstants.IsSolid(neighborType))
                {
                    stateCache[worldPosition] = byte.MaxValue;
                    return false;
                }

                neighborState = ClassifyUnloadedHammerNeighbor(
                    worldPosition, sampleWorldVoxel);
            }

            byte rawState = (byte)neighborState;
            stateCache[worldPosition] = rawState;
            state = neighborState;
            return true;
        }

        /// <summary>
        /// Predicts the resolved state of an unloaded procedural neighbor. It has
        /// no stored hammer byte, so apply the hard rule that a non-surface
        /// triangular face touching Air cannot remain a shaped voxel.
        /// </summary>
        private static VoxelHammerState ClassifyUnloadedHammerNeighbor(
            Vector3Int worldPosition,
            Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            VoxelHammerState state =
                VoxelHammerClassifier.ClassifyBaseState(worldPosition, sampleWorldVoxel);
            if (state == VoxelHammerState.FullBlock)
                return state;

            Vector3Int surfaceDirection =
                VoxelHammerClassifier.IsCeilingFacing(state)
                    ? Vector3Int.down
                    : Vector3Int.up;
            for (int i = 0; i < HammerExposureDirections.Length; i++)
            {
                Vector3Int direction = HammerExposureDirections[i];
                if (direction == surfaceDirection)
                    continue;

                byte face = VoxelHammerClassifier.GetFaceCornerMask(state, direction);
                if (VoxelHammerClassifier.CountFaceCorners(face) != 3)
                    continue;

                if (!VoxelConstants.IsSolid(sampleWorldVoxel(worldPosition + direction)))
                    return VoxelHammerState.FullBlock;
            }

            return state;
        }

        private void UnloadDistantChunks()
        {
            foreach (Vector3Int coordinate in _chunks.Keys)
            {
                if (Mathf.Abs(coordinate.x - _streamCenter.x) <= unloadRadius &&
                    Mathf.Abs(coordinate.z - _streamCenter.z) <= unloadRadius)
                {
                    _deferredChunkUnloads.Remove(coordinate);
                    continue;
                }

                _deferredChunkUnloads.Add(coordinate);
            }
        }

        private void ProcessDeferredChunkUnloads(int budget)
        {
            if (_deferredChunkUnloads.Count == 0 || budget <= 0)
                return;

            _deferredChunkUnloadsScratch.Clear();
            foreach (Vector3Int coordinate in _deferredChunkUnloads)
                _deferredChunkUnloadsScratch.Add(coordinate);

            int processed = 0;
            for (int i = 0; i < _deferredChunkUnloadsScratch.Count && processed < budget; i++)
            {
                Vector3Int coordinate = _deferredChunkUnloadsScratch[i];
                if (!_chunks.ContainsKey(coordinate))
                {
                    _deferredChunkUnloads.Remove(coordinate);
                    continue;
                }

                int dx = Mathf.Abs(coordinate.x - _streamCenter.x);
                int dz = Mathf.Abs(coordinate.z - _streamCenter.z);
                int distance = Mathf.Max(dx, dz);
                if (distance <= unloadRadius)
                {
                    _deferredChunkUnloads.Remove(coordinate);
                    continue;
                }

                bool safelyOutsideView = distance > renderRadiusChunks + 1;
                bool hasLodReplacement = distance > unloadRadius + 1 &&
                    IsChunkCoveredByReadyDistantTile(coordinate);
                if (!safelyOutsideView && !hasLodReplacement)
                    continue;

                _deferredChunkUnloads.Remove(coordinate);
                if (hasLodReplacement)
                    HideFullDetailColumnForLod(coordinate);
                UnloadChunk(coordinate);
                processed++;
            }
        }

        private void HideFullDetailColumnForLod(Vector3Int coordinate)
        {
            Vector2Int column = new Vector2Int(coordinate.x, coordinate.z);
            if (_columnRenderData.TryGetValue(column, out ColumnRenderData combined) &&
                combined.MeshRenderer != null)
            {
                combined.MeshRenderer.enabled = false;
                return;
            }

            if (!_columnChunks.TryGetValue(column, out List<Vector3Int> chunks))
                return;

            for (int i = 0; i < chunks.Count; i++)
            {
                if (_renderData.TryGetValue(chunks[i], out ChunkRenderData render) &&
                    render.MeshRenderer != null)
                    render.MeshRenderer.enabled = false;
            }
        }

        private bool IsChunkCoveredByReadyDistantTile(Vector3Int chunkCoordinate)
        {
            foreach (Vector3Int key in _desiredDistantTiles)
            {
                if (chunkCoordinate.x < key.x ||
                    chunkCoordinate.x >= key.x + key.y ||
                    chunkCoordinate.z < key.z ||
                    chunkCoordinate.z >= key.z + key.y)
                    continue;

                if (!_distantTerrainTiles.TryGetValue(key, out DistantTileRenderData tile) ||
                    tile.MeshFilter == null ||
                    tile.MeshFilter.sharedMesh == null ||
                    tile.MeshFilter.sharedMesh.vertexCount == 0)
                    return false;

                Vector2Int currentCenter = new Vector2Int(_streamCenter.x, _streamCenter.z);
                if (tile.BuildCenter != currentCenter &&
                    (TileTouchesNearBoundary(key, tile.BuildCenter) ||
                     TileTouchesNearBoundary(key, currentCenter)))
                    return false;

                return true;
            }

            return false;
        }

        private void UnloadChunk(Vector3Int coordinate)
        {
            _deferredChunkUnloads.Remove(coordinate);
            if (!_chunks.TryGetValue(coordinate, out ChunkData chunk))
                return;

            ChunkUnloading?.Invoke(chunk);
            _dirtyWaterChunks.Remove(coordinate);

            if (_modifiedChunks.Contains(coordinate))
            {
                _pendingSaves[coordinate] = chunk.CopySnapshotData();
                _modifiedChunks.Remove(coordinate);
            }

            if (_renderData.TryGetValue(coordinate, out ChunkRenderData render))
                DestroyChunkRenderData(coordinate, render);

            _chunks.Remove(coordinate);
            MarkWaterTopologyDirty();
            _chunksWithSavedData.Remove(coordinate);
            _dirtyChunks.Remove(coordinate);
            _priorityDirtyChunks.Remove(coordinate);

            MarkChunkDirty(coordinate + Vector3Int.left);
            MarkChunkDirty(coordinate + Vector3Int.right);
            MarkChunkDirty(coordinate + Vector3Int.up);
            MarkChunkDirty(coordinate + Vector3Int.down);
            MarkChunkDirty(coordinate + new Vector3Int(0, 0, -1));
            MarkChunkDirty(coordinate + new Vector3Int(0, 0, 1));
        }

        private void ProcessDirtyChunks(int budget)
        {
            while (budget-- > 0 && _dirtyChunks.Count > 0)
            {
                Vector3Int coordinate = default;
                foreach (Vector3Int candidate in _dirtyChunks)
                {
                    coordinate = candidate;
                    break;
                }

                _dirtyChunks.Remove(coordinate);
                _priorityDirtyChunks.Remove(coordinate);
                RebuildChunk(coordinate);
            }
        }

        private ChunkRenderData CreateChunkRenderData(Vector3Int coordinate)
        {
            var root = new GameObject($"Chunk_{coordinate.x}_{coordinate.y}_{coordinate.z}");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = coordinate * VoxelConstants.ChunkSize;

            var render = new ChunkRenderData
            {
                Root = root,
                MeshFilter = root.AddComponent<MeshFilter>(),
                MeshRenderer = root.AddComponent<MeshRenderer>()
            };

            // Most generated chunks are dry. Create the water child only when a
            // water voxel is actually present and exposed during a mesh rebuild.
            render.MeshRenderer.sharedMaterials = GetChunkRenderMaterials();
            return render;
        }

        private void DestroyChunkRenderData(Vector3Int coordinate, ChunkRenderData render)
        {
            if (render.MeshCollider != null)
                _activeChunkColliderCount = Math.Max(0, _activeChunkColliderCount - 1);
            if (render.MeshFilter != null && render.MeshFilter.sharedMesh != null)
                Destroy(render.MeshFilter.sharedMesh);
            if (render.WaterMeshFilter != null && render.WaterMeshFilter.sharedMesh != null)
                Destroy(render.WaterMeshFilter.sharedMesh);
            if (render.Root != null)
                Destroy(render.Root);
            _renderData.Remove(coordinate);
            RemoveChunkFromColumn(coordinate);
            if (!_suspendColumnRebuilds)
                _dirtyColumns.Add(new Vector2Int(coordinate.x, coordinate.z));
        }

        private void RebuildChunk(Vector3Int coordinate)
        {
            if (!_chunks.TryGetValue(coordinate, out ChunkData chunk))
                return;
            if (chunk.IsEmpty)
            {
                if (_renderData.TryGetValue(coordinate, out ChunkRenderData emptyRender))
                    DestroyChunkRenderData(coordinate, emptyRender);
                return;
            }
            if (!_renderData.TryGetValue(coordinate, out ChunkRenderData render))
            {
                render = CreateChunkRenderData(coordinate);
                _renderData.Add(coordinate, render);
                AddChunkToColumn(coordinate);
            }
            int lodLevel = GetChunkLodLevel(coordinate);
            render.LodLevel = lodLevel;

            long meshBuildTimer = VoxelWorldDiagnostics.StartTimer();
            render.MeshRenderer.sharedMaterials = GetChunkRenderMaterials();
            Mesh newMesh = _factoryLayerViewActive
                ? ChunkMesher.BuildLayerSlice(chunk, _factoryLayerViewY)
                : ChunkMesher.Build(
                    chunk, GetVoxel, GetHammerState,
                    _terrainTextureArrayMaterial != null, lodLevel);
            VoxelWorldDiagnostics.RecordMeshBuild(
                VoxelWorldDiagnostics.ElapsedMilliseconds(meshBuildTimer),
                ChunkMesher.LastGreedySourceFaces,
                ChunkMesher.LastGreedyQuads,
                ChunkMesher.LastGreedyVerticesSaved,
                ChunkMesher.LastGreedyTrianglesSaved,
                ChunkMesher.LastUsedSolidChunkFastPath);

            Mesh oldMesh = render.MeshFilter.sharedMesh;
            render.MeshFilter.sharedMesh = newMesh;
            ApplyChunkCollider(coordinate, render, newMesh);

            if (oldMesh != null)
                Destroy(oldMesh);

            if (!_suspendColumnRebuilds)
                _dirtyColumns.Add(new Vector2Int(coordinate.x, coordinate.z));

            // Shape and solid edits can change available liquid volume, but the
            // translucent mesh is rebuilt by its own budgeted queue. Do not enqueue
            // dry chunks that have never had a water renderer.
            if (chunk.HasWater ||
                (render.WaterMeshFilter != null && render.WaterMeshFilter.sharedMesh != null))
                MarkWaterChunkDirty(coordinate);
        }


        private void AddChunkToColumn(Vector3Int coordinate)
        {
            Vector2Int column = new Vector2Int(coordinate.x, coordinate.z);
            if (!_columnChunks.TryGetValue(column, out List<Vector3Int> coordinates))
            {
                coordinates = new List<Vector3Int>(Mathf.Max(1, highestChunkY - lowestChunkY + 1));
                _columnChunks.Add(column, coordinates);
            }

            if (!coordinates.Contains(coordinate))
                coordinates.Add(coordinate);
        }

        private void RemoveChunkFromColumn(Vector3Int coordinate)
        {
            Vector2Int column = new Vector2Int(coordinate.x, coordinate.z);
            if (!_columnChunks.TryGetValue(column, out List<Vector3Int> coordinates))
                return;

            coordinates.Remove(coordinate);
            if (coordinates.Count == 0)
                _columnChunks.Remove(column);
        }

        private ColumnRenderData CreateColumnRenderData(Vector2Int column)
        {
            var root = new GameObject($"TerrainColumn_{column.x}_{column.y}");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = new Vector3(
                column.x * VoxelConstants.ChunkSize, 0f,
                column.y * VoxelConstants.ChunkSize);

            var render = new ColumnRenderData
            {
                Root = root,
                MeshFilter = root.AddComponent<MeshFilter>(),
                MeshRenderer = root.AddComponent<MeshRenderer>()
            };
            render.MeshRenderer.sharedMaterial = _terrainTextureArrayMaterial;
            render.MeshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            render.MeshRenderer.receiveShadows = true;
            _columnRenderData.Add(column, render);
            return render;
        }

        private void DestroyColumnRenderData(Vector2Int column, ColumnRenderData render)
        {
            if (render.MeshFilter != null && render.MeshFilter.sharedMesh != null)
                Destroy(render.MeshFilter.sharedMesh);
            if (render.Root != null)
                Destroy(render.Root);
            _columnRenderData.Remove(column);
        }

        /// <summary>
        /// Combines every currently visible vertical chunk mesh in one X/Z column.
        /// The source renderers are disabled, but source MeshFilters remain for edits
        /// and their per-chunk MeshColliders and water children remain independent.
        /// </summary>
        private void RebuildColumnRenderData(Vector2Int column)
        {
            if (!_columnChunks.TryGetValue(column, out List<Vector3Int> coordinates))
            {
                if (_columnRenderData.TryGetValue(column, out ColumnRenderData stale))
                    DestroyColumnRenderData(column, stale);
                return;
            }

            if (_factoryLayerViewActive || _terrainTextureArrayMaterial == null)
            {
                for (int i = 0; i < coordinates.Count; i++)
                {
                    if (_renderData.TryGetValue(coordinates[i], out ChunkRenderData source))
                    {
                        source.MeshRenderer.sharedMaterials = _materials;
                        source.MeshRenderer.enabled = IsWithinRenderRadius(column);
                    }
                }

                if (_columnRenderData.TryGetValue(column, out ColumnRenderData oldColumn))
                    DestroyColumnRenderData(column, oldColumn);
                return;
            }

            long combineTimer = VoxelWorldDiagnostics.StartTimer();
            int combineCount = 0;
            int combinedVertexCount = 0;
            ColumnRenderData columnRender;
            if (!_columnRenderData.TryGetValue(column, out columnRender))
                columnRender = CreateColumnRenderData(column);

            // Count valid source meshes first so the cached CombineInstance array is exact-sized.
            for (int i = 0; i < coordinates.Count; i++)
            {
                if (!_renderData.TryGetValue(coordinates[i], out ChunkRenderData source))
                    continue;
                Mesh sourceMesh = source.MeshFilter != null ? source.MeshFilter.sharedMesh : null;
                if (sourceMesh == null || sourceMesh.vertexCount == 0)
                    continue;

                combineCount++;
                combinedVertexCount += sourceMesh.vertexCount;
            }

            if (combineCount == 0)
            {
                VoxelWorldDiagnostics.RecordColumnCombineMs(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(combineTimer));
                columnRender.MeshRenderer.enabled = false;
                if (columnRender.MeshFilter.sharedMesh != null)
                {
                    Destroy(columnRender.MeshFilter.sharedMesh);
                    columnRender.MeshFilter.sharedMesh = null;
                }
                return;
            }

            if (!_columnCombineScratch.TryGetValue(combineCount, out CombineInstance[] activeCombine))
            {
                activeCombine = new CombineInstance[combineCount];
                _columnCombineScratch.Add(combineCount, activeCombine);
            }

            int combineIndex = 0;
            for (int i = 0; i < coordinates.Count; i++)
            {
                if (!_renderData.TryGetValue(coordinates[i], out ChunkRenderData source))
                    continue;
                Mesh sourceMesh = source.MeshFilter != null ? source.MeshFilter.sharedMesh : null;
                if (sourceMesh == null || sourceMesh.vertexCount == 0)
                    continue;

                source.MeshRenderer.sharedMaterials = _terrainTextureArrayMaterials;
                source.MeshRenderer.enabled = false;
                activeCombine[combineIndex].mesh = sourceMesh;
                activeCombine[combineIndex].subMeshIndex = 0;
                activeCombine[combineIndex].transform =
                    columnRender.Root.transform.worldToLocalMatrix *
                    source.MeshFilter.transform.localToWorldMatrix;
                combineIndex++;
            }

            Mesh combinedMesh = new Mesh
            {
                name = $"TerrainColumnMesh_{column.x}_{column.y}",
                indexFormat = combinedVertexCount > 65535
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };
            combinedMesh.CombineMeshes(activeCombine, true, true, false);
            combinedMesh.RecalculateBounds();

            Mesh previous = columnRender.MeshFilter.sharedMesh;
            columnRender.MeshFilter.sharedMesh = combinedMesh;
            columnRender.MeshRenderer.sharedMaterial = _terrainTextureArrayMaterial;
            columnRender.MeshRenderer.enabled = IsWithinRenderRadius(column);
            if (previous != null)
                Destroy(previous);

            VoxelWorldDiagnostics.RecordColumnCombineMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(combineTimer));
        }

        private void RebuildAllColumnRenderData()
        {
            _dirtyColumns.Clear();
            _columnCoordinatesScratch.Clear();
            foreach (Vector2Int column in _columnChunks.Keys)
                _columnCoordinatesScratch.Add(column);

            for (int i = 0; i < _columnCoordinatesScratch.Count; i++)
                RebuildColumnRenderData(_columnCoordinatesScratch[i]);
        }

        private void ProcessDirtyColumnRenderRebuilds(int budget)
        {
            if (_suspendColumnRebuilds || budget <= 0 || _dirtyColumns.Count == 0)
                return;
            float workStart = Time.realtimeSinceStartup;
            int rebuilt = 0;
            while (rebuilt < budget && _dirtyColumns.Count > 0)
            {
                Vector2Int column = default;
                if (!TryGetPriorityDirtyColumn(out column))
                {
                    foreach (Vector2Int candidate in _dirtyColumns)
                    {
                        column = candidate;
                        break;
                    }
                }

                _dirtyColumns.Remove(column);
                RebuildColumnRenderData(column);
                rebuilt++;
                if ((Time.realtimeSinceStartup - workStart) * 1000f >=
                    chunkWorkBudgetMilliseconds)
                    break;
            }
        }

        private bool TryGetPriorityDirtyColumn(out Vector2Int selected)
        {
            selected = default;
            bool found = false;
            int bestDistance = int.MaxValue;
            foreach (Vector2Int candidate in _dirtyColumns)
            {
                int dx = candidate.x - _streamCenter.x;
                int dz = candidate.y - _streamCenter.z;
                if (Mathf.Abs(dx) > 1 || Mathf.Abs(dz) > 1)
                    continue;

                int distance = dx * dx + dz * dz;
                if (!found || distance < bestDistance)
                {
                    selected = candidate;
                    bestDistance = distance;
                    found = true;
                }
            }

            return found;
        }

        private bool ShouldHaveChunkCollider(Vector3Int coordinate) =>
            GetChunkLodLevel(coordinate) == 0 &&
            Mathf.Abs(coordinate.x - _streamCenter.x) <= collisionRadiusChunks &&
            Mathf.Abs(coordinate.z - _streamCenter.z) <= collisionRadiusChunks;

        private void ApplyChunkCollider(
            Vector3Int coordinate, ChunkRenderData render, Mesh mesh)
        {
            long colliderTimer = VoxelWorldDiagnostics.StartTimer();
            bool shouldHaveCollider = ShouldHaveChunkCollider(coordinate) &&
                render.LodLevel == 0 && mesh != null && mesh.vertexCount > 0;
            if (!shouldHaveCollider)
            {
                if (render.MeshCollider != null)
                {
                    render.MeshCollider.sharedMesh = null;
                    Destroy(render.MeshCollider);
                    render.MeshCollider = null;
                    _activeChunkColliderCount = Math.Max(0, _activeChunkColliderCount - 1);
                }
                VoxelWorldDiagnostics.RecordColliderUpdateMs(
                    VoxelWorldDiagnostics.ElapsedMilliseconds(colliderTimer));
                return;
            }

            if (render.MeshCollider == null)
            {
                render.MeshCollider = render.Root.AddComponent<MeshCollider>();
                _activeChunkColliderCount++;
            }

            if (render.MeshCollider.sharedMesh != mesh)
            {
                render.MeshCollider.sharedMesh = null;
                render.MeshCollider.sharedMesh = mesh;
            }

            VoxelWorldDiagnostics.RecordColliderUpdateMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(colliderTimer));
        }

        private void RefreshDistantTerrainAssignments()
        {
            Vector2Int currentCenter = new Vector2Int(
                _streamCenter.x, _streamCenter.z);
            _distantAssignmentCenterChanged =
                _hasLastDistantAssignmentCenter &&
                (_lastDistantAssignmentCenter != currentCenter);
            _previousDistantAssignmentCenter = _lastDistantAssignmentCenter;

            // Snapshot which tiles currently contribute visible LOD coverage before
            // changing the desired quadtree. Hidden pending replacements never become
            // fallbacks on a later rapid player move.
            foreach (KeyValuePair<Vector3Int, DistantTileRenderData> pair
                in _distantTerrainTiles)
            {
                if (_desiredDistantTiles.Contains(pair.Key))
                    pair.Value.FallbackVisible =
                        pair.Value.FallbackVisible &&
                        pair.Value.MeshFilter != null &&
                        pair.Value.MeshFilter.sharedMesh != null;
            }

            _desiredDistantTiles.Clear();
            _priorityDistantTileQueue.Clear();
            _distantTileQueue.Clear();
            _priorityMissingDistantTilesScratch.Clear();
            _missingDistantTilesScratch.Clear();

            int minRootX = Mathf.FloorToInt(
                (_streamCenter.x - renderRadiusChunks) /
                (float)DistantRootTileSizeChunks);
            int maxRootX = Mathf.FloorToInt(
                (_streamCenter.x + renderRadiusChunks) /
                (float)DistantRootTileSizeChunks);
            int minRootZ = Mathf.FloorToInt(
                (_streamCenter.z - renderRadiusChunks) /
                (float)DistantRootTileSizeChunks);
            int maxRootZ = Mathf.FloorToInt(
                (_streamCenter.z + renderRadiusChunks) /
                (float)DistantRootTileSizeChunks);

            for (int rootZ = minRootZ; rootZ <= maxRootZ; rootZ++)
            for (int rootX = minRootX; rootX <= maxRootX; rootX++)
            {
                AddDistantTileNode(
                    rootX * DistantRootTileSizeChunks,
                    rootZ * DistantRootTileSizeChunks,
                    DistantRootTileSizeChunks);
            }

            // Keep the previous LOD tree visible as a fallback. The visibility pass
            // retires obsolete tiles only after every overlapping replacement is ready.
            _distantTileVisibilityDirty = true;

            _priorityMissingDistantTilesScratch.Sort(CompareDistantTilePriority);
            for (int i = 0; i < _priorityMissingDistantTilesScratch.Count; i++)
                _priorityDistantTileQueue.Enqueue(
                    _priorityMissingDistantTilesScratch[i]);

            _missingDistantTilesScratch.Sort(CompareDistantTilePriority);
            for (int i = 0; i < _missingDistantTilesScratch.Count; i++)
                _distantTileQueue.Enqueue(_missingDistantTilesScratch[i]);

            _lastDistantAssignmentCenter = currentCenter;
            _hasLastDistantAssignmentCenter = true;
            _distantAssignmentCenterChanged = false;
            _distantTileVisibilityDirty = true;
        }

        /// <summary>
        /// Recursively subdivides broad distant regions only where a finer ring is
        /// needed. Each leaf uses one LOD level across the entire region.
        /// </summary>
        private void AddDistantTileNode(
            int originChunkX, int originChunkZ, int tileSizeChunks)
        {
            int minDx = DistanceToInterval(
                _streamCenter.x, originChunkX,
                originChunkX + tileSizeChunks - 1);
            int minDz = DistanceToInterval(
                _streamCenter.z, originChunkZ,
                originChunkZ + tileSizeChunks - 1);
            int minimumDistance = Mathf.Max(minDx, minDz);
            if (minimumDistance > renderRadiusChunks)
                return;

            int lod = GetDistantLodLevelForChunkDistance(minimumDistance);
            int maximumTileSize = DistantMinimumTileSizeChunks << (lod - 1);
            if (tileSizeChunks > maximumTileSize)
            {
                int half = tileSizeChunks / 2;
                AddDistantTileNode(originChunkX, originChunkZ, half);
                AddDistantTileNode(originChunkX + half, originChunkZ, half);
                AddDistantTileNode(originChunkX, originChunkZ + half, half);
                AddDistantTileNode(originChunkX + half, originChunkZ + half, half);
                return;
            }

            Vector3Int key = new Vector3Int(
                originChunkX, tileSizeChunks, originChunkZ);
            _desiredDistantTiles.Add(key);

            bool touchesCurrentNearBoundary =
                TileTouchesNearBoundary(key, new Vector2Int(
                    _streamCenter.x, _streamCenter.z));
            bool touchesPreviousNearBoundary =
                _distantAssignmentCenterChanged &&
                TileTouchesNearBoundary(key, _previousDistantAssignmentCenter);
            bool hasExistingTile = _distantTerrainTiles.TryGetValue(
                key, out DistantTileRenderData existing);
            bool staleCutoutFromOlderCenter =
                hasExistingTile &&
                existing.BuildCenter != new Vector2Int(_streamCenter.x, _streamCenter.z) &&
                TileTouchesNearBoundary(key, existing.BuildCenter);
            bool needsNearRefresh =
                touchesCurrentNearBoundary ||
                touchesPreviousNearBoundary ||
                staleCutoutFromOlderCenter;
            bool hasEditChanges = _dirtyDistantTiles.Contains(key);

            bool missingOrDifferentLod = !hasExistingTile || existing.LodLevel != lod;

            // The mesher clips cells against the player-centered near radius.
            // Any tile that crossed or borders that moving cutout must be rebuilt,
            // even when its coarse LOD number has not changed.
            bool alreadyBuildingThisBoundary =
                _activeDistantTileBuild != null &&
                _activeDistantTileKey == key &&
                _activeDistantTileBuildIsPriority &&
                _activeDistantTileBuildCenter == new Vector2Int(_streamCenter.x,_streamCenter.z);
            if ((needsNearRefresh || hasEditChanges) && !alreadyBuildingThisBoundary)
                _priorityMissingDistantTilesScratch.Add(key);
            else if (!needsNearRefresh && !hasEditChanges && missingOrDifferentLod)
                _missingDistantTilesScratch.Add(key);
        }

        private bool TileTouchesNearBoundary(Vector3Int tile, Vector2Int center)
        {
            int minDx = DistanceToInterval(center.x, tile.x, tile.x + tile.y - 1);
            int minDz = DistanceToInterval(center.y, tile.z, tile.z + tile.y - 1);
            int minimumDistance = Mathf.Max(minDx, minDz);

            int maxDx = Mathf.Max(
                Mathf.Abs(tile.x - center.x),
                Mathf.Abs(tile.x + tile.y - 1 - center.x));
            int maxDz = Mathf.Max(
                Mathf.Abs(tile.z - center.y),
                Mathf.Abs(tile.z + tile.y - 1 - center.y));
            int maximumDistance = Mathf.Max(maxDx, maxDz);

            return minimumDistance <= unloadRadius &&
                   maximumDistance > unloadRadius;
        }

        private int GetDistantLodLevelForChunkDistance(int distance)
        {
            // Radii are relative to the native 11x11 chunk radius:
            // LOD1 +10, LOD2 +10, LOD3 +20, LOD4 +20, LOD5 +30, LOD6 to view edge.
            int near = unloadRadius;
            if (distance <= near + 10) return 1;
            if (distance <= near + 20) return 2;
            if (distance <= near + 40) return 3;
            if (distance <= near + 60) return 4;
            if (distance <= near + 90) return 5;
            return 6;
        }

        private static int DistanceToInterval(int value, int minimum, int maximum)
        {
            if (value < minimum) return minimum - value;
            if (value > maximum) return value - maximum;
            return 0;
        }

        private int CompareDistantTilePriority(Vector3Int a, Vector3Int b)
        {
            int aDistance = Mathf.Max(
                DistanceToInterval(_streamCenter.x, a.x, a.x + a.y - 1),
                DistanceToInterval(_streamCenter.z, a.z, a.z + a.y - 1));
            int bDistance = Mathf.Max(
                DistanceToInterval(_streamCenter.x, b.x, b.x + b.y - 1),
                DistanceToInterval(_streamCenter.z, b.z, b.z + b.y - 1));
            int distanceCompare = aDistance.CompareTo(bDistance);
            return distanceCompare != 0 ? distanceCompare : a.y.CompareTo(b.y);
        }

        private int GetDistantTileLodLevel(Vector3Int tile)
        {
            int minDx = DistanceToInterval(
                _streamCenter.x, tile.x, tile.x + tile.y - 1);
            int minDz = DistanceToInterval(
                _streamCenter.z, tile.z, tile.z + tile.y - 1);
            return GetDistantLodLevelForChunkDistance(Mathf.Max(minDx, minDz));
        }

        private const int PriorityDistantTileBuildsPerFrame = 2;

        private void ProcessDistantTileQueue()
        {
            Vector2Int currentBuildCenter = new Vector2Int(_streamCenter.x, _streamCenter.z);
            bool activeNearBoundaryIsStale =
                _activeDistantTileBuild != null &&
                _activeDistantTileBuildCenter != currentBuildCenter &&
                TileTouchesNearBoundary(_activeDistantTileKey, currentBuildCenter);
            if (_activeDistantTileBuild != null &&
                (!_desiredDistantTiles.Contains(_activeDistantTileKey) ||
                 activeNearBoundaryIsStale ||
                 (!_activeDistantTileBuildIsPriority &&
                  _priorityDistantTileQueue.Count > 0)))
            {
                Vector3Int interrupted = _activeDistantTileKey;
                bool desired = _desiredDistantTiles.Contains(interrupted);
                bool alreadyPriority = QueueContainsDistantTile(
                    _priorityDistantTileQueue, interrupted);
                CancelActiveDistantTileBuild();
                if (desired && !alreadyPriority &&
                    !QueueContainsDistantTile(_distantTileQueue, interrupted))
                    _distantTileQueue.Enqueue(interrupted);
            }

            if (_activeDistantTileBuild == null)
                StartNextDistantTileBuild();
            if (_activeDistantTileBuild == null)
            {
                LastDistantTileBuildMilliseconds = 0f;
                return;
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            DistantTerrainMesher.BuildJob job = _activeDistantTileBuild;
            Vector3Int key = _activeDistantTileKey;
            bool completed = DistantTerrainMesher.StepBuild(
                job, distantTileWorkItemsPerFrame,
                distantTileWorkBudgetMilliseconds);
            LastDistantTileBuildMilliseconds =
                (System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                (1000f / System.Diagnostics.Stopwatch.Frequency);
            if (!completed) return;

            Mesh mesh = job.Result;
            Vector2Int completedBuildCenter = _activeDistantTileBuildCenter;
            _activeDistantTileBuild = null;
            _activeDistantTileBuildIsPriority = false;
            if (_desiredDistantTiles.Contains(key))
                ApplyDistantTileMesh(
                    key, mesh, GetDistantTileLodLevel(key), completedBuildCenter);
            else if (mesh != null)
                Destroy(mesh);
        }

        private void StartNextDistantTileBuild()
        {
            while (_priorityDistantTileQueue.Count > 0 || _distantTileQueue.Count > 0)
            {
                bool priority = _priorityDistantTileQueue.Count > 0;
                Queue<Vector3Int> queue = priority
                    ? _priorityDistantTileQueue : _distantTileQueue;
                Vector3Int key = queue.Dequeue();
                if (!_desiredDistantTiles.Contains(key)) continue;

                int lod = GetDistantTileLodLevel(key);
                int size = key.y * VoxelConstants.ChunkSize;
                int originX = key.x * VoxelConstants.ChunkSize;
                int originZ = key.z * VoxelConstants.ChunkSize;
                Vector2Int center = new Vector2Int(_streamCenter.x,_streamCenter.z);
                _distantSurfaceOverridesScratch.Clear();
                int tileMaxX = originX + size;
                int tileMaxZ = originZ + size;
                foreach (KeyValuePair<Vector2Int, DistantSurfaceOverrideData> edit
                    in _distantSurfaceOverrides)
                {
                    if (edit.Key.x < originX || edit.Key.x >= tileMaxX ||
                        edit.Key.y < originZ || edit.Key.y >= tileMaxZ ||
                        edit.Value.SurfaceY <= edit.Value.BaseSurfaceY)
                        continue;

                    _distantSurfaceOverridesScratch.Add(
                        new DistantTerrainMesher.SurfaceOverride(
                            edit.Key.x, edit.Key.y,
                            edit.Value.BaseSurfaceY, edit.Value.SurfaceY,
                            ChunkMesher.GetMaterialIndex(edit.Value.Type)));
                }

                DistantTerrainMesher.SurfaceOverride[] editSnapshot =
                    _distantSurfaceOverridesScratch.ToArray();
                DistantTerrainMesher.BuildJob job = DistantTerrainMesher.BeginBuild(
                    originX,originZ,size,1<<lod,center,unloadRadius,
                    renderRadiusChunks,SampleDistantColumnProfile,SampleDistantVoxel,
                    editSnapshot, _terrainTextureArrayMaterial != null);
                if(job==null)continue;

                _activeDistantTileBuild=job;
                _activeDistantTileKey=key;
                _activeDistantTileBuildCenter=center;
                _activeDistantTileBuildIsPriority=priority;
                return;
            }
        }

        private void ApplyDistantTileMesh(
            Vector3Int key, Mesh mesh, int lod, Vector2Int buildCenter)
        {
            int originX=key.x*VoxelConstants.ChunkSize;
            int originZ=key.z*VoxelConstants.ChunkSize;
            if(!_distantTerrainTiles.TryGetValue(key,out DistantTileRenderData tile))
            {
                var root=new GameObject($"DistantTerrain_{key.x}_{key.z}_S{key.y}");
                root.transform.SetParent(transform,false);
                root.transform.localPosition=new Vector3(originX,0f,originZ);
                tile=new DistantTileRenderData
                {
                    Root=root,
                    MeshFilter=root.AddComponent<MeshFilter>(),
                    MeshRenderer=root.AddComponent<MeshRenderer>(),
                    LodLevel=lod,
                    BuildCenter=buildCenter
                };
                tile.MeshRenderer.shadowCastingMode=
                    UnityEngine.Rendering.ShadowCastingMode.Off;
                tile.MeshRenderer.receiveShadows=false;
                _distantTerrainTiles.Add(key,tile);
            }

            Mesh previous=tile.MeshFilter.sharedMesh;
            tile.MeshFilter.sharedMesh=mesh;
            tile.LodLevel=lod;
            tile.BuildCenter=buildCenter;
            tile.BuildReady=true;
            _dirtyDistantTiles.Remove(key);
            _distantTileVisibilityDirty=true;
            if(_terrainTextureArrayMaterial!=null)
                tile.MeshRenderer.sharedMaterial=_terrainTextureArrayMaterial;
            else
                tile.MeshRenderer.sharedMaterials=_materials;
            tile.MeshRenderer.enabled=mesh!=null&&!_factoryLayerViewActive;
            if(previous!=null)Destroy(previous);
        }

        private void CancelActiveDistantTileBuild()
        {
            if(_activeDistantTileBuild!=null)
                DistantTerrainMesher.CancelBuild(_activeDistantTileBuild);
            _activeDistantTileBuild=null;
            _activeDistantTileBuildIsPriority=false;
        }

        private static bool QueueContainsDistantTile(
            Queue<Vector3Int> queue,Vector3Int key)
        {
            foreach(Vector3Int queued in queue)
                if(queued==key)return true;
            return false;
        }



        private ColumnProfile SampleDistantColumnProfile(int worldX, int worldZ)
        {
            if (_terrain == null)
                return default;

            ColumnProfile profile = _terrain.GetColumnProfile(worldX, worldZ);
            if (!_distantSurfaceOverrides.TryGetValue(
                    new Vector2Int(worldX, worldZ), out DistantSurfaceOverrideData edit))
                return profile;

            return new ColumnProfile(
                profile.Biome, edit.SurfaceY, edit.SurfaceY,
                0f, 0f, 0f, 0f, 0f, false, false);
        }

        private VoxelType SampleDistantVoxel(
            int worldX, int worldY, int worldZ, ColumnProfile profile)
        {
            if (_terrain == null)
                return VoxelType.Air;

            if (_distantSurfaceOverrides.TryGetValue(
                    new Vector2Int(worldX, worldZ), out DistantSurfaceOverrideData edit) &&
                worldY == edit.SurfaceY)
                return edit.Type;

            Vector3Int worldPosition = new Vector3Int(worldX, worldY, worldZ);
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
            {
                Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
                return chunk.Get(local.x, local.y, local.z);
            }

            return _terrain.SampleAtColumnProfile(worldX, worldY, worldZ, profile);
        }

        private void RefreshDistantSurfaceOverride(int worldX, int worldZ)
        {
            if (_terrain == null)
                return;

            ColumnProfile baseProfile = _terrain.GetColumnProfile(worldX, worldZ);
            int minimumY = lowestChunkY * VoxelConstants.ChunkSize;
            int maximumY = highestChunkY * VoxelConstants.ChunkSize +
                           VoxelConstants.ChunkSize - 1;
            int surfaceY = int.MinValue;
            VoxelType surfaceType = VoxelType.Air;

            for (int y = maximumY; y >= minimumY; y--)
            {
                Vector3Int worldPosition = new Vector3Int(worldX, y, worldZ);
                Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
                VoxelType type;
                if (_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                {
                    Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
                    type = chunk.Get(local.x, local.y, local.z);
                }
                else
                {
                    type = _terrain.SampleAtColumnProfile(
                        worldX, y, worldZ, baseProfile);
                }

                if (!VoxelConstants.IsSolid(type))
                    continue;

                surfaceY = y;
                surfaceType = type;
                break;
            }

            Vector2Int key = new Vector2Int(worldX, worldZ);
            if (surfaceY == int.MinValue)
            {
                _distantSurfaceOverrides.Remove(key);
                return;
            }

            VoxelType generatedType = _terrain.SampleAtColumnProfile(
                worldX, baseProfile.HighestSolidHeight, worldZ, baseProfile);
            if (surfaceY == baseProfile.HighestSolidHeight &&
                surfaceType == generatedType)
                _distantSurfaceOverrides.Remove(key);
            else
                _distantSurfaceOverrides[key] = new DistantSurfaceOverrideData(
                    baseProfile.HighestSolidHeight, surfaceY, surfaceType);
        }

        private void MarkDistantTileDirtyForChunk(Vector3Int chunkCoordinate)
        {
            int distance = Mathf.Max(
                Mathf.Abs(chunkCoordinate.x - _streamCenter.x),
                Mathf.Abs(chunkCoordinate.z - _streamCenter.z));
            if (distance <= unloadRadius)
                return;

            foreach (Vector3Int key in _desiredDistantTiles)
            {
                if (chunkCoordinate.x < key.x ||
                    chunkCoordinate.x >= key.x + key.y ||
                    chunkCoordinate.z < key.z ||
                    chunkCoordinate.z >= key.z + key.y)
                    continue;

                _dirtyDistantTiles.Add(key);
                if (_activeDistantTileBuild != null &&
                    _activeDistantTileKey == key)
                    CancelActiveDistantTileBuild();

                if (!QueueContainsDistantTile(_priorityDistantTileQueue, key))
                    _priorityDistantTileQueue.Enqueue(key);
                break;
            }
        }

        private void DestroyDistantTile(Vector3Int key)
        {
            if (!_distantTerrainTiles.TryGetValue(key, out DistantTileRenderData tile))
                return;
            if (tile.MeshFilter != null && tile.MeshFilter.sharedMesh != null)
                Destroy(tile.MeshFilter.sharedMesh);
            if (tile.Root != null)
                Destroy(tile.Root);
            _distantTerrainTiles.Remove(key);
        }

        private bool IsDistantTileReadyForCurrentAssignment(Vector3Int key)
        {
            if (!_desiredDistantTiles.Contains(key) ||
                _dirtyDistantTiles.Contains(key) ||
                !_distantTerrainTiles.TryGetValue(key, out DistantTileRenderData tile) ||
                !tile.BuildReady ||
                tile.LodLevel != GetDistantTileLodLevel(key))
                return false;

            Vector2Int currentCenter = new Vector2Int(_streamCenter.x, _streamCenter.z);
            return tile.BuildCenter == currentCenter ||
                   (!TileTouchesNearBoundary(key, tile.BuildCenter) &&
                    !TileTouchesNearBoundary(key, currentCenter));
        }

        private static void AddDistantTileMicroCells(
            Dictionary<Vector2Int, Vector3Int> coverage, Vector3Int tile)
        {
            int step = DistantMinimumTileSizeChunks;
            int maxX = tile.x + tile.y;
            int maxZ = tile.z + tile.y;
            for (int z = tile.z; z < maxZ; z += step)
            for (int x = tile.x; x < maxX; x += step)
                coverage[new Vector2Int(x, z)] = tile;
        }

        private void AddPendingFallbackMicroCells(Vector3Int tile)
        {
            int step = DistantMinimumTileSizeChunks;
            int maxX = tile.x + tile.y;
            int maxZ = tile.z + tile.y;
            for (int z = tile.z; z < maxZ; z += step)
            for (int x = tile.x; x < maxX; x += step)
            {
                Vector2Int cell = new Vector2Int(x, z);
                if (_pendingFallbackCountByMicroCell.TryGetValue(cell, out int count))
                    _pendingFallbackCountByMicroCell[cell] = count + 1;
                else
                    _pendingFallbackCountByMicroCell.Add(cell, 1);
            }
        }

        private bool HasPendingFallbackOverlap(Vector3Int tile)
        {
            int step = DistantMinimumTileSizeChunks;
            int maxX = tile.x + tile.y;
            int maxZ = tile.z + tile.y;
            for (int z = tile.z; z < maxZ; z += step)
            for (int x = tile.x; x < maxX; x += step)
            {
                if (_pendingFallbackCountByMicroCell.ContainsKey(new Vector2Int(x, z)))
                    return true;
            }
            return false;
        }

        private void RefreshDistantTileVisibility()
        {
            _distantTilesToRemoveScratch.Clear();
            _distantTilesToRetireSetScratch.Clear();
            _desiredDistantTileByMicroCell.Clear();
            _pendingFallbackCountByMicroCell.Clear();
            _pendingDistantTileHandoffs = 0;

            // Quadtree tiles are aligned powers of two, so each tile is an exact
            // union of 16-chunk microcells. Index the active tree once; overlap
            // queries then touch only cells covered by the tile being checked.
            foreach (Vector3Int desiredKey in _desiredDistantTiles)
                AddDistantTileMicroCells(_desiredDistantTileByMicroCell, desiredKey);

            // An obsolete tile stays as fallback until every desired tile replacing
            // any part of its footprint has finished building.
            foreach (KeyValuePair<Vector3Int, DistantTileRenderData> pair
                in _distantTerrainTiles)
            {
                Vector3Int oldKey = pair.Key;
                if (_desiredDistantTiles.Contains(oldKey))
                    continue;

                bool hasReplacement = false;
                bool allReplacementsReady = true;
                _checkedDesiredDistantTilesScratch.Clear();

                int step = DistantMinimumTileSizeChunks;
                int maxX = oldKey.x + oldKey.y;
                int maxZ = oldKey.z + oldKey.y;
                for (int z = oldKey.z; z < maxZ && allReplacementsReady; z += step)
                for (int x = oldKey.x; x < maxX; x += step)
                {
                    if (!_desiredDistantTileByMicroCell.TryGetValue(
                            new Vector2Int(x, z), out Vector3Int desiredKey))
                        continue;

                    hasReplacement = true;
                    if (_checkedDesiredDistantTilesScratch.Add(desiredKey) &&
                        !IsDistantTileReadyForCurrentAssignment(desiredKey))
                    {
                        allReplacementsReady = false;
                        break;
                    }
                }

                if (!hasReplacement || allReplacementsReady)
                {
                    _distantTilesToRemoveScratch.Add(oldKey);
                    _distantTilesToRetireSetScratch.Add(oldKey);
                }
                else
                {
                    _pendingDistantTileHandoffs++;
                    AddPendingFallbackMicroCells(oldKey);
                }
            }

            // Hide retiring fallbacks first. New tiles remain hidden while any
            // still-pending fallback overlaps them, avoiding mixed-LOD z-fighting.
            for (int i = 0; i < _distantTilesToRemoveScratch.Count; i++)
            {
                if (_distantTerrainTiles.TryGetValue(
                        _distantTilesToRemoveScratch[i], out DistantTileRenderData retiring) &&
                    retiring.MeshRenderer != null)
                    retiring.MeshRenderer.enabled = false;
            }

            foreach (KeyValuePair<Vector3Int, DistantTileRenderData> pair
                in _distantTerrainTiles)
            {
                Vector3Int key = pair.Key;
                DistantTileRenderData tile = pair.Value;
                if (tile.MeshRenderer == null)
                    continue;

                if (!_desiredDistantTiles.Contains(key))
                {
                    bool retiring = _distantTilesToRetireSetScratch.Contains(key);
                    if (retiring)
                        tile.FallbackVisible = false;
                    tile.MeshRenderer.enabled =
                        !retiring && tile.FallbackVisible &&
                        !_factoryLayerViewActive &&
                        tile.MeshFilter != null && tile.MeshFilter.sharedMesh != null;
                    continue;
                }

                bool blockedByFallback = HasPendingFallbackOverlap(key);
                tile.FallbackVisible =
                    !blockedByFallback &&
                    tile.MeshFilter != null &&
                    tile.MeshFilter.sharedMesh != null;
                tile.MeshRenderer.enabled =
                    tile.FallbackVisible && !_factoryLayerViewActive;
            }

            // Enable replacements and disable old geometry in the same frame.
            for (int i = 0; i < _distantTilesToRemoveScratch.Count; i++)
                DestroyDistantTile(_distantTilesToRemoveScratch[i]);

            _distantTileVisibilityDirty = false;
        }

        private void UpdateChunkCollisionRange(
            Vector3Int previousCenter, Vector3Int currentCenter)
        {
            long rangeTimer = VoxelWorldDiagnostics.StartTimer();
            int radius = collisionRadiusChunks;

            // Re-evaluate the old collision square so chunks leaving it lose their
            // colliders. Newly entering columns are handled by the second pass.
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
                UpdateChunkCollisionColumn(
                    previousCenter.x + x, previousCenter.z + z);

            // Only visit the part of the new square that was not already covered by
            // the old square. This avoids scanning every loaded/rendered chunk on a
            // one-chunk player move.
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            {
                int chunkX = currentCenter.x + x;
                int chunkZ = currentCenter.z + z;
                if (Mathf.Abs(chunkX - previousCenter.x) <= radius &&
                    Mathf.Abs(chunkZ - previousCenter.z) <= radius)
                    continue;

                UpdateChunkCollisionColumn(chunkX, chunkZ);
            }

            VoxelWorldDiagnostics.RecordCollisionRangeMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(rangeTimer));
        }

        private void UpdateChunkCollisionColumn(int chunkX, int chunkZ)
        {
            for (int y = highestChunkY; y >= lowestChunkY; y--)
            {
                Vector3Int coordinate = new Vector3Int(chunkX, y, chunkZ);
                if (!_renderData.TryGetValue(coordinate, out ChunkRenderData render))
                    continue;

                Mesh mesh = render.MeshFilter != null
                    ? render.MeshFilter.sharedMesh : null;
                ApplyChunkCollider(coordinate, render, mesh);
            }
        }

        private void ProcessWaterWork()
        {
            if (_waterTopologyDirty)
                RebuildWaterTopologyAndLedger();

            ProcessDirtyWaterMeshes(maxWaterMeshRebuildsPerFrame);
            VoxelWorldDiagnostics.RecordWaterSimulation(
                0, 0, 0, 0f, _dirtyWaterChunks.Count);
            if (!_waterLedger.IsConserved)
                Debug.LogError(
                    "Project Reclaim: water conservation audit failed by " +
                    _waterLedger.ConservationErrorUnits + " fixed-point units.", this);
            VoxelWorldDiagnostics.RecordWaterLedger(
                _waterLedger.AccountCount, _waterLedger.ReservoirCount,
                _waterLedger.PendingOverflowCount, _waterLedger.TotalStoredUnits,
                _waterLedger.ConservationErrorUnits);
        }

        private void RebuildWaterTopologyAndLedger()
        {
            long timer = VoxelWorldDiagnostics.StartTimer();
            _waterTopology.Rebuild(_chunks.Values, IsWaterTopologySeed);
            _waterLedger.RebuildFromTopology(
                _waterTopology, GetLegacyWaterAmount, IsChunkLoadedAt);

            // A blocked full cell creates overflow. Rebuild once with its adjacent
            // dry cells as candidate storage before retrying the pending volume.
            if (_waterLedger.PendingOverflowCount > 0)
            {
                _waterTopology.Rebuild(_chunks.Values, IsWaterTopologySeed);
                _waterLedger.RebuildFromTopology(
                    _waterTopology, GetLegacyWaterAmount, IsChunkLoadedAt);
            }
            _waterLedger.RetryPendingOverflow(_waterTopology);

            foreach (KeyValuePair<Vector3Int, ChunkData> entry in _chunks)
            {
                ChunkData chunk = entry.Value;
                bool hadLegacy = chunk.ClearLegacyWaterAmounts();
                chunk.SetDerivedWaterCellCount(_waterLedger.GetChunkWaterCellCount(chunk));
                if (hadLegacy) _modifiedChunks.Add(entry.Key);
                if (chunk.HasWater) MarkWaterChunkDirty(entry.Key);
            }

            _waterLedgerDirty = true;
            VoxelWorldDiagnostics.RecordWaterTopology(
                _waterTopology.CellCount, _waterTopology.RegionCount,
                _waterTopology.OpeningCount, _waterTopology.MergeNodeCount,
                VoxelWorldDiagnostics.ElapsedMilliseconds(timer));
            _waterTopologyDirty = false;
        }

        private void PersistWaterLedgerIfDirty()
        {
            if (!_waterLedgerDirty || _saveStore == null) return;
            try
            {
                _saveStore.SaveWaterLedger(_waterLedger.Serialize());
                _waterLedgerDirty = false;
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    $"Project Reclaim: failed to save water ledger: {exception.Message}", this);
            }
        }

        private void MarkWaterTopologyDirty()
        {
            _waterTopologyDirty = true;
        }

        private void MarkWaterMeshDirty(Vector3Int worldPosition)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            MarkWaterChunkDirty(chunkCoordinate);

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            if (local.x == 0) MarkWaterChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1) MarkWaterChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkWaterChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1) MarkWaterChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0) MarkWaterChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1) MarkWaterChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
        }

        private void MarkWaterChunkDirty(Vector3Int coordinate)
        {
            if (_chunks.ContainsKey(coordinate))
                _dirtyWaterChunks.Add(coordinate);
        }

        private void MarkWaterNeighborhoodDirty(Vector3Int position)
        {
            if (GetWaterAmount(position) > 0)
                MarkWaterMeshDirty(position);

            for (int i = 0; i < FluidEditDisplacementDirections.Length; i++)
            {
                Vector3Int neighbor = position + FluidEditDisplacementDirections[i];
                if (GetWaterAmount(neighbor) > 0)
                    MarkWaterMeshDirty(neighbor);
            }
        }

        private void ProcessDirtyWaterMeshes(int budget)
        {
            while (budget-- > 0 && _dirtyWaterChunks.Count > 0)
            {
                Vector3Int coordinate = default;
                foreach (Vector3Int candidate in _dirtyWaterChunks)
                {
                    coordinate = candidate;
                    break;
                }

                _dirtyWaterChunks.Remove(coordinate);
                RebuildWaterChunk(coordinate);
            }
        }

        private void RebuildWaterChunk(Vector3Int coordinate)
        {
            if (!_chunks.TryGetValue(coordinate, out ChunkData chunk))
                return;

            if (chunk.IsEmpty)
            {
                if (_renderData.TryGetValue(coordinate, out ChunkRenderData emptyRender))
                    DestroyChunkRenderData(coordinate, emptyRender);
                return;
            }

            if (!_renderData.TryGetValue(coordinate, out ChunkRenderData render))
            {
                render = CreateChunkRenderData(coordinate);
                _renderData.Add(coordinate, render);
                AddChunkToColumn(coordinate);
                if (!_suspendColumnRebuilds)
                    _dirtyColumns.Add(new Vector2Int(coordinate.x, coordinate.z));
            }

            if (_factoryLayerViewActive)
            {
                if (render.WaterMeshRenderer != null)
                    render.WaterMeshRenderer.enabled = false;
                return;
            }

            Mesh newWaterMesh = _waterLedger.GetChunkWaterCellCount(chunk) > 0
                ? ChunkMesher.BuildWater(chunk, GetVoxel, GetHammerState, GetWaterAmount)
                : null;
            Mesh oldWaterMesh = render.WaterMeshFilter != null
                ? render.WaterMeshFilter.sharedMesh
                : null;

            if (newWaterMesh != null)
            {
                if (render.WaterRoot == null)
                {
                    render.WaterRoot = new GameObject("Water Surface");
                    render.WaterRoot.transform.SetParent(render.Root.transform, false);
                    render.WaterMeshFilter = render.WaterRoot.AddComponent<MeshFilter>();
                    render.WaterMeshRenderer = render.WaterRoot.AddComponent<MeshRenderer>();
                    render.WaterMeshRenderer.sharedMaterial = _materials[14];
                    render.WaterMeshRenderer.shadowCastingMode =
                        UnityEngine.Rendering.ShadowCastingMode.Off;
                    render.WaterMeshRenderer.receiveShadows = false;
                }

                render.WaterMeshFilter.sharedMesh = newWaterMesh;
                render.WaterMeshRenderer.enabled = IsWithinRenderRadius(
                    new Vector2Int(coordinate.x, coordinate.z));
            }
            else if (render.WaterMeshFilter != null)
            {
                render.WaterMeshFilter.sharedMesh = null;
                render.WaterMeshRenderer.enabled = false;
            }

            if (oldWaterMesh != null)
                Destroy(oldWaterMesh);
        }

private void MarkChunkDirty(Vector3Int coordinate)
        {
            if (!_chunks.ContainsKey(coordinate))
                return;

            _dirtyChunks.Add(coordinate);
            if (IsPriorityNeighborhoodChunk(coordinate))
                _priorityDirtyChunks.Add(coordinate);
            else
                _priorityDirtyChunks.Remove(coordinate);
        }

        private void QueueModifiedChunksForSave()
        {
            if (_waterLedgerDirty) return;
            foreach (Vector3Int coordinate in _modifiedChunks)
            {
                if (_chunks.TryGetValue(coordinate, out ChunkData chunk))
                    _pendingSaves[coordinate] = chunk.CopySnapshotData();
            }
        }

        private void ProcessPendingSaves(int budget)
        {
            if (_waterLedgerDirty) return;
            while (budget-- > 0 && _pendingSaves.Count > 0)
            {
                Vector3Int coordinate = default;
                byte[] snapshot = null;
                foreach (KeyValuePair<Vector3Int, byte[]> pair in _pendingSaves)
                {
                    coordinate = pair.Key;
                    snapshot = pair.Value;
                    break;
                }

                try
                {
                    _saveStore.SaveChunk(coordinate, snapshot);
                    _pendingSaves.Remove(coordinate);
                }
                catch (Exception exception)
                {
                    Debug.LogError(
                        $"Project Reclaim: failed to save chunk {coordinate}: {exception.Message}",
                        this);
                    break;
                }
            }
        }

        private void BuildMaterials()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");

            if (shader == null)
            {
                Debug.LogError("Project Reclaim: no supported shader found for voxel materials.", this);
                _materials = new Material[VoxelMaterialCatalog.Count + 1];
                VoxelWorldDiagnostics.SetSingleMaterialTerrainRendering(false);
                return;
            }

            _textures = ProceduralVoxelTextures.CreateDefaultSet(worldSeed, 128);
            _normalTextures = ProceduralVoxelTextures.CreateNormalSet(worldSeed, 128);
            if (_textures == null || _textures.Length != VoxelMaterialCatalog.Count ||
                _normalTextures == null || _normalTextures.Length != VoxelMaterialCatalog.Count)
                throw new InvalidOperationException("Procedural texture regeneration did not return all 14 albedo and normal maps.");

            Debug.Log($"Project Reclaim: regenerated {VoxelMaterialCatalog.Count} albedo and normal maps for world seed {worldSeed}.", this);
            _materials = new Material[VoxelMaterialCatalog.Count + 1];
            for (int i = 0; i < VoxelMaterialCatalog.Count; i++)
            {
                Vector3 properties = VoxelMaterialCatalog.GetSurfaceProperties(i);
                _materials[i] = CreateMaterial(
                    shader, VoxelMaterialCatalog.GetName(i),
                    _textures[i], _normalTextures[i],
                    properties.x, properties.y, properties.z);
            }
            _materials[VoxelMaterialCatalog.Count] = CreateWaterMaterial(shader);

            TryBuildTerrainTextureArrayMaterial();
        }

        private Material[] GetChunkRenderMaterials()
        {
            return !_factoryLayerViewActive && _terrainTextureArrayMaterials != null
                ? _terrainTextureArrayMaterials
                : _materials;
        }

        private void TryBuildTerrainTextureArrayMaterial()
        {
            _terrainTextureArrayMaterial = null;
            _terrainTextureArrayMaterials = null;
            VoxelWorldDiagnostics.SetSingleMaterialTerrainRendering(false);

            if (!SystemInfo.supports2DArrayTextures ||
                (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) == 0)
            {
                Debug.LogWarning(
                    "Project Reclaim: this graphics device cannot create the terrain texture arrays; using the legacy per-material chunk renderer.",
                    this);
                return;
            }

            Shader shader = Shader.Find("Reclaim/VoxelTextureArrayLit");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogWarning(
                    "Project Reclaim: Reclaim/VoxelTextureArrayLit is unavailable; using the legacy per-material chunk renderer.",
                    this);
                return;
            }

            try
            {
                _terrainAlbedoArray = CreateTextureArray(_textures, "Terrain Albedo Array");
                _terrainNormalArray = CreateTextureArray(_normalTextures, "Terrain Normal Array");

                _terrainTextureArrayMaterial = new Material(shader)
                {
                    name = "Terrain Texture Array Material",
                    renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry
                };
                _terrainTextureArrayMaterial.SetTexture("_BaseMapArray", _terrainAlbedoArray);
                _terrainTextureArrayMaterial.SetTexture("_NormalMapArray", _terrainNormalArray);
                _terrainTextureArrayMaterial.SetColor("_BaseColor", Color.white);

                _terrainTextureArrayMaterials = new[] { _terrainTextureArrayMaterial };
                VoxelWorldDiagnostics.SetSingleMaterialTerrainRendering(true);
                Debug.Log(
                    "Project Reclaim: terrain texture arrays enabled; ordinary chunks now render with one shared material and one submesh.",
                    this);
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    "Project Reclaim: could not build terrain texture arrays; reverting to the legacy per-material chunk renderer. " +
                    exception.Message,
                    this);

                if (_terrainTextureArrayMaterial != null)
                    Destroy(_terrainTextureArrayMaterial);
                if (_terrainAlbedoArray != null)
                    Destroy(_terrainAlbedoArray);
                if (_terrainNormalArray != null)
                    Destroy(_terrainNormalArray);

                _terrainTextureArrayMaterial = null;
                _terrainTextureArrayMaterials = null;
                _terrainAlbedoArray = null;
                _terrainNormalArray = null;
                VoxelWorldDiagnostics.SetSingleMaterialTerrainRendering(false);
            }
        }

        private static Texture2DArray CreateTextureArray(Texture2D[] source, string textureName)
        {
            if (source == null || source.Length != VoxelMaterialCatalog.Count || source[0] == null)
                throw new ArgumentException("Texture array source must contain all terrain textures.", nameof(source));

            Texture2D first = source[0];
            var array = new Texture2DArray(
                first.width, first.height, source.Length,
                first.format, first.mipmapCount > 1, first.format == TextureFormat.RGBA32 && textureName.Contains("Normal"))
            {
                name = textureName,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };

            for (int slice = 0; slice < source.Length; slice++)
            {
                Texture2D texture = source[slice];
                if (texture == null ||
                    texture.width != first.width ||
                    texture.height != first.height ||
                    texture.format != first.format ||
                    texture.mipmapCount != first.mipmapCount)
                    throw new InvalidOperationException("Terrain texture-array slices must have matching size, format, and mip count.");

                for (int mip = 0; mip < first.mipmapCount; mip++)
                    Graphics.CopyTexture(texture, 0, mip, array, slice, mip);
            }

            return array;
        }

        private static Material CreateWaterMaterial(Shader shader)
        {
            Color water = new Color(0.16f, 0.43f, 0.60f, 0.58f);
            var material = new Material(shader)
            {
                name = "Biome Water",
                color = water,
                renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent
            };

            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", water);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", water);
            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Blend"))
                material.SetFloat("_Blend", 0f);
            if (material.HasProperty("_SrcBlend"))
                material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", 0.88f);

            if (shader.name == "Standard")
            {
                material.SetFloat("_Mode", 3f);
                material.EnableKeyword("_ALPHABLEND_ON");
                material.DisableKeyword("_ALPHATEST_ON");
                material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            }
            else
            {
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                material.DisableKeyword("_ALPHATEST_ON");
                material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            }

            return material;
        }

        private static Material CreateMaterial(
            Shader shader, string materialName, Texture2D texture, Texture2D normalTexture,
            float normalScale, float metallic, float smoothness)
        {
            var material = new Material(shader)
            {
                name = materialName,
                color = Color.white,
                mainTexture = texture
            };

            if (material.HasProperty("_BaseMap"))
                material.SetTexture("_BaseMap", texture);
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_BumpMap") && normalTexture != null)
            {
                material.SetTexture("_BumpMap", normalTexture);
                if (material.HasProperty("_BumpScale"))
                    material.SetFloat("_BumpScale", normalScale);
                material.EnableKeyword("_NORMALMAP");
            }
            if (material.HasProperty("_Metallic"))
                material.SetFloat("_Metallic", metallic);
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", smoothness);

            return material;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
                SaveNow();
        }

        private void OnApplicationQuit()
        {
            SaveNow();
        }

        private void OnDestroy()
        {
            CancelActiveDistantTileBuild();
            _distantTilesToRemoveScratch.Clear();
            foreach (Vector3Int key in _distantTerrainTiles.Keys)
                _distantTilesToRemoveScratch.Add(key);
            for (int i = 0; i < _distantTilesToRemoveScratch.Count; i++)
                DestroyDistantTile(_distantTilesToRemoveScratch[i]);
            SaveNow();
            ChunkMesher.ReleaseJobBuffers();

            foreach (ChunkRenderData render in _renderData.Values)
            {
                if (render.MeshFilter != null && render.MeshFilter.sharedMesh != null)
                    Destroy(render.MeshFilter.sharedMesh);
                if (render.WaterMeshFilter != null && render.WaterMeshFilter.sharedMesh != null)
                    Destroy(render.WaterMeshFilter.sharedMesh);
                if (render.Root != null)
                    Destroy(render.Root);
            }

            foreach (ColumnRenderData render in _columnRenderData.Values)
            {
                if (render.MeshFilter != null && render.MeshFilter.sharedMesh != null)
                    Destroy(render.MeshFilter.sharedMesh);
                if (render.Root != null)
                    Destroy(render.Root);
            }
            _columnRenderData.Clear();
            _columnChunks.Clear();

            if (_terrainTextureArrayMaterial != null)
                Destroy(_terrainTextureArrayMaterial);
            if (_terrainAlbedoArray != null)
                Destroy(_terrainAlbedoArray);
            if (_terrainNormalArray != null)
                Destroy(_terrainNormalArray);

            if (_materials != null)
            {
                foreach (Material material in _materials)
                {
                    if (material != null)
                        Destroy(material);
                }
            }

            if (_textures != null)
            {
                foreach (Texture2D texture in _textures)
                {
                    if (texture != null)
                        Destroy(texture);
                }
            }

            if (_normalTextures != null)
            {
                foreach (Texture2D texture in _normalTextures)
                {
                    if (texture != null)
                        Destroy(texture);
                }
            }
        }
        private void OnDrawGizmosSelected()
        {
            if (!drawWaterTopologyGizmos || _waterTopology == null ||
                _waterTopology.CellCount == 0)
                return;

            IReadOnlyList<VoxelWaterTopology.CellInfo> cells = _waterTopology.Cells;
            int stride = Mathf.Max(1, Mathf.CeilToInt(cells.Count / 12000f));
            for (int i = 0; i < cells.Count; i += stride)
            {
                VoxelWaterTopology.CellInfo cell = cells[i];
                Color color = _waterTopology.GetRegionColor(cell.RegionId);
                color.a = 0.55f;
                Gizmos.color = color;
                Vector3 center = new Vector3(
                    cell.Position.x + 0.5f,
                    cell.Position.y + 0.5f,
                    cell.Position.z + 0.5f);
                Gizmos.DrawCube(center, Vector3.one * 0.28f);
            }
        }

    }
}
