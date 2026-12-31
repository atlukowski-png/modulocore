# Vertical Slice Roadmap

## Phase 1 — Playable blocky voxel sandbox

- [x] ChunkData with 16 x 16 x 16 flat byte storage.
- [x] Seeded Perlin rolling surface and one hollow underground cavern volume.
- [x] Face-culled chunk meshes and MeshColliders.
- [x] First-person walk, sprint, jump, mouse look, dig, and FactoryFloor placement.
- [x] Player-centered horizontal chunk streaming with a configurable load radius and unload buffer.
- [x] Deterministic chunk regeneration across positive and negative world coordinates.
- [x] Compressed per-chunk persistence for modified chunks, including autosave, unload save, pause/quit flush, and F5 manual save.
- [x] Runtime-generated tile textures for natural stone, deep rock, alien chitin, and industrial metal.
- [ ] Open project in Unity 6.7 and confirm zero Console errors after import.
- [ ] Verify digging/building survives chunk unload, application restart, and reload.
- [ ] Verify chunk seams at all six boundaries while moving quickly across chunk edges.
- [ ] Profile chunk streaming and play at 60+ FPS on target hardware.


## Phase 1.5 — Inventory, construction, and starter equipment

- [x] 27-slot storage and 9-slot hotbar with stack limits and selected-slot input.
- [x] Cursor-stack pickup/place/swap, right-click split/place-one, shift-click quick move, drop, and pickup.
- [x] 2 x 2 crafting grid with starter shaped recipes and output collection.
- [x] Basic construction materials and runtime procedural tile textures.
- [x] Placeable dynamite block with five-second fuse, voxel blast, particle flash, and chain reaction.
- [x] First-person 9mm pistol view model, hitscan firing, ammunition consumption, and damage interface.
- [x] JSON inventory persistence with 20-second autosave and pause/quit/F5 flush.
- [ ] Verify inventory controls, stack movement, crafting recipes, item-name hover tooltips, and persistence in Unity 6.7.
- [ ] Verify dynamite timers, chunk streaming, chain reactions, and blast boundaries in Play Mode.
- [ ] Verify pistol firing, ammo consumption, hit effects, and damage interface against a test target.
- [x] Render transparent isometric 2D inventory icons from miniature 3D item models.
- [x] Replace block mining/placement MeshCollider hit rounding with deterministic voxel-grid DDA ray traversal.
- [ ] Verify icon framing/transparency in Unity 6.7 and confirm DDA selection at edges, corners, chunk seams, and negative coordinates.

## Phase 2 — Terrain-forming auto-tiling
- [ ] Add visual-only 45-degree slopes to exposed NaturalStone and DeepRock.
- [ ] Enforce flush snap beside FactoryFloor and FactoryWall.
- [ ] Differentiate OreVein from AlienChitin with its own material/visual treatment.

## Phase 3 — FPS combat and first hive enemies
- [ ] Hitscan rifle, reload, muzzle flash, crosshair, and flashlight.
- [ ] Shared damageable health contract.
- [ ] Swarmer melee rusher with ledge climbing.
- [ ] Infantry ranged unit with cover behavior.

## Phase 4 — 2.5D stacked factory grid
- [x] 10 Hz pure C# FactorySimulation foundation for the starter iron network.
- [ ] InfiniteDrill, PowerGenerator, LayerElevator, ExportTerminal, and advanced conveyor systems.
- [x] Assign factory machines to vertical layers at the bottom Y boundary of each 16-voxel chunk.
- [x] Restrict factory placement to the active layer plane with a solid support voxel directly beneath.
- [x] Add orthographic top-down factory build mode with layer selection, pan, zoom, placement, and removal.
- [x] Keep machine simulation transfers within their assigned layer.
- [x] Allow conveyor paths to turn 90 degrees by handing items to a perpendicular next belt.
- [x] Replace the initial Plains/Mountains/Ocean/River terrain with Flatlands terraces (550-block regional scale) and continuous RollingHills transition/region biomes (337.5-block mask scale); regional flat levels vary from sea level by up to two 16-voxel layers.
- [ ] Add explicit elevators/chutes for cross-layer item transfer.
- [ ] Visualize ore movement and elevator transfer.

## Phase 4.1 — Starter iron extraction network

- [x] Infinite Iron Ore Node placeable source block with no resource depletion.
- [x] Cardinally oriented Miner with input opposite facing and output along facing.
- [x] Miner produces one Iron Ore per second when connected to an infinite node and aligned conveyor.
- [x] One-item-buffer Conveyor Belt moves ore one cell per 0.1-second factory tick.
- [x] Storage Container accepts incoming ore up to 256 items; output port is disabled by default.
- [x] Factory machine state, cardinal facing, miner cooldown, belt buffer, and container stock persist independently of streamed chunk visuals.
- [ ] Verify a full node -> miner -> conveyor line -> storage network in Unity 6.7 Play Mode.
- [ ] Verify factory chunk-bottom alignment, support checks, top-down pan/zoom, layer switching, placement/removal, conveyor 90-degree turns, Flatlands/RollingHills distribution, terrace transition slopes, chunk-edge height continuity, and factory save migration in Unity 6.7.
- [ ] Verify machine orientation and contents survive chunk unload/reload and application restart.
- [ ] Verify no ore moves into sideways or reversed belts and full storage backs up the belt.

## Phase 5 — First full reclamation site
- [ ] Pre-built ruined drill site covered in breakable AlienChitin.
- [ ] Repair and power-link interaction.
- [ ] Three-wave defense event and buildable turret.
- [ ] Complete breach, clear, repair, defend, and export loop.

## Verification note
Streaming, save/load, and procedural texture code have been committed, but this environment cannot run the Unity Editor or Play Mode. The unchecked validation tasks must be confirmed in Unity 6.7.

## Phase 4.2 — First refinement machine

- [x] Standardize every factory model and inventory thumbnail to blue inputs and orange outputs.
- [x] Add Smelter building and a distinct factory-simulation IronIngot product.
- [x] Convert one IronOre into one IronIngot over 3 seconds using persistent input/output buffers.
- [x] Carry IronIngot on conveyors and store it separately from raw ore.
- [x] Migrate factory save v1-v3 to v4 and inventory save v1-v2 to v3 without resetting existing contents.
- [ ] Verify node -> miner -> conveyor -> smelter -> conveyor -> storage in Unity 6.7 Play Mode.
- [ ] Verify blocked smelter output backs up safely and resumes without item loss.
- [ ] Verify 90-degree belt turns into the smelter and storage accepts both raw ore and ingots.

## Phase 3.5 — Hammerable voxel geometry

- [x] Add independent per-voxel hammer states for full blocks, bottom/top half slabs, cardinal floor/ceiling ramps, and inner/outer floor/ceiling corner ramps.
- [x] Store hammer state separately from VoxelType and persist it through chunk streaming.
- [x] Add chunk save v2 with compatibility for legacy v1 full-block snapshots.
- [x] Generate supported half slabs and packed floor/cave-ceiling corner shapes from a standalone 3x3x3 voxel-neighborhood classifier; larger local height spreads remain full-block cliffs.
- [ ] Verify ramp/slab winding, seams, lighting, player collision, and v1/v2 save reload in Unity 6.7.
- [ ] Inspect generated corner/slab/ramp distribution, face winding, chunk seams, cave-ceiling collision, and shape transitions in Unity 6.7 Play Mode.

## Phase 4.3 — Factory placement clarity and elbows

- [x] Add a dedicated conveyor elbow for exactly one perpendicular incoming belt.
- [x] Make new factory pieces face their orange output toward the player when placed.
- [x] Rotate existing targeted factory machines clockwise with R.
- [x] Add 80%-scale, 50%-opacity ghosts for blocks and factory pieces.
- [ ] Verify elbow switching, target rotation, and transparent material sorting in Unity 6.7 Play Mode.
