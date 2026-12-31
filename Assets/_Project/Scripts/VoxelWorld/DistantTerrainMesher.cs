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
        private const int MaximumGridDimension = 128;
        private const int MaximumGridPoints = (MaximumGridDimension + 1) * (MaximumGridDimension + 1);

        private static readonly ColumnProfile[] ProfileScratch = new ColumnProfile[MaximumGridPoints];
        private static readonly int[] HeightScratch = new int[MaximumGridPoints];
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
                ColumnProfile profile = sampleProfile(worldX, worldZ);
                int index = x + z * stride;
                ProfileScratch[index] = profile;
                HeightScratch[index] = profile.HighestSolidHeight + 1;
            }

            Vertices.Clear();
            Uvs.Clear();
            Normals.Clear();
            Tangents.Clear();
            MaterialParameters.Clear();
            CombinedTriangles.Clear();
            for (int i = 0; i < TrianglesByMaterial.Length; i++)
                TrianglesByMaterial[i].Clear();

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

                AddQuad(
                    a, b, c, d,
                    new Vector2(worldX0 * 0.25f, worldZ0 * 0.25f),
                    new Vector2(worldX0 * 0.25f, worldZ1(worldZ0, cellSizeVoxels) * 0.25f),
                    new Vector2((worldX0 + cellSizeVoxels) * 0.25f,
                        (worldZ0 + cellSizeVoxels) * 0.25f),
                    new Vector2((worldX0 + cellSizeVoxels) * 0.25f, worldZ0 * 0.25f),
                    normal, tangent, materialIndex, useSingleTextureArrayMaterial);
            }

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

        private static void AddQuad(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD,
            Vector3 normal, Vector3 tangent,
            int materialIndex, bool useSingleTextureArrayMaterial)
        {
            Vector4 tangent4 = new Vector4(tangent.x, tangent.y, tangent.z, 1f);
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

        private static int worldZ1(int worldZ0, int cellSize) => worldZ0 + cellSize;
    }
}
