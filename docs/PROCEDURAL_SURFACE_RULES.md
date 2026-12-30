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

The base support threshold remains four. Diagonal wall overextension is handled by the targeted 2x2 pattern checker below, so unrelated edges keep the original stable classifications.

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

## Shape transition overrides

The base 8-bit vertex-mask lookup remains unchanged. After base states are classified, a deterministic transition pass scans a one-cell X/Z margin and one lower Y row so a matched pattern can cross chunk boundaries.

The first override recognizes an ascending three-cell corner sequence in either floor or cave-ceiling orientation:

- **A (anchor):** an inner/L corner whose special corner lies on the cardinal edge facing B.
- **B (lower support):** an ordinary FullBlock voxel immediately beside A; it is solid and directly below C. Already-shaped or cave-surface voxels do not match this rule.
- **C (upper ramp):** the voxel directly above B, classified as a cardinal ramp rising in the A-to-B direction.

When the complete pattern matches, all three shapes change together:

- A -> cardinal ramp whose high edge points away from B.
- B -> inner/L corner at the shared A/B corner.
- C -> outer/point triangle at the corresponding corner.

The rule is mirrored for cave ceilings. Ramp direction, corner orientation, and shared-edge position must all agree. If overlapping rules propose different states for the same voxel, that voxel keeps its base lookup result. Future edge cases can be added as separate deterministic pattern rules in `VoxelHammerTransitionRules` without changing the base lookup.

## 45-degree diagonal over-extension checker

The base vertex-support threshold remains **four**. A second pattern checker handles the specific 45-degree diagonal wall case without globally increasing deformation.

It scans each 2x2 X/Z footprint on an exposed floor or ceiling. All four cells must be exposed surfaces with the same orientation. It recognizes either of two alternating layouts:

- SW and NE are inner/L corners pointing toward the shared center vertex; SE and NW are ordinary FullBlocks.
- SE and NW are inner/L corners pointing toward the shared center vertex; SW and NE are ordinary FullBlocks.

For a match, the two existing L corners become corresponding outer/point triangles, and the two FullBlocks on the opposite diagonal become inner/L corners pointing toward the center. This pushes the transition one cell farther into the diagonal wall. Other arrangements do not match and retain the base 4-support result. The rule mirrors for cave ceilings.

The checker runs after the existing cardinal three-cell rule and the base mask lookup. It scans a one-cell X/Z margin so the 2x2 footprint can cross chunk boundaries. It records proposals through the same conflict-aware override buffer; overlapping contradictory proposals are left unchanged rather than choosing an arbitrary orientation.

## Two-cardinal-ramp convergence checker

A further localized transition handles two perpendicular cardinal ramps whose high edges face the same solid FullBlock junction:

- The center must be a solid FullBlock; it does not itself need to pass the exposed-floor/ceiling candidate test.
- Two perpendicular neighbors must be cardinal ramps whose high directions point toward the center.
- Both ramps must have the same floor/ceiling orientation. Their states establish whether the replacement shapes are floor or cave-ceiling variants.
- The center FullBlock becomes an inner/L corner at the shared vertex.
- Both cardinal ramps become outer/point corners at that same shared vertex.

Parallel or opposite-facing ramps, mismatched ceiling/floor orientations, and non-ramp neighbors do not match. The rule is mirrored for cave ceilings and runs after the base mask lookup alongside the other localized transition rules. Chunk-margin scanning and conflict-aware proposals prevent chunk seams and ambiguous overlaps from choosing arbitrary shapes. Each multi-voxel pattern is recorded as one atomic group, preventing an overlap from leaving a lone point corner or ramp behind.

**Saved-chunk note:** transition rules currently run during fresh chunk generation, before an existing chunk snapshot is restored. A previously saved chunk therefore restores its older hammer bytes over the new checker result; this fix is visible on newly generated chunks, while an old saved chunk must be regenerated without its previous snapshot to show it.

## Mixed cardinal-ramp / inner-corner convergence checker

This checker handles one cardinal ramp and one inner/L corner whose high/rising directions converge on the same solid FullBlock junction. It explicitly tests both binary neighbor orderings for every perpendicular compass pair:

- **Ramp on the first side, L on the second side:** the ramp direction must point into the center, and the L's special corner must be the exact shared world-space vertex.
- **L on the first side, ramp on the second side:** the same checks apply with the sides reversed.

The two directions must be perpendicular. The center must be a solid FullBlock, but it does not need to qualify as an exposed floor or ceiling itself. The ramp and L must agree on floor-versus-ceiling orientation.

On a match, the center becomes the inner/L corner at the shared vertex, while both the ramp and the existing L become their matching outer/point-corner forms. The checker is mirrored for cave ceilings and is applied through the manager's three-cell atomic transition group. The mixed checker has priority over generic edge-rule proposals but remains atomic. If any member conflicts with a different priority-2 pattern, none of its three replacements are committed.

## FullBlock-centred 3x3x3 occupancy transition

This rule matches the supplied literal occupancy stencil, not neighboring hammer-shape enums. The center voxel must be solid and its base hammer state must be FullBlock.

Stencil convention: columns are X=-1..+1 (west to east), rows are Z=-1..+1 (south to north), and layers are listed Y=-1, Y=0, Y=+1. Values:

- `0` = must be air/non-solid.
- `1` = must be solid.
- `2` = wildcard; either solid or air.

```text
Y = -1        Y = 0         Y = +1
1 1 2         1 1 1         2 2 2
1 1 1         1 1 1         0 2 2
2 1 1         0 1 1         2 0 2
```

All four horizontal rotations and their reflected forms are tested. The stencil is also vertically mirrored for cave ceilings. The unique middle-layer air cell identifies the diagonal; the two cardinal cells bordering that diagonal become outer/point corners, and the center FullBlock becomes the corresponding inner/L corner.

Extra guard: in the floor version, the voxel directly above the center must be air or a point triangle. In the ceiling mirror, the voxel directly below the center must be air or a point triangle. The point test recognizes legacy outer-corner hammer states and packed corner states with one extreme corner and three corners at the opposite extreme. The two side target voxels are selected from occupancy and do not need to be recognized as ramp/L enums.

The three-cell replacement is atomic and uses priority 3, above the earlier generic and ramp/L transition proposals. If multiple wildcard-compatible transforms imply different diagonals/orientations, the pattern is rejected as ambiguous. The base four-support threshold and baked 256-entry lookup remain unchanged.

## Geometry and persistence

Generated corner layouts encode four ternary corner heights in one VoxelHammerState byte (0 = base, 1 = half, 2 = top). Existing manual states 0-26 are unchanged. Generated floor and ceiling packed ranges are appended as values 27-188. ChunkData still stores 4096 voxel bytes plus 4096 shape bytes, so chunk save version 2 and its 8192-byte payload are unchanged.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Rule validation cases

The 3x3x3 stencil was tested with representative floor and ceiling neighborhoods using the four-of-eight support threshold. The tested mask-to-shape outcomes are:

| Neighborhood | 8-bit mask | Floor result | Ceiling result |
|---|---:|---|---|
| Flat platform | `0x00` | FullBlock | FullBlock |
| Isolated surface voxel | `0xFF` | HalfSlabBottom | HalfSlabTop |
| One diagonal support missing | `0x10` (floor) / `0x01` (ceiling) | Inner corner | Mirrored inner corner |
| One cardinal support missing | `0x60` (floor) / `0x06` (ceiling) | Cardinal ramp | Mirrored cardinal ramp |
| Opposite diagonal supports missing | `0x50` (floor) / `0x05` (ceiling) | Packed diagonal corners | Packed diagonal corners |

All eight vertex checks run for every eligible voxel. The base threshold is four solid neighbors out of eight; exactly-four support vertices remain anchored. A floor lookup uses the top-ring deformation pattern and keeps the bottom ring anchored; a ceiling lookup uses the bottom-ring pattern and keeps the top ring anchored. This is why an isolated surface can safely become a half-slab even if the support count is also low around vertices on its anchored ring.

The table contains both floor and ceiling results for all 256 possible raw masks. The entries were checked against the 26 existing manual shape layouts: all 26 shapes have matching deformation masks; the two opposite-diagonal patterns use the existing packed-corner encoding. Every output byte is within the existing state range 0-188. These are deterministic source-side neighborhood and lookup checks, not a Unity 6.7 compile, rendered-mesh, collider, or Play Mode test.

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
