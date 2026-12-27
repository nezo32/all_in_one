extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using Photon.Pun;
using Native = unity::UnityEngine.Object;

internal sealed partial class ControllerTests : IDisposable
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
        DeliveryManager.Instance.Observer = controller.Supply;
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
        controller.Tick(new SessionSnapshot(session, 0, limit, zone, budget, reserve, roster.Snapshot(),
            supplyReview: roster.SupplyReview), ms);
        string actual = messages.LastOrDefault() ?? "";
        if (expected != actual) throw new InvalidOperationException($"At {ms} expected '{expected}', got '{actual}'");
    }

    public static void NativeSolo()
    {
        long generation = 1;
        PhotonAuthority.NativeGeneration = () => generation;
        void Solo()
        {
            PhotonNetwork.CurrentRoom = null;
            PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = false;
            Money.NetworkMoneyManager = false;
            NetworkLimiter.HasInstance = NetworkObjectGenerator.HasInstance = false;
            NetworkLimiter.Instance.Allow = false;
        }
        try
        {
            using (var first = new ControllerTests(Solo))
            {
                first.Tick(0, "Проверяет запасы", 350);
                ++generation;
                first.Tick(900, "", 350);
                Check(Orders.Count == 0 && Money.Charges == 0);
            }
            foreach (var (limiter, generator) in new[] { (false, false), (true, false), (false, true) })
            {
                using var second = new ControllerTests(Solo);
                NetworkLimiter.HasInstance = limiter;
                NetworkObjectGenerator.HasInstance = generator;
                second.Tick(0, "Проверяет запасы", 350);
                second.Tick(900, "Заказ оплачен и доставлен", 350);
                second.Tick(4900, "Запаса достаточно", 350);
                Check(Orders.Single().ProductInCarts.Count == 2 && Money.Charges == 1 && Money.Money == 96.5f &&
                    second.roster.Ledger.Spent == 350 && InventoryManager.Instance.Boxes.Count == 2);
            }
            using (var limited = new ControllerTests(Solo))
            {
                limited.Tick(0, "Проверяет запасы", limit: 1);
                limited.Tick(900, "Заказ оплачен и доставлен", limit: 1);
                limited.Tick(4900, "Освободите зону выгрузки", zone: 1);
                Check(Orders.Single().ProductInCarts.Single().FirstItemCount == 1 &&
                    Money.Charges == 1 && Money.Money == 98.5f);
            }
            using (var partial = new ControllerTests(Solo))
            {
                DeliveryManager.Instance.Partial = true;
                partial.Tick(0, "Проверяет запасы");
                partial.Tick(900, "Сверьте оплату и доставку");
                partial.Tick(4900, "Сверьте оплату и доставку");
                Check(Orders.Count == 1 && Money.Charges == 0 && partial.roster.Ledger.Uncertain);
            }
            using (var manual = new ControllerTests(Solo))
            {
                var receipt = manual.controller.Supply;
                receipt.EnterPurchase();
                Pay(1.5f);
                Check(receipt.EnterDelivery(CartFor(1)));
                InventoryManager.Instance.Boxes.Add(new(991, 1, 10));
                receipt.LeaveDelivery(false); // The native call returned without a linked spawn UID.
                receipt.LeavePurchase(false);
                manual.Tick(0, Review);
                manual.Tick(3600000, Review);
                Check(Orders.Count == 0 && Money.Charges == 1 && manual.roster.SupplyReview > 0);
            }
        }
        finally
        {
            PhotonAuthority.NativeGeneration = null;
            PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = true;
            NetworkLimiter.HasInstance = NetworkObjectGenerator.HasInstance = true;
        }
    }

    public static void NativeReceipt()
    {
        try
        {
            foreach (string mode in new[] { "verified", "pay last", "duplicate", "old box", "extra", "wrong product",
                         "open", "missing", "unlinked", "wrong debit", "previous review", "changed stock", "network" })
            {
                using var test = new ControllerTests(() =>
                {
                    PhotonAuthority.NativeGeneration = () => 1;
                    PhotonNetwork.InRoom = mode == "network";
                    NetworkObjectGenerator.HasInstance = mode == "network";
                });
                var street = StorageStreet.Instance.Street;
                var loose = InventoryManager.Instance.Boxes;
                var existing = new BoxData(900, 99, 10);
                var one = new BoxData(991, 1, 10);
                var two = new BoxData(mode == "duplicate" ? 991 : 992, mode == "wrong product" ? 2 : 1, 10)
                    { IsOpen = mode == "open" };
                street.Add(new(existing));
                if (mode == "old box") street.Add(new(one));
                if (mode == "previous review") test.roster.RequireSupplyReview();
                if (mode == "unlinked") Pay(2.5f);
                var receipt = test.controller.Supply;
                receipt.EnterPurchase();
                if (mode is not ("pay last" or "unlinked")) Pay(2.5f);
                Check(receipt.EnterDelivery(CartFor(1, 1)));
                if (mode == "changed stock") existing.ProductCount--;
                street.Add(new(one));
                loose.Add(one);
                if (mode != "missing") street.Add(new(two));
                if (mode == "extra") street.Add(new(new(993, 1, 10)));
                receipt.LeaveDelivery(false);
                if (mode == "pay last") Pay(2.5f);
                if (mode == "wrong debit") Money.Money += 1;
                receipt.LeavePurchase(false);
                if (mode is "verified" or "pay last")
                {
                    test.Tick(0, "Проверяет запасы");
                    test.Tick(900, "Заказ оплачен и доставлен");
                    test.Tick(4900, "Запаса достаточно");
                    Check(test.roster.SupplyReview == 0 && Money.Charges == 2 && Money.Money == 95 &&
                        Orders.Single().ProductInCarts.Single().FirstItemID == 2 && test.roster.Ledger.Spent == 250);
                    Check(test.logs.Any(entry => entry.Contains("native street receipt verified")));
                }
                else
                {
                    test.Tick(0, Review);
                    if (mode == "missing") street.Add(new(two));
                    test.Tick(3600000, Review);
                    Check(test.roster.SupplyReview != 0 && Money.Charges == 1 && Orders.Count == 0, mode);
                }
            }
        }
        finally
        {
            PhotonAuthority.NativeGeneration = null;
            PhotonNetwork.InRoom = NetworkObjectGenerator.HasInstance = true;
        }
    }

    public static void RegistrationRecovery()
    {
        foreach (string mode in new[] { "read", "save", "new payment", "wrong UID", "conflict" })
        {
            using var test = new ControllerTests();
            var one = new BoxData(991, 1, 10);
            var boxes = InventoryManager.Instance.Boxes;
            test.Checkout(1.5f, [one], () =>
            {
                boxes.Add(mode == "wrong UID" ? new(777, 1, 10) : one);
                StorageStreet.Instance.Unreadable = true;
            }, request: true);
            var pending = test.roster.SupplyReview;
            test.Tick(0, Waiting);
            test.controller.Supply.Flush();
            Check(test.logs.Any(entry => entry.Contains("retrying registration")) && pending > 0 &&
                pending == test.roster.SupplyReview && Money.Charges == 1 && Orders.Count == 0);
            StorageStreet.Instance.Unreadable = false;
            if (mode == "new payment") Pay(1.5f);
            if (mode == "conflict") boxes.Add(new(991, 2, 10));
            if (mode == "save")
            {
                test.controller.Supply.Flush();
                var saved = new ShopState();
                new SessionHost(test.roster, (_, _) => false).Capture(saved);
                Check(!saved.SupplyPending);
            }
            if (mode is "new payment" or "conflict" or "wrong UID")
            {
                string status = mode == "wrong UID" ? Waiting : Review;
                test.Tick(900, status);
                if (mode == "conflict") boxes.RemoveAt(1);
                test.Tick(3600000, status);
                Check(test.roster.SupplyReview > 0 && Money.Charges == (mode == "new payment" ? 2 : 1) &&
                    test.roster.Ledger.Spent == 0 && Orders.Count == 0);
                continue;
            }
            test.Tick(900, "Проверяет запасы");
            test.Tick(1800, "Заказ оплачен и доставлен");
            test.Tick(5800, "Запаса достаточно");
            Check(test.roster.SupplyReview == 0 && test.roster.Ledger.Spent == 250 && Money.Charges == 2 &&
                Money.Money == 96 && Orders.Single().ProductInCarts.Single().FirstItemID == 2 &&
                test.logs.Any(entry => entry.Contains("spawn receipt verified")));
        }
    }

    public static void RoomServices()
    {
        // A real room takes precedence even if the native generation callback still returns a value.
        PhotonAuthority.NativeGeneration = () => 1;
        try
        {
            foreach (bool offline in new[] { false, true })
            {
                PhotonNetwork.OfflineMode = offline;
                using var test = new ControllerTests();
                NetworkLimiter.HasInstance = NetworkObjectGenerator.HasInstance = false;
                test.Tick(0, "Ждёт сетевых лимитов");
                NetworkObjectGenerator.HasInstance = true;
                test.Tick(4000, "Ждёт сетевых лимитов");
                NetworkLimiter.HasInstance = true;
                NetworkObjectGenerator.HasInstance = false;
                test.Tick(8000, "Ждёт сетевую поставку");
                NetworkObjectGenerator.HasInstance = true;
                NetworkLimiter.Instance.Allow = false;
                test.Tick(12000, "Игра отклонила число ящиков");
                Check(test.moves.Count == 0 && Orders.Count == 0 && Money.Charges == 0);
                NetworkLimiter.Instance.Allow = true;
                test.Tick(16000, "Проверяет запасы");
                NetworkObjectGenerator.HasInstance = false;
                test.Tick(16900, "Ждёт сетевую поставку");
                Check(Orders.Count == 0 && Money.Charges == 0);
            }
        }
        finally
        {
            PhotonAuthority.NativeGeneration = null;
            PhotonNetwork.OfflineMode = false;
            NetworkLimiter.HasInstance = NetworkObjectGenerator.HasInstance = true;
        }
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
        Slots[0] = new(1, 4);
        var racked = Slots[0].Data.RackedBoxDatas;
        racked.AddRange([new(1, 1, 3), new(4, 1, 1)]);
        StorageStreet.Instance.Street.Add(new(new(2, 1, 2)));
        InventoryManager.Instance.Boxes.AddRange([new(1, 1, 3), new(2, 1, 2), new(3, 1, 1)]);
        test.Tick(0, "Запаса достаточно");
        racked[1].ProductCount = 0;
        racked.RemoveAt(1);
        test.Tick(4000, "Проверяет запасы");
        racked.Add(new(5, 1, 1));
        test.Tick(4900, "Запаса достаточно");
        Check(Orders.Count == 0 && Money.Charges == 0);
    }

    public static void WarehouseOnly()
    {
        using var test = new ControllerTests();
        Slots.RemoveAt(1);
        Slots[0] = new(1, 6);
        var rack = Slots[0].Data.RackedBoxDatas;
        rack.AddRange([new(1, 1, 10), new(2, 1, 10)]);
        var unloading = new Box(new(3, 1, 10));
        var moving = new Box(new(4, 1, 10));
        var clerk = new Clerk { CarryingBox = true, CurrentBox = moving };
        EmployeeManager.Instance.m_ActiveRestockers.Add(clerk);
        StorageStreet.Instance.Street.Add(unloading);
        InventoryManager.Instance.Boxes.AddRange([rack[0], unloading.Data, moving.Data, new(5, 1, 0)]);
        CartManager.Instance.CartData.ProductInCarts.Add(new(1, 1) { FirstItemCount = 2 });
        test.Tick(0, "Проверяет запасы");
        test.Tick(900, "Заказ оплачен и доставлен");
        Check(Orders.Single().ProductInCarts.Single().FirstItemCount == 2 && Money.Money == 97.5f);
        test.Tick(4900, "Запаса достаточно");
        rack.Add(moving.Data);
        rack.AddRange(StorageStreet.Instance.Street.Select(box => box.Data));
        test.Tick(8900, "Запаса достаточно");
        clerk.CarryingBox = false;
        InventoryManager.Instance.Boxes.Clear();
        StorageStreet.Instance.Street.Clear();
        test.Tick(12900, "Запаса достаточно");
        Check(rack.Count == 6 && Money.Charges == 1);
        rack[0].ProductCount = 0;
        rack.RemoveAt(0);
        test.Tick(16900, "Проверяет запасы");
        test.Tick(17800, "Заказ оплачен и доставлен");
        test.Tick(21800, "Запаса достаточно");
        Check(Orders.Count == 2 && Orders[1].ProductInCarts.Single().FirstItemCount == 1 &&
            Money.Charges == 2 && Money.Money == 96 && test.roster.Ledger.Spent == 400);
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

    public static void InspectionPoints()
    {
        foreach (bool throws in new[] { false, true })
        foreach (bool walking in new[] { false, true })
        {
            using var test = new ControllerTests();
            Slots[0] = new(1, 3, 10);
            Slots[0].Data.RackedBoxDatas.Add(new(7, 1, 10));
            Slots[1] = new(1, 1, 11);
            if (walking)
            {
                test.reachable = false;
                test.Tick(0, "Идёт к стеллажу");
                test.Tick(100, "Идёт к стеллажу");
                test.reachable = true;
            }
            if (throws) Slots[0].UnreadableAnchor = true;
            else Slots[0].Anchor = null;
            if (walking) test.Tick(200, "Ищет другой стеллаж");
            test.Tick(300, "Проверяет запасы");
            Check(Orders.Count == 0 && Money.Charges == 0);
            test.Tick(1200, "Заказ оплачен и доставлен");
            test.Tick(5200, "Запаса достаточно");
            Check(test.moves.SequenceEqual(walking ? [10, 10, 11, 50] : [11, 50]));
            Check(Orders.Single().ProductInCarts.Single().FirstItemCount == 3 &&
                Money.Charges == 1 && Money.Money == 96.5f && test.roster.SupplyReview == 0);
        }
        using (var test = new ControllerTests())
        {
            Slots[0].UnreadableAnchor = true;
            var second = Slots[1].Anchor;
            Slots[1].Anchor = null;
            test.Tick(0, "Нет пути к стеллажу");
            Check(test.moves.Count == 0 && Orders.Count == 0 && Money.Charges == 0);
            Slots[1].Anchor = second;
            test.Tick(4000, "Проверяет запасы");
            test.Tick(4900, "Заказ оплачен и доставлен");
            Check(test.moves.SequenceEqual([2, 50]) && Orders.Single().ProductInCarts.Count == 2 &&
                Money.Charges == 1 && Money.Money == 96.5f);
        }
        using (var test = new ControllerTests { reachable = false })
        {
            Slots[1] = new(2, 1, 1);
            test.Tick(0, "Идёт к стеллажу");
            Slots[0].Anchor = null;
            test.Tick(100, "Ищет другой стеллаж");
            test.reachable = true;
            test.Tick(200, "Проверяет запасы");
            test.Tick(1100, "Заказ оплачен и доставлен");
            Check(test.moves.SequenceEqual([1, 1, 50]) && Orders.Single().ProductInCarts.Count == 2 &&
                Money.Charges == 1);
        }
        using (var test = new ControllerTests())
        {
            Slots[1] = new(2, 1, 1);
            test.blocked.Add(1);
            test.Tick(0, "Ищет другой стеллаж");
            test.Tick(1, "Нет пути к стеллажу");
            Check(test.moves.SequenceEqual([1]) && Orders.Count == 0 && Money.Charges == 0);
            test.blocked.Clear();
            test.Tick(4001, "Проверяет запасы");
            Check(test.moves.SequenceEqual([1, 1]));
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
        box.Data.ProductCount = 0;
        Slots[0].Data.RackedBoxDatas.Clear();
        test.Tick(24900, "Проверяет запасы");
        test.Tick(25800, "Заказ оплачен и доставлен");
        Check(Orders.Count == 2 && Money.Charges == 2 && test.roster.Ledger.Spent == 300);
    }

    public static void TransitCheckpoint()
    {
        foreach (bool native in new[] { false, true })
        foreach (bool afterTick in new[] { false, true })
        foreach (bool reload in new[] { false, true })
        foreach (bool missing in new[] { true, false })
            TransitCheckpoint(native, afterTick, reload, missing);
    }

    public static void BeforeFirstScan()
    {
        foreach (bool native in new[] { false, true })
        foreach (string gate in new[] { "pc", "budget", "save", "unavailable", "delayed", "unknown", "rack",
                     "active rack", "unreadable box", "delayed inventory", "conflicting count", "conflicting UID",
                     "street prefix", "street only", "inventory prefix", "conflict prefix", "carrier prefix",
                     "unreadable street", "empty prefix", "idle prefix", "street conflict", "save prefix",
                     "cross conflict", "street corroborated", "carrier corroborated",
                     "reused UID", "false empty", "partial rack" })
        {
            using var test = new ControllerTests(() =>
            {
                PhotonNetwork.InRoom = !native;
                PhotonAuthority.NativeGeneration = native ? () => 1 : null;
            });
            Slots.RemoveAt(1);
            test.Tick(0, "Проверяет запасы");
            test.Tick(900, "Заказ оплачен и доставлен");
            var first = StorageStreet.Instance.Street.Single();
            Check(first.Data.UID == 100 && first.Data.ProductCount == 10);
            var saved = new ShopState();
            test.controller.Supply.Flush();
            new SessionHost(test.roster, (_, _) => false).Capture(saved);
            Check(!saved.SupplyPending && saved.Spent == 150);
            saved.DailyBudget = gate == "budget" ? 0 : 1000;
            test.controller.Dispose();
            if (native) PhotonAuthority.NativeGeneration = () => 2;
            else PhotonNetwork.CurrentRoom = new(2);
            var host = SessionHost.Restore(saved, (_, _) => false);
            string status = "";
            using var buyer = new BuyingController(host.Roster, (_, _) => true, (_, _) => { }, _ => { }, _ => { },
                activity: value => status = value);
            DeliveryManager.Instance.Observer = buyer.Supply;
            void Tick(long now) => buyer.Tick(host.Snapshot(), now);
            void Apply(SessionAction action, long value)
            {
                var state = host.Snapshot();
                Check(host.Apply(1, new(state.SessionId, state.Version, Guid.NewGuid(), action, value))
                    == CommandResult.Applied);
            }
            void Save(bool pending)
            {
                buyer.Supply.Flush();
                host.Capture(saved);
                Check(saved.SupplyPending == pending && saved.Spent == 150 && saved.Day == 1 &&
                    !saved.Uncertain && saved.Placed.Count == 1 && saved.Invoices.Count == 1, gate);
            }
            try
            {
                if (gate is "delayed" or "unknown") StorageStreet.Instance.Street.Clear();
                if (gate == "delayed") InventoryManager.Instance.Boxes.Clear();
                if (gate is "pc" or "budget" or "delayed" or "rack" or "idle prefix")
                {
                    Cart.m_computerRef.IsOccupied = gate != "budget";
                    if (gate == "rack") Slots.Add(null!); // Slot not loaded yet.
                    if (gate == "idle prefix") StorageStreet.Instance.Street.Insert(0, null!);
                    Tick(4900);
                    if (gate == "rack") Slots.RemoveAt(1);
                    Check(status == (gate == "budget" ? "Задайте дневной бюджет" : "Ждёт свободный компьютер"));
                    if (gate == "delayed")
                    {
                        InventoryManager.Instance.Boxes.Add(first.Data);
                        Tick(5500); // Still waiting for the next market check.
                    }
                    Cart.m_computerRef.IsOccupied = false;
                    if (gate == "budget") Apply(SessionAction.SetDailyBudget, 1000);
                }
                else if (gate is "save" or "unavailable" or "unknown" or "save prefix")
                {
                    if (gate == "save prefix") StorageStreet.Instance.Street.Insert(0, null!);
                    InventoryManager.HasInstance = gate is "save" or "save prefix";
                    Save(gate != "save"); // No Tick in the new shop yet.
                    InventoryManager.HasInstance = true;
                }
                else
                {
                    // A bad entry before or after the paid box must not lose its UID,
                    // even when only one source has registered the delivery so far.
                    var loose = InventoryManager.Instance.Boxes;
                    var street = StorageStreet.Instance.Street;
                    if (gate is "delayed inventory" or "street only" or "carrier prefix") loose.Clear();
                    if (gate is "active rack" or "delayed inventory") Slots.Add(null!);
                    if (gate == "unreadable box") loose.Add(null!);
                    if (gate == "conflicting count") loose.Add(new(first.Data.UID, 1, 9));
                    if (gate == "conflicting UID") loose.AddRange([new(777, 1, 10), new(777, 2, 10)]);
                    if (gate is "street prefix" or "street only") street.Insert(0, null!);
                    if (gate == "street conflict") street.InsertRange(0, [new(new(777, 2, 10)), new(new(777, 1, 10))]);
                    if (gate == "cross conflict")
                    {
                        street[0] = new(new(first.Data.UID, 2, 10));
                    }
                    if (gate == "street corroborated")
                    {
                        street.Insert(0, new(new(first.Data.UID, 2, 10)));
                        street.Add(new(new(first.Data.UID, 2, 10)));
                    }
                    if (gate == "carrier corroborated")
                    {
                        street.Clear();
                        loose.Insert(0, new(first.Data.UID, 2, 10));
                        EmployeeManager.Instance.m_ActiveRestockers.Add(new() { CarryingBox = true, CurrentBox = first });
                    }
                    if (gate is "reused UID" or "false empty" or "partial rack")
                    {
                        Save(false); // This controller knows the paid box before the faulty scan.
                        street.Clear();
                        loose.Clear();
                        if (gate == "reused UID") loose.Add(new(first.Data.UID, 2, 0));
                        if (gate == "false empty") loose.AddRange([new(first.Data.UID, 1, 0), first.Data]);
                        if (gate == "partial rack") Slots[0].Data.RackedBoxDatas.AddRange([first.Data, null!]);
                    }
                    if (gate is "inventory prefix" or "conflict prefix" or "carrier prefix" or "empty prefix")
                        street.Clear();
                    if (gate == "inventory prefix") loose.Insert(0, null!);
                    if (gate == "conflict prefix")
                        loose.InsertRange(0, [new(777, 1, 10), new(777, 2, 10), new(777, 1, 10)]);
                    if (gate == "empty prefix") loose.Insert(0, new(first.Data.UID, 1, 0));
                    if (gate == "carrier prefix")
                        EmployeeManager.Instance.m_ActiveRestockers.AddRange([
                            new() { CarryingBox = true }, new() { CarryingBox = true, CurrentBox = first }]);
                    if (gate == "unreadable street") StorageStreet.Instance.Unreadable = true;
                    Tick(4900);
                    Check(status == "Ошибка проверки запасов", gate);
                    StorageStreet.Instance.Unreadable = false;
                    EmployeeManager.Instance.m_ActiveRestockers.Clear();
                    Slots[0].Data.RackedBoxDatas.Clear();
                    if (gate is "active rack" or "delayed inventory") Slots.RemoveAt(1);
                }
                StorageStreet.Instance.Street.Clear();
                InventoryManager.Instance.Boxes.Clear();
                Tick(8900);
                Tick(9800);
                Check(Orders.Count == 1 && Money.Charges == 1 && Money.Money == 98.5f &&
                    host.Roster.Ledger.Spent == 150, gate);
                bool manual = gate is "unknown" or "cross conflict";
                Check(status == (manual ? Review : "Сверьте ящики в пути"), gate);
                Save(true);
                var clerk = new Clerk { CarryingBox = true, CurrentBox = first };
                if (gate == "delayed inventory") InventoryManager.Instance.Boxes.Add(first.Data);
                else EmployeeManager.Instance.m_ActiveRestockers.Add(clerk);
                if (manual)
                {
                    Tick(13000);
                    Check(status == Review);
                    Apply(SessionAction.ConfirmSupply, host.Roster.SupplyReview);
                }
                Tick(13800);
                Check(status == "Запаса достаточно" && first.Data.ProductCount == 10 &&
                    Orders.Count == 1 && Money.Charges == 1 && Money.Money == 98.5f, gate);
                Save(false);
                clerk.CarryingBox = false;
                InventoryManager.Instance.Boxes.Clear();
                first.Data.ProductCount = 0;
                Tick(17800);
                Tick(18700);
                Check(Orders.Count == 2 && Money.Charges == 2 && Money.Money == 97 &&
                    host.Roster.Ledger.Spent == 300, gate);
            }
            finally
            {
                InventoryManager.HasInstance = true;
                PhotonNetwork.InRoom = true;
                PhotonAuthority.NativeGeneration = null;
            }
        }
    }

    public static void IdleObservation()
    {
        using var test = new ControllerTests();
        RackManager.Instance.m_Racks.Clear();
        Cart.m_computerRef.IsOccupied = true;
        for (int ms = 0; ms < 500; ++ms) test.Tick(ms, "Ждёт свободный компьютер");
        Check(StorageStreet.Instance.Reads == 1);
        test.controller.Supply.Flush();
        Check(test.roster.SupplyReview == 0 && StorageStreet.Instance.Reads == 2);
        RackManager.Instance.m_Racks.Add(new());
        Slots.RemoveAt(1);
        var box = new BoxData(321, 1, 10);
        Slots[0].Data.RackedBoxDatas.Add(box);
        InventoryManager.Instance.Boxes.Add(box);
        test.Tick(600, "Ждёт свободный компьютер");
        InventoryManager.Instance.Boxes.Clear();
        box.ProductCount = 0;
        Slots[0].Data.RackedBoxDatas.Clear();
        test.controller.Supply.Flush();
        Check(test.roster.SupplyReview == 0);
        Cart.m_computerRef.IsOccupied = false;
        test.Tick(4000, "Проверяет запасы");
        test.Tick(4900, "Заказ оплачен и доставлен");
        Check(Orders.Count == 1 && Money.Charges == 1);
    }

    public static void TransitReviewIsolation()
    {
        foreach (bool payment in new[] { false, true })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            test.Tick(0, "Проверяет запасы");
            test.Tick(900, "Заказ оплачен и доставлен");
            InventoryManager.HasInstance = false;
            try
            {
                test.controller.FlushSignals();
                Check(test.roster.SupplyReview == 0);
                test.controller.Supply.Flush();
                long token = test.roster.SupplyReview;
                Check(token > 0);
                test.Tick(1000, "Сверьте ящики в пути");
                test.controller.Supply.Flush();
                Check(test.roster.SupplyReview == token);
                if (payment)
                {
                    Pay(1.5f);
                    Check(test.roster.SupplyReview > token && !test.roster.TryCompleteSupply(token));
                }
            }
            finally { InventoryManager.HasInstance = true; }
            test.Tick(4900, payment ? Review : "Запаса достаточно");
            test.controller.Supply.Flush();
            Check((test.roster.SupplyReview > 0) == payment && Orders.Count == 1 &&
                Money.Charges == (payment ? 2 : 1) && test.roster.Ledger.Spent == 150);
        }
    }

    private static void TransitCheckpoint(bool native, bool afterTick, bool reload, bool missing)
    {
        using var test = new ControllerTests();
        test.controller.Dispose();
        Slots.RemoveAt(1);
        long generation = 1;
        PhotonAuthority.NativeGeneration = native ? () => generation : null;
        PhotonNetwork.InRoom = !native;
        var host = SessionHost.Restore(new ShopState
        {
            DailyBudget = 300, MinimumBalance = 9700, Roster = new RosterSnapshot(true, false, null, null)
        }, (_, _) => false);
        string status = "";
        BuyingController Start()
        {
            var buyer = new BuyingController(host.Roster, (_, _) => true, (_, _) => { }, _ => { }, _ => { },
                activity: s => status = s);
            DeliveryManager.Instance.Observer = buyer.Supply;
            return buyer;
        }
        var controller = Start();
        void Tick(long now) => controller.Tick(host.Snapshot(), now);
        ShopState Save()
        {
            controller.Supply.Flush();
            var saved = new ShopState();
            host.Capture(saved);
            Check(!saved.Uncertain && saved.Day == 1 && saved.Spent == 150 &&
                saved.Placed.Count == 1 && saved.Invoices.Count == 1);
            return saved;
        }
        void Restore(ShopState saved)
        {
            controller.Dispose();
            ++generation;
            if (!native) PhotonNetwork.CurrentRoom = new((IntPtr)generation);
            host = SessionHost.Restore(saved, (_, _) => false);
            controller = Start();
        }
        try
        {
            Tick(0);
            Tick(900);
            Check(Money.Charges == 1 && Money.Money == 98.5f);
            var first = StorageStreet.Instance.Street.Single();
            Check(first.Data.UID == 100 && first.Data.ProductCount == 10);
            StorageStreet.Instance.Street.Clear();
            if (missing) InventoryManager.Instance.Boxes.Clear();
            if (afterTick)
            {
                Tick(4900);
                Check(status == (missing ? "Сверьте ящики в пути" : "Запаса достаточно"));
            }
            var saved = Save();
            Check(saved.SupplyPending == missing);
            if (reload) Restore(saved);
            Tick(8900);
            Tick(9800);
            Tick(3600000);
            Check(status == (missing ? reload ? Review : "Сверьте ящики в пути" : "Запаса достаточно"));
            Check(Money.Charges == 1 && Money.Money == 98.5f && Orders.Count == 1);
            if (reload && missing)
            {
                var again = Save();
                Check(again.SupplyPending && again.SupplyRevision == saved.SupplyRevision);
                Restore(again);
                Tick(3600900);
                Check(status == Review);
            }
            var clerk = new Clerk { CarryingBox = true, CurrentBox = first };
            EmployeeManager.Instance.m_ActiveRestockers.Add(clerk);
            if (missing && reload)
            {
                Tick(3604000);
                var snapshot = host.Snapshot();
                Check(snapshot.SupplyReview > 0 && status == Review);
                Check(host.Apply(1, new(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
                    SessionAction.ConfirmSupply, snapshot.SupplyReview)) == CommandResult.Applied);
            }
            Tick(3608000);
            Check(status == "Запаса достаточно" && !Save().SupplyPending);
            Check(Orders.Count == 1 && Money.Charges == 1 && Money.Money == 98.5f);
            clerk.CarryingBox = false;
            first.Data.ProductCount = 0;
            InventoryManager.Instance.Boxes.Clear();
            Tick(3612000);
            Tick(3612900);
            Tick(3616900);
            Check(Orders.Count == 2 && Money.Charges == 2 && Money.Money == 97 &&
                host.Roster.Ledger.Spent == 300 && StorageStreet.Instance.Street.Single().Data.ProductCount == 10);
        }
        finally
        {
            controller.Dispose();
            PhotonNetwork.InRoom = true;
            PhotonAuthority.NativeGeneration = null;
        }
    }

    private const string Review = "Сверьте оплаченную поставку";
    private const string Waiting = "Ждёт остальные ящики поставки";

    private static void Pay(float amount, bool request = false)
    {
        Money.MoneyTransition(-amount, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        if (request) StaffFunds.Observe(-amount, false, true, request: true);
    }

    private static CartData CartFor(params int[] products)
    {
        var cart = new CartData();
        foreach (var line in products.GroupBy(id => id))
            cart.ProductInCarts.Add(new(line.Key, line.Key) { FirstItemCount = line.Count() });
        return cart;
    }

    private void Checkout(float amount, BoxData[] returned, Action register, bool payLast = false, bool request = false)
    {
        var receipt = controller.Supply;
        receipt.EnterPurchase();
        receipt.EnterPurchase(); // Nested Purchase_* calls belong to a single checkout.
        if (!payLast) Pay(amount, request);
        Check(receipt.EnterDelivery(CartFor(returned.Select(box => box.ProductID).ToArray())));
        foreach (var box in returned) receipt.Spawned(box, -1, -1);
        register();
        receipt.LeaveDelivery(false);
        if (payLast) Pay(amount, request);
        receipt.LeavePurchase(false);
        Check(roster.SupplyReview > 0);
        receipt.LeavePurchase(false);
    }

    public static void ExternalSupply()
    {
        using var test = new ControllerTests();
        test.Tick(0, "Проверяет запасы");
        Pay(1.5f);
        test.Tick(900, Review);
        test.Tick(4900, Review);
        Check(Orders.Count == 0 && Money.Charges == 1 && test.roster.Ledger.Spent == 0 && test.stops == 1);
        var box = new Box(new(999, 1, 10));
        StorageStreet.Instance.Street.Add(box);
        test.Tick(8900, Review);
        test.Tick(3600000, Review);
        Check(test.roster.TryCompleteSupply(test.roster.SupplyReview));
        test.Tick(3604000, "Проверяет запасы");
        test.Tick(3604900, "Заказ оплачен и доставлен");
        Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 && test.roster.Ledger.Spent == 250);
        Check(Money.Money == 96 && Money.Charges == 2);
        StorageStreet.Instance.Street.Clear();
        test.Tick(3608900, "Сверьте ящики в пути");
        Slots[0].Data.RackedBoxDatas.Add(box.Data);
        test.Tick(3612900, "Запаса достаточно");
        Check(test.logs.Any(s => s.Contains("external supply payment signal")));
    }

    public static void SplitSupply()
    {
        foreach (int first in new[] { 1, 2 })
        foreach (int delay in new[] { 4900, 8000, 12900, 3612900 })
        foreach (string gate in new[] { "none", "pc", "budget", "two payments" })
        {
            using var test = new ControllerTests();
            bool separate = gate == "two payments";
            if (separate) { Pay(1.5f); Pay(2.5f); }
            else Pay(3.5f);
            var boxes = InventoryManager.Instance.Boxes;
            boxes.Add(new(991, first, 10));
            Cart.m_computerRef.IsOccupied = gate == "pc";
            long budget = gate == "budget" ? 0 : 1000;
            var token = test.roster.SupplyReview;
            Check(token > 0);
            foreach (int at in new[] { 0, 900, 4900, 8000, 8900, 9800, 12900, 3600000, 3612900, 7212900 })
            {
                if (at == delay) boxes.Add(new(992, 3 - first, 10));
                if (at == 8000) { Cart.m_computerRef.IsOccupied = false; budget = 1000; }
                test.Tick(at, Review, budget);
                Check(test.roster.SupplyReview == token && Orders.Count == 0 && test.moves.Count == 0 &&
                    Money.Charges == (separate ? 2 : 1) && Money.Money == (separate ? 96 : 96.5f) &&
                    test.roster.Ledger.Spent == 0);
            }
            Check(boxes.Single(b => b.ProductID == 1).ProductCount == 10 &&
                boxes.Single(b => b.ProductID == 2).ProductCount == 10);
            Check(test.roster.TryCompleteSupply(token) && !test.roster.TryCompleteSupply(token));
            test.Tick(7216900, "Запаса достаточно");
            boxes.Single(b => b.ProductID == 1).ProductCount = 0;
            test.Tick(7220900, "Проверяет запасы", budget: 150);
            test.Tick(7221800, "Заказ оплачен и доставлен", budget: 150);
            test.Tick(7225800, "Запаса достаточно", budget: 150);
            Check(Orders.Single().ProductInCarts.Single().FirstItemID == 1 && test.roster.Ledger.Spent == 150 &&
                Money.Charges == (separate ? 3 : 2) && Money.Money == (separate ? 94.5f : 95));
        }
    }

    public static void SupplyBoundary()
    {
        foreach (int first in new[] { 1, 2 })
        foreach (int delay in new[] { 4900, 8000, 12900, 3612900 })
        foreach (bool payLast in new[] { true, false })
        {
            using var test = new ControllerTests();
            var one = new BoxData(991, first, 10);
            var two = new BoxData(992, 3 - first, 10);
            var boxes = InventoryManager.Instance.Boxes;
            test.Checkout(3.5f, [one, two], () => boxes.Add(one), payLast, request: true);
            Check(test.roster.SupplyReview > 0);
            var unrelated = new BoxData(777, two.ProductID, 10);
            foreach (int at in new[] { 0, 900, 4900, 8000, 8900, 9800, 12900, 3600000, 3612900 })
            {
                if (at == 900) boxes.Add(unrelated);
                if (at == delay)
                {
                    unrelated.ProductCount = 0;
                    boxes.Remove(unrelated);
                    boxes.Add(two);
                }
                test.Tick(at, at < delay ? Waiting : "Запаса достаточно");
                Check((test.roster.SupplyReview > 0) == (at < delay));
                Check(Orders.Count == 0 && Money.Charges == 1 && test.moves.Count == 0 &&
                    Money.Money == 96.5f && test.roster.Ledger.Spent == 0);
            }
            Check(boxes.Count == 2 && boxes.Sum(box => box.ProductCount) == 20);
            var consumed = boxes.Single(box => box.ProductID == 2);
            consumed.ProductCount--;
            test.Tick(3616900, "Запаса достаточно");
            consumed.ProductCount = 0;
            test.Tick(3620900, "Проверяет запасы");
            test.Tick(3621800, "Заказ оплачен и доставлен");
            Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 &&
                test.roster.Ledger.Spent == 250 && Money.Charges == 2 && Money.Money == 94 &&
                boxes.Where(box => box.ProductID == 2).Sum(box => box.ProductCount) == 10);
        }
    }

    public static void EarlySupply()
    {
        foreach (string gate in new[] { "none", "pc", "budget" })
        foreach (bool earlyBox in new[] { false, true })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            var box = new BoxData(999, 1, 10);
            var boxes = InventoryManager.Instance.Boxes;
            Cart.m_computerRef.IsOccupied = gate == "pc";
            test.Checkout(1.5f, [box], () => { if (earlyBox) boxes.Add(box); });
            if (!earlyBox)
            {
                test.Tick(0, Waiting, gate == "budget" ? 0 : 1000);
                boxes.Add(box);
            }
            test.Tick(4000, gate switch
            {
                "pc" => "Ждёт свободный компьютер",
                "budget" => "Задайте дневной бюджет",
                _ => "Запаса достаточно"
            }, gate == "budget" ? 0 : 1000);
            Cart.m_computerRef.IsOccupied = false;
            Check(test.roster.SupplyReview == 0 && test.moves.Count == 0 && Orders.Count == 0 &&
                Money.Charges == 1 && Money.Money == 98.5f && boxes.Single().ProductCount == 10 &&
                test.roster.Ledger.Spent == 0);
            boxes.Single().ProductCount = 0;
            test.Tick(8000, "Проверяет запасы", budget: 150);
            test.Tick(8900, "Заказ оплачен и доставлен", budget: 150);
            Check(Orders.Count == 1 && Money.Charges == 2 && Money.Money == 97 && test.roster.Ledger.Spent == 150);
        }
    }

    public static void ExistingSupply()
    {
        foreach (string fault in new[] { "old", "view", "rack", "size", "opened", "pack", "mixed",
                     "missing spawn", "wrong uid", "duplicate", "failure", "spent", "request", "two payments",
                     "wrong balance", "unlinked", "stale", "request mismatch" })
        {
            using var test = new ControllerTests();
            var receipt = test.controller.Supply;
            var data = new BoxData(990, 1, 10);
            var boxes = InventoryManager.Instance.Boxes;
            if (fault == "old") StorageStreet.Instance.Street.Add(new(data));
            if (fault == "unlinked") Pay(1.5f);
            if (fault == "stale") test.roster.RequireSupplyReview();
            receipt.EnterPurchase();
            if (fault == "request") StaffFunds.Observe(-1.5f, false, true, request: true);
            else if (fault != "unlinked") Pay(1.5f);
            if (fault == "two payments") Pay(1.5f);
            if (fault == "wrong balance") Money.Money += .5f;
            if (fault == "request mismatch") StaffFunds.Observe(-2.5f, false, true, request: true);
            var cart = CartFor(1);
            if (fault == "mixed") cart.BucketsInCarts.Add(new(1, 1));
            Check(receipt.EnterDelivery(cart));
            if (fault == "size") data.Size++;
            if (fault == "opened") data.IsOpen = true;
            if (fault == "pack") data.ProductCount--;
            if (fault != "missing spawn") receipt.Spawned(data, fault == "view" ? 3 : -1, fault == "rack" ? 4 : -1);
            if (fault == "duplicate") receipt.Spawned(data, -1, -1);
            if (fault == "old") StorageStreet.Instance.Street.Clear();
            if (fault == "spent") data.ProductCount--;
            boxes.Add(fault == "wrong uid" ? new(991, 1, 10) : data);
            receipt.LeaveDelivery(fault == "failure");
            receipt.LeavePurchase(false);
            int charges = Money.Charges;
            foreach (int time in new[] { 0, 900, 3600000, 3612900 })
                test.Tick(time, fault == "wrong uid" ? Waiting : Review);
            Check(test.roster.SupplyReview > 0 && test.moves.Count == 0 && Orders.Count == 0 &&
                Money.Charges == charges && test.roster.Ledger.Spent == 0, fault);
        }
    }

    public static void PausedSupply()
    {
        using var test = new ControllerTests(() => InventoryManager.HasInstance = false);
        Slots.RemoveAt(1);
        try { test.Tick(0, "Задайте дневной бюджет", budget: 0); }
        finally { InventoryManager.HasInstance = true; }
        Check(test.roster.TryFire(EmployeeRole.Buyer, "fire"));
        Pay(1.5f);
        long token = test.roster.SupplyReview;
        Check(token > 0);
        var host = new SessionHost(test.roster, (_, _) => true);
        var checkpoint = new ShopState();
        host.Capture(checkpoint); // Before the next buyer Tick.
        var restored = SessionHost.Restore(checkpoint, (_, _) => true);
        Check(restored.Roster.SupplyReview == token && !restored.Roster.Ledger.Uncertain);
        var box = new BoxData(999, 1, 10);
        InventoryManager.Instance.Boxes.Add(box);
        test.Tick(4000, "", budget: 0);
        DayCycleManager.Instance.CurrentDay++;
        Check(test.roster.TryHire(EmployeeRole.Buyer, "rehire"));
        test.Tick(8000, Review, budget: 0);
        box.ProductCount = 0;
        InventoryManager.Instance.Boxes.Clear();
        test.Tick(12000, Review);
        Check(test.roster.SupplyReview == token && test.moves.Count == 0 && Money.Charges == 1 && Orders.Count == 0);
        Check(test.roster.TryCompleteSupply(token));
        test.Tick(16000, "Проверяет запасы", budget: 150);
        test.Tick(16900, "Заказ оплачен и доставлен", budget: 150);
        Check(Orders.Count == 1 && Money.Charges == 2 && Money.Money == 97 && test.roster.Ledger.Spent == 150);
    }

    public static void OccupiedSupply()
    {
        using var test = new ControllerTests();
        Cart.m_computerRef.IsOccupied = true;
        test.Tick(0, "Ждёт свободный компьютер");
        var box = new BoxData(998, 2, 10);
        test.Checkout(2.5f, [box], () => { });
        test.Tick(4000, Waiting);
        long token = test.roster.SupplyReview;
        Pay(1.5f);
        Cart.m_computerRef.IsOccupied = false;
        Check(test.roster.SupplyReview != token && !test.roster.TryCompleteSupply(token));
        InventoryManager.Instance.Boxes.Add(box);
        test.Tick(8000, Review);
        test.Tick(8900, Review);
        InventoryManager.Instance.Boxes.Add(new(999, 1, 10));
        test.Tick(12000, Review);
        test.Tick(20000, Review);
        Check(test.moves.Count == 0 && Orders.Count == 0 && Money.Charges == 2 &&
            Money.Money == 96 && test.roster.Ledger.Spent == 0);
    }

    public static void SamePrice()
    {
        using (var test = new ControllerTests())
        {
            Pay(3.5f);
            test.Tick(3600000, Review);
            InventoryManager.Instance.Boxes.Add(new(777, 99, 10));
            test.Tick(3604000, Review);
            test.Tick(3612900, Review);
            Check(Orders.Count == 0 && test.moves.Count == 0 && Money.Money == 96.5f && Money.Charges == 1);
        }
        using (var test = new ControllerTests())
        {
            var one = new BoxData(991, 1, 10);
            var two = new BoxData(992, 1, 10);
            var three = new BoxData(993, 1, 10);
            var boxes = InventoryManager.Instance.Boxes;
            test.Checkout(3.5f, [one, two, three], () => boxes.Add(one));
            test.Tick(0, Waiting);
            test.Tick(8900, Waiting);
            test.Tick(9800, Waiting);
            Check(Money.Charges == 1 && Money.Money == 96.5f && Orders.Count == 0);
            boxes.AddRange([two, three]);
            test.Tick(12900, "Проверяет запасы");
            test.Tick(13800, "Заказ оплачен и доставлен");
            Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 && Money.Money == 94 &&
                Money.Charges == 2 && test.roster.Ledger.Spent == 250 &&
                boxes.Where(box => box.ProductID == 1).Sum(box => box.ProductCount) == 30 &&
                boxes.Where(box => box.ProductID == 2).Sum(box => box.ProductCount) == 10);
        }
    }

    public static void CancelledCheckout()
    {
        using var test = new ControllerTests();
        var receipt = test.controller.Supply;
        receipt.EnterPurchase();
        receipt.LeavePurchase(false); // Native refusal before delivery or debit.
        Check(test.roster.SupplyReview == 0 && Money.Money == 100 && Money.Charges == 0);
        test.Tick(0, "Проверяет запасы");
        var box = new BoxData(991, 1, 10);
        test.Checkout(1.5f, [box], () => InventoryManager.Instance.Boxes.Add(box));
        Check(test.roster.SupplyReview == 0);
        test.Tick(900, "");
        Check(Orders.Count == 0 && test.stops == 1 && Money.Charges == 1);
        test.Tick(4900, "Проверяет запасы");
        test.Tick(5800, "Заказ оплачен и доставлен");
        Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 &&
            Money.Money == 96 && Money.Charges == 2 && test.roster.Ledger.Spent == 250);
    }

    public static void TwoReceipts()
    {
        foreach (bool reused in new[] { false, true })
        {
            using var test = new ControllerTests();
            var first = new BoxData(991, 1, 10);
            var second = new BoxData(reused ? 991 : 992, 2, 10);
            var boxes = InventoryManager.Instance.Boxes;
            test.Checkout(1.5f, [first], () => { });
            test.Tick(0, Waiting);
            long pending = test.roster.SupplyReview;
            test.Checkout(2.5f, [second], () => boxes.Add(second));
            Check(test.roster.SupplyReview > pending && !test.roster.TryCompleteSupply(pending));
            test.Tick(900, reused ? Review : Waiting);
            test.Tick(9800, reused ? Review : Waiting);
            if (!reused) boxes.Add(first);
            test.Tick(12900, reused ? Review : "Запаса достаточно");
            Check((test.roster.SupplyReview != 0) == reused && test.moves.Count == 0 && Money.Charges == 2 &&
                Money.Money == 96 && Orders.Count == 0 && test.roster.Ledger.Spent == 0);
        }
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
        test.Tick(12000, "Проверяет запасы");
        test.Tick(12900, "Заказ оплачен и доставлен");
        test.Tick(16900, "Запаса достаточно");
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
