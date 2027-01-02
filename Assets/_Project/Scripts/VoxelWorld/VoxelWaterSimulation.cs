using System.Collections.Generic;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Sparse, bounded Minecraft-style water updates. Only active water cells and
    /// their immediate neighborhoods are visited; unloaded chunks are closed.
    /// </summary>
    public sealed class VoxelWaterSimulation
    {
        private const int MaximumUpdatesPerTick = 4096;
        private const int DropSearchRadius = 4;
        private const int DropSearchCapacity = 81;

        private static readonly Vector3Int[] HorizontalDirections =
        {
            Vector3Int.left, Vector3Int.right,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };

        private static readonly Vector3Int[] WakeDirections =
        {
            Vector3Int.down, Vector3Int.up,
            Vector3Int.left, Vector3Int.right,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };

        private readonly Queue<Vector3Int> _active = new Queue<Vector3Int>(1024);
        private readonly HashSet<Vector3Int> _queued = new HashSet<Vector3Int>();
        private readonly Vector3Int[] _searchPositions = new Vector3Int[DropSearchCapacity];
        private readonly int[] _searchDepths = new int[DropSearchCapacity];
        private readonly int[] _searchFirstDirections = new int[DropSearchCapacity];
        private readonly HashSet<Vector3Int> _searchVisited = new HashSet<Vector3Int>();

        private const float WaterDuplicationBaseSeconds = 600f;
        private const int WaterDuplicationTileCap = 10;

        private sealed class WaterDuplicationTimer
        {
            public float Elapsed;
            public int ConnectedWaterTiles;
            public readonly HashSet<Vector3Int> WaterCells = new HashSet<Vector3Int>();
            public readonly HashSet<Vector3Int> Targets = new HashSet<Vector3Int>();
        }

        // Only bodies that have reached a supported water edge are tracked.
        // The map grows with the connected body through local water updates;
        // it does not scan the world every frame.
        private readonly Dictionary<Vector3Int, WaterDuplicationTimer> _waterBodyByCell =
            new Dictionary<Vector3Int, WaterDuplicationTimer>();
        private readonly HashSet<WaterDuplicationTimer> _waterDuplicationTimers =
            new HashSet<WaterDuplicationTimer>();
        private readonly Queue<Vector3Int> _duplicationSearchQueue =
            new Queue<Vector3Int>();
        private readonly HashSet<Vector3Int> _duplicationSearchVisited =
            new HashSet<Vector3Int>();
        private readonly List<WaterDuplicationTimer> _duplicationTimerScratch =
            new List<WaterDuplicationTimer>();
        private readonly List<Vector3Int> _duplicationTargetScratch =
            new List<Vector3Int>();
        private float _lastProcessTime = -1f;

        private VoxelWorldManager _world;

        public int QueuedCellCount => _active.Count;

        public void Initialize(VoxelWorldManager world)
        {
            _world = world;
        }

        public void OnChunkLoaded(ChunkData chunk)
        {
            if (_world == null || chunk == null)
                return;

            Vector3Int origin = chunk.WorldOrigin;
            if (chunk.HasWater)
            {
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    if (chunk.GetWaterState(x, y, z) != VoxelWaterState.Empty)
                        Enqueue(origin + new Vector3Int(x, y, z));
                }
            }

            // Wake water on the other side of newly loaded chunk borders.
            for (int i = 0; i < VoxelConstants.ChunkSize; i++)
            for (int j = 0; j < VoxelConstants.ChunkSize; j++)
            {
                WakeIfWet(origin + new Vector3Int(0, i, j) + Vector3Int.left);
                WakeIfWet(origin + new Vector3Int(VoxelConstants.ChunkSize - 1, i, j) + Vector3Int.right);
                WakeIfWet(origin + new Vector3Int(i, 0, j) + Vector3Int.down);
                WakeIfWet(origin + new Vector3Int(i, VoxelConstants.ChunkSize - 1, j) + Vector3Int.up);
                WakeIfWet(origin + new Vector3Int(i, j, 0) + new Vector3Int(0, 0, -1));
                WakeIfWet(origin + new Vector3Int(i, j, VoxelConstants.ChunkSize - 1) + new Vector3Int(0, 0, 1));
            }
        }

        public void EnqueueNeighborhood(Vector3Int position)
        {
            if (_world == null)
                return;

            Enqueue(position);
            for (int i = 0; i < WakeDirections.Length; i++)
                Enqueue(position + WakeDirections[i]);
        }

        public int Process(int updateBudget)
        {
            if (_world == null || updateBudget <= 0)
                return 0;

            float now = Time.unscaledTime;
            float deltaTime = _lastProcessTime < 0f
                ? 0f
                : Mathf.Clamp(now - _lastProcessTime, 0f, 1f);
            _lastProcessTime = now;

            int budget = Mathf.Clamp(updateBudget, 1, MaximumUpdatesPerTick);
            int processed = 0;
            while (processed < budget && _active.Count > 0)
            {
                Vector3Int position = _active.Dequeue();
                _queued.Remove(position);
                // Count every dequeue, including stale unloaded positions, so
                // queue cleanup can never exceed the per-tick CPU budget.
                processed++;
                if (!_world.IsChunkLoadedAt(position))
                    continue;

                ProcessCell(position);
            }

            ProcessWaterDuplication(deltaTime);
            return processed;
        }

        private void ProcessCell(Vector3Int position)
        {
            byte state = _world.GetWaterState(position);
            if (state == VoxelWaterState.Empty)
            {
                TryCreateSource(position);
                return;
            }

            if (_world.GetSolidVoxelType(position) != VoxelType.Air)
            {
                ChangeState(position, VoxelWaterState.Empty);
                return;
            }

            Vector3Int below = position + Vector3Int.down;
            byte aboveState = state == VoxelWaterState.Source
                ? VoxelWaterState.Empty
                : _world.GetWaterState(position + Vector3Int.up);

            if (aboveState != VoxelWaterState.Empty && state != VoxelWaterState.Source)
            {
                byte falling = VoxelWaterState.MakeFalling(
                    VoxelWaterState.GetFlowLevel(aboveState));
                if (state != falling)
                    ChangeState(position, falling);
                state = falling;
            }

            int flowLevel = VoxelWaterState.GetFlowLevel(state);
            bool belowOpen = CanFlowDown(below);

            // A fed falling column continues through already-falling cells.
            // The lowest cell spreads horizontally when it reaches solid ground.
            if (belowOpen)
            {
                byte fallingState = VoxelWaterState.MakeFalling(flowLevel);
                byte belowState = _world.GetWaterState(below);
                if (belowState == VoxelWaterState.Empty ||
                    (VoxelWaterState.IsFalling(belowState) &&
                     VoxelWaterState.GetFlowLevel(belowState) > flowLevel))
                    ChangeState(below, fallingState);

                if (state == VoxelWaterState.Source)
                    SpreadFrom(position, 0);
                return;
            }

            if (state == VoxelWaterState.Source)
            {
                SpreadFrom(position, 0);
                return;
            }

            int bestNeighborLevel = FindBestHorizontalSupport(position);
            if (aboveState != VoxelWaterState.Empty)
                bestNeighborLevel = Mathf.Min(
                    bestNeighborLevel, VoxelWaterState.GetFlowLevel(aboveState));
            if (bestNeighborLevel >= VoxelWaterState.MaximumHorizontalLevel)
            {
                ChangeState(position, VoxelWaterState.Empty);
                return;
            }

            int desiredLevel = bestNeighborLevel + 1;
            if (desiredLevel < 1 || desiredLevel > VoxelWaterState.MaximumHorizontalLevel)
            {
                ChangeState(position, VoxelWaterState.Empty);
                return;
            }

            byte desiredState = VoxelWaterState.MakeHorizontal(desiredLevel);
            if (state != desiredState)
                ChangeState(position, desiredState);

            // Flowing water can only continue spreading from a cell with solid
            // ground directly below it. Water beneath this cell is not support.
            if (!HasSolidSupportBelow(position))
                return;

            SpreadFrom(position, desiredLevel);
        }

        private void SpreadFrom(Vector3Int position, int flowLevel)
        {
            if (flowLevel >= VoxelWaterState.MaximumHorizontalLevel)
                return;

            int directionMask = FindNearestDropDirections(position);
            int nextLevel = flowLevel + 1;
            byte horizontalState = VoxelWaterState.MakeHorizontal(nextLevel);

            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                if ((directionMask & (1 << i)) == 0)
                    continue;

                Vector3Int destination = position + HorizontalDirections[i];
                if (!_world.IsChunkLoadedAt(destination) ||
                    _world.GetSolidVoxelType(destination) != VoxelType.Air)
                    continue;

                byte existing = _world.GetWaterState(destination);
                if (existing == VoxelWaterState.Source)
                    continue;

                bool destinationHasDrop = IsEmptyAir(destination + Vector3Int.down);
                byte desired = destinationHasDrop
                    ? VoxelWaterState.MakeFalling(nextLevel)
                    : horizontalState;

                if (existing == VoxelWaterState.Empty ||
                    VoxelWaterState.GetFlowLevel(existing) > nextLevel)
                    ChangeState(destination, desired);
            }
        }

        private int FindBestHorizontalSupport(Vector3Int position)
        {
            int best = int.MaxValue;
            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int neighborPosition = position + HorizontalDirections[i];
                byte neighbor = _world.GetWaterState(neighborPosition);
                if (neighbor == VoxelWaterState.Empty)
                    continue;

                // Unsupported flowing cells cannot act as a horizontal feed.
                if (neighbor != VoxelWaterState.Source &&
                    !HasSolidSupportBelow(neighborPosition))
                    continue;

                int level = VoxelWaterState.GetFlowLevel(neighbor);
                if (level < best)
                    best = level;
            }
            return best;
        }

        private bool HasSolidSupportBelow(Vector3Int position)
        {
            Vector3Int below = position + Vector3Int.down;
            // Unloaded chunks remain closed to flow, matching the solver's
            // existing chunk-boundary behavior.
            if (!_world.IsChunkLoadedAt(below))
                return true;

            return VoxelConstants.IsSolid(_world.GetSolidVoxelType(below));
        }

        /// <summary>
        /// Finds the shortest horizontal route (up to four cells) to a drop.
        /// Equal-length routes are all used; if no drop is nearby, water spreads
        /// in every horizontal direction, as in Minecraft's liquid update.
        /// </summary>
        private int FindNearestDropDirections(Vector3Int origin)
        {
            _searchVisited.Clear();
            int read = 0;
            int write = 0;
            int bestDepth = int.MaxValue;
            int resultMask = 0;

            _searchPositions[write] = origin;
            _searchDepths[write] = 0;
            _searchFirstDirections[write] = -1;
            write++;
            _searchVisited.Add(origin);

            while (read < write)
            {
                Vector3Int current = _searchPositions[read];
                int depth = _searchDepths[read];
                int firstDirection = _searchFirstDirections[read];
                read++;

                if (depth > 0 && IsEmptyAir(current + Vector3Int.down))
                {
                    if (depth < bestDepth)
                    {
                        bestDepth = depth;
                        resultMask = 0;
                    }
                    if (depth == bestDepth && firstDirection >= 0)
                        resultMask |= 1 << firstDirection;
                    continue;
                }

                if (depth >= DropSearchRadius || depth >= bestDepth)
                    continue;

                for (int direction = 0; direction < HorizontalDirections.Length; direction++)
                {
                    Vector3Int next = current + HorizontalDirections[direction];
                    if (_searchVisited.Contains(next) ||
                        !_world.IsChunkLoadedAt(next) ||
                        _world.GetSolidVoxelType(next) != VoxelType.Air)
                        continue;

                    _searchVisited.Add(next);
                    if (write >= DropSearchCapacity)
                        break;

                    _searchPositions[write] = next;
                    _searchDepths[write] = depth + 1;
                    _searchFirstDirections[write] =
                        firstDirection < 0 ? direction : firstDirection;
                    write++;
                }
            }

            return bestDepth == int.MaxValue ? 0xF : resultMask;
        }

        private void TryCreateSource(Vector3Int position)
        {
            if (!CanDuplicateInto(position))
                return;

            WaterDuplicationTimer timer = GetOrCreateWaterBodyTimer(position);
            if (timer != null)
                timer.Targets.Add(position);
        }

        private bool CanDuplicateInto(Vector3Int position)
        {
            if (!_world.IsChunkLoadedAt(position) ||
                _world.GetSolidVoxelType(position) != VoxelType.Air ||
                _world.GetWaterState(position) != VoxelWaterState.Empty)
                return false;

            Vector3Int below = position + Vector3Int.down;
            if (!_world.IsChunkLoadedAt(below) ||
                !VoxelConstants.IsSolid(_world.GetSolidVoxelType(below)))
                return false;

            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int neighbor = position + HorizontalDirections[i];
                if (_world.IsChunkLoadedAt(neighbor) &&
                    _world.GetWaterState(neighbor) != VoxelWaterState.Empty)
                    return true;
            }

            return false;
        }

        private WaterDuplicationTimer GetOrCreateWaterBodyTimer(Vector3Int target)
        {
            WaterDuplicationTimer timer = null;
            bool hasUnmappedAdjacentWater = false;

            // Reuse or merge timers already attached to the target's adjacent
            // water. If any adjacent tile is untracked, scan from that tile too
            // so a pre-existing branch is not split onto a second timer.
            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int neighbor = target + HorizontalDirections[i];
                if (!_world.IsChunkLoadedAt(neighbor) ||
                    _world.GetWaterState(neighbor) == VoxelWaterState.Empty)
                    continue;

                if (_waterBodyByCell.TryGetValue(neighbor, out WaterDuplicationTimer adjacent))
                    timer = timer == null ? adjacent : MergeWaterDuplicationTimers(timer, adjacent);
                else
                    hasUnmappedAdjacentWater = true;
            }

            // First candidate for a body, or an edge that reveals an untracked
            // branch: discover and label its connected water cells. Normal growth
            // is attached incrementally through AttachWaterCell.
            if (timer == null || hasUnmappedAdjacentWater)
            {
                _duplicationSearchQueue.Clear();
                _duplicationSearchVisited.Clear();

                for (int i = 0; i < HorizontalDirections.Length; i++)
                {
                    Vector3Int neighbor = target + HorizontalDirections[i];
                    if (_world.IsChunkLoadedAt(neighbor) &&
                        _world.GetWaterState(neighbor) != VoxelWaterState.Empty)
                        _duplicationSearchQueue.Enqueue(neighbor);
                }

                while (_duplicationSearchQueue.Count > 0)
                {
                    Vector3Int current = _duplicationSearchQueue.Dequeue();
                    if (!_world.IsChunkLoadedAt(current) ||
                        _world.GetWaterState(current) == VoxelWaterState.Empty ||
                        !_duplicationSearchVisited.Add(current))
                        continue;

                    if (_waterBodyByCell.TryGetValue(current, out WaterDuplicationTimer existing))
                        timer = timer == null
                            ? existing
                            : MergeWaterDuplicationTimers(timer, existing);

                    for (int i = 0; i < WakeDirections.Length; i++)
                    {
                        Vector3Int next = current + WakeDirections[i];
                        if (_world.IsChunkLoadedAt(next) &&
                            _world.GetWaterState(next) != VoxelWaterState.Empty &&
                            !_duplicationSearchVisited.Contains(next))
                            _duplicationSearchQueue.Enqueue(next);
                    }
                }

                if (timer == null)
                {
                    timer = new WaterDuplicationTimer();
                    _waterDuplicationTimers.Add(timer);
                }

                foreach (Vector3Int cell in _duplicationSearchVisited)
                    MapWaterCell(timer, cell);
            }

            timer.ConnectedWaterTiles = Mathf.Clamp(
                timer.WaterCells.Count, 1, WaterDuplicationTileCap);
            return timer;
        }

        private WaterDuplicationTimer MergeWaterDuplicationTimers(
            WaterDuplicationTimer first, WaterDuplicationTimer second)
        {
            if (first == second)
                return first;

            first.Elapsed = Mathf.Max(first.Elapsed, second.Elapsed);
            foreach (Vector3Int cell in second.WaterCells)
            {
                first.WaterCells.Add(cell);
                _waterBodyByCell[cell] = first;
            }

            foreach (Vector3Int target in second.Targets)
                first.Targets.Add(target);

            _waterDuplicationTimers.Remove(second);
            first.ConnectedWaterTiles = Mathf.Clamp(
                first.WaterCells.Count, 1, WaterDuplicationTileCap);
            return first;
        }

        private void MapWaterCell(WaterDuplicationTimer timer, Vector3Int position)
        {
            if (_waterBodyByCell.TryGetValue(position, out WaterDuplicationTimer existing))
            {
                if (existing != timer)
                    timer = MergeWaterDuplicationTimers(timer, existing);
                return;
            }

            _waterBodyByCell.Add(position, timer);
            timer.WaterCells.Add(position);
            timer.ConnectedWaterTiles = Mathf.Clamp(
                timer.WaterCells.Count, 1, WaterDuplicationTileCap);
        }

        private void AttachWaterCell(Vector3Int position)
        {
            if (_waterBodyByCell.ContainsKey(position))
                return;

            WaterDuplicationTimer timer = null;
            for (int i = 0; i < WakeDirections.Length; i++)
            {
                Vector3Int neighbor = position + WakeDirections[i];
                if (!_world.IsChunkLoadedAt(neighbor) ||
                    !_waterBodyByCell.TryGetValue(neighbor, out WaterDuplicationTimer adjacent))
                    continue;

                timer = timer == null ? adjacent : MergeWaterDuplicationTimers(timer, adjacent);
            }

            if (timer != null)
                MapWaterCell(timer, position);
        }

        private void RemoveWaterCell(Vector3Int position)
        {
            if (!_waterBodyByCell.TryGetValue(position, out WaterDuplicationTimer timer))
                return;

            _waterBodyByCell.Remove(position);
            timer.WaterCells.Remove(position);
            timer.ConnectedWaterTiles = timer.WaterCells.Count == 0
                ? 0
                : Mathf.Clamp(timer.WaterCells.Count, 1, WaterDuplicationTileCap);

            if (timer.WaterCells.Count == 0)
                _waterDuplicationTimers.Remove(timer);
        }

        private void ProcessWaterDuplication(float deltaTime)
        {
            if (_waterDuplicationTimers.Count == 0)
                return;

            _duplicationTimerScratch.Clear();
            _duplicationTimerScratch.AddRange(_waterDuplicationTimers);

            for (int i = 0; i < _duplicationTimerScratch.Count; i++)
            {
                WaterDuplicationTimer timer = _duplicationTimerScratch[i];
                if (!_waterDuplicationTimers.Contains(timer) ||
                    timer.WaterCells.Count == 0)
                    continue;

                timer.ConnectedWaterTiles = Mathf.Clamp(
                    timer.WaterCells.Count, 1, WaterDuplicationTileCap);
                float interval = WaterDuplicationBaseSeconds /
                    timer.ConnectedWaterTiles;
                timer.Elapsed = Mathf.Min(interval, timer.Elapsed + deltaTime);
                if (timer.Elapsed < interval || timer.Targets.Count == 0)
                    continue;

                Vector3Int selectedTarget = default;
                bool foundTarget = false;
                _duplicationTargetScratch.Clear();

                foreach (Vector3Int candidate in timer.Targets)
                {
                    if (!CanDuplicateInto(candidate))
                    {
                        _duplicationTargetScratch.Add(candidate);
                        continue;
                    }

                    if (!foundTarget || ComparePositions(candidate, selectedTarget) < 0)
                    {
                        selectedTarget = candidate;
                        foundTarget = true;
                    }
                }

                for (int t = 0; t < _duplicationTargetScratch.Count; t++)
                    timer.Targets.Remove(_duplicationTargetScratch[t]);

                if (!foundTarget)
                    continue;

                timer.Targets.Remove(selectedTarget);
                if (ChangeState(selectedTarget, VoxelWaterState.Source))
                {
                    // The newly created source is attached to this same body by
                    // ChangeState/AttachWaterCell, so its tile count rises once.
                    timer.Elapsed = 0f;

                    // Re-check any other edge targets on later updates, not all
                    // at once. Each connected body produces at most one tile per interval.
                    foreach (Vector3Int candidate in timer.Targets)
                        Enqueue(candidate);
                }
            }
        }

        private static int ComparePositions(Vector3Int a, Vector3Int b)
        {
            int y = a.y.CompareTo(b.y);
            if (y != 0) return y;
            int z = a.z.CompareTo(b.z);
            return z != 0 ? z : a.x.CompareTo(b.x);
        }

        private bool IsEmptyAir(Vector3Int position)
        {
            return _world.IsChunkLoadedAt(position) &&
                   _world.GetSolidVoxelType(position) == VoxelType.Air &&
                   _world.GetWaterState(position) == VoxelWaterState.Empty;
        }

        private bool CanFlowDown(Vector3Int position)
        {
            if (!_world.IsChunkLoadedAt(position) ||
                _world.GetSolidVoxelType(position) != VoxelType.Air)
                return false;

            byte state = _world.GetWaterState(position);
            return state == VoxelWaterState.Empty || VoxelWaterState.IsFalling(state);
        }

        private bool ChangeState(Vector3Int position, byte state)
        {
            byte previous = _world.GetWaterState(position);
            if (!_world.TrySetWaterState(position, state))
                return false;

            if (previous == VoxelWaterState.Empty && state != VoxelWaterState.Empty)
                AttachWaterCell(position);
            else if (previous != VoxelWaterState.Empty && state == VoxelWaterState.Empty)
                RemoveWaterCell(position);

            EnqueueNeighborhood(position);
            return true;
        }

        private void WakeIfWet(Vector3Int position)
        {
            if (_world.IsChunkLoadedAt(position) &&
                _world.GetWaterState(position) != VoxelWaterState.Empty)
                Enqueue(position);
        }

        private void Enqueue(Vector3Int position)
        {
            if (!_world.IsChunkLoadedAt(position))
                return;

            if (_world.GetWaterState(position) == VoxelWaterState.Empty)
                RemoveWaterCell(position);
            else
                AttachWaterCell(position);

            if (_queued.Add(position))
                _active.Enqueue(position);
        }
    }

}