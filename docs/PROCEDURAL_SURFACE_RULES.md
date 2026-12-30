# Procedural Surface Smoothing Rules

## Surface classification

A generated floor surface is a solid voxel with air immediately above and solid support immediately below. Its unmodified top plane is at world Y = voxel Y + 1.

A generated cave ceiling is a solid voxel with air immediately below and solid roof immediately above. Its unmodified underside is at world Y = voxel Y.

Ocean and river seabeds remain full blocks. Saved chunk snapshots continue to override generated shape states.

## Half-slab rule

Inspect all eight neighboring X/Z columns (four cardinals and four diagonals). A floor block becomes a bottom half slab, or a cave-ceiling block becomes a top half slab, only when none of those columns contains a supported exposed surface within one voxel vertically. A one-voxel high/low neighbor therefore prevents an isolated slab from breaking a nearby ramp transition.

## Shared-corner rule

Each voxel has four surface corners in SW, SE, NE, NW order. For each world grid corner, sample the four columns that meet there.

- Floors: locate a supported exposed floor top in each of the four columns, allowing the same level, one lower, or one higher relative to the reference block. If all four exist and the maximum-minus-minimum height is at most one voxel, the shared corner height is the **minimum** of those four floor heights.
- Cave ceilings: locate the supported underside in the same four columns, allowing the mirrored one-voxel range. If all four exist and their range is at most one voxel, the shared corner height is the **maximum** of those four underside heights.
- Every cell that meets at that grid corner samples the same four world columns and therefore computes the same absolute corner coordinate. The packed state stores the local offset from that cell's own voxel Y.
- If any of the four surfaces is absent/unsupported, or the four-column range exceeds one voxel, that corner remains at the voxel's unmodified surface plane. This intentionally makes a cliff instead of connecting incompatible heights with intersecting ramps.

The rule uses the intersection of the four adjacent voxel corner ranges. For floors, the only common corner height for a one-voxel step is the lower surface; for ceilings it is the higher underside. This is why one-step joins line up exactly instead of using unrelated per-cell guesses.

## Geometry and persistence

Generated corner layouts encode four ternary corner heights in one VoxelHammerState byte (0 = base, 1 = half, 2 = top). Existing manual states 0-26 are unchanged. Generated floor and ceiling packed ranges are appended as values 27-188. ChunkData still stores 4096 voxel bytes plus 4096 shape bytes, so chunk save version 2 and its 8192-byte payload are unchanged.

The mesher deforms only eight spatial corner positions per block. Each exposed four-corner face is triangulated using whichever diagonal gives the lower sum of the two 3D triangle areas (the lower-total-slope split). If both splits have equal area, a position-based tie-break chooses the same diagonal regardless of polygon winding; if only one split is non-degenerate, that split is used. This keeps top, underside, and all four side-face orientations from changing diagonals simply because their corner arrays are ordered differently. Side faces between any two solid voxels are omitted. Mesh render vertices may be duplicated at face boundaries for flat normals and UV projection, but their positions are always copied from those eight corners. UVs project along the dominant face-normal axis so no cardinal ramp direction collapses its texture coordinates.

Manual H/middle-mouse hammer cycling stops at manual state 26. Hammering a generated packed surface resets it to FullBlock and starts the manual cycle; it never cycles through packed encoding values.

## Synthetic property tests

A source-level synthetic terrain test used 2,000 random 16x16 floor height maps and 2,000 cave-ceiling underside maps. For each map it tested neighboring cell pairs and their shared edge corners:

- Floors: 101,846 shared vertices checked, including 53,374 one-voxel transitions; zero mismatched shared-corner coordinates.
- Cave ceilings: 102,871 shared vertices checked, including 54,136 one-voxel transitions; zero mismatched shared-corner coordinates.
- The remaining cases were classified as multi-step drops or mixed four-column neighborhoods that cannot be represented as one smooth voxel bevel; those remain cliffs by design.

These tests exercise the corner-height and transition predicates in a synthetic occupancy model. They are not a substitute for Unity 6.7 compilation, mesh-collider inspection, or Play Mode validation.


## Quad triangulation property tests

Both possible diagonals were evaluated for every four-corner face. The source-level geometry model covered all 81 ternary packed corner layouts for floors and all 81 for cave ceilings, across all six face orientations, plus all 27 manual hammer shapes across those same six orientations.

- Across the 972 packed-layout face cases, 612 faces had non-zero area; all 612 had two valid split choices, and the selected split had the lower summed 3D triangle area (or the canonical tie-break when equal).
- Across the 162 manual-shape face cases, 90 faces had non-zero area; all 90 had two valid split choices and selected the lower-area split or canonical tie-break. Degenerate collapsed faces were omitted rather than emitting a partial triangle.
- For each top/underside orientation, 24 of 81 layouts favored the first diagonal, 24 favored the alternate diagonal, and 33 were equal-area ties. This confirms there is no single globally shorter diagonal; it depends on the four corner heights.
- All 702 non-degenerate faces were rechecked under four cyclic vertex rotations and reversed winding (5,616 ordering checks). Every case selected the same physical world-space diagonal, independent of array ordering.

These are synthetic geometry/property tests of the diagonal-selection rule, not a Unity 6.7 compile or Play Mode test.
