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
                CreateTexture(resolution, seed, 3, "Proc_IndustrialMetal")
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
                    case 0:
                        color = NaturalStone(broad, medium, fine, grain);
                        break;
                    case 1:
                        color = DeepRock(broad, medium, fine, grain);
                        break;
                    case 2:
                        color = AlienChitin(broad, medium, fine, grain, u, v, seedOffset);
                        break;
                    default:
                        color = IndustrialMetal(broad, medium, fine, grain, u, v, seedOffset);
                        break;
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
