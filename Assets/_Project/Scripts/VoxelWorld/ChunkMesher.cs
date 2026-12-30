using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds face-culled voxel meshes. Every hammered shape is a deformation of the
    /// original eight cube corners; no subdivided grids or extra geometric control points
    /// are introduced. Render vertices are duplicated only at face seams for flat normals
    /// and independent per-face UV projection.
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
                List<int> materialTriangles = trianglesByMaterial[GetMaterialIndex(voxel)];
                VoxelHammerState state = chunk.GetHammerState(x, y, z);

                if (state == VoxelHammerState.FullBlock)
                {
                    for (int face = 0; face < FaceDirections.Length; face++)
                        AddBoundaryFace(vertices, uvs, materialTriangles, localOrigin, worldCell,
                            FaceCorners[face], face, sampleWorldVoxel);
                }
                else
                {
                    AddHammerShape(vertices, uvs, materialTriangles, localOrigin, worldCell,
                        state, sampleWorldVoxel);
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

        /// <summary>Top-down factory support layer, rendered from the same eight-corner shape.</summary>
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
                    Vector3 localOrigin = new Vector3(x, localY, z);
                    if (voxel == VoxelType.Water)
                    {
                        AddPolygon(vertices, uvs, trianglesByMaterial[14], localOrigin, FaceCorners[2]);
                        continue;
                    }

                    if (!VoxelConstants.IsSolid(voxel) || IsStandaloneFactoryModel(voxel))
                        continue;

                    VoxelHammerState shape = chunk.GetHammerState(x, localY, z);
                    if (IsCeilingState(shape))
                    {
                        AddPolygon(vertices, uvs, trianglesByMaterial[GetMaterialIndex(voxel)],
                            localOrigin, FaceCorners[2]);
                    }
                    else
                    {
                        Vector3[] corners = CreateShapeCorners(shape);
                        AddCornerFace(vertices, uvs, trianglesByMaterial[GetMaterialIndex(voxel)],
                            localOrigin, corners, 2);
                    }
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

                    AddPolygon(vertices, uvs, triangles, new Vector3(x, y, z), FaceCorners[face]);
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

        private static void AddHammerShape(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            VoxelHammerState state,
            Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            Vector3[] corners = CreateShapeCorners(state);
            int exposedSurfaceFace = IsCeilingState(state) ? 3 : 2;

            // Shared faces between solid voxels are internal, regardless of shape.
            // The exposed top/underside uses the four shared corner heights from generation.
            for (int face = 0; face < FaceDirections.Length; face++)
            {
                if (face == exposedSurfaceFace)
                    continue;

                AddBoundaryFace(vertices, uvs, triangles, origin, worldCell,
                    GetFaceFromCorners(corners, face), face, sampleWorldVoxel);
            }

            Vector3Int surfaceNeighbor = worldCell + FaceDirections[exposedSurfaceFace];
            if (!VoxelConstants.IsSolid(sampleWorldVoxel(surfaceNeighbor)))
                AddCornerFace(vertices, uvs, triangles, origin, corners, exposedSurfaceFace);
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
                SetCornerHeight(p, surfaceRing, sw * 0.5f);
                SetCornerHeight(p, surfaceRing + 1, se * 0.5f);
                SetCornerHeight(p, surfaceRing + 2, ne * 0.5f);
                SetCornerHeight(p, surfaceRing + 3, nw * 0.5f);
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
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3[] corners, int face)
        {
            AddPolygon(vertices, uvs, triangles, origin, GetFaceFromCorners(corners, face));
        }

        private static void AddBoundaryFace(
            List<Vector3> vertices,
            List<Vector2> uvs,
            List<int> triangles,
            Vector3 origin,
            Vector3Int worldCell,
            Vector3[] polygon,
            int boundaryDir,
            Func<Vector3Int, VoxelType> sampleWorldVoxel)
        {
            Vector3Int neighborPosition = worldCell + FaceDirections[boundaryDir];
            if (VoxelConstants.IsSolid(sampleWorldVoxel(neighborPosition)))
                return;

            AddPolygon(vertices, uvs, triangles, origin, polygon);
        }

        private const float TriangleAreaEpsilonSqr = 0.0000001f;
        private const float QuadAreaTieEpsilon = 0.000001f;

        private static void AddPolygon(
            List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
            Vector3 origin, Vector3[] polygon)
        {
            if (polygon == null || polygon.Length < 3)
                return;

            bool isQuad = polygon.Length == 4;
            bool useAlternateDiagonal = false;
            Vector3 normal = Vector3.zero;

            if (isQuad)
            {
                // Choose the lower-area split rather than always using the array's
                // first-to-third diagonal. Top and underside faces have opposite
                // winding, so an index-based choice otherwise flips by orientation.
                if (!TryChooseQuadSplit(polygon, out useAlternateDiagonal, out normal))
                    return;
            }
            else
            {
                bool hasArea = false;
                for (int i = 1; i < polygon.Length - 1; i++)
                {
                    Vector3 candidate = Vector3.Cross(
                        polygon[i] - polygon[0],
                        polygon[i + 1] - polygon[0]);
                    if (candidate.sqrMagnitude <= TriangleAreaEpsilonSqr)
                        continue;

                    normal = candidate.normalized;
                    hasArea = true;
                    break;
                }
                if (!hasArea)
                    return;
            }

            // Project along the dominant normal axis. This keeps UVs non-degenerate
            // for every ramp direction, including north/south slopes and warped corners.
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

            if (isQuad)
            {
                if (useAlternateDiagonal)
                {
                    triangles.Add(first);
                    triangles.Add(first + 1);
                    triangles.Add(first + 3);

                    triangles.Add(first + 1);
                    triangles.Add(first + 2);
                    triangles.Add(first + 3);
                }
                else
                {
                    triangles.Add(first);
                    triangles.Add(first + 1);
                    triangles.Add(first + 2);

                    triangles.Add(first);
                    triangles.Add(first + 2);
                    triangles.Add(first + 3);
                }
                return;
            }

            for (int i = 1; i < polygon.Length - 1; i++)
            {
                if (Vector3.Cross(
                    polygon[i] - polygon[0],
                    polygon[i + 1] - polygon[0]).sqrMagnitude <= TriangleAreaEpsilonSqr)
                    continue;

                triangles.Add(first);
                triangles.Add(first + i);
                triangles.Add(first + i + 1);
            }
        }

        /// <summary>
        /// Picks the quad diagonal that minimizes the sum of its two 3D triangle
        /// areas. With an equal-area tie, choose by endpoint position rather than
        /// polygon winding so top, underside, and side faces agree.
        /// </summary>
        private static bool TryChooseQuadSplit(
            Vector3[] polygon, out bool useAlternateDiagonal, out Vector3 faceNormal)
        {
            Vector3 split02First = Vector3.Cross(
                polygon[1] - polygon[0], polygon[2] - polygon[0]);
            Vector3 split02Second = Vector3.Cross(
                polygon[2] - polygon[0], polygon[3] - polygon[0]);
            Vector3 split13First = Vector3.Cross(
                polygon[1] - polygon[0], polygon[3] - polygon[0]);
            Vector3 split13Second = Vector3.Cross(
                polygon[2] - polygon[1], polygon[3] - polygon[1]);

            bool split02Valid =
                split02First.sqrMagnitude > TriangleAreaEpsilonSqr &&
                split02Second.sqrMagnitude > TriangleAreaEpsilonSqr;
            bool split13Valid =
                split13First.sqrMagnitude > TriangleAreaEpsilonSqr &&
                split13Second.sqrMagnitude > TriangleAreaEpsilonSqr;

            if (!split02Valid && !split13Valid)
            {
                useAlternateDiagonal = false;
                faceNormal = Vector3.zero;
                return false;
            }

            if (!split02Valid)
            {
                useAlternateDiagonal = true;
            }
            else if (!split13Valid)
            {
                useAlternateDiagonal = false;
            }
            else
            {
                // Cross-product magnitude is twice triangle area. The common factor
                // does not affect which diagonal has the lower total surface slope.
                float split02Area =
                    Mathf.Sqrt(split02First.sqrMagnitude) +
                    Mathf.Sqrt(split02Second.sqrMagnitude);
                float split13Area =
                    Mathf.Sqrt(split13First.sqrMagnitude) +
                    Mathf.Sqrt(split13Second.sqrMagnitude);

                if (split13Area < split02Area - QuadAreaTieEpsilon)
                    useAlternateDiagonal = true;
                else if (split02Area < split13Area - QuadAreaTieEpsilon)
                    useAlternateDiagonal = false;
                else
                    useAlternateDiagonal = AlternateDiagonalWinsTie(polygon);
            }

            faceNormal = (useAlternateDiagonal ? split13First : split02First).normalized;
            return true;
        }

        /// <summary>Stable world-axis tie-break independent of polygon winding.</summary>
        private static bool AlternateDiagonalWinsTie(Vector3[] polygon)
        {
            Vector3 first02 = polygon[0];
            Vector3 second02 = polygon[2];
            if (ComparePointCoordinates(first02, second02) > 0)
            {
                Vector3 swap = first02;
                first02 = second02;
                second02 = swap;
            }

            Vector3 first13 = polygon[1];
            Vector3 second13 = polygon[3];
            if (ComparePointCoordinates(first13, second13) > 0)
            {
                Vector3 swap = first13;
                first13 = second13;
                second13 = swap;
            }

            int firstComparison = ComparePointCoordinates(first13, first02);
            return firstComparison < 0 ||
                   (firstComparison == 0 &&
                    ComparePointCoordinates(second13, second02) < 0);
        }

        private static int ComparePointCoordinates(Vector3 a, Vector3 b)
        {
            if (a.x < b.x) return -1;
            if (a.x > b.x) return 1;
            if (a.y < b.y) return -1;
            if (a.y > b.y) return 1;
            if (a.z < b.z) return -1;
            if (a.z > b.z) return 1;
            return 0;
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
