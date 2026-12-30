using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds face-culled voxel meshes with Terraria-style hammer states. Hammer states
    /// change geometry only; texture/material selection always comes from the original voxel.
    /// The returned mesh is also used as the terrain MeshCollider source.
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
            new Vector2(0f, 0f), new Vector2(0f, 1f),
            new Vector2(1f, 1f), new Vector2(1f, 0f)
        };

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
            if (chunk == null) throw new ArgumentNullException(nameof(chunk));
            if (sampleWorldVoxel == null) throw new ArgumentNullException(nameof(sampleWorldVoxel));
            if (sampleWorldHammerState == null) throw new ArgumentNullException(nameof(sampleWorldHammerState));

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
                Vector3 localOrigin = new Vector3(x, y, z);
                int material = GetMaterialIndex(voxel);
                VoxelHammerState state = chunk.GetHammerState(x, y, z);

                if (state == VoxelHammerState.FullBlock)
                {
                    for (int face = 0; face < FaceDirections.Length; face++)
                    {
                        Vector3Int neighborPosition = worldCell + FaceDirections[face];
                        VoxelType neighbor = sampleWorldVoxel(neighborPosition);
                        if (VoxelConstants.IsSolid(neighbor) &&
                            (IsStandaloneFactoryModel(neighbor) ||
                             sampleWorldHammerState(neighborPosition) == VoxelHammerState.FullBlock))
                            continue;

                        AddFace(vertices, uvs, trianglesByMaterial[material], localOrigin, face);
                    }
                }
                else
                {
                    AddHammerShape(
                        vertices, uvs, trianglesByMaterial[material],
                        localOrigin, worldCell, state, sampleWorldVoxel, sampleWorldHammerState);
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

        /// <summary>Top-down support layer with the upper face of each hammered shape.</summary>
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

                    AddHammerTopFace(
                        vertices, uvs, trianglesByMaterial[GetMaterialIndex(voxel)],
                        new Vector3(x, localY, z), chunk.GetHammerState(x, localY, z));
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

        private static void AddHammerTopFace(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, VoxelHammerState state)
        {
            if (TryGetCornerRamp(state, out _, out bool ceiling, out int turns))
            {
                if (ceiling) { AddFace(vertices, uvs, triangles, origin + Vector3.up, 2); return; }
                AddCornerSurfaceGrid(vertices, uvs, triangles, origin, IsInnerCorner(state), false, turns);
                return;
            }
            switch (state)
            {
                case VoxelHammerState.HalfSlabBottom:
                    AddPolygon(vertices, uvs, triangles, origin,
                        new[] { new Vector3(0,0.5f,1), new Vector3(1,0.5f,1), new Vector3(1,0.5f,0), new Vector3(0,0.5f,0) });
                    break;
                case VoxelHammerState.RampNorth:
                case VoxelHammerState.RampEast:
                case VoxelHammerState.RampSouth:
                case VoxelHammerState.RampWest:
                    AddPolygon(vertices, uvs, triangles, origin, RotateRampPolygon(new[]
                    {
                        new Vector3(0,0,0), new Vector3(0,1,1),
                        new Vector3(1,1,1), new Vector3(1,0,0)
                    }, GetCardinalRampTurns(state)));
                    break;
                default:
                    AddFace(vertices, uvs, triangles, origin + Vector3.up, 2);
                    break;
            }
        }

        private static void AddHammerShape(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 localOrigin, Vector3Int worldCell, VoxelHammerState state,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            if (state == VoxelHammerState.HalfSlabBottom || state == VoxelHammerState.HalfSlabTop)
            {
                float low = state == VoxelHammerState.HalfSlabBottom ? 0f : 0.5f;
                float high = state == VoxelHammerState.HalfSlabBottom ? 0.5f : 1f;
                int lowerFace = state == VoxelHammerState.HalfSlabBottom ? 3 : -1;
                int upperFace = state == VoxelHammerState.HalfSlabTop ? 2 : -1;
                // Lower surface faces downward; upper surface faces upward.
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(0,low,0), new Vector3(1,low,0), new Vector3(1,low,1), new Vector3(0,low,1) },
                    lowerFace, sampleWorldVoxel, sampleWorldHammerState);
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(0,high,1), new Vector3(1,high,1), new Vector3(1,high,0), new Vector3(0,high,0) },
                    upperFace, sampleWorldVoxel, sampleWorldHammerState);
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(1,low,0), new Vector3(1,high,0), new Vector3(1,high,1), new Vector3(1,low,1) },
                    0, sampleWorldVoxel, sampleWorldHammerState);
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(0,low,1), new Vector3(0,high,1), new Vector3(0,high,0), new Vector3(0,low,0) },
                    1, sampleWorldVoxel, sampleWorldHammerState);
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(1,low,1), new Vector3(1,high,1), new Vector3(0,high,1), new Vector3(0,low,1) },
                    4, sampleWorldVoxel, sampleWorldHammerState);
                AddBoundaryPolygon(vertices, uvs, triangles, localOrigin, worldCell,
                    new[] { new Vector3(0,low,0), new Vector3(0,high,0), new Vector3(1,high,0), new Vector3(1,low,0) },
                    5, sampleWorldVoxel, sampleWorldHammerState);
                return;
            }

            if (TryGetCornerRamp(state, out _, out bool cornerCeiling, out int cornerTurns))
            {
                AddCornerRampShape(vertices, uvs, triangles, localOrigin, worldCell,
                    IsInnerCorner(state), cornerCeiling, cornerTurns, sampleWorldVoxel, sampleWorldHammerState);
                return;
            }

            int turns = GetCardinalRampTurns(state);
            bool ceiling = IsCeilingCardinalRamp(state);
            AddRampBoundary(vertices, uvs, triangles, localOrigin, worldCell,
                new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) },
                ceiling ? 2 : 3, turns, ceiling, sampleWorldVoxel, sampleWorldHammerState);
            AddRampBoundary(vertices, uvs, triangles, localOrigin, worldCell,
                new[] { new Vector3(0,0,1), new Vector3(1,0,1), new Vector3(1,1,1), new Vector3(0,1,1) },
                4, turns, ceiling, sampleWorldVoxel, sampleWorldHammerState);
            AddRampBoundary(vertices, uvs, triangles, localOrigin, worldCell,
                new[] { new Vector3(0,0,0), new Vector3(0,0,1), new Vector3(0,1,1) },
                1, turns, ceiling, sampleWorldVoxel, sampleWorldHammerState);
            AddRampBoundary(vertices, uvs, triangles, localOrigin, worldCell,
                new[] { new Vector3(1,0,0), new Vector3(1,1,1), new Vector3(1,0,1) },
                0, turns, ceiling, sampleWorldVoxel, sampleWorldHammerState);
            AddRampBoundary(vertices, uvs, triangles, localOrigin, worldCell,
                new[] { new Vector3(0,0,0), new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,0,0) },
                -1, turns, ceiling, sampleWorldVoxel, sampleWorldHammerState);
        }

        private static void AddRampBoundary(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3Int worldCell, Vector3[] polygon,
            int boundaryDir, int turns, bool ceiling,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            Vector3[] transformed = RotateRampPolygon(polygon, turns);
            if (ceiling)
            {
                for (int i = 0; i < transformed.Length; i++)
                    transformed[i] = new Vector3(transformed[i].x, 1f - transformed[i].y, transformed[i].z);
                Array.Reverse(transformed);
            }
            int transformedBoundary = boundaryDir < 0 ? -1 : RotateFaceIndex(boundaryDir, turns);
            AddBoundaryPolygon(vertices, uvs, triangles, origin, worldCell, transformed,
                transformedBoundary, sampleWorldVoxel, sampleWorldHammerState);
        }

        private static void AddCornerRampShape(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3Int worldCell, bool inner, bool ceiling, int turns,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            int baseFace = ceiling ? 2 : 3;
            Vector3[] basePolygon = ceiling
                ? new[] { new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,1,0), new Vector3(0,1,0) }
                : new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) };
            AddBoundaryPolygon(vertices, uvs, triangles, origin, worldCell,
                RotateRampPolygon(basePolygon, turns), RotateFaceIndex(baseFace, turns),
                sampleWorldVoxel, sampleWorldHammerState);
            AddCornerSurfaceGrid(vertices, uvs, triangles, origin, inner, ceiling, turns);
            for (int segment = 0; segment < 2; segment++)
            {
                float u0 = segment * 0.5f, u1 = (segment + 1) * 0.5f;
                for (int side = 0; side < 4; side++)
                    AddCornerSide(vertices, uvs, triangles, origin, worldCell, inner, ceiling, turns,
                        side, u0, u1, sampleWorldVoxel, sampleWorldHammerState);
            }
        }

        private static void AddCornerSide(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3Int worldCell, bool inner, bool ceiling, int turns,
            int side, float u0, float u1,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            float baseY = ceiling ? 1f : 0f;
            Vector3[] polygon;
            int boundary;
            switch (side)
            {
                case 0:
                    polygon = new[] { new Vector3(1,baseY,u0), new Vector3(1,CornerSurfaceY(1,u0,inner,ceiling),u0),
                        new Vector3(1,CornerSurfaceY(1,u1,inner,ceiling),u1), new Vector3(1,baseY,u1) };
                    boundary = 0; break;
                case 1:
                    polygon = new[] { new Vector3(0,baseY,u1), new Vector3(0,CornerSurfaceY(0,u1,inner,ceiling),u1),
                        new Vector3(0,CornerSurfaceY(0,u0,inner,ceiling),u0), new Vector3(0,baseY,u0) };
                    boundary = 1; break;
                case 2:
                    polygon = new[] { new Vector3(u1,baseY,1), new Vector3(u1,CornerSurfaceY(u1,1,inner,ceiling),1),
                        new Vector3(u0,CornerSurfaceY(u0,1,inner,ceiling),1), new Vector3(u0,baseY,1) };
                    boundary = 4; break;
                default:
                    polygon = new[] { new Vector3(u0,baseY,0), new Vector3(u0,CornerSurfaceY(u0,0,inner,ceiling),0),
                        new Vector3(u1,CornerSurfaceY(u1,0,inner,ceiling),0), new Vector3(u1,baseY,0) };
                    boundary = 5; break;
            }
            polygon = RotateRampPolygon(polygon, turns);
            if (ceiling) Array.Reverse(polygon);
            AddBoundaryPolygon(vertices, uvs, triangles, origin, worldCell, polygon,
                RotateFaceIndex(boundary, turns), sampleWorldVoxel, sampleWorldHammerState);
        }

        private static void AddCornerSurfaceGrid(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, bool inner, bool ceiling, int turns)
        {
            for (int z = 0; z < 2; z++)
            for (int x = 0; x < 2; x++)
            {
                float x0 = x * 0.5f, x1 = (x + 1) * 0.5f;
                float z0 = z * 0.5f, z1 = (z + 1) * 0.5f;
                Vector3[] patch =
                {
                    new Vector3(x0,CornerSurfaceY(x0,z1,inner,ceiling),z1),
                    new Vector3(x1,CornerSurfaceY(x1,z1,inner,ceiling),z1),
                    new Vector3(x1,CornerSurfaceY(x1,z0,inner,ceiling),z0),
                    new Vector3(x0,CornerSurfaceY(x0,z0,inner,ceiling),z0)
                };
                patch = RotateRampPolygon(patch, turns);
                if (ceiling) Array.Reverse(patch);
                AddPolygon(vertices, uvs, triangles, origin, patch);
            }
        }

        private static float CornerSurfaceY(float x, float z, bool inner, bool ceiling)
        {
            float height = inner ? Mathf.Max(x, z) : Mathf.Clamp01(x + z - 1f);
            return ceiling ? 1f - height : height;
        }

        private static bool TryGetCornerRamp(VoxelHammerState state, out bool inner, out bool ceiling, out int turns)
        {
            inner = false; ceiling = false; turns = 0;
            switch (state)
            {
                case VoxelHammerState.RampInnerNorthEast: inner = true; return true;
                case VoxelHammerState.RampInnerSouthEast: inner = true; turns = 1; return true;
                case VoxelHammerState.RampInnerSouthWest: inner = true; turns = 2; return true;
                case VoxelHammerState.RampInnerNorthWest: inner = true; turns = 3; return true;
                case VoxelHammerState.RampOuterNorthEast: return true;
                case VoxelHammerState.RampOuterSouthEast: turns = 1; return true;
                case VoxelHammerState.RampOuterSouthWest: turns = 2; return true;
                case VoxelHammerState.RampOuterNorthWest: turns = 3; return true;
                case VoxelHammerState.RampCeilingInnerNorthEast: inner = true; ceiling = true; return true;
                case VoxelHammerState.RampCeilingInnerSouthEast: inner = true; ceiling = true; turns = 1; return true;
                case VoxelHammerState.RampCeilingInnerSouthWest: inner = true; ceiling = true; turns = 2; return true;
                case VoxelHammerState.RampCeilingInnerNorthWest: inner = true; ceiling = true; turns = 3; return true;
                case VoxelHammerState.RampCeilingOuterNorthEast: ceiling = true; return true;
                case VoxelHammerState.RampCeilingOuterSouthEast: ceiling = true; turns = 1; return true;
                case VoxelHammerState.RampCeilingOuterSouthWest: ceiling = true; turns = 2; return true;
                case VoxelHammerState.RampCeilingOuterNorthWest: ceiling = true; turns = 3; return true;
                default: return false;
            }
        }

        private static bool IsInnerCorner(VoxelHammerState state) =>
            TryGetCornerRamp(state, out bool inner, out _, out _) && inner;

        private static bool IsCeilingCardinalRamp(VoxelHammerState state)
        {
            switch (state)
            {
                case VoxelHammerState.RampCeilingNorth:
                case VoxelHammerState.RampCeilingEast:
                case VoxelHammerState.RampCeilingSouth:
                case VoxelHammerState.RampCeilingWest:
                    return true;
                default:
                    return false;
            }
        }

        private static int GetCardinalRampTurns(VoxelHammerState state)
        {
            return state switch
            {
                VoxelHammerState.RampEast => 1,
                VoxelHammerState.RampCeilingEast => 1,
                VoxelHammerState.RampSouth => 2,
                VoxelHammerState.RampCeilingSouth => 2,
                VoxelHammerState.RampWest => 3,
                VoxelHammerState.RampCeilingWest => 3,
                _ => 0
            };
        }

        private static Vector3[] RotateRampPolygon(Vector3[] polygon, int quarterTurns)
        {
            if (quarterTurns == 0) return polygon;
            var result = new Vector3[polygon.Length];
            for (int i = 0; i < polygon.Length; i++)
            {
                Vector3 p = polygon[i] - new Vector3(0.5f, 0.5f, 0.5f);
                for (int turn = 0; turn < quarterTurns; turn++)
                    p = new Vector3(p.z, p.y, -p.x);
                result[i] = p + new Vector3(0.5f, 0.5f, 0.5f);
            }
            return result;
        }

        private static int RotateFaceIndex(int face, int quarterTurns)
        {
            Vector3 direction = FaceDirections[face];
            for (int i = 0; i < quarterTurns; i++)
                direction = new Vector3(direction.z, direction.y, -direction.x);

            Vector3Int rotatedDirection = new Vector3Int(
                Mathf.RoundToInt(direction.x),
                Mathf.RoundToInt(direction.y),
                Mathf.RoundToInt(direction.z));
            for (int i = 0; i < FaceDirections.Length; i++)
            {
                if (FaceDirections[i] == rotatedDirection)
                    return i;
            }
            return face;
        }

        private static void AddBoundaryPolygon(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3Int worldCell, Vector3[] polygon, int boundaryDir,
            Func<Vector3Int, VoxelType> sampleWorldVoxel,
            Func<Vector3Int, VoxelHammerState> sampleWorldHammerState)
        {
            if (boundaryDir >= 0)
            {
                Vector3Int neighborPosition = worldCell + FaceDirections[boundaryDir];
                VoxelType neighbor = sampleWorldVoxel(neighborPosition);
                if (VoxelConstants.IsSolid(neighbor) &&
                    (IsStandaloneFactoryModel(neighbor) ||
                     sampleWorldHammerState(neighborPosition) == VoxelHammerState.FullBlock))
                    return;
            }
            AddPolygon(vertices, uvs, triangles, origin, polygon);
        }

        private static void AddPolygon(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3[] polygon)
        {
            if (polygon == null || polygon.Length < 3)
                return;

            bool hasArea = false;
            Vector3 normal = Vector3.zero;
            for (int i = 1; i < polygon.Length - 1; i++)
            {
                Vector3 candidate = Vector3.Cross(
                    polygon[i] - polygon[0], polygon[i + 1] - polygon[0]);
                if (candidate.sqrMagnitude <= 0.0000001f)
                    continue;

                normal = candidate.normalized;
                hasArea = true;
                break;
            }
            if (!hasArea)
                return;

            bool useXz = Mathf.Abs(normal.y) >= Mathf.Abs(normal.x) &&
                         Mathf.Abs(normal.y) >= Mathf.Abs(normal.z);
            bool useZy = Mathf.Abs(normal.x) > Mathf.Abs(normal.z) &&
                         Mathf.Abs(normal.x) > Mathf.Abs(normal.y);
            int first = vertices.Count;

            for (int i = 0; i < polygon.Length; i++)
            {
                Vector3 point = polygon[i];
                vertices.Add(origin + point);
                uvs.Add(useXz ? new Vector2(point.x, point.z) :
                    (useZy ? new Vector2(point.z, point.y) : new Vector2(point.x, point.y)));
            }

            for (int i = 1; i < polygon.Length - 1; i++)
            {
                if (Vector3.Cross(polygon[i] - polygon[0], polygon[i + 1] - polygon[0]).sqrMagnitude <= 0.0000001f)
                    continue;
                triangles.Add(first);
                triangles.Add(first + i);
                triangles.Add(first + i + 1);
            }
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
