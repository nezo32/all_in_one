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
    private long windowEnd, deadline, nextBroadcast, validUntil;
    private readonly SessionRead read = new(ReplicaLifetime);
    private bool revoked, missedChange;
    private SessionCommand? pending;

    protected SessionChannel(Func<SessionHost> createHost,
        Func<(int Order, int Unloading, long Budget, long Minimum)> defaults, Func<long> clock)
    {
        this.createHost = createHost;
        this.defaults = defaults;
        this.clock = clock;
    }

    public SessionSnapshot? Current => replica.Current;
    public bool HasFreshSnapshot => Connected && !HostPaused && Current.HasValue &&
        (IsHost || (!revoked && !Refreshing && clock() < validUntil && (!pending.HasValue || clock() < deadline)));
    public SessionHost? Host { get; private set; }
    public bool IsHost => Host != null;
    public Guid? Pending => pending?.CommandId;
    public bool Refreshing => read.Pending;
    public event Action<SessionSnapshot>? Changed;
    public event Action? Reset;
    public event Action<Guid, CommandResult, long>? Completed;
    public event Action<Guid>? Uncertain;

    // Zero targets all other actors. Nonzero targets exactly one actor.
    protected abstract bool Send(int target, byte[] data);
    protected abstract bool IsMember(int actor);
    protected virtual bool Connected => true;
    protected virtual bool HostPaused => false;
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
        read.Clear();
        revoked = missedChange = false;
        pending = null;
        if (outstanding.HasValue) Uncertain?.Invoke(outstanding.Value);
        Reset?.Invoke();
    }

    public bool Submit(SessionCommand command)
    {
        if (!HasFreshSnapshot || pending.HasValue || Current is not SessionSnapshot state ||
            !command.IsValid || command.SessionId != state.SessionId || command.ExpectedVersion != state.Version ||
            (command.Action == SessionAction.ConfirmSupply && command.Value != state.SupplyReview))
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
        if (Host != null && !HostPaused) Publish(Host.Snapshot());
    }

    private void Publish(SessionSnapshot snapshot)
    {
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
        if (read.Request(clock()) is { } nonce) Send(master, SessionReply.Request(nonce));
    }

    protected void Receive(int sender, byte[] data)
    {
        if (local == 0 || sender <= 0 || sender == local || (!IsHost && sender != master) ||
            data.Length is < 5 or > 128 || !IsMember(sender)) return;
        // PUN can call us before native checkout or a button handler in this frame.
        // Revoke immediately, but keep game effects and callbacks inside Tick.
        bool changed = !IsHost && Current is { } current && Revokes(current, data);
        revoked |= changed;
        var now = clock();
        if (now >= windowEnd)
        {
            windowEnd = now + 1000;
            received.Clear();
        }
        received.TryGetValue(sender, out int count);
        if (inbox.Count >= 128 || count >= (IsHost ? 16 : 128))
        {
            // During a read even the very first pause may qualify a queued answer.
            missedChange |= changed || Refreshing;
            return;
        }
        received[sender] = count + 1;
        inbox.Enqueue((sender, data));
    }

    private bool Revokes(SessionSnapshot current, byte[] data)
    {
        if (SessionReply.TryPause(data, out var paused)) return paused == current.SessionId;
        if (!SessionCodec.TryDecodeSnapshot(data, out var state))
        {
            if (!SessionReply.TryDecode(data, out var id, out var result, out state) ||
                !result.HasValue || id != Pending) return false;
        }
        return state.SessionId != current.SessionId || state.Version > current.Version;
    }

    protected void Tick()
    {
        // Expire before dispatch, so queued packets from before a stall cannot revive a shop.
        if (!IsHost && (missedChange || (Current.HasValue && clock() >= validUntil)))
        {
            Rejoin();
            return;
        }
        // A late receipt may already be in the queue when the game resumes after a long frame.
        if (!IsHost && pending is SessionCommand command && clock() >= deadline)
        {
            pending = null;
            Refresh();
            Uncertain?.Invoke(command.CommandId);
        }
        // Keep reentrant callbacks and newly submitted UI actions for the next frame.
        for (int n = inbox.Count; n > 0 && !HostPaused && inbox.TryDequeue(out var item); n--)
        {
            if (!Connected) return;
            if (item.Sender != local && !IsMember(item.Sender)) continue;
            if (Host != null) Dispatch(item.Sender, item.Data);
            else if (item.Sender == master) ApplyReply(item.Sender, item.Data);
        }
        if (Refreshing) FinishRead();
        if (inbox.Count == 0 && !missedChange) revoked = false;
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
            Send(sender, SessionReply.Encode(nonce, null, ReadHost()));
            return;
        }
        if (!SessionCodec.TryDecodeCommand(data, out var command)) return;
        var result = Host!.Apply(sender, command);
        var snapshot = ReadHost();
        if (sender == local) Complete(local, command.CommandId, result, snapshot);
        else Send(sender, SessionReply.Encode(command.CommandId, result, snapshot));
    }

    private SessionSnapshot ReadHost()
    {
        // A read or a rejected command may be the first observation of a supply
        // change. Even a complete open/close cycle advances the shop version.
        var snapshot = Host!.Snapshot();
        if (Current?.Version != snapshot.Version) Publish(snapshot);
        return snapshot;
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
                read.Clear();
                Refresh();
            }
            return;
        }
        if (SessionCodec.TryDecodeSnapshot(data, out var update))
        {
            // A missed pause or delayed broadcast can indicate another shop.
            // Only a fresh response from the same master may replace the session.
            read.Broadcast(update);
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
        if (Current is { } known && known.SessionId == state.SessionId &&
            (state.Version < known.Version || (state.Version == known.Version && !state.Equals(known)))) return;
        read.Receive(id, state, clock());
    }

    // Compare all the answers delivered in this frame before publishing any of them.
    private void FinishRead()
    {
        if (read.Conflicting)
        {
            read.Clear(afterConflict: true);
            Refresh();
            return;
        }
        if (read.Answer is not { } state)
        {
            Refresh();
            return;
        }
        if (Current is { } current && current.SessionId != state.SessionId)
        {
            replica = new SessionReplica();
            Reset?.Invoke();
        }
        read.Clear();
        Accept(master, state);
    }

    private void Complete(int sender, Guid id, CommandResult result, SessionSnapshot state)
    {
        if (pending is not SessionCommand command || command.CommandId != id) return;
        if (state.SessionId != command.SessionId)
        {
            // The same master has already moved on. Do not retry the mutation.
            Rejoin();
            return;
        }
        if (state.Version < command.ExpectedVersion ||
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
            SessionAction.ConfirmSupply => state.SupplyReview == 0,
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
