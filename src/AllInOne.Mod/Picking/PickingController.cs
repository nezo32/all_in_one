extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using SupermarketSimulator.Courier;
using unity::UnityEngine;

namespace AllInOne.Mod.Picking;

internal sealed class PickingController : IDisposable
{
    private const EmployeeRole Role = EmployeeRole.Picker;
    private readonly EmployeeRoster roster;
    private readonly Func<EmployeeRole, Vector3, bool> moveTo;
    private readonly Action<EmployeeRole, bool> work;
    private readonly Action<EmployeeRole> stop;
    private readonly Action<string> log;
    private readonly Action<string>? activity;
    private readonly Func<bool>? canAct;
    private readonly Dictionary<int, PickerBag> jobs = new();
    private long nextScan, nextRecovery, nextCleanup, timeout;
    private PickerBag? walking, carrying;
    private bool fetchingBag;
    private Courier? walkingTo;
    private Vector3 destination;
    private ShopSession room;
    private bool disposed, active;
    private string? status;
    private long nextDiagnostic;

    public PickingController(EmployeeRoster roster, Func<EmployeeRole, Vector3, bool> moveTo,
        Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log,
        Func<bool>? canAct = null, Action<string>? activity = null)
    {
        this.roster = roster;
        this.moveTo = moveTo;
        this.work = work;
        this.stop = stop;
        this.log = log;
        this.canAct = canAct;
        this.activity = activity;
    }

    private bool Host => PhotonAuthority.IsLocalMaster && (canAct == null || canAct()) &&
        (!room.Active || room == PhotonAuthority.Current);
    private bool Authorized() => Host;

    public static void Restore(EmployeeRoster roster, ShopState state) =>
        PickHistory.For(roster.Ledger).Restore(state);

    public static void Capture(EmployeeRoster roster, ShopState state) =>
        PickHistory.For(roster.Ledger).Capture(state);

    public static int? ReviewOrder(EmployeeRoster roster) => PickHistory.For(roster.Ledger).ReviewOrder;

    private void Report(string message)
    {
        if (status == message) return;
        status = message;
        try { activity?.Invoke(message); }
        catch (Exception error) { Diagnostic($"Picker status unavailable ({error.GetType().Name})."); }
    }

    private void Diagnostic(string message)
    {
        long now = Environment.TickCount64;
        if (now < nextDiagnostic) return;
        nextDiagnostic = now + 30000;
        log(message);
    }

    public void Update(SessionSnapshot snapshot) => Tick(snapshot, Environment.TickCount64);

    // Interrupted orders survive reconnects, but each host session gets its
    // own retry deadline. Recovery runs even before the picker is active.
    private bool RecoverOrders(bool hired, long now)
    {
        if (now >= nextRecovery)
        {
            try
            {
                if (PickRecovery.Reconcile(room, roster.Ledger, Authorized)) return true;
            }
            catch (Exception error)
            {
                nextRecovery = now + 3000;
                Diagnostic($"Picker recovery interrupted ({error.GetType().Name}).");
            }
            if (!Host) return false;
        }
        if (hired && roster.IsHired(Role))
            Report(now < nextRecovery ? "Сбой восстановления. Повторю позже" : "Жду восстановления заказов");
        else status = null;
        return false;
    }

    internal void Tick(SessionSnapshot snapshot, long now)
    {
        if (disposed || !Host) return;
        if (!room.Active) room = PhotonAuthority.Current;
        try
        {
            if (PickRecovery.Pending && !RecoverOrders(snapshot.Roster.PickerHired, now)) return;
            // Registration RPCs can arrive after dismissal or after the first
            // recovery scan. Clean them up even when no picker is on duty.
            if (PickRecovery.AwaitingEcho && now >= nextCleanup)
            {
                nextCleanup = now + 900;
                PickRecovery.Cleanup(room, Authorized);
                if (!Host) return;
            }
            if (!snapshot.Roster.PickerHired || !roster.IsHired(Role))
            {
                if (active) Suspend();
                if (now >= nextScan && OrderManager.HasInstance && OrderManager.Instance.m_Initialized)
                {
                    nextScan = now + 900;
                    RefreshReview(OrderManager.Instance);
                }
                return;
            }
            if (!active) nextScan = now;
            active = true;
            if (now < nextScan) return;
            if (Time.timeScale <= 0) { Report("Игра на паузе"); return; }
            // A load can expose a partial registry even without an interrupted
            // network reservation. Do not finish a walk against that snapshot.
            if (OrderManager.HasInstance && !OrderManager.Instance.m_Initialized)
            {
                if (walking != null)
                {
                    walking = null;
                    walkingTo = null;
                    Stop();
                }
                Report("Жду восстановления заказов");
                return;
            }
            if (walking != null && !EndWalk(walking, now)) return;
            nextScan = now + 900;
            if (!DayCycleManager.HasInstance) { Report("Жду начала дня"); return; }
            if (DayCycleManager.Instance.EndOfDay) { Report("День окончен"); return; }
            if (!OrderManager.HasInstance) { Report("Служба заказов недоступна"); return; }
            var manager = OrderManager.Instance;
            RefreshReview(manager);
            if (manager.GeneratedOrderLists == null) { Report("Список заказов недоступен"); return; }
            if (!room.Native && !NetworkOrderManager.HasInstance) { Report("Нет связи с заказами"); return; }
            if (!CourierManager.HasInstance) { Report("Служба курьеров недоступна"); return; }
            if (!EmployeeManager.HasInstance) { Report("Список сотрудников недоступен"); return; }
            Scan(manager, now);
        }
        catch (Exception error)
        {
            nextScan = now + 3000;
            if (walking != null)
            {
                Retire(walking);
                if (walking.Progress.Count == 0 && !walking.Ticket.Touched(roster.Ledger))
                    jobs.Remove(walking.Ticket.Id);
            }
            walking = null;
            walkingTo = null;
            Stop();
            if (active) Report("Ошибка проверки заказов");
            Diagnostic($"Picker scan interrupted ({error.GetType().Name}).");
        }
    }

    private void Stop()
    {
        carrying = null;
        stop(Role);
    }

    private bool EndWalk(PickerBag job, long now)
    {
        bool cancelled = !job.CurrentNetwork || !OrderManager.HasInstance || !CourierManager.HasInstance ||
            !EmployeeManager.HasInstance || !DayCycleManager.HasInstance || DayCycleManager.Instance.EndOfDay ||
            job.Obstacle() != null ||
            (carrying == job && StaffController.PickerHands is Vector3 current && !job.Nearby(current)) ||
            (walkingTo is not null &&
                (!PickerBag.FreeCourier(walkingTo) || !EmployeeManager.Instance.ActiveCouriers.Contains(walkingTo) ||
                 Vector3.Distance(walkingTo.transform.position, destination) > .15f));
        if (!cancelled && (now >= timeout || StaffController.IsBlocked(Role)))
        {
            if (fetchingBag)
            {
                job.Blocked = "Нет пути к пакету";
                job.RetryAfter = now + 30000;
                job.ReleaseReservation();
            }
            else if (walkingTo is not null) job.FailedCouriers.Add(destination);
            else job.FailedRoutes.Add(destination);
            cancelled = true;
        }
        if (!cancelled)
        {
            bool arrived = moveTo(Role, destination);
            if (carrying == job && StaffController.PickerHands is Vector3 hands)
                job.Carry(hands, arrived);
            if (!arrived) return false;
            if (fetchingBag)
            {
                carrying = job;
                work(Role, true);
            }
        }
        else
        {
            if (carrying == job && !job.Order.IsExpired && job.CurrentNetwork &&
                OrderManager.HasInstance && CourierManager.HasInstance && EmployeeManager.HasInstance)
                job.FinishCarry();
            Stop();
        }
        walking = null;
        walkingTo = null;
        return true;
    }

    private void RefreshReview(OrderManager manager)
    {
        var history = PickHistory.For(roster.Ledger);
        history.BeginScan();
        var orders = manager.GeneratedOrderLists;
        if (orders == null) return;
        for (int i = 0; i < orders.Count; ++i)
        {
            var order = orders[i];
            if (order == null || order.IsExpired) continue;
            if (jobs.TryGetValue(order.ID, out var job) && !job.Retired && job.Order.Pointer == order.Pointer)
                continue;
            history.Review(new PickTicket(order.ID, order.OrderDay, order.OrderTime));
        }
    }

    private void Scan(OrderManager manager, long now)
    {
        foreach (var pair in jobs)
        {
            var current = manager.GetOrder(pair.Key);
            if (pair.Value.CurrentNetwork && current != null && current.Pointer == pair.Value.Order.Pointer &&
                !current.IsExpired &&
                pair.Value.Ticket == new PickTicket(current.ID, current.OrderDay, current.OrderTime)) continue;
            if (!pair.Value.Retired) Retire(pair.Value);
            jobs.Remove(pair.Key);
        }

        // GeneratedOrderLists contains issued orders, including already read
        // ones. PlannedOrderTimeLists contains times, not pickable orders.
        var orders = manager.GeneratedOrderLists;
        string? blocked = null, assigned = null;
        PickTools? tools = null;
        for (int i = 0; i < orders.Count; ++i)
        {
            if (!Host) return;
            var order = orders[i];
            if (order == null || order.IsExpired) continue;
            var items = ReadItems(order, out int size);
            if (items == null) { blocked ??= "Проверьте состав заказа"; continue; }
            if (!jobs.TryGetValue(order.ID, out var job))
            {
                var ticket = new PickTicket(order.ID, order.OrderDay, order.OrderTime);
                if (!ticket.Valid) { blocked ??= "Проверьте данные заказа"; continue; }
                OrderPaperBag? restored = null;
                if (ticket.Touched(roster.Ledger))
                {
                    var saved = PickHistory.For(roster.Ledger).Pending(ticket);
                    if (saved == null) { assigned ??= "Проверьте статус заказа"; continue; }
                    if (saved.Stage != PickStage.Sealed)
                    {
                        blocked ??= "Проверьте пакет заказа";
                        continue;
                    }
                    try { restored = PickerBag.FindSealed(order, items, saved); }
                    catch (Exception error)
                    {
                        ticket.Mark(roster.Ledger);
                        Diagnostic($"Picker bag unavailable ({error.GetType().Name}). Check order {order.ID}.");
                        blocked ??= "Проверьте пакет заказа";
                        continue;
                    }
                    if (!restored) { blocked ??= "Не найден пакет заказа"; continue; }
                }
                else if (order.IsAttachedToBag) { assigned ??= "Заказ уже упакован"; continue; }
                job = new PickerBag(roster, Authorized, order, items, restored);
                jobs.Add(order.ID, job);
            }
            if (job.Retired || job.Order.Pointer != order.Pointer)
            {
                if (job.Progress.Order.Status == OnlineOrderStatus.HandedOff)
                    assigned ??= "Заказ уже передан";
                else blocked ??= "Проверьте пакет заказа";
                continue;
            }
            if (!job.Progress.Matches(items))
            {
                Retire(job);
                if (job.Progress.Count == 0) jobs.Remove(order.ID);
                blocked ??= "Состав заказа изменился";
                continue;
            }
            if (job.RetryAfter <= now)
            {
                if (job.Progress.Order.Status != OnlineOrderStatus.Packed)
                {
                    tools ??= PickTools.Read(manager);
                    var access = tools.Value;
                    string? missing = access.Capacity <= 0 ? "Неизвестна вместимость пакета" :
                        size > access.Capacity ? "Заказ не помещается в пакет" :
                        !access.CanBroadcast ? "Нет связи с упаковкой" :
                        !access.Prefab && job.Progress.Count == 0 ? "Нет модели пакета" :
                        !DisplayManager.HasInstance ? "Полки недоступны" :
                        !RackManager.HasInstance ? "Склад недоступен" : null;
                    if (missing != null)
                    {
                        if (job.Progress.Count == 0) job.ReleaseReservation();
                        blocked ??= missing;
                        continue;
                    }
                }
                if (Advance(job, tools.GetValueOrDefault(), now)) return;
            }
            blocked ??= job.Blocked;
        }
        if (!Host) return;
        Stop();
        Report(blocked ?? assigned ?? "Нет активных заказов");
    }

    internal static Dictionary<int, int>? ReadItems(OrderListData order, out int size)
    {
        size = 0;
        var items = new Dictionary<int, int>();
        var lines = order.OrderItems;
        if (lines == null) return null;
        for (int i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (line == null || line.ProductID < 0 || line.ProductCount <= 0 ||
                line.ProductCount > int.MaxValue - size) return null;
            size += line.ProductCount;
            items[line.ProductID] = items.GetValueOrDefault(line.ProductID) + line.ProductCount;
        }
        return items.Count > 0 ? items : null;
    }

    private bool Advance(PickerBag job, PickTools tools, long now)
    {
        var sources = new PickSources(job);
        bool occupied = false, readingStock = false;
        PickerAction? action = null;
        string phase = "Ошибка проверки заказа";
        job.Blocked = null;
        void Walk(Vector3 point, string message, Courier? courier = null, bool fetch = false)
        {
            destination = point;
            walking = job;
            walkingTo = courier;
            fetchingBag = fetch;
            timeout = now + 45000;
            nextScan = now;
            occupied = true;
            Report(message);
        }
        bool Perform(PickerStep step)
        {
            readingStock = false;
            action = step.Action;
            if (!Host || (job.Blocked = job.Obstacle()) != null) return false;
            phase = "Ошибка проверки курьера";
            Courier? courier = null;
            if (step.Action == PickerAction.HandOff)
            {
                courier = FindCourier(job);
                if (!courier)
                {
                    if (job.FailedCouriers.Count != 0)
                    {
                        job.FailedCouriers.Clear();
                        job.RetryAfter = now + 30000;
                        job.Blocked = "Нет пути к курьеру";
                    }
                    else job.Blocked = EmployeeManager.Instance.ActiveCouriers.Count == 0
                        ? "Нужен курьер" : "Жду свободного курьера";
                    job.ReleaseReservation();
                    return false;
                }
            }
            phase = "Ошибка резерва заказа";
            if (!job.Reserve(now))
            {
                occupied = true;
                Report("Принимаю заказ");
                return false;
            }
            phase = "Ошибка подхода к пакету";
            if (job.BagPosition is Vector3 parked && (carrying != job ||
                StaffController.PickerHands is Vector3 current && !job.Nearby(current)))
            {
                carrying = null;
                if (!moveTo(Role, parked))
                {
                    Walk(parked, "Иду за пакетом", fetch: true);
                    return false;
                }
                if (StaffController.PickerHands is Vector3 hands && !job.Nearby(hands))
                {
                    job.Blocked = "Не удалось дойти до пакета";
                    job.ReleaseReservation();
                    return false;
                }
                carrying = job;
                work(Role, true);
            }
            if (step.Action == PickerAction.Pack)
            {
                phase = "Ошибка упаковки";
                job.Blocked = "Упаковка недоступна";
                return job.Seal(tools);
            }
            phase = "Ошибка маршрута";
            var point = courier ? courier!.transform.position :
                sources.Position(step.ProductId!.Value, step.Action);
            if (job.Progress.Count == 0) carrying = null;
            if (!moveTo(Role, point))
            {
                Walk(point, courier ? "Иду к курьеру" : step.Action == PickerAction.TakeFromShelf
                    ? "Иду к полке" : "Иду на склад", courier);
                return false;
            }
            if (!Host || (job.Blocked = job.Obstacle()) != null) return false;
            if (carrying == job) job.Carry(StaffController.PickerHands ?? point + Vector3.up, true);
            phase = courier ? "Ошибка передачи курьеру" : "Ошибка сбора в пакет";
            if (courier)
            {
                job.Blocked = "Курьер недоступен";
                return job.GiveTo(courier!, point);
            }
            bool taken = job.Take(sources, step, point, tools);
            if (!taken || sources.NativeStatus is not (null or OnlineOrderService.TakeProductStatus.Success))
                Diagnostic($"Picker order {job.Ticket.Id}, {action}, product {step.ProductId}, " +
                    $"bag {job.Progress.Count}/{tools.Capacity}, status {sources.NativeStatus?.ToString() ?? "none"}: " +
                    (taken ? "confirmed by stock and bag" : job.Blocked));
            return taken;
        }

        try
        {
            if ((job.Blocked = job.Obstacle()) != null)
            {
                if (job.Blocked == PickerBag.Releasing) return false;
                // RegisterWorking can complete asynchronously. Do not cancel
                // and re-register at every scan while the host awaits its echo.
                if (job.Blocked == PickerBag.Unconfirmed)
                {
                    if (job.AwaitingConfirmation(now))
                    {
                        job.Blocked = "Жду подтверждения резерва";
                        return false;
                    }
                    if (job.CanRetryHandoff)
                    {
                        // No native transfer was attempted. Keep the exact bag
                        // and recheck it before a fresh registration next scan.
                        job.ReleaseReservation(timedOut: true);
                        return false;
                    }
                }
                if (job.Progress.Count > 0) Retire(job);
                else
                {
                    job.ReleaseReservation(timedOut: job.Blocked == PickerBag.Unconfirmed);
                    job.RetryAfter = now + 3000;
                }
                return false;
            }
            phase = "Ошибка проверки запасов";
            readingStock = true;
            bool advanced = job.Progress.Advance(sources.Observe, Perform);
            readingStock = false;
            if (!Host) return false;
            phase = "Ошибка сохранения пакета";
            job.Park();
            if (advanced)
            {
                bool done = job.Progress.Order.Status == OnlineOrderStatus.HandedOff;
                carrying = done ? null : job;
                if (done) Retire(job);
                Report(done ? "Передал заказ курьеру" :
                    job.Progress.Order.Status == OnlineOrderStatus.Packed ? "Заказ упакован" :
                    action == PickerAction.TakeFromShelf ? $"С полки · собрано {job.Progress.Count} шт." :
                    action == PickerAction.TakeFromWarehouse ? $"Со склада · собрано {job.Progress.Count} шт." :
                    $"Собрано {job.Progress.Count} шт.");
                work(Role, !done);
                return true;
            }
            if (!occupied)
            {
                if (job.Progress.Shortage is { } need)
                {
                    if (sources.Skipped.TryGetValue(need.Product, out var reason))
                    {
                        // All alternatives together fall short. A new pass
                        // must be able to use a repaired or refilled slot.
                        job.FailedSources.Clear();
                        if (sources.Unreachable.Contains(need.Product)) job.FailedRoutes.Clear();
                        job.RetryAfter = now + 3000;
                        job.Blocked = reason;
                    }
                    else if (sources.Unreachable.Contains(need.Product))
                    {
                        // Every accessible combination was exhausted. Back off
                        // for this order only, then try the live layout again.
                        job.FailedRoutes.Clear();
                        job.RetryAfter = now + 30000;
                        job.Blocked = "Не удалось дойти до цели";
                    }
                    else job.Blocked = sources.Blocked.Contains(need.Product)
                        ? $"Товар №{need.Product} недоступен" : $"№{need.Product} ещё {need.Missing} шт.";
                }
                job.Blocked ??= "Жду обработки заказа";
                if (job.Progress.Count == 0) job.ReleaseReservation();
                if (job.Progress.Order.Status != OnlineOrderStatus.Waiting && job.RetryAfter <= now)
                    job.RetryAfter = now + 3000;
            }
            return occupied;
        }
        catch (Exception error)
        {
            // Observation failures can be retried. Never replay a native
            // mutation after an ambiguous exception, even in a new scan.
            job.Blocked = phase;
            if (readingStock && job.Progress.Order.Status != OnlineOrderStatus.Uncertain)
                job.RetryAfter = now + 3000;
            else
            {
                Retire(job);
                if (job.Progress.Count == 0 && !job.Ticket.Touched(roster.Ledger))
                    jobs.Remove(job.Ticket.Id);
            }
            Diagnostic($"Picker order {job.Ticket.Id}: {phase} ({error.GetType().Name}), " +
                $"action {action}, status {sources.NativeStatus?.ToString() ?? "none"}.");
            return false;
        }
    }

    private static Courier? FindCourier(PickerBag job)
    {
        var couriers = EmployeeManager.Instance.ActiveCouriers;
        for (int i = 0; i < couriers.Count; ++i)
        {
            var courier = couriers[i];
            if (!PickerBag.FreeCourier(courier)) continue;
            var point = courier.transform.position;
            if (!job.FailedCouriers.Exists(failed => Vector3.Distance(failed, point) <= .15f))
                return courier;
        }
        return null;
    }

    private void Retire(PickerBag job)
    {
        if (!Host) return;
        try { job.Retire(); }
        catch (Exception error) { Diagnostic($"Picker cleanup interrupted ({error.GetType().Name})."); }
    }

    private void Suspend()
    {
        active = false;
        status = null;
        walking = null;
        walkingTo = null;
        Stop();
        foreach (var pair in jobs)
        {
            if (pair.Value.Retired) continue;
            if (pair.Value.CanRetryHandoff)
            {
                pair.Value.ReleaseReservation();
                continue;
            }
            Retire(pair.Value);
            if (pair.Value.Progress.Count == 0) jobs.Remove(pair.Key);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (Host)
        {
            if (active) Suspend();
            if (PickRecovery.AwaitingEcho) PickRecovery.Cleanup(room, Authorized);
        }
        else foreach (var job in jobs.Values) job.Interrupt();
        jobs.Clear();
    }
}
