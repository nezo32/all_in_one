extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.Events;
using unity::UnityEngine.UI;
using __Project__.Scripts.Computer.Management.Hiring_Tab;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.UI;

// Keep the native buttons, their callbacks, and the game's eight parallel arrays intact.
// Never bind an extra employee to a vanilla HrEmployeeKind or an HrRosterEntry.
internal sealed partial class HiringTabs : IDisposable
{
    private readonly HiringTab tab;
    private readonly int nativeIndex;
    private readonly Action<EmployeeRole?> select;
    private readonly Func<bool>? canInteract;
    private readonly Action<string>? report;
    private string stage = "HiringTab.m_TabButtons";
    private readonly UnityAction returnToRoster;
    private readonly List<(Button Button, RectTransform Rect, Vector2 Size, Vector2 Position)> buttons = new();
    private readonly List<(TMP_Text Text, bool Auto, TextWrappingModes Wrap, float Size, float Min, float Max)> labels = new();
    private readonly HashSet<int> preserveStyle = new();
    private Graphic? nativeBackground, nativeCaption;
    private readonly List<(RectTransform Rect, TMP_Text Text, Image Background, UnityAction Click)> added = new();
    private LayoutGroup? group;
    private RectTransform strip = null!, area = null!, viewport = null!, roster = null!;
    private Button? reenabled;
    private ScrollRect scroll = null!;
    private Vector2 rosterPosition;
    private ScrollRect.MovementType movement;
    private bool arranged, disposed;
    public EmployeeRole? Role { get; private set; }
    public RectTransform? Cards { get; private set; }
    public TMP_FontAsset? Font { get; private set; }
    public ScrollRect Scroll => scroll;

    private HiringTabs(HiringTab tab, Action<EmployeeRole?> select, Func<bool>? canInteract, Action<string>? report)
    {
        this.tab = tab;
        this.select = select;
        this.canInteract = canInteract;
        this.report = report;
        nativeIndex = tab.m_CurrentIndex;
        returnToRoster = new Action(() => Select(null));
    }

    public static HiringTabs? Attach(HiringTab tab, Action<EmployeeRole?> select) => Attach(tab, select, out _);

    public static HiringTabs? Attach(HiringTab tab, Action<EmployeeRole?> select, out bool tooSmall,
        Func<bool>? canInteract = null, Action<string>? report = null)
    {
        tooSmall = false;
        HiringTabs? tabs = null;
        try
        {
            tabs = new HiringTabs(tab, select, canInteract, report);
            if (tabs.Arrange(out tooSmall))
            {
                report?.Invoke($"Hiring tabs attached ({tabs.buttons.Count} native + {tabs.added.Count}).");
                return tabs;
            }
        }
        catch (Exception error)
        {
            tabs?.Dispose();
            if (report == null) throw;
            report($"Hiring tabs unavailable at {tabs?.stage ?? "HiringTabs.ctor"} ({error.GetType().Name}).");
            return null;
        }
        tabs.Dispose();
        report?.Invoke(tooSmall ? "Not enough room for the hiring strip." :
            "Waiting for the native hiring strip and scroll view.");
        return null;
    }

    private bool Attached => !disposed && tab && tab.isActiveAndEnabled && nativeIndex == tab.m_CurrentIndex &&
        strip && area && scroll && scroll.isActiveAndEnabled && viewport && roster &&
        scroll.content == (Role.HasValue ? Cards : roster) && (!Role.HasValue || Cards) &&
        buttons.TrueForAll(item => item.Rect && item.Rect.gameObject.activeInHierarchy) &&
        added.TrueForAll(item => item.Rect && item.Rect.gameObject.activeInHierarchy);

    public bool ResizeCard()
    {
        if (!Cards) return false;
        var rect = viewport.rect;
        var size = new Vector2(rect.width, HiringLayout.Extent(rect.width, rect.height));
        var offset = Cards!.anchoredPosition;
        float y = Math.Clamp(offset.y, 0, size.y - rect.height);
        if (Math.Abs(offset.y - y) >= Epsilon) Cards.anchoredPosition = new Vector2(offset.x, y);
        if (Cards.sizeDelta == size) return false;
        Cards.sizeDelta = size;
        return true;
    }

    private bool Arrange(out bool tooSmall)
    {
        tooSmall = false;
        var entries = tab.m_TabButtons;
        if (entries == null || nativeIndex < 0 || nativeIndex >= entries.Count || tab.m_Opening) return false;
        stage = "HiringTab.scroll";
        var lists = tab.m_Lists;
        var list = lists != null && nativeIndex < lists.Length ? lists[nativeIndex] : null;
        var content = list ? list!.m_Content : null;
        var panel = tab.OpenPanel;
        scroll = content ? content!.GetComponentInParent<ScrollRect>() :
            panel ? panel!.GetComponentInChildren<ScrollRect>() : null!;
        if (!scroll || !scroll.isActiveAndEnabled || !scroll.content) return false;
        area = scroll.GetComponent<RectTransform>();
        viewport = scroll.viewport ? scroll.viewport : area;
        roster = scroll.content;
        if (!viewport || viewport.rect.width <= 0 || viewport.rect.height <= 0 ||
            !roster.gameObject.activeInHierarchy || !roster.IsChildOf(viewport)) return false;

        stage = "HiringTab.buttons";
        Image? source = null;
        Button? template = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var button = entries[i];
            if (!button || !button.gameObject.activeInHierarchy) continue;
            var rect = button.GetComponent<RectTransform>();
            if (!rect || !rect.parent || rect.rect.width <= 0 || rect.rect.height <= 0) return false;
            if (buttons.Count == 0) strip = rect.parent.GetComponent<RectTransform>();
            if (!strip || rect.parent != strip || rect.IsChildOf(area)) return false;
            if (!source)
            {
                Optional("HiringTab.background", () => source = Background(i, button, rect));
                if (source) template = button;
            }
            var caption = rect.GetComponentInChildren<TMP_Text>(true);
            if (!caption) return false;
            if (i == nativeIndex)
            {
                nativeCaption = caption;
                // Several stock buttons can share the first button's targetGraphic.
                // Only change an image belonging to the selected button.
                Optional("HiringTab.background", () =>
                {
                    nativeBackground = Background(i, button, rect);
                    if (!nativeBackground) nativeBackground = button.GetComponent<Image>();
                });
            }
            captions.Add(caption);
            buttons.Add((button, rect, rect.sizeDelta, rect.anchoredPosition));
        }
        if (buttons.Count < 2) return false;
        template ??= buttons[0].Button;
        var first = buttons[0].Rect;
        var last = buttons[^1].Rect;
        var sample = captions[0];
        stage = "HiringTabs.Measure";
        float left = first.localPosition.x + first.rect.xMin;
        float top = first.localPosition.y + first.rect.yMax;
        float width = last.localPosition.x + last.rect.xMax - left;
        if (width <= first.rect.width) return false;
        height = first.rect.height;
        Optional("TMP.font", () => Font = sample.font);
        Optional("TMP.fontSize", () => fontSize = sample.fontSize);
        if (!float.IsFinite(fontSize) || fontSize <= 0 || fontSize > height)
        {
            report?.Invoke("Hiring tabs fallback at TMP.fontSize (invalid metrics).");
            fontSize = height * .52f;
        }
        gap = Math.Clamp((width - buttons.Count * first.rect.width) / (buttons.Count - 1), 0, height * .2f);
        leftInset = left - strip.rect.xMin;
        rightInset = strip.rect.xMax - (left + width);
        topInset = strip.rect.yMax - top;
        group = strip.GetComponent<LayoutGroup>();
        if (group && !group.enabled) group = null;
        if (!Measure(out var layout, out _)) { tooSmall = true; return false; }
        stage = "HiringTab.listeners";
        arranged = true;
        if (group) group!.enabled = false;
        for (int i = 0; i < buttons.Count; i++)
        {
            buttons[i].Button.onClick.AddListener(returnToRoster);
            var text = captions[i];
            var label = text.GetComponent<RectTransform>();
            if (label && label != buttons[i].Rect)
                labelRects.Add((label, label.sizeDelta, label.anchoredPosition));
            if (!Optional("TMP.style", () => labels.Add((text, text.enableAutoSizing,
                text.textWrappingMode, text.fontSize, text.fontSizeMin, text.fontSizeMax))))
            {
                // Do not overwrite any native style that could not be saved.
                preserveStyle.Add(i);
                continue;
            }
            Optional("TMP.textWrappingMode", () => text.textWrappingMode = TextWrappingModes.NoWrap);
        }
        foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
        {
            stage = "HiringTabs.Node";
            UnityAction click = new Action(() => Select(role));
            var rect = PanelView.Node(strip, HiringRow.TabName(role), 0, 0, layout.CellWidth, height);
            added.Add((rect, null!, null!, click));
            stage = "Image.AddComponent";
            var background = rect.gameObject.AddComponent<Image>();
            // Unknown skins still get a rectangular, colorable hit surface.
            bool styled = source && CopyBackground(source!, background);
            background.raycastTarget = true;
            // A new Image already uses rectangular hit testing. Even writing zero
            // can throw for a native sprite whose texture isn't CPU-readable.
            stage = "Button.AddComponent";
            var control = rect.gameObject.AddComponent<Button>();
            control.targetGraphic = background;
            Optional("Button.colors", () => control.colors = template.colors);
            if (styled)
            {
                Optional("Button.spriteState", () => control.spriteState = template.spriteState);
                Optional("Button.transition", () => control.transition = template.transition);
            }
            stage = "Button.onClick";
            control.onClick.AddListener(click);
            stage = "TMP.AddComponent";
            var label = PanelView.Node(rect, "Label", 0, 0, layout.CellWidth, height)
                .gameObject.AddComponent<TextMeshProUGUI>();
            if (Font && !Optional("TMP.font", () => label.font = Font!)) Font = null;
            if (Font) Optional("TMP.fontSharedMaterial", () => label.fontSharedMaterial = sample.fontSharedMaterial);
            Optional("TMP.fontStyle", () => label.fontStyle = sample.fontStyle);
            Optional("TMP.characterSpacing", () => label.characterSpacing = sample.characterSpacing);
            stage = "TMP.label";
            Optional("TMP.alignment", () => label.alignment = TextAlignmentOptions.Center);
            Optional("TMP.textWrappingMode", () => label.textWrappingMode = TextWrappingModes.NoWrap);
            label.raycastTarget = false;
            label.text = HiringRow.TabName(role);
            added[^1] = (rect, label, background, click);
            captions.Add(label);
        }
        stage = "HiringTabs.Reflow";
        if (!Reflow()) { tooSmall = true; return false; }
        stage = "HiringTabs.Paint";
        Restore("HiringTabs.Paint", Paint);
        return true;
    }

    private Image? Background(int index, Button button, RectTransform owner)
    {
        // A decorative child (for example the icon) may precede the actual background.
        var states = tab.m_TabColorStates;
        var state = states != null && index < states.Length ? states[index] : null;
        var icon = state ? state!.m_Icon : null;
        bool Owned(Image? image) => image && image != icon && image!.isActiveAndEnabled &&
            image.rectTransform.IsChildOf(owner);
        if (state && Owned(state!.m_Background)) return state.m_Background;
        var backgrounds = tab.m_TabBackgrounds;
        var graphic = backgrounds != null && index < backgrounds.Length ? backgrounds[index] : null;
        var image = graphic ? graphic!.TryCast<Image>() : null;
        if (Owned(image)) return image;
        var target = button.targetGraphic;
        image = target ? target.TryCast<Image>() : null;
        return Owned(image) ? image : null;
    }

    private bool Optional(string property, Action copy)
    {
        try { copy(); return true; }
        catch (Exception error)
        {
            report?.Invoke($"Hiring tabs fallback at {property} ({error.GetType().Name}).");
            return false;
        }
    }

    // Only for idempotent assignments and teardown. A transient interop failure
    // must neither strand the roster nor interrupt cleanup of the other buttons.
    private void Restore(string operation, Action restore)
    {
        if (!Optional(operation, restore)) Optional(operation, restore);
    }

    private bool CopyBackground(Image source, Image background)
    {
        if (!Optional("Image.type", () => background.type = source.type) ||
            !Optional("Image.sprite", () => background.sprite = source.sprite)) return false;
        Optional("Image.overrideSprite", () =>
        {
            if (source.overrideSprite != source.sprite) background.overrideSprite = source.overrideSprite;
        });
        Optional("Image.material", () => background.material = source.material);
        Optional("Image.pixelsPerUnitMultiplier", () => background.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier);
        Optional("Image.fillCenter", () => background.fillCenter = source.fillCenter);
        Optional("Image.preserveAspect", () => background.preserveAspect = source.preserveAspect);
        Optional("Image.useSpriteMesh", () => background.useSpriteMesh = source.useSpriteMesh);
        Optional("Image.fillMethod", () => background.fillMethod = source.fillMethod);
        Optional("Image.fillOrigin", () => background.fillOrigin = source.fillOrigin);
        Optional("Image.fillClockwise", () => background.fillClockwise = source.fillClockwise);
        Optional("Image.fillAmount", () => background.fillAmount = source.fillAmount);
        return true;
    }

    private void ClearNativeSelection()
    {
        var states = tab.m_TabColorStates;
        var state = states != null && nativeIndex < states.Length ? states[nativeIndex] : null;
        if (state && state!.m_IsSelected)
        {
            state.m_IsSelected = false;
            Optional("HiringTab.Apply", () => state.Apply(true));
        }
        var backgrounds = tab.m_TabBackgrounds;
        var labels = tab.m_TabLabels;
        var background = backgrounds != null && nativeIndex < backgrounds.Length && backgrounds[nativeIndex]
            ? backgrounds[nativeIndex] : nativeBackground;
        var caption = labels != null && nativeIndex < labels.Length && labels[nativeIndex]
            ? labels[nativeIndex] : nativeCaption;
        if (background && background!.color == tab.m_SelectedTabColor) background.color = tab.m_NormalTabColor;
        if (caption && caption!.color == tab.m_SelectedTabTextColor) caption.color = tab.m_NormalTabTextColor;
    }

    private void Paint()
    {
        if (Role.HasValue) ClearNativeSelection();
        for (int i = 0; i < added.Count; ++i)
        {
            bool active = Role == (EmployeeRole)i;
            added[i].Background.color = active ? tab.m_SelectedTabColor : tab.m_NormalTabColor;
            added[i].Text.color = active ? tab.m_SelectedTabTextColor : tab.m_NormalTabTextColor;
        }
    }

    private void Select(EmployeeRole? role)
    {
        if (disposed || Role == role) return;
        try { ChangeSelection(role); }
        catch (Exception error)
        {
            // A UnityEvent runs outside ShopPanel.Update. Cards may already
            // exist and the roster may be hidden before Role has been assigned.
            report?.Invoke($"Hiring tabs unavailable at HiringTabs.Select ({error.GetType().Name}).");
            if (Role.HasValue || Cards) RestoreRoster();
            Role = null;
            Restore("HiringTabs.Paint", Paint);
            select(null);
        }
    }

    private void ChangeSelection(EmployeeRole? role)
    {
        if (canInteract?.Invoke() == false || (role.HasValue && !RefreshLayout())) return;
        if (role.HasValue)
        {
            if (!Role.HasValue)
            {
                movement = scroll.movementType;
                rosterPosition = roster.anchoredPosition;
                Cards = PanelView.Node(viewport, "AllInOne roster", 0, 0, viewport.rect.width,
                    HiringLayout.Extent(viewport.rect.width, viewport.rect.height));
                // Some skins disable their selected button. Allow a return to that same
                // profession, without unlocking an unavailable panel.
                var current = tab.m_TabButtons[nativeIndex];
                if (current && !current.interactable && tab.Available(nativeIndex))
                {
                    reenabled = current;
                    current.interactable = true;
                }
                // The native list owns its children and may rebuild during an update.
                // Leave it and its scroll position intact while our content uses the very same mask.
                scroll.StopMovement();
                roster.gameObject.SetActive(false);
                scroll.content = Cards;
                scroll.movementType = ScrollRect.MovementType.Clamped;
            }
            scroll.StopMovement();
            Cards!.anchoredPosition = Vector2.zero;
        }
        else RestoreRoster();
        Role = role;
        Restore("HiringTabs.Paint", Paint);
        select(role);
    }

    private void RestoreRoster()
    {
        if (scroll)
        {
            // A synchronous native handler may have installed a different roster
            // before our listener runs. Give back the movement mode either way.
            if (scroll.content == Cards)
            {
                Optional("ScrollRect.StopMovement", scroll.StopMovement);
                Restore("ScrollRect.content", () => scroll.content = roster);
            }
            Restore("ScrollRect.movementType", () => scroll.movementType = movement);
        }
        if (roster && scroll && scroll.content == roster)
        {
            if (!tab || tab.m_CurrentIndex == nativeIndex || !scroll.isActiveAndEnabled)
            {
                Restore("HiringTab.roster.SetActive", () => roster.gameObject.SetActive(true));
                Restore("HiringTab.roster.position", () => roster.anchoredPosition = rosterPosition);
            }
        }
        if (Cards)
        {
            Optional("HiringTab.cards.SetActive", () => Cards!.gameObject.SetActive(false));
            Object.Destroy(Cards!.gameObject);
        }
        Cards = null;
        if (reenabled && tab && tab.m_CurrentIndex == nativeIndex) reenabled!.interactable = false;
        reenabled = null;
        if (tab && tab.isActiveAndEnabled) Restore("HiringTab.PaintTabStrip", tab.PaintTabStrip);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!arranged) return;
        if (Role.HasValue || Cards) Restore("HiringTabs.RestoreRoster", RestoreRoster);
        foreach (var item in added)
        {
            if (!item.Rect) continue;
            var button = item.Rect.GetComponent<Button>();
            if (button) Restore("Button.RemoveListener", () => button.onClick.RemoveListener(item.Click));
            Optional("Button.SetActive", () => item.Rect.gameObject.SetActive(false));
            Restore("Button.Destroy", () => Object.Destroy(item.Rect.gameObject));
        }
        foreach (var item in labelRects)
        {
            if (!item.Rect) continue;
            item.Rect.sizeDelta = item.Size;
            item.Rect.anchoredPosition = item.Position;
        }
        foreach (var item in labels)
        {
            if (!item.Text) continue;
            Restore("TMP.enableAutoSizing", () => item.Text.enableAutoSizing = item.Auto);
            Restore("TMP.textWrappingMode", () => item.Text.textWrappingMode = item.Wrap);
            Restore("TMP.fontSizeMin", () => item.Text.fontSizeMin = item.Min);
            Restore("TMP.fontSizeMax", () => item.Text.fontSizeMax = item.Max);
            Restore("TMP.fontSize", () => item.Text.fontSize = item.Size);
        }
        foreach (var item in buttons)
        {
            if (item.Button) Restore("Button.RemoveListener", () => item.Button.onClick.RemoveListener(returnToRoster));
            if (!item.Rect) continue;
            item.Rect.sizeDelta = item.Size;
            item.Rect.anchoredPosition = item.Position;
        }
        if (group) group!.enabled = true;
    }
}
