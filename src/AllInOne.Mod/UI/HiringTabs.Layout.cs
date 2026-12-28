extern alias unity;

using System;
using System.Collections.Generic;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;

namespace AllInOne.Mod.UI;

internal sealed partial class HiringTabs
{
    private const float Epsilon = .01f;
    private readonly List<TMP_Text> captions = new();
    private readonly List<(RectTransform Rect, Vector2 Size, Vector2 Position)> labelRects = new();
    private float height, gap, leftInset, rightInset, topInset, placedLeft, fontSize;
    private HiringLayout placed;
    private Rect stripBounds;

    public bool Current => Attached && Measure(out var layout, out float left) && Matches(layout, left);

    public bool RefreshLayout()
    {
        if (!Attached || !Reflow()) return false;
        // A native refresh can repaint or reactivate its last selection. Only
        // enforce our view while the current index and scroll content match.
        if (Role.HasValue)
        {
            if (roster.gameObject.activeSelf) roster.gameObject.SetActive(false);
            if (reenabled && !reenabled!.interactable && tab.Available(nativeIndex))
                reenabled.interactable = true;
            ClearNativeSelection();
        }
        return true;
    }

    private bool Matches(HiringLayout layout, float left) => strip.rect == stripBounds &&
        Math.Abs(placed.Width - layout.Width) < Epsilon && Math.Abs(left - placedLeft) < Epsilon;

    // Stay in the original hit-tested row even if a taller parent could show more.
    // A mask on the strip itself clips input too, including any RectMask2D padding.
    private bool Measure(out HiringLayout layout, out float start)
    {
        layout = default;
        start = 0;
        var bounds = strip.rect;
        float left = bounds.xMin + leftInset, right = bounds.xMax - rightInset;
        float top = bounds.yMax - topInset;
        bool Intersect(RectTransform mask, Vector4 padding = default)
        {
            var rect = mask.rect;
            var a = strip.InverseTransformPoint(mask.TransformPoint(
                new Vector3(rect.xMin + padding.x, rect.yMax - padding.w, 0)));
            var b = strip.InverseTransformPoint(mask.TransformPoint(
                new Vector3(rect.xMax - padding.z, rect.yMin + padding.y, 0)));
            left = Math.Max(left, a.x);
            right = Math.Min(right, b.x);
            return a.y + Epsilon >= top && b.y <= top - height + Epsilon;
        }
        foreach (var mask in strip.GetComponentsInParent<RectMask2D>())
            if (mask.isActiveAndEnabled && !Intersect(mask.GetComponent<RectTransform>(), mask.padding)) return false;
        foreach (var mask in strip.GetComponentsInParent<Mask>())
            if (mask.isActiveAndEnabled && !Intersect(mask.GetComponent<RectTransform>())) return false;

        // Even with scrolling, the tallest action and both focus margins must fit.
        var window = viewport.rect;
        if (window.width <= 0 || window.height + Epsilon < 58 * HiringLayout.CardScale(window.width) + 24)
            return false;
        start = left;
        layout = new HiringLayout(right - left, height, gap, buttons.Count);
        return layout.CellWidth >= height;
    }

    private bool Reflow()
    {
        if (!Measure(out var layout, out float left)) return false;
        if (Matches(layout, left)) return true;

        // Never base the next measurement on a previous auto-sized result.
        var widths = new float[captions.Count];
        for (int i = 0; i < captions.Count; i++)
        {
            var text = captions[i];
            text.enableAutoSizing = false;
            text.fontSize = fontSize;
            float preferred = text.preferredWidth;
            widths[i] = preferred > 0 && float.IsFinite(preferred) ? preferred : height;
        }
        float fitted = fontSize * layout.Fit(widths);
        if (fitted <= 0) return false;
        stripBounds = strip.rect;
        float x = left, top = stripBounds.yMax - topInset;
        for (int i = 0; i < captions.Count; i++)
        {
            var rect = i < buttons.Count ? buttons[i].Rect : added[i - buttons.Count].Rect;
            float width = widths[i];
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            rect.localPosition = new Vector3(x - rect.rect.xMin, top - rect.rect.yMax, rect.localPosition.z);
            x += width + gap;
            var text = captions[i];
            text.fontSize = text.fontSizeMax = fitted;
            text.fontSizeMin = fontSize * HiringLayout.MinimumScale;
            text.enableAutoSizing = true;
            var label = text.GetComponent<RectTransform>();
            if (!label || label == rect || label.parent != rect) continue;
            label.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width - 4);
            label.localPosition = new Vector3(rect.rect.xMin + 2 - label.rect.xMin,
                label.localPosition.y, label.localPosition.z);
        }
        placed = layout;
        placedLeft = left;
        return true;
    }
}
