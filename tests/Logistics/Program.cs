using System;
using System.Linq;
using System.Runtime.CompilerServices;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Logistics;

Limits();
Delivery();
ObstacleChecks();
Rack();
BuyerAndRack();
InvalidData();

static void Check(bool result, [CallerArgumentExpression(nameof(result))] string? expression = null)
{
    if (!result) throw new Exception(expression);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static void Limits()
{
    foreach (int order in new[] { 0, 50 })
    foreach (int zone in new[] { 0, 50 })
    {
        var limits = new OrderLimits(order, zone);
        Check(limits.Allows(51, 0) == (order == 0));
        Check(limits.Allows(1, 50) == (zone == 0));
        Check(limits.Allows(2, 49) && limits.Allows(50, 49));
    }
    var custom = new OrderLimits(60, 80);
    Check(custom.Allows(60, 0) && !custom.Allows(61, 0));
    Check(custom.Allows(1, 79) && !custom.Allows(1, 80) && !custom.Allows(1, 81));
    var updated = new OrderLimits(65, custom.ZoneLimit);
    Check(updated.Allows(61, 0) && !updated.Allows(1, 80));
    Check(default(OrderLimits).Allows(int.MaxValue, int.MaxValue));
    Check(!default(OrderLimits).Allows(-1, 0) && !default(OrderLimits).Allows(1, -1));
    Console.WriteLine("PASS independent order and pre-purchase zone limits");
}

static void Delivery()
{
    var grid = new DeliveryGrid(10, 5, 100, 600, 400, 100);
    foreach (int count in new[] { 49, 50, 51, 123 })
    {
        Check(default(OrderLimits).Allows(count, 0));
        var plan = grid.Plan(count, [])!;
        Check(plan.Rows == Math.Max(5, (count + 9) / 10));
        Check(plan.BoxCount == count && plan.Positions.Distinct().Count() == count);
    }
    foreach (var (old, incoming) in new[] { (50, 1), (51, 1), (49, 2), (49, 123) })
    {
        var prior = grid.Plan(old, [])!.Positions.ToArray();
        var saved = prior.ToArray();
        Check(default(OrderLimits).Allows(incoming, prior.Length));
        var plan = grid.Plan(incoming, prior)!;
        Check(plan.Rows > 5 && prior.SequenceEqual(saved));
        Check(prior.Concat(plan.Positions).SequenceEqual(grid.Plan(old + incoming, [])!.Positions));
    }
    Check(grid.Plan(2, grid.Plan(999, [])!.Positions) == null);
    Check(grid.Plan(1, [new Footprint(0, 0, 7000, 50000)]) == null);
    var large = new DeliveryGrid(100, 1, 10000, 600, 400, 100);
    var first = large.Plan(50000, [])!;
    var next = large.Plan(950000, first.Positions)!;
    Check(next.Rows == 10000 && next.Positions.Last().CenterZ == 4999700);
    var longGrid = new DeliveryGrid(2, 1, int.MaxValue, 1, 1, 0);
    var wall = new Footprint(0, 0, 1, int.MaxValue);
    var narrow = longGrid.Plan(int.MaxValue, [wall])!;
    Check(narrow.Rows == int.MaxValue && narrow.Positions.First().X == 1);
    Check(longGrid.Plan(1, [wall, new Footprint(1, 0, 1, int.MaxValue)]) == null);
    Console.WriteLine("PASS 49/50/51, expansion, blocked delivery, million cells");
}

static void ObstacleChecks()
{
    var rng = new Random(123);
    for (int test = 0; test < 500; test++)
    {
        int gap = test % 4;
        var grid = new DeliveryGrid(8, 2, 7, 5, 3, gap);
        var blocked = Enumerable.Range(0, 10).Select(_ =>
            new Footprint(rng.Next(-20, 70), rng.Next(-10, 40), rng.Next(1, 20), rng.Next(1, 20))).ToArray();
        var available = (from row in Enumerable.Range(0, 7)
                         from col in Enumerable.Range(0, 8)
                         let x = col * (5 + gap)
                         let z = row * (3 + gap)
                         where blocked.All(b => b.X >= x + 5 + gap || b.X + b.Width + gap <= x ||
                                                b.Z >= z + 3 + gap || b.Z + b.Depth + gap <= z)
                         select new Footprint(x, z, 5, 3)).ToArray();
        Check(grid.Plan(available.Length + 1, blocked) == null);
        if (available.Length == 0) continue;
        var full = grid.Plan(available.Length, blocked.Reverse())!;
        Check(full.Positions.SequenceEqual(available));
        Array.Clear(blocked);
        Check(full.Positions.SequenceEqual(available));
    }
    Console.WriteLine("PASS 500 geometry comparisons against exhaustive search");
}

static LargeRack NewRack(int id = 42) => new(id, 2, 1, 3, 600, 500, 450, 550);

static void Rack()
{
    var rack = NewRack();
    Check(rack.WidthMm == 1800 && rack.HeightMm == 1500 && rack.ApproachZMm == 1000);
    Check(rack.Capacity == 9 && rack.FreePlaces == 9);
    Check(rack.CenterMm(0) == (300, 250, 225) && rack.CenterMm(8) == (1500, 1250, 225));
    Check(!rack.TryStore(0, 5, "unlabelled"));
    for (int i = 0; i < rack.Capacity; i++)
    {
        Check(rack.TryLabel(i, 5));
        Check(!rack.TryStore(i, 6, "mismatch"));
        if (i > 0) Check(!rack.TryStore(i, 5, "box0"));
        Check(rack.TryStore(i, 5, $"box{i}"));
        Check(!rack.TryLabel(i, null));
    }
    Check(rack.FreePlaces == 0 && rack.PlacesFor(5) == 9 && !rack.TryStore(8, 5, "extra"));
    var replica = NewRack();
    for (int i = rack.Capacity - 1; i >= 0; i--)
    {
        Check(replica.TryLabel(i, rack.ProductAt(i)) && replica.TryStore(i, 5, rack.BoxAt(i)!));
        Check(replica.CenterMm(i) == rack.CenterMm(i) && replica.BoxAt(i) == rack.BoxAt(i));
    }
    Check(replica.FreePlaces == rack.FreePlaces && replica.RackId == rack.RackId);
    Check(!rack.TryTake(8, "box0") && rack.TryTake(8, "box8") && !rack.TryTake(8, "box8"));
    Check(rack.FreePlaces == 1 && rack.TryLabel(8, null) && rack.PlacesFor(5) == 8);
    Console.WriteLine("PASS large rack, deterministic places, labels and contents");
}

static void BuyerAndRack()
{
    var rack = NewRack();
    var stock = new EmployeeStock();
    var roster = new EmployeeRoster();
    Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
    var buyer = new Buyer(roster, stock);
    stock.Set(new ProductStock(7, 1, 6, 100, warehouse: 6));
    bool Buy(string id) => buyer.TryPurchase(id, 0, 1000, 1000, 0,
        order => order.Boxes == 1 && new OrderLimits(1, 1).Allows(order.Boxes, 0));
    Check(!Buy("before") && rack.TryLabel(1, 7));
    stock.SetRackSlots(7, 1 + rack.PlacesFor(7));
    var grid = new DeliveryGrid(1, 1, 1, 400, 400, 0);
    Check(!buyer.TryPurchase("blocked", 0, 1000, 1000, 0,
        order => grid.Plan(order.Boxes, [new Footprint(0, 0, 400, 400)]) != null));
    Check(buyer.SpentToday == 0 && stock[7].Total == 6);
    Check(stock[7].Target == 12 && Buy("order") && stock[7].Total == 12 && !Buy("repeat"));
    Check(stock.TryMove("arrive", 7, StockArea.Transit, StockArea.Unloading, 6));
    Check(stock[7].Total == 12 && !Buy("arrived"));
    Check(rack.TryStore(1, 7, "box") && stock.TryMove("store", 7, StockArea.Unloading, StockArea.Warehouse, 6));
    Check(stock[7].Total == 12 && !Buy("stored") && buyer.SpentToday == 100);
    var temporary = NewRack(43);
    Check(temporary.TryLabel(0, 7));
    stock.SetRackSlots(7, 2 + temporary.PlacesFor(7));
    Check(stock[7].Target == 18 && temporary.FreePlaces == temporary.Capacity);
    stock.SetRackSlots(7, 2);
    Check(stock[7].Target == 12 && !Buy("removed"));
    Console.WriteLine("PASS rack capacity, buyer target, transit, unloading and storage");
}

static void InvalidData()
{
    Reject<ArgumentOutOfRangeException>(() => new OrderLimits(-1, 0));
    Reject<ArgumentOutOfRangeException>(() => new OrderLimits(0, -1));
    Reject<ArgumentOutOfRangeException>(() => new DeliveryGrid(1, 2, 1, 1, 1, 0));
    Reject<OverflowException>(() => new DeliveryGrid(int.MaxValue, 1, 1, 1, 1, 1));
    var grid = new DeliveryGrid(2, 1, 1, 1, 1, 0);
    Reject<ArgumentException>(() => grid.Plan(1, [default]));
    Reject<ArgumentOutOfRangeException>(() => grid.Plan(0, []));
    Reject<ArgumentOutOfRangeException>(() => new LargeRack(1, 2, 0, 3, 4, 5, 6, 7));
    Reject<OverflowException>(() => new LargeRack(1, int.MaxValue, 1, 3, 4, 5, 6, 7));
    Reject<ArgumentOutOfRangeException>(() => NewRack().BoxAt(-1));
    Reject<ArgumentOutOfRangeException>(() => NewRack().CenterMm(9));
    Reject<ArgumentException>(() => NewRack().TryStore(0, 1, ""));
    Console.WriteLine("PASS invalid inputs and arithmetic overflow");
}
