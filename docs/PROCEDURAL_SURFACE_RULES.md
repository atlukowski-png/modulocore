# Procedural Surface Smoothing Rules

## Surface classification

Only a solid voxel with exactly one exposed vertical face is classified:

- Floor: the center voxel is solid, the cell above is air, and the cell below is solid.
- Cave ceiling: the center voxel is solid, the cell below is air, and the cell above is solid.
- Interior cells and cells with both vertical sides exposed remain FullBlock.

The manager captures the complete 3x3x3 neighborhood centered on each candidate surface voxel. The 27 solid/air values are packed into one uint. The standalone `VoxelHammerClassifier` applies deterministic rules to that snapshot; it has no dependency on PerlinTerrainGenerator, biome values, or surface-height profiles. The result is written into ChunkData's existing hammer-state byte before meshing. The mesher consumes the stored type and never infers a ramp from terrain noise.

## Eight-vertex deformation mask

The 3x3x3 stencil is evaluated against all eight geometric vertices of the center voxel. For each vertex, inspect the eight voxel cells sharing that exact world-space point (the 2x2x2 cell neighborhood around the vertex). Count cells for which `VoxelConstants.IsSolid` is true; Air and Water do not count.

- Fewer than four shared solid voxels -> set this vertex's bit (deform it).
- Four or more shared solid voxels -> leave this vertex unchanged.

The eight bits use the exact `ChunkMesher.CreateShapeCorners` order:

| Bit | Vertex |
|---:|---|
| 0 | Bottom SW |
| 1 | Bottom SE |
| 2 | Bottom NE |
| 3 | Bottom NW |
| 4 | Top SW |
| 5 | Top SE |
| 6 | Top NE |
| 7 | Top NW |

The resulting byte is the complete input key for the baked 256-entry `BakedHammerStateByVertexMask` lookup. Each table entry packs two results: floor hammer state in its low byte and ceiling hammer state in its high byte. The classifier chooses the result matching the exposed vertical face. A floor uses its top four vertex bits and leaves the bottom ring anchored; a cave ceiling uses its bottom four vertex bits and leaves the top ring anchored. All eight support checks still run and contribute to the raw 8-bit key. The runtime classifier does not average corner heights or infer a shape from Perlin values.

### Baked mask-to-shape rules

- Mask `0x00` -> FullBlock.
- One, two-adjacent, or three bits on the **top ring only** -> existing floor inner-corner, cardinal-ramp, or outer-corner hammer types.
- Four bits on the top ring (`0xF0`) -> HalfSlabBottom.
- Opposite diagonal pairs on the top ring -> the corresponding packed floor-corner shape.
- One, two-adjacent, or three bits on the **bottom ring only** -> mirrored cave-ceiling hammer types.
- Four bits on the bottom ring (`0x0F`) -> HalfSlabTop.
- Opposite diagonal pairs on the bottom ring -> the corresponding packed ceiling-corner shape.
- The opposite ring is the support/base ring for the current surface orientation and is kept anchored by the selected shape.

The table contains 256 entries, one for every possible 8-bit mask. Each entry stores both floor and ceiling outputs. Every one of the 16 possible active-ring patterns has a result: flat, inner-corner, cardinal-ramp, opposite-diagonal packed-corner, outer-corner, or half-slab. This replaces the previous independent four-column level sampling, min/max corner calculation, and support-neutral rules.

### Edge cases

- The center voxel must be solid.
- Voxels with both vertical neighbors solid or both vertical neighbors empty are not floor/ceiling candidates and remain FullBlock.
- A floor candidate may only return a top-ring shape; a ceiling candidate may only return a bottom-ring shape.
- Water does not count as support because it is non-solid for voxel meshing.
- The 3x3x3 capture samples global voxel coordinates across chunk boundaries, so all cells sharing a world-space vertex see the same occupancy.
- The raw mask may mark vertices on both rings. This is expected at thin or isolated surfaces: the orientation-specific lookup deforms only the exposed ring and keeps the opposite ring anchored.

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
