using System;

namespace AllInOne.Mod.Staff;

// A native transition has no return value. A thrown or delayed transition may
// still take effect. Don't submit any further debits until the shop is checked.
internal sealed class StaffFunds
{
    public bool Uncertain { get; private set; }

    public bool TryHire(Func<bool> spawn, Func<bool> charge, Action remove)
    {
        if (Uncertain) return false;
        bool confirmed = false;
        try
        {
            confirmed = spawn() && charge();
            return confirmed;
        }
        finally
        {
            if (!confirmed) remove();
        }
    }

    public static bool TryPrice(float price, out long cents)
    {
        cents = 0;
        if (!float.IsFinite(price) || price <= 0 || price >= int.MaxValue) return false;
        cents = (long)Math.Round(price * 100d, MidpointRounding.AwayFromZero);
        return cents > 0 && (float)(cents / 100d) == price;
    }

    public bool TryDebit(long cents, Func<float> balance, Action<float> withdraw)
    {
        if (Uncertain || cents <= 0) return false;
        float amount = (float)(cents / 100d);
        float before = balance();
        float expected = before - amount;
        if (!float.IsFinite(before) || before < amount || before <= expected ||
            Math.Abs(((double)before - expected) * 100d - cents) >= 0.5d) return false;
        Uncertain = true;
        withdraw(amount);
        float after = balance();
        if (!float.IsFinite(after) || after >= before ||
            Math.Abs(((double)before - after) * 100d - cents) >= 0.5d) return false;
        Uncertain = false;
        return true;
    }
}
