extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Picking;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using Photon.Pun;
using SupermarketSimulator.Courier;
using unity::UnityEngine;
using TakeStatus = OnlineOrderService.TakeProductStatus;

internal static partial class RecoveryTests
{
    private static void Check(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }

    public static void Run()
    {
        ForeignBags();
        Routes();
        Managers();
        Reconnect();
        ReplacedOrder();
        ReplacedShop();
        RecoveryRetry();
        LocalTools();
        ShelfApproach();
        RepeatedSources();
        WithdrawalRefusals();
        WithdrawalRecovery();
        WithdrawalUncertainty();
        Handover();
        CourierRoutes();
        PhysicalBag();
        CarryConflicts();
        InterruptedCarry();
        RecoveryBoundaries();
        DelayedReservations();
        NativeSolo();
    }

    private static void NativeSolo()
    {
        PhotonNetwork.InRoom = false;
        PhotonAuthority.NativeGeneration = () => 1;
        NetworkOrderManager.HasInstance = false;
        try
        {
            using var w = new World(3);
            OnlineOrderService.LocalLabels = 0;
            w.Run(14);
            Check(w.Network.Registrations == 0 && w.Link.Takes == 0 && w.Link.Labels == 0 &&
                w.Network.photonView.PublishedOrders.Count == 0 && OnlineOrderService.LocalLabels == 1 &&
                w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 0 && w.Bag.ProductCount == 3 &&
                w.Courier.ReceiveCalls == 1 && w.Courier.IsDispatched && w.Courier.m_Parcels.Single().Bag == w.Bag,
                $"Native solo did not complete exactly one local parcel, status {w.Status}");
        }
        finally
        {
            PhotonAuthority.NativeGeneration = null;
            PhotonNetwork.InRoom = NetworkOrderManager.HasInstance = true;
        }
        Console.WriteLine("PASS native solo takes shelf and rack stock, seals and hands off once without Photon");
    }

    private static void ForeignBags()
    {
        foreach (bool rack in new[] { false, true })
        foreach (int requested in new[] { 1, 2 })
        {
            using var w = new World(requested);
            if (rack) { w.Shelf.ProductCount = 0; w.Rack.Boxes[0].ProductCount = 2; }
            w.Run(2);
            var bag = w.Bag;
            var position = bag.transform.position;
            int shelf = w.Shelf.ProductCount, boxes = w.Rack.TotalProductCount;
            int published = w.Network.photonView.PublishedOrders.Count;
            var foreign = w.LabelForPlayer();
            w.Run(12);
            Check(w.Bag.OrderData == foreign && OnlineOrderPaperBagContainer.HasAttachedOrder(foreign) &&
                foreign.IsAttachedToBag && !w.Order.IsAttachedToBag &&
                bag.Interactable && !bag.NetworkOrderPaperBag.HasHolder && bag.transform.position == position,
                "Player label, holder or placement changed");
            Check(w.Bag.ProductCount == 1 && w.Shelf.ProductCount == shelf && w.Rack.TotalProductCount == boxes &&
                w.Network.photonView.PublishedOrders.Count == published && w.Link.Labels == 0 &&
                w.Courier.ReceiveCalls == 0 && w.Review == 101, "Touched or published the player's bag");
            Check(w.Network.m_WorkInfo[101].Count == 0 && w.Network.m_WorkInfo[202].SetEquals(["player"]),
                "Changed the wrong reservation");
        }

        using (var w = new World(2))
        {
            w.Run(2);
            var bag = w.Bag;
            // Native stock changed, then the release callback relabelled the
            // bag while the exception handler was cleaning up the holder.
            bag.NetworkOrderPaperBag.OnBroadcast = holder =>
            {
                if (holder == "") w.LabelForPlayer();
            };
            OnlineOrderService.FailAfterTake = true;
            try { w.Tick(); }
            finally { OnlineOrderService.FailAfterTake = false; }
            w.Run(10);
            Check(bag.OrderData.ID == 202 && bag.ProductCount == 2 && w.Review == 101 &&
                w.Network.photonView.PublishedOrders.SequenceEqual([OrderListData.Empty.ID]) &&
                w.Courier.ReceiveCalls == 0, "Cleanup published a replaced label");
        }
        using (var w = new World())
        {
            w.Run(3);
            var replacement = new OrderListData(101, new OrderData(7, 1)) { IsAttachedToBag = true };
            w.Bag.OrderData = replacement;
            w.Run(8);
            Check(w.Bag.OrderData == replacement && w.Review == 101 && w.Courier.ReceiveCalls == 0 &&
                w.Network.photonView.PublishedOrders.SequenceEqual([OrderListData.Empty.ID, 101]),
                "Accepted a replacement order with the same numeric ID");
        }
        Console.WriteLine("PASS player label before shelf/rack withdrawal, seal and cleanup, no foreign RPC or claim");
    }

    private static void Routes()
    {
        using (var w = new World(2))
        {
            var alternative = new DisplaySlot { ProductCount = 1, InteractionPosition = new Vector3(99) };
            DisplayManager.Instance.Others.Add(alternative);
            w.Reachable = id => id != 1;
            w.Run(2);
            w.Tick(45000);
            w.Run(10);
            Check(w.Targets.SequenceEqual([1, 99, 2, 3]) && w.Shelf.ProductCount == 2 &&
                alternative.ProductCount == 0 && w.Rack.TotalProductCount == 0 && w.Link.Takes == 1,
                "Expected a reachable second shelf before the rack");
            w.Delivered(2);
        }
        using (var w = new World())
        {
            var alternative = new RackSlot { InteractionPosition = new Vector3(98) };
            RackManager.Instance.Others.Add(alternative);
            w.Reachable = id => id is 98 or 3;
            w.Run(2);
            w.Tick(45000);
            w.Tick(45000);
            w.Run(10);
            Check(w.Targets.SequenceEqual([1, 2, 98, 3]) && w.Shelf.ProductCount == 2 &&
                w.Rack.TotalProductCount == 1 && alternative.TotalProductCount == 0 && w.Link.Takes == 0,
                "Did not skip the unreachable rack");
            w.Delivered(1);
        }
        using (var w = new World())
        {
            w.Reachable = _ => false;
            w.Run(2);
            w.Tick(45000);
            w.Tick(45000);
            w.Tick(29000);
            Check(w.Network.m_WorkInfo[101].Count == 0 && w.Bags.Count == 0 &&
                w.Shelf.ProductCount == 2 && w.Rack.TotalProductCount == 1 &&
                w.Status == "Не удалось дойти до цели", "Remote withdrawal or stuck reservation");
            w.Reachable = _ => true;
            w.Tick(1000);
            w.Run(10);
            w.Delivered(1);
        }
        Console.WriteLine("PASS next reachable shelf then warehouse, alternate rack, all routes blocked and reopened");
    }

    private static void Managers()
    {
        foreach (bool walking in new[] { false, true })
        {
            using var w = new World();
            w.Reachable = _ => false;
            w.Run(walking ? 2 : 1);
            var previous = w.Network;
            NetworkOrderManager.Instance = new();
            w.Reachable = _ => true;
            w.Run(10);
            Check(previous.photonView.PublishedOrders.Count == 0 && w.Network.Registrations == 1 &&
                w.Shelf.ProductCount == 1, "Failed to reserve on current manager");
            w.Delivered(1);
        }
        using (var w = new World(2))
        {
            w.Run(2);
            NetworkOrderManager.Instance = new();
            w.Run(12);
            Check(w.Review == 101 && w.Bag.ProductCount == 1 && w.Shelf.ProductCount == 1 &&
                w.Network.Registrations == 0 && w.Courier.ReceiveCalls == 0,
                "Manager replacement replayed a partial withdrawal");
        }
        Console.WriteLine("PASS manager replacement before withdrawal, during walk and after partial collection");
    }

    private static void Reconnect()
    {
        foreach (bool keepNetwork in new[] { false, true })
        foreach (bool partial in new[] { false, true })
        {
            using var w = new World(partial ? 2 : 1);
            w.Run(partial ? 2 : 1);
            w.Disconnect();
            if (!keepNetwork) NetworkOrderManager.Instance = new();
            OrderManager.Instance.m_Initialized = false;
            w.Allowed = true;
            w.Tick();
            Check(w.Shelf.ProductCount == (partial ? 1 : 2), "Withdrawal during registry restore");
            OrderManager.Instance.m_Initialized = true;
            w.Run(12);
            if (partial)
                Check(w.Review == 101 && w.Bag.ProductCount == 1 && w.Shelf.ProductCount == 1 &&
                    w.Courier.ReceiveCalls == 0, "Reconnected picker collected twice");
            else w.Delivered(1);
        }
        using (var w = new World())
        {
            w.Tick();
            w.Disconnect();
            w.Network.m_WorkInfo[101].Add("aio-picker-foreign");
            w.Allowed = true;
            w.Run(8);
            Check(w.Network.m_WorkInfo[101].SetEquals(["aio-picker-foreign"]) && w.Bags.Count == 0 &&
                w.Network.Registrations == 1, "Cleaned a foreign worker by prefix");
            w.Network.m_WorkInfo[101].Clear();
            w.Run(12);
            w.Delivered(1);
        }
        using (var w = new World())
        {
            w.Tick();
            w.Disconnect();
            PhotonNetwork.CurrentRoom = new(2);
            w.Allowed = true;
            w.Run(8);
            Check(w.Network.m_WorkInfo[101].SetEquals([w.Network.Worker]) && w.Bags.Count == 0,
                "Previous-room cleanup ran in another room");
        }
        Console.WriteLine("PASS same-room reopen, live or cleared registry, partial work, no stale authority or foreign cleanup");
    }

    private static void ReplacedOrder()
    {
        foreach (bool replaceNetwork in new[] { false, true })
        foreach (bool lateOrder in new[] { false, true })
        {
            using var w = new World(2);
            w.Run(2);
            var partial = w.Bag;
            w.Disconnect();
            if (replaceNetwork) NetworkOrderManager.Instance = new();
            var orders = OrderManager.Instance.GeneratedOrderLists;
            orders.Clear();
            w.Allowed = true;
            if (lateOrder) w.Tick();
            orders.Add(new OrderListData(101, new OrderData(7, 2)));
            w.Run(25);
            Check(w.Review == 101 && w.Bag == partial && partial.ProductCount == 1 && partial.Interactable &&
                w.Shelf.ProductCount == 1 && w.Rack.TotalProductCount == 1 && w.Link.Takes == 1 &&
                w.Courier.ReceiveCalls == 0 && w.Network.m_WorkInfo.GetValueOrDefault(101)?.Count is null or 0,
                $"Replaced order was picked twice (manager={replaceNetwork}, late={lateOrder})");
            w.Reload();
            w.Run(8);
            Check(w.Review == 101 && w.Bag == partial && w.Link.Takes == 1 && w.Courier.ReceiveCalls == 0,
                "Reload forgot interrupted ticket");
        }
        foreach (bool nextDay in new[] { false, true })
        {
            using var w = new World(2);
            w.Run(2);
            var partial = w.Bag;
            w.Disconnect();
            OrderManager.Instance.GeneratedOrderLists[0] = new OrderListData(101, new OrderData(7, 1))
                { OrderDay = nextDay ? 2 : 1, OrderTime = nextDay ? 1 : 2 };
            w.Allowed = true;
            w.Run(12);
            Check(w.Review == null && w.Bags.Count == 2 && partial.ProductCount == 1 && partial.Interactable &&
                w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 1 && w.Courier.ReceiveCalls == 1 &&
                w.Courier.IsDispatched && w.Courier.m_Parcels.Single().Order == w.Order,
                "Reused numeric ID blocked a new order");
        }
        Console.WriteLine("PASS same-room replacement and late order retain review, new day or time can reuse ID");
    }

    private static void ReplacedShop()
    {
        foreach (string mode in new[] { "same", "unknown", "new" })
        {
            using var w = new World(2);
            w.Run(2);
            var partial = w.Bag;
            w.Disconnect();
            SaveManager.Instance.m_SlotInfo = new SaveInfo { SlotIndex = mode == "new" ? 1 : 0 };
            SaveManager.Instance.IsSaveFileLoaded = mode != "unknown";
            OrderManager.Instance.GeneratedOrderLists[0] = new OrderListData(101, new OrderData(7, 2));
            if (mode == "new")
            {
                w.Bags.Clear();
                w.Shelf.ProductCount = 2;
            }
            w.Allowed = true;
            w.Run(15);
            if (mode == "new")
            {
                w.Delivered(2);
                Check(w.Review == null && w.Bag != partial, "Review leaked to a different shop");
            }
            else
                Check(w.Review == 101 && w.Bag == partial && w.Shelf.ProductCount == 1 && w.Courier.ReceiveCalls == 0,
                    "A missing or replaced slot descriptor cleared a disputed ticket");
        }
        Console.WriteLine("PASS same room only drops an interrupted review on a confirmed slot switch");
    }

    private static void RecoveryRetry()
    {
        const string failure = "Сбой восстановления. Повторю позже";
        foreach (bool partial in new[] { false, true })
        {
            using var w = new World(partial ? 2 : 1);
            w.Run(partial ? 2 : 1);
            w.Disconnect();
            w.Allowed = true;
            var manager = OrderManager.Instance;
            int before = manager.Lookups;
            manager.GeneratedOrderLists.Insert(0, null!); // Throw in GetOrder during recovery.
            for (int i = 0; i < 180; ++i) w.Tick(16);
            Check(manager.Lookups == before + 1, $"Recovery tried {manager.Lookups - before} times in 180 frames");
            Check(PickRecovery.Pending && w.Status == failure && w.Network.m_WorkInfo[101].SetEquals([w.Network.Worker]),
                $"Lost pending claim or missing recovery error ({w.Status})");
            w.Tick(2999 - 179 * 16);
            Check(manager.Lookups == before + 1, "Early retry");
            w.Tick(1);
            Check(manager.Lookups == before + 2 && PickRecovery.Pending && w.Status == failure,
                "Repeated failure lost the recovery deadline or the claim");
            manager.GeneratedOrderLists.RemoveAt(0);
            w.Tick(2999);
            Check(manager.Lookups == before + 2 && PickRecovery.Pending && w.Network.Registrations == 1,
                "Second retry ran before its deadline");
            w.Tick(1);
            Check(!PickRecovery.Pending && w.Status != failure, "Recovery failed to resume on time");
            w.Run(12);
            Check(w.Link.Takes == 1 && w.Shelf.ProductCount == 1 && w.Bag.ProductCount == 1,
                "Interrupted recovery repeated a withdrawal");
            if (partial)
                Check(w.Review == 101 && w.Network.m_WorkInfo[101].Count == 0 && w.Courier.ReceiveCalls == 0,
                    "Partial order resumed without review");
            else w.Delivered(1);
        }

        foreach (bool changeRoom in new[] { false, true })
        {
            using var w = new World(5);
            w.Rack.Boxes[0].ProductCount = 4;
            w.Tick();
            w.Disconnect();
            w.Allowed = true;
            var orders = OrderManager.Instance.GeneratedOrderLists;
            orders.Insert(0, null!);
            w.Tick(16);
            Check(PickRecovery.Pending && w.Status == failure, "Expected a pending recovery");
            orders.RemoveAt(0);
            w.Disconnect();
            if (changeRoom) PhotonNetwork.CurrentRoom = new(2);
            w.Allowed = true;
            w.Tick(16);
            Check(!PickRecovery.Pending && w.Status != failure, "New session inherited the recovery delay");
            if (changeRoom)
                Check(w.Network.Registrations == 1 && w.Network.m_WorkInfo[101].SetEquals([w.Network.Worker]),
                    "New room released a previous room's claim");
            else
            {
                Check(w.Network.Registrations == 2, "Same-room session did not renew the claim");
                w.Run(12);
                w.Delivered(5);
                Check(w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 1 && w.Link.Takes == 2,
                    "Wrong shelf/rack split after recovery");
            }
        }

        using (var w = new World())
        {
            w.Tick();
            w.Disconnect();
            w.Fire();
            w.Allowed = true;
            w.Status = "";
            var manager = OrderManager.Instance;
            manager.GeneratedOrderLists.Insert(0, null!);
            w.Tick();
            Check(PickRecovery.Pending && w.Status == "", "Reported a recovery error for a dismissed worker");
            manager.GeneratedOrderLists.RemoveAt(0);
            w.Rehire();
            w.Tick(16);
            Check(PickRecovery.Pending && w.Status == failure, "Hiring skipped the delay or hid the pending failure");
            manager.m_Initialized = false;
            w.Tick(2984);
            Check(PickRecovery.Pending && w.Status == "Жду восстановления заказов", "Stale failure while loading");
            manager.m_Initialized = true;
            w.Tick(16);
            Check(!PickRecovery.Pending && w.Status == "Принимаю заказ", "Registry readiness incorrectly throttled");
            w.Run(12);
            w.Delivered(1);
        }
        Console.WriteLine("PASS recovery failure, 180 frames, repeated three-second retry, partial order and session reset");
    }

    private static void LocalTools()
    {
        using var w = new World();
        var player = PlayerManager.Instance.LocalPlayer;
        var other = new PlayerInstance();
        var foreign = new NetworkOnlineOrderInteraction { m_PlayerInstance = other };
        player.OnlineOrderInteraction.m_MaxBagItemCount = 0;
        OrderManager.Instance.m_Interaction = player.OnlineOrderInteraction;
        player.Child = new OnlineOrderInteraction { PlayerInstance = other, m_NetworkOrderInteraction = foreign };
        w.Run(2);
        Check(w.Network.Registrations == 0 && w.Status == "Неизвестна вместимость пакета",
            "Foreign player supplied bag capacity");
        player.Child = new OnlineOrderInteraction[] { player.OnlineOrderInteraction,
            (OnlineOrderInteraction)player.Child,
            new() { PlayerInstance = player, m_NetworkOrderInteraction = foreign, m_MaxBagItemCount = 5 } };
        player.NetworkObjectsContainer.Child = new[] { foreign, w.Link };
        w.Run(10);
        Check(foreign.Takes == 0 && foreign.Labels == 0 && w.Link.Takes == 1 && w.Link.Labels == 1,
            "Wrong player's interaction broadcast");
        w.Delivered(1);
        Console.WriteLine("PASS invalid cached capacity, multiple components, only local player and network interaction");
    }

    private static void WithdrawalRefusals()
    {
        using (var w = new World(3))
        {
            // The approach getter samples a new offset each time. Rechecking
            // it for exact equality used to prevent even the first take.
            w.Shelf.Jitter = true;
            w.Reachable = _ => false;
            w.Run(2);
            w.Reachable = _ => true;
            w.Run(12);
            Check(w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 0 &&
                w.Link.Takes == 2 && w.Rack.OwnRack.RackUpdates == 1 &&
                w.Targets.SequenceEqual([1, 1, 1, 1, 2, 3]), "Unstable approach broke shelf priority");
            w.Delivered(3);
        }
        foreach (var status in new[] { TakeStatus.NoProduct, TakeStatus.ItemNull })
        {
            using var w = new World(2);
            // An inaccessible slot and a valid one share the same approach.
            var other = new DisplaySlot { ProductCount = 1 };
            DisplayManager.Instance.Others.Add(other);
            w.Shelf.OnTake = (_, send) => { send(1, 1); return status; };
            w.Run(2);
            Check(w.Status == (status == TakeStatus.NoProduct ? "На полке нет №7" : "Не найден товар №7") &&
                w.Diagnostics.Single().Contains(status.ToString()) && w.Bags.Count == 0 && w.Review == null &&
                w.Network.m_WorkInfo[101].Count == 0 && w.Link.Takes == 0, "Refused take produced side effects");
            w.Run(16);
            Check(w.Shelf.ProductCount == 2 && w.Shelf.Attempts == 1 && other.ProductCount == 0 &&
                w.Rack.TotalProductCount == 0 && w.Link.Takes == 1 &&
                w.Targets.SequenceEqual([1, 1, 2, 3]), "Failed slot hid another shelf or rack");
            w.Delivered(2);
        }
        using (var w = new World())
        {
            w.Shelf.OnTake = (_, _) => TakeStatus.ItemNull;
            w.Run(14);
            Check(w.Shelf.Attempts == 1 && w.Shelf.ProductCount == 2 && w.Link.Takes == 0 &&
                w.Rack.TotalProductCount == 0 && w.Rack.OwnRack.RackUpdates == 1,
                "New bag was pinned to the failed shelf");
            w.Delivered(1);
        }
        using (var w = new World())
        {
            w.Shelf.ProductCount = 0;
            w.Rack.Decline = true;
            var other = new RackSlot { InteractionPosition = new(98) };
            RackManager.Instance.Others.Add(other);
            w.Run(2);
            Check(w.Status == "Ящик не выдал №7" && w.Bags.Count == 0 && w.Review == null,
                "Failed rack retained a staged piece");
            w.Run(14);
            Check(w.Rack.Attempts == 1 && w.Rack.TotalProductCount == 1 &&
                w.Rack.OwnRack.RackUpdates == 0 && other.TotalProductCount == 0 &&
                other.OwnRack.RackUpdates == 1, "Expected one confirmed rack removal");
            w.Delivered(1);
        }
        Console.WriteLine("PASS changing approach, NoProduct/ItemNull, shared position, other shelf and alternate rack");
    }

    private static void WithdrawalRecovery()
    {
        using (var w = new World(2))
        {
            w.Shelf.ProductCount = 1;
            w.Run(2);
            var bag = w.Bag;
            bag.RefuseAppend = true;
            w.Tick();
            Check(w.Status == "Пакет не принял товар" && w.Review == null && w.Rack.Attempts == 0 &&
                w.Rack.TotalProductCount == 1 && bag.ProductCount == 1, "Took from rack without a staged piece");
            bag.RefuseAppend = false;
            w.Run(12);
            Check(w.Bag == bag && w.Shelf.ProductCount == 0 && w.Rack.Attempts == 1 &&
                w.Rack.TotalProductCount == 0, "Failed to resume after an unchanged rack append");
            w.Delivered(2);
        }
        using (var w = new World(2))
        {
            w.Run(2);
            var bag = w.Bag;
            w.Shelf.OnTake = (_, _) => TakeStatus.BagFull;
            w.Tick();
            Check(w.Status == "Пакет заполнен" && w.Link.Takes == 1 && w.Rack.TotalProductCount == 1 &&
                bag.ProductCount == 1 && bag.Interactable && !bag.NetworkOrderPaperBag.HasHolder,
                "Bypassed a bag refusal");
            w.Shelf.OnTake = null;
            w.Run(12);
            Check(w.Bag == bag && w.Shelf.ProductCount == 0 && w.Link.Takes == 2 &&
                w.Rack.TotalProductCount == 1, "Full bag retried with duplicate or wrong source");
            w.Delivered(2);
        }
        using (var w = new World(2))
        {
            w.Rack.Boxes[0].ProductCount = 0;
            w.Run(2);
            w.Shelf.OnTake = (_, _) => TakeStatus.NoProduct;
            w.Run(6);
            Check(w.Shelf.Attempts == 2 && w.Shelf.ProductCount == 1 &&
                w.Bag.ProductCount == 1 && w.Link.Takes == 1 && !w.Bag.NetworkOrderPaperBag.HasHolder &&
                w.Status == "На полке нет №7", "Failed shelf spun or lost a partial bag");
            w.Shelf.OnTake = null;
            w.Run(12);
            Check(w.Link.Takes == 2 && w.Shelf.ProductCount == 0, "Repaired shelf permanently excluded");
            w.Delivered(2);
        }
        using (var w = new World(2))
        {
            var player = PlayerManager.Instance.LocalPlayer;
            w.Tick();
            player.NetworkObjectsContainer.Child = null;
            w.Run(3);
            Check(w.Network.m_WorkInfo[101].Count == 0 && w.Bags.Count == 0 && w.Shelf.Attempts == 0 &&
                w.Status == "Нет связи с упаковкой", "Lost network link left an empty order locked");
            player.Child = new OnlineOrderInteraction { PlayerInstance = player, m_NetworkOrderInteraction = w.Link };
            w.Run(2);
            var bag = w.Bag;
            w.Link.m_PlayerInstance = new();
            w.Run(3);
            Check(w.Status == "Нет связи с упаковкой" && w.Link.Takes == 1 &&
                w.Bag == bag && w.Bag.ProductCount == 1 && w.Shelf.ProductCount == 1, "Used a foreign link");
            w.Link.m_PlayerInstance = player;
            w.Run(10);
            Check(w.Shelf.ProductCount == 0 && w.Bag == bag && w.Link.Takes == 2,
                "Connection recovery replayed the first piece");
            w.Delivered(2);
        }
        using (var w = new World())
        {
            w.Shelf.OnTake = (_, _) => TakeStatus.ItemNull;
            w.Rack.Boxes[0].ProductCount = 0;
            var available = new DisplaySlot { ProductID = 8, ProductCount = 1 };
            DisplayManager.Instance.Others.Add(available);
            var second = new OrderListData(102, new OrderData(8, 1));
            OrderManager.Instance.GeneratedOrderLists.Add(second);
            w.Run(12);
            Check(w.Courier.m_Parcels.Single().Order == second && w.Courier.IsDispatched &&
                available.ProductCount == 0 && w.Shelf.ProductCount == 2 && w.Link.Takes == 1,
                "A refused source blocked another order");
            w.Shelf.OnTake = null;
            var courier = new Courier();
            EmployeeManager.Instance.ActiveCouriers.Add(courier);
            w.Run(18);
            Check(courier.m_Parcels.Single().Order == w.Order && courier.IsDispatched &&
                courier.ReceiveCalls == 1 && w.Courier.ReceiveCalls == 1 && w.Shelf.ProductCount == 1 &&
                w.Link.Takes == 2 && w.Link.Labels == 2 && w.Bags.Count == 2 && w.Review == null,
                "Delayed order failed to resume or duplicated the other order");
        }
        Console.WriteLine("PASS BagFull, restored shelf, lost or reassigned network component, same bag and one handoff");
    }

    private static void WithdrawalUncertainty()
    {
        using (var w = new World())
        {
            w.Shelf.OnTake = (bag, send) =>
            {
                w.Shelf.ProductCount--;
                bag.AddProduct(7);
                send(1, 1);
                throw new TimeoutException();
            };
            w.Run(12);
            Check(w.Shelf.Attempts == 1 && w.Shelf.ProductCount == 1 && w.Bag.ProductCount == 1 &&
                w.Review == 101 && w.Link.Takes == 1 && w.Courier.ReceiveCalls == 0,
                "Lost or repeated a confirmed withdrawal during a native exception");
        }
        foreach (int callbacks in new[] { 0, 2 })
        {
            using var w = new World();
            w.Shelf.OnTake = (bag, send) =>
            {
                w.Shelf.ProductCount--;
                bag.AddProduct(7);
                for (int i = 0; i < callbacks; ++i) send(1, 1);
                return TakeStatus.ItemNull;
            };
            w.Run(12);
            Check(w.Shelf.Attempts == 1 && w.Shelf.ProductCount == 1 && w.Link.Takes == 1 &&
                w.Rack.TotalProductCount == 1, "Replayed a confirmed piece after unexpected native status");
            w.Delivered(1);
        }
        foreach (string scenario in new[] { "shelf only", "bag only", "success without delta", "wrong item" })
        {
            using var w = new World();
            w.Shelf.OnTake = (bag, send) =>
            {
                if (scenario is "shelf only" or "wrong item") w.Shelf.ProductCount--;
                if (scenario == "bag only") bag.AddProduct(7);
                if (scenario == "wrong item") bag.AddProduct(8);
                send(1, 1);
                return scenario == "success without delta" ? TakeStatus.Success : TakeStatus.ItemNull;
            };
            w.Run(14);
            Check(w.Review == 101 && w.Shelf.Attempts == 1 && w.Link.Takes == 0 &&
                w.Rack.TotalProductCount == 1 && w.Courier.ReceiveCalls == 0,
                $"Replayed or dispatched uncertain transfer ({scenario})");
        }
        Console.WriteLine("PASS conflicting native status, zero or duplicate callbacks, ambiguous deltas never replayed");
    }

    private static void Handover()
    {
        foreach (var mode in new[] { "refuse", "player", "accepted", "revoke" })
        {
            using var w = new World();
            w.Courier.Receipt = bag =>
            {
                if (mode == "refuse") return false;
                if (mode == "player") { bag.NetworkOrderPaperBag.SetHolder("player"); return false; }
                w.Courier.m_Parcels.Add(new(bag.OrderData, bag.NetworkOrderPaperBag.photonView.ViewID));
                if (mode == "accepted") throw new TimeoutException();
                w.Allowed = false;
                return true;
            };
            w.Run(12);
            Check(w.Courier.ReceiveCalls == 1 && !w.Courier.IsDispatched && w.Bag.ProductCount == 1 &&
                w.Bag.Interactable == (mode == "refuse") &&
                w.Courier.ParcelCount == (mode is "accepted" or "revoke" ? 1 : 0),
                $"Reclaimed or replayed a disputed handover ({mode})");
            if (mode == "player") Check(w.Bag.NetworkOrderPaperBag.m_Holder == "player", "Player lost the bag");
            if (mode != "revoke") Check(w.Review == 101, "Unconfirmed handover not flagged");
        }
        Console.WriteLine("PASS clean courier refusal, changed holder, interruption and lost authority after acceptance");
    }

    private static void RecoveryBoundaries()
    {
        foreach (bool native in new[] { false, true })
        {
            PhotonNetwork.InRoom = NetworkOrderManager.HasInstance = !native;
            PhotonAuthority.NativeGeneration = native ? () => 1 : null;
            try
            {
                WaitForOrders();
                InterruptedReceipt();
            }
            finally
            {
                PhotonAuthority.NativeGeneration = null;
                PhotonNetwork.InRoom = NetworkOrderManager.HasInstance = true;
            }
        }
        Console.WriteLine("PASS solo and Photon wait for order initialization, preserve partial stock and resume once");
        Console.WriteLine("PASS solo and Photon receipt exceptions only unlock an unchanged unclaimed world bag");
    }

    private static void WaitForOrders()
    {
        foreach (int ticks in new[] { 1, 2, 4 }) // reserve, first item, sealed
        {
            using var w = new World(2);
            w.Run(ticks);
            w.Reload();
            var manager = OrderManager.Instance;
            manager.m_Initialized = false;
            int claims = w.Network.Registrations, moves = w.Targets.Count, stock = w.Shelf.ProductCount;
            var original = w.Bags.SingleOrDefault();
            w.Run(20);
            Check(w.Status == "Жду восстановления заказов" && w.Network.Registrations == claims &&
                w.Targets.Count == moves && w.Shelf.ProductCount == stock && w.Rack.TotalProductCount == 1 &&
                w.Bags.SingleOrDefault() == original && w.Courier.ReceiveCalls == 0,
                $"Picker acted during order restore after tick {ticks}");
            manager.m_Initialized = true;
            w.Run(20);
            if (ticks == 2)
                Check(w.Review == 101 && w.Bag == original && w.Bag.ProductCount == 1 && w.Shelf.ProductCount == 1 &&
                    w.Courier.ReceiveCalls == 0, "Partial bag replayed after restore");
            else
                Check(w.Courier.IsDispatched && w.Courier.ReceiveCalls == 1 && w.Bag.ProductCount == 2 &&
                    w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 1 &&
                    (original == null || original == w.Bag), "Did not resume exactly once after initialization");
        }
        using (var w = new World())
        {
            w.Reachable = id => id != 3;
            w.Run(4);
            int moves = w.Targets.Count;
            var bag = w.Bag;
            var position = bag.transform.position;
            OrderManager.Instance.m_Initialized = false;
            w.Reachable = _ => true;
            w.Tick(46000);
            Check(w.Status == "Жду восстановления заказов" && w.Targets.Count == moves &&
                w.Courier.ReceiveCalls == 0 && bag.transform.position == position, "Walk completed during restore");
            OrderManager.Instance.m_Initialized = true;
            w.Run(12);
            Check(w.Courier.IsDispatched && w.Courier.ReceiveCalls == 1 && w.Bag == bag && w.Shelf.ProductCount == 1,
                "Interrupted walk did not resume safely");
        }
    }

    private static void InterruptedReceipt()
    {
        foreach (string mode in new[] { "before", "accepted", "held", "moved", "relabelled", "contents",
            "courier", "other courier", "unregistered", "duplicate", "claim", "view" })
        {
            if (mode == "view" && PhotonAuthority.Current.Native) continue;
            using var w = new World(2);
            w.Run(4);
            var bag = w.Bag;
            w.Courier.Receipt = attempted =>
            {
                if (mode == "accepted")
                    w.Courier.m_Parcels.Add(new(w.Order, attempted.NetworkOrderPaperBag.photonView.ViewID, attempted));
                if (mode == "held") attempted.NetworkOrderPaperBag.SetHolder("player");
                if (mode == "moved") attempted.transform.position = new Vector3(90);
                if (mode == "relabelled") w.LabelForPlayer();
                if (mode == "contents") { attempted.RemoveProductById(7); attempted.AddProduct(8); }
                if (mode == "courier") w.Courier.CurrentBag = attempted;
                if (mode == "other courier") EmployeeManager.Instance.ActiveCouriers.Add(new() { CurrentBag = attempted });
                if (mode == "unregistered") w.Bags.Clear();
                if (mode == "duplicate") w.Bags.Add(new OrderPaperBag { OrderData = w.Order });
                if (mode == "claim") CourierManager.Instance.m_PlayerClaimedOrders.Add(101);
                if (mode == "view") attempted.NetworkOrderPaperBag.photonView.ViewID++;
                throw new TimeoutException();
            };
            w.Run(20);
            Check(w.Courier.ReceiveCalls == 1 && !w.Courier.IsDispatched && w.Review == 101 &&
                w.Courier.ParcelCount == (mode == "accepted" ? 1 : 0) && bag.ProductCount == 2 &&
                bag.Interactable == (mode == "before") && bag.NetworkOrderPaperBag.HasHolder == (mode == "held") &&
                w.Network.m_WorkInfo.GetValueOrDefault(101)?.Count is null or 0,
                $"Unsafe receipt cleanup ({mode})");
            w.Reload();
            w.Run(20);
            Check(w.Review == 101 && w.Courier.ReceiveCalls == 1 && !w.Courier.IsDispatched &&
                bag.Interactable == (mode == "before") && w.Shelf.ProductCount == 0 && w.Rack.TotalProductCount == 1,
                $"Replayed receipt or changed disputed bag after reload ({mode})");
        }
    }

    private static void CourierRoutes()
    {
        foreach (bool navFailed in new[] { false, true })
        {
            using var w = new World();
            var second = new Courier();
            second.transform.position = new Vector3(4);
            EmployeeManager.Instance.ActiveCouriers.Add(second);
            w.Reachable = id => id != 3;
            w.Run(4);
            StaffController.Blocked = navFailed;
            w.Tick(navFailed ? 16 : 45000);
            StaffController.Blocked = false;
            w.Run(15);
            Check(w.Targets.Contains(3) && w.Targets.Last() == 4 && w.Courier.ReceiveCalls == 0 &&
                second.ReceiveCalls == 1 && second.IsDispatched && second.m_Parcels.Single().Order == w.Order &&
                w.Bag.transform.position.Id == 4 && w.Network.m_WorkInfo[101].Count == 0 &&
                w.Link.Takes == 1 && w.Link.Labels == 1, "Unreachable first courier starved second");
        }
        using (var w = new World())
        {
            w.Reachable = id => id != 3;
            w.Run(4);
            w.Tick(45000);
            w.Tick(29000);
            Check(w.Status == "Нет пути к курьеру" && w.Network.m_WorkInfo[101].Count == 0 &&
                !w.Bag.NetworkOrderPaperBag.HasHolder && w.Bag.Interactable &&
                w.Courier.ReceiveCalls == 0 && w.Bag.transform.position.Id == 1, "Blocked route kept claim or moved bag");
            w.Reachable = _ => true;
            w.Tick(1000);
            w.Run(5);
            w.Delivered(1);
            Check(w.Link.Takes == 1 && w.Network.Registrations == 2, "Reopened route bypassed fresh claim");
        }
        using (var w = new World())
        {
            w.Reachable = id => id != 3;
            w.Run(4);
            w.Courier.transform.position = new Vector3(5);
            w.Tick();
            w.Delivered(1);
            Check(w.Targets.Last() == 5 && w.Bag.transform.position.Id == 5, "Kept stale courier location");
        }
        Console.WriteLine("PASS second courier after NavMesh rejection or timeout, no route, reopened or moved courier");
    }

    private static void PhysicalBag()
    {
        using var w = new World();
        w.Run(3);
        var bag = w.Bag;
        var sync = new PhotonTransformViewOptimized { Target = bag.transform };
        bag.gameObject.Child = sync;
        w.Courier.transform.position = new Vector3(9);
        w.Reachable = id => id != 9;
        StaffController.PickerHands = new Vector3(1);
        w.Tick();
        for (int i = 2; i < 9; i++)
        {
            StaffController.PickerHands = new Vector3(i);
            bag.m_Rigidbody.linearVelocity = new Vector3(5);
            w.Tick(16);
            Check(bag.transform.position.Id == i && !bag.NetworkOrderPaperBag.HasHolder && bag.Interactable &&
                bag.m_Rigidbody.linearVelocity == default && !bag.m_Rigidbody.isKinematic &&
                bag.IsTagAttached && bag.ProductCount == 1 && w.Courier.ReceiveCalls == 0 &&
                w.Network.m_WorkInfo[101].Count == 1 && sync.Endpoints.Count == 0,
                "Bag detached, unavailable to save, early dispatch or per-frame RPC");
        }
        w.Courier.Receipt = received =>
        {
            Check(received == bag && !received.NetworkOrderPaperBag.HasHolder &&
                bag.transform.position == w.Courier.transform.position, "Remote handoff");
            w.Courier.m_Parcels.Add(new(bag.OrderData, bag.NetworkOrderPaperBag.photonView.ViewID));
            return true;
        };
        StaffController.PickerHands = new Vector3(9);
        w.Reachable = _ => true;
        w.Run(12);
        w.Delivered(1);
        Check(sync.Endpoints.SequenceEqual([9]) && w.Link.Takes == 1 &&
            w.Network.photonView.PublishedOrders.SequenceEqual([OrderListData.Empty.ID, 101]),
            "Position synchronization replayed the bag or its contents");
        Console.WriteLine("PASS registered world bag follows hands, one native endpoint sync and one local receipt");
    }

    private static void CarryConflicts()
    {
        foreach (var mode in new[] { "moved", "midway", "held", "counter", "owner", "release", "contents" })
        {
            using var w = new World();
            w.Run(3);
            var bag = w.Bag;
            if (mode == "moved") bag.transform.position = new Vector3(900);
            else if (mode == "release")
                bag.NetworkOrderPaperBag.OnBroadcast = holder =>
                {
                    if (holder == "") bag.transform.position = new Vector3(900);
                };
            else
            {
                w.Reachable = id => id != 3;
                w.Tick();
                StaffController.PickerHands = new Vector3(2);
                w.Tick(16);
                Check(bag.transform.position.Id == 2, "No physical pickup");
                if (mode == "midway") bag.transform.position = new Vector3(900);
                if (mode == "held") bag.NetworkOrderPaperBag.SetHolder("player");
                if (mode == "counter") bag.OnPlacementArea = true;
                if (mode == "owner") bag.NetworkOrderPaperBag.photonView.IsMine = false;
                if (mode == "contents") { bag.RemoveProductById(7); bag.AddProduct(8); }
                StaffController.PickerHands = new Vector3(3);
                w.Reachable = _ => true;
            }
            w.Run(15);
            int expected = mode is "moved" or "midway" or "release" ? 900 : 2;
            Check(bag.transform.position.Id == expected && w.Courier.ReceiveCalls == 0 && w.Review == 101 &&
                w.Network.m_WorkInfo[101].Count == 0 && w.Link.Takes == 1 && w.Link.Labels == 1 &&
                bag.ProductCount == 1 && bag.Interactable && bag.NetworkOrderPaperBag.HasHolder == (mode == "held"),
                $"Interfered with player bag ({mode})");
        }
        using (var w = new World(2))
        {
            w.Run(2);
            w.Bag.transform.position = new Vector3(900);
            w.Run(10);
            Check(w.Link.Labels == 0 && w.Link.Takes == 1 && w.Shelf.ProductCount == 1 && w.Review == 101 &&
                w.Bag.transform.position.Id == 900, "Refilled a displaced partial bag");
        }
        Console.WriteLine("PASS moved before or during handoff, player holder, counter, ownership, contents and partial bag");
    }

    private static void InterruptedCarry()
    {
        foreach (var mode in new[] { "save", "room", "expiry", "fire", "stationary" })
        {
            using var w = new World();
            w.Reachable = id => id != 3;
            w.Run(4);
            StaffController.PickerHands = new Vector3(2);
            w.Tick(16);
            var bag = w.Bag;
            Check(bag.transform.position.Id == 2 && !bag.NetworkOrderPaperBag.HasHolder, "Missing world bag");
            if (mode == "save")
            {
                w.Reload();
                w.Reachable = _ => false;
                w.Run(3);
                Check(w.Targets.Last() == 2 && w.Status == "Иду за пакетом" &&
                    w.Courier.ReceiveCalls == 0, "Reload skipped saved physical package");
                w.Reachable = _ => true;
                w.Run(10);
                w.Delivered(1);
                Check(w.Link.Takes == 1 && w.Bag == bag, "Reload spawned or collected twice");
                continue;
            }
            if (mode == "room") PhotonNetwork.CurrentRoom = new(2);
            if (mode == "expiry") w.Order.IsExpired = true;
            if (mode == "fire") w.Fire();
            if (mode == "stationary")
            {
                StaffController.PickerHands = new Vector3(80);
                w.Reachable = _ => false;
                w.Tick();
                Check(w.Targets.Last() == 2 && w.Status == "Иду за пакетом", "Respawn moved a distant bag");
                w.Tick(45000);
            }
            else StaffController.PickerHands = new Vector3(3);
            w.Run(5);
            Check(w.Courier.ReceiveCalls == 0 && bag.ProductCount == 1 && bag.Interactable &&
                bag.transform.position.Id == 2 && !bag.NetworkOrderPaperBag.HasHolder &&
                w.Network.m_WorkInfo[101].Count == (mode == "room" ? 1 : 0), $"Stale carry ({mode})");
        }
        Console.WriteLine("PASS save during carry, return to physical package, room change, expiry, dismissal and lost actor");
    }

    private sealed class World : IDisposable
    {
        // Each fixture is a separate shop. A reconnect within it keeps the same room.
        private static int nextRoom = 2;
        private EmployeeRoster roster = new();
        private PickingController controller;
        private long clock;
        public readonly Courier Courier = new();
        public readonly NetworkOnlineOrderInteraction Link = new();
        public readonly List<int> Targets = [];
        public readonly List<string> Diagnostics = [];
        public Func<int, bool> Reachable = _ => true;
        public bool Allowed = true;
        public string Status = "";
        public int? Review => PickingController.ReviewOrder(roster);
        public NetworkOrderManager Network => NetworkOrderManager.Instance;
        public DisplaySlot Shelf => DisplayManager.Instance.Shelf;
        public RackSlot Rack => RackManager.Instance.Slot;
        public List<OrderPaperBag> Bags => OnlineOrderPaperBagContainer.m_PaperBags;
        public OrderPaperBag Bag => Bags.Single();
        public OrderListData Order => OrderManager.Instance.GeneratedOrderLists.First();

        public World(int requested = 1)
        {
            PhotonNetwork.CurrentRoom = new(++nextRoom);
            SaveManager.Instance = new();
            NetworkOrderManager.Instance = new();
            OrderManager.Instance = new();
            DisplayManager.Instance = new();
            RackManager.Instance = new();
            PlayerManager.Instance = new();
            EmployeeManager.Instance = new();
            CourierManager.Instance = new();
            Bags.Clear();
            PlayerManager.Instance.LocalPlayer.NetworkObjectsContainer.Child = Link;
            OrderManager.Instance.GeneratedOrderLists.Add(new OrderListData(101, new OrderData(7, requested)));
            EmployeeManager.Instance.ActiveCouriers.Add(Courier);
            controller = Hire();
        }

        private PickingController Hire()
        {
            roster.TryHire(EmployeeRole.Picker, "hire");
            return new PickingController(roster, (_, point) => { Targets.Add(point.Id); return Reachable(point.Id); },
                (_, _) => { }, _ => { }, Diagnostics.Add, canAct: () => Allowed, activity: value => Status = value);
        }

        public void Tick(int delta = 900) => controller.Tick(new SessionSnapshot(roster.Snapshot()), clock += delta);
        public void Run(int count) { for (int i = 0; i < count; ++i) Tick(); }
        public void Dispose()
        {
            controller.Dispose();
            StaffController.PickerHands = null;
            StaffController.Blocked = false;
        }

        public void Fire() => roster.TryFire(EmployeeRole.Picker, "fire");
        public void Rehire() => roster.TryHire(EmployeeRole.Picker, "rehire");

        public void Reload()
        {
            var saved = new ShopState();
            PickingController.Capture(roster, saved);
            controller.Dispose();
            roster = new();
            PickingController.Restore(roster, saved);
            controller = Hire();
        }

        public OrderListData LabelForPlayer()
        {
            var playerOrder = new OrderListData(202, new OrderData(7, 1));
            OrderManager.Instance.GeneratedOrderLists.Add(playerOrder);
            Network.m_WorkInfo[202] = ["player"];
            OnlineOrderService.SealBag(Bag, playerOrder, (_, _) => { });
            return playerOrder;
        }

        public void RevokeHost()
        {
            Allowed = false;
            controller.Dispose();
            roster = new();
            controller = Hire();
            Run(2);
        }

        public void Disconnect()
        {
            RevokeHost();
            Check(Network.m_WorkInfo[101].SetEquals([Network.Worker]) && Network.Registrations == 1,
                "A revoked host changed reservations");
        }

        public void Delivered(int units) => Check(Courier.IsDispatched && Courier.ReceiveCalls == 1 &&
            Courier.m_Parcels.Single().Order == Order && Network.m_WorkInfo[101].Count == 0 &&
            Bag.ProductCount == units && Link.Labels == 1, $"Expected one complete parcel, status {Status}");
    }
}
