# Project Reclaim

Project Reclaim is a Unity 6.7 first-person factory-automation, voxel-world, and PvE reclamation game.

## Current playable slice
- Player-centered horizontal chunk streaming with 16 x 16 x 16 voxel chunks.
- A configurable fixed vertical band, now chunk Y = -3 through +2; the extra lower chunk provides support for the lowest factory floor.
- Deterministic Plains, Mountains, Ocean, and River biomes, seeded Perlin terrain, sea-level water, and a noisy underground cavern.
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
- Default horizontal load radius is 3 chunks (a 7 x 7 column area); a one-chunk unload buffer prevents constant unload/reload at the edge.
- Streamed vertical chunk coordinates currently span -3 through +2; factory build layers remain -2 through +2.
- Terrain is regenerated deterministically from the world seed. Only edited chunks are written to disk.
- Chunk snapshots are GZip-compressed, include a format version and checksum, and are validated against the world seed and chunk coordinate when loaded.
- Modified chunks autosave every 25 seconds, when unloaded, on application pause/quit, or manually with F5.
- Save directory: Application.persistentDataPath/ProjectReclaim/World_<seed>/.

## Terrain biomes and water
- **Plains:** mostly level grassland; the protected starting area is flat at Y=15, aligned to the Y=16 factory floor.
- **Mountains:** broad rocky ridges and peaks above the plains.
- **Ocean:** lowered sandy seabeds filled with water to Y=15.
- **Rivers:** warped, winding gravel channels filled to the same waterline.
- Water uses appended voxel ID 19, is non-solid for support and raycast logic, and is rendered in a separate translucent surface/shoreline mesh without a MeshCollider.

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
- The starting plains site is flat at terrain Y=15, so the first build plane is Y=16. Machines must occupy the active chunk-bottom plane and have solid ground directly underneath. Build a solid platform before placing machines on an elevated layer.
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
- Procedural generation uses exact 8-neighbor patterns: exterior corner = exactly three air cells forming an L (one diagonal plus its two adjacent cardinals); interior corner = exactly one diagonal air cell; straight ramp = exactly three air cells in a straight row (one cardinal plus its two adjacent diagonals), with the other five neighbors solid. Ramps are only emitted when the landing strip is flat, supported, exactly one voxel away, and does not itself contain a ramp candidate. Zero cardinal neighbors selects a supported bottom slab on floors or a top slab on cave ceilings. Floors test the block's Y slice; cave ceilings test the mirrored slice below. Every hammered block is built by moving the original eight cube-corner positions; no subdivided corner grid or added geometric control points are used. Face render vertices may be duplicated at UV/normal seams only. Shape state is persisted alongside voxel type in chunk save v2; v1 chunk saves still load as full blocks.
- Conveyor belts use an L-shaped elbow model when exactly one incoming belt feeds the cell from a perpendicular side; its blue port is the side input and orange path points to the forward output.
- New factory machinery faces its orange output toward the player on placement. Aim at an existing machine and press R to rotate it clockwise; in top-down build mode R targets the cursor cell on the selected layer.
- Block and factory placement ghosts are 80% scale and 50% alpha. Ordinary block ghosts use the same voxel texture/material, while factory ghosts use the actual procedural machine models.


## Unity scene rebuild tool and deeper procedural materials

Open **Tools → Project Reclaim → Scene Builder** to replace the active scene with a clean runtime-bootstrap scene. The tool first creates a timestamped backup under the scene's `Backups` folder, then saves a scene containing `VoxelSandboxBootstrap`. Enter Play Mode to regenerate the voxel world, factory systems and player from the currently imported code. It does not modify Build Settings or Project Settings.

Procedural voxel materials now use stronger albedo contrast plus seamless generated tangent-space normal maps. Stone fractures, rock striations, brick mortar, timber grain, soil clumps, ore veins, and industrial panel/roller relief respond to scene lighting. Material-specific metallic and smoothness values distinguish stone, organic surfaces, rubber, and metal.
