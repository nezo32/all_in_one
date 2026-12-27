using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using static AllInOne.Core.Session.SessionAction;
using static AllInOne.Core.Session.CommandResult;

Run("equal player rights and independent settings", Settings);
Run("actor identity, stale versions and replay", Conflicts);
Run("concurrent hire, debit and dismissal", Employees);
Run("native refusal and reentrancy", Callbacks);
Run("reconnect and snapshot authority", Reconnect);
Run("manual supply review, stale commands, replicas and one-time confirmation", SupplyReview);
Run("unresolved supply blocks only buyer purchases across rehire and reload", SupplySpending);
Run("disk reload, rollback, paid dismissals and new shop isolation", Reload);
Run("malformed commands and packets", InvalidData);

static void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
}

static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? message = null)
{
    if (!condition) throw new InvalidOperationException(message);
}

static SessionHost Create() => new(new EmployeeRoster(), (_, _) => true);

static SessionCommand Command(SessionSnapshot state, SessionAction action, long value, Guid? id = null) =>
    new(state.SessionId, state.Version, id ?? Guid.NewGuid(), action, value,
        action == Hire ? 10000 : 0, action == Hire ? 2500 : 0);

static SessionSnapshot Send(SessionHost host, int sender, SessionAction action, long value)
{
    var before = host.Snapshot();
    var command = Command(before, action, value);
    Check(SessionCodec.TryDecodeCommand(SessionCodec.Encode(command), out var decoded));
    Check(command.Equals(decoded));
    Check(host.Apply(sender, decoded) == Applied);
    var after = host.Snapshot();
    Check(after.Version == before.Version + 1);
    Check(host.Apply(sender, decoded) == Duplicate && host.Snapshot().Equals(after));
    Check(SessionCodec.TryDecodeSnapshot(SessionCodec.Encode(after), out var copy));
    Check(copy.Equals(after));
    return copy;
}

static void Settings()
{
    var host = Create();
    var initial = host.Snapshot();
    Check(initial.Version == 0 && initial.OrderLimit == 0 && initial.UnloadingLimit == 0);
    foreach (int player in new[] { 1, 2 })
    {
        Check(Send(host, player, SetOrderLimit, 60).UnloadingLimit == 0);
        Check(Send(host, player, SetUnloadingLimit, 80).OrderLimit == 60);
        Check(Send(host, player, SetOrderLimit, 65).UnloadingLimit == 80);
        Check(Send(host, player, SetDailyBudget, long.MaxValue).DailyBudget == long.MaxValue);
        var snapshot = Send(host, player, SetMinimumBalance, 5_000_000_000);
        Check(snapshot.MinimumBalance == 5_000_000_000 && snapshot.DailyBudget == long.MaxValue);
        Check(snapshot.OrderLimit == 65 && snapshot.UnloadingLimit == 80);
        Check(Send(host, player, SetOrderLimit, 0).UnloadingLimit == 80);
        Check(Send(host, player, SetUnloadingLimit, 0).OrderLimit == 0);
        foreach (var role in Enum.GetValues<EmployeeRole>())
        {
            Send(host, player, Hire, (long)role);
            Send(host, player, Fire, (long)role);
        }
    }
}

static void Conflicts()
{
    var host = Create();
    var initial = host.Snapshot();
    var command = Command(initial, SetUnloadingLimit, int.MaxValue);
    Check(host.Apply(0, command) == Invalid);
    Check(host.Apply(-1, command) == Invalid);
    Check(host.Apply(1, Command(Create().Snapshot(), Hire, 0)) == Invalid);
    Check(host.Apply(1, command) == Applied);
    var current = host.Snapshot();
    Check(current.UnloadingLimit == int.MaxValue);
    Check(host.Apply(2, Command(initial, SetOrderLimit, 99)) == Conflict);
    var future = new SessionCommand(current.SessionId, current.Version + 1, Guid.NewGuid(), SetOrderLimit, 42);
    Check(host.Apply(2, future) == Conflict);
    Check(host.Apply(1, Command(current, SetOrderLimit, 99, command.CommandId)) == Duplicate);
    Check(host.Snapshot().Equals(current));
    Check(host.Apply(2, Command(current, SetOrderLimit, 99, command.CommandId)) == Applied);
    Check(host.Apply(2, future) == Duplicate);
    Check(host.Snapshot().OrderLimit == 99);
}

static void Employees()
{
    int hires = 0, fires = 0, payments = 0;
    var host = new SessionHost(new EmployeeRoster(), (role, hire) =>
    {
        if (hire) Interlocked.Increment(ref hires);
        else Interlocked.Increment(ref fires);
        return true;
    });
    bool Debit(long amount)
    {
        Check(amount == 125);
        Interlocked.Increment(ref payments);
        return true;
    }
    foreach (var role in Enum.GetValues<EmployeeRole>())
    {
        var before = host.Snapshot();
        var results = new CommandResult[2];
        Parallel.For(0, 2, i => results[i] = host.Apply(i + 1, Command(before, Hire, (long)role)));
        Check(results.Contains(Applied) && results.Contains(Conflict));
        Check(!host.TryPay(role, 0, 125, _ => false));
        Check(host.Snapshot().Version == before.Version + 1);
        int paid = 0;
        Parallel.For(0, 10, i =>
        {
            if (host.TryPay(role, 0, 125, Debit)) Interlocked.Increment(ref paid);
        });
        Check(paid == 1 && host.Snapshot().Version == before.Version + 2);
        Send(host, 2, Fire, (long)role);
        Check(!host.TryPay(role, 1, 125, Debit));
        Send(host, 1, Hire, (long)role);
        Check(!host.TryPay(role, 0, 125, Debit));
        Check(host.TryPay(role, 1, 125, Debit));
        Check(!host.TryPay(role, 0, 125, Debit));
        Send(host, 1, Fire, (long)role);
    }
    Check(hires == 4 && fires == 4 && payments == 4);
}

static void Callbacks()
{
    SessionHost host = null!;
    int calls = 0;
    host = new SessionHost(new EmployeeRoster(), (role, hire) =>
    {
        calls++;
        Check(role == EmployeeRole.Picker && hire);
        Check(host.Apply(2, Command(host.Snapshot(), SetOrderLimit, 99)) == Busy);
        return calls == 2;
    });
    var before = host.Snapshot();
    var command = Command(before, Hire, (long)EmployeeRole.Picker);
    Check(host.Apply(1, command) == Rejected);
    Check(host.Apply(1, command) == Duplicate);
    Check(host.Snapshot().Equals(before));
    Send(host, 1, Hire, (long)EmployeeRole.Picker);
    Check(host.TryPay(EmployeeRole.Picker, 1, 10, _ =>
    {
        Check(host.Apply(1, Command(host.Snapshot(), Fire, (long)EmployeeRole.Picker)) == Busy);
        return true;
    }));
    Check(calls == 2 && host.Snapshot().Version == 2);
}

static void Reconnect()
{
    var host = Create();
    var old = Send(host, 2, SetOrderLimit, 51);
    Send(host, 1, SetDailyBudget, 100);
    Send(host, 2, Hire, (long)EmployeeRole.Buyer);
    Check(host.TryPay(EmployeeRole.Buyer, 0, 10, _ => true));
    Send(host, 1, Hire, (long)EmployeeRole.Picker);
    Check(host.TryPay(EmployeeRole.Picker, int.MaxValue, 10, _ => true));
    Send(host, 2, Fire, (long)EmployeeRole.Picker);
    Check(SessionCodec.IsSnapshotRequest(SessionCodec.SnapshotRequest()));
    Check(SessionCodec.TryDecodeSnapshot(SessionCodec.Encode(host.Snapshot()), out var latest));
    var replica = new SessionReplica();
    Check(!replica.TryAccept(2, 1, latest) && !replica.TryAccept(0, 0, latest));
    Check(!replica.TryAccept(1, 1, default) && replica.Current == null);
    Check(replica.TryAccept(1, 1, old));
    Check(!replica.TryAccept(2, 2, latest) && replica.Current.Equals(old));
    Check(replica.TryAccept(1, 1, latest));
    Check(!replica.TryAccept(1, 1, old) && !replica.TryAccept(1, 1, latest));
    var other = Create();
    for (int i = 0; i <= latest.Version; i++) Send(other, 1, SetOrderLimit, i);
    Check(!replica.TryAccept(1, 1, other.Snapshot()));
    Check(replica.Current.Equals(host.Snapshot()));
    var rejoined = new SessionReplica();
    Check(rejoined.TryAccept(1, 1, latest));
    Check(rejoined.Current.Equals(host.Snapshot()));
    Check(latest.Roster.BuyerHired && !latest.Roster.PickerHired);
    Check(latest.Roster.BuyerPaidPeriod == 0 && latest.Roster.PickerPaidPeriod == int.MaxValue);
}

static void SupplyReview()
{
    var host = new SessionHost(new EmployeeRoster(), _ => throw new Exception("Native action during review"));
    var roster = host.Roster;
    var replica = new SessionReplica();
    var initial = host.Snapshot();
    Check(initial.SupplyReview == 0 && !roster.TryCompleteSupply(0));
    Check(host.Apply(1, Command(initial, ConfirmSupply, 1)) == Conflict);
    roster.RequireSupplyReview();
    var first = host.Snapshot();
    Check(first.SupplyReview > 0 && first.Version == initial.Version + 1 && !first.PaymentBlocked);
    Check(SessionCodec.TryDecodeSnapshot(SessionCodec.Encode(first), out var wire) && wire.Equals(first));
    Check(replica.TryAccept(1, 1, wire));
    var stale = Command(first, ConfirmSupply, first.SupplyReview);
    roster.RequireSupplyReview();
    Check(host.Apply(2, stale) == Conflict && host.Apply(2, stale) == Duplicate);
    var latest = host.Snapshot();
    Check(latest.Version == first.Version + 1 && latest.SupplyReview != first.SupplyReview);
    Check(!roster.TryCompleteSupply(first.SupplyReview) && !roster.TryCompleteSupply(-1));
    Check(host.Apply(1, Command(latest, ConfirmSupply, first.SupplyReview)) == Conflict);
    Check(host.Snapshot().Equals(latest) && replica.TryAccept(1, 1, latest));
    var results = new CommandResult[2];
    Parallel.For(0, 2, i => results[i] = host.Apply(i + 1, Command(latest, ConfirmSupply, latest.SupplyReview)));
    Check(results.Contains(Applied) && results.Contains(Conflict));
    var clean = host.Snapshot();
    Check(clean.Version == latest.Version + 1 && clean.SupplyReview == 0 && !clean.PaymentBlocked);
    Check(replica.TryAccept(1, 1, clean) && !replica.TryAccept(1, 1, latest));
    Check(!roster.TryCompleteSupply(latest.SupplyReview));

    // Both edges occurred before any snapshot or command dispatch.
    roster.RequireSupplyReview();
    Check(roster.TryCompleteSupply(roster.SupplyReview));
    Check(host.Apply(1, Command(clean, SetOrderLimit, 51)) == Conflict);
    Check(host.Snapshot().Version == clean.Version + 2 && host.Snapshot().SupplyReview == 0);
    foreach (int sender in new[] { 1, 2 })
    {
        roster.RequireSupplyReview();
        Check(Send(host, sender, ConfirmSupply, roster.SupplyReview).SupplyReview == 0);
    }
    var blocked = SessionHost.Restore(new ShopState { Uncertain = true, SupplyRevision = long.MaxValue,
        SupplyPending = true }, _ => throw new Exception("Native debit during review"));
    Check(Send(blocked, 2, ConfirmSupply, long.MaxValue).PaymentBlocked);
    blocked.Roster.RequireSupplyReview();
    Check(blocked.Snapshot().SupplyReview > 0 && blocked.Snapshot().Version == 2);
}

static void SupplySpending()
{
    var host = Create();
    host.Roster.RequireSupplyReview();
    long token = host.Roster.SupplyReview;
    Send(host, 1, Hire, (long)EmployeeRole.Buyer);
    Send(host, 2, SetDailyBudget, 1000);
    Send(host, 1, SetDailyBudget, 0);
    Send(host, 2, Fire, (long)EmployeeRole.Buyer);
    Send(host, 2, Hire, (long)EmployeeRole.Buyer);
    Send(host, 1, SetDailyBudget, 1000);
    Check(host.TryPay(EmployeeRole.Buyer, 8, 25, amount => amount == 25));
    var before = host.Snapshot();
    Check(before.SupplyReview == token && !before.PaymentBlocked);
    var detached = new ShopState();
    host.Capture(detached);
    var restored = SessionHost.Restore(detached, (_, _) => throw new Exception("Rehired on reload"));
    Check(restored.Snapshot().SupplyReview == token && restored.Snapshot().Version == 0);
    Check(restored.Apply(1, Command(before, ConfirmSupply, token)) == Invalid);
    var stock = new EmployeeStock();
    stock.Set(new ProductStock(1, 1, 5, 100));
    var buyer = new Buyer(restored.Roster, stock);
    bool Unexpected() => throw new Exception("Unexpected order during review");
    var ledger = restored.Roster.Ledger;
    Check(!buyer.TryPurchase("order", 9, 1000, 1000, 0, _ => Unexpected()));
    Check(!ledger.TryCharge(Unexpected, Unexpected, "order"));
    Check(new EmployeeRoster(ledger).SupplyReview == token && ledger.TryCharge(() => true, () => true));
    Check(Send(restored, 2, ConfirmSupply, token).SupplyReview == 0);
    Check(!ledger.TryCharge(() =>
    {
        restored.Roster.RequireSupplyReview();
        return restored.Roster.TryCompleteSupply(restored.Roster.SupplyReview);
    }, Unexpected, "order") && !ledger.Uncertain);
    Check(buyer.SpentToday == 0 && buyer.TryPurchase("order", 9, 1000, 1000, 0, _ => true));
    Check(buyer.SpentToday == 100 && detached.SupplyPending && detached.SupplyRevision == token);
    var after = new ShopState();
    restored.Capture(after);
    Check(!after.SupplyPending && after.SupplyRevision > token && after.Spent == 100);
    Check(!after.Uncertain && after.Roster.BuyerPaidPeriod == 8 && after.Invoices.Count == 0);
}

static void Reload()
{
    var directory = Directory.CreateTempSubdirectory("aio-session-");
    var early = new SaveKey("slot", SHA256.HashData(new byte[] { 1 }));
    var late = new SaveKey("slot", SHA256.HashData(new byte[] { 2 }));
    var fresh = new SaveKey("slot", SHA256.HashData(new byte[] { 3 }));
    int hires = 0, wages = 0;
    bool Staff(EmployeeRole role, bool hire)
    {
        if (hire) hires++;
        return true;
    }
    bool Pay(long wage) { wages++; return true; }
    void Save(SessionHost host, SaveKey key)
    {
        var state = new ShopState();
        host.Capture(state);
        Check(new SaveStore(directory.FullName).Save(key, state));
    }
    SessionHost Open(SaveKey key, SaveRead expected = SaveRead.Loaded)
    {
        Check(new SaveStore(directory.FullName).Load(key, out var saved) == expected);
        return SessionHost.Restore(saved, Staff);
    }
    try
    {
        var host = Open(early, SaveRead.Missing);
        Send(host, 1, SetOrderLimit, 60);
        Send(host, 2, SetUnloadingLimit, 80);
        Send(host, 1, SetDailyBudget, 50000);
        Send(host, 2, SetMinimumBalance, 10000);
        Send(host, 1, Hire, 0);
        var first = Send(host, 2, Hire, 1);
        Save(host, early);
        var loaded = Open(early);
        var view = loaded.Snapshot();
        Check(view.SessionId != first.SessionId && view.Version == 0 && view.Roster.Equals(first.Roster));
        Check(view.OrderLimit == 60 && view.UnloadingLimit == 80 &&
            view.DailyBudget == 50000 && view.MinimumBalance == 10000);
        Check(loaded.Apply(1, Command(first, Fire, 1)) == Invalid && hires == 2 && wages == 0);
        foreach (var role in Enum.GetValues<EmployeeRole>()) Check(loaded.TryPay(role, 7, 500, Pay));
        Send(loaded, 2, SetOrderLimit, 65);
        Send(loaded, 1, Fire, 1);
        Save(loaded, late);

        var resumed = Open(late);
        var last = resumed.Snapshot();
        Check(last.OrderLimit == 65 && last.Roster.BuyerHired && !last.Roster.PickerHired);
        Check(last.Roster.BuyerPaidPeriod == 7 && last.Roster.PickerPaidPeriod == 7);
        Check(!resumed.TryPay(EmployeeRole.Buyer, 7, 500, Pay));
        Check(!resumed.TryPay(EmployeeRole.Picker, 8, 500, Pay) && hires == 2 && wages == 2);
        Send(resumed, 1, Hire, 1);
        Check(!resumed.TryPay(EmployeeRole.Picker, 7, 500, Pay));
        Check(resumed.TryPay(EmployeeRole.Picker, 8, 500, Pay) && hires == 3 && wages == 3);
        Check(Open(early).Snapshot().Roster.Equals(first.Roster));
        Check(!Open(late).Snapshot().Roster.PickerHired);

        var empty = Open(fresh, SaveRead.Missing);
        Save(empty, fresh);
        var clean = Open(fresh).Snapshot();
        Check(clean.Roster.Equals(default(RosterSnapshot)) && clean.DailyBudget == 0 &&
            clean.MinimumBalance == 0 && clean.OrderLimit == 0 && clean.UnloadingLimit == 0);
        Check(hires == 3 && wages == 3);
    }
    finally { directory.Delete(true); }
}

static void InvalidData()
{
    foreach (var invalid in new[] { new ShopState { OrderLimit = -1 }, new ShopState { UnloadingLimit = -1 },
        new ShopState { DailyBudget = -1 }, new ShopState { MinimumBalance = -1 },
        new ShopState { Day = -1 }, new ShopState { Day = 7, Spent = -1 }, new ShopState { Spent = 1 },
        new ShopState { SupplyRevision = -1 }, new ShopState { SupplyPending = true } })
    {
        try { SessionHost.Restore(invalid, (_, _) => throw new Exception()); }
        catch (ArgumentException) { continue; }
        throw new InvalidOperationException("Invalid financial history accepted");
    }
    var host = Create();
    var state = host.Snapshot();
    foreach (var command in new[]
    {
        default, Command(state, SetOrderLimit, (long)int.MaxValue + 1),
        Command(state, SetMinimumBalance, -1), Command(state, SetDailyBudget, -1),
        Command(state, SetUnloadingLimit, -1), Command(state, Hire, 2), Command(state, Fire, 1L << 32),
        new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), Hire, 0),
        new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), Hire, 0, 10000, 0),
        new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), Hire, 0, -1, 2500),
        new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), Fire, 0, 10000, 2500),
        Command(state, ConfirmSupply, 0), Command(state, ConfirmSupply, -1),
        new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), ConfirmSupply, 1, 100, 25),
        Command(state, (SessionAction)255, 0), Command(state, Hire, 0, Guid.Empty)
    })
    {
        Check(!command.IsValid && host.Apply(1, command) == Invalid);
    }
    Check(state.Equals(host.Snapshot()));
    static void Reject(byte[]? bytes)
    {
        Check(!SessionCodec.TryDecodeCommand(bytes, out _));
        Check(!SessionCodec.TryDecodeSnapshot(bytes, out _));
        Check(!SessionCodec.IsSnapshotRequest(bytes));
    }
    Reject(null);
    var request = SessionCodec.SnapshotRequest();
    var action = SessionCodec.Encode(Command(state, Hire, 0));
    var snapshot = SessionCodec.Encode(state);
    foreach (var bytes in new[] { request, action, snapshot })
    {
        for (int i = 0; i < bytes.Length; i++) Reject(bytes[..i]);
        Reject(bytes.Append((byte)0).ToArray());
        for (int i = 0; i < 5; i++)
        {
            var bad = bytes.ToArray();
            bad[i] = 255;
            Reject(bad);
        }
    }
    // A v1 hire has no prices. Neither legacy headers nor an extended fire are accepted.
    var legacy = action[..54];
    legacy[3] = 1;
    Reject(legacy);
    foreach (var bytes in new[] { request, action, snapshot })
    {
        var old = bytes.ToArray();
        old[3] = 1;
        Reject(old);
        old[3] = 2;
        Reject(old);
    }
    var extendedFire = action.ToArray();
    extendedFire[45] = (byte)Fire;
    Reject(extendedFire);
    foreach (int i in new[] { 54, 62 })
    {
        var zero = action.ToArray();
        Array.Clear(zero, i, 8);
        Reject(zero);
    }
    // Invalid role, action code, signed values, roster flags and paid period sentinel.
    foreach (int i in new[] { 28, 45, 46, 53, 61, 69 })
    {
        var bad = action.ToArray();
        bad[i] = 255;
        Reject(bad);
    }
    foreach (int i in new[] { 28, 32, 36, 44, 52, 53, 54, 58, 69 })
    {
        var bad = snapshot.ToArray();
        bad[i] = 254;
        Reject(bad);
    }
}
