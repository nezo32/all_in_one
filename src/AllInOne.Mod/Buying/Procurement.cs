using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.Buying;

internal readonly record struct ShippingRate(int First, int Last, long Fee);

internal sealed class Procurement
{
    private readonly EmployeeRoster roster;
    private readonly StaffFunds funds;
    private bool scanning;

    public bool Uncertain => funds.Uncertain;

    public Procurement(EmployeeRoster roster)
    {
        this.roster = roster;
        funds = new StaffFunds(roster.Ledger);
    }

    public static long Cents(float value) => StaffFunds.Cents(value);

    // Snapshot observed stock, including loose boxes in transit. Buyer records
    // incoming units in this private copy only. Never mutate the next scan's input.
    public bool TryOrder(SessionSnapshot state, int day, long balance, int street,
        IEnumerable<ProductStock> products, List<ShippingRate> rates, Func<PurchaseOrder, bool> submit)
    {
        if (scanning || Uncertain || !state.Roster.BuyerHired ||
            !new OrderLimits(state.OrderLimit, state.UnloadingLimit).AllowsZone(street)) return false;
        scanning = true;
        try
        {
            var stock = new EmployeeStock();
            var seen = new HashSet<int>();
            foreach (var product in products)
            {
                if (!seen.Add(product.ProductId)) return false;
                stock.Set(new ProductStock(product.ProductId, product.RackSlots, product.UnitsPerBox, product.BoxPrice,
                    product[StockArea.Shelf], product[StockArea.Warehouse], product[StockArea.Unloading],
                    product[StockArea.Transit]));
            }
            return Quote(new Buyer(roster, stock), state, day, balance, rates, submit);
        }
        finally { scanning = false; }
    }

    private static bool Quote(Buyer buyer, SessionSnapshot state, int day, long balance,
        List<ShippingRate> rates, Func<PurchaseOrder, bool> submit)
    {
        // Work down from the largest tier. The fee affects the affordable
        // quantity, so reject quotes that fall below that tier's lower bound.
        rates.Sort((a, b) => b.Last.CompareTo(a.Last));
        string id = Guid.NewGuid().ToString("N");
        foreach (var rate in rates)
        {
            int maximum = state.OrderLimit == 0 ? rate.Last : Math.Min(rate.Last, state.OrderLimit);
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
        return funds.TryDebit(order.Cost, balance, withdraw, order.OrderId, reserve, before, deliverAndCheck);
    }
}
