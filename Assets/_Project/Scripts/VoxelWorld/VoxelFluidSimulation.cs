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
        // A cell that received liquid this tick must not immediately redistribute it.
        private const float HorizontalFlowFraction = 0.10f;
        private const float HorizontalFlowDeadband = 0.02f;
        private const int MaxHorizontalTransferPerEdge = 26;
        private const int MaxVerticalTransferPerTick = 128;

        private struct FlowProposal
        {
            public Vector3Int Source;
            public Vector3Int Destination;
            public int RequestedAmount;
            public int ResolvedAmount;

            public FlowProposal(Vector3Int source, Vector3Int destination, int amount)
            {
                Source = source;
                Destination = destination;
                RequestedAmount = amount;
                ResolvedAmount = 0;
            }
        }

        // All proposals read the same start-of-tick state. Per-cell budgets are
        // resolved together before any liquid is moved, avoiding queue-order jitter.
        private readonly List<Vector3Int> _sourceCells = new List<Vector3Int>(128);
        private readonly List<FlowProposal> _flowProposals = new List<FlowProposal>(768);
        private readonly Dictionary<Vector3Int, int> _requestedOutflow =
            new Dictionary<Vector3Int, int>(256);
        private readonly Dictionary<Vector3Int, int> _requestedInflow =
            new Dictionary<Vector3Int, int>(256);
        private readonly Dictionary<Vector3Int, int> _workingAmounts =
            new Dictionary<Vector3Int, int>(256);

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
            _sourceCells.Clear();

            // Gather the bounded set of active cells without moving water yet.
            // Every proposal below therefore observes one consistent tick snapshot.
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

                _sourceCells.Add(position);
                LastProcessedCount++;
            }

            BuildFlowProposals();
            ResolveAndApplyFlowProposals();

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
            _sourceCells.Clear();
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

        private void BuildFlowProposals()
        {
            _flowProposals.Clear();
            _requestedOutflow.Clear();
            _requestedInflow.Clear();
            _workingAmounts.Clear();

            for (int i = 0; i < _sourceCells.Count; i++)
            {
                Vector3Int position = _sourceCells[i];
                byte sourceAmount = _world.GetWaterAmount(position);
                if (sourceAmount == 0)
                    continue;

                VoxelType sourceType = _world.GetVoxel(position);
                VoxelHammerState sourceState = _world.GetHammerState(position);
                int sourceCapacity =
                    VoxelFluidGeometry.GetCapacity(sourceType, sourceState);

                // Geometry edits can leave a cell temporarily above capacity.
                // Propose forced displacement, then resolve it with all other flows.
                if (sourceAmount > sourceCapacity)
                {
                    int excess = sourceAmount - sourceCapacity;
                    for (int directionIndex = 0;
                         directionIndex < AllDirections.Length && excess > 0;
                         directionIndex++)
                    {
                        Vector3Int destination =
                            position + AllDirections[directionIndex];
                        if (!_world.IsChunkLoadedAt(destination))
                            continue;

                        VoxelType destinationType = _world.GetVoxel(destination);
                        VoxelHammerState destinationState =
                            _world.GetHammerState(destination);
                        byte destinationAmount = _world.GetWaterAmount(destination);
                        int room = VoxelFluidGeometry.GetCapacity(
                            destinationType, destinationState) - destinationAmount;
                        int requested = Mathf.Min(excess, room);
                        if (requested <= 0)
                            continue;

                        AddFlowProposal(position, destination, requested);
                        excess -= requested;
                    }
                    continue;
                }

                // Gravity keeps priority through a larger, bounded downward proposal.
                // Unlike the old immediate transfer, the remaining source volume can
                // also propose lateral movement during this same tick.
                Vector3Int below = position + Vector3Int.down;
                if (_world.IsChunkLoadedAt(below))
                {
                    VoxelType belowType = _world.GetVoxel(below);
                    VoxelHammerState belowState = _world.GetHammerState(below);
                    byte belowAmount = _world.GetWaterAmount(below);
                    int belowRoom = VoxelFluidGeometry.GetCapacity(
                        belowType, belowState) - belowAmount;

                    if (belowRoom > 0 &&
                        VoxelFluidGeometry.CanFlowAcross(
                            sourceType, sourceState, sourceAmount,
                            belowType, belowState, Vector3Int.down))
                    {
                        int requested = Mathf.Min(
                            Mathf.Min(sourceAmount, belowRoom),
                            MaxVerticalTransferPerTick);
                        AddFlowProposal(position, below, requested);
                    }
                }

                // Damped horizontal relaxation: every edge receives only 10% of its
                // local head difference. The combined outflow is then constrained by
                // one shared source budget, not four independent per-neighbor budgets.
                float sourceSurface = position.y +
                    VoxelFluidGeometry.GetSurfaceHeight(
                        sourceType, sourceState, sourceAmount);
                int rotation =
                    (position.x * 17 + position.z * 31 + position.y * 13) & 3;

                for (int directionIndex = 0;
                     directionIndex < HorizontalDirections.Length;
                     directionIndex++)
                {
                    Vector3Int direction =
                        HorizontalDirections[(directionIndex + rotation) & 3];
                    Vector3Int destination = position + direction;
                    if (!_world.IsChunkLoadedAt(destination))
                        continue;

                    VoxelType destinationType = _world.GetVoxel(destination);
                    VoxelHammerState destinationState =
                        _world.GetHammerState(destination);
                    byte destinationAmount = _world.GetWaterAmount(destination);
                    int destinationCapacity = VoxelFluidGeometry.GetCapacity(
                        destinationType, destinationState);
                    if (destinationAmount >= destinationCapacity ||
                        !VoxelFluidGeometry.CanFlowAcross(
                            sourceType, sourceState, sourceAmount,
                            destinationType, destinationState, direction))
                        continue;

                    float destinationSurface = destination.y +
                        VoxelFluidGeometry.GetEntrySurfaceHeight(
                            destinationType, destinationState,
                            destinationAmount, direction);
                    float head = sourceSurface - destinationSurface;
                    if (head <= HorizontalFlowDeadband)
                        continue;

                    int requested = Mathf.Min(
                        MaxHorizontalTransferPerEdge,
                        Mathf.FloorToInt(
                            head * byte.MaxValue * HorizontalFlowFraction));
                    if (requested > 0)
                        AddFlowProposal(position, destination, requested);
                }
            }
        }

        private void AddFlowProposal(
            Vector3Int source, Vector3Int destination, int requestedAmount)
        {
            if (requestedAmount <= 0 || source == destination)
                return;

            _flowProposals.Add(
                new FlowProposal(source, destination, requestedAmount));

            _requestedOutflow.TryGetValue(source, out int outgoing);
            _requestedOutflow[source] = outgoing + requestedAmount;

            _requestedInflow.TryGetValue(destination, out int incoming);
            _requestedInflow[destination] = incoming + requestedAmount;
        }

        private void ResolveAndApplyFlowProposals()
        {
            if (_flowProposals.Count == 0)
                return;

            // First constrain all proposals from each donor to its start-of-tick
            // volume. Incoming water is not available for same-tick redistribution.
            for (int i = 0; i < _flowProposals.Count; i++)
            {
                FlowProposal proposal = _flowProposals[i];
                int totalRequested = _requestedOutflow[proposal.Source];
                int available = _world.GetWaterAmount(proposal.Source);
                proposal.ResolvedAmount = totalRequested > 0
                    ? proposal.RequestedAmount * available / totalRequested
                    : 0;
                _flowProposals[i] = proposal;
            }

            // Sum source-limited arrivals before allocating any destination capacity.
            _requestedInflow.Clear();
            for (int i = 0; i < _flowProposals.Count; i++)
            {
                FlowProposal proposal = _flowProposals[i];
                if (proposal.ResolvedAmount <= 0)
                    continue;

                _requestedInflow.TryGetValue(
                    proposal.Destination, out int incoming);
                _requestedInflow[proposal.Destination] =
                    incoming + proposal.ResolvedAmount;
            }

            // Each receiver shares its original free capacity proportionally among
            // all donors. This prevents a multi-fed cell from being overfilled and
            // then reversing its flow on the next tick.
            for (int i = 0; i < _flowProposals.Count; i++)
            {
                FlowProposal proposal = _flowProposals[i];
                if (proposal.ResolvedAmount <= 0)
                    continue;

                int totalIncoming = _requestedInflow[proposal.Destination];
                VoxelType destinationType = _world.GetVoxel(proposal.Destination);
                VoxelHammerState destinationState =
                    _world.GetHammerState(proposal.Destination);
                int capacity = VoxelFluidGeometry.GetCapacity(
                    destinationType, destinationState);
                int startingAmount = _world.GetWaterAmount(proposal.Destination);
                int room = Mathf.Max(0, capacity - startingAmount);

                proposal.ResolvedAmount = totalIncoming > 0
                    ? proposal.ResolvedAmount * room / totalIncoming
                    : 0;
                _flowProposals[i] = proposal;
            }

            // Apply the resolved plan. The shadow amounts keep repeated transfers
            // involving one cell atomic while the world API persists and dirties meshes.
            _workingAmounts.Clear();
            for (int i = 0; i < _flowProposals.Count; i++)
            {
                FlowProposal proposal = _flowProposals[i];
                int transfer = proposal.ResolvedAmount;
                if (transfer <= 0)
                    continue;

                int sourceAmount = GetWorkingAmount(proposal.Source);
                int destinationAmount = GetWorkingAmount(proposal.Destination);
                int destinationCapacity = VoxelFluidGeometry.GetCapacity(
                    _world.GetVoxel(proposal.Destination),
                    _world.GetHammerState(proposal.Destination));
                if (transfer > sourceAmount ||
                    destinationAmount + transfer > destinationCapacity)
                    continue;

                byte nextSource = (byte)(sourceAmount - transfer);
                byte nextDestination = (byte)(destinationAmount + transfer);
                if (!_world.TryTransferWater(
                        proposal.Source, proposal.Destination,
                        (byte)sourceAmount, (byte)destinationAmount,
                        nextSource, nextDestination))
                    continue;

                _workingAmounts[proposal.Source] = nextSource;
                _workingAmounts[proposal.Destination] = nextDestination;
            }
        }

        private int GetWorkingAmount(Vector3Int position)
        {
            if (_workingAmounts.TryGetValue(position, out int amount))
                return amount;

            amount = _world.GetWaterAmount(position);
            _workingAmounts.Add(position, amount);
            return amount;
        }

    }
}
