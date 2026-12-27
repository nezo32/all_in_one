using System;
using System.Collections.Generic;
using System.Text;

namespace AllInOne.Core.Employees;

public enum EmployeeRole { Buyer, Picker }

// Keep financial history when rebuilding workers for the same live shop.
// Native calls are synchronous on the game thread. A missing confirmation
// must stop every source of employee spending, including a replacement worker.
public sealed class ShopLedger
{
    internal const int MaxEntries = 65536, MaxIdBytes = 256;
    // Leave 3 MiB of the 8 MiB checkpoint for the maximum picker payload,
    // tickets, rack keys, framing and checksum. Never prune a paid invoice.
    private const int HistoryBudget = 5 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private int historyBytes;
    internal int? Day { get; set; }
    internal long Spent { get; set; }
    internal bool Applying { get; set; }
    // Manual purchases belong to the shop, even with no buyer on staff.
    internal long SupplyRevision { get; set; }
    internal bool SupplyPending { get; set; }
    internal readonly HashSet<string> Placed = new(StringComparer.Ordinal);
    internal readonly int?[] Payroll = new int?[2];
    private readonly HashSet<string> invoices = new(StringComparer.Ordinal);
    internal IEnumerable<string> Invoices => invoices;
    private bool checking;
    public bool Uncertain { get; private set; }
    // Nested saves must see Uncertain during a debit, but peers must only
    // see a lasting block once the native call has actually returned.
    public bool PaymentBlocked => Uncertain && !checking;
    // Procurement generates 32 ASCII digits per order, recorded in both sets.
    public bool HistoryFull => Placed.Count >= MaxEntries || invoices.Count >= MaxEntries ||
        historyBytes > HistoryBudget - 2 * (sizeof(ushort) + 32);

    public ShopLedger() { }

    internal ShopLedger(int? day, long spent, bool uncertain, IEnumerable<string> placed,
        IEnumerable<string> paidInvoices)
    {
        if (day < 0 || spent < 0 || (day == null && spent != 0)) throw new ArgumentException("Invalid daily spending.");
        Day = day;
        Spent = spent;
        Uncertain = uncertain;
        Placed.UnionWith(placed);
        invoices.UnionWith(paidInvoices);
        foreach (var id in Placed) historyBytes += IdSize(id);
        foreach (var id in invoices) historyBytes += IdSize(id);
    }

    private static int IdSize(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxIdBytes) return 0;
        try
        {
            int bytes = Utf8.GetByteCount(id);
            return bytes <= MaxIdBytes ? sizeof(ushort) + bytes : 0;
        }
        catch (EncoderFallbackException) { return 0; }
    }

    internal bool TryPlace(string id, Func<bool> submit)
    {
        int size = IdSize(id);
        if (checking || SupplyPending || size == 0 || HistoryFull || historyBytes > HistoryBudget - 2 * size ||
            Placed.Contains(id) || invoices.Contains(id)) return false;
        // Reserve the order while the synchronous callback records its invoice.
        historyBytes += size;
        bool placed = false;
        try
        {
            if (!submit()) return false;
            placed = Placed.Add(id);
            return placed;
        }
        finally { if (!placed) historyBytes -= size; }
    }

    public bool TryCharge(Func<bool> prepare, Func<bool> commit, string? invoice = null)
    {
        if (checking || Uncertain) return false;
        int size = invoice == null ? 0 : IdSize(invoice);
        if (invoice != null && (SupplyPending || size == 0 || invoices.Count >= MaxEntries ||
            historyBytes > HistoryBudget - size || invoices.Contains(invoice))) return false;
        checking = true;
        try
        {
            // A balance read may re-enter the supply hooks. Payroll and hiring
            // have no purchase invoice and remain independent of manual orders.
            long revision = SupplyRevision;
            if (!prepare() || (invoice != null && SupplyRevision != revision)) return false;
            Uncertain = true;
            if (!commit()) return false;
            if (invoice != null)
            {
                invoices.Add(invoice);
                historyBytes += size;
            }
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
    // Count successful hires even if the same position is vacant again at save completion.
    internal long HireRevision { get; private set; }
    public long SupplyReview => Ledger.SupplyPending ? Ledger.SupplyRevision : 0;

    // The host observes supply changes on the game thread. Count both edges:
    // a completed purchase may otherwise disappear between two save callbacks.
    private void ChangeSupply(bool pending)
    {
        Ledger.SupplyRevision = Ledger.SupplyRevision == long.MaxValue ? 1 : Ledger.SupplyRevision + 1;
        Ledger.SupplyPending = pending;
    }

    public void RequireSupplyReview() => ChangeSupply(true);

    public bool TryCompleteSupply(long expected)
    {
        if (expected <= 0 || expected != SupplyReview) return false;
        ChangeSupply(false);
        return true;
    }

    public EmployeeRoster() : this(new ShopLedger()) { }
    public EmployeeRoster(ShopLedger ledger) =>
        Ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));

    // Loading a position is not a hire. Paid periods survive dismissal as well.
    internal EmployeeRoster(ShopLedger ledger, RosterSnapshot saved) : this(ledger)
    {
        buyer.Hired = saved.BuyerHired;
        picker.Hired = saved.PickerHired;
        ledger.Payroll[(int)EmployeeRole.Buyer] = saved.BuyerPaidPeriod;
        ledger.Payroll[(int)EmployeeRole.Picker] = saved.PickerPaidPeriod;
    }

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
        if (hire) HireRevision++;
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
