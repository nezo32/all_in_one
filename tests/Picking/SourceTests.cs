using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Mod.Picking;

internal static partial class RecoveryTests
{
    private static void ShelfApproach()
    {
        foreach (bool jitter in new[] { false, true })
        {
            using var w = new World();
            w.Shelf.Jitter = jitter;
            w.Run(15);
            w.Delivered(1);
            Check(w.Shelf.Attempts == 1 && w.Shelf.ProductCount == 1 && w.Link.Takes == 1 &&
                w.Rack.TotalProductCount == 1 && w.Rack.Attempts == 0,
                $"A changing InteractionPosition prevented or repeated the first shelf take (jitter={jitter})");
        }
        Console.WriteLine("PASS first shelf take and handoff once with fixed or changing InteractionPosition");
    }

    private static void RepeatedSources()
    {
        foreach (bool shelf in new[] { true, false })
        foreach (bool duplicate in new[] { true, false })
        {
            using var w = new World(2);
            w.Shelf.ProductCount = shelf ? 1 : 0;
            w.Rack.Boxes[0].ProductCount = shelf ? 0 : 1;
            DisplaySlot? otherShelf = null;
            RackSlot? otherRack = null;
            if (shelf)
            {
                otherShelf = duplicate ? w.Shelf.Wrap() : new DisplaySlot { ProductCount = 1 };
                DisplayManager.Instance.Others.Add(otherShelf);
            }
            else
            {
                otherRack = duplicate ? w.Rack.Wrap() : new RackSlot();
                RackManager.Instance.Others.Add(otherRack);
            }
            OrderManager.Instance.GeneratedOrderLists.Add(new OrderListData(102, new OrderData(7, 1)));
            w.Run(15);
            int units = duplicate ? 1 : 2;
            int order = duplicate ? 102 : 101;
            string scenario = $"shelf={shelf}, duplicate={duplicate}, status={w.Status}";
            var parcel = w.Courier.m_Parcels.SingleOrDefault();
            Check(w.Review == null && w.Courier.IsDispatched && w.Courier.ReceiveCalls == 1 &&
                parcel?.Order.ID == order && parcel.Bag == w.Bag &&
                w.Bag.ProductCount == units && w.Bag.CreateInstanceDataCopy().All(item => item.ProductID == 7) &&
                w.Link.Labels == 1, $"Wrong or partial parcel, expected {order} ({scenario})");
            // The duplicate rack wrappers also share one network component.
            int rackUpdates = w.Rack.OwnRack.RackUpdates;
            if (!duplicate && otherRack != null) rackUpdates += otherRack.OwnRack.RackUpdates;
            Check(w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 0 &&
                (otherShelf?.ProductCount ?? 0) == 0 && (otherRack?.TotalProductCount ?? 0) == 0 &&
                w.Shelf.Attempts + (otherShelf?.Attempts ?? 0) == (shelf ? units : 0) &&
                w.Rack.Attempts + (otherRack?.Attempts ?? 0) == (shelf ? 0 : units) &&
                w.Link.Takes == (shelf ? units : 0) && rackUpdates == (shelf ? 0 : units),
                $"Unexpected withdrawal or publication ({scenario})");

            // A later observation must see a replenished slot even on the same scanner.
            var roster = new EmployeeRoster();
            Check(roster.TryHire(EmployeeRole.Picker, "hire"), "Missing picker in the restock test");
            var sources = new PickSources(new PickerBag(roster, () => true, w.Order, new() { [7] = 2 }));
            Check(sources.Observe(7) == (0, 0), $"Depleted stock still available ({scenario})");
            if (shelf) w.Shelf.ProductCount = 1;
            else w.Rack.Boxes[0].ProductCount = 1;
            for (int i = 0; i < 2; ++i)
                Check(sources.Observe(7) == (shelf ? (1, 0) : (0, 1)), $"Restock lost or counted twice ({scenario})");
        }
        Console.WriteLine("PASS one native shelf/rack through two wrappers, two slots at one approach, orders 101/102, restock");
    }
}
