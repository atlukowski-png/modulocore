# Procedural Surface Smoothing Rules

## Per-voxel hammer rules and triangle-face exposure

Fresh procedural chunks first classify candidate shapes from original terrain occupancy, then refine inner-corner candidates against a stable snapshot of neighboring hammer shapes. The sampler never reads hammer geometry when deciding whether a neighboring position is solid. A solid voxel is normally left FullBlock when the cells directly above and below have equal solidity. One exception is a floor voxel directly beneath a tetrahedral point-triangle (the four-point outer-corner shape): that upper shape only contacts three corners and does not cap the lower voxel as a full block. For that case, the lower voxel's diagonal notch is still evaluated. Otherwise the voxel is a floor surface when the cell below is solid, or a ceiling surface when the cell below is Air.

The horizontal directions follow the rule grid: North = -Z, East = +X, South = +Z, West = -X. With exactly one open cardinal side the voxel becomes a wedge whose high edge is opposite that opening. An inner corner is selected for exactly one open diagonal whose two bordering cardinal neighbors are occupied; the other two cardinal directions may be open. The diagonal opening and its surface-side octant (above a floor voxel, below a ceiling voxel) must be clear at the relevant shared vertex. The two cardinal neighbors must retain that shared vertex according to their actual hammer shapes, including ramps and inner/outer corners. Within a generated or edited query region, base occupancy candidates are first built as a stable snapshot, then inner-corner classification is refined against that snapshot before symmetric triangular-face coverage is resolved. For an unloaded procedural neighbor, its own local cardinal support states are also classified as candidate hammer shapes before evaluating the shared vertex. This inner-corner test takes precedence over both a one-open-side wedge and a two-open-side outer corner when that bounded diagonal void exists. Ceiling cardinal ramps reverse the floor high-edge direction: their underside rises toward the open side, rather than away from it. A voxel beneath a tetrahedral point-triangle is also tested for this inner-corner pattern, even though the above voxel is occupied. All other cases remain FullBlock. Ceiling states are the vertical mirror of the corresponding floor state. This is translated to the existing manual hammer-state IDs; no voxel IDs, state IDs, or save formats are changed. The Unity mesher's enum naming uses North=+Z, so the classifier explicitly translates the rule directions to the corresponding existing geometry to avoid a north/south mirror.

After every voxel has a base state, exposure is resolved in two stages. First, any non-surface face containing exactly three retained cube corners that touches Air (or an unavailable saved chunk) forces that voxel to FullBlock. Those first-stage FullBlocks are written into the working state field before neighbors are tested. Second, each remaining triangular face must be completely covered by the opposing face of its neighbor's air-resolved hammer state. All second-stage coverage checks read the same unchanged candidate snapshot, and every rejected voxel is changed to FullBlock only after the complete sweep. This simultaneous rollback prevents mutually incompatible neighboring shapes from producing scan-order-dependent results. The floor/ceiling surface face remains exempt. Runtime edits apply the same air-first rule across the full query halo before checking target-to-target triangle coverage, using the same unchanged candidate snapshot and applying all rejected targets together after the sweep. Face comparisons use the same projected corner coordinates on both sides of the shared plane.

Classification and exposure checks run while a new procedural chunk is generated, before a saved snapshot is restored. Saved chunks and player-modified neighboring chunks retain their stored hammer states and are used as explicit face coverage. Unloaded saved chunks are treated conservatively as unknown/open during exposure checks, so a neighboring triangle is reverted instead of assuming unseen coverage. Procedural neighbors, whether loaded or unloaded, are always evaluated from original occupancy, not their already-rolled-back shape. Runtime voxel edits (placement, mining, explosions, and other TrySetVoxel changes) re-run the same classifier and triangle-exposure rollback in the affected neighborhood: the changed cell, its vertical pair, horizontal 3x3 occupancy neighborhood, and face-adjacent exposure neighbors. Recomputed hammer states mark their chunks dirty and modified so rendering and persistence stay synchronized.

## Manual L-corner orientation

The four floor and four ceiling outer-corner states now target their named compass corner rather than the opposite corner. On a floor outer-corner shape, the named top corner rises while the other three top corners remain at the lower endpoint. The ceiling outer-corner states mirror this vertically: the named bottom corner lowers while the other three remain at the upper endpoint. Inner-corner states keep their complementary three-high/one-low topology. This preserves the eight original cube-corner positions; no midpoint vertices are introduced.

## Four-vertex diagonal and outer-corner geometry

A generated packed floor state with exactly one raised top corner, its mirrored packed ceiling state with exactly one lowered bottom corner, and each manual outer-corner ramp use a four-vertex tetrahedron path. The apex is the raised/lowered original cube corner. The base contains the three original corners on the opposite ring after excluding the base corner diagonally opposite the apex. For example, an upper apex at vertex 4 uses base vertices 0, 1, and 3; bottom vertex 2 is excluded. Other orientations rotate this same rule.

The four tetrahedron faces are wound outward. Faces on voxel boundaries still use shape-aware neighbor coverage. The floor/ceiling base is treated as its actual three-point triangle during culling, so a supporting solid block below/above is not incorrectly stripped of its entire quad and does not leave a slit. This geometry uses only four original cube vertices and does not introduce midpoint vertices.

## Geometry and persistence

Legacy packed VoxelHammerState values 27-188 remain supported so existing chunk snapshots can still be loaded and meshed. They retain four endpoint codes in SW, SE, NE, NW order, and old midpoint code 1 is normalized on assignment or snapshot load (floor 1 to 0, ceiling 1 to 2). The new per-voxel procedural classifier writes existing manual wedge and corner states 0-26 instead; it does not generate packed states. ChunkData still stores 4096 voxel bytes plus 4096 hammer-state bytes, and chunk save version 2 remains an 8192-byte payload.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face uses a precomputed two-bit flag keyed by hammer shape and face orientation. The table is generated offline by selecting the split with the smaller sum of the two 3D triangle areas; equal-area choices use a fixed position-based tie-break. A face is marked collapsed only when neither diagonal contains a non-zero-area triangle. Some ramp side faces are genuinely triangular: their quad has one non-degenerate triangle and one zero-area triangle, so the mesher emits the valid triangle instead of discarding the entire side face. No triangle-area comparison or diagonal search runs during meshing. Each rendered triangle has three independent render vertices, copied from the block's original eight spatial corners, so normals and tangents stay flat per triangle rather than averaging across the ramp diagonal. UVs are projected using each triangle's own face normal. Neighbor faces are culled only when their opposing shape polygon fully covers the current face on the shared voxel boundary. Sloped ramp surfaces inside a cell are not treated as fully covered merely because the cell above/below is solid; half slabs and partial corner shapes keep their exposed faces.

Manual H/middle-mouse hammer cycling stops at manual state 26. Legacy packed states reset to FullBlock before entering the manual cycle; packed encoding values are never exposed as manual hammer choices.

## Per-voxel rule validation cases

The current deterministic classifier should satisfy these cases:

- A non-solid voxel is FullBlock.
- If the voxels directly above and below have equal solidity, the voxel is FullBlock. This includes buried wall cells and isolated/one-thick layers.
- If exactly one vertical neighbor is solid, the voxel is an exposed floor or ceiling candidate; `flip = !below`.
- One open cardinal side produces a wedge whose high edge is opposite the open side.
- Two open adjacent cardinal sides produce an outer corner. Two opposite openings do not.
- With no open cardinal sides, exactly one open diagonal among (N,E), (E,S), (S,W), and (W,N) produces an inner corner. The two cardinal neighbors must be occupied, while actual shaped-face support is checked later by the shared-face coverage pass.
- All remaining horizontal configurations are FullBlock.
- For every shaped voxel, inspect all six faces except the main floor/ceiling surface. A face with exactly three retained cube corners must be fully covered by the neighbor's opposing face; otherwise revert the voxel to FullBlock.
- Triangle-coverage rollback decisions are simultaneous: every candidate is checked against the same air-resolved neighbor-state snapshot, then all rejected shapes become FullBlocks together. This keeps mutually incompatible neighboring shapes symmetric and independent of scan order.

The classifier's direction convention is North=-Z, East=+X, South=+Z, West=-X, with Y up. These directions are explicitly translated to existing Unity hammer-state geometry, whose enum labels use North=+Z. The classifier reads original VoxelType occupancy only; it does not inspect hammer states when deciding solidity. Static rule/mask checks do not claim Unity mesh, collider, compile, or Play Mode validation.

## Ramp walkability

The player CharacterController minimum slope limit remains 58 degrees; any higher serialized limit is preserved and the step offset is unchanged. The current classifier emits existing wedge and inner/outer corner hammer states. Their ramp walkability and collision behavior should be rechecked in Unity Play Mode. No runtime slope or collision test is claimed here.

## Quad triangulation

Current generated wedge and corner states use the baked two-bit face triangulation table. Legacy packed states calculate their six face flags once during ChunkMesher initialization from their endpoint-only corner geometry. Each face evaluates both diagonals, chooses the split with the smaller combined 3D triangle area when both are valid, and marks a face collapsed only when neither split contains a non-degenerate triangle. These flags are cached per packed state, so there is no diagonal search during chunk meshing.

Legacy packed states with code 1 are normalized before assignment or snapshot restoration, ensuring that no saved generated packed state reintroduces a half-height point. This is static geometry logic; it is not a Unity 6.7 compile or Play Mode test.


## Procedural texture seed stability

Albedo and normal maps are rebuilt by `VoxelWorldManager.BuildMaterials` every time a new world is initialized. The 32-bit seed is hashed into a bounded Perlin coordinate before texture generation; raw large seeds are no longer multiplied directly into noise coordinates, avoiding float precision loss on newly generated random worlds. The rebuild validates all 14 albedo and 14 normal maps and logs the active seed.


## Shape-aware neighbor occlusion

The greedy FullBlock mesher culls a full cube face whenever the adjacent voxel is solid, regardless of whether that neighbor is a wedge, inner/outer corner, slab, or another FullBlock. A solid neighbor occupies that voxel cell, so a triangular neighbor face must not leave the complementary portion of an enclosed FullBlock face visible; doing so allowed interior cubes to peek through surrounding ramps. Shaped voxels still use shape-aware polygon containment: opposing face polygons are compared in their shared axis plane and a shaped face is removed only when the neighbor fully covers it. The current face must itself lie on the shared voxel boundary; an internal slope (such as a ramp top below the cell ceiling or a bottom half-slab surface at mid-height) remains visible under a solid voxel in the next cell. All 189 generated/manual shape layouts were checked for convex face polygons in each of the six orientations; the containment test uses that property.
