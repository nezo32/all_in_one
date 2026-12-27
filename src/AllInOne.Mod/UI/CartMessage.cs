using System;
using AllInOne.Core;

namespace AllInOne.Mod.UI;

internal readonly record struct CartMessage(string Text, bool Error = true)
{
    public static CartMessage? Explain(OrderLimits limits, int products, Func<int?> readStreet,
        bool rejected = false)
    {
        if (products < 0) return null;
        int cap = limits.OrderLimit;
        if (!limits.AllowsOrder(products))
            return new($"Ящиков в заказе · {products}. Максимум · {cap}.");
        string? refusal = rejected && cap > 0 ? $"Не добавлено. В заказе {products} из {cap}. " : null;
        if (products > 0 && limits.ZoneLimit > 0)
        {
            int? waiting;
            try { waiting = readStreet(); }
            catch (Exception) { waiting = null; }
            if (waiting == null) return new(refusal + "Заказ недоступен. Ждём данные о выгрузке.");
            if (!limits.AllowsZone(waiting.Value))
                return new(refusal + $"На выгрузке · {waiting}. Для заказа оставьте меньше {limits.ZoneLimit}.");
        }
        if (refusal != null)
            return new(refusal + (cap == products ? "Больше добавить нельзя." : $"Можно добавить {cap - products}."));
        if (cap > 0 && products == cap)
            return new($"В заказе {products} из {cap}. Больше добавить нельзя.", false);
        return null;
    }
}
