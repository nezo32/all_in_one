using System;
using System.Collections.Generic;

namespace AllInOne.Core.Employees;

public enum StockArea { Shelf, Warehouse, Unloading, Transit }

/// <summary>All quantities are pieces, except rack capacity and supplier prices, which refer to boxes.</summary>
public sealed class ProductStock
{
    private readonly long[] counts;

    public int ProductId { get; }
    public int RackSlots { get; internal set; }
    public int UnitsPerBox { get; }
    public long BoxPrice { get; }
    public long Target => (long)RackSlots * UnitsPerBox;
    public long Total => checked(counts[0] + counts[1] + counts[2] + counts[3]);

    public ProductStock(int productId, int rackSlots, int unitsPerBox, long boxPrice,
        long shelf = 0, long warehouse = 0, long unloading = 0, long transit = 0)
    {
        if (productId < 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (rackSlots < 0) throw new ArgumentOutOfRangeException(nameof(rackSlots));
        if (unitsPerBox <= 0) throw new ArgumentOutOfRangeException(nameof(unitsPerBox));
        if (boxPrice <= 0) throw new ArgumentOutOfRangeException(nameof(boxPrice));
        if (shelf < 0) throw new ArgumentOutOfRangeException(nameof(shelf));
        if (warehouse < 0) throw new ArgumentOutOfRangeException(nameof(warehouse));
        if (unloading < 0) throw new ArgumentOutOfRangeException(nameof(unloading));
        if (transit < 0) throw new ArgumentOutOfRangeException(nameof(transit));
        ProductId = productId;
        RackSlots = rackSlots;
        UnitsPerBox = unitsPerBox;
        BoxPrice = boxPrice;
        counts = new[] { shelf, warehouse, unloading, transit };
        _ = Total;
    }

    public long this[StockArea area] => (uint)area < counts.Length
        ? counts[(int)area]
        : throw new ArgumentOutOfRangeException(nameof(area));

    internal void Adjust(StockArea area, long delta) => counts[(int)area] += delta;
}

/// <summary>
/// One host ledger shared by both workers. Supply complete observations including accepted orders
/// in transit. Do not replace or move stock inside an employee confirmation callback.
/// </summary>
public sealed class EmployeeStock
{
    private readonly SortedDictionary<int, ProductStock> products = new();
    private readonly HashSet<string> moves = new(StringComparer.Ordinal);

    public IEnumerable<ProductStock> Products => products.Values;
    public ProductStock this[int productId] => products[productId];

    public void Set(ProductStock product)
    {
        if (product == null) throw new ArgumentNullException(nameof(product));
        products[product.ProductId] = product;
    }

    public void SetRackSlots(int productId, int slots)
    {
        if (slots < 0) throw new ArgumentOutOfRangeException(nameof(slots));
        products[productId].RackSlots = slots;
    }

    // A movement ID identifies one leg of the journey, not an entire box.
    public bool TryMove(string movementId, int productId, StockArea from, StockArea to, int units)
    {
        if (string.IsNullOrWhiteSpace(movementId)) throw new ArgumentException(nameof(movementId));
        if (units <= 0) throw new ArgumentOutOfRangeException(nameof(units));
        if (from == to || !products.TryGetValue(productId, out var product)) return false;
        _ = product[to];
        if (product[from] < units || !moves.Add(movementId)) return false;
        product.Adjust(from, -units);
        product.Adjust(to, units);
        return true;
    }

    internal long Available(int productId, StockArea area) =>
        products.TryGetValue(productId, out var product) ? product[area] : 0;
}
