using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds face-culled voxel meshes. Generated packed terrain states move only the
    /// original eight cube corners between their cube endpoints; they never add halfway
    /// geometry. Explicit manual half-slab states remain intentional manual shapes.
    /// Render vertices are duplicated per triangle so normals and tangents stay flat across
    /// non-planar diagonals; UV projection follows each triangle face.
    /// </summary>
    public static class ChunkMesher
    {
        private static readonly Vector3Int[] FaceDirections =
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1)
        };

        // The six cube faces reference only the eight original cube corners.
        // Face order: East, West, Top, Bottom, North, South.
        private static readonly int[][] FaceCornerIndices =
        {
            new[] { 1, 5, 6, 2 },
            new[] { 3, 7, 4, 0 },
            new[] { 7, 6, 5, 4 },
            new[] { 0, 1, 2, 3 },
            new[] { 2, 6, 7, 3 },
            new[] { 0, 4, 5, 1 }
        };

        private static readonly Vector3[][] FaceCorners =
        {
            new[] { new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(1,1,1), new Vector3(1,0,1) },
            new[] { new Vector3(0,0,1), new Vector3(0,1,1), new Vector3(0,1,0), new Vector3(0,0,0) },
            new[] { new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,1,0), new Vector3(0,1,0) },
            new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) },
            new[] { new Vector3(1,0,1), new Vector3(1,1,1), new Vector3(0,1,1), new Vector3(0,0,1) },
            new[] { new Vector3(0,0,0), new Vector3(0,1,0), new Vector3(1,1,0), new Vector3(1,0,0) }
        };

        /// <summary>
        /// Reusable main-thread scratch storage. Unity Mesh setters copy the supplied
        /// lists into native mesh buffers, so these managed lists can be cleared and
        /// reused for the next sequential chunk build instead of allocating per chunk.
        /// </summary>
        [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
        private struct BuildBinaryFaceRowsJob : IJobFor
        {
            [ReadOnly] public NativeArray<byte> BlockKinds;
            [WriteOnly] public NativeArray<uint> FaceRows;
            public int Size;
            public bool OnlyBoundarySlices;

            public void Execute(int rowIndex)
            {
                int sliceAndFace = rowIndex / Size;
                int face = sliceAndFace / Size;
                int slice = sliceAndFace - face * Size;
                int v = rowIndex - sliceAndFace * Size;
                FaceRows[rowIndex] = 0u;

                if (OnlyBoundarySlices)
                {
                    int boundarySlice = face == 0 || face == 2 || face == 4
                        ? Size - 1 : 0;
                    if (slice != boundarySlice) return;
                }

                ushort visibleMask = 0;
                ushort shapeCheckMask = 0;
                for (int u = 0; u < Size; u++)
                {
                    int localX, localY, localZ;
                    if (face <= 1)
                    {
                        localX = slice; localY = v; localZ = u;
                    }
                    else if (face <= 3)
                    {
                        localX = u; localY = slice; localZ = v;
                    }
                    else
                    {
                        localX = u; localY = v; localZ = slice;
                    }

                    int voxelIndex = localX + localZ * Size + localY * Size * Size;
                    byte currentKind = BlockKinds[voxelIndex];
                    if (currentKind == 0 || currentKind == ShapedSolidMarker) continue;

                    int nx = localX, ny = localY, nz = localZ;
                    switch (face)
                    {
                        case 0: nx++; break;
                        case 1: nx--; break;
                        case 2: ny++; break;
                        case 3: ny--; break;
                        case 4: nz++; break;
                        default: nz--; break;
                    }

                    bool inside = nx >= 0 && nx < Size &&
                                  ny >= 0 && ny < Size &&
                                  nz >= 0 && nz < Size;
                    bool requiresShapeCheck = !inside;
                    if (inside)
                    {
                        byte neighbor = BlockKinds[nx + nz * Size + ny * Size * Size];
                        if (neighbor > 0 && neighbor < ShapedSolidMarker)
                            continue;
                        requiresShapeCheck = neighbor == ShapedSolidMarker;
                    }

                    ushort bit = (ushort)(1u << u);
                    visibleMask |= bit;
                    if (requiresShapeCheck) shapeCheckMask |= bit;
                }

                FaceRows[rowIndex] = (uint)visibleMask | ((uint)shapeCheckMask << 16);
            }
        }

        private sealed class MeshBuildBuffers
        {
            public readonly List<Vector3> Vertices;
            public readonly List<Vector2> Uvs;
            public readonly List<Vector3> Normals;
            public readonly List<Vector4> Tangents;
            public readonly List<Vector4> MaterialParameters;
            public readonly List<int>[] TrianglesByMaterial;
            public readonly List<int> CombinedTriangles;
            public readonly List<int> Triangles;

            public MeshBuildBuffers(int materialCount, int vertexCapacity, int triangleCapacity)
            {
                Vertices = new List<Vector3>(vertexCapacity);
                Uvs = new List<Vector2>(vertexCapacity);
                Normals = new List<Vector3>(vertexCapacity);
                Tangents = new List<Vector4>(vertexCapacity);
                MaterialParameters = new List<Vector4>(vertexCapacity);
                CombinedTriangles = new List<int>(triangleCapacity);
                TrianglesByMaterial = new List<int>[materialCount];
                for (int i = 0; i < materialCount; i++)
                    TrianglesByMaterial[i] = new List<int>(triangleCapacity);
                Triangles = new List<int>(triangleCapacity);
            }

            public void Clear()
            {
                Vertices.Clear();
                Uvs.Clear();
                Normals.Clear();
                Tangents.Clear();
                MaterialParameters.Clear();
                CombinedTriangles.Clear();
                Triangles.Clear();
                for (int i = 0; i < TrianglesByMaterial.Length; i++)
                    TrianglesByMaterial[i].Clear();
            }
        }

        private static readonly MeshBuildBuffers TerrainBuffers =
            new MeshBuildBuffers(14, 8192, 512);
        private static readonly MeshBuildBuffers LayerSliceBuffers =
            new MeshBuildBuffers(15, 2048, 128);
        private static readonly MeshBuildBuffers WaterBuffers =
            new MeshBuildBuffers(1, 2048, 1536);
        private static readonly Vector3[] WaterFaceScratch = new Vector3[4];
        private static readonly Vector3[] WaterShapeFaceScratch = new Vector3[4];
        private static readonly Vector3[] WaterClipScratch = new Vector3[4];
        private static readonly float[] WaterNeighborhoodHeightScratch = new float[9];
        private static readonly float[] WaterNeighborhoodWaterloggedHeightScratch = new float[9];
        private static readonly Vector3Int[] WaterHorizontalDirections =
        {
            Vector3Int.left, Vector3Int.right,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };
        private static readonly Vector3Int[] WaterNeighborhoodDirections =
        {
            new Vector3Int(-1, 0, -1), new Vector3Int(0, 0, -1), new Vector3Int(1, 0, -1),
            Vector3Int.left, Vector3Int.right,
            new Vector3Int(-1, 0, 1), new Vector3Int(0, 0, 1), new Vector3Int(1, 0, 1)
        };
        private const float WaterShapeSurfaceOffset = 0.001f;

        // Full blocks store material IDs 1..14. Solid shaped voxels use 255.
        private const byte ShapedSolidMarker = byte.MaxValue;
        private const int BurstFaceRowCount =
            6 * VoxelConstants.ChunkSize * VoxelConstants.ChunkSize;
        private static readonly byte[] GreedyVoxelKeys = new byte[VoxelConstants.ChunkVolume];
        private static readonly byte[] GreedyBlockKinds = new byte[VoxelConstants.ChunkVolume];
        private static readonly byte[] GreedyShapeStates = new byte[VoxelConstants.ChunkVolume];
        private static readonly int[] GreedyShapeIndices = new int[VoxelConstants.ChunkVolume];
        private static readonly uint[] GreedyFaceRows = new uint[BurstFaceRowCount];
        private static readonly ushort[] GreedyMaterialRows =
            new ushort[VoxelMaterialCatalog.Count * VoxelConstants.ChunkSize];
        private static readonly Vector3[] GreedyQuadScratch = new Vector3[4];
        private static readonly Vector3[] TetraTriangleScratch = new Vector3[3];
        private static NativeArray<byte> BurstBlockKinds;
        private static NativeArray<uint> BurstFaceRows;
        private static bool _burstPathDisabled;
        private static bool _burstFailureLogged;
        private static bool _burstJobScheduled;
        private static long _burstJobStartTimestamp;

        public static int LastGreedySourceFaces { get; private set; }
        public static int LastGreedyQuads { get; private set; }
        public static int LastGreedyVerticesSaved { get; private set; }
        public static int LastGreedyTrianglesSaved { get; private set; }
        public static bool LastUsedSolidChunkFastPath { get; private set; }
        public static bool LastBurstJobUsed { get; private set; }
        public static bool LastBurstCompilerEnabled { get; private set; }
        public static float LastBurstJobMilliseconds { get; private set; }
        public static int LastBurstTaskCount { get; private set; }
        public static int LastBinaryVisibleFaces { get; private set; }

        private static void ResetGreedyMetrics()
        {
            LastGreedySourceFaces = 0;
            LastGreedyQuads = 0;
            LastGreedyVerticesSaved = 0;
            LastGreedyTrianglesSaved = 0;
            LastUsedSolidChunkFastPath = false;
            LastBurstJobUsed = false;
            LastBurstCompilerEnabled = BurstCompiler.IsEnabled;
            LastBurstJobMilliseconds = 0f;
            LastBurstTaskCount = 0;
            LastBinaryVisibleFaces = 0;
        }

        private static readonly Vector3[][] ShapeCornerCache = BuildShapeCornerCache();

        private static Vector3[][] BuildShapeCornerCache()
        {
            int count = (int)VoxelHammerState.Count;
            var cache = new Vector3[count][];
            for (int i = 0; i < count; i++)
                cache[i] = CreateShapeCorners((VoxelHammerState)i);
            return cache;
        }

        private static Vector3[] GetShapeCorners(VoxelHammerState state)
        {
            int index = (byte)state;
            return (uint)index < ShapeCornerCache.Length
                ? ShapeCornerCache[index]
                : ShapeCornerCache[0];
        }

        /// <summary>
        /// Returns the four vertical boundary heights used by a hammer shape,
        /// ordered north-west, north-east, south-east, south-west.
        /// </summary>
        public static Vector4 GetWaterSurfaceProfile(
            VoxelHammerState state, out bool ceilingFacing)
        {
            Vector3[] corners = GetShapeCorners(state);
            ceilingFacing = VoxelHammerClassifier.IsCeilingFacing(state);
            int ring = ceilingFacing ? 0 : 4;
            return new Vector4(
                corners[ring + 3].y,
                corners[ring + 2].y,
                corners[ring + 1].y,
                corners[ring].y);
        }

        private static readonly Vector3[][][] ShapeFaceCache = BuildShapeFaceCache();
        private static readonly Vector2[] FaceCoverageScratch = new Vector2[4];

        private static Vector3[][][] BuildShapeFaceCache()
        {
            var cache = new Vector3[ShapeCornerCache.Length][][];
            for (int shape = 0; shape < cache.Length; shape++)
            {
                cache[shape] = new Vector3[FaceDirections.Length][];
                for (int face = 0; face < FaceDirections.Length; face++)
                    cache[shape][face] = GetFaceFromCorners(ShapeCornerCache[shape], face);
            }
            return cache;
        }

        private static Vector3[] GetShapeFace(VoxelHammerState state, int face)
        {
            int shape = (byte)state;
            if ((uint)shape >= ShapeFaceCache.Length || (uint)face >= FaceDirections.Length)
                return FaceCorners[face];
            return ShapeFaceCache[shape][face];
        }

        public static Mesh Build(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            return Build(chunk, sampleWorldVoxel, _ => VoxelHammerState.FullBlock);
        }

        public static Mesh Build(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            return Build(chunk, sampleWorldVoxel, sampleWorldHammerState, false);
        }

        public static Mesh Build(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            bool useSingleTextureArrayMaterial)
        {
            return Build(
                chunk, sampleWorldVoxel, sampleWorldHammerState,
                useSingleTextureArrayMaterial, 0);
        }

        /// <summary>
        /// LOD1 flattens hammer-shaped terrain, LOD2 groups common terrain materials,
        /// and LOD3 unifies terrain-forming materials. Voxel occupancy stays unchanged,
        /// so adjacent chunks keep matching borders.
        /// </summary>
        public static Mesh Build(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            bool useSingleTextureArrayMaterial,
            int lodLevel)
        {
            lodLevel = Mathf.Clamp(lodLevel, 0, 3);
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));
            if (sampleWorldVoxel == null) throw new ArgumentNullException(nameof(sampleWorldVoxel));
            if (sampleWorldHammerState == null) throw new ArgumentNullException(nameof(sampleWorldHammerState));
            if (chunk.IsEmpty)
                return null;

            if (lodLevel > 0)
                return BuildCoarse(
                    chunk, sampleWorldVoxel, useSingleTextureArrayMaterial,
                    1 << lodLevel, lodLevel);

            ResetGreedyMetrics();
            Array.Clear(GreedyVoxelKeys, 0, GreedyVoxelKeys.Length);
            Array.Clear(GreedyBlockKinds, 0, GreedyBlockKinds.Length);
            TerrainBuffers.Clear();
            List<Vector3> vertices = TerrainBuffers.Vertices;
            List<Vector2> uvs = TerrainBuffers.Uvs;
            List<Vector3> normals = TerrainBuffers.Normals;
            List<Vector4> tangents = TerrainBuffers.Tangents;
            List<int>[] trianglesByMaterial = TerrainBuffers.TrianglesByMaterial;

            Vector3Int origin = chunk.WorldOrigin;
            bool fullySolidFullBlockChunk = true;
            int fullBlockVoxelCount = 0;
            int shapedVoxelCount = 0;

            // Classify into compact byte keys. Only unmanaged data crosses into Burst.
            // Save shaped indices so the main thread doesn't scan empty/full cells twice.
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                int index = x + z * VoxelConstants.ChunkSize +
                            y * VoxelConstants.ChunkSize * VoxelConstants.ChunkSize;
                VoxelType voxel = chunk.Get(x, y, z);
                if (!VoxelConstants.IsSolid(voxel))
                {
                    fullySolidFullBlockChunk = false;
                    continue;
                }

                if (IsStandaloneFactoryModel(voxel))
                {
                    // Not emitted here, but preserved as a solid neighbor occluder.
                    GreedyBlockKinds[index] = ShapedSolidMarker;
                    fullySolidFullBlockChunk = false;
                    continue;
                }

                VoxelHammerState state = chunk.GetHammerState(x, y, z);
                byte key = (byte)(GetMaterialIndex(voxel) + 1);
                GreedyVoxelKeys[index] = key;
                if (state == VoxelHammerState.FullBlock)
                {
                    GreedyBlockKinds[index] = key;
                    fullBlockVoxelCount++;
                }
                else
                {
                    GreedyBlockKinds[index] = ShapedSolidMarker;
                    GreedyShapeStates[index] = (byte)state;
                    GreedyShapeIndices[shapedVoxelCount++] = index;
                    fullySolidFullBlockChunk = false;
                }
            }

            fullySolidFullBlockChunk &= fullBlockVoxelCount == VoxelConstants.ChunkVolume;
            LastUsedSolidChunkFastPath = fullySolidFullBlockChunk;

            // Start the visibility rows on workers, then use the main thread to emit
            // detailed ramps/corners while the independent job runs.
            JobHandle visibilityHandle = ScheduleBinaryFaceVisibilityRows(fullySolidFullBlockChunk);
            try
            {
                for (int i = 0; i < shapedVoxelCount; i++)
                {
                    int index = GreedyShapeIndices[i];
                    int x = index % VoxelConstants.ChunkSize;
                    int z = (index / VoxelConstants.ChunkSize) % VoxelConstants.ChunkSize;
                    int y = index / (VoxelConstants.ChunkSize * VoxelConstants.ChunkSize);
                    VoxelHammerState state = (VoxelHammerState)GreedyShapeStates[index];

                    Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                    Vector3 localOrigin = new Vector3(x, y, z);
                    List<int> materialTriangles = trianglesByMaterial[GreedyVoxelKeys[index] - 1];
                    AddHammerShape(vertices, uvs, normals, tangents, materialTriangles,
                        localOrigin, worldCell, chunk, x, y, z, state,
                        sampleWorldVoxel, sampleWorldHammerState);
                }
            }
            finally
            {
                // Don't reuse native scratch until the job has definitely completed.
                CompleteBinaryFaceVisibilityRows(visibilityHandle);
            }

            BuildGreedyFullBlockFaces(
                vertices, uvs, normals, tangents, trianglesByMaterial,
                chunk, sampleWorldVoxel, sampleWorldHammerState, fullySolidFullBlockChunk);

            LastGreedyVerticesSaved = 4 * (LastGreedySourceFaces - LastGreedyQuads);
            LastGreedyTrianglesSaved = 2 * (LastGreedySourceFaces - LastGreedyQuads);

            int subMeshCount = trianglesByMaterial.Length;
            if (useSingleTextureArrayMaterial)
            {
                BuildSingleMaterialIndexBuffer(
                    vertices.Count,
                    trianglesByMaterial,
                    TerrainBuffers.MaterialParameters,
                    TerrainBuffers.CombinedTriangles);
                subMeshCount = 1;
            }

            var mesh = new Mesh
            {
                name = "ChunkMesh_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z +
                       (lodLevel > 0 ? "_LOD" + lodLevel : string.Empty),
                indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = subMeshCount
            };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            if (useSingleTextureArrayMaterial)
            {
                mesh.SetUVs(1, TerrainBuffers.MaterialParameters);
                mesh.SetTriangles(TerrainBuffers.CombinedTriangles, 0, false);
            }
            else
            {
                for (int i = 0; i < trianglesByMaterial.Length; i++)
                    mesh.SetTriangles(trianglesByMaterial[i], i, false);
            }
            mesh.RecalculateBounds();
            return mesh;
        }



        private const int MaximumCoarseCellsPerChunk = 8 * 8 * 8;
        private const byte NoCoarseMaterial = byte.MaxValue;
        private static readonly byte[] CoarseSolidScratch =
            new byte[MaximumCoarseCellsPerChunk];
        private static readonly byte[] CoarseFaceMaterialScratch =
            new byte[6 * MaximumCoarseCellsPerChunk];
        private static readonly int[] CoarseMaterialCounts =
            new int[VoxelMaterialCatalog.Count];
        private static readonly Vector3[] CoarseFacePolygonScratch =
            new Vector3[4];

        /// <summary>
        /// Builds a seam-aligned macro-voxel mesh for distant terrain. LOD1, LOD2
        /// and LOD3 represent source voxels as 2x2x2, 4x4x4 and 8x8x8 blocks.
        /// Every macro face keeps the material type sampled from its source voxels;
        /// this reduces geometry without remapping the terrain's material palette.
        /// </summary>
        private static Mesh BuildCoarse(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            bool useSingleTextureArrayMaterial,
            int blockSize,
            int lodLevel)
        {
            int dimension = VoxelConstants.ChunkSize / blockSize;
            int cellCount = dimension * dimension * dimension;
            Vector3Int chunkOrigin = chunk.WorldOrigin;

            ResetGreedyMetrics();
            LastUsedSolidChunkFastPath = false;
            Array.Clear(CoarseSolidScratch, 0, cellCount);
            for (int i = 0; i < 6 * cellCount; i++)
                CoarseFaceMaterialScratch[i] = NoCoarseMaterial;
            TerrainBuffers.Clear();

            for (int by = 0; by < dimension; by++)
            for (int bz = 0; bz < dimension; bz++)
            for (int bx = 0; bx < dimension; bx++)
            {
                int localX = bx * blockSize;
                int localY = by * blockSize;
                int localZ = bz * blockSize;
                if (!HasCoarseBlockSupport(
                        chunk, localX, localY, localZ, blockSize))
                    continue;

                int index = GetCoarseIndex(bx, by, bz, dimension);
                CoarseSolidScratch[index] = 1;
                for (int face = 0; face < 6; face++)
                {
                    int material = GetCoarseFaceMaterial(
                        chunk, localX, localY, localZ, blockSize, face);
                    if ((uint)material < (uint)VoxelMaterialCatalog.Count)
                        CoarseFaceMaterialScratch[
                            face * MaximumCoarseCellsPerChunk + index] = (byte)material;
                }
            }

            for (int face = 0; face < 6; face++)
            {
                for (int slice = 0; slice < dimension; slice++)
                {
                    // Each slice has an independent 2D greedy mask. Keeping the mask
                    // and quad emission inside this loop preserves the slice coordinate
                    // and prevents faces on different depth planes being merged.
                    Array.Clear(GreedyMaterialRows, 0, GreedyMaterialRows.Length);

                    for (int v = 0; v < dimension; v++)
                    for (int u = 0; u < dimension; u++)
                    {
                        int bx, by, bz;
                        GetCoarseFaceCell(face, slice, u, v, out bx, out by, out bz);
                        int index = GetCoarseIndex(bx, by, bz, dimension);
                        if (CoarseSolidScratch[index] == 0)
                            continue;

                        Vector3Int direction = FaceDirections[face];
                        int neighborX = bx + direction.x;
                        int neighborY = by + direction.y;
                        int neighborZ = bz + direction.z;
                        bool neighborSolid;
                        if ((uint)neighborX < (uint)dimension &&
                            (uint)neighborY < (uint)dimension &&
                            (uint)neighborZ < (uint)dimension)
                        {
                            neighborSolid = CoarseSolidScratch[
                                GetCoarseIndex(neighborX, neighborY, neighborZ, dimension)] != 0;
                        }
                        else
                        {
                            Vector3Int neighborOrigin = chunkOrigin +
                                new Vector3Int(
                                    bx * blockSize, by * blockSize, bz * blockSize) +
                                direction * blockSize;
                            neighborSolid = HasCoarseBlockSupport(
                                chunk, sampleWorldVoxel, neighborOrigin, blockSize);
                        }

                        if (neighborSolid)
                            continue;

                        byte material = CoarseFaceMaterialScratch[
                            face * MaximumCoarseCellsPerChunk + index];
                        if (material >= VoxelMaterialCatalog.Count)
                            continue;

                        GreedyMaterialRows[
                            material * VoxelConstants.ChunkSize + v] |= (ushort)(1u << u);
                        LastGreedySourceFaces++;
                    }

                    // Greedily emit rectangles for this face slice and material.
                    for (int material = 0; material < VoxelMaterialCatalog.Count; material++)
                    {
                        int rowBase = material * VoxelConstants.ChunkSize;
                        for (int v = 0; v < dimension; v++)
                        {
                            ushort rowBits = GreedyMaterialRows[rowBase + v];
                            while (rowBits != 0)
                            {
                                int u = TrailingZeroCount16(rowBits);
                                int width = 0;
                                ushort shifted = (ushort)(rowBits >> u);
                                while (u + width < dimension &&
                                       (shifted & (1u << width)) != 0)
                                    width++;

                                ushort widthMask =
                                    (ushort)(((1u << width) - 1u) << u);
                                int height = 1;
                                while (v + height < dimension &&
                                       (GreedyMaterialRows[rowBase + v + height] &
                                        widthMask) == widthMask)
                                    height++;

                                for (int row = 0; row < height; row++)
                                {
                                    int rowIndex = rowBase + v + row;
                                    GreedyMaterialRows[rowIndex] =
                                        (ushort)(GreedyMaterialRows[rowIndex] & ~widthMask);
                                }

                                BuildCoarseFacePolygon(
                                    face, slice, u, v, width, height,
                                    blockSize, CoarseFacePolygonScratch);
                                AddPlanarQuad(
                                    TerrainBuffers.Vertices,
                                    TerrainBuffers.Uvs,
                                    TerrainBuffers.Normals,
                                    TerrainBuffers.Tangents,
                                    TerrainBuffers.TrianglesByMaterial[material],
                                    Vector3.zero,
                                    CoarseFacePolygonScratch,
                                    0);
                                LastGreedyQuads++;
                                rowBits = GreedyMaterialRows[rowBase + v];
                            }
                        }
                    }
                }
            }

            LastGreedyVerticesSaved =
                4 * (LastGreedySourceFaces - LastGreedyQuads);
            LastGreedyTrianglesSaved =
                2 * (LastGreedySourceFaces - LastGreedyQuads);

            int subMeshCount = TerrainBuffers.TrianglesByMaterial.Length;
            if (useSingleTextureArrayMaterial)
            {
                BuildSingleMaterialIndexBuffer(
                    TerrainBuffers.Vertices.Count,
                    TerrainBuffers.TrianglesByMaterial,
                    TerrainBuffers.MaterialParameters,
                    TerrainBuffers.CombinedTriangles);
                subMeshCount = 1;
            }

            var mesh = new Mesh
            {
                name = "ChunkMesh_LOD" + lodLevel + "_Block" + blockSize + "_" +
                       chunk.Coordinate.x + "_" + chunk.Coordinate.y + "_" +
                       chunk.Coordinate.z,
                indexFormat = TerrainBuffers.Vertices.Count > 65535
                    ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = subMeshCount
            };
            mesh.SetVertices(TerrainBuffers.Vertices);
            mesh.SetUVs(0, TerrainBuffers.Uvs);
            mesh.SetNormals(TerrainBuffers.Normals);
            mesh.SetTangents(TerrainBuffers.Tangents);
            if (useSingleTextureArrayMaterial)
            {
                mesh.SetUVs(1, TerrainBuffers.MaterialParameters);
                mesh.SetTriangles(TerrainBuffers.CombinedTriangles, 0, false);
            }
            else
            {
                for (int i = 0; i < TerrainBuffers.TrianglesByMaterial.Length; i++)
                    mesh.SetTriangles(TerrainBuffers.TrianglesByMaterial[i], i, false);
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int GetCoarseIndex(int x, int y, int z, int dimension) =>
            x + z * dimension + y * dimension * dimension;

        private static void GetCoarseFaceCell(
            int face, int slice, int u, int v,
            out int x, out int y, out int z)
        {
            if (face <= 1)
            {
                x = slice; y = v; z = u;
            }
            else if (face <= 3)
            {
                x = u; y = slice; z = v;
            }
            else
            {
                x = u; y = v; z = slice;
            }
        }

        private static bool HasCoarseBlockSupport(
            ChunkData chunk, int localX, int localY, int localZ, int blockSize)
        {
            int supportedColumns = 0;
            int requiredColumns = (blockSize * blockSize + 1) / 2;
            for (int z = 0; z < blockSize; z++)
            for (int x = 0; x < blockSize; x++)
            {
                bool hasSolid = false;
                for (int y = 0; y < blockSize; y++)
                {
                    if (!IsLodRenderableSolid(
                            chunk.Get(localX + x, localY + y, localZ + z)))
                        continue;
                    hasSolid = true;
                    break;
                }
                if (hasSolid)
                    supportedColumns++;
            }
            return supportedColumns >= requiredColumns;
        }

        private static bool HasCoarseBlockSupport(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Vector3Int blockOrigin,
            int blockSize)
        {
            Vector3Int chunkOrigin = chunk.WorldOrigin;
            int supportedColumns = 0;
            int requiredColumns = (blockSize * blockSize + 1) / 2;
            for (int z = 0; z < blockSize; z++)
            for (int x = 0; x < blockSize; x++)
            {
                bool hasSolid = false;
                for (int y = 0; y < blockSize; y++)
                {
                    Vector3Int world = blockOrigin + new Vector3Int(x, y, z);
                    int localX = world.x - chunkOrigin.x;
                    int localY = world.y - chunkOrigin.y;
                    int localZ = world.z - chunkOrigin.z;
                    VoxelType type =
                        (uint)localX < VoxelConstants.ChunkSize &&
                        (uint)localY < VoxelConstants.ChunkSize &&
                        (uint)localZ < VoxelConstants.ChunkSize
                            ? chunk.Get(localX, localY, localZ)
                            : sampleWorldVoxel(world);
                    if (!IsLodRenderableSolid(type))
                        continue;
                    hasSolid = true;
                    break;
                }
                if (hasSolid)
                    supportedColumns++;
            }
            return supportedColumns >= requiredColumns;
        }

        private static bool IsLodRenderableSolid(VoxelType type) =>
            VoxelConstants.IsSolid(type) && !IsStandaloneFactoryModel(type);

        private static int GetCoarseFaceMaterial(
            ChunkData chunk, int x0, int y0, int z0, int blockSize, int face)
        {
            Array.Clear(CoarseMaterialCounts, 0, CoarseMaterialCounts.Length);
            if (face == 2 || face == 3)
            {
                bool takeTop = face == 2;
                for (int z = 0; z < blockSize; z++)
                for (int x = 0; x < blockSize; x++)
                {
                    for (int offset = 0; offset < blockSize; offset++)
                    {
                        int y = takeTop
                            ? y0 + blockSize - 1 - offset
                            : y0 + offset;
                        VoxelType type = chunk.Get(x0 + x, y, z0 + z);
                        if (!IsLodRenderableSolid(type))
                            continue;
                        CountCoarseMaterial(type);
                        break;
                    }
                }
            }
            else if (face == 0 || face == 1)
            {
                int x = face == 0 ? x0 + blockSize - 1 : x0;
                for (int y = 0; y < blockSize; y++)
                for (int z = 0; z < blockSize; z++)
                    CountCoarseMaterial(chunk.Get(x, y0 + y, z0 + z));
            }
            else
            {
                int z = face == 4 ? z0 + blockSize - 1 : z0;
                for (int y = 0; y < blockSize; y++)
                for (int x = 0; x < blockSize; x++)
                    CountCoarseMaterial(chunk.Get(x0 + x, y0 + y, z));
            }

            int bestMaterial = GetMostCommonCoarseMaterial();
            if (bestMaterial >= 0)
                return bestMaterial;

            Array.Clear(CoarseMaterialCounts, 0, CoarseMaterialCounts.Length);
            for (int y = 0; y < blockSize; y++)
            for (int z = 0; z < blockSize; z++)
            for (int x = 0; x < blockSize; x++)
                CountCoarseMaterial(chunk.Get(x0 + x, y0 + y, z0 + z));
            return GetMostCommonCoarseMaterial();
        }

        private static void CountCoarseMaterial(VoxelType type)
        {
            if (!IsLodRenderableSolid(type))
                return;
            int material = GetMaterialIndex(type);
            if ((uint)material < (uint)CoarseMaterialCounts.Length)
                CoarseMaterialCounts[material]++;
        }

        private static int GetMostCommonCoarseMaterial()
        {
            int bestMaterial = -1;
            int bestCount = 0;
            for (int i = 0; i < CoarseMaterialCounts.Length; i++)
            {
                if (CoarseMaterialCounts[i] <= bestCount)
                    continue;
                bestCount = CoarseMaterialCounts[i];
                bestMaterial = i;
            }
            return bestMaterial;
        }

        private static void BuildCoarseFacePolygon(
            int face, int slice, int u, int v, int width, int height,
            int blockSize, Vector3[] polygon)
        {
            float planeLow = slice * blockSize;
            float planeHigh = (slice + 1) * blockSize;
            float uLow = u * blockSize;
            float uHigh = (u + width) * blockSize;
            float vLow = v * blockSize;
            float vHigh = (v + height) * blockSize;
            switch (face)
            {
                case 0: // East
                    polygon[0] = new Vector3(planeHigh, vLow, uLow);
                    polygon[1] = new Vector3(planeHigh, vHigh, uLow);
                    polygon[2] = new Vector3(planeHigh, vHigh, uHigh);
                    polygon[3] = new Vector3(planeHigh, vLow, uHigh);
                    break;
                case 1: // West
                    polygon[0] = new Vector3(planeLow, vLow, uHigh);
                    polygon[1] = new Vector3(planeLow, vHigh, uHigh);
                    polygon[2] = new Vector3(planeLow, vHigh, uLow);
                    polygon[3] = new Vector3(planeLow, vLow, uLow);
                    break;
                case 2: // Top
                    polygon[0] = new Vector3(uLow, planeHigh, vHigh);
                    polygon[1] = new Vector3(uHigh, planeHigh, vHigh);
                    polygon[2] = new Vector3(uHigh, planeHigh, vLow);
                    polygon[3] = new Vector3(uLow, planeHigh, vLow);
                    break;
                case 3: // Bottom
                    polygon[0] = new Vector3(uLow, planeLow, vLow);
                    polygon[1] = new Vector3(uHigh, planeLow, vLow);
                    polygon[2] = new Vector3(uHigh, planeLow, vHigh);
                    polygon[3] = new Vector3(uLow, planeLow, vHigh);
                    break;
                case 4: // North
                    polygon[0] = new Vector3(uHigh, vLow, planeHigh);
                    polygon[1] = new Vector3(uHigh, vHigh, planeHigh);
                    polygon[2] = new Vector3(uLow, vHigh, planeHigh);
                    polygon[3] = new Vector3(uLow, vLow, planeHigh);
                    break;
                default: // South
                    polygon[0] = new Vector3(uLow, vLow, planeLow);
                    polygon[1] = new Vector3(uLow, vHigh, planeLow);
                    polygon[2] = new Vector3(uHigh, vHigh, planeLow);
                    polygon[3] = new Vector3(uHigh, vLow, planeLow);
                    break;
            }
        }

        /// <summary>
        /// Combines all terrain material index lists into one index buffer. Each emitted
        /// vertex belongs to one material only, so TEXCOORD1 can safely carry that
        /// material's texture-array slice and PBR scalars without changing geometry.
        /// </summary>
        private static void BuildSingleMaterialIndexBuffer(
            int vertexCount,
            List<int>[] trianglesByMaterial,
            List<Vector4> materialParameters,
            List<int> combinedTriangles)
        {
            materialParameters.Clear();
            for (int i = 0; i < vertexCount; i++)
                materialParameters.Add(Vector4.zero);

            combinedTriangles.Clear();
            for (int materialIndex = 0;
                 materialIndex < VoxelMaterialCatalog.Count && materialIndex < trianglesByMaterial.Length;
                 materialIndex++)
            {
                List<int> source = trianglesByMaterial[materialIndex];
                Vector4 payload = VoxelMaterialCatalog.GetVertexPayload(materialIndex);
                for (int i = 0; i < source.Count; i++)
                {
                    int vertexIndex = source[i];
                    if ((uint)vertexIndex >= (uint)vertexCount)
                        continue;

                    materialParameters[vertexIndex] = payload;
                    combinedTriangles.Add(vertexIndex);
                }
            }
        }

        private static JobHandle ScheduleBinaryFaceVisibilityRows(bool fullySolidFullBlockChunk)
        {
            Array.Clear(GreedyFaceRows, 0, GreedyFaceRows.Length);
            LastBurstTaskCount = BurstFaceRowCount;
            _burstJobScheduled = false;

            if (_burstPathDisabled)
            {
                BuildBinaryFaceVisibilityRowsScalar(fullySolidFullBlockChunk);
                return default;
            }

            long timer = VoxelWorldDiagnostics.StartTimer();
            try
            {
                EnsureBurstBuffers();
                for (int i = 0; i < GreedyBlockKinds.Length; i++)
                    BurstBlockKinds[i] = GreedyBlockKinds[i];

                var job = new BuildBinaryFaceRowsJob
                {
                    BlockKinds = BurstBlockKinds,
                    FaceRows = BurstFaceRows,
                    Size = VoxelConstants.ChunkSize,
                    OnlyBoundarySlices = fullySolidFullBlockChunk
                };
                JobHandle handle = job.ScheduleParallel(BurstFaceRowCount, 32, default);
                _burstJobStartTimestamp = timer;
                _burstJobScheduled = true;
                LastBurstCompilerEnabled = BurstCompiler.IsEnabled;
                return handle;
            }
            catch (Exception exception)
            {
                _burstPathDisabled = true;
                if (!_burstFailureLogged)
                {
                    Debug.LogWarning(
                        "Project Reclaim: Burst visibility jobs failed; using the binary main-thread fallback. " +
                        exception.Message);
                    _burstFailureLogged = true;
                }
                BuildBinaryFaceVisibilityRowsScalar(fullySolidFullBlockChunk);
                LastBurstJobMilliseconds = VoxelWorldDiagnostics.ElapsedMilliseconds(timer);
                return default;
            }
        }

        private static void CompleteBinaryFaceVisibilityRows(JobHandle handle)
        {
            if (!_burstJobScheduled)
                return;

            try
            {
                handle.Complete();
                for (int i = 0; i < GreedyFaceRows.Length; i++)
                    GreedyFaceRows[i] = BurstFaceRows[i];
                LastBurstJobUsed = true;
            }
            catch (Exception exception)
            {
                _burstPathDisabled = true;
                if (!_burstFailureLogged)
                {
                    Debug.LogWarning(
                        "Project Reclaim: Burst visibility job failed during completion; using the binary main-thread fallback. " +
                        exception.Message);
                    _burstFailureLogged = true;
                }
                BuildBinaryFaceVisibilityRowsScalar(false);
                LastBurstJobUsed = false;
            }
            finally
            {
                LastBurstJobMilliseconds =
                    VoxelWorldDiagnostics.ElapsedMilliseconds(_burstJobStartTimestamp);
                _burstJobScheduled = false;
            }
        }

        private static void EnsureBurstBuffers()
        {
            if (!BurstBlockKinds.IsCreated ||
                BurstBlockKinds.Length != VoxelConstants.ChunkVolume)
            {
                if (BurstBlockKinds.IsCreated) BurstBlockKinds.Dispose();
                BurstBlockKinds = new NativeArray<byte>(
                    VoxelConstants.ChunkVolume, Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            if (!BurstFaceRows.IsCreated || BurstFaceRows.Length != BurstFaceRowCount)
            {
                if (BurstFaceRows.IsCreated) BurstFaceRows.Dispose();
                BurstFaceRows = new NativeArray<uint>(
                    BurstFaceRowCount, Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }
        }

        private static void BuildBinaryFaceVisibilityRowsScalar(bool fullySolidFullBlockChunk)
        {
            int size = VoxelConstants.ChunkSize;
            for (int face = 0; face < 6; face++)
            for (int slice = 0; slice < size; slice++)
            {
                if (fullySolidFullBlockChunk)
                {
                    int edge = face == 0 || face == 2 || face == 4 ? size - 1 : 0;
                    if (slice != edge) continue;
                }

                for (int v = 0; v < size; v++)
                {
                    ushort visible = 0;
                    ushort shapeCheck = 0;
                    for (int u = 0; u < size; u++)
                    {
                        int x, y, z;
                        if (face <= 1) { x = slice; y = v; z = u; }
                        else if (face <= 3) { x = u; y = slice; z = v; }
                        else { x = u; y = v; z = slice; }

                        byte kind = GreedyBlockKinds[x + z * size + y * size * size];
                        if (kind == 0 || kind == ShapedSolidMarker) continue;

                        int nx = x, ny = y, nz = z;
                        switch (face)
                        {
                            case 0: nx++; break;
                            case 1: nx--; break;
                            case 2: ny++; break;
                            case 3: ny--; break;
                            case 4: nz++; break;
                            default: nz--; break;
                        }

                        bool inside = nx >= 0 && nx < size &&
                                      ny >= 0 && ny < size &&
                                      nz >= 0 && nz < size;
                        bool special = !inside;
                        if (inside)
                        {
                            byte neighbor = GreedyBlockKinds[nx + nz * size + ny * size * size];
                            if (neighbor > 0 && neighbor < ShapedSolidMarker) continue;
                            special = neighbor == ShapedSolidMarker;
                        }

                        ushort bit = (ushort)(1u << u);
                        visible |= bit;
                        if (special) shapeCheck |= bit;
                    }

                    int row = (face * size + slice) * size + v;
                    GreedyFaceRows[row] = (uint)visible | ((uint)shapeCheck << 16);
                }
            }
        }

        private static void BuildGreedyFullBlockFaces(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int>[] trianglesByMaterial,
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            bool fullySolidFullBlockChunk)
        {
            Vector3Int origin = chunk.WorldOrigin;
            int size = VoxelConstants.ChunkSize;

            for (int face = 0; face < FaceDirections.Length; face++)
            for (int slice = fullySolidFullBlockChunk
                    ? ((face == 0 || face == 2 || face == 4) ? size - 1 : 0)
                    : 0;
                 slice < (fullySolidFullBlockChunk
                    ? ((face == 0 || face == 2 || face == 4) ? size : 1)
                    : size);
                 slice++)
            {
                Array.Clear(GreedyMaterialRows, 0, GreedyMaterialRows.Length);

                for (int v = 0; v < size; v++)
                {
                    int row = (face * size + slice) * size + v;
                    uint packed = GreedyFaceRows[row];
                    ushort visible = (ushort)(packed & 0xffffu);
                    ushort shapeCheck = (ushort)(packed >> 16);

                    while (visible != 0)
                    {
                        int u = TrailingZeroCount16(visible);
                        ushort bit = (ushort)(1u << u);
                        visible = (ushort)(visible & ~bit);

                        int x, y, z;
                        if (face <= 1) { x = slice; y = v; z = u; }
                        else if (face <= 3) { x = u; y = slice; z = v; }
                        else { x = u; y = v; z = slice; }

                        int index = x + z * size + y * size * size;
                        byte materialKey = GreedyVoxelKeys[index];
                        if (materialKey == 0) continue;

                        if ((shapeCheck & bit) != 0)
                        {
                            Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                            if (IsFaceFullyOccludedByNeighbor(
                                    FaceCorners[face], face, worldCell, chunk,
                                    x, y, z, sampleWorldVoxel, sampleWorldHammerState))
                                continue;
                        }

                        GreedyMaterialRows[(materialKey - 1) * size + v] |= bit;
                        LastGreedySourceFaces++;
                    }
                }

                // 16-bit rows make rectangle extraction a sequence of bit runs and
                // row intersections, rather than a byte-by-byte 2D mask scan.
                for (int material = 0; material < VoxelMaterialCatalog.Count; material++)
                {
                    int rowBase = material * size;
                    for (int v = 0; v < size; v++)
                    {
                        ushort rowBits = GreedyMaterialRows[rowBase + v];
                        while (rowBits != 0)
                        {
                            int u = TrailingZeroCount16(rowBits);
                            int width = 0;
                            ushort shifted = (ushort)(rowBits >> u);
                            while (u + width < size && (shifted & (1u << width)) != 0)
                                width++;

                            ushort widthMask = width == size
                                ? ushort.MaxValue
                                : (ushort)(((1u << width) - 1u) << u);
                            int height = 1;
                            while (v + height < size &&
                                   (GreedyMaterialRows[rowBase + v + height] & widthMask) == widthMask)
                                height++;

                            for (int row = 0; row < height; row++)
                            {
                                int index = rowBase + v + row;
                                GreedyMaterialRows[index] =
                                    (ushort)(GreedyMaterialRows[index] & ~widthMask);
                            }
                            rowBits = (ushort)(rowBits & ~widthMask);

                            SetGreedyQuad(face, slice, u, v, width, height);
                            AddPlanarQuad(
                                vertices, uvs, normals, tangents,
                                trianglesByMaterial[material],
                                Vector3.zero, GreedyQuadScratch,
                                GetQuadTriangulationFlags(VoxelHammerState.FullBlock, face));
                            LastGreedyQuads++;
                        }
                    }
                }
            }

            LastBinaryVisibleFaces = LastGreedySourceFaces;
        }

        private static int TrailingZeroCount16(ushort value)
        {
            int count = 0;
            while ((value & 1) == 0)
            {
                value >>= 1;
                count++;
            }
            return count;
        }

        public static void ReleaseJobBuffers()
        {
            if (BurstBlockKinds.IsCreated) BurstBlockKinds.Dispose();
            if (BurstFaceRows.IsCreated) BurstFaceRows.Dispose();
            BurstBlockKinds = default;
            BurstFaceRows = default;
            _burstPathDisabled = false;
            _burstFailureLogged = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetJobBuffersForPlayMode()
        {
            ReleaseJobBuffers();
        }

        /// <summary>
        /// Fills a rectangle in the same winding order as FaceCorners for each face.
        /// UVs are projected from these chunk-local world coordinates, preserving one
        /// texture repeat per voxel across the merged rectangle.
        /// </summary>
        private static void SetGreedyQuad(
            int face, int slice, int u, int v, int width, int height)
        {
            float plane = slice;
            float u0 = u;
            float u1 = u + width;
            float v0 = v;
            float v1 = v + height;

            switch (face)
            {
                case 0: // +X: u=Z, v=Y
                    plane += 1f;
                    GreedyQuadScratch[0] = new Vector3(plane, v0, u0);
                    GreedyQuadScratch[1] = new Vector3(plane, v1, u0);
                    GreedyQuadScratch[2] = new Vector3(plane, v1, u1);
                    GreedyQuadScratch[3] = new Vector3(plane, v0, u1);
                    break;
                case 1: // -X
                    GreedyQuadScratch[0] = new Vector3(plane, v0, u1);
                    GreedyQuadScratch[1] = new Vector3(plane, v1, u1);
                    GreedyQuadScratch[2] = new Vector3(plane, v1, u0);
                    GreedyQuadScratch[3] = new Vector3(plane, v0, u0);
                    break;
                case 2: // +Y: u=X, v=Z
                    plane += 1f;
                    GreedyQuadScratch[0] = new Vector3(u0, plane, v1);
                    GreedyQuadScratch[1] = new Vector3(u1, plane, v1);
                    GreedyQuadScratch[2] = new Vector3(u1, plane, v0);
                    GreedyQuadScratch[3] = new Vector3(u0, plane, v0);
                    break;
                case 3: // -Y
                    GreedyQuadScratch[0] = new Vector3(u0, plane, v0);
                    GreedyQuadScratch[1] = new Vector3(u1, plane, v0);
                    GreedyQuadScratch[2] = new Vector3(u1, plane, v1);
                    GreedyQuadScratch[3] = new Vector3(u0, plane, v1);
                    break;
                case 4: // +Z: u=X, v=Y
                    plane += 1f;
                    GreedyQuadScratch[0] = new Vector3(u1, v0, plane);
                    GreedyQuadScratch[1] = new Vector3(u1, v1, plane);
                    GreedyQuadScratch[2] = new Vector3(u0, v1, plane);
                    GreedyQuadScratch[3] = new Vector3(u0, v0, plane);
                    break;
                default: // -Z
                    GreedyQuadScratch[0] = new Vector3(u0, v0, plane);
                    GreedyQuadScratch[1] = new Vector3(u0, v1, plane);
                    GreedyQuadScratch[2] = new Vector3(u1, v1, plane);
                    GreedyQuadScratch[3] = new Vector3(u1, v0, plane);
                    break;
            }
        }

        /// <summary>Top-down factory support layer, rendered from the same eight-corner shape.</summary>
        public static Mesh BuildLayerSlice(ChunkData chunk, int worldY)
        {
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));

            ResetGreedyMetrics();
            LayerSliceBuffers.Clear();
            List<Vector3> vertices = LayerSliceBuffers.Vertices;
            List<Vector2> uvs = LayerSliceBuffers.Uvs;
            List<Vector3> normals = LayerSliceBuffers.Normals;
            List<Vector4> tangents = LayerSliceBuffers.Tangents;
            List<int>[] trianglesByMaterial = LayerSliceBuffers.TrianglesByMaterial;

            Vector3Int origin = chunk.WorldOrigin;
            int localY = worldY - origin.y;
            if ((uint)localY < VoxelConstants.ChunkSize)
            {
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    VoxelType voxel = chunk.Get(x, localY, z);
                    Vector3 localOrigin = new Vector3(x, localY, z);
                    if (voxel == VoxelType.Water)
                    {
                        AddPlanarQuad(vertices, uvs, normals, tangents, trianglesByMaterial[14],
                            localOrigin, FaceCorners[2],
                            GetQuadTriangulationFlags(VoxelHammerState.FullBlock, 2));
                        continue;
                    }

                    if (!VoxelConstants.IsSolid(voxel) || IsStandaloneFactoryModel(voxel))
                        continue;

                    VoxelHammerState shape = chunk.GetHammerState(x, localY, z);
                    if (IsCeilingState(shape))
                    {
                        AddPolygon(vertices, uvs, normals, tangents,
                            trianglesByMaterial[GetMaterialIndex(voxel)],
                            localOrigin, FaceCorners[2],
                            GetQuadTriangulationFlags(VoxelHammerState.FullBlock, 2));
                    }
                    else
                    {
                        Vector3[] corners = GetShapeCorners(shape);
                        AddCornerFace(vertices, uvs, normals, tangents,
                            trianglesByMaterial[GetMaterialIndex(voxel)],
                            localOrigin, corners, 2, shape);
                    }
                }
            }

            var mesh = new Mesh
            {
                name = "FactoryLayerSlice_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z + "_Y" + worldY,
                indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = trianglesByMaterial.Length
            };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            for (int i = 0; i < trianglesByMaterial.Length; i++)
                mesh.SetTriangles(trianglesByMaterial[i], i, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Builds Minecraft-style exposed fluid faces. Water hides internal faces
        /// against other water cells, while partial hammer shapes only occlude the
        /// portion of a boundary that their face actually covers.
        /// </summary>
        public static Mesh BuildWater(
            ChunkData chunk,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));
            if (sampleWorldVoxel == null) throw new ArgumentNullException(nameof(sampleWorldVoxel));
            if (sampleWorldWaterState == null) throw new ArgumentNullException(nameof(sampleWorldWaterState));
            if (sampleWorldHammerState == null) throw new ArgumentNullException(nameof(sampleWorldHammerState));

            WaterBuffers.Clear();
            List<Vector3> vertices = WaterBuffers.Vertices;
            List<Vector2> uvs = WaterBuffers.Uvs;
            List<Vector3> normals = WaterBuffers.Normals;
            List<Vector4> tangents = WaterBuffers.Tangents;
            List<int> triangles = WaterBuffers.Triangles;
            Vector3Int origin = chunk.WorldOrigin;

            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                byte state = chunk.GetWaterState(x, y, z);
                if (state == VoxelWaterState.Empty)
                {
                    // Ramps/corners remain solid and never store water. If an
                    // adjacent liquid surface reaches them, render a derived
                    // water film over only the portion below that water level.
                    if (chunk.GetSolidVoxelType(x, y, z) != VoxelType.Air)
                        AddWaterOnShapedSurface(
                            chunk, x, y, z, origin + new Vector3Int(x, y, z),
                            sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState);

                    continue;
                }

                float height = VoxelWaterState.GetSurfaceHeight(state);
                Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                Vector3Int above = worldCell + Vector3Int.up;
                byte aboveState = sampleWorldWaterState(above);

                // Each shared corner averages the water cells that touch it.
                // Both cells bordering an edge calculate the same two endpoint
                // heights, so sloped surfaces meet continuously across chunks.
                GetInterpolatedWaterCornerHeights(
                    worldCell, height,
                    sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState,
                    out float h00, out float h01, out float h11, out float h10);

                // Water above hides this top only when the current interpolated
                // surface reaches the full cell boundary at every corner.
                bool topHiddenByWater = aboveState != VoxelWaterState.Empty &&
                    height >= 0.9999f &&
                    h00 >= 0.9999f && h01 >= 0.9999f &&
                    h11 >= 0.9999f && h10 >= 0.9999f;
                if (!topHiddenByWater)
                {
                    WaterFaceScratch[0] = new Vector3(x, y + h00, z);
                    WaterFaceScratch[1] = new Vector3(x, y + h01, z + 1f);
                    WaterFaceScratch[2] = new Vector3(x + 1f, y + h11, z + 1f);
                    WaterFaceScratch[3] = new Vector3(x + 1f, y + h10, z);

                    if (!IsFaceFullyOccludedByNeighbor(
                            WaterFaceScratch, 2, worldCell, chunk,
                            x, y, z, sampleWorldVoxel, sampleWorldHammerState))
                    {
                        AddWaterTopQuad(vertices, uvs, normals, tangents, triangles,
                            WaterFaceScratch[0], WaterFaceScratch[1],
                            WaterFaceScratch[2], WaterFaceScratch[3]);
                    }
                }

                // A bottom face closes suspended/overhanging fluid geometry.
                // Falling columns remain open underneath so waterfalls do not
                // become capped sheets.
                Vector3Int below = worldCell + Vector3Int.down;
                byte belowState = sampleWorldWaterState(below);
                // Any water state below occupies the neighboring water cell;
                // do not emit a bottom face into that fluid column.
                bool belowContainsWater = belowState != VoxelWaterState.Empty;
                if (!VoxelWaterState.IsFalling(state) && !belowContainsWater)
                {
                    WaterFaceScratch[0] = new Vector3(x, y, z);
                    WaterFaceScratch[1] = new Vector3(x + 1f, y, z);
                    WaterFaceScratch[2] = new Vector3(x + 1f, y, z + 1f);
                    WaterFaceScratch[3] = new Vector3(x, y, z + 1f);

                    if (!IsFaceFullyOccludedByNeighbor(
                            WaterFaceScratch, 3, worldCell, chunk,
                            x, y, z, sampleWorldVoxel, sampleWorldHammerState))
                    {
                        AddWaterQuad(vertices, uvs, normals, tangents, triangles,
                            WaterFaceScratch[0], WaterFaceScratch[1],
                            WaterFaceScratch[2], WaterFaceScratch[3], Vector3.down);
                    }
                }

                // East, west, north, south. Side faces are clipped against the
                // neighbor's real hammer shape instead of treating every solid
                // voxel as a full cube.
                AddWaterSide(chunk, worldCell, x, y, z, h00, h01, h11, h10,
                    Vector3Int.right, 0, vertices, uvs, normals, tangents, triangles,
                    sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState);
                AddWaterSide(chunk, worldCell, x, y, z, h00, h01, h11, h10,
                    Vector3Int.left, 1, vertices, uvs, normals, tangents, triangles,
                    sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState);
                AddWaterSide(chunk, worldCell, x, y, z, h00, h01, h11, h10,
                    new Vector3Int(0, 0, 1), 4, vertices, uvs, normals, tangents, triangles,
                    sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState);
                AddWaterSide(chunk, worldCell, x, y, z, h00, h01, h11, h10,
                    new Vector3Int(0, 0, -1), 5, vertices, uvs, normals, tangents, triangles,
                    sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState);
            }

            if (vertices.Count == 0)
                return null;

            var mesh = new Mesh
            {
                name = "WaterMesh_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z,
                indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = 1
            };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetTriangles(triangles, 0, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddWaterOnShapedSurface(
            ChunkData chunk,
            int x, int y, int z,
            Vector3Int worldCell,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            VoxelHammerState shape = chunk.GetHammerState(x, y, z);
            if (shape == VoxelHammerState.FullBlock)
                return;

            Vector4 surfaceProfile = GetWaterSurfaceProfile(shape, out bool ceilingFacing);
            if (ceilingFacing)
                return;

            // Shaped solids never store water. They can nevertheless be
            // waterlogged for rendering when actual water or another
            // waterlogged hammer touches one of their cardinal sides.
            float adjacentWaterHeight = 0f;
            for (int i = 0; i < WaterHorizontalDirections.Length; i++)
            {
                adjacentWaterHeight = Mathf.Max(
                    adjacentWaterHeight,
                    SampleWaterHeight(
                        worldCell + WaterNeighborhoodDirections[i],
                        sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState,
                        out _));
            }
            if (adjacentWaterHeight <= 0f)
                return;

            GetInterpolatedWaterCornerHeights(
                worldCell, 0f,
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState,
                out float h00, out float h01, out float h11, out float h10);

            // Keep valid local interpolation, but extend the adjacent water
            // level across corners with no wet samples. This avoids an
            // artificial taper to y=0 along ramp/corner solid boundaries.
            if (h00 <= 0f) h00 = adjacentWaterHeight;
            if (h01 <= 0f) h01 = adjacentWaterHeight;
            if (h11 <= 0f) h11 = adjacentWaterHeight;
            if (h10 <= 0f) h10 = adjacentWaterHeight;

            // Terrain profile order is NW, NE, SE, SW.
            WaterShapeFaceScratch[0] = new Vector3(x, y + surfaceProfile.x, z + 1f);
            WaterShapeFaceScratch[1] = new Vector3(x + 1f, y + surfaceProfile.y, z + 1f);
            WaterShapeFaceScratch[2] = new Vector3(x + 1f, y + surfaceProfile.z, z);
            WaterShapeFaceScratch[3] = new Vector3(x, y + surfaceProfile.w, z);

            float waterNW = y + h01 + WaterShapeSurfaceOffset;
            float waterNE = y + h11 + WaterShapeSurfaceOffset;
            float waterSE = y + h10 + WaterShapeSurfaceOffset;
            float waterSW = y + h00 + WaterShapeSurfaceOffset;

            byte quadFlags = GetQuadTriangulationFlags(shape, 2);
            if ((quadFlags & 0x2) != 0)
                return;

            bool alternateDiagonal = (quadFlags & 0x1) != 0;
            if (alternateDiagonal)
            {
                AddWaterShapeTriangle(
                    WaterShapeFaceScratch[0], WaterShapeFaceScratch[1],
                    WaterShapeFaceScratch[3], waterNW, waterNE, waterSW);
                AddWaterShapeTriangle(
                    WaterShapeFaceScratch[1], WaterShapeFaceScratch[2],
                    WaterShapeFaceScratch[3], waterNE, waterSE, waterSW);
            }
            else
            {
                AddWaterShapeTriangle(
                    WaterShapeFaceScratch[0], WaterShapeFaceScratch[1],
                    WaterShapeFaceScratch[2], waterNW, waterNE, waterSE);
                AddWaterShapeTriangle(
                    WaterShapeFaceScratch[0], WaterShapeFaceScratch[2],
                    WaterShapeFaceScratch[3], waterNW, waterSE, waterSW);
            }
        }

        private static void AddWaterShapeTriangle(
            Vector3 a, Vector3 b, Vector3 c,
            float waterSurfaceA, float waterSurfaceB, float waterSurfaceC)
        {
            int clippedCount = ClipTriangleToWaterSurface(
                a, b, c, waterSurfaceA, waterSurfaceB, waterSurfaceC,
                WaterClipScratch);
            if (clippedCount < 3)
                return;

            float area = 0f;
            for (int i = 0; i < clippedCount; i++)
            {
                Vector3 current = WaterClipScratch[i];
                Vector3 next = WaterClipScratch[(i + 1) % clippedCount];
                area += current.x * next.z - next.x * current.z;
            }
            if (Mathf.Abs(area) <= 0.000001f)
                return;

            Vector3 normal = Vector3.Cross(
                WaterClipScratch[1] - WaterClipScratch[0],
                WaterClipScratch[2] - WaterClipScratch[0]).normalized;
            if (normal.y < 0f)
                normal = -normal;

            int first = WaterBuffers.Vertices.Count;
            for (int i = 0; i < clippedCount; i++)
            {
                Vector3 vertex = WaterClipScratch[i];
                WaterBuffers.Vertices.Add(vertex);
                WaterBuffers.Uvs.Add(new Vector2(vertex.x, vertex.z));
                WaterBuffers.Normals.Add(normal);
                WaterBuffers.Tangents.Add(new Vector4(1f, 0f, 0f, 1f));
            }

            for (int i = 1; i < clippedCount - 1; i++)
            {
                WaterBuffers.Triangles.Add(first);
                WaterBuffers.Triangles.Add(first + i);
                WaterBuffers.Triangles.Add(first + i + 1);
            }
        }

        private static int ClipTriangleToWaterSurface(
            Vector3 a, Vector3 b, Vector3 c,
            float waterA, float waterB, float waterC,
            Vector3[] output)
        {
            Vector3 previous = c;
            float previousWater = waterC;
            bool previousInside = previous.y <= previousWater + 0.000001f;
            int outputCount = 0;

            ClipWaterSurfaceEdge(a, waterA, previous, previousWater, previousInside,
                output, ref outputCount, out previous, out previousWater, out previousInside);
            ClipWaterSurfaceEdge(b, waterB, previous, previousWater, previousInside,
                output, ref outputCount, out previous, out previousWater, out previousInside);
            ClipWaterSurfaceEdge(c, waterC, previous, previousWater, previousInside,
                output, ref outputCount, out previous, out previousWater, out previousInside);
            return outputCount;
        }

        private static void ClipWaterSurfaceEdge(
            Vector3 current,
            float currentWater,
            Vector3 previous,
            float previousWater,
            bool previousInside,
            Vector3[] output,
            ref int outputCount,
            out Vector3 nextPrevious,
            out float nextPreviousWater,
            out bool nextPreviousInside)
        {
            bool currentInside = current.y <= currentWater + 0.000001f;
            if (currentInside != previousInside)
            {
                float previousGap = previousWater - previous.y;
                float currentGap = currentWater - current.y;
                float denominator = previousGap - currentGap;
                float t = Mathf.Abs(denominator) > 0.000001f
                    ? Mathf.Clamp01(previousGap / denominator)
                    : 0f;
                Vector3 intersection = Vector3.Lerp(previous, current, t);
                intersection.y = Mathf.Lerp(previousWater, currentWater, t);
                output[outputCount++] = intersection;
            }

            if (currentInside)
            {
                Vector3 surfaceVertex = current;
                surfaceVertex.y = currentWater;
                output[outputCount++] = surfaceVertex;
            }

            nextPrevious = current;
            nextPreviousWater = currentWater;
            nextPreviousInside = currentInside;
        }

        private static void AddWaterSide(
            ChunkData chunk,
            Vector3Int worldCell,
            int x, int y, int z,
            float h00, float h01, float h11, float h10,
            Vector3Int direction,
            int face,
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            Vector3Int neighborPosition = worldCell + direction;

            // Actual water hides the shared boundary. A floor-facing ramp/corner
            // also hides it: the boundary is covered by solid terrain beneath
            // its profile and by the derived water film above that profile.
            if (sampleWorldWaterState(neighborPosition) != VoxelWaterState.Empty ||
                IsFloorFacingShapedWaterNeighbor(
                    neighborPosition, sampleWorldVoxel, sampleWorldWaterState,
                    sampleWorldHammerState))
                return;

            switch (face)
            {
                case 0: // East, +X
                    WaterFaceScratch[0] = new Vector3(x + 1f, y, z);
                    WaterFaceScratch[1] = new Vector3(x + 1f, y + h10, z);
                    WaterFaceScratch[2] = new Vector3(x + 1f, y + h11, z + 1f);
                    WaterFaceScratch[3] = new Vector3(x + 1f, y, z + 1f);
                    break;

                case 1: // West, -X
                    WaterFaceScratch[0] = new Vector3(x, y, z + 1f);
                    WaterFaceScratch[1] = new Vector3(x, y + h01, z + 1f);
                    WaterFaceScratch[2] = new Vector3(x, y + h00, z);
                    WaterFaceScratch[3] = new Vector3(x, y, z);
                    break;

                case 4: // North, +Z
                    WaterFaceScratch[0] = new Vector3(x, y, z + 1f);
                    WaterFaceScratch[1] = new Vector3(x + 1f, y, z + 1f);
                    WaterFaceScratch[2] = new Vector3(x + 1f, y + h11, z + 1f);
                    WaterFaceScratch[3] = new Vector3(x, y + h01, z + 1f);
                    break;

                default: // South, -Z
                    WaterFaceScratch[0] = new Vector3(x + 1f, y, z);
                    WaterFaceScratch[1] = new Vector3(x, y, z);
                    WaterFaceScratch[2] = new Vector3(x, y + h00, z);
                    WaterFaceScratch[3] = new Vector3(x + 1f, y + h10, z);
                    break;
            }

            if (IsFaceFullyOccludedByNeighbor(
                    WaterFaceScratch, face, worldCell, chunk,
                    x, y, z, sampleWorldVoxel, sampleWorldHammerState))
                return;

            Vector3 normal = Vector3.Cross(
                WaterFaceScratch[1] - WaterFaceScratch[0],
                WaterFaceScratch[2] - WaterFaceScratch[0]).normalized;
            AddWaterQuad(vertices, uvs, normals, tangents, triangles,
                WaterFaceScratch[0], WaterFaceScratch[1],
                WaterFaceScratch[2], WaterFaceScratch[3], normal);
        }

        private static bool IsFloorFacingShapedWaterNeighbor(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            return TryGetWaterloggedHammerHeight(
                position, sampleWorldVoxel, sampleWorldWaterState,
                sampleWorldHammerState, out _);
        }

        private static void GetInterpolatedWaterCornerHeights(
            Vector3Int worldCell,
            float currentHeight,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            out float h00, out float h01, out float h11, out float h10)
        {
            // 3x3 neighborhood, laid out by z rows and x columns:
            // 0 1 2
            // 3 4 5
            // 6 7 8
            float[] heights = WaterNeighborhoodHeightScratch;
            float[] waterloggedHeights = WaterNeighborhoodWaterloggedHeightScratch;
            heights[0] = SampleWaterHeight(worldCell + new Vector3Int(-1, 0, -1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[0]);
            heights[1] = SampleWaterHeight(worldCell + new Vector3Int(0, 0, -1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[1]);
            heights[2] = SampleWaterHeight(worldCell + new Vector3Int(1, 0, -1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[2]);
            heights[3] = SampleWaterHeight(worldCell + new Vector3Int(-1, 0, 0),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[3]);
            heights[4] = currentHeight;
            waterloggedHeights[4] = 0f;
            heights[5] = SampleWaterHeight(worldCell + new Vector3Int(1, 0, 0),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[5]);
            heights[6] = SampleWaterHeight(worldCell + new Vector3Int(-1, 0, 1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[6]);
            heights[7] = SampleWaterHeight(worldCell + new Vector3Int(0, 0, 1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[7]);
            heights[8] = SampleWaterHeight(worldCell + new Vector3Int(1, 0, 1),
                sampleWorldVoxel, sampleWorldWaterState, sampleWorldHammerState, out waterloggedHeights[8]);

            // Start with linear corner averages. If a touching waterlogged hammer
            // has a higher derived water surface, preserve that exact level at this
            // end of the interpolation instead of averaging it down. This raises
            // only the affected corner(s); the opposite/lower triangle stays put.
            h00 = RaiseCornerToWaterloggedHeight(
                AverageWaterCornerHeights(heights[0], heights[1], heights[3], heights[4]),
                waterloggedHeights[0], waterloggedHeights[1],
                waterloggedHeights[3], waterloggedHeights[4]);
            h01 = RaiseCornerToWaterloggedHeight(
                AverageWaterCornerHeights(heights[3], heights[4], heights[6], heights[7]),
                waterloggedHeights[3], waterloggedHeights[4],
                waterloggedHeights[6], waterloggedHeights[7]);
            h11 = RaiseCornerToWaterloggedHeight(
                AverageWaterCornerHeights(heights[4], heights[5], heights[7], heights[8]),
                waterloggedHeights[4], waterloggedHeights[5],
                waterloggedHeights[7], waterloggedHeights[8]);
            h10 = RaiseCornerToWaterloggedHeight(
                AverageWaterCornerHeights(heights[1], heights[2], heights[4], heights[5]),
                waterloggedHeights[1], waterloggedHeights[2],
                waterloggedHeights[4], waterloggedHeights[5]);
        }

        private static float SampleWaterHeight(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            out float waterloggedHeight)
        {
            byte state = sampleWorldWaterState(position);
            if (state != VoxelWaterState.Empty)
            {
                waterloggedHeight = 0f;
                return VoxelWaterState.GetSurfaceHeight(state);
            }

            if (TryGetWaterloggedHammerHeight(
                    position, sampleWorldVoxel, sampleWorldWaterState,
                    sampleWorldHammerState, out waterloggedHeight))
                return waterloggedHeight;

            waterloggedHeight = 0f;
            return 0f;
        }

        private static bool TryGetWaterloggedHammerHeight(
            Vector3Int position,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, byte> sampleWorldWaterState,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState,
            out float surfaceHeight)
        {
            surfaceHeight = 0f;
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(position)))
                return false;

            VoxelHammerState shape = sampleWorldHammerState(position);
            if (shape == VoxelHammerState.FullBlock)
                return false;

            GetWaterSurfaceProfile(shape, out bool ceilingFacing);
            if (ceilingFacing)
                return false;

            // A hammer is a rendered water surface only when it touches stored
            // liquid directly. This deliberately avoids recursion through dry
            // shaped cells and keeps the helper bounded during chunk meshing.
            for (int i = 0; i < WaterHorizontalDirections.Length; i++)
            {
                byte adjacentState = sampleWorldWaterState(
                    position + WaterHorizontalDirections[i]);
                if (adjacentState == VoxelWaterState.Empty)
                    continue;

                surfaceHeight = Mathf.Max(
                    surfaceHeight,
                    VoxelWaterState.GetSurfaceHeight(adjacentState));
            }
            return surfaceHeight > 0f;
        }

        private static float RaiseCornerToWaterloggedHeight(
            float interpolatedHeight,
            float waterloggedA,
            float waterloggedB,
            float waterloggedC,
            float waterloggedD)
        {
            float raisedHeight = Mathf.Max(interpolatedHeight, waterloggedA);
            raisedHeight = Mathf.Max(raisedHeight, waterloggedB);
            raisedHeight = Mathf.Max(raisedHeight, waterloggedC);
            return Mathf.Max(raisedHeight, waterloggedD);
        }

        private static float AverageWaterCornerHeights(float a, float b, float c, float d)
        {
            float total = 0f;
            int count = 0;
            if (a > 0f) { total += a; count++; }
            if (b > 0f) { total += b; count++; }
            if (c > 0f) { total += c; count++; }
            if (d > 0f) { total += d; count++; }
            return count > 0 ? total / count : 0f;
        }

        private static void AddWaterTopQuad(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            Vector3 triangleNormalA = Vector3.Cross(b - a, c - a).normalized;
            Vector3 triangleNormalB = Vector3.Cross(c - a, d - a).normalized;
            Vector3 sharedNormal = (triangleNormalA + triangleNormalB).normalized;
            Vector3 tangentXAtZ0 = new Vector3(1f, d.y - a.y, 0f).normalized;
            Vector3 tangentXAtZ1 = new Vector3(1f, c.y - b.y, 0f).normalized;

            int first = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            vertices.Add(d);
            uvs.Add(new Vector2(a.x, a.z));
            uvs.Add(new Vector2(b.x, b.z));
            uvs.Add(new Vector2(c.x, c.z));
            uvs.Add(new Vector2(d.x, d.z));
            normals.Add(sharedNormal);
            normals.Add(triangleNormalA);
            normals.Add(sharedNormal);
            normals.Add(triangleNormalB);
            tangents.Add(new Vector4(tangentXAtZ0.x, tangentXAtZ0.y, tangentXAtZ0.z, 1f));
            tangents.Add(new Vector4(tangentXAtZ1.x, tangentXAtZ1.y, tangentXAtZ1.z, 1f));
            tangents.Add(new Vector4(tangentXAtZ1.x, tangentXAtZ1.y, tangentXAtZ1.z, 1f));
            tangents.Add(new Vector4(tangentXAtZ0.x, tangentXAtZ0.y, tangentXAtZ0.z, 1f));
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            triangles.Add(first);
            triangles.Add(first + 2);
            triangles.Add(first + 3);
        }

        private static void AddWaterQuad(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector3 normal)
        {
            int first = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            vertices.Add(d);
            uvs.Add(new Vector2(a.x, a.z));
            uvs.Add(new Vector2(b.x, b.z));
            uvs.Add(new Vector2(c.x, c.z));
            uvs.Add(new Vector2(d.x, d.z));
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            Vector4 tangent = new Vector4(1f, 0f, 0f, 1f);
            tangents.Add(tangent);
            tangents.Add(tangent);
            tangents.Add(tangent);
            tangents.Add(tangent);
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            triangles.Add(first);
            triangles.Add(first + 2);
            triangles.Add(first + 3);
        }

        private static void AddHammerShape(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            ChunkData chunk,
            int localX,
            int localY,
            int localZ,
            VoxelHammerState state,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            Vector3[] corners = GetShapeCorners(state);
            if (TryGetPackedDiagonalRampTetra(
                    state, corners,
                    out Vector3 baseA, out Vector3 baseB, out Vector3 baseC, out Vector3 apex))
            {
                AddFourVertexCornerTetra(
                    vertices, uvs, normals, tangents, triangles,
                    origin, worldCell, chunk, localX, localY, localZ,
                    baseA, baseB, baseC, apex,
                    sampleWorldVoxel, sampleWorldHammerState);
                return;
            }

            int exposedSurfaceFace = IsCeilingState(state) ? 3 : 2;

            // Shared faces between solid voxels are internal, regardless of shape.
            // The exposed top/underside uses the four shared corner heights from generation.
            for (int face = 0; face < FaceDirections.Length; face++)
            {
                if (face == exposedSurfaceFace)
                    continue;

                AddBoundaryFace(vertices, uvs, normals, tangents, triangles,
                    origin, worldCell, chunk, localX, localY, localZ,
                    GetShapeFace(state, face), face,
                    sampleWorldVoxel, state, sampleWorldHammerState);
            }

            Vector3[] exposedSurface = GetShapeFace(state, exposedSurfaceFace);
            if (!IsFaceFullyOccludedByNeighbor(
                    exposedSurface, exposedSurfaceFace, worldCell, chunk,
                    localX, localY, localZ, sampleWorldVoxel, sampleWorldHammerState))
                AddCornerFace(vertices, uvs, normals, tangents, triangles,
                    origin, corners, exposedSurfaceFace, state);
        }

        /// <summary>
        /// Detects the one-raised/three-base floor corner and its inverse:
        /// one-low/three-high ceiling corner. Only four original cube corners
        /// are used: the three base points and the single raised/lowered point.
        /// </summary>
        private static bool TryGetPackedDiagonalRampTetra(
            VoxelHammerState state,
            Vector3[] corners,
            out Vector3 baseA,
            out Vector3 baseB,
            out Vector3 baseC,
            out Vector3 apex)
        {
            baseA = baseB = baseC = apex = Vector3.zero;
            int apexCorner = -1;
            bool floorFacing = false;
            bool ceilingFacing = false;

            if (VoxelHammerStateEncoding.IsPackedFloor(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                int highCount = (sw == 2 ? 1 : 0) + (se == 2 ? 1 : 0) +
                                (ne == 2 ? 1 : 0) + (nw == 2 ? 1 : 0);
                if (highCount != 1)
                    return false;

                if (sw == 2) apexCorner = 0;
                else if (se == 2) apexCorner = 1;
                else if (ne == 2) apexCorner = 2;
                else apexCorner = 3;
                floorFacing = true;
            }
            else if (VoxelHammerStateEncoding.IsPackedCeiling(state))
            {
                VoxelHammerStateEncoding.Decode(
                    state, out int sw, out int se, out int ne, out int nw);
                int lowCount = (sw == 0 ? 1 : 0) + (se == 0 ? 1 : 0) +
                               (ne == 0 ? 1 : 0) + (nw == 0 ? 1 : 0);
                if (lowCount != 1)
                    return false;

                if (sw == 0) apexCorner = 0;
                else if (se == 0) apexCorner = 1;
                else if (ne == 0) apexCorner = 2;
                else apexCorner = 3;
                ceilingFacing = true;
            }

            else if (TryGetCornerShape(
                         state, out bool inner, out bool ceiling, out int cornerIndex) &&
                     !inner)
            {
                // Manual outer-corner ramps use the same four original cube
                // vertices as the packed diagonal-ramp states.
                apexCorner = cornerIndex - 4;
                floorFacing = !ceiling;
                ceilingFacing = ceiling;
            }


            if (apexCorner < 0 || (!floorFacing && !ceilingFacing))
                return false;

            int baseRingStart = floorFacing ? 0 : 4;
            apex = corners[floorFacing ? 4 + apexCorner : apexCorner];

            // Exclude the base-ring corner diagonally opposite the raised/lowered
            // apex. For upper vertex 4 (horizontal corner 0), omit bottom vertex 2
            // and use bottom vertices 0, 1 and 3. The other orientations rotate
            // this same diagonal exclusion.
            int baseIndex = 0;
            for (int offset = 0; offset < 4; offset++)
            {
                if (offset == 2)
                    continue;

                int corner = (apexCorner + offset) & 3;
                Vector3 point = corners[baseRingStart + corner];
                if (baseIndex == 0) baseA = point;
                else if (baseIndex == 1) baseB = point;
                else baseC = point;
                baseIndex++;
            }

            return baseIndex == 3;
        }

        private static void AddFourVertexCornerTetra(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            ChunkData chunk,
            int localX,
            int localY,
            int localZ,
            Vector3 baseA,
            Vector3 baseB,
            Vector3 baseC,
            Vector3 apex,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            Vector3 tetraCenter = (baseA + baseB + baseC + apex) * 0.25f;
            AddTetrahedronTriangle(
                vertices, uvs, normals, tangents, triangles, origin,
                worldCell, chunk, localX, localY, localZ,
                baseA, baseB, baseC, tetraCenter, sampleWorldVoxel, sampleWorldHammerState);
            AddTetrahedronTriangle(
                vertices, uvs, normals, tangents, triangles, origin,
                worldCell, chunk, localX, localY, localZ,
                apex, baseA, baseB, tetraCenter, sampleWorldVoxel, sampleWorldHammerState);
            AddTetrahedronTriangle(
                vertices, uvs, normals, tangents, triangles, origin,
                worldCell, chunk, localX, localY, localZ,
                apex, baseB, baseC, tetraCenter, sampleWorldVoxel, sampleWorldHammerState);
            AddTetrahedronTriangle(
                vertices, uvs, normals, tangents, triangles, origin,
                worldCell, chunk, localX, localY, localZ,
                apex, baseC, baseA, tetraCenter, sampleWorldVoxel, sampleWorldHammerState);
        }

        private static void AddTetrahedronTriangle(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            ChunkData chunk,
            int localX,
            int localY,
            int localZ,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 tetraCenter,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            Vector3 faceCenter = (a + b + c) / 3f;
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), faceCenter - tetraCenter) < 0f)
            {
                Vector3 swap = b;
                b = c;
                c = swap;
            }

            TetraTriangleScratch[0] = a;
            TetraTriangleScratch[1] = b;
            TetraTriangleScratch[2] = c;

            int boundaryFace = -1;
            for (int face = 0; face < FaceDirections.Length; face++)
            {
                float boundary = IsPositiveFace(face) ? 1f : 0f;
                if (!AllPointsOnFaceBoundary(TetraTriangleScratch, face, boundary))
                    continue;
                boundaryFace = face;
                break;
            }

            // Boundary triangles still respect shape-aware neighbor culling. The
            // diagonal tetrahedron face is internal to the voxel.
            if (boundaryFace >= 0 &&
                IsFaceFullyOccludedByNeighbor(
                    TetraTriangleScratch, boundaryFace, worldCell, chunk,
                    localX, localY, localZ, sampleWorldVoxel, sampleWorldHammerState))
                return;

            AddTriangle(vertices, uvs, normals, tangents, triangles, origin, a, b, c);
        }

        /// <summary>
        /// Produces the eight deformed cube corners in the fixed order:
        /// bottom SW, SE, NE, NW; top SW, SE, NE, NW.
        /// </summary>
        private static Vector3[] CreateShapeCorners(VoxelHammerState state)
        {
            var p = new Vector3[8]
            {
                new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f),
                new Vector3(1f, 0f, 1f), new Vector3(0f, 0f, 1f),
                new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f),
                new Vector3(1f, 1f, 1f), new Vector3(0f, 1f, 1f)
            };

            if (VoxelHammerStateEncoding.IsPackedFloor(state) ||
                VoxelHammerStateEncoding.IsPackedCeiling(state))
            {
                VoxelHammerStateEncoding.Decode(state,
                    out int sw, out int se, out int ne, out int nw);
                bool packedCeiling = VoxelHammerStateEncoding.IsPackedCeiling(state);
                int surfaceRing = packedCeiling ? 0 : 4;
                SetRingHeight(p, packedCeiling ? 4 : 0, packedCeiling ? 1f : 0f);
                SetCornerHeight(p, surfaceRing, GetPackedCornerHeight(sw, packedCeiling));
                SetCornerHeight(p, surfaceRing + 1, GetPackedCornerHeight(se, packedCeiling));
                SetCornerHeight(p, surfaceRing + 2, GetPackedCornerHeight(ne, packedCeiling));
                SetCornerHeight(p, surfaceRing + 3, GetPackedCornerHeight(nw, packedCeiling));
                return p;
            }

            if (state == VoxelHammerState.HalfSlabBottom)
            {
                SetRingHeight(p, 4, 0.5f);
                return p;
            }

            if (state == VoxelHammerState.HalfSlabTop)
            {
                SetRingHeight(p, 0, 0.5f);
                return p;
            }

            if (TryGetCornerShape(state, out bool inner, out bool ceiling, out int cornerIndex))
            {
                if (!ceiling)
                {
                    if (inner)
                    {
                        SetRingHeight(p, 4, 1f);
                        SetCornerHeight(p, cornerIndex, 0f);
                    }
                    else
                    {
                        SetRingHeight(p, 4, 0f);
                        SetCornerHeight(p, cornerIndex, 1f);
                    }
                }
                else
                {
                    if (inner)
                    {
                        SetRingHeight(p, 0, 0f);
                        SetCornerHeight(p, cornerIndex - 4, 1f);
                    }
                    else
                    {
                        SetRingHeight(p, 0, 1f);
                        SetCornerHeight(p, cornerIndex - 4, 0f);
                    }
                }
                return p;
            }

            if (TryGetCardinalRamp(state, out int highDirection, out bool rampCeiling))
            {
                if (rampCeiling)
                {
                    SetRingHeight(p, 4, 1f);
                    SetRingHeight(p, 0, 0f);
                    SetCardinalEdgeHeight(p, 0, highDirection, 1f);
                }
                else
                {
                    SetRingHeight(p, 0, 0f);
                    SetRingHeight(p, 4, 0f);
                    SetCardinalEdgeHeight(p, 4, highDirection, 1f);
                }
            }

            return p;
        }

        private static float GetPackedCornerHeight(int encodedHeight, bool packedCeiling)
        {
            // Packed floor code 0 is the lower endpoint and code 2 is the upper.
            // Packed ceiling uses the same endpoints from the opposite surface.
            // Legacy code 1 is snapped to the corresponding endpoint, never 0.5.
            if (packedCeiling)
                return encodedHeight == 0 ? 0f : 1f;
            return encodedHeight == 2 ? 1f : 0f;
        }

        private static void SetRingHeight(Vector3[] corners, int firstIndex, float height)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector3 point = corners[firstIndex + i];
                point.y = height;
                corners[firstIndex + i] = point;
            }
        }

        private static void SetCardinalEdgeHeight(
            Vector3[] corners, int firstIndex, int direction, float height)
        {
            switch (direction)
            {
                case 0: // North (+Z): north-west and north-east.
                    SetCornerHeight(corners, firstIndex + 3, height);
                    SetCornerHeight(corners, firstIndex + 2, height);
                    break;
                case 1: // East (+X): south-east and north-east.
                    SetCornerHeight(corners, firstIndex + 1, height);
                    SetCornerHeight(corners, firstIndex + 2, height);
                    break;
                case 2: // South (-Z): south-west and south-east.
                    SetCornerHeight(corners, firstIndex, height);
                    SetCornerHeight(corners, firstIndex + 1, height);
                    break;
                default: // West (-X): south-west and north-west.
                    SetCornerHeight(corners, firstIndex, height);
                    SetCornerHeight(corners, firstIndex + 3, height);
                    break;
            }
        }

        private static void SetCornerHeight(Vector3[] corners, int index, float height)
        {
            Vector3 point = corners[index];
            point.y = height;
            corners[index] = point;
        }

        private static bool TryGetCardinalRamp(
            VoxelHammerState state, out int direction, out bool ceiling)
        {
            ceiling = false;
            switch (state)
            {
                case VoxelHammerState.RampNorth: direction = 0; return true;
                case VoxelHammerState.RampEast: direction = 1; return true;
                case VoxelHammerState.RampSouth: direction = 2; return true;
                case VoxelHammerState.RampWest: direction = 3; return true;
                case VoxelHammerState.RampCeilingNorth: direction = 0; ceiling = true; return true;
                case VoxelHammerState.RampCeilingEast: direction = 1; ceiling = true; return true;
                case VoxelHammerState.RampCeilingSouth: direction = 2; ceiling = true; return true;
                case VoxelHammerState.RampCeilingWest: direction = 3; ceiling = true; return true;
                default:
                    direction = 0;
                    return false;
            }
        }

        private static bool TryGetCornerShape(
            VoxelHammerState state, out bool inner, out bool ceiling, out int cornerIndex)
        {
            inner = false;
            ceiling = false;
            cornerIndex = -1;
            switch (state)
            {
                case VoxelHammerState.RampInnerNorthEast: inner = true; cornerIndex = 6; return true;
                case VoxelHammerState.RampInnerSouthEast: inner = true; cornerIndex = 5; return true;
                case VoxelHammerState.RampInnerSouthWest: inner = true; cornerIndex = 4; return true;
                case VoxelHammerState.RampInnerNorthWest: inner = true; cornerIndex = 7; return true;
                case VoxelHammerState.RampOuterNorthEast: cornerIndex = 4; return true;
                case VoxelHammerState.RampOuterSouthEast: cornerIndex = 7; return true;
                case VoxelHammerState.RampOuterSouthWest: cornerIndex = 6; return true;
                case VoxelHammerState.RampOuterNorthWest: cornerIndex = 5; return true;

                case VoxelHammerState.RampCeilingInnerNorthEast: inner = true; ceiling = true; cornerIndex = 6; return true;
                case VoxelHammerState.RampCeilingInnerSouthEast: inner = true; ceiling = true; cornerIndex = 5; return true;
                case VoxelHammerState.RampCeilingInnerSouthWest: inner = true; ceiling = true; cornerIndex = 4; return true;
                case VoxelHammerState.RampCeilingInnerNorthWest: inner = true; ceiling = true; cornerIndex = 7; return true;
                case VoxelHammerState.RampCeilingOuterNorthEast: ceiling = true; cornerIndex = 4; return true;
                case VoxelHammerState.RampCeilingOuterSouthEast: ceiling = true; cornerIndex = 7; return true;
                case VoxelHammerState.RampCeilingOuterSouthWest: ceiling = true; cornerIndex = 6; return true;
                case VoxelHammerState.RampCeilingOuterNorthWest: ceiling = true; cornerIndex = 5; return true;
                default:
                    return false;
            }
        }

        private static bool IsCeilingState(VoxelHammerState state)
        {
            if (VoxelHammerStateEncoding.IsPackedCeiling(state))
                return true;

            if (state == VoxelHammerState.HalfSlabTop ||
                (TryGetCardinalRamp(state, out _, out bool rampCeiling) && rampCeiling))
                return true;

            return TryGetCornerShape(state, out _, out bool cornerCeiling, out _) && cornerCeiling;
        }

        private static Vector3[] GetFaceFromCorners(Vector3[] corners, int face)
        {
            int[] indices = FaceCornerIndices[face];
            return new[]
            {
                corners[indices[0]], corners[indices[1]],
                corners[indices[2]], corners[indices[3]]
            };
        }

        private static void AddCornerFace(
            List<Vector3> vertices, List<Vector2> uvs,
            List<Vector3> normals, List<Vector4> tangents, List<int> triangles,
            Vector3 origin, Vector3[] corners, int face, VoxelHammerState state)
        {
            AddPolygon(vertices, uvs, normals, tangents, triangles, origin,
                GetShapeFace(state, face), GetQuadTriangulationFlags(state, face));
        }

        private static void AddBoundaryFace(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<Vector4> tangents,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            ChunkData chunk,
            int localX,
            int localY,
            int localZ,
            Vector3[] polygon,
            int boundaryDir,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            VoxelHammerState state,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            if (IsFaceFullyOccludedByNeighbor(
                    polygon, boundaryDir, worldCell, chunk,
                    localX, localY, localZ, sampleWorldVoxel, sampleWorldHammerState))
                return;

            byte quadFlags = GetQuadTriangulationFlags(state, boundaryDir);
            if (state == VoxelHammerState.FullBlock && polygon.Length == 4)
                AddPlanarQuad(vertices, uvs, normals, tangents, triangles, origin, polygon, quadFlags);
            else
                AddPolygon(vertices, uvs, normals, tangents, triangles, origin, polygon, quadFlags);
        }

        /// <summary>
        /// Full-block faces are axis-aligned planar quads. Their two triangles have an
        /// identical shading frame, so share four vertices instead of emitting six.
        /// Hammer-deformed surfaces continue through AddPolygon/AddTriangle unchanged.
        /// </summary>
        private static void AddPlanarQuad(
            List<Vector3> vertices, List<Vector2> uvs,
            List<Vector3> normals, List<Vector4> tangents, List<int> triangles,
            Vector3 origin, Vector3[] polygon, byte quadFlags)
        {
            if ((quadFlags & 0x2) != 0)
                return;

            bool alternateDiagonal = (quadFlags & 0x1) != 0;
            Vector3 a = polygon[0];
            Vector3 b = polygon[1];
            Vector3 c = alternateDiagonal ? polygon[3] : polygon[2];
            Vector3 areaNormal = Vector3.Cross(b - a, c - a);
            if (areaNormal.sqrMagnitude <= TriangleAreaEpsilonSqr)
                return;

            Vector3 normal = areaNormal.normalized;
            bool useXz = Mathf.Abs(normal.y) >= Mathf.Abs(normal.x) &&
                         Mathf.Abs(normal.y) >= Mathf.Abs(normal.z);
            bool useZy = Mathf.Abs(normal.x) > Mathf.Abs(normal.z) &&
                         Mathf.Abs(normal.x) > Mathf.Abs(normal.y);

            Vector2 uv0 = ProjectUv(polygon[0], useXz, useZy);
            Vector2 uv1 = ProjectUv(polygon[1], useXz, useZy);
            Vector2 uv2 = ProjectUv(polygon[2], useXz, useZy);
            Vector2 uv3 = ProjectUv(polygon[3], useXz, useZy);
            Vector2 uvC = alternateDiagonal ? uv3 : uv2;
            Vector3 edge1 = b - a;
            Vector3 edge2 = c - a;
            Vector2 uvEdge1 = uv1 - uv0;
            Vector2 uvEdge2 = uvC - uv0;
            float determinant = uvEdge1.x * uvEdge2.y - uvEdge1.y * uvEdge2.x;

            Vector3 tangent;
            Vector3 bitangent;
            if (Mathf.Abs(determinant) > 0.0000001f)
            {
                float inverse = 1f / determinant;
                tangent = (edge1 * uvEdge2.y - edge2 * uvEdge1.y) * inverse;
                bitangent = (edge2 * uvEdge1.x - edge1 * uvEdge2.x) * inverse;
            }
            else
            {
                tangent = edge1;
                bitangent = Vector3.Cross(normal, tangent);
            }

            tangent = Vector3.ProjectOnPlane(tangent, normal).normalized;
            if (tangent.sqrMagnitude < 0.5f)
                tangent = Vector3.ProjectOnPlane(
                    Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right, normal).normalized;
            float handedness =
                Vector3.Dot(Vector3.Cross(normal, tangent), bitangent) < 0f ? -1f : 1f;
            Vector4 tangent4 = new Vector4(tangent.x, tangent.y, tangent.z, handedness);

            int first = vertices.Count;
            for (int i = 0; i < 4; i++)
            {
                vertices.Add(origin + polygon[i]);
                normals.Add(normal);
                tangents.Add(tangent4);
            }
            uvs.Add(uv0);
            uvs.Add(uv1);
            uvs.Add(uv2);
            uvs.Add(uv3);

            triangles.Add(first);
            triangles.Add(first + 1);
            if (alternateDiagonal)
            {
                triangles.Add(first + 3);
                triangles.Add(first + 1);
                triangles.Add(first + 2);
                triangles.Add(first + 3);
            }
            else
            {
                triangles.Add(first + 2);
                triangles.Add(first);
                triangles.Add(first + 2);
                triangles.Add(first + 3);
            }
        }

        private static readonly int[] OppositeFace = { 1, 0, 3, 2, 5, 4 };

        /// <summary>
        /// Removes a surface only when the opposing neighbor shape completely covers
        /// it on the shared voxel boundary. A ramp surface that slopes inside its cell
        /// is not part of that boundary, even when the upper/lower cell is solid.
        /// </summary>
        private static bool IsFaceFullyOccludedByNeighbor(
            Vector3[] currentFace,
            int face,
            Vector3Int worldCell,
            ChunkData chunk,
            int localX,
            int localY,
            int localZ,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            float boundary = IsPositiveFace(face) ? 1f : 0f;
            // Internal ramp planes do not touch the shared chunk boundary. Reject
            // them before doing any neighbor lookup.
            if (!AllPointsOnFaceBoundary(currentFace, face, boundary))
                return false;

            Vector3Int direction = FaceDirections[face];
            int nx = localX + direction.x;
            int ny = localY + direction.y;
            int nz = localZ + direction.z;
            VoxelType neighborType;
            VoxelHammerState neighborState = VoxelHammerState.FullBlock;

            if ((uint)nx < VoxelConstants.ChunkSize &&
                (uint)ny < VoxelConstants.ChunkSize &&
                (uint)nz < VoxelConstants.ChunkSize)
            {
                neighborType = chunk.Get(nx, ny, nz);
                if (VoxelConstants.IsSolid(neighborType))
                    neighborState = chunk.GetHammerState(nx, ny, nz);
            }
            else
            {
                Vector3Int neighborPosition = worldCell + direction;
                neighborType = sampleWorldVoxel(neighborPosition);
                if (VoxelConstants.IsSolid(neighborType))
                    neighborState = sampleWorldHammerState(neighborPosition);
            }

            return IsFaceFullyOccludedByNeighbor(
                currentFace, face, boundary, neighborType, neighborState);
        }

        private static bool IsFaceFullyOccludedByNeighbor(
            Vector3[] currentFace,
            int face,
            float boundary,
            VoxelType neighborType,
            VoxelHammerState neighborState)
        {
            if (!VoxelConstants.IsSolid(neighborType))
                return false;
            if (neighborState == VoxelHammerState.FullBlock)
                return true;

            Vector3Int direction = FaceDirections[face];
            Vector3 translation = (Vector3)direction;
            int neighborFaceIndex = OppositeFace[face];
            Vector2[] coverage = FaceCoverageScratch;
            int coverageCount = 4;

            // The custom outer-ramp tetrahedron has a triangular base, not the
            // square base returned by the regular eight-corner shape cache. Use
            // its actual three-point contact face when deciding whether this
            // neighbor covers the current face. Otherwise a block under the ramp
            // can lose its entire top face and leave a slit beside the triangle.
            if (TryGetPackedDiagonalRampTetra(
                    neighborState, GetShapeCorners(neighborState),
                    out Vector3 baseA, out Vector3 baseB, out Vector3 baseC, out _))
            {
                int tetraBaseFace = IsCeilingState(neighborState) ? 2 : 3;
                if (neighborFaceIndex == tetraBaseFace)
                {
                    if (!IsTranslatedPointOnFaceBoundary(baseA, translation, face, boundary) ||
                        !IsTranslatedPointOnFaceBoundary(baseB, translation, face, boundary) ||
                        !IsTranslatedPointOnFaceBoundary(baseC, translation, face, boundary))
                        return false;

                    coverage[0] = ProjectToFacePlane(baseA + translation, face);
                    coverage[1] = ProjectToFacePlane(baseB + translation, face);
                    coverage[2] = ProjectToFacePlane(baseC + translation, face);
                    coverageCount = 3;
                }
                else
                {
                    Vector3[] neighborFace = GetShapeFace(neighborState, neighborFaceIndex);
                    if (!AllTranslatedPointsOnFaceBoundary(
                            neighborFace, translation, face, boundary))
                        return false;

                    for (int i = 0; i < neighborFace.Length; i++)
                        coverage[i] = ProjectToFacePlane(neighborFace[i] + translation, face);
                }
            }
            else
            {
                // ShapeFaceCache arrays are shared by every voxel of a given hammer
                // state. Never translate a cached polygon in place: doing so permanently
                // corrupts the ramp/corner geometry used by later occlusion and render calls.
                Vector3[] neighborFace = GetShapeFace(neighborState, neighborFaceIndex);
                if (!AllTranslatedPointsOnFaceBoundary(
                        neighborFace, translation, face, boundary))
                    return false;

                for (int i = 0; i < neighborFace.Length; i++)
                    coverage[i] = ProjectToFacePlane(neighborFace[i] + translation, face);
            }

            if (!HasUsablePolygonArea(coverage, coverageCount))
                return false;

            for (int i = 0; i < currentFace.Length; i++)
            {
                Vector2 point = ProjectToFacePlane(currentFace[i], face);
                if (!PointInsideConvexPolygon(point, coverage, coverageCount))
                    return false;
            }

            return true;
        }

        private static bool IsPositiveFace(int face) =>
            face == 0 || face == 2 || face == 4;

        private static bool AllPointsOnFaceBoundary(
            Vector3[] points, int face, float boundary)
        {
            const float epsilon = 0.0001f;
            for (int i = 0; i < points.Length; i++)
            {
                float coordinate = face == 0 || face == 1 ? points[i].x :
                    (face == 2 || face == 3 ? points[i].y : points[i].z);
                if (Mathf.Abs(coordinate - boundary) > epsilon)
                    return false;
            }

            return true;
        }

        private static bool AllTranslatedPointsOnFaceBoundary(
            Vector3[] points, Vector3 translation, int face, float boundary)
        {
            const float epsilon = 0.0001f;
            for (int i = 0; i < points.Length; i++)
            {
                float coordinate = face == 0 || face == 1
                    ? points[i].x + translation.x
                    : (face == 2 || face == 3
                        ? points[i].y + translation.y
                        : points[i].z + translation.z);
                if (Mathf.Abs(coordinate - boundary) > epsilon)
                    return false;
            }

            return true;
        }

        private static Vector2 ProjectToFacePlane(Vector3 point, int face)
        {
            if (face == 0 || face == 1) return new Vector2(point.y, point.z);
            if (face == 2 || face == 3) return new Vector2(point.x, point.z);
            return new Vector2(point.x, point.y);
        }

        private static bool IsTranslatedPointOnFaceBoundary(
            Vector3 point, Vector3 translation, int face, float boundary)
        {
            const float epsilon = 0.0001f;
            float coordinate = face == 0 || face == 1
                ? point.x + translation.x
                : (face == 2 || face == 3
                    ? point.y + translation.y
                    : point.z + translation.z);
            return Mathf.Abs(coordinate - boundary) <= epsilon;
        }

        private static bool HasUsablePolygonArea(Vector2[] polygon, int pointCount)
        {
            if (pointCount < 3 || pointCount > polygon.Length)
                return false;

            float twiceArea = 0f;
            for (int i = 0; i < pointCount; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % pointCount];
                twiceArea += a.x * b.y - b.x * a.y;
            }

            return Mathf.Abs(twiceArea) > 0.000001f;
        }

        private static bool PointInsideConvexPolygon(
            Vector2 point, Vector2[] polygon, int pointCount)
        {
            const float epsilon = 0.0001f;
            float orientation = 0f;
            for (int i = 0; i < pointCount; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % pointCount];
                float cross = (b.x - a.x) * (point.y - a.y) -
                              (b.y - a.y) * (point.x - a.x);
                if (Mathf.Abs(cross) <= epsilon)
                    continue;

                if (orientation == 0f)
                    orientation = Mathf.Sign(cross);
                else if (orientation * cross < -epsilon)
                    return false;
            }

            return true;
        }

        // Two bits per face: 0 = primary diagonal, 1 = alternate diagonal,
        // 2 = collapsed face. The baked table remains for manual states; packed
        // states build their cached flags once from their final endpoint geometry.
        private static readonly ushort[] QuadTriangulationFlagsByShape =
        {
            0x114, 0x114, 0x114, 0x911, 0x418, 0x204, 0x116, 0x214, 0x116,
            0x951, 0x418, 0x104, 0x115, 0x500, 0x014, 0x206, 0x912, 0x809,
            0x618, 0x154, 0x115, 0x550, 0x014, 0x256, 0x912, 0x859, 0x618,
            0xa1a, 0x206, 0x206, 0x618, 0x204, 0x204, 0x618, 0x214, 0x204,
            0x809, 0x005, 0x005, 0x418, 0x014, 0x004, 0x418, 0x004, 0x014,
            0x809, 0x005, 0x005, 0x408, 0x004, 0x014, 0x418, 0x014, 0x014,
            0x912, 0x116, 0x106, 0x510, 0x104, 0x104, 0x510, 0x114, 0x104,
            0x911, 0x115, 0x105, 0x500, 0x114, 0x104, 0x510, 0x114, 0x104,
            0x901, 0x115, 0x115, 0x510, 0x104, 0x104, 0x500, 0x114, 0x114,
            0x912, 0x116, 0x116, 0x510, 0x114, 0x104, 0x510, 0x104, 0x104,
            0x911, 0x115, 0x115, 0x510, 0x114, 0x114, 0x500, 0x114, 0x104,
            0x911, 0x115, 0x115, 0x500, 0x114, 0x114, 0x500, 0x104, 0x114,
            0x114, 0x150, 0x550, 0x115, 0x151, 0x551, 0x115, 0x111, 0x951,
            0x154, 0x150, 0x550, 0x114, 0x110, 0x550, 0x115, 0x151, 0x911,
            0x154, 0x150, 0x550, 0x154, 0x150, 0x510, 0x116, 0x112, 0x912,
            0x114, 0x114, 0x550, 0x115, 0x155, 0x551, 0x115, 0x115, 0x951,
            0x114, 0x114, 0x550, 0x154, 0x114, 0x550, 0x115, 0x115, 0x951,
            0x154, 0x114, 0x510, 0x114, 0x154, 0x550, 0x156, 0x116, 0x912,
            0x014, 0x014, 0x418, 0x015, 0x015, 0x459, 0x015, 0x055, 0x859,
            0x014, 0x014, 0x418, 0x014, 0x014, 0x418, 0x055, 0x015, 0x859,
            0x214, 0x214, 0x618, 0x254, 0x214, 0x618, 0x256, 0x256, 0xa1a
        };

        private const float TriangleAreaEpsilonSqr = 0.0000001f;

        private static readonly byte[][] PackedCornerTriangulationFlagsByShape =
            BuildPackedCornerTriangulationFlags();

        private static byte[][] BuildPackedCornerTriangulationFlags()
        {
            var flagsByShape = new byte[ShapeCornerCache.Length][];
            for (int shape = 0; shape < flagsByShape.Length; shape++)
            {
                VoxelHammerState state = (VoxelHammerState)shape;
                if (!VoxelHammerStateEncoding.IsPackedFloor(state) &&
                    !VoxelHammerStateEncoding.IsPackedCeiling(state))
                    continue;

                byte[] faceFlags = new byte[FaceDirections.Length];
                for (int face = 0; face < FaceDirections.Length; face++)
                    faceFlags[face] = CalculateQuadTriangulationFlags(
                        ShapeFaceCache[shape][face]);
                flagsByShape[shape] = faceFlags;
            }

            return flagsByShape;
        }

        private static byte CalculateQuadTriangulationFlags(Vector3[] polygon)
        {
            if (polygon == null || polygon.Length < 4)
                return 0x2;

            Vector3 a = polygon[0];
            Vector3 b = polygon[1];
            Vector3 c = polygon[2];
            Vector3 d = polygon[3];

            float primaryFirst = GetTriangleArea(a, b, c, out bool primaryFirstValid);
            float primarySecond = GetTriangleArea(a, c, d, out bool primarySecondValid);
            float alternateFirst = GetTriangleArea(a, b, d, out bool alternateFirstValid);
            float alternateSecond = GetTriangleArea(b, c, d, out bool alternateSecondValid);

            bool primaryValid = primaryFirstValid || primarySecondValid;
            bool alternateValid = alternateFirstValid || alternateSecondValid;
            if (!primaryValid && !alternateValid)
                return 0x2;
            if (!primaryValid)
                return 0x1;
            if (!alternateValid)
                return 0x0;

            float primaryArea = primaryFirst + primarySecond;
            float alternateArea = alternateFirst + alternateSecond;
            return alternateArea + 0.000001f < primaryArea ? (byte)0x1 : (byte)0x0;
        }

        private static float GetTriangleArea(
            Vector3 a, Vector3 b, Vector3 c, out bool valid)
        {
            Vector3 cross = Vector3.Cross(b - a, c - a);
            valid = cross.sqrMagnitude > TriangleAreaEpsilonSqr;
            return valid ? cross.magnitude * 0.5f : 0f;
        }

        private static byte GetQuadTriangulationFlags(VoxelHammerState state, int face)
        {
            int shape = (byte)state;
            if ((uint)shape >= QuadTriangulationFlagsByShape.Length ||
                (uint)face >= FaceDirections.Length)
                return 0;

            byte[] packedFlags = PackedCornerTriangulationFlagsByShape[shape];
            if (packedFlags != null)
                return packedFlags[face];

            return (byte)((QuadTriangulationFlagsByShape[shape] >> (face * 2)) & 0x3);
        }

        private static void AddPolygon(
            List<Vector3> vertices, List<Vector2> uvs,
            List<Vector3> normals, List<Vector4> tangents, List<int> triangles,
            Vector3 origin, Vector3[] polygon, byte quadFlags = 0)
        {
            if (polygon == null || polygon.Length < 3)
                return;

            if (polygon.Length == 4)
            {
                // A ramp side can be triangular: one triangle has area while the
                // other collapses. The baked face flag is collapsed only if neither
                // diagonal contains any valid triangle.
                if ((quadFlags & 0x2) != 0)
                    return;

                if ((quadFlags & 0x1) != 0)
                {
                    AddTriangle(vertices, uvs, normals, tangents, triangles,
                        origin, polygon[0], polygon[1], polygon[3]);
                    AddTriangle(vertices, uvs, normals, tangents, triangles,
                        origin, polygon[1], polygon[2], polygon[3]);
                }
                else
                {
                    AddTriangle(vertices, uvs, normals, tangents, triangles,
                        origin, polygon[0], polygon[1], polygon[2]);
                    AddTriangle(vertices, uvs, normals, tangents, triangles,
                        origin, polygon[0], polygon[2], polygon[3]);
                }
                return;
            }

            for (int i = 1; i < polygon.Length - 1; i++)
                AddTriangle(vertices, uvs, normals, tangents, triangles, origin,
                    polygon[0], polygon[i], polygon[i + 1]);
        }

        /// <summary>
        /// Emits three private render vertices per spatial triangle. This prevents
        /// normals and tangents from being averaged across a non-planar quad diagonal.
        /// UV projection follows the triangle's own face normal.
        /// </summary>
        private static void AddTriangle(
            List<Vector3> vertices, List<Vector2> uvs,
            List<Vector3> normals, List<Vector4> tangents, List<int> triangles,
            Vector3 origin, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 areaNormal = Vector3.Cross(b - a, c - a);
            if (areaNormal.sqrMagnitude <= TriangleAreaEpsilonSqr)
                return;

            Vector3 normal = areaNormal.normalized;
            bool useXz = Mathf.Abs(normal.y) >= Mathf.Abs(normal.x) &&
                         Mathf.Abs(normal.y) >= Mathf.Abs(normal.z);
            bool useZy = Mathf.Abs(normal.x) > Mathf.Abs(normal.z) &&
                         Mathf.Abs(normal.x) > Mathf.Abs(normal.y);

            Vector2 uvA = ProjectUv(a, useXz, useZy);
            Vector2 uvB = ProjectUv(b, useXz, useZy);
            Vector2 uvC = ProjectUv(c, useXz, useZy);
            Vector3 edge1 = b - a;
            Vector3 edge2 = c - a;
            Vector2 uvEdge1 = uvB - uvA;
            Vector2 uvEdge2 = uvC - uvA;
            float determinant = uvEdge1.x * uvEdge2.y - uvEdge1.y * uvEdge2.x;

            Vector3 tangent;
            Vector3 bitangent;
            if (Mathf.Abs(determinant) > 0.0000001f)
            {
                float inverse = 1f / determinant;
                tangent = (edge1 * uvEdge2.y - edge2 * uvEdge1.y) * inverse;
                bitangent = (edge2 * uvEdge1.x - edge1 * uvEdge2.x) * inverse;
            }
            else
            {
                tangent = edge1;
                bitangent = Vector3.Cross(normal, tangent);
            }

            tangent = Vector3.ProjectOnPlane(tangent, normal).normalized;
            if (tangent.sqrMagnitude < 0.5f)
                tangent = Vector3.ProjectOnPlane(
                    Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right, normal).normalized;
            float handedness =
                Vector3.Dot(Vector3.Cross(normal, tangent), bitangent) < 0f ? -1f : 1f;
            Vector4 tangent4 = new Vector4(tangent.x, tangent.y, tangent.z, handedness);

            int first = vertices.Count;
            vertices.Add(origin + a);
            vertices.Add(origin + b);
            vertices.Add(origin + c);
            uvs.Add(uvA);
            uvs.Add(uvB);
            uvs.Add(uvC);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            tangents.Add(tangent4);
            tangents.Add(tangent4);
            tangents.Add(tangent4);

            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
        }

        private static Vector2 ProjectUv(Vector3 point, bool useXz, bool useZy)
        {
            if (useXz) return new Vector2(point.x, point.z);
            if (useZy) return new Vector2(point.z, point.y);
            return new Vector2(point.x, point.y);
        }

        private static bool IsStandaloneFactoryModel(VoxelType type)
        {
            switch (type)
            {
                case VoxelType.InfiniteIronOreNode:
                case VoxelType.Miner:
                case VoxelType.ConveyorBelt:
                case VoxelType.StorageContainer:
                case VoxelType.Smelter:
                    return true;
                default:
                    return false;
            }
        }

        internal static int GetMaterialIndex(VoxelType type)
        {
            switch (type)
            {
                case VoxelType.NaturalStone: return 0;
                case VoxelType.DeepRock: return 1;
                case VoxelType.AlienChitin:
                case VoxelType.OreVein: return 2;
                case VoxelType.FactoryFloor:
                case VoxelType.FactoryWall: return 3;
                case VoxelType.Dirt: return 4;
                case VoxelType.Grass: return 5;
                case VoxelType.Sand:
                case VoxelType.Gravel: return 6;
                case VoxelType.Wood:
                case VoxelType.Planks: return 7;
                case VoxelType.Brick: return 8;
                case VoxelType.Dynamite: return 9;
                case VoxelType.InfiniteIronOreNode: return 10;
                case VoxelType.Miner: return 11;
                case VoxelType.ConveyorBelt: return 12;
                case VoxelType.StorageContainer: return 13;
                case VoxelType.Water: return 14;
                default: return 0;
            }
        }
    }
}
