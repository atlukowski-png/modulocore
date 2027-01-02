using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Reclaim.VoxelWorld
{
    public enum VoxelWaterAccountType : byte
    {
        Reservoir, ChannelReach, SaturatedConduit, PendingOverflow
    }

    /// <summary>Authoritative fixed-point water storage.</summary>
    public sealed class VoxelWaterLedger
    {
        public const long UnitsPerVoxel = 1000000L;
        private const int FormatVersion = 1;
        private const int MaximumAccounts = 2000000;
        private const int MaximumCells = 2000000;

        private static readonly Vector3Int[] RetryDirections =
        {
            Vector3Int.down, Vector3Int.left, Vector3Int.right,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1), Vector3Int.up
        };

        private sealed class Cell
        {
            public Vector3Int Position;
            public VoxelType SolidType;
            public VoxelHammerState Shape;
            public Cell(Vector3Int p, VoxelType t, VoxelHammerState s)
            { Position = p; SolidType = t; Shape = s; }
        }

        private sealed class Account
        {
            public int Id;
            public VoxelWaterAccountType Type;
            public long Balance;
            public Vector3Int PendingPosition;
            public readonly List<Cell> Cells = new List<Cell>();
            public Dictionary<Vector3Int, long> Distribution;
            public long MaximumCapacity;
            public bool CapacityCached;
            public void Invalidate() { Distribution = null; CapacityCached = false; }
        }

        private sealed class Allocation
        {
            public Cell Cell;
            public long Amount, Capacity;
            public double Remainder;
        }

        private readonly Dictionary<int, Account> _accounts = new Dictionary<int, Account>();
        private readonly Dictionary<Vector3Int, int> _ownerByCell = new Dictionary<Vector3Int, int>();
        private readonly Dictionary<Vector3Int, long> _pendingByPosition = new Dictionary<Vector3Int, long>();
        private readonly Dictionary<int, Vector3Int> _legacyImportSourceByAccount =
            new Dictionary<int, Vector3Int>();
        private int _nextId = 1;
        private bool _initialized;
        private long _totalStoredUnits;

        public bool IsInitialized => _initialized;
        public int AccountCount => _accounts.Count;
        public int ReservoirCount { get; private set; }
        public int PendingOverflowCount { get; private set; }
        public long InitialWaterUnits { get; private set; }
        public long SourceWaterUnits { get; private set; }
        public long SinkWaterUnits { get; private set; }
        public long TotalStoredUnits => _totalStoredUnits;
        public long ExpectedStoredUnits => checked(InitialWaterUnits + SourceWaterUnits - SinkWaterUnits);
        public long ConservationErrorUnits => TotalStoredUnits - ExpectedStoredUnits;
        public bool IsConserved => ConservationErrorUnits == 0;

        public bool HasWaterAtPosition(Vector3Int position)
        {
            if (TryGetCellVolumeUnits(position, out long volume) && volume > 0) return true;
            return _pendingByPosition.TryGetValue(position, out long pending) && pending > 0;
        }

        public bool HasPendingAdjacentTo(Vector3Int position)
        {
            for (int i = 0; i < RetryDirections.Length; i++)
                if (_pendingByPosition.TryGetValue(position + RetryDirections[i], out long n) && n > 0)
                    return true;
            return false;
        }

        public bool TryGetWaterAmount(Vector3Int position, out byte amount)
        {
            amount = 0;
            if (!TryGetCellVolumeUnits(position, out long units)) return false;
            long rounded = (checked(units * 255L) + UnitsPerVoxel / 2L) / UnitsPerVoxel;
            amount = (byte)Math.Max(0L, Math.Min(255L, rounded));
            return true;
        }

        public bool IsLegacyImportSource(Vector3Int position)
        {
            if (!_ownerByCell.TryGetValue(position, out int id) ||
                !_accounts.TryGetValue(id, out Account account) ||
                account.Type == VoxelWaterAccountType.PendingOverflow)
                return false;

            if (!_legacyImportSourceByAccount.TryGetValue(id, out Vector3Int source))
            {
                EnsureDistribution(account);
                Cell bestCell = null;
                long bestVolume = -1;
                for (int i = 0; i < account.Cells.Count; i++)
                {
                    Cell cell = account.Cells[i];
                    account.Distribution.TryGetValue(cell.Position, out long volume);
                    if (cell.SolidType != VoxelType.Air || volume <= 0)
                        continue;

                    if (bestCell == null ||
                        cell.Position.y > bestCell.Position.y ||
                        (cell.Position.y == bestCell.Position.y && volume > bestVolume) ||
                        (cell.Position.y == bestCell.Position.y && volume == bestVolume &&
                         CompareCells(cell, bestCell) < 0))
                    {
                        bestCell = cell;
                        bestVolume = volume;
                    }
                }

                source = bestCell != null
                    ? bestCell.Position
                    : new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
                _legacyImportSourceByAccount[id] = source;
            }

            return source == position;
        }

        public bool TryGetCellVolumeUnits(Vector3Int position, out long amount)
        {
            amount = 0;
            if (!_ownerByCell.TryGetValue(position, out int id) ||
                !_accounts.TryGetValue(id, out Account account)) return false;
            EnsureDistribution(account);
            account.Distribution.TryGetValue(position, out amount);
            return true;
        }

        public int GetChunkWaterCellCount(ChunkData chunk)
        {
            if (chunk == null) return 0;
            Vector3Int origin = chunk.WorldOrigin;
            int count = 0;
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                Vector3Int p = origin + new Vector3Int(x, y, z);
                if (TryGetCellVolumeUnits(p, out long n) && n * 255L >= UnitsPerVoxel / 2L)
                    count++;
            }
            return count;
        }

        public void RebuildFromTopology(
            VoxelWaterTopology topology,
            Func<Vector3Int, byte> legacySampler,
            Func<Vector3Int, bool> isPositionLoaded)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (isPositionLoaded == null) throw new ArgumentNullException(nameof(isPositionLoaded));

            var oldAmounts = new Dictionary<Vector3Int, long>(_ownerByCell.Count);
            var oldCells = new Dictionary<Vector3Int, Cell>(_ownerByCell.Count);
            var oldOwners = new Dictionary<Vector3Int, int>(_ownerByCell.Count);
            var oldPending = new List<Account>();
            var overflow = new List<KeyValuePair<Vector3Int, long>>();

            foreach (Account account in _accounts.Values)
            {
                if (account.Type == VoxelWaterAccountType.PendingOverflow)
                { oldPending.Add(account); continue; }

                EnsureDistribution(account);
                long distributed = 0;
                for (int i = 0; i < account.Cells.Count; i++)
                {
                    Cell cell = account.Cells[i];
                    account.Distribution.TryGetValue(cell.Position, out long amount);
                    oldAmounts[cell.Position] = amount;
                    oldCells[cell.Position] = cell;
                    oldOwners[cell.Position] = account.Id;
                    distributed = checked(distributed + amount);
                }
                long remainder = account.Balance - distributed;
                if (remainder > 0)
                    overflow.Add(new KeyValuePair<Vector3Int, long>(
                        account.Cells.Count > 0 ? account.Cells[0].Position : account.PendingPosition,
                        remainder));
            }

            var regionCells = new Dictionary<int, List<Cell>>();
            var regionAmounts = new Dictionary<int, long>();
            var newPositions = new HashSet<Vector3Int>();
            long imported = 0;
            IReadOnlyList<VoxelWaterTopology.CellInfo> cells = topology.Cells;

            for (int i = 0; i < cells.Count; i++)
            {
                VoxelWaterTopology.CellInfo info = cells[i];
                newPositions.Add(info.Position);
                var cell = new Cell(info.Position, info.SolidType, info.Shape);
                long amount;
                if (!oldAmounts.TryGetValue(info.Position, out amount))
                {
                    amount = ConvertLegacy(legacySampler != null ? legacySampler(info.Position) : (byte)0);
                    imported = checked(imported + amount);
                }

                long capacity = GetCellCapacity(cell);
                long accepted = Math.Min(amount, capacity);
                if (amount > accepted)
                    overflow.Add(new KeyValuePair<Vector3Int, long>(info.Position, amount - accepted));

                if (!regionCells.TryGetValue(info.RegionId, out List<Cell> list))
                {
                    list = new List<Cell>();
                    regionCells.Add(info.RegionId, list);
                    regionAmounts.Add(info.RegionId, 0L);
                }
                list.Add(cell);
                regionAmounts[info.RegionId] = checked(regionAmounts[info.RegionId] + accepted);
            }

            var dormantCells = new Dictionary<int, List<Cell>>();
            var dormantAmounts = new Dictionary<int, long>();
            foreach (KeyValuePair<Vector3Int, Cell> entry in oldCells)
            {
                if (newPositions.Contains(entry.Key)) continue;
                long amount = oldAmounts[entry.Key];
                if (isPositionLoaded(entry.Key))
                {
                    if (amount > 0)
                        overflow.Add(new KeyValuePair<Vector3Int, long>(entry.Key, amount));
                    continue;
                }

                int owner = oldOwners[entry.Key];
                if (!dormantCells.TryGetValue(owner, out List<Cell> list))
                {
                    list = new List<Cell>();
                    dormantCells.Add(owner, list);
                    dormantAmounts.Add(owner, 0L);
                }
                list.Add(entry.Value);
                dormantAmounts[owner] = checked(dormantAmounts[owner] + amount);
            }

            _accounts.Clear();
            _ownerByCell.Clear();
            _pendingByPosition.Clear();
            _totalStoredUnits = 0;

            foreach (KeyValuePair<int, List<Cell>> entry in regionCells)
                CreateReservoir(entry.Value, regionAmounts[entry.Key], Vector3Int.zero);
            foreach (KeyValuePair<int, List<Cell>> entry in dormantCells)
            {
                Vector3Int fallback = entry.Value.Count > 0 ? entry.Value[0].Position : Vector3Int.zero;
                CreateReservoir(entry.Value, dormantAmounts[entry.Key], fallback);
            }
            for (int i = 0; i < oldPending.Count; i++)
                CreatePending(oldPending[i].PendingPosition, oldPending[i].Balance);
            for (int i = 0; i < overflow.Count; i++)
                CreatePending(overflow[i].Key, overflow[i].Value);

            InitialWaterUnits = checked(InitialWaterUnits + imported);
            _initialized = true;
            RetryPendingOverflow(topology);
            RefreshCounts();
            if (!IsConserved)
                throw new InvalidOperationException(
                    "Water ledger conservation failed during topology repartition: " +
                    ConservationErrorUnits + " units.");
        }

        public void AddSourceAtCell(Vector3Int position, long units)
        {
            if (units <= 0) return;
            SourceWaterUnits = checked(SourceWaterUnits + units);
            if (_ownerByCell.TryGetValue(position, out int id) &&
                _accounts.TryGetValue(id, out Account account) &&
                account.Type != VoxelWaterAccountType.PendingOverflow)
            {
                long free = Math.Max(0L, GetMaximumCapacity(account) - account.Balance);
                long accepted = Math.Min(free, units);
                account.Balance = checked(account.Balance + accepted);
                _totalStoredUnits = checked(_totalStoredUnits + accepted);
                account.Invalidate();
                if (accepted < units) CreatePending(position, units - accepted);
            }
            else CreatePending(position, units);
            RefreshCounts();
            AssertConserved();
        }

        public long RemoveSinkAtCell(Vector3Int position, long units)
        {
            if (units <= 0) return 0;
            if (!_ownerByCell.TryGetValue(position, out int id) ||
                !_accounts.TryGetValue(id, out Account account) ||
                account.Type == VoxelWaterAccountType.PendingOverflow)
            {
                InitialWaterUnits = checked(InitialWaterUnits + units);
                SinkWaterUnits = checked(SinkWaterUnits + units);
                AssertConserved();
                return units;
            }

            EnsureDistribution(account);
            account.Distribution.TryGetValue(position, out long cellUnits);
            long removed = Math.Min(cellUnits, units);
            account.Balance -= removed;
            _totalStoredUnits -= removed;
            account.Invalidate();
            SinkWaterUnits = checked(SinkWaterUnits + removed);
            RefreshCounts();
            AssertConserved();
            return removed;
        }

        public void RetryPendingOverflow(VoxelWaterTopology topology)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));

            // Only recorded open faces are valid overflow destinations. A spatially
            // adjacent cell behind a sealed face must never receive this volume.
            var openNeighbors = new Dictionary<Vector3Int, List<Vector3Int>>();
            IReadOnlyList<VoxelWaterTopology.Opening> openings = topology.Openings;
            for (int i = 0; i < openings.Count; i++)
            {
                VoxelWaterTopology.Opening opening = openings[i];
                AddOpenNeighbor(openNeighbors, opening.CellA, opening.CellB);
                AddOpenNeighbor(openNeighbors, opening.CellB, opening.CellA);
            }

            var pending = new List<Account>();
            foreach (Account account in _accounts.Values)
                if (account.Type == VoxelWaterAccountType.PendingOverflow && account.Balance > 0)
                    pending.Add(account);
            pending.Sort((a, b) => a.Id.CompareTo(b.Id));

            for (int i = 0; i < pending.Count; i++)
            {
                Account account = pending[i];
                // If the original cell remains storage-capable, it can absorb
                // its own overflow. Otherwise only graph-connected open neighbors
                // can receive it.
                TryMovePending(account, account.PendingPosition);
                if (account.Balance > 0 &&
                    openNeighbors.TryGetValue(account.PendingPosition, out List<Vector3Int> neighbors))
                {
                    for (int n = 0; n < neighbors.Count && account.Balance > 0; n++)
                        TryMovePending(account, neighbors[n]);
                }
                if (account.Balance == 0) _accounts.Remove(account.Id);
            }
            RefreshCounts();
            AssertConserved();
        }

        private static void AddOpenNeighbor(
            Dictionary<Vector3Int, List<Vector3Int>> neighbors,
            Vector3Int from, Vector3Int to)
        {
            if (!neighbors.TryGetValue(from, out List<Vector3Int> list))
            {
                list = new List<Vector3Int>();
                neighbors.Add(from, list);
            }
            if (!list.Contains(to)) list.Add(to);
        }

        public byte[] Serialize()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FormatVersion);
                writer.Write(UnitsPerVoxel);
                writer.Write(_nextId);
                writer.Write(_initialized);
                writer.Write(InitialWaterUnits);
                writer.Write(SourceWaterUnits);
                writer.Write(SinkWaterUnits);
                var accounts = new List<Account>(_accounts.Values);
                accounts.Sort((a, b) => a.Id.CompareTo(b.Id));
                writer.Write(accounts.Count);
                for (int i = 0; i < accounts.Count; i++)
                {
                    Account account = accounts[i];
                    writer.Write(account.Id);
                    writer.Write((byte)account.Type);
                    writer.Write(account.Balance);
                    writer.Write(account.PendingPosition.x);
                    writer.Write(account.PendingPosition.y);
                    writer.Write(account.PendingPosition.z);
                    var cells = new List<Cell>(account.Cells);
                    cells.Sort(CompareCells);
                    writer.Write(cells.Count);
                    for (int c = 0; c < cells.Count; c++)
                    {
                        Cell cell = cells[c];
                        writer.Write(cell.Position.x);
                        writer.Write(cell.Position.y);
                        writer.Write(cell.Position.z);
                        writer.Write((byte)cell.SolidType);
                        writer.Write((byte)cell.Shape);
                    }
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        public bool TryDeserialize(byte[] data)
        {
            if (data == null || data.Length < 32) return false;
            try
            {
                using (var stream = new MemoryStream(data, false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != FormatVersion ||
                        reader.ReadInt64() != UnitsPerVoxel) return false;
                    int next = reader.ReadInt32();
                    bool initialized = reader.ReadBoolean();
                    long initial = reader.ReadInt64();
                    long sources = reader.ReadInt64();
                    long sinks = reader.ReadInt64();
                    int count = reader.ReadInt32();
                    if (next < 1 || initial < 0 || sources < 0 || sinks < 0 ||
                        count < 0 || count > MaximumAccounts) return false;

                    var accounts = new Dictionary<int, Account>(count);
                    var owners = new Dictionary<Vector3Int, int>();
                    var pendingMap = new Dictionary<Vector3Int, long>();
                    long total = 0;
                    int maxId = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int id = reader.ReadInt32();
                        byte rawType = reader.ReadByte();
                        long balance = reader.ReadInt64();
                        var pendingPosition = new Vector3Int(
                            reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                        int cellCount = reader.ReadInt32();
                        if (id <= 0 || rawType > (byte)VoxelWaterAccountType.PendingOverflow ||
                            balance < 0 || cellCount < 0 || cellCount > MaximumCells ||
                            (rawType == (byte)VoxelWaterAccountType.PendingOverflow && cellCount != 0) ||
                            accounts.ContainsKey(id)) return false;

                        var account = new Account
                        {
                            Id = id, Type = (VoxelWaterAccountType)rawType,
                            Balance = balance, PendingPosition = pendingPosition
                        };
                        for (int c = 0; c < cellCount; c++)
                        {
                            var p = new Vector3Int(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                            byte voxel = reader.ReadByte();
                            byte shape = reader.ReadByte();
                            if (voxel > (byte)VoxelType.Smelter ||
                                shape >= (byte)VoxelHammerState.Count || owners.ContainsKey(p))
                                return false;
                            account.Cells.Add(new Cell(p, (VoxelType)voxel, (VoxelHammerState)shape));
                            owners.Add(p, id);
                        }
                        accounts.Add(id, account);
                        total = checked(total + balance);
                        if (account.Type == VoxelWaterAccountType.PendingOverflow && balance > 0)
                        {
                            pendingMap.TryGetValue(pendingPosition, out long old);
                            pendingMap[pendingPosition] = checked(old + balance);
                        }
                        maxId = Math.Max(maxId, id);
                    }
                    if (stream.Position != stream.Length || next <= maxId) return false;

                    _accounts.Clear();
                    _legacyImportSourceByAccount.Clear();
                    foreach (KeyValuePair<int, Account> p in accounts) _accounts.Add(p.Key, p.Value);
                    _ownerByCell.Clear();
                    foreach (KeyValuePair<Vector3Int, int> p in owners) _ownerByCell.Add(p.Key, p.Value);
                    _pendingByPosition.Clear();
                    foreach (KeyValuePair<Vector3Int, long> p in pendingMap) _pendingByPosition.Add(p.Key, p.Value);
                    _nextId = next;
                    _initialized = initialized;
                    InitialWaterUnits = initial;
                    SourceWaterUnits = sources;
                    SinkWaterUnits = sinks;
                    _totalStoredUnits = total;
                    RefreshCounts();
                    return IsConserved;
                }
            }
            catch (Exception exception) when (
                exception is IOException || exception is ArgumentException ||
                exception is OverflowException)
            {
                return false;
            }
        }

        private void CreateReservoir(List<Cell> cells, long balance, Vector3Int fallback)
        {
            if (balance < 0) throw new ArgumentOutOfRangeException(nameof(balance));
            cells.Sort(CompareCells);
            var account = new Account
            {
                Id = _nextId++, Type = VoxelWaterAccountType.Reservoir,
                Balance = balance,
                PendingPosition = cells.Count > 0 ? cells[0].Position : fallback
            };
            account.Cells.AddRange(cells);
            for (int i = 0; i < cells.Count; i++)
            {
                if (_ownerByCell.ContainsKey(cells[i].Position))
                    throw new InvalidOperationException("Water cell has multiple storage owners.");
                _ownerByCell.Add(cells[i].Position, account.Id);
            }
            _accounts.Add(account.Id, account);
            _totalStoredUnits = checked(_totalStoredUnits + balance);
            EnforceCapacity(account);
        }

        private void CreatePending(Vector3Int position, long units)
        {
            if (units <= 0) return;
            var account = new Account
            {
                Id = _nextId++, Type = VoxelWaterAccountType.PendingOverflow,
                Balance = units, PendingPosition = position
            };
            _accounts.Add(account.Id, account);
            _pendingByPosition.TryGetValue(position, out long old);
            _pendingByPosition[position] = checked(old + units);
            _totalStoredUnits = checked(_totalStoredUnits + units);
        }

        private void EnforceCapacity(Account account)
        {
            if (account.Type == VoxelWaterAccountType.PendingOverflow) return;
            long capacity = GetMaximumCapacity(account);
            if (account.Balance <= capacity) return;
            long excess = account.Balance - capacity;
            account.Balance = capacity;
            _totalStoredUnits -= excess;
            account.Invalidate();
            CreatePending(account.PendingPosition, excess);
        }

        private void TryMovePending(Account pending, Vector3Int position)
        {
            if (pending.Balance <= 0 ||
                !_ownerByCell.TryGetValue(position, out int id) ||
                !_accounts.TryGetValue(id, out Account destination) ||
                destination.Type == VoxelWaterAccountType.PendingOverflow) return;
            long free = Math.Max(0L, GetMaximumCapacity(destination) - destination.Balance);
            long moved = Math.Min(free, pending.Balance);
            if (moved <= 0) return;
            destination.Balance = checked(destination.Balance + moved);
            destination.Invalidate();
            pending.Balance -= moved;
            long current = _pendingByPosition[pending.PendingPosition] - moved;
            if (current <= 0) _pendingByPosition.Remove(pending.PendingPosition);
            else _pendingByPosition[pending.PendingPosition] = current;
        }

        private void EnsureDistribution(Account account)
        {
            if (account.Distribution != null) return;
            var result = new Dictionary<Vector3Int, long>(account.Cells.Count);
            if (account.Cells.Count == 0 || account.Balance == 0)
            {
                for (int i = 0; i < account.Cells.Count; i++) result[account.Cells[i].Position] = 0;
                account.Distribution = result;
                return;
            }

            long target = Math.Min(account.Balance, GetMaximumCapacity(account));
            if (target == 0)
            {
                for (int i = 0; i < account.Cells.Count; i++) result[account.Cells[i].Position] = 0;
                account.Distribution = result;
                return;
            }

            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            for (int i = 0; i < account.Cells.Count; i++)
            {
                double y = account.Cells[i].Position.y;
                low = Math.Min(low, y);
                high = Math.Max(high, y + 1d);
            }
            for (int n = 0; n < 52; n++)
            {
                double mid = (low + high) * 0.5d;
                if (RawVolume(account, mid) < target) low = mid;
                else high = mid;
            }

            double surface = (low + high) * 0.5d;
            var allocations = new List<Allocation>(account.Cells.Count);
            long assigned = 0;
            for (int i = 0; i < account.Cells.Count; i++)
            {
                Cell cell = account.Cells[i];
                double raw = VoxelFluidGeometry.GetFreeVolumeFractionAtHeight(
                    cell.SolidType, cell.Shape, surface - cell.Position.y) * UnitsPerVoxel;
                long cap = GetCellCapacity(cell);
                long whole = Math.Max(0L, Math.Min(cap, (long)Math.Floor(raw)));
                allocations.Add(new Allocation
                {
                    Cell = cell, Amount = whole, Capacity = cap,
                    Remainder = raw - Math.Floor(raw)
                });
                assigned = checked(assigned + whole);
            }

            long remaining = target - assigned;
            allocations.Sort((a, b) =>
            {
                int compare = b.Remainder.CompareTo(a.Remainder);
                return compare != 0 ? compare : CompareCells(a.Cell, b.Cell);
            });
            for (int i = 0; i < allocations.Count && remaining > 0; i++)
            {
                Allocation a = allocations[i];
                long add = Math.Min(a.Capacity - a.Amount, remaining);
                a.Amount += add;
                remaining -= add;
            }
            for (int i = 0; i < allocations.Count; i++)
                result[allocations[i].Cell.Position] = allocations[i].Amount;
            if (remaining > 0)
                throw new InvalidOperationException("Could not allocate exact fixed-point reservoir volume.");
            account.Distribution = result;
        }

        private long GetMaximumCapacity(Account account)
        {
            if (account.CapacityCached) return account.MaximumCapacity;
            long total = 0;
            for (int i = 0; i < account.Cells.Count; i++)
                total = checked(total + GetCellCapacity(account.Cells[i]));
            account.MaximumCapacity = total;
            account.CapacityCached = true;
            return total;
        }

        private static long GetCellCapacity(Cell cell)
        {
            double fraction = VoxelFluidGeometry.GetFreeVolumeFractionAtHeight(
                cell.SolidType, cell.Shape, 1d);
            return Math.Max(0L, (long)Math.Round(
                fraction * UnitsPerVoxel, MidpointRounding.AwayFromZero));
        }

        private static double RawVolume(Account account, double surface)
        {
            double total = 0;
            for (int i = 0; i < account.Cells.Count; i++)
            {
                Cell c = account.Cells[i];
                total += VoxelFluidGeometry.GetFreeVolumeFractionAtHeight(
                    c.SolidType, c.Shape, surface - c.Position.y) * UnitsPerVoxel;
            }
            return total;
        }

        private static long ConvertLegacy(byte amount) =>
            (amount * UnitsPerVoxel + 127L) / 255L;

        private static int CompareCells(Cell a, Cell b)
        {
            int c = a.Position.y.CompareTo(b.Position.y);
            if (c != 0) return c;
            c = a.Position.z.CompareTo(b.Position.z);
            return c != 0 ? c : a.Position.x.CompareTo(b.Position.x);
        }

        private void AssertConserved()
        {
            if (!IsConserved)
                throw new InvalidOperationException(
                    "Water conservation audit failed: " + ConservationErrorUnits + " units.");
        }

        private void RefreshCounts()
        {
            int reservoirs = 0, pending = 0;
            foreach (Account a in _accounts.Values)
            {
                if (a.Type == VoxelWaterAccountType.PendingOverflow) pending++;
                else if (a.Type == VoxelWaterAccountType.Reservoir) reservoirs++;
            }
            ReservoirCount = reservoirs;
            PendingOverflowCount = pending;
        }
    }
}