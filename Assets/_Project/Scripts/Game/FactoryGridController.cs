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
        private const int SaveVersion = 3;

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
            public int layer;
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
        private bool _buildModeViewActive;

        public CardinalDir SelectedFacing { get; private set; } = CardinalDir.North;
        public int SelectedLayer { get; private set; }
        public int SelectedLayerWorldY => GetLayerWorldY(SelectedLayer);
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
            SelectedLayer = GetLayerIndexForWorldY(
                Mathf.FloorToInt(_world.GetPlayerSpawnPosition().y));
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

        /// <summary>Each factory floor is at the bottom Y plane of a 16-high voxel chunk.</summary>
        public int GetLayerWorldY(int layer) =>
            layer * FactoryConstants.LayerVerticalSpacing;

        /// <summary>
        /// Legacy machines were placed just above terrain. Assign them to the next chunk
        /// boundary while retaining their exact saved voxel position.
        /// </summary>
        public int GetLayerIndexForWorldY(int worldY) =>
            Mathf.CeilToInt(worldY / (float)FactoryConstants.LayerVerticalSpacing);

        public void SelectLayer(int layer)
        {
            SelectedLayer = Mathf.Clamp(
                layer, FactoryConstants.MinimumLayerIndex, FactoryConstants.MaximumLayerIndex);
            RefreshBuildModeVisibility();
        }

        public void SetBuildModeViewActive(bool active)
        {
            _buildModeViewActive = active;
            RefreshBuildModeVisibility();
        }

        public bool CanPlaceFactoryBlock(Vector3Int position, VoxelType voxelType)
        {
            if (_world == null || _simulation == null ||
                position.y != SelectedLayerWorldY ||
                !TryGetBuildingType(voxelType, out _) ||
                !_world.IsChunkLoadedAt(position) ||
                _world.GetVoxel(position) != VoxelType.Air ||
                _simulation.TryGet(ToGridPosition(position), out _))
                return false;

            Vector3Int foundation = position + Vector3Int.down;
            return _world.IsChunkLoadedAt(foundation) &&
                   VoxelConstants.IsSolid(_world.GetVoxel(foundation));
        }

        public bool TryPlaceFactoryBlock(
            Vector3Int position, VoxelType voxelType, CardinalDir facing)
        {
            if (!CanPlaceFactoryBlock(position, voxelType) ||
                !TryGetBuildingType(voxelType, out BuildingType buildingType))
                return false;

            GridPos3D gridPosition = ToGridPosition(position);
            if (!_simulation.TryPlace(gridPosition, buildingType, facing, layer: SelectedLayer))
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

        public bool TryRemoveFactoryBlock(Vector3Int position, out VoxelType removedType)
        {
            removedType = VoxelType.Air;
            if (_world == null)
                return false;

            // New machines sit exactly on the chunk boundary. This also locates migrated
            // legacy machines that retain their old Y coordinate but belong to this layer.
            FactoryMachine[] machines = _simulation.GetBuildingsSnapshot();
            FactoryMachine closest = null;
            int closestDelta = int.MaxValue;
            for (int i = 0; i < machines.Length; i++)
            {
                FactoryMachine machine = machines[i];
                if (machine.Layer != SelectedLayer ||
                    machine.Position.X != position.x ||
                    machine.Position.Z != position.z)
                    continue;

                int delta = Mathf.Abs(machine.Position.Y - SelectedLayerWorldY);
                if (delta < closestDelta)
                {
                    closest = machine;
                    closestDelta = delta;
                }
            }

            if (closest == null)
                return false;

            Vector3Int actualPosition = new Vector3Int(
                closest.Position.X, closest.Position.Y, closest.Position.Z);
            if (!_world.IsChunkLoadedAt(actualPosition))
                return false;

            VoxelType current = _world.GetVoxel(actualPosition);
            if (!TryGetBuildingType(current, out _) ||
                !_world.TrySetVoxel(actualPosition, VoxelType.Air))
                return false;

            removedType = current;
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
                        GameObject ore = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                        ore.name = "IronOreCargo";
                        ore.transform.SetParent(beltRoot.transform, false);
                        ore.transform.localPosition = new Vector3(0f, -0.005f, 0f);
                        ore.transform.localScale = new Vector3(0.23f, 0.17f, 0.23f);
                        ore.transform.localRotation = Quaternion.Euler(12f, 18f, 7f);

                        Collider collider = ore.GetComponent<Collider>();
                        if (collider != null)
                        {
                            collider.enabled = false;
                            Destroy(collider);
                        }

                        Renderer renderer = ore.GetComponent<Renderer>();
                        renderer.sharedMaterial = _ironMaterial;
                        renderer.enabled = !_buildModeViewActive ||
                                           machine.Layer == SelectedLayer;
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
                    _simulation.TryPlace(
                        position, type, CardinalDir.North,
                        layer: GetLayerIndexForWorldY(position.Y));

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
                _simulation.TryPlace(
                    key, currentBuilding, CardinalDir.North,
                    layer: GetLayerIndexForWorldY(position.y));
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

            AddMachineCollider(root, machine.Type);
            _visuals.Add(position, root);
            ApplyBuildModeVisibility(root, machine.Layer);
        }

        private void BuildOreNode(Transform root)
        {
            // A fractured boulder cluster, with exposed metallic seams and a few raised ore
            // crystals. It reads as a natural infinite deposit instead of a painted cube.
            AddSphere(root, "Main ore boulder", new Vector3(0f, -0.15f, 0f),
                new Vector3(0.86f, 0.70f, 0.88f), _machineMaterial,
                Quaternion.Euler(4f, 18f, -6f));
            AddSphere(root, "Left rock shoulder", new Vector3(-0.25f, -0.23f, -0.13f),
                new Vector3(0.52f, 0.48f, 0.53f), _darkMaterial,
                Quaternion.Euler(8f, 32f, 12f));
            AddSphere(root, "Right rock shoulder", new Vector3(0.24f, -0.23f, 0.16f),
                new Vector3(0.48f, 0.43f, 0.50f), _machineMaterial,
                Quaternion.Euler(-5f, 12f, -10f));

            AddSphere(root, "Exposed iron seam A", new Vector3(-0.19f, 0.08f, -0.29f),
                new Vector3(0.31f, 0.12f, 0.14f), _ironMaterial,
                Quaternion.Euler(12f, 18f, -18f));
            AddSphere(root, "Exposed iron seam B", new Vector3(0.21f, -0.01f, 0.28f),
                new Vector3(0.29f, 0.13f, 0.15f), _ironMaterial,
                Quaternion.Euler(-8f, -24f, 16f));
            AddSphere(root, "Iron crystal", new Vector3(0.08f, 0.19f, -0.03f),
                new Vector3(0.13f, 0.24f, 0.13f), _ironMaterial,
                Quaternion.Euler(8f, 0f, -18f));
            AddCube(root, "Small exposed vein", new Vector3(-0.31f, -0.02f, 0.12f),
                new Vector3(0.19f, 0.075f, 0.13f), Quaternion.Euler(12f, 22f, -12f),
                _ironMaterial);
        }

        private void BuildMiner(Transform root)
        {
            // Output is +Z and the large circular intake faces -Z. The machine has a tracked
            // chassis, motor housing, rear intake auger and a distinct forward ore chute.
            AddCube(root, "Lower chassis", new Vector3(0f, -0.27f, 0f),
                new Vector3(0.75f, 0.17f, 0.76f), _darkMaterial);
            AddCube(root, "Left crawler track", new Vector3(-0.37f, -0.29f, 0f),
                new Vector3(0.17f, 0.23f, 0.82f), _beltMaterial);
            AddCube(root, "Right crawler track", new Vector3(0.37f, -0.29f, 0f),
                new Vector3(0.17f, 0.23f, 0.82f), _beltMaterial);

            for (int side = -1; side <= 1; side += 2)
            for (int axle = -1; axle <= 1; axle++)
            {
                AddCylinder(root, "Track wheel",
                    new Vector3(side * 0.38f, -0.29f, axle * 0.27f),
                    new Vector3(0.17f, 0.10f, 0.17f),
                    Quaternion.Euler(0f, 0f, 90f), _ironMaterial);
            }

            AddCube(root, "Armored motor housing", new Vector3(0f, 0.015f, 0f),
                new Vector3(0.65f, 0.55f, 0.59f), _machineMaterial);
            AddCube(root, "Top service cover", new Vector3(0f, 0.32f, -0.015f),
                new Vector3(0.51f, 0.12f, 0.46f), _darkMaterial);
            AddCylinder(root, "Motor vent", new Vector3(0f, 0.405f, 0.04f),
                new Vector3(0.19f, 0.08f, 0.19f), Quaternion.identity, _accentMaterial);
            AddCylinder(root, "Exhaust left", new Vector3(-0.20f, 0.39f, 0.16f),
                new Vector3(0.07f, 0.13f, 0.07f), Quaternion.identity, _darkMaterial);
            AddCylinder(root, "Exhaust right", new Vector3(0.20f, 0.39f, 0.16f),
                new Vector3(0.07f, 0.13f, 0.07f), Quaternion.identity, _darkMaterial);

            // Intake: the dark center is visible from the ore-node side.
            AddCylinder(root, "Rear intake collar", new Vector3(0f, 0.015f, -0.365f),
                new Vector3(0.46f, 0.15f, 0.46f), Quaternion.Euler(90f, 0f, 0f),
                _accentMaterial);
            AddCylinder(root, "Intake opening", new Vector3(0f, 0.015f, -0.448f),
                new Vector3(0.32f, 0.055f, 0.32f), Quaternion.Euler(90f, 0f, 0f),
                _darkMaterial);
            AddCylinder(root, "Intake auger hub", new Vector3(0f, 0.015f, -0.485f),
                new Vector3(0.105f, 0.10f, 0.105f), Quaternion.Euler(90f, 0f, 0f),
                _ironMaterial);
            AddCube(root, "Intake upper guard", new Vector3(0f, 0.275f, -0.33f),
                new Vector3(0.42f, 0.07f, 0.16f), _machineMaterial);

            // Output: a silver chute and a highlighted discharge lip point toward the belt.
            AddCube(root, "Ore discharge chute", new Vector3(0f, -0.20f, 0.365f),
                new Vector3(0.42f, 0.18f, 0.27f), _ironMaterial);
            AddCylinder(root, "Output collar", new Vector3(0f, -0.15f, 0.485f),
                new Vector3(0.25f, 0.09f, 0.25f), Quaternion.Euler(90f, 0f, 0f),
                _accentMaterial);
            AddCylinder(root, "Output mouth", new Vector3(0f, -0.15f, 0.535f),
                new Vector3(0.16f, 0.035f, 0.16f), Quaternion.Euler(90f, 0f, 0f),
                _darkMaterial);

            AddCube(root, "Status display", new Vector3(0f, 0.10f, 0.306f),
                new Vector3(0.28f, 0.16f, 0.035f), _darkMaterial);
            AddSphere(root, "Status lamp", new Vector3(-0.075f, 0.11f, 0.329f),
                Vector3.one * 0.055f, _accentMaterial);
            AddSphere(root, "Power lamp", new Vector3(0.075f, 0.11f, 0.329f),
                Vector3.one * 0.055f, _ironMaterial);
        }

        private void BuildConveyor(Transform root)
        {
            // An unmistakably low belt: rollers, rubber bed, raised side guides and feet.
            AddCube(root, "Conveyor underframe", new Vector3(0f, -0.355f, 0f),
                new Vector3(0.78f, 0.15f, 0.91f), _machineMaterial);
            AddCube(root, "Belt rubber", new Vector3(0f, -0.105f, 0f),
                new Vector3(0.68f, 0.045f, 0.84f), _beltMaterial);
            AddCube(root, "Left side guide", new Vector3(-0.39f, -0.12f, 0f),
                new Vector3(0.075f, 0.18f, 0.94f), _accentMaterial);
            AddCube(root, "Right side guide", new Vector3(0.39f, -0.12f, 0f),
                new Vector3(0.075f, 0.18f, 0.94f), _accentMaterial);

            for (int i = -1; i <= 1; i++)
            {
                AddCylinder(root, "Conveyor roller", new Vector3(0f, -0.13f, i * 0.31f),
                    new Vector3(0.065f, 0.385f, 0.065f),
                    Quaternion.Euler(0f, 0f, 90f), _ironMaterial);
            }

            for (int side = -1; side <= 1; side += 2)
            for (int end = -1; end <= 1; end += 2)
            {
                AddCylinder(root, "Support foot", new Vector3(side * 0.29f, -0.265f, end * 0.32f),
                    new Vector3(0.07f, 0.14f, 0.07f), Quaternion.identity, _darkMaterial);
            }

            // The arrow lies on the belt surface and points in the machine's +Z direction.
            AddCube(root, "Direction arrow shaft", new Vector3(0f, -0.077f, -0.13f),
                new Vector3(0.095f, 0.025f, 0.25f), _accentMaterial);
            AddCube(root, "Direction arrow left", new Vector3(-0.075f, -0.075f, 0.075f),
                new Vector3(0.075f, 0.025f, 0.22f), Quaternion.Euler(0f, -42f, 0f),
                _accentMaterial);
            AddCube(root, "Direction arrow right", new Vector3(0.075f, -0.075f, 0.075f),
                new Vector3(0.075f, 0.025f, 0.22f), Quaternion.Euler(0f, 42f, 0f),
                _accentMaterial);
        }

        private void BuildStorageContainer(Transform root)
        {
            // A ribbed industrial bin. Its rear face is the input; the capped front face is
            // deliberately the inactive output port.
            AddCube(root, "Storage bin body", new Vector3(0f, -0.005f, 0f),
                new Vector3(0.76f, 0.70f, 0.74f), _machineMaterial);
            AddCube(root, "Heavy top lid", new Vector3(0f, 0.365f, 0f),
                new Vector3(0.87f, 0.10f, 0.84f), _darkMaterial);

            for (int side = -1; side <= 1; side += 2)
            for (int frontBack = -1; frontBack <= 1; frontBack += 2)
            {
                AddCylinder(root, "Corner reinforcement",
                    new Vector3(side * 0.355f, -0.005f, frontBack * 0.345f),
                    new Vector3(0.075f, 0.36f, 0.075f), Quaternion.identity, _ironMaterial);
            }

            AddCube(root, "Front status panel", new Vector3(0f, 0.16f, 0.385f),
                new Vector3(0.39f, 0.22f, 0.035f), _darkMaterial);
            AddCube(root, "Stored ore indicator", new Vector3(0f, 0.16f, 0.409f),
                new Vector3(0.19f, 0.055f, 0.015f), _ironMaterial);
            AddSphere(root, "Storage status lamp", new Vector3(0.145f, 0.16f, 0.414f),
                Vector3.one * 0.06f, _accentMaterial);

            // Rear input port.
            AddCylinder(root, "Storage input collar", new Vector3(0f, -0.07f, -0.385f),
                new Vector3(0.39f, 0.11f, 0.39f), Quaternion.Euler(90f, 0f, 0f),
                _accentMaterial);
            AddCylinder(root, "Storage input opening", new Vector3(0f, -0.07f, -0.448f),
                new Vector3(0.25f, 0.045f, 0.25f), Quaternion.Euler(90f, 0f, 0f),
                _darkMaterial);

            // Front output port has a heavy cap until storage output is implemented.
            AddCylinder(root, "Inactive output collar", new Vector3(0f, -0.07f, 0.385f),
                new Vector3(0.35f, 0.10f, 0.35f), Quaternion.Euler(90f, 0f, 0f),
                _darkMaterial);
            AddCylinder(root, "Inactive output cap", new Vector3(0f, -0.07f, 0.445f),
                new Vector3(0.22f, 0.045f, 0.22f), Quaternion.Euler(90f, 0f, 0f),
                _beltMaterial);
        }

        private static void AddMachineCollider(GameObject root, BuildingType type)
        {
            BoxCollider collider = root.AddComponent<BoxCollider>();
            switch (type)
            {
                case BuildingType.InfiniteIronOreNode:
                    collider.center = new Vector3(0f, -0.08f, 0f);
                    collider.size = new Vector3(0.92f, 0.84f, 0.92f);
                    break;
                case BuildingType.Miner:
                    collider.center = new Vector3(0f, -0.01f, 0f);
                    collider.size = new Vector3(0.94f, 0.86f, 0.94f);
                    break;
                case BuildingType.ConveyorBelt:
                    collider.center = new Vector3(0f, -0.27f, 0f);
                    collider.size = new Vector3(0.94f, 0.38f, 0.96f);
                    break;
                case BuildingType.StorageContainer:
                    collider.center = Vector3.zero;
                    collider.size = new Vector3(0.91f, 0.86f, 0.91f);
                    break;
            }
        }

        private static void AddCube(
            Transform parent, string partName, Vector3 localPosition, Vector3 localScale,
            Material material)
        {
            AddPart(parent, partName, PrimitiveType.Cube, localPosition, localScale,
                Quaternion.identity, material);
        }

        private static void AddCube(
            Transform parent, string partName, Vector3 localPosition, Vector3 localScale,
            Quaternion localRotation, Material material)
        {
            AddPart(parent, partName, PrimitiveType.Cube, localPosition, localScale,
                localRotation, material);
        }

        private static void AddCylinder(
            Transform parent, string partName, Vector3 localPosition, Vector3 localScale,
            Quaternion localRotation, Material material)
        {
            AddPart(parent, partName, PrimitiveType.Cylinder, localPosition, localScale,
                localRotation, material);
        }

        private static void AddSphere(
            Transform parent, string partName, Vector3 localPosition, Vector3 localScale,
            Material material, Quaternion localRotation = default)
        {
            if (localRotation == default)
                localRotation = Quaternion.identity;

            AddPart(parent, partName, PrimitiveType.Sphere, localPosition, localScale,
                localRotation, material);
        }

        private static void AddPart(
            Transform parent, string partName, PrimitiveType primitive, Vector3 localPosition,
            Vector3 localScale, Quaternion localRotation, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(primitive);
            part.name = partName;
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;
            part.transform.localRotation = localRotation;

            Collider partCollider = part.GetComponent<Collider>();
            if (partCollider != null)
                Destroy(partCollider);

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

        private void ApplyBuildModeVisibility(GameObject root, int layer)
        {
            if (root == null)
                return;

            bool visible = !_buildModeViewActive || layer == SelectedLayer;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
                renderers[i].enabled = visible;
        }

        private void RefreshBuildModeVisibility()
        {
            foreach (KeyValuePair<GridPos3D, GameObject> pair in _visuals)
            {
                if (pair.Value == null)
                    continue;

                int layer = 0;
                if (_simulation.TryGet(pair.Key, out FactoryMachine machine))
                    layer = machine.Layer;
                ApplyBuildModeVisibility(pair.Value, layer);
            }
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
                if (data == null || data.version < 1 ||
                    data.version > SaveVersion || data.buildings == null)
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
                        Mathf.Max(0, entry.productionCooldownTicks),
                        data.version >= 3
                            ? entry.layer : GetLayerIndexForWorldY(entry.y));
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
                        layer = machine.Layer,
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
