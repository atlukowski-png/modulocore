# Procedural terrain generation

## Terrain layers

The broad regional field still controls the five main plateau levels (sea level ±2 chunk layers). A second, shorter-scale warp field modifies the regional layer coordinate before terrace selection. This changes where neighboring flat regions meet without replacing the original large-scale biome layout.

Each of the five terrace layers now owns an independent two-scale Perlin height field. A broad octave (1/78 world-unit frequency) gives each layer its own regional displacement; a finer octave (1/27) breaks up long, uniform cliff segments. The two adjacent layer heights are constructed separately, including their own noise offsets, and only then blended by the continuous regional coordinate. This is important: adding one shared noise offset to both sides would move the two surfaces together without changing their relative height or steepness. The default amplitude remains 4.2 voxels, so the two fields can change adjacent-layer spacing while preserving vertical order. The noise weight is multiplied by the transition/hill mask and by the spawn-protection mask, so broad flat interiors retain their exact chunk-bottom heights.

## Cliff transitions and overhangs

The regional layer field and the resulting surface heights are sampled around each column. Cliff strength uses the stronger of the broad regional-layer gradient and the actual surface-height gradient. Because each neighboring terrace now has its own independently displaced elevation, their noise difference changes the actual transition slope instead of merely shifting both sides together. That local slope can raise the cliff strength enough to form a cliff corridor. The corridor position and tangent still follow the regional layer field, keeping its edge coherent instead of allowing local noise to make the cliff wander unpredictably. The corridor follows the warped field's contour, so its edge can bend and switch back rather than forming a straight line.

Across selected cliff corridors, a separate upper rock layer spans the boundary and tapers down on both sides. Its upper surface follows the higher adjacent terrace, anchoring the lip into that landmass instead of leaving a floating shelf. This is stored in the column profile separately from the primary ground height, allowing the voxel sampler to produce actual overhang geometry instead of filling every voxel below one height value.

Some overhang segments receive an arch opening. The opening is swept along the local cliff tangent, has a curved roof profile, and only removes material from the upper lip. It does not generate a deep tunnel or a full cave network. The remaining rock above the opening forms the arch roof.

## Spaghetti cave network

A separate deterministic 3D cave field carves winding tunnel paths below the primary terrain surface. It combines three independently seeded, oblique 2D Perlin projections of world X/Y/Z. Where the first and second field differences are both inside a narrow tolerance band, their intersection forms a tube-like 3D path. Because all samples use global coordinates and the world seed, paths line up across chunk boundaries and are repeatable.

- Tunnel scale: approximately 46 voxels.
- Initial intersection tolerance: 0.052.
- Minimum roof thickness: 8 voxels below the primary ground surface.
- Maximum depth: 42 voxels below the local surface, with a lower world-Y clip at -42 to fit the streamed vertical range.
- Spawn exclusion: a 60-voxel horizontal radius.
- Caves carve existing NaturalStone/DeepRock terrain to Air; no voxel IDs or save formats change.

This is a deliberately basic spaghetti network, not a full cave biome or simulated erosion system. The existing small seeded chamber is retained. Newly exposed cave floors and ceilings flow through the same post-fill hammer classifier as outdoor terrain.

## Erosion / weathering pass

A deterministic thermal transfer pass runs inside `GetColumnProfile` before any voxel types or hammer states are produced. It compares the central raw height with four samples around it. Material moves away from differences above the configured talus threshold, with a capped transfer amount. The pairwise transfer rule is symmetric, and flat regions have no height differences to erode. The manager fills all terrain voxels from these eroded profiles first, then runs a two-pass hammer-shape pass: mark shared lattice vertices with at least four Air neighbors, then resolve each voxel's eight-bit vertex mask through the baked lookup table.

The current pass is intentionally restrained: it softens abrupt height changes and noisy transition edges without washing away plateau interiors. It is a procedural generation pass, not a simulated rainfall or sediment-water transport system.

## Default controls

The controls are serialized on VoxelWorldManager:

- layerWarpAmplitude = 1.15: displacement in regional layer units before the five terrace levels are chosen.
- layerDetailAmplitude = 4.2: per-layer height displacement in voxel units, composed of independent broad (1/78) and fine (1/27) Perlin octaves with separate salts for each of the five terrace layers. Each layer's offset is applied to its own elevation before adjacent layers are blended; masked off in flat plateau interiors. The resulting surface gradient contributes to cliff-strength detection.
- cliffOverhangDepth = 13: maximum horizontal reach of upper cliff lips.
- thermalErosionStrength = 0.18: fraction of above-talus height difference transferred per sample pair.
- thermalErosionTalus = 1.35: height difference below which the thermal pass does nothing.

Every column profile is cached in global X/Z coordinates and reused by all six vertical chunks. Chunk boundaries therefore do not change noise, erosion, cliff, or arch placement.
