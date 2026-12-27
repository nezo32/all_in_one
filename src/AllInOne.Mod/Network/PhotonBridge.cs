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
    private readonly Func<bool>? hostPaused;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private Room? room;
    private ShopSession session;
    private int local, master;
    private bool offline, suspended, disposed;
    private Guid pausedSession;
    private long nextPause;
    private int pauseAttempts;

    public PhotonBridge(Func<SessionHost> createHost,
        Func<(int Order, int Unloading, long Budget, long Minimum)> defaults, Action<string> log,
        Func<long>? clock = null, Func<bool>? hostPaused = null)
        : base(createHost, defaults, clock ?? (() => Environment.TickCount64))
    {
        this.log = log;
        this.hostPaused = hostPaused;
    }

    protected override bool HostPaused => IsHost && hostPaused?.Invoke() == true;
    public bool ActiveHost => IsHost && !HostPaused && Connected;
    public bool Suspended => suspended;
    public event Action? RoomLeft;

    // A promoted client may reconnect with a new room wrapper and no local history.
    // Allow only the initial actor of a fresh online room to bind a local save.
    private static bool OriginalMaster => PhotonNetwork.MasterClient is
        { ActorNumber: 1, HasRejoined: false, IsInactive: false };

    public void Update(Func<bool> prepareHost)
    {
        if (disposed) return;
        var current = PhotonAuthority.Current;
        if (!current.Active)
        {
            Disconnect();
            return;
        }
        if (session.Room != current.Room || session.Generation != current.Generation) Disconnect();
        if (suspended) return;

        bool solo = current.Offline;
        var source = solo ? null : PhotonNetwork.NetworkingClient;
        int actor = solo ? PhotonAuthority.OfflineActor : PhotonNetwork.LocalPlayer?.ActorNumber ?? 0;
        int authority = solo ? PhotonAuthority.OfflineActor : PhotonNetwork.MasterClient?.ActorNumber ?? 0;
        bool ready = solo || (source != null && actor > 0 && authority > 0 &&
            PhotonNetwork.IsMasterClient == (actor == authority));
        if (session.Active && !offline && !solo && local != master && !ready)
        {
            // Keep the original authority binding while the transport reconnects.
            // Drop all pending commands and require a fresh challenge on return.
            Detach();
            return;
        }
        if (session.Active && (!ready || offline != solo || local != actor || master != authority ||
            (local == master && client?.Pointer != source?.Pointer)))
        {
            // A replacement client must not bypass migration checks or restart native actions.
            Suspend("Room authority changed. Rejoin after reconciling the shop.");
            return;
        }
        if (!ready) return;
        if (!session.Active || client?.Pointer != source?.Pointer)
        {
            Detach();
            session = current;
            room = solo ? null : PhotonNetwork.CurrentRoom;
            client = source;
            offline = solo;
            local = actor;
            master = authority;
            if (!solo && !OriginalMaster)
            {
                Suspend("Shop owner unconfirmed. The original host must open a new room.");
                return;
            }
            try
            {
                if (client != null)
                {
                    handler = new Action<EventData>(OnEvent);
                    client.add_EventReceived(handler);
                }
                if (local != master) Enter(local, master);
            }
            catch (Exception error)
            {
                Suspend($"Session initialization failed ({error.GetType().Name}).");
                return;
            }
        }
        try
        {
            if (!Connected)
            {
                Suspend("Shop authority lost. The original host must reopen the shop.");
                return;
            }
            if (local == master)
            {
                // Bind and restore before dispatching even the first queued command.
                // A reload can replace the session without replacing the Photon room.
                bool prepared = prepareHost();
                if (!Connected)
                {
                    Suspend("Shop authority changed during restore. The original host must reopen the shop.");
                    return;
                }
                if (!prepared)
                {
                    if (!offline && Current is { } previous && pausedSession != previous.SessionId)
                    {
                        pausedSession = previous.SessionId;
                        nextPause = Now;
                        pauseAttempts = 3;
                    }
                    // A readiness gap freezes the live host, its command queue and
                    // replay guards. A load or a different shop still drops them.
                    if (!HostPaused) Leave();
                    // Bound retries even when Photon cannot queue the event.
                    // Clients also expire their copy independently of this notification.
                    if (pauseAttempts > 0 && Now >= nextPause)
                    {
                        pauseAttempts--;
                        nextPause = Now + (Send(0, SessionReply.Pause(pausedSession)) ? 3000 : 1000);
                    }
                    return;
                }
                pauseAttempts = 0;
                pausedSession = default;
                if (Host == null)
                {
                    Enter(local, master);
                    Publish();
                }
            }
            Tick();
        }
        catch (Exception error)
        {
            Suspend($"Session paused after an uncertain operation ({error.GetType().Name}).");
        }
    }

    protected override bool IsMember(int actor) =>
        !offline && room?.GetPlayer(actor, false) is { IsInactive: false } player && player.ActorNumber == actor;

    protected override bool Connected => !disposed && !suspended && session.Active && session == PhotonAuthority.Current &&
        (offline || (OriginalMaster && client != null && client.Pointer == PhotonNetwork.NetworkingClient?.Pointer &&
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
        pauseAttempts = 0;
        pausedSession = default;
        if (client != null && handler != null) client.remove_EventReceived(handler);
        handler = null;
        client = null;
        Leave();
    }

    private void Disconnect()
    {
        if (!session.Active) return;
        Detach();
        room = null;
        session = default;
        suspended = false;
        RoomLeft?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Disconnect();
    }
}
