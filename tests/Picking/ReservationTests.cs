using System;
using System.Linq;
using Photon.Pun;
using SupermarketSimulator.Courier;

internal static partial class RecoveryTests
{
    private static string PendingHandover(World w)
    {
        EmployeeManager.Instance.ActiveCouriers.Clear();
        w.Run(4);
        Check(w.Network.m_WorkInfo[101].Count == 0 && w.Link.Takes == 1 && w.Link.Labels == 1 &&
            w.Bag.IsTagAttached && w.Status == "Нужен курьер", "Expected a parked, sealed package");
        w.Network.Echo = false;
        EmployeeManager.Instance.ActiveCouriers.Add(w.Courier);
        w.Tick(3000);
        Check(w.Network.Registrations == 2 && w.Status == "Принимаю заказ", "No handoff registration");
        return w.Network.Worker;
    }

    private static void DelayedReservations()
    {
        foreach (int delay in new[] { 4500, 4999, 5000, 5001, 5500 })
        {
            using var w = new World();
            string old = PendingHandover(w);
            var bag = w.Bag;
            w.Tick(delay);
            Check(w.Review == null && w.Courier.ReceiveCalls == 0, $"Lost seal at {delay} ms ({w.Status})");
            w.Network.m_WorkInfo[101].Add(old);
            w.Network.Echo = true;
            w.Tick();
            if (delay >= 5000)
                Check(w.Courier.ReceiveCalls == 0 && w.Network.Worker != old &&
                    w.Network.m_WorkInfo[101].SetEquals([w.Network.Worker]),
                    $"A stale confirmation authorized handoff after {delay} ms");
            w.Tick(3600000);
            w.Run(5);
            w.Delivered(1);
            Check(w.Bag == bag && w.Link.Takes == 1 && w.Shelf.ProductCount == 1 &&
                w.Rack.TotalProductCount == 1 && w.Review == null, $"Replayed order at {delay} ms");
            w.Dispose();
            Check(w.Network.m_WorkInfo[101].Count == 0, "Reservation leaked after dispatch");
        }
        Console.WriteLine("PASS handoff reservation at 4500, 4999, 5000, 5001 and 5500 ms, one original sealed bag");
        CancelDuringDelay();
        LateUnregister();
        ContestedHandoff();
        LateTicketBoundaries();
        OrderPriority();
    }

    private static void LateUnregister()
    {
        using (var w = new World())
        {
            string old = PendingHandover(w);
            w.Tick(5500);
            w.Tick();
            string retry = w.Network.Worker;
            w.Network.m_WorkInfo[101].Add(old);
            w.Tick(5500);
            Check(retry != old && w.Network.m_WorkInfo[101].Count == 0 &&
                w.Courier.ReceiveCalls == 0, "Consumed a stale echo in place of a fresh one");
            w.Network.m_WorkInfo[101].Add(retry);
            w.Run(8);
            w.Delivered(1);
            Check(w.Network.Registrations == 3, "Every slow echo caused another timeout");
        }
        foreach (bool newShop in new[] { false, true })
        {
            using var w = new World();
            if (newShop) SaveManager.Instance.IsSaveFileLoaded = false;
            string old = PendingHandover(w);
            w.Tick(5500);
            w.Network.Echo = true;
            w.Network.DelayRelease = true;
            w.Network.m_WorkInfo[101].Add(old);
            w.Run(12);
            Check(w.Review == null && w.Network.Releases == 2 && w.Network.Registrations == 2 &&
                w.Network.m_WorkInfo[101].SetEquals([old]) && w.Courier.ReceiveCalls == 0,
                "Repeated or bypassed a pending registration release");
            w.Network.m_WorkInfo[101].Remove(old);
            w.Network.DelayRelease = false;
            w.Run(12);
            w.Delivered(1);
        }
        foreach (string mode in new[] { "moved", "replaced", "receipt interrupted" })
        {
            using var w = new World();
            string old = PendingHandover(w);
            if (mode == "receipt interrupted")
            {
                w.Network.m_WorkInfo[101].Add(old);
                w.Courier.Receipt = bag =>
                {
                    w.Courier.m_Parcels.Add(new(w.Order, 1, bag));
                    w.Allowed = false;
                    return true;
                };
                w.Tick();
            }
            w.RevokeHost();
            if (mode == "moved") w.Bag.transform.position = new(50);
            if (mode == "replaced")
            {
                var replacement = new OrderPaperBag { OrderData = w.Order };
                replacement.AddProduct(7);
                w.Bags[0] = replacement;
            }
            w.Network.m_WorkInfo[101].Add(old);
            w.Network.Echo = true;
            w.Allowed = true;
            w.Run(10);
            Check(w.Review == 101 && w.Network.m_WorkInfo[101].Count == 0 && w.Link.Takes == 1 &&
                w.Link.Labels == 1 && w.Courier.ReceiveCalls == (mode == "receipt interrupted" ? 1 : 0) &&
                !w.Courier.IsDispatched, $"Host resumed a disputed parcel after {mode}");
        }
        Console.WriteLine("PASS delayed unregister, unsaved shop, reconnect with changed package or interrupted receipt");
    }

    private static void CancelDuringDelay()
    {
        foreach (string mode in new[] { "fire", "reload", "disconnect", "late after retry", "late after receipt" })
        {
            using var w = new World();
            string old = PendingHandover(w);
            var bag = w.Bag;
            if (mode == "fire") { w.Fire(); w.Run(2); }
            if (mode == "reload") w.Reload();
            if (mode == "disconnect")
            {
                w.RevokeHost();
                Check(w.Network.Registrations == 2 && w.Courier.ReceiveCalls == 0, "Revoked host acted");
                w.Allowed = true;
            }
            if (mode.StartsWith("late")) w.Tick(5500);
            w.Network.Echo = true;
            // First recovery scan misses the delayed registration.
            w.Tick();
            string current = w.Network.Worker;
            if (mode == "late after receipt") { w.Tick(); w.Delivered(1); }
            w.Network.m_WorkInfo[101].Add(old);
            w.Tick();
            Check(!w.Network.m_WorkInfo[101].Contains(old), $"Lost cancellation after {mode}");
            if (mode == "fire")
            {
                Check(w.Network.Registrations == 2 && w.Courier.ReceiveCalls == 0 && bag.Interactable,
                    "Dismissed picker handled a parcel");
                w.Rehire();
            }
            else Check(current != old, $"Reused a cancelled registration after {mode}");
            w.Run(12);
            w.Delivered(1);
            Check(w.Bag == bag && w.Link.Takes == 1 && w.Shelf.ProductCount == 1 &&
                w.Rack.TotalProductCount == 1 && w.Review == null, $"Wrong package after {mode}");
        }
        foreach (bool disconnect in new[] { false, true })
        {
            using var w = new World();
            w.Network.Echo = false;
            w.Tick();
            string old = w.Network.Worker;
            if (disconnect) { w.RevokeHost(); w.Allowed = true; }
            w.Fire();
            w.Tick();
            w.Network.m_WorkInfo[101] = [old, "aio-picker-foreign"];
            w.Tick();
            Check(w.Network.m_WorkInfo[101].SetEquals(["aio-picker-foreign"]) &&
                w.Link.Takes == 0 && w.Bags.Count == 0, "Wrong initial registration cleanup");
        }
        Console.WriteLine("PASS late claims after dismissal, rehire, save, disconnect, retry and confirmed receipt");
    }

    private static void ContestedHandoff()
    {
        foreach (string mode in new[] { "other worker", "player", "courier", "duplicate", "contents",
            "holder", "moved", "changed order", "accepted then error" })
        {
            using var w = new World();
            string old = PendingHandover(w);
            var bag = w.Bag;
            w.Tick(5500);
            w.Network.m_WorkInfo[101].Add(old);
            w.Network.Echo = true;
            switch (mode)
            {
                case "other worker": w.Network.m_WorkInfo[101].Add("aio-picker-foreign"); break;
                case "player": CourierManager.Instance.m_PlayerClaimedOrders.Add(101); break;
                case "courier": w.Courier.m_Parcels.Add(new(w.Order, 1, bag)); break;
                case "duplicate": w.Bags.Add(new() { OrderData = w.Order }); break;
                case "contents": bag.RemoveProductById(7); bag.AddProduct(8); break;
                case "holder": bag.NetworkOrderPaperBag.SetHolder("player"); break;
                case "moved": bag.transform.position = new(93); break;
                case "changed order": w.Order.OrderItems[0] = new(7, 2); break;
                case "accepted then error":
                    w.Courier.Receipt = received =>
                    {
                        w.Courier.m_Parcels.Add(new(w.Order, 1, received));
                        throw new TimeoutException();
                    };
                    break;
            }
            w.Run(10);
            w.Reload();
            w.Run(10);
            Check(w.Review == 101 && w.Courier.ReceiveCalls == (mode == "accepted then error" ? 1 : 0) &&
                !w.Courier.IsDispatched && w.Link.Takes == 1 && w.Link.Labels == 1 && w.Shelf.ProductCount == 1 &&
                bag.ProductCount == 1 && (mode == "other worker"
                    ? w.Network.m_WorkInfo[101].SetEquals(["aio-picker-foreign"]) : w.Network.m_WorkInfo[101].Count == 0),
                $"Changed or replayed a disputed order ({mode})");
            if (mode == "holder") Check(bag.NetworkOrderPaperBag.m_Holder == "player", "Released a player's bag");
        }
        Console.WriteLine("PASS competing workers, player and courier, duplicate, changed or disputed late package");
    }

    private static void LateTicketBoundaries()
    {
        foreach (string mode in new[] { "day", "time", "slot", "room" })
        {
            using var w = new World();
            string old = PendingHandover(w);
            w.Fire();
            w.Tick();
            if (mode == "slot") SaveManager.Instance.m_SlotInfo.SlotIndex++;
            if (mode == "room") { w.RevokeHost(); PhotonNetwork.CurrentRoom = new(1); w.Allowed = true; w.Fire(); }
            if (mode is "day" or "time")
                OrderManager.Instance.GeneratedOrderLists[0] = new(101, new OrderData(7, 1))
                    { OrderDay = mode == "day" ? 2 : 1, OrderTime = mode == "time" ? 2 : 1 };
            w.Network.m_WorkInfo[101] = [old, "player"];
            w.Run(4);
            Check(w.Network.m_WorkInfo[101].SetEquals([old, "player"]) &&
                w.Courier.ReceiveCalls == 0 && w.Link.Takes == 1, $"Late cleanup crossed {mode}");
            if (mode is "day" or "time")
            {
                var original = w.Bag;
                w.Network.m_WorkInfo[101].Clear();
                w.Network.Echo = true;
                w.Rehire();
                w.Run(12);
                Check(w.Bags.Count == 2 && w.Bags.Contains(original) && original.ProductCount == 1 &&
                    w.Courier.m_Parcels.Single().Order == w.Order && w.Courier.m_Parcels.Single().Bag != original &&
                    w.Link.Takes == 2 && w.Link.Labels == 2, $"An old sealed bag shadowed a new {mode} ticket");
            }
        }
        Console.WriteLine("PASS cancelled tokens stay scoped to room, shop slot, order day and time, number reuse");
    }

    private static void OrderPriority()
    {
        using var w = new World();
        string old = PendingHandover(w);
        var first = w.Bag;
        var orders = OrderManager.Instance.GeneratedOrderLists;
        var second = new OrderListData(102, new OrderData(7, 1));
        orders.Add(second);
        var otherCourier = new Courier();
        EmployeeManager.Instance.ActiveCouriers.Add(otherCourier);
        w.Network.Echo = true;
        w.Run(2);
        Check(w.Network.m_WorkInfo[102].Count == 1 && w.Shelf.ProductCount == 0 &&
            w.Courier.ReceiveCalls == 0 && first.ProductCount == 1, "Earlier pending echo starved later work");
        w.Network.m_WorkInfo[101].Add(old);
        w.Tick();
        Check(w.Courier.m_Parcels.Single().Bag == first && otherCourier.ReceiveCalls == 0 &&
            w.Network.m_WorkInfo[102].Count == 1, "Earlier ready package lost priority or released another order");
        w.Run(12);
        Check(w.Bags.Count == 2 && otherCourier.m_Parcels.Single().Order == second && w.Link.Takes == 2 &&
            w.Link.Labels == 2 && w.Network.m_WorkInfo.Values.All(workers => workers.Count == 0) &&
            w.Courier.ReceiveCalls == 1 && otherCourier.ReceiveCalls == 1 && w.Rack.TotalProductCount == 1,
            "Second order was lost or replayed");
        Console.WriteLine("PASS waiting package allows newer work, ready earlier package goes first, both delivered once");
    }
}
