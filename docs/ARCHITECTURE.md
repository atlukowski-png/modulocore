# Technical Architecture

## Assemblies and ownership
### Reclaim.FactorySim
Pure C# simulation contracts and later deterministic factory state. This assembly must not reference UnityEngine. Factory nodes are addressed on 2D grids with an integer layer index.

### Reclaim.VoxelWorld
Voxel data, deterministic terrain sampling, chunk streaming, save/load, chunk meshing, and world/chunk coordinate mapping. This assembly may use UnityEngine for vectors, meshes, colliders, Perlin noise, textures, and persistent-data paths.

### Reclaim.Game
Unity-facing runtime components: player control, input, scene bootstrap, and later presentation bridges for simulation systems.

## Runtime performance diagnostics
- Empty chunks retain voxel data for deterministic sampling and save compatibility, but create no render root, MeshRenderer, or MeshCollider. Render data is created lazily if a later edit adds a voxel and destroyed again if the chunk becomes empty. A chunk whose 256 sampled surface heights are all below its bottom skips the 4096 per-voxel terrain samples and shape classification.
- Fully occupied chunks made entirely of ordinary full-block states use a six-boundary-plane greedy fast path; the fourteen interior slices per direction are skipped. Every boundary cell still runs the regular neighbor-coverage test, and faces remain grouped by material IDs. Chunks containing air, water, standalone factory models, or shaped voxels use the normal greedy mesher.
- The F3 panel reports rolling one-second averages and peaks for world update, streaming refresh, collider-range scans, save work, chunk processing, dirty rebuilds, terrain fill, shape classification, chunk generation, mesh building, and collider work.
- Chunk work is paced from a priority-sorted queue. Defaults: 15 ms between generated chunk loads, 10 ms between dirty mesh rebuilds, and at least 6 ms between any two expensive chunk operations. When both work queues are ready, the scheduler alternates so neither new chunk loads nor boundary rebuilds starve.
- Full-block planar cube faces share four vertices across their two triangles. Non-planar/hammer-deformed faces retain the per-triangle normal/tangent path. This preserves the baked diagonal choices while reducing duplicate vertex data for ordinary block faces.
- Greedy meshing combines visible coplanar full-block faces into rectangles on each chunk-local slice, grouped by material. Ramps, half-slabs, corner bevels, and other shaped voxels retain their original per-triangle geometry; greedy masks use the same neighbor-coverage culling rule as the regular mesher. Face UVs are projected from the merged rectangle's chunk-local coordinates so texture scale remains one repeat per voxel.

## Voxel storage and coordinates
- Chunk dimensions: 16 x 16 x 16.
- Voxel size: 1 Unity meter.
- Storage: flat byte array of 4096 entries.
- Flat index: x + z * 16 + y * 256.
- Chunk coordinate uses floor division by 16 on each world axis, including negative X/Y/Z.
- Local coordinate is world coordinate minus chunk coordinate times 16.
- Air is empty; all other current voxel types are solid.

## Streaming lifecycle
- The world streams horizontal chunk columns around the player. Default load radius is 5 chunks; unload radius is 6 chunks to provide a retention buffer. This is an 11 x 11 desired horizontal column area, retaining full-resolution voxel geometry and procedural materials at every distance. MeshColliders are attached only within a configurable 2-chunk horizontal radius; distant chunks remain fully rendered but do not participate in player physics.
- The vertical range is fixed to chunk Y = -3 through +2. The extra lower chunk provides the foundation row for the lowest chunk-bottom factory floor.
- The initial 3 x 3 horizontal area is prioritized; the player spawns once the center surface chunk exists. The wider neighborhood then streams in.
- Missing chunks are generated from the world seed and global voxel coordinates, so terrain remains continuous at chunk boundaries and consistent when revisited.
- Chunk generation and mesh rebuilds are budgeted per frame. Terrain surface height is cached per world X/Z column and reused across all six vertical chunks; the bounded cache retains a one-column sampling margin around the streaming range. Seed-derived Perlin offsets are precomputed once per generator, and cave-shape math is skipped outside its vertical band. Generated hammer classification samples a one-voxel occupancy halo, marks shared lattice vertices with at least five Air/non-solid neighbors, then resolves each voxel's eight-bit vertex mask through a baked lookup table. The classifier does not read terrain profiles or Perlin noise. Same-chunk mesher adjacency reads directly from ChunkData. Dry chunks skip water meshing and do not allocate water GameObjects. Mesh builds reuse main-thread scratch lists, cached 189-state shape faces, and analytically supplied per-triangle normals/tangents instead of recalculating them. Sixteen-bit mesh indices are used whenever the vertex count permits.
- When a chunk loads or unloads, already-loaded neighbors are marked dirty so shared boundary faces are reculled.
- A chunk outside the unload radius is removed from memory and its mesh/collider objects are destroyed.

## Persistence
- ChunkSaveStore stores full voxel snapshots only for chunks that have been modified by gameplay. It does not save untouched procedural terrain.
- Saves live under Application.persistentDataPath/ProjectReclaim/World_<seed>/.
- The active seed is stored in the `ProjectReclaim.ActiveWorldSeed` PlayerPrefs key; the serialized VoxelWorldManager seed remains the fallback when no active seed is set.
- Tools > Project Reclaim > Scene Builder can create a new unused seed, stop Play Mode, wait for save callbacks, delete only the old `World_<seed>` folder, then re-enter Play Mode so the bootstrap regenerates and reloads chunks. The deleted folder includes chunk snapshots, factory buildings, and player inventory for that world.
- Each compressed GZip snapshot stores file-format version, world seed, chunk coordinate, raw byte count, checksum, and compressed voxel bytes.
- Loading always generates the deterministic terrain first, then replaces its voxel array with a validated snapshot when one exists.
- Autosave runs at a configurable interval (25 seconds by default). Modified chunks are also queued on unload; F5, application pause, and application quit synchronously flush pending snapshots.
- Because the snapshot stores the final chunk byte array, a saved chunk retains player edits even if terrain is regenerated differently in a later code version. Changing the world seed selects a separate save directory.

## Rendering and editing
- Each loaded chunk has one generated Mesh and MeshRenderer. A MeshCollider is created only for nearby chunks, and is removed again outside the active collision radius.
- Mesh generation culls a face only when the opposing neighbor shape fully covers it on the shared voxel boundary; ramp tops and partially covered slab/ramp faces remain visible where exposed.
- A voxel edit dirties its own chunk and a neighbor only when the edited local coordinate is on that boundary.
- Dirty chunks rebuild incrementally.
- Chunk faces receive one 0-1 UV tile each, allowing procedural textures to repeat per voxel face.
- Fourteen deterministic 128 x 128 tile albedo textures and matching seamless tangent-space normal maps are regenerated at runtime for every world seed. Seeds are hashed into bounded Perlin coordinates to preserve detail for large 32-bit random seeds. Triangle render vertices are duplicated so face normals and tangents stay flat across ramp diagonals. Normal maps encode chipped stone, strata, chitin veins, metal brushing, soil clods, grass blades, sand ripples, timber grain, brick mortar, ore veins, and machine panel relief. Material-specific metallic, smoothness and bump values distinguish surface classes. Water uses a separate translucent material and non-colliding mesh.
- The active scene can be rebuilt through Tools > Project Reclaim > Scene Builder. It backs up the previous scene, replaces its contents with VoxelSandboxBootstrap, and lets the runtime bootstrap recreate the full playable world in Play Mode.
The terrain mesher uses crisp cube faces. Factory build view uses a horizontal support-layer slice. Water is rendered as a separate translucent surface/shoreline mesh. Visual terrain bevels remain a later milestone.
- Industrial FactoryFloor and FactoryWall blocks remain flush, crisp cubes.

## Procedural terrain
Terrain uses three seed-deterministic types: Flatlands, RollingHills, and Cliffs. Flatlands are chunk-bottom-aligned plateaus at `SeaLevel + layer * 16`, with the layer selected from -2 through +2 by a regional Perlin field at a 550-block scale. A shorter-scale warp deforms the layer field before terrace selection. RollingHills use a 337.5-block biome mask and retain the domain-warped sine-like hill shape. Each of the five terrace layers uses an independent detail-noise field blended continuously across layer boundaries; its default amplitude is 4.2 voxels at frequency 1/50 and is masked off in flat interiors. Cliff strength uses the stronger of regional-layer gradient and actual resulting surface-height gradient, while corridor location/tangent follow the regional field. Selected corridors receive a separate upper rock layer anchored into the higher terrace, with occasional shallow arches. The protected starting site remains flat at Y=15 (first build plane Y=16) with its 40-to-180-block blend radius. All fields use global world coordinates. The final primary terrain height remains bounded to `SeaLevel ±32` voxels. Ocean/river terrain and automatic water placement remain disabled; VoxelType.Water and its renderer remain available. The seeded underground cavern remains.

## Factory grid
- The first surface factory loop uses integer world-voxel positions (GridPos3D) so machines can sit beside one another on the actual terrain grid. The pure Reclaim.FactorySim assembly owns machine types, item buffers, cardinal directions, and the deterministic tick simulation; it has no UnityEngine references.
- CardinalDir is North (+Z), East (+X), South (-Z), West (-X). R cycles the selected factory item's facing clockwise. A machine's Facing is its forward/output direction; the input is the opposite cell.
- InfiniteIronOreNode is a non-consuming, infinite IronOre source. A Miner produces one IronOre each second only when an InfiniteIronOreNode is immediately behind it and a ConveyorBelt is immediately in front of it with the same facing.
- Conveyor belts have a one-item buffer. Every 0.1-second tick moves an item at most one belt cell along its facing. A destination belt may be aligned or turned 90 degrees; its own facing controls the next direction. Immediate 180-degree reversals are rejected. Aligned StorageContainers accept IronOre at the next cell.
- StorageContainer accepts IronOre from the cell behind it when its Facing aligns with the incoming belt. Capacity is 256 IronOre. Its forward output port is modeled but disabled (N/A) in this starter milestone.
- Machine orientation, miner cooldowns, conveyor buffer contents, and stored IronOre persist to factory_buildings.json beside the voxel chunk saves. Chunk load/unload events create and destroy only the local machine visuals; simulation state survives streaming.
- Factory logistics are discrete 2D grids stacked at fixed world Y. Each layer aligns to the bottom of a 16-voxel chunk: world Y = layerIndex * 16. Available indices -2..+2 map to Y=-32,-16,0,16,32; chunk Y=-3 provides support below the lowest layer.
- The protected starting Flatlands site is flat at terrain Y=15, so the first build plane is Y=16 (layer 1). Every new machine must occupy the selected chunk-bottom plane and have a solid voxel immediately below its cell. Elevated floors need constructed platforms. Legacy v1/v2 saves retain positions and contents while assigning old machines to the nearest chunk-bottom layer.
- FactoryMachine stores an explicit layer index, and miner/belt/storage transfer checks are layer-local. Cross-layer movement still requires an explicit elevator/chute node.
- Press B to enter the orthographic top-down factory build view. WASD pans, mouse wheel zooms, Page Up/Down switches layers, R rotates facing, left click places the selected factory machine, right click removes it, and B/Escape exits. Machine models assigned to other floors are hidden in this view. Horizontal chunk streaming follows the build camera while this mode is active.
- The legacy GridPos2D contract remains for pure 2D factory coordinates and future logistics; Unity presentation retains GridPos3D so every machine maps to its exact voxel cell.
- PowerGrid will expose active draw for enemy evolution.

## Player prototype
The starter player uses CharacterController and the New Input System. The camera is a child transform; yaw belongs to the player root and pitch belongs to the camera. Mining and placement use `VoxelWorldManager.RaycastVoxels`, an Amanatides-Woo grid traversal over logical voxel cells. It returns the exact solid cell and last empty cell, avoiding MeshCollider cooking and floating-point hit-point rounding. Chunk MeshColliders remain for CharacterController physics. F5 manually saves modified chunks.

## Player inventory, crafting, and equipment
- Player-facing item data lives in Reclaim.Game, not Reclaim.FactorySim. ItemKind and ItemStack are separate from VoxelType; ItemCatalog maps placeable item stacks to logical voxel IDs.
- Inventory slots 0-26 are storage; slots 27-35 are the nine hotbar positions. Stacks respect per-item limits, the pistol is non-stackable, and the cursor stack supports left/right click transfer, merging, swapping, and half-stack splitting.
- The UI uses Unity IMGUI so the prototype needs no additional package or serialized scene asset. It includes hotbar selection, shift-click quick move, dropping/pickups, item-name hover tooltips, and a four-cell (2 x 2) crafting grid.
- `ItemIconAtlas` renders each item model once with a dedicated URP camera on layer 31, an orthographic isometric view, transparent ARGB render target, and 128 x 128 readback texture. Block icons reuse the actual voxel material; non-block icons use generated miniature models. The player camera excludes layer 31. Icon generation waits for normal URP frame rendering instead of calling `Camera.Render()`.
- CraftingRecipeBook contains shaped 2 x 2 recipes. Craft outputs are moved directly into available inventory slots; shift-click crafts repeatedly while ingredients and output capacity remain.
- Player inventory and crafting-grid contents are JSON-saved beside the current world's chunk snapshots as player_inventory.json. The save uses a temporary file and replacement; autosave runs every 20 seconds, with pause/quit/disable and F5 flushes.
- Dynamite is a VoxelType stored in normal chunk snapshots. DynamiteSystem listens for voxel changes and chunk loads, tracks fuses by world voxel coordinate rather than chunk GameObject, and therefore keeps active fuses while chunks stream out. A saved dynamite block starts a new five-second fuse when loaded in a later game session.
- The dynamite blast removes solid voxels in a spherical radius and arms nearby dynamite for a short chain reaction. It does not yet damage the player or enemies.
- The 9mm pistol is a generated first-person view model. It fires hitscan rays, consumes one Ammo9mm item per shot, and calls IReclaimDamageable on hit components. Magazine/reload behavior, weapon spread, enemy targets, and player damage are future combat work.
- VoxelType IDs 0-19 retain their prior meanings; Smelter is appended as ID 20. Existing chunk snapshots therefore retain their previous voxel meanings.

## Performance boundaries
Do not allocate a GameObject per voxel. Keep one object per loaded chunk and start with straightforward face-culled meshes. Consider Jobs/Burst or instancing only after profiling demonstrates a need. Procedural textures are generated once per world instance and shared by all chunk renderers.

## Factory port convention and smelting

- Port color semantics are consistent in the world models and inventory thumbnails: blue = input, orange = output. A machine's Facing points toward output; its primary input faces the opposite direction.
- InfiniteIronOreNode is an omnidirectional source with four orange ports. Miner consumes ore at its rear blue input and outputs ore at its forward orange port.
- Conveyor belts accept items at the rear or from either side (blue markers), then send them forward along Facing (orange arrow/port). A 90-degree destination belt can receive from its side and its own Facing defines onward travel; immediate 180-degree reversals are rejected.
- Smelter accepts one IronOre in a dedicated input buffer, converts it to one IronIngot over 30 simulation ticks (3 seconds), and places the result in a separate output buffer. A blocked output keeps the ingot buffered rather than discarding it.
- StorageContainer accepts both IronOre and IronIngot, keeping separate counts with a 256-item capacity per material. Its orange forward output remains capped/disabled until extraction is implemented.
- BuildingType.Smelter=9, ItemType.IronIngot=6, VoxelType.Smelter=20, and ItemKind.SmelterBlock=24 are appended IDs. The existing ItemKind.MetalIngot ID is retained and displayed as "Iron Ingot" so existing recipes remain compatible.
- Factory save v4 adds storedIronIngot, inputBufferedItem, and inputBufferCount; old v1-v3 factory saves load with the new fields defaulted. Inventory save v3 adds two smelters to existing v1/v2 inventories without resetting contents.

## Hammer-state voxel geometry

- VoxelType remains the material/block identity. VoxelHammerState is independent per-voxel geometry metadata. Manual values 0-26 remain stable. Generated packed floor/cave-ceiling layouts use values 27-188 to encode four corner endpoints (SW, SE, NE, NW) in the same single byte per voxel. New generated states use only endpoint codes 0 and 2; legacy midpoint code 1 is normalized on assignment and snapshot load. The chunk save v2 payload width and VoxelType IDs do not change.
- ChunkData keeps 4096 voxel bytes and 4096 hammer-state bytes. Chunk save v2 writes both arrays; old v1 4096-byte files remain readable with FullBlock defaults.
- The mesher creates partial slab/ramp surfaces and the same mesh feeds the terrain MeshCollider. Shape changes mark chunks and edge-neighbors dirty and survive save/streaming.
- Every chunk-local lattice vertex is tested against its eight incident voxels. Five or more Air/non-solid neighbors set its toBeSmoothed flag. Each solid voxel then gathers its bottom/top SW, SE, NE, NW flags into an eight-bit mask and resolves it through the baked 256-entry VoxelHammerClassifier table. The initial lookup supports one, two-adjacent, and three-connected flags on one horizontal ring; flat, diagonal-only, mixed-ring and unlisted masks remain FullBlock. The result uses the existing packed floor/cave-ceiling state ranges, remains independent of the terrain generator, and is stored before meshing. Generated packed geometry moves only the original eight cube-corner positions between endpoints; it does not add half-height points. Saved chunk edits override generated shape states. See docs/PROCEDURAL_SURFACE_RULES.md.
- First-person H or middle mouse cycles shape states on solid non-factory blocks.

## Factory elbows and placement controls

- Machine Facing is the orange output direction. On placement, choose the cardinal Facing toward the player. R rotates an already placed machine clockwise; top-down build mode limits rotation to the selected layer.
- A conveyor's L-shaped corner mesh is shown only when exactly one incoming belt approaches from a perpendicular side. Visuals are refreshed around a changed machine and after chunk loads.
- Placement ghosts use 80% scale and 50% opacity. Standard blocks clone their real voxel material/texture; factory ghosts reuse the model builders. Ghosts have no colliders or shadows.


## Cellular water simulation

Liquid is stored separately from block identity as one byte per cell (0–255). Air cells hold arbitrary amounts; hammered solids retain water in their cut-away free volume without losing the underlying block. A per-hammer-state capacity and waterline lookup is derived from the same eight corner heights used by the terrain mesher. Sampled face openings prevent liquid from passing through closed hammer faces.

The solver is a sparse cellular automaton: only wet coordinates enter its deduplicated active queue. Each update attempts downward transfer first, then moves a bounded amount toward the lowest connected horizontal neighbor. Settled cells sleep until nearby liquid, a solid/shape edit, or a chunk load wakes them. There is no upward-pressure model or infinite source mode in this first pass.

Work is limited by `maxWaterCellUpdatesPerTick` (default 96) and `waterTickIntervalSeconds` (default 0.08). At most one tick runs per rendered frame, so a hitch cannot trigger catch-up work. Queue visits and valid wet-cell processing are both bounded by the same tick budget. Water-only changes use a separate dirty set, limited by `maxWaterMeshRebuildsPerFrame` (default 2); they do not rebuild the terrain mesh or MeshCollider. Unloaded chunks are closed to flow, and border cells are awakened when a neighboring chunk loads.

Chunk snapshot format v3 appends 4096 liquid-volume bytes after voxel IDs and hammer states. v1/v2 snapshots remain readable; legacy `VoxelType.Water` markers migrate to full-volume liquid. Normal flow conserves total volume. If a shape edit reduces capacity and adjacent cells cannot accept the excess immediately, the excess remains stored until space becomes available. Shape volumes and surface clipping use sampled corner profiles, so this is a fast approximate cellular solver, not a pressure-based fluid solver.
