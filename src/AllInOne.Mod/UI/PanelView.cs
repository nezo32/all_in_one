extern alias unity;

using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.EventSystems;
using unity::UnityEngine.Events;
using unity::UnityEngine.UI;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.UI;

/// <summary>Owns one generation of controls on the game's world-space computer canvas.</summary>
internal sealed partial class PanelView : IDisposable
{
    public static readonly Color Ink = new(.08f, .17f, .25f);
    public static readonly Color Muted = new(.23f, .31f, .4f);
    public static readonly Color Primary = new(.03f, .40f, .45f);
    public static readonly Color Danger = new(.69f, .15f, .15f);
    public static readonly Color Paper = new(.91f, .94f, .96f);
    public static readonly Color Navy = new(.11f, .22f, .34f);

    private readonly TMP_FontAsset? font;
    private readonly Func<bool> tryActivate;
    private readonly List<(Selectable Control, Outline Border, Action? Click)> controls = new();
    private readonly List<UnityAction> listeners = new();
    private readonly RectTransform root;
    private RectTransform parent;
    private RectTransform? content;
    private ScrollRect? scroll;
    private TMP_Text? shopNotice, reviewNotice;
    private PanelNotices? notices;
    private float? draft;
    private float viewportHeight, listExtent;
    private int selected = -1;
    private bool disposed;

    public float Width { get; }
    public float Height { get; }
    public TMP_InputField? Field { get; private set; }
    public bool Alive => root && root.gameObject.activeInHierarchy;
    public bool HiringEmbedded { get; }

    public PanelView(RectTransform host, TMP_FontAsset? font, bool open, Func<bool> tryActivate)
    {
        this.font = font;
        this.tryActivate = tryActivate;
        var rect = host.rect;
        // Fit the computer's actual viewport, independent of the desktop resolution.
        float scale = Math.Min(rect.width / 1000, rect.height / 600);
        Width = Math.Min(1140, rect.width / scale);
        Height = Math.Min(810, rect.height / scale);
        root = Node(host, "AllInOne", 0, 0, Width, Height);
        parent = root;
        root.anchorMin = root.anchorMax = root.pivot = new Vector2(.5f, .5f);
        root.anchoredPosition = Vector2.zero;
        root.localScale = new Vector3(scale, scale, 1);
        root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        if (open) Box(0, 0, Width, Height, Paper);
    }

    public PanelView(HiringTabs tabs, Func<bool> tryActivate)
    {
        HiringEmbedded = true;
        font = tabs.Font;
        this.tryActivate = tryActivate;
        scroll = tabs.Scroll;
        var owner = tabs.Cards!;
        Width = HiringLayout.CardWidth;
        Height = HiringLayout.CardHeight;
        root = Node(owner, "AllInOne employee", 0, 0, Width, Height);
        parent = root;
        ResizeEmployeeCard();
    }

    public void ResizeEmployeeCard()
    {
        float width = scroll!.content.rect.width;
        float scale = HiringLayout.CardScale(width);
        root.anchoredPosition = new Vector2((width - Width * scale) / 2, -10 * scale);
        root.localScale = new Vector3(scale, scale, 1);
    }

    internal static RectTransform Node(RectTransform owner, string name, float x, float y, float w, float h)
    {
        var go = new GameObject(name, Il2CppType.Of<RectTransform>());
        try
        {
            go.layer = owner.gameObject.layer;
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(owner, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0, 1);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, -y);
            return rt;
        }
        catch
        {
            Object.Destroy(go);
            throw;
        }
    }

    public Image Box(float x, float y, float w, float h, Color color)
    {
        var image = Node(parent, "Surface", x, y, w, h).gameObject.AddComponent<Image>();
        image.color = color;
        return image;
    }

    public TMP_Text Label(string text, float x, float y, float w, float h, float size = 22,
        bool bold = false, Color? color = null, TextAlignmentOptions align = TextAlignmentOptions.Left)
    {
        var label = Node(parent, "Label", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        if (font) label.font = font;
        label.alignment = align;
        label.raycastTarget = false;
        label.richText = false;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.enableAutoSizing = true;
        label.fontSizeMin = 15;
        label.fontSizeMax = label.fontSize = size;
        label.color = color ?? Ink;
        label.text = text;
        return label;
    }

    // Resize only the viewport. Rebuilding the controls would discard caret, focus and scroll.
    public void ShowNotices(PanelNotices value)
    {
        if (notices == value) return;
        bool resize = notices?.Height != value.Height;
        notices = value;
        shopNotice ??= Label("", 28, 98, Width - 56, 48, 20, false, Danger);
        reviewNotice ??= Label("", 28, 98, Width - 56, 48, 20, false, Danger);
        shopNotice.text = value.Shop ?? "";
        shopNotice.color = value.Notice == null ? Ink : Danger;
        reviewNotice.text = value.Review ?? "";
        reviewNotice.rectTransform.anchoredPosition = new Vector2(28, -98 - value.ShopHeight);
        if (!resize || scroll == null) return;
        float previousHeight = viewportHeight;
        viewportHeight = Height - 168 - value.Height;
        var viewport = scroll.viewport;
        viewport.anchoredPosition = new Vector2(0, -98 - value.Height);
        viewport.sizeDelta = new Vector2(Width, viewportHeight);
        content!.sizeDelta = new Vector2(Width, Math.Max(viewportHeight, listExtent));
        if (viewportHeight < previousHeight) RevealSelection(previousHeight);
    }

    public void BeginList(float extent)
    {
        float y = 98 + (notices?.Height ?? 0), h = Height - 70 - y;
        var viewport = Box(0, y, Width, h, Paper);
        viewport.gameObject.AddComponent<RectMask2D>();
        scroll = viewport.gameObject.AddComponent<ScrollRect>();
        viewportHeight = h;
        listExtent = extent;
        content = Node(viewport.rectTransform, "Rows", 0, 0, Width, Math.Max(h, extent));
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.viewport = viewport.rectTransform;
        scroll.content = content;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 32;
        parent = content;
    }

    public void EndList() => parent = root;
    public void RevealDraft(float y) => draft = y;

    private void Track(Selectable control, Action? click, bool darkBackground = false)
    {
        var outline = control.gameObject.AddComponent<Outline>();
        outline.effectColor = darkBackground ? Color.white : Ink;
        outline.effectDistance = new Vector2(4, -4);
        outline.enabled = false;
        control.navigation = new Navigation { mode = Navigation.Mode.None };
        controls.Add((control, outline, click));
    }

    public (Button Button, TMP_Text Label) ActionButton(string text, float x, float y, float w, float h,
        Action click, bool enabled = true, Color? tint = null, bool darkBackground = false)
    {
        var background = Box(x, y, w, h, tint ?? Primary);
        var button = background.gameObject.AddComponent<Button>();
        button.targetGraphic = background;
        button.interactable = enabled;
        var previous = parent;
        parent = background.rectTransform;
        var label = Label(text, 8, 2, w - 16, h - 4, 21, true, Color.white, TextAlignmentOptions.Center);
        parent = previous;
        int index = controls.Count;
        Track(button, click, darkBackground);
        UnityAction handler = new Action(() => Invoke(index));
        listeners.Add(handler);
        button.onClick.AddListener(handler);
        return (button, label);
    }

    public void Input(string text, float x, float y, float w, float h)
    {
        var bg = Box(x, y, w, h, Paper);
        var previous = parent;
        bg.gameObject.SetActive(false);
        parent = Node(bg.rectTransform, "Viewport", 10, 2, w - 20, h - 4);
        parent.gameObject.AddComponent<RectMask2D>();
        var label = Label("", 0, 0, w - 20, h - 4, 24);
        label.enableAutoSizing = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        Field = bg.gameObject.AddComponent<TMP_InputField>();
        Field.targetGraphic = bg;
        Field.textViewport = parent;
        Field.textComponent = label;
        Field.richText = false;
        Field.onFocusSelectAll = true;
        Field.text = text;
        Track(Field, null);
        parent = previous;
        bg.gameObject.SetActive(true);
    }

    private void Invoke(int index)
    {
        if (disposed || !Alive || !controls[index].Control.IsInteractable() ||
            controls[index].Click is not { } click || !tryActivate()) return;
        // Unity's Submit and the keyboard poll can run in either order. Consume this
        // frame before revealing a scrolled-away action, so neither can confirm it.
        if (HiringEmbedded && !Visible(controls[index].Control))
        {
            if (Selection.Index == index)
            {
                UpdateFocus();
                RevealSelection();
            }
            return;
        }
        // Navigation.None does not select buttons on pointer down.
        if (HiringEmbedded) Focus(controls[index].Control);
        click();
    }

    private bool Visible(Selectable control) => Visible(control, out _);

    // Measure the control and every active clip in viewport units. The card
    // list is a direct child, so the same distances drive keyboard scrolling.
    private bool Visible(Selectable control, out float shift)
    {
        shift = 0;
        if (!scroll || !scroll!.content || !root.IsChildOf(scroll.content)) return false;
        var viewport = scroll.viewport ? scroll.viewport : scroll.GetComponent<RectTransform>();
        var rt = control.GetComponent<RectTransform>();
        var rect = rt.rect;
        var topLeft = viewport.InverseTransformPoint(rt.TransformPoint(new Vector3(rect.xMin, rect.yMax, 0)));
        var bottomRight = viewport.InverseTransformPoint(rt.TransformPoint(new Vector3(rect.xMax, rect.yMin, 0)));
        var window = viewport.rect;
        float left = window.xMin, right = window.xMax, top = window.yMax, bottom = window.yMin;
        void Intersect(RectTransform mask, Vector4 padding = default)
        {
            var bounds = mask.rect;
            var a = viewport.InverseTransformPoint(mask.TransformPoint(
                new Vector3(bounds.xMin + padding.x, bounds.yMax - padding.w, 0)));
            var b = viewport.InverseTransformPoint(mask.TransformPoint(
                new Vector3(bounds.xMax - padding.z, bounds.yMin + padding.y, 0)));
            left = Math.Max(left, a.x);
            right = Math.Min(right, b.x);
            top = Math.Min(top, a.y);
            bottom = Math.Max(bottom, b.y);
        }
        foreach (var mask in rt.GetComponentsInParent<RectMask2D>())
            if (mask.isActiveAndEnabled) Intersect(mask.GetComponent<RectTransform>(), mask.padding);
        foreach (var mask in rt.GetComponentsInParent<Mask>())
            if (mask.isActiveAndEnabled) Intersect(mask.GetComponent<RectTransform>());
        float min = bottom - bottomRight.y, max = top - topLeft.y;
        if (max >= min)
        {
            float margin = Math.Min(12, (max - min) / 2);
            shift = Math.Clamp(0, Math.Min(min + margin, max - margin), max - margin);
        }
        return topLeft.x >= left - .01f && bottomRight.x <= right + .01f && min <= .01f && max >= -.01f;
    }

    public void RestoreFocus(int? index, bool keepScroll = false)
    {
        if (index is not int i || i < 0 || i >= controls.Count) return;
        if (!controls[i].Control.IsInteractable())
        {
            if (new PanelFocus(i).Next(controls.Count, false, n => controls[n].Control.IsInteractable()) is not int next)
                return;
            i = next;
        }
        if (keepScroll && HiringEmbedded)
        {
            // Initial selection and passive redraws must not scroll the card or
            // leave an invisible action selected. Tab can always enter the list.
            if (!Visible(controls[i].Control))
            {
                if (EventSystem.current) EventSystem.current.SetSelectedGameObject(null);
                return;
            }
            var list = scroll!.content;
            var offset = list.anchoredPosition;
            Focus(controls[i].Control);
            list.anchoredPosition = offset;
            return;
        }
        Focus(controls[i].Control);
    }

    public void Focus(Selectable? target)
    {
        if (!target || !target!.IsInteractable() || !EventSystem.current) return;
        EventSystem.current.SetSelectedGameObject(target.gameObject);
        if (target == Field) Field!.ActivateInputField();
        UpdateFocus();
    }

    public PanelFocus Selection
    {
        get
        {
            var system = EventSystem.current;
            if (!system) return new(null, Foreign: true);
            var focused = system.currentSelectedGameObject;
            if (!focused) return default;
            for (int i = 0; i < controls.Count; ++i)
            {
                var control = controls[i].Control;
                if (control && control.gameObject == focused)
                    return control.IsInteractable() ? new(i) : default;
            }
            if (HiringEmbedded && scroll && focused.transform.IsChildOf(scroll!.transform)) return default;
            return new(null, Foreign: true);
        }
    }

    public PanelFocus UpdateFocus()
    {
        var focus = Selection;
        int index = focus.Index ?? -1;
        if (selected == index) return focus;
        if (selected >= 0) controls[selected].Border.enabled = false;
        selected = index;
        if (index >= 0)
        {
            controls[index].Border.enabled = true;
            RevealSelection();
        }
        return focus;
    }

    private void RevealSelection(float? previousHeight = null)
    {
        if (selected < 0) return;
        var item = controls[selected];
        if (HiringEmbedded)
        {
            var list = scroll!.content;
            if (!list || !root.IsChildOf(list)) return;
            var offset = list.anchoredPosition;
            Visible(item.Control, out float shift);
            var viewport = scroll.viewport ? scroll.viewport : scroll.GetComponent<RectTransform>();
            offset.y = Math.Clamp(offset.y + shift, 0, Math.Max(0, list.rect.height - viewport.rect.height));
            scroll.StopMovement();
            list.anchoredPosition = offset;
            return;
        }
        if (!content || item.Control.transform.parent != content) return;
        var row = item.Control.GetComponent<RectTransform>();
        var pos = content!.anchoredPosition;
        // Keep the user's manual scroll if they already moved away from the selection.
        float top = -row.anchoredPosition.y;
        if (previousHeight is float h && (top + row.rect.height <= pos.y || top >= pos.y + h)) return;
        pos.y = PanelLayout.Scroll(pos.y, viewportHeight, content.rect.height,
            top, row.rect.height, draft);
        scroll!.StopMovement();
        content.anchoredPosition = pos;
    }

    public void Tab(PanelFocus focus, bool reverse)
    {
        if (focus.Next(controls.Count, reverse, i => controls[i].Control.IsInteractable()) is int target)
        {
            if (target == selected) RevealSelection();
            Focus(controls[target].Control);
        }
    }

    public void Activate()
    {
        if (selected >= 0) Invoke(selected);
    }

    public void Dispose()
    {
        disposed = true;
        if (root)
        {
            if (EventSystem.current && EventSystem.current.currentSelectedGameObject &&
                EventSystem.current.currentSelectedGameObject.transform.IsChildOf(root))
                EventSystem.current.SetSelectedGameObject(null);
            root.gameObject.SetActive(false);
            Object.Destroy(root.gameObject);
        }
        listeners.Clear();
        controls.Clear();
    }
}
