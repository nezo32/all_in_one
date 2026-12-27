using System;
using System.Reflection;
using AllInOne.Core;
using HarmonyLib;

namespace AllInOne.Mod.Logistics;

internal sealed class LimitAdapter : IDisposable
{
    private readonly Harmony harmony = new("sms.allinone.productboxes");
    private readonly LimitBindings game;
    private readonly Action<string> report;
    private static LimitAdapter? active;
    private OrderLimits limits;
    private bool missingStreetReported;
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
            adapter.Hook(game.Buy, nameof(BeforePurchase));
            adapter.Hook(game.BuyNetwork, nameof(BeforeCartCheck));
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

    private void Hook(MethodInfo original, string prefix)
    {
        var before = new HarmonyMethod(typeof(LimitAdapter), prefix);
        var after = new HarmonyMethod(typeof(LimitAdapter), nameof(Restore));
        if (harmony.Patch(original, prefix: before, finalizer: after) == null)
            throw new InvalidOperationException($"Failed to patch {original}.");
    }

    public bool Update(OrderLimits settings)
    {
        if (active != this) return false;
        limits = settings;
        return true;
    }

    public void Dispose()
    {
        if (active == this) active = null;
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
            catch (Exception error) { Disable(error); }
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

    private void Disable(Exception error)
    {
        active = null;
        report($"Product box hooks disabled. {error.GetBaseException().Message}");
    }

    private static bool BeforeAdd(object __instance, object __0, int __1, ref Action? __state)
    {
        var adapter = active;
        if (adapter == null) return true;
        if (__1 != adapter.game.Product)
        {
            // Leave nested CartMaxed calls in furniture, paint and floor purchases alone.
            nonProductDepth++;
            __state = () => nonProductDepth--;
            return true;
        }
        return adapter.Cart(__instance, __0, false, ref __state);
    }

    private static void BeforeCartCheck(object __instance, ref Action? __state) =>
        active?.Cart(__instance, null, false, ref __state);

    private static bool BeforePurchase(object __instance, ref Action? __state) =>
        active?.Cart(__instance, null, true, ref __state) ?? true;

    private bool Cart(object cart, object? addition, bool purchase, ref Action? restore)
    {
        if (nonProductDepth != 0) return true;
        try
        {
            int products = (int)game.Products.Invoke(cart, null)!;
            int total = (int)game.ItemCount.GetValue(cart)!;
            if (products < 0 || total < products) return false;
            if (addition == null && products == 0) return true;
            if (addition != null)
            {
                int incoming = (int)game.Quantity.GetValue(addition)!;
                if (incoming < 0 || incoming > int.MaxValue - total ||
                    !limits.AllowsOrder(products + incoming)) return false;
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
            Disable(error);
            return true;
        }
    }

    private static bool BeforeIncoming(object __instance, int __0, ref Action? __state) =>
        active?.CheckSpace(__instance, __0, ref __state) ?? true;

    private static bool BeforeCapacity(object __instance, ref int __0, ref Action? __state)
    {
        var adapter = active;
        if (adapter == null || adapter.CheckSpace(__instance, 0, ref __state)) return true;
        __0 = adapter.limits.ZoneLimit;
        return false;
    }

    private bool? ZoneAllows(int incoming)
    {
        int? current = game.StreetCount();
        if (current == null)
        {
            if (!missingStreetReported)
                report("StorageStreet unavailable. Using the game's product box limit until ready.");
            missingStreetReported = true;
            return null;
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
            Disable(error);
            return true;
        }
    }
}
