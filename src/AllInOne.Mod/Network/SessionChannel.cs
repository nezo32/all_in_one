using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;

namespace AllInOne.Mod.Network;

/// <summary>Single game-thread queue for the master's own commands and PUN events.</summary>
internal abstract class SessionChannel
{
    private const int BroadcastInterval = 15000, ReplicaLifetime = 3 * BroadcastInterval;
    private readonly Func<SessionHost> createHost;
    private readonly Func<(int Order, int Unloading, long Budget, long Minimum)> defaults;
    private readonly Func<long> clock;
    private readonly Queue<(int Sender, byte[] Data)> inbox = new();
    private readonly Dictionary<int, int> received = new();
    private SessionReplica replica = new();
    private int local, master;
    private long windowEnd, deadline, nextRead, nextBroadcast, validUntil, readExpires;
    private Guid? read;
    private SessionCommand? pending;

    protected SessionChannel(Func<SessionHost> createHost,
        Func<(int Order, int Unloading, long Budget, long Minimum)> defaults, Func<long> clock)
    {
        this.createHost = createHost;
        this.defaults = defaults;
        this.clock = clock;
    }

    public SessionSnapshot? Current => replica.Current;
    public bool HasFreshSnapshot => Connected && Current.HasValue &&
        (IsHost || (!Refreshing && clock() < validUntil));
    public SessionHost? Host { get; private set; }
    public bool IsHost => Host != null;
    public Guid? Pending => pending?.CommandId;
    public bool Refreshing => read.HasValue;
    public event Action<SessionSnapshot>? Changed;
    public event Action? Reset;
    public event Action<Guid, CommandResult, long>? Completed;
    public event Action<Guid>? Uncertain;

    // Zero targets all other actors. Nonzero targets exactly one actor.
    protected abstract bool Send(int target, byte[] data);
    protected abstract bool IsMember(int actor);
    protected virtual bool Connected => true;
    protected long Now => clock();

    protected void Enter(int self, int authority)
    {
        local = self;
        master = authority;
        if (local != master)
        {
            Refresh();
            return;
        }

        Host = createHost();
        var settings = defaults();
        Seed(SessionAction.SetOrderLimit, settings.Order);
        Seed(SessionAction.SetUnloadingLimit, settings.Unloading);
        Seed(SessionAction.SetDailyBudget, settings.Budget);
        Seed(SessionAction.SetMinimumBalance, settings.Minimum);
        nextBroadcast = clock() + BroadcastInterval;
        Accept(local, Host.Snapshot());
    }

    private void Seed(SessionAction action, long value)
    {
        if (value == 0) return;
        var state = Host!.Snapshot();
        var command = new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), action, value);
        if (Host.Apply(local, command) != CommandResult.Applied)
            throw new InvalidOperationException($"Invalid session default for {action}.");
    }

    protected void Leave()
    {
        if (local == 0) return;
        var outstanding = Pending;
        local = master = 0;
        Host = null;
        replica = new SessionReplica();
        inbox.Clear();
        received.Clear();
        read = null;
        pending = null;
        Reset?.Invoke();
        if (outstanding.HasValue) Uncertain?.Invoke(outstanding.Value);
    }

    public bool Submit(SessionCommand command)
    {
        if (!HasFreshSnapshot || pending.HasValue || Current is not SessionSnapshot state ||
            !command.IsValid || command.SessionId != state.SessionId || command.ExpectedVersion != state.Version)
            return false;
        byte[] data = SessionCodec.Encode(command);
        if (IsHost) inbox.Enqueue((local, data));
        else if (!Send(master, data)) return false;
        pending = command;
        deadline = clock() + 8000;
        return true;
    }

    public void Publish()
    {
        if (Host == null) return;
        var snapshot = Host.Snapshot();
        Accept(local, snapshot);
        // Repair a missed broadcast without replaying any game actions.
        nextBroadcast = clock() + (Send(0, SessionCodec.Encode(snapshot)) ? BroadcastInterval : 3000);
    }

    public void Refresh()
    {
        if (local == 0 || pending.HasValue) return;
        if (Host != null)
        {
            Publish();
            return;
        }
        if (!read.HasValue || clock() >= readExpires)
        {
            read = Guid.NewGuid();
            readExpires = clock() + ReplicaLifetime;
        }
        nextRead = clock() + 3000;
        Send(master, SessionReply.Request(read.Value));
    }

    protected void Receive(int sender, byte[] data)
    {
        if (local == 0 || sender <= 0 || sender == local || (!IsHost && sender != master) ||
            inbox.Count >= 128 || data.Length is < 5 or > 128 || !IsMember(sender)) return;
        var now = clock();
        if (now >= windowEnd)
        {
            windowEnd = now + 1000;
            received.Clear();
        }
        received.TryGetValue(sender, out int count);
        if (count >= (IsHost ? 16 : 128)) return;
        received[sender] = count + 1;
        inbox.Enqueue((sender, data));
    }

    protected void Tick()
    {
        // Expire before dispatch, so queued packets from before a stall cannot revive a shop.
        if (!IsHost && Current.HasValue && clock() >= validUntil)
        {
            Rejoin();
            return;
        }
        if (Refreshing && clock() >= readExpires) Refresh();
        // A late receipt may already be in the queue when the game resumes after a long frame.
        if (!IsHost && pending is SessionCommand command && clock() >= deadline)
        {
            pending = null;
            Refresh();
            Uncertain?.Invoke(command.CommandId);
        }
        // Keep reentrant callbacks and newly submitted UI actions for the next frame.
        for (int n = inbox.Count; n > 0 && inbox.TryDequeue(out var item); n--)
        {
            if (!Connected) return;
            if (item.Sender != local && !IsMember(item.Sender)) continue;
            if (Host != null) Dispatch(item.Sender, item.Data);
            else if (item.Sender == master) ApplyReply(item.Sender, item.Data);
        }
        if (Refreshing && clock() >= nextRead) Refresh();
        if (IsHost && clock() >= nextBroadcast) Publish();
    }

    private void Rejoin()
    {
        int self = local, authority = master;
        Leave();
        Enter(self, authority);
    }

    private void Dispatch(int sender, byte[] data)
    {
        if (SessionReply.TryRequest(data, out Guid nonce))
        {
            Send(sender, SessionReply.Encode(nonce, null, Host!.Snapshot()));
            return;
        }
        if (!SessionCodec.TryDecodeCommand(data, out var command)) return;
        var result = Host!.Apply(sender, command);
        var snapshot = Host.Snapshot();
        if (result == CommandResult.Applied) Publish();
        if (sender == local) Complete(local, command.CommandId, result, snapshot);
        else Send(sender, SessionReply.Encode(command.CommandId, result, snapshot));
    }

    private void ApplyReply(int sender, byte[] data)
    {
        if (SessionReply.TryPause(data, out var paused))
        {
            if (Current is { } active)
            {
                if (active.SessionId == paused) Rejoin();
            }
            else
            {
                // The host may pause during the initial read or retry a missed pause.
                // Invalidate the old read without resetting empty staff and UI again.
                read = null;
                Refresh();
            }
            return;
        }
        if (SessionCodec.TryDecodeSnapshot(data, out var update))
        {
            // A missed pause or delayed broadcast can indicate another shop.
            // Only a fresh response from the same master may replace the session.
            if (Current is not { } active) return;
            if (active.SessionId == update.SessionId) Accept(sender, update);
            else Rejoin(); // Drop the old replica, pending command and any pre-switch read.
            return;
        }
        if (!SessionReply.TryDecode(data, out var id, out var result, out var state)) return;
        if (result.HasValue)
        {
            Complete(sender, id, result.Value, state);
            return;
        }
        if (read != id) return;
        if (Current is SessionSnapshot current)
        {
            if (current.SessionId != state.SessionId)
            {
                replica = new SessionReplica();
                Reset?.Invoke();
            }
            else if (state.Version < current.Version ||
                (state.Version == current.Version && !state.Equals(current))) return;
        }
        read = null;
        Accept(sender, state);
    }

    private void Complete(int sender, Guid id, CommandResult result, SessionSnapshot state)
    {
        if (pending is not SessionCommand command || command.CommandId != id ||
            state.SessionId != command.SessionId || state.Version < command.ExpectedVersion ||
            (Current is SessionSnapshot current && state.Version == current.Version && !state.Equals(current)) ||
            (result == CommandResult.Applied && !Matches(command, state))) return;
        Accept(sender, state);
        pending = null;
        if (result == CommandResult.Duplicate) Refresh();
        Completed?.Invoke(id, result, state.Version);
    }

    private static bool Matches(SessionCommand command, SessionSnapshot state)
    {
        if (state.Version - command.ExpectedVersion != 1) return false;
        return command.Action switch
        {
            SessionAction.SetOrderLimit => state.OrderLimit == command.Value,
            SessionAction.SetUnloadingLimit => state.UnloadingLimit == command.Value,
            SessionAction.SetDailyBudget => state.DailyBudget == command.Value,
            SessionAction.SetMinimumBalance => state.MinimumBalance == command.Value,
            SessionAction.Hire or SessionAction.Fire =>
                (command.Value == (long)EmployeeRole.Buyer ? state.Roster.BuyerHired : state.Roster.PickerHired)
                == (command.Action == SessionAction.Hire),
            _ => false
        };
    }

    private void Accept(int sender, SessionSnapshot state)
    {
        bool changed = replica.TryAccept(sender, master, state);
        // An unchanged periodic snapshot also confirms that the master is still serving this shop.
        if (!IsHost && (changed || state.Equals(Current))) validUntil = clock() + ReplicaLifetime;
        if (changed) Changed?.Invoke(state);
    }
}
