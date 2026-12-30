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

        [Header("Chunk streaming")]
        [SerializeField, Min(1)] private int loadRadius = 5;
        [SerializeField, Min(1)] private int unloadRadius = 6;
        [SerializeField, Min(1)] private int initialLoadRadius = 1;
        [SerializeField, Min(1)] private int collisionRadiusChunks = 2;
        [Header("Chunk work pacing")]
        [SerializeField, Min(0.001f)] private float chunkLoadIntervalSeconds = 0.015f;
        [SerializeField, Min(0.001f)] private float dirtyRebuildIntervalSeconds = 0.010f;
        [SerializeField, Min(0.001f)] private float minimumChunkWorkSpacingSeconds = 0.006f;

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
        private readonly List<Vector3Int> _renderCoordinatesScratch = new List<Vector3Int>(1024);
        private readonly List<Vector2Int> _columnCoordinatesScratch = new List<Vector2Int>(256);
        private readonly HashSet<Vector3Int> _dirtyChunks = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _modifiedChunks = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _desiredChunks = new HashSet<Vector3Int>();
        private readonly Queue<Vector3Int> _loadQueue = new Queue<Vector3Int>();
        private readonly Dictionary<Vector3Int, byte[]> _pendingSaves =
            new Dictionary<Vector3Int, byte[]>();
        private readonly Dictionary<Vector2Int, ColumnProfile> _surfaceHeightCache =
            new Dictionary<Vector2Int, ColumnProfile>(512);
        private readonly List<Vector2Int> _staleSurfaceColumns =
            new List<Vector2Int>(128);
        private readonly List<Vector3Int> _missingChunksScratch =
            new List<Vector3Int>(1024);
        private readonly List<Vector3Int> _chunksToUnloadScratch =
            new List<Vector3Int>(128);
        private readonly ColumnProfile[] _columnSurfaceScratch =
            new ColumnProfile[
                VoxelConstants.ChunkSize * VoxelConstants.ChunkSize];
        private readonly Dictionary<Vector3Int, VoxelType> _shapeSampleCacheScratch =
            new Dictionary<Vector3Int, VoxelType>(256);
        private readonly Dictionary<Vector3Int, VoxelHammerState> _transitionHammerStateCacheScratch =
            new Dictionary<Vector3Int, VoxelHammerState>(128);
        private readonly VoxelHammerState[] _baseHammerStateScratch =
            new VoxelHammerState[VoxelConstants.ChunkVolume];
        private readonly VoxelHammerState[] _transitionHammerOverrideScratch =
            new VoxelHammerState[VoxelConstants.ChunkVolume];
        // 0 = no proposal, 1 = one consistent proposal, 2 = conflicting proposals.
        private readonly byte[] _transitionHammerOverrideFlagsScratch =
            new byte[VoxelConstants.ChunkVolume];
        // overrideFlags distinguishes unset cells; priority 0 = generic proposal, 2 = mixed ramp/L.
        private readonly byte[] _transitionHammerOverridePriorityScratch =
            new byte[VoxelConstants.ChunkVolume];
        private Comparison<Vector3Int> _chunkLoadComparison;

        private PerlinTerrainGenerator _terrain;
        private ChunkSaveStore _saveStore;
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

        public bool IsReady { get; private set; }
        public int WorldSeed => worldSeed;
        public event Action<ChunkData> ChunkLoaded;
        public event Action<ChunkData> ChunkUnloading;
        public event Action<Vector3Int, VoxelType, VoxelType> VoxelChanged;
        public int LoadedChunkCount => _chunks.Count;
        public int PendingSaveCount => _pendingSaves.Count;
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
        /// Initializes the initial 3x3 chunk neighborhood. IsReady becomes true as soon as
        /// the spawn's surface chunk exists; the surrounding ring continues loading after spawn.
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

            loadRadius = Mathf.Max(1, loadRadius);
            unloadRadius = Mathf.Max(loadRadius + 1, unloadRadius);
            initialLoadRadius = Mathf.Clamp(initialLoadRadius, 1, loadRadius);
            collisionRadiusChunks = Mathf.Max(1, collisionRadiusChunks);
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
            ChunkWorkKind chunkWork = ProcessChunkWork();
            float chunkWorkMs = VoxelWorldDiagnostics.ElapsedMilliseconds(phaseTimer);
            if (chunkWork == ChunkWorkKind.Load)
                VoxelWorldDiagnostics.RecordChunkProcessingMs(chunkWorkMs);
            else if (chunkWork == ChunkWorkKind.DirtyRebuild)
                VoxelWorldDiagnostics.RecordDirtyRebuildMs(chunkWorkMs);

            if (!IsReady && _chunks.ContainsKey(new Vector3Int(
                    _streamCenter.x, 0, _streamCenter.z)))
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
                _loadQueue.Count,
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
                RefreshStreaming(targetChunk, loadRadius);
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
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return false;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            VoxelType previousType = chunk.Get(local.x, local.y, local.z);
            if (!chunk.Set(local.x, local.y, local.z, type))
                return false;

            _modifiedChunks.Add(chunkCoordinate);
            MarkChunkDirty(chunkCoordinate);
            if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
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
                RefreshStreaming(targetChunk, loadRadius);
        }

        private void RefreshStreaming(Vector3Int center, int radius)
        {
            long refreshTimer = VoxelWorldDiagnostics.StartTimer();
            _streamCenter = new Vector3Int(center.x, 0, center.z);
            _desiredChunks.Clear();
            _loadQueue.Clear();

            List<Vector3Int> missing = _missingChunksScratch;
            missing.Clear();
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            for (int y = highestChunkY; y >= lowestChunkY; y--)
            {
                var coordinate = new Vector3Int(_streamCenter.x + x, y, _streamCenter.z + z);
                _desiredChunks.Add(coordinate);
                if (!_chunks.ContainsKey(coordinate))
                    missing.Add(coordinate);
            }

            if (_chunkLoadComparison == null)
                _chunkLoadComparison = CompareChunkLoadPriority;
            missing.Sort(_chunkLoadComparison);

            foreach (Vector3Int coordinate in missing)
            {
                _loadQueue.Enqueue(coordinate);
            }

            UnloadDistantChunks();
            PruneSurfaceHeightCache();
            UpdateChunkCollisionRange();
            VoxelWorldDiagnostics.RecordRefreshStreamingMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(refreshTimer));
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
        /// Runs at most one expensive chunk operation at a time. Loads and dirty rebuilds
        /// share a global spacing gate while keeping their own rate limits. When both queues
        /// are ready, alternate between them so new chunks do not starve boundary rebuilds.
        /// </summary>
        private ChunkWorkKind ProcessChunkWork()
        {
            float now = Time.unscaledTime;
            if (now < _nextChunkWorkTime)
                return ChunkWorkKind.None;

            bool loadReady = _loadQueue.Count > 0 && now >= _nextChunkLoadTime;
            bool rebuildReady = _dirtyChunks.Count > 0 && now >= _nextDirtyRebuildTime;
            if (!loadReady && !rebuildReady)
                return ChunkWorkKind.None;

            bool processDirty = rebuildReady &&
                (!loadReady || _preferDirtyRebuild);

            if (processDirty)
            {
                ProcessDirtyChunks(1);
                _nextDirtyRebuildTime = now + dirtyRebuildIntervalSeconds;
            }
            else
            {
                ProcessChunkLoads(1);
                _nextChunkLoadTime = now + chunkLoadIntervalSeconds;
            }

            if (_loadQueue.Count > 0 && _dirtyChunks.Count > 0)
                _preferDirtyRebuild = !processDirty;

            _nextChunkWorkTime = now + minimumChunkWorkSpacingSeconds;
            return processDirty ? ChunkWorkKind.DirtyRebuild : ChunkWorkKind.Load;
        }

        private void ProcessChunkLoads(int budget)
        {
            while (budget-- > 0 && _loadQueue.Count > 0)
            {
                Vector3Int coordinate = _loadQueue.Dequeue();

                if (!_desiredChunks.Contains(coordinate) || _chunks.ContainsKey(coordinate))
                    continue;

                LoadChunk(coordinate);
            }
        }

        private static bool CanRecordTransitionOverride(
            int worldX, int worldY, int worldZ, VoxelHammerState state,
            Vector3Int chunkOrigin, VoxelHammerState[] overrideStates,
            byte[] overrideFlags, out int index)
        {
            int localX = worldX - chunkOrigin.x;
            int localY = worldY - chunkOrigin.y;
            int localZ = worldZ - chunkOrigin.z;
            if ((uint)localX >= VoxelConstants.ChunkSize ||
                (uint)localY >= VoxelConstants.ChunkSize ||
                (uint)localZ >= VoxelConstants.ChunkSize)
            {
                index = -1;
                return true;
            }

            index = VoxelConstants.GetIndex(localX, localY, localZ);
            byte flag = overrideFlags[index];
            return flag == 0 || (flag == 1 && overrideStates[index] == state);
        }

        private static void CommitTransitionOverride(
            int index, VoxelHammerState state,
            VoxelHammerState[] overrideStates, byte[] overrideFlags)
        {
            if (index < 0 || overrideFlags[index] == 1)
                return;
            overrideStates[index] = state;
            overrideFlags[index] = 1;
        }

        // Each matched pattern is a single geometric decision. Preflight every
        // member before writing any, so a conflict never leaves half a transition.
        private static bool TryRecordTransitionGroup3(
            Vector3Int chunkOrigin, VoxelHammerState[] overrideStates, byte[] overrideFlags,
            int x0, int y0, int z0, VoxelHammerState state0,
            int x1, int y1, int z1, VoxelHammerState state1,
            int x2, int y2, int z2, VoxelHammerState state2)
        {
            if (!CanRecordTransitionOverride(x0,y0,z0,state0,chunkOrigin,overrideStates,overrideFlags,out int i0) ||
                !CanRecordTransitionOverride(x1,y1,z1,state1,chunkOrigin,overrideStates,overrideFlags,out int i1) ||
                !CanRecordTransitionOverride(x2,y2,z2,state2,chunkOrigin,overrideStates,overrideFlags,out int i2))
                return false;

            CommitTransitionOverride(i0,state0,overrideStates,overrideFlags);
            CommitTransitionOverride(i1,state1,overrideStates,overrideFlags);
            CommitTransitionOverride(i2,state2,overrideStates,overrideFlags);
            return true;
        }

        private static bool TryRecordTransitionGroup4(
            Vector3Int chunkOrigin, VoxelHammerState[] overrideStates, byte[] overrideFlags,
            int x0, int y0, int z0, VoxelHammerState state0,
            int x1, int y1, int z1, VoxelHammerState state1,
            int x2, int y2, int z2, VoxelHammerState state2,
            int x3, int y3, int z3, VoxelHammerState state3)
        {
            if (!CanRecordTransitionOverride(x0,y0,z0,state0,chunkOrigin,overrideStates,overrideFlags,out int i0) ||
                !CanRecordTransitionOverride(x1,y1,z1,state1,chunkOrigin,overrideStates,overrideFlags,out int i1) ||
                !CanRecordTransitionOverride(x2,y2,z2,state2,chunkOrigin,overrideStates,overrideFlags,out int i2) ||
                !CanRecordTransitionOverride(x3,y3,z3,state3,chunkOrigin,overrideStates,overrideFlags,out int i3))
                return false;

            CommitTransitionOverride(i0,state0,overrideStates,overrideFlags);
            CommitTransitionOverride(i1,state1,overrideStates,overrideFlags);
            CommitTransitionOverride(i2,state2,overrideStates,overrideFlags);
            CommitTransitionOverride(i3,state3,overrideStates,overrideFlags);
            return true;
        }

        private static bool CanRecordPriorityTransitionOverride(
            int worldX, int worldY, int worldZ, VoxelHammerState state,
            Vector3Int chunkOrigin, VoxelHammerState[] overrideStates,
            byte[] overrideFlags, byte[] priorities, byte incomingPriority, out int index)
        {
            int localX = worldX - chunkOrigin.x;
            int localY = worldY - chunkOrigin.y;
            int localZ = worldZ - chunkOrigin.z;
            if ((uint)localX >= VoxelConstants.ChunkSize ||
                (uint)localY >= VoxelConstants.ChunkSize ||
                (uint)localZ >= VoxelConstants.ChunkSize)
            {
                index = -1;
                return true;
            }

            index = VoxelConstants.GetIndex(localX, localY, localZ);
            if (overrideFlags[index] == 0 || priorities[index] < incomingPriority)
                return true;

            return priorities[index] == incomingPriority &&
                   overrideStates[index] == state;
        }

        private static void CommitPriorityTransitionOverride(
            int index, VoxelHammerState state,
            VoxelHammerState[] overrideStates, byte[] overrideFlags,
            byte[] priorities, byte priority)
        {
            if (index < 0)
                return;
            overrideStates[index] = state;
            overrideFlags[index] = 1;
            priorities[index] = priority;
        }

        // Priority-2 mixed ramp/L transition overrides any generic priority-1
        // proposals, but rejects a conflicting priority-2 group atomically.
        private static bool TryRecordPriorityTransitionGroup3(
            Vector3Int chunkOrigin, VoxelHammerState[] overrideStates,
            byte[] overrideFlags, byte[] priorities, byte priority,
            int x0, int y0, int z0, VoxelHammerState state0,
            int x1, int y1, int z1, VoxelHammerState state1,
            int x2, int y2, int z2, VoxelHammerState state2)
        {
            if (!CanRecordPriorityTransitionOverride(
                    x0,y0,z0,state0,chunkOrigin,overrideStates,overrideFlags,priorities,priority,out int i0) ||
                !CanRecordPriorityTransitionOverride(
                    x1,y1,z1,state1,chunkOrigin,overrideStates,overrideFlags,priorities,priority,out int i1) ||
                !CanRecordPriorityTransitionOverride(
                    x2,y2,z2,state2,chunkOrigin,overrideStates,overrideFlags,priorities,priority,out int i2))
                return false;

            CommitPriorityTransitionOverride(i0,state0,overrideStates,overrideFlags,priorities,priority);
            CommitPriorityTransitionOverride(i1,state1,overrideStates,overrideFlags,priorities,priority);
            CommitPriorityTransitionOverride(i2,state2,overrideStates,overrideFlags,priorities,priority);
            return true;
        }

        private void LoadChunk(Vector3Int coordinate)
        {
            long chunkGenerationTimer = VoxelWorldDiagnostics.StartTimer();
            var chunk = new ChunkData(coordinate);
            Vector3Int origin = chunk.WorldOrigin;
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
            // Classify only exposed floors and cave ceilings. Most voxels are interior
            // rock, so detect exposure with direct local ChunkData reads before calling
            // the expensive shared-corner classifier.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                if (!VoxelConstants.IsSolid(chunk.Get(x, y, z)))
                    continue;

                int worldX = origin.x + x;
                int worldY = origin.y + y;
                int worldZ = origin.z + z;
                bool aboveSolid = y + 1 < VoxelConstants.ChunkSize
                    ? VoxelConstants.IsSolid(chunk.Get(x, y + 1, z))
                    : VoxelConstants.IsSolid(chunkSampler(worldX, worldY + 1, worldZ));
                bool belowSolid = y > 0
                    ? VoxelConstants.IsSolid(chunk.Get(x, y - 1, z))
                    : VoxelConstants.IsSolid(chunkSampler(worldX, worldY - 1, worldZ));

                if (aboveSolid == belowSolid)
                    continue;

                // Capture one fixed local occupancy stencil, then apply the reusable
                // baked rules. Terrain owns voxel density; this class owns shape metadata.
                VoxelNeighborhood3x3x3 neighborhood =
                    VoxelNeighborhood3x3x3.Capture(
                        worldX, worldY, worldZ, chunkSampler);
                VoxelHammerState state = VoxelHammerClassifier.Classify(neighborhood);
                if (state != VoxelHammerState.FullBlock)
                    chunk.SetHammerState(x, y, z, state);
            }
            // Preserve the base eight-vertex classifications, then apply coordinated
            // three-cell transition rules as a separate final shape-selection pass.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                _baseHammerStateScratch[VoxelConstants.GetIndex(x, y, z)] =
                    chunk.GetHammerState(x, y, z);

            Array.Clear(_transitionHammerOverrideFlagsScratch, 0,
                _transitionHammerOverrideFlagsScratch.Length);
            Array.Clear(_transitionHammerOverridePriorityScratch, 0,
                _transitionHammerOverridePriorityScratch.Length);
            _transitionHammerStateCacheScratch.Clear();

            System.Func<int, int, int, bool> isSolidForTransition =
                (sampleX, sampleY, sampleZ) =>
                    VoxelConstants.IsSolid(chunkSampler(sampleX, sampleY, sampleZ));

            System.Func<int, int, int, VoxelHammerState> baseHammerSampler =
                (sampleX, sampleY, sampleZ) =>
                {
                    int localX = sampleX - origin.x;
                    int localY = sampleY - origin.y;
                    int localZ = sampleZ - origin.z;
                    if ((uint)localX < VoxelConstants.ChunkSize &&
                        (uint)localY < VoxelConstants.ChunkSize &&
                        (uint)localZ < VoxelConstants.ChunkSize)
                        return _baseHammerStateScratch[
                            VoxelConstants.GetIndex(localX, localY, localZ)];

                    Vector3Int samplePosition = new Vector3Int(sampleX, sampleY, sampleZ);
                    if (_transitionHammerStateCacheScratch.TryGetValue(
                            samplePosition, out VoxelHammerState cachedState))
                        return cachedState;

                    VoxelHammerState sampledState = VoxelHammerState.FullBlock;
                    if (VoxelConstants.IsSolid(chunkSampler(sampleX, sampleY, sampleZ)))
                    {
                        bool sampleAbove = VoxelConstants.IsSolid(
                            chunkSampler(sampleX, sampleY + 1, sampleZ));
                        bool sampleBelow = VoxelConstants.IsSolid(
                            chunkSampler(sampleX, sampleY - 1, sampleZ));
                        if (sampleAbove != sampleBelow)
                        {
                            VoxelNeighborhood3x3x3 sampleNeighborhood =
                                VoxelNeighborhood3x3x3.Capture(
                                    sampleX, sampleY, sampleZ, chunkSampler);
                            sampledState = VoxelHammerClassifier.Classify(sampleNeighborhood);
                        }
                    }

                    _transitionHammerStateCacheScratch.Add(samplePosition, sampledState);
                    return sampledState;
                };

            System.Func<int, int, int, VoxelHammerState> effectiveHammerSampler =
                (sampleX, sampleY, sampleZ) =>
                {
                    int localX = sampleX - origin.x;
                    int localY = sampleY - origin.y;
                    int localZ = sampleZ - origin.z;
                    if ((uint)localX < VoxelConstants.ChunkSize &&
                        (uint)localY < VoxelConstants.ChunkSize &&
                        (uint)localZ < VoxelConstants.ChunkSize)
                    {
                        int index = VoxelConstants.GetIndex(localX, localY, localZ);
                        return _transitionHammerOverrideFlagsScratch[index] == 1
                            ? _transitionHammerOverrideScratch[index]
                            : _baseHammerStateScratch[index];
                    }

                    return baseHammerSampler(sampleX, sampleY, sampleZ);
                };

            // Scan a one-cell X/Z margin and one lower Y row. This makes each chunk
            // resolve cross-boundary transition triples from global voxel occupancy,
            // independent of which neighboring chunk happened to load first.
            for (int anchorY = origin.y - 1;
                 anchorY < origin.y + VoxelConstants.ChunkSize;
                 anchorY++)
            for (int anchorZ = origin.z - 1;
                 anchorZ <= origin.z + VoxelConstants.ChunkSize;
                 anchorZ++)
            for (int anchorX = origin.x - 1;
                 anchorX <= origin.x + VoxelConstants.ChunkSize;
                 anchorX++)
            {
                VoxelHammerState anchorBase =
                    baseHammerSampler(anchorX, anchorY, anchorZ);
                if (!VoxelHammerTransitionRules.IsFloorOrCeilingInnerCorner(anchorBase))
                    continue;

                for (int direction = 0; direction < 4; direction++)
                {
                    if (!VoxelHammerTransitionRules.TryBuildAscendingCornerTransition(
                            anchorX, anchorY, anchorZ, direction,
                            isSolidForTransition, baseHammerSampler,
                            out VoxelHammerState anchorShape,
                            out VoxelHammerState lowerShape,
                            out VoxelHammerState upperShape))
                        continue;

                    int dx = direction == 1 ? 1 : direction == 3 ? -1 : 0;
                    int dz = direction == 0 ? 1 : direction == 2 ? -1 : 0;
                    TryRecordTransitionGroup3(
                        origin, _transitionHammerOverrideScratch, _transitionHammerOverrideFlagsScratch,
                        anchorX, anchorY, anchorZ, anchorShape,
                        anchorX + dx, anchorY, anchorZ + dz, lowerShape,
                        anchorX + dx, anchorY + 1, anchorZ + dz, upperShape);
                }
            }

            // Mixed cardinal-ramp / inner-L convergence. Explicitly test both binary
            // arrangements for every perpendicular direction pair:
            //   0: ramp -> FullBlock <- L
            //   1: L -> FullBlock <- ramp
            // This particular junction has priority over generic edge proposals.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = origin.z - 1;
                 z <= origin.z + VoxelConstants.ChunkSize;
                 z++)
            for (int x = origin.x - 1;
                 x <= origin.x + VoxelConstants.ChunkSize;
                 x++)
            {
                for (int firstDirection = 0; firstDirection < 4; firstDirection++)
                for (int secondDirection = firstDirection + 1;
                     secondDirection < 4;
                     secondDirection++)
                {
                    int difference = Math.Abs(firstDirection - secondDirection);
                    if (difference != 1 && difference != 3)
                        continue;

                    for (int binaryOrder = 0; binaryOrder < 2; binaryOrder++)
                    {
                        bool rampOnFirstSide = binaryOrder == 0;
                        if (!VoxelHammerTransitionRules.TryBuildCardinalRampInnerCornerConvergence(
                                x, origin.y + y, z,
                                firstDirection, secondDirection, rampOnFirstSide,
                                isSolidForTransition, baseHammerSampler,
                                out VoxelHammerState centerShape,
                                out VoxelHammerState firstNeighborShape,
                                out VoxelHammerState secondNeighborShape))
                            continue;

                        int firstDx = firstDirection == 1 ? 1 :
                                      firstDirection == 3 ? -1 : 0;
                        int firstDz = firstDirection == 0 ? 1 :
                                      firstDirection == 2 ? -1 : 0;
                        int secondDx = secondDirection == 1 ? 1 :
                                       secondDirection == 3 ? -1 : 0;
                        int secondDz = secondDirection == 0 ? 1 :
                                       secondDirection == 2 ? -1 : 0;

                        TryRecordPriorityTransitionGroup3(
                            origin,
                            _transitionHammerOverrideScratch,
                            _transitionHammerOverrideFlagsScratch,
                            _transitionHammerOverridePriorityScratch,
                            2,
                            x, origin.y + y, z, centerShape,
                            x - firstDx, origin.y + y, z - firstDz, firstNeighborShape,
                            x - secondDx, origin.y + y, z - secondDz, secondNeighborShape);
                    }
                }
            }

            // Targeted 45-degree diagonal wall checker. The global vertex
            // threshold stays at four; only the exact 2x2 alternating
            // L-corner / FullBlock footprint is pushed one cell into the wall.
            // Scan the southwest anchor with a one-cell X/Z margin for chunk seams.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = origin.z - 1;
                 z <= origin.z + VoxelConstants.ChunkSize - 1;
                 z++)
            for (int x = origin.x - 1;
                 x <= origin.x + VoxelConstants.ChunkSize - 1;
                 x++)
            {
                for (int diagonal = 0; diagonal < 2; diagonal++)
                {
                    if (!VoxelHammerTransitionRules.TryBuildDiagonal45Transition(
                            x, origin.y + y, z, diagonal == 0,
                            isSolidForTransition, baseHammerSampler,
                            out VoxelHammerState swShape,
                            out VoxelHammerState seShape,
                            out VoxelHammerState nwShape,
                            out VoxelHammerState neShape))
                        continue;

                    TryRecordTransitionGroup4(
                        origin, _transitionHammerOverrideScratch, _transitionHammerOverrideFlagsScratch,
                        x, origin.y + y, z, swShape,
                        x + 1, origin.y + y, z, seShape,
                        x, origin.y + y, z + 1, nwShape,
                        x + 1, origin.y + y, z + 1, neShape);
                }
            }

            // Two perpendicular cardinal ramps rising into the same exposed
            // FullBlock become two point corners and one inner/L corner.
            // The one-cell X/Z margin catches triples split across chunk boundaries.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = origin.z - 1;
                 z <= origin.z + VoxelConstants.ChunkSize;
                 z++)
            for (int x = origin.x - 1;
                 x <= origin.x + VoxelConstants.ChunkSize;
                 x++)
            {
                for (int firstDirection = 0; firstDirection < 4; firstDirection++)
                for (int secondDirection = firstDirection + 1;
                     secondDirection < 4;
                     secondDirection++)
                {
                    if (!VoxelHammerTransitionRules.TryBuildTwoCardinalRampConvergence(
                            x, origin.y + y, z,
                            firstDirection, secondDirection,
                            isSolidForTransition, baseHammerSampler,
                            out VoxelHammerState centerShape,
                            out VoxelHammerState firstRampShape,
                            out VoxelHammerState secondRampShape))
                        continue;

                    int firstDx = firstDirection == 1 ? 1 :
                                  firstDirection == 3 ? -1 : 0;
                    int firstDz = firstDirection == 0 ? 1 :
                                  firstDirection == 2 ? -1 : 0;
                    int secondDx = secondDirection == 1 ? 1 :
                                   secondDirection == 3 ? -1 : 0;
                    int secondDz = secondDirection == 0 ? 1 :
                                   secondDirection == 2 ? -1 : 0;

                    TryRecordTransitionGroup3(
                        origin, _transitionHammerOverrideScratch, _transitionHammerOverrideFlagsScratch,
                        x, origin.y + y, z, centerShape,
                        x - firstDx, origin.y + y, z - firstDz, firstRampShape,
                        x - secondDx, origin.y + y, z - secondDz, secondRampShape);
                }
            }

            // Literal 3x3x3 FullBlock occupancy pattern. Neighbor hammer states are
            // not used; the exact stencil determines which two side voxels to reshape.
            // Try all rotations/reflections and the vertically mirrored ceiling form.
            // Priority 3 lets this specific stencil supersede earlier generic proposals.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = origin.z - 1;
                 z <= origin.z + VoxelConstants.ChunkSize;
                 z++)
            for (int x = origin.x - 1;
                 x <= origin.x + VoxelConstants.ChunkSize;
                 x++)
            {
                if (!VoxelHammerTransitionRules.TryBuildFullBlockOccupancyCornerTransition(
                        x, origin.y + y, z,
                        isSolidForTransition, baseHammerSampler, effectiveHammerSampler,
                        out VoxelHammerState centerShape,
                        out VoxelHammerState xNeighborShape,
                        out VoxelHammerState zNeighborShape,
                        out int xNeighborOffset,
                        out int zNeighborOffset))
                    continue;

                TryRecordPriorityTransitionGroup3(
                    origin,
                    _transitionHammerOverrideScratch,
                    _transitionHammerOverrideFlagsScratch,
                    _transitionHammerOverridePriorityScratch,
                    3,
                    x, origin.y + y, z, centerShape,
                    x + xNeighborOffset, origin.y + y, z, xNeighborShape,
                    x, origin.y + y, z + zNeighborOffset, zNeighborShape);
            }

            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                int index = VoxelConstants.GetIndex(x, y, z);
                if (_transitionHammerOverrideFlagsScratch[index] == 1)
                    chunk.SetHammerState(
                        x, y, z, _transitionHammerOverrideScratch[index]);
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
            _chunks.Add(coordinate, chunk);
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

        private void UnloadDistantChunks()
        {
            List<Vector3Int> toUnload = _chunksToUnloadScratch;
            toUnload.Clear();
            foreach (Vector3Int coordinate in _chunks.Keys)
            {
                if (Mathf.Abs(coordinate.x - _streamCenter.x) > unloadRadius ||
                    Mathf.Abs(coordinate.z - _streamCenter.z) > unloadRadius)
                    toUnload.Add(coordinate);
            }

            foreach (Vector3Int coordinate in toUnload)
                UnloadChunk(coordinate);
        }

        private void UnloadChunk(Vector3Int coordinate)
        {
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
            _dirtyChunks.Remove(coordinate);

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
                RebuildColumnRenderData(new Vector2Int(coordinate.x, coordinate.z));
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
            long meshBuildTimer = VoxelWorldDiagnostics.StartTimer();
            render.MeshRenderer.sharedMaterials = GetChunkRenderMaterials();
            Mesh newMesh = _factoryLayerViewActive
                ? ChunkMesher.BuildLayerSlice(chunk, _factoryLayerViewY)
                : ChunkMesher.Build(
                    chunk, GetVoxel, GetHammerState,
                    _terrainTextureArrayMaterial != null);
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
                render.WaterMeshRenderer.enabled = true;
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
                RebuildColumnRenderData(new Vector2Int(coordinate.x, coordinate.z));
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
                        source.MeshRenderer.enabled = true;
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
            columnRender.MeshRenderer.enabled = true;
            if (previous != null)
                Destroy(previous);

            VoxelWorldDiagnostics.RecordColumnCombineMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(combineTimer));
        }

        private void RebuildAllColumnRenderData()
        {
            _columnCoordinatesScratch.Clear();
            foreach (Vector2Int column in _columnChunks.Keys)
                _columnCoordinatesScratch.Add(column);

            for (int i = 0; i < _columnCoordinatesScratch.Count; i++)
                RebuildColumnRenderData(_columnCoordinatesScratch[i]);
        }

        private bool ShouldHaveChunkCollider(Vector3Int coordinate) =>
            Mathf.Abs(coordinate.x - _streamCenter.x) <= collisionRadiusChunks &&
            Mathf.Abs(coordinate.z - _streamCenter.z) <= collisionRadiusChunks;

        private void ApplyChunkCollider(
            Vector3Int coordinate, ChunkRenderData render, Mesh mesh)
        {
            long colliderTimer = VoxelWorldDiagnostics.StartTimer();
            bool shouldHaveCollider = ShouldHaveChunkCollider(coordinate) && mesh != null && mesh.vertexCount > 0;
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

        private void UpdateChunkCollisionRange()
        {
            long rangeTimer = VoxelWorldDiagnostics.StartTimer();
            foreach (KeyValuePair<Vector3Int, ChunkRenderData> pair in _renderData)
            {
                Mesh mesh = pair.Value.MeshFilter != null
                    ? pair.Value.MeshFilter.sharedMesh : null;
                ApplyChunkCollider(pair.Key, pair.Value, mesh);
            }
            VoxelWorldDiagnostics.RecordCollisionRangeMs(
                VoxelWorldDiagnostics.ElapsedMilliseconds(rangeTimer));
        }

        private void MarkChunkDirty(Vector3Int coordinate)
        {
            if (_chunks.ContainsKey(coordinate))
                _dirtyChunks.Add(coordinate);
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
