using UnityEngine;
using UnityEngine.InputSystem;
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
        }

        private void Awake()
        {
            _characterController = GetComponent<CharacterController>();
        }

        private void Update()
        {
            if (_inventoryUI != null && _inventoryUI.IsOpen)
            {
                _verticalVelocity = 0f;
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
                _factoryController != null && _inventory != null &&
                _factoryController.IsFactoryItem(_inventory.SelectedItem))
            {
                _factoryController.RotateSelectedFacing();
            }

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

            if (keyboard.rKey.wasPressedThisFrame && _inventory != null &&
                _factoryController.IsFactoryItem(_inventory.SelectedItem))
                _factoryController.RotateSelectedFacing();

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

            if (!_factoryController.TryPlaceFactoryBlock(
                position, voxel, _factoryController.SelectedFacing))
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

        private void TryPlaceSelectedBlock()
        {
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

            bool placed = factoryItem
                ? _factoryController.TryPlaceFactoryBlock(
                    targetPosition, voxel, _factoryController.SelectedFacing)
                : _world.TrySetVoxel(targetPosition, voxel);

            if (!placed)
                return;

            if (!_inventory.TryConsumeSelected(1))
                _world.TrySetVoxel(targetPosition, VoxelType.Air);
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
                "Selected: " + selected + "    Facing: " + _factoryController.SelectedFacing,
                GUI.skin.label);
            GUI.Label(new Rect(28f, 66f, 520f, 26f),
                "WASD: pan   Wheel: zoom   PgUp/PgDn: layer   R: rotate   Left: place   Right: remove   B/Esc: exit",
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
            GUI.Label(new Rect(16f, 42f, 360f, 22f),
                "Machine output facing: " + _factoryController.SelectedFacing +
                "  (R to rotate)", GUI.skin.label);
            GUI.color = Color.white;
        }

        private void OnDisable()
        {
            if (_factoryBuildMode)
                ExitFactoryBuildMode();

            Cursor.visible = true;
            if (Cursor.lockState == CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.None;
        }
    }
}