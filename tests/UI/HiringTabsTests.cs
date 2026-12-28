using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Mod.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using __Project__.Scripts.Computer.Management.Hiring_Tab;

namespace AllInOne.Mod.UI
{
    internal static class PanelView
    {
        public static RectTransform Node(RectTransform parent, string name, float x, float y, float w, float h)
        {
            var rt = new GameObject(name).transform;
            rt.parent = parent;
            parent.Children.Add(rt);
            rt.anchoredPosition = new(x, -y);
            rt.sizeDelta = new(w, h);
            return rt;
        }
    }
}

internal static class HiringTabsTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var pc = new GameObject("Hiring");
        var tab = pc.AddComponent<HiringTab>();
        var header = PanelView.Node(pc.transform, "Mask", 190, 106, 995, 110);
        header.gameObject.AddComponent<RectMask2D>();
        var strip = PanelView.Node(header, "Header", 0, 0, 995, 44);
        var layout = strip.gameObject.AddComponent<LayoutGroup>();
        strip.gameObject.AddComponent<RectMask2D>();
        int nativeClicks = 0;
        string[] names = ["Кладовщик", "Консультант", "Кассир", "Мороженщик", "Уборщик", "Пекарь", "Охранник", "Курьер"];
        for (int i = 0; i < 8; i++)
        {
            var button = PanelView.Node(strip, "Tab" + i, 125 * i, 0, 120, 44).gameObject;
            var control = button.AddComponent<Button>();
            control.onClick.AddListener(new Action(() => nativeClicks++));
            tab.m_TabButtons.Add(control);
            tab.m_TabBackgrounds[i] = button.AddComponent<Image>();
            tab.m_TabLabels[i] = button.AddComponent<TextMeshProUGUI>();
            tab.m_TabLabels[i].text = names[i];
        }
        tab.PaintTabStrip();
        tab.m_TabButtons[6].interactable = false;
        var area = PanelView.Node(pc.transform, "Scroll", 185, 155, 1006, 477);
        var scroll = area.gameObject.AddComponent<ScrollRect>();
        var viewport = scroll.viewport = PanelView.Node(area, "Mask", 0, 0, 975, 424);
        var original = scroll.content = PanelView.Node(viewport, "Guards", 0, -600, 975, 1024);
        tab.m_Lists[6] = new ListPanel { m_Content = original };
        var saved = original.anchoredPosition;
        EmployeeRole? selected = null;
        int changes = 0;
        void Select(EmployeeRole? role) { selected = role; changes++; }
        RectTransform[] Visible() => strip.Children.Where(x => x.gameObject.activeInHierarchy).ToArray();

        // This Simple icon is the first Image returned by a descendant search.
        // The game's actual background is a different, sliced Image.
        var template = tab.m_TabButtons[0];
        var icon = (Image)tab.m_TabBackgrounds[0];
        icon.sprite = 42;
        var source = PanelView.Node(icon.rectTransform, "Background", 0, 0, 120, 44).gameObject.AddComponent<Image>();
        source.sprite = 7;
        source.overrideSprite = 9;
        source.material = 21;
        source.type = Image.Type.Sliced;
        source.pixelsPerUnitMultiplier = 5.25f;
        source.fillCenter = false;
        source.useSpriteMesh = source.preserveAspect = true;
        source.alphaHitTestMinimumThreshold = .3f;
        source.raycastTarget = false;
        template.targetGraphic = icon;
        template.transition = 3;
        template.spriteState = 8;
        tab.m_TabBackgrounds[0] = source;
        void CheckBackground()
        {
            foreach (var cell in Visible().TakeLast(2))
            {
                var button = cell.GetComponent<Button>();
                var bg = cell.GetComponent<Image>();
                Check(bg.type == Image.Type.Sliced && bg.sprite == 7 && bg.overrideSprite == 9 &&
                    bg.pixelsPerUnitMultiplier == 5.25f && bg.material == 21 && !bg.fillCenter &&
                    bg.preserveAspect && bg.useSpriteMesh && bg.raycastTarget && bg.alphaHitTestMinimumThreshold == 0 &&
                    bg.ThresholdWrites == 0 &&
                    button.targetGraphic == bg && button.transition == 3 && button.spriteState == 8 &&
                    !cell.GetComponentInChildren<TMP_Text>().raycastTarget && button.onClick.Count == 1,
                    "Use the native sliced background, not its Simple icon or its click listeners");
            }
        }
        using (var fromIndex = HiringTabs.Attach(tab, Select)!) CheckBackground();
        tab.m_TabColorStates = [new ColorState { m_Icon = icon, m_Background = source }];
        tab.m_TabBackgrounds[0] = icon;
        using (var fromState = HiringTabs.Attach(tab, Select)!) CheckBackground();
        tab.m_TabColorStates = [];
        tab.m_TabBackgrounds[0] = tab.m_TabLabels[0];
        template.targetGraphic = source;
        using (var fromButton = HiringTabs.Attach(tab, Select)!) CheckBackground();
        var savedBackgrounds = tab.m_TabBackgrounds;
        tab.m_TabBackgrounds = tab.m_TabLabels.Cast<Graphic>().ToArray();
        template.targetGraphic = icon;
        tab.m_TabColorStates = [new ColorState { m_Icon = icon }];
        tab.m_TabButtons[1].targetGraphic = source;
        using (var fallback = HiringTabs.Attach(tab, Select)!)
        {
            Check(fallback.Current && Visible().Length == 10 && Visible().TakeLast(2).All(cell =>
                cell.GetComponent<Image>() is { sprite: 0, raycastTarget: true, alphaHitTestMinimumThreshold: 0 }),
                "Missing background, unrelated target and icon still leave both professions usable");
        }
        tab.m_TabColorStates = [];
        tab.m_TabBackgrounds = savedBackgrounds;
        tab.m_TabBackgrounds[0] = source;
        tab.m_TabButtons[1].targetGraphic = null!;
        tab.PaintTabStrip();
        Console.WriteLine("PASS indexed/state/target sliced backgrounds, decorative icon rejected and safe fallback");

        // The scene can ship empty colour arrays and a shared target on the
        // first button. The selected native button still owns its own Image.
        var savedLabels = tab.m_TabLabels;
        tab.m_TabButtons[6].targetGraphic = icon;
        tab.m_TabBackgrounds = [];
        tab.m_TabLabels = [];
        using (var sparse = HiringTabs.Attach(tab, Select)!)
        {
            var cells = Visible();
            cells[8].GetComponent<Button>().onClick.Click();
            Check(sparse.Role == EmployeeRole.Buyer &&
                savedBackgrounds[6].color == tab.m_NormalTabColor && savedLabels[6].color == tab.m_NormalTabTextColor &&
                cells[8].GetComponent<Image>().color == tab.m_SelectedTabColor,
                "Shared target must not leave the previously selected native button highlighted");
            savedBackgrounds[6].color = tab.m_SelectedTabColor;
            savedLabels[6].color = tab.m_SelectedTabTextColor;
            Check(sparse.RefreshLayout() && savedBackgrounds[6].color == tab.m_NormalTabColor &&
                savedLabels[6].color == tab.m_NormalTabTextColor, "Native refresh left two highlighted professions");
            tab.m_TabBackgrounds = savedBackgrounds;
            tab.m_TabLabels = savedLabels;
        }
        tab.m_TabButtons[6].targetGraphic = null!;
        Check(Visible().Length == 8 && original.gameObject.activeSelf && scroll.content == original &&
            savedBackgrounds[6].color == tab.m_SelectedTabColor, "Native paint and list must return on exit");
        Console.WriteLine("PASS untouched hit threshold, empty native colour arrays and a shared button target");

        tab.m_Opening = true;
        Check(HiringTabs.Attach(tab, Select) == null && layout.enabled && area.offsetMax == Vector2.zero,
            "Never displace a partially initialized native panel");
        tab.m_Opening = false;
        var ancestor = pc.AddComponent<Mask>();
        pc.transform.sizeDelta = new(995, 44);
        Check(HiringTabs.Attach(tab, Select) == null && strip.rect.height == 44 && layout.enabled &&
            Visible().Length == 8, "A clipping ancestor rejects the entire change and leaves no hidden hit areas");
        ancestor.enabled = false;
        header.sizeDelta = new(995, 43);
        Check(HiringTabs.Attach(tab, Select, out bool tooSmall) == null && tooSmall &&
            Visible().Length == 8 && layout.enabled && scroll.content == original,
            "Shorter than one button reports a size failure and leaves vanilla hiring intact");
        header.sizeDelta = new(995, 70);
        using (var narrow = HiringTabs.Attach(tab, Select)!)
        {
            var controls = Visible();
            Check(narrow.Current && controls.Length == 10 && strip.rect.height == 44 && area.offsetMax.y == 0,
                "995x70 must attach ten buttons on the first attempt");
            controls[8].GetComponent<Button>().onClick.Click();
            viewport.sizeDelta = new(975, 175);
            narrow.ResizeCard();
            var cards = narrow.Cards!;
            cards.anchoredPosition = new(0, 150);
            foreach (int maskHeight in new[] { 44, 70, 92, 93, 110, 70, 110 })
            {
                header.sizeDelta = new(995, maskHeight);
                Check(narrow.RefreshLayout() && narrow.Current && narrow.Role == EmployeeRole.Buyer &&
                    narrow.Cards == cards && cards.anchoredPosition.y == 150 && area.offsetMax.y == 0 &&
                    strip.rect.height == 44 && Visible().Length == 10,
                    "Resize in place, preserve selected role and scroll at height " + maskHeight);
                float edge = 0;
                for (int i = 0; i < controls.Length; i++)
                {
                    var cell = controls[i];
                    Check(cell.anchoredPosition.x >= edge - .01f &&
                        cell.anchoredPosition.x + cell.rect.width <= 995.01f &&
                        cell.rect.height == 44 && cell.anchoredPosition.y == 0,
                        "Full hit area within the mask " + maskHeight);
                    var caption = cell.GetComponentInChildren<TMP_Text>();
                    Check(caption.fontSize == tab.m_TabLabels[0].fontSize && caption.fontSize >= .8f * 24 &&
                        caption.preferredWidth <= cell.rect.width - 3.99f, "All captions fit at a common readable size");
                    edge = cell.anchoredPosition.x + cell.rect.width + 5;
                }
            }
            strip.localScale = new(1, 1.5f, 1);
            Check(narrow.RefreshLayout() && strip.rect.height == 44 && area.offsetMax.y == 0,
                "Scaling within the mask leaves the native strip untouched");
            strip.localScale = new(1, 3, 1);
            Check(!narrow.Current && !narrow.RefreshLayout(), "Scaling past a mask must reject a partial hit area");
            strip.localScale = new(1, 1, 1);
            var padding = header.GetComponent<RectMask2D>();
            padding.padding = new(10, 25, 10, 0);
            Check(narrow.RefreshLayout() && strip.rect.height == 44 && controls[0].anchoredPosition.x == 10 &&
                controls[^1].anchoredPosition.x + controls[^1].rect.width <= 985.01f,
                "Parent mask padding must be excluded from the available width and height");
            padding.padding = default;
            pc.transform.sizeDelta = new(1400, 106 + 70);
            ancestor.enabled = true;
            Check(narrow.RefreshLayout() && strip.rect.height == 44, "Intersection includes the outer stencil mask");
            ancestor.enabled = false;
            header.sizeDelta = new(995, 43);
            Check(!narrow.RefreshLayout(), "No space after shrinking the mask");
        }
        Check(Visible().Length == 8 && scroll.content == original && layout.enabled && area.offsetMax.y == 0,
            "After losing the last row leave only the native roster");
        header.sizeDelta = new(995, 110);
        viewport.sizeDelta = new(975, 424);
        Console.WriteLine("PASS 995x43/44/70/92/93/110, scaled header, nested masks and preserved card scroll");
        for (int pass = 0; pass < 3; pass++)
        {
            var tabs = HiringTabs.Attach(tab, Select)!;
            var cells = Visible();
            Check(tabs.Current && !layout.enabled && cells.Length == 10 && strip.rect.height == 44 &&
                cells.All(cell => cell.anchoredPosition.y == 0) && area.offsetMax.y == 0 &&
                scroll.content == original && original.gameObject.activeSelf && tab.m_TabButtons.Count == 8,
                "Two more tabs with the original native selected, no duplicate after reopening");
            Check(cells[8].GetComponentInChildren<TMP_Text>().text == "Закупщик" &&
                cells[9].GetComponentInChildren<TMP_Text>().text == "Сборщик" &&
                tab.m_TabLabels.All(x => x.textWrappingMode == TextWrappingModes.NoWrap && x.enableAutoSizing),
                "Full labels and role order");
            var buyer = cells[8].GetComponent<Button>().onClick;
            var picker = cells[9].GetComponent<Button>().onClick;
            buyer.Click();
            var first = tabs.Cards!;
            Check(tabs.Current && selected == EmployeeRole.Buyer && scroll.content == first &&
                first.parent == viewport && first.rect.height == 424 && first.anchoredPosition == Vector2.zero &&
                !original.gameObject.activeSelf && cells[6].GetComponent<Image>().color == tab.m_NormalTabColor &&
                cells[8].GetComponent<Image>().color == tab.m_SelectedTabColor,
                "Use the actual mask and return to the top, native active paint removed");
            viewport.sizeDelta = new(975, 175);
            Check(tabs.ResizeCard() && !tabs.ResizeCard() && first.rect.height > 340,
                "Resize the content only when the viewport changes");
            first.anchoredPosition = new(0, 104);
            buyer.Click();
            Check(first.anchoredPosition.y == 104, "Current selection preserves manual scrolling");
            picker.Click();
            Check(selected == EmployeeRole.Picker && first.anchoredPosition == Vector2.zero &&
                cells[9].GetComponent<Image>().color == tab.m_SelectedTabColor && scroll.content == first,
                "Single active profession, same mask and a fresh scroll origin");
            Check(tab.m_TabButtons[6].interactable, "A disabled selected native tab can be revisited");
            tab.PaintTabStrip();
            original.gameObject.SetActive(true);
            tab.m_TabButtons[6].interactable = false;
            Check(tabs.RefreshLayout() && !original.gameObject.activeSelf && tab.m_TabButtons[6].interactable &&
                tab.m_TabBackgrounds.All(bg => bg.color != tab.m_SelectedTabColor) &&
                cells[9].GetComponent<Image>().color == tab.m_SelectedTabColor,
                "A native refresh cannot overlay its old list, block return or add a second selection");
            tab.m_TabButtons[6].onClick.Click();
            Check(selected == null && original.gameObject.activeSelf && scroll.content == original &&
                scroll.movementType == ScrollRect.MovementType.Elastic && saved == original.anchoredPosition &&
                cells[6].GetComponent<Image>().color == tab.m_SelectedTabColor && nativeClicks == pass + 1 &&
                !tab.m_TabButtons[6].interactable,
                "Same-index guard button restores the original list and preserves its callback");
            buyer.Click();
            tabs.Dispose();
            tabs.Dispose();
            int prior = changes;
            buyer.Click();
            Check(changes == prior && buyer.Count == 0 && picker.Count == 0 && layout.enabled &&
                strip.rect.height == 44 && scroll.content == original &&
                area.offsetMax == Vector2.zero && Visible().Length == 8 && original.gameObject.activeSelf &&
                tab.m_TabButtons.All(button => button.onClick.Count == 1) &&
                tab.m_TabLabels.All(x => x.textWrappingMode == TextWrappingModes.Normal && !x.enableAutoSizing) &&
                cells[6].anchoredPosition == new Vector2(750, 0) && cells[6].sizeDelta == new Vector2(120, 44),
                "Dispose restores native geometry, content, listeners and revokes stale buttons");
            viewport.sizeDelta = new(975, 424);
        }
        tab.m_CurrentIndex = 7;
        tab.OpenPanel = area.gameObject;
        tab.PaintTabStrip();
        using (var last = HiringTabs.Attach(tab, Select)!)
        {
            Visible()[9].GetComponent<Button>().onClick.Click();
            tab.m_TabButtons[7].onClick.Click();
            Check(last.Current && last.Role == null && original.gameObject.activeSelf && scroll.content == original &&
                tab.m_TabBackgrounds[7].color == tab.m_SelectedTabColor, "Revisit the last native profession via OpenPanel");
        }
        foreach (bool sameScroll in new[] { true, false })
        foreach (bool nativeFirst in new[] { true, false })
        {
            tab.m_CurrentIndex = 6;
            tab.PaintTabStrip();
            var otherArea = sameScroll ? area : PanelView.Node(pc.transform, "Scroll 7", 185, 155, 1006, 477);
            var otherScroll = sameScroll ? scroll : otherArea.gameObject.AddComponent<ScrollRect>();
            if (!sameScroll) otherScroll.viewport = PanelView.Node(otherArea, "Mask", 0, 0, 975, 424);
            var other = PanelView.Node(otherScroll.viewport, "Other", 0, -40, 975, 1024);
            other.gameObject.SetActive(false);
            tab.m_Lists[7] = new ListPanel { m_Content = other };
            UnityEngine.Events.UnityAction switchList = new Action(() =>
            {
                tab.m_CurrentIndex = 7;
                if (sameScroll) original.gameObject.SetActive(false);
                else area.gameObject.SetActive(false);
                other.gameObject.SetActive(true);
                otherScroll.content = other;
            });
            var listener = tab.m_TabButtons[7].onClick;
            if (nativeFirst) listener.AddListener(switchList);
            var tabs = HiringTabs.Attach(tab, Select)!;
            if (!nativeFirst) listener.AddListener(switchList);
            Visible()[8].GetComponent<Button>().onClick.Click();
            Visible()[9].GetComponent<Button>().onClick.Click();
            listener.Click();
            tabs.Dispose();
            Check(!original.gameObject.activeInHierarchy && other.gameObject.activeInHierarchy &&
                otherScroll.content == other && other.anchoredPosition.y == 40 &&
                scroll.movementType == ScrollRect.MovementType.Elastic &&
                (sameScroll || scroll.content == original && original.gameObject.activeSelf),
                $"Restore exactly the selected native roster (shared={sameScroll}, nativeFirst={nativeFirst})");
            listener.RemoveListener(switchList);
            other.gameObject.SetActive(false);
            area.gameObject.SetActive(true);
            original.gameObject.SetActive(true);
            scroll.content = original;
        }
        Console.WriteLine("PASS synchronous native selection before/after callback, shared and separate ScrollRects");
        scroll.content = null!;
        Check(HiringTabs.Attach(tab, Select) == null && Visible().Length == 8 && layout.enabled,
            "Missing roster leaves stock hiring intact");
        Console.WriteLine("PASS native tab switching, actual scroll replacement, resize, no duplicates and cleanup");
    }
}
