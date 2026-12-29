using UnityEngine;
using UnityEngine.InputSystem;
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
        private float _verticalVelocity;
        private float _pitch;

        public void Initialize(VoxelWorldManager world, Camera viewCamera)
        {
            _world = world;
            _viewCamera = viewCamera;
            _characterController = GetComponent<CharacterController>();
        }

        private void Awake()
        {
            _characterController = GetComponent<CharacterController>();
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                Cursor.lockState = CursorLockMode.None;

            if (keyboard != null && keyboard.f5Key.wasPressedThisFrame && _world != null)
            {
                _world.SaveNow();
                Debug.Log($"Project Reclaim: saved modified chunks to {_world.SaveDirectory}");
            }

            if (mouse != null && mouse.leftButton.wasPressedThisFrame &&
                Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                return;
            }

            if (Cursor.lockState == CursorLockMode.Locked)
            {
                HandleLook(mouse);
                HandleVoxelInput(mouse);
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

        private void HandleVoxelInput(Mouse mouse)
        {
            if (mouse == null || _viewCamera == null || _world == null || !_world.IsReady)
                return;

            if (mouse.leftButton.wasPressedThisFrame)
                TryDig();
            else if (mouse.rightButton.wasPressedThisFrame)
                TryPlaceFloor();
        }

        private void TryDig()
        {
            if (!Physics.Raycast(
                _viewCamera.transform.position,
                _viewCamera.transform.forward,
                out RaycastHit hit,
                interactionReach,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore))
                return;

            if (hit.collider == _characterController)
                return;

            Vector3 pointInsideBlock = hit.point - hit.normal * 0.025f;
            Vector3Int voxelPosition = Vector3Int.FloorToInt(pointInsideBlock);
            if (_world.GetVoxel(voxelPosition) != VoxelType.Air)
                _world.TrySetVoxel(voxelPosition, VoxelType.Air);
        }

        private void TryPlaceFloor()
        {
            if (!Physics.Raycast(
                _viewCamera.transform.position,
                _viewCamera.transform.forward,
                out RaycastHit hit,
                interactionReach,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore))
                return;

            if (hit.collider == _characterController)
                return;

            Vector3 pointOutsideBlock = hit.point + hit.normal * 0.025f;
            Vector3Int targetPosition = Vector3Int.FloorToInt(pointOutsideBlock);
            if (_world.GetVoxel(targetPosition) != VoxelType.Air)
                return;

            var blockBounds = new Bounds(targetPosition + Vector3.one * 0.5f, Vector3.one);
            if (_characterController != null && _characterController.bounds.Intersects(blockBounds))
                return;

            _world.TrySetVoxel(targetPosition, VoxelType.FactoryFloor);
        }

        private void OnDisable()
        {
            Cursor.visible = true;
            if (Cursor.lockState == CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.None;
        }
    }
}
