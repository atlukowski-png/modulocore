using System.Collections.Generic;

namespace Reclaim.FactorySim
{
    /// <summary>Mutable state for one machine. Contains no UnityEngine references.</summary>
    public sealed class FactoryMachine
    {
        public GridPos3D Position { get; }
        public int Layer { get; }
        public BuildingType Type { get; }
        public CardinalDir Facing { get; }
        public ItemType BufferedItem { get; private set; }
        public int BufferCount { get; private set; }
        public int StoredIronOre { get; private set; }
        public int ProductionCooldownTicks { get; private set; }

        public FactoryMachine(
            GridPos3D position,
            BuildingType type,
            CardinalDir facing,
            int storedIronOre = 0,
            ItemType bufferedItem = ItemType.None,
            int bufferCount = 0,
            int productionCooldownTicks = 0,
            int layer = 0)
        {
            Position = position;
            Layer = layer;
            Type = type;
            Facing = facing;
            StoredIronOre = storedIronOre < 0 ? 0 : storedIronOre;
            BufferedItem = bufferCount > 0 ? bufferedItem : ItemType.None;
            BufferCount = bufferCount > 0 ? bufferCount : 0;
            ProductionCooldownTicks = productionCooldownTicks > 0
                ? productionCooldownTicks : 0;
        }

        public bool TryReceive(ItemType item, int count)
        {
            if (item == ItemType.None || count <= 0 ||
                Type != BuildingType.ConveyorBelt ||
                BufferCount + count > FactoryConstants.ConveyorBufferCapacity)
                return false;

            if (BufferCount > 0 && BufferedItem != item)
                return false;

            BufferedItem = item;
            BufferCount += count;
            return true;
        }

        public void ClearBuffer()
        {
            BufferedItem = ItemType.None;
            BufferCount = 0;
        }

        public int TryStoreIronOre(int count)
        {
            if (Type != BuildingType.StorageContainer || count <= 0)
                return 0;

            int accepted = count;
            int capacity = FactoryConstants.StorageContainerCapacity - StoredIronOre;
            if (accepted > capacity)
                accepted = capacity;
            if (accepted < 0)
                accepted = 0;

            StoredIronOre += accepted;
            return accepted;
        }

        public int TakeStoredIronOre(int count)
        {
            int taken = count < StoredIronOre ? count : StoredIronOre;
            if (taken < 0)
                taken = 0;
            StoredIronOre -= taken;
            return taken;
        }

        internal void SetProductionCooldown(int ticks)
        {
            ProductionCooldownTicks = ticks < 0 ? 0 : ticks;
        }

        internal void AdvanceProductionCooldown()
        {
            if (ProductionCooldownTicks > 0)
                ProductionCooldownTicks--;
        }
    }

    /// <summary>
    /// Deterministic 10 Hz discrete factory network. Conveyor outputs feed the next
    /// connected belt, including perpendicular 90-degree turns, and storage retains iron.
    /// </summary>
    public sealed class FactorySimulation
    {
        private readonly Dictionary<GridPos3D, FactoryMachine> _buildings =
            new Dictionary<GridPos3D, FactoryMachine>();

        private readonly List<FactoryMachine> _ordered = new List<FactoryMachine>();
        private readonly List<PendingTransfer> _transfers = new List<PendingTransfer>();

        private struct PendingTransfer
        {
            public FactoryMachine Source;
            public FactoryMachine Destination;
            public bool ToStorage;
        }

        public int BuildingCount => _buildings.Count;

        public bool TryGet(GridPos3D position, out FactoryMachine machine) =>
            _buildings.TryGetValue(position, out machine);

        public bool TryPlace(
            GridPos3D position,
            BuildingType type,
            CardinalDir facing,
            int storedIronOre = 0,
            ItemType bufferedItem = ItemType.None,
            int bufferCount = 0,
            int productionCooldownTicks = 0,
            int layer = 0)
        {
            if (_buildings.ContainsKey(position))
                return false;

            var machine = new FactoryMachine(
                position, type, facing, storedIronOre, bufferedItem,
                bufferCount, productionCooldownTicks, layer);
            _buildings.Add(position, machine);
            return true;
        }

        public bool Remove(GridPos3D position)
        {
            return _buildings.Remove(position);
        }

        public FactoryMachine[] GetBuildingsSnapshot()
        {
            _ordered.Clear();
            foreach (FactoryMachine machine in _buildings.Values)
                _ordered.Add(machine);
            _ordered.Sort((a, b) => a.Position.CompareTo(b.Position));
            return _ordered.ToArray();
        }

        public int GetTotalStoredIronOre()
        {
            int total = 0;
            foreach (FactoryMachine machine in _buildings.Values)
                if (machine.Type == BuildingType.StorageContainer)
                    total += machine.StoredIronOre;
            return total;
        }

        /// <summary>Advances exactly one 0.1 second simulation step.</summary>
        public void Tick()
        {
            FactoryMachine[] machines = GetBuildingsSnapshot();
            MoveConveyorItems(machines);
            RunMiners(machines);
        }

        private void MoveConveyorItems(FactoryMachine[] machines)
        {
            _transfers.Clear();

            // Calculate from the pre-transfer state first. This prevents an item from
            // travelling across several belts during one simulation tick.
            for (int i = 0; i < machines.Length; i++)
            {
                FactoryMachine belt = machines[i];
                if (belt.Type != BuildingType.ConveyorBelt || belt.BufferCount <= 0)
                    continue;

                GridPos3D nextPosition = belt.Position.Step(belt.Facing);
                if (!_buildings.TryGetValue(nextPosition, out FactoryMachine next))
                    continue;

                if (next.Layer == belt.Layer &&
                    next.Type == BuildingType.ConveyorBelt &&
                    next.Facing != CardinalDirections.Opposite(belt.Facing) &&
                    next.BufferCount == 0)
                {
                    _transfers.Add(new PendingTransfer
                    {
                        Source = belt,
                        Destination = next,
                        ToStorage = false
                    });
                }
                else if (next.Layer == belt.Layer &&
                         next.Type == BuildingType.StorageContainer &&
                         next.Facing == belt.Facing &&
                         belt.BufferedItem == ItemType.IronOre &&
                         next.StoredIronOre < FactoryConstants.StorageContainerCapacity)
                {
                    _transfers.Add(new PendingTransfer
                    {
                        Source = belt,
                        Destination = next,
                        ToStorage = true
                    });
                }
            }

            for (int i = 0; i < _transfers.Count; i++)
            {
                PendingTransfer transfer = _transfers[i];
                if (transfer.Source.BufferCount <= 0)
                    continue;

                if (transfer.ToStorage)
                {
                    int accepted = transfer.Destination.TryStoreIronOre(
                        transfer.Source.BufferedItem == ItemType.IronOre
                            ? transfer.Source.BufferCount : 0);
                    if (accepted > 0)
                        transfer.Source.ClearBuffer();
                }
                else
                {
                    ItemType item = transfer.Source.BufferedItem;
                    int count = transfer.Source.BufferCount;
                    if (transfer.Destination.TryReceive(item, count))
                        transfer.Source.ClearBuffer();
                }
            }
        }

        private void RunMiners(FactoryMachine[] machines)
        {
            for (int i = 0; i < machines.Length; i++)
            {
                FactoryMachine miner = machines[i];
                if (miner.Type != BuildingType.Miner)
                    continue;

                if (miner.ProductionCooldownTicks > 0)
                    miner.AdvanceProductionCooldown();
                if (miner.ProductionCooldownTicks > 0)
                    continue;

                GridPos3D inputPosition =
                    miner.Position.Step(CardinalDirections.Opposite(miner.Facing));
                GridPos3D outputPosition = miner.Position.Step(miner.Facing);

                if (!_buildings.TryGetValue(inputPosition, out FactoryMachine resourceNode) ||
                    resourceNode.Type != BuildingType.InfiniteIronOreNode ||
                    resourceNode.Layer != miner.Layer)
                    continue;

                if (!_buildings.TryGetValue(outputPosition, out FactoryMachine outputBelt) ||
                    outputBelt.Type != BuildingType.ConveyorBelt ||
                    outputBelt.Layer != miner.Layer ||
                    outputBelt.Facing != miner.Facing ||
                    outputBelt.BufferCount >= FactoryConstants.ConveyorBufferCapacity)
                    continue;

                if (outputBelt.TryReceive(ItemType.IronOre, 1))
                    miner.SetProductionCooldown(FactoryConstants.MinerProductionIntervalTicks);
            }
        }
    }
}
