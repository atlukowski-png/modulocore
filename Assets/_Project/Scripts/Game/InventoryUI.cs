using UnityEngine;
using UnityEngine.InputSystem;

namespace Reclaim.Game
{
    /// <summary>Keyboard and immediate-mode Minecraft-style inventory presentation.</summary>
    public sealed class InventoryUI : MonoBehaviour
    {
        private const float HotbarSlotSize = 52f;
        private const float HotbarGap = 5f;

        private PlayerInventory _inventory;
        private ItemIconAtlas _iconAtlas;
        private bool _wasCursorLocked;
        private GUIStyle _titleStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _smallStyle;
        private GUIStyle _countStyle;
        private GUIStyle _tooltipStyle;
        private ItemStack _hoveredStack;
        private Vector2 _hoveredMousePosition;
        private bool _hasHoveredItem;
        private bool _factoryBuildModeActive;

        public bool IsOpen { get; private set; }

        public void Initialize(PlayerInventory inventory, ItemIconAtlas iconAtlas)
        {
            _inventory = inventory;
            _iconAtlas = iconAtlas;
        }

        public void SetFactoryBuildModeActive(bool active)
        {
            _factoryBuildModeActive = active;
        }

        private void Update()
        {
            if (_inventory == null)
                return;

            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null)
                return;

            if (keyboard.eKey.wasPressedThisFrame)
                SetOpen(!IsOpen);

            if (IsOpen)
            {
                if (keyboard.escapeKey.wasPressedThisFrame)
                    SetOpen(false);

                if (keyboard.qKey.wasPressedThisFrame)
                    DropCursorStack(keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);

                return;
            }

            if (keyboard.digit1Key.wasPressedThisFrame) _inventory.SelectHotbar(0);
            else if (keyboard.digit2Key.wasPressedThisFrame) _inventory.SelectHotbar(1);
            else if (keyboard.digit3Key.wasPressedThisFrame) _inventory.SelectHotbar(2);
            else if (keyboard.digit4Key.wasPressedThisFrame) _inventory.SelectHotbar(3);
            else if (keyboard.digit5Key.wasPressedThisFrame) _inventory.SelectHotbar(4);
            else if (keyboard.digit6Key.wasPressedThisFrame) _inventory.SelectHotbar(5);
            else if (keyboard.digit7Key.wasPressedThisFrame) _inventory.SelectHotbar(6);
            else if (keyboard.digit8Key.wasPressedThisFrame) _inventory.SelectHotbar(7);
            else if (keyboard.digit9Key.wasPressedThisFrame) _inventory.SelectHotbar(8);

            if (mouse != null && !_factoryBuildModeActive)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (scroll > 0.01f) _inventory.CycleHotbar(-1);
                else if (scroll < -0.01f) _inventory.CycleHotbar(1);
            }

            if (keyboard.qKey.wasPressedThisFrame)
                DropSelected(keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);
        }

        private void SetOpen(bool open)
        {
            if (IsOpen == open)
                return;

            IsOpen = open;
            if (open)
            {
                _wasCursorLocked = Cursor.lockState == CursorLockMode.Locked;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            else
            {
                int remaining = _inventory.ReturnCursorToInventory();
                if (remaining > 0)
                {
                    ItemStack stack = _inventory.CursorStack;
                    DroppedItemPickup.Spawn(
                        stack.Item, stack.Count, transform.position + transform.forward * 0.8f,
                        transform.forward);
                    _inventory.SetCursorStack(ItemStack.Empty);
                }

                if (_wasCursorLocked)
                {
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                }
                else
                {
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = true;
                }
            }
        }

        private void DropSelected(bool wholeStack)
        {
            ItemStack stack = _inventory.TakeFromSelected(wholeStack ? 64 : 1);
            if (!stack.IsEmpty)
                DroppedItemPickup.Spawn(
                    stack.Item, stack.Count, transform.position + transform.forward * 0.8f,
                    transform.forward);
        }

        private void DropCursorStack(bool wholeStack)
        {
            ItemStack cursor = _inventory.CursorStack;
            if (cursor.IsEmpty)
                return;

            int count = wholeStack ? cursor.Count : 1;
            DroppedItemPickup.Spawn(
                cursor.Item, count, transform.position + transform.forward * 0.8f,
                transform.forward);
            cursor.Count -= count;
            if (cursor.Count <= 0)
                cursor = ItemStack.Empty;
            _inventory.SetCursorStack(cursor);
        }

        private void OnGUI()
        {
            if (_inventory == null)
                return;

            EnsureStyles();
            _hasHoveredItem = false;
            DrawHotbar();
            DrawWeaponHud();

            if (IsOpen)
                DrawInventoryPanel();

            if (_hasHoveredItem)
                DrawItemTooltip();
        }

        private void DrawHotbar()
        {
            float slot = HotbarSlotSize;
            float gap = HotbarGap;
            float width = slot * PlayerInventory.HotbarSlotCount + gap * (PlayerInventory.HotbarSlotCount - 1);
            float x = (Screen.width - width) * 0.5f;
            float y = Screen.height - slot - 20f;

            for (int i = 0; i < PlayerInventory.HotbarSlotCount; i++)
            {
                Rect rect = new Rect(x + i * (slot + gap), y, slot, slot);
                ItemStack stack = _inventory.GetInventorySlot(PlayerInventory.HotbarStartIndex + i);
                DrawSlotVisual(rect, stack, i == _inventory.SelectedHotbarIndex);
                TrackHoveredItem(rect, stack);
                GUI.Label(new Rect(rect.x + 3f, rect.y - 16f, 18f, 14f),
                    (i + 1).ToString(), _smallStyle);
            }
        }

        private void DrawWeaponHud()
        {
            if (_inventory.SelectedItem != ItemKind.Glock9mm)
                return;

            int ammo = _inventory.CountItem(ItemKind.Ammo9mm);
            Rect rect = new Rect(Screen.width - 220f, Screen.height - 92f, 200f, 30f);
            GUI.color = new Color(0.05f, 0.06f, 0.08f, 0.82f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(rect.x + 10f, rect.y + 5f, rect.width - 20f, 22f),
                "9mm reserve: " + ammo, _labelStyle);
        }

        private void DrawInventoryPanel()
        {
            const float panelWidth = 760f;
            const float panelHeight = 405f;
            float width = Mathf.Min(panelWidth, Screen.width - 24f);
            float x = (Screen.width - width) * 0.5f;
            float y = (Screen.height - panelHeight) * 0.5f;
            Rect panel = new Rect(x, y, width, panelHeight);

            GUI.color = new Color(0.055f, 0.065f, 0.075f, 0.97f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 24f, y + 18f, 400f, 30f), "INVENTORY", _titleStyle);
            GUI.Label(new Rect(x + 24f, y + 48f, 450f, 20f),
                "Storage", _labelStyle);

            const float slotSize = 43f;
            const float gap = 6f;
            float gridX = x + 24f;
            float gridY = y + 76f;

            for (int index = 0; index < PlayerInventory.StorageSlotCount; index++)
            {
                int row = index / 9;
                int column = index % 9;
                Rect rect = new Rect(
                    gridX + column * (slotSize + gap),
                    gridY + row * (slotSize + gap),
                    slotSize, slotSize);
                DrawInteractiveSlot(rect, _inventory.GetInventorySlot(index),
                    delegate(bool right, bool shift)
                    {
                        if (shift) _inventory.QuickMoveInventorySlot(index);
                        else _inventory.ClickInventorySlot(index, right);
                    });
            }

            float hotbarY = gridY + 3f * (slotSize + gap) + 12f;
            GUI.Label(new Rect(gridX, hotbarY - 20f, 250f, 18f), "Hotbar", _labelStyle);
            for (int index = 0; index < PlayerInventory.HotbarSlotCount; index++)
            {
                int slotIndex = PlayerInventory.HotbarStartIndex + index;
                Rect rect = new Rect(
                    gridX + index * (slotSize + gap), hotbarY, slotSize, slotSize);
                DrawInteractiveSlot(rect, _inventory.GetInventorySlot(slotIndex),
                    delegate(bool right, bool shift)
                    {
                        if (shift) _inventory.QuickMoveInventorySlot(slotIndex);
                        else _inventory.ClickInventorySlot(slotIndex, right);
                    }, index == _inventory.SelectedHotbarIndex);
            }

            float craftX = x + 535f;
            float craftY = y + 104f;
            GUI.Label(new Rect(craftX, craftY - 27f, 180f, 20f), "Crafting 2 x 2", _labelStyle);

            const float craftSlot = 43f;
            const float craftGap = 7f;
            for (int index = 0; index < 4; index++)
            {
                int row = index / 2;
                int column = index % 2;
                Rect rect = new Rect(
                    craftX + column * (craftSlot + craftGap),
                    craftY + row * (craftSlot + craftGap),
                    craftSlot, craftSlot);
                DrawInteractiveSlot(rect, _inventory.GetCraftingSlot(index),
                    delegate(bool right, bool shift)
                    {
                        if (shift) _inventory.MoveCraftingSlotToInventory(index);
                        else _inventory.ClickCraftingSlot(index, right);
                    });
            }

            GUI.Label(new Rect(craftX + 110f, craftY + 35f, 35f, 20f), "=>", _labelStyle);
            Rect outputRect = new Rect(craftX + 150f, craftY + 21f, 48f, 48f);
            _inventory.TryGetCraftingResult(out ItemStack output);
            DrawInteractiveSlot(outputRect, output, delegate(bool right, bool shift)
            {
                _inventory.TryCraft(shift);
            });

            GUI.Label(new Rect(craftX, craftY + 125f, 210f, 55f),
                "Left click: pick up / place\nRight click: split / place one\nShift + click: quick move or craft", _smallStyle);
            GUI.Label(new Rect(x + 24f, y + panelHeight - 32f, 500f, 20f),
                "E or Esc: close     Q: drop item     Number keys / wheel: select hotbar", _smallStyle);

            ItemStack cursor = _inventory.CursorStack;
            if (!cursor.IsEmpty)
            {
                Vector2 mousePosition = Event.current.mousePosition;
                DrawSlotVisual(new Rect(mousePosition.x + 12f, mousePosition.y + 12f, 48f, 48f),
                    cursor, true);
            }
        }

        private void DrawInteractiveSlot(Rect rect, ItemStack stack, System.Action<bool, bool> click,
            bool selected = false)
        {
            DrawSlotVisual(rect, stack, selected);
            TrackHoveredItem(rect, stack);

            Event current = Event.current;
            if (current.type != EventType.MouseDown || !rect.Contains(current.mousePosition))
                return;

            if (current.button == 0)
            {
                click(false, current.shift);
                current.Use();
            }
            else if (current.button == 1)
            {
                click(true, current.shift);
                current.Use();
            }
        }

        private void TrackHoveredItem(Rect rect, ItemStack stack)
        {
            if (stack.IsEmpty)
                return;

            Vector2 mousePosition = Event.current.mousePosition;
            if (!rect.Contains(mousePosition))
                return;

            _hoveredStack = stack;
            _hoveredMousePosition = mousePosition;
            _hasHoveredItem = true;
        }

        private void DrawItemTooltip()
        {
            string itemName = ItemCatalog.GetDisplayName(_hoveredStack.Item);
            string tooltip = _hoveredStack.Count > 1
                ? itemName + "  x" + _hoveredStack.Count
                : itemName;
            Vector2 size = _tooltipStyle.CalcSize(new GUIContent(tooltip));
            size.x = Mathf.Max(120f, size.x + 20f);
            size.y = 30f;

            float x = _hoveredMousePosition.x + 16f;
            float y = _hoveredMousePosition.y + 18f;
            if (x + size.x > Screen.width - 8f)
                x = _hoveredMousePosition.x - size.x - 14f;
            if (y + size.y > Screen.height - 8f)
                y = _hoveredMousePosition.y - size.y - 12f;

            GUI.color = new Color(0.025f, 0.035f, 0.045f, 0.97f);
            GUI.DrawTexture(new Rect(x, y, size.x, size.y), Texture2D.whiteTexture);
            GUI.color = new Color(0.92f, 0.94f, 0.96f);
            GUI.Label(new Rect(x + 10f, y + 3f, size.x - 20f, size.y - 6f),
                tooltip, _tooltipStyle);
            GUI.color = Color.white;
        }

        private void DrawSlotVisual(Rect rect, ItemStack stack, bool selected)
        {
            GUI.color = selected
                ? new Color(0.78f, 0.63f, 0.28f, 1f)
                : new Color(0.20f, 0.23f, 0.27f, 1f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);

            Rect inner = new Rect(rect.x + 3f, rect.y + 3f, rect.width - 6f, rect.height - 6f);
            GUI.color = new Color(0.07f, 0.08f, 0.10f, 1f);
            GUI.DrawTexture(inner, Texture2D.whiteTexture);

            if (!stack.IsEmpty)
            {
                Rect icon = new Rect(inner.x + 4f, inner.y + 3f, inner.width - 8f, inner.height - 6f);
                Texture2D itemTexture = _iconAtlas != null
                    ? _iconAtlas.GetIcon(stack.Item)
                    : null;

                if (itemTexture != null)
                {
                    // Icons are transparent renders of the actual miniature item model,
                    // viewed orthographically from an isometric camera angle.
                    GUI.color = Color.white;
                    GUI.DrawTexture(icon, itemTexture, ScaleMode.ScaleToFit, true);
                }
                else
                {
                    // Small loading placeholder only; the abbreviation overlay is gone.
                    GUI.color = ItemCatalog.GetColor(stack.Item);
                    GUI.DrawTexture(new Rect(
                        icon.center.x - icon.width * 0.22f,
                        icon.center.y - icon.height * 0.22f,
                        icon.width * 0.44f,
                        icon.height * 0.44f), Texture2D.whiteTexture);
                }

                GUI.color = Color.white;
                if (stack.Count > 1)
                    GUI.Label(new Rect(rect.x + 2f, rect.yMax - 20f, rect.width - 5f, 17f),
                        stack.Count.ToString(), _countStyle);
            }

            GUI.color = Color.white;
        }

        private void EnsureStyles()
        {
            if (_titleStyle != null)
                return;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 20,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.90f, 0.92f, 0.94f) }
            };
            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = Color.white }
            };
            _smallStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                wordWrap = true,
                normal = { textColor = new Color(0.74f, 0.78f, 0.82f) }
            };
            _countStyle = new GUIStyle(_labelStyle)
            {
                fontSize = 11,
                alignment = TextAnchor.LowerRight
            };
            _tooltipStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.92f, 0.94f, 0.96f) }
            };
        }

        private void OnDisable()
        {
            if (IsOpen)
                SetOpen(false);
        }
    }
}
