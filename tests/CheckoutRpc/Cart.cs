using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Photon.Pun;

// Match LimitBindings' contract so the test uses both real sets of Harmony
// patches, including the native Response -> Purchase -> CleanCart boundary.
sealed class NetworkMarketShoppingCart
{
    public PhotonView PhotonView { get; } = new();
    public MarketShoppingCart MarketShoppingCart { get; set; } = new();
    public int Responses;
    public System.Action<bool>? Send;
    public System.Action? CheckFunds;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase_Request(bool tablet) => Send?.Invoke(tablet);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase_Response(bool tablet)
    {
        Responses++;
        CheckFunds?.Invoke();
        if (MarketShoppingCart.HasMoney) MarketShoppingCart.Purchase(tablet);
    }
}

sealed class MarketShoppingCart
{
    private int m_MaxItemCount { get; set; } = 50;
    public int GetInstanceID() => GetHashCode();
    private CartData data = new(1);
    public bool FailRead;
    public CartData CartData
    {
        get => FailRead ? throw new System.InvalidOperationException() : data;
        set => data = value;
    }
    public int ItemCountInCart { get => data.Count; set => data = new(value); }
    public int GetAllProductBoxCountInCart() => data.Boxes;
    public bool HasMoney = true;
    public readonly MoneyManager Money = new();
    public readonly DeliveryManager Deliveries = new();
    public int ExcessItemsCount { [MethodImpl(MethodImplOptions.NoInlining)] get => 0; }
    [MethodImpl(MethodImplOptions.NoInlining)] public bool CartMaxed(bool adding) => false;
    [MethodImpl(MethodImplOptions.NoInlining)] public bool CartMaxedPassive(bool adding) => false;
    [MethodImpl(MethodImplOptions.NoInlining)] public bool TryAddProduct(ItemQuantity item, SalesType sale) => true;
    [MethodImpl(MethodImplOptions.NoInlining)] public void PurchaseNetwork(bool tablet) { }
    [MethodImpl(MethodImplOptions.NoInlining)] public void CleanCart() => ItemCountInCart = 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase(bool tablet)
    {
        Money.MoneyTransition(-ItemCountInCart, MoneyManager.TransitionType.Supply, true);
        Deliveries.Delivery(CartData);
        CleanCart();
    }
}

sealed class MoneyManager
{
    public enum TransitionType { Supply }
    public int Calls;
    public float Balance = 100;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void MoneyTransition(float delta, TransitionType kind, bool show) { Calls++; Balance += delta; }
}

namespace __Project__.Scripts.Multiplayer
{
    sealed class NetworkMoneyManager
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void OnMoneyTransition_MasterRequest(float amount, MoneyManager.TransitionType kind, bool show) { }
    }
}

sealed class CartData
{
    public List<ItemQuantity> ProductInCarts = new(), FurnituresInCarts = new(), BucketsInCarts = new();
    public List<ItemQuantity>? FloorBoxesInCarts = new();
    public int Boxes => ProductInCarts.Sum(row => row.FirstItemCount);
    public int Count => Boxes + FurnituresInCarts.Sum(row => row.FirstItemCount) +
        BucketsInCarts.Sum(row => row.FirstItemCount) + (FloorBoxesInCarts?.Sum(row => row.FirstItemCount) ?? 0);
    public CartData(int boxes = 0, int id = 10)
    {
        if (boxes > 0) ProductInCarts.Add(new ItemQuantity(boxes, id));
    }
}
sealed class DeliveryManager
{
    public int Boxes;
    [MethodImpl(MethodImplOptions.NoInlining)] public void Delivery(CartData data) => Boxes += data.Count;
}

sealed class StorageStreet
{
    public static StorageStreet Instance { get; } = new();
    public static bool HasInstance => true;
    public List<Box> GetAllBoxesFromStreet() => new();
}

sealed class Box { }
sealed record ItemQuantity(int FirstItemCount, int FirstItemID)
{
    public Dictionary<int, int> Products { get; } = new() { [FirstItemID] = FirstItemCount };
    public Dictionary<int, float> ProductPrice { get; } = new();
}
enum SalesType { PRODUCT }
sealed class NetworkLimiter
{
    private int m_MaxProductBoxCount { get; set; } = 50;
    [MethodImpl(MethodImplOptions.NoInlining)] public bool IsEnoughSpaceToAddBox_ProductBoxBox(int incoming) => true;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsEnoughSpaceToAddBox_ProductBoxBox(out int limit) { limit = 50; return true; }
}
