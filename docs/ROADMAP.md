# Vertical Slice Roadmap

## Phase 1 — Playable blocky voxel sandbox
- [x] ChunkData with 16 x 16 x 16 flat byte storage.
- [x] 4 x 4 horizontal chunks and three vertical chunk layers.
- [x] Seeded Perlin rolling surface and one hollow underground cavern volume.
- [x] Face-culled chunk meshes and MeshColliders.
- [x] First-person walk, sprint, jump, mouse look, dig, and FactoryFloor placement.
- [ ] Open project in Unity 6.7 and confirm zero Console errors.
- [ ] Verify digging at chunk boundaries rebuilds neighboring meshes correctly.
- [ ] Play-test movement, cave access, and placement at 60+ FPS on target hardware.

## Phase 2 — Terrain-forming auto-tiling
- [ ] Add visual-only 45-degree slopes to exposed NaturalStone and DeepRock.
- [ ] Enforce flush snap beside FactoryFloor and FactoryWall.
- [ ] Add material/vertex differentiation for natural stone, deep rock, chitin, ore, and industrial blocks.

## Phase 3 — FPS combat and first hive enemies
- [ ] Hitscan rifle, reload, muzzle flash, crosshair, and flashlight.
- [ ] Shared damageable health contract.
- [ ] Swarmer melee rusher with ledge climbing.
- [ ] Infantry ranged unit with cover behavior.

## Phase 4 — 2.5D stacked factory grid
- [ ] 10 Hz pure C# FactorySimulation.
- [ ] InfiniteDrill, ConveyorBelt, PowerGenerator, LayerElevator, and ExportTerminal.
- [ ] Build-mode preview snapped to WorldY = LayerIndex * 4.
- [ ] Visualize ore movement and elevator transfer.

## Phase 5 — First full reclamation site
- [ ] Pre-built ruined drill site covered in breakable AlienChitin.
- [ ] Repair and power-link interaction.
- [ ] Three-wave defense event and buildable turret.
- [ ] Complete breach, clear, repair, defend, and export loop.

## Verification note
The Phase 1 code is an initial implementation. It has not been opened or compiled in the Unity Editor from this environment. The unchecked validation tasks must be performed in Unity.
