using System.Collections.Generic;

namespace Reclaim.FactorySim
{
    public sealed class FactoryMachine
    {
        public GridPos3D Position { get; }
        public int Layer { get; }
        public BuildingType Type { get; }
        public CardinalDir Facing { get; private set; }
        public ItemType BufferedItem { get; private set; }
        public int BufferCount { get; private set; }
        public ItemType InputBufferedItem { get; private set; }
        public int InputBufferCount { get; private set; }
        public int StoredIronOre { get; private set; }
        public int StoredIronIngot { get; private set; }
        public int ProductionCooldownTicks { get; private set; }

        public FactoryMachine(
            GridPos3D position, BuildingType type, CardinalDir facing,
            int storedIronOre = 0, ItemType bufferedItem = ItemType.None,
            int bufferCount = 0, int productionCooldownTicks = 0, int layer = 0,
            int storedIronIngot = 0, ItemType inputBufferedItem = ItemType.None,
            int inputBufferCount = 0)
        {
            Position = position; Layer = layer; Type = type; Facing = facing;
            StoredIronOre = storedIronOre < 0 ? 0 : storedIronOre;
            StoredIronIngot = storedIronIngot < 0 ? 0 : storedIronIngot;
            BufferedItem = bufferCount > 0 ? bufferedItem : ItemType.None;
            BufferCount = bufferCount > 0 ? bufferCount : 0;
            InputBufferedItem = inputBufferCount > 0 ? inputBufferedItem : ItemType.None;
            InputBufferCount = inputBufferCount > 0 ? inputBufferCount : 0;
            ProductionCooldownTicks = productionCooldownTicks > 0 ? productionCooldownTicks : 0;
        }

        public bool TryReceive(ItemType item, int count)
        {
            if (item == ItemType.None || count <= 0) return false;
            if (Type == BuildingType.Smelter)
            {
                if (item != ItemType.IronOre ||
                    InputBufferCount + count > FactoryConstants.SmelterInputCapacity)
                    return false;
                InputBufferedItem = item;
                InputBufferCount += count;
                SetProductionCooldown(FactoryConstants.SmelterProcessingIntervalTicks + 1);
                return true;
            }

            if (Type != BuildingType.ConveyorBelt ||
                BufferCount + count > FactoryConstants.ConveyorBufferCapacity ||
                (BufferCount > 0 && BufferedItem != item))
                return false;
            BufferedItem = item;
            BufferCount += count;
            return true;
        }

        internal void SetFacing(CardinalDir facing) => Facing = facing;

        public void ClearBuffer() { BufferedItem = ItemType.None; BufferCount = 0; }
        public void ClearInputBuffer() { InputBufferedItem = ItemType.None; InputBufferCount = 0; }

        internal bool TryCompleteSmelting()
        {
            if (Type != BuildingType.Smelter || InputBufferedItem != ItemType.IronOre ||
                InputBufferCount <= 0 || BufferCount > 0)
                return false;
            BufferedItem = ItemType.IronIngot;
            BufferCount = 1;
            ClearInputBuffer();
            SetProductionCooldown(0);
            return true;
        }

        public int TryStore(ItemType item, int count)
        {
            if (Type != BuildingType.StorageContainer || count <= 0) return 0;
            if (item == ItemType.IronOre)
            {
                int n = count < FactoryConstants.StorageContainerCapacity - StoredIronOre
                    ? count : FactoryConstants.StorageContainerCapacity - StoredIronOre;
                if (n < 0) n = 0;
                StoredIronOre += n;
                return n;
            }
            if (item == ItemType.IronIngot)
            {
                int n = count < FactoryConstants.StorageContainerCapacity - StoredIronIngot
                    ? count : FactoryConstants.StorageContainerCapacity - StoredIronIngot;
                if (n < 0) n = 0;
                StoredIronIngot += n;
                return n;
            }
            return 0;
        }

        public int TryStoreIronOre(int count) => TryStore(ItemType.IronOre, count);
        public int TryStoreIronIngot(int count) => TryStore(ItemType.IronIngot, count);

        public int TakeStoredIronOre(int count)
        {
            int n = count < StoredIronOre ? count : StoredIronOre;
            if (n < 0) n = 0;
            StoredIronOre -= n;
            return n;
        }
        public int TakeStoredIronIngot(int count)
        {
            int n = count < StoredIronIngot ? count : StoredIronIngot;
            if (n < 0) n = 0;
            StoredIronIngot -= n;
            return n;
        }
        internal void SetProductionCooldown(int ticks) =>
            ProductionCooldownTicks = ticks < 0 ? 0 : ticks;
        internal void AdvanceProductionCooldown()
        {
            if (ProductionCooldownTicks > 0) ProductionCooldownTicks--;
        }
    }

    /// <summary>10 Hz simulation. Facing points toward output; primary input is opposite.</summary>
    public sealed class FactorySimulation
    {
        private readonly Dictionary<GridPos3D, FactoryMachine> _buildings = new Dictionary<GridPos3D, FactoryMachine>();
        private readonly List<FactoryMachine> _ordered = new List<FactoryMachine>();
        private readonly List<PendingTransfer> _transfers = new List<PendingTransfer>();
        private struct PendingTransfer
        {
            public FactoryMachine Source;
            public FactoryMachine Destination;
            public bool ToStorage;
        }

        public int BuildingCount => _buildings.Count;
        public bool TryGet(GridPos3D pos, out FactoryMachine machine) => _buildings.TryGetValue(pos, out machine);
        public bool Remove(GridPos3D pos) => _buildings.Remove(pos);

        public bool TrySetFacing(GridPos3D pos, CardinalDir facing)
        {
            if (!_buildings.TryGetValue(pos, out FactoryMachine machine))
                return false;
            machine.SetFacing(facing);
            return true;
        }

        public bool TryPlace(
            GridPos3D pos, BuildingType type, CardinalDir facing,
            int storedIronOre = 0, ItemType bufferedItem = ItemType.None,
            int bufferCount = 0, int productionCooldownTicks = 0, int layer = 0,
            int storedIronIngot = 0, ItemType inputBufferedItem = ItemType.None,
            int inputBufferCount = 0)
        {
            if (_buildings.ContainsKey(pos)) return false;
            _buildings.Add(pos, new FactoryMachine(pos, type, facing, storedIronOre,
                bufferedItem, bufferCount, productionCooldownTicks, layer,
                storedIronIngot, inputBufferedItem, inputBufferCount));
            return true;
        }

        public FactoryMachine[] GetBuildingsSnapshot()
        {
            _ordered.Clear();
            foreach (FactoryMachine m in _buildings.Values) _ordered.Add(m);
            _ordered.Sort((a,b) => a.Position.CompareTo(b.Position));
            return _ordered.ToArray();
        }

        public int GetTotalStoredIronOre()
        {
            int sum = 0;
            foreach (FactoryMachine m in _buildings.Values)
                if (m.Type == BuildingType.StorageContainer) sum += m.StoredIronOre;
            return sum;
        }

        public int GetTotalStoredIronIngots()
        {
            int sum = 0;
            foreach (FactoryMachine m in _buildings.Values)
                if (m.Type == BuildingType.StorageContainer) sum += m.StoredIronIngot;
            return sum;
        }

        public void Tick()
        {
            FactoryMachine[] machines = GetBuildingsSnapshot();
            MoveFactoryOutputs(machines);
            RunMiners(machines);
            RunSmelters(machines);
        }

        private void MoveFactoryOutputs(FactoryMachine[] machines)
        {
            _transfers.Clear();
            // Plan from pre-tick buffers; one item moves at most one cell per simulation tick.
            for (int i=0;i<machines.Length;i++)
            {
                FactoryMachine src=machines[i];
                if ((src.Type!=BuildingType.ConveyorBelt && src.Type!=BuildingType.Smelter) || src.BufferCount<=0)
                    continue;
                GridPos3D nextPos=src.Position.Step(src.Facing);
                if (!_buildings.TryGetValue(nextPos,out FactoryMachine dst) || dst.Layer!=src.Layer)
                    continue;
                if (dst.Type==BuildingType.ConveyorBelt &&
                    dst.Facing!=CardinalDirections.Opposite(src.Facing) && dst.BufferCount==0)
                    _transfers.Add(new PendingTransfer{Source=src,Destination=dst});
                else if (dst.Type==BuildingType.Smelter && src.BufferedItem==ItemType.IronOre &&
                         dst.Facing==src.Facing && dst.InputBufferCount==0)
                    _transfers.Add(new PendingTransfer{Source=src,Destination=dst});
                else if (dst.Type==BuildingType.StorageContainer && dst.Facing==src.Facing &&
                         (src.BufferedItem==ItemType.IronOre || src.BufferedItem==ItemType.IronIngot))
                    _transfers.Add(new PendingTransfer{Source=src,Destination=dst,ToStorage=true});
            }

            for (int i=0;i<_transfers.Count;i++)
            {
                PendingTransfer t=_transfers[i];
                if (t.Source.BufferCount<=0) continue;
                if (t.ToStorage)
                {
                    int count=t.Source.BufferCount;
                    if (t.Destination.TryStore(t.Source.BufferedItem,count)==count) t.Source.ClearBuffer();
                }
                else if (t.Destination.TryReceive(t.Source.BufferedItem,t.Source.BufferCount))
                    t.Source.ClearBuffer();
            }
        }

        private void RunMiners(FactoryMachine[] machines)
        {
            for (int i=0;i<machines.Length;i++)
            {
                FactoryMachine miner=machines[i];
                if (miner.Type!=BuildingType.Miner) continue;
                if (miner.ProductionCooldownTicks>0) miner.AdvanceProductionCooldown();
                if (miner.ProductionCooldownTicks>0) continue;
                GridPos3D input=miner.Position.Step(CardinalDirections.Opposite(miner.Facing));
                GridPos3D output=miner.Position.Step(miner.Facing);
                if (!_buildings.TryGetValue(input,out FactoryMachine node) ||
                    node.Type!=BuildingType.InfiniteIronOreNode || node.Layer!=miner.Layer)
                    continue;
                if (!_buildings.TryGetValue(output,out FactoryMachine belt) ||
                    belt.Type!=BuildingType.ConveyorBelt || belt.Layer!=miner.Layer ||
                    belt.Facing!=miner.Facing || belt.BufferCount>=FactoryConstants.ConveyorBufferCapacity)
                    continue;
                if (belt.TryReceive(ItemType.IronOre,1))
                    miner.SetProductionCooldown(FactoryConstants.MinerProductionIntervalTicks);
            }
        }

        private void RunSmelters(FactoryMachine[] machines)
        {
            for (int i=0;i<machines.Length;i++)
            {
                FactoryMachine smelter=machines[i];
                if (smelter.Type!=BuildingType.Smelter || smelter.InputBufferCount<=0) continue;
                if (smelter.ProductionCooldownTicks>0) smelter.AdvanceProductionCooldown();
                if (smelter.ProductionCooldownTicks<=0) smelter.TryCompleteSmelting();
            }
        }
    }
}
