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
        private const int MaximumDuplicationEventsPerTick = 4;

        private sealed class WaterDuplicationTimer
        {
            public double NextDueTime;
            public double ScheduledInterval;
            public int ScheduleVersion;
            public bool IsScheduled;
            public readonly HashSet<Vector3Int> WaterCells = new HashSet<Vector3Int>();
            public readonly HashSet<Vector3Int> Targets = new HashSet<Vector3Int>();
        }

        private sealed class WaterDuplicationScheduleEntry
        {
            public WaterDuplicationTimer Timer;
            public double DueTime;
            public int Version;
        }

        // Wet cells are assigned to connected bodies as chunks load or water
        // changes. Only bodies with eligible targets have active timers.
        private readonly Dictionary<Vector3Int, WaterDuplicationTimer> _waterBodyByCell =
            new Dictionary<Vector3Int, WaterDuplicationTimer>();
        // A binary min-heap means idle pools are never inspected every water tick.
        // Stale entries are invalidated by timer version and discarded lazily.
        private readonly List<WaterDuplicationScheduleEntry> _duplicationScheduleHeap =
            new List<WaterDuplicationScheduleEntry>();
        private readonly List<WaterDuplicationScheduleEntry> _duplicationHeapScratch =
            new List<WaterDuplicationScheduleEntry>();
        private readonly HashSet<WaterDuplicationTimer> _waterDuplicationTimers =
            new HashSet<WaterDuplicationTimer>();
        private readonly List<Vector3Int> _duplicationTargetScratch =
            new List<Vector3Int>();
        private readonly System.Random _duplicationRandom = new System.Random();
        private float _lastProcessTime = -1f;
        private double _waterSimulationTime;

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
            if (timer == null)
                return;

            timer.Targets.Add(position);
            ScheduleWaterDuplication(timer, true);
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

            // Wet cells are indexed as they enter loaded chunks or are created
            // by simulation. A pool lookup checks only the four adjacent cells.
            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int neighbor = target + HorizontalDirections[i];
                if (!_world.IsChunkLoadedAt(neighbor) ||
                    _world.GetWaterState(neighbor) == VoxelWaterState.Empty ||
                    !_waterBodyByCell.TryGetValue(neighbor, out WaterDuplicationTimer adjacent))
                    continue;

                timer = timer == null
                    ? adjacent
                    : MergeWaterDuplicationTimers(timer, adjacent);
            }

            return timer;
        }

        private WaterDuplicationTimer MergeWaterDuplicationTimers(
            WaterDuplicationTimer first, WaterDuplicationTimer second)
        {
            if (first == second)
                return first;

            bool hadSchedule = first.IsScheduled || second.IsScheduled;
            double remainingFraction = 1d;
            if (first.IsScheduled)
                remainingFraction = GetRemainingIntervalFraction(first);
            if (second.IsScheduled)
                remainingFraction = hadSchedule
                    ? System.Math.Min(remainingFraction, GetRemainingIntervalFraction(second))
                    : GetRemainingIntervalFraction(second);

            InvalidateWaterDuplicationSchedule(first);
            InvalidateWaterDuplicationSchedule(second);

            // Small-to-large merging amortizes cell-map rewrites.
            if (first.WaterCells.Count < second.WaterCells.Count)
            {
                WaterDuplicationTimer swap = first;
                first = second;
                second = swap;
            }

            foreach (Vector3Int cell in second.WaterCells)
            {
                first.WaterCells.Add(cell);
                _waterBodyByCell[cell] = first;
            }

            foreach (Vector3Int target in second.Targets)
                first.Targets.Add(target);

            second.Targets.Clear();
            second.WaterCells.Clear();

            if (first.Targets.Count > 0)
            {
                if (hadSchedule)
                {
                    float interval = GetWaterDuplicationInterval(first);
                    ScheduleWaterDuplicationAt(
                        first,
                        _waterSimulationTime + remainingFraction * interval,
                        interval);
                }
                else
                {
                    ScheduleWaterDuplication(first, true);
                }
            }

            return first;
        }

        private void MapWaterCell(WaterDuplicationTimer timer, Vector3Int position)
        {
            if (_waterBodyByCell.TryGetValue(position, out WaterDuplicationTimer existing))
            {
                if (existing != timer)
                    MergeWaterDuplicationTimers(timer, existing);
                return;
            }

            _waterBodyByCell.Add(position, timer);
            timer.WaterCells.Add(position);
            RefreshWaterDuplicationRate(timer);
        }

        private void AttachWaterCell(Vector3Int position)
        {
            if (_waterBodyByCell.ContainsKey(position) ||
                _world.GetWaterState(position) == VoxelWaterState.Empty)
                return;

            WaterDuplicationTimer timer = null;
            for (int i = 0; i < WakeDirections.Length; i++)
            {
                Vector3Int neighbor = position + WakeDirections[i];
                if (!_world.IsChunkLoadedAt(neighbor) ||
                    _world.GetWaterState(neighbor) == VoxelWaterState.Empty ||
                    !_waterBodyByCell.TryGetValue(neighbor, out WaterDuplicationTimer adjacent))
                    continue;

                timer = timer == null
                    ? adjacent
                    : MergeWaterDuplicationTimers(timer, adjacent);
            }

            if (timer == null)
                timer = new WaterDuplicationTimer();

            MapWaterCell(timer, position);
        }

        private void RemoveWaterCell(Vector3Int position)
        {
            if (!_waterBodyByCell.TryGetValue(position, out WaterDuplicationTimer timer))
                return;

            _waterBodyByCell.Remove(position);
            timer.WaterCells.Remove(position);

            if (timer.WaterCells.Count == 0 || timer.Targets.Count == 0)
                InvalidateWaterDuplicationSchedule(timer);
            else
                RefreshWaterDuplicationRate(timer);
        }

        private void ProcessWaterDuplication(float deltaTime)
        {
            _waterSimulationTime += deltaTime;
            int processedEvents = 0;

            // Process only events that are due. A hard cap spreads large batches
            // across subsequent water ticks instead of causing a frame spike.
            while (processedEvents < MaximumDuplicationEventsPerTick &&
                   _duplicationScheduleHeap.Count > 0)
            {
                WaterDuplicationScheduleEntry next = _duplicationScheduleHeap[0];
                if (next.DueTime > _waterSimulationTime)
                    break;

                WaterDuplicationScheduleEntry entry = PopDuplicationSchedule();
                WaterDuplicationTimer timer = entry.Timer;
                if (!IsCurrentDuplicationSchedule(entry))
                    continue;

                timer.IsScheduled = false;
                _waterDuplicationTimers.Remove(timer);
                processedEvents++;

                if (timer.WaterCells.Count == 0 || timer.Targets.Count == 0)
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
                bool duplicated = ChangeState(selectedTarget, VoxelWaterState.Source);
                if (duplicated &&
                    _waterBodyByCell.TryGetValue(
                        selectedTarget, out WaterDuplicationTimer updatedTimer))
                {
                    // One duplication has occurred. Start a fresh full interval
                    // using the resulting body's current connected-cell count.
                    InvalidateWaterDuplicationSchedule(updatedTimer);
                    if (updatedTimer.Targets.Count > 0)
                        ScheduleWaterDuplication(updatedTimer, false);
                }
                else if (timer.Targets.Count > 0)
                {
                    ScheduleWaterDuplication(timer, false);
                }
            }

            CompactDuplicationScheduleIfNeeded();
        }

        private float GetWaterDuplicationInterval(WaterDuplicationTimer timer)
        {
            int rateTiles = Mathf.Clamp(timer.WaterCells.Count, 1, WaterDuplicationTileCap);
            return WaterDuplicationBaseSeconds / rateTiles;
        }

        private double GetRemainingIntervalFraction(WaterDuplicationTimer timer)
        {
            if (!timer.IsScheduled || timer.ScheduledInterval <= 0d)
                return 1d;

            double remaining = (timer.NextDueTime - _waterSimulationTime) /
                               timer.ScheduledInterval;
            return System.Math.Max(0d, System.Math.Min(1d, remaining));
        }

        private void ScheduleWaterDuplication(WaterDuplicationTimer timer, bool randomizeInitial)
        {
            if (timer == null || timer.Targets.Count == 0)
                return;

            if (timer.IsScheduled)
                return;

            float interval = GetWaterDuplicationInterval(timer);
            double delay = randomizeInitial
                ? _duplicationRandom.NextDouble() * interval
                : interval;
            ScheduleWaterDuplicationAt(timer, _waterSimulationTime + delay, interval);
        }

        private void ScheduleWaterDuplicationAt(
            WaterDuplicationTimer timer, double dueTime, double interval)
        {
            if (timer == null || timer.Targets.Count == 0)
                return;

            if (!timer.IsScheduled)
                _waterDuplicationTimers.Add(timer);

            timer.ScheduleVersion++;
            timer.IsScheduled = true;
            timer.NextDueTime = dueTime;
            timer.ScheduledInterval = interval;

            PushDuplicationSchedule(new WaterDuplicationScheduleEntry
            {
                Timer = timer,
                DueTime = dueTime,
                Version = timer.ScheduleVersion
            });
        }

        private void InvalidateWaterDuplicationSchedule(WaterDuplicationTimer timer)
        {
            if (timer == null)
                return;

            timer.ScheduleVersion++;
            if (timer.IsScheduled)
                _waterDuplicationTimers.Remove(timer);
            timer.IsScheduled = false;
        }

        private void RefreshWaterDuplicationRate(WaterDuplicationTimer timer)
        {
            if (timer == null || !timer.IsScheduled)
                return;

            if (timer.Targets.Count == 0 || timer.WaterCells.Count == 0)
            {
                InvalidateWaterDuplicationSchedule(timer);
                return;
            }

            double remainingFraction = GetRemainingIntervalFraction(timer);
            float newInterval = GetWaterDuplicationInterval(timer);
            ScheduleWaterDuplicationAt(
                timer,
                _waterSimulationTime + remainingFraction * newInterval,
                newInterval);
        }

        private bool IsCurrentDuplicationSchedule(WaterDuplicationScheduleEntry entry)
        {
            return entry != null &&
                   entry.Timer != null &&
                   entry.Timer.IsScheduled &&
                   entry.Version == entry.Timer.ScheduleVersion;
        }

        private void PushDuplicationSchedule(WaterDuplicationScheduleEntry entry)
        {
            _duplicationScheduleHeap.Add(entry);
            int index = _duplicationScheduleHeap.Count - 1;
            while (index > 0)
            {
                int parent = (index - 1) >> 1;
                if (_duplicationScheduleHeap[parent].DueTime <= entry.DueTime)
                    break;

                _duplicationScheduleHeap[index] = _duplicationScheduleHeap[parent];
                index = parent;
            }

            _duplicationScheduleHeap[index] = entry;
        }

        private WaterDuplicationScheduleEntry PopDuplicationSchedule()
        {
            int lastIndex = _duplicationScheduleHeap.Count - 1;
            WaterDuplicationScheduleEntry root = _duplicationScheduleHeap[0];
            WaterDuplicationScheduleEntry last = _duplicationScheduleHeap[lastIndex];
            _duplicationScheduleHeap.RemoveAt(lastIndex);

            if (_duplicationScheduleHeap.Count == 0)
                return root;

            int index = 0;
            int count = _duplicationScheduleHeap.Count;
            while (true)
            {
                int left = index * 2 + 1;
                if (left >= count)
                    break;

                int right = left + 1;
                int child = right < count &&
                            _duplicationScheduleHeap[right].DueTime <
                            _duplicationScheduleHeap[left].DueTime
                    ? right
                    : left;

                if (_duplicationScheduleHeap[child].DueTime >= last.DueTime)
                    break;

                _duplicationScheduleHeap[index] = _duplicationScheduleHeap[child];
                index = child;
            }

            _duplicationScheduleHeap[index] = last;
            return root;
        }

        private void CompactDuplicationScheduleIfNeeded()
        {
            if (_duplicationScheduleHeap.Count <= _waterDuplicationTimers.Count * 2 + 64)
                return;

            _duplicationHeapScratch.Clear();
            for (int i = 0; i < _duplicationScheduleHeap.Count; i++)
            {
                WaterDuplicationScheduleEntry entry = _duplicationScheduleHeap[i];
                if (IsCurrentDuplicationSchedule(entry))
                    _duplicationHeapScratch.Add(entry);
            }

            _duplicationScheduleHeap.Clear();
            for (int i = 0; i < _duplicationHeapScratch.Count; i++)
                PushDuplicationSchedule(_duplicationHeapScratch[i]);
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