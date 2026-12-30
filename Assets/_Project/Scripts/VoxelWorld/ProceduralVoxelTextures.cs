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
                CreateTexture(resolution, seed, 9, "Proc_Dynamite"),
                CreateTexture(resolution, seed, 10, "Proc_InfiniteIronOreNode"),
                CreateTexture(resolution, seed, 11, "Proc_MinerHousing"),
                CreateTexture(resolution, seed, 12, "Proc_ConveyorBelt"),
                CreateTexture(resolution, seed, 13, "Proc_StorageContainer")
            };
        }

        /// <summary>Creates tileable tangent-space normal maps matched to the procedural albedo set.</summary>
        public static Texture2D[] CreateNormalSet(int seed, int resolution = 128)
        {
            resolution = Mathf.Clamp(resolution, 32, 512);
            var maps = new Texture2D[14];
            for (int style = 0; style < maps.Length; style++)
                maps[style] = CreateNormalTexture(resolution, seed, style);
            return maps;
        }

        private static Texture2D CreateNormalTexture(int size, int seed, int style)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = "ProcNormal_" + style,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            float offset = GetSeedOffset(seed, style);
            var heights = new float[size * size];
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                float broad = TileNoise(u, v, 4f, 4f, offset);
                float medium = TileNoise(u, v, 13f, 13f, offset + 7.3f);
                float fine = TileNoise(u, v, 39f, 39f, offset + 19.1f);
                float grain = TileNoise(u, v, 73f, 73f, offset + 31.7f);
                heights[y * size + x] = SampleHeight(style, u, v, broad, medium, fine, grain, offset);
            }

            float strength = GetNormalStrength(style);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int left = (x + size - 1) % size, right = (x + 1) % size;
                int down = (y + size - 1) % size, up = (y + 1) % size;
                float dx = heights[y * size + right] - heights[y * size + left];
                float dy = heights[up * size + x] - heights[down * size + x];
                Vector3 n = new Vector3(-dx * strength, -dy * strength, 1f).normalized;
                pixels[y * size + x] = new Color(n.x * 0.5f + 0.5f,
                    n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
            }
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static float SampleHeight(
            int style, float u, float v, float broad, float medium, float fine, float grain, float offset)
        {
            float h = 0.5f + (broad - 0.5f) * 0.56f +
                      (medium - 0.5f) * 0.34f + (fine - 0.5f) * 0.18f;
            switch (style)
            {
                case 0:
                    h -= Mathf.SmoothStep(0.70f, 0.88f, TileNoise(u, v, 9f, 9f, offset + 131f)) * 0.18f;
                    break;
                case 1:
                    h += (1f - Mathf.Abs(medium * 2f - 1f) - 0.5f) * 0.30f;
                    h -= Mathf.SmoothStep(0.82f, 0.96f, grain) * 0.10f;
                    break;
                case 2:
                    h += Mathf.SmoothStep(0.66f, 0.90f, TileNoise(u, v, 8f, 8f, offset + 41f)) * 0.25f;
                    break;
                case 3:
                    h += (TileNoise(u, v, 11f, 2.2f, offset + 53f) - 0.5f) * 0.24f;
                    h -= Mathf.SmoothStep(0.72f, 0.90f, TileNoise(u, v, 67f, 5f, offset + 67f)) * 0.13f;
                    break;
                case 4:
                    h += (medium - 0.5f) * 0.20f;
                    h -= Mathf.SmoothStep(0.78f, 0.94f, grain) * 0.12f;
                    break;
                case 5:
                    h += (TileNoise(u, v, 17f, 3f, offset + 88f) - 0.5f) * 0.22f;
                    break;
                case 6:
                    h += (TileNoise(u, v, 3f, 17f, offset + 97f) - 0.5f) * 0.12f;
                    break;
                case 7:
                    h += (TileNoise(u, v, 5f, 31f, offset + 101f) - 0.5f) * 0.32f;
                    break;
                case 8:
                {
                    float row = Mathf.Min(Mathf.Repeat(v * 5f, 1f), 1f - Mathf.Repeat(v * 5f, 1f));
                    float col = Mathf.Min(Mathf.Repeat(u * 4f, 1f), 1f - Mathf.Repeat(u * 4f, 1f));
                    h -= (1f - Mathf.SmoothStep(0.018f, 0.055f, Mathf.Min(row, col))) * 0.28f;
                    h += (fine - 0.5f) * 0.14f;
                    break;
                }
                case 9:
                    h += Mathf.Repeat((u + v) * 9f, 1f) < 0.22f ? 0.10f : -0.035f;
                    break;
                case 10:
                    h += Mathf.SmoothStep(0.64f, 0.88f, TileNoise(u, v, 9f, 9f, 171f)) * 0.30f;
                    break;
                case 11:
                {
                    float panel = Mathf.Repeat(u * 6f, 1f);
                    h -= panel < 0.045f || v < 0.035f || v > 0.965f ? 0.20f : 0f;
                    break;
                }
                case 12:
                {
                    float roller = Mathf.Repeat(v * 9f, 1f);
                    h += roller < 0.035f || roller > 0.965f ? 0.18f : -0.025f;
                    break;
                }
                case 13:
                {
                    bool seam = Mathf.Repeat(u * 5f, 1f) < 0.035f || Mathf.Repeat(v * 5f, 1f) < 0.035f;
                    h -= seam ? 0.19f : 0f;
                    break;
                }
            }
            return Mathf.Clamp01(h);
        }

        private static float GetNormalStrength(int style)
        {
            switch (style)
            {
                case 0: return 15f;
                case 1: return 18f;
                case 2: return 14f;
                case 3: return 11f;
                case 4: return 15f;
                case 5: return 10f;
                case 6: return 7f;
                case 7: return 15f;
                case 8: return 20f;
                case 9: return 8f;
                case 10: return 18f;
                case 11: return 12f;
                case 12: return 9f;
                case 13: return 12f;
                default: return 12f;
            }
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
            float seedOffset = GetSeedOffset(seed, style);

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
                    case 9: color = Dynamite(broad, medium, fine, grain, u, v); break;
                    case 10: color = IronOreNode(broad, medium, fine, grain, u, v); break;
                    case 11: color = MinerHousing(broad, medium, fine, grain, u, v); break;
                    case 12: color = ConveyorBelt(broad, medium, fine, grain, u, v); break;
                    case 13: color = StorageContainer(broad, medium, fine, grain, u, v); break;
                    default: color = NaturalStone(broad, medium, fine, grain); break;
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
            float value = 0.64f + (broad - 0.5f) * 0.62f +
                          (medium - 0.5f) * 0.43f + (fine - 0.5f) * 0.24f;
            float speckle = grain > 0.78f ? 0.19f : (grain < 0.20f ? -0.17f : 0f);
            value = Mathf.Clamp01(value + speckle);
            return new Color(0.40f, 0.42f, 0.43f) * value;
        }

        private static Color DeepRock(float broad, float medium, float fine, float grain)
        {
            float ridges = 1f - Mathf.Abs(medium * 2f - 1f);
            float value = 0.50f + (broad - 0.5f) * 0.55f +
                          (fine - 0.5f) * 0.37f - ridges * 0.20f;
            if (grain > 0.84f)
                value += 0.10f;
            return new Color(0.23f, 0.27f, 0.33f) * Mathf.Clamp01(value);
        }

        private static Color AlienChitin(
            float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float ridged = 1f - Mathf.Abs(TileNoise(u, v, 8f, 8f, offset + 41f) * 2f - 1f);
            float vein = Mathf.SmoothStep(0.78f, 0.98f, ridged);
            float value = 0.59f + (broad - 0.5f) * 0.44f +
                          (medium - 0.5f) * 0.34f + (fine - 0.5f) * 0.19f;
            Color baseColor = new Color(0.33f, 0.24f, 0.32f) * Mathf.Clamp01(value);
            Color veinColor = new Color(0.52f, 0.36f, 0.43f);
            baseColor = Color.Lerp(baseColor, veinColor, vein * 0.68f);
            if (grain > 0.88f)
                baseColor *= 1.16f;
            return baseColor;
        }

        private static Color IndustrialMetal(
            float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float brush = TileNoise(u, v, 11f, 2.2f, offset + 53f);
            float scratches = TileNoise(u, v, 67f, 5f, offset + 67f);
            float value = 0.57f + (broad - 0.5f) * 0.22f +
                          (brush - 0.5f) * 0.31f + (medium - 0.5f) * 0.15f;
            if (scratches < 0.26f)
                value *= 0.52f;
            if (grain > 0.96f)
                value += 0.12f;
            return new Color(0.52f, 0.57f, 0.61f) * Mathf.Clamp01(value);
        }

        private static Color Dirt(float broad, float medium, float fine, float grain)
        {
            float value = 0.66f + (broad - 0.5f) * 0.58f +
                          (medium - 0.5f) * 0.42f + (fine - 0.5f) * 0.25f;
            if (grain > 0.80f) value += 0.19f;
            if (grain < 0.18f) value -= 0.17f;
            return new Color(0.37f, 0.23f, 0.14f) * Mathf.Clamp01(value);
        }

        private static Color Grass(float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float mottling = TileNoise(u, v, 7f, 7f, offset + 88f);
            float value = 0.65f + (broad - 0.5f) * 0.43f +
                          (medium - 0.5f) * 0.34f + (fine - 0.5f) * 0.21f;
            Color green = new Color(0.25f, 0.43f, 0.16f) * Mathf.Clamp01(value);
            return Color.Lerp(green, new Color(0.38f, 0.49f, 0.20f), mottling * 0.52f);
        }

        private static Color Sand(float broad, float medium, float fine, float grain)
        {
            float value = 0.73f + (broad - 0.5f) * 0.34f +
                          (medium - 0.5f) * 0.23f + (fine - 0.5f) * 0.15f;
            if (grain > 0.82f) value += 0.08f;
            return new Color(0.71f, 0.62f, 0.41f) * Mathf.Clamp01(value);
        }

        private static Color Wood(float broad, float medium, float fine, float grain, float u, float v, float offset)
        {
            float rings = TileNoise(u, v, 5f, 31f, offset + 101f);
            float value = 0.68f + (broad - 0.5f) * 0.34f +
                          (medium - 0.5f) * 0.34f + (fine - 0.5f) * 0.17f;
            value *= 0.70f + rings * 0.48f;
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
                return new Color(0.22f, 0.21f, 0.20f) * (0.78f + fine * 0.26f);

            float value = 0.68f + (broad - 0.5f) * 0.35f +
                          (medium - 0.5f) * 0.27f + (fine - 0.5f) * 0.17f;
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

        private static Color IronOreNode(float broad, float medium, float fine, float grain, float u, float v)
        {
            float vein = Mathf.SmoothStep(0.66f, 0.88f, TileNoise(u, v, 9f, 9f, 171f));
            float value = 0.57f + (broad - 0.5f) * 0.42f +
                          (medium - 0.5f) * 0.31f + (fine - 0.5f) * 0.19f;
            Color rock = new Color(0.22f, 0.25f, 0.27f) * Mathf.Clamp01(value);
            Color iron = new Color(0.66f, 0.68f, 0.67f) * (0.72f + grain * 0.24f);
            return Color.Lerp(rock, iron, vein * 0.75f);
        }

        private static Color MinerHousing(float broad, float medium, float fine, float grain, float u, float v)
        {
            float panel = Mathf.Repeat(u * 6f, 1f);
            float seam = panel < 0.045f || v < 0.035f || v > 0.965f ? 0.40f : 1f;
            float value = 0.62f + (broad - 0.5f) * 0.30f +
                          (medium - 0.5f) * 0.25f + (fine - 0.5f) * 0.15f;
            Color steel = new Color(0.30f, 0.35f, 0.39f) * Mathf.Clamp01(value * seam);
            if (Mathf.Repeat((u + v) * 12f, 1f) < 0.16f)
                steel = Color.Lerp(steel, new Color(0.83f, 0.52f, 0.10f), 0.38f);
            if (grain > 0.97f)
                steel *= 1.12f;
            return steel;
        }

        private static Color ConveyorBelt(float broad, float medium, float fine, float grain, float u, float v)
        {
            float roller = Mathf.Repeat(v * 9f, 1f);
            float value = 0.60f + (broad - 0.5f) * 0.22f +
                          (medium - 0.5f) * 0.31f + (fine - 0.5f) * 0.16f;
            Color rubber = new Color(0.07f, 0.085f, 0.09f) * Mathf.Clamp01(value);
            if (roller < 0.035f || roller > 0.965f)
                rubber = new Color(0.42f, 0.46f, 0.49f) * (0.62f + grain * 0.25f);
            if (Mathf.Repeat(u * 18f, 1f) < 0.03f)
                rubber *= 0.75f;
            return rubber;
        }

        private static Color StorageContainer(float broad, float medium, float fine, float grain, float u, float v)
        {
            float seam = (Mathf.Repeat(u * 5f, 1f) < 0.035f ||
                          Mathf.Repeat(v * 5f, 1f) < 0.035f) ? 0.72f : 1f;
            float value = 0.62f + (broad - 0.5f) * 0.34f +
                          (medium - 0.5f) * 0.24f + (fine - 0.5f) * 0.15f;
            Color metal = new Color(0.28f, 0.34f, 0.38f) * Mathf.Clamp01(value * seam);
            if (Mathf.Repeat((u + v) * 8f, 1f) < 0.14f)
                metal = Color.Lerp(metal, new Color(0.80f, 0.54f, 0.15f), 0.22f);
            return metal;
        }

        // Blend translated Perlin samples so opposite texture edges meet at the same value.
        /// <summary>
        /// Converts any 32-bit world seed into a bounded, well-resolved Perlin coordinate.
        /// Raw large seeds lose fractional float precision and flatten generated texture maps.
        /// </summary>
        private static float GetSeedOffset(int seed, int style)
        {
            unchecked
            {
                uint hash = (uint)seed ^ ((uint)(style + 1) * 0x9E3779B9u);
                hash ^= hash >> 16;
                hash *= 0x7FEB352Du;
                hash ^= hash >> 15;
                hash *= 0x846CA68Bu;
                hash ^= hash >> 16;
                return (hash & 0x00FFFFFFu) / 1048576f;
            }
        }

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
