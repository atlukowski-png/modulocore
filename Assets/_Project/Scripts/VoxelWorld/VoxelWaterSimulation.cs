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

            return processed;
        }

        private void ProcessCell(Vector3Int position)
        {
            byte state = _world.GetWaterState(position);
            if (state == VoxelWaterState.Empty)
                return;

            if (_world.GetSolidVoxelType(position) != VoxelType.Air)
            {
                ChangeState(position, VoxelWaterState.Empty);
                return;
            }

            Vector3Int below = position + Vector3Int.down;
            byte aboveState = state == VoxelWaterState.Source
                ? VoxelWaterState.Empty
                : _world.GetWaterState(position + Vector3Int.up);
            bool belowOpen = CanFlowDown(below);

            // Water supplied from above becomes falling while there is room
            // below. Once that column meets a block, it becomes a full-height
            // flowing block rather than decaying into a shallow horizontal level.
            if (aboveState != VoxelWaterState.Empty && state != VoxelWaterState.Source)
            {
                byte fedState = belowOpen
                    ? VoxelWaterState.MakeFalling(VoxelWaterState.GetFlowLevel(aboveState))
                    : VoxelWaterState.FullFlowing;
                if (state != fedState)
                    ChangeState(position, fedState);
                state = fedState;
            }
            else if (VoxelWaterState.IsFalling(state) && !belowOpen)
            {
                ChangeState(position, VoxelWaterState.FullFlowing);
                state = VoxelWaterState.FullFlowing;
            }

            int flowLevel = VoxelWaterState.GetFlowLevel(state);

            // A full-height flowing cell resumes falling if its support is
            // removed; the landing cell below remains full-height as well.
            if (belowOpen)
            {
                if (VoxelWaterState.IsFullFlowing(state))
                {
                    byte falling = VoxelWaterState.MakeFalling(flowLevel);
                    ChangeState(position, falling);
                    state = falling;
                }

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

            // A falling cell has landed. Preserve a full block of water while
            // giving it the strongest horizontal flow level (zero).
            if (VoxelWaterState.IsFalling(state))
            {
                ChangeState(position, VoxelWaterState.FullFlowing);
                state = VoxelWaterState.FullFlowing;
            }

            if (VoxelWaterState.IsFullFlowing(state))
            {
                // Preserve the rule that unsupported flowing water cannot
                // spread horizontally without a solid block directly below.
                if (HasSolidSupportBelow(position))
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
                if (existing == VoxelWaterState.Source ||
                    VoxelWaterState.IsFullFlowing(existing))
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

        private void ChangeState(Vector3Int position, byte state)
        {
            if (_world.TrySetWaterState(position, state))
                EnqueueNeighborhood(position);
        }

        private void WakeIfWet(Vector3Int position)
        {
            if (_world.IsChunkLoadedAt(position) &&
                _world.GetWaterState(position) != VoxelWaterState.Empty)
                Enqueue(position);
        }

        private void Enqueue(Vector3Int position)
        {
            if (_world.IsChunkLoadedAt(position) && _queued.Add(position))
                _active.Enqueue(position);
        }
    }

}