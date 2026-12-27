using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

internal static class SupplyTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var roster = new EmployeeRoster();
        var master = new Endpoint(() => new SessionHost(roster, (_, _) => throw new Exception("Staff change")), () => 0);
        var peer = new Endpoint(() => throw new Exception("Host created on client"), () => 0);
        var receipts = new List<CommandResult>();
        var local = new List<CommandResult>();
        peer.Completed += (_, result, _) => receipts.Add(result);
        master.Completed += (_, result, _) => local.Add(result);
        master.Join(1, 1);
        peer.Join(2, 1);
        master.AcceptFrom(2, peer.Take(1));
        master.Frame();
        peer.AcceptFrom(1, master.Take(2));
        peer.Frame();

        long initial = peer.State.Version;
        roster.RequireSupplyReview();
        Check(roster.TryCompleteSupply(roster.SupplyReview), "Automatic reconciliation");
        // The token is zero on both sides of this transition. Even a rejected
        // settings command must publish the new version to every participant.
        Check(peer.Submit(peer.Command(SessionAction.SetOrderLimit, 70)), "Queue stale settings");
        master.AcceptFrom(2, peer.Take(1));
        master.Frame();
        peer.AcceptFrom(1, master.Take(0));
        peer.AcceptFrom(1, master.Take(2));
        peer.Frame();
        Check(receipts is [CommandResult.Conflict] && peer.State.Version == initial + 2 &&
            peer.State.SupplyReview == 0 && peer.State.OrderLimit == 60 && master.State.Equals(peer.State),
            "Open/close cycle is published despite a conflict and unchanged token");
        roster.RequireSupplyReview();
        peer.Refresh();
        master.AcceptFrom(2, peer.Take(1));
        master.Frame();
        peer.AcceptFrom(1, master.Take(0));
        peer.Frame();
        Check(peer.State.SupplyReview == roster.SupplyReview && !peer.HasFreshSnapshot,
            "Read publishes changed supply, but broadcast cannot satisfy a challenge");
        peer.AcceptFrom(1, master.Take(2));
        peer.Frame();
        Check(peer.HasFreshSnapshot && !peer.Submit(peer.Command(SessionAction.ConfirmSupply, roster.SupplyReview + 1)),
            "Only current token accepted on submit");

        var obsolete = peer.Command(SessionAction.ConfirmSupply, roster.SupplyReview);
        Check(peer.Submit(obsolete), "Queue supply confirmation");
        roster.RequireSupplyReview();
        master.AcceptFrom(2, peer.Take(1));
        master.Frame();
        peer.AcceptFrom(1, SessionReply.Encode(obsolete.CommandId, CommandResult.Applied, master.State));
        peer.Frame();
        Check(peer.Pending == obsolete.CommandId && master.State.Version == obsolete.ExpectedVersion + 1 &&
            master.State.SupplyReview > 0, "Matching version but still paused cannot acknowledge confirmation");
        peer.AcceptFrom(1, master.Take(0));
        peer.AcceptFrom(1, master.Take(2));
        peer.Frame();
        Check(receipts is [CommandResult.Conflict, CommandResult.Conflict] && peer.Pending == null &&
            peer.State.Equals(master.State) && peer.State.SupplyReview != obsolete.Value,
            "A replacement token is published even when Apply rejects a stale confirmation");
        Console.WriteLine("PASS supply version cycle, authoritative read, stale token and contradictory receipt");

        long version = peer.State.Version;
        var intent = peer.Command(SessionAction.ConfirmSupply, roster.SupplyReview);
        Check(peer.Submit(intent), "Client confirms");
        var packet = peer.Take(1);
        master.AcceptFrom(2, packet);
        master.AcceptFrom(2, packet);
        Check(master.Submit(master.Command(SessionAction.ConfirmSupply, roster.SupplyReview)), "Host confirms");
        master.Frame();
        peer.AcceptFrom(1, master.Take(2));
        peer.AcceptFrom(1, master.Take(0));
        var duplicate = master.Take(2);
        peer.AcceptFrom(1, duplicate);
        peer.Frame();
        Check(receipts is [CommandResult.Conflict, CommandResult.Conflict, CommandResult.Applied] &&
            local is [CommandResult.Conflict] && SessionReply.TryDecode(duplicate, out _, out var result, out _) &&
            result == CommandResult.Duplicate && master.Pending == null && peer.Pending == null &&
            master.State.Equals(peer.State) && peer.State.SupplyReview == 0 && peer.State.Version == version + 1 &&
            peer.State.DailyBudget == 2000 && master.Outbox.Count == 0 && peer.Outbox.Count == 0,
            "Concurrent and repeated confirmations release once, without changing staff or budget");
        Console.WriteLine("PASS simultaneous host and client supply confirmations, duplicate suppression");
    }
}
