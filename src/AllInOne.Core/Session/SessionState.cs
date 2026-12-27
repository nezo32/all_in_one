using System;
using AllInOne.Core.Employees;

namespace AllInOne.Core.Session;

public enum SessionAction : byte
{
    SetOrderLimit = 1, SetUnloadingLimit = 2, SetDailyBudget = 3, SetMinimumBalance = 4,
    Hire = 5, Fire = 6, ConfirmSupply = 7
}

public enum CommandResult
{
    Invalid, Applied, Conflict, Duplicate, Rejected, Busy, TermsChanged, StaffUnavailable, InsufficientFunds,
    PaymentBlocked
}

/// <summary>Use a new ID for each intent. Retransmissions must preserve the entire command.</summary>
public readonly struct SessionCommand
{
    public Guid SessionId { get; }
    public long ExpectedVersion { get; }
    public Guid CommandId { get; }
    public SessionAction Action { get; }
    public long Value { get; }
    public long HiringCost { get; }
    public long DailyWage { get; }

    public SessionCommand(Guid sessionId, long expectedVersion, Guid commandId, SessionAction action, long value,
        long hiringCost = 0, long dailyWage = 0)
    {
        SessionId = sessionId;
        ExpectedVersion = expectedVersion;
        CommandId = commandId;
        Action = action;
        Value = value;
        HiringCost = hiringCost;
        DailyWage = dailyWage;
    }

    public bool IsValid => SessionId != Guid.Empty && ExpectedVersion >= 0 && CommandId != Guid.Empty &&
        (Action == SessionAction.Hire ? HiringCost > 0 && DailyWage > 0 : HiringCost == 0 && DailyWage == 0) &&
        Value >= 0 && (Action switch
        {
            SessionAction.SetOrderLimit or SessionAction.SetUnloadingLimit => Value <= int.MaxValue,
            SessionAction.SetDailyBudget or SessionAction.SetMinimumBalance => true,
            SessionAction.ConfirmSupply => Value > 0,
            SessionAction.Hire or SessionAction.Fire => Value == (long)EmployeeRole.Buyer ||
                                                        Value == (long)EmployeeRole.Picker,
            _ => false
        });
}

/// <summary>Complete mod settings and staffing state. Limits of zero are disabled. Money is in minor units.</summary>
public readonly struct SessionSnapshot
{
    public Guid SessionId { get; }
    public long Version { get; }
    public int OrderLimit { get; }
    public int UnloadingLimit { get; }
    public long DailyBudget { get; }
    public long MinimumBalance { get; }
    public RosterSnapshot Roster { get; }
    public bool PaymentBlocked { get; }
    public long SupplyReview { get; }

    internal SessionSnapshot(Guid sessionId, long version, int orderLimit, int unloadingLimit,
        long dailyBudget, long minimumBalance, RosterSnapshot roster, bool paymentBlocked = false,
        long supplyReview = 0)
    {
        SessionId = sessionId;
        Version = version;
        OrderLimit = orderLimit;
        UnloadingLimit = unloadingLimit;
        DailyBudget = dailyBudget;
        MinimumBalance = minimumBalance;
        Roster = roster;
        PaymentBlocked = paymentBlocked;
        SupplyReview = supplyReview;
    }

    internal bool IsValid => SessionId != Guid.Empty && Version >= 0 && OrderLimit >= 0 &&
        UnloadingLimit >= 0 && DailyBudget >= 0 && MinimumBalance >= 0 && SupplyReview >= 0;
}

/// <summary>One replica per room and authority. Discard on room change or master migration.</summary>
public sealed class SessionReplica
{
    private int authority;
    public SessionSnapshot? Current { get; private set; }

    public bool TryAccept(int sender, int master, SessionSnapshot snapshot)
    {
        if (sender <= 0 || sender != master || !snapshot.IsValid) return false;
        if (Current is SessionSnapshot current &&
            (sender != authority || snapshot.SessionId != current.SessionId || snapshot.Version <= current.Version))
            return false;
        authority = sender;
        Current = snapshot;
        return true;
    }
}
