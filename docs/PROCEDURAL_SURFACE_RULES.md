# Procedural Surface Classification Rules

## Per-voxel six-face and twelve-edge classification

Generated hammer states are assigned after voxel density is complete. The active classifier no longer builds a shared lattice-vertex smoothing grid. Each solid voxel reads one 18-neighbor occupancy signature and builds six four-corner face profiles.

### Neighborhood signature

The chunk still samples an 18x18x18 occupancy halo: its 16x16x16 cells plus one neighboring voxel on every side. The active classifier reads these 18 positions around each solid voxel:

- Six face neighbors: +X, -X, +Y, -Y, +Z, -Z.
- Twelve edge-diagonal neighbors: four XY diagonals, four XZ diagonals, and four YZ diagonals.

The eight corner-diagonal neighbors (offset on all three axes) are intentionally not sampled.

### Build six face profiles

For each of the voxel's eight cube corners, the classifier examines the six surrounding cells belonging to that corner: its three face neighbors and three edge-diagonal neighbors. A corner is marked as a transition only when at least **five of those six cells are Air/non-solid** (at most one is solid). This is deliberately conservative: it only accepts a transition supported by the known face/edge neighborhood without guessing the omitted corner-diagonal cell.

The eight corner-transition bits are projected onto the voxel's six faces. Each face receives a four-bit profile indicating which of its four corners need a transition. Face order is +X, -X, +Y, -Y, +Z, -Z, using the same corner order as ChunkMesher. A cube corner appears on three faces, so the six profiles form one consistent boundary description. The active resolver compares the complete six-profile set against the expected profile for a candidate surface pattern; mismatched profiles are rejected.

### Resolve a hammer state

The top and bottom face profiles identify candidate floor/ceiling geometry:

- A floor-facing state requires solid support below and air above. Only the top profile may contain transition corners.
- A ceiling-facing state requires solid support above and air below. Only the bottom profile may contain transition corners.
- The horizontal neighborhood must contain both solid and air face neighbors. Fully unsupported or horizontally enclosed configurations remain FullBlock.
- The accepted patterns are one corner, two adjacent corners, or three connected corners on exactly one horizontal ring. Four open corners, opposite pairs, and transitions on both rings remain FullBlock.

The six-face profile set is matched against the projected profile template for the candidate state before the existing 256-entry state table is consulted. Generated states retain the existing packed floor/ceiling values and use only original cube endpoints (0 and 2); no new midpoint vertices are introduced.

### Conservative fallback cases

- An isolated block with all six face neighbors Air -> FullBlock, never six empty faces.
- A block with no solid horizontal face support -> FullBlock.
- A block with all four horizontal face neighbors solid -> FullBlock; no directional exposed edge is present.
- A floor candidate without solid support below, or a ceiling candidate without solid support above -> FullBlock.
- Five or six Air cells among a corner's six known face/edge neighbors -> that face corner can participate in a transition.
- Four or fewer Air cells among those six known neighbors -> no transition is inferred.
- Inconsistent six-face profiles or unsupported corner arrangements -> FullBlock.

### Classification cost

The occupancy halo sampling cost is unchanged. The new classifier first reads six direct face neighbors for each solid voxel (at most 24,576 reads in a completely solid 16^3 chunk). Only voxels with a supported top/bottom face and a mixed horizontal solid/air boundary read the twelve edge diagonals. If C is the number of such candidates and S is the number of solid voxels, the classifier performs 6S + 12C neighbor reads, with a hard upper bound of 73,728 at S=C=4,096. Ordinary interior blocks, isolated blocks, and unsupported face layouts pay only the six-read first stage. The former method performed 72,072 reads at full chunk density regardless of how many voxels were near a surface. This staged design is expected to reduce work in typical solid terrain, but it is a static operation-count comparison, not a Unity runtime benchmark; actual frame time must be measured in Unity.

## Geometry and persistence

Generated corner layouts retain the existing packed VoxelHammerState byte layout. New generated states use only endpoint codes 0 and 2; code 1 was the old half-height value and is now reserved for legacy-save conversion. On load or assignment, packed floor code 1 is normalized to 0 and packed ceiling code 1 is normalized to 2. Existing manual states 0-26 are unchanged. Generated floor and ceiling ranges remain values 27-188, so ChunkData still stores 4096 voxel bytes plus 4096 shape bytes and chunk save version 2 remains an 8192-byte payload.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The face-profile classifier's deterministic cases are:

- An isolated block with all six direct face neighbors Air -> FullBlock.
- No horizontal support, or all four horizontal face neighbors solid -> FullBlock.
- Five or six Air values among a corner's six face/edge neighbors -> transition bit is eligible.
- Four or fewer Air values among those six known neighbors -> no transition bit.
- One flagged top vertex -> one-corner packed floor state with that corner at the lower cube endpoint.
- Two adjacent flagged top vertices -> packed edge ramp using only cube endpoints.
- Three connected flagged top vertices -> packed corner/edge slope using only cube endpoints.
- A three-connected top-ring pattern with one high corner is meshed as a tetrahedron using exactly four original cube vertices. Neighbor culling uses the actual triangular base polygon of the tetrahedron (three points), not the regular cached square face, so the solid voxel directly below retains the complementary exposed surface and cannot leave a world-visible slit. The base-ring corner diagonally opposite the raised top corner is excluded. For high top vertex 4, bottom vertex 2 is excluded and the base is vertices 0, 1 and 3. The other orientations rotate this diagonal exclusion, and the ceiling case is mirrored.
- Manual outer-corner hammer states (the four `RampOuter` and four `RampCeilingOuter` variants) use this same four-vertex path. Inner-corner and cardinal ramp states retain their regular shape-aware face meshing.
- The mirrored bottom-ring patterns -> equivalent packed cave-ceiling states with flagged corners at the upper cube endpoint.
- Four flagged vertices on one ring -> FullBlock, preserving a flat exposed plane.
- Two opposite flags, or flags on both top and bottom rings -> FullBlock until a specific safe shape is added to the lookup.
- Six face profiles use the same world-coordinate occupancy halo across chunk boundaries; the shared-corner projection remains consistent across the six faces.

The combined face-profile lookup has 256 entries and intentionally resolves unsupported patterns to FullBlock. Offline checks should verify table length, output-state ranges, support guards, and the exact five-of-six known-neighbor threshold. These checks do not claim Unity mesh, collider, compile, or Play Mode validation.

## Ramp walkability

The player CharacterController minimum slope limit remains 58 degrees; any higher serialized limit is preserved and the step offset is unchanged. The packed generated geometry now uses full cube-endpoint transitions instead of the old half-height corners, so walkability should be rechecked in Unity Play Mode. No runtime slope or collision test is claimed here.

## Quad triangulation

Manual hammer states continue to use the baked two-bit face triangulation table. Packed generated states calculate their six face flags once during ChunkMesher initialization from the final endpoint-only corner geometry. Each face evaluates both diagonals, chooses the split with the smaller combined 3D triangle area when both are valid, and marks a face collapsed only when neither split contains a non-degenerate triangle. These flags are cached per packed state, so there is no diagonal search during chunk meshing.

Legacy packed states with code 1 are normalized before assignment or snapshot restoration, ensuring that no saved generated packed state reintroduces a half-height point. This is static geometry logic; it is not a Unity 6.7 compile or Play Mode test.


## Procedural texture seed stability

Albedo and normal maps are rebuilt by `VoxelWorldManager.BuildMaterials` every time a new world is initialized. The 32-bit seed is hashed into a bounded Perlin coordinate before texture generation; raw large seeds are no longer multiplied directly into noise coordinates, avoiding float precision loss on newly generated random worlds. The rebuild validates all 14 albedo and 14 normal maps and logs the active seed.


## Shape-aware neighbor occlusion

The mesh builder samples both the adjacent voxel type and its hammer shape. It compares opposing face polygons in their shared axis plane and removes a face only when the neighbor fully covers it. The current face must itself lie on the shared voxel boundary; an internal slope (such as a ramp top below the cell ceiling or a bottom half-slab surface at mid-height) remains visible under a solid voxel in the next cell. Partial neighbor shapes do not erase a whole face. All 189 generated/manual shape layouts were checked for convex face polygons in each of the six orientations; the containment test uses that property.
