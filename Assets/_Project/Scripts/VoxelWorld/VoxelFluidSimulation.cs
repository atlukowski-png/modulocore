using System.Collections.Generic;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Sparse, gravity-first cellular liquid solver. It processes only wet cells,
    /// never scans the world each frame, and caps work by cells processed per tick.
    /// </summary>
    public sealed class VoxelFluidSimulation
    {
        private static readonly Vector3Int[] HorizontalDirections =
        {
            Vector3Int.right, new Vector3Int(0, 0, 1),
            Vector3Int.left, new Vector3Int(0, 0, -1)
        };

        private static readonly Vector3Int[] AllDirections =
        {
            Vector3Int.down, Vector3Int.right, new Vector3Int(0, 0, 1),
            Vector3Int.left, new Vector3Int(0, 0, -1), Vector3Int.up
        };

        private static readonly Vector3Int[] ChunkNeighborOffsets =
        {
            Vector3Int.left, Vector3Int.right, Vector3Int.down,
            Vector3Int.up, new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };

        private readonly VoxelWorldManager _world;
        private readonly Queue<Vector3Int> _activeCells = new Queue<Vector3Int>();
        private readonly HashSet<Vector3Int> _queuedCells = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _processedThisTick = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _deferredUntilNextTick = new HashSet<Vector3Int>();
        // Each voxel can participate in at most one transfer, as donor or receiver,
        // during a simulation tick. This makes every flow step a disjoint cell pair.
        private readonly HashSet<Vector3Int> _transferredThisTick = new HashSet<Vector3Int>();

        private const int MaxVerticalTransferPerTick = 128;
        private const float HorizontalFlowFraction = 0.25f;
        private const float HorizontalFlowDeadband = 0.02f;
        private const int MaxHorizontalTransferPerTick = 32;

        public int PendingCellCount => _activeCells.Count;
        public int LastProcessedCount { get; private set; }

        public VoxelFluidSimulation(VoxelWorldManager world)
        {
            _world = world;
        }

        public void OnChunkLoaded(ChunkData chunk)
        {
            if (chunk == null)
                return;

            if (chunk.HasWater)
            {
                Vector3Int origin = chunk.WorldOrigin;
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                {
                    if (chunk.GetWaterAmount(x, y, z) > 0)
                        Enqueue(origin + new Vector3Int(x, y, z));
                }
            }

            // Water already touching a loaded border can now see the newly loaded cells.
            for (int i = 0; i < ChunkNeighborOffsets.Length; i++)
            {
                Vector3Int direction = ChunkNeighborOffsets[i];
                Vector3Int neighborOrigin =
                    chunk.WorldOrigin + direction * VoxelConstants.ChunkSize;
                if (!_world.IsChunkLoadedAt(neighborOrigin))
                    continue;
                WakeBorder(chunk.WorldOrigin, direction, true);
                WakeBorder(neighborOrigin, direction, false);
            }
        }

        /// <summary>
        /// Queue entries contain only coordinates, not chunk references. Entries from
        /// an unloaded chunk are discarded safely when they reach the head of the queue.
        /// </summary>
        public void OnChunkUnloading(Vector3Int coordinate)
        {
            _processedThisTick.RemoveWhere(
                position => VoxelWorldManager.WorldToChunkCoordinate(position) == coordinate);
            _deferredUntilNextTick.RemoveWhere(
                position => VoxelWorldManager.WorldToChunkCoordinate(position) == coordinate);
            _transferredThisTick.RemoveWhere(
                position => VoxelWorldManager.WorldToChunkCoordinate(position) == coordinate);
        }

        public void EnqueueNeighborhood(Vector3Int position)
        {
            Enqueue(position);
            for (int i = 0; i < AllDirections.Length; i++)
                Enqueue(position + AllDirections[i]);
        }

        public int Process(int updateBudget)
        {
            LastProcessedCount = 0;
            if (updateBudget <= 0 || _activeCells.Count == 0)
                return 0;

            _processedThisTick.Clear();
            _deferredUntilNextTick.Clear();
            _transferredThisTick.Clear();

            // Sequential, bounded CA updates are intentionally retained. A cell
            // that has received water this tick waits until the next tick to move it.
            int visitedEntries = 0;
            while (_activeCells.Count > 0 && visitedEntries < updateBudget)
            {
                visitedEntries++;
                Vector3Int position = _activeCells.Dequeue();
                _queuedCells.Remove(position);

                if (!_world.IsChunkLoadedAt(position) ||
                    _world.GetWaterAmount(position) == 0)
                    continue;

                if (_transferredThisTick.Contains(position) ||
                    !_processedThisTick.Add(position))
                {
                    _deferredUntilNextTick.Add(position);
                    continue;
                }

                LastProcessedCount++;
                ProcessCell(position);
            }

            foreach (Vector3Int position in _deferredUntilNextTick)
            {
                if (_world.IsChunkLoadedAt(position) &&
                    _world.GetWaterAmount(position) > 0 &&
                    _queuedCells.Add(position))
                {
                    _activeCells.Enqueue(position);
                }
            }

            _deferredUntilNextTick.Clear();
            _processedThisTick.Clear();
            _transferredThisTick.Clear();
            return LastProcessedCount;
        }

        private void Enqueue(Vector3Int position)
        {
            if (!_world.IsChunkLoadedAt(position) ||
                _world.GetWaterAmount(position) == 0)
                return;

            if (_processedThisTick.Contains(position) ||
                _transferredThisTick.Contains(position))
            {
                _deferredUntilNextTick.Add(position);
                return;
            }

            if (_queuedCells.Add(position))
                _activeCells.Enqueue(position);
        }

        private void WakeBorder(
            Vector3Int chunkOrigin, Vector3Int direction, bool thisChunk)
        {
            int fixedX = direction.x < 0
                ? (thisChunk ? 0 : VoxelConstants.ChunkSize - 1)
                : direction.x > 0 ? (thisChunk ? VoxelConstants.ChunkSize - 1 : 0) : -1;
            int fixedY = direction.y < 0
                ? (thisChunk ? 0 : VoxelConstants.ChunkSize - 1)
                : direction.y > 0 ? (thisChunk ? VoxelConstants.ChunkSize - 1 : 0) : -1;
            int fixedZ = direction.z < 0
                ? (thisChunk ? 0 : VoxelConstants.ChunkSize - 1)
                : direction.z > 0 ? (thisChunk ? VoxelConstants.ChunkSize - 1 : 0) : -1;

            if (fixedX >= 0)
            {
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                    Enqueue(chunkOrigin + new Vector3Int(fixedX, y, z));
            }
            else if (fixedY >= 0)
            {
                for (int z = 0; z < VoxelConstants.ChunkSize; z++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                    Enqueue(chunkOrigin + new Vector3Int(x, fixedY, z));
            }
            else if (fixedZ >= 0)
            {
                for (int y = 0; y < VoxelConstants.ChunkSize; y++)
                for (int x = 0; x < VoxelConstants.ChunkSize; x++)
                    Enqueue(chunkOrigin + new Vector3Int(x, y, fixedZ));
            }
        }

        private void ProcessCell(Vector3Int position)
        {
            byte sourceAmount = _world.GetWaterAmount(position);
            if (sourceAmount == 0)
                return;

            VoxelType sourceType = _world.GetVoxel(position);
            VoxelHammerState sourceState = _world.GetHammerState(position);
            int sourceCapacity = VoxelFluidGeometry.GetCapacity(sourceType, sourceState);

            // A hammer-shape change can leave water above the new capacity.
            // Displace it through one pair, then continue on a later tick if needed.
            if (sourceAmount > sourceCapacity)
            {
                DisplaceOverflow(position, sourceAmount, sourceCapacity);
                if (_world.GetWaterAmount(position) > sourceCapacity)
                    Enqueue(position);
                return;
            }

            // Gravity is authoritative. One source/receiver pair is updated, and
            // neither cell may participate in another transfer during this tick.
            Vector3Int below = position + Vector3Int.down;
            if (_world.IsChunkLoadedAt(below) &&
                !_transferredThisTick.Contains(below))
            {
                VoxelType belowType = _world.GetVoxel(below);
                VoxelHammerState belowState = _world.GetHammerState(below);
                byte belowAmount = _world.GetWaterAmount(below);
                int belowCapacity =
                    VoxelFluidGeometry.GetCapacity(belowType, belowState);
                int room = belowCapacity - belowAmount;

                if (room > 0 &&
                    VoxelFluidGeometry.CanFlowAcross(
                        sourceType, sourceState, sourceAmount,
                        belowType, belowState, Vector3Int.down))
                {
                    int transfer = Mathf.Min(
                        Mathf.Min(sourceAmount, room), MaxVerticalTransferPerTick);
                    if (transfer > 0 &&
                        ApplyTransfer(position, below, sourceAmount, belowAmount, transfer))
                        return;
                }
            }

            // Pick exactly one horizontal receiver: the reachable neighbor with the
            // lowest entry waterline. Do not spread one cell's water across several
            // neighbors in one tick.
            Vector3Int bestDestination = default;
            VoxelType bestDestinationType = VoxelType.Air;
            VoxelHammerState bestDestinationState = VoxelHammerState.FullBlock;
            byte bestDestinationAmount = 0;
            int bestDestinationRoom = 0;
            float bestDestinationSurface = float.PositiveInfinity;
            int rotation = (position.x * 17 + position.z * 31 + position.y * 13) & 3;

            float sourceSurface = position.y +
                VoxelFluidGeometry.GetSurfaceHeight(sourceType, sourceState, sourceAmount);

            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int direction = HorizontalDirections[(i + rotation) & 3];
                Vector3Int destination = position + direction;
                if (!_world.IsChunkLoadedAt(destination) ||
                    _transferredThisTick.Contains(destination))
                    continue;

                VoxelType destinationType = _world.GetVoxel(destination);
                VoxelHammerState destinationState = _world.GetHammerState(destination);
                byte destinationAmount = _world.GetWaterAmount(destination);
                int destinationCapacity =
                    VoxelFluidGeometry.GetCapacity(destinationType, destinationState);
                int destinationRoom = destinationCapacity - destinationAmount;
                if (destinationRoom <= 0 ||
                    !VoxelFluidGeometry.CanFlowAcross(
                        sourceType, sourceState, sourceAmount,
                        destinationType, destinationState, direction))
                    continue;

                float destinationSurface = destination.y +
                    VoxelFluidGeometry.GetEntrySurfaceHeight(
                        destinationType, destinationState, destinationAmount, direction);
                if (destinationSurface + HorizontalFlowDeadband >= sourceSurface ||
                    destinationSurface >= bestDestinationSurface)
                    continue;

                bestDestination = destination;
                bestDestinationType = destinationType;
                bestDestinationState = destinationState;
                bestDestinationAmount = destinationAmount;
                bestDestinationRoom = destinationRoom;
                bestDestinationSurface = destinationSurface;
            }

            if (bestDestinationRoom <= 0)
                return;

            float head = sourceSurface - bestDestinationSurface;
            int desiredTransfer = Mathf.FloorToInt(
                head * byte.MaxValue * HorizontalFlowFraction);
            int transferAmount = Mathf.Min(
                Mathf.Min(sourceAmount, bestDestinationRoom),
                Mathf.Min(MaxHorizontalTransferPerTick, desiredTransfer));

            if (transferAmount > 0)
            {
                ApplyTransfer(
                    position, bestDestination,
                    sourceAmount, bestDestinationAmount, transferAmount);
            }
        }

        private void DisplaceOverflow(
            Vector3Int position, byte sourceAmount, int capacity)
        {
            int excess = sourceAmount - capacity;
            int startDirection =
                (position.x * 13 + position.y * 7 + position.z * 19) & 7;

            for (int i = 0; i < AllDirections.Length && excess > 0; i++)
            {
                Vector3Int destination =
                    position + AllDirections[(i + startDirection) % AllDirections.Length];
                if (!_world.IsChunkLoadedAt(destination) ||
                    _transferredThisTick.Contains(destination))
                    continue;

                VoxelType destinationType = _world.GetVoxel(destination);
                VoxelHammerState destinationState = _world.GetHammerState(destination);
                byte destinationAmount = _world.GetWaterAmount(destination);
                int destinationRoom =
                    VoxelFluidGeometry.GetCapacity(destinationType, destinationState) -
                    destinationAmount;
                if (destinationRoom <= 0)
                    continue;

                int transfer = Mathf.Min(excess, destinationRoom);
                if (ApplyTransfer(
                        position, destination, sourceAmount, destinationAmount, transfer))
                    return;
            }
        }

        private bool ApplyTransfer(
            Vector3Int source,
            Vector3Int destination,
            byte sourceAmount,
            byte destinationAmount,
            int transfer)
        {
            // A cell is locked in either role. This prevents an already-processed
            // donor from later being filled, and prevents a newly-filled receiver
            // from immediately draining or accepting a second donor in this tick.
            if (transfer <= 0 || transfer > sourceAmount ||
                transfer + destinationAmount > byte.MaxValue ||
                _transferredThisTick.Contains(source) ||
                _transferredThisTick.Contains(destination))
                return false;

            byte newSourceAmount = (byte)(sourceAmount - transfer);
            byte newDestinationAmount = (byte)(destinationAmount + transfer);
            if (!_world.TryTransferWater(
                    source, destination,
                    sourceAmount, destinationAmount,
                    newSourceAmount, newDestinationAmount))
                return false;

            _transferredThisTick.Add(source);
            _transferredThisTick.Add(destination);
            EnqueueNeighborhood(source);
            EnqueueNeighborhood(destination);
            return true;
        }


    }
}
