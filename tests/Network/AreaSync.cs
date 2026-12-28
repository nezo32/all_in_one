using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Network;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class AreaSync
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static readonly DeliveryArea First = new(-6, -3, 12, 6);
    private static readonly DeliveryArea Second = new(-6, -4, 12, 7);

    private static void Packets()
    {
        var sample = new DeliveryAreaPacket(Guid.NewGuid(), Guid.NewGuid(), 1, First);
        foreach (var p in new[] { sample, sample with { Area = null }, sample with { Revision = 0, Area = null },
            sample with { Area = new(4096, -4096, .1f, 128), Nonce = default, Revision = long.MaxValue } })
        {
            var bytes = p.Encode();
            Check(DeliveryAreaPacket.TryRead(bytes, out var decoded) && p == decoded, "area roundtrip");
            for (int n = 0; n < bytes.Length; n++)
                Check(!DeliveryAreaPacket.TryRead(bytes.AsSpan(0, n), out _), "truncated area");
            Check(!DeliveryAreaPacket.TryRead(bytes.Append((byte)0).ToArray(), out _), "trailing byte");
            for (int n = 0; n < 5; n++)
            {
                bytes[n]++;
                Check(!DeliveryAreaPacket.TryRead(bytes, out _), "bad header");
                bytes[n]--;
            }
        }
        foreach (var invalid in new DeliveryArea[]
        {
            new(float.NaN, 1, 1, 1), new(0, float.NegativeInfinity, 1, 1),
            new(-4097, 0, 1, 1), new(0, 4097, 1, 1), new(0, 0, 0, 1), new(0, 0, 1, -.1f),
            new(0, 0, 129, 1), new(0, 0, 1, 129), new(0, 0, float.NaN, 1), new(0, 0, 1, float.NaN)
        })
            Check(!DeliveryAreaPacket.TryRead((sample with { Area = invalid }).Encode(), out _), "invalid area");
        var bad = sample.Encode();
        Array.Clear(bad, 37, 8);
        Check(!DeliveryAreaPacket.TryRead(bad, out _), "invalid revision");
        Check(!DeliveryAreaPacket.TryRead((sample with { Shop = default }).Encode(), out _), "empty shop");
        Check(!DeliveryAreaPacket.TryRead(new DeliveryAreaPacket(sample.Shop, default, 0, null).Encode(), out _),
            "empty challenge");
        Console.WriteLine("PASS local area wire format, sizes, origin, limits, revision, NaN and infinity");
    }

    public static void Run()
    {
        Packets();
        long now = 10;
        OfflineMode = false;
        IsMasterClient = IsConnected = InRoom = true;
        CurrentRoom = new Room(83);
        CurrentRoom.Players[1] = MasterClient = LocalPlayer = new Player(1);
        CurrentRoom.Players[2] = new Player(2);
        CurrentRoom.Players[3] = new Player(3);
        CurrentRoom.Players[4] = new Player(4, true);
        NetworkingClient = new LoadBalancingClient(83);
        Sent.Clear();
        using var bridge = new PhotonBridge(() => new SessionHost(new EmployeeRoster(), (_, _) => true),
            () => default, _ => { }, () => now);
        using var channel = new DeliveryAreaChannel(bridge, () => now, _ => { });
        bridge.Reset += channel.Reset;
        void Dispatch(int actor, byte code, byte[] bytes)
        {
            NetworkingClient!.Dispatch(new(code, actor, new Il2CppStructArray<byte>(bytes)));
            Array.Clear(bytes); // Photon recycles event buffers immediately.
        }
        DeliveryAreaPacket Latest()
        {
            var sent = Sent[^1];
            Check(sent.Code == 172, "wrong code");
            Check(DeliveryAreaPacket.TryRead(sent.Payload, out var packet), "invalid outbound area");
            return packet;
        }
        bridge.Update(() => true);
        var state = bridge.Current!.Value;
        var host = bridge.Host!;
        channel.Update(null);
        var original = Latest();
        Check(original == new DeliveryAreaPacket(state.SessionId, default, 1, null), "original area");
        RefuseNextEvent = true;
        channel.Update(First);
        now += 999;
        channel.Update(First);
        Check(Latest() == original, "pacing a failed broadcast");
        now++;
        channel.Update(First);
        var first = Latest();
        Check(first == (original with { Revision = 2, Area = First }) &&
            Sent[^1].Options.Receivers == ReceiverGroup.Others, "retry expanded");
        var read = new DeliveryAreaPacket(state.SessionId, Guid.NewGuid(), 0, null);
        int before = Sent.Count;
        foreach (int actor in new[] { -1, 0, 1, 4, 7 }) Dispatch(actor, 172, read.Encode());
        Dispatch(2, 172, (read with { Shop = Guid.NewGuid() }).Encode());
        Dispatch(2, 172, (first with { Revision = 99, Area = Second }).Encode());
        Dispatch(3, 172, read.Encode());
        CurrentRoom.Players.Remove(3);
        channel.Update(First);
        Check(Sent.Count == before && channel.Area == First, "invalid reads, host injection or departed actor");
        for (int i = 0; i < 150; i++) Dispatch(2, 172, read.Encode());
        channel.Update(Second);
        var second = first with { Revision = 3, Area = Second };
        Check(Sent.Count == before + 2 && Sent[^2].Payload.SequenceEqual(second.Encode()) &&
            Sent[^1].Options.TargetActors is [2] && Latest() == (second with { Nonce = read.Nonce }),
            "one late guest reply, same full bounds as the simultaneous broadcast");
        now += 15000;
        channel.Update(Second);
        Check(Latest() == second, "periodic repair changed revision");
        Console.WriteLine("PASS authoritative area growth, late join, pooled events, request limits, retry and periodic repair");

        CurrentRoom = new Room(84);
        CurrentRoom.Players[1] = MasterClient;
        CurrentRoom.Players[2] = LocalPlayer = new Player(2);
        CurrentRoom.Players[3] = new Player(3);
        IsMasterClient = false;
        void Join()
        {
            bridge.Update(() => true);
            Check(SessionReply.TryRequest(Sent[^1].Payload, out var id), "missing shop challenge");
            Dispatch(1, 175, SessionReply.Encode(id, null, state));
            bridge.Update(() => true);
            channel.Update(null);
            Check(!channel.HasSnapshot && Latest().Revision == 0 && Sent[^1].Options.TargetActors is [1],
                "wait for fresh area");
        }
        Join();
        var nonce = Latest().Nonce;
        var answer = first with { Nonce = nonce };
        Dispatch(3, 172, answer.Encode());
        Dispatch(1, 172, (answer with { Shop = Guid.NewGuid() }).Encode());
        Dispatch(1, 172, (answer with { Nonce = Guid.NewGuid() }).Encode());
        Dispatch(1, 171, answer.Encode());
        NetworkingClient.Dispatch(new(172, 1, null));
        Check(!channel.HasSnapshot && channel.Area == null, "spoof, old session, bad nonce or code");
        Dispatch(1, 172, second.Encode());
        Dispatch(1, 172, answer.Encode());
        Check(!channel.HasSnapshot && channel.Area == Second, "stale read racing a broadcast");
        now += 2000;
        channel.Update(null);
        Check(Latest().Nonce == nonce, "late read lost its challenge");
        var matching = second with { Nonce = nonce };
        Dispatch(1, 172, matching.Encode());
        Check(channel.HasSnapshot && channel.Area == Second, "confirmed current bounds");
        Dispatch(1, 172, first.Encode());
        Dispatch(1, 172, (second with { Area = new(-8, -4, 14, 7) }).Encode());
        Dispatch(1, 172, (first with { Revision = 88 }).Encode());
        Dispatch(1, 172, (original with { Revision = 99 }).Encode());
        Check(channel.HasSnapshot && channel.Area == Second, "rollback, contradictory revision or shrink");
        now += 30000;
        Dispatch(1, 175, SessionCodec.Encode(state));
        bridge.Update(() => true);
        now += 15000;
        Dispatch(1, 172, second.Encode());
        channel.Update(null);
        Check(!channel.HasSnapshot && Latest().Nonce != nonce, "expired area revived by broadcast");
        var renewal = Latest().Nonce;
        Dispatch(1, 172, (matching with { Nonce = renewal }).Encode());
        Check(channel.HasSnapshot, "renewal failed");
        var oldClient = NetworkingClient;
        var retired = oldClient.Handlers.Last();
        NetworkingClient = new LoadBalancingClient(85);
        Join();
        Dispatch(1, 172, (matching with { Nonce = renewal }).Encode());
        Check(oldClient.Handlers.Count == 0 && !channel.HasSnapshot && channel.Area == null, "old transport replay");
        Dispatch(1, 172, (matching with { Nonce = Latest().Nonce }).Encode());
        Check(channel.HasSnapshot, "reconnect");
        var delayed = second with { Revision = 4, Area = new(-8, -4, 14, 7) };
        retired.Invoke(new(172, 1, new Il2CppStructArray<byte>(delayed.Encode())));
        Check(channel.Area == Second, "retired callback changed current shop");
        Dispatch(1, 172, delayed.Encode());
        Check(channel.Area == delayed.Area, "active transport lost after reconnect");
        Check(host.Apply(1, new(state.SessionId, state.Version, Guid.NewGuid(), SessionAction.SetOrderLimit, 60)) ==
            CommandResult.Applied, "change a host limit");
        Dispatch(1, 175, SessionCodec.Encode(host.Snapshot()));
        var newer = delayed with { Revision = 5, Area = new(-9, -4, 15, 7) };
        Dispatch(1, 172, newer.Encode());
        bridge.Update(() => true);
        channel.Update(null);
        Check(bridge.HasFreshSnapshot && !channel.HasSnapshot && Latest().Revision == 0,
            "main channel refresh hid a newer area");
        Dispatch(1, 172, (newer with { Nonce = Latest().Nonce }).Encode());
        Check(channel.HasSnapshot && channel.Area == newer.Area, "cross-channel recovery");
        MasterClient = LocalPlayer;
        IsMasterClient = true;
        Check(!channel.HasSnapshot, "migration before next frame");
        bridge.Update(() => true);
        Check(channel.Area == null && NetworkingClient.Handlers.Count == 0, "area leaked across suspension");
        Console.WriteLine("PASS guest challenge, stale/foreign/spoofed area, timeout, migration and reconnect");
    }
}
