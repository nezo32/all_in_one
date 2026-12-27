using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class Restoration
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        Reload();
        LostPause();
        SwitchDuringHire(lateReceipt: false);
        SwitchDuringHire(lateReceipt: true);
        DisconnectAfterHire();
        Authority();
    }

    private static void SwitchDuringHire(bool lateReceipt)
    {
        long now = 0;
        int hires = 0, completed = 0;
        var uncertain = new List<Guid>();
        Endpoint Shop() => new(() => SessionHost.Restore(null, (_, _) => { hires++; return true; }), () => now);
        var old = Shop();
        var next = Shop();
        var peer = new Endpoint(() => throw new Exception("Client created a host"), () => now);
        peer.Uncertain += uncertain.Add;
        peer.Completed += (_, _, _) => completed++;
        old.Join(1, 1);
        peer.Join(2, 1);
        old.AcceptFrom(2, peer.Take(1));
        old.Frame();
        peer.AcceptFrom(1, old.Take(2));
        peer.Frame();
        var hire = peer.Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(peer.State.OrderLimit == 60 && peer.Submit(hire), "Pending hire in first shop");
        old.AcceptFrom(2, peer.Take(1));
        old.Frame();
        var receipt = old.Take(2);

        // The same master reopens another shop, but the pause never reaches the client.
        next.Join(1, 1);
        Check(next.Submit(next.Command(SessionAction.SetOrderLimit, 1)), "New shop limit");
        next.Frame();
        peer.AcceptFrom(1, next.Take(0));
        peer.Frame();
        if (lateReceipt)
        {
            now = 7999;
            peer.AcceptFrom(1, receipt);
            peer.Frame();
            now = 44000;
        }
        else
        {
            Check(!peer.HasFreshSnapshot && peer.Current == null && peer.Refreshing && peer.Pending == null,
                "Foreign shop broadcast left the old shop active during hire");
            now = 7999;
        }
        peer.Frame();
        Check(!peer.HasFreshSnapshot && peer.Current == null && peer.Refreshing && !peer.Submit(hire) &&
            uncertain.Single() == hire.CommandId && completed == 0, "Old hire released the new shop handshake");
        Check(peer.Outbox.All(p => SessionReply.TryRequest(p.Data, out _)), "Replayed hire after shop switch");
        while (peer.Outbox.Count > 1)
        {
            next.AcceptFrom(2, peer.Take(1));
            next.Frame();
            peer.AcceptFrom(1, next.Take(2));
            peer.Frame();
            Check(!peer.HasFreshSnapshot && peer.Current == null && peer.Refreshing,
                "Old challenge released a newer shop check");
        }
        next.AcceptFrom(2, peer.Take(1));
        next.Frame();
        peer.AcceptFrom(1, next.Take(2));
        peer.Frame();
        Check(peer.HasFreshSnapshot && peer.State.Equals(next.State) && peer.State.OrderLimit == 1 &&
            !peer.State.Roster.BuyerHired && hires == 1, "Wrong shop or duplicated hire after refresh");
        Console.WriteLine(lateReceipt ? "PASS late hire receipt cannot revive previous shop" :
            "PASS missed pause interrupts pending hire immediately");
    }

    private static void LostPause()
    {
        Sent.Clear();
        CurrentRoom = new Room(12);
        CurrentRoom.Players[1] = LocalPlayer = MasterClient = new Player(1);
        CurrentRoom.Players[2] = new Player(2);
        var transport = NetworkingClient = new LoadBalancingClient(12);
        long now = 0;
        var warnings = new List<string>();
        var saved = new ShopState { OrderLimit = 46, Roster = new RosterSnapshot(true, false, null, null) };
        using var owner = new PhotonBridge(() => SessionHost.Restore(saved, (_, _) => true),
            () => default, warnings.Add, () => now);
        var peer = new Endpoint(() => throw new Exception("Client restored a local shop"), () => now);
        int resets = 0, changes = 0;
        var uncertain = new List<Guid>();
        peer.Reset += () => resets++;
        peer.Changed += _ => changes++;
        peer.Uncertain += uncertain.Add;
        void Answer(byte[] read)
        {
            transport.Handlers.Single().Invoke(new(175, 2, new Il2CppStructArray<byte>(read)));
            owner.Update(() => true);
            peer.AcceptFrom(1, Sent[^1].Payload);
            peer.Frame();
        }
        owner.Update(() => true);
        peer.Join(2, 1);
        Answer(peer.Take(1));
        var oldReply = Sent[^1].Payload;
        var old = peer.State;
        for (int n = 0; n < 4; ++n)
        {
            now += 15000;
            owner.Update(() => true);
            peer.AcceptFrom(1, Sent[^1].Payload);
            peer.Frame();
        }
        Check(peer.HasFreshSnapshot && peer.State.Roster.BuyerHired && changes == 1,
            "Unchanged heartbeats expired the shop or rebuilt its staff");
        Sent.Clear();
        RefuseNextEvent = true;
        owner.Update(() => false);
        Check(!owner.HasFreshSnapshot && warnings.Count == 1 && Sent.Count == 0,
            "Failed pause did not close the host");
        var command = peer.Command(SessionAction.Fire, (long)EmployeeRole.Buyer);
        for (int seconds = 1; seconds <= 90; ++seconds)
        {
            now += 1000;
            owner.Update(() => false); // Drop even the successfully queued pause retries.
            if (seconds == 44)
            {
                Check(peer.Submit(command), "Premature expiry");
                peer.Take(1);
            }
            if (seconds == 45)
            {
                Check(!peer.HasFreshSnapshot, "Purchase guard remained open until the next frame");
                peer.AcceptFrom(1, SessionCodec.Encode(old));
            }
            peer.Frame();
            if (seconds >= 45)
                Check(!peer.HasFreshSnapshot && peer.Current == null && peer.Refreshing &&
                    !peer.Submit(command), "Silent host left the previous shop active");
        }
        Check(Sent.Count == 2 && Sent.All(packet => SessionReply.TryPause(packet.Payload, out var id) &&
            id == old.SessionId), "Missing or unbounded pause retries");
        var pause = Sent[^1].Payload;
        Check(resets == 1 && uncertain.Single() == command.CommandId &&
            peer.Outbox.All(packet => SessionReply.TryRequest(packet.Data, out _)), "Replayed mutation after expiry");
        var latest = peer.Outbox[^1].Data;
        Check(SessionReply.TryRequest(peer.Take(1), out var expired) &&
            !latest.SequenceEqual(SessionReply.Request(expired)), "Reused a stale read challenge");
        peer.AcceptFrom(1, oldReply);
        peer.AcceptFrom(1, SessionReply.Encode(expired, null, old));
        peer.AcceptFrom(1, SessionCodec.Encode(old));
        peer.Frame();
        Check(peer.Current == null && peer.Refreshing, "Stale read or broadcast revived an expired shop");
        peer.AcceptFrom(1, pause);
        peer.AcceptFrom(1, pause);
        peer.Frame();
        Check(resets == 1 && !peer.Outbox[^1].Data.SequenceEqual(latest),
            "Duplicate pause reset empty staff or retained an old handshake");
        saved = new ShopState { OrderLimit = 74 };
        owner.Update(() => true);
        Answer(peer.Outbox[^1].Data);
        peer.AcceptFrom(1, pause);
        peer.Frame();
        Check(peer.HasFreshSnapshot && peer.State.OrderLimit == 74 && !peer.State.Roster.BuyerHired &&
            peer.State.SessionId != old.SessionId && resets == 1, "Delayed pause invalidated the new shop");
        Console.WriteLine("PASS failed and lost pause, heartbeat, 90s silence, reset, nonce expiry and recovery");
    }

    private static void DisconnectAfterHire()
    {
        Sent.Clear();
        CurrentRoom = new Room(15);
        CurrentRoom.Players[1] = MasterClient = new Player(1);
        CurrentRoom.Players[2] = LocalPlayer = new Player(2);
        IsMasterClient = false;
        var transport = NetworkingClient = new LoadBalancingClient(15);
        int hires = 0, reads = 0;
        var owner = new Endpoint(() => SessionHost.Restore(null, (_, _) => { hires++; return true; }), () => 0);
        owner.Join(1, 1);
        using var peer = new PhotonBridge(() => throw new Exception("Client host creation"),
            () => throw new Exception("Client defaults"), message => throw new Exception(message));
        var interrupted = new List<Guid>();
        peer.Uncertain += interrupted.Add;
        void Frame() => peer.Update(() => { reads++; return false; });
        void Deliver(byte[] data) =>
            transport.Handlers.Single().Invoke(new(175, 1, new Il2CppStructArray<byte>(data)));
        void ToOwner()
        {
            owner.AcceptFrom(2, Sent[^1].Payload);
            owner.Frame();
        }
        Frame();
        ToOwner();
        Deliver(owner.Take(2));
        Frame();
        var hire = owner.Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(peer.Submit(hire), "Hire before transport failure");
        ToOwner();
        var receipt = owner.Take(2);
        var broadcast = owner.Take(0);
        NetworkingClient = null;
        Frame();
        Check(peer.Current == null && interrupted.Single() == hire.CommandId &&
            transport.Handlers.Count == 0, "Lost transport retained an unacknowledged hire");
        transport = NetworkingClient = new LoadBalancingClient(16);
        Frame();
        Check(SessionReply.TryRequest(Sent[^1].Payload, out _), "Reconnection retried a hire");
        Deliver(receipt);
        Deliver(broadcast);
        Frame();
        Check(peer.Current == null && peer.Refreshing, "Stale packets released the reconnect challenge");
        ToOwner();
        Deliver(owner.Take(2));
        Frame();
        Check(peer.Current.Equals(owner.State) && owner.State.Roster.BuyerHired && hires == 1,
            "Lost receipt caused a lost or duplicated hire");
        Check(peer.Submit(owner.Command(SessionAction.SetMinimumBalance, 632)), "Edit after reconnect");
        ToOwner();
        Deliver(owner.Take(2));
        Frame();
        Check(peer.Pending == null && peer.Current?.MinimumBalance == 632 && hires == 1 && reads == 0,
            "Reconnect lost client rights or accessed a local shop");
        Console.WriteLine("PASS transport lost after debit, no replay, fresh handshake, client edit after reconnect");
    }

    private static void Reload()
    {
        Sent.Clear();
        OfflineMode = false;
        InRoom = IsMasterClient = true;
        CurrentRoom = new Room(10);
        CurrentRoom.Players[1] = LocalPlayer = MasterClient = new Player(1);
        CurrentRoom.Players[2] = new Player(2);
        var transport = NetworkingClient = new LoadBalancingClient(10);
        var saved = new ShopState { OrderLimit = 82, DailyBudget = 4700 };
        int creations = 0, changes = 0;
        using var owner = new PhotonBridge(() =>
        {
            creations++;
            return SessionHost.Restore(saved, (_, _) => { changes++; return true; });
        }, () => default, message => throw new Exception(message));
        var peer = new Endpoint(() => throw new Exception("Client attempted restoration"), () => 0);
        int resets = 0;
        var uncertain = new List<Guid>();
        peer.Reset += () => resets++;
        peer.Uncertain += uncertain.Add;
        void Deliver(byte[] data) =>
            transport.Handlers.Single().Invoke(new(175, 2, new Il2CppStructArray<byte>(data)));
        void Sync()
        {
            Deliver(peer.Take(1));
            owner.Update(() => true);
            peer.AcceptFrom(1, Sent[^1].Payload);
            peer.Frame();
            Check(!peer.Refreshing && peer.State.Equals(owner.Current), "Client missed restored state");
        }

        owner.Update(() => false);
        Check(creations == 0 && !owner.ActiveHost && owner.Current == null && Sent.Count == 0,
            "Empty session exposed before restore");
        owner.Update(() => true);
        peer.Join(2, 1);
        Sync();
        var old = peer.State;
        var oldRead = Sent[^1].Payload;
        var hire = peer.Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(peer.Submit(hire), "Client hire before load");
        var oldHire = peer.Take(1);
        Deliver(oldHire);
        Check(owner.Submit(peer.Command(SessionAction.SetOrderLimit, 46)), "Host edit before load");
        owner.Update(() => false);
        Check(!owner.ActiveHost && owner.Current == null && owner.Pending == null && changes == 0,
            "Previous shop dispatched queued commands");
        var pause = Sent[^1].Payload;
        Check(SessionReply.TryPause(pause, out var session) && session == old.SessionId,
            "No client invalidation on load");
        peer.AcceptFrom(1, pause);
        peer.Frame();
        Check(peer.Current == null && peer.Refreshing && uncertain.Single() == hire.CommandId &&
            resets == 1 && !peer.Submit(hire), "Old confirmation or command survived pause");
        saved = new ShopState
        {
            OrderLimit = 73, UnloadingLimit = 67, DailyBudget = 2600, MinimumBalance = 100,
            Roster = new RosterSnapshot(true, false, 4, null), PickerState = new byte[8192]
        };
        saved.Invoices.Add("private-test-invoice");
        owner.Update(() => true);
        Check(creations == 2 && owner.ActiveHost && changes == 0 &&
            !owner.Host!.TryPay(EmployeeRole.Buyer, 4, 100, _ => throw new Exception("Second debit")),
            "Restoration repeated hire or payroll");
        Check(SessionCodec.TryDecodeSnapshot(Sent[^1].Payload, out var current) &&
            current.Equals(owner.Current) && current.SessionId != old.SessionId &&
            current is { OrderLimit: 73, UnloadingLimit: 67, DailyBudget: 2600, MinimumBalance: 100 },
            "Host did not broadcast only the public restored snapshot");
        peer.AcceptFrom(1, oldRead);
        peer.AcceptFrom(1, Sent[^1].Payload);
        peer.Frame();
        Check(peer.Current == null, "Stale response or unsolicited snapshot replaced challenge");
        Sync();
        peer.AcceptFrom(1, pause);
        peer.Frame();
        Check(resets == 1 && !peer.Submit(hire), "Old pause or intent entered restored shop");
        Deliver(oldHire);
        owner.Update(() => true);
        Check(changes == 0 && owner.Current.Equals(current), "Late packet changed restored shop");
        var picker = peer.Command(SessionAction.Hire, (long)EmployeeRole.Picker);
        Check(peer.Submit(picker), "No client rights after restore");
        var command = peer.Take(1);
        Deliver(command);
        Deliver(command);
        owner.Update(() => true);
        peer.AcceptFrom(1, Sent[^2].Payload);
        peer.Frame();
        Check(changes == 1 && peer.State.Equals(owner.Current) && peer.State.Roster.PickerHired &&
            peer.Pending == null, "Duplicate hire after load or no receipt");

        // Drop the pause. The new broadcast alone may request, never install, another shop.
        owner.Update(() => false);
        saved = new ShopState { DailyBudget = 9876 };
        owner.Update(() => true);
        peer.AcceptFrom(1, Sent[^1].Payload);
        peer.Frame();
        Check(peer.Refreshing && peer.Current == null && resets == 2, "Broadcast retained or installed a shop");
        Sync();
        Check(resets == 2 && peer.State.DailyBudget == 9876 && !peer.State.Roster.BuyerHired,
            "Lower version from a newly confirmed shop was ignored");
        Console.WriteLine("PASS same-room reload, lost pause, stale packets, private state, paid staff and client edits");
    }

    private static void Authority()
    {
        int reads = 0, leaves = 0;
        var warnings = new List<string>();
        using var bridge = new PhotonBridge(() => SessionHost.Restore(null, (_, _) => true),
            () => default, warnings.Add);
        bridge.RoomLeft += () => leaves++;
        bool Prepare() { reads++; return true; }
        CurrentRoom = new Room(20);
        MasterClient = new Player(1);
        LocalPlayer = new Player(2);
        IsMasterClient = false;
        bridge.Update(Prepare);
        Check(bridge.Refreshing && reads == 0, "Client opened local save");
        InRoom = false;
        bridge.Update(Prepare);
        CurrentRoom = new Room(21);
        IsMasterClient = InRoom = true;
        MasterClient = LocalPlayer;
        bridge.Update(Prepare);
        Check(bridge.Suspended && !bridge.ActiveHost && reads == 0 && leaves == 1,
            "Promoted client opened its own save after disconnect");
        CurrentRoom = new Room(22);
        MasterClient = LocalPlayer = new Player(1, HasRejoined: true);
        bridge.Update(Prepare);
        Check(bridge.Suspended && reads == 0, "Unconfirmed rejoined host resumed");
        CurrentRoom = new Room(23);
        MasterClient = LocalPlayer = new Player(1);
        bridge.Update(() => false);
        NetworkingClient = new LoadBalancingClient(50);
        bridge.Update(Prepare);
        Check(bridge.Suspended && reads == 0, "Transport replacement bypassed restore gate");
        CurrentRoom = new Room(24);
        bridge.Update(() => { Check(leaves == 4, "RoomLeft after new restore"); return Prepare(); });
        Check(reads == 1 && bridge.ActiveHost, "Fresh owner did not recover");
        IsMasterClient = false;
        MasterClient = new Player(2);
        Check(!bridge.ActiveHost, "Save remained writable between migration and next frame");
        bridge.Update(Prepare);
        MasterClient = LocalPlayer;
        IsMasterClient = true;
        bridge.Update(Prepare);
        Check(reads == 1 && bridge.Suspended && warnings.Count == 4, "Migration should pause until new room");
        CurrentRoom = new Room(25);
        bridge.Update(() => { NetworkingClient = null; return true; });
        Check(bridge.Suspended && !bridge.IsHost && bridge.Current == null,
            "Authority lost during save access created a host");
        Console.WriteLine("PASS client isolation, promotion across reconnect, gated transport, owner recovery");
    }
}
