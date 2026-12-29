# Project Reclaim

Project Reclaim is a Unity 6.7 first-person factory-automation, voxel-world, and PvE reclamation game.

## Current playable slice
- Player-centered horizontal chunk streaming with 16 x 16 x 16 voxel chunks.
- A configurable fixed vertical band, currently chunk Y = -2 through 0.
- Seeded Perlin rolling terrain and a noisy underground cavern.
- One face-culled mesh and MeshCollider per loaded chunk. No GameObject-per-voxel system.
- First-person CharacterController with mouse look, walking, sprinting, jumping, digging, and FactoryFloor placement.
- Runtime-generated tile textures for natural stone, deep rock, alien chitin, and industrial metal.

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
| Place FactoryFloor | Right mouse button |
| Save modified chunks now | F5 |
| Unlock cursor | Escape |
| Re-lock cursor | Left click while unlocked |

## Streaming and persistence
- Default horizontal load radius is 3 chunks (a 7 x 7 column area); a one-chunk unload buffer prevents constant unload/reload at the edge.
- Vertical chunk coordinates currently remain -2 through 0.
- Terrain is regenerated deterministically from the world seed. Only edited chunks are written to disk.
- Chunk snapshots are GZip-compressed, include a format version and checksum, and are validated against the world seed and chunk coordinate when loaded.
- Modified chunks autosave every 25 seconds, when unloaded, on application pause/quit, or manually with F5.
- Save directory: Application.persistentDataPath/ProjectReclaim/World_<seed>/.

## Procedural materials
Four tileable 128 x 128 textures are generated at runtime from the world seed. Chunk face UVs span one texture tile per voxel face. No external image assets or new packages are required.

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
The current mesher uses face-culled cubes with procedural materials. Terrain-forming bevels, industrial machinery, combat, enemy AI, and the full 2.5D factory simulation are later milestones, not claimed as implemented. The serialized SampleScene and Packages/manifest.json remain untouched by the runtime bootstrap.
