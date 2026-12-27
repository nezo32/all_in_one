using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Buying;

// InventoryManager can still reference a box already visible in a rack or on
// the street. Count one UID in one place, preferring the more specific source.
internal sealed class BoxInventory
{
    internal sealed class UnavailableException : InvalidOperationException
    {
        public UnavailableException(Exception cause) : base("Incomplete box inventory.", cause) { }
    }

    public bool Conflicting { get; private set; }
    private readonly Dictionary<int, (int Product, int Units, StockArea Area, BoxData? Source, int Origins)> boxes = new();
    private readonly Dictionary<int, (long Rack, long Street, long Loose, int Occupied)> totals = new();
    private Dictionary<int, Dictionary<int, (int Origins, BoxData? Source)>>? conflicts;

    public void Observe(BoxData data, StockArea area, bool carried = false) =>
        Observe(data.UID, data.ProductID, data.ProductCount, area, data, carried);

    public void Observe(int uid, int product, int units, StockArea area, BoxData? source = null, bool carried = false)
    {
        if (units < 0 || area is not (StockArea.Warehouse or StockArea.Unloading or StockArea.Transit))
            throw new ArgumentOutOfRangeException();
        // Inventory and a carrier are independent sources of the same transit stock.
        int origins = 1 << (carried ? 4 : (int)area);
        if (conflicts?.TryGetValue(uid, out var claims) == true)
        {
            claims.TryGetValue(product, out var claim);
            claims[product] = (claim.Origins | origins,
                claim.Source ?? (units > 0 && area != StockArea.Warehouse ? source : null));
            return;
        }
        if (boxes.TryGetValue(uid, out var previous))
        {
            if (previous.Product != product || previous.Units != units)
            {
                Conflicting = true;
                // A partial read may still record other boxes in transit. Two
                // products under one UID identify neither, even across sources
                // or if one of them is repeated later in the same scan.
                if (previous.Product != product)
                {
                    (conflicts ??= new())[uid] = new()
                    {
                        [previous.Product] = (previous.Origins, previous.Units > 0 && previous.Area != StockArea.Warehouse
                            ? previous.Source : null),
                        [product] = (origins, units > 0 && area != StockArea.Warehouse ? source : null)
                    };
                    boxes.Remove(uid);
                    Adjust(previous.Product, previous.Area, -previous.Units);
                }
                else if (previous.Units == 0 && units > 0)
                {
                    // Only a positive observation can protect a box in transit.
                    boxes[uid] = (product, units, area, source, origins);
                    Adjust(product, area, units);
                }
                throw new InvalidOperationException("Conflicting box identity.");
            }
            origins |= previous.Origins;
            if (previous.Area <= area)
            {
                previous.Origins = origins;
                boxes[uid] = previous;
                return;
            }
            Adjust(product, previous.Area, -units);
        }
        boxes[uid] = (product, units, area, source, origins);
        Adjust(product, area, units);
    }

    private void Adjust(int product, StockArea area, int units)
    {
        totals.TryGetValue(product, out var count);
        count.Occupied += Math.Sign(units);
        switch (area)
        {
            case StockArea.Warehouse: count.Rack += units; break;
            case StockArea.Unloading: count.Street += units; break;
            case StockArea.Transit: count.Loose += units; break;
            default: throw new ArgumentOutOfRangeException(nameof(area));
        }
        totals[product] = count;
    }

    public ProductStock Product(int id, int capacity, int pack, long price)
    {
        totals.TryGetValue(id, out var count);
        return new ProductStock(id, capacity, pack, price, warehouse: count.Rack, unloading: count.Street,
            transit: count.Loose, occupiedBoxes: count.Occupied);
    }

    public bool Empty => boxes.Count == 0;
    public IEnumerable<int> Identities => boxes.Keys;
    public bool Contains(int uid) => boxes.ContainsKey(uid);
    public bool Filled(int uid, int product, int units, int size) =>
        boxes.TryGetValue(uid, out var box) && box.Product == product && box.Units == units &&
        box.Source != null && (int)box.Source.Size == size;

    // Solo has no network spawn result. Only accept the exact change inside
    // one synchronous Delivery, with all new boxes on the unloading pad.
    public List<BoxData>? FreshStreetBoxes(BoxInventory before, int expected)
    {
        if (boxes.Count - before.boxes.Count != expected) return null;
        var fresh = new List<BoxData>(expected);
        foreach (var (uid, box) in boxes)
        {
            if (before.boxes.TryGetValue(uid, out var old))
            {
                if (old.Product != box.Product || old.Units != box.Units || old.Area != box.Area) return null;
                continue;
            }
            if (box.Area != StockArea.Unloading || box.Source is not { } data || data.UID != uid ||
                data.ProductID != box.Product || data.ProductCount != box.Units) return null;
            fresh.Add(data);
        }
        return fresh.Count == expected ? fresh : null;
    }

    // A box can disappear from the street before the restocker or rack takes
    // ownership. Keep its live data until it is racked or emptied. A
    // missing UID vetoes another order for that product, never invents stock.
    internal sealed class Deliveries
    {
        private readonly Dictionary<int, (int Product, BoxData Source)> pending = new();
        private readonly HashSet<int> missing = new();

        public bool Missing(int product) => missing.Contains(product);
        public bool HasMissing => missing.Count != 0;
        public bool HasPending => pending.Count != 0;
        public IEnumerable<int> InTransit => pending.Keys;

        // A partial snapshot can add a guard, never replace or retire one.
        public bool Remember(BoxInventory inventory)
        {
            foreach (var (uid, box) in inventory.boxes)
                if (box.Area != StockArea.Warehouse && box.Units > 0 && box.Source != null)
                    pending.TryAdd(uid, (box.Product, box.Source));
            if (inventory.conflicts == null) return true;

            // Repeated rows are not independent evidence. A single corroborated
            // product protects the UID, but cannot validate the whole inventory.
            bool resolved = true;
            foreach (var (uid, claims) in inventory.conflicts)
            {
                if (pending.ContainsKey(uid)) continue;
                int origins = 0;
                (int Product, BoxData Source)? match = null;
                foreach (var (product, claim) in claims)
                {
                    origins |= claim.Origins;
                    if (claim.Source == null || !Multiple(claim.Origins)) continue;
                    if (match != null) { match = null; break; }
                    match = (product, claim.Source);
                }
                if (match.HasValue) pending.Add(uid, match.Value);
                else if (Multiple(origins)) resolved = false;
            }
            return resolved;

            static bool Multiple(int bits) => (bits & (bits - 1)) != 0;
        }

        public void Confirm(BoxInventory inventory)
        {
            // Also reconstruct in-flight observations on the first scan of a
            // restored shop. A player's unsubmitted cart is never consulted.
            Remember(inventory);
            foreach (var (uid, receipt) in pending)
                if (inventory.boxes.TryGetValue(uid, out var actual) && actual.Product != receipt.Product)
                    throw new InvalidOperationException("Reused delivery UID.");

            missing.Clear();
            foreach (var (uid, receipt) in pending)
            {
                if (inventory.boxes.ContainsKey(uid)) continue;
                if (receipt.Source.UID == uid && receipt.Source.ProductID == receipt.Product &&
                    receipt.Source.ProductCount == 0) pending.Remove(uid);
                else missing.Add(receipt.Product);
            }
            foreach (var (uid, box) in inventory.boxes)
            {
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
