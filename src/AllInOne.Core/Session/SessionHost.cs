using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;

namespace AllInOne.Core.Session;

/// <summary>
/// The host is the sole writer of this shop's roster. Dispatch on the game thread.
/// changeEmployee must synchronously confirm the native action and its terms.
/// </summary>
public sealed class SessionHost
{
    private readonly object gate = new();
    private readonly Guid sessionId = Guid.NewGuid();
    private readonly EmployeeRoster roster;
    private readonly Func<SessionCommand, CommandResult> changeEmployee;
    private readonly HashSet<(int Sender, Guid CommandId)> seen = new();
    private long version;
    private int orderLimit;
    private int unloadingLimit;
    private long dailyBudget;
    private long minimumBalance;
    private bool paymentBlocked;

    public SessionHost(EmployeeRoster roster, Func<EmployeeRole, bool, bool> changeEmployee)
        : this(roster, Adapt(changeEmployee)) { }

    public SessionHost(EmployeeRoster roster, Func<SessionCommand, CommandResult> changeEmployee)
    {
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.changeEmployee = changeEmployee ?? throw new ArgumentNullException(nameof(changeEmployee));
        paymentBlocked = roster.Ledger.PaymentBlocked;
    }

    private static Func<SessionCommand, CommandResult> Adapt(Func<EmployeeRole, bool, bool> changeEmployee)
    {
        if (changeEmployee == null) throw new ArgumentNullException(nameof(changeEmployee));
        return command => changeEmployee((EmployeeRole)command.Value, command.Action == SessionAction.Hire)
            ? CommandResult.Applied : CommandResult.Rejected;
    }

    public EmployeeRoster Roster => roster;

    // A loaded shop gets a new network identity, never the previous room's command history.
    public static SessionHost Restore(ShopState? saved, Func<EmployeeRole, bool, bool> changeEmployee) =>
        Restore(saved, Adapt(changeEmployee));

    public static SessionHost Restore(ShopState? saved, Func<SessionCommand, CommandResult> changeEmployee)
    {
        if (saved == null) return new SessionHost(new EmployeeRoster(), changeEmployee);
        if (saved.OrderLimit < 0 || saved.UnloadingLimit < 0 || saved.DailyBudget < 0 || saved.MinimumBalance < 0)
            throw new ArgumentException("Invalid shop settings.", nameof(saved));
        var ledger = new ShopLedger(saved.Day, saved.Spent, saved.Uncertain, saved.Placed, saved.Invoices);
        return new SessionHost(new EmployeeRoster(ledger, saved.Roster), changeEmployee)
        {
            orderLimit = saved.OrderLimit,
            unloadingLimit = saved.UnloadingLimit,
            dailyBudget = saved.DailyBudget,
            minimumBalance = saved.MinimumBalance
        };
    }

    public void Capture(ShopState state)
    {
        if (state == null) throw new ArgumentNullException(nameof(state));
        lock (gate)
        {
            state.OrderLimit = orderLimit;
            state.UnloadingLimit = unloadingLimit;
            state.DailyBudget = dailyBudget;
            state.MinimumBalance = minimumBalance;
            state.Roster = roster.Snapshot();
            var ledger = roster.Ledger;
            state.Day = ledger.Day;
            state.Spent = ledger.Spent;
            // TryCharge raises this before delivery or a debit, even for a nested save.
            state.Uncertain = ledger.Uncertain;
            state.Placed.Clear();
            state.Placed.UnionWith(ledger.Placed);
            state.Invoices.Clear();
            state.Invoices.UnionWith(ledger.Invoices);
        }
    }

    public SessionSnapshot Snapshot()
    {
        lock (gate)
        {
            SyncPaymentBlock();
            return new(sessionId, version, orderLimit, unloadingLimit, dailyBudget, minimumBalance, roster.Snapshot(),
                paymentBlocked);
        }
    }

    // A failed debit is a shop change even if no employee was added.
    // Payroll and automatic purchases also use the same ledger.
    private void SyncPaymentBlock()
    {
        if (paymentBlocked || !roster.Ledger.PaymentBlocked) return;
        paymentBlocked = true;
        if (version < long.MaxValue) version++;
    }

    /// <summary>sender comes from the transport, including for the host's own commands.</summary>
    public CommandResult Apply(int sender, SessionCommand command)
    {
        if (sender <= 0 || command.SessionId != sessionId || !command.IsValid) return CommandResult.Invalid;
        lock (gate)
        {
            // Native callbacks may re-enter through Unity hooks on the same thread.
            if (roster.Applying) return CommandResult.Busy;
            if (!seen.Add((sender, command.CommandId))) return CommandResult.Duplicate;
            SyncPaymentBlock();
            if (command.ExpectedVersion != version) return CommandResult.Conflict;
            if (version == long.MaxValue) return CommandResult.Rejected;

            switch (command.Action)
            {
                case SessionAction.SetOrderLimit:
                    orderLimit = (int)command.Value;
                    break;
                case SessionAction.SetUnloadingLimit:
                    unloadingLimit = (int)command.Value;
                    break;
                case SessionAction.SetDailyBudget:
                    dailyBudget = command.Value;
                    break;
                case SessionAction.SetMinimumBalance:
                    minimumBalance = command.Value;
                    break;
                case SessionAction.Hire:
                case SessionAction.Fire:
                    var role = (EmployeeRole)command.Value;
                    var id = FormattableString.Invariant($"{sessionId:N}:{sender}:{command.CommandId:N}");
                    bool hire = command.Action == SessionAction.Hire;
                    if (hire && paymentBlocked) return CommandResult.PaymentBlocked;
                    var result = CommandResult.Rejected;
                    bool Change() => (result = changeEmployee(command)) == CommandResult.Applied;
                    bool changed = hire ? roster.TryHire(role, id, Change) : roster.TryFire(role, id, Change);
                    if (!changed)
                    {
                        SyncPaymentBlock();
                        return hire && paymentBlocked ? CommandResult.PaymentBlocked : result;
                    }
                    break;
                default:
                    return CommandResult.Invalid;
            }
            version++;
            return CommandResult.Applied;
        }
    }

    // Only the host's payroll hook may supply the period, wage and debit.
    public bool TryPay(EmployeeRole role, int period, long wage, Func<long, bool> debit)
    {
        lock (gate)
        {
            if (version == long.MaxValue || !roster.TryPay(role, period, wage, debit)) return false;
            version++;
            return true;
        }
    }
}
