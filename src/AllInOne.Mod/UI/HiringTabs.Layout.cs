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
            Restore("HiringTabs.ClearNativeSelection", ClearNativeSelection);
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

    private float FitCaptions(HiringLayout layout, float[] widths, out float minimum)
    {
        minimum = HiringLayout.FallbackScale;
        try
        {
            for (int i = 0; i < captions.Count; i++)
            {
                float width = captions[i].preferredWidth;
                if (!float.IsFinite(width) || width < fontSize || width > layout.Width) break;
                widths[i] = width;
            }
        }
        catch (Exception error)
        {
            report?.Invoke($"Hiring tabs fallback at TMP.preferredWidth ({error.GetType().Name}).");
            return layout.Fallback(widths);
        }
        bool complete = widths[^1] > 0;
        float scale = complete ? layout.Fit(widths) : 0;
        if (scale > 0)
        {
            minimum = HiringLayout.MinimumScale;
            return scale;
        }
        report?.Invoke("Hiring tabs fallback at TMP.preferredWidth (invalid metrics).");
        // Wider fonts may need a smaller common size. Unavailable or implausible
        // metrics must never send an otherwise usable strip back to eight tabs.
        if (complete && (scale = layout.Fit(widths, minimum)) > 0) return scale;
        return layout.Fallback(widths);
    }

    private bool Reflow()
    {
        if (!Measure(out var layout, out float left)) return false;
        if (Matches(layout, left)) return true;

        // Never base the next measurement on a previous auto-sized result.
        for (int i = 0; i < captions.Count; i++)
        {
            if (preserveStyle.Contains(i)) continue;
            var text = captions[i];
            Optional("TMP.enableAutoSizing", () => text.enableAutoSizing = false);
            Optional("TMP.fontSize", () => text.fontSize = fontSize);
        }
        var widths = new float[captions.Count];
        float fitted = fontSize * FitCaptions(layout, widths, out float minimum);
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
            if (!preserveStyle.Contains(i))
            {
                Optional("TMP.fontSizeMax", () => text.fontSizeMax = fitted);
                Optional("TMP.fontSize", () => text.fontSize = fitted);
                Optional("TMP.fontSizeMin", () => text.fontSizeMin = fontSize * minimum);
                Optional("TMP.enableAutoSizing", () => text.enableAutoSizing = true);
            }
            var label = text.GetComponent<RectTransform>();
            if (!label || label == rect || label.parent != rect) continue;
            // Stock stretched captions already have 2-unit TMP side margins.
            // Count that inset once, without altering the original material or margins.
            Vector4 margin = default;
            Optional("TMP.margin", () => margin = text.margin);
            float inset = Math.Max(0, 2 - margin.x);
            label.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width - inset - Math.Max(0, 2 - margin.z));
            label.localPosition = new Vector3(rect.rect.xMin + inset - label.rect.xMin,
                label.localPosition.y, label.localPosition.z);
        }
        placed = layout;
        placedLeft = left;
        return true;
    }
}
