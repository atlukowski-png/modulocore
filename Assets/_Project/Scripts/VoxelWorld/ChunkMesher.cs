using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds a face-culled mesh. Material slots:
    /// 0 NaturalStone, 1 DeepRock, 2 AlienChitin/OreVein, 3 industrial.
    /// Every voxel face receives a full 0-1 UV tile for procedural materials.
    /// </summary>
    public static class ChunkMesher
    {
        private static readonly Vector3Int[] FaceDirections =
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1)
        };

        // For each face, (0,1,2) and (0,2,3) wind toward the outward normal.
        private static readonly Vector3[][] FaceCorners =
        {
            new[] { new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(1,1,1), new Vector3(1,0,1) },
            new[] { new Vector3(0,0,1), new Vector3(0,1,1), new Vector3(0,1,0), new Vector3(0,0,0) },
            new[] { new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,1,0), new Vector3(0,1,0) },
            new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) },
            new[] { new Vector3(1,0,1), new Vector3(1,1,1), new Vector3(0,1,1), new Vector3(0,0,1) },
            new[] { new Vector3(0,0,0), new Vector3(0,1,0), new Vector3(1,1,0), new Vector3(1,0,0) }
        };

        private static readonly Vector2[] FaceUvs =
        {
            new Vector2(0f, 0f),
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(1f, 0f)
        };

        public static Mesh Build(ChunkData chunk, Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));
            if (sampleWorldVoxel == null) throw new ArgumentNullException(nameof(sampleWorldVoxel));

            var vertices = new List<Vector3>(4096);
            var uvs = new List<Vector2>(4096);
            var trianglesByMaterial = new List<int>[4];
            for (int i = 0; i < trianglesByMaterial.Length; i++)
                trianglesByMaterial[i] = new List<int>(4096);

            Vector3Int origin = chunk.WorldOrigin;
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                VoxelType voxel = chunk.Get(x, y, z);
                if (!VoxelConstants.IsSolid(voxel))
                    continue;

                Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                int material = GetMaterialIndex(voxel);
                for (int face = 0; face < FaceDirections.Length; face++)
                {
                    if (VoxelConstants.IsSolid(sampleWorldVoxel(worldCell + FaceDirections[face])))
                        continue;

                    AddFace(vertices, uvs, trianglesByMaterial[material], new Vector3(x, y, z), face);
                }
            }

            var mesh = new Mesh
            {
                name = $"ChunkMesh_{chunk.Coordinate.x}_{chunk.Coordinate.y}_{chunk.Coordinate.z}",
                indexFormat = IndexFormat.UInt32,
                subMeshCount = trianglesByMaterial.Length
            };

            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            for (int i = 0; i < trianglesByMaterial.Length; i++)
                mesh.SetTriangles(trianglesByMaterial[i], i, false);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddFace(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<int> triangles,
            Vector3 origin,
            int faceIndex)
        {
            int first = vertices.Count;
            Vector3[] corners = FaceCorners[faceIndex];

            for (int i = 0; i < 4; i++)
            {
                vertices.Add(origin + corners[i]);
                uvs.Add(FaceUvs[i]);
            }

            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            triangles.Add(first);
            triangles.Add(first + 2);
            triangles.Add(first + 3);
        }

        private static int GetMaterialIndex(VoxelType type)
        {
            switch (type)
            {
                case VoxelType.NaturalStone: return 0;
                case VoxelType.DeepRock: return 1;
                case VoxelType.AlienChitin:
                case VoxelType.OreVein: return 2;
                case VoxelType.FactoryFloor:
                case VoxelType.FactoryWall: return 3;
                default: return 0;
            }
        }
    }
}
