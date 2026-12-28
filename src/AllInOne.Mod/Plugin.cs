using System;
using System.Reflection;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Mod.Logistics;
using AllInOne.Mod.Runtime;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;

namespace AllInOne.Mod;

[BepInPlugin("sms.allinone", "All In One", PluginVersion.Value)]
public sealed class Plugin : BasePlugin
{
    private LimitAdapter? limits;
    private ConfigEntry<int>? order, unloading;
    private OrderLimits? synchronized;
    private Action? detach;

    public override void Load()
    {
        if (limits != null) return;
        // Both binaries must match on the host and every client, even in development builds.
        try
        {
            var core = typeof(EmployeeRoster).Assembly;
            if (core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion != PluginVersion.Value)
            {
                Log.LogError("All In One version mismatch. Install the matching Core and Mod DLLs.");
                return;
            }
            var modId = typeof(Plugin).Module.ModuleVersionId;
            var coreId = core.ManifestModule.ModuleVersionId;
            Log.LogInfo($"All In One loaded. Mod MVID={modId:D}, Core MVID={coreId:D}");
            var game = Assembly.Load("Assembly-CSharp");
            var range = new AcceptableValueRange<int>(0, int.MaxValue);
            order = Config.Bind("Logistics", "OrderLimit", 0, new ConfigDescription(
                "Maximum product boxes per order. 0 disables this limit.", range));
            unloading = Config.Bind("Logistics", "UnloadingLimit", 0, new ConfigDescription(
                "Stop orders at this many boxes already in the unloading area. 0 disables this limit.", range));
            limits = LimitAdapter.Install(game, LocalLimits(), message => Log.LogError(message));
            order.SettingChanged += LocalChanged;
            unloading.SettingChanged += LocalChanged;
            Log.LogInfo("Product box limit hooks installed.");
        }
        catch (Exception error)
        {
            Log.LogError($"Product box limits unavailable. {error.GetBaseException().GetType().Name}.");
            Unload();
            return;
        }

        // A managed host can exercise the limit bindings without a native Unity player.
        if (IL2CPPChainloader.Instance == null) return;
        try
        {
            SetPurchaseGuard(static () => false);
            detach = GameLoop.Attach(this, message => Log.LogWarning(message));
            StreetOccupancy.Adjust = static registered => Delivery.DeliveryController.CorrectStreetCount(registered);
            Log.LogInfo("All In One game loop attached.");
        }
        catch (Exception error)
        {
            Log.LogError($"Game loop unavailable ({error.GetBaseException().GetType().Name}).");
            Unload();
        }
    }

    internal OrderLimits LocalLimits() => new(order!.Value, unloading!.Value);

    internal void SetPurchaseGuard(Func<bool> guard) => limits?.SetPurchaseGuard(guard);

    internal bool MatchesSynchronizedLimits(int orderLimit, int unloadingLimit) =>
        synchronized is { } current && current.OrderLimit == orderLimit && current.ZoneLimit == unloadingLimit;

    internal void ReportReady(string role) => Log.LogInfo($"All In One shop session ready ({role}).");
    internal void ReportSession(string message) => Log.LogInfo(message);

    private void LocalChanged(object? sender, EventArgs args)
    {
        if (!synchronized.HasValue) limits?.Update(LocalLimits());
    }

    // The session owner calls these on the game thread. Keep local defaults intact on disk.
    public bool ApplySynchronizedLimits(int orderLimit, int unloadingLimit)
    {
        if (orderLimit < 0 || unloadingLimit < 0 || limits == null) return false;
        var next = new OrderLimits(orderLimit, unloadingLimit);
        if (!limits.Update(next)) return false;
        synchronized = next;
        return true;
    }

    public void RestoreLocalLimits()
    {
        synchronized = null;
        limits?.ResetPurchases();
        limits?.Update(LocalLimits());
    }

    public override bool Unload()
    {
        var release = detach;
        detach = null;
        StreetOccupancy.Adjust = null;
        bool success = true;
        try { release?.Invoke(); }
        catch (Exception error)
        {
            Log.LogError($"Game loop cleanup failed ({error.GetType().Name}).");
            success = false;
        }
        if (order != null) order.SettingChanged -= LocalChanged;
        if (unloading != null) unloading.SettingChanged -= LocalChanged;
        synchronized = null;
        var installed = limits;
        limits = null;
        try { installed?.Dispose(); }
        catch (Exception error)
        {
            Log.LogError($"Limit cleanup failed ({error.GetType().Name}).");
            success = false;
        }
        return success;
    }
}
