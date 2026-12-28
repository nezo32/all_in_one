using System;
using System.Collections.Generic;
using System.IO;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Logistics;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Picking;
using AllInOne.Mod.Racks;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;

namespace AllInOne.Mod.Runtime;

internal sealed class GameRuntime : IDisposable
{
    private readonly Plugin plugin;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly Action<string> log;
    private readonly StaffController staff;
    private readonly SaveBinding binding;
    private readonly PhotonBridge bridge;
    private readonly Func<bool> prepareHost;
    private readonly Action publish;
    private readonly DeliveryController delivery;
    private readonly DeliveryAreaChannel areas;
    private readonly CheckoutRpc? checkout;
    private readonly Func<long> clock;
    private DeliveryArea? restoringArea;
    private Guid guestAreaShop;
    private long retryAreaAt;
    private readonly RackController racks;
    private readonly ShopPanel panel;
    private EmployeeRoster? roster;
    private BuyingController? buying;
    private PickingController? picking;
    private ShopState? loaded;
    private SaveRead? lastRead;
    private readonly HashSet<SaveKey> unconfirmed = new();
    private bool recoveryRequired;
    private bool restorePending;
    private bool stopped, readyReported;

    public GameRuntime(Plugin plugin, Action<string> log, Func<long>? clock = null)
    {
        this.plugin = plugin;
        this.log = log;
        this.clock = clock ?? (() => Environment.TickCount64);
        try
        {
            binding = new SaveBinding(log, LoadShop, Capture, SaveShop, plugin.ReportSession);
            staff = new StaffController(log, IsHost);
            bridge = new PhotonBridge(CreateHost, Defaults, log,
                hostPaused: () => binding.Paused || (binding.Ready && !binding.MatchesCurrentShop()));
            areas = new DeliveryAreaChannel(bridge, this.clock, log);
            prepareHost = PrepareHost;
            publish = bridge.Publish;
            bridge.Changed += Apply;
            bridge.Reset += Reset;
            bridge.RoomLeft += LeaveRoom;
            delivery = new DeliveryController(IsHost, log);
            racks = new RackController(log, IsHost);
            panel = new ShopPanel(bridge, log, Notice, ReviewOrder);
            plugin.SetPurchaseGuard(CanPurchase);
            // A paused host retains its replay guards, even if a client misses
            // the pause. CanPurchase still requires a fresh, playable shop.
            checkout = CheckoutRpc.Install(() => bridge.IsHost || bridge.HasFreshSnapshot
                ? bridge.Current?.SessionId ?? Guid.Empty : Guid.Empty, this.clock, log);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static SaveStore Store() => new(Path.Combine(GameSaveRoot.Path, "AllInOne"));

    // Called after checking the room owner or the native solo load.
    private bool PrepareHost()
    {
        if (!binding.Update(true)) return false;
        // A debit observed while paused can invalidate a queued confirmation.
        // Flush only after revalidating the store, before the queue runs.
        if (!restorePending) buying?.FlushSignals();
        // Leave the old channel (including queued UI and network commands)
        // before entering a new one, even on a reload of the exact same bytes.
        return !restorePending || !bridge.IsHost;
    }

    private void LoadShop(SaveKey? key)
    {
        restorePending = recoveryRequired = false;
        loaded = null;
        lastRead = null;
        if (key != null)
        {
            var result = Store().Load(key, out loaded);
            lastRead = result;
            if (result is not (SaveRead.Loaded or SaveRead.Recovered or SaveRead.Missing))
            {
                log($"Cannot restore shop checkpoint ({result}).");
                throw new InvalidDataException();
            }
            if (result == SaveRead.Recovered) log("Shop restored from the matching backup.");
            if (result == SaveRead.Missing && (binding.InterruptedWrite || unconfirmed.Contains(key)))
            {
                unconfirmed.Add(key);
                recoveryRequired = true;
            }
        }
        restorePending = true;
    }

    private SessionHost CreateHost()
    {
        if (!binding.Ready || !restorePending) throw new InvalidOperationException();
        // An interrupted save with no matching sidecar has no trustworthy
        // roster. Publish the payment guard to peers, retaining normal defaults.
        var host = staff.CreateHost(recoveryRequired ? new ShopState { Uncertain = true } : loaded);
        // A confirmed new game has no key. Only an existing native save with
        // no matching mod snapshot needs a first manual reconciliation.
        if (lastRead == SaveRead.Missing) host.Roster.RequireSupplyReview();
        if (loaded != null) PickingController.Restore(host.Roster, loaded);
        racks.Restore(loaded ?? new ShopState());
        if (loaded?.UnloadingArea is { } area)
            restoringArea = new DeliveryArea(area.X, area.Z, area.Width, area.Height);
        restorePending = false;
        return host;
    }

    private (int, int, long, long) Defaults()
    {
        // SessionHost.Restore already installed all four settings. A zero
        // seed skips the channel's initial commands, preserving them verbatim.
        if (loaded != null)
        {
            loaded = null;
            return default;
        }
        var limits = plugin.LocalLimits();
        // Purchases require an explicit daily budget for this room.
        return (limits.OrderLimit, limits.ZoneLimit, 0, 0);
    }

    private ShopState? Capture()
    {
        if (!IsHost() || staff.Roster is not { } current || current != bridge.Host?.Roster) return null;
        buying?.Supply.Flush();
        var state = new ShopState();
        staff.Capture(state);
        PickingController.Capture(current, state);
        racks.Capture(state);
        // A save can precede the first frame with a usable street, or follow
        // a delivery before the next area broadcast.
        if ((restoringArea ?? delivery.Area) is { } area)
            state.UnloadingArea = (area.X, area.Z, area.Width, area.Height);
        return IsHost() ? state : null;
    }

    private void SaveShop(SaveKey key, ShopState state)
    {
        if (!IsHost()) throw new IOException();
        if (recoveryRequired)
        {
            // A further native save cannot make this empty roster authoritative.
            unconfirmed.Add(key);
            return;
        }
        if (!Store().Save(key, state)) throw new IOException();
        lastRead = null;
    }

    private string? Notice()
    {
        if (bridge.Suspended) return "Управление остановлено. Заново войдите в магазин с его владельцем.";
        if (bridge.HasFreshSnapshot && !AreaReady) return "Ждём подтверждения зоны выгрузки. Покупки приостановлены.";
        if (!PhotonAuthority.IsLocalMaster) return null;
        if (binding.LoadFailed) return lastRead switch
        {
            SaveRead.Unsupported => "Нужна совместимая версия мода. Управление остановлено.",
            SaveRead.Invalid => "Данные мода повреждены. Восстановите резервную копию.",
            _ => "Сохранение недоступно. Проверьте доступ и загрузите магазин заново."
        };
        if (binding.WaitingForSave) return "Ждём подтверждения сохранения. Управление временно недоступно.";
        if (recoveryRequired) return "Сохранение не подтверждено. Загрузите копию магазина с данными мода.";
        if (binding.CheckpointFailed) return "Прогресс мода не записан. Проверьте доступ и сохраните игру ещё раз.";
        if (!IsHost()) return "Загрузка магазина. Управление временно недоступно.";
        if (staff.Roster?.Ledger.Uncertain == true) return "Платёж не подтверждён. Сверьте баланс и закупки.";
        if (staff.Roster?.Ledger.HistoryFull == true) return "Журнал закупок заполнен. Автозакупки остановлены.";
        return lastRead switch
        {
            SaveRead.Missing => "Данных мода нет. Проверьте настройки магазина.",
            SaveRead.Recovered => "Данные мода восстановлены из резерва.",
            _ => null
        };
    }

    private int? ReviewOrder() => IsHost() && staff.Roster is { } current
        ? PickingController.ReviewOrder(current) : null;

    // Native delivery callbacks can occur between bridge updates.
    private bool IsHost() => !stopped && !restorePending && binding.MatchesCurrentShop() &&
        bridge.ActiveHost && PhotonAuthority.IsLocalMaster;

    // Native cart callbacks can precede the next frame, including during a
    // slot switch or a master change. Local defaults are never authorization.
    private bool CanPurchase() => !stopped && thread == Environment.CurrentManagedThreadId &&
        bridge.HasFreshSnapshot && bridge.Current is { } shop &&
        plugin.MatchesSynchronizedLimits(shop.OrderLimit, shop.UnloadingLimit) &&
        (bridge.IsHost ? IsHost() : !PhotonAuthority.IsLocalMaster) && AreaReady;

    internal Guid XlSession => bridge.Current?.SessionId ?? Guid.Empty;
    internal bool XlReady => CanPurchase() && !recoveryRequired && !binding.CheckpointFailed;

    private bool AreaReady => delivery.AreaReady && (bridge.IsHost
        ? restoringArea == null : areas.HasSnapshot && areas.Area == delivery.Area);

    private void UpdateArea()
    {
        if (!bridge.HasFreshSnapshot) return;
        if (!bridge.IsHost)
        {
            areas.Update(null);
            if (!areas.HasSnapshot) return;
        }
        else if (!IsHost()) return;

        var target = bridge.IsHost ? restoringArea ?? delivery.Area : areas.Area;
        if (!AreaReady)
        {
            long now = clock();
            if (now < retryAreaAt) return;
            if (!delivery.ApplyArea(target) || delivery.Area != target || !delivery.AreaReady)
            {
                retryAreaAt = now + 1000;
                return;
            }
            restoringArea = null;
            retryAreaAt = 0;
        }
        if (bridge.IsHost && IsHost()) areas.Update(delivery.Area);
    }

    private void ReportReady()
    {
        if (readyReported) return;
        try
        {
            // A room can exist before the shop scene and local avatar are available.
            if (!MoneyManager.HasInstance || !PlayerManager.HasInstance || !PlayerManager.Instance.LocalPlayer)
                return;
            readyReported = true;
            plugin.ReportReady(PhotonAuthority.Current.Native ? "solo" :
                PhotonAuthority.IsOfflineRoom ? "offline" : bridge.IsHost ? "host" : "client");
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
        if (guestAreaShop != Guid.Empty && (bridge.IsHost || guestAreaShop != snapshot.SessionId))
            ResetStreet();
        if (!bridge.IsHost) guestAreaShop = snapshot.SessionId;
        if (!plugin.ApplySynchronizedLimits(snapshot.OrderLimit, snapshot.UnloadingLimit))
            throw new InvalidOperationException("Product box hooks inactive.");
        staff.Apply(snapshot);
    }

    private void PublishChanges()
    {
        // The same token (including zero) may bracket a complete purchase
        // between updates. Broadcast its version to invalidate old actions.
        if (bridge.Host is { } host && bridge.Current is { } current &&
            host.Snapshot().Version != current.Version && IsHost()) publish();
    }

    public void Update()
    {
        if (stopped) return;
        try
        {
            if (!PhotonAuthority.IsLocalMaster) binding.Update(false);
            bridge.Update(prepareHost);
            checkout?.Update();
            if (bridge.Suspended)
            {
                binding.Revoke();
                if (guestAreaShop != Guid.Empty) ResetStreet();
            }
            PublishChanges();
            if (!binding.Paused) staff.Update(bridge.Host, publish);
            delivery.Update();
            UpdateArea();
            if (bridge.Current.HasValue && (!bridge.IsHost || IsHost())) racks.Update();
            panel.Update();
            if (binding.Paused || bridge.Current is not SessionSnapshot snapshot) return;
            if (AreaReady) ReportReady();
            if (!IsHost() || staff.Roster == null) return;
            if (roster != staff.Roster)
            {
                ReleaseWorkers();
                roster = staff.Roster;
                buying = new BuyingController(roster, staff.MoveTo, staff.Work, staff.Stop, log, IsHost,
                    status => staff.SetActivity(EmployeeRole.Buyer, status));
                delivery.Observer = buying.Supply;
                picking = new PickingController(roster, staff.MoveTo, staff.Work, staff.Stop, log, IsHost,
                    status => staff.SetActivity(EmployeeRole.Picker, status));
            }
            if (AreaReady) buying!.Update(snapshot);
            PublishChanges();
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
        if (delivery != null) delivery.Observer = null;
        Release(picking);
        Release(buying);
        picking = null;
        buying = null;
        roster = null;
    }

    private void LeaveRoom()
    {
        if (guestAreaShop != Guid.Empty) ResetStreet();
        binding.Revoke();
        restorePending = recoveryRequired = false;
        loaded = null;
        lastRead = null;
    }

    private void ResetStreet()
    {
        guestAreaShop = Guid.Empty;
        delivery.ResetArea();
    }

    private void Reset()
    {
        readyReported = false;
        ReleaseWorkers();
        areas.Reset();
        restoringArea = null;
        retryAreaAt = 0;
        // Rejoining the channel during a host readiness gap revokes purchases,
        // but the guest's existing boxes still need the same street. Clear
        // those bounds on actual room exit, migration or a different snapshot.
        if (guestAreaShop == Guid.Empty || stopped || bridge.Suspended) ResetStreet();
        racks.Reset();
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
        plugin.SetPurchaseGuard(static () => false);
        Release(panel);
        Release(checkout);
        ReleaseWorkers();
        Release(bridge);
        Release(areas);
        if (bridge != null)
        {
            bridge.Changed -= Apply;
            bridge.Reset -= Reset;
            bridge.RoomLeft -= LeaveRoom;
        }
        Release(racks);
        Release(delivery);
        Release(staff);
        Release(binding);
    }
}
