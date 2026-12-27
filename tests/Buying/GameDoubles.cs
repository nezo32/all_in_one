extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Mod.Staff;
using unity::UnityEngine;
using Computer = __Project__.Scripts.Computer.Computer;
using Native = unity::UnityEngine.Object;
using Items = Il2CppSystem.Collections.Generic.List<ItemQuantity>;

namespace Photon.Pun
{
    internal record Room(IntPtr Pointer);
    internal record Player(int ActorNumber);
    internal static class PhotonNetwork
    {
        public static Room? CurrentRoom = new(1);
        public static Player? LocalPlayer = new(1), MasterClient = new(1);
        public static bool InRoom = true, IsMasterClient = true, OfflineMode = false;
    }
}

namespace Il2CppSystem.Collections.Generic
{
    internal class List<T> : System.Collections.Generic.List<T> { }
}

namespace AllInOne.Mod.Staff
{
    internal static class StaffController
    {
        public static bool Blocked { get; set; }
        public static bool IsBlocked(AllInOne.Core.Employees.EmployeeRole role) => Blocked;
    }
}

namespace __Project__.Scripts.Computer
{
    internal sealed class Computer : Native
    {
        public MarketShoppingCart MarketShoppingCart { get; set; } = null!;
        public Transform m_PlayerPosition { get; } = new(new Vector3(50));
        public bool IsOccupied { get; set; }
        public bool NeedRepair { get; set; }
        public bool IsInPlacingMode { get; set; }
    }
}

internal class Singleton<T> where T : new()
{
    public static T Instance { get; set; } = new();
    public static bool HasInstance { get; set; } = true;
}

internal sealed class PlayerManager : Singleton<PlayerManager> { public bool LocalPlayer => true; }
internal sealed class NetworkObjectGenerator : Singleton<NetworkObjectGenerator> { }
internal sealed class DayCycleManager : Singleton<DayCycleManager>
{
    public int CurrentDay { get; set; } = 1;
    public bool EndOfDay { get; set; }
}

internal sealed class CartManager : Singleton<CartManager>
{
    public MarketShoppingCart MarketShoppingCart { get; } = new();
    public CartData CartData { get; } = new();
}

internal record ShippingCost((int x, int y) ItemCount, float ShippingPrice);
internal sealed class MarketShoppingCart : Native
{
    public List<ShippingCost> m_ShippingCosts { get; } = [new((1, 50), 0.5f)];
    public Computer m_computerRef { get; set; } = new();
    public bool TooLateToOrderGoods { get; set; }
    public bool CloseMarket { get; set; }
    public bool m_canPurchase => false;
}

internal sealed class MoneyManager : Singleton<MoneyManager>
{
    public enum TransitionType { SUPPLY_COSTS }
    public bool NetworkMoneyManager { get; set; } = true;
    public float Money { get; set; } = 100;
    public bool HasMoney(float amount) => Money >= amount;
    public int Charges { get; private set; }
    public void MoneyTransition(float amount, TransitionType type, bool animate)
    {
        Charges++;
        StaffFunds.Observe(amount, false, type == TransitionType.SUPPLY_COSTS);
        Money += amount;
    }
}

internal sealed class NetworkLimiter : Singleton<NetworkLimiter>
{
    public bool Allow { get; set; } = true;
    public Action? DuringCheck { get; set; }
    public bool IsEnoughSpaceToAddBox_ProductBoxBox(int incoming)
    {
        DuringCheck?.Invoke();
        return incoming > 0 && Allow;
    }
}

internal sealed class ProductLicenseManager : Singleton<ProductLicenseManager>
{
    public List<int> ActiveProducts { get; } = [1, 2];
    public bool IsProductLicenseUnlocked(int id) => true;
    public bool IsProductLicenseActive(int id) => true;
}

internal sealed class ProductSO : Native
{
    public sealed class Grid { public int boxSize => 1; }
    public Grid GridLayoutInBox { get; } = new();
    public bool IsHiddenInMarketApp => false;
    public int ProductAmountOnPurchase => 10;
}
internal sealed class IDManager : Singleton<IDManager> { public ProductSO ProductSO(int id) => new(); }
internal sealed class PriceManager : Singleton<PriceManager> { public float TotalBoxPrice(int id) => id; }
internal sealed class BoxData(int uid, int product, int count)
{
    public int Size { get; set; } = 1;
    public bool IsOpen { get; set; }
    public int UID => uid;
    public int ProductID { get; set; } = product;
    public int ProductCount { get; set; } = count;
}
internal sealed class Box(BoxData data) : Native
{
    public BoxData Data => data;
    public int ProductCount => Data.ProductCount;
}
internal sealed class Clerk : Native
{
    public bool CarryingBox { get; set; }
    public Box CurrentBox { get; set; } = null!;
}
internal sealed class EmployeeManager : Singleton<EmployeeManager>
{
    public List<Clerk> m_ActiveRestockers { get; } = new();
}
internal sealed class RackSlotData(int id)
{
    public int ProductID => id;
    public List<BoxData> RackedBoxDatas { get; } = new();
}
internal sealed class RackSlot(int id, int capacity, int? point = null) : Native
{
    public RackSlotData Data { get; } = new(id);
    public List<Box> Boxes { get; } = new();
    public bool HasLabel { get; set; } = true;
    public int Capacity => capacity;
    public bool UnreadableAnchor { get; set; }
    public Transform? Anchor { get; set; } = new(new Vector3(point ?? id));
    public Transform m_InteractionPosition => UnreadableAnchor
        ? throw new InvalidOperationException("Rack anchor unavailable") : Anchor!;
    public Vector3 InteractionPosition => throw new InvalidOperationException("Use the fixed rack anchor");
}
internal sealed class Rack { public List<RackSlot> RackSlots { get; } = [new(1, 1), new(2, 1)]; }
internal sealed class RackManager : Singleton<RackManager> { public List<Rack> m_Racks { get; } = [new()]; }
internal sealed class StorageStreet : Singleton<StorageStreet>
{
    public List<Box> Street { get; } = new();
    public int Reads { get; private set; }
    public bool Unreadable { get; set; }
    public List<Box> GetAllBoxesFromStreet()
    {
        ++Reads;
        return Unreadable ? throw new InvalidOperationException("Street unavailable") : Street;
    }
}
internal sealed class InventoryManager : Singleton<InventoryManager>
{
    public List<BoxData> Boxes { get; } = new();
    public int GetSlotBoxCapacity(RackSlot slot, int id) => slot.Capacity;
}
internal sealed class ItemQuantity(int id, float price)
{
    public Dictionary<int, int> Products => new() { [FirstItemID] = FirstItemCount };
    public int FirstItemID => id;
    public float Price => price;
    public int FirstItemCount { get; set; } = 1;
}
internal sealed class CartData
{
    private static int next;
    public IntPtr Pointer { get; } = new(++next);
    public Items ProductInCarts = new(), FurnituresInCarts = new(), BucketsInCarts = new(), FloorBoxesInCarts = new();
}
internal sealed class DeliveryManager : Singleton<DeliveryManager>
{
    public AllInOne.Mod.Delivery.ISupplyObserver? Observer { get; set; }
    public List<CartData> Deliveries { get; } = new();
    public Action? DuringDelivery { get; set; }
    public bool Partial { get; set; }
    private int uid = 100;

    public void Delivery(CartData cart)
    {
        if (Observer?.EnterDelivery(cart) == true)
            throw new InvalidOperationException("Buyer's own delivery classified as manual");
        Deliveries.Add(cart);
        DuringDelivery?.Invoke();
        foreach (var item in cart.ProductInCarts)
            for (int i = 0; i < item.FirstItemCount; ++i)
            {
                var data = new BoxData(uid++, item.FirstItemID, 10);
                StorageStreet.Instance.Street.Add(new(data));
                InventoryManager.Instance.Boxes.Add(data);
                if (Partial) return;
            }
    }
}
