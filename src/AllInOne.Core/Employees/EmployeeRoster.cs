using System;
using System.Collections.Generic;

namespace AllInOne.Core.Employees;

public enum EmployeeRole { Buyer, Picker }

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
    private sealed class Position
    {
        public bool Hired;
        public int? PaidPeriod;
    }

    private readonly Position buyer = new();
    private readonly Position picker = new();
    private readonly HashSet<string> commands = new(StringComparer.Ordinal);
    internal bool Applying { get; private set; }

    private Position Get(EmployeeRole role) => role switch
    {
        EmployeeRole.Buyer => buyer,
        EmployeeRole.Picker => picker,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public bool IsHired(EmployeeRole role) => Get(role).Hired;

    public RosterSnapshot Snapshot() =>
        new(buyer.Hired, picker.Hired, buyer.PaidPeriod, picker.PaidPeriod);

    public bool TryHire(EmployeeRole role, string commandId, Func<bool>? apply = null) =>
        Change(role, commandId, true, apply);

    public bool TryFire(EmployeeRole role, string commandId, Func<bool>? apply = null) =>
        Change(role, commandId, false, apply);

    private bool Change(EmployeeRole role, string commandId, bool hire, Func<bool>? apply)
    {
        var position = Get(role);
        if (string.IsNullOrWhiteSpace(commandId)) throw new ArgumentException(nameof(commandId));
        if (Applying || !commands.Add(commandId) || position.Hired == hire) return false;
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
        if (!position.Hired || position.PaidPeriod >= period || !Confirm(() => debit(wage))) return false;
        position.PaidPeriod = period;
        return true;
    }

    // Unity hooks may fire recursively inside the native action.
    internal bool Confirm(Func<bool> apply)
    {
        if (Applying) return false;
        Applying = true;
        try { return apply(); }
        finally { Applying = false; }
    }
}
