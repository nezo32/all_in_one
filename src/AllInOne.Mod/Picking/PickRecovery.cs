using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;

namespace AllInOne.Mod.Picking;

// Reset runs after the host has been revoked. Only the next authorized host
// in this room may clean up our exact, locally issued registration tokens.
internal readonly record struct PickRecovery(ShopSession Room, int? Slot, string Worker, PickTicket Ticket, bool Touched)
{
    private static readonly List<PickRecovery> Interrupted = new();
    public static bool Pending => Interrupted.Count > 0;

    public void Remember() => Interrupted.Add(this);

    public static int? CurrentSlot()
    {
        if (!SaveManager.HasInstance || !SaveManager.Instance.IsSaveFileLoaded) return null;
        var info = SaveManager.Instance.m_SlotInfo;
        return info != null && !info.IsCorrupt && info.SlotIndex >= 0 ? info.SlotIndex : null;
    }

    public static void ReleaseIfPresent(NetworkOrderManager network, string worker, int id)
    {
        if (network.m_WorkInfo != null && network.m_WorkInfo.TryGetValue(id, out var workers) &&
            workers != null && workers.Contains(worker))
            network.UnregisterWorking(worker, id);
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
            if (sameShop && entry.Touched && !ticket.Touched(shop) && (order == null ||
                (!order.IsExpired && ticket == new PickTicket(order.ID, order.OrderDay, order.OrderTime))))
                ticket.Mark(shop);
            ReleaseIfPresent(network, entry.Worker, ticket.Id);
            Interrupted.RemoveAt(i);
        }
        return canAct();
    }
}
