# Procedural Surface Smoothing Rules

## Surface classification

Only a solid voxel with exactly one exposed vertical face is classified:

- Floor: the center voxel is solid, the cell above is air, and the cell below is solid.
- Cave ceiling: the center voxel is solid, the cell below is air, and the cell above is solid.
- Interior cells and cells with both vertical sides exposed remain FullBlock.

The manager captures the complete 3x3x3 neighborhood centered on each candidate surface voxel. The 27 solid/air values are packed into one uint. The standalone `VoxelHammerClassifier` applies deterministic rules to that snapshot; it has no dependency on PerlinTerrainGenerator, biome values, or surface-height profiles. The result is written into ChunkData's existing hammer-state byte before meshing. The mesher consumes the stored type and never infers a ramp from terrain noise.

## Half-slab rule

Inspect all 8 horizontally adjacent columns (cardinals and diagonals) across the three vertical cells in the stencil. If none contains a solid voxel, an exposed floor becomes HalfSlabBottom and an exposed cave ceiling becomes HalfSlabTop. Any local horizontal support keeps the voxel in the corner/ramp rules.

## Four-corner rule

Each of the four corners (SW, SE, NE, NW) has a fixed baked list of the four X/Z columns meeting at that grid vertex. Their local vertical occupancy is reduced to a relative surface level:

- Floors: a solid cell at Y+1 is level 2, a solid cell at Y is level 1, a solid cell only at Y-1 is level 0. An empty column is neutral at level 1.
- Cave ceilings: a solid cell at Y-1 is level -1, a solid cell at Y is level 0, and a solid cell only at Y+1 is level 1. An empty column is neutral at level 0.

For each corner, the rule sorts the four levels and takes the median (the mean of the two middle values). It clamps that median to the current voxel's vertical interval and quantizes it to the existing packed corner values 0, 1, or 2 (base, half, top). A corner whose four samples span more than one voxel is invalid; any invalid corner makes the entire voxel FullBlock, leaving a vertical cliff instead of fabricating an intersecting ramp. All-flat floor/ceiling patterns use FullBlock directly. Empty columns do not pull the surface into open air.

This is a fixed local rule evaluator, not an exhaustive 2^27-entry lookup table. Its input is exactly one 3x3x3 occupancy mask; its output is one existing VoxelHammerState. The generated state is baked into chunk data during generation and persists through the existing chunk snapshot format.

## Geometry and persistence

Generated corner layouts encode four ternary corner heights in one VoxelHammerState byte (0 = base, 1 = half, 2 = top). Existing manual states 0-26 are unchanged. Generated floor and ceiling packed ranges are appended as values 27-188. ChunkData still stores 4096 voxel bytes plus 4096 shape bytes, so chunk save version 2 and its 8192-byte payload are unchanged.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The classifier's fixed local rule contract covers these occupancy cases:

- Flat exposed floor and flat cave ceiling -> FullBlock geometry (no packed shape state).
- Isolated exposed floor / ceiling with no horizontal support in the stencil -> bottom / top half slab.
- A one-voxel neighboring step -> packed corner shape when every corner's four samples fit within a one-voxel range.
- A mixed lower-and-upper corner spanning two voxels -> FullBlock fallback for that voxel.
- An empty adjacent column -> neutral sample; no ramp extends into open air.
- The same occupancy pattern is independent of terrain biome and noise source because the classifier consumes only the captured 27-bit mask.

These are deterministic rule expectations, not a claim that Unity compilation, mesh-collider behavior, or Play Mode visual tests have been run.

## Ramp walkability

The generated top and cave-ceiling triangles reach a maximum slope of approximately 54.736 degrees. The player CharacterController is given a minimum slope limit of 58 degrees, leaving about 3.26 degrees of margin. Any higher slope limit already configured on the component is preserved; its step offset is unchanged.

## Quad triangulation property tests

The lookup table was regenerated offline from the exact eight-corner positions for all 189 hammer states and all six face orientations (1,134 shape/face cases).

- 702 cases have non-degenerate geometry; the other 432 collapse and are marked to be skipped.
- All 702 non-degenerate cases have two valid triangulations. In 112 cases one split has a smaller total 3D triangle area; in 590 cases the splits tie and use the fixed coordinate-order tie-break.
- The steepest generated floor and cave-ceiling triangle is approximately 54.736 degrees (floor: state 11; cave ceiling: state 110).
- Every state/face entry was regenerated and checked against the baked two-bit flag; no mismatch was found.

The side-face regression sweep found 336 old entries marked collapsed even though one triangle had non-zero area; all 336 are retained by the regenerated table. These are offline synthetic geometry/property tests of the baked triangulation table, not a Unity 6.7 compile or Play Mode test.


## Procedural texture seed stability

Albedo and normal maps are rebuilt by `VoxelWorldManager.BuildMaterials` every time a new world is initialized. The 32-bit seed is hashed into a bounded Perlin coordinate before texture generation; raw large seeds are no longer multiplied directly into noise coordinates, avoiding float precision loss on newly generated random worlds. The rebuild validates all 14 albedo and 14 normal maps and logs the active seed.


## Shape-aware neighbor occlusion

The mesh builder samples both the adjacent voxel type and its hammer shape. It compares opposing face polygons in their shared axis plane and removes a face only when the neighbor fully covers it. The current face must itself lie on the shared voxel boundary; an internal slope (such as a ramp top below the cell ceiling or a bottom half-slab surface at mid-height) remains visible under a solid voxel in the next cell. Partial neighbor shapes do not erase a whole face. All 189 generated/manual shape layouts were checked for convex face polygons in each of the six orientations; the containment test uses that property.
