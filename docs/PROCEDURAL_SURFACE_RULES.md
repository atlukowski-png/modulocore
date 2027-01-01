# Procedural Surface Smoothing Rules

## Two-pass lattice-vertex classification

Generated hammer states are assigned after voxel density is complete. The old centered 3x3x3 surface classifier is replaced by two simple passes over shared lattice vertices.

### Pass 1 — mark vertices for smoothing

A chunk samples an 18x18x18 occupancy halo: its 16x16x16 cells plus one neighboring voxel on every side. The halo is sampled through the same world-coordinate voxel sampler, so vertices on chunk faces, edges and corners still see their complete neighborhood.

Every lattice vertex in the chunk's 17x17x17 vertex grid touches exactly eight voxels: the two cells on either side of the vertex along X, Y and Z. Count those eight cells. If **five or more are Air/non-solid**, mark that shared vertex `toBeSmoothed`. Otherwise leave it unchanged.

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

A flagged top vertex moves all the way to its matching bottom cube corner in a packed floor state. A flagged bottom vertex moves all the way to its matching top cube corner in a packed ceiling state. Unflagged corners stay at their original endpoints. Every generated coordinate is one of the voxel's original eight cube corners; no half-height point is added.

All other masks resolve to `FullBlock`. That includes a completely flagged flat face (which should remain flat), opposite/diagonal-only pairs (which could create a saddle), and masks that request smoothing on both the top and bottom rings of one voxel. These conservative fallbacks can be expanded later by adding explicit lookup entries after visual tests.

This classifier uses only solid/air occupancy. It does not inspect Perlin values, biome identity, surface heights, or terrain-layer metadata.

## Per-voxel hammer rules and triangle-face exposure

Fresh procedural chunks are classified per voxel from original terrain occupancy. The sampler never reads hammer geometry when deciding whether a neighboring position is solid. A solid voxel is left FullBlock when the cells directly above and below have equal solidity; this keeps buried cells, vertical wall interiors, and isolated one-thick layers square. Otherwise the voxel is a floor surface when the cell below is solid, or a ceiling surface when the cell below is Air.

The horizontal directions follow the rule grid: North = -Z, East = +X, South = +Z, West = -X. With exactly one open cardinal side the voxel becomes a wedge whose high edge is opposite that opening. With exactly two open adjacent sides it becomes the matching outer corner. With no open cardinal sides, exactly one open diagonal neighbor among (N,E), (E,S), (S,W), and (W,N) produces the matching inner corner. All other cases remain FullBlock. Ceiling states are the vertical mirror of the corresponding floor state. This is translated to the existing manual hammer-state IDs; no voxel IDs, state IDs, or save formats are changed. The Unity mesher's enum naming uses North=+Z, so the classifier explicitly translates the rule directions to the corresponding existing geometry to avoid a north/south mirror.

After every voxel has a base state, a second pass checks all six neighboring faces of each shaped voxel. The floor/ceiling surface face is exempt. Any other face containing exactly three retained cube corners must be completely covered by the opposing face of the neighboring original voxel; if any corner is missing from that neighbor's face, the current voxel is reverted to FullBlock. All rollback decisions are collected before they are applied, matching the reference procedure. Reverting a shaped voxel to FullBlock only adds face coverage, so it cannot create a new gap. The face comparison uses the same projected corner coordinates on both sides of the shared plane.

Classification and exposure checks run while a new procedural chunk is generated, before a saved snapshot is restored. Saved chunks and player-modified neighboring chunks retain their stored hammer states and are used as explicit face coverage. Unloaded saved chunks are treated conservatively as unknown/open during exposure checks, so a neighboring triangle is reverted instead of assuming unseen coverage. Procedural neighbors, whether loaded or unloaded, are always evaluated from original occupancy, not their already-rolled-back shape.

## Manual L-corner orientation

The four floor and four ceiling outer-corner states now target their named compass corner rather than the opposite corner. On a floor outer-corner shape, the named top corner rises while the other three top corners remain at the lower endpoint. The ceiling outer-corner states mirror this vertically: the named bottom corner lowers while the other three remain at the upper endpoint. Inner-corner states keep their complementary three-high/one-low topology. This preserves the eight original cube-corner positions; no midpoint vertices are introduced.

## Four-vertex diagonal and outer-corner geometry

A generated packed floor state with exactly one raised top corner, its mirrored packed ceiling state with exactly one lowered bottom corner, and each manual outer-corner ramp use a four-vertex tetrahedron path. The apex is the raised/lowered original cube corner. The base contains the three original corners on the opposite ring after excluding the base corner diagonally opposite the apex. For example, an upper apex at vertex 4 uses base vertices 0, 1, and 3; bottom vertex 2 is excluded. Other orientations rotate this same rule.

The four tetrahedron faces are wound outward. Faces on voxel boundaries still use shape-aware neighbor coverage. The floor/ceiling base is treated as its actual three-point triangle during culling, so a supporting solid block below/above is not incorrectly stripped of its entire quad and does not leave a slit. This geometry uses only four original cube vertices and does not introduce midpoint vertices.

## Geometry and persistence

Generated corner layouts retain the existing packed VoxelHammerState byte layout. New generated states use only endpoint codes 0 and 2; code 1 was the old half-height value and is now reserved for legacy-save conversion. On load or assignment, packed floor code 1 is normalized to 0 and packed ceiling code 1 is normalized to 2. Existing manual states 0-26 are unchanged. Generated floor and ceiling ranges remain values 27-188, so ChunkData still stores 4096 voxel bytes plus 4096 shape bytes and chunk save version 2 remains an 8192-byte payload.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The vertex classifier's deterministic cases are:

- Eight solid neighbors -> vertex stays unchanged.
- Three air neighbors -> vertex stays unchanged.
- Four air neighbors -> vertex stays unchanged.
- Five through eight air neighbors -> vertex is marked `toBeSmoothed`.
- One flagged top vertex -> one-corner packed floor state with that corner at the lower cube endpoint.
- Two adjacent flagged top vertices -> packed edge ramp using only cube endpoints.
- Three connected flagged top vertices -> packed corner/edge slope using only cube endpoints.
- The mirrored bottom-ring patterns -> equivalent packed cave-ceiling states with flagged corners at the upper cube endpoint.
- Four flagged vertices on one ring -> FullBlock, preserving a flat exposed plane.
- Two opposite flags, or flags on both top and bottom rings -> FullBlock until a specific safe shape is added to the lookup.
- Shared vertices at chunk boundaries use the one-cell halo and the same world-coordinate occupancy samples as the neighboring chunk.

The lookup table has 256 entries and intentionally resolves unsupported masks to FullBlock. Offline checks should verify table length, output-state ranges, ring symmetry and exact air-count threshold. These checks do not claim Unity mesh, collider, compile, or Play Mode validation.

## Ramp walkability

The player CharacterController minimum slope limit remains 58 degrees; any higher serialized limit is preserved and the step offset is unchanged. The packed generated geometry now uses full cube-endpoint transitions instead of the old half-height corners, so walkability should be rechecked in Unity Play Mode. No runtime slope or collision test is claimed here.

## Quad triangulation

Manual hammer states continue to use the baked two-bit face triangulation table. Packed generated states calculate their six face flags once during ChunkMesher initialization from the final endpoint-only corner geometry. Each face evaluates both diagonals, chooses the split with the smaller combined 3D triangle area when both are valid, and marks a face collapsed only when neither split contains a non-degenerate triangle. These flags are cached per packed state, so there is no diagonal search during chunk meshing.

Legacy packed states with code 1 are normalized before assignment or snapshot restoration, ensuring that no saved generated packed state reintroduces a half-height point. This is static geometry logic; it is not a Unity 6.7 compile or Play Mode test.


## Procedural texture seed stability

Albedo and normal maps are rebuilt by `VoxelWorldManager.BuildMaterials` every time a new world is initialized. The 32-bit seed is hashed into a bounded Perlin coordinate before texture generation; raw large seeds are no longer multiplied directly into noise coordinates, avoiding float precision loss on newly generated random worlds. The rebuild validates all 14 albedo and 14 normal maps and logs the active seed.


## Shape-aware neighbor occlusion

The mesh builder samples both the adjacent voxel type and its hammer shape. It compares opposing face polygons in their shared axis plane and removes a face only when the neighbor fully covers it. The current face must itself lie on the shared voxel boundary; an internal slope (such as a ramp top below the cell ceiling or a bottom half-slab surface at mid-height) remains visible under a solid voxel in the next cell. Partial neighbor shapes do not erase a whole face. All 189 generated/manual shape layouts were checked for convex face polygons in each of the six orientations; the containment test uses that property.
