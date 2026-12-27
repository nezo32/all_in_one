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
internal sealed class HiringTabs : IDisposable
{
    private readonly HiringTab tab;
    private readonly int nativeIndex;
    private readonly Action<EmployeeRole?> select;
    private readonly UnityAction returnToRoster;
    private readonly List<(Button Button, RectTransform Rect, Vector2 Size, Vector2 Position)> buttons = new();
    private readonly List<(TMP_Text Text, bool Auto, TextWrappingModes Wrap, float Size, float Min, float Max)> labels = new();
    private readonly List<(RectTransform Rect, TMP_Text Text, Image Background, UnityAction Click)> added = new();
    private LayoutGroup? group;
    private RectTransform strip = null!, area = null!, viewport = null!, roster = null!;
    private Button? reenabled;
    private ScrollRect scroll = null!;
    private Rect stripBounds;
    private Vector2 originalTop, originalBottom, rosterPosition;
    private ScrollRect.MovementType movement;
    private bool arranged, expandedStrip, disposed;
    public EmployeeRole? Role { get; private set; }
    public RectTransform? Cards { get; private set; }
    public TMP_FontAsset Font => added[0].Text.font;
    public ScrollRect Scroll => scroll;

    private HiringTabs(HiringTab tab, Action<EmployeeRole?> select)
    {
        this.tab = tab;
        this.select = select;
        nativeIndex = tab.m_CurrentIndex;
        returnToRoster = new Action(() => Select(null));
    }

    public static HiringTabs? Attach(HiringTab tab, Action<EmployeeRole?> select)
    {
        var tabs = new HiringTabs(tab, select);
        try
        {
            if (tabs.Arrange()) return tabs;
        }
        catch
        {
            tabs.Dispose();
            throw;
        }
        tabs.Dispose();
        return null;
    }

    public bool Current => !disposed && tab && tab.isActiveAndEnabled && nativeIndex == tab.m_CurrentIndex &&
        strip && strip.rect == stripBounds && area && scroll && scroll.isActiveAndEnabled && viewport && roster &&
        scroll.content == (Role.HasValue ? Cards : roster) && (!Role.HasValue || Cards) &&
        buttons.TrueForAll(item => item.Rect && item.Rect.gameObject.activeInHierarchy) &&
        added.TrueForAll(item => item.Rect && item.Rect.gameObject.activeInHierarchy);

    public bool ResizeCard()
    {
        if (!Cards) return false;
        var rect = viewport.rect;
        var size = new Vector2(rect.width, HiringLayout.Extent(rect.width, rect.height));
        if (Cards!.sizeDelta == size) return false;
        Cards.sizeDelta = size;
        return true;
    }

    private bool Arrange()
    {
        var entries = tab.m_TabButtons;
        if (entries == null || nativeIndex < 0 || nativeIndex >= entries.Count || tab.m_Opening) return false;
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

        for (int i = 0; i < entries.Count; i++)
        {
            var button = entries[i];
            if (!button || !button.gameObject.activeInHierarchy) continue;
            var rect = button.GetComponent<RectTransform>();
            if (!rect || !rect.parent || rect.rect.width <= 0 || rect.rect.height <= 0) return false;
            if (buttons.Count == 0) strip = rect.parent.GetComponent<RectTransform>();
            if (!strip || rect.parent != strip || rect.IsChildOf(area)) return false;
            buttons.Add((button, rect, rect.sizeDelta, rect.anchoredPosition));
        }
        if (buttons.Count < 2) return false;
        var first = buttons[0].Rect;
        var last = buttons[^1].Rect;
        var sample = first.GetComponentInChildren<TMP_Text>(true);
        if (!sample) return false;
        float left = first.localPosition.x + first.rect.xMin;
        float top = first.localPosition.y + first.rect.yMax;
        float width = last.localPosition.x + last.rect.xMax - left;
        float height = first.rect.height;
        float gap = Math.Clamp((width - buttons.Count * first.rect.width) / (buttons.Count - 1), 0, height * .2f);
        var layout = new HiringLayout(width, height, gap, buttons.Count);
        if (width <= first.rect.width || layout.CellWidth <= 0) return false;
        // Convert just the added row's height, preserving the scroll area's lower edge and scale.
        float Y(float y) => area.parent.InverseTransformPoint(strip.TransformPoint(new Vector3(left, y, 0))).y;
        float cut = Y(top) - Y(top - layout.ExtraHeight);
        if (cut <= 0 || area.rect.height < cut * 3) return false;
        group = strip.GetComponent<LayoutGroup>();
        if (group && !group.enabled) group = null;
        originalTop = area.offsetMax;
        arranged = true;
        if (group) group!.enabled = false;
        // A one-row strip can itself be a mask or the hit-test rectangle of a parent.
        // Extend it downwards, retaining the top edge even with a centered pivot.
        float bottom = top - layout.ExtraHeight - height;
        if (bottom < strip.rect.yMin)
        {
            if (area.IsChildOf(strip)) return false;
            expandedStrip = true;
            originalBottom = strip.offsetMin;
            float oldTop = strip.rect.yMax;
            strip.offsetMin = originalBottom - new Vector2(0, strip.rect.yMin - bottom);
            top += strip.rect.yMax - oldTop;
        }
        stripBounds = strip.rect;
        // Do not install partially visible buttons inside a separately masked ancestor.
        bool Fits(RectTransform mask)
        {
            var a = mask.InverseTransformPoint(strip.TransformPoint(new Vector3(left, top, 0)));
            var b = mask.InverseTransformPoint(strip.TransformPoint(
                new Vector3(left + width, top - layout.ExtraHeight - height, 0)));
            var bounds = mask.rect;
            return a.x >= bounds.xMin - .01f && a.y <= bounds.yMax + .01f &&
                b.x <= bounds.xMax + .01f && b.y >= bounds.yMin - .01f;
        }
        foreach (var mask in strip.GetComponentsInParent<RectMask2D>())
            if (mask.isActiveAndEnabled && !Fits(mask.GetComponent<RectTransform>())) return false;
        foreach (var mask in strip.GetComponentsInParent<Mask>())
            if (mask.isActiveAndEnabled && !Fits(mask.GetComponent<RectTransform>())) return false;
        area.offsetMax = originalTop - new Vector2(0, cut);

        void Place(RectTransform rect, int index)
        {
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, layout.CellWidth);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            rect.localPosition = new Vector3(left + layout.Left(index) - rect.rect.xMin,
                top - layout.Top(index) - rect.rect.yMax, rect.localPosition.z);
        }
        for (int i = 0; i < buttons.Count; i++)
        {
            Place(buttons[i].Rect, i);
            buttons[i].Button.onClick.AddListener(returnToRoster);
            var text = buttons[i].Rect.GetComponentInChildren<TMP_Text>(true);
            if (!text) continue;
            labels.Add((text, text.enableAutoSizing, text.textWrappingMode, text.fontSize,
                text.fontSizeMin, text.fontSizeMax));
            text.textWrappingMode = TextWrappingModes.NoWrap;
            if (!text.enableAutoSizing)
            {
                text.fontSizeMin = text.fontSize * .75f;
                text.fontSizeMax = text.fontSize;
                text.enableAutoSizing = true;
            }
        }
        foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
        {
            var rect = PanelView.Node(strip, HiringRow.TabName(role), 0, 0, layout.CellWidth, height);
            UnityAction click = new Action(() => Select(role));
            added.Add((rect, null!, null!, click));
            Place(rect, buttons.Count + added.Count - 1);
            var background = rect.gameObject.AddComponent<Image>();
            var source = first.GetComponentInChildren<Image>(true);
            if (source) { background.sprite = source.sprite; background.type = source.type; }
            var control = rect.gameObject.AddComponent<Button>();
            control.targetGraphic = background;
            control.colors = buttons[0].Button.colors;
            control.onClick.AddListener(click);
            var label = PanelView.Node(rect, "Label", 0, 0, layout.CellWidth, height)
                .gameObject.AddComponent<TextMeshProUGUI>();
            label.font = sample.font;
            label.fontStyle = sample.fontStyle;
            label.fontSize = label.fontSizeMax = sample.enableAutoSizing ? sample.fontSizeMax : sample.fontSize;
            label.fontSizeMin = sample.fontSize * .75f;
            label.enableAutoSizing = true;
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.raycastTarget = false;
            label.text = HiringRow.TabName(role);
            added[^1] = (rect, label, background, click);
        }
        Paint();
        return true;
    }

    private void Paint()
    {
        if (Role.HasValue)
        {
            var states = tab.m_TabColorStates;
            var state = states != null && nativeIndex < states.Length ? states[nativeIndex] : null;
            if (state)
            {
                state!.m_IsSelected = false;
                state.Apply(true);
            }
            else
            {
                var backgrounds = tab.m_TabBackgrounds;
                var labels = tab.m_TabLabels;
                if (backgrounds != null && nativeIndex < backgrounds.Length && backgrounds[nativeIndex])
                    backgrounds[nativeIndex].color = tab.m_NormalTabColor;
                if (labels != null && nativeIndex < labels.Length && labels[nativeIndex])
                    labels[nativeIndex].color = tab.m_NormalTabTextColor;
            }
        }
        for (int i = 0; i < added.Count; ++i)
        {
            bool active = Role == (EmployeeRole)i;
            added[i].Background.color = active ? tab.m_SelectedTabColor : tab.m_NormalTabColor;
            added[i].Text.color = active ? tab.m_SelectedTabTextColor : tab.m_NormalTabTextColor;
        }
    }

    private void Select(EmployeeRole? role)
    {
        if (disposed || Role == role || (role.HasValue && !Current)) return;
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
        Paint();
        select(role);
    }

    private void RestoreRoster()
    {
        if (scroll && scroll.content == Cards)
        {
            scroll.StopMovement();
            scroll.content = roster;
            scroll.movementType = movement;
        }
        if (roster)
        {
            roster.gameObject.SetActive(true);
            roster.anchoredPosition = rosterPosition;
        }
        if (Cards)
        {
            Cards!.gameObject.SetActive(false);
            Object.Destroy(Cards.gameObject);
        }
        Cards = null;
        if (reenabled && tab && tab.m_CurrentIndex == nativeIndex) reenabled!.interactable = false;
        reenabled = null;
        if (tab && tab.isActiveAndEnabled) tab.PaintTabStrip();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!arranged) return;
        if (Role.HasValue || Cards) RestoreRoster();
        foreach (var item in added)
        {
            if (!item.Rect) continue;
            item.Rect.gameObject.SetActive(false);
            Object.Destroy(item.Rect.gameObject);
        }
        if (expandedStrip && strip) strip.offsetMin = originalBottom;
        foreach (var item in labels)
        {
            if (!item.Text) continue;
            item.Text.enableAutoSizing = item.Auto;
            item.Text.textWrappingMode = item.Wrap;
            item.Text.fontSizeMin = item.Min;
            item.Text.fontSizeMax = item.Max;
            item.Text.fontSize = item.Size;
        }
        foreach (var item in buttons)
        {
            if (item.Button) item.Button.onClick.RemoveListener(returnToRoster);
            if (!item.Rect) continue;
            item.Rect.sizeDelta = item.Size;
            item.Rect.anchoredPosition = item.Position;
        }
        if (area) area.offsetMax = originalTop;
        if (group) group!.enabled = true;
    }
}
