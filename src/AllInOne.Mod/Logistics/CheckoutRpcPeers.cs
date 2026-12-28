using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;

namespace AllInOne.Mod.Logistics;

// Only a client that has already received the mod's current shop snapshot
// probes its master. A probe cannot buy anything or reset a replay guard.
internal sealed class CheckoutRpcPeers : IDisposable
{
    private const byte Code = 170;
    private const byte Version = 2; // Both sides must support cart fingerprints.
    private const int Probe = 36, Reply = Probe + 24;
    private readonly Func<Guid> session;
    private readonly Func<long> clock;
    private readonly Il2CppSystem.Action<EventData> handler;
    private readonly Dictionary<int, Peer> peers = new();
    private LoadBalancingClient? client;
    private IntPtr room;
    private int actor;
    private Guid shop, nonce, channel;
    private long next, sequence, expires;

    private sealed class Peer
    {
        public readonly IntPtr Pointer;
        public readonly bool Rejoined;
        public readonly Guid Channel = Guid.NewGuid();
        public long Last;

        public Peer(Player player) => (Pointer, Rejoined) = (player.Pointer, player.HasRejoined);
        public bool Matches(Player player) => Pointer == player.Pointer && Rejoined == player.HasRejoined;
    }

    public CheckoutRpcPeers(Func<Guid> session, Func<long> clock)
    {
        this.session = session;
        this.clock = clock;
        handler = new Action<EventData>(OnEvent);
    }

    private static bool Available => Code != KickManager.KickEventCode &&
        Code != Workbench.Wolfsbane.Multiplayer.NetworkedAnimation.PlayAnimationEventCode &&
        Code != Photon.Pun.UtilityScripts.PunTurnManager.EvMove &&
        Code != Photon.Pun.UtilityScripts.PunTurnManager.EvFinalMove;

    private static Player? Member(int id) =>
        PhotonNetwork.CurrentRoom?.GetPlayer(id, false) is { IsInactive: false } player &&
        player.ActorNumber == id ? player : null;

    private bool Connected => client != null && PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode &&
        room == PhotonNetwork.CurrentRoom?.Pointer && client.Pointer == PhotonNetwork.NetworkingClient?.Pointer &&
        PhotonNetwork.MasterClient is { ActorNumber: 1, IsInactive: false, HasRejoined: false } master &&
        master.Pointer == Member(1)?.Pointer && PhotonNetwork.IsMasterClient == (actor == 1) &&
        PhotonNetwork.LocalPlayer is { IsInactive: false } local && local.ActorNumber == actor &&
        local.Pointer == Member(actor)?.Pointer && shop == session();

    public void Update()
    {
        if (client != null && !Connected) Dispose();
        if (client == null)
        {
            if (!PhotonNetwork.InRoom || PhotonNetwork.OfflineMode || session() == Guid.Empty ||
                PhotonNetwork.NetworkingClient is not { } source || PhotonNetwork.CurrentRoom is not { } current ||
                PhotonNetwork.LocalPlayer is not { ActorNumber: > 0 } local || !Available) return;
            shop = session();
            actor = local.ActorNumber;
            room = current.Pointer;
            source.add_EventReceived(handler);
            client = source;
            if (!Connected) { Dispose(); return; }
        }
        if (actor == 1 || clock() < next) return;
        next = clock() + 3_000;
        nonce = Guid.NewGuid();
        var data = new byte[Probe];
        data[0] = (byte)'A';
        data[1] = (byte)'I';
        data[2] = (byte)'C';
        data[3] = Version;
        shop.TryWriteBytes(data.AsSpan(4));
        nonce.TryWriteBytes(data.AsSpan(20));
        Send(1, data);
    }

    private static void Send(int target, byte[] data) =>
        PhotonNetwork.RaiseEvent(Code, new Il2CppStructArray<byte>(data).Cast<Il2CppSystem.Object>(),
            new RaiseEventOptions { TargetActors = new[] { target } }, SendOptions.SendReliable);

    private void OnEvent(EventData message)
    {
        try
        {
            int sender = message.Sender;
            if (message.Code == EventCode.Join || message.Code == EventCode.Leave)
            {
                peers.Remove(sender);
                if (sender == actor || sender == 1) Dispose();
                return;
            }
            if (message.Code != Code || sender == actor || !Connected || Member(sender) is not { } player ||
                (actor != 1 && sender != 1)) return;
            var payload = message.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (payload == null || payload.Length != (actor == 1 ? Probe : Reply)) return;
            var data = payload.AsSpan();
            if (data[0] != 'A' || data[1] != 'I' || data[2] != 'C' || data[3] != Version ||
                new Guid(data.Slice(4, 16)) != shop) return;
            var challenge = new Guid(data.Slice(20, 16));
            if (challenge == Guid.Empty) return;
            if (actor == 1)
            {
                if (!peers.TryGetValue(sender, out var peer) || !peer.Matches(player))
                    peers[sender] = peer = new Peer(player);
                var answer = new byte[Reply];
                data.CopyTo(answer);
                peer.Channel.TryWriteBytes(answer.AsSpan(Probe));
                BinaryPrimitives.WriteInt64LittleEndian(answer.AsSpan(Probe + 16), peer.Last);
                Send(sender, answer);
            }
            else if (challenge == nonce && clock() < next)
            {
                nonce = default;
                channel = new Guid(data.Slice(Probe, 16));
                sequence = Math.Max(sequence, BinaryPrimitives.ReadInt64LittleEndian(data.Slice(Probe + 16)));
                expires = clock() + 10_000;
            }
        }
        catch (Exception) { /* Ignoring an invalid probe cannot authorize a purchase. */ }
    }

    // The lifetime limits use of a capability, never the life of a consumed ID.
    // A lost send leaves a gap. Repeating a probe for this actor keeps Last.
    public CheckoutTicket? Prepare(int view, bool tablet) =>
        actor > 1 && channel != Guid.Empty && clock() < expires && sequence < long.MaxValue && Connected
            ? new CheckoutTicket(shop, channel, 0, actor, view, tablet) : null;

    // Nested Request calls can reach RaiseEventInternal before their parent.
    // Number the first matching send, and reuse it for copies of that request.
    public CheckoutTicket Number(CheckoutTicket t) =>
        t.Sequence != 0 ? t : t with { Sequence = checked(++sequence) };

    public bool Sending(CheckoutTicket t) => t.Shop == shop && actor == t.Actor && channel == t.Channel && Connected;

    public bool Receiving(CheckoutTicket t) => actor == 1 && shop == t.Shop && Connected &&
        peers.TryGetValue(t.Actor, out var peer) && t.Channel == peer.Channel &&
        Member(t.Actor) is { } member && peer.Matches(member);

    public bool Reserve(CheckoutTicket t, Player sender)
    {
        if (sender.ActorNumber != t.Actor || !Receiving(t)) return false;
        var peer = peers[t.Actor];
        if (!peer.Matches(sender) || sender.IsInactive || t.Sequence <= peer.Last) return false;
        peer.Last = t.Sequence;
        return true;
    }

    public void Dispose()
    {
        var source = client;
        client = null;
        peers.Clear();
        channel = nonce = shop = default;
        // Keep issued (including unsent) numbers over a replica refresh. The
        // same actor can rejoin the very same channel before the host notices.
        expires = next = 0;
        source?.remove_EventReceived(handler);
    }
}

internal readonly record struct CheckoutTicket(Guid Shop, Guid Channel, long Sequence, int Actor, int View, bool Tablet)
{
    private const int Header = 49;
    public const int Size = Header + CheckoutRpcCart.Size;
    public byte[]? Contents { get; init; } = null;

    public bool MatchesCart(MarketShoppingCart cart) =>
        Contents != null && CheckoutRpcCart.Capture(cart) is { } actual && actual.AsSpan().SequenceEqual(Contents);

    public byte[] Encode()
    {
        if (Contents is not { Length: CheckoutRpcCart.Size }) throw new InvalidOperationException();
        var data = new byte[Size];
        Shop.TryWriteBytes(data);
        Channel.TryWriteBytes(data.AsSpan(16));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(32), Sequence);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), Actor);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(44), View);
        data[48] = Tablet ? (byte)1 : (byte)0;
        Contents.CopyTo(data, Header);
        return data;
    }

    public static CheckoutTicket Decode(ReadOnlySpan<byte> data) => new(new Guid(data[..16]), new Guid(data[16..32]),
        BinaryPrimitives.ReadInt64LittleEndian(data[32..]), BinaryPrimitives.ReadInt32LittleEndian(data[40..]),
        BinaryPrimitives.ReadInt32LittleEndian(data[44..]), data[48] == 1) { Contents = data[Header..].ToArray() };
}
