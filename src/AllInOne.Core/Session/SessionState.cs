using System;
using AllInOne.Core.Employees;

namespace AllInOne.Core.Session;

public enum SessionAction : byte
{
    SetOrderLimit = 1, SetUnloadingLimit = 2, SetDailyBudget = 3, SetMinimumBalance = 4,
    Hire = 5, Fire = 6
}

public enum CommandResult { Invalid, Applied, Conflict, Duplicate, Rejected, Busy }

/// <summary>Use a new ID for each intent. Retransmissions must preserve the entire command.</summary>
public readonly struct SessionCommand
{
    public Guid SessionId { get; }
    public long ExpectedVersion { get; }
    public Guid CommandId { get; }
    public SessionAction Action { get; }
    public long Value { get; }

    public SessionCommand(Guid sessionId, long expectedVersion, Guid commandId, SessionAction action, long value)
    {
        SessionId = sessionId;
        ExpectedVersion = expectedVersion;
        CommandId = commandId;
        Action = action;
        Value = value;
    }

    public bool IsValid => SessionId != Guid.Empty && ExpectedVersion >= 0 && CommandId != Guid.Empty &&
        Value >= 0 && (Action switch
        {
            SessionAction.SetOrderLimit or SessionAction.SetUnloadingLimit => Value <= int.MaxValue,
            SessionAction.SetDailyBudget or SessionAction.SetMinimumBalance => true,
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

    internal SessionSnapshot(Guid sessionId, long version, int orderLimit, int unloadingLimit,
        long dailyBudget, long minimumBalance, RosterSnapshot roster)
    {
        SessionId = sessionId;
        Version = version;
        OrderLimit = orderLimit;
        UnloadingLimit = unloadingLimit;
        DailyBudget = dailyBudget;
        MinimumBalance = minimumBalance;
        Roster = roster;
    }

    internal bool IsValid => SessionId != Guid.Empty && Version >= 0 && OrderLimit >= 0 &&
        UnloadingLimit >= 0 && DailyBudget >= 0 && MinimumBalance >= 0;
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
