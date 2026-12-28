using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Staff;
using static AllInOne.Core.Employees.StockArea;

Run("UID overlap, transit, street, storage and conflicting observations", Stock);
Run("One multi-product shipment, exact contents, no repeat after restocking", Delivery);
Run("Tiered freight, limits, reserve, daily cap across rehire and reset", Funding);
Run("Confirm once, native debit and reentrant callback", Confirm);
Run("Partial delivery, delayed or ambiguous debit and balance precision", Failure);
Run("Immutable scans, duplicate product and shared daily ledger", Rescan);
Run("Delayed native request, wrong debit and cross-worker lockout", Delayed);
Run("Loaded shipment, transit, invoice history and daily spending", Loaded);
Run("Save during partial delivery or pending payment blocks retries", Pending);
Run("Closed PC and disabled manual cart, two products, one delivery and one debit", ControllerTests.Closed);
Run("Native solo without network services, reload, limits, one debit, partial and manual receipts", ControllerTests.NativeSolo);
Run("Native street receipt inside Delivery, proof, exact invoice, prior UID and ambiguity", ControllerTests.NativeReceipt);
Run("Host registration retries after temporary read failure, superseding payments and save", ControllerTests.RegistrationRecovery);
Run("Online and offline Photon rooms require both network services and accepted box count", ControllerTests.RoomServices);
Run("Rack positions, partial boxes and recheck after walking to PC without display services", ControllerTests.Rescan);
Run("Six positions, two racked, two paid, two missing, overlap and transfer to shop floor", ControllerTests.WarehouseOnly);
Run("Unique physical rack slots, shared approach, duplicate references and removal en route", ControllerTests.RackCapacity);
Run("Budget, reserve, limits, time, licenses and PC block and recover", ControllerTests.Gates);
Run("Missing and invalid data, shipping tiers and changing network limit", ControllerTests.Data);
Run("Host, route, conflicting stock, timeout, diagnostics and retry", ControllerTests.Route);
Run("Automatic native payment, reentry and partial delivery", ControllerTests.Payment);
Run("Alternate label, other product, unreachable shop, recovery and one-box cap", ControllerTests.Alternatives);
Run("Missing or unreadable rack anchor before and during walk, full capacity and recovery", ControllerTests.InspectionPoints);
Run("Paid UID missing, carried by a clerk, overlapping lists, then rack vacated", ControllerTests.Carried);
Run("Rack handoff, late and partial carrier, overlapping UIDs, consumption and ambiguous Delivery", ControllerTests.RackHandoff);
Run("Rack record cloned, live box emptied, physical-only fallback and idle hire", ControllerTests.RackClones);
Run("Empty box reset to -1 with matching UID, unknown nonempty box and bounded scans", ControllerTests.RackEmptyReset);
Run("Missing rack UID, independent shortages, safe review and street protection", ControllerTests.RackReview);
Run("Native and Photon save during a rack gap, restore and verify before resuming", ControllerTests.RackCheckpoint);
Run("Order and zone limits, inventory change before debit and final stock check", ControllerTests.RackLimits);
Run("Physical street occupancy at preview, PC and final check, delayed registration and recovery", ControllerTests.RecentStreet);
Run("Native and Photon checkpoint before and after transit gap, repeat load, review and sale", ControllerTests.TransitCheckpoint);
Run("Restored paid UID, active and idle partial scans, delayed registration, zero budget and save", ControllerTests.BeforeFirstScan);
Run("Idle observation throttling, empty shop and overlapping rack inventory", ControllerTests.IdleObservation);
Run("Unreadable inventory at save, recovery and newer manual payment keep separate reviews", ControllerTests.TransitReviewIsolation);
Run("Split manual shipment, reversed order, coalesced payments, PC and budget pauses, real sale", ControllerTests.SplitSupply);
Run("Linked UIDs, unrelated same-product box, 4900/8000/12900/3612900 ms and partial consumption", ControllerTests.SupplyBoundary);
Run("Same 350-cent invoice for 1+2 and 3x1, unrelated UID 777 cannot unlock F2", ControllerTests.SamePrice);
Run("Refusal without effects and complete checkout while buyer walks cancel stale quote", ControllerTests.CancelledCheckout);
Run("Two independent checkouts, overlapping registrations and reused in-flight UID", ControllerTests.TwoReceipts);
Run("Manual supply debit during route, delayed UID, unrelated item purchased once", ControllerTests.ExternalSupply);
Run("Manual debit before first scan, early or delayed arrival, PC and budget gates, recovery", ControllerTests.EarlySupply);
Run("Unlinked, partial, conflicting or stale delivery and ambiguous debit keep review", ControllerTests.ExistingSupply);
Run("Save before Tick, dismissal, day change, budget zero and consumption keep review", ControllerTests.PausedSupply);
Run("Manual receipt while PC is occupied cannot release the next payment", ControllerTests.OccupiedSupply);
Run("Initial scan with loaded carrier, handoff gap and confirmed empty box", ControllerTests.RestoredTransit);
Run("Tier boundary and fee on 50+1, single 51, precision checked before route", ControllerTests.Shipping);
Run("Observed deferred supply request on game or other thread blocks extra debit", ControllerTests.PendingPayment);

static void Run(string test, Action check)
{
    check();
    Console.WriteLine($"PASS {test}");
}

static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? message = null)
{
    if (!ok) throw new InvalidOperationException(message);
}

static bool Unexpected(PurchaseOrder _) => throw new InvalidOperationException("Unexpected order");

static (EmployeeRoster, Procurement) Shop()
{
    var roster = new EmployeeRoster();
    Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
    return (roster, new Procurement(roster));
}

static SessionSnapshot State(EmployeeRoster roster, long budget = 1000, long reserve = 100,
    int limit = 0, int zone = 0) => new(Guid.NewGuid(), 0, limit, zone, budget, reserve, roster.Snapshot());

static List<ShippingRate> Rates() => new() { new(1, 2, 50), new(3, 50, 120) };

static void Stock()
{
    var boxes = new BoxInventory();
    boxes.Observe(1, 3, 10, Transit);
    boxes.Observe(1, 3, 10, Unloading);
    boxes.Observe(1, 3, 10, Warehouse);
    boxes.Observe(1, 3, 10, Transit);
    boxes.Observe(2, 3, 7, Unloading);
    boxes.Observe(3, 3, 10, Transit);
    var product = boxes.Product(3, 3, 10, 150);
    Check(product[Warehouse] == 10 && product[Unloading] == 7 && product[Transit] == 10);
    Check(product.Total == 27 && product.OccupiedBoxes == 3 && product.MissingBoxes == 0);
    var (roster, shop) = Shop();
    Check(!shop.TryOrder(State(roster), 1, 1000, 1, new[] { product }, Rates(), Unexpected));
    try { boxes.Observe(3, 9, 10, Warehouse); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Conflicting UID accepted");
}

static void Delivery()
{
    var before = new BoxInventory();
    before.Observe(4, 3, 10, Warehouse);
    var (roster, shop) = Shop();
    var orderStock = new[] { before.Product(3, 3, 10, 100), before.Product(5, 1, 6, 200) };
    var after = new BoxInventory();
    after.Observe(4, 3, 10, Warehouse);
    var state = State(roster);
    int calls = 0;
    Check(shop.TryOrder(state, 1, 1000, 0, orderStock, Rates(), order =>
    {
        calls++;
        Check(order.Cost == 520 && order.Boxes == 3 && order.Lines.Count == 2);
        after.Observe(5, 3, 10, Unloading);
        after.Observe(5, 3, 10, Transit);
        after.Observe(6, 3, 10, Unloading);
        Check(!after.Received(before, order));
        var wrong = new BoxInventory();
        wrong.Observe(4, 3, 10, Warehouse);
        wrong.Observe(5, 3, 10, Transit);
        wrong.Observe(6, 3, 10, Transit);
        wrong.Observe(7, 5, 5, Transit);
        Check(!wrong.Received(before, order));
        var replaced = new BoxInventory();
        replaced.Observe(5, 3, 10, Transit);
        replaced.Observe(6, 3, 10, Transit);
        replaced.Observe(7, 5, 6, Transit);
        Check(!replaced.Received(before, order));
        replaced.Observe(4, 3, 1, Warehouse);
        Check(!replaced.Received(before, order));
        after.Observe(7, 5, 6, Transit);
        return after.Received(before, order);
    }));
    Check(calls == 1);
    foreach (var area in new[] { Transit, Unloading, Warehouse })
    {
        after.Observe(7, 5, 6, area);
        var current = new[] { after.Product(3, 3, 10, 100), after.Product(5, 1, 6, 200) };
        Check(!shop.TryOrder(state, 1, 480, 2, current, Rates(), Unexpected));
    }
}

static void Funding()
{
    var (roster, shop) = Shop();
    ProductStock[] Shortage() => new[] { new ProductStock(8, 9, 8, 100) };
    var state = State(roster, 400, 100, 3, 50);
    Check(!shop.TryOrder(state, 1, 900, 50, Shortage(), Rates(), Unexpected));
    Check(!shop.TryOrder(state, 1, 100, 49, Shortage(), Rates(), Unexpected));
    Check(!shop.TryOrder(state, 1, 249, 49, Shortage(), Rates(), Unexpected));
    Check(!shop.TryOrder(state, 1, 900, 49, Shortage(), new(), Unexpected));
    int attempts = 0;
    Check(!shop.TryOrder(state, 1, 900, 49, Shortage(), Rates(), _ => { attempts++; return false; }));
    Check(attempts == 1);
    Check(!shop.TryOrder(state, 1, 900, 49, Array.Empty<ProductStock>(), Rates(), Unexpected));
    Check(shop.TryOrder(state, 1, 900, 49, Shortage(), Rates(), o => o.Boxes == 2 && o.Cost == 250));
    Check(roster.TryFire(EmployeeRole.Buyer, "fire"));
    Check(!shop.TryOrder(State(roster), 1, 900, 0, Shortage(), Rates(), Unexpected));
    Check(roster.TryHire(EmployeeRole.Buyer, "return"));
    Check(shop.TryOrder(state, 1, 900, 0, Shortage(), Rates(), o => o.Boxes == 1 && o.Cost == 150));
    Check(!shop.TryOrder(state, 1, 900, 0, Shortage(), Rates(), Unexpected));
    Check(shop.TryOrder(State(roster, limit: 3), 2, 900, 0, Shortage(), Rates(), o => o.Boxes == 3 && o.Cost == 420));
}

static PurchaseOrder Invoice(string id = "sample") =>
    new(id, new List<PurchaseLine> { new(new ProductStock(2, 1, 1, 345), 1) }, 1, 395);

static void Confirm()
{
    var (_, shop) = Shop();
    var invoice = Invoice();
    float balance = 20;
    int deliveries = 0, charges = 0;
    bool Deliver()
    {
        deliveries++;
        Check(!shop.Settle(invoice, 0, balance, () => balance, Deliver, _ => charges++));
        return true;
    }
    Check(shop.Settle(invoice, 100, balance, () => balance, Deliver, amount =>
    {
        StaffFunds.Observe(-amount, false, true);
        StaffFunds.Observe(-amount, false, true, request: true);
        balance -= amount;
        charges++;
    }));
    Check(deliveries == 1 && charges == 1 && Procurement.Cents(balance) == 1605);
    Check(!shop.Settle(Invoice(), 100, balance, () => balance, Deliver, _ => charges++));
    Check(deliveries == 1 && !shop.Uncertain);
    Check(shop.Settle(Invoice("second"), 100, balance, () => balance, () =>
    {
        StaffFunds.Observe(-3.95f, false, true);
        balance -= 3.95f;
        return true;
    }, _ => charges++));
    Check(charges == 1 && Procurement.Cents(balance) == 1210 && !shop.Uncertain);
}

static void Rescan()
{
    var (roster, shop) = Shop();
    var shelf = new ProductStock(5, 2, 10, 100, shelf: 200, transit: 10);
    var observed = new[] { shelf };
    var state = State(roster, 150);
    Check(!shop.TryOrder(state, 1, 900, 0, new[] { shelf, shelf }, Rates(), Unexpected));
    Check(!shop.TryOrder(state, 1, 900, 0, observed, Rates(), _ => false));
    Check(shop.TryOrder(state, 1, 900, 0, observed, Rates(), order =>
    {
        Check(!shop.TryOrder(state, 2, 900, 0, Array.Empty<ProductStock>(), Rates(), Unexpected));
        return order.Boxes == 1 && order.Cost == 150;
    }));
    Check(shelf[Transit] == 10 && shelf.RackSlots == 2);
    var replacement = new EmployeeRoster(roster.Ledger);
    Check(replacement.TryHire(EmployeeRole.Buyer, "new host"));
    var resumed = new Procurement(replacement);
    Check(!resumed.TryOrder(State(replacement, 150), 1, 900, 0, observed, Rates(), Unexpected));
    Check(resumed.TryOrder(State(replacement, 150), 2, 900, 0, observed, Rates(), o => o.Boxes == 1));
    Check(!resumed.TryOrder(State(replacement), 1, 900, 0, observed, Rates(), Unexpected));
}

static void Delayed()
{
    foreach (var fault in new[] { "pending", "request", "reordered", "other", "wrong", "missing", "twice", "stale" })
    {
        var (roster, shop) = Shop();
        int deliveries = 0, withdrawals = 0;
        float balance = 10;
        bool Deliver()
        {
            deliveries++;
            if (fault == "pending") StaffFunds.Observe(-3.95f, false, true);
            if (fault == "request") StaffFunds.Observe(-3.95f, false, true, request: true);
            if (fault == "reordered")
            {
                StaffFunds.Observe(-3.95f, false, true, request: true);
                StaffFunds.Observe(-3.95f, false, true);
                balance -= 3.95f;
            }
            if (fault == "other") StaffFunds.Observe(-3.95f, true, false);
            if (fault == "wrong") StaffFunds.Observe(-4f, false, true);
            if (fault == "twice")
            {
                StaffFunds.Observe(-3.95f, false, true);
                StaffFunds.Observe(-3.95f, false, true);
            }
            if (fault is "other" or "wrong" or "missing" or "twice") balance -= 3.95f;
            if (fault == "stale") balance = float.NaN;
            return true;
        }
        Check(!shop.Settle(Invoice(), 0, balance, () => balance, Deliver, _ => withdrawals++));
        balance = 6.05f;
        var replacement = new Procurement(roster);
        Check(replacement.Uncertain && !replacement.Settle(Invoice(), 0, balance, () => balance, Deliver,
            _ => withdrawals++));
        Check(!new StaffFunds(roster.Ledger).TryDebit(100, () => balance, _ => withdrawals++));
        Check(!roster.TryHire(EmployeeRole.Picker, "blocked"));
        Check(roster.TryFire(EmployeeRole.Buyer, "allowed"));
        Check(deliveries == 1 && withdrawals == 0);
    }
}

static void Failure()
{
    var invoice = Invoice();
    foreach (int fault in new[] { 0, 1, 2, 3, 4 })
    {
        var (_, shop) = Shop();
        float balance = 20;
        int deliveries = 0, charges = 0;
        bool Deliver()
        {
            deliveries++;
            if (fault == 1) balance -= 2;
            if (fault == 2) throw new ApplicationException();
            return fault != 0;
        }
        void Debit(float amount)
        {
            charges++;
            if (fault == 3) throw new ApplicationException();
        }
        bool Attempt() => shop.Settle(invoice, 0, balance, () => balance, Deliver, Debit);
        Check(!shop.Settle(invoice, 0, balance + 1, () => balance, Deliver, Debit));
        Check(!shop.Settle(invoice, 0, 1e12f, () => 1e12f, Deliver, Debit));
        Check(!shop.Settle(invoice, 1606, balance, () => balance, Deliver, Debit));
        Check(!shop.Uncertain && deliveries == 0);
        try { Check(!Attempt()); }
        catch (ApplicationException) when (fault is 2 or 3) { }
        Check(shop.Uncertain && !Attempt() && deliveries == 1 && charges == (fault >= 3 ? 1 : 0));
    }
}

static SessionHost Open(ShopState? saved) => SessionHost.Restore(saved,
    (_, _) => throw new InvalidOperationException("Unexpected staff action"));

static void Loaded()
{
    var host = Open(new ShopState { DailyBudget = 300, MinimumBalance = 100,
        Roster = new RosterSnapshot(true, false, null, null) });
    var shop = new Procurement(host.Roster);
    var missing = new[] { new ProductStock(8, 1, 10, 100) };
    float balance = 10;
    int debits = 0;
    PurchaseOrder? receipt = null;
    bool Submit(PurchaseOrder order)
    {
        receipt = order;
        return shop.Settle(order, 100, balance, () => balance, () => true, amount =>
        {
            debits++;
            StaffFunds.Observe(-amount, false, true);
            balance -= amount;
        });
    }
    Check(shop.TryOrder(host.Snapshot(), 7, 1000, 0, missing, Rates(), Submit));
    var saved = new ShopState { PickerUncertain = true };
    saved.Racks.Add(("left", "right"));
    host.Capture(saved);
    Check(saved.Day == 7 && saved.Spent == 150 && !saved.Uncertain &&
        saved.Placed.SetEquals(new[] { receipt!.OrderId }) && saved.Invoices.SetEquals(saved.Placed));
    var loaded = Open(saved);
    shop = new Procurement(loaded.Roster);
    saved.Invoices.Clear();
    saved.Placed.Clear();
    Check(!Submit(receipt!) && debits == 1);
    var stock = new EmployeeStock();
    stock.Set(missing[0]);
    Check(!new Buyer(loaded.Roster, stock).TryPurchase(receipt!.OrderId, 7, 850, 300, 100, Unexpected));
    var boxes = new BoxInventory();
    foreach (var area in new[] { Transit, Unloading, Warehouse })
    {
        boxes.Observe(123, 8, 10, area);
        var observed = new[] { boxes.Product(8, 1, 10, 100) };
        Check(!shop.TryOrder(loaded.Snapshot(), 7, 850, 0, observed, Rates(), Unexpected));
    }
    Check(!shop.TryOrder(State(loaded.Roster, 149), 7, 850, 0, missing, Rates(), Unexpected));
    Check(!shop.TryOrder(State(loaded.Roster, 299), 7, 850, 0, missing, Rates(), Unexpected));
    Check(shop.TryOrder(loaded.Snapshot(), 7, 850, 0, missing, Rates(), Submit));
    Check(!shop.TryOrder(loaded.Snapshot(), 7, 700, 0, missing, Rates(), Unexpected));
    Check(saved.Spent == 150 && saved.Invoices.Count == 0 && saved.Placed.Count == 0);
    loaded.Capture(saved);
    Check(saved.Spent == 300 && saved.Invoices.Count == 2 && saved.Placed.SetEquals(saved.Invoices));
    Check(saved.PickerUncertain && saved.Racks.Count == 1);
    Check(shop.TryOrder(loaded.Snapshot(), 8, 700, 0, missing, Rates(), Submit));
    Check(debits == 3 && balance == 5.5f);
    loaded.Capture(saved);
    Check(saved.Day == 8 && saved.Spent == 150 && saved.Invoices.Count == 3);
}

static void Pending()
{
    foreach (bool delivered in new[] { false, true })
    {
        var host = Open(new ShopState { DailyBudget = 300, Roster = new RosterSnapshot(true, false, null, null) });
        var shop = new Procurement(host.Roster);
        var missing = new[] { new ProductStock(8, 1, 10, 100) };
        var nested = new ShopState();
        var failed = new ShopState();
        int deliveries = 0, debits = 0;
        Check(!shop.TryOrder(host.Snapshot(), 7, 1000, 0, missing, Rates(), order =>
            shop.Settle(order, 0, 10, () => 10, () =>
            {
                deliveries++;
                host.Capture(nested);
                return delivered;
            }, _ => debits++)));
        host.Capture(failed);
        foreach (var checkpoint in new[] { nested, failed })
        {
            var reload = Open(checkpoint);
            var buyer = new Procurement(reload.Roster);
            Check(buyer.Uncertain && !buyer.TryOrder(reload.Snapshot(), 8, 1000, 0, missing, Rates(), Unexpected));
            Check(!reload.TryPay(EmployeeRole.Buyer, 8, 5, _ => throw new Exception()));
            Check(!reload.Roster.TryHire(EmployeeRole.Picker, "blocked"));
            Check(reload.Roster.TryFire(EmployeeRole.Buyer, "allowed"));
        }
        Check(deliveries == 1 && debits == (delivered ? 1 : 0));
        var clean = Open(null);
        clean.Capture(failed);
        Check(!failed.Uncertain && failed.Day == null && failed.Spent == 0 && !failed.Roster.BuyerHired);
    }
}
