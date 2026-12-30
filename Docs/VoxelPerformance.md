# Project Reclaim — voxel performance notes

## Current rendering strategy

- Chunk data remains 16×16×16 and remains the authoritative edit/save/collision unit.
- Ordinary terrain uses greedy meshing and a shared texture-array material with one terrain submesh per chunk.
- Water remains a separate transparent renderer because transparent sorting and blending differ from opaque terrain.
- In normal terrain view, vertical chunk meshes within the same X/Z column are combined into one render mesh. Individual chunk MeshColliders and water renderers stay separate.
- Factory-layer view restores individual chunk renderers and the legacy material layout.
- Combined render groups are deliberately one chunk wide in X/Z. Unity cannot individually frustum-cull pieces after they are combined, so larger horizontal groups should only be attempted after measuring extra off-screen rendering.

## Research-backed techniques and decisions

1. **Material consolidation / texture arrays** — implemented. Fourteen terrain materials share one texture-array shader/material, so an ordinary chunk uses one submesh.
2. **Greedy meshing** — implemented. Coplanar full-block faces with matching materials are merged into rectangles; shaped voxels remain on the detailed path.
3. **Empty and full chunk fast paths** — implemented. Empty chunks do not create render objects; all-full chunks only inspect boundary slices.
4. **Vertical render aggregation** — implemented. Up to six vertical chunk meshes in one X/Z column combine into one renderer; source colliders and water remain independent.
5. **Burst/Jobs + MeshData** — a strong future candidate for reducing CPU time in chunk meshing. It requires a data-oriented, UnityEngine-free meshing core and worker-safe buffers. The current mesher has static main-thread scratch buffers and must not be moved to jobs until those are removed or made per-job.
6. **Binary/bitset face masks** — a strong future candidate for accelerating visibility and greedy-mask generation. Benchmark it against the current small 16³ chunk; bit tricks are not automatically faster for small chunks.
7. **Occlusion culling** — potentially useful in enclosed caves but less predictable in open terrain. Measure before adding a portal or hierarchical occlusion system.
8. **Larger horizontal mesh groups** — not enabled. Larger bounds reduce draw calls further but can make Unity draw hidden geometry whenever any part of a group is visible.
9. **LOD / reduced detail** — not enabled because current requirements preserve full voxel geometry and material detail.

## Profiling checklist

Compare stationary and continuous movement in F3 Runtime Diagnostics. Record FPS, draw calls, batches, SetPass, GPU time, rendered chunks, render column groups, and column-combine time. If draw calls fall but GPU time rises, the aggregation bounds are too large or depth/shadow passes are dominating. Use Unity Frame Debugger to inspect which passes contribute the remaining draws.
