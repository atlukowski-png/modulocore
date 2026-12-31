using System.Collections.Generic;
using UnityEngine;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    /// <summary>
    /// Tracks placed dynamite voxels independently of chunk render objects. A fuse continues
    /// while its chunk is unloaded; saved dynamite starts a fresh fuse when loaded in a session.
    /// </summary>
    public sealed class DynamiteSystem : MonoBehaviour
    {
        [SerializeField, Min(0.5f)] private float fuseSeconds = 5f;
        [SerializeField, Min(1f)] private float blastRadius = 3.5f;

        private readonly Dictionary<Vector3Int, float> _fuses = new Dictionary<Vector3Int, float>();
        private readonly List<Vector3Int> _detonationQueue = new List<Vector3Int>();
        private VoxelWorldManager _world;

        public void Initialize(VoxelWorldManager world)
        {
            if (_world == world)
                return;

            if (_world != null)
            {
                _world.ChunkLoaded -= OnChunkLoaded;
                _world.VoxelChanged -= OnVoxelChanged;
            }

            _world = world;
            if (_world == null)
                return;

            _world.ChunkLoaded += OnChunkLoaded;
            _world.VoxelChanged += OnVoxelChanged;
        }

        private void Update()
        {
            if (_world == null || _fuses.Count == 0)
                return;

            _detonationQueue.Clear();
            foreach (KeyValuePair<Vector3Int, float> pair in _fuses)
            {
                if (Time.time >= pair.Value && _world.IsChunkLoadedAt(pair.Key))
                    _detonationQueue.Add(pair.Key);
            }

            for (int i = 0; i < _detonationQueue.Count; i++)
                Detonate(_detonationQueue[i]);
        }

        private void OnChunkLoaded(ChunkData chunk)
        {
            if (chunk == null)
                return;

            Vector3Int origin = chunk.WorldOrigin;
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                if (chunk.Get(x, y, z) != VoxelType.Dynamite)
                    continue;

                Vector3Int position = origin + new Vector3Int(x, y, z);
                if (!_fuses.ContainsKey(position))
                    _fuses.Add(position, Time.time + fuseSeconds);
            }
        }

        private void OnVoxelChanged(Vector3Int position, VoxelType previous, VoxelType current)
        {
            if (current == VoxelType.Dynamite)
                _fuses[position] = Time.time + fuseSeconds;
            else if (previous == VoxelType.Dynamite)
                _fuses.Remove(position);
        }

        private void Detonate(Vector3Int center)
        {
            _fuses.Remove(center);
            if (_world.GetVoxel(center) != VoxelType.Dynamite)
                return;

            _world.TrySetVoxel(center, VoxelType.Air);

            int radius = Mathf.CeilToInt(blastRadius);
            float radiusSquared = blastRadius * blastRadius;
            for (int y = -radius; y <= radius; y++)
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            {
                Vector3Int position = center + new Vector3Int(x, y, z);
                if ((x * x) + (y * y) + (z * z) > radiusSquared)
                    continue;

                VoxelType voxel = _world.GetVoxel(position);
                if (voxel == VoxelType.Air)
                    continue;

                if (voxel == VoxelType.Dynamite)
                {
                    _fuses[position] = Time.time + 0.25f;
                    continue;
                }

                _world.TrySetVoxel(position, VoxelType.Air);
            }

            SpawnExplosionEffect(center + Vector3.one * 0.5f);
            Debug.Log("Project Reclaim: dynamite detonated at " + center, this);
        }

        private static void SpawnExplosionEffect(Vector3 position)
        {
            GameObject effect = new GameObject("Dynamite Explosion");
            effect.transform.position = position;

            ParticleSystem particles = effect.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.duration = 0.35f;
            main.loop = false;
            main.startLifetime = 0.55f;
            main.startSpeed = 7f;
            main.startSize = 0.16f;
            main.startColor = new Color(1f, 0.48f, 0.12f, 1f);
            main.maxParticles = 100;

            var emission = particles.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 60) });

            var shape = particles.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.35f;

            ParticleSystemRenderer particleRenderer = particles.GetComponent<ParticleSystemRenderer>();
            Shader particleShader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (particleShader == null) particleShader = Shader.Find("Particles/Standard Unlit");
            if (particleShader != null)
            {
                particleRenderer.material = new Material(particleShader);
            }

            particles.Play();

            GameObject lightObject = new GameObject("Explosion Flash");
            lightObject.transform.position = position;
            Light light = lightObject.AddComponent<Light>();
            light.color = new Color(1f, 0.43f, 0.12f);
            light.intensity = 6f;
            light.range = 9f;
            Destroy(lightObject, 0.13f);
            Destroy(effect, 2f);
        }

        private void OnDestroy()
        {
            if (_world == null)
                return;

            _world.ChunkLoaded -= OnChunkLoaded;
            _world.VoxelChanged -= OnVoxelChanged;
        }
    }
}
