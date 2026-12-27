using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Picking;
using Photon.Pun;
using SupermarketSimulator.Courier;

internal static class HostTests
{
    private static void Check(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }

    public static void Run()
    {
        var roster = new EmployeeRoster();
        roster.TryHire(EmployeeRole.Picker, "hire");
        var state = new SessionSnapshot(roster.Snapshot(), DailyBudget: 0);
        var orders = OrderManager.Instance.GeneratedOrderLists;
        var network = NetworkOrderManager.Instance;
        var player = PlayerManager.Instance.LocalPlayer;
        var link = new NetworkOnlineOrderInteraction();
        var shelf = DisplayManager.Instance.Shelf;
        var rack = RackManager.Instance.Slot;
        var stages = new List<string>();
        var diagnostics = new List<string>();
        var targets = new List<int>();
        bool arrived = false;
        long now = 0;
        using var controller = new PickingController(roster, (_, point) =>
        {
            targets.Add(point.Id);
            return arrived;
        }, (_, _) => { }, _ => { }, diagnostics.Add, activity: stages.Add);
        void Tick(int ms = 900) => controller.Tick(state, now += ms);
        void Expect(string status) => Check(stages[^1] == status, $"Expected {status}, got {stages[^1]}");

        Tick();
        Tick();
        Expect("Нет активных заказов");
        Check(stages.Count == 1, "Repeated status");
        orders.Add(new OrderListData(11, new OrderData(7, 2), new OrderData(7, 1)) { IsRead = true });
        player.OnlineOrderInteraction.m_MaxBagItemCount = 2;
        Tick();
        Expect("Заказ не помещается в пакет");
        player.OnlineOrderInteraction.m_MaxBagItemCount = 3;
        Tick();
        Expect("Нет связи с упаковкой");
        player.NetworkObjectsContainer.Child = link;
        network.Echo = false;
        PhotonNetwork.IsMasterClient = false;
        Tick();
        Check(network.Registrations == 0, "Client attempted registration");
        PhotonNetwork.IsMasterClient = true;
        Tick();
        Expect("Принимаю заказ");
        Tick();
        Tick();
        Expect("Жду подтверждения резерва");
        Check(network.Registrations == 1 && shelf.ProductCount == 2, "Late registration lost");
        network.m_WorkInfo[11] = [network.Worker];
        Tick();
        Expect("Иду к полке");
        Check(targets.SequenceEqual([1]) && shelf.ProductCount == 2, "Withdrew while walking");
        arrived = true;
        Tick();
        Expect("С полки · собрано 1 шт.");
        Tick();
        Tick();
        Expect("Со склада · собрано 3 шт.");
        Check(targets.SequenceEqual([1, 1, 1, 1, 2]), "Expected shelf then rack");
        Check(shelf.ProductCount == 0 && rack.TotalProductCount == 0 && link.Takes == 2, "Stock delta");
        Tick();
        Expect("Заказ упакован");
        Tick();
        Expect("Нужен курьер");
        Check(network.m_WorkInfo[11].Count == 0, "Sealed order blocks manual pickup");
        var courier = new Courier();
        EmployeeManager.Instance.ActiveCouriers.Add(courier);
        player.OnlineOrderInteraction.m_MaxBagItemCount = 0;
        player.NetworkObjectsContainer.Child = null; // sealed order needs only the courier
        Tick(3000);
        Expect("Принимаю заказ");
        Check(network.Registrations == 2 && courier.ReceiveCalls == 0, "No fresh handoff reservation");
        network.m_WorkInfo[11].Add(network.Worker);
        Tick();
        Expect("Передал заказ курьеру");
        Tick();
        Tick();
        Check(courier.IsDispatched && courier.ParcelCount == 1 && link.Labels == 1 &&
            OnlineOrderPaperBagContainer.m_PaperBags.Single().ProductCount == 3 &&
            network.m_WorkInfo[11].Count == 0 && diagnostics.Count == 0, "Dispatch or label replayed");
        Console.WriteLine("PASS host active order, local fallback, budget zero, delayed reserve, shelf 2 + rack 1 and dispatch once");

        orders.Clear();
        orders.Add(new OrderListData(12, new OrderData(7, 1)));
        OrderManager.Instance.m_Interaction = new OnlineOrderInteraction { m_NetworkOrderInteraction = link };
        network.Echo = true;
        CourierManager.Instance.m_PlayerClaimedOrders.Add(12);
        shelf.ProductCount = 1;
        Tick();
        Expect("Заказ занят");
        Check(network.Registrations == 2, "Contested order");
        CourierManager.Instance.m_PlayerClaimedOrders.Clear();
        shelf.m_OccupiedRestocker = true;
        Tick(3000);
        Expect("Товар №7 недоступен");
        shelf.m_OccupiedRestocker = false;
        DisplayManager.Instance.Fail = true;
        Tick();
        Tick(3000);
        Expect("Ошибка проверки запасов");
        Check(diagnostics.Count == 1, "Repeated diagnostics");
        DisplayManager.Instance.Fail = false;
        arrived = false;
        Tick(3000);
        Tick();
        Tick(45000);
        Expect("Не удалось дойти до цели");
        Check(shelf.ProductCount == 1 && network.m_WorkInfo[12].Count == 0, "Route timeout");
        Tick(30000);
        arrived = true;
        OnlineOrderService.FailAfterTake = true;
        Tick();
        Expect("Ошибка сбора в пакет");
        OnlineOrderService.FailAfterTake = false;
        shelf.ProductCount = 1;
        Tick(10000);
        Check(shelf.ProductCount == 1 && PickingController.ReviewOrder(roster) == 12, "Replayed uncertain item");
        Console.WriteLine("PASS player claim, busy stock, scan recovery, route timeout and uncertain withdrawal quarantine");

        orders.Clear();
        orders.Add(new OrderListData(13, new OrderData(9, 2)));
        Tick();
        Expect("№9 ещё 2 шт.");
        orders.Add(new OrderListData(14, new OrderData(7, 1)));
        Tick();
        Tick();
        Check(shelf.ProductCount == 0 && network.m_WorkInfo[14].Count == 1 &&
            !network.m_WorkInfo.ContainsKey(13), "Starved second available order");
        Check(stages.All(x => x.Length <= 35), "Long activity");
        Console.WriteLine("PASS specific shortage, second new order and short activity states");
    }
}
