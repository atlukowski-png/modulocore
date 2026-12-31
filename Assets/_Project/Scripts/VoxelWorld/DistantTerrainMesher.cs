using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        private struct ClipVertex
        {
            internal Vector3 Position;
        }

        private static readonly ClipVertex[] ClipScratchA = new ClipVertex[12];
        private static readonly ClipVertex[] ClipScratchB = new ClipVertex[12];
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

        internal readonly struct SurfaceOverride
        {
            internal readonly int WorldX;
            internal readonly int WorldZ;
            internal readonly int BaseSurfaceY;
            internal readonly int SurfaceY;
            internal readonly int MaterialIndex;

            internal SurfaceOverride(
                int worldX, int worldZ, int baseSurfaceY, int surfaceY, int materialIndex)
            {
                WorldX = worldX;
                WorldZ = worldZ;
                BaseSurfaceY = baseSurfaceY;
                SurfaceY = surfaceY;
                MaterialIndex = materialIndex;
            }
        }

        internal sealed class BuildJob
        {
            internal readonly int OriginX, OriginZ, TileSizeVoxels, CellSizeVoxels;
            internal readonly Vector2Int StreamCenterChunk;
            internal readonly int NearChunkRadius, RenderRadiusChunks;
            internal readonly Func<int, int, ColumnProfile> SampleProfile;
            internal readonly Func<int, int, int, ColumnProfile, VoxelType> SampleVoxel;
            internal readonly SurfaceOverride[] SurfaceOverrides;
            internal readonly bool UseSingleTextureArrayMaterial;
            internal readonly int Dimension, Stride, SamplePointCount, CellCount, TotalWorkItems;
            internal int Phase, Cursor, CompletedWorkItems;
            internal bool Cancelled, IsComplete;
            internal Mesh Result;
            internal float Progress => TotalWorkItems > 0
                ? Mathf.Clamp01(CompletedWorkItems / (float)TotalWorkItems)
                : (IsComplete ? 1f : 0f);

            internal BuildJob(int ox, int oz, int tileSize, int cellSize,
                Vector2Int center, int near, int render,
                Func<int, int, ColumnProfile> profile,
                Func<int, int, int, ColumnProfile, VoxelType> voxel,
                SurfaceOverride[] surfaceOverrides, bool singleMaterial, int dimension)
            {
                OriginX=ox; OriginZ=oz; TileSizeVoxels=tileSize; CellSizeVoxels=cellSize;
                StreamCenterChunk=center; NearChunkRadius=near; RenderRadiusChunks=render;
                SampleProfile=profile; SampleVoxel=voxel;
                SurfaceOverrides=surfaceOverrides ?? new SurfaceOverride[0];
                UseSingleTextureArrayMaterial=singleMaterial;
                Dimension=dimension; Stride=dimension+1;
                SamplePointCount=Stride*Stride; CellCount=dimension*dimension;
                TotalWorkItems=SamplePointCount+CellCount*2+SurfaceOverrides.Length;
            }
        }

        // Scratch mesh buffers are shared; only one resumable tile build may own them.
        private static BuildJob _activeBuildJob;

        public static BuildJob BeginBuild(
            int originX, int originZ, int tileSizeVoxels, int cellSizeVoxels,
            Vector2Int center, int nearRadius, int renderRadius,
            Func<int, int, ColumnProfile> sampleProfile,
            Func<int, int, int, ColumnProfile, VoxelType> sampleVoxel,
            SurfaceOverride[] surfaceOverrides, bool singleMaterial)
        {
            if (_activeBuildJob != null)
                throw new InvalidOperationException(
                    "A distant terrain build is already using the shared mesh buffers.");
            if (sampleProfile == null || sampleVoxel == null ||
                cellSizeVoxels < 1 || tileSizeVoxels % cellSizeVoxels != 0)
                return null;
            int dimension = tileSizeVoxels / cellSizeVoxels;
            if (dimension < 1 || dimension > MaximumGridDimension)
                return null;

            Vertices.Clear(); Uvs.Clear(); Normals.Clear(); Tangents.Clear();
            MaterialParameters.Clear(); CombinedTriangles.Clear();
            for (int i=0; i<TrianglesByMaterial.Length; i++)
                TrianglesByMaterial[i].Clear();
            Array.Clear(VoxelTopVisibleScratch,0,dimension*dimension);

            _activeBuildJob = new BuildJob(
                originX,originZ,tileSizeVoxels,cellSizeVoxels,
                center,nearRadius,renderRadius,sampleProfile,sampleVoxel,
                surfaceOverrides,singleMaterial,dimension);
            return _activeBuildJob;
        }

        public static void CancelBuild(BuildJob job)
        {
            if(job==null)return;
            job.Cancelled=true;
            if(_activeBuildJob==job)_activeBuildJob=null;
        }

        /// <summary>Advance one tile by bounded sample/cell/edge work slices.</summary>
        public static bool StepBuild(BuildJob job,int maximumWorkItems,float maximumMilliseconds)
        {
            if(job==null||job.Cancelled||job.IsComplete)return true;
            if(_activeBuildJob!=job){job.Cancelled=true;return true;}

            int workLimit=Mathf.Max(1,maximumWorkItems);
            long start=Stopwatch.GetTimestamp();
            long timeLimit=Math.Max(1L,(long)(
                Mathf.Max(0.1f,maximumMilliseconds)*Stopwatch.Frequency/1000.0));
            int processed=0;
            while(!job.IsComplete&&processed<workLimit)
            {
                if(processed>0&&(processed&7)==0&&
                   Stopwatch.GetTimestamp()-start>=timeLimit)break;

                if(job.Phase==0)
                {
                    int x=job.Cursor%job.Stride,z=job.Cursor/job.Stride;
                    int wx=job.OriginX+x*job.CellSizeVoxels;
                    int wz=job.OriginZ+z*job.CellSizeVoxels;
                    HeightScratch[job.Cursor]=
                        job.SampleProfile(wx,wz).HighestSolidHeight+1;
                    job.Cursor++;
                    if(job.Cursor>=job.SamplePointCount){job.Phase=1;job.Cursor=0;}
                }
                else if(job.Phase==1)
                {
                    int x=job.Cursor%job.Dimension,z=job.Cursor/job.Dimension;
                    BuildSurfaceCell(job,x,z);
                    job.Cursor++;
                    if(job.Cursor>=job.CellCount){job.Phase=2;job.Cursor=0;}
                }
                else if(job.Phase==2)
                {
                    int x=job.Cursor%job.Dimension,z=job.Cursor/job.Dimension;
                    BuildBoundarySkirtCell(job,x,z);
                    job.Cursor++;
                    if(job.Cursor>=job.CellCount){job.Phase=3;job.Cursor=0;}
                }
                else if(job.Phase==3)
                {
                    if(job.Cursor<job.SurfaceOverrides.Length)
                    {
                        BuildSurfaceOverride(job,job.Cursor);
                        job.Cursor++;
                        processed++;
                        job.CompletedWorkItems++;
                        continue;
                    }
                    job.Phase=4;
                    job.Cursor=0;
                }
                else
                {
                    job.Result=CreateMesh(job);
                    job.IsComplete=true;
                    _activeBuildJob=null;
                    break;
                }
                processed++;
                job.CompletedWorkItems++;
            }
            return job.IsComplete;
        }


        private static void BuildSurfaceOverride(BuildJob job, int index)
        {
            SurfaceOverride edit = job.SurfaceOverrides[index];
            if (edit.SurfaceY <= edit.BaseSurfaceY)
                return;

            int editChunkX = Mathf.FloorToInt(
                edit.WorldX / (float)VoxelConstants.ChunkSize);
            int editChunkZ = Mathf.FloorToInt(
                edit.WorldZ / (float)VoxelConstants.ChunkSize);
            int editDistance = Mathf.Max(
                Mathf.Abs(editChunkX - job.StreamCenterChunk.x),
                Mathf.Abs(editChunkZ - job.StreamCenterChunk.y));
            if (editDistance <= job.NearChunkRadius)
                return;

            float x0 = edit.WorldX - job.OriginX;
            float x1 = x0 + 1f;
            float z0 = edit.WorldZ - job.OriginZ;
            float z1 = z0 + 1f;
            float lowerY = edit.BaseSurfaceY + 1f;
            float upperY = edit.SurfaceY + 1.01f;
            if (upperY <= lowerY)
                return;

            float u0 = edit.WorldX * 0.25f;
            float u1 = (edit.WorldX + 1) * 0.25f;
            float v0 = edit.WorldZ * 0.25f;
            float v1 = (edit.WorldZ + 1) * 0.25f;
            int material = edit.MaterialIndex;

            AddQuad(
                new Vector3(x0, lowerY, z1), new Vector3(x0, upperY, z1),
                new Vector3(x0, upperY, z0), new Vector3(x0, lowerY, z0),
                new Vector2(v1, lowerY * 0.25f), new Vector2(v1, upperY * 0.25f),
                new Vector2(v0, upperY * 0.25f), new Vector2(v0, lowerY * 0.25f),
                Vector3.left, Vector3.forward, material, job.UseSingleTextureArrayMaterial);

            AddQuad(
                new Vector3(x1, lowerY, z0), new Vector3(x1, upperY, z0),
                new Vector3(x1, upperY, z1), new Vector3(x1, lowerY, z1),
                new Vector2(-v0, lowerY * 0.25f), new Vector2(-v0, upperY * 0.25f),
                new Vector2(-v1, upperY * 0.25f), new Vector2(-v1, lowerY * 0.25f),
                Vector3.right, Vector3.back, material, job.UseSingleTextureArrayMaterial);

            AddQuad(
                new Vector3(x0, lowerY, z0), new Vector3(x0, upperY, z0),
                new Vector3(x1, upperY, z0), new Vector3(x1, lowerY, z0),
                new Vector2(-u0, lowerY * 0.25f), new Vector2(-u0, upperY * 0.25f),
                new Vector2(-u1, upperY * 0.25f), new Vector2(-u1, lowerY * 0.25f),
                Vector3.back, Vector3.left, material, job.UseSingleTextureArrayMaterial);

            AddQuad(
                new Vector3(x1, lowerY, z1), new Vector3(x1, upperY, z1),
                new Vector3(x0, upperY, z1), new Vector3(x0, lowerY, z1),
                new Vector2(u1, lowerY * 0.25f), new Vector2(u1, upperY * 0.25f),
                new Vector2(u0, upperY * 0.25f), new Vector2(u0, lowerY * 0.25f),
                Vector3.forward, Vector3.right, material, job.UseSingleTextureArrayMaterial);

            AddQuad(
                new Vector3(x0, upperY, z0), new Vector3(x0, upperY, z1),
                new Vector3(x1, upperY, z1), new Vector3(x1, upperY, z0),
                new Vector2(u0, v0), new Vector2(u0, v1),
                new Vector2(u1, v1), new Vector2(u1, v0),
                Vector3.up, Vector3.right, material, job.UseSingleTextureArrayMaterial);
        }

        private static void BuildSurfaceCell(BuildJob job,int x,int z)
        {
            int cell=job.CellSizeVoxels;
            int wx0=job.OriginX+x*cell,wz0=job.OriginZ+z*cell;
            int cx=wx0+cell/2,cz=wz0+cell/2;
            int chunkX=Mathf.FloorToInt(cx/(float)VoxelConstants.ChunkSize);
            int chunkZ=Mathf.FloorToInt(cz/(float)VoxelConstants.ChunkSize);
            int distance=Mathf.Max(
                Mathf.Abs(chunkX-job.StreamCenterChunk.x),
                Mathf.Abs(chunkZ-job.StreamCenterChunk.y));
            if(distance>job.RenderRadiusChunks)return;

            int nearMinWorldX=(job.StreamCenterChunk.x-job.NearChunkRadius)*
                VoxelConstants.ChunkSize;
            int nearMaxWorldX=(job.StreamCenterChunk.x+job.NearChunkRadius+1)*
                VoxelConstants.ChunkSize;
            int nearMinWorldZ=(job.StreamCenterChunk.y-job.NearChunkRadius)*
                VoxelConstants.ChunkSize;
            int nearMaxWorldZ=(job.StreamCenterChunk.y+job.NearChunkRadius+1)*
                VoxelConstants.ChunkSize;
            if(wx0>=nearMinWorldX && wx0+cell<=nearMaxWorldX &&
               wz0>=nearMinWorldZ && wz0+cell<=nearMaxWorldZ)
                return;

            ColumnProfile profile=job.SampleProfile(cx,cz);
            VoxelType type=job.SampleVoxel(cx,profile.HighestSolidHeight,cz,profile);
            if(!VoxelConstants.IsSolid(type))type=VoxelType.NaturalStone;
            int material=ChunkMesher.GetMaterialIndex(type);

            int p00=x+z*job.Stride,p01=p00+job.Stride,p10=p00+1,p11=p01+1;
            float x0=x*cell,x1=(x+1)*cell,z0=z*cell,z1=(z+1)*cell;
            Vector3 a=new Vector3(x0,HeightScratch[p00],z0);
            Vector3 b=new Vector3(x0,HeightScratch[p01],z1);
            Vector3 c=new Vector3(x1,HeightScratch[p11],z1);
            Vector3 d=new Vector3(x1,HeightScratch[p10],z0);
            Vector3 normal=(Vector3.Cross(b-a,c-a)+Vector3.Cross(c-a,d-a)).normalized;
            if(normal.sqrMagnitude<0.5f)normal=Vector3.up;
            Vector3 tangent=Vector3.ProjectOnPlane(Vector3.right,normal).normalized;
            if(tangent.sqrMagnitude<0.5f)
                tangent=Vector3.ProjectOnPlane(Vector3.forward,normal).normalized;

            // Clip the actual surface triangles against the exact full-detail square.
            // Center-only rejection let large coarse cells spill back across loaded chunks.
            float nearMinX=(job.StreamCenterChunk.x-job.NearChunkRadius)*
                VoxelConstants.ChunkSize-job.OriginX;
            float nearMaxX=(job.StreamCenterChunk.x+job.NearChunkRadius+1)*
                VoxelConstants.ChunkSize-job.OriginX;
            float nearMinZ=(job.StreamCenterChunk.y-job.NearChunkRadius)*
                VoxelConstants.ChunkSize-job.OriginZ;
            float nearMaxZ=(job.StreamCenterChunk.y+job.NearChunkRadius+1)*
                VoxelConstants.ChunkSize-job.OriginZ;

            bool emitted=AddClippedSurfaceTriangle(
                job,a,b,c,normal,tangent,material,
                nearMinX,nearMaxX,nearMinZ,nearMaxZ);
            emitted|=AddClippedSurfaceTriangle(
                job,a,c,d,normal,tangent,material,
                nearMinX,nearMaxX,nearMinZ,nearMaxZ);

            int index=x+z*job.Dimension;
            VoxelTopVisibleScratch[index]=emitted;
            if(emitted)
                VoxelTopMaterialScratch[index]=(byte)material;
        }

        private static bool AddClippedSurfaceTriangle(
            BuildJob job, Vector3 a, Vector3 b, Vector3 c,
            Vector3 normal, Vector3 tangent, int material,
            float nearMinX, float nearMaxX, float nearMinZ, float nearMaxZ)
        {
            bool emitted=false;
            ClipVertex[] input=ClipScratchA;
            ClipVertex[] output=ClipScratchB;

            // Disjoint regions outside the near-detail square:
            // west, east, then south/north limited to the square's X interval.
            input[0].Position=a; input[1].Position=b; input[2].Position=c;
            int count=ClipToPlane(input,3,output,0,nearMinX,false);
            emitted|=EmitClippedPolygon(job,output,count,normal,tangent,material);

            input[0].Position=a; input[1].Position=b; input[2].Position=c;
            count=ClipToPlane(input,3,output,0,nearMaxX,true);
            emitted|=EmitClippedPolygon(job,output,count,normal,tangent,material);

            input[0].Position=a; input[1].Position=b; input[2].Position=c;
            count=ClipToPlane(input,3,output,0,nearMinX,true);
            count=ClipToPlane(output,count,input,0,nearMaxX,false);
            count=ClipToPlane(input,count,output,2,nearMinZ,false);
            emitted|=EmitClippedPolygon(job,output,count,normal,tangent,material);

            input[0].Position=a; input[1].Position=b; input[2].Position=c;
            count=ClipToPlane(input,3,output,0,nearMinX,true);
            count=ClipToPlane(output,count,input,0,nearMaxX,false);
            count=ClipToPlane(input,count,output,2,nearMaxZ,true);
            emitted|=EmitClippedPolygon(job,output,count,normal,tangent,material);
            return emitted;
        }

        private static int ClipToPlane(
            ClipVertex[] input, int inputCount, ClipVertex[] output,
            int axis, float boundary, bool keepGreater)
        {
            if(inputCount<=0)return 0;
            int outputCount=0;
            Vector3 previous=input[inputCount-1].Position;
            float previousValue=GetClipAxis(previous,axis);
            bool previousInside=keepGreater
                ? previousValue>=boundary : previousValue<=boundary;

            for(int i=0;i<inputCount;i++)
            {
                Vector3 current=input[i].Position;
                float currentValue=GetClipAxis(current,axis);
                bool currentInside=keepGreater
                    ? currentValue>=boundary : currentValue<=boundary;

                if(currentInside!=previousInside)
                {
                    float denominator=currentValue-previousValue;
                    if(Mathf.Abs(denominator)>0.000001f)
                    {
                        float t=(boundary-previousValue)/denominator;
                        output[outputCount++].Position=Vector3.LerpUnclamped(
                            previous,current,t);
                    }
                }

                if(currentInside)
                    output[outputCount++].Position=current;

                previous=current;
                previousValue=currentValue;
                previousInside=currentInside;
            }

            return outputCount;
        }

        private static float GetClipAxis(Vector3 point,int axis) =>
            axis==0 ? point.x : point.z;

        private static bool EmitClippedPolygon(
            BuildJob job, ClipVertex[] polygon, int count,
            Vector3 normal, Vector3 tangent, int material)
        {
            if(count<3)return false;
            Vector3 first=polygon[0].Position;
            for(int i=1;i<count-1;i++)
            {
                Vector3 second=polygon[i].Position;
                Vector3 third=polygon[i+1].Position;
                AddTriangle(
                    first,second,third,
                    new Vector2((job.OriginX+first.x)*0.25f,
                                (job.OriginZ+first.z)*0.25f),
                    new Vector2((job.OriginX+second.x)*0.25f,
                                (job.OriginZ+second.z)*0.25f),
                    new Vector2((job.OriginX+third.x)*0.25f,
                                (job.OriginZ+third.z)*0.25f),
                    normal,tangent,material,job.UseSingleTextureArrayMaterial);
            }
            return true;
        }

        private static void AddTriangle(
            Vector3 a, Vector3 b, Vector3 c,
            Vector2 uvA, Vector2 uvB, Vector2 uvC,
            Vector3 normal, Vector3 tangent,
            int materialIndex, bool useSingleTextureArrayMaterial)
        {
            Vector4 tangent4=new Vector4(tangent.x,tangent.y,tangent.z,1f);
            Vector4 materialPayload=VoxelMaterialCatalog.GetVertexPayload(materialIndex);
            int first=Vertices.Count;
            Vertices.Add(a);Vertices.Add(b);Vertices.Add(c);
            Uvs.Add(uvA);Uvs.Add(uvB);Uvs.Add(uvC);
            for(int i=0;i<3;i++)
            {
                Normals.Add(normal);
                Tangents.Add(tangent4);
                if(useSingleTextureArrayMaterial)
                    MaterialParameters.Add(materialPayload);
            }

            List<int> triangles=useSingleTextureArrayMaterial
                ? CombinedTriangles : TrianglesByMaterial[materialIndex];
            triangles.Add(first);
            triangles.Add(first+1);
            triangles.Add(first+2);
        }

        private static void BuildBoundarySkirtCell(BuildJob job,int x,int z)
        {
            int index=x+z*job.Dimension;
            if(!VoxelTopVisibleScratch[index])return;
            int p00=x+z*job.Stride,p01=p00+job.Stride,p10=p00+1,p11=p01+1;
            int y00=HeightScratch[p00],y01=HeightScratch[p01];
            int y10=HeightScratch[p10],y11=HeightScratch[p11];
            float x0=x*job.CellSizeVoxels,x1=(x+1)*job.CellSizeVoxels;
            float z0=z*job.CellSizeVoxels,z1=(z+1)*job.CellSizeVoxels;
            int wx0=job.OriginX+x*job.CellSizeVoxels,wx1=wx0+job.CellSizeVoxels;
            int wz0=job.OriginZ+z*job.CellSizeVoxels,wz1=wz0+job.CellSizeVoxels;
            int material=VoxelTopMaterialScratch[index];
            bool west=x==0||!VoxelTopVisibleScratch[index-1];
            bool east=x+1==job.Dimension||!VoxelTopVisibleScratch[index+1];
            bool south=z==0||!VoxelTopVisibleScratch[index-job.Dimension];
            bool north=z+1==job.Dimension||!VoxelTopVisibleScratch[index+job.Dimension];

            if(west)AddSkirtQuad(
                new Vector3(x0,y01,z1),new Vector3(x0,y00,z0),
                new Vector3(x0,y00-BoundarySkirtDepth,z0),
                new Vector3(x0,y01-BoundarySkirtDepth,z1),
                new Vector2(wz1*0.25f,y01*0.25f),new Vector2(wz0*0.25f,y00*0.25f),
                new Vector2(wz0*0.25f,(y00-BoundarySkirtDepth)*0.25f),
                new Vector2(wz1*0.25f,(y01-BoundarySkirtDepth)*0.25f),
                Vector3.left,Vector3.forward,material,job.UseSingleTextureArrayMaterial);
            if(east)AddSkirtQuad(
                new Vector3(x1,y10,z0),new Vector3(x1,y11,z1),
                new Vector3(x1,y11-BoundarySkirtDepth,z1),
                new Vector3(x1,y10-BoundarySkirtDepth,z0),
                new Vector2(-wz0*0.25f,y10*0.25f),new Vector2(-wz1*0.25f,y11*0.25f),
                new Vector2(-wz1*0.25f,(y11-BoundarySkirtDepth)*0.25f),
                new Vector2(-wz0*0.25f,(y10-BoundarySkirtDepth)*0.25f),
                Vector3.right,Vector3.back,material,job.UseSingleTextureArrayMaterial);
            if(south)AddSkirtQuad(
                new Vector3(x0,y00,z0),new Vector3(x1,y10,z0),
                new Vector3(x1,y10-BoundarySkirtDepth,z0),
                new Vector3(x0,y00-BoundarySkirtDepth,z0),
                new Vector2(-wx0*0.25f,y00*0.25f),new Vector2(-wx1*0.25f,y10*0.25f),
                new Vector2(-wx1*0.25f,(y10-BoundarySkirtDepth)*0.25f),
                new Vector2(-wx0*0.25f,(y00-BoundarySkirtDepth)*0.25f),
                Vector3.back,Vector3.right,material,job.UseSingleTextureArrayMaterial);
            if(north)AddSkirtQuad(
                new Vector3(x1,y11,z1),new Vector3(x0,y01,z1),
                new Vector3(x0,y01-BoundarySkirtDepth,z1),
                new Vector3(x1,y11-BoundarySkirtDepth,z1),
                new Vector2(wx1*0.25f,y11*0.25f),new Vector2(wx0*0.25f,y01*0.25f),
                new Vector2(wx0*0.25f,(y01-BoundarySkirtDepth)*0.25f),
                new Vector2(wx1*0.25f,(y11-BoundarySkirtDepth)*0.25f),
                Vector3.forward,Vector3.left,material,job.UseSingleTextureArrayMaterial);
        }

        private static Mesh CreateMesh(BuildJob job)
        {
            if(Vertices.Count==0)return null;
            int subMeshes=job.UseSingleTextureArrayMaterial?1:VoxelMaterialCatalog.Count;
            var mesh=new Mesh
            {
                name="DistantTerrain_"+job.OriginX+"_"+job.OriginZ+
                    "_LOD"+Mathf.RoundToInt(Mathf.Log(job.CellSizeVoxels,2f)),
                indexFormat=Vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16,
                subMeshCount=subMeshes
            };
            mesh.SetVertices(Vertices);mesh.SetUVs(0,Uvs);
            mesh.SetNormals(Normals);mesh.SetTangents(Tangents);
            if(job.UseSingleTextureArrayMaterial)
            {
                mesh.SetUVs(1,MaterialParameters);
                mesh.SetTriangles(CombinedTriangles,0,false);
            }
            else
            {
                for(int i=0;i<TrianglesByMaterial.Length;i++)
                    mesh.SetTriangles(TrianglesByMaterial[i],i,false);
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
