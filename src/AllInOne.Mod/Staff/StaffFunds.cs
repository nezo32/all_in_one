using System;
using System.Threading;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Staff;

// A native transition has no return value. A thrown or delayed transition may
// still take effect. Don't submit any further debits until the shop is checked.
internal sealed class StaffFunds
{
    private readonly ShopLedger ledger;
    private bool hiring;
    public bool Uncertain => ledger.Uncertain;

    public StaffFunds(ShopLedger ledger) => this.ledger = ledger;

    public bool TryHire(Func<bool> spawn, Func<bool> charge, Action remove)
    {
        if (hiring || Uncertain) return false;
        hiring = true;
        bool confirmed = false;
        try
        {
            confirmed = spawn() && charge();
            return confirmed;
        }
        finally
        {
            try { if (!confirmed) remove(); }
            finally { hiring = false; }
        }
    }

    public static bool TryPrice(float price, out long cents)
    {
        cents = 0;
        if (!float.IsFinite(price) || price <= 0 || price >= int.MaxValue) return false;
        cents = (long)Math.Round(price * 100d, MidpointRounding.AwayFromZero);
        return cents > 0 && (float)(cents / 100d) == price;
    }

    // Harmony observes requests during the synchronous call, even when their
    // effect on Money is deferred. An unchanged balance alone is not permission
    // to issue another debit. Signal manual supply before its native effect,
    // including when the next callback is a save rather than an Update.
    [ThreadStatic] private static Payment? current;
    private static long supplyRevision;
    public static long SupplyRevision => Interlocked.Read(ref supplyRevision);
    public static event Action<long, float, bool>? SupplyPayment;
    private sealed class Payment
    {
        public float Amount;
        public bool Supply;
        public int Transitions, Requests;
        public bool Mismatch;
        public Action<string>? Trace;
    }

    public static void Observe(float delta, bool staff, bool supply, bool request = false)
    {
        var payment = current;
        if (payment == null)
        {
            if (supply && delta < 0)
            {
                long revision = Interlocked.Increment(ref supplyRevision);
                SupplyPayment?.Invoke(revision, -delta, request);
            }
            return;
        }
        if (request)
        {
            if (payment.Transitions != 1) payment.Mismatch = true;
            payment.Requests++;
        }
        else payment.Transitions++;
        if (delta != -payment.Amount || !(payment.Supply ? supply : staff)) payment.Mismatch = true;
        payment.Trace?.Invoke(request ? "request" : "transition");
    }

    public static long Cents(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        return checked((long)Math.Round(value * 100d, MidpointRounding.AwayFromZero));
    }

    public static bool CanDebit(long cents, long reserve, float before)
    {
        if (cents <= 0 || reserve < 0 || !float.IsFinite(before) || before >= long.MaxValue / 100d) return false;
        float amount = (float)(cents / 100d);
        float expected = before - amount;
        if (before < amount || before <= expected ||
            Math.Abs(((double)before - expected) * 100d - cents) >= 0.5d) return false;
        return Cents(amount) == cents && Cents(expected) >= reserve &&
            Cents(before) - Cents(expected) == cents;
    }

    public bool TryDebit(long cents, Func<float> balance, Action<float> withdraw,
        string? invoice = null, long reserve = 0, float? quoted = null, Func<bool>? deliver = null,
        Action<string>? trace = null)
    {
        if (current != null || cents <= 0 || reserve < 0) return false;
        float amount = (float)(cents / 100d);
        float before = 0, expected = 0;
        bool Prepare()
        {
            before = balance();
            expected = before - amount;
            return (!quoted.HasValue || quoted.Value == before) && CanDebit(cents, reserve, before);
        }
        bool Commit()
        {
            long revision = SupplyRevision;
            var payment = current = new Payment { Amount = amount, Supply = deliver != null, Trace = trace };
            try
            {
                if (deliver != null && !deliver()) return false;
                if (payment.Transitions == 0 && payment.Requests == 0)
                {
                    if (balance() != before || payment.Transitions != 0 || payment.Requests != 0 ||
                        (deliver != null && SupplyRevision != revision)) return false;
                    trace?.Invoke("issuing debit");
                    withdraw(amount);
                }
                float after = balance();
                bool confirmed = payment.Transitions == 1 && payment.Requests <= 1 && !payment.Mismatch &&
                    (deliver == null || SupplyRevision == revision) &&
                    (after == expected || after == (float)(Cents(expected) / 100d)) &&
                    Cents(after) == Cents(expected);
                trace?.Invoke(confirmed ? "balance verified" : "unconfirmed debit");
                return confirmed;
            }
            finally { current = null; }
        }
        return ledger.TryCharge(Prepare, Commit, invoice);
    }
}
