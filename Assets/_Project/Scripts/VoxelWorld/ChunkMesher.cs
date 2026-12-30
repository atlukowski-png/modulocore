using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds a face-culled terrain mesh. Factory machine voxel IDs remain logically solid,
    /// but their visible geometry is supplied by oriented 3D machine models.
    /// Every terrain voxel face receives a full 0-1 UV tile for procedural materials.
    /// </summary>
    public static class ChunkMesher
    {
        private static readonly Vector3Int[] FaceDirections =
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1)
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
            var trianglesByMaterial = new List<int>[14];
            for (int i = 0; i < trianglesByMaterial.Length; i++)
                trianglesByMaterial[i] = new List<int>(4096);

            Vector3Int origin = chunk.WorldOrigin;
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                VoxelType voxel = chunk.Get(x, y, z);
                if (!VoxelConstants.IsSolid(voxel) || IsStandaloneFactoryModel(voxel))
                    continue;

                Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                int material = GetMaterialIndex(voxel);
                for (int face = 0; face < FaceDirections.Length; face++)
                {
                    VoxelType neighbor = sampleWorldVoxel(worldCell + FaceDirections[face]);
                    if (VoxelConstants.IsSolid(neighbor) && !IsStandaloneFactoryModel(neighbor))
                        continue;

                    AddFace(vertices, uvs, trianglesByMaterial[material], new Vector3(x, y, z), face);
                }
            }

            var mesh = new Mesh
            {
                name = "ChunkMesh_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z,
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

        /// <summary>
        /// Draws the top of the support layer for top-down factory construction.
        /// Water is included as a visual surface but remains non-solid in voxel logic.
        /// </summary>
        public static Mesh BuildLayerSlice(ChunkData chunk, int worldY)
        {
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));

            var vertices = new List<Vector3>(1024);
            var uvs = new List<Vector2>(1024);
            var trianglesByMaterial = new List<int>[15];
            for (int i = 0; i < trianglesByMaterial.Length; i++)
                trianglesByMaterial[i] = new List<int>(1024);

            Vector3Int origin = chunk.WorldOrigin;
            int localY = worldY - origin.y;
            if ((uint)localY < VoxelConstants.ChunkSize)
            {
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    VoxelType voxel = chunk.Get(x, localY, z);
                    if (voxel == VoxelType.Water)
                    {
                        AddFace(vertices, uvs, trianglesByMaterial[14],
                            new Vector3(x, localY, z), 2);
                        continue;
                    }

                    if (!VoxelConstants.IsSolid(voxel) || IsStandaloneFactoryModel(voxel))
                        continue;

                    AddFace(vertices, uvs, trianglesByMaterial[GetMaterialIndex(voxel)],
                        new Vector3(x, localY, z), 2);
                }
            }

            var mesh = new Mesh
            {
                name = "FactoryLayerSlice_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z + "_Y" + worldY,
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

        /// <summary>
        /// Builds exposed water top and shoreline faces separately from opaque terrain.
        /// The water renderer has no MeshCollider, so it cannot act as solid ground.
        /// </summary>
        public static Mesh BuildWater(
            ChunkData chunk, Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));
            if (sampleWorldVoxel == null) throw new ArgumentNullException(nameof(sampleWorldVoxel));

            var vertices = new List<Vector3>(1024);
            var uvs = new List<Vector2>(1024);
            var triangles = new List<int>(1536);
            Vector3Int origin = chunk.WorldOrigin;

            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                if (chunk.Get(x, y, z) != VoxelType.Water)
                    continue;

                Vector3Int worldCell = origin + new Vector3Int(x, y, z);
                for (int face = 0; face < FaceDirections.Length; face++)
                {
                    if (face == 3 ||
                        sampleWorldVoxel(worldCell + FaceDirections[face]) != VoxelType.Air)
                        continue;

                    AddFace(vertices, uvs, triangles, new Vector3(x, y, z), face);
                }
            }

            if (vertices.Count == 0)
                return null;

            var mesh = new Mesh
            {
                name = "WaterMesh_" + chunk.Coordinate.x + "_" +
                       chunk.Coordinate.y + "_" + chunk.Coordinate.z,
                indexFormat = IndexFormat.UInt32,
                subMeshCount = 1
            };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0, false);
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
