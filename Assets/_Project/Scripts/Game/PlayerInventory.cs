using System;
using System.IO;
using UnityEngine;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    public enum ItemKind : byte
    {
        None = 0,
        StoneBlock = 1,
        DeepRockBlock = 2,
        DirtBlock = 3,
        GrassBlock = 4,
        SandBlock = 5,
        GravelBlock = 6,
        WoodBlock = 7,
        PlanksBlock = 8,
        BrickBlock = 9,
        FactoryFloorBlock = 10,
        FactoryWallBlock = 11,
        AlienChitinBlock = 12,
        OreVeinBlock = 13,
        DynamiteBlock = 14,
        Glock9mm = 15,
        Ammo9mm = 16,
        Gunpowder = 17,
        MetalIngot = 18,
        Stick = 19,
        InfiniteIronOreNodeBlock = 20,
        MinerBlock = 21,
        ConveyorBeltBlock = 22,
        StorageContainerBlock = 23,
        SmelterBlock = 24,
        WaterBucket = 25
    }

    [Serializable]
    public struct ItemStack
    {
        public ItemKind Item;
        public int Count;

        public bool IsEmpty => Item == ItemKind.None || Count <= 0;

        public ItemStack(ItemKind item, int count)
        {
            Item = count > 0 ? item : ItemKind.None;
            Count = Mathf.Max(0, count);
        }

        public static ItemStack Empty => new ItemStack(ItemKind.None, 0);
    }

    public static class ItemCatalog
    {
        public static int GetStackLimit(ItemKind item) =>
            item == ItemKind.Glock9mm || item == ItemKind.WaterBucket
                ? 1
                : (item == ItemKind.None ? 0 : 64);

        public static string GetDisplayName(ItemKind item)
        {
            switch (item)
            {
                case ItemKind.StoneBlock: return "Stone";
                case ItemKind.DeepRockBlock: return "Deep Rock";
                case ItemKind.DirtBlock: return "Dirt";
                case ItemKind.GrassBlock: return "Grass";
                case ItemKind.SandBlock: return "Sand";
                case ItemKind.GravelBlock: return "Gravel";
                case ItemKind.WoodBlock: return "Wood";
                case ItemKind.PlanksBlock: return "Planks";
                case ItemKind.BrickBlock: return "Brick";
                case ItemKind.FactoryFloorBlock: return "Factory Floor";
                case ItemKind.FactoryWallBlock: return "Factory Wall";
                case ItemKind.AlienChitinBlock: return "Alien Chitin";
                case ItemKind.OreVeinBlock: return "Ore Vein";
                case ItemKind.DynamiteBlock: return "Dynamite";
                case ItemKind.Glock9mm: return "9mm Pistol";
                case ItemKind.Ammo9mm: return "9mm Rounds";
                case ItemKind.Gunpowder: return "Gunpowder";
                case ItemKind.MetalIngot: return "Iron Ingot";
                case ItemKind.Stick: return "Stick";
                case ItemKind.InfiniteIronOreNodeBlock: return "Infinite Iron Ore Node";
                case ItemKind.MinerBlock: return "Miner";
                case ItemKind.ConveyorBeltBlock: return "Conveyor Belt";
                case ItemKind.StorageContainerBlock: return "Storage Container";
                case ItemKind.SmelterBlock: return "Smelter";
                case ItemKind.WaterBucket: return "Water Bucket";
                default: return "Empty";
            }
        }

        public static string GetShortName(ItemKind item)
        {
            switch (item)
            {
                case ItemKind.StoneBlock: return "ST";
                case ItemKind.DeepRockBlock: return "DR";
                case ItemKind.DirtBlock: return "DI";
                case ItemKind.GrassBlock: return "GR";
                case ItemKind.SandBlock: return "SA";
                case ItemKind.GravelBlock: return "GV";
                case ItemKind.WoodBlock: return "WD";
                case ItemKind.PlanksBlock: return "PL";
                case ItemKind.BrickBlock: return "BR";
                case ItemKind.FactoryFloorBlock: return "FF";
                case ItemKind.FactoryWallBlock: return "FW";
                case ItemKind.AlienChitinBlock: return "AC";
                case ItemKind.OreVeinBlock: return "OR";
                case ItemKind.DynamiteBlock: return "TNT";
                case ItemKind.Glock9mm: return "9MM";
                case ItemKind.Ammo9mm: return "AM";
                case ItemKind.Gunpowder: return "GP";
                case ItemKind.MetalIngot: return "FE";
                case ItemKind.Stick: return "SK";
                case ItemKind.InfiniteIronOreNodeBlock: return "IRON";
                case ItemKind.MinerBlock: return "MIN";
                case ItemKind.ConveyorBeltBlock: return "BELT";
                case ItemKind.StorageContainerBlock: return "BOX";
                case ItemKind.SmelterBlock: return "SMELT";
                case ItemKind.WaterBucket: return "WATER";
                default: return string.Empty;
            }
        }

        public static Color GetColor(ItemKind item)
        {
            switch (item)
            {
                case ItemKind.StoneBlock: return new Color(0.48f, 0.51f, 0.54f);
                case ItemKind.DeepRockBlock: return new Color(0.22f, 0.27f, 0.34f);
                case ItemKind.DirtBlock: return new Color(0.43f, 0.27f, 0.16f);
                case ItemKind.GrassBlock: return new Color(0.27f, 0.47f, 0.19f);
                case ItemKind.SandBlock: return new Color(0.77f, 0.68f, 0.43f);
                case ItemKind.GravelBlock: return new Color(0.57f, 0.56f, 0.52f);
                case ItemKind.WoodBlock: return new Color(0.43f, 0.28f, 0.15f);
                case ItemKind.PlanksBlock: return new Color(0.64f, 0.43f, 0.23f);
                case ItemKind.BrickBlock: return new Color(0.56f, 0.29f, 0.23f);
                case ItemKind.FactoryFloorBlock: return new Color(0.38f, 0.43f, 0.48f);
                case ItemKind.FactoryWallBlock: return new Color(0.28f, 0.34f, 0.40f);
                case ItemKind.AlienChitinBlock: return new Color(0.45f, 0.25f, 0.37f);
                case ItemKind.OreVeinBlock: return new Color(0.72f, 0.55f, 0.27f);
                case ItemKind.DynamiteBlock: return new Color(0.78f, 0.13f, 0.10f);
                case ItemKind.Glock9mm: return new Color(0.15f, 0.17f, 0.19f);
                case ItemKind.Ammo9mm: return new Color(0.74f, 0.65f, 0.35f);
                case ItemKind.Gunpowder: return new Color(0.25f, 0.24f, 0.26f);
                case ItemKind.MetalIngot: return new Color(0.60f, 0.65f, 0.69f);
                case ItemKind.Stick: return new Color(0.61f, 0.41f, 0.23f);
                case ItemKind.InfiniteIronOreNodeBlock: return new Color(0.30f, 0.33f, 0.34f);
                case ItemKind.MinerBlock: return new Color(0.35f, 0.40f, 0.44f);
                case ItemKind.ConveyorBeltBlock: return new Color(0.10f, 0.12f, 0.13f);
                case ItemKind.StorageContainerBlock: return new Color(0.32f, 0.39f, 0.42f);
                case ItemKind.SmelterBlock: return new Color(0.38f, 0.30f, 0.25f);
                case ItemKind.WaterBucket: return new Color(0.18f, 0.55f, 0.72f);
                default: return Color.clear;
            }
        }

        public static bool TryGetVoxelType(ItemKind item, out VoxelType voxel)
        {
            switch (item)
            {
                case ItemKind.StoneBlock: voxel = VoxelType.NaturalStone; return true;
                case ItemKind.DeepRockBlock: voxel = VoxelType.DeepRock; return true;
                case ItemKind.DirtBlock: voxel = VoxelType.Dirt; return true;
                case ItemKind.GrassBlock: voxel = VoxelType.Grass; return true;
                case ItemKind.SandBlock: voxel = VoxelType.Sand; return true;
                case ItemKind.GravelBlock: voxel = VoxelType.Gravel; return true;
                case ItemKind.WoodBlock: voxel = VoxelType.Wood; return true;
                case ItemKind.PlanksBlock: voxel = VoxelType.Planks; return true;
                case ItemKind.BrickBlock: voxel = VoxelType.Brick; return true;
                case ItemKind.FactoryFloorBlock: voxel = VoxelType.FactoryFloor; return true;
                case ItemKind.FactoryWallBlock: voxel = VoxelType.FactoryWall; return true;
                case ItemKind.AlienChitinBlock: voxel = VoxelType.AlienChitin; return true;
                case ItemKind.OreVeinBlock: voxel = VoxelType.OreVein; return true;
                case ItemKind.DynamiteBlock: voxel = VoxelType.Dynamite; return true;
                case ItemKind.InfiniteIronOreNodeBlock: voxel = VoxelType.InfiniteIronOreNode; return true;
                case ItemKind.MinerBlock: voxel = VoxelType.Miner; return true;
                case ItemKind.ConveyorBeltBlock: voxel = VoxelType.ConveyorBelt; return true;
                case ItemKind.StorageContainerBlock: voxel = VoxelType.StorageContainer; return true;
                case ItemKind.SmelterBlock: voxel = VoxelType.Smelter; return true;
                default: voxel = VoxelType.Air; return false;
            }
        }

        public static bool TryGetItemForVoxel(VoxelType voxel, out ItemKind item)
        {
            switch (voxel)
            {
                case VoxelType.NaturalStone: item = ItemKind.StoneBlock; return true;
                case VoxelType.DeepRock: item = ItemKind.DeepRockBlock; return true;
                case VoxelType.Dirt: item = ItemKind.DirtBlock; return true;
                case VoxelType.Grass: item = ItemKind.GrassBlock; return true;
                case VoxelType.Sand: item = ItemKind.SandBlock; return true;
                case VoxelType.Gravel: item = ItemKind.GravelBlock; return true;
                case VoxelType.Wood: item = ItemKind.WoodBlock; return true;
                case VoxelType.Planks: item = ItemKind.PlanksBlock; return true;
                case VoxelType.Brick: item = ItemKind.BrickBlock; return true;
                case VoxelType.FactoryFloor: item = ItemKind.FactoryFloorBlock; return true;
                case VoxelType.FactoryWall: item = ItemKind.FactoryWallBlock; return true;
                case VoxelType.AlienChitin: item = ItemKind.AlienChitinBlock; return true;
                case VoxelType.OreVein: item = ItemKind.OreVeinBlock; return true;
                case VoxelType.Dynamite: item = ItemKind.DynamiteBlock; return true;
                case VoxelType.InfiniteIronOreNode: item = ItemKind.InfiniteIronOreNodeBlock; return true;
                case VoxelType.Miner: item = ItemKind.MinerBlock; return true;
                case VoxelType.ConveyorBelt: item = ItemKind.ConveyorBeltBlock; return true;
                case VoxelType.StorageContainer: item = ItemKind.StorageContainerBlock; return true;
                case VoxelType.Smelter: item = ItemKind.SmelterBlock; return true;
                default: item = ItemKind.None; return false;
            }
        }
    }

    /// <summary>
    /// Player inventory data: 27 storage slots, 9 hotbar slots, cursor stack, and a 2x2
    /// crafting grid. The inventory is saved beside the current world's chunk snapshots.
    /// </summary>
    public sealed class PlayerInventory : MonoBehaviour
    {
        public const int StorageSlotCount = 27;
        public const int HotbarSlotCount = 9;
        public const int TotalSlotCount = StorageSlotCount + HotbarSlotCount;
        public const int HotbarStartIndex = StorageSlotCount;

        private const int SaveVersion = 4;
        private readonly ItemStack[] _slots = new ItemStack[TotalSlotCount];
        private readonly ItemStack[] _crafting = new ItemStack[4];

        [Serializable]
        private sealed class SaveData
        {
            public int version = SaveVersion;
            public ItemStack[] slots;
            public ItemStack[] crafting;
            public ItemStack cursor;
            public int selectedHotbar;
        }

        private string _savePath;
        private ItemStack _cursorStack;
        private bool _initialized;
        private float _autosaveTimer = 20f;

        public event Action Changed;

        public int SelectedHotbarIndex { get; private set; }
        public ItemStack CursorStack => _cursorStack;
        public ItemStack SelectedStack => _slots[HotbarStartIndex + SelectedHotbarIndex];
        public ItemKind SelectedItem => SelectedStack.IsEmpty ? ItemKind.None : SelectedStack.Item;

        public void Initialize(VoxelWorldManager world)
        {
            if (_initialized)
                return;

            _initialized = true;
            _autosaveTimer = 20f;
            if (world != null && !string.IsNullOrEmpty(world.SaveDirectory))
                _savePath = Path.Combine(world.SaveDirectory, "player_inventory.json");

            if (!TryLoad())
                GiveStarterInventory();

            Changed?.Invoke();
        }

        public ItemStack GetInventorySlot(int index) =>
            (uint)index < TotalSlotCount ? _slots[index] : ItemStack.Empty;

        public ItemStack GetCraftingSlot(int index) =>
            (uint)index < _crafting.Length ? _crafting[index] : ItemStack.Empty;

        public void SetInventorySlot(int index, ItemStack stack)
        {
            if ((uint)index >= TotalSlotCount)
                return;

            _slots[index] = Normalize(stack);
            Changed?.Invoke();
        }

        public void SetCraftingSlot(int index, ItemStack stack)
        {
            if ((uint)index >= _crafting.Length)
                return;

            _crafting[index] = Normalize(stack);
            Changed?.Invoke();
        }

        public void SetCursorStack(ItemStack stack)
        {
            _cursorStack = Normalize(stack);
            Changed?.Invoke();
        }

        public void SelectHotbar(int index)
        {
            SelectedHotbarIndex = Mathf.Clamp(index, 0, HotbarSlotCount - 1);
        }

        public void CycleHotbar(int direction)
        {
            int next = SelectedHotbarIndex + direction;
            if (next < 0) next = HotbarSlotCount - 1;
            if (next >= HotbarSlotCount) next = 0;
            SelectedHotbarIndex = next;
        }

        public int CountItem(ItemKind item)
        {
            int count = 0;
            for (int i = 0; i < _slots.Length; i++)
                if (_slots[i].Item == item)
                    count += _slots[i].Count;
            return count;
        }

        /// <summary>Returns the number of items that did not fit.</summary>
        public int AddItem(ItemKind item, int amount)
        {
            if (item == ItemKind.None || amount <= 0)
                return Mathf.Max(0, amount);

            int remaining = amount;
            int limit = ItemCatalog.GetStackLimit(item);

            for (int i = 0; i < _slots.Length && remaining > 0; i++)
            {
                if (_slots[i].Item != item || _slots[i].Count >= limit)
                    continue;

                int moved = Mathf.Min(remaining, limit - _slots[i].Count);
                _slots[i].Count += moved;
                remaining -= moved;
            }

            for (int i = 0; i < _slots.Length && remaining > 0; i++)
            {
                if (!_slots[i].IsEmpty)
                    continue;

                int moved = Mathf.Min(remaining, limit);
                _slots[i] = new ItemStack(item, moved);
                remaining -= moved;
            }

            if (remaining != amount)
                Changed?.Invoke();

            return remaining;
        }

        public bool CanAddItem(ItemKind item, int amount)
        {
            if (item == ItemKind.None || amount <= 0)
                return false;

            int remaining = amount;
            int limit = ItemCatalog.GetStackLimit(item);

            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Item == item)
                    remaining -= Mathf.Max(0, limit - _slots[i].Count);
                else if (_slots[i].IsEmpty)
                    remaining -= limit;

                if (remaining <= 0)
                    return true;
            }

            return false;
        }

        public bool TryConsume(ItemKind item, int amount)
        {
            if (item == ItemKind.None || amount <= 0 || CountItem(item) < amount)
                return false;

            int remaining = amount;
            for (int i = 0; i < _slots.Length && remaining > 0; i++)
            {
                if (_slots[i].Item != item)
                    continue;

                int removed = Mathf.Min(remaining, _slots[i].Count);
                _slots[i].Count -= removed;
                remaining -= removed;
                if (_slots[i].Count <= 0)
                    _slots[i] = ItemStack.Empty;
            }

            Changed?.Invoke();
            return true;
        }

        public bool TryConsumeSelected(int amount)
        {
            int index = HotbarStartIndex + SelectedHotbarIndex;
            if (amount <= 0 || _slots[index].IsEmpty || _slots[index].Count < amount)
                return false;

            _slots[index].Count -= amount;
            if (_slots[index].Count <= 0)
                _slots[index] = ItemStack.Empty;

            Changed?.Invoke();
            return true;
        }

        public ItemStack TakeFromSelected(int amount)
        {
            int index = HotbarStartIndex + SelectedHotbarIndex;
            if (amount <= 0 || _slots[index].IsEmpty)
                return ItemStack.Empty;

            int removed = Mathf.Min(amount, _slots[index].Count);
            ItemStack result = new ItemStack(_slots[index].Item, removed);
            _slots[index].Count -= removed;
            if (_slots[index].Count <= 0)
                _slots[index] = ItemStack.Empty;

            Changed?.Invoke();
            return result;
        }

        public void ClickInventorySlot(int index, bool rightClick)
        {
            if ((uint)index >= TotalSlotCount)
                return;

            ApplyClick(ref _slots[index], rightClick);
            Changed?.Invoke();
        }

        public void ClickCraftingSlot(int index, bool rightClick)
        {
            if ((uint)index >= _crafting.Length)
                return;

            ApplyClick(ref _crafting[index], rightClick);
            Changed?.Invoke();
        }

        public void QuickMoveInventorySlot(int index)
        {
            if ((uint)index >= TotalSlotCount || _slots[index].IsEmpty)
                return;

            int destinationStart = index < HotbarStartIndex ? HotbarStartIndex : 0;
            int destinationEnd = index < HotbarStartIndex ? TotalSlotCount : HotbarStartIndex;
            MoveIntoRange(ref _slots[index], destinationStart, destinationEnd);
            Changed?.Invoke();
        }

        public void MoveCraftingSlotToInventory(int index)
        {
            if ((uint)index >= _crafting.Length || _crafting[index].IsEmpty)
                return;

            MoveIntoRange(ref _crafting[index], 0, TotalSlotCount);
            Changed?.Invoke();
        }

        public bool TryCraft(bool shiftCraft)
        {
            bool craftedAny = false;
            int limit = shiftCraft ? 64 : 1;
            for (int craft = 0; craft < limit; craft++)
            {
                if (!CraftingRecipeBook.TryMatch(_crafting, out ItemStack output, out int[] consume))
                    break;
                if (!CanAddItem(output.Item, output.Count))
                    break;

                for (int i = 0; i < _crafting.Length; i++)
                {
                    _crafting[i].Count -= consume[i];
                    if (_crafting[i].Count <= 0)
                        _crafting[i] = ItemStack.Empty;
                }

                AddItem(output.Item, output.Count);
                craftedAny = true;
            }

            if (craftedAny)
                Changed?.Invoke();

            return craftedAny;
        }

        public bool TryGetCraftingResult(out ItemStack output)
        {
            if (CraftingRecipeBook.TryMatch(_crafting, out output, out _))
                return true;

            output = ItemStack.Empty;
            return false;
        }

        public int ReturnCursorToInventory()
        {
            if (_cursorStack.IsEmpty)
                return 0;

            int remaining = AddItem(_cursorStack.Item, _cursorStack.Count);
            if (remaining <= 0)
                _cursorStack = ItemStack.Empty;
            else
                _cursorStack = new ItemStack(_cursorStack.Item, remaining);

            Changed?.Invoke();
            return remaining;
        }

        private void Update()
        {
            if (!_initialized || string.IsNullOrEmpty(_savePath))
                return;

            _autosaveTimer -= Time.unscaledDeltaTime;
            if (_autosaveTimer <= 0f)
            {
                SaveNow();
                _autosaveTimer = 20f;
            }
        }

        public void SaveNow()
        {
            if (string.IsNullOrEmpty(_savePath))
                return;

            try
            {
                string directory = Path.GetDirectoryName(_savePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                var data = new SaveData
                {
                    slots = (ItemStack[])_slots.Clone(),
                    crafting = (ItemStack[])_crafting.Clone(),
                    cursor = _cursorStack,
                    selectedHotbar = SelectedHotbarIndex
                };

                string temporaryPath = _savePath + ".tmp";
                File.WriteAllText(temporaryPath, JsonUtility.ToJson(data, true));
                if (File.Exists(_savePath))
                {
                    try
                    {
                        File.Replace(temporaryPath, _savePath, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        ReplaceWithMove(temporaryPath, _savePath);
                    }
                    catch (IOException)
                    {
                        ReplaceWithMove(temporaryPath, _savePath);
                    }
                }
                else
                {
                    File.Move(temporaryPath, _savePath);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Project Reclaim: inventory save failed: " + exception.Message, this);
            }
        }

        private static void ReplaceWithMove(string temporaryPath, string path)
        {
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temporaryPath, path);
        }

        private bool TryLoad()
        {
            if (string.IsNullOrEmpty(_savePath) || !File.Exists(_savePath))
                return false;

            try
            {
                SaveData data = JsonUtility.FromJson<SaveData>(File.ReadAllText(_savePath));
                if (data == null || data.version < 1 || data.version > SaveVersion ||
                    data.slots == null || data.slots.Length != TotalSlotCount)
                    return false;

                Array.Copy(data.slots, _slots, TotalSlotCount);
                if (data.crafting != null && data.crafting.Length == _crafting.Length)
                    Array.Copy(data.crafting, _crafting, _crafting.Length);

                for (int i = 0; i < _slots.Length; i++)
                    _slots[i] = Normalize(_slots[i]);
                for (int i = 0; i < _crafting.Length; i++)
                    _crafting[i] = Normalize(_crafting[i]);

                _cursorStack = Normalize(data.cursor);
                SelectedHotbarIndex = Mathf.Clamp(data.selectedHotbar, 0, HotbarSlotCount - 1);

                // Version 1 saves predate the factory block set. Preserve the player's
                // current inventory and grant a one-time starter factory kit.
                if (data.version < 2)
                {
                    GiveFactoryStarterInventory();
                    SaveNow();
                }
                if (data.version < 3)
                {
                    AddItem(ItemKind.SmelterBlock, 2);
                    SaveNow();
                }
                if (data.version < 4)
                {
                    int remaining = AddItem(ItemKind.WaterBucket, 1);
                    if (remaining > 0)
                    {
                        DroppedItemPickup.Spawn(
                            ItemKind.WaterBucket, remaining,
                            transform.position + Vector3.up, Vector3.up);
                    }
                    SaveNow();
                }

                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Project Reclaim: inventory load failed; starting with a starter kit. " +
                                 exception.Message, this);
                return false;
            }
        }

        private void GiveStarterInventory()
        {
            SetInventorySlot(HotbarStartIndex + 0, new ItemStack(ItemKind.StoneBlock, 64));
            SetInventorySlot(HotbarStartIndex + 1, new ItemStack(ItemKind.DirtBlock, 64));
            SetInventorySlot(HotbarStartIndex + 2, new ItemStack(ItemKind.GrassBlock, 64));
            SetInventorySlot(HotbarStartIndex + 3, new ItemStack(ItemKind.WoodBlock, 32));
            SetInventorySlot(HotbarStartIndex + 4, new ItemStack(ItemKind.PlanksBlock, 64));
            SetInventorySlot(HotbarStartIndex + 5, new ItemStack(ItemKind.FactoryFloorBlock, 64));
            SetInventorySlot(HotbarStartIndex + 6, new ItemStack(ItemKind.BrickBlock, 64));
            SetInventorySlot(HotbarStartIndex + 7, new ItemStack(ItemKind.DynamiteBlock, 8));
            SetInventorySlot(HotbarStartIndex + 8, new ItemStack(ItemKind.Glock9mm, 1));

            AddItem(ItemKind.DeepRockBlock, 32);
            AddItem(ItemKind.SandBlock, 32);
            AddItem(ItemKind.GravelBlock, 32);
            AddItem(ItemKind.FactoryWallBlock, 32);
            AddItem(ItemKind.AlienChitinBlock, 16);
            AddItem(ItemKind.OreVeinBlock, 16);
            AddItem(ItemKind.Ammo9mm, 90);
            AddItem(ItemKind.Gunpowder, 24);
            AddItem(ItemKind.MetalIngot, 24);
            AddItem(ItemKind.InfiniteIronOreNodeBlock, 4);
            AddItem(ItemKind.MinerBlock, 4);
            AddItem(ItemKind.ConveyorBeltBlock, 24);
            AddItem(ItemKind.StorageContainerBlock, 4);
            AddItem(ItemKind.SmelterBlock, 2);
            AddItem(ItemKind.WaterBucket, 1);
        }

        private void GiveFactoryStarterInventory()
        {
            AddItem(ItemKind.InfiniteIronOreNodeBlock, 2);
            AddItem(ItemKind.MinerBlock, 2);
            AddItem(ItemKind.ConveyorBeltBlock, 16);
            AddItem(ItemKind.StorageContainerBlock, 2);
        }

        private static ItemStack Normalize(ItemStack stack)
        {
            if (stack.Count <= 0 || stack.Item == ItemKind.None)
                return ItemStack.Empty;

            stack.Count = Mathf.Min(stack.Count, ItemCatalog.GetStackLimit(stack.Item));
            return stack;
        }

        private void ApplyClick(ref ItemStack slot, bool rightClick)
        {
            if (_cursorStack.IsEmpty)
            {
                if (slot.IsEmpty)
                    return;

                int take = rightClick ? (slot.Count + 1) / 2 : slot.Count;
                _cursorStack = new ItemStack(slot.Item, take);
                slot.Count -= take;
                if (slot.Count <= 0)
                    slot = ItemStack.Empty;
                return;
            }

            if (slot.IsEmpty)
            {
                int put = rightClick ? 1 : _cursorStack.Count;
                slot = new ItemStack(_cursorStack.Item, put);
                _cursorStack.Count -= put;
                if (_cursorStack.Count <= 0)
                    _cursorStack = ItemStack.Empty;
                return;
            }

            if (slot.Item == _cursorStack.Item)
            {
                int capacity = ItemCatalog.GetStackLimit(slot.Item) - slot.Count;
                int put = Mathf.Min(capacity, rightClick ? 1 : _cursorStack.Count);
                if (put > 0)
                {
                    slot.Count += put;
                    _cursorStack.Count -= put;
                    if (_cursorStack.Count <= 0)
                        _cursorStack = ItemStack.Empty;
                }
                return;
            }

            if (!rightClick)
            {
                ItemStack oldSlot = slot;
                slot = _cursorStack;
                _cursorStack = oldSlot;
            }
        }

        private void MoveIntoRange(ref ItemStack source, int start, int end)
        {
            if (source.IsEmpty)
                return;

            int limit = ItemCatalog.GetStackLimit(source.Item);
            for (int i = start; i < end && source.Count > 0; i++)
            {
                if (_slots[i].Item != source.Item || _slots[i].Count >= limit)
                    continue;

                int moved = Mathf.Min(source.Count, limit - _slots[i].Count);
                _slots[i].Count += moved;
                source.Count -= moved;
            }

            for (int i = start; i < end && source.Count > 0; i++)
            {
                if (!_slots[i].IsEmpty)
                    continue;

                int moved = Mathf.Min(source.Count, limit);
                _slots[i] = new ItemStack(source.Item, moved);
                source.Count -= moved;
            }

            if (source.Count <= 0)
                source = ItemStack.Empty;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
                SaveNow();
        }

        private void OnApplicationQuit()
        {
            SaveNow();
        }

        private void OnDisable()
        {
            SaveNow();
        }
    }
}
