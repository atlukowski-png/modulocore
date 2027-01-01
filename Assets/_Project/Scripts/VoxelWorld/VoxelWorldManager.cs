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
        // Reusable one-cell occupancy halo and shared lattice-vertex smoothing flags.
        private readonly byte[] _shapeOccupancyScratch =
            new byte[VoxelHammerClassifier.OccupancySampleCount];
        private readonly byte[] _vertexSmoothScratch =
            new byte[VoxelHammerClassifier.VertexCount];
        private readonly Dictionary<Vector3Int, VoxelType> _shapeSampleCacheScratch =
            new Dictionary<Vector3Int, VoxelType>(256);
        // Corner offsets follow VoxelHammerClassifier's bit order:
        // bottom SW, SE, NE, NW, then top SW, SE, NE, NW.
        private static readonly Vector3Int[] HammerVertexCornerOffsets =
        {
            new Vector3Int(0, 0, 0), new Vector3Int(1, 0, 0),
            new Vector3Int(1, 0, 1), new Vector3Int(0, 0, 1),
            new Vector3Int(0, 1, 0), new Vector3Int(1, 1, 0),
            new Vector3Int(1, 1, 1), new Vector3Int(0, 1, 1)
        };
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
            return chunk.Get(local.x, local.y, local.z);
        }

        public VoxelHammerState GetHammerState(Vector3Int worldPosition)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return VoxelHammerState.FullBlock;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            return chunk.GetHammerState(local.x, local.y, local.z);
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
            VoxelType previousType = chunk.Get(local.x, local.y, local.z);
            if (!chunk.Set(local.x, local.y, local.z, type))
                return false;

            if (createdChunk)
                ChunkLoaded?.Invoke(chunk);
            _modifiedChunks.Add(chunkCoordinate);
            MarkChunkDirty(chunkCoordinate);
            if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
            RefreshDistantSurfaceOverride(worldPosition.x, worldPosition.z);
            MarkDistantTileDirtyForChunk(chunkCoordinate);
            VoxelChanged?.Invoke(worldPosition, previousType, type);
            return true;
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
            // Cache samples shared by adjacent surface-corner queries. The same world
            // voxel is requested by several neighboring blocks during corner generation.
            Dictionary<Vector3Int, VoxelType> shapeSampleCache = _shapeSampleCacheScratch;
            shapeSampleCache.Clear();
            System.Func<int, int, int, VoxelType> chunkSampler = (sampleX, sampleY, sampleZ) =>
            {
                // Most corner-neighborhood samples are still inside this chunk. Read
                // them directly before constructing world keys or doing chunk division.
                int localX = sampleX - origin.x;
                int localY = sampleY - origin.y;
                int localZ = sampleZ - origin.z;
                if ((uint)localX < VoxelConstants.ChunkSize &&
                    (uint)localY < VoxelConstants.ChunkSize &&
                    (uint)localZ < VoxelConstants.ChunkSize)
                    return chunk.Get(localX, localY, localZ);

                Vector3Int samplePosition = new Vector3Int(sampleX, sampleY, sampleZ);
                if (shapeSampleCache.TryGetValue(samplePosition, out VoxelType cached))
                    return cached;

                Vector3Int sampleChunk = WorldToChunkCoordinate(samplePosition);
                VoxelType sampled;
                if (_chunks.TryGetValue(sampleChunk, out ChunkData loadedNeighbor))
                {
                    Vector3Int local = WorldToLocalCoordinate(samplePosition, sampleChunk);
                    sampled = loadedNeighbor.Get(local.x, local.y, local.z);
                }
                else
                {
                    ColumnProfile profile =
                        GetCachedColumnProfile(sampleX, sampleZ);
                    sampled = _terrain.SampleAtColumnProfile(
                        sampleX, sampleY, sampleZ, profile);
                }

                shapeSampleCache.Add(samplePosition, sampled);
                return sampled;
            };

            long shapeClassificationTimer = VoxelWorldDiagnostics.StartTimer();

            // PASS 1: sample a one-voxel halo around this chunk. The halo makes the
            // eight-cell test valid for vertices on chunk edges and corners too.
            byte[] occupancy = _shapeOccupancyScratch;
            for (int sampleY = -1; sampleY <= VoxelConstants.ChunkSize; sampleY++)
            for (int sampleZ = -1; sampleZ <= VoxelConstants.ChunkSize; sampleZ++)
            for (int sampleX = -1; sampleX <= VoxelConstants.ChunkSize; sampleX++)
            {
                VoxelType sampled = chunkSampler(
                    origin.x + sampleX, origin.y + sampleY, origin.z + sampleZ);
                occupancy[VoxelHammerClassifier.GetOccupancyIndex(
                    sampleX, sampleY, sampleZ)] =
                    VoxelConstants.IsSolid(sampled) ? (byte)1 : (byte)0;
            }

            // Every integer lattice vertex is shared by up to eight voxels. Mark it
            // once from those exact eight surrounding cells so adjacent blocks agree.
            byte[] smoothedVertices = _vertexSmoothScratch;
            VoxelHammerClassifier.BuildVertexSmoothingFlags(
                occupancy, smoothedVertices);

            // PASS 2: gather the eight shared vertex flags for each solid voxel and
            // resolve the resulting byte through the baked 256-entry hammer lookup.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                if (!VoxelConstants.IsSolid(chunk.Get(x, y, z)))
                    continue;

                byte vertexMask = VoxelHammerClassifier.GetVoxelVertexMask(
                    smoothedVertices, x, y, z);
                VoxelHammerState state =
                    VoxelHammerClassifier.ResolveHammerState(vertexMask);
                if (state != VoxelHammerState.FullBlock)
                    chunk.SetHammerState(x, y, z, state);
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

            VoxelWorldDiagnostics.RecordChunkGenerated(
                VoxelWorldDiagnostics.ElapsedMilliseconds(chunkGenerationTimer));
            _knownEmptyChunkCoordinates.Remove(coordinate);
            _chunks.Add(coordinate, chunk);
            if (hasSavedData)
                _chunksWithSavedData.Add(coordinate);
            else
                _chunksWithSavedData.Remove(coordinate);

            // Run the pattern scan for every newly loaded vertical neighbor,
            // including empty and saved chunks. Saved cells remain read-only in
            // TryGetProceduralPatternCell, but an upper saved chunk can still
            // provide the Air/point-triangle state needed to validate the row below.
            int markedPatterns = MarkNearbyDiagonalRampAirFullBlockPatterns(coordinate);
            if (markedPatterns > 0)
            {
                Debug.Log(
                    $"Project Reclaim: converted {markedPatterns} diagonal-ramp 2x2 FullBlocks to matching inner corners in loaded neighborhood of chunk {coordinate}, including chunk boundaries.",
                    this);
            }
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
        /// Scans every horizontal 2x2 window that intersects a newly loaded chunk.
        /// The one-cell scan border covers windows crossing chunk edges and corners.
        /// Each cell must belong to a loaded procedural chunk; saved chunks are
        /// excluded so the diagnostic never rewrites player-edited snapshots.
        /// </summary>
        private int MarkNearbyDiagonalRampAirFullBlockPatterns(Vector3Int loadedCoordinate)
        {
            if (!_chunks.ContainsKey(loadedCoordinate))
                return 0;

            Vector3Int origin = loadedCoordinate * VoxelConstants.ChunkSize;
            int firstX = origin.x - 1;
            int lastX = origin.x + VoxelConstants.ChunkSize - 1;
            int firstZ = origin.z - 1;
            int lastZ = origin.z + VoxelConstants.ChunkSize - 1;
            // Revisit the row immediately below this chunk. If the candidate's
            // upper voxel lived in the next vertical chunk, its arrival can now
            // validate the lower row with the real hammer state.
            int firstY = origin.y - 1;
            int lastY = origin.y + VoxelConstants.ChunkSize - 1;
            int markedCount = 0;
            Dictionary<Vector3Int, VoxelType> sampleCache =
                _shapeSampleCacheScratch;
            sampleCache.Clear();

            // A converted FullBlock can become a ramp in an overlapping 2x2
            // whose scan origin was already visited. Repeat the local scan until
            // no pattern changes, allowing accumulated vertex bits to propagate.
            int maximumPatternPasses = VoxelConstants.ChunkSize * 2 + 2;
            for (int pass = 0; pass < maximumPatternPasses; pass++)
            {
                int changedThisPass = 0;
                for (int worldY = firstY; worldY <= lastY; worldY++)
            for (int worldZ = firstZ; worldZ <= lastZ; worldZ++)
            for (int worldX = firstX; worldX <= lastX; worldX++)
            {
                if (!TryGetProceduralPatternCell(
                        new Vector3Int(worldX, worldY, worldZ),
                        out ChunkData chunk00, out Vector3Int coordinate00, out Vector3Int local00) ||
                    !TryGetProceduralPatternCell(
                        new Vector3Int(worldX + 1, worldY, worldZ),
                        out ChunkData chunk10, out Vector3Int coordinate10, out Vector3Int local10) ||
                    !TryGetProceduralPatternCell(
                        new Vector3Int(worldX, worldY, worldZ + 1),
                        out ChunkData chunk01, out Vector3Int coordinate01, out Vector3Int local01) ||
                    !TryGetProceduralPatternCell(
                        new Vector3Int(worldX + 1, worldY, worldZ + 1),
                        out ChunkData chunk11, out Vector3Int coordinate11, out Vector3Int local11))
                    continue;

                bool ramp00 = IsDiagonalPatternRamp(chunk00, local00);
                bool ramp10 = IsDiagonalPatternRamp(chunk10, local10);
                bool ramp01 = IsDiagonalPatternRamp(chunk01, local01);
                bool ramp11 = IsDiagonalPatternRamp(chunk11, local11);

                int rampCount = (ramp00 ? 1 : 0) + (ramp10 ? 1 : 0) +
                                (ramp01 ? 1 : 0) + (ramp11 ? 1 : 0);
                bool rampsAreDiagonal =
                    (ramp00 && ramp11) || (ramp10 && ramp01);
                if (rampCount != 2 || !rampsAreDiagonal)
                    continue;

                bool air00 = chunk00.Get(local00.x, local00.y, local00.z) == VoxelType.Air;
                bool air10 = chunk10.Get(local10.x, local10.y, local10.z) == VoxelType.Air;
                bool air01 = chunk01.Get(local01.x, local01.y, local01.z) == VoxelType.Air;
                bool air11 = chunk11.Get(local11.x, local11.y, local11.z) == VoxelType.Air;
                int airCount = (air00 ? 1 : 0) + (air10 ? 1 : 0) +
                               (air01 ? 1 : 0) + (air11 ? 1 : 0);
                if (airCount != 1)
                    continue;

                bool full00 = IsFullTerrainBlock(chunk00, local00);
                bool full10 = IsFullTerrainBlock(chunk10, local10);
                bool full01 = IsFullTerrainBlock(chunk01, local01);
                bool full11 = IsFullTerrainBlock(chunk11, local11);
                int fullCount = (full00 ? 1 : 0) + (full10 ? 1 : 0) +
                                (full01 ? 1 : 0) + (full11 ? 1 : 0);
                if (fullCount != 1)
                    continue;

                // Both detected ramps must face the same surface. The forced
                // center-corner flag is applied only to these two ramp cells, not
                // to every voxel sharing the lattice vertex. This preserves a
                // separate outer-corner block directly above the 2x2.
                ChunkData rampChunkA;
                Vector3Int rampCoordinateA;
                Vector3Int rampLocalA;
                Vector3Int rampWorldA;
                ChunkData rampChunkB;
                Vector3Int rampCoordinateB;
                Vector3Int rampLocalB;
                Vector3Int rampWorldB;
                if (ramp00 && ramp11)
                {
                    rampChunkA = chunk00;
                    rampCoordinateA = coordinate00;
                    rampLocalA = local00;
                    rampWorldA = new Vector3Int(worldX, worldY, worldZ);
                    rampChunkB = chunk11;
                    rampCoordinateB = coordinate11;
                    rampLocalB = local11;
                    rampWorldB = new Vector3Int(worldX + 1, worldY, worldZ + 1);
                }
                else
                {
                    rampChunkA = chunk10;
                    rampCoordinateA = coordinate10;
                    rampLocalA = local10;
                    rampWorldA = new Vector3Int(worldX + 1, worldY, worldZ);
                    rampChunkB = chunk01;
                    rampCoordinateB = coordinate01;
                    rampLocalB = local01;
                    rampWorldB = new Vector3Int(worldX, worldY, worldZ + 1);
                }

                ChunkData fullChunk;
                Vector3Int fullCoordinate;
                Vector3Int fullLocal;
                Vector3Int fullWorld;
                if (full00)
                {
                    fullChunk = chunk00;
                    fullCoordinate = coordinate00;
                    fullLocal = local00;
                    fullWorld = new Vector3Int(worldX, worldY, worldZ);
                }
                else if (full10)
                {
                    fullChunk = chunk10;
                    fullCoordinate = coordinate10;
                    fullLocal = local10;
                    fullWorld = new Vector3Int(worldX + 1, worldY, worldZ);
                }
                else if (full01)
                {
                    fullChunk = chunk01;
                    fullCoordinate = coordinate01;
                    fullLocal = local01;
                    fullWorld = new Vector3Int(worldX, worldY, worldZ + 1);
                }
                else
                {
                    fullChunk = chunk11;
                    fullCoordinate = coordinate11;
                    fullLocal = local11;
                    fullWorld = new Vector3Int(worldX + 1, worldY, worldZ + 1);
                }

                Vector3Int airWorld = air00
                    ? new Vector3Int(worldX, worldY, worldZ)
                    : air10
                        ? new Vector3Int(worldX + 1, worldY, worldZ)
                        : air01
                            ? new Vector3Int(worldX, worldY, worldZ + 1)
                            : new Vector3Int(worldX + 1, worldY, worldZ + 1);

                // Validate the vertical profile of the entire 2x2 footprint.
                // A ramp cell with ordinary terrain stacked above it is part of
                // a multi-block drop wall, not an exposed surface-corner pattern.
                // The empty column must also remain open above the detected Air.
                if (!IsAirOrPointTriangleAbove(fullWorld, sampleCache) ||
                    !IsAirOrPointTriangleAbove(rampWorldA, sampleCache) ||
                    !IsAirOrPointTriangleAbove(rampWorldB, sampleCache) ||
                    !IsAirAbove(airWorld, sampleCache))
                    continue;

                bool ceilingA = IsCeilingDiagonalPatternRamp(rampChunkA, rampLocalA);
                bool ceilingB = IsCeilingDiagonalPatternRamp(rampChunkB, rampLocalB);
                if (ceilingA != ceilingB)
                    continue;

                // The shared center is the top lattice corner for floor ramps
                // and the bottom lattice corner for ceiling ramps.
                Vector3Int forcedCenterVertex = new Vector3Int(
                    worldX + 1,
                    worldY + (ceilingA ? 0 : 1),
                    worldZ + 1);

                VoxelHammerState adjustedRampA =
                    ResolveWorldVoxelHammerStateWithForcedVertex(
                        rampWorldA, forcedCenterVertex, sampleCache,
                        rampChunkA.GetHammerState(
                            rampLocalA.x, rampLocalA.y, rampLocalA.z));
                VoxelHammerState adjustedRampB =
                    ResolveWorldVoxelHammerStateWithForcedVertex(
                        rampWorldB, forcedCenterVertex, sampleCache,
                        rampChunkB.GetHammerState(
                            rampLocalB.x, rampLocalB.y, rampLocalB.z));

                // If the ordinary 256-entry lookup has no supported result,
                // retain the original ramp rather than flattening it to FullBlock.
                bool changedPattern = false;
                if (adjustedRampA != VoxelHammerState.FullBlock &&
                    rampChunkA.SetHammerState(
                        rampLocalA.x, rampLocalA.y, rampLocalA.z, adjustedRampA))
                {
                    MarkPatternCellMeshesDirty(
                        rampWorldA, rampCoordinateA, rampLocalA, loadedCoordinate);
                    changedPattern = true;
                }

                if (adjustedRampB != VoxelHammerState.FullBlock &&
                    rampChunkB.SetHammerState(
                        rampLocalB.x, rampLocalB.y, rampLocalB.z, adjustedRampB))
                {
                    MarkPatternCellMeshesDirty(
                        rampWorldB, rampCoordinateB, rampLocalB, loadedCoordinate);
                    changedPattern = true;
                }

                VoxelHammerState innerCornerState =
                    GetDiagonalPatternInnerCornerState(
                        ceilingA, full00, full10, full01, full11);

                if (fullChunk.SetHammerState(
                        fullLocal.x, fullLocal.y, fullLocal.z, innerCornerState))
                {
                    MarkPatternCellMeshesDirty(
                        fullWorld, fullCoordinate, fullLocal, loadedCoordinate);
                    changedPattern = true;
                }

                if (changedPattern)
                {
                    markedCount++;
                    changedThisPass++;
                }
                }

                if (changedThisPass == 0)
                    break;
            }

            return markedCount;
        }

        private bool TryGetProceduralPatternCell(
            Vector3Int worldPosition,
            out ChunkData chunk,
            out Vector3Int chunkCoordinate,
            out Vector3Int local)
        {
            chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);

            if (_chunksWithSavedData.Contains(chunkCoordinate))
            {
                chunk = null;
                return false;
            }

            return _chunks.TryGetValue(chunkCoordinate, out chunk);
        }

        private static bool IsDiagonalPatternRamp(ChunkData chunk, Vector3Int local)
        {
            if (!VoxelConstants.IsTerrainForming(
                    chunk.Get(local.x, local.y, local.z)))
                return false;

            VoxelHammerState state = chunk.GetHammerState(local.x, local.y, local.z);
            if (VoxelHammerStateEncoding.IsPackedFloor(state) ||
                VoxelHammerStateEncoding.IsPackedCeiling(state))
                return true;

            switch (state)
            {
                case VoxelHammerState.RampNorth:
                case VoxelHammerState.RampEast:
                case VoxelHammerState.RampSouth:
                case VoxelHammerState.RampWest:
                case VoxelHammerState.RampCeilingNorth:
                case VoxelHammerState.RampCeilingEast:
                case VoxelHammerState.RampCeilingSouth:
                case VoxelHammerState.RampCeilingWest:
                case VoxelHammerState.RampInnerNorthEast:
                case VoxelHammerState.RampInnerSouthEast:
                case VoxelHammerState.RampInnerSouthWest:
                case VoxelHammerState.RampInnerNorthWest:
                case VoxelHammerState.RampOuterNorthEast:
                case VoxelHammerState.RampOuterSouthEast:
                case VoxelHammerState.RampOuterSouthWest:
                case VoxelHammerState.RampOuterNorthWest:
                case VoxelHammerState.RampCeilingInnerNorthEast:
                case VoxelHammerState.RampCeilingInnerSouthEast:
                case VoxelHammerState.RampCeilingInnerSouthWest:
                case VoxelHammerState.RampCeilingInnerNorthWest:
                case VoxelHammerState.RampCeilingOuterNorthEast:
                case VoxelHammerState.RampCeilingOuterSouthEast:
                case VoxelHammerState.RampCeilingOuterSouthWest:
                case VoxelHammerState.RampCeilingOuterNorthWest:
                    return true;
                default:
                    return false;
            }
        }

        private VoxelHammerState ResolveWorldVoxelHammerStateWithForcedVertex(
            Vector3Int worldCell,
            Vector3Int forcedVertex,
            Dictionary<Vector3Int, VoxelType> sampleCache,
            VoxelHammerState existingState)
        {
            byte vertexMask = 0;
            for (int corner = 0; corner < HammerVertexCornerOffsets.Length; corner++)
            {
                Vector3Int worldVertex = worldCell + HammerVertexCornerOffsets[corner];
                bool toBeSmoothed =
                    worldVertex == forcedVertex ||
                    IsWorldVertexToBeSmoothed(worldVertex, sampleCache);
                if (toBeSmoothed)
                    vertexMask |= (byte)(1 << corner);
            }

            // A pattern cell can be hit by more than one overlapping 2x2.
            // Preserve its already-applied shape bits, including intermediate
            // packed ramps, before adding this pattern's next center corner.
            if (TryGetExistingHammerStateVertexMask(
                    existingState, out byte existingShapeMask))
                vertexMask |= existingShapeMask;

            return VoxelHammerClassifier.ResolveHammerState(vertexMask);
        }

        private static bool TryGetExistingHammerStateVertexMask(
            VoxelHammerState state,
            out byte vertexMask)
        {
            vertexMask = 0;

            if (VoxelHammerStateEncoding.IsPackedFloor(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                // Floor packed code 0 is the lower/flagged top endpoint.
                if (sw != 2) vertexMask |= 1 << 4;
                if (se != 2) vertexMask |= 1 << 5;
                if (ne != 2) vertexMask |= 1 << 6;
                if (nw != 2) vertexMask |= 1 << 7;
                return vertexMask != 0;
            }

            if (VoxelHammerStateEncoding.IsPackedCeiling(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                // Ceiling packed code 2 is the raised/flagged bottom endpoint.
                if (sw == 2) vertexMask |= 1 << 0;
                if (se == 2) vertexMask |= 1 << 1;
                if (ne == 2) vertexMask |= 1 << 2;
                if (nw == 2) vertexMask |= 1 << 3;
                return vertexMask != 0;
            }

            if (TryGetCardinalRampVertexMask(state, out vertexMask))
                return true;

            if (TryGetManualCornerRampVertexMask(state, out vertexMask))
                return true;

            return false;
        }

        private static bool TryGetCardinalRampVertexMask(
            VoxelHammerState state,
            out byte vertexMask)
        {
            // Floor cardinal ramps encode their existing low top edge.
            // Ceiling cardinal ramps encode their existing high bottom edge.
            switch (state)
            {
                case VoxelHammerState.RampNorth:
                    vertexMask = (1 << 4) | (1 << 5);
                    return true;
                case VoxelHammerState.RampEast:
                    vertexMask = (1 << 4) | (1 << 7);
                    return true;
                case VoxelHammerState.RampSouth:
                    vertexMask = (1 << 6) | (1 << 7);
                    return true;
                case VoxelHammerState.RampWest:
                    vertexMask = (1 << 5) | (1 << 6);
                    return true;

                case VoxelHammerState.RampCeilingNorth:
                    vertexMask = (1 << 2) | (1 << 3);
                    return true;
                case VoxelHammerState.RampCeilingEast:
                    vertexMask = (1 << 1) | (1 << 2);
                    return true;
                case VoxelHammerState.RampCeilingSouth:
                    vertexMask = (1 << 0) | (1 << 1);
                    return true;
                case VoxelHammerState.RampCeilingWest:
                    vertexMask = (1 << 0) | (1 << 3);
                    return true;

                default:
                    vertexMask = 0;
                    return false;
            }
        }

        private static bool TryGetManualCornerRampVertexMask(
            VoxelHammerState state,
            out byte vertexMask)
        {
            switch (state)
            {
                // Floor inner corners retain their single lowered top corner.
                case VoxelHammerState.RampInnerNorthEast:
                    vertexMask = BuildManualCornerRampVertexMask(2, true, false);
                    return true;
                case VoxelHammerState.RampInnerSouthEast:
                    vertexMask = BuildManualCornerRampVertexMask(1, true, false);
                    return true;
                case VoxelHammerState.RampInnerSouthWest:
                    vertexMask = BuildManualCornerRampVertexMask(0, true, false);
                    return true;
                case VoxelHammerState.RampInnerNorthWest:
                    vertexMask = BuildManualCornerRampVertexMask(3, true, false);
                    return true;

                // Floor outer corners retain the other three lowered top corners.
                case VoxelHammerState.RampOuterNorthEast:
                    vertexMask = BuildManualCornerRampVertexMask(0, false, false);
                    return true;
                case VoxelHammerState.RampOuterSouthEast:
                    vertexMask = BuildManualCornerRampVertexMask(3, false, false);
                    return true;
                case VoxelHammerState.RampOuterSouthWest:
                    vertexMask = BuildManualCornerRampVertexMask(2, false, false);
                    return true;
                case VoxelHammerState.RampOuterNorthWest:
                    vertexMask = BuildManualCornerRampVertexMask(1, false, false);
                    return true;

                // Ceiling inner corners retain their single raised bottom corner.
                case VoxelHammerState.RampCeilingInnerNorthEast:
                    vertexMask = BuildManualCornerRampVertexMask(2, true, true);
                    return true;
                case VoxelHammerState.RampCeilingInnerSouthEast:
                    vertexMask = BuildManualCornerRampVertexMask(1, true, true);
                    return true;
                case VoxelHammerState.RampCeilingInnerSouthWest:
                    vertexMask = BuildManualCornerRampVertexMask(0, true, true);
                    return true;
                case VoxelHammerState.RampCeilingInnerNorthWest:
                    vertexMask = BuildManualCornerRampVertexMask(3, true, true);
                    return true;

                // Ceiling outer corners retain the other three raised bottom corners.
                case VoxelHammerState.RampCeilingOuterNorthEast:
                    vertexMask = BuildManualCornerRampVertexMask(0, false, true);
                    return true;
                case VoxelHammerState.RampCeilingOuterSouthEast:
                    vertexMask = BuildManualCornerRampVertexMask(3, false, true);
                    return true;
                case VoxelHammerState.RampCeilingOuterSouthWest:
                    vertexMask = BuildManualCornerRampVertexMask(2, false, true);
                    return true;
                case VoxelHammerState.RampCeilingOuterNorthWest:
                    vertexMask = BuildManualCornerRampVertexMask(1, false, true);
                    return true;

                default:
                    vertexMask = 0;
                    return false;
            }
        }

        private static byte BuildManualCornerRampVertexMask(
            int horizontalCorner, bool inner, bool ceiling)
        {
            int ringStart = ceiling ? 0 : 4;
            byte ringMask = (byte)(0x0F << ringStart);
            byte apexBit = (byte)(1 << (ringStart + horizontalCorner));
            return inner ? apexBit : (byte)(ringMask & ~apexBit);
        }

        private bool IsWorldVertexToBeSmoothed(
            Vector3Int worldVertex,
            Dictionary<Vector3Int, VoxelType> sampleCache)
        {
            int solidCount = 0;
            for (int y = -1; y <= 0; y++)
            for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                VoxelType sample = SampleWorldVoxelForHammerPattern(
                    worldVertex + new Vector3Int(x, y, z), sampleCache);
                if (VoxelConstants.IsSolid(sample))
                    solidCount++;
            }

            return solidCount <= 3;
        }

        private VoxelType SampleWorldVoxelForHammerPattern(
            Vector3Int worldPosition,
            Dictionary<Vector3Int, VoxelType> sampleCache)
        {
            if (sampleCache.TryGetValue(worldPosition, out VoxelType cached))
                return cached;

            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            VoxelType sampled;
            if (_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
            {
                Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
                sampled = chunk.Get(local.x, local.y, local.z);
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
        }

        private void MarkPatternCellMeshesDirty(
            Vector3Int worldCell,
            Vector3Int chunkCoordinate,
            Vector3Int local,
            Vector3Int currentlyLoadingChunk)
        {
            if (chunkCoordinate != currentlyLoadingChunk)
                MarkChunkDirty(chunkCoordinate);

            // A changed shape alters shared-face coverage. Queue neighboring
            // chunks only when the changed cell lies on their chunk boundary.
            if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1)
                MarkChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1)
                MarkChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0)
                MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1)
                MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));

            // The voxel above is not reclassified or changed. Its mesh is still
            // rebuilt so its outer-triangle base is culled against new coverage.
            Vector3Int aboveChunk = WorldToChunkCoordinate(worldCell + Vector3Int.up);
            if (aboveChunk != chunkCoordinate &&
                aboveChunk != currentlyLoadingChunk)
                MarkChunkDirty(aboveChunk);
        }

        private static bool IsCeilingDiagonalPatternRamp(
            ChunkData chunk, Vector3Int local)
        {
            VoxelHammerState state = chunk.GetHammerState(local.x, local.y, local.z);
            if (VoxelHammerStateEncoding.IsPackedCeiling(state))
                return true;
            if (VoxelHammerStateEncoding.IsPackedFloor(state))
                return false;

            switch (state)
            {
                case VoxelHammerState.RampCeilingNorth:
                case VoxelHammerState.RampCeilingEast:
                case VoxelHammerState.RampCeilingSouth:
                case VoxelHammerState.RampCeilingWest:
                case VoxelHammerState.RampCeilingInnerNorthEast:
                case VoxelHammerState.RampCeilingInnerSouthEast:
                case VoxelHammerState.RampCeilingInnerSouthWest:
                case VoxelHammerState.RampCeilingInnerNorthWest:
                case VoxelHammerState.RampCeilingOuterNorthEast:
                case VoxelHammerState.RampCeilingOuterSouthEast:
                case VoxelHammerState.RampCeilingOuterSouthWest:
                case VoxelHammerState.RampCeilingOuterNorthWest:
                    return true;
                default:
                    return false;
            }
        }

        private static VoxelHammerState GetDiagonalPatternInnerCornerState(
            bool ceiling,
            bool full00,
            bool full10,
            bool full01,
            bool full11)
        {
            // Grid positions are 00=SW, 10=SE, 01=NW, 11=NE. The inner
            // corner points diagonally from the FullBlock toward the Air cell.
            if (full00)
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerNorthEast
                    : VoxelHammerState.RampInnerNorthEast;
            if (full10)
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerNorthWest
                    : VoxelHammerState.RampInnerNorthWest;
            if (full01)
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerSouthEast
                    : VoxelHammerState.RampInnerSouthEast;
            if (full11)
                return ceiling
                    ? VoxelHammerState.RampCeilingInnerSouthWest
                    : VoxelHammerState.RampInnerSouthWest;

            return VoxelHammerState.FullBlock;
        }

        /// <summary>
        /// A solid cell in a diagonal 2x2 pattern is eligible only when the cell
        /// above it is Air or a point-triangle tetrahedron. This rejects ordinary
        /// stacked terrain above either ramp or the candidate FullBlock.
        /// </summary>
        /// <summary>
        /// The Air corner of the 2x2 must remain vertically open. A solid cell
        /// above it means this is an overhang/cavity cross-section, not an exposed
        /// diagonal surface corner. Unknown saved chunks are not assumed to be Air.
        /// </summary>
        private bool IsAirAbove(
            Vector3Int worldCell,
            Dictionary<Vector3Int, VoxelType> sampleCache)
        {
            Vector3Int aboveWorld = worldCell + Vector3Int.up;
            Vector3Int aboveCoordinate = WorldToChunkCoordinate(aboveWorld);
            if (!_chunks.TryGetValue(aboveCoordinate, out ChunkData aboveChunk))
            {
                if (SampleWorldVoxelForHammerPattern(aboveWorld, sampleCache) != VoxelType.Air)
                    return false;
                return _saveStore == null || !_saveStore.HasChunk(aboveCoordinate);
            }

            Vector3Int aboveLocal = WorldToLocalCoordinate(aboveWorld, aboveCoordinate);
            return aboveChunk.Get(aboveLocal.x, aboveLocal.y, aboveLocal.z) == VoxelType.Air;
        }

        private bool IsAirOrPointTriangleAbove(
            Vector3Int fullBlockWorld,
            Dictionary<Vector3Int, VoxelType> sampleCache)
        {
            Vector3Int aboveWorld = fullBlockWorld + Vector3Int.up;
            Vector3Int aboveCoordinate = WorldToChunkCoordinate(aboveWorld);
            if (!_chunks.TryGetValue(aboveCoordinate, out ChunkData aboveChunk))
            {
                // Without the loaded hammer state, a procedural solid cannot
                // safely be assumed to be a point triangle. Also avoid treating
                // an unsaved procedural Air sample as authoritative when a
                // persisted chunk exists but has not loaded yet.
                if (SampleWorldVoxelForHammerPattern(aboveWorld, sampleCache) != VoxelType.Air)
                    return false;
                return _saveStore == null || !_saveStore.HasChunk(aboveCoordinate);
            }

            Vector3Int aboveLocal = WorldToLocalCoordinate(aboveWorld, aboveCoordinate);
            VoxelType aboveType = aboveChunk.Get(
                aboveLocal.x, aboveLocal.y, aboveLocal.z);
            if (aboveType == VoxelType.Air)
                return true;

            return VoxelConstants.IsTerrainForming(aboveType) &&
                   IsPointTriangleHammerState(aboveChunk.GetHammerState(
                       aboveLocal.x, aboveLocal.y, aboveLocal.z));
        }

        /// <summary>
        /// Keep this classification aligned with ChunkMesher's
        /// TryGetPackedDiagonalRampTetra: one raised floor corner, one
        /// lowered ceiling corner, or a manual outer-corner tetrahedron.
        /// </summary>
        private static bool IsPointTriangleHammerState(VoxelHammerState state)
        {
            if (VoxelHammerStateEncoding.IsPackedFloor(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                int raisedCorners = (sw == 2 ? 1 : 0) + (se == 2 ? 1 : 0) +
                                    (ne == 2 ? 1 : 0) + (nw == 2 ? 1 : 0);
                return raisedCorners == 1;
            }

            if (VoxelHammerStateEncoding.IsPackedCeiling(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                int loweredCorners = (sw == 0 ? 1 : 0) + (se == 0 ? 1 : 0) +
                                     (ne == 0 ? 1 : 0) + (nw == 0 ? 1 : 0);
                return loweredCorners == 1;
            }

            switch (state)
            {
                case VoxelHammerState.RampOuterNorthEast:
                case VoxelHammerState.RampOuterSouthEast:
                case VoxelHammerState.RampOuterSouthWest:
                case VoxelHammerState.RampOuterNorthWest:
                case VoxelHammerState.RampCeilingOuterNorthEast:
                case VoxelHammerState.RampCeilingOuterSouthEast:
                case VoxelHammerState.RampCeilingOuterSouthWest:
                case VoxelHammerState.RampCeilingOuterNorthWest:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsFullTerrainBlock(ChunkData chunk, Vector3Int local)
        {
            return VoxelConstants.IsTerrainForming(
                       chunk.Get(local.x, local.y, local.z)) &&
                   chunk.GetHammerState(local.x, local.y, local.z) ==
                       VoxelHammerState.FullBlock;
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

            if (_modifiedChunks.Contains(coordinate))
            {
                _pendingSaves[coordinate] = chunk.CopySnapshotData();
                _modifiedChunks.Remove(coordinate);
            }

            if (_renderData.TryGetValue(coordinate, out ChunkRenderData render))
                DestroyChunkRenderData(coordinate, render);

            _chunks.Remove(coordinate);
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
            Mesh newWaterMesh = _factoryLayerViewActive || !chunk.HasWater
                ? null : ChunkMesher.BuildWater(chunk, GetVoxel);
            VoxelWorldDiagnostics.RecordMeshBuild(
                VoxelWorldDiagnostics.ElapsedMilliseconds(meshBuildTimer),
                ChunkMesher.LastGreedySourceFaces,
                ChunkMesher.LastGreedyQuads,
                ChunkMesher.LastGreedyVerticesSaved,
                ChunkMesher.LastGreedyTrianglesSaved,
                ChunkMesher.LastUsedSolidChunkFastPath);

            Mesh oldMesh = render.MeshFilter.sharedMesh;
            Mesh oldWaterMesh = render.WaterMeshFilter != null
                ? render.WaterMeshFilter.sharedMesh : null;
            render.MeshFilter.sharedMesh = newMesh;
            ApplyChunkCollider(coordinate, render, newMesh);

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

            if (oldMesh != null)
                Destroy(oldMesh);
            if (oldWaterMesh != null)
                Destroy(oldWaterMesh);

            if (!_suspendColumnRebuilds)
                _dirtyColumns.Add(new Vector2Int(coordinate.x, coordinate.z));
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
            foreach (Vector3Int coordinate in _modifiedChunks)
            {
                if (_chunks.TryGetValue(coordinate, out ChunkData chunk))
                    _pendingSaves[coordinate] = chunk.CopySnapshotData();
            }
        }

        private void ProcessPendingSaves(int budget)
        {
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
    }
}
