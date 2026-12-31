# Procedural Surface Smoothing Rules

## Two-pass lattice-vertex classification

Generated hammer states are assigned after voxel density is complete. The old centered 3x3x3 surface classifier is replaced by two simple passes over shared lattice vertices.

### Pass 1 — mark vertices for smoothing

A chunk samples an 18x18x18 occupancy halo: its 16x16x16 cells plus one neighboring voxel on every side. The halo is sampled through the same world-coordinate voxel sampler, so vertices on chunk faces, edges and corners still see their complete neighborhood.

Every lattice vertex in the chunk's 17x17x17 vertex grid touches exactly eight voxels: the two cells on either side of the vertex along X, Y and Z. Count those eight cells. If **four or more are Air/non-solid**, mark that shared vertex `toBeSmoothed`. Otherwise leave it unchanged.

The flag is calculated once per lattice vertex and reused by every voxel that shares it. This is important: adjacent chunks and adjacent voxels must not independently invent different versions of the same corner.

### Pass 2 — resolve each voxel through a lookup table

Each solid voxel gathers its eight vertex flags in the mesher's fixed corner order:

- Bottom ring: SW, SE, NE, NW.
- Top ring: SW, SE, NE, NW.

Those eight booleans form one byte (0–255). The byte indexes a fixed 256-entry lookup table. The result is written to the voxel's existing `VoxelHammerState` byte.

The initial table is deliberately conservative and contains 24 smoothing patterns:

- One flagged vertex on the top or bottom ring.
- Two adjacent flagged vertices on the same ring.
- Three connected flagged vertices on the same ring.

A flagged top vertex becomes a half-height corner in a packed floor state. A flagged bottom vertex becomes a half-height corner in a packed ceiling state. Unflagged corners stay at their original height.

All other masks resolve to `FullBlock`. That includes a completely flagged flat face (which should remain flat), opposite/diagonal-only pairs (which could create a saddle), and masks that request smoothing on both the top and bottom rings of one voxel. These conservative fallbacks can be expanded later by adding explicit lookup entries after visual tests.

This classifier uses only solid/air occupancy. It does not inspect Perlin values, biome identity, surface heights, or terrain-layer metadata.

## Geometry and persistence

Generated corner layouts encode four ternary corner heights in one VoxelHammerState byte (0 = base, 1 = half, 2 = top). Existing manual states 0-26 are unchanged. Generated floor and ceiling packed ranges are appended as values 27-188. ChunkData still stores 4096 voxel bytes plus 4096 shape bytes, so chunk save version 2 and its 8192-byte payload are unchanged.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The vertex classifier's deterministic cases are:

- Eight solid neighbors -> vertex stays unchanged.
- Three air neighbors -> vertex stays unchanged.
- Exactly four air neighbors -> vertex is marked `toBeSmoothed`.
- Five through eight air neighbors -> vertex is marked `toBeSmoothed`.
- One flagged top vertex -> one-corner packed floor state.
- Two adjacent flagged top vertices -> packed edge ramp.
- Three connected flagged top vertices -> packed corner/edge slope.
- The mirrored bottom-ring patterns -> equivalent packed cave-ceiling states.
- Four flagged vertices on one ring -> FullBlock, preserving a flat exposed plane.
- Two opposite flags, or flags on both top and bottom rings -> FullBlock until a specific safe shape is added to the lookup.
- Shared vertices at chunk boundaries use the one-cell halo and the same world-coordinate occupancy samples as the neighboring chunk.

The lookup table has 256 entries and intentionally resolves unsupported masks to FullBlock. Offline checks should verify table length, output-state ranges, ring symmetry and exact air-count threshold. These checks do not claim Unity mesh, collider, compile, or Play Mode validation.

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
