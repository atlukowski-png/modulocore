using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Reclaim.Game;
using Reclaim.VoxelWorld;

namespace Reclaim.EditorTools
{
    /// <summary>
    /// Rebuilds the active scene as a clean Project Reclaim bootstrap scene.
    /// Terrain, factory systems and player are created from currently imported scripts in Play Mode.
    /// </summary>
    public sealed class ProjectReclaimSceneBuilder : EditorWindow
    {
        private const string DefaultScenePath = "Assets/Scenes/ProjectReclaim.unity";

        [MenuItem("Tools/Project Reclaim/Scene Builder")]
        public static void OpenWindow()
        {
            GetWindow<ProjectReclaimSceneBuilder>("Project Reclaim Builder");
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Full Scene Rebuild", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Replaces every object in the active scene with the Project Reclaim runtime bootstrap. " +
                "The voxel world, factory systems and player are rebuilt from the latest imported project code when you enter Play Mode. " +
                "A timestamped copy of the previous scene is saved under Backups first.",
                MessageType.Warning);

            Scene activeScene = SceneManager.GetActiveScene();
            EditorGUILayout.LabelField("Active scene", activeScene.name);
            EditorGUILayout.SelectableLabel(
                string.IsNullOrEmpty(activeScene.path) ? "Unsaved Scene" : activeScene.path,
                EditorStyles.textField,
                GUILayout.Height(EditorGUIUtility.singleLineHeight));

            GUILayout.Space(10f);
            EditorGUILayout.LabelField("World Generation", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "Active world seed",
                ProjectReclaimWorldReset.GetCurrentWorldSeed().ToString());
            using (new EditorGUI.DisabledScope(
                EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying))
            {
                if (GUILayout.Button("New World — Delete Old Save & Reload Chunks", GUILayout.Height(36f)))
                    ProjectReclaimWorldReset.RequestNewWorld();
            }
            EditorGUILayout.HelpBox(
                "Creates a fresh unused seed, waits for Play Mode to save and shut down, permanently deletes the old seed's world folder (chunks, factory layout and inventory), then restarts Play Mode to generate the new world.",
                MessageType.Warning);

            GUILayout.Space(10f);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Rebuild Current Scene", GUILayout.Height(34f)))
                    RebuildCurrentScene(false);

                if (GUILayout.Button("Rebuild Scene && Enter Play Mode", GUILayout.Height(30f)))
                    RebuildCurrentScene(true);
            }

            EditorGUILayout.HelpBox(
                "The tool does not modify Build Settings or Project Settings. The rebuilt scene generates its world when played.",
                MessageType.Info);
        }

        private static bool RebuildCurrentScene(bool enterPlayMode)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return false;

            Scene activeScene = SceneManager.GetActiveScene();
            string targetPath = IsProjectAssetPath(activeScene.path)
                ? activeScene.path
                : DefaultScenePath;

            if (!EditorUtility.DisplayDialog(
                    "Rebuild Project Reclaim Scene",
                    "This removes all objects from the active scene and replaces them with the runtime bootstrap. " +
                    "The previous scene is copied to a timestamped Backups folder before replacement.",
                    "Rebuild Scene",
                    "Cancel"))
                return false;

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return false;

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(targetPath) != null)
            {
                string backupPath = CreateBackupPath(targetPath);
                if (!AssetDatabase.CopyAsset(targetPath, backupPath))
                {
                    Debug.LogError("Project Reclaim Scene Builder: backup failed; the active scene was not replaced.");
                    return false;
                }
                Debug.Log("Project Reclaim Scene Builder: backup created at " + backupPath);
            }

            Scene rebuiltScene = EditorSceneManager.NewScene(
                NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var runtimeRoot = new GameObject("Project Reclaim Runtime");
            runtimeRoot.AddComponent<VoxelSandboxBootstrap>();

            EditorSceneManager.MarkSceneDirty(rebuiltScene);
            if (!EditorSceneManager.SaveScene(rebuiltScene, targetPath))
            {
                Debug.LogError("Project Reclaim Scene Builder: failed to save rebuilt scene at " + targetPath);
                return false;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Selection.activeGameObject = runtimeRoot;
            SceneView.RepaintAll();
            Debug.Log("Project Reclaim Scene Builder: rebuilt " + targetPath +
                      ". Enter Play Mode to regenerate terrain, factories and the player.");

            if (enterPlayMode)
                EditorApplication.isPlaying = true;

            return true;
        }

        private static bool IsProjectAssetPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   path.StartsWith("Assets/", StringComparison.Ordinal) &&
                   path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
        }

        private static string CreateBackupPath(string scenePath)
        {
            string directory = Path.GetDirectoryName(scenePath).Replace("\\", "/");
            string sceneName = Path.GetFileNameWithoutExtension(scenePath);
            string backupFolder = directory + "/Backups";
            if (!AssetDatabase.IsValidFolder(backupFolder))
                AssetDatabase.CreateFolder(directory, "Backups");

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupPath = backupFolder + "/" + sceneName + "_backup_" + stamp + ".unity";
            int suffix = 1;
            while (AssetDatabase.LoadAssetAtPath<SceneAsset>(backupPath) != null)
                backupPath = backupFolder + "/" + sceneName + "_backup_" + stamp + "_" + suffix++ + ".unity";
            return backupPath;
        }
    }


    /// <summary>
    /// Coordinates a destructive world reset across Play Mode shutdown. Runtime managers
    /// save from OnDisable/OnDestroy, so old data is only removed after Unity enters Edit Mode.
    /// </summary>
    [InitializeOnLoad]
    internal static class ProjectReclaimWorldReset
    {
        private const string PendingKey = "ProjectReclaim.NewWorld.Pending";
        private const string OldSeedKey = "ProjectReclaim.NewWorld.OldSeed";
        private const string NewSeedKey = "ProjectReclaim.NewWorld.NewSeed";

        static ProjectReclaimWorldReset()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        public static int GetCurrentWorldSeed()
        {
            if (EditorApplication.isPlaying)
            {
                VoxelWorldManager liveWorld = UnityEngine.Object.FindFirstObjectByType<VoxelWorldManager>();
                if (liveWorld != null)
                    return liveWorld.WorldSeed;
            }

            return PlayerPrefs.GetInt(VoxelWorldManager.ActiveWorldSeedPreferenceKey, 1798);
        }

        public static void RequestNewWorld()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying)
                return;

            int oldSeed = GetCurrentWorldSeed();
            int newSeed = GenerateUnusedSeed(oldSeed);
            bool confirmed = EditorUtility.DisplayDialog(
                "Create a New Project Reclaim World",
                $"This will stop Play Mode, allow the current world to save, permanently delete World_{oldSeed} (including chunk edits, factory buildings and player inventory), then start a fresh world using seed {newSeed}. Other seed folders are not touched.",
                "Delete Old World & Generate",
                "Cancel");
            if (!confirmed)
                return;

            EditorPrefs.SetInt(OldSeedKey, oldSeed);
            EditorPrefs.SetInt(NewSeedKey, newSeed);
            EditorPrefs.SetBool(PendingKey, true);

            if (EditorApplication.isPlaying)
            {
                // OnDisable/OnDestroy save the current world as Play Mode exits.
                // Deletion is deferred until the EnteredEditMode notification.
                EditorApplication.isPlaying = false;
                return;
            }

            CompleteResetAndRestart();
        }

        private static int GenerateUnusedSeed(int currentSeed)
        {
            var random = new System.Random(unchecked(Environment.TickCount * 397 ^ Guid.NewGuid().GetHashCode()));
            for (int attempt = 0; attempt < 4096; attempt++)
            {
                int candidate = random.Next(1, int.MaxValue);
                if (candidate != currentSeed &&
                    !Directory.Exists(ChunkSaveStore.GetWorldDirectory(candidate)))
                    return candidate;
            }

            throw new IOException("Could not find an unused world seed after 4096 attempts.");
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode &&
                EditorPrefs.GetBool(PendingKey, false))
                CompleteResetAndRestart();
        }

        private static void CompleteResetAndRestart()
        {
            if (!EditorPrefs.GetBool(PendingKey, false))
                return;

            int oldSeed = EditorPrefs.GetInt(OldSeedKey);
            int newSeed = EditorPrefs.GetInt(NewSeedKey);
            try
            {
                DeleteWorldFolderSafely(oldSeed);
                PlayerPrefs.SetInt(VoxelWorldManager.ActiveWorldSeedPreferenceKey, newSeed);
                PlayerPrefs.Save();

                ClearPendingReset();
                Debug.Log(
                    $"Project Reclaim: deleted world seed {oldSeed}, selected new seed {newSeed}, and will reload chunks.");
                EditorApplication.delayCall += () =>
                {
                    if (!EditorApplication.isPlayingOrWillChangePlaymode)
                        EditorApplication.isPlaying = true;
                };
            }
            catch (Exception exception)
            {
                ClearPendingReset();
                Debug.LogError("Project Reclaim: new-world reset failed. The new world was not started. " + exception);
                EditorUtility.DisplayDialog(
                    "New World Reset Failed",
                    "The old world folder could not be safely deleted. The active seed was not changed.\n\n" +
                    exception.Message,
                    "OK");
            }
        }

        private static void DeleteWorldFolderSafely(int seed)
        {
            string root = Path.GetFullPath(Path.Combine(Application.persistentDataPath, "ProjectReclaim"));
            string target = Path.GetFullPath(ChunkSaveStore.GetWorldDirectory(seed));
            string expectedName = "World_" + seed;
            string parent = Path.GetDirectoryName(target);
            string name = Path.GetFileName(target);

            if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(name, expectedName, StringComparison.Ordinal))
                throw new IOException("Refused to delete a path outside the expected ProjectReclaim/World_<seed> folder.");

            if (Directory.Exists(target))
                Directory.Delete(target, true);
        }

        private static void ClearPendingReset()
        {
            EditorPrefs.DeleteKey(PendingKey);
            EditorPrefs.DeleteKey(OldSeedKey);
            EditorPrefs.DeleteKey(NewSeedKey);
        }
    }

}
