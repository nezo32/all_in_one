using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Network;
using AllInOne.Mod.Picking;
using AllInOne.Mod.Racks;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;

namespace AllInOne.Mod.Runtime;

internal sealed class GameRuntime : IDisposable
{
    private readonly Plugin plugin;
    private readonly Action<string> log;
    private readonly StaffController staff;
    private readonly PhotonBridge bridge;
    private readonly Action publish;
    private readonly DeliveryController delivery;
    private readonly RackController racks;
    private readonly ShopPanel panel;
    private EmployeeRoster? roster;
    private BuyingController? buying;
    private PickingController? picking;
    private bool stopped, readyReported;

    public GameRuntime(Plugin plugin, Action<string> log)
    {
        this.plugin = plugin;
        this.log = log;
        try
        {
            staff = new StaffController(log);
            bridge = new PhotonBridge(staff.CreateHost, Defaults, log);
            publish = bridge.Publish;
            bridge.Changed += Apply;
            bridge.Reset += Reset;
            delivery = new DeliveryController(IsHost, log);
            racks = new RackController(log);
            panel = new ShopPanel(bridge, log);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private (int, int, long, long) Defaults()
    {
        var limits = plugin.LocalLimits();
        // Purchases require an explicit daily budget for this room.
        return (limits.OrderLimit, limits.ZoneLimit, 0, 0);
    }

    // Native delivery callbacks can occur between bridge updates.
    private bool IsHost() => !stopped && bridge.IsHost && PhotonAuthority.IsLocalMaster;

    private void ReportReady()
    {
        if (readyReported) return;
        try
        {
            // A room can exist before the shop scene and local avatar are available.
            if (!MoneyManager.HasInstance || !PlayerManager.HasInstance || !PlayerManager.Instance.LocalPlayer)
                return;
            readyReported = true;
            plugin.ReportReady(PhotonAuthority.IsOfflineRoom ? "offline" : bridge.IsHost ? "host" : "client");
        }
        catch (Exception error)
        {
            // A failed diagnostic must never interrupt gameplay or repeat every frame.
            readyReported = true;
            log($"Shop readiness check unavailable ({error.GetType().Name}).");
        }
    }

    private void Apply(SessionSnapshot snapshot)
    {
        if (!plugin.ApplySynchronizedLimits(snapshot.OrderLimit, snapshot.UnloadingLimit))
            throw new InvalidOperationException("Product box hooks inactive.");
        staff.Apply(snapshot);
    }

    public void Update()
    {
        if (stopped) return;
        try
        {
            bridge.Update();
            staff.Update(bridge.Host, publish);
            delivery.Update();
            racks.Update();
            panel.Update();
            if (bridge.Current is not SessionSnapshot snapshot) return;
            ReportReady();
            if (!IsHost() || staff.Roster == null) return;
            if (roster != staff.Roster)
            {
                ReleaseWorkers();
                roster = staff.Roster;
                buying = new BuyingController(roster, staff.MoveTo, staff.Work, staff.Stop, log);
                picking = new PickingController(roster, staff.MoveTo, staff.Work, staff.Stop, log);
            }
            buying!.Update(snapshot);
            picking!.Update(snapshot);
        }
        catch (Exception error)
        {
            // An unexpected native failure can occur after a debit or handoff.
            // Never recreate controllers with an empty action history next frame.
            Dispose();
            plugin.Unload();
            log($"Game loop stopped ({error.GetType().Name}). Check the shop before restarting.");
        }
    }

    private void ReleaseWorkers()
    {
        Release(picking);
        Release(buying);
        picking = null;
        buying = null;
        roster = null;
    }

    private void Reset()
    {
        readyReported = false;
        ReleaseWorkers();
        try { plugin.RestoreLocalLimits(); }
        finally { staff.Reset(); }
    }

    private void Release(IDisposable? resource)
    {
        if (resource == null) return;
        try { resource.Dispose(); }
        catch (Exception error)
        {
            log($"Could not release {resource.GetType().Name} ({error.GetType().Name}).");
        }
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        Release(panel);
        ReleaseWorkers();
        Release(racks);
        Release(delivery);
        Release(bridge);
        if (bridge != null)
        {
            bridge.Changed -= Apply;
            bridge.Reset -= Reset;
        }
        Release(staff);
    }
}
