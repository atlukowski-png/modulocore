# Project Reclaim — Agent Engineering Rules

## Project overview
Project Reclaim is a Unity 6.7 3D first-person factory-automation and PvE extraction/world-clearing game. The project uses URP and the New Input System.

Before changing a major system, consult:
- docs/GDD.md for game design and the reclamation loop.
- docs/ARCHITECTURE.md for voxel, factory, and AI architecture.
- docs/ROADMAP.md for milestones and acceptance criteria.

## Mandatory workflow: read, plan, implement, verify
1. Read AI_CONTEXT.txt, this file, and relevant design sections.
2. Inspect target scripts and direct call sites. Avoid unrelated assets and generated files.
3. For multi-file or architectural changes, state exact files and plan and obtain user approval before implementation. The initial starter-slice files in this commit were explicitly approved.
4. Implement a narrow, testable vertical slice.
5. Verify with Unity Editor, Unity MCP, or available build/test output. Distinguish static code review from an actual Unity compile or Play Mode test.

## Non-negotiable architecture
### Voxel world
- Never spawn a GameObject per voxel.
- Chunks are 16 x 16 x 16 and contain 4096 bytes in a flat byte array.
- Flat index: x + z * 16 + y * 256.
- One generated mesh and one MeshCollider per chunk.
- Logical voxel positions remain integer-aligned.
- Mesh generation may later add visual-only terrain bevels; do not distort logical coordinates.
- Mark only the edited chunk and adjacent chunk(s) touched by a boundary edit dirty.

### Factory simulation
- All factory simulation logic belongs in Assets/_Project/Scripts/FactorySim and Reclaim.FactorySim.
- FactorySim must have no UnityEngine references and keep noEngineReferences enabled.
- Factory logistics use 2D grids on fixed Y layers. Each layer is aligned to the bottom Y boundary of a 16-voxel chunk; every placed machine requires a solid support voxel directly below it.
- Cross-layer movement uses explicit elevator/chute nodes, not arbitrary physics.
- Conveyor item movement is simulation-driven, not Rigidbody-driven.

### General Unity code
- Use standard C# first. Do not introduce ECS/Entities or Jobs/Burst without explicit request and profiling justification.
- Use the New Input System. Do not use UnityEngine.Input.
- Use URP/Lit materials with a sensible fallback when runtime shader lookup fails.
- Keep MonoBehaviours as thin Unity-facing bridges around data and systems.
- Reference shared constants; avoid duplicated chunk/layer magic numbers.
- Do not change Packages/manifest.json, packages-lock.json, or ProjectSettings unless required and explicitly approved.

## Folder boundaries
- Custom code: Assets/_Project/Scripts/{FactorySim,VoxelWorld,Game}/
- Scenes and authored assets: Assets/_Project/{Scenes,Prefabs,Materials,Data}/
- Design documents: docs/

## Context and generated files
Follow AI_CONTEXT.txt. Do not read Library, Temp, Obj, Logs, UserSettings, Builds, generated IDE files, or the full Assets tree unless the task requires it. Do not dump unrelated .meta files into context.

## Completion reports
Report changed files and behavior. Include verification performed and its limits. Never say code compiles/runs unless Unity actually confirmed it. Mention unresolved assumptions and known limitations.
