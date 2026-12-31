using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Shared PBR appearance data for the 14 terrain texture-array slices.
    /// The legacy material path and the single-material mesh path read the same values.
    /// </summary>
    public static class VoxelMaterialCatalog
    {
        public const int Count = 14;

        private static readonly string[] Names =
        {
            "Natural Stone", "Deep Rock", "Alien Chitin", "Industrial Metal",
            "Dirt", "Grass", "Sand and Gravel", "Wood and Planks",
            "Brick", "Dynamite", "Iron Ore Node", "Miner Housing",
            "Conveyor Belt", "Storage Container"
        };

        // x = normal scale, y = metallic, z = smoothness.
        private static readonly Vector3[] SurfaceProperties =
        {
            new Vector3(1.35f, 0.04f, 0.25f),
            new Vector3(1.55f, 0.08f, 0.30f),
            new Vector3(1.45f, 0.18f, 0.42f),
            new Vector3(1.10f, 0.78f, 0.68f),
            new Vector3(1.35f, 0.00f, 0.08f),
            new Vector3(1.05f, 0.00f, 0.08f),
            new Vector3(0.80f, 0.00f, 0.12f),
            new Vector3(1.35f, 0.05f, 0.30f),
            new Vector3(1.60f, 0.00f, 0.18f),
            new Vector3(0.80f, 0.12f, 0.30f),
            new Vector3(1.65f, 0.24f, 0.44f),
            new Vector3(1.05f, 0.58f, 0.50f),
            new Vector3(0.90f, 0.34f, 0.34f),
            new Vector3(1.05f, 0.62f, 0.50f)
        };

        public static string GetName(int index)
        {
            ValidateIndex(index);
            return Names[index];
        }

        public static Vector3 GetSurfaceProperties(int index)
        {
            ValidateIndex(index);
            return SurfaceProperties[index];
        }

        /// <summary>
        /// TEXCOORD1 payload: texture-array slice, normal scale, metallic, smoothness.
        /// Every vertex in a face carries the same payload so it interpolates constantly.
        /// </summary>
        public static Vector4 GetVertexPayload(int index)
        {
            Vector3 properties = GetSurfaceProperties(index);
            return new Vector4(index, properties.x, properties.y, properties.z);
        }

        private static void ValidateIndex(int index)
        {
            if ((uint)index >= Count)
                throw new System.ArgumentOutOfRangeException(nameof(index));
        }
    }
}
