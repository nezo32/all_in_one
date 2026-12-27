using System;
using AllInOne.Core.Session;

namespace AllInOne.Mod.UI;

// Unity can dispatch Submit/Cancel before or after the mod's frame callback.
// Keep the guard across redraws and reject events from an invalidated room.
internal sealed class PanelInput
{
    private Guid? session;
    private long? version;
    private int drawn, used = -1, cancelled = -1;
    private bool valid, deferredSupplyFocus;

    public void Bind(SessionSnapshot? state, int frame)
    {
        if (session != state?.SessionId || state is not { SupplyReview: > 0 }) deferredSupplyFocus = false;
        session = state?.SessionId;
        version = state?.Version;
        valid = true;
        drawn = frame;
    }

    public void Reset() => valid = deferredSupplyFocus = false;

    // A user selection, even one that disappears before the next redraw,
    // supersedes a pending return to the embedded review button.
    public void ObserveFocus(PanelFocus? focus)
    {
        if (focus is not { Index: null, Foreign: false }) deferredSupplyFocus = false;
    }

    public bool RestoreSupplyFocus(PanelFocus previous, bool wasReviewing, bool reviewing, bool refreshing)
    {
        bool restore = !previous.Foreign && (previous.Index.HasValue ? wasReviewing != reviewing : deferredSupplyFocus);
        deferredSupplyFocus = restore && !reviewing && refreshing;
        // Claim the redraw even while disabled so ordinary Tab fallback
        // cannot advance to an unrelated control.
        return restore;
    }

    public bool Current(SessionSnapshot? state) =>
        valid && session == state?.SessionId && version == state?.Version;

    public bool TryActivate(SessionSnapshot? state, int frame) =>
        frame != drawn && Current(state) && TryUse(frame);

    public bool Used(int frame) => frame == used;
    public bool Cancelled(int frame) => frame == cancelled;

    public bool TryCancel(int frame)
    {
        if (!TryUse(frame)) return false;
        cancelled = frame;
        return true;
    }

    public bool TryUse(int frame)
    {
        if (Used(frame)) return false;
        used = frame;
        return true;
    }
}

// An empty selection may enter our rows with Tab. A native control always
// retains its own keys, including Escape in an unrelated text field.
internal readonly record struct PanelFocus(int? Index, bool Foreign = false)
{
    public bool CanTab(bool open, bool embedded) => !Foreign && (open || embedded);
    public bool CanCancel(bool open, bool confirming) => !Foreign && (open || (confirming && Index.HasValue));

    public int? AfterRedraw(bool wasConfirming, bool confirming, int row)
    {
        if (Foreign) return null;
        if (confirming && !wasConfirming) return 0; // Cancel is always first.
        if (Index == null) return null;
        return wasConfirming && !confirming ? row : Index;
    }

    public int? Next(int count, bool reverse, Func<int, bool> enabled)
    {
        if (Foreign) return null;
        int current = Index ?? (reverse ? 0 : -1);
        for (int i = 1; i <= count; ++i)
        {
            int target = (count + current + (reverse ? -i : i)) % count;
            if (enabled(target)) return target;
        }
        return null;
    }
}

internal readonly record struct PanelNotices(bool HasSnapshot, string? Notice, int? Order)
{
    public string? Shop => Notice ?? (HasSnapshot ? null : "Синхронизация… Проверьте, что у всех одна версия мода.");
    public string? Review => Order is int id ? $"Заказ №{id}. Вручную сверьте пакет и статус доставки." : null;
    public int ShopHeight => Shop == null ? 0 : 48;
    public int Height => ShopHeight + (Order.HasValue ? 48 : 0);
}

// Keep the second click outside the entire original hit area, including when
// the inline status footer appears while waiting for the host.
internal readonly record struct SupplyLayout(float Width, float Height, bool Compact)
{
    public float Inset => Compact ? 4 : 8;
    public float FirstWidth => Compact ? 166 : 180;
    public float ConfirmWidth => Compact ? 124 : 152;
    public float ConfirmX => Width - Inset - ConfirmWidth;
    public float FirstX => ConfirmX - 8 - FirstWidth;
    public float TextWidth => FirstX - Inset - 8;
    public float ButtonHeight => Compact ? Height - 2 : 46;
    public float ButtonTop => (Height - ButtonHeight) / 2;
}

internal static class PanelLayout
{
    public const float DraftInset = 68;
    public const float ExpandedHeight = 276;

    public static float Scroll(float offset, float viewport, float extent, float top, float height,
        float? draft)
    {
        // Expand the entire edited row, including the heading and feedback below the field.
        if (draft is { } y && top >= y && top < y - DraftInset + ExpandedHeight)
        {
            top = y - DraftInset;
            height = ExpandedHeight;
        }
        float first = top - 12, last = top + height + 12;
        return Math.Clamp(Math.Clamp(offset, last - viewport, first), 0, Math.Max(0, extent - viewport));
    }
}
