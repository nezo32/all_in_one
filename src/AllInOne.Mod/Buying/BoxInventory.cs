using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Buying;

// InventoryManager can still reference a box already visible in a rack or on
// the street. Count one UID in one place, preferring the more specific source.
internal sealed class BoxInventory
{
    private readonly Dictionary<int, (int Product, int Units, StockArea Area)> boxes = new();
    private readonly Dictionary<int, (long Rack, long Street, long Loose)> totals = new();

    public void Observe(int uid, int product, int units, StockArea area)
    {
        if (units < 0 || area == StockArea.Shelf) throw new ArgumentOutOfRangeException();
        if (boxes.TryGetValue(uid, out var previous))
        {
            if (previous.Product != product || previous.Units != units)
                throw new InvalidOperationException("Conflicting box identity.");
            if (previous.Area <= area) return;
            Adjust(product, previous.Area, -units);
        }
        boxes[uid] = (product, units, area);
        Adjust(product, area, units);
    }

    private void Adjust(int product, StockArea area, int units)
    {
        totals.TryGetValue(product, out var count);
        switch (area)
        {
            case StockArea.Warehouse: count.Rack += units; break;
            case StockArea.Unloading: count.Street += units; break;
            case StockArea.Transit: count.Loose += units; break;
            default: throw new ArgumentOutOfRangeException(nameof(area));
        }
        totals[product] = count;
    }

    public ProductStock Product(int id, int capacity, int pack, long price, int displayed)
    {
        totals.TryGetValue(id, out var count);
        return new ProductStock(id, capacity, pack, price, displayed, count.Rack, count.Street, count.Loose);
    }

    // A successful native call has no return value. Verify every new box,
    // including its fill, before considering the supplier's invoice payable.
    public bool Received(BoxInventory before, PurchaseOrder order)
    {
        if (boxes.Count - before.boxes.Count != order.Boxes) return false;
        var expected = new Dictionary<int, (int Boxes, long Pack)>();
        foreach (var line in order.Lines)
            expected.Add(line.ProductId, (line.Boxes, line.Units / line.Boxes));
        foreach (var pair in boxes)
        {
            var box = pair.Value;
            if (before.boxes.TryGetValue(pair.Key, out var old))
            {
                if (old.Product != box.Product || old.Units != box.Units) return false;
                continue;
            }
            if (!expected.TryGetValue(box.Product, out var line) || box.Units != line.Pack) return false;
            if (line.Boxes == 1) expected.Remove(box.Product);
            else expected[box.Product] = (line.Boxes - 1, line.Pack);
        }
        return expected.Count == 0;
    }
}
