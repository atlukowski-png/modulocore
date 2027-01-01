using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Reclaim.VoxelWorld;

namespace Reclaim.Game
{
    /// <summary>
    /// Renders each inventory item model once to a transparent, orthographic isometric
    /// thumbnail. A dedicated preview layer keeps the temporary models out of gameplay.
    /// </summary>
    public sealed class ItemIconAtlas : MonoBehaviour
    {
        private const int PreviewLayer = 31;
        private const int IconResolution = 128;

        private readonly Dictionary<ItemKind, Texture2D> _icons =
            new Dictionary<ItemKind, Texture2D>();
        private GameObject _previewRoot;
        private RenderTexture _renderTexture;
        private bool _ready;

        public bool IsReady => _ready;

        public void Initialize(VoxelWorldManager world)
        {
            StartCoroutine(BuildIcons(world));
        }

        public Texture2D GetIcon(ItemKind item)
        {
            _icons.TryGetValue(item, out Texture2D icon);
            return icon;
        }

        private IEnumerator BuildIcons(VoxelWorldManager world)
        {
            int layerMask = 1 << PreviewLayer;
            _previewRoot = new GameObject("Isometric Item Icon Renderer");
            _previewRoot.hideFlags = HideFlags.HideInHierarchy;

            GameObject cameraObject = new GameObject("Item Icon Camera");
            cameraObject.layer = PreviewLayer;
            cameraObject.transform.SetParent(_previewRoot.transform, false);
            cameraObject.transform.position = new Vector3(3.2f, 3.0f, -3.2f);
            cameraObject.transform.rotation =
                Quaternion.LookRotation(Vector3.zero - cameraObject.transform.position, Vector3.up);

            Camera camera = cameraObject.AddComponent<Camera>();
            camera.enabled = true;
            camera.orthographic = true;
            camera.orthographicSize = 0.88f;
            camera.aspect = 1f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 20f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            camera.cullingMask = layerMask;
            camera.depth = -100f;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.useOcclusionCulling = false;

            GameObject lightObject = new GameObject("Item Icon Key Light");
            lightObject.layer = PreviewLayer;
            lightObject.transform.SetParent(_previewRoot.transform, false);
            lightObject.transform.rotation = Quaternion.Euler(42f, -35f, 0f);
            Light keyLight = lightObject.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.intensity = 1.15f;
            keyLight.color = new Color(1f, 0.95f, 0.86f);
            keyLight.cullingMask = layerMask;
            keyLight.shadows = LightShadows.None;

            _renderTexture = new RenderTexture(
                IconResolution, IconResolution, 24, RenderTextureFormat.ARGB32)
            {
                name = "Runtime Isometric Item Icon Target",
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            _renderTexture.Create();
            camera.targetTexture = _renderTexture;

            for (int value = (int)ItemKind.StoneBlock;
                 value <= (int)ItemKind.WaterBucket; value++)
            {
                ItemKind item = (ItemKind)value;
                List<Material> temporaryMaterials;
                GameObject model = BuildModel(item, world, out temporaryMaterials);
                model.transform.SetParent(_previewRoot.transform, false);
                SetLayerRecursively(model, PreviewLayer);
                model.SetActive(true);

                // URP renders enabled cameras through its normal frame pipeline.
                // Capture at end-of-frame rather than calling Camera.Render() directly.
                yield return new WaitForEndOfFrame();

                RenderTexture previousTarget = RenderTexture.active;
                RenderTexture.active = _renderTexture;
                var icon = new Texture2D(
                    IconResolution, IconResolution, TextureFormat.RGBA32, false, false)
                {
                    name = "ItemIcon_" + item,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                icon.ReadPixels(new Rect(0, 0, IconResolution, IconResolution), 0, 0, false);
                icon.Apply(false, true);
                RenderTexture.active = previousTarget;

                _icons[item] = icon;
                model.SetActive(false);
                for (int materialIndex = 0; materialIndex < temporaryMaterials.Count; materialIndex++)
                {
                    if (temporaryMaterials[materialIndex] != null)
                        Destroy(temporaryMaterials[materialIndex]);
                }
            }

            camera.enabled = false;
            camera.targetTexture = null;
            _renderTexture.Release();
            Destroy(_renderTexture);
            _renderTexture = null;
            Destroy(_previewRoot);
            _previewRoot = null;
            _ready = true;
        }

        private GameObject BuildModel(
            ItemKind item, VoxelWorldManager world, out List<Material> temporaryMaterials)
        {
            temporaryMaterials = new List<Material>();
            var root = new GameObject("Preview_" + item);
            root.SetActive(false);

            if (item == ItemKind.InfiniteIronOreNodeBlock ||
                item == ItemKind.MinerBlock ||
                item == ItemKind.ConveyorBeltBlock ||
                item == ItemKind.StorageContainerBlock ||
                item == ItemKind.SmelterBlock)
            {
                BuildFactoryItemModel(item, root.transform, temporaryMaterials);
                return root;
            }

            if (ItemCatalog.TryGetVoxelType(item, out VoxelType voxel))
            {
                Material material = world != null ? world.GetVoxelMaterial(voxel) : null;
                if (material == null)
                    material = CreateMaterial(ItemCatalog.GetColor(item), temporaryMaterials);

                AddCube(root.transform, "Block", Vector3.zero,
                    Vector3.one * 0.82f, material);
                if (item == ItemKind.DynamiteBlock)
                {
                    Material fuseMaterial = CreateMaterial(
                        new Color(0.82f, 0.64f, 0.22f), temporaryMaterials);
                    AddCylinder(root.transform, "Fuse", new Vector3(0f, 0.43f, 0f),
                        new Vector3(0.075f, 0.09f, 0.075f), Quaternion.identity, fuseMaterial);
                    AddSphere(root.transform, "Fuse Tip", new Vector3(0f, 0.53f, 0f),
                        Vector3.one * 0.065f,
                        CreateMaterial(new Color(0.9f, 0.33f, 0.08f), temporaryMaterials));
                }

                return root;
            }

            switch (item)
            {
                case ItemKind.Glock9mm:
                    BuildPistol(root.transform, temporaryMaterials);
                    break;
                case ItemKind.Ammo9mm:
                    BuildBullet(root.transform, temporaryMaterials);
                    break;
                case ItemKind.Gunpowder:
                    BuildPowder(root.transform, temporaryMaterials);
                    break;
                case ItemKind.MetalIngot:
                    BuildIngot(root.transform, temporaryMaterials);
                    break;
                case ItemKind.Stick:
                    Material stick = CreateMaterial(ItemCatalog.GetColor(item), temporaryMaterials);
                    AddCylinder(root.transform, "Stick", Vector3.zero,
                        new Vector3(0.11f, 0.40f, 0.11f),
                        Quaternion.Euler(0f, 0f, 42f), stick);
                    break;
                case ItemKind.WaterBucket:
                    BuildWaterBucket(root.transform, temporaryMaterials);
                    break;
            }

            return root;
        }

        private void BuildFactoryItemModel(ItemKind item, Transform root, List<Material> materials)
        {
            Material steel = CreateMaterial(new Color(0.30f, 0.36f, 0.40f), materials);
            Material dark = CreateMaterial(new Color(0.07f, 0.09f, 0.11f), materials);
            Material safety = CreateMaterial(new Color(0.91f, 0.59f, 0.12f), materials);
            Material blue = CreateMaterial(new Color(0.04f, 0.48f, 0.96f), materials);
            Material orange = CreateMaterial(new Color(1.0f, 0.32f, 0.045f), materials);
            Material iron = CreateMaterial(new Color(0.69f, 0.72f, 0.73f), materials);
            Material rubber = CreateMaterial(new Color(0.035f, 0.045f, 0.052f), materials);

            if (item == ItemKind.InfiniteIronOreNodeBlock)
            {
                AddSphere(root,"Ore boulder",new Vector3(0f,-0.04f,0f),new Vector3(0.84f,0.72f,0.86f),steel);
                AddSphere(root,"Ore seam",new Vector3(0f,0.12f,0f),new Vector3(0.36f,0.15f,0.38f),iron);
                AddCylinder(root,"Output north",new Vector3(0f,-0.08f,0.47f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(90f,0f,0f),orange);
                AddCylinder(root,"Output south",new Vector3(0f,-0.08f,-0.47f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(90f,0f,0f),orange);
                AddCylinder(root,"Output east",new Vector3(0.47f,-0.08f,0f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(0f,0f,90f),orange);
                AddCylinder(root,"Output west",new Vector3(-0.47f,-0.08f,0f),new Vector3(0.29f,0.08f,0.29f),Quaternion.Euler(0f,0f,90f),orange);
            }
            else if (item == ItemKind.MinerBlock)
            {
                AddCube(root,"Chassis",new Vector3(0f,-0.25f,0f),new Vector3(0.76f,0.17f,0.76f),dark);
                AddCube(root,"Motor",new Vector3(0f,0.02f,0f),new Vector3(0.64f,0.55f,0.58f),steel);
                AddCylinder(root,"Blue input",new Vector3(0f,0.02f,-0.37f),new Vector3(0.44f,0.14f,0.44f),Quaternion.Euler(90f,0f,0f),blue);
                AddCube(root,"Output chute",new Vector3(0f,-0.20f,0.37f),new Vector3(0.40f,0.17f,0.25f),iron);
                AddCylinder(root,"Orange output",new Vector3(0f,-0.15f,0.49f),new Vector3(0.24f,0.08f,0.24f),Quaternion.Euler(90f,0f,0f),orange);
            }
            else if (item == ItemKind.ConveyorBeltBlock)
            {
                AddCube(root,"Frame",new Vector3(0f,-0.34f,0f),new Vector3(0.78f,0.15f,0.91f),steel);
                AddCube(root,"Belt",new Vector3(0f,-0.10f,0f),new Vector3(0.68f,0.045f,0.84f),rubber);
                AddCube(root,"Left guard",new Vector3(-0.39f,-0.11f,0f),new Vector3(0.075f,0.18f,0.94f),safety);
                AddCube(root,"Right guard",new Vector3(0.39f,-0.11f,0f),new Vector3(0.075f,0.18f,0.94f),safety);
                AddCylinder(root,"Rear input",new Vector3(0f,-0.075f,-0.445f),new Vector3(0.22f,0.055f,0.22f),Quaternion.Euler(90f,0f,0f),blue);
                AddCube(root,"Left side input",new Vector3(-0.397f,-0.075f,0f),new Vector3(0.025f,0.075f,0.17f),blue);
                AddCube(root,"Right side input",new Vector3(0.397f,-0.075f,0f),new Vector3(0.025f,0.075f,0.17f),blue);
                AddCylinder(root,"Front output",new Vector3(0f,-0.075f,0.445f),new Vector3(0.22f,0.055f,0.22f),Quaternion.Euler(90f,0f,0f),orange);
                AddCube(root,"Output arrow",new Vector3(0f,-0.075f,0.04f),new Vector3(0.12f,0.025f,0.36f),orange);
            }
            else if (item == ItemKind.StorageContainerBlock)
            {
                AddCube(root,"Storage bin",new Vector3(0f,-0.01f,0f),new Vector3(0.76f,0.70f,0.74f),steel);
                AddCube(root,"Lid",new Vector3(0f,0.36f,0f),new Vector3(0.86f,0.10f,0.83f),dark);
                AddCylinder(root,"Blue input",new Vector3(0f,-0.07f,-0.39f),new Vector3(0.38f,0.11f,0.38f),Quaternion.Euler(90f,0f,0f),blue);
                AddCylinder(root,"Orange output collar",new Vector3(0f,-0.07f,0.40f),new Vector3(0.33f,0.10f,0.33f),Quaternion.Euler(90f,0f,0f),orange);
                AddCylinder(root,"Output cap",new Vector3(0f,-0.07f,0.45f),new Vector3(0.22f,0.045f,0.22f),Quaternion.Euler(90f,0f,0f),dark);
            }
            else if (item == ItemKind.SmelterBlock)
            {
                AddCube(root,"Furnace base",new Vector3(0f,-0.31f,0f),new Vector3(0.86f,0.16f,0.90f),dark);
                AddCube(root,"Furnace body",new Vector3(0f,0.02f,0f),new Vector3(0.78f,0.62f,0.78f),steel);
                AddCube(root,"Furnace front",new Vector3(0f,0.02f,0.405f),new Vector3(0.52f,0.42f,0.055f),dark);
                AddCube(root,"Hot chamber",new Vector3(0f,0.02f,0.44f),new Vector3(0.28f,0.20f,0.018f),safety);
                AddCylinder(root,"Exhaust",new Vector3(0f,0.43f,-0.08f),new Vector3(0.20f,0.22f,0.20f),Quaternion.identity,dark);
                AddCylinder(root,"Blue input",new Vector3(0f,-0.10f,-0.46f),new Vector3(0.34f,0.10f,0.34f),Quaternion.Euler(90f,0f,0f),blue);
                AddCube(root,"Ingot chute",new Vector3(0f,-0.19f,0.39f),new Vector3(0.43f,0.16f,0.22f),iron);
                AddCylinder(root,"Orange output",new Vector3(0f,-0.12f,0.49f),new Vector3(0.30f,0.09f,0.30f),Quaternion.Euler(90f,0f,0f),orange);
            }
        }

        private void BuildWaterBucket(Transform root, List<Material> materials)
        {
            Material steel = CreateMaterial(new Color(0.34f, 0.42f, 0.47f), materials);
            Material darkSteel = CreateMaterial(new Color(0.12f, 0.17f, 0.20f), materials);
            Material water = CreateMaterial(new Color(0.08f, 0.48f, 0.78f), materials);

            AddCylinder(root, "Bucket body", new Vector3(0f, -0.10f, 0f),
                new Vector3(0.62f, 0.58f, 0.62f), Quaternion.identity, steel);
            AddCylinder(root, "Water surface", new Vector3(0f, 0.195f, 0f),
                new Vector3(0.43f, 0.025f, 0.43f), Quaternion.identity, water);

            // A dark rim and simple bail handle make the silhouette read as a bucket.
            AddCube(root, "Front rim", new Vector3(0f, 0.205f, 0.285f),
                new Vector3(0.56f, 0.055f, 0.055f), darkSteel);
            AddCube(root, "Back rim", new Vector3(0f, 0.205f, -0.285f),
                new Vector3(0.56f, 0.055f, 0.055f), darkSteel);
            AddCube(root, "Left rim", new Vector3(-0.285f, 0.205f, 0f),
                new Vector3(0.055f, 0.055f, 0.56f), darkSteel);
            AddCube(root, "Right rim", new Vector3(0.285f, 0.205f, 0f),
                new Vector3(0.055f, 0.055f, 0.56f), darkSteel);

            AddCube(root, "Handle left", new Vector3(-0.29f, 0.32f, 0f),
                new Vector3(0.045f, 0.32f, 0.045f), darkSteel);
            AddCube(root, "Handle right", new Vector3(0.29f, 0.32f, 0f),
                new Vector3(0.045f, 0.32f, 0.045f), darkSteel);
            AddCube(root, "Handle grip", new Vector3(0f, 0.48f, 0f),
                new Vector3(0.62f, 0.045f, 0.045f), darkSteel);
        }

        private void BuildPistol(Transform root, List<Material> materials)
        {
            Material slide = CreateMaterial(new Color(0.28f, 0.31f, 0.34f), materials);
            Material polymer = CreateMaterial(new Color(0.08f, 0.095f, 0.11f), materials);
            Material grip = CreateMaterial(new Color(0.045f, 0.055f, 0.065f), materials);

            AddCube(root, "Slide", new Vector3(0f, 0.10f, 0.08f),
                new Vector3(0.52f, 0.15f, 0.18f), slide);
            AddCube(root, "Frame", new Vector3(0f, 0.005f, 0.04f),
                new Vector3(0.48f, 0.12f, 0.19f), polymer);
            AddCube(root, "Grip", new Vector3(0f, -0.15f, -0.11f),
                new Vector3(0.33f, 0.34f, 0.16f), grip);
            AddCube(root, "Grip base", new Vector3(0f, -0.34f, -0.11f),
                new Vector3(0.34f, 0.055f, 0.18f), polymer);
            AddCube(root, "Barrel", new Vector3(0f, 0.10f, 0.20f),
                new Vector3(0.15f, 0.065f, 0.10f), polymer);
            AddCube(root, "Rear sight", new Vector3(0f, 0.20f, -0.12f),
                new Vector3(0.19f, 0.035f, 0.055f), polymer);
            AddCube(root, "Front sight", new Vector3(0f, 0.20f, 0.25f),
                new Vector3(0.07f, 0.035f, 0.05f), polymer);
            AddCube(root, "Trigger", new Vector3(0f, -0.095f, 0.05f),
                new Vector3(0.055f, 0.14f, 0.06f), slide);
        }

        private void BuildBullet(Transform root, List<Material> materials)
        {
            Material brass = CreateMaterial(new Color(0.73f, 0.56f, 0.25f), materials);
            Material copper = CreateMaterial(new Color(0.52f, 0.25f, 0.12f), materials);

            AddCylinder(root, "Brass casing", Vector3.zero,
                new Vector3(0.18f, 0.28f, 0.18f),
                Quaternion.Euler(90f, 0f, 0f), brass);
            AddSphere(root, "Bullet nose", new Vector3(0f, 0f, 0.18f),
                new Vector3(0.16f, 0.16f, 0.22f), copper);
        }

        private void BuildPowder(Transform root, List<Material> materials)
        {
            Material powder = CreateMaterial(new Color(0.10f, 0.105f, 0.115f), materials);
            AddSphere(root, "Powder 1", new Vector3(-0.16f, -0.08f, 0f), Vector3.one * 0.25f, powder);
            AddSphere(root, "Powder 2", new Vector3(0.12f, -0.12f, 0.04f), Vector3.one * 0.27f, powder);
            AddSphere(root, "Powder 3", new Vector3(0.02f, 0.10f, -0.08f), Vector3.one * 0.26f, powder);
            AddSphere(root, "Powder 4", new Vector3(-0.10f, 0.12f, 0.11f), Vector3.one * 0.19f, powder);
        }

        private void BuildIngot(Transform root, List<Material> materials)
        {
            Material metal = CreateMaterial(new Color(0.62f, 0.68f, 0.72f), materials);
            AddCube(root, "Ingot body", Vector3.zero,
                new Vector3(0.62f, 0.22f, 0.38f), metal);
            AddCube(root, "Ingot crown", new Vector3(0f, 0.10f, 0f),
                new Vector3(0.50f, 0.08f, 0.31f), metal);
        }

        private static void AddCube(
            Transform parent, string partName, Vector3 position, Vector3 scale, Material material)
        {
            AddPrimitive(parent, partName, PrimitiveType.Cube, position, scale,
                Quaternion.identity, material);
        }

        private static void AddCylinder(
            Transform parent, string partName, Vector3 position, Vector3 scale,
            Quaternion rotation, Material material)
        {
            AddPrimitive(parent, partName, PrimitiveType.Cylinder, position, scale, rotation, material);
        }

        private static void AddSphere(
            Transform parent, string partName, Vector3 position, Vector3 scale, Material material)
        {
            AddPrimitive(parent, partName, PrimitiveType.Sphere, position, scale,
                Quaternion.identity, material);
        }

        private static void AddPrimitive(
            Transform parent, string partName, PrimitiveType primitive, Vector3 position,
            Vector3 scale, Quaternion rotation, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(primitive);
            part.name = partName;
            part.transform.SetParent(parent, false);
            part.transform.localPosition = position;
            part.transform.localScale = scale;
            part.transform.localRotation = rotation;

            Collider collider = part.GetComponent<Collider>();
            if (collider != null)
                Destroy(collider);

            Renderer renderer = part.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private static Material CreateMaterial(Color color, List<Material> ownedMaterials)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) return null;

            var material = new Material(shader)
            {
                name = "Runtime Item Preview Material",
                color = color
            };
            ownedMaterials.Add(material);
            return material;
        }

        private static void SetLayerRecursively(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform)
                SetLayerRecursively(child.gameObject, layer);
        }

        private void OnDestroy()
        {
            foreach (KeyValuePair<ItemKind, Texture2D> pair in _icons)
            {
                if (pair.Value != null)
                    Destroy(pair.Value);
            }

            if (_renderTexture != null)
            {
                _renderTexture.Release();
                Destroy(_renderTexture);
            }

            if (_previewRoot != null)
                Destroy(_previewRoot);
        }
    }
}
