using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Reclaim.FactorySim;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    [RequireComponent(typeof(CharacterController))]
    public sealed class FirstPersonPlayerController : MonoBehaviour
    {
        [Header("Movement")]
        [SerializeField, Min(0f)] private float walkSpeed = 5f;
        [SerializeField, Min(0f)] private float sprintSpeed = 8f;
        [SerializeField, Min(0f)] private float jumpHeight = 1.25f;
        [SerializeField] private float gravity = -24f;
        [SerializeField, Range(45f, 75f)] private float generatedRampSlopeLimit = 58f;

        [Header("Look")]
        [SerializeField, Min(0.001f)] private float mouseSensitivity = 0.08f;
        [SerializeField] private float minimumPitch = -85f;
        [SerializeField] private float maximumPitch = 85f;

        [Header("Voxel interaction")]
        [SerializeField, Min(0.5f)] private float interactionReach = 7f;

        [Header("Factory build mode")]
        [SerializeField, Min(0.1f)] private float buildPanSpeed = 1.1f;
        [SerializeField, Min(10f)] private float buildCameraHeight = 40f;
        [SerializeField, Min(2f)] private float buildMinimumZoom = 5f;
        [SerializeField, Min(4f)] private float buildMaximumZoom = 34f;

        private CharacterController _characterController;
        private VoxelWorldManager _world;
        private Camera _viewCamera;
        private PlayerInventory _inventory;
        private InventoryUI _inventoryUI;
        private GlockWeapon _weapon;
        private FactoryGridController _factoryController;
        private float _verticalVelocity;
        private float _pitch;

        private bool _factoryBuildMode;
        private bool _cursorLockedBeforeBuild;
        private bool _cursorVisibleBeforeBuild;
        private bool _cameraOrthographicBeforeBuild;
        private float _cameraFieldOfViewBeforeBuild;
        private float _cameraOrthographicSizeBeforeBuild;
        private Vector3 _cameraLocalPositionBeforeBuild;
        private Quaternion _cameraLocalRotationBeforeBuild;
        private Vector3 _buildCameraFocus;
        private float _buildCameraZoom = 16f;
        private GameObject _placementGhost;
        private ItemKind _placementGhostItem = ItemKind.None;
        private CardinalDir _placementGhostFacing = CardinalDir.North;
        private bool _placementGhostIsFactory;

        public bool IsFactoryBuildMode => _factoryBuildMode;

        public void Initialize(
            VoxelWorldManager world,
            Camera viewCamera,
            PlayerInventory inventory,
            InventoryUI inventoryUI,
            GlockWeapon weapon,
            FactoryGridController factoryController)
        {
            _world = world;
            _viewCamera = viewCamera;
            _inventory = inventory;
            _inventoryUI = inventoryUI;
            _weapon = weapon;
            _factoryController = factoryController;
            _characterController = GetComponent<CharacterController>();
            ConfigureGeneratedRampWalkability();
        }

        private void Awake()
        {
            _characterController = GetComponent<CharacterController>();
            ConfigureGeneratedRampWalkability();
        }

        private void ConfigureGeneratedRampWalkability()
        {
            if (_characterController == null)
                return;

            // Generated diagonal triangles reach 54.736 degrees. Keep a small
            // margin so the CharacterController can walk those faces reliably.
            _characterController.slopeLimit = Mathf.Max(
                _characterController.slopeLimit, generatedRampSlopeLimit);
        }

        private void Update()
        {
            if (_inventoryUI != null && _inventoryUI.IsOpen)
            {
                _verticalVelocity = 0f;
                ClearPlacementGhost();
                return;
            }

            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (keyboard != null && keyboard.f5Key.wasPressedThisFrame && _world != null)
            {
                _world.SaveNow();
                if (_inventory != null)
                    _inventory.SaveNow();
                if (_factoryController != null)
                    _factoryController.SaveNow();
                Debug.Log("Project Reclaim: world, inventory, and factory saved to " +
                          _world.SaveDirectory, this);
            }

            if (_factoryBuildMode)
            {
                HandleFactoryBuildModeInput(keyboard, mouse);
                UpdatePlacementGhost();
                return;
            }

            if (keyboard != null && keyboard.bKey.wasPressedThisFrame &&
                _factoryController != null)
            {
                EnterFactoryBuildMode();
                return;
            }

            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            if (mouse != null && mouse.leftButton.wasPressedThisFrame &&
                Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                return;
            }

            if (keyboard != null && keyboard.rKey.wasPressedThisFrame &&
                _factoryController != null && _world != null && _viewCamera != null)
            {
                Ray rotateRay = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
                if (_world.RaycastVoxels(rotateRay, interactionReach,
                    out Vector3Int hitPosition, out _, out _, out _))
                    _factoryController.TryRotateFactoryBlock(hitPosition);
            }

            if (keyboard != null && keyboard.hKey.wasPressedThisFrame)
                TryHammerTarget();

            bool pistolEquipped = _inventory != null &&
                                  _inventory.SelectedItem == ItemKind.Glock9mm;
            if (_weapon != null)
                _weapon.SetEquipped(pistolEquipped);

            if (Cursor.lockState == CursorLockMode.Locked)
            {
                HandleLook(mouse);
                HandleVoxelInput(mouse, pistolEquipped);
            }

            HandleMovement(keyboard);
            UpdatePlacementGhost();
        }

        private void EnterFactoryBuildMode()
        {
            if (_factoryBuildMode || _factoryController == null || _viewCamera == null)
                return;

            _factoryBuildMode = true;
            _cursorLockedBeforeBuild = Cursor.lockState == CursorLockMode.Locked;
            _cursorVisibleBeforeBuild = Cursor.visible;
            _cameraOrthographicBeforeBuild = _viewCamera.orthographic;
            _cameraFieldOfViewBeforeBuild = _viewCamera.fieldOfView;
            _cameraOrthographicSizeBeforeBuild = _viewCamera.orthographicSize;
            _cameraLocalPositionBeforeBuild = _viewCamera.transform.localPosition;
            _cameraLocalRotationBeforeBuild = _viewCamera.transform.localRotation;

            _buildCameraZoom = Mathf.Clamp(16f, buildMinimumZoom, buildMaximumZoom);
            _buildCameraFocus = new Vector3(transform.position.x, 0f, transform.position.z);

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (_inventoryUI != null)
                _inventoryUI.SetFactoryBuildModeActive(true);
            if (_weapon != null)
                _weapon.SetEquipped(false);

            _factoryController.SetBuildModeViewActive(true);
            if (_world != null)
                _world.SetStreamingTarget(_viewCamera.transform);
            UpdateBuildCameraPose();
        }

        private void ExitFactoryBuildMode()
        {
            if (!_factoryBuildMode)
                return;

            _factoryBuildMode = false;
            if (_factoryController != null)
                _factoryController.SetBuildModeViewActive(false);
            if (_world != null)
                _world.SetFactoryLayerView(false, 0);
            if (_inventoryUI != null)
                _inventoryUI.SetFactoryBuildModeActive(false);

            if (_viewCamera != null)
            {
                _viewCamera.orthographic = _cameraOrthographicBeforeBuild;
                _viewCamera.fieldOfView = _cameraFieldOfViewBeforeBuild;
                _viewCamera.orthographicSize = _cameraOrthographicSizeBeforeBuild;
                _viewCamera.transform.localPosition = _cameraLocalPositionBeforeBuild;
                _viewCamera.transform.localRotation = _cameraLocalRotationBeforeBuild;
            }

            if (_world != null)
                _world.SetStreamingTarget(transform);

            Cursor.lockState = _cursorLockedBeforeBuild
                ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = _cursorVisibleBeforeBuild;
        }

        private void HandleFactoryBuildModeInput(Keyboard keyboard, Mouse mouse)
        {
            if (keyboard == null || _factoryController == null)
                return;

            if (keyboard.escapeKey.wasPressedThisFrame || keyboard.bKey.wasPressedThisFrame)
            {
                ExitFactoryBuildMode();
                return;
            }

            if (keyboard.pageUpKey.wasPressedThisFrame)
                _factoryController.SelectLayer(_factoryController.SelectedLayer + 1);
            else if (keyboard.pageDownKey.wasPressedThisFrame)
                _factoryController.SelectLayer(_factoryController.SelectedLayer - 1);

            if (keyboard.rKey.wasPressedThisFrame && mouse != null &&
                TryGetBuildCell(mouse, out Vector3Int rotatePosition))
                _factoryController.TryRotateFactoryBlock(rotatePosition);

            Vector2 pan = Vector2.zero;
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) pan.y += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) pan.y -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) pan.x += 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) pan.x -= 1f;
            pan = Vector2.ClampMagnitude(pan, 1f);
            _buildCameraFocus += new Vector3(pan.x, 0f, pan.y) *
                                 (_buildCameraZoom * buildPanSpeed * Time.unscaledDeltaTime);

            if (mouse != null)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                    _buildCameraZoom = Mathf.Clamp(
                        _buildCameraZoom - scroll * 0.015f,
                        buildMinimumZoom, buildMaximumZoom);

                UpdateBuildCameraPose();

                if (mouse.leftButton.wasPressedThisFrame)
                    TryPlaceFactoryBlockAtCursor(mouse);
                else if (mouse.rightButton.wasPressedThisFrame)
                    TryRemoveFactoryBlockAtCursor(mouse);
                else if (mouse.middleButton.wasPressedThisFrame)
                    TryHammerBuildCell(mouse);
            }
            else
            {
                UpdateBuildCameraPose();
            }
        }

        private void UpdateBuildCameraPose()
        {
            if (_viewCamera == null || _factoryController == null)
                return;

            float layerY = _factoryController.SelectedLayerWorldY;
            if (_world != null)
                _world.SetFactoryLayerView(true, Mathf.FloorToInt(layerY) - 1);
            _viewCamera.orthographic = true;
            _viewCamera.orthographicSize = _buildCameraZoom;
            _viewCamera.transform.position = new Vector3(
                _buildCameraFocus.x, layerY + buildCameraHeight, _buildCameraFocus.z);
            _viewCamera.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        }

        private bool TryGetBuildCell(Mouse mouse, out Vector3Int position)
        {
            position = default;
            if (mouse == null || _viewCamera == null || _factoryController == null)
                return false;

            Ray ray = _viewCamera.ScreenPointToRay(mouse.position.ReadValue());
            Plane layerPlane = new Plane(
                Vector3.up, new Vector3(0f, _factoryController.SelectedLayerWorldY, 0f));
            if (!layerPlane.Raycast(ray, out float distance) || distance < 0f)
                return false;

            Vector3 point = ray.GetPoint(distance);
            position = new Vector3Int(
                Mathf.FloorToInt(point.x),
                _factoryController.SelectedLayerWorldY,
                Mathf.FloorToInt(point.z));
            return true;
        }

        private void TryPlaceFactoryBlockAtCursor(Mouse mouse)
        {
            if (_inventory == null || _inventory.SelectedStack.IsEmpty ||
                !_factoryController.IsFactoryItem(_inventory.SelectedItem) ||
                !ItemCatalog.TryGetVoxelType(_inventory.SelectedItem, out VoxelType voxel) ||
                !TryGetBuildCell(mouse, out Vector3Int position))
                return;

            CardinalDir facing = _factoryController.GetFacingTowardPlayer(
                transform.position, position);
            if (!_factoryController.TryPlaceFactoryBlock(position, voxel, facing))
                return;

            if (!_inventory.TryConsumeSelected(1))
                _world.TrySetVoxel(position, VoxelType.Air);
        }

        private void TryRemoveFactoryBlockAtCursor(Mouse mouse)
        {
            if (_inventory == null || _factoryController == null ||
                !TryGetBuildCell(mouse, out Vector3Int position) ||
                !_factoryController.TryRemoveFactoryBlock(position, out VoxelType removedType))
                return;

            if (!ItemCatalog.TryGetItemForVoxel(removedType, out ItemKind item))
                return;

            int remaining = _inventory.AddItem(item, 1);
            if (remaining > 0)
            {
                DroppedItemPickup.Spawn(
                    item, remaining,
                    new Vector3(position.x + 0.5f, position.y + 0.9f, position.z + 0.5f),
                    Vector3.up);
            }
        }

        private void HandleLook(Mouse mouse)
        {
            if (mouse == null || _viewCamera == null)
                return;

            Vector2 delta = mouse.delta.ReadValue();
            transform.Rotate(Vector3.up, delta.x * mouseSensitivity, Space.Self);
            _pitch = Mathf.Clamp(_pitch - delta.y * mouseSensitivity, minimumPitch, maximumPitch);
            _viewCamera.transform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        private void HandleMovement(Keyboard keyboard)
        {
            if (keyboard == null || _characterController == null)
                return;

            Vector2 input = Vector2.zero;
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) input.y += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) input.y -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) input.x += 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) input.x -= 1f;
            input = Vector2.ClampMagnitude(input, 1f);

            bool sprinting = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            float speed = sprinting ? sprintSpeed : walkSpeed;
            Vector3 horizontal = (transform.right * input.x + transform.forward * input.y) * speed;

            if (_characterController.isGrounded && _verticalVelocity < 0f)
                _verticalVelocity = -2f;

            if (keyboard.spaceKey.wasPressedThisFrame && _characterController.isGrounded)
                _verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);

            _verticalVelocity += gravity * Time.deltaTime;
            _characterController.Move((horizontal + Vector3.up * _verticalVelocity) * Time.deltaTime);
        }

        private void HandleVoxelInput(Mouse mouse, bool pistolEquipped)
        {
            if (mouse == null || _viewCamera == null || _world == null || !_world.IsReady)
                return;

            if (mouse.leftButton.wasPressedThisFrame)
            {
                if (pistolEquipped)
                    _weapon.Fire();
                else
                    TryDig();
            }
            else if (mouse.rightButton.wasPressedThisFrame)
            {
                TryPlaceSelectedBlock();
            }
            else if (mouse.middleButton.wasPressedThisFrame)
            {
                TryHammerTarget();
            }
        }

        private void TryDig()
        {
            Ray ray = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
            if (!_world.RaycastVoxels(
                ray, interactionReach,
                out Vector3Int voxelPosition,
                out _,
                out Vector3Int hitNormal,
                out float hitDistance))
                return;

            VoxelType voxel = _world.GetVoxel(voxelPosition);
            if (voxel == VoxelType.Air || !_world.TrySetVoxel(voxelPosition, VoxelType.Air))
                return;

            if (_inventory != null && ItemCatalog.TryGetItemForVoxel(voxel, out ItemKind item))
            {
                int remaining = _inventory.AddItem(item, 1);
                if (remaining > 0)
                {
                    Vector3 dropPosition = ray.origin + ray.direction.normalized * hitDistance;
                    DroppedItemPickup.Spawn(
                        item, remaining, dropPosition + (Vector3)hitNormal * 0.2f,
                        hitNormal == Vector3Int.zero ? -ray.direction : hitNormal);
                }
            }
        }

        private void TryHammerTarget()
        {
            if (_world == null || _viewCamera == null)
                return;

            Ray ray = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
            if (!_world.RaycastVoxels(ray, interactionReach,
                out Vector3Int position, out _, out _, out _))
                return;

            VoxelType voxel = _world.GetVoxel(position);
            if (!VoxelConstants.IsSolid(voxel) ||
                FactoryGridController.TryGetBuildingType(voxel, out _))
                return;

            VoxelHammerState current = _world.GetHammerState(position);
            int currentState = (byte)current;
            int manualStateCount = VoxelHammerStateEncoding.ManualStateCount;
            VoxelHammerState next = (VoxelHammerState)(
                currentState >= manualStateCount
                    ? 0
                    : (currentState + 1) % manualStateCount);
            if (_world.TrySetHammerState(position, next))
                _world.SaveNow();
        }

        private void TryHammerBuildCell(Mouse mouse)
        {
            if (_world == null || !TryGetBuildCell(mouse, out Vector3Int position))
                return;

            VoxelType voxel = _world.GetVoxel(position);
            if (!VoxelConstants.IsSolid(voxel) ||
                FactoryGridController.TryGetBuildingType(voxel, out _))
                return;

            VoxelHammerState current = _world.GetHammerState(position);
            int currentState = (byte)current;
            int manualStateCount = VoxelHammerStateEncoding.ManualStateCount;
            VoxelHammerState next = (VoxelHammerState)(
                currentState >= manualStateCount
                    ? 0
                    : (currentState + 1) % manualStateCount);
            if (_world.TrySetHammerState(position, next))
                _world.SaveNow();
        }

        private void TryPlaceSelectedBlock()
        {
            if (_inventory != null && _inventory.SelectedItem == ItemKind.WaterBucket)
            {
                TryPourWaterFromBucket();
                return;
            }

            if (_inventory == null || _inventory.SelectedStack.IsEmpty ||
                !ItemCatalog.TryGetVoxelType(_inventory.SelectedItem, out VoxelType voxel))
                return;

            Ray ray = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
            if (!_world.RaycastVoxels(
                ray, interactionReach,
                out _,
                out Vector3Int targetPosition,
                out _,
                out _))
                return;

            if (_world.GetVoxel(targetPosition) != VoxelType.Air ||
                !_world.IsChunkLoadedAt(targetPosition))
                return;

            Bounds blockBounds = new Bounds(
                targetPosition + Vector3.one * 0.5f, Vector3.one);
            if (_characterController != null &&
                _characterController.bounds.Intersects(blockBounds))
                return;

            bool factoryItem = _factoryController != null &&
                               _factoryController.IsFactoryItem(_inventory.SelectedItem);

            CardinalDir facing = factoryItem
                ? _factoryController.GetFacingTowardPlayer(transform.position, targetPosition)
                : CardinalDir.North;
            bool placed = factoryItem
                ? _factoryController.TryPlaceFactoryBlock(targetPosition, voxel, facing)
                : _world.TrySetVoxel(targetPosition, voxel);

            if (!placed)
                return;

            if (!_inventory.TryConsumeSelected(1))
                _world.TrySetVoxel(targetPosition, VoxelType.Air);
        }

        private void TryPourWaterFromBucket()
        {
            if (_world == null || _viewCamera == null || !_world.IsReady)
                return;

            Ray ray = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
            if (!_world.RaycastVoxels(
                ray, interactionReach,
                out _, out Vector3Int targetPosition, out _, out _))
                return;

            if (!_world.IsChunkLoadedAt(targetPosition))
                return;

            // The raycast's previous-empty cell is directly beside the surface hit.
            // Allow an existing partial water cell to be topped up, but never overwrite
            // a solid voxel (including a shaped voxel containing liquid in its free volume).
            VoxelType targetType = _world.GetVoxel(targetPosition);
            if (targetType != VoxelType.Air && targetType != VoxelType.Water)
                return;

            Bounds waterBounds = new Bounds(
                targetPosition + Vector3.one * 0.5f, Vector3.one);
            if (_characterController != null &&
                _characterController.bounds.Intersects(waterBounds))
                return;

            // Water is stored independently from inventory items, so the bucket is not consumed.
            _world.TrySetVoxel(targetPosition, VoxelType.Water);
        }

        private void UpdatePlacementGhost()
        {
            if (_inventory == null || _viewCamera == null || _world == null ||
                _inventory.SelectedStack.IsEmpty ||
                !ItemCatalog.TryGetVoxelType(_inventory.SelectedItem, out VoxelType voxel))
            {
                ClearPlacementGhost();
                return;
            }

            bool isFactory = _factoryController != null &&
                             _factoryController.IsFactoryItem(_inventory.SelectedItem);
            Vector3Int target;
            bool valid;

            if (_factoryBuildMode)
            {
                Mouse mouse = Mouse.current;
                if (!isFactory || mouse == null || !TryGetBuildCell(mouse, out target))
                {
                    ClearPlacementGhost();
                    return;
                }
                valid = _factoryController.CanPlaceFactoryBlock(target, voxel);
            }
            else
            {
                Ray ray = new Ray(_viewCamera.transform.position, _viewCamera.transform.forward);
                if (!_world.RaycastVoxels(ray, interactionReach,
                    out _, out target, out _, out _))
                {
                    ClearPlacementGhost();
                    return;
                }

                valid = _world.IsChunkLoadedAt(target) &&
                        _world.GetVoxel(target) == VoxelType.Air;
                if (isFactory)
                    valid &= _factoryController.CanPlaceFactoryBlock(target, voxel);
                if (_characterController != null)
                {
                    Bounds bounds = new Bounds(target + Vector3.one * 0.5f, Vector3.one);
                    valid &= !_characterController.bounds.Intersects(bounds);
                }
            }

            if (!valid)
            {
                ClearPlacementGhost();
                return;
            }

            CardinalDir facing = isFactory
                ? _factoryController.GetFacingTowardPlayer(transform.position, target)
                : CardinalDir.North;

            if (_placementGhost == null ||
                _placementGhostItem != _inventory.SelectedItem ||
                _placementGhostIsFactory != isFactory ||
                (isFactory && _placementGhostFacing != facing))
            {
                ClearPlacementGhost();
                _placementGhost = isFactory
                    ? _factoryController.CreatePlacementGhost(voxel, facing, target)
                    : CreateBlockPlacementGhost(_inventory.SelectedItem);
                _placementGhostItem = _inventory.SelectedItem;
                _placementGhostIsFactory = isFactory;
                _placementGhostFacing = facing;
                if (_placementGhost == null)
                    return;
            }

            _placementGhost.transform.position =
                new Vector3(target.x + 0.5f, target.y + 0.5f, target.z + 0.5f);
            _placementGhost.SetActive(true);
        }

        private GameObject CreateBlockPlacementGhost(ItemKind item)
        {
            GameObject ghost = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ghost.name = "Block Placement Ghost";
            ghost.transform.localScale = Vector3.one * 0.8f;

            Collider collider = ghost.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
                Destroy(collider);
            }

            ItemCatalog.TryGetVoxelType(item, out VoxelType voxelType);
            Material sourceMaterial = _world.GetVoxelMaterial(voxelType);
            Shader shader = sourceMaterial != null ? sourceMaterial.shader :
                Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");

            // Copy the same procedural voxel texture/material used by the placed block.
            var material = sourceMaterial != null
                ? new Material(sourceMaterial)
                : new Material(shader);
            material.name = "Placement Ghost " + item;
            Color color = sourceMaterial != null
                ? material.color : ItemCatalog.GetColor(item);
            if (color == Color.clear)
                color = Color.white;
            color.a = 0.5f;
            ConfigureTransparentMaterial(material, color);
            Renderer renderer = ghost.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ghost;
        }

        private static void ConfigureTransparentMaterial(Material material, Color color)
        {
            if (material == null)
                return;
            material.color = color;
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Mode"))
                material.SetFloat("_Mode", 3f);
            if (material.HasProperty("_SrcBlend"))
                material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite"))
                material.SetInt("_ZWrite", 0);
            material.DisableKeyword("_ALPHATEST_ON");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.renderQueue = (int)RenderQueue.Transparent;
        }

        private void ClearPlacementGhost()
        {
            if (_placementGhost != null)
            {
                Renderer[] renderers = _placementGhost.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    Material material = renderers[i].sharedMaterial;
                    if (material != null)
                        Destroy(material);
                }
                Destroy(_placementGhost);
            }

            _placementGhost = null;
            _placementGhostItem = ItemKind.None;
            _placementGhostIsFactory = false;
        }

        private void DrawFactoryGridOverlay()
        {
            if (_viewCamera == null)
                return;

            float pixelsPerUnit = Screen.height / (2f * _viewCamera.orthographicSize);
            if (pixelsPerUnit < 1f)
                return;

            float firstX = Screen.width * 0.5f +
                           (Mathf.Floor(_viewCamera.transform.position.x) -
                            _viewCamera.transform.position.x) * pixelsPerUnit;
            float firstY = Screen.height * 0.5f -
                           (Mathf.Floor(_viewCamera.transform.position.z) -
                            _viewCamera.transform.position.z) * pixelsPerUnit;

            GUI.color = new Color(0.82f, 0.88f, 0.92f, 0.16f);
            for (float x = firstX; x <= Screen.width; x += pixelsPerUnit)
                GUI.DrawTexture(new Rect(Mathf.Round(x), 0f, 1f, Screen.height), Texture2D.whiteTexture);
            for (float x = firstX - pixelsPerUnit; x >= 0f; x -= pixelsPerUnit)
                GUI.DrawTexture(new Rect(Mathf.Round(x), 0f, 1f, Screen.height), Texture2D.whiteTexture);
            for (float y = firstY; y <= Screen.height; y += pixelsPerUnit)
                GUI.DrawTexture(new Rect(0f, Mathf.Round(y), Screen.width, 1f), Texture2D.whiteTexture);
            for (float y = firstY - pixelsPerUnit; y >= 0f; y -= pixelsPerUnit)
                GUI.DrawTexture(new Rect(0f, Mathf.Round(y), Screen.width, 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void DrawBuildCellCursor()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || _factoryController == null ||
                !TryGetBuildCell(mouse, out Vector3Int position))
                return;

            bool valid = _inventory != null && !_inventory.SelectedStack.IsEmpty &&
                         _factoryController.IsFactoryItem(_inventory.SelectedItem) &&
                         ItemCatalog.TryGetVoxelType(_inventory.SelectedItem, out VoxelType voxel) &&
                         _factoryController.CanPlaceFactoryBlock(position, voxel);

            Vector3 screen = _viewCamera.WorldToScreenPoint(
                new Vector3(position.x + 0.5f, position.y + 0.03f, position.z + 0.5f));
            if (screen.z <= 0f)
                return;

            float pixelsPerUnit = Screen.height / (2f * _viewCamera.orthographicSize);
            Rect cell = new Rect(
                screen.x - pixelsPerUnit * 0.5f,
                Screen.height - screen.y - pixelsPerUnit * 0.5f,
                pixelsPerUnit, pixelsPerUnit);

            GUI.color = valid
                ? new Color(0.25f, 0.90f, 0.48f, 0.9f)
                : new Color(0.95f, 0.34f, 0.24f, 0.85f);
            GUI.Box(cell, GUIContent.none);
            GUI.color = Color.white;
        }

        private void DrawFactoryBuildModeHud()
        {
            if (_factoryController == null)
                return;

            DrawFactoryGridOverlay();
            DrawBuildCellCursor();

            GUI.color = new Color(0.035f, 0.045f, 0.055f, 0.88f);
            GUI.DrawTexture(new Rect(14f, 12f, 540f, 94f), Texture2D.whiteTexture);
            GUI.color = new Color(0.96f, 0.82f, 0.48f);
            GUI.Label(new Rect(28f, 18f, 500f, 24f),
                "FACTORY BUILD MODE  |  LAYER " + _factoryController.SelectedLayer +
                "  |  WORLD Y " + _factoryController.SelectedLayerWorldY, GUI.skin.label);
            GUI.color = Color.white;

            string selected = _inventory != null && !_inventory.SelectedStack.IsEmpty
                ? ItemCatalog.GetDisplayName(_inventory.SelectedItem) +
                  "  x" + _inventory.SelectedStack.Count
                : "No item selected";
            GUI.Label(new Rect(28f, 43f, 500f, 20f),
                "Selected: " + selected + "    New machine output faces you",
                GUI.skin.label);
            GUI.Label(new Rect(28f, 66f, 520f, 26f),
                "WASD: pan   Wheel: zoom   PgUp/PgDn: layer   Aim + R: rotate   Left: place   Right: remove   Middle: hammer   B/Esc: exit",
                GUI.skin.label);

            GUI.color = new Color(0.025f, 0.035f, 0.045f, 0.82f);
            GUI.DrawTexture(new Rect(14f, Screen.height - 39f, 420f, 26f), Texture2D.whiteTexture);
            GUI.color = new Color(0.86f, 0.90f, 0.94f);
            GUI.Label(new Rect(24f, Screen.height - 36f, 400f, 20f),
                "Factory machines require a solid support block directly below them.",
                GUI.skin.label);
            GUI.color = Color.white;
        }

        private void OnGUI()
        {
            if (_factoryBuildMode)
            {
                DrawFactoryBuildModeHud();
                return;
            }

            if (_inventory == null || _factoryController == null ||
                !_factoryController.IsFactoryItem(_inventory.SelectedItem))
                return;

            GUI.color = new Color(0.95f, 0.80f, 0.42f);
            GUI.Label(new Rect(16f, 42f, 420f, 22f),
                "Output faces you on placement. Aim at a machine and press R to rotate.", GUI.skin.label);
            GUI.color = Color.white;
        }

        private void OnDisable()
        {
            ClearPlacementGhost();
            if (_factoryBuildMode)
                ExitFactoryBuildMode();

            Cursor.visible = true;
            if (Cursor.lockState == CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.None;
        }
    }
}