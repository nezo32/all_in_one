extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;
using unity::UnityEngine;

namespace AllInOne.Mod.Picking;

// Only the same, still-live label and package can replace a missing checkpoint
// after a host interruption. A restored save has its own authoritative history.
internal sealed record InterruptedSeal(IntPtr Bag, Vector3? Position, PickCheckpoint Checkpoint)
{
    public bool Matches(OrderListData order)
    {
        var items = PickingController.ReadItems(order, out _);
        if (items == null) return false;
        try
        {
            var bag = PickerBag.FindSealed(order, items, Checkpoint);
            return bag != null && bag.Pointer == Bag && PickerBag.AtPosition(bag, Position);
        }
        catch (InvalidOperationException) { return false; }
    }
}

// Reset runs after the host has been revoked. Only the next authorized host
// in this room may clean up our exact, locally issued registration tokens.
internal sealed record PickRecovery(ShopSession Room, int? Slot, string Worker, PickTicket Ticket,
    IntPtr Order, bool Touched, bool Confirmed, InterruptedSeal? Seal = null)
{
    private static readonly List<PickRecovery> Interrupted = new();
    private static readonly List<PickRecovery> Cancelled = new();
    public static bool Pending => Interrupted.Count > 0;
    public static bool AwaitingEcho => Cancelled.Count > 0;
    private bool unregisterSent;

    public void Remember(bool requested) => Interrupted.Add(requested ? this : this with { Worker = "" });

    public static int? CurrentSlot()
    {
        if (!SaveManager.HasInstance || !SaveManager.Instance.IsSaveFileLoaded) return null;
        var info = SaveManager.Instance.m_SlotInfo;
        return info != null && !info.IsCorrupt && info.SlotIndex >= 0 ? info.SlotIndex : null;
    }

    public void Cancel(Func<bool> canAct)
    {
        if (Worker.Length == 0 || Cancelled.Exists(entry => entry.Worker == Worker)) return;
        var token = this with { Touched = false, Seal = null };
        Cancelled.Add(token);
        if (token.TryRelease(canAct)) Cancelled.Remove(token);
    }

    public static bool Releasing(NetworkOrderManager network, ShopSession room, PickTicket ticket)
    {
        if (network.m_WorkInfo == null || !network.m_WorkInfo.TryGetValue(ticket.Id, out var workers) ||
            workers == null) return false;
        foreach (var entry in Cancelled)
            if (entry.Room == room && entry.Ticket == ticket && workers.Contains(entry.Worker)) return true;
        return false;
    }

    // An absent, unconfirmed token may still be in flight. It must not hold
    // up other orders or become a claim on a later ticket with the same ID.
    private bool TryRelease(Func<bool> canAct)
    {
        if (!canAct() || Room != PhotonAuthority.Current || !NetworkOrderManager.HasInstance) return false;
        var network = NetworkOrderManager.Instance;
        if (!Confirmed)
        {
            if (!OrderManager.HasInstance || !OrderManager.Instance.m_Initialized) return false;
            var currentSlot = CurrentSlot();
            if (Slot != null && currentSlot == null) return false;
            if (Slot != null && Slot != currentSlot) return true;
            var order = OrderManager.Instance.GetOrder(Ticket.Id);
            if (order == null) return false;
            // A new shop may have no save slot yet. In that case require the
            // actual object that registered, in addition to the complete ticket.
            if ((Slot == null && Order != order.Pointer) ||
                Ticket != new PickTicket(order.ID, order.OrderDay, order.OrderTime)) return true;
            if (order.IsExpired && !Present(network)) return true;
        }
        if (network.m_WorkInfo == null) return false;
        if (!Present(network)) return Confirmed || unregisterSent;
        if (unregisterSent) return false;
        if (!canAct() || network != NetworkOrderManager.Instance) return false;
        network.UnregisterWorking(Worker, Ticket.Id);
        unregisterSent = true;
        return !Present(network);
    }

    private bool Present(NetworkOrderManager network) => network.m_WorkInfo != null &&
        network.m_WorkInfo.TryGetValue(Ticket.Id, out var workers) && workers != null && workers.Contains(Worker);

    public static void Cleanup(ShopSession room, Func<bool> canAct)
    {
        if (!room.Active || !canAct()) return;
        for (int i = Cancelled.Count - 1; i >= 0; --i)
            if (Cancelled[i].Room != room || Cancelled[i].TryRelease(canAct)) Cancelled.RemoveAt(i);
    }

    public static bool Reconcile(ShopSession room, ShopLedger shop, Func<bool> canAct)
    {
        Interrupted.RemoveAll(entry => entry.Room != room);
        if (!Pending) return true;
        if (!NetworkOrderManager.HasInstance || !OrderManager.HasInstance) return false;
        var network = NetworkOrderManager.Instance;
        var orders = OrderManager.Instance;
        if (!orders.m_Initialized || orders.GeneratedOrderLists == null) return false;
        int? slot = CurrentSlot();
        for (int i = Interrupted.Count - 1; i >= 0; --i)
        {
            var entry = Interrupted[i];
            if (!canAct() || network != NetworkOrderManager.Instance || orders != OrderManager.Instance)
                return false;
            var ticket = entry.Ticket;
            var order = orders.GetOrder(ticket.Id);
            // Sync may recreate the native object or deliver it after the
            // registry. Quarantine the original ticket, never the numeric ID.
            // Only a confirmed slot switch proves this is a different shop.
            bool sameShop = entry.Slot == null || slot == null || entry.Slot == slot;
            if (sameShop && entry.Touched && (order == null ||
                (!order.IsExpired && ticket == new PickTicket(order.ID, order.OrderDay, order.OrderTime))))
            {
                var history = PickHistory.For(shop);
                if (!ticket.Touched(shop))
                {
                    if (entry.Slot != null && entry.Slot == slot && order?.Pointer == entry.Order &&
                        entry.Seal is { } seal && seal.Matches(order))
                        history.Record(ticket, seal.Checkpoint);
                    else ticket.Mark(shop);
                }
                else if (entry.Seal == null && history.Pending(ticket)?.Stage == PickStage.Sealed)
                    ticket.Mark(shop); // A receipt may have started after that save.
            }
            entry.Cancel(canAct);
            Interrupted.RemoveAt(i);
        }
        return canAct();
    }
}
