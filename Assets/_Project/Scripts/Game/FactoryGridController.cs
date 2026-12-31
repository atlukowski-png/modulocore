using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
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
        private const int SaveVersion = 4;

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
            public int storedIronIngot;
            public int bufferedItem;
            public int bufferCount;
            public int inputBufferedItem;
            public int inputBufferCount;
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
        private Material _inputPortMaterial;
        private Material _outputPortMaterial;
        private GUIStyle _statusStyle;
        private bool _buildModeViewActive;

        public CardinalDir SelectedFacing { get; private set; } = CardinalDir.North;
        public int SelectedLayer { get; private set; }
        public int SelectedLayerWorldY => GetLayerWorldY(SelectedLayer);
        public int BuildingCount => _simulation != null ? _simulation.BuildingCount : 0;
        public int StoredIronOre => _simulation != null ? _simulation.GetTotalStoredIronOre() : 0;
        public int StoredIronIngots => _simulation != null ? _simulation.GetTotalStoredIronIngots() : 0;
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

        public CardinalDir GetFacingTowardPlayer(Vector3 playerPosition, Vector3Int blockPosition)
        {
            Vector3 center = new Vector3(blockPosition.x + 0.5f, playerPosition.y,
                                         blockPosition.z + 0.5f);
            Vector3 delta = playerPosition - center;
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.z))
                return delta.x >= 0f ? CardinalDir.East : CardinalDir.West;
            return delta.z >= 0f ? CardinalDir.North : CardinalDir.South;
        }

        /// <summary>Rotate a placed machine clockwise; R targets the block under the cursor/ray.</summary>
        public bool TryRotateFactoryBlock(Vector3Int position)
        {
            if (_simulation == null)
                return false;

            FactoryMachine target = null;
            int bestDelta = int.MaxValue;
            FactoryMachine[] machines = _simulation.GetBuildingsSnapshot();
            for (int i = 0; i < machines.Length; i++)
            {
                FactoryMachine machine = machines[i];
                if ((_buildModeViewActive && machine.Layer != SelectedLayer) ||
                    machine.Position.X != position.x ||
                    machine.Position.Z != position.z)
                    continue;

                int delta = _buildModeViewActive
                    ? Mathf.Abs(machine.Position.Y - SelectedLayerWorldY)
                    : Mathf.Abs(machine.Position.Y - position.y);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    target = machine;
                }
            }

            if (target == null)
                return false;

            CardinalDir next = CardinalDirections.RotateClockwise(target.Facing);
            if (!_simulation.TrySetFacing(target.Position, next))
                return false;

            DestroyVisual(target.Position);
            CreateVisualIfLoaded(target.Position);
            RefreshConveyorVisualsAround(target.Position);
            SaveNow();
            return true;
        }

        /// <summary>Builds the same machine model as the world, scaled to 80% with 50% opacity.</summary>
        public GameObject CreatePlacementGhost(
            VoxelType voxelType, CardinalDir facing, Vector3Int placementPosition)
        {
            if (!TryGetBuildingType(voxelType, out BuildingType type))
                return null;

            if (_machineMaterial == null)
                CreateMaterials();

            var root = new GameObject("Factory Placement Ghost");
            root.transform.rotation = Quaternion.Euler(
                0f, CardinalDirections.ToYawDegrees(facing), 0f);
            root.transform.localScale = Vector3.one * 0.8f;

            switch (type)
            {
                case BuildingType.InfiniteIronOreNode: BuildOreNode(root.transform); break;
                case BuildingType.Miner: BuildMiner(root.transform); break;
                case BuildingType.ConveyorBelt:
                {
                    var previewMachine = new FactoryMachine(
                        ToGridPosition(placementPosition), type, facing, layer: SelectedLayer);
                    if (TryGetConveyorCornerInput(previewMachine, out bool inputFromRight))
                        BuildConveyorCorner(root.transform, inputFromRight);
                    else
                        BuildConveyor(root.transform);
                    break;
                }
                case BuildingType.StorageContainer: BuildStorageContainer(root.transform); break;
                case BuildingType.Smelter: BuildSmelter(root.transform); break;
            }

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                Material translucent = new Material(renderer.sharedMaterial);
                Color color = translucent.HasProperty("_BaseColor")
                    ? translucent.GetColor("_BaseColor") : translucent.color;
                color.a = 0.5f;
                translucent.color = color;
                if (translucent.HasProperty("_BaseColor"))
                    translucent.SetColor("_BaseColor", color);
                if (translucent.HasProperty("_Surface"))
                    translucent.SetFloat("_Surface", 1f);
                if (translucent.HasProperty("_Mode"))
                    translucent.SetFloat("_Mode", 3f);
                if (translucent.HasProperty("_SrcBlend"))
                    translucent.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                if (translucent.HasProperty("_DstBlend"))
                    translucent.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                if (translucent.HasProperty("_ZWrite"))
                    translucent.SetInt("_ZWrite", 0);
                translucent.DisableKeyword("_ALPHATEST_ON");
                translucent.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                translucent.EnableKeyword("_ALPHABLEND_ON");
                translucent.renderQueue = (int)RenderQueue.Transparent;
                renderer.sharedMaterial = translucent;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = false;
                Destroy(colliders[i]);
            }
            return root;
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
            RefreshConveyorVisualsAround(gridPosition);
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
                case VoxelType.Smelter:
                    building = BuildingType.Smelter;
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
                case BuildingType.Smelter:
                    voxel = VoxelType.Smelter;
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
            for (int i=0;i<machines.Length;i++)
            {
                FactoryMachine machine=machines[i];
                if ((machine.Type!=BuildingType.ConveyorBelt && machine.Type!=BuildingType.Smelter) ||
                    !_visuals.TryGetValue(machine.Position,out GameObject root) || root==null)
                    continue;

                Transform cargo=root.transform.Find("IronOreCargo");
                if (cargo==null) cargo=root.transform.Find("IronIngotCargo");
                if (machine.BufferCount<=0)
                {
                    if (cargo!=null) Destroy(cargo.gameObject);
                    continue;
                }

                bool ingot=machine.BufferedItem==ItemType.IronIngot;
                string childName=ingot ? "IronIngotCargo" : "IronOreCargo";
                if (cargo!=null && cargo.name!=childName)
                {
                    Destroy(cargo.gameObject);
                    cargo=null;
                }
                if (cargo==null)
                {
                    GameObject item=GameObject.CreatePrimitive(ingot?PrimitiveType.Cube:PrimitiveType.Sphere);
                    item.name=childName;
                    item.transform.SetParent(root.transform,false);
                    item.transform.localPosition=machine.Type==BuildingType.Smelter
                        ? new Vector3(0f,-0.025f,0.32f) : new Vector3(0f,-0.005f,0f);
                    item.transform.localScale=ingot ? new Vector3(0.28f,0.14f,0.20f) : new Vector3(0.23f,0.17f,0.23f);
                    Collider collider=item.GetComponent<Collider>();
                    if (collider!=null) Destroy(collider);
                    Renderer renderer=item.GetComponent<Renderer>();
                    renderer.sharedMaterial=_ironMaterial;
                    renderer.enabled=!_buildModeViewActive || machine.Layer==SelectedLayer;
                    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows=false;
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

            foreach (GridPos3D position in _chunkMachines)
                RefreshConveyorVisualsAround(position);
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
                RefreshConveyorVisualsAround(key);
                _world.SaveNow();
                SaveNow();
            }

            if (isFactory && !_simulation.TryGet(key, out _))
            {
                _simulation.TryPlace(
                    key, currentBuilding, CardinalDir.North,
                    layer: GetLayerIndexForWorldY(position.y));
                CreateVisualIfLoaded(key);
                RefreshConveyorVisualsAround(key);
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
                    if (TryGetConveyorCornerInput(machine, out bool inputFromRight))
                        BuildConveyorCorner(root.transform, inputFromRight);
                    else
                        BuildConveyor(root.transform);
                    break;
                case BuildingType.StorageContainer:
                    BuildStorageContainer(root.transform);
                    break;
                case BuildingType.Smelter:
                    BuildSmelter(root.transform);
                    break;
            }

            AddMachineCollider(root, machine.Type);
            _visuals.Add(position, root);
            ApplyBuildModeVisibility(root, machine.Layer);
        }

        private void BuildOreNode(Transform root)
        {
            AddSphere(root,"Ore boulder",new Vector3(0f,-0.15f,0f),new Vector3(0.86f,0.70f,0.88f),_machineMaterial);
            AddSphere(root,"Iron seam",new Vector3(0f,0.10f,0f),new Vector3(0.40f,0.18f,0.42f),_ironMaterial);
            AddCylinder(root,"Output north",new Vector3(0f,-0.08f,0.47f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
            AddCylinder(root,"Output south",new Vector3(0f,-0.08f,-0.47f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
            AddCylinder(root,"Output east",new Vector3(0.47f,-0.08f,0f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(0f,0f,90f),_outputPortMaterial);
            AddCylinder(root,"Output west",new Vector3(-0.47f,-0.08f,0f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(0f,0f,90f),_outputPortMaterial);
        }

        private void BuildMiner(Transform root)
        {
            AddCube(root,"Chassis",new Vector3(0f,-0.27f,0f),new Vector3(0.75f,0.17f,0.76f),_darkMaterial);
            AddCube(root,"Motor housing",new Vector3(0f,0.015f,0f),new Vector3(0.65f,0.55f,0.59f),_machineMaterial);
            AddCylinder(root,"Blue input collar",new Vector3(0f,0.015f,-0.40f),new Vector3(0.44f,0.14f,0.44f),Quaternion.Euler(90f,0f,0f),_inputPortMaterial);
            AddCylinder(root,"Input aperture",new Vector3(0f,0.015f,-0.48f),new Vector3(0.29f,0.05f,0.29f),Quaternion.Euler(90f,0f,0f),_darkMaterial);
            AddCube(root,"Ore discharge chute",new Vector3(0f,-0.20f,0.365f),new Vector3(0.42f,0.18f,0.27f),_ironMaterial);
            AddCylinder(root,"Orange output collar",new Vector3(0f,-0.15f,0.485f),new Vector3(0.25f,0.09f,0.25f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
            AddSphere(root,"Input indicator",new Vector3(-0.075f,0.11f,0.329f),Vector3.one*0.055f,_inputPortMaterial);
            AddSphere(root,"Output indicator",new Vector3(0.075f,0.11f,0.329f),Vector3.one*0.055f,_outputPortMaterial);
        }

        private bool TryGetConveyorCornerInput(FactoryMachine machine, out bool inputFromRight)
        {
            inputFromRight = false;
            if (_simulation == null || machine.Type != BuildingType.ConveyorBelt)
                return false;

            int incomingCount = 0;
            CardinalDir sourceSide = machine.Facing;
            for (int i = 0; i < 4; i++)
            {
                CardinalDir directionToSource = (CardinalDir)i;
                GridPos3D sourcePosition = machine.Position.Step(directionToSource);
                if (!_simulation.TryGet(sourcePosition, out FactoryMachine source) ||
                    source.Type != BuildingType.ConveyorBelt ||
                    source.Layer != machine.Layer ||
                    source.Facing != CardinalDirections.Opposite(directionToSource))
                    continue;

                incomingCount++;
                sourceSide = directionToSource;
            }

            // Only use the elbow mesh for one unambiguous perpendicular incoming belt.
            if (incomingCount != 1)
                return false;

            CardinalDir right = CardinalDirections.RotateClockwise(machine.Facing);
            CardinalDir left = CardinalDirections.RotateClockwise(
                CardinalDirections.RotateClockwise(
                    CardinalDirections.RotateClockwise(machine.Facing)));
            if (sourceSide == right)
            {
                inputFromRight = true;
                return true;
            }
            return sourceSide == left;
        }

        private void RefreshConveyorVisualsAround(GridPos3D position)
        {
            if (_simulation == null)
                return;

            for (int i = 0; i < 5; i++)
            {
                GridPos3D candidate = i == 0
                    ? position
                    : position.Step((CardinalDir)(i - 1));
                if (!_simulation.TryGet(candidate, out FactoryMachine machine) ||
                    machine.Type != BuildingType.ConveyorBelt)
                    continue;

                DestroyVisual(candidate);
                CreateVisualIfLoaded(candidate);
            }
        }

        private void BuildConveyor(Transform root)
        {
            AddCube(root,"Conveyor underframe",new Vector3(0f,-0.355f,0f),new Vector3(0.78f,0.15f,0.91f),_machineMaterial);
            AddCube(root,"Belt rubber",new Vector3(0f,-0.105f,0f),new Vector3(0.68f,0.045f,0.84f),_beltMaterial);
            AddCube(root,"Left safety rail",new Vector3(-0.39f,-0.12f,0f),new Vector3(0.075f,0.18f,0.94f),_accentMaterial);
            AddCube(root,"Right safety rail",new Vector3(0.39f,-0.12f,0f),new Vector3(0.075f,0.18f,0.94f),_accentMaterial);
            AddCylinder(root,"Rear blue input",new Vector3(0f,-0.075f,-0.445f),new Vector3(0.22f,0.055f,0.22f),Quaternion.Euler(90f,0f,0f),_inputPortMaterial);
            AddCube(root,"Left side blue input",new Vector3(-0.397f,-0.075f,0f),new Vector3(0.025f,0.075f,0.17f),_inputPortMaterial);
            AddCube(root,"Right side blue input",new Vector3(0.397f,-0.075f,0f),new Vector3(0.025f,0.075f,0.17f),_inputPortMaterial);
            AddCylinder(root,"Front orange output",new Vector3(0f,-0.075f,0.445f),new Vector3(0.22f,0.055f,0.22f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
            AddCube(root,"Output arrow",new Vector3(0f,-0.077f,0.04f),new Vector3(0.12f,0.025f,0.36f),_outputPortMaterial);
        }

        private void BuildConveyorCorner(Transform root, bool inputFromRight)
        {
            // The path enters from one side, sweeps through the corner, then exits forward.
            float side = inputFromRight ? 1f : -1f;
            AddCube(root,"Corner conveyor underframe",new Vector3(0f,-0.355f,0f),
                new Vector3(0.78f,0.15f,0.91f),_machineMaterial);
            AddCube(root,"Turn belt side leg",new Vector3(side*0.20f,-0.105f,-0.19f),
                new Vector3(0.44f,0.045f,0.34f),_beltMaterial);
            AddCube(root,"Turn belt forward leg",new Vector3(0f,-0.105f,0.18f),
                new Vector3(0.34f,0.045f,0.58f),_beltMaterial);

            AddCube(root,"Turn outer safety rail",new Vector3(side*0.40f,-0.12f,-0.19f),
                new Vector3(0.07f,0.18f,0.42f),_accentMaterial);
            AddCube(root,"Turn forward left rail",new Vector3(-0.20f,-0.12f,0.20f),
                new Vector3(0.07f,0.18f,0.58f),_accentMaterial);
            AddCube(root,"Turn forward right rail",new Vector3(0.20f,-0.12f,0.20f),
                new Vector3(0.07f,0.18f,0.58f),_accentMaterial);

            AddCube(root,"Turn blue input marker",
                new Vector3(side*0.445f,-0.075f,-0.19f),
                new Vector3(0.025f,0.075f,0.18f),_inputPortMaterial);
            AddCylinder(root,"Turn orange output ring",new Vector3(0f,-0.075f,0.445f),
                new Vector3(0.22f,0.055f,0.22f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);

            AddCube(root,"Turn arrow side",new Vector3(side*0.17f,-0.077f,-0.16f),
                new Vector3(0.25f,0.025f,0.09f),_outputPortMaterial);
            AddCube(root,"Turn arrow forward",new Vector3(0f,-0.077f,0.22f),
                new Vector3(0.09f,0.025f,0.30f),_outputPortMaterial);
        }

        private void BuildStorageContainer(Transform root)
        {
            AddCube(root,"Storage bin",new Vector3(0f,-0.005f,0f),new Vector3(0.76f,0.70f,0.74f),_machineMaterial);
            AddCube(root,"Heavy lid",new Vector3(0f,0.365f,0f),new Vector3(0.87f,0.10f,0.84f),_darkMaterial);
            AddCylinder(root,"Blue input collar",new Vector3(0f,-0.07f,-0.385f),new Vector3(0.39f,0.11f,0.39f),Quaternion.Euler(90f,0f,0f),_inputPortMaterial);
            AddCylinder(root,"Orange output collar",new Vector3(0f,-0.07f,0.385f),new Vector3(0.35f,0.10f,0.35f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
            AddCylinder(root,"Capped output",new Vector3(0f,-0.07f,0.445f),new Vector3(0.22f,0.045f,0.22f),Quaternion.Euler(90f,0f,0f),_darkMaterial);
        }

        private void BuildSmelter(Transform root)
        {
            AddCube(root,"Smelter base",new Vector3(0f,-0.31f,0f),new Vector3(0.86f,0.16f,0.90f),_darkMaterial);
            AddCube(root,"Furnace body",new Vector3(0f,0.02f,0f),new Vector3(0.78f,0.62f,0.78f),_machineMaterial);
            AddCube(root,"Furnace face",new Vector3(0f,0.02f,0.405f),new Vector3(0.52f,0.42f,0.055f),_darkMaterial);
            AddCube(root,"Hot chamber",new Vector3(0f,0.02f,0.44f),new Vector3(0.28f,0.20f,0.018f),_accentMaterial);
            AddCylinder(root,"Exhaust stack",new Vector3(0f,0.43f,-0.08f),new Vector3(0.20f,0.22f,0.20f),Quaternion.identity,_darkMaterial);
            AddCylinder(root,"Blue input collar",new Vector3(0f,-0.10f,-0.46f),new Vector3(0.34f,0.10f,0.34f),Quaternion.Euler(90f,0f,0f),_inputPortMaterial);
            AddCube(root,"Ingot discharge chute",new Vector3(0f,-0.19f,0.39f),new Vector3(0.43f,0.16f,0.22f),_ironMaterial);
            AddCylinder(root,"Orange output collar",new Vector3(0f,-0.12f,0.49f),new Vector3(0.30f,0.09f,0.30f),Quaternion.Euler(90f,0f,0f),_outputPortMaterial);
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
                case BuildingType.Smelter:
                    collider.center = new Vector3(0f, 0.015f, 0f);
                    collider.size = new Vector3(0.94f, 0.90f, 0.94f);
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
            _ironMaterial = CreateMaterial("Iron Ore / Iron Ingot", new Color(0.62f, 0.66f, 0.69f));
            _beltMaterial = CreateMaterial("Conveyor Belt Rubber", new Color(0.055f, 0.065f, 0.07f));
            _inputPortMaterial = CreateMaterial("Factory Input Blue", new Color(0.04f, 0.48f, 0.96f));
            _outputPortMaterial = CreateMaterial("Factory Output Orange", new Color(1.0f, 0.32f, 0.045f));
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

                    ItemType bufferedItem =
                        entry.bufferedItem == (int)ItemType.IronOre ||
                        entry.bufferedItem == (int)ItemType.IronIngot
                            ? (ItemType)entry.bufferedItem : ItemType.None;
                    int bufferCount = bufferedItem == ItemType.None
                        ? 0 : Mathf.Clamp(entry.bufferCount, 0, FactoryConstants.ConveyorBufferCapacity);
                    ItemType inputBufferedItem = data.version >= 4 &&
                        entry.inputBufferedItem == (int)ItemType.IronOre
                            ? ItemType.IronOre : ItemType.None;
                    int inputBufferCount = inputBufferedItem == ItemType.None
                        ? 0 : Mathf.Clamp(entry.inputBufferCount, 0, FactoryConstants.SmelterInputCapacity);

                    _simulation.TryPlace(
                        new GridPos3D(entry.x, entry.y, entry.z),
                        type, (CardinalDir)entry.facing,
                        Mathf.Clamp(entry.storedIronOre, 0, FactoryConstants.StorageContainerCapacity),
                        bufferedItem, bufferCount, Mathf.Max(0, entry.productionCooldownTicks),
                        data.version >= 3 ? entry.layer : GetLayerIndexForWorldY(entry.y),
                        data.version >= 4 ? Mathf.Clamp(entry.storedIronIngot, 0, FactoryConstants.StorageContainerCapacity) : 0,
                        inputBufferedItem, inputBufferCount);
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
                        storedIronIngot = machine.StoredIronIngot,
                        bufferedItem = (int)machine.BufferedItem,
                        bufferCount = machine.BufferCount,
                        inputBufferedItem = (int)machine.InputBufferedItem,
                        inputBufferCount = machine.InputBufferCount,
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
            type == BuildingType.StorageContainer ||
            type == BuildingType.Smelter;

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

            GUI.Label(new Rect(16f, 16f, 520f, 24f),
                "FACTORY  |  Ore: " + StoredIronOre + "  |  Ingots: " + StoredIronIngots, _statusStyle);
            GUI.Label(new Rect(16f, 40f, 520f, 20f),
                "PORTS  |  INPUT = BLUE  |  OUTPUT = ORANGE", _statusStyle);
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
            if (_inputPortMaterial != null) Destroy(_inputPortMaterial);
            if (_outputPortMaterial != null) Destroy(_outputPortMaterial);
        }
    }
}
