# Project Reclaim

Project Reclaim is a Unity 6.7 first-person factory-automation, voxel-world, and PvE reclamation game.

## Current playable slice
- 4 x 4 horizontal field of chunks, each 16 x 16 x 16 voxels.
- Three vertical chunk layers, at chunk Y coordinates -2 through 0.
- Rolling surface terrain from Perlin noise and a hollow underground cavern.
- One face-culled mesh and MeshCollider per chunk. No GameObject-per-voxel system.
- First-person CharacterController with mouse look, walking, sprinting, jumping, digging, and FactoryFloor placement.

## Run it
1. Open the repository root in Unity 6.7.
2. Open Assets/Scenes/SampleScene.
3. Press Play.

| Action | Input |
| --- | --- |
| Move | WASD |
| Look | Mouse |
| Jump | Space |
| Sprint | Left Shift |
| Dig voxel | Left mouse button |
| Place FactoryFloor | Right mouse button |
| Unlock cursor | Escape |
| Re-lock cursor | Left click while unlocked |

## Project navigation
- AI_CONTEXT.txt — short context-loading instructions for coding agents; read first.
- AGENTS.md — mandatory engineering workflow and architecture constraints.
- CLAUDE.md — entry point for Claude-based agents.
- docs/GDD.md — game concept and gameplay loop.
- docs/ARCHITECTURE.md — technical boundaries and voxel/factory rules.
- docs/ROADMAP.md — milestones and acceptance criteria.
- docs/PROJECT_SPEC.txt — verbatim copy of the supplied source specification.
- Assets/_Project/Scripts/FactorySim — pure C# factory contracts.
- Assets/_Project/Scripts/VoxelWorld — chunk data, procedural terrain, meshing, and world manager.
- Assets/_Project/Scripts/Game — player control and runtime bootstrap.

## AI context budget
Do not inspect Unity-generated output or unrelated project files by default. Follow AI_CONTEXT.txt and AGENTS.md. In particular, do not read Library, Temp, Obj, Logs, generated solution/project files, or every asset just to understand a focused code task.

## Implementation boundary
The current mesher uses face-culled cubes. Terrain-forming bevels, industrial machinery, combat, enemy AI, and the full 2.5D factory simulation are later milestones, not claimed as implemented. The serialized SampleScene and Packages/manifest.json are intentionally left untouched by the runtime bootstrap.
