using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Persistent Inspector configuration for near voxel chunks and the distant terrain LOD field.
    /// Edit Assets/Resources/ProjectReclaimWorldSettings.asset; changes take effect on the next Play Mode start.
    /// </summary>
    [CreateAssetMenu(
        fileName = "ProjectReclaimWorldSettings",
        menuName = "Project Reclaim/World Render Settings")]
    public sealed class VoxelWorldRenderSettings : ScriptableObject
    {
        [Header("Voxel streaming distance (16 voxels per chunk)")]
        [Min(2)] public int nearVoxelDataRadiusChunks = 5;
        [Min(32)] public int renderRadiusChunks = 128;

        [Header("Hierarchical distant terrain LOD")]
        [Header("Player priority neighborhood (3x3 chunks)")]
        [Range(1, 16)] public int priorityChunkWorkOperationsPerFrame = 8;
        [Min(1f)] public float priorityChunkWorkBudgetMilliseconds = 6f;

        [Header("Background streaming work")]
        [Range(1, 8)] public int maxChunkWorkOperationsPerFrame = 4;
        [Min(0.5f)] public float chunkWorkBudgetMilliseconds = 3f;
        [Range(32, 4096)] public int distantTileWorkItemsPerFrame = 768;
        [Range(0.25f, 4f)] public float distantTileWorkBudgetMilliseconds = 1.25f;
        [Range(1, 12)] public int maxColumnRenderRebuildsPerFrame = 4;
        [Min(0.001f)] public float chunkLoadIntervalSeconds = 0.001f;
        [Min(0.001f)] public float dirtyRebuildIntervalSeconds = 0.002f;
        [Min(0.001f)] public float minimumChunkWorkSpacingSeconds = 0.001f;

        private void OnValidate()
        {
            nearVoxelDataRadiusChunks = Mathf.Clamp(nearVoxelDataRadiusChunks, 2, 512);
            renderRadiusChunks = Mathf.Max(nearVoxelDataRadiusChunks + 1, renderRadiusChunks);
            priorityChunkWorkOperationsPerFrame =
                Mathf.Clamp(priorityChunkWorkOperationsPerFrame, 1, 16);
            priorityChunkWorkBudgetMilliseconds =
                Mathf.Max(1f, priorityChunkWorkBudgetMilliseconds);
            maxChunkWorkOperationsPerFrame = Mathf.Clamp(maxChunkWorkOperationsPerFrame, 1, 8);
            distantTileWorkItemsPerFrame = Mathf.Clamp(distantTileWorkItemsPerFrame, 32, 4096);
            distantTileWorkBudgetMilliseconds = Mathf.Clamp(distantTileWorkBudgetMilliseconds, 0.25f, 4f);
            maxColumnRenderRebuildsPerFrame = Mathf.Clamp(maxColumnRenderRebuildsPerFrame, 1, 12);
            chunkWorkBudgetMilliseconds = Mathf.Max(0.5f, chunkWorkBudgetMilliseconds);
            chunkLoadIntervalSeconds = Mathf.Max(0.001f, chunkLoadIntervalSeconds);
            dirtyRebuildIntervalSeconds = Mathf.Max(0.001f, dirtyRebuildIntervalSeconds);
            minimumChunkWorkSpacingSeconds = Mathf.Max(0.001f, minimumChunkWorkSpacingSeconds);
        }
    }
}
