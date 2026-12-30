using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Reclaim.FactorySim;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    /// <summary>
    /// Unity bridge for the pure FactorySim network. Machine orientation, conveyor buffers,
    /// miner cooldowns, and container contents persist independently of chunk mesh objects.
    /// </summary>
    public sealed class FactoryGridController : MonoBehaviour
    {
        private const int SaveVersion = 1;

        [Serializable]
        private sealed class FactorySaveData
        {
            public int version = SaveVersion;
            public FactorySaveEntry[] buildings;
        }

        [Serializable]
        private sealed class FactorySaveEntry
        {
            public int x;
            public int y;
            public int z;
            public int type;
            public int facing;
            public int storedIronOre;
            public int bufferedItem;
            public int bufferCount;
            public int productionCooldownTicks;
        }

        private readonly Dictionary<GridPos3D, GameObject> _visuals =
            new Dictionary<GridPos3D, GameObject>();
        private readonly List<GridPos3D> _visualRemoval = new List<GridPos3D>();
        private readonly HashSet<GridPos3D> _chunkMachines = new HashSet<GridPos3D>();

        private VoxelWorldManager _world;
        private FactorySimulation _simulation;
        private string _savePath;
        private float _tickAccumulator;
        private float _saveTimer;
        private Material _machineMaterial;
        private Material _darkMaterial;
        private Material _accentMaterial;
        private Material _ironMaterial;
        private Material _beltMaterial;
        private GUIStyle _statusStyle;

        public CardinalDir SelectedFacing { get; private set; } = CardinalDir.North;
        public int BuildingCount => _simulation != null ? _simulation.BuildingCount : 0;
        public int StoredIronOre => _simulation != null ? _simulation.GetTotalStoredIronOre() : 0;
        public bool IsInitialized => _simulation != null;

        public void Initialize(VoxelWorldManager world)
        {
            if (_simulation != null)
                return;

            _world = world;
            _simulation = new FactorySimulation();
            if (_world == null)
                return;

            _savePath = Path.Combine(_world.SaveDirectory, "factory_buildings.json");
            CreateMaterials();
            LoadNow();

            _world.ChunkLoaded += OnChunkLoaded;
            _world.ChunkUnloading += OnChunkUnloading;
            _world.VoxelChanged += OnVoxelChanged;
        }

        public void RotateSelectedFacing()
        {
            SelectedFacing = CardinalDirections.RotateClockwise(SelectedFacing);
        }

        public bool TryPlaceFactoryBlock(
            Vector3Int position, VoxelType voxelType, CardinalDir facing)
        {
            if (_world == null || _simulation == null ||
                _world.GetVoxel(position) != VoxelType.Air ||
                !TryGetBuildingType(voxelType, out BuildingType buildingType))
                return false;

            GridPos3D gridPosition = ToGridPosition(position);
            if (!_simulation.TryPlace(gridPosition, buildingType, facing))
                return false;

            if (!_world.TrySetVoxel(position, voxelType))
            {
                _simulation.Remove(gridPosition);
                return false;
            }

            CreateVisualIfLoaded(gridPosition);
            _world.SaveNow();
            SaveNow();
            return true;
        }

        public bool IsFactoryItem(ItemKind item) =>
            ItemCatalog.TryGetVoxelType(item, out VoxelType voxel) &&
            TryGetBuildingType(voxel, out _);

        public static bool TryGetBuildingType(VoxelType voxel, out BuildingType building)
        {
            switch (voxel)
            {
                case VoxelType.InfiniteIronOreNode:
                    building = BuildingType.InfiniteIronOreNode;
                    return true;
                case VoxelType.Miner:
                    building = BuildingType.Miner;
                    return true;
                case VoxelType.ConveyorBelt:
                    building = BuildingType.ConveyorBelt;
                    return true;
                case VoxelType.StorageContainer:
                    building = BuildingType.StorageContainer;
                    return true;
                default:
                    building = default;
                    return false;
            }
        }

        public static bool TryGetVoxelType(BuildingType building, out VoxelType voxel)
        {
            switch (building)
            {
                case BuildingType.InfiniteIronOreNode:
                    voxel = VoxelType.InfiniteIronOreNode;
                    return true;
                case BuildingType.Miner:
                    voxel = VoxelType.Miner;
                    return true;
                case BuildingType.ConveyorBelt:
                    voxel = VoxelType.ConveyorBelt;
                    return true;
                case BuildingType.StorageContainer:
                    voxel = VoxelType.StorageContainer;
                    return true;
                default:
                    voxel = VoxelType.Air;
                    return false;
            }
        }

        public static GridPos3D ToGridPosition(Vector3Int position) =>
            new GridPos3D(position.x, position.y, position.z);

        private void Update()
        {
            if (_simulation == null)
                return;

            _tickAccumulator += Time.deltaTime;
            int catchUpTicks = 0;
            while (_tickAccumulator >= FactoryConstants.TickIntervalSeconds && catchUpTicks < 8)
            {
                _tickAccumulator -= FactoryConstants.TickIntervalSeconds;
                _simulation.Tick();
                catchUpTicks++;
            }

            SyncConveyorCargoVisuals();

            _saveTimer += Time.unscaledDeltaTime;
            if (_saveTimer >= 20f)
            {
                SaveNow();
                _saveTimer = 0f;
            }
        }

        private void SyncConveyorCargoVisuals()
        {
            FactoryMachine[] machines = _simulation.GetBuildingsSnapshot();
            for (int i = 0; i < machines.Length; i++)
            {
                FactoryMachine machine = machines[i];
                if (machine.Type != BuildingType.ConveyorBelt ||
                    !_visuals.TryGetValue(machine.Position, out GameObject beltRoot) ||
                    beltRoot == null)
                    continue;

                Transform cargo = beltRoot.transform.Find("IronOreCargo");
                if (machine.BufferCount > 0)
                {
                    if (cargo == null)
                    {
                        GameObject ore = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        ore.name = "IronOreCargo";
                        ore.transform.SetParent(beltRoot.transform, false);
                        ore.transform.localPosition = new Vector3(0f, -0.005f, 0f);
                        ore.transform.localScale = new Vector3(0.24f, 0.17f, 0.24f);
                        ore.transform.localRotation = Quaternion.Euler(12f, 18f, 7f);

                        Collider collider = ore.GetComponent<Collider>();
                        if (collider != null)
                        {
                            collider.enabled = false;
                            Destroy(collider);
                        }

                        Renderer renderer = ore.GetComponent<Renderer>();
                        renderer.sharedMaterial = _ironMaterial;
                        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        renderer.receiveShadows = false;
                    }
                }
                else if (cargo != null)
                {
                    Destroy(cargo.gameObject);
                }
            }
        }

        private void OnChunkLoaded(ChunkData chunk)
        {
            if (chunk == null || _simulation == null)
                return;

            _chunkMachines.Clear();
            Vector3Int origin = chunk.WorldOrigin;

            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                VoxelType voxel = chunk.Get(x, y, z);
                if (!TryGetBuildingType(voxel, out BuildingType type))
                    continue;

                GridPos3D position = ToGridPosition(origin + new Vector3Int(x, y, z));
                _chunkMachines.Add(position);

                if (_simulation.TryGet(position, out FactoryMachine existing) && existing.Type != type)
                    _simulation.Remove(position);

                if (!_simulation.TryGet(position, out _))
                    _simulation.TryPlace(position, type, CardinalDir.North);

                CreateVisualIfLoaded(position);
            }

            // Remove saved machine state for cells that are now empty/non-factory. This
            // handles a block destroyed while its chunk was unloaded in an earlier session.
            FactoryMachine[] snapshot = _simulation.GetBuildingsSnapshot();
            for (int i = 0; i < snapshot.Length; i++)
            {
                GridPos3D position = snapshot[i].Position;
                if (!BelongsToChunk(position, chunk.Coordinate))
                    continue;

                if (!_chunkMachines.Contains(position))
                {
                    _simulation.Remove(position);
                    DestroyVisual(position);
                }
            }
        }

        private void OnChunkUnloading(ChunkData chunk)
        {
            if (chunk == null)
                return;

            _visualRemoval.Clear();
            foreach (KeyValuePair<GridPos3D, GameObject> pair in _visuals)
            {
                if (BelongsToChunk(pair.Key, chunk.Coordinate))
                    _visualRemoval.Add(pair.Key);
            }

            for (int i = 0; i < _visualRemoval.Count; i++)
                DestroyVisual(_visualRemoval[i]);
        }

        private void OnVoxelChanged(Vector3Int position, VoxelType previous, VoxelType current)
        {
            GridPos3D key = ToGridPosition(position);
            bool wasFactory = TryGetBuildingType(previous, out _);
            bool isFactory = TryGetBuildingType(current, out BuildingType currentBuilding);

            if (wasFactory && (!isFactory || previous != current))
            {
                _simulation.Remove(key);
                DestroyVisual(key);
                _world.SaveNow();
                SaveNow();
            }

            if (isFactory && !_simulation.TryGet(key, out _))
            {
                _simulation.TryPlace(key, currentBuilding, CardinalDir.North);
                CreateVisualIfLoaded(key);
                _world.SaveNow();
                SaveNow();
            }
        }

        private void CreateVisualIfLoaded(GridPos3D position)
        {
            if (_visuals.ContainsKey(position) || _world == null ||
                !_simulation.TryGet(position, out FactoryMachine machine))
                return;

            Vector3Int worldPosition = new Vector3Int(position.X, position.Y, position.Z);
            if (!_world.IsChunkLoadedAt(worldPosition) ||
                _world.GetVoxel(worldPosition) == VoxelType.Air)
                return;

            var root = new GameObject("Factory_" + machine.Type + "_" +
                                      position.X + "_" + position.Y + "_" + position.Z);
            root.transform.position = new Vector3(position.X + 0.5f, position.Y + 0.5f, position.Z + 0.5f);
            root.transform.rotation = Quaternion.Euler(
                0f, CardinalDirections.ToYawDegrees(machine.Facing), 0f);

            switch (machine.Type)
            {
                case BuildingType.InfiniteIronOreNode:
                    BuildOreNode(root.transform);
                    break;
                case BuildingType.Miner:
                    BuildMiner(root.transform);
                    break;
                case BuildingType.ConveyorBelt:
                    BuildConveyor(root.transform);
                    break;
                case BuildingType.StorageContainer:
                    BuildStorageContainer(root.transform);
                    break;
            }

            _visuals.Add(position, root);
        }

        private void BuildOreNode(Transform root)
        {
            AddCube(root, "Ore seam cap", new Vector3(0f, 0.06f, 0f),
                new Vector3(0.82f, 0.72f, 0.82f), _machineMaterial);
            AddCube(root, "Iron seam 1", new Vector3(-0.20f, 0.20f, -0.18f),
                new Vector3(0.26f, 0.14f, 0.25f), _ironMaterial);
            AddCube(root, "Iron seam 2", new Vector3(0.18f, -0.03f, 0.17f),
                new Vector3(0.30f, 0.16f, 0.27f), _ironMaterial);
            AddCube(root, "Iron seam 3", new Vector3(0.12f, 0.28f, -0.20f),
                new Vector3(0.18f, 0.12f, 0.20f), _ironMaterial);
        }

        private void BuildMiner(Transform root)
        {
            AddCube(root, "Miner housing", new Vector3(0f, 0.03f, 0f),
                new Vector3(0.72f, 0.72f, 0.66f), _machineMaterial);
            AddCube(root, "Miner top", new Vector3(0f, 0.39f, 0f),
                new Vector3(0.48f, 0.08f, 0.46f), _darkMaterial);

            // Input is behind the miner; output is in its forward/facing direction.
            AddCube(root, "Input port", new Vector3(0f, 0f, -0.43f),
                new Vector3(0.38f, 0.28f, 0.16f), _accentMaterial);
            AddCube(root, "Output chute", new Vector3(0f, -0.13f, 0.42f),
                new Vector3(0.44f, 0.22f, 0.19f), _ironMaterial);
            AddCube(root, "Status panel", new Vector3(0f, 0.10f, 0.02f),
                new Vector3(0.27f, 0.20f, 0.035f), _darkMaterial);
        }

        private void BuildConveyor(Transform root)
        {
            AddCube(root, "Conveyor frame", new Vector3(0f, -0.24f, 0f),
                new Vector3(0.94f, 0.16f, 0.94f), _machineMaterial);
            AddCube(root, "Belt surface", new Vector3(0f, -0.13f, 0f),
                new Vector3(0.78f, 0.06f, 0.80f), _beltMaterial);

            for (int i = -1; i <= 1; i++)
            {
                AddCube(root, "Belt roller", new Vector3(0f, -0.08f, i * 0.29f),
                    new Vector3(0.80f, 0.075f, 0.08f), _darkMaterial);
            }

            AddCube(root, "Direction marker", new Vector3(0f, -0.045f, 0.03f),
                new Vector3(0.20f, 0.025f, 0.30f), _accentMaterial);
            AddCube(root, "Direction tip", new Vector3(0f, -0.03f, 0.25f),
                new Vector3(0.32f, 0.03f, 0.10f), _accentMaterial);
        }

        private void BuildStorageContainer(Transform root)
        {
            AddCube(root, "Storage body", new Vector3(0f, 0.02f, 0f),
                new Vector3(0.80f, 0.78f, 0.80f), _machineMaterial);
            AddCube(root, "Storage lid", new Vector3(0f, 0.43f, 0f),
                new Vector3(0.88f, 0.08f, 0.88f), _darkMaterial);
            AddCube(root, "Storage label", new Vector3(0f, 0.02f, 0.414f),
                new Vector3(0.42f, 0.23f, 0.025f), _ironMaterial);

            // Rear panel is the input. Front hatch is deliberately capped (output disabled).
            AddCube(root, "Storage input", new Vector3(0f, -0.04f, -0.425f),
                new Vector3(0.36f, 0.26f, 0.07f), _accentMaterial);
            AddCube(root, "Output cap", new Vector3(0f, -0.04f, 0.425f),
                new Vector3(0.34f, 0.22f, 0.05f), _beltMaterial);
        }

        private static void AddCube(
            Transform parent, string partName, Vector3 localPosition, Vector3 localScale,
            Material material)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = partName;
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;

            Collider collider = part.GetComponent<Collider>();
            if (collider != null)
                Destroy(collider);

            Renderer renderer = part.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            renderer.receiveShadows = true;
        }

        private void CreateMaterials()
        {
            _machineMaterial = CreateMaterial("Factory Housing", new Color(0.27f, 0.32f, 0.36f));
            _darkMaterial = CreateMaterial("Factory Dark Metal", new Color(0.08f, 0.10f, 0.12f));
            _accentMaterial = CreateMaterial("Factory Safety Yellow", new Color(0.90f, 0.58f, 0.12f));
            _ironMaterial = CreateMaterial("Iron Ore", new Color(0.62f, 0.66f, 0.69f));
            _beltMaterial = CreateMaterial("Conveyor Belt Rubber", new Color(0.055f, 0.065f, 0.07f));
        }

        private static Material CreateMaterial(string name, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");

            var material = new Material(shader)
            {
                name = name,
                color = color
            };
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            return material;
        }

        private void DestroyVisual(GridPos3D position)
        {
            if (!_visuals.TryGetValue(position, out GameObject visual))
                return;

            if (visual != null)
                Destroy(visual);
            _visuals.Remove(position);
        }

        private void LoadNow()
        {
            if (string.IsNullOrEmpty(_savePath) || !File.Exists(_savePath))
                return;

            try
            {
                FactorySaveData data = JsonUtility.FromJson<FactorySaveData>(File.ReadAllText(_savePath));
                if (data == null || data.version != SaveVersion || data.buildings == null)
                    return;

                for (int i = 0; i < data.buildings.Length; i++)
                {
                    FactorySaveEntry entry = data.buildings[i];
                    if (entry == null || entry.facing < 0 || entry.facing > 3)
                        continue;

                    BuildingType type = (BuildingType)entry.type;
                    if (!IsSupportedBuilding(type))
                        continue;

                    ItemType bufferedItem = entry.bufferedItem == (int)ItemType.IronOre
                        ? ItemType.IronOre : ItemType.None;
                    int bufferCount = bufferedItem == ItemType.None
                        ? 0 : Mathf.Clamp(entry.bufferCount, 0, FactoryConstants.ConveyorBufferCapacity);

                    _simulation.TryPlace(
                        new GridPos3D(entry.x, entry.y, entry.z),
                        type,
                        (CardinalDir)entry.facing,
                        Mathf.Clamp(entry.storedIronOre, 0, FactoryConstants.StorageContainerCapacity),
                        bufferedItem,
                        bufferCount,
                        Mathf.Max(0, entry.productionCooldownTicks));
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Project Reclaim: could not load factory layout: " +
                                 exception.Message, this);
            }
        }

        public void SaveNow()
        {
            if (_simulation == null || string.IsNullOrEmpty(_savePath))
                return;

            try
            {
                FactoryMachine[] machines = _simulation.GetBuildingsSnapshot();
                var entries = new FactorySaveEntry[machines.Length];
                for (int i = 0; i < machines.Length; i++)
                {
                    FactoryMachine machine = machines[i];
                    entries[i] = new FactorySaveEntry
                    {
                        x = machine.Position.X,
                        y = machine.Position.Y,
                        z = machine.Position.Z,
                        type = (int)machine.Type,
                        facing = (int)machine.Facing,
                        storedIronOre = machine.StoredIronOre,
                        bufferedItem = (int)machine.BufferedItem,
                        bufferCount = machine.BufferCount,
                        productionCooldownTicks = machine.ProductionCooldownTicks
                    };
                }

                var data = new FactorySaveData { buildings = entries };
                string temporary = _savePath + ".tmp";
                File.WriteAllText(temporary, JsonUtility.ToJson(data, true));

                if (File.Exists(_savePath))
                {
                    try
                    {
                        File.Replace(temporary, _savePath, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        ReplaceWithMove(temporary, _savePath);
                    }
                    catch (IOException)
                    {
                        ReplaceWithMove(temporary, _savePath);
                    }
                }
                else
                {
                    File.Move(temporary, _savePath);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Project Reclaim: could not save factory layout: " +
                                 exception.Message, this);
            }
        }

        private static void ReplaceWithMove(string temporaryPath, string path)
        {
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temporaryPath, path);
        }

        private static bool IsSupportedBuilding(BuildingType type) =>
            type == BuildingType.InfiniteIronOreNode ||
            type == BuildingType.Miner ||
            type == BuildingType.ConveyorBelt ||
            type == BuildingType.StorageContainer;

        private static bool BelongsToChunk(GridPos3D position, Vector3Int chunkCoordinate)
        {
            return VoxelWorldManager.WorldToChunkCoordinate(
                new Vector3Int(position.X, position.Y, position.Z)) == chunkCoordinate;
        }

        private void OnGUI()
        {
            if (_simulation == null || _simulation.BuildingCount == 0)
                return;

            if (_statusStyle == null)
            {
                _statusStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    normal = { textColor = new Color(0.95f, 0.80f, 0.42f) }
                };
            }

            GUI.Label(new Rect(16f, 16f, 330f, 24f),
                "FACTORY  |  Iron stored: " + StoredIronOre, _statusStyle);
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

        private void OnDestroy()
        {
            SaveNow();

            if (_world != null)
            {
                _world.ChunkLoaded -= OnChunkLoaded;
                _world.ChunkUnloading -= OnChunkUnloading;
                _world.VoxelChanged -= OnVoxelChanged;
            }

            foreach (GameObject visual in _visuals.Values)
                if (visual != null)
                    Destroy(visual);

            if (_machineMaterial != null) Destroy(_machineMaterial);
            if (_darkMaterial != null) Destroy(_darkMaterial);
            if (_accentMaterial != null) Destroy(_accentMaterial);
            if (_ironMaterial != null) Destroy(_ironMaterial);
            if (_beltMaterial != null) Destroy(_beltMaterial);
        }
    }
}
