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
    private float height, gap, leftInset, rightInset, topInset, extension, cut, placedLeft;
    private HiringLayout placed;
    private Rect stripBounds;

    public bool Current => Attached && Measure(out var layout, out float left, out float trim) &&
        Matches(layout, left, trim);

    public bool RefreshLayout() => Attached && Reflow();

    private bool Matches(HiringLayout layout, float left, float trim) => strip.rect == stripBounds &&
        placed.SingleRow == layout.SingleRow && Math.Abs(placed.Width - layout.Width) < Epsilon &&
        Math.Abs(left - placedLeft) < Epsilon && Math.Abs(cut - trim) < Epsilon;

    // Work in strip-local units. A mask on the strip itself grows with the strip.
    // A parent mask can change while the game keeps both the tab and roster alive.
    private bool Measure(out HiringLayout layout, out float start, out float trim)
    {
        layout = default;
        start = trim = 0;
        var bounds = strip.rect;
        float left = bounds.xMin + leftInset, right = bounds.xMax - rightInset;
        float top = bounds.yMax - topInset, available = height * 2 + gap;
        bool Intersect(RectTransform mask, Vector4 padding = default)
        {
            if (mask == strip) return true;
            var rect = mask.rect;
            var a = strip.InverseTransformPoint(mask.TransformPoint(
                new Vector3(rect.xMin + padding.x, rect.yMax - padding.w, 0)));
            var b = strip.InverseTransformPoint(mask.TransformPoint(
                new Vector3(rect.xMax - padding.z, rect.yMin + padding.y, 0)));
            left = Math.Max(left, a.x);
            right = Math.Min(right, b.x);
            available = Math.Min(available, top - b.y);
            return a.y + Epsilon >= top;
        }
        foreach (var mask in strip.GetComponentsInParent<RectMask2D>())
            if (mask.isActiveAndEnabled && !Intersect(mask.GetComponent<RectTransform>(), mask.padding)) return false;
        foreach (var mask in strip.GetComponentsInParent<Mask>())
            if (mask.isActiveAndEnabled && !Intersect(mask.GetComponent<RectTransform>())) return false;
        if (available + Epsilon < height || right <= left) return false;

        var a = strip.TransformPoint(new Vector3(left, top, 0));
        var b = strip.TransformPoint(new Vector3(left, top - height - gap, 0));
        float row = area.parent.InverseTransformPoint(a).y - area.parent.InverseTransformPoint(b).y;
        float viewportRow = viewport.InverseTransformPoint(a).y - viewport.InverseTransformPoint(b).y;
        var window = viewport.rect;
        // The tallest action and the margins used by PanelLayout.Scroll must remain reachable.
        float minimum = 58 * HiringLayout.CardScale(window.width) + 24;
        // The current viewport may already have lost a row to our own layout.
        // Test the one-row fallback at its restored height, in viewport units.
        float restored = window.height + (cut > 0 && row > 0 ? cut * viewportRow / row : 0);
        if (window.width <= 0 || restored + Epsilon < minimum) return false;
        bool single = available + Epsilon < 2 * height + gap || area.IsChildOf(strip) ||
            row <= 0 || area.rect.height + cut < 3 * row ||
            restored + Epsilon < minimum + viewportRow;
        start = left;
        trim = single ? 0 : row;
        layout = new HiringLayout(right - left, height, gap, buttons.Count, single);
        return layout.CellWidth >= height;
    }

    private bool Reflow()
    {
        if (!Measure(out var layout, out float left, out float trim)) return false;
        if (Matches(layout, left, trim)) return true;

        // Allocate a single row by actual TMP widths. Long names get more room,
        // short names keep at least a square hit target. All captions stay on one line.
        float weight = 0;
        float[] widths = layout.SingleRow ? new float[captions.Count] : Array.Empty<float>();
        for (int i = 0; i < widths.Length; i++)
        {
            var text = captions[i];
            float preferred = text ? text.preferredWidth : 0;
            if (preferred <= 0) preferred = layout.CellWidth - 8;
            widths[i] = Math.Max(0, preferred + 8 - height);
            weight += widths[i];
        }
        float spare = layout.Width - gap * (widths.Length - 1) - height * widths.Length;
        float x = left;
        // offsetMin moves only the bottom edge, including for a centered pivot.
        float extra = Math.Max(0, topInset + height + layout.ExtraHeight - (strip.rect.height - extension));
        if (Math.Abs(extra - extension) >= Epsilon)
        {
            strip.offsetMin = originalBottom - new Vector2(0, extra);
            extension = extra;
        }
        if (Math.Abs(cut - trim) >= Epsilon)
        {
            area.offsetMax = originalTop - new Vector2(0, trim);
            cut = trim;
        }
        stripBounds = strip.rect;
        float top = stripBounds.yMax - topInset;
        for (int i = 0; i < captions.Count; i++)
        {
            var rect = i < buttons.Count ? buttons[i].Rect : added[i - buttons.Count].Rect;
            float width = layout.SingleRow && weight > 0 ? height + widths[i] * spare / weight : layout.CellWidth;
            if (!layout.SingleRow) x = left + layout.Left(i);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            rect.localPosition = new Vector3(x - rect.rect.xMin, top - layout.Top(i) - rect.rect.yMax,
                rect.localPosition.z);
            x += width + gap;
            var text = captions[i];
            if (!text) continue;
            text.fontSizeMin = Math.Min(text.fontSizeMin, text.fontSizeMax * (layout.SingleRow ? .6f : .75f));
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
