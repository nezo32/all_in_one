using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using AllInOne.Mod.Runtime;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;

namespace AllInOne.Mod.Racks;

// One short-lived challenge per roster. No rack data, commands, money or
// permissions are sent. Every peer independently reads the registered model.
internal sealed class XlRackRuntimePeers : IDisposable
{
    private const byte CapabilityEvent = 171;
    private enum Stage : byte { Probe, Reply, Confirm }
    private const int Poll = 5_000, Lifetime = 12_000;
    private readonly GameRuntime game;
    private readonly ShopSession transport;
    private readonly Guid shop;
    private readonly int local;
    private readonly Room room;
    private readonly LoadBalancingClient client;
    private readonly Il2CppSystem.Action<EventData> handler;
    private readonly Func<long> clock;
    private readonly Dictionary<int, (IntPtr Pointer, bool Rejoined)> roster = new();
    private readonly HashSet<int> waiting = new();
    private bool disposed;
    private long next, expires, awaiting;
    private Guid ticket;
    private Model model;

    private XlRackRuntimePeers(GameRuntime game, Guid shop, ShopSession transport, int local,
        Room room, LoadBalancingClient client, Func<long> clock)
    {
        this.game = game;
        this.shop = shop;
        this.transport = transport;
        this.local = local;
        this.room = room;
        this.client = client;
        this.clock = clock;
        handler = new Action<EventData>(OnEvent);
        client.add_EventReceived(handler);
    }

    internal static XlRackRuntimePeers? Attach(GameRuntime game, Guid shop, ShopSession transport,
        Func<long>? clock = null)
    {
        if (!transport.Active || transport.Offline || shop == Guid.Empty ||
            PhotonNetwork.CurrentRoom is not { } room || room.Pointer != transport.Room ||
            PhotonNetwork.NetworkingClient is not { } client ||
            PhotonNetwork.LocalPlayer is not { ActorNumber: > 0 } player) return null;
        return new XlRackRuntimePeers(game, shop, transport, player.ActorNumber, room, client,
            clock ?? (() => Environment.TickCount64));
    }

    internal bool Connected => !disposed && shop == game.XlSession && transport == PhotonAuthority.Current &&
        client.Pointer == PhotonNetwork.NetworkingClient?.Pointer &&
        PhotonNetwork.MasterClient is { ActorNumber: 1, IsInactive: false, HasRejoined: false } &&
        PhotonNetwork.LocalPlayer is { IsInactive: false } self && self.ActorNumber == local &&
        PhotonNetwork.IsMasterClient == (local == 1);

    // Revalidate by actor and native identity. A departure and join can leave
    // PlayerCount unchanged. Never count an inactive actor as a positive vote.
    private bool SameRoster()
    {
        if (roster.Count == 0 || roster.Count != room.PlayerCount) return false;
        foreach (var pair in roster)
            if (room.GetPlayer(pair.Key, false) is not { IsInactive: false } member ||
                member.ActorNumber != pair.Key || (member.Pointer, member.HasRejoined) != pair.Value) return false;
        return true;
    }

    private void Invalidate()
    {
        ticket = default;
        expires = next = awaiting = 0;
        waiting.Clear();
        roster.Clear();
    }

    internal bool Confirmed
    {
        get
        {
            if (!Connected || !game.XlReady || !Model.Read(out var live) || model != live ||
                (local == 1 && !SameRoster()))
            {
                Invalidate();
                return false;
            }
            return clock() < expires;
        }
    }

    internal void Update()
    {
        if (local != 1 || clock() < next || !Connected || !game.XlReady) return;
        long now = clock();
        if (!Model.Read(out var live))
        {
            Invalidate();
            next = now + 1000;
            return;
        }
        if (model != live || !SameRoster())
        {
            Invalidate();
            model = live;
            var players = PhotonNetwork.PlayerList;
            if (players == null || players.Length != room.PlayerCount) return;
            foreach (var player in players)
            {
                if (player is not { ActorNumber: > 0, IsInactive: false } ||
                    !roster.TryAdd(player.ActorNumber, (player.Pointer, player.HasRejoined)))
                {
                    Invalidate();
                    next = now + 1000;
                    return;
                }
            }
            if (!roster.ContainsKey(local) || !SameRoster())
            {
                Invalidate();
                return;
            }
        }
        waiting.Clear();
        foreach (int actor in roster.Keys)
            if (actor != local) waiting.Add(actor);
        next = now + Poll;
        if (waiting.Count == 0) { expires = now + Lifetime; return; }
        ticket = Guid.NewGuid();
        if (!Send(model.Encode(shop, ticket, Stage.Probe), ReceiverGroup.Others))
        {
            Invalidate();
            next = now + 1000;
        }
    }

    private static bool Send(byte[] data, ReceiverGroup receivers) =>
        PhotonNetwork.RaiseEvent(CapabilityEvent, new Il2CppStructArray<byte>(data).Cast<Il2CppSystem.Object>(),
            new RaiseEventOptions { Receivers = receivers }, SendOptions.SendReliable);

    private void OnEvent(EventData message)
    {
        try
        {
            if (disposed) return;
            if (message.Code != CapabilityEvent)
            {
                // A reconnect may reuse both actor number and native player object,
                // even if it finishes entirely between two Update calls.
                if (message.Code == EventCode.Join || message.Code == EventCode.Leave) Invalidate();
                return;
            }
            if (!Connected || !game.XlReady || message.Sender == local ||
                (local == 1 ? !waiting.Contains(message.Sender) : message.Sender != 1) ||
                room.GetPlayer(message.Sender, false) is not { IsInactive: false } member ||
                member.ActorNumber != message.Sender) return;
            var bytes = message.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (bytes is not { Length: > Model.Header and <= Model.MaxLength }) return;
            var data = bytes.AsSpan();
            long now = clock();
            if (local == 1)
            {
                if (now >= next || !SameRoster() || !Model.Read(out var live) || live != model ||
                    !data.SequenceEqual(model.Encode(shop, ticket, Stage.Reply))) return;
                waiting.Remove(message.Sender);
                if (waiting.Count == 0)
                {
                    if (Send(model.Encode(shop, ticket, Stage.Confirm), ReceiverGroup.Others))
                        expires = now + Lifetime;
                    else Invalidate();
                }
                return;
            }
            // A guest's own successful send is not proof that the host has
            // observed every peer. Accept a single confirmation for this round.
            if (data[4] == (byte)Stage.Confirm)
            {
                if (now >= awaiting || !Model.Read(out var prepared) || prepared != model ||
                    !data.SequenceEqual(model.Encode(shop, ticket, Stage.Confirm))) return;
                awaiting = 0;
                expires = now + Lifetime;
                return;
            }
            var challenge = new Guid(data.Slice(5, 16));
            if (now < next || challenge == Guid.Empty || challenge == ticket ||
                !Model.MatchesHost(data, shop, challenge)) return;
            if (XlRackCatalog.NetworkKey == null)
            {
                next = now + 1000;
                XlRackCatalog.PrepareNetwork(Model.Utf8.GetString(data[Model.Header..]));
            }
            if (!Model.Read(out var current) ||
                !data.SequenceEqual(current.Encode(shop, challenge, Stage.Probe))) return;
            next = now + 1000;
            if (!Send(current.Encode(shop, challenge, Stage.Reply), ReceiverGroup.MasterClient)) return;
            ticket = challenge;
            model = current;
            awaiting = now + Poll;
        }
        catch (Exception) { Invalidate(); } // Never let a foreign payload escape a PUN callback.
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        client.remove_EventReceived(handler);
    }

    private readonly record struct Model(int Slots, float X, float Y, float Z, float Cost, string Key)
    {
        internal static readonly UTF8Encoding Utf8 = new(false, true);
        internal const int Header = 5 + 4 * 16 + 8 * 4, MaxLength = Header + 256;

        internal static bool Read(out Model model)
        {
            model = default;
            if (!XlRackCatalog.TryGet(out var rack, out var slots, out var offset) || slots <= 0 ||
                rack.ID != XlRackSpec.Id || !(rack.Cost > 0) || !float.IsFinite(rack.Cost) ||
                !(offset.sqrMagnitude > 0) || !float.IsFinite(offset.sqrMagnitude) ||
                XlRackCatalog.NetworkKey is not { Length: > 0 and <= 256 } key ||
                Utf8.GetByteCount(key) > MaxLength - Header) return false;
            model = new Model(slots, offset.x, offset.y, offset.z, rack.Cost, key);
            return true;
        }

        // Only a current host on matching builds may suggest the native pool key.
        // The catalogue separately verifies the corresponding base resource.
        internal static bool MatchesHost(ReadOnlySpan<byte> data, Guid shop, Guid ticket)
        {
            Span<byte> expected = stackalloc byte[81];
            Prefix(expected, shop, ticket, Stage.Probe);
            return data.StartsWith(expected);
        }

        private static void Prefix(Span<byte> data, Guid shop, Guid ticket, Stage stage)
        {
            data[0] = (byte)'A';
            data[1] = (byte)'X';
            data[2] = (byte)'L';
            data[3] = 1;
            data[4] = (byte)stage;
            ticket.TryWriteBytes(data[5..]);
            shop.TryWriteBytes(data[21..]);
            typeof(XlRackRuntime).Module.ModuleVersionId.TryWriteBytes(data[37..]);
            typeof(XlRackSpec).Module.ModuleVersionId.TryWriteBytes(data[53..]);
            BinaryPrimitives.WriteInt32LittleEndian(data[69..], XlRackSpec.Schema);
            BinaryPrimitives.WriteInt32LittleEndian(data[73..], XlRackSpec.BaseId);
            BinaryPrimitives.WriteInt32LittleEndian(data[77..], XlRackSpec.Id);
        }

        // Compare the complete canonical packet, including direction, nonce,
        // session, both binary identities, native pool key and exact geometry.
        internal byte[] Encode(Guid shop, Guid ticket, Stage stage)
        {
            var bytes = new byte[Header + Utf8.GetByteCount(Key)];
            var data = bytes.AsSpan();
            Prefix(data, shop, ticket, stage);
            BinaryPrimitives.WriteInt32LittleEndian(data[81..], Slots);
            BinaryPrimitives.WriteSingleLittleEndian(data[85..], X);
            BinaryPrimitives.WriteSingleLittleEndian(data[89..], Y);
            BinaryPrimitives.WriteSingleLittleEndian(data[93..], Z);
            BinaryPrimitives.WriteSingleLittleEndian(data[97..], Cost);
            Utf8.GetBytes(Key.AsSpan(), data[Header..]);
            return bytes;
        }
    }
}
