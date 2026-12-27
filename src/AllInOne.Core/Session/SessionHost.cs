using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Core.Session;

/// <summary>
/// The host is the sole writer of this shop's roster. Dispatch on the game thread.
/// changeEmployee(role, hire) must synchronously confirm the native action.
/// </summary>
public sealed class SessionHost
{
    private readonly object gate = new();
    private readonly Guid sessionId = Guid.NewGuid();
    private readonly EmployeeRoster roster;
    private readonly Func<EmployeeRole, bool, bool> changeEmployee;
    private readonly HashSet<(int Sender, Guid CommandId)> seen = new();
    private long version;
    private int orderLimit;
    private int unloadingLimit;
    private long dailyBudget;
    private long minimumBalance;

    public SessionHost(EmployeeRoster roster, Func<EmployeeRole, bool, bool> changeEmployee)
    {
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.changeEmployee = changeEmployee ?? throw new ArgumentNullException(nameof(changeEmployee));
    }

    public SessionSnapshot Snapshot()
    {
        lock (gate)
            return new(sessionId, version, orderLimit, unloadingLimit, dailyBudget, minimumBalance, roster.Snapshot());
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
                    bool changed = command.Action == SessionAction.Hire
                        ? roster.TryHire(role, id, () => changeEmployee(role, true))
                        : roster.TryFire(role, id, () => changeEmployee(role, false));
                    if (!changed) return CommandResult.Rejected;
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
