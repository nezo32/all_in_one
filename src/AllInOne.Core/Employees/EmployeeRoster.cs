using System;
using System.Collections.Generic;

namespace AllInOne.Core.Employees;

public enum EmployeeRole { Buyer, Picker }

// Keep financial history when rebuilding workers for the same live shop.
// Native calls are synchronous on the game thread. A missing confirmation
// must stop every source of employee spending, including a replacement worker.
public sealed class ShopLedger
{
    internal int? Day { get; set; }
    internal long Spent { get; set; }
    internal bool Applying { get; set; }
    internal readonly HashSet<string> Placed = new(StringComparer.Ordinal);
    internal readonly int?[] Payroll = new int?[2];
    private readonly HashSet<string> invoices = new(StringComparer.Ordinal);
    private bool checking;
    public bool Uncertain { get; private set; }

    public bool TryCharge(Func<bool> prepare, Func<bool> commit, string? invoice = null)
    {
        if (checking || Uncertain || (invoice != null && invoices.Contains(invoice))) return false;
        checking = true;
        try
        {
            if (!prepare()) return false;
            Uncertain = true;
            if (!commit()) return false;
            if (invoice != null) invoices.Add(invoice);
            Uncertain = false;
            return true;
        }
        finally { checking = false; }
    }
}

public readonly struct RosterSnapshot
{
    public bool BuyerHired { get; }
    public bool PickerHired { get; }
    public int? BuyerPaidPeriod { get; }
    public int? PickerPaidPeriod { get; }

    public RosterSnapshot(bool buyerHired, bool pickerHired, int? buyerPaidPeriod, int? pickerPaidPeriod)
    {
        if (buyerPaidPeriod < 0) throw new ArgumentOutOfRangeException(nameof(buyerPaidPeriod));
        if (pickerPaidPeriod < 0) throw new ArgumentOutOfRangeException(nameof(pickerPaidPeriod));
        BuyerHired = buyerHired;
        PickerHired = pickerHired;
        BuyerPaidPeriod = buyerPaidPeriod;
        PickerPaidPeriod = pickerPaidPeriod;
    }
}

/// <summary>Owned by one shop. The host serializes commands and confirms game actions synchronously.</summary>
public sealed class EmployeeRoster
{
    private sealed class Position { public bool Hired; }

    public ShopLedger Ledger { get; }
    public EmployeeRoster() : this(new ShopLedger()) { }
    public EmployeeRoster(ShopLedger ledger) =>
        Ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));

    private readonly Position buyer = new();
    private readonly Position picker = new();
    private readonly HashSet<string> commands = new(StringComparer.Ordinal);
    internal bool Applying => Ledger.Applying;

    private Position Get(EmployeeRole role) => role switch
    {
        EmployeeRole.Buyer => buyer,
        EmployeeRole.Picker => picker,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public bool IsHired(EmployeeRole role) => Get(role).Hired;

    public RosterSnapshot Snapshot() =>
        new(buyer.Hired, picker.Hired, Ledger.Payroll[(int)EmployeeRole.Buyer], Ledger.Payroll[(int)EmployeeRole.Picker]);

    public bool TryHire(EmployeeRole role, string commandId, Func<bool>? apply = null) =>
        Change(role, commandId, true, apply);

    public bool TryFire(EmployeeRole role, string commandId, Func<bool>? apply = null) =>
        Change(role, commandId, false, apply);

    private bool Change(EmployeeRole role, string commandId, bool hire, Func<bool>? apply)
    {
        var position = Get(role);
        if (string.IsNullOrWhiteSpace(commandId)) throw new ArgumentException(nameof(commandId));
        if (Applying || (hire && Ledger.Uncertain) || !commands.Add(commandId) || position.Hired == hire) return false;
        if (apply != null && !Confirm(apply)) return false;
        position.Hired = hire;
        return true;
    }

    // Keep the paid period across dismissal so rehiring cannot double-charge a payroll event.
    public bool TryPay(EmployeeRole role, int period, long wage, Func<long, bool> debit)
    {
        if (period < 0) throw new ArgumentOutOfRangeException(nameof(period));
        if (wage < 0) throw new ArgumentOutOfRangeException(nameof(wage));
        if (debit == null) throw new ArgumentNullException(nameof(debit));
        var position = Get(role);
        if (Ledger.Uncertain || !position.Hired || Ledger.Payroll[(int)role] >= period ||
            !Confirm(() => debit(wage))) return false;
        Ledger.Payroll[(int)role] = period;
        return true;
    }

    // Unity hooks may fire recursively inside the native action.
    internal bool Confirm(Func<bool> apply)
    {
        if (Applying) return false;
        Ledger.Applying = true;
        try { return apply(); }
        finally { Ledger.Applying = false; }
    }
}
