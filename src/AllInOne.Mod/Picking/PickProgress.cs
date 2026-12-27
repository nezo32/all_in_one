using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Picking;

// Each bag has its own planner so an expired order, a contested order or an
// unavailable courier cannot leave a stale step at the head of the queue.
internal sealed class PickProgress
{
    private readonly EmployeeStock stock = new();
    private readonly OnlinePicker picker;
    private readonly Dictionary<(int, PickerAction), int> staged = new();
    public OnlineOrder Order { get; }
    public int Count { get; private set; }
    public (int Product, int Missing)? Shortage { get; private set; }

    public PickProgress(EmployeeRoster roster, string id, IReadOnlyDictionary<int, int> requested,
        IReadOnlyDictionary<int, int>? sealedContents = null)
    {
        picker = new OnlinePicker(roster, stock);
        if (sealedContents == null)
        {
            if (!picker.TryAccept(id, requested, _ => true)) throw new InvalidOperationException();
        }
        else
        {
            if (!picker.TryResumePacked(id, requested, sealedContents)) throw new InvalidOperationException();
            foreach (int units in sealedContents.Values) Count = checked(Count + units);
        }
        Order = picker[id];
    }

    public int InBag(int id) => Order.Picked[id] + staged.GetValueOrDefault((id, PickerAction.TakeFromShelf))
        + staged.GetValueOrDefault((id, PickerAction.TakeFromWarehouse));

    public bool Matches(IReadOnlyDictionary<int, int> items)
    {
        if (items.Count != Order.Requested.Count) return false;
        foreach (var pair in Order.Requested)
            if (!items.TryGetValue(pair.Key, out int units) || units != pair.Value) return false;
        return true;
    }

    // Native actions take one piece at a time, possibly from different slots.
    // Restore the pre-step view for the planner until it can commit the batch.
    public bool Advance(Func<int, (long Shelf, long Warehouse)> observe, Func<PickerStep, bool> performOne)
    {
        Shortage = null;
        foreach (var item in Order.Requested)
        {
            int id = item.Key, remaining = item.Value - Order.Picked[id];
            if (remaining == 0) continue;
            var (shelf, warehouse) = observe(id);
            int fromShelf = staged.GetValueOrDefault((id, PickerAction.TakeFromShelf));
            int fromRack = staged.GetValueOrDefault((id, PickerAction.TakeFromWarehouse));
            long missing = remaining - fromShelf - fromRack - shelf - warehouse;
            if (missing > 0) Shortage ??= (id, (int)missing);
            // Replenishment cannot displace a unit already inside the bag.
            stock.Set(new ProductStock(id, 0, 1, 1,
                Math.Min(remaining - fromRack, shelf + fromShelf), warehouse + fromRack));
        }

        bool changed = false;
        bool committed = picker.TryAdvance(step =>
        {
            if (step.ProductId is not int id) return performOne(step);
            var key = (id, step.Action);
            int taken = staged.GetValueOrDefault(key);
            if (taken < step.Units)
            {
                if (!performOne(step)) return false;
                staged[key] = ++taken;
                Count++;
                changed = true;
            }
            if (taken != step.Units) return false;
            staged.Remove(key);
            return true;
        });
        return committed || changed;
    }
}
