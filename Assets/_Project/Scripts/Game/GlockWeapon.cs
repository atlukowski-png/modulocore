using UnityEngine;

namespace Reclaim.Game
{
    /// <summary>Simple first-person 9mm hitscan sidearm with a generated low-poly view model.</summary>
    public sealed class GlockWeapon : MonoBehaviour
    {
        private Camera _camera;
        private PlayerInventory _inventory;
        private Transform _weaponRoot;
        private Transform _muzzle;
        private Material _darkMaterial;
        private Material _metalMaterial;
        private Material _gripMaterial;
        private Material _tracerMaterial;
        private Material _flashMaterial;
        private Material _impactMaterial;
        private float _nextShotTime;
        private float _recoil;

        public void Initialize(Camera viewCamera, PlayerInventory inventory)
        {
            _camera = viewCamera;
            _inventory = inventory;
            BuildViewModel();
            SetEquipped(false);
        }

        public void SetEquipped(bool equipped)
        {
            if (_weaponRoot != null)
                _weaponRoot.gameObject.SetActive(equipped);
        }

        public void Fire()
        {
            if (_camera == null || _inventory == null || Time.time < _nextShotTime)
                return;

            if (!_inventory.TryConsume(ItemKind.Ammo9mm, 1))
                return;

            _nextShotTime = Time.time + 0.17f;
            _recoil = Mathf.Min(7f, _recoil + 4.5f);

            Vector3 origin = _camera.transform.position + _camera.transform.forward * 0.35f;
            Vector3 end = origin + _camera.transform.forward * 100f;
            if (Physics.Raycast(
                _camera.transform.position,
                _camera.transform.forward,
                out RaycastHit hit,
                100f,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore))
            {
                end = hit.point;
                MonoBehaviour[] components = hit.collider.GetComponentsInParent<MonoBehaviour>();
                for (int i = 0; i < components.Length; i++)
                {
                    if (components[i] is IReclaimDamageable damageable)
                    {
                        damageable.ApplyDamage(22f, hit.point, _camera.transform.forward);
                        break;
                    }
                }

                SpawnImpact(hit.point, hit.normal);
            }

            SpawnTracer(origin, end);
            SpawnMuzzleFlash();
        }

        private void Update()
        {
            if (_weaponRoot == null)
                return;

            _recoil = Mathf.MoveTowards(_recoil, 0f, 26f * Time.deltaTime);
            Quaternion target = Quaternion.Euler(-_recoil, 0f, 0f);
            _weaponRoot.localRotation = Quaternion.Slerp(
                _weaponRoot.localRotation, target, 18f * Time.deltaTime);
        }

        private void BuildViewModel()
        {
            if (_camera == null)
                return;

            _darkMaterial = CreateMaterial("Pistol Polymer", new Color(0.10f, 0.12f, 0.14f));
            _metalMaterial = CreateMaterial("Pistol Slide", new Color(0.27f, 0.30f, 0.33f));
            _gripMaterial = CreateMaterial("Pistol Grip", new Color(0.055f, 0.065f, 0.075f));
            _tracerMaterial = CreateMaterial("9mm Tracer", Color.white);
            _flashMaterial = CreateMaterial("Muzzle Flash", new Color(1f, 0.67f, 0.19f));
            _impactMaterial = CreateMaterial("Bullet Impact", new Color(1f, 0.58f, 0.16f));

            GameObject root = new GameObject("9mm Pistol View Model");
            _weaponRoot = root.transform;
            _weaponRoot.SetParent(_camera.transform, false);
            _weaponRoot.localPosition = new Vector3(0.30f, -0.25f, 0.53f);
            _weaponRoot.localRotation = Quaternion.identity;

            AddPart("Slide", new Vector3(0f, 0.045f, 0.06f),
                new Vector3(0.105f, 0.085f, 0.34f), _metalMaterial);
            AddPart("Frame", new Vector3(0f, -0.015f, 0.035f),
                new Vector3(0.11f, 0.075f, 0.29f), _darkMaterial);
            AddPart("Grip", new Vector3(0f, -0.125f, -0.045f),
                new Vector3(0.095f, 0.22f, 0.12f), _gripMaterial);
            AddPart("Grip heel", new Vector3(0f, -0.235f, -0.045f),
                new Vector3(0.10f, 0.025f, 0.13f), _darkMaterial);
            AddPart("Barrel", new Vector3(0f, 0.045f, 0.235f),
                new Vector3(0.045f, 0.045f, 0.12f), _darkMaterial);
            AddPart("Front sight", new Vector3(0f, 0.095f, 0.19f),
                new Vector3(0.025f, 0.018f, 0.025f), _darkMaterial);
            AddPart("Rear sight", new Vector3(0f, 0.095f, -0.075f),
                new Vector3(0.075f, 0.02f, 0.025f), _darkMaterial);
            AddPart("Trigger", new Vector3(0f, -0.09f, 0.035f),
                new Vector3(0.018f, 0.07f, 0.025f), _metalMaterial);
            AddPart("Trigger guard top", new Vector3(0f, -0.07f, 0.07f),
                new Vector3(0.06f, 0.018f, 0.12f), _darkMaterial);
            AddPart("Trigger guard front", new Vector3(0f, -0.105f, 0.125f),
                new Vector3(0.06f, 0.065f, 0.018f), _darkMaterial);

            GameObject muzzle = new GameObject("Muzzle");
            _muzzle = muzzle.transform;
            _muzzle.SetParent(_weaponRoot, false);
            _muzzle.localPosition = new Vector3(0f, 0.045f, 0.30f);
        }

        private void AddPart(string partName, Vector3 localPosition, Vector3 localScale, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = partName;
            part.transform.SetParent(_weaponRoot, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;
            part.GetComponent<Renderer>().sharedMaterial = material;

            Collider collider = part.GetComponent<Collider>();
            if (collider != null)
                Destroy(collider);
        }

        private void SpawnTracer(Vector3 start, Vector3 end)
        {
            GameObject tracerObject = new GameObject("9mm Tracer");
            LineRenderer line = tracerObject.AddComponent<LineRenderer>();
            line.positionCount = 2;
            line.SetPosition(0, start);
            line.SetPosition(1, end);
            line.startWidth = 0.012f;
            line.endWidth = 0.003f;
            line.useWorldSpace = true;
            line.sharedMaterial = _tracerMaterial;
            line.startColor = new Color(1f, 0.82f, 0.46f, 0.9f);
            line.endColor = new Color(1f, 0.48f, 0.16f, 0.15f);
            Destroy(tracerObject, 0.055f);
        }

        private void SpawnMuzzleFlash()
        {
            if (_muzzle == null)
                return;

            GameObject flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flash.name = "Pistol Muzzle Flash";
            flash.transform.position = _muzzle.position + _camera.transform.forward * 0.08f;
            flash.transform.localScale = Vector3.one * 0.075f;
            Collider collider = flash.GetComponent<Collider>();
            if (collider != null) Destroy(collider);

            Renderer renderer = flash.GetComponent<Renderer>();
            renderer.sharedMaterial = _flashMaterial;
            Destroy(flash, 0.045f);
        }

        private void SpawnImpact(Vector3 point, Vector3 normal)
        {
            GameObject impact = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            impact.name = "Bullet Impact";
            impact.transform.position = point + normal * 0.015f;
            impact.transform.localScale = Vector3.one * 0.055f;
            Collider collider = impact.GetComponent<Collider>();
            if (collider != null) Destroy(collider);

            Renderer renderer = impact.GetComponent<Renderer>();
            renderer.sharedMaterial = _impactMaterial;
            Destroy(impact, 0.12f);
        }

        private static Material CreateMaterial(string materialName, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");
            if (shader == null) return null;

            var material = new Material(shader)
            {
                name = materialName,
                color = color
            };
            return material;
        }

        private void OnDestroy()
        {
            if (_darkMaterial != null) Destroy(_darkMaterial);
            if (_metalMaterial != null) Destroy(_metalMaterial);
            if (_gripMaterial != null) Destroy(_gripMaterial);
            if (_tracerMaterial != null) Destroy(_tracerMaterial);
            if (_flashMaterial != null) Destroy(_flashMaterial);
            if (_impactMaterial != null) Destroy(_impactMaterial);
        }
    }

    public interface IReclaimDamageable
    {
        void ApplyDamage(float damage, Vector3 hitPoint, Vector3 impulseDirection);
    }
}
