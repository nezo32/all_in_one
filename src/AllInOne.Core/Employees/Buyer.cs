using System;
using System.Collections.Generic;

namespace AllInOne.Core.Employees;

public readonly struct PurchaseLine
{
    public int ProductId { get; }
    public int Boxes { get; }
    public long Units { get; }
    public long Cost { get; }

    internal PurchaseLine(ProductStock product, int boxes)
    {
        ProductId = product.ProductId;
        Boxes = boxes;
        Units = (long)boxes * product.UnitsPerBox;
        Cost = checked(boxes * product.BoxPrice);
    }
}

public sealed class PurchaseOrder
{
    public string OrderId { get; }
    public IReadOnlyList<PurchaseLine> Lines { get; }
    public int Boxes { get; }
    public long Cost { get; }

    internal PurchaseOrder(string orderId, List<PurchaseLine> lines, int boxes, long cost)
    {
        OrderId = orderId;
        Lines = lines.AsReadOnly();
        Boxes = boxes;
        Cost = cost;
    }
}

public sealed class Buyer
{
    private readonly EmployeeRoster roster;
    private readonly EmployeeStock stock;
    public int? Day => roster.Ledger.Day;
    public long SpentToday => roster.Ledger.Spent;

    public Buyer(EmployeeRoster roster, EmployeeStock stock)
    {
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.stock = stock ?? throw new ArgumentNullException(nameof(stock));
    }

    /// <summary>
    /// Quote in minor currency units. The host checks unloading capacity and submits a single
    /// order in placeOrder. Return true only after accepting its exact total, including fees.
    /// </summary>
    public bool TryPurchase(string orderId, int day, long balance, long dailyBudget, long reserve,
        Func<PurchaseOrder, bool> placeOrder, int? maxBoxes = null, long deliveryFee = 0)
    {
        if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException(nameof(orderId));
        if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
        if (dailyBudget < 0) throw new ArgumentOutOfRangeException(nameof(dailyBudget));
        if (reserve < 0) throw new ArgumentOutOfRangeException(nameof(reserve));
        if (maxBoxes < 0) throw new ArgumentOutOfRangeException(nameof(maxBoxes));
        if (deliveryFee < 0) throw new ArgumentOutOfRangeException(nameof(deliveryFee));
        if (placeOrder == null) throw new ArgumentNullException(nameof(placeOrder));
        var ledger = roster.Ledger;
        if (roster.Applying || ledger.Uncertain || day < Day || ledger.Placed.Contains(orderId)) return false;
        if (Day != day)
        {
            ledger.Day = day;
            ledger.Spent = 0;
        }

        if (!roster.IsHired(EmployeeRole.Buyer) || balance <= reserve || SpentToday >= dailyBudget)
            return false;
        long funds = Math.Min(dailyBudget - SpentToday, balance - reserve);
        if (funds <= deliveryFee) return false;

        int limit = maxBoxes ?? int.MaxValue;
        int boxes = 0;
        long cost = deliveryFee;
        var lines = new List<PurchaseLine>();
        // Stable product order decides which shortages get priority when funds are limited.
        foreach (var product in stock.Products)
        {
            if (boxes == limit || cost == funds) break;
            long missing = product.Target - product.Total;
            if (missing <= 0) continue;
            long needed = 1 + (missing - 1) / product.UnitsPerBox;
            long affordable = (funds - cost) / product.BoxPrice;
            int quantity = (int)Math.Min(limit - boxes, Math.Min(needed, affordable));
            if (quantity == 0) continue;
            var line = new PurchaseLine(product, quantity);
            lines.Add(line);
            boxes += quantity;
            cost += line.Cost;
        }

        if (lines.Count == 0) return false;
        var order = new PurchaseOrder(orderId, lines, boxes, cost);
        if (!roster.Confirm(() => placeOrder(order))) return false;

        ledger.Placed.Add(orderId);
        ledger.Spent += cost;
        foreach (var line in lines)
            stock[line.ProductId].Adjust(StockArea.Transit, line.Units);
        return true;
    }
}
