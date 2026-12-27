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
    private Dictionary<int, BoxData>? physical;

    // The rack's serialized row and the live box can be different wrappers.
    // Keep the live data too, so its final zero survives a despawn between scans.
    public void Track(Box box)
    {
        var data = box.Data;
        if (data != null && boxes.TryGetValue(data.UID, out var row) &&
            row.Product == data.ProductID && row.Units == data.ProductCount && row.Units > 0)
            (physical ??= new())[data.UID] = data;
    }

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

    public bool Fits(int product, int capacity, int boxes) =>
        capacity - totals.GetValueOrDefault(product).Occupied >= boxes;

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

    // Handoffs can leave a gap in both directions. A missing UID vetoes
    // another order for that product, never invents stock.
    internal sealed class Deliveries
    {
        private sealed class Receipt
        {
            public readonly int Product;
            public BoxData Source;
            public BoxData? Physical;
            public bool Racked, Missing, Inspected;
            public long Review;
            public Receipt(int product, BoxData source) => (Product, Source) = (product, source);

            public bool Empty(int uid) => Empty(Source, uid) || (Physical != null && Empty(Physical, uid));

            private bool Empty(BoxData data, int uid)
            {
                try { return data.UID == uid && data.ProductCount == 0 && (data.ProductID == Product || data.ProductID == -1); }
                catch (Exception) { return false; } // A stale wrapper is not proof of consumption.
            }
        }

        private readonly Dictionary<int, Receipt> pending = new();
        private readonly HashSet<int> missing = new();
        private long acceptedReview;

        public bool Missing(int product) => missing.Contains(product);
        public bool HasMissing => missing.Count != 0;
        public bool NeedsRecount => acceptedReview != 0;
        public bool HasPending => pending.Count != 0;
        public IEnumerable<int> Protected => pending.Keys;
        public bool WarehouseOnly { get; private set; }

        // Only an active stock check (or a save) needs the scene fallback.
        // Look up all absent UIDs together, never once per rack or product.
        public void RecoverPhysical(BoxInventory inventory, Func<IEnumerable<Box>> find)
        {
            HashSet<int>? absent = null;
            foreach (var (uid, receipt) in pending)
                if (receipt.Racked && !inventory.Contains(uid) && !receipt.Empty(uid))
                    (absent ??= new()).Add(uid);
            if (absent == null) return;
            foreach (var box in find())
            {
                if (!box) continue;
                var data = box.Data;
                if (data == null || !absent.Contains(data.UID)) continue;
                if ((data.ProductID != pending[data.UID].Product && !(data.ProductID == -1 && data.ProductCount == 0)) ||
                    data.ProductCount != box.ProductCount ||
                    (data.ProductCount == 0 ? inventory.Contains(data.UID) : inventory.physical?.ContainsKey(data.UID) == true))
                    throw new InvalidOperationException("Conflicting physical box.");
                if (data.ProductCount == 0)
                    (inventory.physical ??= new())[data.UID] = data;
                else inventory.Observe(data, StockArea.Transit);
            }
        }

        // A second inspection of the same uninterrupted gap makes a manual
        // check available. Waiting alone never retires the missing box.
        public bool NeedsReview()
        {
            bool repeat = false;
            foreach (var receipt in pending.Values)
            {
                if (!receipt.Racked || !receipt.Missing) continue;
                repeat |= receipt.Inspected;
                receipt.Inspected = true;
            }
            return repeat;
        }

        public void MarkReview(long token)
        {
            foreach (var receipt in pending.Values)
                if (receipt.Racked && receipt.Missing) receipt.Review = token;
        }

        public void AcceptReview(long token) => acceptedReview = token;

        // A partial snapshot can add a guard, never replace or retire one.
        public bool Remember(BoxInventory inventory)
        {
            foreach (var (uid, box) in inventory.boxes)
                if (box.Units > 0 && box.Source != null && !pending.ContainsKey(uid))
                    pending.Add(uid, new Receipt(box.Product, box.Source) { Racked = box.Area == StockArea.Warehouse });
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
                if (match.HasValue) pending.Add(uid, new Receipt(match.Value.Product, match.Value.Source));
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
                if (inventory.boxes.TryGetValue(uid, out var actual) && actual.Product != receipt.Product &&
                    !(actual.Product == -1 && actual.Units == 0))
                    throw new InvalidOperationException("Reused delivery UID.");

            missing.Clear();
            WarehouseOnly = true;
            foreach (var (uid, receipt) in pending)
            {
                if (inventory.boxes.TryGetValue(uid, out var box))
                {
                    if (box.Units == 0) { pending.Remove(uid); continue; }
                    receipt.Racked |= box.Area == StockArea.Warehouse;
                    if (box.Source != null) receipt.Source = box.Source;
                    if (inventory.physical?.TryGetValue(uid, out var live) == true) receipt.Physical = live;
                    else receipt.Physical = null;
                    receipt.Missing = receipt.Inspected = false;
                    receipt.Review = 0;
                }
                else if (receipt.Empty(uid) || inventory.physical?.ContainsKey(uid) == true ||
                    (acceptedReview != 0 && receipt.Review == acceptedReview))
                    pending.Remove(uid);
                else
                {
                    receipt.Missing = true;
                    missing.Add(receipt.Product);
                    WarehouseOnly &= receipt.Racked;
                }
            }
            acceptedReview = 0;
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
