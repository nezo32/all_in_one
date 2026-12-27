using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;

namespace AllInOne.Mod.Picking;

// Reset runs after the host has been revoked. Only the next authorized host
// in this room may clean up our exact, locally issued registration tokens.
internal readonly record struct PickRecovery(ShopSession Room, string Worker, PickTicket Ticket,
    IntPtr Order, bool Touched)
{
    private static readonly List<PickRecovery> Interrupted = new();
    public static bool Pending => Interrupted.Count > 0;

    public void Remember() => Interrupted.Add(this);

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
        for (int i = Interrupted.Count - 1; i >= 0; --i)
        {
            var entry = Interrupted[i];
            if (!canAct() || network != NetworkOrderManager.Instance || orders != OrderManager.Instance)
                return false;
            var ticket = entry.Ticket;
            var order = orders.GetOrder(ticket.Id);
            // A fresh ledger alone cannot prove that an interrupted
            // withdrawal on the still-live native order never happened.
            if (entry.Touched && order?.Pointer == entry.Order && !order.IsExpired &&
                ticket == new PickTicket(order.ID, order.OrderDay, order.OrderTime) && !ticket.Touched(shop))
                ticket.Mark(shop);
            ReleaseIfPresent(network, entry.Worker, ticket.Id);
            Interrupted.RemoveAt(i);
        }
        return canAct();
    }
}
