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

        private CharacterController _characterController;
        private VoxelWorldManager _world;
        private Camera _viewCamera;
        private PlayerInventory _inventory;
        private InventoryUI _inventoryUI;
        private GlockWeapon _weapon;
        private FactoryGridController _factoryController;
        private float _verticalVelocity;
        private float _pitch;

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

            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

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

            // The DDA returns the last traversed empty cell, so the target is always the
            // directly adjacent grid cell. No floating-point hit.point +/- epsilon rounding.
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

        private void OnGUI()
        {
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
            Cursor.visible = true;
            if (Cursor.lockState == CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.None;
        }
    }
}
