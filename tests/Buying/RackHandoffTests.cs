extern alias unity;

using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Network;
using Photon.Pun;
using Native = unity::UnityEngine.Object;

internal sealed partial class ControllerTests
{
    private const string Transit = "Сверьте ящики в пути";
    private const string Transfer = "Ждёт передачи ящика";

    public static void RackHandoff()
    {
        foreach (string mode in new[] { "continuous", "loose", "gap", "partial", "overlap", "empty",
                     "during", "during-empty", "during-carrier", "before-debit" })
        {
            using var test = new ControllerTests();
            var rack = Slots[0].Data.RackedBoxDatas;
            var original = new BoxData(8, 1, 10);
            rack.Add(original);
            var carrier = new Clerk { CarryingBox = true, CurrentBox = new(original) };
            var carriers = EmployeeManager.Instance.m_ActiveRestockers;
            test.Tick(0, "Проверяет запасы");
            if (mode.StartsWith("during"))
            {
                DeliveryManager.Instance.DuringDelivery = () =>
                {
                    rack.Clear();
                    if (mode == "during-empty") original.ProductCount = 0;
                    if (mode == "during-carrier") carriers.Add(carrier);
                };
            }
            else
            {
                rack.Clear();
                if (mode == "empty") original.ProductCount = 0;
                if (mode == "continuous") carriers.Add(carrier);
                if (mode == "loose") InventoryManager.Instance.Boxes.Add(original);
                if (mode == "before-debit") DeliveryManager.Instance.DuringDelivery = () => carriers.Add(carrier);
            }
            bool uncertain = mode is "during" or "during-empty" or "before-debit";
            test.Tick(900, uncertain ? "Сверьте оплату и доставку" : "Заказ оплачен и доставлен");
            Check(test.roster.SupplyReview == 0);
            if (mode is "gap" or "during" or "partial" or "overlap")
            {
                if (mode == "partial") carrier.CurrentBox = new(new(8, 1, 3));
                carriers.Add(carrier);
                if (mode == "overlap")
                {
                    rack.Add(original);
                    InventoryManager.Instance.Boxes.Add(new(8, 1, 10));
                }
            }
            test.Tick(4900, uncertain ? "Сверьте оплату и доставку" : "Запаса достаточно");
            test.Tick(3600000, uncertain ? "Сверьте оплату и доставку" : "Запаса достаточно");
            var lines = Orders.Single().ProductInCarts;
            Check(lines.All(item => item.FirstItemCount == 1) &&
                lines.Select(item => item.FirstItemID).SequenceEqual(mode == "empty" ? new[] { 1, 2 } : new[] { 2 }), mode);
            Check(test.roster.Ledger.Uncertain == uncertain && Money.Charges == (uncertain ? 0 : 1) &&
                Money.Money == (uncertain ? 100 : mode == "empty" ? 96.5f : 97.5f), mode);
        }
    }

    public static void RackClones()
    {
        foreach (string mode in new[] { "rack clone", "physical", "idle hire", "carrier clone" })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            var stale = new BoxData(8, 1, 10);
            var current = new Box(new(8, 1, 10));
            Slots[0].Data.RackedBoxDatas.Add(stale);
            if (mode == "rack clone") Slots[0].Boxes.Add(current);
            if (mode == "idle hire") Check(test.roster.TryFire(EmployeeRole.Buyer, "fire"));
            test.Tick(0, mode == "idle hire" ? "" : "Запаса достаточно");
            Slots[0].Data.RackedBoxDatas.Clear();
            Slots[0].Boxes.Clear();
            if (mode == "idle hire") Check(test.roster.TryHire(EmployeeRole.Buyer, "rehire"));
            if (mode == "physical") Native.Scene = [Cart.m_computerRef, current];
            if (mode == "rack clone") current.Data.ProductCount = 0;
            test.Tick(4000, mode switch
            {
                "rack clone" => "Проверяет запасы",
                "physical" => "Запаса достаточно",
                _ => Transfer
            });
            Check(Money.Charges == 0 && test.roster.SupplyReview == 0);
            long order = 4900;
            if (mode != "rack clone")
            {
                if (mode is "idle hire" or "carrier clone")
                {
                    EmployeeManager.Instance.m_ActiveRestockers.Add(new() { CarryingBox = true, CurrentBox = current });
                    test.Tick(8000, "Запаса достаточно");
                    EmployeeManager.Instance.m_ActiveRestockers.Clear();
                }
                current.Data.ProductCount = 0;
                Native.Scene = [Cart.m_computerRef];
                test.Tick(12000, "Проверяет запасы");
                order = 12900;
            }
            test.Tick(order, "Заказ оплачен и доставлен");
            test.Tick(order + 4000, "Запаса достаточно");
            Check(stale.ProductCount == 10 && Orders.Count == 1 && Money.Charges == 1 && Money.Money == 98.5f);
        }
    }

    public static void RackEmptyReset()
    {
        foreach (string mode in new[] { "live data", "loose", "physical", "not empty", "unrelated" })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            var box = new BoxData(8, 1, 10);
            Slots[0].Data.RackedBoxDatas.Add(box);
            int lookups = Native.Finds;
            test.Tick(0, "Запаса достаточно");
            Check(Native.Finds == lookups);
            Slots[0].Data.RackedBoxDatas.Clear();
            if (mode is "live data" or "not empty")
            {
                box.ProductID = -1;
                if (mode == "live data") box.ProductCount = 0;
            }
            else if (mode == "loose") InventoryManager.Instance.Boxes.Add(new(8, -1, 0));
            else Native.Scene = [Cart.m_computerRef, new Box(new(mode == "physical" ? 8 : 9, -1, 0))];
            bool missing = mode is "not empty" or "unrelated";
            test.Tick(4000, missing ? Transfer : "Проверяет запасы");
            int searches = Native.Finds;
            Check(searches - lookups <= 1);
            for (int ms = 4001; ms < 4900; ++ms) test.Tick(ms, missing ? Transfer : "Проверяет запасы");
            Check(Native.Finds == searches);
            test.Tick(4900, missing ? Transfer : "Заказ оплачен и доставлен");
            Check(Money.Charges == (missing ? 0 : 1) && test.roster.SupplyReview == 0);
        }
    }

    public static void RackReview()
    {
        foreach (string mode in new[] { "resolved", "manual", "new shortage", "street", "new payment", "checkout" })
        {
            using var test = new ControllerTests();
            Slots.RemoveAt(1);
            var rack = Slots[0].Data.RackedBoxDatas;
            rack.Add(new(8, 1, 10));
            test.Tick(0, "Запаса достаточно");
            rack.Clear();
            test.Tick(4000, Transfer);
            Check(test.roster.SupplyReview == 0);
            test.Tick(8000, Transit);
            long token = test.roster.SupplyReview;
            Check(token > 0 && Orders.Count == 0);
            test.Tick(3600000, Transit);
            Check(token == test.roster.SupplyReview && Money.Charges == 0);
            if (mode == "checkout")
            {
                var another = new BoxData(777, 2, 10);
                test.Checkout(2.5f, [another], () => InventoryManager.Instance.Boxes.Add(another));
                Check(test.roster.SupplyReview == 0 && Money.Money == 97.5f);
                test.Tick(3604000, Transit);
                Check(test.roster.SupplyReview > token && Orders.Count == 0 && Money.Charges == 1);
                continue;
            }
            if (mode == "new payment")
            {
                Pay(1.5f);
                Check(!test.roster.TryCompleteSupply(token));
                test.Tick(3604000, Review);
                Check(test.roster.TryCompleteSupply(test.roster.SupplyReview));
                test.Tick(3608000, Transit);
                Check(Orders.Count == 0 && Money.Charges == 1);
                continue;
            }
            if (mode is "new shortage" or "street")
            {
                Slots.Add(new(2, 1));
                test.Tick(3604000, "Проверяет запасы");
                test.Tick(3604900, "Заказ оплачен и доставлен");
                Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 && Money.Money == 97.5f);
                test.Tick(3608900, Transit);
                Check(!test.roster.TryCompleteSupply(token));
                token = test.roster.SupplyReview;
                if (mode == "street")
                {
                    StorageStreet.Instance.Street.Clear();
                    InventoryManager.Instance.Boxes.Clear();
                }
            }
            if (mode == "resolved") InventoryManager.Instance.Boxes.Add(new(8, 1, 3));
            if (mode != "resolved") Check(test.roster.TryCompleteSupply(token));
            test.Tick(3613000, mode == "resolved" ? "Запаса достаточно" : "Проверяет запасы");
            if (mode == "resolved")
            {
                Check(test.roster.SupplyReview == 0 && Orders.Count == 0);
                continue;
            }
            test.Tick(3613900, "Заказ оплачен и доставлен");
            test.Tick(3617900, mode == "street" ? Transit : "Запаса достаточно");
            Check(Orders.Last().ProductInCarts.Single().FirstItemID == 1 &&
                Money.Charges == (mode == "manual" ? 1 : 2));
        }
    }

    public static void RackCheckpoint()
    {
        foreach (bool native in new[] { false, true })
        foreach (bool restore in new[] { false, true })
        {
            using var test = new ControllerTests(() =>
            {
                PhotonNetwork.InRoom = !native;
                PhotonAuthority.NativeGeneration = native ? () => 1 : null;
            });
            try
            {
                Slots.RemoveAt(1);
                var rack = Slots[0].Data.RackedBoxDatas;
                rack.Add(new(8, 1, 10));
                test.Tick(0, "Запаса достаточно");
                rack.Clear();
                test.controller.Supply.Flush(); // Auto-save between ticks.
                var saved = new ShopState();
                new SessionHost(test.roster, (_, _) => false).Capture(saved);
                Check(saved.SupplyPending && saved.SupplyRevision > 0 && !saved.Uncertain);
                if (!restore)
                {
                    rack.Add(new(8, 1, 4));
                    test.Tick(4000, "Запаса достаточно");
                    Check(test.roster.SupplyReview == 0 && Money.Charges == 0);
                    continue;
                }
                test.controller.Dispose();
                if (native) PhotonAuthority.NativeGeneration = () => 2;
                else PhotonNetwork.CurrentRoom = new(2);
                saved.DailyBudget = 1000;
                var host = SessionHost.Restore(saved, (_, _) => false);
                string status = "";
                using var buyer = new BuyingController(host.Roster, (_, _) => true, (_, _) => { },
                    _ => { }, _ => { }, activity: value => status = value);
                buyer.Tick(host.Snapshot(), 4000);
                buyer.Tick(host.Snapshot(), 3600000);
                Check(status == Review && Orders.Count == 0);
                rack.Add(new(8, 1, 4));
                var state = host.Snapshot();
                Check(host.Apply(1, new(state.SessionId, state.Version, Guid.NewGuid(),
                    SessionAction.ConfirmSupply, state.SupplyReview)) == CommandResult.Applied);
                buyer.Tick(host.Snapshot(), 3604000);
                Check(status == "Запаса достаточно" && Orders.Count == 0 && Money.Charges == 0);
            }
            finally
            {
                PhotonNetwork.InRoom = true;
                PhotonAuthority.NativeGeneration = null;
            }
        }
    }

    public static void RackLimits()
    {
        foreach (string mode in new[] { "order", "zone", "late zone", "return" })
        {
            using var test = new ControllerTests();
            var rack = Slots[0].Data.RackedBoxDatas;
            rack.Add(new(8, 1, 10));
            test.Tick(0, "Проверяет запасы", limit: 1, zone: 1);
            rack.Clear();
            void FillZone() => StorageStreet.Instance.Street.Add(new(new(11, 3, 10)));
            if (mode == "zone") FillZone();
            if (mode == "late zone") NetworkLimiter.Instance.DuringCheck = FillZone;
            if (mode == "return") NetworkLimiter.Instance.DuringCheck = () => Slots[1].Data.RackedBoxDatas.Add(new(9, 2, 10));
            test.Tick(900, mode switch
            {
                "order" => "Заказ оплачен и доставлен",
                "return" => "Запасы изменились",
                _ => "Освободите зону выгрузки"
            }, limit: 1, zone: 1);
            if (mode == "order")
                Check(Orders.Single().ProductInCarts.Single().FirstItemID == 2 && Money.Money == 97.5f);
            else Check(Orders.Count == 0 && Money.Charges == 0 && !test.roster.Ledger.Uncertain);
        }
    }
}
