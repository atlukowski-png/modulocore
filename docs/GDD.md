# Game Design Document — Project Reclaim

## High concept
Restore a lost human space-mining export planet overrun by an ancient bio-gothic alien faction. The experience combines escalating factory expansion, large-scale 3D industry, destructible cave combat, and tactical alien defenders.

## Core reclamation loop
1. Stage at a surface foothold. Craft ammunition, turrets, repair kits, and mobility upgrades.
2. Breach and clear. Push across the surface or descend into overrun extraction ruins and multi-layer caves.
3. Purge and repair. Remove AlienChitin blocking machinery, destroy ritual anchors, repair drills/elevators, and reconnect power.
4. Survive the startup wave. Powering up a reclaimed site triggers a defensive response.
5. Automate and defend. Stabilized deep nodes feed the surface export grid while escalating counter-attacks test the outpost.

## World and factory design
- Infinite deep ore nodes provide long-term resource supply.
- Reclaimed ruins offer pre-built extraction/refining infrastructure at hazardous fixed locations.
- Scratch-built outposts cost more but allow better placement and defensive layouts.
- Factory logistics are 2.5D: discrete 2D grids stacked at the bottom Y boundary of each 16-voxel chunk. Every machine requires a solid floor voxel beneath it. Elevated floors need constructed support; explicit elevators and chutes will connect layers.

## Enemy archetypes
- **Swarmers:** fast melee rushers that can climb short voxel ledges.
- **Breachers:** volatile rushers that detonate and damage terrain or defenses.
- **Infantry:** ranged units that use rocks and machinery as cover.
- **Line-Breakers:** armored heavy units with temporary shields that can smash machinery and blocking terrain.
- **Vertical Disruptors:** hovering enemies and bio-turrets that exploit shafts and punish ground-only defenses.

## Progression pressure
Enemy evolution should be driven primarily by active power draw and industrial output, rather than an idle timer. Increased production should require stronger military readiness.

## Starter inventory and crafting slice
The first sandbox inventory uses 27 storage slots, a nine-slot hotbar, stack management, item drops/pickups, and a 2 x 2 player crafting grid. The initial item set includes basic terrain and industrial blocks, wood/planks/bricks, dynamite, gunpowder, metal ingots, 9mm rounds, and a compact 9mm sidearm. Dynamite is a placeable timed voxel explosive with a five-second fuse. The sidearm is a basic hitscan prototype; full enemy combat and weapon progression remain future work.

## First factory extraction prototype
The first factory network is a cardinal-direction grid assigned to chunk-bottom vertical layers, with a Factorio-style top-down build mode for working on one layer at a time. Conveyor belts can route through 90-degree turns as the next belt's facing sets onward direction.

## Current prototype focus
The current playable prototype includes a first-person player, streamed voxel terrain with smaller regional chunk-bottom-aligned Flatlands terraces and compact, naturally wavy RollingHills transition regions, inventory/crafting, starter equipment, a turning iron-conveyor chain, chunk-bottom factory layers, and a top-down layer build view. Elevators/chutes for cross-layer logistics, power networks, and combat enemies remain later milestones.

## Factory port language and first smelting chain

Factory piece ports follow a universal palette: blue means input and orange means output. Machine facing indicates the output direction; the primary input faces the opposite way. Conveyors support side-entry turns. The first refining line is Infinite Iron Ore Node -> Miner -> Conveyor -> Smelter -> Conveyor -> Storage. The Smelter consumes one Iron Ore over 3 seconds and produces one Iron Ingot. Storage records raw ore and ingots separately; material withdrawal from storage remains future work.

## Hammerable block geometry

Blocks keep their original material identity when shaped as a full cube, bottom/top half slab, four directional floor ramps, four mirrored cave-ceiling ramps, and inner/outer corner ramps in all four orientations (including mirrored cave-ceiling corners). These are geometry states, not separate inventory items. Procedural generation classifies exposed ground and cave surfaces from their horizontal neighbors and vertical support; the same mesh supplies collision.

## Factory placement language

New factory machines automatically face their orange output toward the player. R rotates an existing machine, rather than changing the next placement. A lone perpendicular conveyor input is represented by an L-shaped elbow model. Placement ghosts show the target piece at 80% scale and 50% opacity.
