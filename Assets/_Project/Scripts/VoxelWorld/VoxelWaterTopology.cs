using System;
using System.Collections.Generic;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Stage 1 water topology. Builds the bounded graph of water-reachable storage
    /// cells, same-height level regions, face openings and a bottom-up merge tree.
    /// This class does not move or own water volume.
    /// </summary>
    public sealed class VoxelWaterTopology
    {
        private const int FaceSamples = 8;
        private const int PortalSamples = 8;
        private const float GeometryEpsilon = 0.0001f;

        private static readonly Vector3Int[] FloodDirections =
        {
            Vector3Int.down, Vector3Int.up, Vector3Int.left,
            Vector3Int.right, new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };
        private static readonly Vector3Int[] PositiveDirections =
        {
            Vector3Int.right, new Vector3Int(0, 0, 1), Vector3Int.up
        };

        public readonly struct CellInfo
        {
            public readonly Vector3Int Position;
            public readonly int RegionId;
            public readonly float ActivationHeight;
            public readonly VoxelType SolidType;
            public readonly VoxelHammerState Shape;

            public CellInfo(Vector3Int position, int regionId, float activationHeight,
                VoxelType solidType, VoxelHammerState shape)
            {
                Position = position;
                RegionId = regionId;
                ActivationHeight = activationHeight;
                SolidType = solidType;
                Shape = shape;
            }
        }

        public readonly struct LevelRegion
        {
            public readonly int Id;
            public readonly int WorldY;
            public readonly int CellCount;
            public readonly Vector3Int Min;
            public readonly Vector3Int Max;

            public LevelRegion(int id, int worldY, int cellCount, Vector3Int min, Vector3Int max)
            {
                Id = id;
                WorldY = worldY;
                CellCount = cellCount;
                Min = min;
                Max = max;
            }
        }

        /// <summary>
        /// Horizontal openings have an eight-strip vertical profile. Vertical
        /// openings are horizontal portals that become available at their sill.
        /// </summary>
        public readonly struct Opening
        {
            public readonly int CellAIndex;
            public readonly int CellBIndex;
            public readonly int RegionA;
            public readonly int RegionB;
            public readonly Vector3Int CellA;
            public readonly Vector3Int CellB;
            public readonly float BottomElevation;
            public readonly float TopElevation;
            public readonly float MaximumArea;
            public readonly bool IsVerticalPortal;

            internal readonly ulong _bottomProfile;
            internal readonly ulong _topProfile;
            internal readonly byte _validSamples;

            internal Opening(
                int cellAIndex, int cellBIndex, int regionA, int regionB,
                Vector3Int cellA, Vector3Int cellB,
                float bottomElevation, float topElevation, float maximumArea,
                bool isVerticalPortal, ulong bottomProfile, ulong topProfile, byte validSamples)
            {
                CellAIndex = cellAIndex;
                CellBIndex = cellBIndex;
                RegionA = regionA;
                RegionB = regionB;
                CellA = cellA;
                CellB = cellB;
                BottomElevation = bottomElevation;
                TopElevation = topElevation;
                MaximumArea = maximumArea;
                IsVerticalPortal = isVerticalPortal;
                _bottomProfile = bottomProfile;
                _topProfile = topProfile;
                _validSamples = validSamples;
            }

            public float GetOpenAreaBelowHeight(float worldHeight)
            {
                if (IsVerticalPortal)
                    return worldHeight + GeometryEpsilon >= BottomElevation ? MaximumArea : 0f;

                float localHeight = worldHeight - CellA.y;
                float area = 0f;
                for (int sample = 0; sample < FaceSamples; sample++)
                {
                    if ((_validSamples & (1 << sample)) == 0)
                        continue;
                    int shift = sample * 8;
                    float bottom = (byte)(_bottomProfile >> shift) / 255f;
                    float top = (byte)(_topProfile >> shift) / 255f;
                    area += Mathf.Clamp(localHeight - bottom, 0f, top - bottom) / FaceSamples;
                }
                return area;
            }
        }

        /// <summary>
        /// Leaf IDs are cell indices [0, CellCount). Merge IDs follow them in
        /// this list and point to leaves or earlier merge nodes.
        /// </summary>
        public readonly struct MergeTreeNode
        {
            public readonly int Id;
            public readonly int LeftChildId;
            public readonly int RightChildId;
            public readonly float SaddleElevation;

            public MergeTreeNode(int id, int leftChildId, int rightChildId, float saddleElevation)
            {
                Id = id;
                LeftChildId = leftChildId;
                RightChildId = rightChildId;
                SaddleElevation = saddleElevation;
            }
        }

        private struct Cell
        {
            public Vector3Int Position;
            public VoxelType SolidType;
            public VoxelHammerState Shape;
            public float ActivationHeight;
        }

        private struct SweepEvent
        {
            public float Height;
            public int Kind; // 0 = activate cell, 1 = open face
            public int A;
            public int B;
        }

        private struct OpeningGeometry
        {
            public float BottomElevation;
            public float TopElevation;
            public float MaximumArea;
            public bool IsVerticalPortal;
            public ulong BottomPacked;
            public ulong TopPacked;
            public byte ValidSamples;
        }

        private sealed class DisjointSet
        {
            private readonly int[] _parents;
            private readonly byte[] _ranks;

            public DisjointSet(int count)
            {
                _parents = new int[count];
                _ranks = new byte[count];
                for (int i = 0; i < count; i++)
                    _parents[i] = i;
            }

            public int Find(int value)
            {
                int root = value;
                while (_parents[root] != root)
                    root = _parents[root];
                while (_parents[value] != value)
                {
                    int next = _parents[value];
                    _parents[value] = root;
                    value = next;
                }
                return root;
            }

            public int Union(int first, int second)
            {
                int a = Find(first);
                int b = Find(second);
                if (a == b)
                    return a;
                if (_ranks[a] < _ranks[b])
                {
                    int swap = a;
                    a = b;
                    b = swap;
                }
                _parents[b] = a;
                if (_ranks[a] == _ranks[b])
                    _ranks[a]++;
                return a;
            }
        }

        private readonly List<CellInfo> _cells = new List<CellInfo>();
        private readonly List<LevelRegion> _regions = new List<LevelRegion>();
        private readonly List<Opening> _openings = new List<Opening>();
        private readonly List<MergeTreeNode> _mergeTree = new List<MergeTreeNode>();
        private readonly Dictionary<Vector3Int, int> _cellRegionByPosition =
            new Dictionary<Vector3Int, int>();

        public IReadOnlyList<CellInfo> Cells => _cells;
        public IReadOnlyList<LevelRegion> Regions => _regions;
        public IReadOnlyList<Opening> Openings => _openings;
        public IReadOnlyList<MergeTreeNode> MergeTree => _mergeTree;
        public int CellCount => _cells.Count;
        public int RegionCount => _regions.Count;
        public int OpeningCount => _openings.Count;
        public int MergeNodeCount => _mergeTree.Count;

        public bool TryGetRegionId(Vector3Int worldCell, out int regionId)
        {
            return _cellRegionByPosition.TryGetValue(worldCell, out regionId);
        }

        public Color GetRegionColor(int regionId)
        {
            return Color.HSVToRGB(Mathf.Repeat(regionId * 0.61803398875f, 1f), 0.72f, 1f);
        }

        /// <summary>
        /// Dry cells are included when reachable from existing water and no higher
        /// than one cell above the highest solid in their 3x3 loaded chunk-column
        /// neighborhood. Missing/unloaded chunks are closed boundaries.
        /// </summary>
        public void Rebuild(IEnumerable<ChunkData> loadedChunks, Func<Vector3Int, bool> isWaterSeed)
        {
            if (isWaterSeed == null) throw new ArgumentNullException(nameof(isWaterSeed));
            var orderedChunks = new List<ChunkData>();
            var chunksByCoordinate = new Dictionary<Vector3Int, ChunkData>();
            foreach (ChunkData chunk in loadedChunks)
            {
                if (chunk == null)
                    continue;
                orderedChunks.Add(chunk);
                chunksByCoordinate[chunk.Coordinate] = chunk;
            }
            orderedChunks.Sort(CompareChunks);

            var maxHeightByColumn = new Dictionary<Vector2Int, int>();
            var seedPositions = new List<Vector3Int>();

            for (int chunkIndex = 0; chunkIndex < orderedChunks.Count; chunkIndex++)
            {
                ChunkData chunk = orderedChunks[chunkIndex];
                Vector3Int origin = chunk.WorldOrigin;
                Vector2Int columnKey = new Vector2Int(chunk.Coordinate.x, chunk.Coordinate.z);
                int maximum = maxHeightByColumn.TryGetValue(columnKey, out int prior)
                    ? prior : int.MinValue;

                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    VoxelType solidType = chunk.GetSolidVoxelType(x, y, z);
                    int worldY = origin.y + y;
                    Vector3Int position = origin + new Vector3Int(x, y, z);
                    if (VoxelConstants.IsSolid(solidType) && worldY > maximum)
                        maximum = worldY;
                    if (isWaterSeed(position))
                    {
                        seedPositions.Add(position);
                        if (worldY > maximum) maximum = worldY;
                    }
                }
                maxHeightByColumn[columnKey] = maximum;
            }

            if (seedPositions.Count == 0)
            {
                PublishEmpty();
                return;
            }

            var domainTopByColumn = new Dictionary<Vector2Int, int>();
            foreach (KeyValuePair<Vector2Int, int> entry in maxHeightByColumn)
            {
                int neighborhoodMaximum = entry.Value;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    Vector2Int neighbor = new Vector2Int(entry.Key.x + dx, entry.Key.y + dz);
                    if (maxHeightByColumn.TryGetValue(neighbor, out int height) &&
                        height > neighborhoodMaximum)
                        neighborhoodMaximum = height;
                }
                domainTopByColumn[entry.Key] = neighborhoodMaximum + 1;
            }

            var cells = new List<Cell>();
            var cellIndices = new Dictionary<Vector3Int, int>();
            var floodQueue = new Queue<int>();

            for (int i = 0; i < seedPositions.Count; i++)
            {
                Vector3Int position = seedPositions[i];
                if (cellIndices.ContainsKey(position) ||
                    !TryReadCell(position, chunksByCoordinate, domainTopByColumn, isWaterSeed, out Cell seed))
                    continue;
                AddCell(seed, cells, cellIndices, floodQueue);
            }

            while (floodQueue.Count > 0)
            {
                Cell current = cells[floodQueue.Dequeue()];
                for (int directionIndex = 0; directionIndex < FloodDirections.Length; directionIndex++)
                {
                    Vector3Int neighborPosition = current.Position + FloodDirections[directionIndex];
                    if (cellIndices.ContainsKey(neighborPosition) ||
                        !TryReadCell(
                            neighborPosition, chunksByCoordinate, domainTopByColumn,
                            isWaterSeed, out Cell neighbor))
                        continue;
                    if (!TryCreateOpening(current, neighbor, out _))
                        continue;
                    AddCell(neighbor, cells, cellIndices, floodQueue);
                }
            }

            var pendingOpenings = new List<Opening>();
            var levelSets = new DisjointSet(cells.Count);
            for (int cellIndex = 0; cellIndex < cells.Count; cellIndex++)
            {
                Cell cell = cells[cellIndex];
                for (int directionIndex = 0; directionIndex < PositiveDirections.Length; directionIndex++)
                {
                    Vector3Int neighborPosition = cell.Position + PositiveDirections[directionIndex];
                    if (!cellIndices.TryGetValue(neighborPosition, out int neighborIndex))
                        continue;

                    Cell neighbor = cells[neighborIndex];
                    if (!TryCreateOpening(cell, neighbor, out OpeningGeometry geometry))
                        continue;

                    if (cell.Position.y == neighbor.Position.y)
                        levelSets.Union(cellIndex, neighborIndex);

                    pendingOpenings.Add(new Opening(
                        cellIndex, neighborIndex, -1, -1,
                        cell.Position, neighbor.Position,
                        geometry.BottomElevation, geometry.TopElevation,
                        geometry.MaximumArea, geometry.IsVerticalPortal,
                        geometry.BottomPacked, geometry.TopPacked, geometry.ValidSamples));
                }
            }

            var regionByRoot = new Dictionary<int, int>();
            var regionCounts = new List<int>();
            var regionY = new List<int>();
            var regionMin = new List<Vector3Int>();
            var regionMax = new List<Vector3Int>();
            var regionIdsByCell = new int[cells.Count];

            for (int i = 0; i < cells.Count; i++)
            {
                int root = levelSets.Find(i);
                if (!regionByRoot.TryGetValue(root, out int regionId))
                {
                    regionId = regionByRoot.Count;
                    regionByRoot.Add(root, regionId);
                    Vector3Int position = cells[i].Position;
                    regionCounts.Add(0);
                    regionY.Add(position.y);
                    regionMin.Add(position);
                    regionMax.Add(position);
                }
                regionIdsByCell[i] = regionId;
                regionCounts[regionId]++;
                regionMin[regionId] = Vector3Int.Min(regionMin[regionId], cells[i].Position);
                regionMax[regionId] = Vector3Int.Max(regionMax[regionId], cells[i].Position);
            }

            var nextRegions = new List<LevelRegion>(regionCounts.Count);
            for (int i = 0; i < regionCounts.Count; i++)
                nextRegions.Add(new LevelRegion(i, regionY[i], regionCounts[i], regionMin[i], regionMax[i]));

            var openings = new List<Opening>(pendingOpenings.Count);
            for (int i = 0; i < pendingOpenings.Count; i++)
            {
                Opening opening = pendingOpenings[i];
                openings.Add(new Opening(
                    opening.CellAIndex, opening.CellBIndex,
                    regionIdsByCell[opening.CellAIndex], regionIdsByCell[opening.CellBIndex],
                    opening.CellA, opening.CellB,
                    opening.BottomElevation, opening.TopElevation, opening.MaximumArea,
                    opening.IsVerticalPortal,
                    opening._bottomProfile, opening._topProfile, opening._validSamples));
            }

            List<MergeTreeNode> mergeTree = BuildMergeTree(cells, openings);
            var cellInfo = new List<CellInfo>(cells.Count);
            var regionLookup = new Dictionary<Vector3Int, int>(cells.Count);
            for (int i = 0; i < cells.Count; i++)
            {
                Cell cell = cells[i];
                int regionId = regionIdsByCell[i];
                cellInfo.Add(new CellInfo(
                    cell.Position, regionId, cell.ActivationHeight, cell.SolidType, cell.Shape));
                regionLookup.Add(cell.Position, regionId);
            }

            _cells.Clear();
            _cells.AddRange(cellInfo);
            _regions.Clear();
            _regions.AddRange(nextRegions);
            _openings.Clear();
            _openings.AddRange(openings);
            _mergeTree.Clear();
            _mergeTree.AddRange(mergeTree);
            _cellRegionByPosition.Clear();
            foreach (KeyValuePair<Vector3Int, int> entry in regionLookup)
                _cellRegionByPosition.Add(entry.Key, entry.Value);
        }

        private static int CompareChunks(ChunkData a, ChunkData b)
        {
            int compare = a.Coordinate.x.CompareTo(b.Coordinate.x);
            if (compare != 0) return compare;
            compare = a.Coordinate.y.CompareTo(b.Coordinate.y);
            if (compare != 0) return compare;
            return a.Coordinate.z.CompareTo(b.Coordinate.z);
        }

        private static void AddCell(
            Cell cell, List<Cell> cells, Dictionary<Vector3Int, int> indices, Queue<int> queue)
        {
            int index = cells.Count;
            cells.Add(cell);
            indices.Add(cell.Position, index);
            queue.Enqueue(index);
        }

        private static bool TryReadCell(
            Vector3Int position,
            Dictionary<Vector3Int, ChunkData> chunks,
            Dictionary<Vector2Int, int> domainTopByColumn,
            Func<Vector3Int, bool> isWaterSeed,
            out Cell cell)
        {
            cell = default;
            Vector3Int chunkCoordinate = WorldToChunkCoordinate(position);
            if (!chunks.TryGetValue(chunkCoordinate, out ChunkData chunk))
                return false;

            Vector3Int local = position - chunk.WorldOrigin;
            VoxelType type = chunk.GetSolidVoxelType(local.x, local.y, local.z);
            VoxelHammerState shape = chunk.GetHammerState(local.x, local.y, local.z);
            bool wet = isWaterSeed(position);
            byte capacity = VoxelFluidGeometry.GetCapacity(type, shape);
            if (capacity == 0 && !wet) return false;
            if (!wet)
            {
                Vector2Int column = new Vector2Int(chunkCoordinate.x, chunkCoordinate.z);
                if (!domainTopByColumn.TryGetValue(column, out int domainTop) ||
                    position.y > domainTop)
                    return false;
            }

            cell = new Cell
            {
                Position = position,
                SolidType = type,
                Shape = shape,
                ActivationHeight = GetActivationHeight(position, type, shape, capacity)
            };
            return true;
        }

        private static int FloorDiv(int value, int divisor)
        {
            int quotient = value / divisor;
            return value % divisor < 0 ? quotient - 1 : quotient;
        }

        private static Vector3Int WorldToChunkCoordinate(Vector3Int position)
        {
            int size = VoxelConstants.ChunkSize;
            return new Vector3Int(
                FloorDiv(position.x, size), FloorDiv(position.y, size), FloorDiv(position.z, size));
        }

        private static float GetActivationHeight(
            Vector3Int position, VoxelType type, VoxelHammerState shape, byte capacity)
        {
            if (capacity == 0)
                return position.y;

            float minimumLower = float.PositiveInfinity;
            for (int z = 0; z < PortalSamples; z++)
            for (int x = 0; x < PortalSamples; x++)
            {
                float sampleX = (x + 0.5f) / PortalSamples;
                float sampleZ = (z + 0.5f) / PortalSamples;
                if (VoxelFluidGeometry.TryGetFreeInterval(
                        type, shape, sampleX, sampleZ, out float lower, out float upper) &&
                    upper > lower + GeometryEpsilon && lower < minimumLower)
                    minimumLower = lower;
            }
            if (float.IsPositiveInfinity(minimumLower))
                minimumLower = 0f;
            return position.y + minimumLower;
        }

        private static bool TryCreateOpening(Cell a, Cell b, out OpeningGeometry opening)
        {
            opening = default;
            Vector3Int direction = b.Position - a.Position;
            if (Mathf.Abs(direction.x) + Mathf.Abs(direction.y) + Mathf.Abs(direction.z) != 1)
                return false;
            return direction.y != 0
                ? TryCreateVerticalPortal(a, b, direction, out opening)
                : TryCreateHorizontalFaceOpening(a, b, direction, out opening);
        }

        private static bool TryCreateHorizontalFaceOpening(
            Cell a, Cell b, Vector3Int direction, out OpeningGeometry opening)
        {
            opening = default;
            ulong bottomPacked = 0UL;
            ulong topPacked = 0UL;
            byte validMask = 0;
            float minimumBottom = float.PositiveInfinity;
            float maximumTop = float.NegativeInfinity;
            float maximumArea = 0f;

            for (int sample = 0; sample < FaceSamples; sample++)
            {
                float t = (sample + 0.5f) / FaceSamples;
                float aX = direction.x > 0 ? 1f : direction.x < 0 ? 0f : t;
                float bX = direction.x > 0 ? 0f : direction.x < 0 ? 1f : t;
                float aZ = direction.z > 0 ? 1f : direction.z < 0 ? 0f : t;
                float bZ = direction.z > 0 ? 0f : direction.z < 0 ? 1f : t;

                if (!VoxelFluidGeometry.TryGetFreeInterval(
                        a.SolidType, a.Shape, aX, aZ, out float aLow, out float aHigh) ||
                    !VoxelFluidGeometry.TryGetFreeInterval(
                        b.SolidType, b.Shape, bX, bZ, out float bLow, out float bHigh))
                    continue;

                float bottom = Mathf.Max(aLow, bLow);
                float top = Mathf.Min(aHigh, bHigh);
                if (top <= bottom + GeometryEpsilon)
                    continue;

                int bottomByte = Mathf.Clamp(Mathf.CeilToInt(bottom * 255f), 0, 255);
                int topByte = Mathf.Clamp(Mathf.FloorToInt(top * 255f), 0, 255);
                if (topByte <= bottomByte)
                    topByte = Mathf.Min(255, bottomByte + 1);
                if (topByte <= bottomByte)
                    continue;

                int shift = sample * 8;
                bottomPacked |= (ulong)(byte)bottomByte << shift;
                topPacked |= (ulong)(byte)topByte << shift;
                validMask |= (byte)(1 << sample);
                minimumBottom = Mathf.Min(minimumBottom, bottom);
                maximumTop = Mathf.Max(maximumTop, top);
                maximumArea += (topByte - bottomByte) / (255f * FaceSamples);
            }

            if (validMask == 0 || maximumArea <= 0f)
                return false;

            opening = new OpeningGeometry
            {
                BottomElevation = a.Position.y + minimumBottom,
                TopElevation = a.Position.y + maximumTop,
                MaximumArea = maximumArea,
                IsVerticalPortal = false,
                BottomPacked = bottomPacked,
                TopPacked = topPacked,
                ValidSamples = validMask
            };
            return true;
        }

        private static bool TryCreateVerticalPortal(
            Cell a, Cell b, Vector3Int direction, out OpeningGeometry opening)
        {
            opening = default;
            Cell lowerCell = direction.y > 0 ? a : b;
            Cell upperCell = direction.y > 0 ? b : a;
            int openSamples = 0;

            for (int z = 0; z < PortalSamples; z++)
            for (int x = 0; x < PortalSamples; x++)
            {
                float sampleX = (x + 0.5f) / PortalSamples;
                float sampleZ = (z + 0.5f) / PortalSamples;
                if (!VoxelFluidGeometry.TryGetFreeInterval(
                        lowerCell.SolidType, lowerCell.Shape, sampleX, sampleZ,
                        out float lowerLow, out float lowerHigh) ||
                    !VoxelFluidGeometry.TryGetFreeInterval(
                        upperCell.SolidType, upperCell.Shape, sampleX, sampleZ,
                        out float upperLow, out float upperHigh))
                    continue;

                if (lowerLow < 1f - GeometryEpsilon &&
                    lowerHigh >= 1f - GeometryEpsilon &&
                    upperLow <= GeometryEpsilon &&
                    upperHigh > GeometryEpsilon)
                    openSamples++;
            }

            if (openSamples == 0)
                return false;

            float sill = lowerCell.Position.y + 1f;
            opening = new OpeningGeometry
            {
                BottomElevation = sill,
                TopElevation = sill,
                MaximumArea = openSamples / (float)(PortalSamples * PortalSamples),
                IsVerticalPortal = true
            };
            return true;
        }

        private static List<MergeTreeNode> BuildMergeTree(List<Cell> cells, List<Opening> openings)
        {
            var events = new List<SweepEvent>(cells.Count + openings.Count);
            for (int i = 0; i < cells.Count; i++)
                events.Add(new SweepEvent
                {
                    Height = cells[i].ActivationHeight, Kind = 0, A = i, B = -1
                });

            for (int i = 0; i < openings.Count; i++)
            {
                Opening opening = openings[i];
                float activation = Mathf.Max(
                    cells[opening.CellAIndex].ActivationHeight,
                    cells[opening.CellBIndex].ActivationHeight);
                events.Add(new SweepEvent
                {
                    Height = Mathf.Max(opening.BottomElevation, activation),
                    Kind = 1,
                    A = opening.CellAIndex,
                    B = opening.CellBIndex
                });
            }

            events.Sort((left, right) =>
            {
                int compare = left.Height.CompareTo(right.Height);
                if (compare != 0) return compare;
                compare = left.Kind.CompareTo(right.Kind);
                if (compare != 0) return compare;
                compare = left.A.CompareTo(right.A);
                return compare != 0 ? compare : left.B.CompareTo(right.B);
            });

            var sets = new DisjointSet(cells.Count);
            var active = new bool[cells.Count];
            var treeRootBySet = new int[cells.Count];
            var mergeNodes = new List<MergeTreeNode>(Mathf.Max(0, cells.Count - 1));

            for (int i = 0; i < events.Count; i++)
            {
                SweepEvent sweepEvent = events[i];
                if (sweepEvent.Kind == 0)
                {
                    active[sweepEvent.A] = true;
                    treeRootBySet[sweepEvent.A] = sweepEvent.A;
                    continue;
                }

                int a = sweepEvent.A;
                int b = sweepEvent.B;
                if (!active[a] || !active[b])
                    continue;

                int rootA = sets.Find(a);
                int rootB = sets.Find(b);
                if (rootA == rootB)
                    continue;

                int nodeId = cells.Count + mergeNodes.Count;
                mergeNodes.Add(new MergeTreeNode(
                    nodeId, treeRootBySet[rootA], treeRootBySet[rootB], sweepEvent.Height));
                int newRoot = sets.Union(rootA, rootB);
                treeRootBySet[newRoot] = nodeId;
            }

            return mergeNodes;
        }

        private void PublishEmpty()
        {
            _cells.Clear();
            _regions.Clear();
            _openings.Clear();
            _mergeTree.Clear();
            _cellRegionByPosition.Clear();
        }
    }
}