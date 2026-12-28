using System;
using System.Linq;
using System.Threading;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using __Project__.Scripts.Computer.Management.Hiring_Tab;
using static HiringScene;

internal sealed partial class HiringPointerTests
{
    // RC9 screenshot at 1438 x 966, native x=[42,1406), y=[160,220).
    private static readonly Rect Rc9Band = new(42, -220, 1364, 60);
    // Estimates from the Russian captions at the reference size, independent of
    // the fallback tab weights. This is not a substitute for rendering in TMP.
    private static readonly float[] RussianWidths = [161, 178, 98, 191, 127, 98, 141, 95, 141, 128];

    private enum Fault
    {
        None, ReadSprite, WriteSprite, Multiplier, Material, Measure,
        Zero, Negative, NaN, Infinity, Overflow, BelowMinimum
    }

    private float RussianWidth(TMP_Text label, Fault fault) =>
        RussianWidths[Array.IndexOf(Titles, label.text)] * (label.fontSize / (LocalUnits ? 28 : 30)) *
        (fault == Fault.BelowMinimum ? 1.15f : 1);

    private float Measure(TMP_Text label, Fault fault)
    {
        // A single broken metric on the last caption must not spoil the row.
        if (label.text == Titles[^1])
            switch (fault)
            {
                case Fault.Measure: throw new Il2CppException(nameof(label.preferredWidth));
                case Fault.Zero: return 0;
                case Fault.Negative: return -1;
                case Fault.NaN: return float.NaN;
                case Fault.Infinity: return float.PositiveInfinity;
                case Fault.Overflow: return float.MaxValue;
            }
        return RussianWidth(label, fault);
    }

    private void PrepareRussian(HiringScene scene, HiringTab hiring, bool client, Fault fault)
    {
        hiring.m_CurrentIndex = 0;
        Prepare(scene, hiring, client ? Image.Type.Simple : Image.Type.Sliced);
        var stock = (Image)hiring.m_TabBackgrounds[0];
        // Assigning zero to a fresh Image must not require texture access.
        stock.sprite!.RejectAlphaThreshold = true;
        stock.sprite.RejectCopy = fault == Fault.WriteSprite;
        stock.RejectSpriteRead = fault == Fault.ReadSprite;
        stock.RejectMultiplierRead = fault == Fault.Multiplier;
        var font = new TMP_FontAsset { Measure = label => Measure(label, fault) };
        foreach (var label in hiring.m_TabLabels) label.font = font;
        hiring.m_TabLabels[0].RejectMaterialRead = fault == Fault.Material;
        string? detail = fault switch
        {
            Fault.None => null,
            Fault.ReadSprite or Fault.WriteSprite => "Image.sprite (Il2CppException)",
            Fault.Multiplier => "Image.pixelsPerUnitMultiplier (Il2CppException)",
            Fault.Material => "TMP.fontSharedMaterial (Il2CppException)",
            Fault.Measure => "TMP.preferredWidth (Il2CppException)",
            _ => "TMP.preferredWidth (invalid metrics)"
        };
        if (detail != null) scene.ExpectedDiagnostic = $"Shop panel: Hiring tabs fallback at {detail}.";
    }

    private void CheckRecoveredStyle(Fault fault)
    {
        var stock = (Image)tab.m_TabBackgrounds[0];
        foreach (var title in Titles.Skip(8))
        {
            var button = ui.Find(title);
            var background = (Image)button.targetGraphic;
            Check(background.raycastTarget && background.alphaHitTestMinimumThreshold == 0 &&
                button.onClick.Count == 1 && button.IsInteractable(), "Broken fallback surface for " + title);
            if (fault == Fault.Multiplier)
                Check(background.sprite == stock.sprite && background.type == stock.type &&
                    background.material == stock.material, "Multiplier failure discarded the native background");
        }
    }

    private void CheckRussianCaption(TMP_Text label, float common, Fault fault)
    {
        // Check even unreadable metrics against the independent width estimates.
        float available = label.rectTransform.rect.width - label.margin.x - label.margin.z;
        float needed = RussianWidth(label, fault);
        float smallest = needed * label.fontSizeMin / common;
        Check(label.textWrappingMode == TextWrappingModes.NoWrap && label.fontSize == common &&
            common <= (LocalUnits ? 14 : 30) && common >= (LocalUnits ? 11.2f : fault == Fault.BelowMinimum ? 18 : 24) &&
            label.enableAutoSizing && label.fontSizeMax == common && label.fontSizeMin > 0 &&
            label.fontSizeMin <= common && smallest <= available + .01f && needed <= available + .01f,
            $"Clipped or inconsistent {label.text} ({fault}): need {needed}, min {smallest}, " +
            $"available {available}, size {label.fontSize} [{label.fontSizeMin}, {label.fontSizeMax}]");
    }

    private static void CheckCompatibility()
    {
        foreach (bool client in new[] { false, true })
        foreach (var fault in Enum.GetValues<Fault>())
        {
            var test = new HiringPointerTests { Band = Rc9Band };
            using var scene = new HiringScene(client, prepare: (ui, tab) =>
                test.PrepareRussian(ui, tab, client, fault));
            if (client) scene.Sync();
            Check(scene.Active<Button>().Count() == 10 && !scene.Has(PanelView.NoHiringSpace),
                $"Invalid tab count after {fault}");
            test.Sweep(1438, 966, fault);
            Check(scene.Diagnostics.Count(x => x == Attached) == 1 &&
                scene.Diagnostics.Count == (scene.ExpectedDiagnostic == null ? 1 : 2) &&
                (scene.ExpectedDiagnostic == null || scene.Diagnostics.Contains(scene.ExpectedDiagnostic)),
                $"Wrong or repeated diagnostic ({fault}): " + string.Join(" | ", scene.Diagnostics));
            Check(scene.Find("Мороженщик").transform.rect.width > scene.Find("Курьер").transform.rect.width &&
                scene.Find("Консультант").transform.rect.width > scene.Find("Пекарь").transform.rect.width,
                "Fallback lost relative Cyrillic caption widths");
            Console.WriteLine($"PASS Russian row, unreadable sprite, {fault}, client={client}. " +
                string.Join(" | ", scene.Diagnostics));
        }
        CheckInterruptedAttach();
        CheckTargetOnly();
        CheckNarrowMask();
    }

    private static void CheckTargetOnly()
    {
        // A Sliced targetGraphic can be the only stock background reference.
        // The copied sprite represents the non-readable DXT5 asset from RC9.
        foreach (bool client in new[] { false, true })
        foreach (float width in new[] { 686.16f, 636.16f })
        foreach (var fault in new[] { Fault.None, Fault.Zero, Fault.Measure })
        {
            var test = new HiringPointerTests { Band = new Rect(21, -110, width, 30) };
            using var scene = new HiringScene(client, prepare: (ui, tab) =>
            {
                test.PrepareRussian(ui, tab, false, fault);
                ui.Strip.sizeDelta = new(width, 33.11f);
                for (int i = 0; i < 8; i++)
                {
                    var button = tab.m_TabButtons[i];
                    button.transition = Selectable.Transition.None;
                    var image = button.GetComponent<Image>();
                    var old = (Image)tab.m_TabBackgrounds[i];
                    image.sprite = old.sprite;
                    image.material = old.material;
                    image.type = Image.Type.Sliced;
                    image.pixelsPerUnitMultiplier = 25;
                    image.raycastTarget = true;
                    old.gameObject.SetActive(false);
                    button.targetGraphic = i is 0 or 7 ? image : tab.m_TabButtons[0].targetGraphic;
                    var label = tab.m_TabLabels[i];
                    label.transform.anchorMin = Vector2.zero;
                    label.transform.anchorMax = new(1, 1);
                    label.transform.pivot = new(.5f, .5f);
                    label.transform.sizeDelta = label.transform.anchoredPosition = Vector2.zero;
                    label.enableAutoSizing = label.raycastTarget = true;
                    label.margin = new(2, 2, 2, 2);
                    label.alignment = TextAlignmentOptions.Center;
                    label.fontSizeMin = 12;
                    label.fontSizeMax = 14;
                    label.fontSize = i is 1 or 3 or 6 ? 12 : 14;
                }
                tab.m_TabColorStates = [];
                tab.m_TabBackgrounds = [];
                tab.m_TabLabels = [];
                tab.PaintTabStrip();
            });
            if (client) scene.Sync();
            Check(scene.Active<Button>().Count() == 10, $"Missing tabs at {width} ({fault})");
            test.Sweep(1438, 966, fault);
            Check(scene.Diagnostics.Count(line => line == Attached) == 1 &&
                scene.Diagnostics.Count == (fault == Fault.None ? 1 : 2),
                "Missing or repeated targetGraphic diagnostic");
            scene.Interaction.CurrentComputer = null!;
            scene.Frame();
            for (int i = 0; i < 8; i++)
            {
                var button = test.tab.m_TabButtons[i];
                var label = button.GetComponentInChildren<TMP_Text>();
                Check(label.margin == new Vector4(2, 2, 2, 2) && label.transform.sizeDelta == Vector2.zero &&
                    label.transform.anchoredPosition == Vector2.zero && label.raycastTarget &&
                    label.enableAutoSizing && label.fontSizeMin == 12 && label.fontSizeMax == 14 &&
                    label.fontSize == (i is 1 or 3 or 6 ? 12 : 14) &&
                    button.onClick.Count == 1, "Altered native caption or listener after PC exit");
            }
            Console.WriteLine($"PASS Sliced targetGraphic without cached references (width={width}, {fault}, client={client})");
        }
    }

    private static void CheckNarrowMask()
    {
        var test = new HiringPointerTests { Band = Rc9Band };
        using var scene = new HiringScene(prepare: (ui, tab) => test.PrepareRussian(ui, tab, false, Fault.Zero));
        test.Press(8);
        var mask = scene.Header.GetComponent<RectMask2D>();
        mask.padding = new(300, 0, 300, 0);
        scene.Frame();
        Check(scene.Active<Button>().Count() == 8 && scene.Has(PanelView.NoHiringSpace) &&
            scene.Scroll.content == scene.Original && test.tab.m_TabButtons.All(button => button.onClick.Count == 1),
            "Fallback clipped the longest title or lost stock access on a 764-unit strip");
        mask.padding = default;
        Thread.Sleep(430);
        scene.Frame();
        Check(scene.Active<Button>().Count() == 10 && !scene.Has(PanelView.NoHiringSpace),
            "Failure to recover from a narrow mask");
        test.Press(9);
        test.Press(6);
        Console.WriteLine("PASS fallback and stock roster through mask 1364 -> 764 -> 1364");
    }

    private static void CheckInterruptedAttach()
    {
        foreach (bool opening in new[] { false, true })
        {
            var test = new HiringPointerTests { Band = Rc9Band };
            using var scene = new HiringScene(prepare: (ui, tab) =>
            {
                test.PrepareRussian(ui, tab, false, Fault.None);
                tab.m_Opening = opening;
                if (!opening) ui.Strip.gameObject.RejectChildButton = Titles[^1];
                ui.ExpectedDiagnostic = opening
                    ? "Shop panel: Waiting for the native hiring strip and scroll view."
                    : "Shop panel: Hiring tabs unavailable at Button.AddComponent (Il2CppException).";
            });
            for (int i = 0; i < 2; i++)
            {
                Check(scene.Active<Button>().Count() == 8 && !scene.Has(PanelView.NoHiringSpace) &&
                    scene.Scroll.content == scene.Original && scene.Strip.GetComponent<LayoutGroup>().enabled &&
                    test.tab.m_TabButtons.All(button => button.onClick.Count == 1) &&
                    test.tab.m_TabLabels.All(label => label.fontSize == 30 &&
                        label.textWrappingMode == TextWrappingModes.Normal),
                    "Partial tab, listener or native layout leaked from interrupted attach");
                if (i == 0) { Thread.Sleep(430); scene.Frame(); }
            }
            Check(scene.Diagnostics.Count == 1 && scene.Diagnostics[0] == scene.ExpectedDiagnostic,
                "Missing or repeated diagnostic during attach retry");
            test.tab.m_Opening = false;
            scene.Strip.gameObject.RejectChildButton = null;
            Thread.Sleep(430);
            scene.Frame();
            test.Sweep(1438, 966);
            Check(scene.Diagnostics.Count == 2 && scene.Diagnostics[^1] == Attached,
                "Missing recovery diagnostic after successful retry");
            Console.WriteLine($"PASS native controls restored and automatic retry (opening={opening})");
        }
    }
}
