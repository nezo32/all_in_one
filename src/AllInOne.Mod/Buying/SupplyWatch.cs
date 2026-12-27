using System;
using AllInOne.Core.Employees;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.Buying;

// Scoped to the current shop, regardless of hiring or the daily budget.
// Off-thread requests invalidate a quote immediately, but Unity and the
// roster may only be accessed on the game thread.
internal sealed class SupplyWatch : IDisposable
{
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly EmployeeRoster roster;
    private readonly Func<bool> host;
    private long seen = StaffFunds.SupplyRevision;
    public long Version { get; private set; }
    public long Review => roster.SupplyReview;
    public bool Current => seen == StaffFunds.SupplyRevision;
    public event Action<float, bool>? Payment;

    public SupplyWatch(EmployeeRoster roster, Func<bool> host)
    {
        this.roster = roster;
        this.host = host;
        StaffFunds.SupplyPayment += Observe;
    }

    public void Change()
    {
        ++Version;
        roster.RequireSupplyReview();
    }

    public void Complete(long token)
    {
        if (Current && roster.TryCompleteSupply(token)) ++Version;
    }

    private void Observe(long revision, float amount, bool request)
    {
        if (Environment.CurrentManagedThreadId != thread) return;
        try
        {
            if (!host()) return;
            bool continuous = revision == seen + 1;
            seen = revision;
            Change();
            if (continuous) Payment?.Invoke(amount, request);
        }
        catch (Exception)
        {
            // Never interrupt a native payment. A failed observation cannot
            // count towards completion of the current checkout.
            Change();
        }
    }

    public void Flush()
    {
        long revision = StaffFunds.SupplyRevision;
        if (revision == seen || !host()) return;
        seen = revision;
        Change();
    }

    public void Dispose() => StaffFunds.SupplyPayment -= Observe;
}
