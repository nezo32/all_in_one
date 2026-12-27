extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using Photon.Pun;
using unity::UnityEngine;
using Items = Il2CppSystem.Collections.Generic.List<ItemQuantity>;

namespace AllInOne.Mod.Buying;

internal sealed class BuyingController : IDisposable
{
    private const EmployeeRole Role = EmployeeRole.Buyer;
    private readonly Procurement purchases;
    private readonly Func<EmployeeRole, Vector3, bool> moveTo;
    private readonly Action<EmployeeRole, bool> work;
    private readonly Action<EmployeeRole> stop;
    private readonly Action<string> log;
    private readonly Func<bool>? canAct;
    private readonly IntPtr? room = PhotonNetwork.CurrentRoom?.Pointer;
    private enum Stage { Idle, Inspect, Order }
    private Stage stage;
    private Vector3 rack;
    private long nextAction, timeout;
    private bool disposed, reported;

    public BuyingController(EmployeeRoster roster, Func<EmployeeRole, Vector3, bool> moveTo,
        Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log, Func<bool>? canAct = null)
    {
        purchases = new Procurement(roster);
        this.moveTo = moveTo;
        this.work = work;
        this.stop = stop;
        this.log = log;
        this.canAct = canAct;
    }

    private bool Host => (canAct?.Invoke() ?? true) && PhotonAuthority.IsLocalMaster &&
        room == PhotonNetwork.CurrentRoom?.Pointer;

    public void Update(SessionSnapshot snapshot)
    {
        if (disposed) return;
        long now = Environment.TickCount64;
        if (!snapshot.Roster.BuyerHired || snapshot.DailyBudget == 0 || purchases.Uncertain || !Host)
        {
            Finish(now);
            return;
        }
        if (now < nextAction || Time.timeScale <= 0) return;
        try
        {
            if (!MarketOpen(out var cart) || (stage != Stage.Idle && now >= timeout))
            {
                Finish(now);
                return;
            }

            if (stage == Stage.Idle)
            {
                nextAction = now + 4000;
                Scan(snapshot, cart, preview: true);
                if (stage == Stage.Inspect)
                {
                    nextAction = now;
                    timeout = now + 60000;
                }
            }
            else if (stage == Stage.Inspect)
            {
                if (!moveTo(Role, rack)) return;
                work(Role, false);
                stage = Stage.Order;
                nextAction = now + 900;
            }
            else if (moveTo(Role, cart.m_computerRef.m_PlayerPosition.position))
            {
                work(Role, false);
                // Do not spend a stale quote after walking through the shop.
                Scan(snapshot, cart, preview: false);
                Finish(now);
            }
            reported = false;
        }
        catch (Exception error)
        {
            Finish(now);
            if (!reported) log($"Buyer scan interrupted ({error.GetType().Name}).");
            reported = true;
        }
        finally
        {
            if (purchases.Uncertain)
                log("Buyer stopped. Check the delivery and shop balance before restarting.");
        }
    }

    private static bool MarketOpen(out MarketShoppingCart cart)
    {
        cart = null!;
        // During load the managers can precede the local player and the restored inventory.
        if (!PlayerManager.HasInstance || !PlayerManager.Instance.LocalPlayer ||
            !CartManager.HasInstance || !DayCycleManager.HasInstance || DayCycleManager.Instance.EndOfDay)
            return false;
        cart = CartManager.Instance.MarketShoppingCart;
        if (!cart || cart.TooLateToOrderGoods || cart.CloseMarket || !cart.m_canPurchase) return false;
        var pc = cart.m_computerRef;
        return pc && pc.m_PlayerPosition && !pc.IsOccupied && !pc.NeedRepair && !pc.IsInPlacingMode;
    }

    private void Scan(SessionSnapshot state, MarketShoppingCart cart, bool preview)
    {
        if (!InventoryManager.HasInstance || !StorageStreet.HasInstance || !RackManager.HasInstance ||
            !DisplayManager.HasInstance || !PriceManager.HasInstance || !IDManager.HasInstance ||
            !ProductLicenseManager.HasInstance || !MoneyManager.HasInstance || !NetworkLimiter.HasInstance ||
            !DeliveryManager.HasInstance || !NetworkObjectGenerator.HasInstance) return;
        var money = MoneyManager.Instance;
        if (!PhotonAuthority.IsOfflineRoom && !money.NetworkMoneyManager) return;
        int day = DayCycleManager.Instance.CurrentDay;
        bool SameShop() => !disposed && Host && DayCycleManager.HasInstance && DayCycleManager.Instance.CurrentDay == day &&
            MoneyManager.HasInstance && money == MoneyManager.Instance;
        float balance = money.Money;
        if (Procurement.Cents(balance) <= state.MinimumBalance) return;
        var fees = new List<ShippingRate>();
        var rates = cart.m_ShippingCosts;
        for (int i = 0; i < rates.Count; ++i)
        {
            var rate = rates[i];
            var range = rate.ItemCount;
            if (range.x < 0 || range.y < range.x || rate.ShippingPrice < 0) return;
            fees.Add(new ShippingRate(range.x, range.y, Procurement.Cents(rate.ShippingPrice)));
        }

        var slots = new Dictionary<int, (int Count, Vector3 Position)>();
        var boxes = ReadBoxes(slots, out int street);
        var products = new List<ProductStock>();
        var licenses = ProductLicenseManager.Instance;
        foreach (var entry in slots)
        {
            int id = entry.Key;
            var product = IDManager.Instance.ProductSO(id);
            if (!product || product.IsHiddenInMarketApp || !licenses.IsProductLicenseUnlocked(id) ||
                !licenses.IsProductLicenseActive(id) || !licenses.ActiveProducts.Contains(id)) continue;
            int pack = product.ProductAmountOnPurchase;
            long price = Procurement.Cents(PriceManager.Instance.TotalBoxPrice(id));
            if (pack <= 0 || price <= 0) continue;
            products.Add(boxes.Product(id, entry.Value.Count, pack, price,
                DisplayManager.Instance.GetDisplayedProductCount(id)));
        }

        bool Submit(PurchaseOrder order)
        {
            if (preview)
            {
                rack = slots[order.Lines[0].ProductId].Position;
                stage = Stage.Inspect;
                return false;
            }
            if (!SameShop() || !money.HasMoney((float)(order.Cost / 100d)) ||
                !NetworkLimiter.Instance.IsEnoughSpaceToAddBox_ProductBoxBox(order.Boxes)) return false;

            // Purchase/Request/Broadcast operate on the player's shared cart.
            // Supply the delivery manager with a separate, product-only order.
            var data = new CartData
            {
                ProductInCarts = new Items(), FurnituresInCarts = new Items(),
                BucketsInCarts = new Items(), FloorBoxesInCarts = new Items()
            };
            foreach (var line in order.Lines)
            {
                var item = new ItemQuantity(line.ProductId, (float)(line.Cost / line.Boxes / 100d))
                    { FirstItemCount = line.Boxes };
                if (item.FirstItemID != line.ProductId || item.FirstItemCount != line.Boxes) return false;
                data.ProductInCarts.Add(item);
            }
            return purchases.Settle(order, state.MinimumBalance, balance, () => SameShop() ? money.Money : float.NaN,
                () =>
                {
                    DeliveryManager.Instance.Delivery(data);
                    return SameShop() && ReadBoxes(null, out _).Received(boxes, order);
                },
                amount => money.MoneyTransition(-amount, MoneyManager.TransitionType.SUPPLY_COSTS, true));
        }

        if (purchases.TryOrder(state, day, Procurement.Cents(balance),
                street, products, fees, Submit))
            log("Buyer confirmed delivery and payment.");
    }

    private static BoxInventory ReadBoxes(Dictionary<int, (int Count, Vector3 Position)>? capacities,
        out int street)
    {
        var result = new BoxInventory();
        void Observe(BoxData box, StockArea area) =>
            result.Observe(box.UID, box.ProductID, box.ProductCount, area);

        var inventory = InventoryManager.Instance;
        var racks = RackManager.Instance.m_Racks;
        for (int r = 0; r < racks.Count; ++r)
        {
            var slots = racks[r].RackSlots;
            for (int s = 0; s < slots.Count; ++s)
            {
                var slot = slots[s];
                var data = slot.Data;
                var stored = data.RackedBoxDatas;
                for (int b = 0; b < stored.Count; ++b) Observe(stored[b], StockArea.Warehouse);
                if (capacities == null || !slot.HasLabel || data.ProductID < 0) continue;
                int id = data.ProductID;
                int capacity = inventory.GetSlotBoxCapacity(slot, id);
                if (capacity <= 0) continue;
                capacities.TryGetValue(id, out var prior);
                capacities[id] = (checked(prior.Count + capacity), slot.InteractionPosition);
            }
        }
        var unloading = StorageStreet.Instance.GetAllBoxesFromStreet();
        street = unloading.Count;
        for (int i = 0; i < street; ++i) Observe(unloading[i].Data, StockArea.Unloading);
        // Loose boxes, including those being carried away by staff, still
        // belong to the store even after leaving the unloading zone.
        var loose = inventory.Boxes;
        for (int i = 0; i < loose.Count; ++i) Observe(loose[i], StockArea.Transit);
        return result;
    }

    private void Finish(long now)
    {
        if (stage != Stage.Idle) stop(Role);
        stage = Stage.Idle;
        nextAction = now + 4000;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Finish(0);
    }
}
