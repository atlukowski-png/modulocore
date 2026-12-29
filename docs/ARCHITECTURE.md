# Technical Architecture

## Assemblies and ownership
### Reclaim.FactorySim
Pure C# simulation contracts and later deterministic factory state. This assembly must not reference UnityEngine. Factory nodes are addressed on 2D grids with an integer layer index.

### Reclaim.VoxelWorld
Voxel data, procedural terrain sampling, chunk meshing, and world/chunk coordinate mapping. This assembly may use UnityEngine for vectors, meshes, colliders, and Perlin noise.

### Reclaim.Game
Unity-facing runtime components: player control, input, scene bootstrap, and later presentation bridges for simulation systems.

## Voxel storage
- Chunk dimensions: 16 x 16 x 16.
- Voxel size: 1 Unity meter.
- Storage: flat byte array of 4096 entries.
- Flat index: x + z * 16 + y * 256.
- Chunk coordinate uses floor division by 16 on each world axis, including negative Y.
- Local coordinate is world coordinate minus chunk coordinate times 16.
- Air is empty; all other current voxel types are solid.

## Rendering and editing
- Each chunk has one generated Mesh, MeshRenderer, and MeshCollider.
- Mesh generation emits faces adjacent to Air, sampling across chunk boundaries.
- A voxel edit dirties its own chunk and a neighbor only when the edited local coordinate is on that boundary.
- Dirty chunks rebuild incrementally after initialization.
- The current mesher uses crisp cube faces. Visual terrain bevels are a later milestone and must not change logical voxel coordinates.
- Industrial FactoryFloor and FactoryWall blocks remain flush, crisp cubes.

## Procedural terrain
The first generator uses a seeded 2D Perlin height field for rolling terrain. It fills solid material below the surface, uses DeepRock at depth, and carves one noisy cavern chamber in the lower chunk layer.

## Factory grid
- Fixed tick rate: 10 Hz (0.1 seconds).
- Layer-to-world mapping: WorldY = LayerIndex * 4.
- Surface is layer 0, upper cavern is layer -1, and deep extraction is layer -2.
- Each active layer will store factory nodes by a 2D GridPos2D key.
- Conveyors use discrete simulation buffers; layer transitions use explicit LayerElevator or OreChute nodes.
- PowerGrid will expose active draw for enemy evolution.

## Player prototype
The starter player uses CharacterController and the New Input System. The camera is a child transform; yaw belongs to player root and pitch belongs to camera. A camera ray hits the chunk MeshCollider. The hit face normal selects the voxel to dig or the adjacent cell in which to place FactoryFloor.

## Performance boundaries
Do not allocate a GameObject per voxel. Start with straightforward face-culled mesh per chunk. Consider Jobs/Burst or instancing only after profiling demonstrates a need.
