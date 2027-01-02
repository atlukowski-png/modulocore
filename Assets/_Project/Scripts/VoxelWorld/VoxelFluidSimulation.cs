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

        // A full vertical water column transmits head to its lowest connected cell.
        // The scan is deliberately bounded; transfer volume is independently capped.
        private const int MaxPressureColumnCells = 8;
        private const int MaxPressureTransferPerTick = 128;

        private readonly VoxelWorldManager _world;
        private readonly Queue<Vector3Int> _activeCells = new Queue<Vector3Int>();
        private readonly HashSet<Vector3Int> _queuedCells = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _processedThisTick = new HashSet<Vector3Int>();
        private readonly HashSet<Vector3Int> _deferredUntilNextTick = new HashSet<Vector3Int>();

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

            // Bound queue visits as well as successful wet-cell simulation steps.
            // Old entries can remain after a cell empties or its chunk unloads.
            int visitedEntries = 0;
            while (_activeCells.Count > 0 && visitedEntries < updateBudget)
            {
                visitedEntries++;
                Vector3Int position = _activeCells.Dequeue();
                _queuedCells.Remove(position);

                if (!_world.IsChunkLoadedAt(position) ||
                    _world.GetWaterAmount(position) == 0)
                    continue;

                if (!_processedThisTick.Add(position))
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
            return LastProcessedCount;
        }

        private void Enqueue(Vector3Int position)
        {
            if (!_world.IsChunkLoadedAt(position) ||
                _world.GetWaterAmount(position) == 0)
                return;

            if (_processedThisTick.Contains(position))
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

            // If a hammer edit shrank the void, keep the excess until there is room
            // in an adjacent loaded cell. This forced displacement ignores portals:
            // the changed geometry itself is what pushed the water out.
            if (sourceAmount > sourceCapacity)
            {
                DisplaceOverflow(position, sourceAmount, sourceCapacity);
                return;
            }

            Vector3Int below = position + Vector3Int.down;
            if (_world.IsChunkLoadedAt(below))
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
                    int transfer = Mathf.Min(sourceAmount, room);
                    if (transfer > 0 &&
                        ApplyTransfer(position, below, sourceAmount, belowAmount, transfer))
                        return;
                }
            }

            // A saturated vertical column transmits its upper free-surface height
            // down to this cell. The current cell remains the only donor through its
            // side opening; upper cells continue to refill it through normal gravity.
            float sourceSurface = GetHydraulicSurfaceHeight(
                position, sourceType, sourceState, sourceAmount);
            Vector3Int bestDestination = default;
            byte bestDestinationAmount = 0;
            float bestDestinationSurface = sourceSurface;
            bool foundDestination = false;
            int rotation = (position.x * 17 + position.z * 31 + position.y * 13) & 3;

            for (int i = 0; i < HorizontalDirections.Length; i++)
            {
                Vector3Int direction = HorizontalDirections[(i + rotation) & 3];
                Vector3Int destination = position + direction;
                if (!_world.IsChunkLoadedAt(destination))
                    continue;

                VoxelType destinationType = _world.GetVoxel(destination);
                VoxelHammerState destinationState = _world.GetHammerState(destination);
                byte destinationAmount = _world.GetWaterAmount(destination);
                int destinationCapacity =
                    VoxelFluidGeometry.GetCapacity(destinationType, destinationState);
                if (destinationAmount >= destinationCapacity ||
                    !VoxelFluidGeometry.CanFlowAcross(
                        sourceType, sourceState, sourceAmount,
                        destinationType, destinationState, direction))
                    continue;

                // Compare against the destination's entry edge, not its center.
                // This lets shallow water enter the low end of a ramp even when
                // the ramp's center is physically higher than the waterline.
                float destinationSurface = destination.y +
                    VoxelFluidGeometry.GetEntrySurfaceHeight(
                        destinationType, destinationState, destinationAmount, direction);
                if (destinationSurface + 0.005f >= bestDestinationSurface)
                    continue;

                bestDestination = destination;
                bestDestinationAmount = destinationAmount;
                bestDestinationSurface = destinationSurface;
                foundDestination = true;
            }

            if (!foundDestination)
                return;

            float head = sourceSurface - bestDestinationSurface;
            int desiredTransfer = Mathf.Clamp(
                Mathf.CeilToInt(head * 64f), 1, MaxPressureTransferPerTick);
            int destinationRoom = VoxelFluidGeometry.GetCapacity(
                _world.GetVoxel(bestDestination), _world.GetHammerState(bestDestination)) -
                bestDestinationAmount;
            int transferAmount = Mathf.Min(Mathf.Min(sourceAmount, destinationRoom), desiredTransfer);
            if (transferAmount > 0)
            {
                ApplyTransfer(position, bestDestination,
                    sourceAmount, bestDestinationAmount, transferAmount);
            }
        }

        /// <summary>
        /// Returns the effective hydraulic surface at a water cell. Pressure propagates
        /// upward only through a contiguous column of saturated, face-connected cells.
        /// A partial top cell supplies the column's real free-surface height.
        /// </summary>
        private float GetHydraulicSurfaceHeight(
            Vector3Int position,
            VoxelType sourceType,
            VoxelHammerState sourceState,
            byte sourceAmount)
        {
            float surface = position.y +
                VoxelFluidGeometry.GetSurfaceHeight(
                    sourceType, sourceState, sourceAmount);
            int sourceCapacity =
                VoxelFluidGeometry.GetCapacity(sourceType, sourceState);
            if (sourceCapacity <= 0 || sourceAmount < sourceCapacity)
                return surface;

            Vector3Int lowerPosition = position;
            VoxelType lowerType = sourceType;
            VoxelHammerState lowerState = sourceState;

            for (int depth = 0; depth < MaxPressureColumnCells; depth++)
            {
                Vector3Int above = lowerPosition + Vector3Int.up;
                if (!_world.IsChunkLoadedAt(above))
                    break;

                byte aboveAmount = _world.GetWaterAmount(above);
                if (aboveAmount == 0)
                    break;

                VoxelType aboveType = _world.GetVoxel(above);
                VoxelHammerState aboveState = _world.GetHammerState(above);

                // A full block directly above does not transmit pressure if the
                // hammered faces do not actually provide a vertical water opening.
                if (!VoxelFluidGeometry.CanFlowAcross(
                        aboveType, aboveState, aboveAmount,
                        lowerType, lowerState, Vector3Int.down))
                    break;

                surface = Mathf.Max(
                    surface,
                    above.y + VoxelFluidGeometry.GetSurfaceHeight(
                        aboveType, aboveState, aboveAmount));

                int aboveCapacity =
                    VoxelFluidGeometry.GetCapacity(aboveType, aboveState);
                if (aboveCapacity <= 0 || aboveAmount < aboveCapacity)
                    break;

                lowerPosition = above;
                lowerType = aboveType;
                lowerState = aboveState;
            }

            return surface;
        }

        private void DisplaceOverflow(
            Vector3Int position, byte sourceAmount, int capacity)
        {
            int excess = sourceAmount - capacity;
            for (int i = 0; i < AllDirections.Length && excess > 0; i++)
            {
                Vector3Int destination = position + AllDirections[i];
                if (!_world.IsChunkLoadedAt(destination))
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
                if (!ApplyTransfer(position, destination,
                        sourceAmount, destinationAmount, transfer))
                    continue;

                sourceAmount = (byte)(sourceAmount - transfer);
                excess -= transfer;
            }
        }

        private bool ApplyTransfer(
            Vector3Int source,
            Vector3Int destination,
            byte sourceAmount,
            byte destinationAmount,
            int transfer)
        {
            if (transfer <= 0 || transfer > sourceAmount ||
                transfer + destinationAmount > byte.MaxValue)
                return false;

            byte newSourceAmount = (byte)(sourceAmount - transfer);
            byte newDestinationAmount = (byte)(destinationAmount + transfer);
            if (!_world.TryTransferWater(
                    source, destination,
                    sourceAmount, destinationAmount,
                    newSourceAmount, newDestinationAmount))
                return false;

            EnqueueNeighborhood(source);
            EnqueueNeighborhood(destination);
            return true;
        }
    }
}
