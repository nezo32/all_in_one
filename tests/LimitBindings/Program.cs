using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using AllInOne.Mod;
using BepInEx;
using BepInEx.Logging;

Paths.SetExecutablePath(Environment.ProcessPath!, AppContext.BaseDirectory);
Logger.Listeners.Add(new Listener());
var plugin = new Plugin();
plugin.Config.SaveOnConfigSet = false;
bool incompatible = false;
plugin.Log.LogEvent += (_, args) =>
{
    Console.WriteLine(args.Data);
    if (args.Data.ToString()?.StartsWith("Product box limits unavailable.") == true)
        incompatible = true;
};
var cart = new MarketShoppingCart();
var network = new NetworkMarketShoppingCart(cart);
var space = new NetworkLimiter();
var boxes = StorageStreet.Instance.Boxes;

void Check(bool valid, string message)
{
    if (!valid) throw new Exception(message);
    if (cart.StockLimit != 50 || !space.StockLimits) throw new Exception($"Leaked limit after {message}");
}

plugin.Load();
if (typeof(Box).Assembly.GetName().Name != "Assembly-CSharp")
{
    Check(incompatible && !plugin.ApplySynchronizedLimits(0, 0), "missing game diagnostics");
    Check(!cart.TryAddProduct(new(51), SalesType.PRODUCT) && plugin.Unload(), "missing game fallback");
    Console.WriteLine("PASS. No game assembly, hooks inactive.");
    return;
}
Check(cart.TryAddProduct(new(51), SalesType.PRODUCT), "default order");
// Exercise the internal hook contract without loading the Unity runtime.
var adapter = typeof(Plugin).GetField("limits", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;
var guard = adapter.GetType().GetMethod("SetPurchaseGuard")!;
bool confirmed = false;
void SetGuard(Func<bool>? predicate) => guard.Invoke(adapter, new object?[] { predicate });
SetGuard(() => confirmed);
var guarded = new MarketShoppingCart { Products = 1 };
var remote = new NetworkMarketShoppingCart(guarded);
void Blocked(string scope)
{
    int calls = guarded.NetworkCalls, requests = remote.Requests, responses = remote.Responses, debits = guarded.Money.Debits;
    guarded.Completed = false;
    guarded.Purchase(false);
    guarded.PurchaseNetwork(true);
    remote.Purchase_Request(false);
    remote.Purchase_Response(true);
    Check(!guarded.Completed && guarded.NetworkCalls == calls && remote.Requests == requests &&
        remote.Responses == responses && guarded.Products == 1 && guarded.Money.Debits == debits, scope);
}
Blocked("early purchase waits for confirmed shop");
confirmed = true;
remote.Purchase_Request(false);
Check(remote.Requests == 1, "confirmed shop can send");
confirmed = false;
plugin.RestoreLocalLimits();
Blocked("delayed checkout after authority loss despite unlimited defaults");
SetGuard(() => throw new InvalidOperationException());
Blocked("failed room probe cannot debit");
SetGuard(() => confirmed);
guarded.Products = 0;
guarded.Other = 1;
guarded.Purchase(false);
Check(guarded.Completed, "F1 guard excludes furniture-only checkout");
guarded.CleanCart();
guarded.Products = 1;
guarded.Completed = false;
confirmed = true;
guarded.Purchase(false);
Check(guarded.Completed, "new confirmed shop can pay");
SetGuard(null);
Console.WriteLine("PASS unconfirmed shop blocks local and network product purchases, recovery and furniture");
ResponseTests.Run(plugin, SetGuard, Check);
var occupancy = typeof(Plugin).Assembly.GetType("AllInOne.Mod.Logistics.StreetOccupancy")!
    .GetProperty("Adjust", BindingFlags.NonPublic | BindingFlags.Static)!;
Check(occupancy.GetValue(null) == null, "managed host without Unity has no live street observer");
void Adjust(Func<int, int?>? correction) => occupancy.SetValue(null, correction);
Check(plugin.ApplySynchronizedLimits(0, 50), "pending street threshold");
boxes.AddRange(new Box[49]);
int pending = 0;
Adjust(registered => registered + pending);
var late = new MarketShoppingCart { Products = 1 };
var delayed = new NetworkMarketShoppingCart(late);
delayed.Purchase_Request(false);
pending = 2;
delayed.Purchase_Response(false);
late.Purchase(false);
Check(delayed.Requests == 1 && delayed.Responses == 0 && late.Money.Debits == 0 &&
    !space.IsEnoughSpaceToAddBox_ProductBoxBox(1) && !space.IsEnoughSpaceToAddBox_ProductBoxBox(out int physicalLimit) &&
    physicalLimit == 50, "49 registered plus 2 physical boxes block delayed and direct checkout");
Adjust(_ => null);
delayed.Purchase_Response(false);
Check(delayed.Responses == 0 && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "unknown physical count fails closed");
Check(plugin.ApplySynchronizedLimits(0, 0) && space.IsEnoughSpaceToAddBox_ProductBoxBox(51),
    "unknown pending count cannot enable a disabled limit");
Check(plugin.ApplySynchronizedLimits(0, 50), "restore threshold");
Adjust(registered => registered - 1);
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "correction cannot undercount registered boxes");
Adjust(null);
delayed.Purchase_Response(false);
Check(late.Money.Debits == 1 && late.Delivery.Boxes == 1, "cleared pending boxes allow retry");
boxes.Clear();
plugin.RestoreLocalLimits();
Console.WriteLine("PASS physical occupancy corrects local and delayed checkout, limiter and out query");

var rejection = adapter.GetType().GetEvent("AdditionRejected", BindingFlags.Static | BindingFlags.NonPublic)!;
var failures = new List<(object Cart, int Products, int Limit)>();
Action<object, int, int> capture = (target, products, limit) => failures.Add((target, products, limit));
rejection.GetAddMethod(true)!.Invoke(null, new object[] { capture });
var adding = new MarketShoppingCart { Other = 1 };
Check(plugin.ApplySynchronizedLimits(50, 0), "exact cap");
Check(!adding.TryAddProduct(new(51), SalesType.PRODUCT) && adding.Products == 0, "empty cart refusal");
Check(adding.TryAddProduct(new(49), SalesType.PRODUCT) && !adding.TryAddProduct(new(2), SalesType.PRODUCT)
    && adding.Products == 49, "refused batch preserves count");
Check(adding.TryAddProduct(new(1), SalesType.PRODUCT) && !adding.TryAddProduct(new(1), SalesType.PRODUCT)
    && adding.Products == 50, "full cart refusal");
adding.TryAddProduct(new(1), SalesType.SHELF);
Check(failures.Count == 3 && failures[0] == (adding, 0, 50) && failures[1] == (adding, 49, 50) &&
    failures[2] == (adding, 50, 50) && adding.NetworkCalls == 0, "only rejected product additions signal the affected cart");
rejection.GetRemoveMethod(true)!.Invoke(null, new object[] { capture });
adding.Purchase(false);
Check(adding.Completed, "rejected addition leaves exact-cap checkout available");
plugin.RestoreLocalLimits();
Console.WriteLine("PASS cart signals at 0+51, 49+2 and 50+1, mixed-cart checkout at 50");
var orderSetting = plugin.Config.Bind("Logistics", "OrderLimit", 0);
var zoneSetting = plugin.Config.Bind("Logistics", "UnloadingLimit", 0);
Check(orderSetting.Value == 0 && zoneSetting.Value == 0, "both disabled by default");
orderSetting.Value = 40;
zoneSetting.Value = 1;
boxes.Add(new());
Check(cart.CartMaxed(false) && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "live local settings");
Check(plugin.ApplySynchronizedLimits(0, 0), "settings entry point");
Check(orderSetting.Value == 40 && zoneSetting.Value == 1, "session does not overwrite local settings");
Check(!cart.CartMaxed(false) && space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "session overrides local");
plugin.RestoreLocalLimits();
Check(cart.CartMaxed(false) && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "local settings restored");
orderSetting.Value = zoneSetting.Value = 0;
boxes.Clear();
foreach (var amount in new[] { 49, 50, 51 })
{
    cart.Products = 0;
    Check(cart.TryAddProduct(new(amount), SalesType.PRODUCT), $"order {amount}");
    Check(cart.ExcessItemsCount == 0 && !cart.CartMaxedPassive(false), "UI checks");
    cart.Completed = false;
    cart.Purchase(false);
    Check(cart.Completed, "checkout");
}

foreach (int order in new[] { 0, 50 })
foreach (int zone in new[] { 0, 50 })
{
    Check(plugin.ApplySynchronizedLimits(order, zone), "sync");
    boxes.Clear();
    cart.Products = 0;
    Check(cart.TryAddProduct(new(51), SalesType.PRODUCT) == (order == 0), "order independence");
    boxes.AddRange(new Box[49]);
    Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(2), "49 + 2 allowed");
    boxes.Add(new());
    Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1) == (zone == 0), "50 + 1");
    Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(out int threshold) == (zone == 0), "out int");
    if (zone != 0) Check(threshold == zone, "out threshold on refusal");
    boxes.Add(new());
    Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1) == (zone == 0), "51 + 1");
}
Check(plugin.ApplySynchronizedLimits(60, 80), "distinct limits");
cart.Products = 0;
Check(cart.TryAddProduct(new(60), SalesType.PRODUCT) && !cart.TryAddProduct(new(1), SalesType.PRODUCT), "60/61");
boxes.AddRange(new Box[28]);
Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "79 allowed");
boxes.Add(new());
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "80 blocked");
Check(plugin.ApplySynchronizedLimits(65, 80) && cart.TryAddProduct(new(1), SalesType.PRODUCT), "65/80");
Check(!plugin.ApplySynchronizedLimits(10, -1) && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "atomic invalid config");
int beforeRefusal = cart.NetworkCalls;
int beforeDebits = cart.Money.Debits;
cart.Completed = false;
cart.Purchase(false);
Check(!cart.Completed, "before debit");
cart.PurchaseNetwork(true);
Check(!cart.Completed && cart.NetworkCalls == beforeRefusal, "direct network checkout refused before debit");
network.Purchase_Request(true);
network.Purchase_Response(false);
Check(network.Requests == 0 && network.Responses == 0, "zone blocks network request and response");
boxes.Clear();
network.Purchase_Request(false);
Check(network.Requests == 1, "permitted network request");
Check(plugin.ApplySynchronizedLimits(60, 0), "reduced limit");
network.Purchase_Response(true);
cart.PurchaseNetwork(false);
Check(network.Responses == 0 && cart.NetworkCalls == beforeRefusal && cart.Money.Debits == beforeDebits,
    "recheck delayed checkout after limit change");
cart.Purchase(false);
Check(!cart.Completed && cart.ExcessItemsCount == 1, "pre-existing oversized cart");
cart.Products = 59;
cart.Other = 20;
Check(cart.TryAddProduct(new(1), SalesType.PRODUCT), "mixed cart product count");
Check(!cart.TryAddProduct(new(1), SalesType.SHELF) && !cart.TryAddProduct(new(1), SalesType.FLOORBOX) &&
    !cart.TryAddProduct(new(1), SalesType.BUCKET), "other sales stay vanilla");
network.Purchase_Response(false);
Check(network.Responses == 1 && cart.Completed && cart.Money.Debits == beforeDebits + 1 &&
    cart.NetworkCalls == beforeRefusal, "mixed cart at product limit");
cart.CleanCart();
cart.Completed = false;
cart.Products = 1;
cart.Other = 20;
Check(plugin.ApplySynchronizedLimits(60, 1), "zone threshold one");
boxes.Add(new());
network.Purchase_Response(false);
Check(network.Responses == 1 && !cart.Completed, "mixed cart still subject to zone threshold");
cart.Products = 0;
network.Purchase_Response(true);
Check(network.Responses == 2 && cart.Completed, "non-product order ignores box threshold");
cart.CleanCart();
Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(0) &&
    !space.IsEnoughSpaceToAddBox_ProductBoxBox(out _), "zero incoming is not a capacity query");
cart.Products = 60;
cart.Completed = false;
StorageStreet.HasInstance = false;
cart.PurchaseNetwork(true);
Check(!cart.Completed && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "unknown zone with active threshold");
StorageStreet.HasInstance = true;
StorageStreet.Instance.FailRead = true;
network.Purchase_Response(true);
Check(network.Responses == 2 && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "street failure cannot bypass zone");
StorageStreet.Instance.FailRead = false;
boxes.Clear();
Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "recovered after transient street failure");
space.FailSetter = true;
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "active limit fails closed on setter fault");
space.FailSetter = false;
boxes.Add(new());
cart.PurchaseNetwork(true);
Check(!cart.Completed && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "setter fault cannot disable configured limits");
boxes.Clear();
cart.Products = 1;
cart.Other = 0;
Check(plugin.ApplySynchronizedLimits(1, 1), "one-box limits before restore faults");
space.FailRestore = true;
foreach (bool failWrite in new[] { true, false })
{
    // Fail after writing the value, both on immediate rollback and in Harmony's finalizer.
    space.FailSetter = failWrite;
    Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1) == !failWrite, "restore fault preserves check result");
    space.FailSetter = false;
    boxes.Add(new());
    int calls = cart.NetworkCalls;
    cart.PurchaseNetwork(true);
    Check(!cart.Completed && cart.NetworkCalls == calls && !space.IsEnoughSpaceToAddBox_ProductBoxBox(1),
        "restore fault cannot admit a one-box order at the zone threshold");
    boxes.Clear();
    Check(!cart.TryAddProduct(new(1), SalesType.PRODUCT), "restore fault preserves order limit");
}
space.FailRestore = false;
Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "recovered after restore faults");
Console.WriteLine("PASS immediate rollback and finalizer faults preserve configured limits");
cart.Products = 60;
Check(!cart.TryAddProduct(new(0), SalesType.PRODUCT), "invalid zero quantity");
Check(plugin.ApplySynchronizedLimits(60, 0), "restore order limit");
Console.WriteLine("PASS network request, delayed response, direct purchase and mixed cart thresholds");
cart.Other = 0;
cart.HasMoney = false;
cart.Purchase(false);
Check(!cart.Completed, "balance check");
cart.HasMoney = true;
space.OtherCheck = false;
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(1), "independent native refusal");
space.OtherCheck = true;
plugin.RestoreLocalLimits();
Check(cart.TryAddProduct(new(1), SalesType.PRODUCT), "restore local");
Check(!cart.TryAddProduct(new(int.MaxValue), SalesType.PRODUCT), "cart overflow");
boxes.Add(new());
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(int.MaxValue), "street overflow");
space.Throw = true;
try { space.IsEnoughSpaceToAddBox_ProductBoxBox(1); throw new Exception("exception swallowed"); }
catch (ArithmeticException) { Check(true, "throw restoration"); }
space.Throw = false;
StorageStreet.HasInstance = false;
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(60), "missing manager fallback");
StorageStreet.HasInstance = true;
Check(space.IsEnoughSpaceToAddBox_ProductBoxBox(60), "manager returned");
Adjust(registered => registered);
Check(plugin.Unload(), "unload");
Check(occupancy.GetValue(null) == null, "unload clears street observer");
Check(!plugin.ApplySynchronizedLimits(0, 0) && cart.CartMaxed(false) &&
      !space.IsEnoughSpaceToAddBox_ProductBoxBox(60), "vanilla behavior restored");
plugin.Load();
Check(plugin.ApplySynchronizedLimits(0, 0), "reload");
space.FailSetter = true;
Check(!space.IsEnoughSpaceToAddBox_ProductBoxBox(60), "setter failure uses stock limit");
Check(!plugin.ApplySynchronizedLimits(0, 0) && cart.CartMaxed(false), "binding fault disables all overrides");
Check(plugin.Unload(), "unload after failure");
Console.WriteLine("PASS. Managed Harmony and BepInEx limit binding scenarios.");

sealed class Listener : ILogListener
{
    public LogLevel LogLevelFilter => LogLevel.All;
    public void LogEvent(object sender, LogEventArgs e) { }
    public void Dispose() { }
}

// Managed stand-ins with matching interop signatures. Keep methods un-inlined
// so this exercises real Harmony prefixes and finalizers in the Release build.
sealed class Box
{
    private static int next;
    public int UID { get; } = ++next;
}
sealed class StorageStreet
{
    public static StorageStreet Instance { get; } = new();
    public static bool HasInstance { get; set; } = true;
    public List<Box> Boxes { get; } = new();
    public bool FailRead;
    public List<Box> GetAllBoxesFromStreet() => FailRead ? throw new InvalidOperationException() : Boxes;
}
enum SalesType { PRODUCT, SHELF, BUCKET, FLOORBOX }
sealed record ItemQuantity(int FirstItemCount);
sealed class NetworkMarketShoppingCart
{
    public NetworkMarketShoppingCart(MarketShoppingCart cart) => MarketShoppingCart = cart;
    public MarketShoppingCart MarketShoppingCart { get; }
    public int Requests, Responses;
    public Action? Received, Sent;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase_Request(bool tablet)
    {
        ++Requests;
        Sent?.Invoke();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase_Response(bool tablet)
    {
        ++Responses;
        Received?.Invoke();
        if (MarketShoppingCart.GetHasMoneyForPurchase()) MarketShoppingCart.Purchase(tablet);
    }
    public void Purchase_RPC(bool tablet) => MarketShoppingCart.PurchaseNetwork(tablet);
}
sealed class MarketShoppingCart
{
    private static int nextId;
    public int InstanceId = ++nextId;
    public int GetInstanceID() => InstanceId;
    private int m_MaxItemCount { get; set; } = 50;
    public int StockLimit => m_MaxItemCount;
    public int Products, Other, NetworkCalls;
    public bool HasMoney = true, Completed, ClearOnPurchase, FromTablet, IgnoreClean;
    public readonly MoneyManager Money = new();
    public readonly DeliveryManager Delivery = new();
    public Action? AfterDebit, AfterClean;
    public bool GetHasMoneyForPurchase() => HasMoney;
    public int ItemCountInCart => Products + Other;
    public int GetAllProductBoxCountInCart() => Products;
    public int ExcessItemsCount
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => Math.Max(0, ItemCountInCart - m_MaxItemCount);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool CartMaxed(bool adding) => adding ? ItemCountInCart >= m_MaxItemCount : ItemCountInCart > m_MaxItemCount;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool CartMaxedPassive(bool adding) => CartMaxed(adding);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool TryAddProduct(ItemQuantity item, SalesType type)
    {
        if (CartMaxed(true) || ItemCountInCart + item.FirstItemCount > m_MaxItemCount) return false;
        if (type == SalesType.PRODUCT) Products += item.FirstItemCount;
        return true;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Purchase(bool tablet)
    {
        if (!HasMoney || CartMaxed(false)) return;
        FromTablet = tablet;
        var items = new CartData(Products, Other);
        Money.MoneyTransition(-ItemCountInCart, MoneyManager.TransitionType.SUPPLY_COSTS, true);
        AfterDebit?.Invoke();
        Delivery.Delivery(items);
        Completed = true;
        if (ClearOnPurchase) CleanCart();
        AfterClean?.Invoke();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PurchaseNetwork(bool tablet)
    {
        ++NetworkCalls;
        Completed = ItemCountInCart <= m_MaxItemCount;
        if (ClearOnPurchase) CleanCart();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void CleanCart()
    {
        if (!IgnoreClean) Products = Other = 0;
    }
}
sealed class NetworkLimiter
{
    private int max = 50;
    public bool FailSetter, FailRestore;
    private int m_MaxProductBoxCount
    {
        get => max;
        set
        {
            max = value;
            if (value == 50 ? FailRestore : FailSetter) throw new InvalidOperationException("Test interop setter fault");
        }
    }
    private int m_MaxFurnitureBoxCount { get; set; } = 32;
    private int m_MaxFloorBoxCount { get; set; } = 21;
    public bool StockLimits => m_MaxProductBoxCount == 50 && m_MaxFurnitureBoxCount == 32 && m_MaxFloorBoxCount == 21;
    public bool OtherCheck = true, Throw;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsEnoughSpaceToAddBox_ProductBoxBox(int incomingBoxCount)
    {
        if (Throw) throw new ArithmeticException();
        return OtherCheck && StorageStreet.Instance.Boxes.Count + incomingBoxCount <= m_MaxProductBoxCount;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsEnoughSpaceToAddBox_ProductBoxBox(out int limitCount)
    {
        limitCount = m_MaxProductBoxCount;
        return OtherCheck && StorageStreet.Instance.Boxes.Count < limitCount;
    }
}
