using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Reclaim.Game;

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
}
