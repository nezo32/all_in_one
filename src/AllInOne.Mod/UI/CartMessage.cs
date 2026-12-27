using System;
using AllInOne.Core;

namespace AllInOne.Mod.UI;

internal static class CartMessage
{
    public static string? Explain(OrderLimits limits, int products, Func<int?> readStreet)
    {
        if (products <= 0) return null;
        if (!limits.AllowsOrder(products))
            return $"Ящиков в заказе · {products}. Максимум · {limits.OrderLimit}.";
        if (limits.ZoneLimit == 0) return null;
        int? waiting;
        try { waiting = readStreet(); }
        catch (Exception) { waiting = null; } // Retry on the next poll, like a missing singleton.
        if (waiting == null) return "Заказ недоступен. Ждём данные о выгрузке.";
        return limits.AllowsZone(waiting.Value) ? null :
            $"На выгрузке · {waiting}. Для заказа оставьте меньше {limits.ZoneLimit}.";
    }
}
