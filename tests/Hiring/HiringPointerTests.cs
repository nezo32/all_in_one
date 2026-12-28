using System;
using System.Linq;
using AllInOne.Mod.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using __Project__.Scripts.Computer.Management.Hiring_Tab;
using static HiringScene;

internal sealed partial class HiringPointerTests
{
    // RC8 screenshot, 1425 x 951. Keep the stock input region independent of any
    // changes the mod makes to the strip, the header mask or the ScrollRect.
    private Rect Band { get; init; } = new(30, -222, 1362, 58);
    private bool LocalUnits => Band.height == 30;
    private float Gap => LocalUnits ? 5 : Band == Rc9Band ? 10.25f : 10;
    private static readonly string[] Titles = ["Кладовщик", "Консультант", "Кассир", "Мороженщик", "Уборщик",
        "Пекарь", "Охранник", "Курьер", "Закупщик", "Сборщик"];
    private HiringScene ui = null!;
    private HiringTab tab = null!;
    private Image listSurface = null!;
    private int nativeClicks;

    private void Prepare(HiringScene scene, HiringTab hiring, Image.Type type)
    {
        ui = scene;
        tab = hiring;
        tab.transform.sizeDelta = LocalUnits ? new(719, 483) : Band == Rc9Band ? new(1438, 966) : new(1425, 951);
        ui.Header.anchoredPosition = new(Band.xMin, Band.yMax);
        ui.Header.sizeDelta = new(Band.width, 144);
        ui.Strip.sizeDelta = new(Band.width, Band.height);
        ui.Scroll.transform.anchoredPosition = new(Band.xMin, Band.yMin - 10);
        // An independent sibling stays put when RC8 pushes the scroll area down.
        listSurface = PanelView.Node(tab.transform, "List surface", Band.xMin, -Band.yMin, Band.width, 600)
            .gameObject.AddComponent<Image>();
        tab.m_NormalTabColor = new(.68f, .84f, .9f);
        tab.m_SelectedTabColor = new(.15f, .41f, .74f);
        tab.m_NormalTabTextColor = new(.16f, .43f, .78f);
        tab.m_SelectedTabTextColor = Color.white;
        var stock = new Sprite();
        var material = new Material();
        var roster = ui.Original.gameObject.AddComponent<TextMeshProUGUI>();
        roster.raycastTarget = false;
        roster.text = "Список " + Titles[tab.m_CurrentIndex];
        if (type == Image.Type.Simple) tab.m_TabColorStates = new ColorState[8];
        float width = (Band.width - 7 * Gap) / 8;
        for (int i = 0; i < 8; i++)
        {
            var control = tab.m_TabButtons[i];
            control.transform.sizeDelta = new(width, Band.height);
            control.transform.anchoredPosition = new(i * (width + Gap), 0);
            control.GetComponent<Image>().sprite = new Sprite(); // Decoy, not m_TabBackgrounds[i].
            var background = (Image)tab.m_TabBackgrounds[i];
            background.sprite = stock;
            background.type = type;
            background.pixelsPerUnitMultiplier = 2.75f;
            background.material = material;
            background.preserveAspect = type == Image.Type.Simple;
            background.fillCenter = type == Image.Type.Sliced;
            if (tab.m_TabColorStates.Length != 0)
                tab.m_TabColorStates[i] = new ColorState { m_Icon = control.GetComponent<Image>(), m_Background = background };
            control.transition = Selectable.Transition.ColorTint;
            control.interactable = true;
            var label = tab.m_TabLabels[i];
            label.fontSize = 30;
            label.transform.sizeDelta = control.transform.sizeDelta;
            // This skin reuses the list, repainting it synchronously on native selection.
            tab.m_Lists[i] = new ListPanel { m_Content = ui.Original };
            int index = i;
            control.onClick.AddListener(new Action(() =>
            {
                nativeClicks++;
                tab.m_CurrentIndex = index;
                tab.PaintTabStrip();
                roster.text = "Список " + Titles[index];
                ui.Scroll.content = ui.Original;
                ui.Original.gameObject.SetActive(true);
            }));
        }
        tab.PaintTabStrip();
    }

    private static bool Contains(Rect rect, Vector3 point, Vector4 padding = default) =>
        point.x >= rect.xMin + padding.x && point.x < rect.xMax - padding.z &&
        point.y >= rect.yMin + padding.y && point.y < rect.yMax - padding.w;

    // Single canvas, no nested sorting overrides. The uppermost raycastable
    // graphic consumes the point, even if it has no Button (e.g. the list).
    private Button? Hit(Vector3 world, bool limitToBand = true)
    {
        if (limitToBand && !Contains(Band, tab.transform.InverseTransformPoint(world))) return null;
        foreach (var graphic in ui.Active<Graphic>().Reverse())
        {
            var rect = graphic.rectTransform;
            if (!graphic.isActiveAndEnabled || !graphic.raycastTarget ||
                !Contains(rect.rect, rect.InverseTransformPoint(world))) continue;
            if (rect.GetComponentsInParent<RectMask2D>().Any(mask => mask.isActiveAndEnabled &&
                !Contains(mask.transform.rect, mask.transform.InverseTransformPoint(world), mask.padding))) continue;
            if (rect.GetComponentsInParent<CanvasGroup>().Any(group => group.enabled && !group.blocksRaycasts))
                continue;
            var button = rect.GetComponentInParent<Button>();
            return button && button.isActiveAndEnabled && button.IsInteractable() ? button : null;
        }
        return null;
    }

    private enum Spot { Center, Left, Right, Top, Bottom }

    private static Vector3 Point(Button button, Spot spot, float margin = 1)
    {
        var image = button.OwnGraphic.rectTransform;
        var r = image.rect;
        float x = spot == Spot.Left ? r.xMin + margin : spot == Spot.Right ? r.xMax - margin : (r.xMin + r.xMax) / 2;
        float y = spot == Spot.Bottom ? r.yMin + 1 : spot == Spot.Top ? r.yMax - 1 : (r.yMin + r.yMax) / 2;
        return image.TransformPoint(new(x, y, 0));
    }

    private void Audit()
    {
        var buttons = Titles.Select(ui.Find).ToArray();
        string[] Missed(bool clipped) => buttons.Where(b => Hit(Point(b, Spot.Center), clipped) != b)
            .Select(b => b.GetComponentInChildren<TMP_Text>().text).ToArray();
        var covered = Missed(false);
        listSurface.raycastTarget = false;
        var outside = Missed(true);
        var clear = Missed(false);
        listSurface.raycastTarget = true;
        var rest = listSurface.rectTransform.anchoredPosition;
        listSurface.rectTransform.anchoredPosition = new(Band.xMin, Band.yMax);
        Check(Missed(false).Length == Titles.Length, "Pointer passed through a foreground panel");
        listSurface.rectTransform.anchoredPosition = rest;
        var stock = (Image)(tab.m_TabBackgrounds.Length > 0
            ? tab.m_TabBackgrounds[0] : tab.m_TabButtons[0].targetGraphic);
        bool Matches(Button button) => button.targetGraphic is Image image &&
            image.sprite == stock.sprite && image.overrideSprite == stock.overrideSprite &&
            image.type == stock.type && image.pixelsPerUnitMultiplier == stock.pixelsPerUnitMultiplier &&
            image.material == stock.material && image.preserveAspect == stock.preserveAspect &&
            image.fillCenter == stock.fillCenter && image.raycastTarget && image.alphaHitTestMinimumThreshold == 0 &&
            button.transition == tab.m_TabButtons[0].transition && button.onClick.Count == 1;
        var added = buttons.Skip(8).Select(b => (Image)b.targetGraphic).ToArray();
        Console.WriteLine($"Pointer misses: clear=[{string.Join(", ", clear)}], band=[{string.Join(", ", outside)}], " +
            $"overlay=[{string.Join(", ", covered)}]. Stock {stock.type}/{stock.pixelsPerUnitMultiplier}, " +
            $"added {string.Join(", ", added.Select(x => $"{x.type}/{x.pixelsPerUnitMultiplier}"))}");
        Check(clear.Length + outside.Length + covered.Length == 0 && buttons.Skip(8).All(Matches),
            "Inaccessible tabs or wrong source graphic, slicing, material or listeners");
    }

    private void Press(int index, Spot spot = Spot.Center, float margin = 1)
    {
        var expected = ui.Find(Titles[index]);
        var point = Point(expected, spot, margin);
        var hit = Hit(point);
        Check(hit == expected, $"Wrong topmost target at {point} for {Titles[index]} ({spot})");
        int before = nativeClicks;
        ui.Frame(_ => hit!.onClick.Click());
        Check(nativeClicks == before + (index < 8 ? 1 : 0), "Missing, cloned or duplicate native callback");
        bool native = index < 8;
        Check(native == ui.Original.gameObject.activeInHierarchy && native == (ui.Scroll.content == ui.Original) &&
            (native ? tab.m_CurrentIndex == index && ui.Has("Список " + Titles[index]) :
                ui.Has(index == 8 ? "Вера" : "Матвей") && ui.Has("Нанять")), $"Wrong roster after {Titles[index]}");
        for (int i = 0; i < Titles.Length; i++)
        {
            var button = ui.Find(Titles[i]);
            var text = button.GetComponentInChildren<TMP_Text>();
            Check(button.OwnGraphic.color == (i == index ? tab.m_SelectedTabColor : tab.m_NormalTabColor) &&
                text.color == (i == index ? tab.m_SelectedTabTextColor : tab.m_NormalTabTextColor) &&
                (i >= tab.m_TabColorStates.Length || tab.m_TabColorStates[i].m_IsSelected == (i == index)),
                $"Wrong selection paint on {Titles[i]} after {Titles[index]}");
        }
    }

    private void Sweep(int width, int height, Fault fault = Fault.None)
    {
        float scale = Math.Min(width / tab.transform.sizeDelta.x, height / tab.transform.sizeDelta.y);
        tab.transform.localScale = new(scale, scale, 1);
        ui.Header.sizeDelta = new(Band.width, height == 720 ? 70 : 144);
        // Also change the usable width in canvas units, so reflow must run.
        int inset = width == 1280 ? 32 : width == 1377 ? 18 : 0;
        ui.Header.GetComponent<RectMask2D>().padding = new(inset, 0, inset, 0);
        ui.Frame();
        if (fault is Fault.ReadSprite or Fault.WriteSprite or Fault.Multiplier) CheckRecoveredStyle(fault);
        else Audit();
        Check(ui.Strip.rect.height == (LocalUnits ? 33.11f : Band.height) && ui.Scroll.transform.offsetMax == Vector2.zero,
            "Changed the native strip or scroll area");
        float right = inset;
        float fontSize = tab.m_TabButtons[0].GetComponentInChildren<TMP_Text>().fontSize;
        var edges = new System.Collections.Generic.List<string>();
        foreach (var title in Titles)
        {
            var button = ui.Find(title);
            var rect = button.transform;
            var label = button.GetComponentInChildren<TMP_Text>();
            if (Band == Rc9Band || LocalUnits) CheckRussianCaption(label, fontSize, fault);
            else Check(label.fontSize == fontSize && fontSize >= 24 && label.textWrappingMode == TextWrappingModes.NoWrap &&
                label.preferredWidth <= label.rectTransform.rect.width + .01f, "Clipped or inconsistent caption " + title);
            float left = rect.localPosition.x + rect.rect.xMin;
            Check(left >= right && rect.rect.height == Band.height && rect.rect.width >= Band.height &&
                rect.rect == button.OwnGraphic.rectTransform.rect &&
                Math.Abs(rect.localPosition.y + rect.rect.yMax) < .01f, "Overlapping or displaced tab " + title);
            if (right > inset)
            {
                Check(Math.Abs(left - right - Gap) < .01f, "Changed native gap");
                Check(Hit(ui.Strip.TransformPoint(new((left + right) / 2, -Band.height / 2, 0))) == null,
                    "A gap activates a tab");
            }
            right = left + rect.rect.width;
            edges.Add($"{Band.xMin + left:F1}–{Band.xMin + right:F1}");
        }
        Check(Math.Abs(right - (Band.width - inset)) < .01f, "Stock strip no longer filled");
        foreach (var spot in Enum.GetValues<Spot>())
            foreach (int index in new[] { 0, 1, 2, 3, 4, 8, 5, 9, 6, 7 }) Press(index, spot);
        if (Band == Rc9Band)
            for (int index = 0; index < Titles.Length; index++)
            {
                Press(index, Spot.Left, 3);
                Press(index, Spot.Right, 3);
            }
        Press(8);
        Press(9);
        Press(9);
        Press(6);
        Check(ui.Original.anchoredPosition.y == 600 && ui.StaffActions.Count == 0 && !ui.Local.Pending.HasValue,
            "Switching professions sent a command or lost native scrolling");
        Console.WriteLine($"PASS {width}x{height} at {scale:F3}: 10 centers, {(Band == Rc9Band ? 60 : 40)} edge clicks, gaps and roster round trip. " +
            $"Canvas font {fontSize:F2}, x [{string.Join(" | ", edges)}]");
    }

    public static void Run()
    {
        CheckCompatibility();
        foreach (bool client in new[] { false, true })
        {
            var test = new HiringPointerTests();
            using var scene = new HiringScene(client, prepare: (ui, tab) =>
                test.Prepare(ui, tab, client ? Image.Type.Simple : Image.Type.Sliced));
            if (client) scene.Sync();
            test.Sweep(1425, 951);
            test.Sweep(1280, 720);
            test.Sweep(1377, 726);
            test.Sweep(1920, 1080);
            test.Press(8);
            var pc = scene.Interaction.CurrentComputer;
            scene.Interaction.CurrentComputer = null!;
            scene.Frame();
            Check(scene.Active<Button>().Count() == 8 && test.tab.m_TabButtons.All(b => b.onClick.Count == 1),
                "Closing left extra buttons or listeners");
            scene.Interaction.CurrentComputer = pc;
            scene.Frame();
            test.Sweep(1425, 951);
            Console.WriteLine($"PASS coordinate-based profession selection, resize and PC reopen (client={client})");
        }
    }
}
