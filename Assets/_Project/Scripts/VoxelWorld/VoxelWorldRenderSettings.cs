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
        [Header("Near voxel detail (16-voxel chunks)")]
        [Min(1)] public int fullDetailRadiusChunks = 5;
        [Min(6)] public int lod1OuterRadiusChunks = 15;

        [Header("Distant terrain LOD bands (outer radius, in chunks)")]
        [Min(16)] public int lod2OuterRadiusChunks = 25;
        [Min(26)] public int lod3OuterRadiusChunks = 45;
        [Min(46)] public int lod4OuterRadiusChunks = 64;
        [Min(65)] public int lod5OuterRadiusChunks = 96;
        [Min(97)] public int renderRadiusChunks = 128;

        [Header("Perceptual LOD quality")]
        [Range(1f, 4f)] public float lodTargetBlockScreenPixels = 2f;

        [Header("Player priority neighborhood (3x3 chunks)")]
        [Range(1, 16)] public int priorityChunkWorkOperationsPerFrame = 8;
        [Min(1f)] public float priorityChunkWorkBudgetMilliseconds = 6f;

        [Header("Background streaming work")]
        [Range(1, 8)] public int maxChunkWorkOperationsPerFrame = 4;
        [Min(0.5f)] public float chunkWorkBudgetMilliseconds = 3f;
        [Range(1, 4)] public int distantTileBuildsPerFrame = 1;
        [Range(1, 12)] public int maxColumnRenderRebuildsPerFrame = 4;
        [Min(0.001f)] public float chunkLoadIntervalSeconds = 0.001f;
        [Min(0.001f)] public float dirtyRebuildIntervalSeconds = 0.002f;
        [Min(0.001f)] public float minimumChunkWorkSpacingSeconds = 0.001f;

        private void OnValidate()
        {
            fullDetailRadiusChunks = Mathf.Clamp(fullDetailRadiusChunks, 1, 64);
            lod1OuterRadiusChunks = Mathf.Max(fullDetailRadiusChunks + 1, lod1OuterRadiusChunks);
            lod2OuterRadiusChunks = Mathf.Max(lod1OuterRadiusChunks + 1, lod2OuterRadiusChunks);
            lod3OuterRadiusChunks = Mathf.Max(lod2OuterRadiusChunks + 1, lod3OuterRadiusChunks);
            lod4OuterRadiusChunks = Mathf.Max(lod3OuterRadiusChunks + 1, lod4OuterRadiusChunks);
            lod5OuterRadiusChunks = Mathf.Max(lod4OuterRadiusChunks + 1, lod5OuterRadiusChunks);
            renderRadiusChunks = Mathf.Max(lod5OuterRadiusChunks + 1, renderRadiusChunks);
            lodTargetBlockScreenPixels =
                Mathf.Clamp(lodTargetBlockScreenPixels, 1f, 4f);
            priorityChunkWorkOperationsPerFrame =
                Mathf.Clamp(priorityChunkWorkOperationsPerFrame, 1, 16);
            priorityChunkWorkBudgetMilliseconds =
                Mathf.Max(1f, priorityChunkWorkBudgetMilliseconds);
            maxChunkWorkOperationsPerFrame = Mathf.Clamp(maxChunkWorkOperationsPerFrame, 1, 8);
            distantTileBuildsPerFrame = Mathf.Clamp(distantTileBuildsPerFrame, 1, 4);
            maxColumnRenderRebuildsPerFrame = Mathf.Clamp(maxColumnRenderRebuildsPerFrame, 1, 12);
            chunkWorkBudgetMilliseconds = Mathf.Max(0.5f, chunkWorkBudgetMilliseconds);
            chunkLoadIntervalSeconds = Mathf.Max(0.001f, chunkLoadIntervalSeconds);
            dirtyRebuildIntervalSeconds = Mathf.Max(0.001f, dirtyRebuildIntervalSeconds);
            minimumChunkWorkSpacingSeconds = Mathf.Max(0.001f, minimumChunkWorkSpacingSeconds);
        }
    }
}
