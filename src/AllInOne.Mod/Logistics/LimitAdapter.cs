using System;
using System.Reflection;
using AllInOne.Core;
using HarmonyLib;

namespace AllInOne.Mod.Logistics;

internal sealed partial class LimitAdapter : IDisposable
{
    private readonly Harmony harmony = new("sms.allinone.productboxes");
    private readonly LimitBindings game;
    private readonly Action<string> report;
    private static LimitAdapter? active;
    // Synchronous only. Never retain the game's cart in the adapter.
    internal static event Action<object, int, int>? AdditionRejected;
    private Func<bool>? canPurchase;
    private OrderLimits limits;
    private bool missingStreetReported, bindingFaultReported;
    [ThreadStatic] private static int nonProductDepth;

    private LimitAdapter(LimitBindings game, OrderLimits limits, Action<string> report)
    {
        this.game = game;
        this.limits = limits;
        this.report = report;
    }

    public static LimitAdapter Install(Assembly assembly, OrderLimits limits, Action<string> report)
    {
        if (active != null) throw new InvalidOperationException("Product box hooks already active.");
        var game = new LimitBindings(assembly);
        var adapter = new LimitAdapter(game, limits, report);
        try
        {
            adapter.Hook(game.Add, nameof(BeforeAdd));
            adapter.Hook(game.Maxed, nameof(BeforeCartCheck));
            adapter.Hook(game.Passive, nameof(BeforeCartCheck));
            adapter.Hook(game.Excess, nameof(BeforeCartCheck));
            adapter.Hook(game.BuyNetwork, nameof(BeforeReplica));
            adapter.Hook(game.Request, nameof(BeforeRequest));
            adapter.HookResponses();
            adapter.Hook(game.Incoming, nameof(BeforeIncoming));
            adapter.Hook(game.Capacity, nameof(BeforeCapacity));
            active = adapter;
            return adapter;
        }
        catch
        {
            adapter.Dispose();
            throw;
        }
    }

    private void Hook(MethodInfo original, string? prefix, string? finalizer = nameof(Restore), string? postfix = null)
    {
        static HarmonyMethod? Bind(string? method) =>
            method == null ? null : new HarmonyMethod(typeof(LimitAdapter), method);
        if (harmony.Patch(original, prefix: Bind(prefix), postfix: Bind(postfix), finalizer: Bind(finalizer)) == null)
            throw new InvalidOperationException($"Failed to patch {original}.");
    }

    public bool Update(OrderLimits settings)
    {
        if (active != this) return false;
        limits = settings;
        return true;
    }

    // Check at each native entry point, including a response delivered before the next Update.
    public void SetPurchaseGuard(Func<bool>? guard) => canPurchase = guard;

    public void Dispose()
    {
        if (active == this) active = null;
        ResetPurchases();
        harmony.UnpatchSelf();
    }

    // Restore every nested call separately, even if the game throws. Do not keep
    // references to Unity objects across frames, scene changes or plugin unload.
    private static void Restore(Action? __state) => __state?.Invoke();

    private void Override(object instance, PropertyInfo property, int value, ref Action? restore)
    {
        int original = (int)property.GetValue(instance)!;
        if (original == value) return;
        restore = () =>
        {
            try { property.SetValue(instance, original); }
            // Both immediate rollback and Harmony's finalizer must preserve
            // configured gates without masking an exception from the game.
            catch (Exception error) { OnCheckFailure(error); }
        };
        try
        {
            property.SetValue(instance, value);
        }
        catch
        {
            // A failing interop setter could already have written the new value.
            // Undo it before handing control back to the original method.
            restore();
            restore = null;
            throw;
        }
    }

    private bool OnCheckFailure(Exception error)
    {
        bool useStock = canPurchase == null && limits.OrderLimit == 0 && limits.ZoneLimit == 0;
        if (useStock && active == this) active = null;
        if (bindingFaultReported) return useStock;
        bindingFaultReported = true;
        try
        {
            report(useStock
                ? $"Product box hooks disabled. {error.GetBaseException().GetType().Name}"
                : $"Product box check failed. {error.GetBaseException().GetType().Name}");
        }
        catch (Exception) { /* A failing log listener must not escape the finalizer. */ }
        return useStock;
    }

    private static bool BeforeAdd(object __instance, object __0, int __1, ref Action? __state)
    {
        var adapter = active;
        if (adapter == null) return true;
        if (__1 != adapter.game.Product)
        {
            if (adapter.current == null && adapter.consumed.Count != 0) AfterClean(__instance);
            // Leave nested CartMaxed calls in furniture, paint and floor purchases alone.
            nonProductDepth++;
            __state = () => nonProductDepth--;
            return true;
        }
        return adapter.Cart(__instance, __0, false, ref __state);
    }

    private static void BeforeCartCheck(object __instance, ref Action? __state) =>
        active?.Cart(__instance, null, false, ref __state);

    private static bool BeforeReplica(object __instance, ref Action? __state) =>
        active?.Cart(__instance, null, true, ref __state) ?? true;

    // Sending an RPC is not evidence that the receiver has a new cart.
    private static bool BeforeRequest(object __instance, ref Action? __state)
    {
        var adapter = active;
        if (adapter == null) return true;
        if (adapter.gameThread != Environment.CurrentManagedThreadId || adapter.current?.Cancelled == true) return false;
        try
        {
            var cart = adapter.game.NetworkCart.GetValue(__instance);
            return cart != null && adapter.Cart(cart, null, true, ref __state, network: true);
        }
        catch (Exception error)
        {
            adapter.NetworkFailure(error);
            return false;
        }
    }

    private bool Cart(object cart, object? addition, bool purchase, ref Action? restore, bool network = false)
    {
        if (!purchase && nonProductDepth != 0) return true;
        try
        {
            int products = (int)game.Products.Invoke(cart, null)!;
            int total = (int)game.ItemCount.GetValue(cart)!;
            if (products < 0 || total < products) return false;
            if (total == 0 && current == null && consumed.Count != 0) ObserveEmpty(cart);
            if (network && total == 0) return false;
            if (purchase && (products > 0 || network) && canPurchase?.Invoke() == false) return false;
            if (addition == null && products == 0) return true;
            if (addition != null)
            {
                int incoming = (int)game.Quantity.GetValue(addition)!;
                if (incoming <= 0) return false;
                if (limits.OrderLimit > 0 && incoming > limits.OrderLimit - products)
                {
                    try { AdditionRejected?.Invoke(cart, products, limits.OrderLimit); }
                    catch (Exception) { /* Presentation cannot change a purchase decision. */ }
                    return false;
                }
                if (incoming > int.MaxValue - total) return false;
            }
            if (purchase && (!limits.AllowsOrder(products) || ZoneAllows(products) == false)) return false;

            // CartMaxed compares all entries. Only product boxes consume F1a.
            int cap = limits.OrderLimit == 0 ? int.MaxValue : limits.OrderLimit;
            int mixedCap = (int)Math.Min(int.MaxValue, (long)cap + total - products);
            Override(cart, game.CartLimit, mixedCap, ref restore);
            return true;
        }
        catch (Exception error)
        {
            if (purchase)
            {
                report($"Purchase blocked. {error.GetBaseException().GetType().Name}");
                return false;
            }
            return OnCheckFailure(error);
        }
    }

    // A non-product cart can still ask about zero incoming product boxes.
    // Keep the native checks for that call. The out overload is a real
    // capacity query and still checks F1b even without a quantity argument.
    private static bool BeforeIncoming(object __instance, int __0, ref Action? __state) =>
        __0 == 0 || (active?.CheckSpace(__instance, __0, ref __state) ?? true);

    private static bool BeforeCapacity(object __instance, ref int __0, ref Action? __state)
    {
        var adapter = active;
        if (adapter == null || adapter.CheckSpace(__instance, 0, ref __state)) return true;
        __0 = adapter.limits.ZoneLimit;
        return false;
    }

    private bool? ZoneAllows(int incoming)
    {
        int? current;
        try { current = game.StreetCount(limits.ZoneLimit > 0); }
        catch (Exception error)
        {
            if (!missingStreetReported)
                report($"StorageStreet read failed. {error.GetBaseException().GetType().Name}");
            missingStreetReported = true;
            return limits.ZoneLimit == 0 ? null : false;
        }
        if (current == null)
        {
            if (!missingStreetReported)
                report("StorageStreet unavailable. Orders with an active unloading limit must wait.");
            missingStreetReported = true;
            return limits.ZoneLimit == 0 ? null : false;
        }
        missingStreetReported = false;
        return limits.AllowsZone(current.Value) && incoming <= int.MaxValue - current.Value;
    }

    private bool CheckSpace(object limiter, int incoming, ref Action? restore)
    {
        try
        {
            if (incoming < 0) return false;
            var allow = ZoneAllows(incoming);
            if (allow == null) return true;
            if (!allow.Value) return false;
            // The order may cross the threshold. Leave the original method running
            // with only its product-box capacity widened, including its out parameter.
            Override(limiter, game.BoxLimit, int.MaxValue, ref restore);
            return true;
        }
        catch (Exception error)
        {
            return OnCheckFailure(error);
        }
    }
}
