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

Each of the four corners (SW, SE, NE, NW) has a fixed baked list of the four X/Z columns meeting at that grid vertex. The ordering matches the mesher's original spatial corners exactly:

- SW -> local (0, 0, 0)
- SE -> local (1, 0, 0)
- NE -> local (1, 0, 1)
- NW -> local (0, 0, 1)

**Four-block deformation law:** a corner is deformable only when all four X/Z columns incident to that lattice vertex contain a real solid voxel somewhere in the three sampled Y cells. If fewer than four columns are supported, that corner is held at its original undeformed cube position. It is not deleted from the mesh, and the other three corners can still be evaluated independently. This keeps exterior edges, one-block-wide ridges, diagonal gaps, and chunk-boundary vertices from inventing a sloped point without four incident solid blocks. The support test is symmetric for floors and cave ceilings.

For each of those four columns, the 3x3x3 stencil provides a relative integer surface level:

- Floors: below-only = 0, same-level = 1, above = 2. Empty columns are neutral at 1.
- Cave ceilings: below = -1, same-level = 0, above = 1. Empty columns are neutral at 0.

The four samples must span no more than one voxel (max - min <= 1). The shared vertex is not an average:

- Floor corner = the **minimum** of the four levels.
- Cave-ceiling corner = the **maximum** of the four levels.

This is the common intersection height needed by all cells sharing that grid vertex. The selected level is encoded as 0 or 2 (base or top). Generated occupancy rules do not invent half-height (1) vertices; those are reserved for manually authored hammer states. If the four columns span two or more voxels, the corner is invalid and that voxel remains FullBlock. Empty columns are neutral, so they do not create an artificial midpoint.

All four corners must be valid for the voxel to receive a packed corner shape. This keeps the rule local, deterministic, and independent of terrain-noise or biome information.

## Geometry and persistence

Generated corner layouts encode four ternary corner heights in one VoxelHammerState byte (0 = base, 1 = half, 2 = top). Existing manual states 0-26 are unchanged. Generated floor and ceiling packed ranges are appended as values 27-188. ChunkData still stores 4096 voxel bytes plus 4096 shape bytes, so chunk save version 2 and its 8192-byte payload are unchanged.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The classifier's fixed local rule contract covers these occupancy cases:

- Flat exposed floor and flat cave ceiling -> FullBlock geometry (no packed shape state).
- Isolated exposed floor / ceiling with no horizontal support in the stencil -> bottom / top half slab.
- A one-voxel neighboring step on one diagonal -> a packed corner only when all four blocks incident to its lattice vertex are present; otherwise the unsupported vertex remains at its original cube position.
- A one-voxel cardinal step -> a packed edge ramp only at vertices with four incident supporting blocks; exposed edge vertices stay undeformed.
- A one-, two-, or three-block junction -> every vertex with fewer than four incident supporting columns remains at its original position; no synthetic support is inferred.
- A four-block interior junction -> the shared corner is computed from the same four world columns and the minimum floor / maximum ceiling rule, independently of which of the four blocks evaluates it.
- A raised voxel surrounded by lower columns -> the candidate corner profile would put all four floor corners on the bottom ring. This zero-volume shape is rejected and the voxel remains a FullBlock, preserving the vertical cliff face. The mirrored cave-ceiling case (all four corners on the top ring) is rejected the same way.
- A mixed lower-and-upper corner spanning two voxels at one shared vertex -> FullBlock fallback for that voxel. This is intentional: a single-cell shape cannot reach outside the current cell without creating a stretched or phantom vertex.
- An empty adjacent column -> neutral sample; it does not create a ramp into open air.
- The same occupancy pattern is independent of terrain biome and noise source because the classifier consumes only the captured 27-bit mask.

The high-slope and diagonal rules were checked with mirrored floor and ceiling fixtures. The four-block deformation law additionally requires full support at each individual vertex: 0-3 incident columns leave that vertex on the original cube ring; exactly 4 columns permit the min/max height rule; flat, diagonal, cardinal, and cliff-edge patterns are checked in both floor and ceiling orientation. A two-voxel mixed corner still falls back to FullBlock. These deterministic occupancy checks do not claim Unity mesh, collider, or Play Mode validation.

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
