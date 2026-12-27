using System;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Picking;

// Native order objects can be replaced during sync. A new worker in the same
// loaded shop must not refill a second bag for an already touched order.
internal readonly record struct PickTicket(int Id, int Day, float Time)
{
    public bool Valid => Day >= 0 && float.IsFinite(Time);
    public bool Touched(ShopLedger shop) => PickHistory.For(shop).Touched(this);
    public void Mark(ShopLedger shop) => PickHistory.For(shop).Mark(this);
}

internal sealed class PickReservation
{
    private const int InitialWait = 5000;
    private int wait = InitialWait;
    private long? requestedAt;
    public bool Requested => requestedAt.HasValue;

    public bool Available(bool claimed, bool offline, Func<bool> soleWorker) =>
        !claimed && (!requestedAt.HasValue || offline || soleWorker());

    public bool AwaitingConfirmation(long now) => requestedAt is long sent && now - sent < wait;

    // A send is not a confirmation. Wait at least one scan and require the
    // host's working set to contain exactly this worker before taking stock.
    public bool Reserve(Action register, long now = 0)
    {
        if (requestedAt.HasValue) return true;
        requestedAt = now;
        register();
        return false;
    }

    public bool Release(bool timedOut = false)
    {
        if (!requestedAt.HasValue) return false;
        requestedAt = null;
        // If *every* echo takes a little over five seconds, cancelling at
        // the same deadline on each attempt would starve this order forever.
        wait = timedOut ? Math.Min(wait * 2, 60000) : InitialWait;
        return true;
    }
}

internal sealed class BagHandover
{
    public bool Started { get; private set; }

    public void Receive(Action clearHolder, Func<bool> unheld, Action drop, Func<bool> receive)
    {
        if (Started) throw new InvalidOperationException("Handover already attempted");
        try { clearHolder(); }
        catch
        {
            // The local release can succeed even if its broadcast fails.
            if (unheld()) drop();
            throw;
        }
        if (!unheld()) throw new InvalidOperationException("Bag still held");

        // ReceiveBag may stow or drop the parcel even on rejection or exception.
        Started = true;
        if (!receive()) throw new InvalidOperationException("Courier rejected handover");
    }
}

internal static class RackTransfer
{
    // Stage in the private bag first. Undo only a verified append and only
    // when no removal was attempted or the physical stock is unchanged.
    public static bool TakeOne(int before, Func<int> count, Action add, Func<bool> staged,
        Action undo, Action withdraw, Action synchronize, Func<bool>? unchanged = null)
    {
        bool attempted = false;
        int after = before;
        try
        {
            add();
            if (!staged())
            {
                if (unchanged?.Invoke() == true) return false;
                throw new InvalidOperationException("Bag append unconfirmed");
            }
            if (count() != before) return false;
            attempted = true;
            withdraw();
        }
        finally
        {
            if (attempted) after = count();
            if (after == before)
            {
                if (staged()) undo();
            }
            else
            {
                // Even a throwing native withdrawal can have moved the unit.
                synchronize();
            }
        }
        if (after == before) return false;
        if (after != before - 1 || !staged()) throw new InvalidOperationException("Rack transfer delta");
        return true;
    }
}
