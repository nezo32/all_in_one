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
internal sealed class PanelView : IDisposable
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
    private float? draft;
    private float viewportHeight;
    private int selected = -1;
    private bool disposed;

    public float Width { get; }
    public float Height { get; }
    public TMP_InputField? Field { get; private set; }
    public bool Alive => root && root.gameObject.activeInHierarchy;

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

    private static RectTransform Node(RectTransform owner, string name, float x, float y, float w, float h)
    {
        var go = new GameObject(name, Il2CppType.Of<RectTransform>());
        go.layer = owner.gameObject.layer;
        var rt = go.GetComponent<RectTransform>();
        rt.SetParent(owner, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0, 1);
        rt.sizeDelta = new Vector2(w, h);
        rt.anchoredPosition = new Vector2(x, -y);
        return rt;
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

    public void BeginList(float y, float h, float extent)
    {
        var viewport = Box(0, y, Width, h, Paper);
        viewport.gameObject.AddComponent<RectMask2D>();
        scroll = viewport.gameObject.AddComponent<ScrollRect>();
        viewportHeight = h;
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
        Action click, bool enabled = true, Color? tint = null)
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
        Track(button, click, parent == root && y < 98);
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
        if (disposed || !Alive || !controls[index].Control.interactable ||
            controls[index].Click is not { } click || !tryActivate()) return;
        click();
    }

    public void Focus(Selectable? target)
    {
        if (!target || !target!.interactable || !EventSystem.current) return;
        EventSystem.current.SetSelectedGameObject(target.gameObject);
        if (target == Field) Field!.ActivateInputField();
        UpdateFocus();
    }

    public void UpdateFocus()
    {
        var system = EventSystem.current;
        if (!system) return;
        var focused = system.currentSelectedGameObject;
        var index = controls.FindIndex(c => c.Control.gameObject == focused && c.Control.interactable);
        if (selected == index) return;
        if (selected >= 0) controls[selected].Border.enabled = false;
        selected = index;
        if (index < 0) return;
        var item = controls[index];
        item.Border.enabled = true;
        if (!content || item.Control.transform.parent != content) return;
        var row = item.Control.GetComponent<RectTransform>();
        var pos = content!.anchoredPosition;
        pos.y = PanelLayout.Scroll(pos.y, viewportHeight, content.rect.height,
            -row.anchoredPosition.y, row.rect.height, draft);
        scroll!.StopMovement();
        content.anchoredPosition = pos;
    }

    public void Tab(bool reverse)
    {
        int n = controls.Count;
        int current = selected < 0 && reverse ? 0 : selected;
        for (int i = 1; i <= n; ++i)
        {
            var target = controls[(n + current + (reverse ? -i : i)) % n].Control;
            if (target.interactable) { Focus(target); return; }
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
            root.gameObject.SetActive(false);
            Object.Destroy(root.gameObject);
        }
        listeners.Clear();
        controls.Clear();
    }
}
