using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    /// <summary>
    /// Creates the prototype world and player at runtime so the serialized starter scene
    /// can remain untouched.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public sealed class VoxelSandboxBootstrap : MonoBehaviour
    {
        private static bool _bootstrapCreated;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _bootstrapCreated = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InstallForSampleScene()
        {
            if (_bootstrapCreated)
                return;

            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || scene.name != "SampleScene")
                return;

            if (FindFirstObjectByType<VoxelSandboxBootstrap>() != null)
            {
                _bootstrapCreated = true;
                return;
            }

            _bootstrapCreated = true;
            new GameObject("Project Reclaim Runtime").AddComponent<VoxelSandboxBootstrap>();
        }

        private IEnumerator Start()
        {
            DisableTemplateCameras();

            var worldRoot = new GameObject("Voxel World");
            VoxelWorldManager world = worldRoot.AddComponent<VoxelWorldManager>();
            world.InitializeWorld();

            DynamiteSystem dynamite = worldRoot.AddComponent<DynamiteSystem>();
            dynamite.Initialize(world);

            FactoryGridController factory = worldRoot.AddComponent<FactoryGridController>();
            factory.Initialize(world);

            while (world != null && !world.IsReady)
                yield return null;

            if (world == null)
                yield break;

            CreatePlayer(world, factory);
        }

        private static void DisableTemplateCameras()
        {
            Camera[] cameras = FindObjectsByType<Camera>(FindObjectsSortMode.None);
            foreach (Camera sceneCamera in cameras)
            {
                if (sceneCamera == null)
                    continue;

                sceneCamera.enabled = false;
                AudioListener listener = sceneCamera.GetComponent<AudioListener>();
                if (listener != null)
                    listener.enabled = false;
            }
        }

        private static void CreatePlayer(VoxelWorldManager world, FactoryGridController factory)
        {
            var playerRoot = new GameObject("Player");
            playerRoot.transform.position = world.GetPlayerSpawnPosition();

            var characterController = playerRoot.AddComponent<CharacterController>();
            characterController.height = 1.8f;
            characterController.radius = 0.36f;
            characterController.center = new Vector3(0f, 0.9f, 0f);
            characterController.stepOffset = 0.35f;
            characterController.slopeLimit = 50f;
            characterController.skinWidth = 0.08f;

            var cameraObject = new GameObject("Player Camera");
            cameraObject.transform.SetParent(playerRoot.transform, false);
            cameraObject.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            cameraObject.transform.localRotation = Quaternion.identity;

            Camera playerCamera = cameraObject.AddComponent<Camera>();
            playerCamera.fieldOfView = 78f;
            playerCamera.nearClipPlane = 0.05f;
            playerCamera.farClipPlane = Mathf.Max(
                500f, world.RecommendedFarClipDistance);
            // The isometric inventory preview uses a dedicated layer that must never
            // be drawn into the first-person world camera.
            playerCamera.cullingMask &= ~(1 << 31);
            cameraObject.AddComponent<AudioListener>();

            playerRoot.AddComponent<PerformanceHud>();
            playerRoot.AddComponent<RuntimeStatsWindow>();

            PlayerInventory inventory = playerRoot.AddComponent<PlayerInventory>();
            inventory.Initialize(world);

            ItemIconAtlas iconAtlas = playerRoot.AddComponent<ItemIconAtlas>();
            iconAtlas.Initialize(world);

            InventoryUI inventoryUI = playerRoot.AddComponent<InventoryUI>();
            inventoryUI.Initialize(inventory, iconAtlas);

            GlockWeapon weapon = playerRoot.AddComponent<GlockWeapon>();
            weapon.Initialize(playerCamera, inventory);

            FirstPersonPlayerController controller =
                playerRoot.AddComponent<FirstPersonPlayerController>();
            controller.Initialize(world, playerCamera, inventory, inventoryUI, weapon, factory);
            world.SetStreamingTarget(playerRoot.transform);

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }
}
