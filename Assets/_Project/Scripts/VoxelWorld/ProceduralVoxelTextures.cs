using UnityEngine;

namespace Reclaim.VoxelWorld
{
    /// <summary>
    /// Builds small seamless, tileable material maps at runtime. No source image assets
    /// or external texture packages are required.
    /// </summary>
    public static class ProceduralVoxelTextures
    {
        public static Texture2D[] CreateDefaultSet(int seed, int resolution = 128)
        {
            resolution = Mathf.Clamp(resolution, 32, 512);
            return new[]
            {
                CreateTexture(resolution, seed, 0, "Proc_NaturalStone"),
                CreateTexture(resolution, seed, 1, "Proc_DeepRock"),
                CreateTexture(resolution, seed, 2, "Proc_AlienChitin"),
                CreateTexture(resolution, seed, 3, "Proc_IndustrialMetal"),
                CreateTexture(resolution, seed, 4, "Proc_Dirt"),
                CreateTexture(resolution, seed, 5, "Proc_Grass"),
                CreateTexture(resolution, seed, 6, "Proc_Sand"),
                CreateTexture(resolution, seed, 7, "Proc_Wood"),
                CreateTexture(resolution, seed, 8, "Proc_Brick"),
                CreateTexture(resolution, seed, 9, "Proc_Dynamite")
            };
        }

        private static Texture2D CreateTexture(int size, int seed, int style, string textureName)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = textureName,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };

            var pixels = new Color32[size * size];
            float seedOffset = seed * 0.019f + style * 23.71f;

            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size;
                float v = y / (float)size;
                float broad = TileNoise(u, v, 4f, 4f, seedOffset);
                float medium = TileNoise(u, v, 13f, 13f, seedOffset + 7.3f);
                float fine = TileNoise(u, v, 39f, 39f, seedOffset + 19.1f);
                float grain = TileNoise(u, v, 73f, 73f, seedOffset + 31.7f);

                Color color;
                switch (style)
                {
                    case 0: color = NaturalStone(broad, medium, fine, grain); break;
                    case 1: color = DeepRock(broad, medium, fine, grain); break;
                    case 2: color = AlienChitin(broad, medium, fine, grain, u, v, seedOffset); break;
                    case 3: color = IndustrialMetal(broad, medium, fine, grain, u, v, seedOffset); break;
                    case 4: color = Dirt(broad, medium, fine, grain); break;
                    case 5: color = Grass(broad, medium, fine, grain, u, v, seedOffset); break;
                    case 6: color = Sand(broad, medium, fine, grain); break;
                    case 7: color = Wood(broad, medium, fine, grain, u, v, seedOffset); break;
                    case 8: color = Brick(broad, medium, fine, grain, u, v); break;
                    default: color = Dynamite(broad, medium, fine, grain, u, v); break;
                }

                color.a = 1f;
                pixels[y * size + x] = color;
            }

            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static Color NaturalStone(float broad, float medium, float fine, float grain)
        {
            float value = 0.69f + (broad - 0.5f) * 0.34f +
                          (medium - 0.5f) * 0.25f + (fine - 0.5f) * 0.14f;
            float speckle = grain > 0.79f ? 0.12f : (grain < 0.18f ? -0.10f : 0f);
            value = Mathf.Clamp01(value + speckle);
            return new Color(0.40f, 0.42f, 0.43f) * value;
        }

        private static Color DeepRock(float broad, float medium, float fine, float grain)
        {
            float ridges = 1f - Mathf.Abs(medium * 2f - 1f);
            float value = 0.56f + (broad - 0.5f) * 0.32f +
                          (fine - 0.5f) * 0.22f - ridges * 0.12f;
            if (grain > 0.84f)
                value += 0.10f;
            return new Color(0.23f, 0.27f, 0.33f) * Mathf.Clamp01(value);
        }

        private static Color AlienChitin(
            float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float ridged = 1f - Mathf.Abs(TileNoise(u, v, 8f, 8f, offset + 41f) * 2f - 1f);
            float vein = Mathf.SmoothStep(0.78f, 0.98f, ridged);
            float value = 0.61f + (broad - 0.5f) * 0.25f +
                          (medium - 0.5f) * 0.21f + (fine - 0.5f) * 0.09f;
            Color baseColor = new Color(0.33f, 0.24f, 0.32f) * Mathf.Clamp01(value);
            Color veinColor = new Color(0.52f, 0.36f, 0.43f);
            baseColor = Color.Lerp(baseColor, veinColor, vein * 0.45f);
            if (grain > 0.88f)
                baseColor *= 1.16f;
            return baseColor;
        }

        private static Color IndustrialMetal(
            float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float brush = TileNoise(u, v, 11f, 2.2f, offset + 53f);
            float scratches = TileNoise(u, v, 67f, 5f, offset + 67f);
            float value = 0.57f + (broad - 0.5f) * 0.11f +
                          (brush - 0.5f) * 0.17f + (medium - 0.5f) * 0.08f;
            if (scratches < 0.20f)
                value *= 0.70f;
            if (grain > 0.96f)
                value += 0.12f;
            return new Color(0.52f, 0.57f, 0.61f) * Mathf.Clamp01(value);
        }

        private static Color Dirt(float broad, float medium, float fine, float grain)
        {
            float value = 0.70f + (broad - 0.5f) * 0.32f +
                          (medium - 0.5f) * 0.23f + (fine - 0.5f) * 0.13f;
            if (grain > 0.82f) value += 0.13f;
            if (grain < 0.16f) value -= 0.12f;
            return new Color(0.37f, 0.23f, 0.14f) * Mathf.Clamp01(value);
        }

        private static Color Grass(float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float mottling = TileNoise(u, v, 7f, 7f, offset + 88f);
            float value = 0.68f + (broad - 0.5f) * 0.24f +
                          (medium - 0.5f) * 0.20f + (fine - 0.5f) * 0.12f;
            Color green = new Color(0.25f, 0.43f, 0.16f) * Mathf.Clamp01(value);
            return Color.Lerp(green, new Color(0.38f, 0.49f, 0.20f), mottling * 0.35f);
        }

        private static Color Sand(float broad, float medium, float fine, float grain)
        {
            float value = 0.76f + (broad - 0.5f) * 0.18f +
                          (medium - 0.5f) * 0.12f + (fine - 0.5f) * 0.08f;
            if (grain > 0.82f) value += 0.08f;
            return new Color(0.71f, 0.62f, 0.41f) * Mathf.Clamp01(value);
        }

        private static Color Wood(float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float rings = TileNoise(u, v, 5f, 31f, offset + 101f);
            float value = 0.72f + (broad - 0.5f) * 0.17f +
                          (medium - 0.5f) * 0.18f + (fine - 0.5f) * 0.08f;
            value *= 0.84f + rings * 0.22f;
            if (grain > 0.94f) value *= 0.78f;
            return new Color(0.47f, 0.29f, 0.14f) * Mathf.Clamp01(value);
        }

        private static Color Brick(float broad, float medium, float fine, float grain, float u, float v)
        {
            float row = Mathf.Repeat(v * 5f, 1f);
            float staggeredU = u * 4f + (Mathf.Floor(v * 5f) % 2f) * 0.5f;
            float jointX = Mathf.Min(Mathf.Repeat(staggeredU, 1f), 1f - Mathf.Repeat(staggeredU, 1f));
            float jointY = Mathf.Min(row, 1f - row);
            bool mortar = jointX < 0.035f || jointY < 0.035f;
            if (mortar)
                return new Color(0.31f, 0.29f, 0.27f) * (0.85f + fine * 0.18f);

            float value = 0.72f + (broad - 0.5f) * 0.18f +
                          (medium - 0.5f) * 0.14f + (fine - 0.5f) * 0.09f;
            if (grain > 0.91f) value += 0.08f;
            return new Color(0.53f, 0.25f, 0.19f) * Mathf.Clamp01(value);
        }

        private static Color Dynamite(float broad, float medium, float fine, float grain, float u, float v)
        {
            float stripe = Mathf.Repeat((u + v) * 9f, 1f);
            Color baseColor = stripe < 0.22f
                ? new Color(0.90f, 0.67f, 0.16f)
                : new Color(0.60f, 0.08f, 0.07f);
            float value = 0.80f + (broad - 0.5f) * 0.16f +
                          (medium - 0.5f) * 0.10f + (fine - 0.5f) * 0.07f;
            if (grain > 0.95f) value *= 0.75f;
            return baseColor * Mathf.Clamp01(value);
        }

        // Blend translated Perlin samples so opposite texture edges meet at the same value.
        private static float TileNoise(
            float u, float v, float frequencyX, float frequencyY, float offset)
        {
            float x = u * frequencyX + offset;
            float y = v * frequencyY + offset * 0.713f;

            float a = Mathf.PerlinNoise(x, y);
            float b = Mathf.PerlinNoise(x - frequencyX, y);
            float c = Mathf.PerlinNoise(x, y - frequencyY);
            float d = Mathf.PerlinNoise(x - frequencyX, y - frequencyY);

            float top = Mathf.Lerp(a, b, u);
            float bottom = Mathf.Lerp(c, d, u);
            return Mathf.Lerp(top, bottom, v);
        }
    }
}
