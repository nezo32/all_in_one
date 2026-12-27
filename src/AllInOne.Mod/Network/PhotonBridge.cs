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
    private bool suspended, disposed;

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
        var source = PhotonNetwork.NetworkingClient;
        if (current == null || source == null)
        {
            Disconnect();
            return;
        }
        int actor = PhotonNetwork.LocalPlayer?.ActorNumber ?? 0;
        int authority = PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        if (room?.Pointer != current.Pointer || client?.Pointer != source.Pointer)
        {
            Disconnect();
            if (actor <= 0 || authority <= 0) return;
            room = current;
            client = source;
            local = actor;
            master = authority;
            try
            {
                handler = new Action<EventData>(OnEvent);
                client.add_EventReceived(handler);
                Enter(local, master);
            }
            catch (Exception error)
            {
                Suspend($"Session initialization failed ({error.GetType().Name}).");
                return;
            }
        }
        if (suspended) return;
        if (master != authority || local != actor)
        {
            // There is no transferable journal of committed native actions. Never replace
            // the authority with a new empty roster in the middle of a running room.
            Suspend("Room authority changed. Rejoin after reconciling the shop.");
            return;
        }
        try { Tick(); }
        catch (Exception error)
        {
            Suspend($"Session paused after an uncertain operation ({error.GetType().Name}).");
        }
    }

    protected override bool IsMember(int actor) =>
        room?.GetPlayer(actor, false) is { IsInactive: false } player && player.ActorNumber == actor;

    protected override bool Send(int target, byte[] data)
    {
        if (disposed || suspended || room == null || room.Pointer != PhotonNetwork.CurrentRoom?.Pointer ||
            master != PhotonNetwork.MasterClient?.ActorNumber || local != PhotonNetwork.LocalPlayer?.ActorNumber)
            return false;
        if (PhotonNetwork.OfflineMode) return target == 0;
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
        if (disposed || suspended || message.Code != EventCode || room == null ||
            room.Pointer != PhotonNetwork.CurrentRoom?.Pointer) return;
        try
        {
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
        Leave();
    }

    private void Disconnect()
    {
        if (client != null && handler != null) client.remove_EventReceived(handler);
        handler = null;
        client = null;
        room = null;
        suspended = false;
        Leave();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Disconnect();
    }
}
