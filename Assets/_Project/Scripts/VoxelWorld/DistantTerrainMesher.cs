using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds render-only heightfield tiles for terrain beyond the near voxel-data radius.
    /// The tile samples the same deterministic terrain profiles and voxel material catalog
    /// as the gameplay chunks, but never allocates ChunkData or colliders for distant cells.
    /// </summary>
    internal static class DistantTerrainMesher
    {
        private const int MaximumGridDimension = 256;
        private const int MaximumGridPoints = (MaximumGridDimension + 1) * (MaximumGridDimension + 1);
        // Deep enough to bridge terrace/cliff height differences between adjacent LOD tiles.
        private const int BoundarySkirtDepth = 128;

        private static readonly int[] HeightScratch = new int[MaximumGridPoints];
        private static readonly byte[] VoxelTopMaterialScratch =
            new byte[MaximumGridDimension * MaximumGridDimension];
        private static readonly int[] VoxelTopHeightScratch =
            new int[MaximumGridDimension * MaximumGridDimension];
        private static readonly bool[] VoxelTopVisibleScratch =
            new bool[MaximumGridDimension * MaximumGridDimension];
        private static readonly bool[] VoxelTopConsumedScratch =
            new bool[MaximumGridDimension * MaximumGridDimension];
        private static readonly List<Vector3> Vertices = new List<Vector3>(16384);
        private static readonly List<Vector2> Uvs = new List<Vector2>(16384);
        private static readonly List<Vector3> Normals = new List<Vector3>(16384);
        private static readonly List<Vector4> Tangents = new List<Vector4>(16384);
        private static readonly List<Vector4> MaterialParameters = new List<Vector4>(16384);
        private static readonly List<int> CombinedTriangles = new List<int>(24576);
        private static readonly List<int>[] TrianglesByMaterial = CreateTriangleLists();

        public static Mesh Build(
            int originX,
            int originZ,
            int tileSizeVoxels,
            int cellSizeVoxels,
            Vector2Int streamCenterChunk,
            int nearChunkRadius,
            int renderRadiusChunks,
            Func<int, int, ColumnProfile> sampleProfile,
            Func<int, int, int, ColumnProfile, VoxelType> sampleVoxel,
            bool useSingleTextureArrayMaterial)
        {
            if (sampleProfile == null || sampleVoxel == null ||
                cellSizeVoxels < 1 || tileSizeVoxels % cellSizeVoxels != 0)
                return null;

            int dimension = tileSizeVoxels / cellSizeVoxels;
            if (dimension < 1 || dimension > MaximumGridDimension)
                return null;

            int stride = dimension + 1;
            for (int z = 0; z <= dimension; z++)
            for (int x = 0; x <= dimension; x++)
            {
                int worldX = originX + x * cellSizeVoxels;
                int worldZ = originZ + z * cellSizeVoxels;
                int index = x + z * stride;
                HeightScratch[index] = sampleProfile(worldX, worldZ).HighestSolidHeight + 1;
            }

            Vertices.Clear();
            Uvs.Clear();
            Normals.Clear();
            Tangents.Clear();
            MaterialParameters.Clear();
            CombinedTriangles.Clear();
            for (int i = 0; i < TrianglesByMaterial.Length; i++)
                TrianglesByMaterial[i].Clear();
            int surfaceCellCount = dimension * dimension;
            Array.Clear(VoxelTopVisibleScratch, 0, surfaceCellCount);
            if (cellSizeVoxels == 1)
                Array.Clear(VoxelTopConsumedScratch, 0, surfaceCellCount);

            for (int z = 0; z < dimension; z++)
            for (int x = 0; x < dimension; x++)
            {
                int worldX0 = originX + x * cellSizeVoxels;
                int worldZ0 = originZ + z * cellSizeVoxels;
                int centerWorldX = worldX0 + cellSizeVoxels / 2;
                int centerWorldZ = worldZ0 + cellSizeVoxels / 2;
                int chunkX = Mathf.FloorToInt(centerWorldX / (float)VoxelConstants.ChunkSize);
                int chunkZ = Mathf.FloorToInt(centerWorldZ / (float)VoxelConstants.ChunkSize);
                int dx = Mathf.Abs(chunkX - streamCenterChunk.x);
                int dz = Mathf.Abs(chunkZ - streamCenterChunk.y);
                int distance = Mathf.Max(dx, dz);

                // Near columns are supplied by normal editable ChunkData meshes.
                // The outer radius is clipped per cell so tiles may straddle the edge.
                if (distance <= nearChunkRadius || distance > renderRadiusChunks)
                    continue;

                ColumnProfile cellProfile = sampleProfile(centerWorldX, centerWorldZ);
                VoxelType surfaceType = sampleVoxel(
                    centerWorldX, cellProfile.HighestSolidHeight, centerWorldZ, cellProfile);
                if (!VoxelConstants.IsSolid(surfaceType))
                    surfaceType = VoxelType.NaturalStone;

                int materialIndex = ChunkMesher.GetMaterialIndex(surfaceType);
                int cellIndex = x + z * dimension;
                VoxelTopVisibleScratch[cellIndex] = true;
                VoxelTopMaterialScratch[cellIndex] = (byte)materialIndex;

                int p00 = x + z * stride;
                int p01 = p00 + stride;
                int p10 = p00 + 1;
                int p11 = p01 + 1;

                float localX0 = x * cellSizeVoxels;
                float localX1 = (x + 1) * cellSizeVoxels;
                float localZ0 = z * cellSizeVoxels;
                float localZ1 = (z + 1) * cellSizeVoxels;
                Vector3 a = new Vector3(localX0, HeightScratch[p00], localZ0);
                Vector3 b = new Vector3(localX0, HeightScratch[p01], localZ1);
                Vector3 c = new Vector3(localX1, HeightScratch[p11], localZ1);
                Vector3 d = new Vector3(localX1, HeightScratch[p10], localZ0);

                Vector3 firstNormal = Vector3.Cross(b - a, c - a);
                Vector3 secondNormal = Vector3.Cross(c - a, d - a);
                Vector3 normal = (firstNormal + secondNormal).normalized;
                if (normal.sqrMagnitude < 0.5f)
                    normal = Vector3.up;

                Vector3 tangent = Vector3.ProjectOnPlane(Vector3.right, normal).normalized;
                if (tangent.sqrMagnitude < 0.5f)
                    tangent = Vector3.ProjectOnPlane(Vector3.forward, normal).normalized;

                if (cellSizeVoxels == 1)
                {
                    VoxelTopHeightScratch[cellIndex] =
                        cellProfile.HighestSolidHeight + 1;
                    AddVoxelColumnSideWalls(
                        x, z, dimension,
                        worldX0, worldZ0,
                        localX0, localZ0,
                        cellProfile,
                        sampleProfile, sampleVoxel,
                        useSingleTextureArrayMaterial);
                    continue;
                }

                AddQuad(
                    a, b, c, d,
                    new Vector2(worldX0 * 0.25f, worldZ0 * 0.25f),
                    new Vector2(worldX0 * 0.25f, (worldZ0 + cellSizeVoxels) * 0.25f),
                    new Vector2((worldX0 + cellSizeVoxels) * 0.25f,
                        (worldZ0 + cellSizeVoxels) * 0.25f),
                    new Vector2((worldX0 + cellSizeVoxels) * 0.25f, worldZ0 * 0.25f),
                    normal, tangent, materialIndex, useSingleTextureArrayMaterial);
            }

            if (cellSizeVoxels == 1)
                BuildGreedyVoxelTopSurfaces(
                    dimension, stride, originX, originZ,
                    useSingleTextureArrayMaterial);
            else
                BuildBoundarySkirts(
                    dimension, stride, cellSizeVoxels, originX, originZ,
                    useSingleTextureArrayMaterial);

            if (Vertices.Count == 0)
                return null;

            int subMeshCount = useSingleTextureArrayMaterial ? 1 : VoxelMaterialCatalog.Count;
            var mesh = new Mesh
            {
                name = "DistantTerrain_" + originX + "_" + originZ + "_LOD" +
                       Mathf.RoundToInt(Mathf.Log(cellSizeVoxels, 2f)),
                indexFormat = Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = subMeshCount
            };
            mesh.SetVertices(Vertices);
            mesh.SetUVs(0, Uvs);
            mesh.SetNormals(Normals);
            mesh.SetTangents(Tangents);

            if (useSingleTextureArrayMaterial)
            {
                mesh.SetUVs(1, MaterialParameters);
                mesh.SetTriangles(CombinedTriangles, 0, false);
            }
            else
            {
                for (int i = 0; i < TrianglesByMaterial.Length; i++)
                    mesh.SetTriangles(TrianglesByMaterial[i], i, false);
            }

            mesh.RecalculateBounds();
            return mesh;
        }


        /// <summary>
        /// Emits vertical edge faces wherever a tile/cell has no rendered neighbor.
        /// Coarse LOD edges cannot assume that a finer adjacent tile fully covers them:
        /// their boundary samples differ between resolution levels. These skirts close
        /// the resulting cracks and also cover the inner LOD0-to-distant transition.
        /// </summary>
        private static void BuildBoundarySkirts(
            int dimension,
            int stride,
            int cellSizeVoxels,
            int originX,
            int originZ,
            bool useSingleTextureArrayMaterial)
        {
            for (int z = 0; z < dimension; z++)
            for (int x = 0; x < dimension; x++)
            {
                int cellIndex = x + z * dimension;
                if (!VoxelTopVisibleScratch[cellIndex])
                    continue;

                int p00 = x + z * stride;
                int p01 = p00 + stride;
                int p10 = p00 + 1;
                int p11 = p01 + 1;

                int y00 = HeightScratch[p00];
                int y01 = HeightScratch[p01];
                int y10 = HeightScratch[p10];
                int y11 = HeightScratch[p11];

                float x0 = x * cellSizeVoxels;
                float x1 = (x + 1) * cellSizeVoxels;
                float z0 = z * cellSizeVoxels;
                float z1 = (z + 1) * cellSizeVoxels;
                int worldX0 = originX + x * cellSizeVoxels;
                int worldX1 = worldX0 + cellSizeVoxels;
                int worldZ0 = originZ + z * cellSizeVoxels;
                int worldZ1 = worldZ0 + cellSizeVoxels;
                int material = VoxelTopMaterialScratch[cellIndex];

                bool westMissing = x == 0 ||
                    !VoxelTopVisibleScratch[cellIndex - 1];
                bool eastMissing = x + 1 == dimension ||
                    !VoxelTopVisibleScratch[cellIndex + 1];
                bool southMissing = z == 0 ||
                    !VoxelTopVisibleScratch[cellIndex - dimension];
                bool northMissing = z + 1 == dimension ||
                    !VoxelTopVisibleScratch[cellIndex + dimension];

                if (westMissing)
                {
                    AddSkirtQuad(
                        new Vector3(x0, y01, z1),
                        new Vector3(x0, y00, z0),
                        new Vector3(x0, y00 - BoundarySkirtDepth, z0),
                        new Vector3(x0, y01 - BoundarySkirtDepth, z1),
                        new Vector2(worldZ1 * 0.25f, y01 * 0.25f),
                        new Vector2(worldZ0 * 0.25f, y00 * 0.25f),
                        new Vector2(worldZ0 * 0.25f, (y00 - BoundarySkirtDepth) * 0.25f),
                        new Vector2(worldZ1 * 0.25f, (y01 - BoundarySkirtDepth) * 0.25f),
                        Vector3.left, Vector3.forward,
                        material, useSingleTextureArrayMaterial);
                }

                if (eastMissing)
                {
                    AddSkirtQuad(
                        new Vector3(x1, y10, z0),
                        new Vector3(x1, y11, z1),
                        new Vector3(x1, y11 - BoundarySkirtDepth, z1),
                        new Vector3(x1, y10 - BoundarySkirtDepth, z0),
                        new Vector2(-worldZ0 * 0.25f, y10 * 0.25f),
                        new Vector2(-worldZ1 * 0.25f, y11 * 0.25f),
                        new Vector2(-worldZ1 * 0.25f, (y11 - BoundarySkirtDepth) * 0.25f),
                        new Vector2(-worldZ0 * 0.25f, (y10 - BoundarySkirtDepth) * 0.25f),
                        Vector3.right, Vector3.back,
                        material, useSingleTextureArrayMaterial);
                }

                if (southMissing)
                {
                    AddSkirtQuad(
                        new Vector3(x0, y00, z0),
                        new Vector3(x1, y10, z0),
                        new Vector3(x1, y10 - BoundarySkirtDepth, z0),
                        new Vector3(x0, y00 - BoundarySkirtDepth, z0),
                        new Vector2(-worldX0 * 0.25f, y00 * 0.25f),
                        new Vector2(-worldX1 * 0.25f, y10 * 0.25f),
                        new Vector2(-worldX1 * 0.25f, (y10 - BoundarySkirtDepth) * 0.25f),
                        new Vector2(-worldX0 * 0.25f, (y00 - BoundarySkirtDepth) * 0.25f),
                        Vector3.back, Vector3.right,
                        material, useSingleTextureArrayMaterial);
                }

                if (northMissing)
                {
                    AddSkirtQuad(
                        new Vector3(x1, y11, z1),
                        new Vector3(x0, y01, z1),
                        new Vector3(x0, y01 - BoundarySkirtDepth, z1),
                        new Vector3(x1, y11 - BoundarySkirtDepth, z1),
                        new Vector2(worldX1 * 0.25f, y11 * 0.25f),
                        new Vector2(worldX0 * 0.25f, y01 * 0.25f),
                        new Vector2(worldX0 * 0.25f, (y01 - BoundarySkirtDepth) * 0.25f),
                        new Vector2(worldX1 * 0.25f, (y11 - BoundarySkirtDepth) * 0.25f),
                        Vector3.forward, Vector3.left,
                        material, useSingleTextureArrayMaterial);
                }
            }
        }

        private static void AddSkirtQuad(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD,
            Vector3 normal, Vector3 tangent,
            int materialIndex, bool useSingleTextureArrayMaterial)
        {
            AddQuad(
                a, b, c, d, uvA, uvB, uvC, uvD,
                normal, tangent, materialIndex, useSingleTextureArrayMaterial);
        }

        /// <summary>
        /// The first distant level keeps the same one-voxel stepped silhouette as the
        /// editable chunk mesh. Only after a 2x2 cell projects below the screen-space
        /// threshold do later levels switch to the smoother heightfield representation.
        /// </summary>
        private static void BuildGreedyVoxelTopSurfaces(
            int dimension,
            int stride,
            int originX,
            int originZ,
            bool useSingleTextureArrayMaterial)
        {
            for (int z = 0; z < dimension; z++)
            for (int x = 0; x < dimension; x++)
            {
                int startIndex = x + z * dimension;
                if (!VoxelTopVisibleScratch[startIndex] ||
                    VoxelTopConsumedScratch[startIndex])
                    continue;

                int topY = VoxelTopHeightScratch[startIndex];
                byte material = VoxelTopMaterialScratch[startIndex];

                int width = 1;
                while (x + width < dimension)
                {
                    int nextIndex = startIndex + width;
                    if (!VoxelTopVisibleScratch[nextIndex] ||
                        VoxelTopConsumedScratch[nextIndex] ||
                        HeightScratch[(x + width) + z * stride] != topY ||
                        VoxelTopMaterialScratch[nextIndex] != material)
                        break;
                    width++;
                }

                int rows = 1;
                while (z + rows < dimension)
                {
                    bool completeRow = true;
                    int rowStart = x + (z + rows) * dimension;
                    for (int dx = 0; dx < width; dx++)
                    {
                        int index = rowStart + dx;
                        if (!VoxelTopVisibleScratch[index] ||
                            VoxelTopConsumedScratch[index] ||
                            HeightScratch[(x + dx) + (z + rows) * stride] != topY ||
                            VoxelTopMaterialScratch[index] != material)
                        {
                            completeRow = false;
                            break;
                        }
                    }

                    if (!completeRow)
                        break;
                    rows++;
                }

                for (int dz = 0; dz < rows; dz++)
                for (int dx = 0; dx < width; dx++)
                    VoxelTopConsumedScratch[
                        (x + dx) + (z + dz) * dimension] = true;

                float localX0 = x;
                float localX1 = x + width;
                float localZ0 = z;
                float localZ1 = z + rows;
                Vector3 a = new Vector3(localX0, topY, localZ0);
                Vector3 b = new Vector3(localX0, topY, localZ1);
                Vector3 c = new Vector3(localX1, topY, localZ1);
                Vector3 d = new Vector3(localX1, topY, localZ0);

                int worldX0 = originX + x;
                int worldX1 = originX + x + width;
                int worldZ0 = originZ + z;
                int worldZ1 = originZ + z + rows;
                AddQuad(
                    a, b, c, d,
                    new Vector2(worldX0 * 0.25f, worldZ0 * 0.25f),
                    new Vector2(worldX0 * 0.25f, worldZ1 * 0.25f),
                    new Vector2(worldX1 * 0.25f, worldZ1 * 0.25f),
                    new Vector2(worldX1 * 0.25f, worldZ0 * 0.25f),
                    Vector3.up, Vector3.right, material,
                    useSingleTextureArrayMaterial, -1f);
            }
        }

        private static void AddVoxelColumnSideWalls(
            int x,
            int z,
            int dimension,
            int worldX,
            int worldZ,
            float localX,
            float localZ,
            ColumnProfile profile,
            Func<int, int, ColumnProfile> sampleProfile,
            Func<int, int, int, ColumnProfile, VoxelType> sampleVoxel,
            bool useSingleTextureArrayMaterial)
        {
            int topY = VoxelTopHeightScratch[x + z * dimension];
            float x0 = localX;
            float x1 = localX + 1f;
            float z0 = localZ;
            float z1 = localZ + 1f;

            int westHeight = x > 0
                ? VoxelTopHeightScratch[(x - 1) + z * dimension]
                : sampleProfile(worldX - 1, worldZ).HighestSolidHeight + 1;
            int eastHeight = x + 1 < dimension
                ? VoxelTopHeightScratch[(x + 1) + z * dimension]
                : sampleProfile(worldX + 1, worldZ).HighestSolidHeight + 1;
            int northHeight = z > 0
                ? VoxelTopHeightScratch[x + (z - 1) * dimension]
                : sampleProfile(worldX, worldZ - 1).HighestSolidHeight + 1;
            int southHeight = z + 1 < dimension
                ? VoxelTopHeightScratch[x + (z + 1) * dimension]
                : sampleProfile(worldX, worldZ + 1).HighestSolidHeight + 1;

            if (westHeight < topY)
                AddVoxelWall(0, westHeight, topY, worldX, worldZ,
                    x0, x1, z0, z1, profile, sampleVoxel,
                    useSingleTextureArrayMaterial);
            if (eastHeight < topY)
                AddVoxelWall(1, eastHeight, topY, worldX, worldZ,
                    x0, x1, z0, z1, profile, sampleVoxel,
                    useSingleTextureArrayMaterial);
            if (northHeight < topY)
                AddVoxelWall(2, northHeight, topY, worldX, worldZ,
                    x0, x1, z0, z1, profile, sampleVoxel,
                    useSingleTextureArrayMaterial);
            if (southHeight < topY)
                AddVoxelWall(3, southHeight, topY, worldX, worldZ,
                    x0, x1, z0, z1, profile, sampleVoxel,
                    useSingleTextureArrayMaterial);
        }

        private static void AddVoxelWall(
            int side,
            int lowerY,
            int topY,
            int worldX,
            int worldZ,
            float x0,
            float x1,
            float z0,
            float z1,
            ColumnProfile profile,
            Func<int, int, int, ColumnProfile, VoxelType> sampleVoxel,
            bool useSingleTextureArrayMaterial)
        {
            for (int y = lowerY; y < topY; y++)
            {
                VoxelType wallType = sampleVoxel(worldX, y, worldZ, profile);
                if (!VoxelConstants.IsSolid(wallType))
                    continue;

                int material = ChunkMesher.GetMaterialIndex(wallType);
                float y0 = y;
                float y1 = y + 1f;
                Vector3 a, b, c, d;
                Vector2 uvA, uvB, uvC, uvD;
                Vector3 normal, tangent;

                switch (side)
                {
                    case 0: // West, outward -X.
                        a = new Vector3(x0, y0, z1);
                        b = new Vector3(x0, y1, z1);
                        c = new Vector3(x0, y1, z0);
                        d = new Vector3(x0, y0, z0);
                        uvA = new Vector2((worldZ + 1) * 0.25f, y0 * 0.25f);
                        uvB = new Vector2((worldZ + 1) * 0.25f, y1 * 0.25f);
                        uvC = new Vector2(worldZ * 0.25f, y1 * 0.25f);
                        uvD = new Vector2(worldZ * 0.25f, y0 * 0.25f);
                        normal = Vector3.left;
                        tangent = Vector3.forward;
                        break;
                    case 1: // East, outward +X.
                        a = new Vector3(x1, y0, z0);
                        b = new Vector3(x1, y1, z0);
                        c = new Vector3(x1, y1, z1);
                        d = new Vector3(x1, y0, z1);
                        uvA = new Vector2(-worldZ * 0.25f, y0 * 0.25f);
                        uvB = new Vector2(-worldZ * 0.25f, y1 * 0.25f);
                        uvC = new Vector2(-(worldZ + 1) * 0.25f, y1 * 0.25f);
                        uvD = new Vector2(-(worldZ + 1) * 0.25f, y0 * 0.25f);
                        normal = Vector3.right;
                        tangent = Vector3.back;
                        break;
                    case 2: // North, outward -Z.
                        a = new Vector3(x0, y0, z0);
                        b = new Vector3(x0, y1, z0);
                        c = new Vector3(x1, y1, z0);
                        d = new Vector3(x1, y0, z0);
                        uvA = new Vector2(-worldX * 0.25f, y0 * 0.25f);
                        uvB = new Vector2(-worldX * 0.25f, y1 * 0.25f);
                        uvC = new Vector2(-(worldX + 1) * 0.25f, y1 * 0.25f);
                        uvD = new Vector2(-(worldX + 1) * 0.25f, y0 * 0.25f);
                        normal = Vector3.back;
                        tangent = Vector3.left;
                        break;
                    default: // South, outward +Z.
                        a = new Vector3(x1, y0, z1);
                        b = new Vector3(x1, y1, z1);
                        c = new Vector3(x0, y1, z1);
                        d = new Vector3(x0, y0, z1);
                        uvA = new Vector2((worldX + 1) * 0.25f, y0 * 0.25f);
                        uvB = new Vector2((worldX + 1) * 0.25f, y1 * 0.25f);
                        uvC = new Vector2(worldX * 0.25f, y1 * 0.25f);
                        uvD = new Vector2(worldX * 0.25f, y0 * 0.25f);
                        normal = Vector3.forward;
                        tangent = Vector3.right;
                        break;
                }

                AddQuad(
                    a, b, c, d, uvA, uvB, uvC, uvD,
                    normal, tangent, material, useSingleTextureArrayMaterial);
            }
        }

        private static void AddQuad(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD,
            Vector3 normal, Vector3 tangent,
            int materialIndex, bool useSingleTextureArrayMaterial,
            float tangentHandedness = 1f)
        {
            Vector4 tangent4 = new Vector4(
                tangent.x, tangent.y, tangent.z, tangentHandedness);
            Vector4 materialPayload = VoxelMaterialCatalog.GetVertexPayload(materialIndex);
            int first = Vertices.Count;

            Vertices.Add(a);
            Vertices.Add(b);
            Vertices.Add(c);
            Vertices.Add(d);
            Uvs.Add(uvA);
            Uvs.Add(uvB);
            Uvs.Add(uvC);
            Uvs.Add(uvD);
            for (int i = 0; i < 4; i++)
            {
                Normals.Add(normal);
                Tangents.Add(tangent4);
                if (useSingleTextureArrayMaterial)
                    MaterialParameters.Add(materialPayload);
            }

            List<int> triangles = useSingleTextureArrayMaterial
                ? CombinedTriangles
                : TrianglesByMaterial[materialIndex];
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            triangles.Add(first);
            triangles.Add(first + 2);
            triangles.Add(first + 3);
        }

        private static List<int>[] CreateTriangleLists()
        {
            var lists = new List<int>[VoxelMaterialCatalog.Count];
            for (int i = 0; i < lists.Length; i++)
                lists[i] = new List<int>(1024);
            return lists;
        }

    }
}
