using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;

namespace AllInOne.Mod.Buying;

internal readonly record struct ShippingRate(int First, int Last, long Fee);

internal sealed class Procurement
{
    private readonly EmployeeStock stock = new();
    private readonly Buyer buyer;

    public bool Uncertain { get; private set; }

    public Procurement(EmployeeRoster roster) => buyer = new Buyer(roster, stock);

    public static long Cents(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        return checked((long)Math.Round(value * 100d, MidpointRounding.AwayFromZero));
    }

    // Replace observations, including boxes in transit. Keep the same Buyer
    // across scans and rehires so the day's expenditure is never reset by them.
    public bool TryOrder(SessionSnapshot state, int day, long balance, int street,
        IEnumerable<ProductStock> products, List<ShippingRate> rates, Func<PurchaseOrder, bool> submit)
    {
        var limits = new OrderLimits(state.OrderLimit, state.UnloadingLimit);
        if (Uncertain || !state.Roster.BuyerHired || !limits.AllowsZone(street)) return false;
        foreach (var old in stock.Products) stock.SetRackSlots(old.ProductId, 0);
        foreach (var product in products) stock.Set(product);

        // Work down from the largest tier. The fee affects the affordable
        // quantity, so reject quotes that fall below that tier's lower bound.
        rates.Sort((a, b) => b.Last.CompareTo(a.Last));
        string id = Guid.NewGuid().ToString("N");
        foreach (var rate in rates)
        {
            int maximum = limits.OrderLimit == 0 ? rate.Last : Math.Min(rate.Last, limits.OrderLimit);
            if (maximum <= 0 || maximum < rate.First) continue;
            bool attempted = false;
            bool placed = buyer.TryPurchase(id, day, balance, state.DailyBudget, state.MinimumBalance,
                order =>
                {
                    if (order.Boxes < rate.First) return false;
                    attempted = true;
                    return submit(order);
                }, maximum, rate.Fee);
            if (attempted) return placed;
        }
        return false;
    }

    // A partial delivery, an ambiguous debit or a thrown native call cannot be
    // retried safely. Arm the guard before the first mutation, including reentry.
    public bool Settle(PurchaseOrder order, long reserve, float before, Func<float> balance,
        Func<bool> deliverAndCheck, Action<float> withdraw)
    {
        if (Uncertain || !float.IsFinite(before) || before != balance()) return false;
        float amount = (float)(order.Cost / 100d);
        float expected = before - amount;
        if (expected >= before || expected < 0 || Cents(expected) < reserve ||
            Cents(before) - Cents(expected) != order.Cost || Cents(amount) != order.Cost) return false;
        Uncertain = true;
        if (!deliverAndCheck()) return false;
        float after = balance();
        if (after == before)
        {
            withdraw(amount);
            after = balance();
        }
        if (!float.IsFinite(after) || Cents(after) != Cents(expected)) return false;
        Uncertain = false;
        return true;
    }
}
