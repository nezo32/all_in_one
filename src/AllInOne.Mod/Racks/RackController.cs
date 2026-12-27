extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Network;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine.InputSystem;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

// Game-thread only. PUN owns both sections, placement, boxes and saving. We
// replicate only the player's decision to join or separate two placed racks.
internal sealed class RackController : IDisposable
{
    private const byte EventCode = 174;
    private readonly Action<string> log;
    private readonly Func<bool> hostReady;
    private readonly Dictionary<RackPair, RackFrame> frames = new();
    private RackLayout layout = new();
    private RackPairs pairs => layout.Pairs;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private Room? room;
    private ShopSession session;
    private RackSurvey? survey;
    private int master, lastRevision;
    private long nextScan, nextSync;
    private bool disposed, failed, offline, owner;
    public int Count => frames.Count;

    public RackController(Action<string> log, Func<bool> hostReady)
    {
        this.log = log;
        this.hostReady = hostReady;
    }

    public void Restore(ShopState state)
    {
        if (disposed || !PhotonAuthority.IsLocalMaster)
            throw new InvalidOperationException("Only the shop owner can restore XL racks.");
        Reset();
        layout = new RackLayout(state, lastRevision);
        owner = true;
        // Bind immediately. The first Update may follow a save request.
        var current = PhotonAuthority.Current;
        Attach(current, current.Offline ? PhotonAuthority.OfflineActor :
            PhotonNetwork.MasterClient?.ActorNumber ?? throw new InvalidOperationException("XL rack owner missing."));
    }

    public void Capture(ShopState state)
    {
        if (disposed || !owner || !hostReady() || !session.Active || !PhotonAuthority.IsLocalMaster ||
            session != PhotonAuthority.Current ||
            (!offline && (master != PhotonNetwork.MasterClient?.ActorNumber ||
                          client?.Pointer != PhotonNetwork.NetworkingClient?.Pointer)))
            throw new InvalidOperationException("XL rack authority changed.");
        // A native save may occur between two scans, including immediately after a move.
        RefreshChoices();
        layout.Capture(state);
    }

    private void Attach(ShopSession current, int host)
    {
        session = current;
        room = current.Offline ? null : PhotonNetwork.CurrentRoom;
        client = current.Offline ? null : PhotonNetwork.NetworkingClient;
        master = host;
        offline = current.Offline;
        survey = new RackSurvey();
        if (client != null)
        {
            handler = new Action<EventData>(OnEvent);
            client.add_EventReceived(handler);
        }
    }

    public void Update()
    {
        if (disposed) return;
        try
        {
            var current = PhotonAuthority.Current;
            bool local = current.Offline;
            var source = local ? null : PhotonNetwork.NetworkingClient;
            int host = local ? PhotonAuthority.OfflineActor :
                !current.Active ? 0 : PhotonNetwork.MasterClient?.ActorNumber ?? 0;
            if (current != session || (session.Active && source?.Pointer != client?.Pointer))
            {
                Reset();
                // Only Restore can activate a host. A new room or transport
                // must not turn an unbound client into a shop owner.
                if (!current.Active || local || source == null || host <= 0 || PhotonAuthority.IsLocalMaster) return;
                Attach(current, host);
            }
            if (!session.Active || failed || host <= 0) return;
            if (!local && (PhotonNetwork.LocalPlayer?.ActorNumber is not > 0 ||
                (PhotonNetwork.LocalPlayer.ActorNumber == host) != PhotonAuthority.IsLocalMaster)) return;
            if (master != host || owner != PhotonAuthority.IsLocalMaster)
            {
                failed = true;
                ClearFrames();
                log("XL frames paused after a change of host.");
                return;
            }

            long now = Environment.TickCount64;
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.ctrlKey.isPressed && keyboard.kKey.wasPressedThisFrame &&
                Time.timeScale > 0 && !Cursor.visible)
                Select();

            if (now >= nextScan)
            {
                nextScan = now + 300;
                if (survey != null && survey.Record(now, log)) survey = null;
                Reconcile();
            }
            if (!offline && PhotonAuthority.IsLocalMaster && now >= nextSync && pairs.Revision != 0)
            {
                // Also heals a late join before the corresponding PhotonViews have loaded.
                nextSync = now + 4000;
                Send(pairs.Capture(), ReceiverGroup.Others);
            }
        }
        catch (Exception error)
        {
            failed = true;
            ClearFrames();
            log($"XL frames disabled in this room ({error.GetType().Name}). Native racks are unchanged.");
        }
    }

    private void Select()
    {
        if (!PlayerManager.HasInstance) return;
        var player = PlayerManager.Instance.LocalPlayer;
        if (!player) return;
        var interaction = player.PlayerInteraction;
        if (!interaction || interaction.InInteraction || interaction.IsInteractionStoped ||
            !interaction.m_MainCamera || !interaction.HasLiveCurrentInteractable()) return;
        var target = interaction.CurrentInteractable;
        var rack = target?.TryCast<Rack>() ?? target?.TryCast<RackSlot>()?.OwnRack ??
            interaction.m_Hit.collider?.GetComponentInParent<Rack>();
        if (rack == null || !RackSection.Read(rack, out var left)) return;
        var pair = pairs.Find(left.View);
        bool join = !pair.Valid;
        if (join)
        {
            var right = interaction.m_MainCamera.transform.right;
            foreach (var candidate in Object.FindObjectsOfType<Rack>())
            {
                if (candidate == rack || !RackSection.Read(candidate, out var other) || !left.Fits(other) ||
                    Vector3.Dot(other.Center - left.Center, right) <= .25f * left.Size.Width ||
                    pairs.Find(other.View).Valid) continue;
                if (pair.Valid) return; // Ambiguous or overlapping neighbours.
                pair = new RackPair(left.View, other.View);
            }
            if (!pair.Valid) return;
        }
        var request = pairs.Edit(pair, join);
        if (PhotonAuthority.IsLocalMaster) Apply(request);
        else Send(request, ReceiverGroup.MasterClient);
    }

    private void Apply(ReadOnlySpan<byte> request)
    {
        // Photon can deliver an edit between frames, including while the
        // same owner is waiting to confirm the selected native save.
        if (!hostReady()) return;
        if (!layout.Apply(request, RackSection.Scan, p => RackSection.Inspect(p, out _, out _) == true)) return;
        nextScan = nextSync = 0;
    }

    private void RefreshChoices()
    {
        if (!layout.HasChoices || RackSection.Scan() is not { } index) return;
        int revision = pairs.Revision;
        layout.Reconcile(index, p => RackSection.Inspect(p, out _, out _));
        if (revision != pairs.Revision) nextSync = 0;
    }

    private void Reconcile()
    {
        if (PhotonAuthority.IsLocalMaster) RefreshChoices();
        foreach (var pair in frames.Keys.ToArray())
            if (!pairs.Contains(pair)) RemoveFrame(pair);
        foreach (var pair in pairs.All.ToArray())
        {
            if (RackSection.Inspect(pair, out var left, out var right) != true)
            {
                RemoveFrame(pair);
                // A client may still be materializing both native sections on reconnect.
                continue;
            }
            if (frames.TryGetValue(pair, out var frame) && frame.Matches(left, right)) continue;
            RemoveFrame(pair);
            frames.Add(pair, new RackFrame(left, right));
        }
    }

    private void RemoveFrame(RackPair pair)
    {
        if (frames.Remove(pair, out var frame)) frame.Dispose();
    }

    private void Send(byte[] message, ReceiverGroup receivers)
    {
        if (offline || !session.Active || session != PhotonAuthority.Current ||
            client?.Pointer != PhotonNetwork.NetworkingClient?.Pointer) return;
        var payload = new Il2CppStructArray<byte>(message);
        if (!PhotonNetwork.RaiseEvent(EventCode, payload.Cast<Il2CppSystem.Object>(),
                new RaiseEventOptions { Receivers = receivers }, SendOptions.SendReliable))
            log("XL packet was not queued by Photon.");
    }

    private void OnEvent(EventData ev)
    {
        if (disposed || failed || offline || ev.Code != EventCode || room == null) return;
        try
        {
            if (session != PhotonAuthority.Current ||
                client?.Pointer != PhotonNetwork.NetworkingClient?.Pointer ||
                master != PhotonNetwork.MasterClient?.ActorNumber ||
                room.GetPlayer(ev.Sender, false) is not { IsInactive: false } member ||
                member.ActorNumber != ev.Sender) return;
            var data = ev.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (data is not { Length: >= 9 and <= RackPairs.MaxLength }) return;
            if (owner != PhotonAuthority.IsLocalMaster) return;
            if (owner) Apply(data.AsSpan());
            else if (ev.Sender == master && pairs.Restore(data.AsSpan())) nextScan = 0;
        }
        catch (Exception error)
        {
            log($"Discarded XL event ({error.GetType().Name}).");
        }
    }

    private void ClearFrames()
    {
        foreach (var frame in frames.Values) frame.Dispose();
        frames.Clear();
    }

    public void Reset()
    {
        if (client != null && handler != null) client.remove_EventReceived(handler);
        handler = null;
        client = null;
        room = null;
        session = default;
        survey = null;
        master = 0;
        nextScan = nextSync = 0;
        failed = offline = false;
        if (owner) lastRevision = Math.Max(lastRevision, pairs.Revision);
        owner = false;
        layout = new RackLayout();
        ClearFrames();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Reset();
    }
}
