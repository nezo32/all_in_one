using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

internal static class Freshness
{
    private static void Check(bool ok, string scope)
    {
        if (!ok) throw new InvalidOperationException(scope);
    }

    private static SessionHost Shop(int order, int zone = 80) =>
        SessionHost.Restore(new ShopState { OrderLimit = order, UnloadingLimit = zone }, (_, _) => true);

    private static Guid Challenge(Endpoint peer)
    {
        Check(SessionReply.TryRequest(peer.Take(1), out var nonce), "Expected only a shop read");
        return nonce;
    }

    private static void Answer(Endpoint peer, Guid id, SessionSnapshot state)
    {
        peer.AcceptFrom(1, SessionReply.Encode(id, null, state));
        peer.Frame();
    }

    private static bool Buy(Endpoint peer) => peer.HasFreshSnapshot &&
        new OrderLimits(peer.State.OrderLimit, peer.State.UnloadingLimit).Allows(2, 1);

    public static void Run()
    {
        foreach (bool order in new[] { true, false })
        foreach (bool restrict in new[] { true, false })
            Limits(order, restrict);
        Console.WriteLine("PASS F1a and F1b both ways, pre-frame checkout, early updates, unchanged heartbeats");
        Console.WriteLine("PASS independent retry nonces, FIFO and reverse conflicts, slow five-second round trips");
        Console.WriteLine("PASS foreign receipt revokes once, unrelated or duplicate receipts do not replay a hire");
        SaturatedInbox();
    }

    private static void Limits(bool order, bool restrict)
    {
        var host = Shop(order && !restrict ? 1 : 60, !order && !restrict ? 1 : 80);
        var before = host.Snapshot();
        var action = order ? SessionAction.SetOrderLimit : SessionAction.SetUnloadingLimit;
        var command = new SessionCommand(before.SessionId, before.Version, Guid.NewGuid(), action,
            restrict ? 1 : order ? 60 : 80);
        Check(host.Apply(1, command) == CommandResult.Applied, "Failed to change limit");
        var after = host.Snapshot();
        var replacement = Shop(after.OrderLimit, after.UnloadingLimit);
        Retry(before, replacement.Snapshot(), restrict);
        ForeignReceipt(before, replacement, restrict);
        var peer = new Endpoint(() => throw new Exception(), () => 0);
        peer.Join(2, 1);
        Answer(peer, Challenge(peer), before);
        var hire = peer.Command(SessionAction.Hire, 0);
        peer.AcceptFrom(1, SessionCodec.Encode(before));
        peer.AcceptFrom(1, SessionReply.Pause(Guid.NewGuid()));
        peer.AcceptFrom(3, SessionReply.Pause(before.SessionId));
        Check(peer.HasFreshSnapshot && Buy(peer) == restrict, "Heartbeat or stale pause closed checkout");
        peer.AcceptFrom(1, SessionCodec.Encode(after));
        Check(!peer.HasFreshSnapshot && !Buy(peer) && !peer.Submit(hire), "Used a superseded version");
        peer.Frame();
        Check(peer.HasFreshSnapshot && Buy(peer) != restrict && after.Equals(peer.State), "New limit missing");
        peer.AcceptFrom(1, SessionCodec.Encode(before));
        Check(peer.HasFreshSnapshot, "Older version interrupted an active shop");
        peer.Frame();
        peer.AcceptFrom(1, SessionReply.Pause(before.SessionId));
        Check(!peer.HasFreshSnapshot && !peer.Submit(peer.Command(SessionAction.Hire, 0)), "Paused submit");
        peer.Frame();
        foreach (var advertised in new[] { after, replacement.Snapshot() })
        {
            var joining = new Endpoint(() => throw new Exception(), () => 0);
            int changes = 0;
            joining.Changed += _ => changes++;
            joining.Join(2, 1);
            var old = Challenge(joining);
            joining.AcceptFrom(1, SessionCodec.Encode(advertised));
            joining.Frame();
            Answer(joining, old, before);
            Check(changes == 0 && joining.Current == null && joining.Refreshing, "Old read hid an early broadcast");
            Answer(joining, Challenge(joining), advertised);
            Check(changes == 1 && joining.HasFreshSnapshot && Buy(joining) != restrict,
                "Failed to confirm latest limits");
        }
    }

    private static void Retry(SessionSnapshot first, SessionSnapshot second, bool restrict)
    {
        foreach (bool reverse in new[] { true, false })
        {
            long now = 0;
            var peer = new Endpoint(() => throw new Exception(), () => now);
            peer.Join(2, 1);
            var old = Challenge(peer);
            now = 3000;
            peer.Frame();
            var retry = Challenge(peer);
            Check(retry != old, "Reused challenge");
            var a = SessionReply.Encode(old, null, first);
            var b = SessionReply.Encode(retry, null, second);
            peer.AcceptFrom(1, reverse ? b : a);
            peer.AcceptFrom(1, reverse ? a : b);
            peer.Frame();
            Check(!peer.HasFreshSnapshot && peer.Current == null && peer.Refreshing, "Conflicting shops published");
            Answer(peer, Challenge(peer), second);
            Check(peer.HasFreshSnapshot && peer.State.Equals(second) && Buy(peer) != restrict,
                "Conflict did not recover");
        }
        long time = 0;
        var slow = new Endpoint(() => throw new Exception(), () => time);
        slow.Join(2, 1);
        var initial = Challenge(slow);
        time = 3000;
        slow.Frame();
        var latest = Challenge(slow);
        time = 5000;
        Answer(slow, initial, first);
        time = 6000;
        slow.Frame();
        Check(!slow.HasFreshSnapshot && slow.Outbox.Count == 0, "Replaced the probe before a slow round trip");
        time = 8000;
        Answer(slow, latest, first);
        Check(slow.HasFreshSnapshot && Buy(slow) == restrict, "Five-second round trip prevented entry");
    }

    private static void ForeignReceipt(SessionSnapshot first, SessionHost second, bool restrict)
    {
        long now = 0;
        var peer = new Endpoint(() => throw new Exception(), () => now);
        var uncertain = new List<Guid>();
        peer.Uncertain += uncertain.Add;
        peer.Join(2, 1);
        Answer(peer, Challenge(peer), first);
        var hire = peer.Command(SessionAction.Hire, 0);
        Check(peer.Submit(hire) && SessionCodec.TryDecodeCommand(peer.Take(1), out _), "Submit old intent");
        var rejection = second.Apply(2, hire);
        Check(rejection == CommandResult.Invalid && !second.Snapshot().Roster.BuyerHired, "Foreign hire");
        peer.AcceptFrom(1, SessionReply.Encode(Guid.NewGuid(), rejection, second.Snapshot()));
        Check(peer.HasFreshSnapshot && Buy(peer) == restrict, "Unrelated receipt revoked a valid shop");
        var receipt = SessionReply.Encode(hire.CommandId, rejection, second.Snapshot());
        peer.AcceptFrom(1, receipt);
        Check(!peer.HasFreshSnapshot && !Buy(peer), "Foreign matching receipt allowed checkout before Tick");
        peer.Frame();
        Check(peer.Current == null && peer.Pending == null && peer.Refreshing, "Old shop retained");
        var read = Challenge(peer);
        peer.AcceptFrom(1, receipt);
        Answer(peer, read, second.Snapshot());
        now = 8000;
        peer.Frame();
        Check(uncertain.Count == 1 && uncertain[0] == hire.CommandId && peer.Outbox.Count == 0 &&
            peer.HasFreshSnapshot && Buy(peer) != restrict, "Duplicate notification, replay or stale limits");
    }

    private static void SaturatedInbox()
    {
        var peer = new Endpoint(() => throw new Exception(), () => 0);
        var state = Shop(60).Snapshot();
        peer.Join(2, 1);
        Answer(peer, Challenge(peer), state);
        for (int i = 0; i < 128; ++i) peer.AcceptFrom(1, SessionCodec.Encode(state));
        peer.AcceptFrom(1, SessionReply.Pause(state.SessionId));
        Check(!Buy(peer), "Dropped pause left checkout open");
        peer.Frame();
        Check(peer.Current == null && peer.Refreshing, "Queue overflow restored stale permissions");
        peer.AcceptFrom(1, SessionReply.Encode(Challenge(peer), null, state));
        for (int i = 0; i < 127; ++i) peer.AcceptFrom(1, SessionCodec.Encode(state));
        peer.AcceptFrom(1, SessionReply.Pause(state.SessionId));
        peer.Frame();
        Check(peer.Current == null && peer.Refreshing, "Queue overflow authorized an unconfirmed shop");
        Console.WriteLine("PASS full client inbox cannot discard a relevant pause and retain old limits");
    }
}
