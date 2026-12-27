using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Buying;

// InventoryManager can still reference a box already visible in a rack or on
// the street. Count one UID in one place, preferring the more specific source.
internal sealed class BoxInventory
{
    private readonly Dictionary<int, (int Product, int Units, StockArea Area, BoxData? Source)> boxes = new();
    private readonly Dictionary<int, (long Rack, long Street, long Loose)> totals = new();

    public void Observe(BoxData data, StockArea area) =>
        Observe(data.UID, data.ProductID, data.ProductCount, area, data);

    public void Observe(int uid, int product, int units, StockArea area, BoxData? source = null)
    {
        if (units < 0 || area == StockArea.Shelf) throw new ArgumentOutOfRangeException();
        if (boxes.TryGetValue(uid, out var previous))
        {
            if (previous.Product != product || previous.Units != units)
                throw new InvalidOperationException("Conflicting box identity.");
            if (previous.Area <= area) return;
            Adjust(product, previous.Area, -units);
        }
        boxes[uid] = (product, units, area, source);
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

    // A box can disappear from the street before the restocker or rack takes
    // ownership. Keep its live data until it is racked or emptied. A
    // missing UID vetoes another order for that product, never invents stock.
    internal sealed class Deliveries
    {
        public enum Supply { Ready, AwaitingReceipt, Receiving }

        // Two polling intervals after the last new box. A manual debit
        // identifies neither its contents nor the last UID of a shipment.
        private const int QuietPeriodMs = 8000;
        private readonly Dictionary<int, (int Product, BoxData Source)> pending = new();
        private readonly HashSet<int> missing = new();
        private HashSet<int>? observed;
        private long revision;
        private long? quietUntil;

        public Deliveries(long supplyRevision) => revision = supplyRevision;

        public bool NeedsObservation(long supplyRevision) =>
            observed == null || supplyRevision != revision || quietUntil.HasValue;

        public bool Missing(int product) => missing.Contains(product);

        public Supply Scan(BoxInventory inventory, long supplyRevision, long now, bool passive = false)
        {
            if (observed == null)
            {
                // Remember only initial identities while loading. If a payment
                // already occurred, these boxes alone cannot prove its arrival.
                observed = new(inventory.boxes.Keys);
                if (supplyRevision != revision) return Supply.AwaitingReceipt;
                if (passive) return Supply.Ready;
            }
            if (supplyRevision != revision || quietUntil.HasValue)
            {
                bool arrived = false;
                foreach (var (uid, box) in inventory.boxes)
                    if (box.Units > 0 && !observed.Contains(uid) && !pending.ContainsKey(uid))
                    { arrived = true; break; }
                // A later payment always needs its own new observation.
                if (!arrived && supplyRevision != revision) return Supply.AwaitingReceipt;
                if (arrived) quietUntil = now + QuietPeriodMs;
                else if (now >= quietUntil) quietUntil = null;
            }
            Confirm(inventory);
            revision = supplyRevision;
            return quietUntil.HasValue ? Supply.Receiving : Supply.Ready;
        }

        public void Confirm(BoxInventory inventory)
        {
            // Also reconstruct in-flight observations on the first scan of a
            // restored shop. A player's unsubmitted cart is never consulted.
            missing.Clear();
            foreach (var (uid, receipt) in pending)
            {
                if (inventory.boxes.TryGetValue(uid, out var actual))
                {
                    if (actual.Units > 0 && actual.Product != receipt.Product)
                        throw new InvalidOperationException("Reused delivery UID.");
                }
                else if (receipt.Source.UID == uid && receipt.Source.ProductCount == 0) pending.Remove(uid);
                else missing.Add(receipt.Product);
            }
            observed ??= new();
            // Remember all arrivals throughout a split shipment. A handoff
            // cannot restart the clock. Ignore a new UID until it is filled.
            if (!quietUntil.HasValue) observed.Clear();
            foreach (var (uid, box) in inventory.boxes)
            {
                if (!quietUntil.HasValue || box.Units > 0) observed.Add(uid);
                if (box.Area == StockArea.Warehouse || box.Units == 0) pending.Remove(uid);
                else if (box.Source != null) pending[uid] = (box.Product, box.Source);
            }
        }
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
