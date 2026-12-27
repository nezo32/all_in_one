using System;
using System.Collections.Generic;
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
cart.Completed = false;
cart.Purchase(false);
Check(!cart.Completed, "before debit");
boxes.Clear();
Check(plugin.ApplySynchronizedLimits(60, 0), "reduced limit");
cart.Purchase(false);
Check(!cart.Completed && cart.ExcessItemsCount == 1, "pre-existing oversized cart");
cart.Products = 59;
cart.Other = 20;
Check(cart.TryAddProduct(new(1), SalesType.PRODUCT), "mixed cart product count");
Check(!cart.TryAddProduct(new(1), SalesType.SHELF) && !cart.TryAddProduct(new(1), SalesType.FLOORBOX), "other sales stay vanilla");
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
Check(plugin.Unload(), "unload");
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
sealed class Box { }
sealed class StorageStreet
{
    public static StorageStreet Instance { get; } = new();
    public static bool HasInstance { get; set; } = true;
    public List<Box> Boxes { get; } = new();
    public List<Box> GetAllBoxesFromStreet() => Boxes;
}
enum SalesType { SHELF, PRODUCT, FLOORBOX }
sealed record ItemQuantity(int FirstItemCount);
sealed class MarketShoppingCart
{
    private int m_MaxItemCount { get; set; } = 50;
    public int StockLimit => m_MaxItemCount;
    public int Products, Other;
    public bool HasMoney = true, Completed;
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
        if (HasMoney && !CartMaxed(false)) PurchaseNetwork(tablet);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PurchaseNetwork(bool tablet) => Completed = ItemCountInCart <= m_MaxItemCount;
}
sealed class NetworkLimiter
{
    private int max = 50;
    public bool FailSetter;
    private int m_MaxProductBoxCount
    {
        get => max;
        set
        {
            max = value;
            if (FailSetter && value != 50) throw new InvalidOperationException("Test interop setter fault");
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
