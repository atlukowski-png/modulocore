# Procedural terrain generation

## Terrain layers

The broad regional field still controls the five main plateau levels (sea level ±2 chunk layers). A second, shorter-scale warp field modifies the regional layer coordinate before terrace selection. This changes where neighboring flat regions meet without replacing the original large-scale biome layout.

Each of the five terrace layers uses its own deterministic Perlin detail field. Adjacent layer fields blend by the continuous regional coordinate, avoiding a noise discontinuity when the selected flat-layer index changes. Detail is multiplied by the transition/hill mask, so broad flat interiors retain their exact chunk-bottom heights. The detail becomes visible around terraces and rolling regions rather than roughening every factory platform.

## Cliff transitions and overhangs

The regional layer field is sampled around each column to estimate its local gradient. Where a terrace transition becomes steep, the generator narrows the transition into a cliff corridor. The corridor follows the warped field's contour, so its edge can bend and switch back rather than forming a straight line.

Across selected cliff corridors, a separate upper rock layer spans the boundary and tapers down on both sides. Its upper surface follows the higher adjacent terrace, anchoring the lip into that landmass instead of leaving a floating shelf. This is stored in the column profile separately from the primary ground height, allowing the voxel sampler to produce actual overhang geometry instead of filling every voxel below one height value.

Some overhang segments receive an arch opening. The opening is swept along the local cliff tangent, has a curved roof profile, and only removes material from the upper lip. It does not generate a deep tunnel or a full cave network. The remaining rock above the opening forms the arch roof.

## Erosion / weathering pass

A deterministic thermal transfer pass compares the central raw height with four samples around it. Material moves away from differences above the configured talus threshold, with a capped transfer amount. The pairwise transfer rule is symmetric, and flat regions have no height differences to erode.

The current pass is intentionally restrained: it softens abrupt height changes and noisy transition edges without washing away plateau interiors. It is a procedural generation pass, not a simulated rainfall or sediment-water transport system.

## Default controls

The controls are serialized on VoxelWorldManager:

- layerWarpAmplitude = 1.15: displacement in regional layer units before the five terrace levels are chosen.
- layerDetailAmplitude = 2.8: per-layer local detail in voxel-height units; masked off in flat plateau interiors.
- cliffOverhangDepth = 13: maximum horizontal reach of upper cliff lips.
- thermalErosionStrength = 0.18: fraction of above-talus height difference transferred per sample pair.
- thermalErosionTalus = 1.35: height difference below which the thermal pass does nothing.

Every column profile is cached in global X/Z coordinates and reused by all six vertical chunks. Chunk boundaries therefore do not change noise, erosion, cliff, or arch placement.
