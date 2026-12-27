using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Picking;
using static AllInOne.Core.Employees.PickerAction;

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Picking invariant failed");
}

var roster = new EmployeeRoster();
Check(roster.TryHire(EmployeeRole.Picker, "hire"));
var first = new PickProgress(roster, "1", new Dictionary<int, int> { [1] = 5 });
var other = new PickProgress(roster, "2", new Dictionary<int, int> { [2] = 1 });
bool Never(PickerStep _) => throw new InvalidOperationException("Unexpected native action");
Check(!first.Advance(_ => (2, 2), Never) && first.Order.Status == OnlineOrderStatus.Waiting);
Check(other.Advance(_ => (1, 0), s => s.Action == TakeFromShelf));
Check(other.Advance(_ => (0, 0), s => s.Action == Pack));
Check(!other.Advance(_ => (0, 0), s => { Check(s.Action == HandOff); return false; }));
Check(other.Order.Status == OnlineOrderStatus.Packed);
Check(other.Advance(_ => (0, 0), s => s.Action == HandOff));
Check(!other.Advance(_ => (0, 0), Never) && other.Order.Status == OnlineOrderStatus.HandedOff);
Console.WriteLine("PASS shortage, second order, unavailable courier and single handoff");

Check(!first.Advance(_ => (2, 3), _ => false) && first.Count == 0);
Check(first.Advance(_ => (2, 3), s => s.Action == TakeFromShelf));
Check(first.InBag(1) == 1 && first.Order.Picked[1] == 0);
Check(!first.Advance(_ => (0, 3), Never));
Check(first.Advance(_ => (1, 3), s => s.Action == TakeFromShelf));
Check(first.Order.Picked[1] == 2);
for (int i = 3; i > 0; --i)
    Check(first.Advance(_ => (0, i), s => s.Action == TakeFromWarehouse));
Check(first.Count == 5 && first.InBag(1) == 5 && first.Order.Picked[1] == 5);
Check(first.Advance(_ => (0, 0), s => s.Action == Pack));
Check(first.Advance(_ => (0, 0), s => s.Action == HandOff));
Console.WriteLine("PASS walk, partial step, stock loss, replenishment, shelf then warehouse");

var changed = new PickProgress(roster, "3", new Dictionary<int, int> { [7] = 3 });
Check(changed.Advance(_ => (0, 4), s => s.Action == TakeFromWarehouse));
Check(changed.Advance(_ => (12, 3), s => s.Action == TakeFromShelf));
Check(changed.Advance(_ => (11, 3), s => s.Action == TakeFromShelf));
Check(changed.Advance(_ => (10, 3), Never)); // commit the staged warehouse piece
Check(changed.Count == 3 && changed.InBag(7) == 3);
Check(roster.TryFire(EmployeeRole.Picker, "fire"));
Check(!changed.Advance(_ => (0, 0), Never));
Check(roster.TryHire(EmployeeRole.Picker, "hire again"));
Check(changed.Advance(_ => (0, 0), s => s.Action == Pack));
Console.WriteLine("PASS replenishment mid-warehouse, no excess withdrawal, roster gate");

// Exercise switches between different products and both sources. A mutation is
// occasionally refused to model a busy slot at the end of a walk.
var random = new Random(1251);
for (int run = 0; run < 500; ++run)
{
    var wanted = new Dictionary<int, int> { [0] = random.Next(1, 8), [1] = random.Next(1, 8) };
    var progress = new PickProgress(roster, run.ToString(), wanted);
    int[] actual = { 0, 0 };
    int labels = 0, deliveries = 0;
    for (int tick = 0; tick < 100; ++tick)
    {
        var shelf = new[] { random.Next(7), random.Next(7) };
        var rack = new[] { random.Next(7), random.Next(7) };
        if (tick > 60) rack[0] = rack[1] = 10;
        progress.Advance(id => (shelf[id], rack[id]), step =>
        {
            if (tick < 60 && random.Next(4) == 0) return false;
            if (step.ProductId is int id)
            {
                Check(labels == 0 && actual[id] < wanted[id]);
                Check(step.Action == TakeFromShelf ? shelf[id] > 0 : shelf[id] == 0 && rack[id] > 0);
                ++actual[id];
            }
            else if (step.Action == Pack)
            {
                Check(actual[0] == wanted[0] && actual[1] == wanted[1] && ++labels == 1);
            }
            else Check(labels == 1 && ++deliveries == 1);
            return true;
        });
        Check(progress.InBag(0) == actual[0] && progress.InBag(1) == actual[1]);
    }
    Check(deliveries == 1);
}
Console.WriteLine("PASS 500 deterministic changing-stock scenarios");

var claim = new PickReservation();
int registrations = 0;
bool UnexpectedLookup() => throw new InvalidOperationException("Unexpected network lookup");
Check(claim.Available(false, false, UnexpectedLookup));
Check(!claim.Reserve(() => registrations++));
Check(!claim.Available(false, false, () => false));
Check(!claim.Available(true, false, () => true));
Check(claim.Available(false, false, () => true));
Check(claim.Reserve(() => registrations++) && registrations == 1);
Check(!claim.Available(true, true, UnexpectedLookup));
Check(claim.Available(false, true, UnexpectedLookup));
Check(claim.Release() && !claim.Release());
Console.WriteLine("PASS registration delay, missing confirmation, competing claim and offline ownership");

var ticket = new PickTicket(5, 7, 123);
Check(!ticket.Touched(roster.Ledger));
ticket.Mark(roster.Ledger);
var replacement = new EmployeeRoster(roster.Ledger);
Check(new PickTicket(5, 7, 123).Touched(replacement.Ledger));
Check(!new PickTicket(5, 8, 123).Touched(replacement.Ledger));
Check(!ticket.Touched(new ShopLedger()));
Check(first.Matches(new Dictionary<int, int> { [1] = 5 }));
Check(!first.Matches(new Dictionary<int, int> { [1] = 4 }));
Check(!first.Matches(new Dictionary<int, int> { [2] = 5 }));
Console.WriteLine("PASS same-shop rebuild, new order, new shop and changed manifest");

foreach (string scenario in new[] { "ok", "broadcast throws", "new holder throws", "new holder",
    "receive throws", "receive rejects" })
{
    var progress = new PickProgress(roster, scenario, new Dictionary<int, int> { [1] = 1 });
    Check(progress.Advance(_ => (1, 0), s => s.Action == TakeFromShelf));
    Check(progress.Advance(_ => (0, 0), s => s.Action == Pack));
    var handover = new BagHandover();
    string holder = "picker";
    int drops = 0, receipts = 0, dispatches = 0;
    bool Give(PickerStep step)
    {
        Check(step.Action == HandOff);
        handover.Receive(() =>
        {
            holder = scenario.StartsWith("new holder") ? "player" : "";
            if (scenario is "broadcast throws" or "new holder throws") throw new TimeoutException();
        }, () => holder == "", () => ++drops, () =>
        {
            ++receipts;
            if (scenario == "receive throws") throw new TimeoutException();
            return scenario != "receive rejects";
        });
        ++dispatches;
        return true;
    }
    bool failed = false;
    try { progress.Advance(_ => (0, 0), Give); }
    catch (TimeoutException) when (scenario.EndsWith("throws")) { failed = true; }
    catch (InvalidOperationException) when (scenario is "new holder" or "receive rejects") { failed = true; }
    Check(failed == (scenario != "ok"));
    Check(progress.Order.Status == (failed ? OnlineOrderStatus.Uncertain : OnlineOrderStatus.HandedOff));
    Check(!progress.Advance(_ => (0, 0), Give));
    Check(drops == (scenario == "broadcast throws" ? 1 : 0));
    Check(handover.Started == (scenario is "ok" or "receive throws" or "receive rejects"));
    Check(receipts == (handover.Started ? 1 : 0) && dispatches == (failed ? 0 : 1));
}
Console.WriteLine("PASS drop only after failed release of a free bag, never reclaim or retry a courier handoff");

foreach (string scenario in new[] { "ok", "add refused", "add throws", "withdraw refused",
    "withdraw throws before", "withdraw throws after", "sync throws", "concurrent stock change" })
{
    int rack = 3, bag = 1, attempts = 0, updates = 0;
    bool moved = false, failed = false;
    try
    {
        moved = RackTransfer.TakeOne(rack, () => rack, () =>
        {
            if (scenario == "add refused") return;
            ++bag;
            if (scenario == "add throws") throw new TimeoutException();
            if (scenario == "concurrent stock change") ++rack;
        }, () => bag == 2, () => --bag, () =>
        {
            ++attempts;
            if (scenario == "withdraw refused") return;
            if (scenario == "withdraw throws before") throw new TimeoutException();
            --rack;
            if (scenario == "withdraw throws after") throw new TimeoutException();
        }, () =>
        {
            ++updates;
            if (scenario == "sync throws") throw new TimeoutException();
        });
    }
    catch (TimeoutException) { failed = true; }
    catch (InvalidOperationException) when (scenario == "add refused") { failed = true; }
    Check(failed == (scenario.Contains("throws") || scenario == "add refused"));
    Check(moved == (scenario == "ok"));
    Check(attempts == (scenario.StartsWith("add") || scenario == "concurrent stock change" ? 0 : 1));
    bool applied = scenario is "ok" or "withdraw throws after" or "sync throws";
    Check(updates == (applied ? 1 : 0) && bag == (applied ? 2 : 1));
    Check(rack + bag == (scenario == "concurrent stock change" ? 5 : 4));
}
Console.WriteLine("PASS rack and bag conservation across refusals, exceptions and concurrent changes");
