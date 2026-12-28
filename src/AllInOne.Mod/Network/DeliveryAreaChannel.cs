using System;
using System.Collections.Generic;
using AllInOne.Mod.Delivery;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using static System.Buffers.Binary.BinaryPrimitives;

namespace AllInOne.Mod.Network;

// Revision zero is a read. A nonempty nonce ties the initial snapshot to this
// connection, even when the guest rejoins the same shop and the same master.
internal readonly record struct DeliveryAreaPacket(Guid Shop, Guid Nonce, long Revision, DeliveryArea? Area)
{
    private const int Read = 37, Original = Read + 8;
    internal const int MaxLength = Original + 16;
    private static byte Kind(int length) => length == Read ? (byte)1 : length == Original ? (byte)2 : (byte)3;

    public byte[] Encode()
    {
        if (Revision < 0 || (Revision == 0 && Area != null)) throw new InvalidOperationException();
        var data = new byte[Revision == 0 ? Read : Area == null ? Original : MaxLength];
        data[0] = (byte)'A';
        data[1] = (byte)'I';
        data[2] = (byte)'O';
        data[3] = 1;
        data[4] = Kind(data.Length);
        Shop.TryWriteBytes(data.AsSpan(5));
        Nonce.TryWriteBytes(data.AsSpan(21));
        if (Revision > 0) WriteInt64LittleEndian(data.AsSpan(Read), Revision);
        if (Area is { } area)
        {
            WriteSingleLittleEndian(data.AsSpan(Original), area.X);
            WriteSingleLittleEndian(data.AsSpan(Original + 4), area.Z);
            WriteSingleLittleEndian(data.AsSpan(Original + 8), area.Width);
            WriteSingleLittleEndian(data.AsSpan(Original + 12), area.Height);
        }
        return data;
    }

    public static bool TryRead(ReadOnlySpan<byte> data, out DeliveryAreaPacket packet)
    {
        packet = default;
        if (data.Length is not (Read or Original or MaxLength) ||
            data[0] != 'A' || data[1] != 'I' || data[2] != 'O' || data[3] != 1 ||
            data[4] != Kind(data.Length)) return false;
        Guid shop = new(data.Slice(5, 16)), nonce = new(data.Slice(21, 16));
        if (shop == Guid.Empty) return false;
        long revision = data.Length == Read ? 0 : ReadInt64LittleEndian(data[Read..]);
        if (data.Length == Read ? nonce == Guid.Empty : revision <= 0) return false;
        DeliveryArea? area = null;
        if (data.Length == MaxLength)
        {
            area = new DeliveryArea(ReadSingleLittleEndian(data[Original..]),
                ReadSingleLittleEndian(data[(Original + 4)..]), ReadSingleLittleEndian(data[(Original + 8)..]),
                ReadSingleLittleEndian(data[(Original + 12)..]));
            if (!area.Value.IsValid) return false;
        }
        packet = new(shop, nonce, revision, area);
        return true;
    }
}

// The main channel owns room membership, shop identity and suspension. This
// stream only replicates confirmed local bounds, never boxes or purchase actions.
internal sealed class DeliveryAreaChannel : IDisposable
{
    private const byte EventCode = 172;
    private const int BroadcastInterval = 15000, Lifetime = 3 * BroadcastInterval;
    private readonly PhotonBridge bridge;
    private readonly Func<long> clock;
    private readonly Action<string> log;
    private readonly Dictionary<int, Guid> requests = new();
    private readonly HashSet<int> responded = new();
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private Guid shop, challenge;
    private long revision, nextSend, validUntil, windowEnd, subscription;

    public DeliveryAreaChannel(PhotonBridge bridge, Func<long> clock, Action<string> log)
    {
        this.bridge = bridge;
        this.clock = clock;
        this.log = log;
    }

    public DeliveryArea? Area { get; private set; }
    public bool HasSnapshot => revision > 0 && challenge == Guid.Empty && clock() < validUntil &&
        bridge.Current?.SessionId == shop && bridge.HasFreshSnapshot;

    public void Update(DeliveryArea? applied)
    {
        if (!bridge.HasFreshSnapshot || bridge.Current is not { } state || PhotonAuthority.IsOfflineRoom) return;
        if (shop != state.SessionId)
        {
            Reset();
            shop = state.SessionId;
            client = PhotonNetwork.NetworkingClient!;
            // A queued callback can outlive removal, including a reconnect to
            // the same shop with the same actor numbers and revision range.
            long generation = subscription;
            handler = new Action<EventData>(message =>
            {
                if (generation == subscription) Receive(message);
            });
            client.add_EventReceived(handler);
        }
        long now = clock();
        if (bridge.IsHost)
        {
            if (applied is { IsValid: false }) return;
            if (revision == 0 || Area != applied)
            {
                Area = applied;
                revision++;
                nextSend = now;
            }
            if (now >= nextSend)
                nextSend = now + (Send(0, new(shop, Guid.Empty, revision, Area)) ? BroadcastInterval : 1000);
            if (requests.Count == 0) return;
            foreach (var (actor, nonce) in requests)
                if (Member(actor)) Send(actor, new(shop, nonce, revision, Area));
            requests.Clear();
            return;
        }

        if (now >= validUntil)
        {
            challenge = Guid.NewGuid();
            validUntil = now + Lifetime;
            nextSend = now;
        }
        if (challenge != Guid.Empty && now >= nextSend)
        {
            Send(PhotonNetwork.MasterClient!.ActorNumber, new(shop, challenge, 0, null));
            nextSend = now + 2000;
        }
    }

    private static bool Member(int actor) => actor > 0 && actor != PhotonNetwork.LocalPlayer?.ActorNumber &&
        PhotonNetwork.CurrentRoom?.GetPlayer(actor, false) is { IsInactive: false } player && player.ActorNumber == actor;

    private void Receive(EventData message)
    {
        try
        {
            if (message.Code != EventCode || shop == Guid.Empty || bridge.Current?.SessionId != shop ||
                !Member(message.Sender) ||
                (!bridge.IsHost && message.Sender != PhotonNetwork.MasterClient?.ActorNumber)) return;
            var data = message.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (data is not { Length: > 0 and <= DeliveryAreaPacket.MaxLength } ||
                !DeliveryAreaPacket.TryRead(data.AsSpan(), out var packet) || packet.Shop != shop)
                return;
            long now = clock();
            if (bridge.IsHost)
            {
                if (packet.Revision != 0 || !bridge.HasFreshSnapshot) return;
                if (now >= windowEnd)
                {
                    responded.Clear();
                    windowEnd = now + 1000;
                }
                if (requests.Count < 32 && responded.Count < 32 && responded.Add(message.Sender))
                    requests[message.Sender] = packet.Nonce;
                return;
            }
            if (now >= validUntil || packet.Revision == 0 || packet.Revision < revision ||
                (packet.Nonce != Guid.Empty && packet.Nonce != challenge) ||
                (packet.Revision == revision && packet.Area != Area) ||
                (Area is { } known && packet.Area?.Contains(known) != true)) return;
            if (!bridge.HasFreshSnapshot)
            {
                // A concurrent main-channel update may revoke freshness just
                // before these bounds arrive. Require another area read.
                validUntil = 0;
                return;
            }
            // Keep a newer broadcast seen during a read. An older reply must
            // not release checkout, even for one frame. No native calls here.
            Area = packet.Area;
            revision = packet.Revision;
            if (packet.Nonce != Guid.Empty) challenge = Guid.Empty;
            if (challenge == Guid.Empty) validUntil = now + Lifetime;
        }
        catch (Exception error)
        {
            log($"Ignoring invalid delivery area packet ({error.GetType().Name}).");
        }
    }

    private bool Send(int target, DeliveryAreaPacket packet)
    {
        if (!bridge.HasFreshSnapshot || bridge.Current?.SessionId != shop) return false;
        try
        {
            var options = new RaiseEventOptions();
            if (target == 0) options.Receivers = ReceiverGroup.Others;
            else options.TargetActors = new[] { target };
            var payload = new Il2CppStructArray<byte>(packet.Encode());
            return PhotonNetwork.RaiseEvent(EventCode, payload.Cast<Il2CppSystem.Object>(), options, SendOptions.SendReliable);
        }
        catch (Exception error)
        {
            log($"Cannot send delivery area ({error.GetType().Name}).");
            return false;
        }
    }

    public void Reset()
    {
        subscription++;
        shop = challenge = default;
        Area = null;
        revision = nextSend = validUntil = windowEnd = 0;
        requests.Clear();
        responded.Clear();
        try
        {
            if (client != null && handler != null) client.remove_EventReceived(handler);
        }
        catch (Exception error)
        {
            log($"Cannot detach delivery area listener ({error.GetType().Name}).");
        }
        handler = null;
        client = null;
    }

    public void Dispose() => Reset();
}
