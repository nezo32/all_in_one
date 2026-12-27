using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using static AllInOne.Core.Employees.EmployeeRole;
using static AllInOne.Core.Employees.StockArea;

Run("roster and payroll", Roster);
Run("combined purchase and stock movement", Restock);
Run("F2 replenishes rack positions independently of F3 retail stock", WarehouseOnly);
Run("budget, reserve and delivery", Funding);
Run("shelf first, pack, hand off", Picking);
Run("waiting, resumption and turnover", Waiting);
Run("stock changes during picking", Interrupted);
Run("uncertain acceptance, withdrawal, packing and handoff are never replayed", UncertainPicker);
Run("invalid data and arithmetic limits", Boundaries);

static void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
}

static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? message = null)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static bool Unexpected<T>(T value) => throw new InvalidOperationException($"Unexpected {value}");

static void Roster()
{
    var roster = new EmployeeRoster();
    var initial = roster.Snapshot();
    long balance = 500;
    foreach (var role in new[] { EmployeeRole.Buyer, Picker })
    {
        Check(!roster.TryPay(role, 0, 50, Unexpected));
        Check(!roster.TryHire(role, role + ":declined", () => false));
        Check(roster.TryHire(role, role + ":start"));
        Check(!roster.TryHire(role, role + ":again"));
        Check(!roster.TryPay(role, 1, 50, _ => false));
        Check(roster.TryPay(role, 1, 50, wage =>
        {
            Check(!roster.TryPay(role, 1, 50, Unexpected));
            balance -= wage;
            return true;
        }));
        Check(!roster.TryPay(role, 0, 50, Unexpected));
        Check(!roster.TryFire(role, role + ":cancelled", () => false));
        Check(roster.IsHired(role));
        Check(roster.TryFire(role, role + ":stop"));
        Check(!roster.TryHire(role, role + ":start"));
        Check(!roster.TryHire(role, role + ":again"));
        Check(!roster.TryPay(role, 2, 50, Unexpected));
        Check(roster.TryHire(role, role + ":return"));
        Check(!roster.TryPay(role, 1, 50, Unexpected));
        Check(roster.TryPay(role, 2, 50, wage => (balance -= wage) >= 0));
    }
    Check(balance == 300);
    Check(!initial.BuyerHired && !initial.PickerHired && initial.BuyerPaidPeriod == null);
    Check(roster.Snapshot() is { BuyerHired: true, PickerHired: true, BuyerPaidPeriod: 2, PickerPaidPeriod: 2 });
}

static void Restock()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    var buyer = new Buyer(roster, stock);
    stock.Set(new ProductStock(7, 4, 8, 100, shelf: 3, warehouse: 13, unloading: 8, transit: 8));
    Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
    Check(!buyer.TryPurchase("full", 1, 800, 800, 0, Unexpected));
    stock.SetRackSlots(7, 6);
    stock.Set(new ProductStock(2, 1, 5, 150, shelf: 1));
    Check(!buyer.TryPurchase("one", 1, 800, 800, 0, _ => false));
    Check(stock[7].Total == 32 && stock[2].Total == 1 && buyer.SpentToday == 0);
    Check(buyer.TryPurchase("one", 1, 800, 800, 0, order =>
    {
        Check(order.Boxes == 3 && order.Cost == 350 && order.Lines.Count == 2);
        Check(order.Lines[0] is { ProductId: 2, Boxes: 1, Units: 5, Cost: 150 });
        Check(order.Lines[1] is { ProductId: 7, Boxes: 2, Units: 16, Cost: 200 });
        Check(!buyer.TryPurchase("nested", 2, 800, 800, 0, Unexpected));
        return true;
    }));
    Check(buyer.SpentToday == 350 && stock[7][Transit] == 24 && stock[2][Transit] == 5);
    Check(!buyer.TryPurchase("covered", 1, 450, 800, 0, Unexpected));
    Check(stock.TryMove("delivery", 7, Transit, Unloading, 8));
    Check(!stock.TryMove("delivery", 7, Transit, Unloading, 8));
    Check(stock[7][Unloading] == 16 && stock[7].Total == 48);
    Check(!buyer.TryPurchase("unloading", 1, 450, 800, 0, Unexpected));
    Check(!stock.TryMove("large", 7, Unloading, Warehouse, 17));
    Check(stock.TryMove("put-away", 7, Unloading, Warehouse, 8));
    Check(stock[7][Warehouse] == 21 && stock[7].Total == 48);
    Check(!buyer.TryPurchase("stored", 1, 450, 800, 0, Unexpected));
    stock.SetRackSlots(7, 7);
    Check(!buyer.TryPurchase("one", 1, 450, 800, 0, Unexpected));
    stock.SetRackSlots(7, 6);
    Check(!buyer.TryPurchase("removed", 1, 450, 800, 0, Unexpected));
    Check(buyer.SpentToday == 350);
}

static void Funding()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    var buyer = new Buyer(roster, stock);
    stock.Set(new ProductStock(1, 4, 12, 1000));
    stock.Set(new ProductStock(2, 8, 2, 100));
    long balance = 550;
    bool Debit(PurchaseOrder order)
    {
        Check(order.Lines.Single().ProductId == 2);
        balance -= order.Cost;
        return balance >= 100;
    }
    Check(!buyer.TryPurchase("absent", 1, balance, 500, 0, Unexpected));
    Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
    Check(!buyer.TryPurchase("budget", 1, balance, 0, 0, Unexpected));
    Check(!buyer.TryPurchase("reserve", 1, balance, 500, balance, Unexpected));
    Check(!buyer.TryPurchase("fee", 1, balance, 100, 0, Unexpected, deliveryFee: 1));
    Check(buyer.TryPurchase("first", 1, balance, 350, 100, Debit, maxBoxes: 1, deliveryFee: 25));
    Check(buyer.SpentToday == 125 && balance == 425);
    Check(buyer.TryPurchase("second", 1, balance, 350, 100, Debit, deliveryFee: 25));
    Check(buyer.SpentToday == 350 && balance == 200);
    Check(!buyer.TryPurchase("third", 1, balance, 350, 100, Unexpected));
    Check(!buyer.TryPurchase("lowered", 1, balance, 300, 100, Unexpected));
    Check(buyer.TryPurchase("new-day", 2, balance, 350, 100, Debit));
    Check(buyer.SpentToday == 100 && balance == 100);
    Check(!buyer.TryPurchase("stale", 1, 1000, 350, 100, Unexpected));
    Check(!buyer.TryPurchase("reserve-again", 2, balance, 350, 100, Unexpected));
    Check(stock[2][Transit] == 8 && stock[1].Total == 0);
    Check(roster.TryFire(EmployeeRole.Buyer, "fire"));
    Check(!buyer.TryPurchase("fired", 2, 500, 350, 0, Unexpected));
}

static void WarehouseOnly()
{
    foreach (int shelf in new[] { 0, 200 })
    {
        var roster = new EmployeeRoster();
        var stock = new EmployeeStock();
        var buyer = new Buyer(roster, stock);
        Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
        stock.Set(new ProductStock(1, 6, 10, 100, shelf, warehouse: 20, unloading: 10, transit: 10));
        Check(buyer.TryPurchase("first", 1, 1000, 1000, 0, order => order.Boxes == 2));
        Check(stock[1].MissingBoxes == 0 && stock[1][Transit] == 30 && stock[1][Shelf] == shelf);
        Check(stock.TryMove("arrived", 1, Transit, Unloading, 30));
        Check(stock.TryMove("stored", 1, Unloading, Warehouse, 40));
        Check(!buyer.TryPurchase("full", 1, 800, 1000, 0, Unexpected));
        Check(stock.TryMove("displayed", 1, Warehouse, Shelf, 10));
        Check(buyer.TryPurchase("top-up", 1, 800, 1000, 0, order => order.Boxes == 1));
        Check(roster.TryHire(Picker, "picker"));
        var picker = new OnlinePicker(roster, stock);
        Check(picker.TryAccept("online", new Dictionary<int, int> { [1] = 1 }, _ => true));
        Check(picker.TryAdvance(step => step.Action == PickerAction.TakeFromShelf));
        Check(stock[1][Shelf] == shelf + 9 && stock[1][Warehouse] == 50);
        Check(!buyer.TryPurchase("sale", 1, 700, 1000, 0, Unexpected));
        Check(buyer.SpentToday == 300);
    }
    var partial = new EmployeeStock();
    partial.Set(new ProductStock(1, 3, 10, 100, warehouse: 2, transit: 1, occupiedBoxes: 3));
    Check(partial.TryMove("carried", 1, Transit, Warehouse, 1));
    Check(partial[1].MissingBoxes == 0 && partial[1][Warehouse] == 3);
}

static void Picking()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    stock.Set(new ProductStock(1, 1, 10, 10, warehouse: 8));
    stock.Set(new ProductStock(2, 1, 10, 10, shelf: 3, warehouse: 7));
    var picker = new OnlinePicker(roster, stock);
    var cart = new Dictionary<int, int> { [1] = 2, [2] = 6 };
    Check(!picker.TryAccept("A", cart, Unexpected));
    Check(roster.TryHire(Picker, "hire"));
    Check(!picker.TryAccept("A", cart, _ => false));
    Check(picker.TryAccept("A", cart, _ => true));
    Check(!picker.TryAccept("A", cart, Unexpected));
    cart.Clear();
    Check(!picker.TryAdvance(_ => false));
    Check(stock[2][Shelf] == 3 && picker["A"].CompletedSteps == 0);
    var steps = new List<PickerStep>();
    while (picker.TryAdvance(step =>
    {
        Check(!picker.TryAdvance(Unexpected));
        steps.Add(step);
        return true;
    })) Check(steps.Count <= 5);
    Check(steps.Count == 5);
    Check(steps[0] is { Action: PickerAction.TakeFromShelf, ProductId: 2, Units: 3 });
    Check(steps[1] is { Action: PickerAction.TakeFromWarehouse, ProductId: 1, Units: 2 });
    Check(steps[2] is { Action: PickerAction.TakeFromWarehouse, ProductId: 2, Units: 3 });
    Check(steps[3].Action == PickerAction.Pack && steps[4].Action == PickerAction.HandOff);
    Check(picker["A"].Status == OnlineOrderStatus.HandedOff && picker["A"].Picked[2] == 6);
    Check(stock[1][Warehouse] == 6 && stock[2][Warehouse] == 4 && stock[2][Shelf] == 0);
    Check(!picker.TryAccept("A", new Dictionary<int, int> { [2] = 1 }, Unexpected));
    Check(!picker.TryAdvance(Unexpected));
}

static void Waiting()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    stock.Set(new ProductStock(1, 1, 4, 10, shelf: 1));
    var picker = new OnlinePicker(roster, stock);
    var buyer = new Buyer(roster, stock);
    Check(roster.TryHire(Picker, "picker") && roster.TryHire(EmployeeRole.Buyer, "buyer"));
    Check(picker.TryAccept("waiting", new Dictionary<int, int> { [1] = 4 }, _ => true));
    Check(!picker.TryAdvance(Unexpected));
    Check(picker["waiting"].Status == OnlineOrderStatus.Waiting);
    Check(picker.TryAccept("ready", new Dictionary<int, int> { [1] = 1 }, _ => true));
    Check(picker.TryAdvance(step => step.Order.OrderId == "ready"));
    Check(roster.TryFire(Picker, "stop"));
    Check(!picker.TryAdvance(Unexpected));
    Check(!picker.TryAccept("extra", new Dictionary<int, int> { [1] = 1 }, Unexpected));
    Check(roster.TryHire(Picker, "resume"));
    Check(picker.TryAdvance(step => step.Action == PickerAction.Pack));
    Check(!picker.TryAdvance(_ => false));
    Check(picker["ready"].Status == OnlineOrderStatus.Packed);
    Check(picker.TryAdvance(step => step.Action == PickerAction.HandOff && step.Sequence == 3));
    Check(buyer.TryPurchase("restock", 1, 100, 100, 0, order => order.Boxes == 1));
    Check(!picker.TryAdvance(Unexpected));
    Check(stock.TryMove("arrived", 1, Transit, Unloading, 4));
    Check(!picker.TryAdvance(Unexpected));
    Check(stock.TryMove("stored", 1, Unloading, Warehouse, 4));
    Check(picker.TryAdvance(step => step.Order.OrderId == "waiting" && step.Units == 4));
    Check(picker.TryAdvance(step => step.Action == PickerAction.Pack));
    Check(picker.TryAdvance(step => step.Action == PickerAction.HandOff));
    Check(!picker.TryAdvance(Unexpected));
    Check(picker.Orders.All(o => o.Status == OnlineOrderStatus.HandedOff && o.CompletedSteps == 3));
    Check(stock[1].Total == 0);
}

static void Interrupted()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    stock.Set(new ProductStock(3, 1, 5, 10, shelf: 2, warehouse: 3));
    var picker = new OnlinePicker(roster, stock);
    Check(roster.TryHire(Picker, "hire"));
    Check(picker.TryAccept("order", new Dictionary<int, int> { [3] = 5 }, _ => true));
    Check(picker.TryAdvance(step => step.Units == 2));
    stock.Set(new ProductStock(3, 1, 5, 10, warehouse: 1, transit: 2));
    Check(!picker.TryAdvance(Unexpected));
    Check(picker["order"].Status == OnlineOrderStatus.Waiting && picker["order"].Picked[3] == 2);
    Check(stock.TryMove("delivery", 3, Transit, Warehouse, 2));
    Check(picker.TryAdvance(step => step.Units == 3 && step.Sequence == 2));
    Check(stock[3].Total == 0 && picker["order"].Picked[3] == 5);
    Check(picker.TryAdvance(step => step.Action == PickerAction.Pack));
    Check(picker.TryAdvance(step => step.Action == PickerAction.HandOff));
    Check(!picker.TryAdvance(Unexpected));
}

static void UncertainPicker()
{
    var roster = new EmployeeRoster();
    Check(roster.TryHire(Picker, "hire"));
    var stock = new EmployeeStock();
    stock.Set(new ProductStock(7, 0, 1, 1, shelf: 10));
    var picker = new OnlinePicker(roster, stock);
    var items = new Dictionary<int, int> { [7] = 1 };
    Reject<TimeoutException>(() => picker.TryAccept("accept", items, _ => throw new TimeoutException()));
    Check(picker["accept"].Status == OnlineOrderStatus.Uncertain);
    Check(!picker.TryAccept("accept", items, Unexpected));
    foreach (var action in new[] { PickerAction.TakeFromShelf, PickerAction.Pack, PickerAction.HandOff })
    {
        string id = action.ToString();
        Check(picker.TryAccept(id, items, _ => true));
        if (action != PickerAction.TakeFromShelf)
            Check(picker.TryAdvance(s => s.Action == PickerAction.TakeFromShelf));
        if (action == PickerAction.HandOff) Check(picker.TryAdvance(s => s.Action == PickerAction.Pack));
        int calls = 0;
        Reject<TimeoutException>(() => picker.TryAdvance(s =>
        {
            Check(s.Order.OrderId == id && s.Action == action && ++calls == 1);
            throw new TimeoutException();
        }));
        Check(picker[id].Status == OnlineOrderStatus.Uncertain && calls == 1);
        Check(!picker.TryAdvance(Unexpected));
        Check(!picker.TryAccept(id, items, Unexpected));
    }
    Check(picker.TryAccept("next", items, _ => true));
    for (int i = 0; i < 3; ++i) Check(picker.TryAdvance(s => s.Order.OrderId == "next"));
    Check(picker["next"].Status == OnlineOrderStatus.HandedOff);
    Check(stock[7][Shelf] == 7);
}

static void Boundaries()
{
    var roster = new EmployeeRoster();
    var stock = new EmployeeStock();
    var buyer = new Buyer(roster, stock);
    Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
    Reject<ArgumentOutOfRangeException>(() => new ProductStock(1, 1, 0, 1));
    Reject<ArgumentOutOfRangeException>(() => new ProductStock(1, 1, 5, 1, occupiedBoxes: 1));
    Reject<ArgumentOutOfRangeException>(() => new ProductStock(1, 1, 5, 1, transit: 2, occupiedBoxes: 0));
    Reject<OverflowException>(() => new ProductStock(1, 1, 1, 1, shelf: long.MaxValue, warehouse: 1));
    Reject<ArgumentOutOfRangeException>(() => buyer.TryPurchase("bad", 1, 1, -1, 0, Unexpected));
    Reject<ArgumentOutOfRangeException>(() => roster.TryPay(Picker, 0, -1, Unexpected));
    Check(roster.TryHire(Picker, "p"));
    var picker = new OnlinePicker(roster, stock);
    Reject<ArgumentOutOfRangeException>(() =>
        picker.TryAccept("bad", new Dictionary<int, int> { [1] = -1 }, Unexpected));
    stock.Set(new ProductStock(1, int.MaxValue, int.MaxValue, long.MaxValue));
    Check(!buyer.TryPurchase("debt", 0, long.MinValue, 100, long.MaxValue, Unexpected));
    Check(buyer.TryPurchase("max", 1, long.MaxValue, long.MaxValue, 0,
        order => order.Cost == long.MaxValue && order.Boxes == 1));
}
