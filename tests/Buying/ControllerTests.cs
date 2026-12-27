extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Staff;
using Photon.Pun;
using Native = unity::UnityEngine.Object;

internal sealed class ControllerTests : IDisposable
{
    private readonly EmployeeRoster roster = new();
    private readonly Guid session = Guid.NewGuid();
    private readonly BuyingController controller;
    private readonly List<int> moves = new();
    private readonly List<string> messages = new(), logs = new();
    private bool reachable = true;
    private readonly HashSet<int> blocked = new();
    private int stops, gestures;
    private static MarketShoppingCart Cart => CartManager.Instance.MarketShoppingCart;
    private static List<CartData> Orders => DeliveryManager.Instance.Deliveries;
    private static MoneyManager Money => MoneyManager.Instance;
    private static List<RackSlot> Slots => RackManager.Instance.m_Racks[0].RackSlots;

    private ControllerTests() : this(null) { }

    private ControllerTests(Action? beforeController)
    {
        PhotonNetwork.IsMasterClient = true;
        PhotonNetwork.CurrentRoom = new(1);
        CartManager.Instance = new();
        Cart.m_computerRef.MarketShoppingCart = Cart;
        Native.Scene = [Cart.m_computerRef];
        MoneyManager.Instance = new();
        DeliveryManager.Instance = new();
        DayCycleManager.Instance = new();
        EmployeeManager.Instance = new();
        DisplayManager.Instance = new();
        InventoryManager.Instance = new();
        RackManager.Instance = new();
        ProductLicenseManager.Instance = new();
        StorageStreet.Instance = new();
        NetworkLimiter.Instance = new();
        beforeController?.Invoke();
        Check(roster.TryHire(EmployeeRole.Buyer, "hire"));
        controller = new BuyingController(roster, (role, target) =>
        {
            Check(role == EmployeeRole.Buyer);
            moves.Add(target.Id);
            StaffController.Blocked = blocked.Contains(target.Id);
            return reachable && !StaffController.Blocked;
        }, (_, _) => gestures++, _ => stops++, logs.Add, activity: messages.Add);
    }

    public void Dispose()
    {
        controller.Dispose();
        Check(messages.All(s => s.Length <= 35) && messages.LastOrDefault() is null or "");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))]
        string? message = null)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private void Tick(long ms, string expected, long budget = 1000, long reserve = 0, int limit = 0, int zone = 0)
    {
        controller.Tick(new SessionSnapshot(session, 0, limit, zone, budget, reserve, roster.Snapshot()), ms);
        string actual = messages.LastOrDefault() ?? "";
        if (expected != actual) throw new InvalidOperationException($"At {ms} expected '{expected}', got '{actual}'");
    }

    public static void Closed()
    {
        using var test = new ControllerTests();
        var manual = CartManager.Instance.CartData.ProductInCarts;
        manual.Add(new(9, 10));
        Check(!Cart.m_canPurchase && !Cart.m_computerRef.IsOccupied && !Cart.CloseMarket);
        Cart.m_computerRef = null!; // Only the world computer references the inactive cart.
        test.Tick(0, "Проверяет запасы", 350);
        test.Tick(899, "Проверяет запасы", 350);
        Check(Orders.Count == 0 && Money.Charges == 0);
        test.Tick(900, "Заказ оплачен и доставлен", 350);
        Check(test.moves.SequenceEqual([1, 50]) && test.stops == 1 && test.gestures == 2);
        Check(test.messages.SequenceEqual(["Идёт к стеллажу", "Проверяет запасы", "Идёт к компьютеру",
            "Заказ оплачен и доставлен"]));
        Check(Orders.Single().ProductInCarts.Select(i => (i.FirstItemID, i.FirstItemCount, i.Price))
            .SequenceEqual([(1, 1, 1f), (2, 1, 2f)]));
        Check(manual.Single().FirstItemID == 9 && Money.Charges == 1 && Money.Money == 96.5f);
        test.Tick(4900, "Запаса достаточно", 350);
        foreach (var data in InventoryManager.Instance.Boxes) data.ProductCount = 0;
        InventoryManager.Instance.Boxes.Clear();
        StorageStreet.Instance.Street.Clear();
        test.Tick(8900, "Бюджет на сегодня исчерпан", 350);
        Check(Orders.Count == 1 && Money.Charges == 1);
        DayCycleManager.Instance.CurrentDay++;
        test.Tick(12900, "Проверяет запасы", 350);
    }

    public static void Rescan()
    {
        using var test = new ControllerTests();
        Slots.RemoveAt(1);
        Slots[0].Data.RackedBoxDatas.Add(new(1, 1, 3));
        StorageStreet.Instance.Street.Add(new(new(2, 1, 2)));
        InventoryManager.Instance.Boxes.AddRange([new(1, 1, 3), new(2, 1, 2), new(3, 1, 1)]);
        DisplayManager.Instance.Displayed[1] = 4;
        test.Tick(0, "Запаса достаточно");
        DisplayManager.Instance.Displayed[1]--;
        test.Tick(4000, "Проверяет запасы");
        DisplayManager.Instance.Displayed[1]++;
        test.Tick(4900, "Запаса достаточно");
        Check(Orders.Count == 0 && Money.Charges == 0);
    }

    public static void RackCapacity()
    {
        using var test = new ControllerTests();
        var racks = RackManager.Instance.m_Racks;
        Slots.RemoveAt(1);
        var full = Slots.Single();
        full.Data.RackedBoxDatas.Add(new(7, 1, 10));
        racks.Add(racks[0]);
        test.Tick(0, "Запаса достаточно");
        racks.RemoveAt(1);
        Slots.Add(full);
        test.Tick(4000, "Запаса достаточно");
        Slots.RemoveAt(1);
        var other = new Rack();
        other.RackSlots.Clear();
        other.RackSlots.Add(new(1, 1) { InstanceId = full.GetInstanceID() });
        racks.Add(other); // Different managed wrapper for the same native component.
        test.Tick(8000, "Запаса достаточно");
        Check(test.moves.Count == 0 && Money.Charges == 0 && Orders.Count == 0);

        other.RackSlots[0] = new(1, 1); // A distinct slot sharing the same approach.
        test.Tick(12000, "Проверяет запасы");
        racks.RemoveAt(1);
        test.Tick(12900, "Запаса достаточно");
        Check(Orders.Count == 0 && Money.Charges == 0 && Money.Money == 100);
        racks.Add(other);
        test.Tick(16900, "Проверяет запасы");
        racks.Add(other);
        test.Tick(17800, "Заказ оплачен и доставлен");
        test.Tick(21800, "Запаса достаточно");
        Check(Orders.Single().ProductInCarts.Single().FirstItemCount == 1 &&
            Money.Charges == 1 && Money.Money == 98.5f && test.roster.Ledger.Spent == 150);
    }

    public static void Gates()
    {
        using var test = new ControllerTests();
        test.Tick(0, "Задайте дневной бюджет", budget: 0);
        Cart.m_computerRef.IsOccupied = true;
        test.Tick(4000, "Ждёт свободный компьютер");
        Cart.m_computerRef.IsOccupied = false;
        Cart.CloseMarket = true;
        test.Tick(8000, "Рынок закрыт");
        Cart.CloseMarket = false;
        Cart.TooLateToOrderGoods = true;
        test.Tick(12000, "Время закупок истекло");
        Cart.TooLateToOrderGoods = false;
        test.Tick(16000, "Достигнут резерв магазина", reserve: 10000);
        test.Tick(20000, "Не хватает денег сверх резерва", reserve: 9999);
        test.Tick(24000, "Не хватает дневного бюджета", budget: 149);
        StorageStreet.Instance.Street.Add(new(new(4, 3, 4)));
        test.Tick(28000, "Освободите зону выгрузки", zone: 1);
        ProductLicenseManager.Instance.ActiveProducts.Clear();
        test.Tick(32000, "Проверьте лицензии и товары");
        ProductLicenseManager.Instance.ActiveProducts.AddRange([1, 2]);
        NetworkLimiter.Instance.Allow = false;
        test.Tick(36000, "Игра отклонила число ящиков");
        Check(Orders.Count == 0 && Money.Charges == 0);
        NetworkLimiter.Instance.Allow = true;
        test.Tick(41000, "Проверяет запасы", limit: 1);
        test.Tick(41900, "Заказ оплачен и доставлен", limit: 1);
        Check(Orders.Single().ProductInCarts.Single().FirstItemID == 1 && Money.Money == 98.5f);
    }

    public static void Route()
    {
        using var test = new ControllerTests { reachable = false };
        PhotonNetwork.IsMasterClient = false;
        test.Tick(0, "");
        Check(test.moves.Count == 0);
        PhotonNetwork.IsMasterClient = true;
        InventoryManager.Instance.Boxes.AddRange([new(5, 1, 1), new(5, 2, 1)]);
        test.Tick(4000, "Ошибка проверки запасов");
        test.Tick(8000, "Ошибка проверки запасов");
        Check(test.messages.Count == 1 && test.logs.Count == 1 && test.logs[0].Contains("InvalidOperationException"));
        InventoryManager.Instance.Boxes.Clear();
        test.Tick(12000, "Идёт к стеллажу");
        test.Tick(72000, "Ищет другой стеллаж");
        test.reachable = true;
        test.Tick(76000, "Проверяет запасы");
        Check(test.moves.SequenceEqual([1, 2]));
        Cart.m_computerRef.IsOccupied = true;
        test.Tick(76900, "Ждёт свободный компьютер");
        Cart.m_computerRef.IsOccupied = false;
        test.Tick(81000, "Проверяет запасы");
        PhotonNetwork.CurrentRoom = new(2);
        test.Tick(81900, "");
        Check(Orders.Count == 0 && Money.Charges == 0);
    }

    public static void Alternatives()
    {
        using (var test = new ControllerTests())
        {
            Slots.Add(new(1, 1, 11));
            test.blocked.Add(1);
            test.Tick(0, "Ищет другой стеллаж");
            test.Tick(1, "Проверяет запасы");
            test.Tick(901, "Заказ оплачен и доставлен");
            Check(test.moves.SequenceEqual([1, 11, 50]));
            Check(Orders.Single().ProductInCarts.Select(i => i.FirstItemCount).SequenceEqual([2, 1]));
            Check(Money.Charges == 1 && Money.Money == 95.5f);
        }
        using (var test = new ControllerTests())
        {
            test.blocked.UnionWith([1, 2]);
            test.Tick(0, "Ищет другой стеллаж");
            test.Tick(1, "Нет пути к стеллажу");
            Check(Orders.Count == 0 && Money.Charges == 0 && test.gestures == 0);
            test.blocked.Remove(2);
            test.Tick(4001, "Ищет другой стеллаж");
            test.Tick(4002, "Проверяет запасы");
            test.Tick(4902, "Заказ оплачен и доставлен");
            Check(test.moves.SequenceEqual([1, 2, 1, 2, 50]));
            Check(Orders.Single().ProductInCarts.Count == 2 && Money.Charges == 1 && Money.Money == 96.5f);
        }
        using (var test = new ControllerTests())
        {
            test.blocked.Add(1);
            test.Tick(0, "Ищет другой стеллаж", limit: 1);
            test.Tick(1, "Проверяет запасы", limit: 1);
            test.Tick(901, "Заказ оплачен и доставлен", limit: 1);
            Check(test.moves.SequenceEqual([1, 2, 50]) && Orders.Single().ProductInCarts.Single().FirstItemID == 1);
        }
    }

    public static void Carried()
    {
        using var test = new ControllerTests();
        Slots.RemoveAt(1);
        test.Tick(0, "Проверяет запасы");
        test.Tick(900, "Заказ оплачен и доставлен");
        var box = StorageStreet.Instance.Street.Single();
        StorageStreet.Instance.Street.Clear();
        test.Tick(4900, "Запаса достаточно");
        InventoryManager.Instance.Boxes.Clear();
        test.Tick(8900, "Сверьте ящики в пути");
        test.Tick(9800, "Сверьте ящики в пути");
        test.Tick(12900, "Сверьте ящики в пути");
        var clerk = new Clerk { CarryingBox = true, CurrentBox = box };
        EmployeeManager.Instance.m_ActiveRestockers.Add(clerk);
        test.Tick(16900, "Запаса достаточно");
        InventoryManager.Instance.Boxes.Add(box.Data);
        Slots[0].Data.RackedBoxDatas.Add(box.Data);
        test.Tick(20900, "Запаса достаточно");
        Check(Orders.Count == 1 && Money.Charges == 1 && Money.Money == 98.5f);
        clerk.CarryingBox = false;
        InventoryManager.Instance.Boxes.Clear();
        Slots[0].Data.RackedBoxDatas.Clear();
        DisplayManager.Instance.Displayed[1] = 9;
        test.Tick(24900, "Проверяет запасы");
        test.Tick(25800, "Заказ оплачен и доставлен");
        Check(Orders.Count == 2 && Money.Charges == 2 && test.roster.Ledger.Spent == 300);
    }

    public static void ExternalSupply()
    {
        using var test = new ControllerTests();
        test.Tick(0, "Проверяет запасы");
        Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        test.Tick(900, "Сверьте оплаченную поставку");
        test.Tick(4900, "Сверьте оплаченную поставку");
        Check(Orders.Count == 0 && Money.Charges == 1 && test.roster.Ledger.Spent == 0);
        var box = new Box(new(999, 1, 10));
        StorageStreet.Instance.Street.Add(box);
        test.Tick(8900, "Ждёт остальные ящики поставки");
        StorageStreet.Instance.Street.Clear();
        test.Tick(12900, "Ждёт остальные ящики поставки");
        test.Tick(16900, "Проверяет запасы");
        test.Tick(17800, "Заказ оплачен и доставлен");
        Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 && test.roster.Ledger.Spent == 250);
        Check(Money.Money == 96 && Money.Charges == 2);
        test.Tick(21800, "Сверьте ящики в пути");
        Slots[0].Data.RackedBoxDatas.Add(box.Data);
        test.Tick(25800, "Запаса достаточно");
        Check(test.logs.Any(s => s.Contains("external supply payment signal")));
    }

    public static void SplitSupply()
    {
        foreach (int first in new[] { 1, 2 })
        foreach (string gate in new[] { "none", "pc", "budget", "two payments" })
        {
            using var test = new ControllerTests();
            bool separate = gate == "two payments";
            if (separate)
            {
                Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
                Money.MoneyTransition(-2.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
            }
            else Money.MoneyTransition(-3.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
            var boxes = InventoryManager.Instance.Boxes;
            boxes.Add(new(991, first, 10));
            Cart.m_computerRef.IsOccupied = gate == "pc";
            string waiting = gate switch
            {
                "pc" => "Ждёт свободный компьютер",
                "budget" => "Задайте дневной бюджет",
                _ => "Ждёт остальные ящики поставки"
            };
            long budget = gate == "budget" ? 0 : 1000;
            test.Tick(0, waiting, budget);
            test.Tick(900, waiting, budget);
            Check(Orders.Count == 0 && test.moves.Count == 0 && Money.Charges == (separate ? 2 : 1));
            boxes.Add(new(992, 3 - first, 10));
            test.Tick(4900, waiting, budget);
            Cart.m_computerRef.IsOccupied = false;
            test.Tick(8900, "Ждёт остальные ящики поставки");
            test.Tick(12900, "Запаса достаточно");
            Check(Orders.Count == 0 && test.moves.Count == 0 && Money.Charges == (separate ? 2 : 1) &&
                Money.Money == (separate ? 96 : 96.5f) && test.roster.Ledger.Spent == 0 &&
                boxes.Single(b => b.ProductID == 1).ProductCount == 10 &&
                boxes.Single(b => b.ProductID == 2).ProductCount == 10);

            boxes.Single(b => b.ProductID == 1).ProductCount = 0;
            test.Tick(16900, "Проверяет запасы", budget: 150);
            test.Tick(17800, "Заказ оплачен и доставлен", budget: 150);
            test.Tick(21800, "Запаса достаточно", budget: 150);
            Check(Orders.Single().ProductInCarts.Single().FirstItemID == 1 && test.roster.Ledger.Spent == 150 &&
                Money.Charges == (separate ? 3 : 2) && Money.Money == (separate ? 94.5f : 95));
        }
    }

    public static void SupplyBoundary()
    {
        using var test = new ControllerTests();
        Money.MoneyTransition(-3.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        var first = new BoxData(991, 1, 10);
        var second = new BoxData(992, 2, 0);
        Slots[0].Data.RackedBoxDatas.Add(first);
        test.Tick(0, "Ждёт остальные ящики поставки");
        Slots[0].Data.RackedBoxDatas.Clear();
        InventoryManager.Instance.Boxes.Add(second);
        test.Tick(4000, "Ждёт остальные ящики поставки");
        // The next filled box is observed precisely when the delay would expire.
        second.ProductCount = 10;
        test.Tick(8000, "Ждёт остальные ящики поставки");
        // Transferring the first UID cannot indefinitely extend the delay.
        InventoryManager.Instance.Boxes.Add(first);
        test.Tick(12000, "Ждёт остальные ящики поставки");
        test.Tick(16000, "Запаса достаточно");
        Check(Orders.Count == 0 && test.moves.Count == 0 && Money.Charges == 1 &&
            Money.Money == 96.5f && test.roster.Ledger.Spent == 0);
    }

    public static void EarlySupply()
    {
        foreach (string gate in new[] { "none", "pc", "budget" })
        foreach (bool earlyBox in new[] { false, true })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
            long start = 0;
            if (gate != "none")
            {
                Cart.m_computerRef.IsOccupied = gate == "pc";
                test.Tick(0, gate == "pc" ? "Ждёт свободный компьютер" : "Задайте дневной бюджет",
                    budget: gate == "pc" ? 1000 : 0);
                Cart.m_computerRef.IsOccupied = false;
                start = 4000;
            }

            var boxes = InventoryManager.Instance.Boxes;
            if (!earlyBox)
            {
                test.Tick(start, "Сверьте оплаченную поставку");
                test.Tick(start + 900, "Сверьте оплаченную поставку");
                Check(Orders.Count == 0 && Money.Charges == 1 && boxes.Count == 0);
                start += 4000;
            }
            boxes.Add(new(999, 1, 10));
            test.Tick(start, "Ждёт остальные ящики поставки");
            start += 8000;
            test.Tick(start, "Запаса достаточно");
            Check(test.moves.Count == 0 && Orders.Count == 0 && Money.Charges == 1 && Money.Money == 98.5f &&
                boxes.Single().ProductCount == 10 && test.roster.Ledger.Spent == 0);

            // Actual consumption reopens the deficit. The manual purchase did not use the buyer's budget.
            boxes.Single().ProductCount = 0;
            test.Tick(start + 4000, "Проверяет запасы", budget: 150);
            test.Tick(start + 4900, "Заказ оплачен и доставлен", budget: 150);
            Check(Orders.Count == 1 && Money.Charges == 2 && Money.Money == 97 && test.roster.Ledger.Spent == 150);
        }
    }

    public static void ExistingSupply()
    {
        using var test = new ControllerTests(() => StorageStreet.Instance.Street.Add(new(new(10, 2, 10))));
        Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        test.Tick(0, "Сверьте оплаченную поставку");
        var old = StorageStreet.Instance.Street.Single();
        StorageStreet.Instance.Street.Clear();
        Slots[1].Data.RackedBoxDatas.Add(old.Data);
        test.Tick(4000, "Сверьте оплаченную поставку");
        InventoryManager.Instance.Boxes.Add(new(999, 1, 10));
        test.Tick(8000, "Ждёт остальные ящики поставки");
        test.Tick(16000, "Запаса достаточно");
        Check(Orders.Count == 0 && Money.Charges == 1 && Money.Money == 98.5f && test.roster.Ledger.Spent == 0);
    }

    public static void PausedSupply()
    {
        using var test = new ControllerTests(() => InventoryManager.HasInstance = false);
        Slots.RemoveAt(1);
        try { test.Tick(0, "Задайте дневной бюджет", budget: 0); }
        finally { InventoryManager.HasInstance = true; }
        test.Tick(4000, "Задайте дневной бюджет", budget: 0);
        Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        test.Tick(8000, "Задайте дневной бюджет", budget: 0);
        var box = new BoxData(999, 1, 10);
        InventoryManager.Instance.Boxes.Add(box);
        test.Tick(12000, "Задайте дневной бюджет", budget: 0);
        Check(test.moves.Count == 0 && Money.Charges == 1 && Orders.Count == 0 && test.roster.Ledger.Spent == 0);
        // The manual supply can be unloaded and sold before the first quote.
        box.ProductCount = 0;
        InventoryManager.Instance.Boxes.Clear();
        test.Tick(16000, "Ждёт остальные ящики поставки", budget: 150);
        test.Tick(20000, "Проверяет запасы", budget: 150);
        test.Tick(20900, "Заказ оплачен и доставлен", budget: 150);
        Check(Orders.Count == 1 && Money.Charges == 2 && Money.Money == 97 && test.roster.Ledger.Spent == 150);
    }

    public static void OccupiedSupply()
    {
        using var test = new ControllerTests();
        Cart.m_computerRef.IsOccupied = true;
        test.Tick(0, "Ждёт свободный компьютер");
        Money.MoneyTransition(-2.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        InventoryManager.Instance.Boxes.Add(new(998, 2, 10));
        test.Tick(4000, "Ждёт свободный компьютер");
        Money.MoneyTransition(-1.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        Cart.m_computerRef.IsOccupied = false;
        // The first receipt was observed while the player was using the PC.
        // It cannot release a later payment for a different product.
        test.Tick(8000, "Сверьте оплаченную поставку");
        test.Tick(8900, "Сверьте оплаченную поставку");
        InventoryManager.Instance.Boxes.Add(new(999, 1, 10));
        test.Tick(12000, "Ждёт остальные ящики поставки");
        test.Tick(20000, "Запаса достаточно");
        Check(test.moves.Count == 0 && Orders.Count == 0 && Money.Charges == 2 &&
            Money.Money == 96 && test.roster.Ledger.Spent == 0);
    }

    public static void RestoredTransit()
    {
        using var test = new ControllerTests();
        Slots.RemoveAt(1);
        var box = new Box(new(222, 1, 10));
        var clerk = new Clerk { CarryingBox = true, CurrentBox = box };
        EmployeeManager.Instance.m_ActiveRestockers.Add(clerk);
        test.Tick(0, "Запаса достаточно");
        clerk.CarryingBox = false;
        test.Tick(4000, "Сверьте ящики в пути");
        test.Tick(8000, "Сверьте ящики в пути");
        box.Data.ProductCount = 0;
        DisplayManager.Instance.Displayed[1] = 10;
        test.Tick(12000, "Запаса достаточно");
        DisplayManager.Instance.Displayed[1]--;
        test.Tick(16000, "Проверяет запасы");
        test.Tick(16900, "Заказ оплачен и доставлен");
        Check(Orders.Count == 1 && Money.Charges == 1);
        Check(test.logs.Any(s => s.Contains("Delivery begin -> Delivery returned -> boxes verified -> " +
            "issuing debit -> transition -> balance verified")));
    }

    public static void Shipping()
    {
        foreach (int end in new[] { 50, 100 })
        {
            using var test = new ControllerTests();
            Slots[0] = new(1, 50);
            Cart.m_ShippingCosts[0] = new((1, end), .5f);
            test.Tick(0, "Проверяет запасы", 10000);
            test.Tick(900, end == 50 ? "Партия оплачена, далее новый сбор" : "Заказ оплачен и доставлен", 10000);
            if (end == 50)
            {
                test.Tick(4900, "Не хватает дневного бюджета", 5299);
                test.Tick(8900, "Проверяет запасы", 5300);
                test.Tick(9800, "Заказ оплачен и доставлен", 5300);
            }
            Check(Orders.Count == (end == 50 ? 2 : 1) && Money.Charges == Orders.Count);
            Check(test.roster.Ledger.Spent == (end == 50 ? 5300 : 5250));
            Check(StorageStreet.Instance.Street.Count == 51);
        }
        using (var test = new ControllerTests())
        {
            Slots.RemoveAt(1);
            Cart.m_ShippingCosts[0] = new((1, 50), .49f);
            Money.Money = 131082;
            test.Tick(0, "Нельзя точно списать сумму заказа", 149);
            test.Tick(4000, "Нельзя точно списать сумму заказа", 149);
            Check(test.moves.Count == 0 && Money.Charges == 0 && Orders.Count == 0);
            Money.Money = 100;
            test.Tick(8000, "Проверяет запасы", 149);
            test.Tick(8900, "Заказ оплачен и доставлен", 149);
            Check(test.roster.Ledger.Spent == 149 && Money.Charges == 1);
        }
    }

    public static void PendingPayment()
    {
        foreach (bool otherThread in new[] { true, false })
        {
            using var test = new ControllerTests();
            DeliveryManager.Instance.DuringDelivery = () =>
            {
                void Request() => StaffFunds.Observe(-3.5f, false, true, request: true);
                if (otherThread) System.Threading.Tasks.Task.Run(Request).GetAwaiter().GetResult();
                else Request();
            };
            test.Tick(0, "Проверяет запасы", 350, 9650);
            test.Tick(900, "Сверьте оплату и доставку", 350, 9650);
            Check(Orders.Count == 1 && Money.Charges == 0 && test.roster.Ledger.Uncertain);
            Money.MoneyTransition(-3.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
            test.Tick(4900, "Сверьте оплату и доставку", 350, 9650);
            Check(Orders.Count == 1 && Money.Charges == 1 && Money.Money == 96.5f);
            Check(test.logs.Any(s => s.Contains("Delivery begin") && s.Contains("boxes verified") &&
                !s.Contains("issuing debit")));
        }
    }

    public static void Data()
    {
        using var test = new ControllerTests();
        Cart.m_ShippingCosts.Clear();
        test.Tick(0, "Нет тарифов доставки");
        Cart.m_ShippingCosts.Add(new((3, 2), 1f));
        test.Tick(4000, "Ошибка тарифа доставки");
        Cart.m_ShippingCosts[0] = new((3, 10), 1f);
        test.Tick(8000, "Нет тарифа для лимита заказа", limit: 1);
        test.Tick(12000, "Нет тарифа для числа ящиков");
        Cart.m_ShippingCosts.Add(new((1, 2), 0.5f));
        Slots.Clear();
        test.Tick(16000, "Назначьте товар на стеллаже");
        Slots.Add(new(1, 0));
        test.Tick(20000, "Нет вместимости на стеллаже");
        Slots[0] = new(1, 1);
        test.Tick(24000, "Проверяет запасы");
        NetworkLimiter.Instance.Allow = false;
        test.Tick(24900, "Игра отклонила число ящиков");
        Check(test.logs.Count == 1 && Orders.Count == 0 && Money.Charges == 0);
    }

    public static void Payment()
    {
        foreach (bool partial in new[] { true, false })
        {
            using var test = new ControllerTests();
            DeliveryManager.Instance.Partial = partial;
            DeliveryManager.Instance.DuringDelivery = () =>
            {
                test.Tick(900, "Идёт к компьютеру");
                if (!partial) Money.MoneyTransition(-3.5f, MoneyManager.TransitionType.SUPPLY_COSTS, true);
            };
            test.Tick(0, "Проверяет запасы");
            test.Tick(900, partial ? "Сверьте оплату и доставку" : "Заказ оплачен и доставлен");
            test.Tick(4900, partial ? "Сверьте оплату и доставку" : "Запаса достаточно");
            Check(Orders.Count == 1 && Money.Charges == (partial ? 0 : 1) && test.roster.Ledger.Uncertain == partial);
        }
    }
}
