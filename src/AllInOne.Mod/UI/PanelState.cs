using System;
using AllInOne.Core.Session;

namespace AllInOne.Mod.UI;

// Unity can dispatch Submit/Cancel before or after the mod's frame callback.
// Keep the guard across redraws and reject events from an invalidated room.
internal sealed class PanelInput
{
    private Guid? session;
    private long? version;
    private int drawn, used = -1;
    private bool valid;

    public void Bind(SessionSnapshot? state, int frame)
    {
        session = state?.SessionId;
        version = state?.Version;
        valid = true;
        drawn = frame;
    }

    public void Reset() => valid = false;
    public bool Current(SessionSnapshot? state) =>
        valid && session == state?.SessionId && version == state?.Version;

    public bool TryActivate(SessionSnapshot? state, int frame) =>
        frame != drawn && Current(state) && TryUse(frame);

    public bool Used(int frame) => frame == used;

    public bool TryUse(int frame)
    {
        if (Used(frame)) return false;
        used = frame;
        return true;
    }
}

internal readonly record struct PanelNotices(bool HasSnapshot, string? Notice, int? Order)
{
    public string? Shop => Notice ?? (HasSnapshot ? null : "Синхронизация… Проверьте, что у всех одна версия мода.");
    public string? Review => Order is int id ? $"Заказ №{id}. Вручную сверьте пакет и статус доставки." : null;
    public int ShopHeight => Shop == null ? 0 : 48;
    public int Height => ShopHeight + (Order.HasValue ? 48 : 0);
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
