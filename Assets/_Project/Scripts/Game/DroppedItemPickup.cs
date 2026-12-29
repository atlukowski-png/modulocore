using UnityEngine;

namespace Reclaim.Game
{
    /// <summary>Small world pickup used when the player drops an item or an inventory overflows.</summary>
    public sealed class DroppedItemPickup : MonoBehaviour
    {
        private ItemKind _item;
        private int _count;
        private Vector3 _basePosition;
        private float _phase;

        public static void Spawn(ItemKind item, int count, Vector3 position, Vector3 direction)
        {
            if (item == ItemKind.None || count <= 0)
                return;

            GameObject pickup = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pickup.name = "Dropped_" + ItemCatalog.GetDisplayName(item);
            pickup.transform.position = position + direction.normalized * 0.45f + Vector3.up * 0.15f;
            pickup.transform.localScale = Vector3.one * 0.28f;

            Collider collider = pickup.GetComponent<Collider>();
            collider.isTrigger = true;

            Rigidbody body = pickup.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;

            Renderer renderer = pickup.GetComponent<Renderer>();
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader != null)
            {
                var material = new Material(shader)
                {
                    name = "Dropped Item Material",
                    color = ItemCatalog.GetColor(item)
                };
                renderer.sharedMaterial = material;
            }

            DroppedItemPickup component = pickup.AddComponent<DroppedItemPickup>();
            component.Initialize(item, count);
            Destroy(pickup, 180f);
        }

        private void Initialize(ItemKind item, int count)
        {
            _item = item;
            _count = count;
            _basePosition = transform.position;
            _phase = Random.Range(0f, 6.28f);
        }

        private void Update()
        {
            transform.position = _basePosition + Vector3.up * (0.08f + Mathf.Sin(Time.time * 2.2f + _phase) * 0.06f);
            transform.Rotate(Vector3.up, 70f * Time.deltaTime, Space.World);
        }

        private void OnTriggerEnter(Collider other)
        {
            PlayerInventory inventory = other.GetComponentInParent<PlayerInventory>();
            if (inventory == null || _count <= 0)
                return;

            int remaining = inventory.AddItem(_item, _count);
            if (remaining <= 0)
            {
                Destroy(gameObject);
                return;
            }

            _count = remaining;
        }
    }
}
