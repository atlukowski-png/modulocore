# Project Reclaim

Project Reclaim is a Unity 6.7 first-person factory-automation, voxel-world, and PvE reclamation game.

## Current playable slice
- Player-centered horizontal chunk streaming with 16 x 16 x 16 voxel chunks.
- A configurable fixed vertical band, now chunk Y = -3 through +2; the extra lower chunk provides support for the lowest factory floor.
- Three deterministic terrain types: chunk-bottom-aligned Flatlands terraces, RollingHills transitions, and narrow Cliffs corridors with supported overhang lips and occasional shallow arches. The 550-block regional field and 337.5-block rolling mask retain the broad world layout; a shorter-scale layer warp pulls some flat regions closer together. Each terrace has its own two-scale Perlin height field (default amplitude 4.2 at 1/78 and 1/27 frequencies); adjacent layer elevations are blended independently, so their relative spacing varies and creates stronger cliff transitions. Flat plateau interiors remain protected. A restrained thermal pass runs before voxel sampling and hammer classification. The protected starting area remains flat at Y=15. Deterministic 3D spaghetti caves carve winding tunnels 8-42 voxels below the local surface outside the protected 60-voxel spawn radius.
- One face-culled mesh and MeshCollider per loaded chunk. No GameObject-per-voxel system.
- First-person CharacterController with mouse look, walking, sprinting, jumping, digging, and FactoryFloor placement.
- Runtime-generated tile textures for the basic block set, including natural stone, deep rock, dirt, grass, sand, gravel, wood, planks, brick, dynamite, alien chitin, and industrial metal.
- Inventory item icons are rendered from the actual miniature item models using an orthographic isometric camera and transparent thumbnails.
- First production chain: Infinite Iron Ore Node -> Miner -> Conveyor Belts -> Smelter -> Conveyor Belts -> Storage Container.
- The Smelter converts one Iron Ore into one Iron Ingot in 3 seconds; containers track raw ore and ingots separately.

## Run it
1. Open the repository root in Unity 6.7.
2. Open Assets/Scenes/SampleScene.
3. Press Play. The initial spawn area loads first; surrounding chunks stream in as you move.

| Action | Input |
| --- | --- |
| Move | WASD |
| Look | Mouse |
| Jump | Space |
| Sprint | Left Shift |
| Dig voxel | Left mouse button |
| Place selected block | Right mouse button |
| Mine block / fire pistol | Left mouse button |
| Open / close inventory | E |
| Select hotbar slot | 1-9 or mouse wheel |
| Drop selected item | Q (Shift + Q drops the stack) |
| Rotate factory machine output/facing direction | R |
| Toggle top-down factory build mode | B |
| Pan / zoom factory build view | WASD / mouse wheel |
| Select factory layer | Page Up / Page Down |
| Place / remove factory machine in build mode | Left / right mouse button |
| Save world and inventory now | F5 |
| Hammer voxel shape | H / middle mouse |\n| Unlock cursor | Escape |
| Re-lock cursor | Left click while unlocked |

## Streaming and persistence
- Default horizontal load radius is 5 chunks (an 11 x 11 column area) with a one-chunk unload buffer. The streaming system retains full voxel and texture detail at every loaded distance; physics MeshColliders are created only within 2 horizontal chunks of the player.
- Streamed vertical chunk coordinates currently span -3 through +2; factory build layers remain -2 through +2.
- Terrain is regenerated deterministically from the world seed. Only edited chunks are written to disk.
- Chunk snapshots are GZip-compressed, include a format version and checksum, and are validated against the world seed and chunk coordinate when loaded.
- Modified chunks autosave every 25 seconds, when unloaded, on application pause/quit, or manually with F5.
- Save directory: Application.persistentDataPath/ProjectReclaim/World_<seed>/.

## Terrain biomes
- **Flatlands:** broad plateaus whose tops sit at chunk-bottom factory levels: sea level ±0, 1, or 2 full 16-voxel layers. Their interiors remain exactly flat.
- **RollingHills:** smaller domain-warped transitions using the existing sine-like hills and noise variation.
- **Cliffs:** narrow corridors where the warped terrace field rises steeply. A separate upper voxel layer creates supported cliff lips; selected segments get shallow arch openings under the lip, without opening a deep cave system.
- Every terrace layer has independent broad and fine Perlin height fields. Their offsets are applied to the individual layer elevations before neighboring layers are blended, so noise changes terrace-to-terrace spacing and contributes real surface slope to cliff detection. The fields are masked out of flat interiors. A deterministic thermal erosion pass redistributes material only where local height differences exceed its talus threshold; hammer shapes are classified after the complete terrain voxel fill.
- Terrain profiles are cached in global X/Z coordinates, so noise, erosion, cliff geometry and arches match across chunk borders. The protected spawn area remains exactly at terrain Y=15 with the first factory build plane at Y=16.
- Detailed generation behavior and serialized controls are documented in [Docs/TerrainGeneration.md](Docs/TerrainGeneration.md).
## Procedural materials
Fourteen tileable 128 x 128 textures are generated at runtime from the world seed for terrain, industrial, explosive, and factory machine material families. Water uses its own translucent material.


## Inventory, crafting, and combat prototype
- Minecraft-style 36-slot inventory: 27 storage slots plus a 9-slot hotbar, stack limits, left-click pickup/place/swap, right-click half-stack and single-item placement, shift-click quick move, item drops, and world pickups.
- Press E to open the inventory. The screen includes a 2 x 2 crafting grid and output slot. The cursor stack is returned to inventory on close, or dropped if the inventory is full.
- Starter recipes: one wood block -> four planks; two planks in a line -> four sticks; four stone blocks -> four bricks; two gunpowder over two sand -> two dynamite blocks; two metal ingots plus gunpowder -> twelve 9mm rounds.
- The starter kit includes common block types, dynamite, a 9mm pistol, ammunition, an infinite iron node, miners, conveyor belts, storage containers, and two smelters. Existing inventory saves are upgraded without losing existing items.
- Place Dynamite with right click. Its five-second fuse destroys nearby voxels in a spherical radius and can trigger nearby dynamite. Explosions create a short particle and light effect.
- Select the 9mm pistol in the hotbar and left-click to fire a hitscan round. Each shot consumes one 9mm round from inventory; hitscan targets can implement IReclaimDamageable. This is a prototype view model and damage bridge, not a complete enemy/combat system.
- Inventory state is saved to player_inventory.json in the current world's save directory, autosaved every 20 seconds, and flushed on pause, quit, disable, and F5.
- Basic building blocks include stone, deep rock, dirt, grass, sand, gravel, wood, planks, brick, factory floor/wall, alien chitin, ore vein, and dynamite. Their tile textures are procedurally generated at runtime.
- Inventory thumbnails are captured once at runtime from 3D block/item models with a transparent background and a fixed isometric orthographic view. The gameplay camera excludes the dedicated preview layer.

## Stacked factory layers and build mode
- Factory layers sit at the bottom Y boundary of every 16-voxel chunk: world Y = layer index x 16. Available build layers are -2 through +2; chunk Y=-3 is streamed to support the lowest floor.
- The starting Flatlands site is flat at terrain Y=15, so the first build plane is Y=16. Machines must occupy the active chunk-bottom plane and have solid ground directly underneath. Build a solid platform before placing machines on an elevated layer.
- Press B for a Factorio-style orthographic top-down view. WASD pans, the mouse wheel zooms, Page Up/Down changes the active layer, R changes machine facing, left click places the selected factory machine, and right click removes a machine.
- The top-down view shows machine models for the selected layer only. Factory transfers are layer-local; machines cannot pass items between floors without a future elevator/chute system.

## Starter factory network
- Factory blocks: Infinite Iron Ore Node, Miner, Conveyor Belt, and Storage Container. They are placeable inventory items and use a separate machine-state save file, while their block occupancy is still part of the saved voxel chunks.
- Press R while holding a factory block to cycle its facing North -> East -> South -> West. For the Miner, facing is the output direction; its input is directly behind it. Place an Infinite Iron Ore Node behind the Miner and a Conveyor Belt directly in front, with the belt facing the same way.
- A Miner produces one Iron Ore item per second when the input node and aligned output belt are present. It does not consume the infinite node.
- Each Conveyor Belt has a one-item buffer and moves iron one adjacent cell per 0.1-second tick. A belt outputs along its facing; the next belt can face a different direction to make a 90-degree corner, and its facing sets onward flow. Immediate 180-degree reversals are rejected. A visible iron nugget appears while occupied.
- A Storage Container faces the same direction as the incoming belt. Its input port is on the back side; it accepts Iron Ore from the belt in front of that input, and stores up to 256 ore. The forward output port is present but disabled for now.
- The top-left factory HUD reports stored Iron Ore and Iron Ingots. Port convention: blue = input, orange = output.
- Machine direction, miner cooldown, conveyor contents, and storage counts are saved in factory_buildings.json beside world chunk saves. Machines remain in the simulation while their terrain chunks stream out. Existing version 1 inventory saves are upgraded without replacing the existing player items.

## Project navigation
- AI_CONTEXT.txt — short context-loading instructions for coding agents; read first.
- AGENTS.md — mandatory engineering workflow and architecture constraints.
- CLAUDE.md — entry point for Claude-based agents.
- docs/GDD.md — game concept and gameplay loop.
- docs/ARCHITECTURE.md — technical boundaries and voxel/factory rules.
- docs/ROADMAP.md — milestones and acceptance criteria.
- docs/PROJECT_SPEC.txt — verbatim copy of the supplied source specification.
- Assets/_Project/Scripts/FactorySim — pure C# factory contracts.
- Assets/_Project/Scripts/VoxelWorld — chunk storage, streaming, persistence, terrain, meshing, and runtime textures.
- Assets/_Project/Scripts/Game — player control and runtime bootstrap.

## AI context budget
Do not inspect Unity-generated output or unrelated project files by default. Follow AI_CONTEXT.txt and AGENTS.md. In particular, do not read Library, Temp, Obj, Logs, generated solution/project files, or every asset just to understand a focused code task.

## Implementation boundary
The current mesher uses face-culled cubes with procedural materials. The starter iron extraction network is implemented; expanded 2.5D logistics, additional industrial machinery, combat enemies, and terrain-forming bevels remain later milestones. The serialized SampleScene and Packages/manifest.json remain untouched by the runtime bootstrap.

## Factory port convention and smelting

Factory models and inventory thumbnails use one rule: **blue = input, orange = output**. A machine's facing direction points toward its orange output; the primary blue input is on the opposite face. Conveyors also accept side entry for perpendicular turns, with blue markers on both sides. The infinite Iron Ore node has orange output markers on all four sides. Storage has a blue rear input and a capped orange forward output; storage extraction is not yet implemented.

The Smelter has a blue rear input and orange forward output. It accepts one Iron Ore, processes it for 3 seconds, then sends one Iron Ingot down its output conveyor. Iron Ingot reuses the existing Metal Ingot inventory/crafting item ID, now displayed as "Iron Ingot". Storage tracks raw Iron Ore and Iron Ingots separately, 256 of each per container. The top-left factory HUD shows both totals.

Factory save format v4 persists smelter input/output buffers, processing time remaining, and stored ingot counts. It reads old v1-v3 factory saves. Inventory save format v3 adds two smelters to older inventories without replacing existing inventory contents.

## Hammerable voxel geometry, factory elbows, and placement ghosts

- Hammer states are geometry settings of the existing block, not additional block types: Full Block, Bottom/Top Half Slabs, four floor ramps, four mirrored cave-ceiling ramps, and inner/outer corner ramps in all four orientations (with ceiling-mirrored corner variants). Press H in first-person mode or middle mouse in first-person/top-down factory mode to cycle a solid non-factory block. Material and VoxelType remain unchanged.
- Generated hammer geometry is classified by a standalone `VoxelHammerClassifier` after terrain fill and thermal erosion. For each exposed floor or cave ceiling, the 3x3x3 occupancy stencil is evaluated at all eight cube vertices. Each vertex counts the eight voxels sharing that world-space point; fewer than four solid voxels sets its bit in an 8-bit deformation mask. A baked 256-entry lookup stores both floor and ceiling shape results for that mask. Floors deform the exposed top ring and keep the bottom anchored; ceilings deform the exposed bottom ring and keep the top anchored. The table covers half-slabs, cardinal ramps, inner/outer corners, and packed opposite-diagonal corners. No per-corner height averaging or Perlin-dependent shape inference runs during classification. The selected `VoxelHammerState` is stored in the existing per-voxel shape byte; chunk save v2 remains unchanged. See docs/PROCEDURAL_SURFACE_RULES.md.
- A separate `VoxelHammerTransitionRules` pass recognizes a supported ascending L-corner / lower-block / upper-cardinal-ramp triple and a narrow 2x2 45-degree diagonal checker that converts paired L corners into point triangles and opposite FullBlocks into L corners. It converts the three cells together into ramp / inner-L / point-triangle shapes, mirrors the pattern for cave ceilings, scans chunk margins, and leaves ambiguous overlapping matches unchanged. A further checker turns two perpendicular exposed cardinal ramps facing the same solid FullBlock junction into two point corners and a shared inner/L corner; the center itself need not be surface-exposed. A mixed cardinal-ramp / inner-L checker explicitly tests both binary neighbor orderings for every perpendicular direction pair, requires the L's special corner to meet the shared vertex, and converts both neighbors to point corners with an L at the solid center. The center need not itself be surface-exposed; its atomic group has priority over generic transition proposals. A final priority-3 FullBlock-centred 3x3x3 occupancy matcher uses 0=air, 1=solid, 2=wildcard across rotations/reflections and vertical ceiling mirroring, with an air-or-point-triangle guard directly above/below the center; it turns the center into an L and the two cardinal cells bordering the unique diagonal opening into point corners.
- Conveyor belts use an L-shaped elbow model when exactly one incoming belt feeds the cell from a perpendicular side; its blue port is the side input and orange path points to the forward output.
- New factory machinery faces its orange output toward the player on placement. Aim at an existing machine and press R to rotate it clockwise; in top-down build mode R targets the cursor cell on the selected layer.
- Block and factory placement ghosts are 80% scale and 50% alpha. Ordinary block ghosts use the same voxel texture/material, while factory ghosts use the actual procedural machine models.


## Unity scene rebuild tool and deeper procedural materials

Use **New World — Delete Old Save & Reload Chunks** in the same window to create a fresh unused seed. In Play Mode the tool first exits Play Mode so chunk, factory and inventory save callbacks finish; it then deletes only the previous `World_<seed>` folder, stores the new active seed and re-enters Play Mode. The bootstrap reads that seed and builds fresh chunks around the spawn. This permanently deletes the old world's chunk edits, factory buildings and player inventory, but leaves all other seed folders untouched.

Open **Tools → Project Reclaim → Scene Builder** to replace the active scene with a clean runtime-bootstrap scene. The tool first creates a timestamped backup under the scene's `Backups` folder, then saves a scene containing `VoxelSandboxBootstrap`. Enter Play Mode to regenerate the voxel world, factory systems and player from the currently imported code. It does not modify Build Settings or Project Settings.

Procedural voxel materials use stronger albedo contrast plus seamless generated tangent-space normal maps. Each triangle has independent render vertices, face normals and tangents, so normal-map lighting does not average across non-planar ramp diagonals. The world seed is hashed into a bounded Perlin offset, and all 14 albedo plus 14 normal maps are regenerated and logged whenever a new world initializes, including large random seeds. Stone fractures, rock striations, brick mortar, timber grain, soil clumps, ore veins, and industrial panel/roller relief respond to scene lighting. Material-specific metallic and smoothness values distinguish stone, organic surfaces, rubber, and metal.


## Voxel performance notes

See [Docs/VoxelPerformance.md](Docs/VoxelPerformance.md) for current meshing, batching, and profiling decisions.
