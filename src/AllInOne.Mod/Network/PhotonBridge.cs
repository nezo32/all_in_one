using System;
using AllInOne.Core.Session;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;

namespace AllInOne.Mod.Network;

/// <summary>Drive from Unity Update. PUN dispatches EventReceived on the same game thread.</summary>
internal sealed class PhotonBridge : SessionChannel, IDisposable
{
    private const byte EventCode = 175;
    private readonly Action<string> log;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private Room? room;
    private int local, master;
    private bool offline, suspended, disposed;

    public PhotonBridge(Func<SessionHost> createHost,
        Func<(int Order, int Unloading, long Budget, long Minimum)> defaults, Action<string> log)
        : base(createHost, defaults, () => Environment.TickCount64)
    {
        this.log = log;
    }

    public void Update()
    {
        if (disposed) return;
        var current = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom : null;
        if (current == null)
        {
            Disconnect();
            return;
        }
        if (room?.Pointer != current.Pointer) Disconnect();
        if (suspended) return;

        bool solo = PhotonNetwork.OfflineMode;
        var source = solo ? null : PhotonNetwork.NetworkingClient;
        int actor = solo ? PhotonAuthority.OfflineActor : PhotonNetwork.LocalPlayer?.ActorNumber ?? 0;
        int authority = solo ? PhotonAuthority.OfflineActor : PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        bool ready = solo || (source != null && actor > 0 && authority > 0 &&
            PhotonNetwork.IsMasterClient == (actor == authority));
        if (room != null && !offline && !solo && local != master && !ready)
        {
            // Keep the original authority binding while the transport reconnects.
            // Drop all pending commands and require a fresh challenge on return.
            Detach();
            return;
        }
        if (room != null && (!ready || offline != solo || local != actor || master != authority ||
            (IsHost && client?.Pointer != source?.Pointer)))
        {
            // A replacement client must not bypass migration checks or restart native actions.
            Suspend("Room authority changed. Rejoin after reconciling the shop.");
            return;
        }
        if (!ready) return;
        if (room == null || client?.Pointer != source?.Pointer)
        {
            Disconnect();
            room = current;
            client = source;
            offline = solo;
            local = actor;
            master = authority;
            try
            {
                if (client != null)
                {
                    handler = new Action<EventData>(OnEvent);
                    client.add_EventReceived(handler);
                }
                Enter(local, master);
            }
            catch (Exception error)
            {
                Suspend($"Session initialization failed ({error.GetType().Name}).");
                return;
            }
        }
        try { Tick(); }
        catch (Exception error)
        {
            Suspend($"Session paused after an uncertain operation ({error.GetType().Name}).");
        }
    }

    protected override bool IsMember(int actor) =>
        !offline && room?.GetPlayer(actor, false) is { IsInactive: false } player && player.ActorNumber == actor;

    protected override bool Connected => !disposed && !suspended && room != null && PhotonNetwork.InRoom &&
        room.Pointer == PhotonNetwork.CurrentRoom?.Pointer && offline == PhotonNetwork.OfflineMode &&
        (offline || (client != null && client.Pointer == PhotonNetwork.NetworkingClient?.Pointer &&
            master == PhotonNetwork.MasterClient?.ActorNumber && local == PhotonNetwork.LocalPlayer?.ActorNumber &&
            PhotonNetwork.IsMasterClient == (local == master)));

    protected override bool Send(int target, byte[] data)
    {
        if (!Connected) return false;
        if (offline) return target == 0;
        var options = new RaiseEventOptions();
        if (target == 0) options.Receivers = ReceiverGroup.Others;
        else options.TargetActors = new[] { target };
        var payload = new Il2CppStructArray<byte>(data);
        bool sent = PhotonNetwork.RaiseEvent(EventCode, payload.Cast<Il2CppSystem.Object>(),
            options, SendOptions.SendReliable);
        if (!sent) log("Photon did not queue a session packet.");
        return sent;
    }

    private void OnEvent(EventData message)
    {
        try
        {
            if (message.Code != EventCode || offline || !Connected) return;
            // EventData is pooled by Photon. Copy only the bounded binary payload.
            var data = message.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (data is { Length: >= 5 and <= 128 }) Receive(message.Sender, data.AsSpan().ToArray());
        }
        catch (Exception error)
        {
            log($"Ignoring invalid Photon session payload ({error.GetType().Name}).");
        }
    }

    private void Suspend(string reason)
    {
        suspended = true;
        log(reason);
        Detach();
    }

    private void Detach()
    {
        if (client != null && handler != null) client.remove_EventReceived(handler);
        handler = null;
        client = null;
        Leave();
    }

    private void Disconnect()
    {
        Detach();
        room = null;
        suspended = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Disconnect();
    }
}
