# Procedural Surface Classification Rules

## Six-face and twelve-edge hammer classification

Generated hammer states are assigned after voxel density is complete. The active classifier uses the six faces of each voxel and the twelve diagonal cells immediately outside its twelve cube edges. It does not use shared lattice-vertex smoothing or count air cells around a vertex.

### Neighborhood signature

The chunk samples an 18x18x18 occupancy halo: its 16x16x16 cells plus one neighboring voxel on every side. For each solid voxel, classification starts with six direct face neighbors:

- +X, -X, +Y, -Y, +Z, -Z.

Only a supported floor/ceiling candidate with at least one solid X-facing and one solid Z-facing neighbor proceeds to the twelve edge-diagonal samples:

- Four XY diagonals.
- Four XZ diagonals.
- Four YZ diagonals.

The eight corner-diagonal cells, offset on all three axes, are not used.

### Build profiles around each face

Each cube face has four perimeter edges. For an individual face:

- If the direct neighboring voxel across that face is Air, its profile requires a complete quad. It cannot request a triangular transition.
- If that neighboring voxel is Solid, inspect the diagonal voxel just beyond each perimeter edge. An Air diagonal requests a transition along that edge; a Solid diagonal does not.

Every cube edge belongs to two faces. Both faces must request the same transition along their shared edge. If one face requests a triangle while the other face is open to Air, the profiles disagree and the voxel remains FullBlock. This is the rule that prevents a triangular side from terminating directly against Air.

### Resolve a hammer state

The classifier currently supports the generated packed floor and ceiling shapes:

- A floor candidate requires solid support below and Air above.
- A ceiling candidate requires solid support above and Air below.
- At least two horizontal face neighbors must be Solid to support a vertical edge transition.
- The only collapsible edges supported by the current generated shape templates are the four vertical cube edges: 0-4, 1-5, 2-6, and 3-7.
- Those four edge profiles map to surface corners SW, SE, NE, NW. The existing 256-entry lookup accepts one corner, two adjacent corners, or three connected corners on one surface ring.
- Requests on horizontal top/bottom perimeter edges, inconsistent shared-edge requests, unsupported patterns, and all other configurations remain FullBlock.

The state remains in the existing one-byte VoxelHammerState field. Generated shapes use the original cube endpoints (0 and 1 spatial positions, encoded as 0 and 2); no midpoint vertices are introduced.

### Conservative fallback cases

- An isolated block with all six face neighbors Air -> FullBlock.
- A block without solid support above or below -> FullBlock.
- Fewer than two horizontal solid face neighbors -> FullBlock.
- A face whose direct neighbor is Air -> all four of its profile edges remain uncut.
- If the two faces meeting at a cube edge disagree about a transition -> FullBlock.
- A transition requested on a horizontal top/bottom edge -> FullBlock.
- Opposite-only, disconnected, or four-corner patterns not present in the lookup -> FullBlock.

### Classification cost

The occupancy halo sampling cost is unchanged. The classifier reads six direct face neighbors for every solid voxel and only reads the twelve edge diagonals for supported floor/ceiling candidates with at least one solid X-facing and one solid Z-facing neighbor. If S is the number of solid voxels and C is the number of these candidates, the classifier performs 6S + 12C neighbor reads, with a maximum of 73,728 at S=C=4,096. Isolated blocks, blocks without vertical support, and interior blocks stop after the six face reads. This is an operation-count comparison, not a Unity runtime benchmark; actual frame time must be measured in Unity.

## Geometry and persistence

Generated corner layouts retain the existing packed VoxelHammerState byte layout. New generated states use only endpoint codes 0 and 2; code 1 was the old half-height value and is now reserved for legacy-save conversion. On load or assignment, packed floor code 1 is normalized to 0 and packed ceiling code 1 is normalized to 2. Existing manual states 0-26 are unchanged. Generated floor and ceiling ranges remain values 27-188, so ChunkData still stores 4096 voxel bytes plus 4096 shape bytes and chunk save version 2 remains an 8192-byte payload.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The edge-profile classifier's deterministic cases are:

- Six face neighbors Air -> FullBlock, regardless of the twelve edge-diagonal values.
- A block without solid support above or below -> FullBlock.
- A block without at least one solid X-facing and one solid Z-facing neighbor -> FullBlock.
- A face with an Air direct neighbor always has a zero transition-edge profile (full quad).
- A cube edge requests a transition only when its edge-diagonal voxel is Air and both faces incident to that edge have Solid direct neighbors.
- If the two incident face profiles disagree about an edge -> FullBlock.
- Only the four vertical cube edges 0-4, 1-5, 2-6, and 3-7 can become packed surface-corner transitions.
- One vertical transition edge -> one-corner packed floor/ceiling state using only original cube endpoints.
- Two adjacent vertical transition edges -> packed edge ramp using only original cube endpoints.
- Three connected vertical transition edges -> packed corner/edge slope using only original cube endpoints.
- A transition requested along a horizontal top/bottom perimeter edge -> FullBlock until a supported shape template is defined.
- Opposite-only, disconnected, four-corner, and otherwise unsupported vertical-edge combinations -> FullBlock.
- Floor candidates require solid -Y support and Air +Y; ceiling candidates require solid +Y support and Air -Y.
- The same occupancy halo is used for chunks, edges and corners, so face and edge-diagonal samples remain in world coordinates across chunk boundaries.

The existing 256-entry state lookup intentionally resolves unsupported surface-corner combinations to FullBlock. Static exhaustive checks should verify the 256-entry table, all 12 edge-to-face mappings, that no accepted transition touches an Air-facing face, that isolated blocks remain FullBlock for every edge-diagonal combination, and that only valid packed floor/ceiling state values are emitted. These are classifier checks, not Unity mesh, collider, compile, or Play Mode validation.

## Ramp walkability

The player CharacterController minimum slope limit remains 58 degrees; any higher serialized limit is preserved and the step offset is unchanged. The packed generated geometry now uses full cube-endpoint transitions instead of the old half-height corners, so walkability should be rechecked in Unity Play Mode. No runtime slope or collision test is claimed here.

## Quad triangulation

Manual hammer states continue to use the baked two-bit face triangulation table. Packed generated states calculate their six face flags once during ChunkMesher initialization from the final endpoint-only corner geometry. Each face evaluates both diagonals, chooses the split with the smaller combined 3D triangle area when both are valid, and marks a face collapsed only when neither split contains a non-degenerate triangle. These flags are cached per packed state, so there is no diagonal search during chunk meshing.

Legacy packed states with code 1 are normalized before assignment or snapshot restoration, ensuring that no saved generated packed state reintroduces a half-height point. This is static geometry logic; it is not a Unity 6.7 compile or Play Mode test.


## Procedural texture seed stability

Albedo and normal maps are rebuilt by `VoxelWorldManager.BuildMaterials` every time a new world is initialized. The 32-bit seed is hashed into a bounded Perlin coordinate before texture generation; raw large seeds are no longer multiplied directly into noise coordinates, avoiding float precision loss on newly generated random worlds. The rebuild validates all 14 albedo and 14 normal maps and logs the active seed.


## Shape-aware neighbor occlusion

The mesh builder samples both the adjacent voxel type and its hammer shape. It compares opposing face polygons in their shared axis plane and removes a face only when the neighbor fully covers it. The current face must itself lie on the shared voxel boundary; an internal slope (such as a ramp top below the cell ceiling or a bottom half-slab surface at mid-height) remains visible under a solid voxel in the next cell. Partial neighbor shapes do not erase a whole face. All 189 generated/manual shape layouts were checked for convex face polygons in each of the six orientations; the containment test uses that property.
