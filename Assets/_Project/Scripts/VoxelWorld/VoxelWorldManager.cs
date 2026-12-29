using System.Collections.Generic;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>Owns chunk data and generated meshes/colliders for the starter world.</summary>
    public sealed class VoxelWorldManager : MonoBehaviour
    {
        [Header("World dimensions")]
        [SerializeField, Min(1)] private int chunksX = 4;
        [SerializeField, Min(1)] private int chunksZ = 4;
        [SerializeField] private int lowestChunkY = -2;
        [SerializeField] private int highestChunkY = 0;

        [Header("Terrain")]
        [SerializeField] private int worldSeed = 1798;
        [SerializeField, Min(0.001f)] private float terrainNoiseScale = 0.045f;
        [SerializeField, Min(1)] private int terrainHeightRange = 9;

        [Header("Runtime")]
        [SerializeField, Min(1)] private int maxChunkRebuildsPerFrame = 2;

        private readonly Dictionary<Vector3Int, ChunkData> _chunks =
            new Dictionary<Vector3Int, ChunkData>();
        private readonly Dictionary<Vector3Int, ChunkRenderData> _renderData =
            new Dictionary<Vector3Int, ChunkRenderData>();
        private readonly HashSet<Vector3Int> _dirtyChunks = new HashSet<Vector3Int>();

        private PerlinTerrainGenerator _terrain;
        private Material[] _materials;
        private bool _initialized;

        public bool IsReady { get; private set; }
        public int LoadedChunkCount => _chunks.Count;

        private sealed class ChunkRenderData
        {
            public MeshFilter MeshFilter;
            public MeshRenderer MeshRenderer;
            public MeshCollider MeshCollider;
        }

        private void Start() => InitializeWorld();

        public void InitializeWorld()
        {
            if (_initialized)
                return;

            _initialized = true;
            chunksX = Mathf.Max(1, chunksX);
            chunksZ = Mathf.Max(1, chunksZ);
            if (highestChunkY < lowestChunkY)
                highestChunkY = lowestChunkY;

            _terrain = new PerlinTerrainGenerator(
                worldSeed, terrainNoiseScale, baseHeight: 2, heightRange: terrainHeightRange);

            BuildMaterials();
            GenerateAllChunkData();

            foreach (KeyValuePair<Vector3Int, ChunkData> pair in _chunks)
            {
                ChunkRenderData render = CreateChunkRenderData(pair.Key);
                _renderData.Add(pair.Key, render);
                RebuildChunk(pair.Key);
            }

            IsReady = true;
        }

        private void Update()
        {
            if (!IsReady || _dirtyChunks.Count == 0)
                return;

            int budget = Mathf.Max(1, maxChunkRebuildsPerFrame);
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

        public VoxelType GetVoxel(Vector3Int worldPosition)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return VoxelType.Air;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            return chunk.Get(local.x, local.y, local.z);
        }

        public bool TrySetVoxel(Vector3Int worldPosition, VoxelType type)
        {
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(worldPosition);
            if (!_chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return false;

            Vector3Int local = WorldToLocalCoordinate(worldPosition, chunkCoordinate);
            if (!chunk.Set(local.x, local.y, local.z, type))
                return false;

            MarkChunkDirty(chunkCoordinate);
            if (local.x == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.left);
            if (local.x == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.right);
            if (local.y == 0) MarkChunkDirty(chunkCoordinate + Vector3Int.down);
            if (local.y == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + Vector3Int.up);
            if (local.z == 0) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, -1));
            if (local.z == VoxelConstants.ChunkSize - 1) MarkChunkDirty(chunkCoordinate + new Vector3Int(0, 0, 1));
            return true;
        }

        public Vector3 GetPlayerSpawnPosition()
        {
            int x = (chunksX * VoxelConstants.ChunkSize) / 2;
            int z = (chunksZ * VoxelConstants.ChunkSize) / 2;
            int surface = _terrain != null ? _terrain.GetSurfaceHeight(x, z) : 2;
            return new Vector3(x + 0.5f, surface + 1.08f, z + 0.5f);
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

        private void GenerateAllChunkData()
        {
            for (int cy = lowestChunkY; cy <= highestChunkY; cy++)
            for (int cz = 0; cz < chunksZ; cz++)
            for (int cx = 0; cx < chunksX; cx++)
            {
                var coordinate = new Vector3Int(cx, cy, cz);
                var chunk = new ChunkData(coordinate);
                Vector3Int origin = chunk.WorldOrigin;

                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    VoxelType voxel = _terrain.Sample(origin.x + x, origin.y + y, origin.z + z);
                    if (voxel != VoxelType.Air)
                        chunk.Set(x, y, z, voxel);
                }

                _chunks.Add(coordinate, chunk);
            }
        }

        private ChunkRenderData CreateChunkRenderData(Vector3Int coordinate)
        {
            var root = new GameObject($"Chunk_{coordinate.x}_{coordinate.y}_{coordinate.z}");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = coordinate * VoxelConstants.ChunkSize;

            var render = new ChunkRenderData
            {
                MeshFilter = root.AddComponent<MeshFilter>(),
                MeshRenderer = root.AddComponent<MeshRenderer>(),
                MeshCollider = root.AddComponent<MeshCollider>()
            };

            render.MeshRenderer.sharedMaterials = _materials;
            return render;
        }

        private void RebuildChunk(Vector3Int coordinate)
        {
            if (!_chunks.TryGetValue(coordinate, out ChunkData chunk) ||
                !_renderData.TryGetValue(coordinate, out ChunkRenderData render))
                return;

            Mesh newMesh = ChunkMesher.Build(chunk, GetVoxel);
            Mesh oldMesh = render.MeshFilter.sharedMesh;
            render.MeshFilter.sharedMesh = newMesh;
            render.MeshCollider.sharedMesh = null;
            render.MeshCollider.sharedMesh = newMesh;
            if (oldMesh != null)
                Destroy(oldMesh);
        }

        private void MarkChunkDirty(Vector3Int coordinate)
        {
            if (_chunks.ContainsKey(coordinate))
                _dirtyChunks.Add(coordinate);
        }

        private void BuildMaterials()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");

            if (shader == null)
            {
                Debug.LogError("Project Reclaim: no supported shader found for voxel materials.", this);
                _materials = new Material[4];
                return;
            }

            _materials = new[]
            {
                CreateMaterial(shader, "Natural Stone", new Color(0.34f, 0.36f, 0.38f)),
                CreateMaterial(shader, "Deep Rock", new Color(0.13f, 0.15f, 0.19f)),
                CreateMaterial(shader, "Alien / Ore", new Color(0.29f, 0.22f, 0.31f)),
                CreateMaterial(shader, "Factory", new Color(0.48f, 0.51f, 0.54f))
            };
        }

        private static Material CreateMaterial(Shader shader, string materialName, Color color)
        {
            var material = new Material(shader) { name = materialName, color = color };
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", 0.18f);
            return material;
        }

        private void OnDestroy()
        {
            foreach (ChunkRenderData render in _renderData.Values)
            {
                if (render.MeshFilter != null && render.MeshFilter.sharedMesh != null)
                    Destroy(render.MeshFilter.sharedMesh);
            }

            if (_materials == null)
                return;

            foreach (Material material in _materials)
            {
                if (material != null)
                    Destroy(material);
            }
        }
    }
}
