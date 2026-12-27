extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using Photon.Pun;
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
    private readonly Func<bool>? canAct;
    private readonly Dictionary<int, PickerBag> jobs = new();
    private readonly string worker = "aio-picker-" + Guid.NewGuid().ToString("N");
    private long nextScan, timeout;
    private PickerBag? walking;
    private Vector3 destination;
    private IntPtr room;
    private bool disposed, active, reported;

    public PickingController(EmployeeRoster roster, Func<EmployeeRole, Vector3, bool> moveTo,
        Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log,
        Func<bool>? canAct = null)
    {
        this.roster = roster;
        this.moveTo = moveTo;
        this.work = work;
        this.stop = stop;
        this.log = log;
        this.canAct = canAct;
    }

    private bool Host => PhotonAuthority.IsLocalMaster && (canAct == null || canAct());

    public static void Restore(EmployeeRoster roster, ShopState state) =>
        PickHistory.For(roster.Ledger).Restore(state);

    public static void Capture(EmployeeRoster roster, ShopState state) =>
        PickHistory.For(roster.Ledger).Capture(state);

    public static int? ReviewOrder(EmployeeRoster roster) => PickHistory.For(roster.Ledger).ReviewOrder;

    public void Update(SessionSnapshot snapshot)
    {
        if (disposed || !Host) return;
        if (room == IntPtr.Zero) room = PhotonNetwork.CurrentRoom.Pointer;
        if (room != PhotonNetwork.CurrentRoom.Pointer) return;
        if (!snapshot.Roster.PickerHired || !roster.IsHired(Role))
        {
            if (active) Suspend();
            if (OrderManager.HasInstance && Environment.TickCount64 >= nextScan)
            {
                nextScan = Environment.TickCount64 + 900;
                RefreshReview(OrderManager.Instance);
            }
            return;
        }
        active = true;
        long now = Environment.TickCount64;
        if (now < nextScan || Time.timeScale <= 0) return;
        try
        {
            if (walking != null)
            {
                if (now >= timeout)
                {
                    walking.RetryAfter = now + 30000;
                    if (walking.Progress.Count == 0) walking.ReleaseReservation();
                    stop(Role);
                }
                else if (!moveTo(Role, destination)) return;
                walking = null;
            }
            nextScan = now + 900;
            if (!OrderManager.HasInstance || !NetworkOrderManager.HasInstance || !CourierManager.HasInstance ||
                !EmployeeManager.HasInstance || !DisplayManager.HasInstance || !RackManager.HasInstance ||
                !DayCycleManager.HasInstance || DayCycleManager.Instance.EndOfDay) return;
            var manager = OrderManager.Instance;
            var interaction = manager.m_Interaction;
            if (!interaction || !interaction.m_NetworkOrderInteraction || interaction.m_MaxBagItemCount <= 0)
                return;
            Scan(manager, interaction, now);
            RefreshReview(manager);
            reported = false;
        }
        catch (Exception error)
        {
            nextScan = now + 3000;
            walking = null;
            stop(Role);
            if (!reported) log($"Picker scan interrupted ({error.GetType().Name}).");
            reported = true;
        }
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

    private void Scan(OrderManager manager, OnlineOrderInteraction interaction, long now)
    {
        foreach (var pair in jobs)
        {
            var current = manager.GetOrder(pair.Key);
            if (current != null && current.Pointer == pair.Value.Order.Pointer && !current.IsExpired &&
                pair.Value.Ticket == new PickTicket(current.ID, current.OrderDay, current.OrderTime)) continue;
            if (!pair.Value.Retired) Retire(pair.Value);
            jobs.Remove(pair.Key);
        }

        var orders = manager.GeneratedOrderLists;
        for (int i = 0; i < orders.Count; ++i)
        {
            var order = orders[i];
            if (order == null || order.IsExpired) continue;
            var items = order.OrderItems == null ? null : ReadItems(order, interaction.m_MaxBagItemCount);
            if (!jobs.TryGetValue(order.ID, out var job))
            {
                var ticket = new PickTicket(order.ID, order.OrderDay, order.OrderTime);
                if (items == null || !ticket.Valid) continue;
                OrderPaperBag? restored = null;
                if (ticket.Touched(roster.Ledger))
                {
                    var saved = PickHistory.For(roster.Ledger).Pending(ticket);
                    if (saved?.Stage != PickStage.Sealed || !manager.m_Initialized) continue;
                    try { restored = PickerBag.FindSealed(order, items, saved); }
                    catch (Exception error)
                    {
                        ticket.Mark(roster.Ledger);
                        log($"Picker bag unavailable ({error.GetType().Name}). Check order {order.ID}.");
                        continue;
                    }
                    if (!restored) continue;
                }
                else if (order.IsAttachedToBag) continue;
                job = new PickerBag(roster, worker, order, items, restored);
                jobs.Add(order.ID, job);
            }
            if (job.Retired || job.Order.Pointer != order.Pointer) continue;
            if (items == null || !job.Progress.Matches(items))
            {
                Retire(job);
                if (job.Progress.Count == 0) jobs.Remove(order.ID);
                continue;
            }
            if (job.RetryAfter <= now && Advance(job, interaction, now)) return;
        }
        stop(Role);
    }

    private static Dictionary<int, int>? ReadItems(OrderListData order, int capacity)
    {
        var items = new Dictionary<int, int>();
        var lines = order.OrderItems;
        for (int i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (line == null || line.ProductID < 0 || line.ProductCount <= 0 ||
                line.ProductCount > capacity) return null;
            capacity -= line.ProductCount;
            items[line.ProductID] = items.GetValueOrDefault(line.ProductID) + line.ProductCount;
        }
        return items.Count > 0 ? items : null;
    }

    private bool Advance(PickerBag job, OnlineOrderInteraction interaction, long now)
    {
        var sources = new PickSources();
        bool occupied = false;
        bool Perform(PickerStep step)
        {
            if (!Host || !job.Available()) return false;
            if (!job.Reserve())
            {
                occupied = true;
                return false;
            }
            if (step.Action == PickerAction.Pack) return job.Seal(interaction);
            var courier = step.Action == PickerAction.HandOff ? FreeCourier() : null;
            if (step.Action == PickerAction.HandOff && !courier) return false;
            var point = courier ? courier!.transform.position :
                sources.Position(step.ProductId!.Value, step.Action);
            if (!moveTo(Role, point))
            {
                destination = point;
                walking = job;
                timeout = now + 45000;
                nextScan = now;
                occupied = true;
                return false;
            }
            return courier ? job.GiveTo(courier!) : job.Take(sources, step, point, interaction);
        }

        try
        {
            if (!job.Available())
            {
                if (job.Progress.Count > 0) Retire(job);
                else
                {
                    job.ReleaseReservation();
                    job.RetryAfter = now + 3000;
                }
                return false;
            }
            bool advanced = job.Progress.Advance(sources.Observe, Perform);
            if (!Host) return false;
            job.Park();
            if (advanced)
            {
                bool done = job.Progress.Order.Status == OnlineOrderStatus.HandedOff;
                if (done) Retire(job);
                work(Role, !done);
                return true;
            }
            if (!occupied)
            {
                if (job.Progress.Count == 0) job.ReleaseReservation();
                if (job.Progress.Order.Status != OnlineOrderStatus.Waiting) job.RetryAfter = now + 3000;
            }
            return occupied;
        }
        catch (Exception error)
        {
            // A native call may have applied before throwing. Retain this order
            // as a tombstone, and continue serving other orders on later scans.
            Retire(job);
            log($"Picker order paused ({error.GetType().Name}). Check its bag, stock and courier.");
            return true;
        }
    }

    private static Courier? FreeCourier()
    {
        var couriers = EmployeeManager.Instance.ActiveCouriers;
        for (int i = 0; i < couriers.Count; ++i)
        {
            var courier = couriers[i];
            if (courier && courier.NetworkCourier && courier.IsWaitingAtStore &&
                courier.CanReceiveBag && courier.ParcelCount == 0) return courier;
        }
        return null;
    }

    private void Retire(PickerBag job)
    {
        if (!Host) return;
        try { job.Retire(); }
        catch (Exception error) { log($"Picker cleanup interrupted ({error.GetType().Name})."); }
    }

    private void Suspend()
    {
        active = false;
        walking = null;
        stop(Role);
        foreach (var pair in jobs)
        {
            if (pair.Value.Retired) continue;
            Retire(pair.Value);
            if (pair.Value.Progress.Count == 0) jobs.Remove(pair.Key);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (active && Host && room == PhotonNetwork.CurrentRoom.Pointer) Suspend();
        jobs.Clear();
    }
}
