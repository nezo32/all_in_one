using System;
using Photon.Pun;
using Photon.Realtime;

namespace AllInOne.Mod.Persistence;

// A disconnected client can still have a loaded SaveManager, money and an
// avatar. Only the single-player menu can arm a subsequent native load.
internal sealed class NativeSolo
{
    private readonly Action<string>? trace;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private bool selected;
    private int? slot;
    private IntPtr loadedBy;
    private long generation, sequence;
    private string? lastEvent, lastState, lastBinding;

    public NativeSolo(Action<string>? trace) => this.trace = trace;

    private void Report(ref string? last, string key, string value)
    {
        if (last == value) return;
        last = value;
        try { trace?.Invoke($"Solo {key}={value}"); }
        catch (Exception) { } // A diagnostic must not affect a native callback.
    }

    public void Event(string value) => Report(ref lastEvent, "event", value);
    public void Binding(string value) => Report(ref lastBinding, "binding", value);
    private long State(string value)
    {
        Report(ref lastState, "state", value);
        return generation;
    }

    private static bool Disconnected => !PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode &&
        PhotonNetwork.CurrentRoom == null && !PhotonNetwork.IsConnected &&
        PhotonNetwork.NetworkClientState is ClientState.PeerCreated or ClientState.Disconnected;

    public long Revoke(string reason)
    {
        selected = false;
        loadedBy = default;
        generation = 0;
        slot = null;
        return State(reason);
    }

    public void Select(SaveSlotsLoadBehaviour? menu = null, SaveInfo? info = null)
    {
        Revoke("selecting");
        try
        {
            if (menu != null)
            {
                if (menu.m_IsMultiplayer || info == null || info.IsCorrupt || info.SlotIndex < 0)
                {
                    Event("slot-rejected");
                    return;
                }
                slot = info.SlotIndex;
            }
            Event(menu == null ? "continue" : "slot");
            if (!Disconnected) { Revoke("transport-active"); return; }
            selected = true;
            State("await-load");
        }
        catch (Exception) { Revoke("selection-unavailable"); }
    }

    public void Loading()
    {
        // Clear/Load can be nested in the menu handler before OnSaveLoaded.
        // An already consumed choice cannot authorize a later load.
        Event("loading");
        if (loadedBy != default) Revoke("unloaded");
    }

    public void Loaded(SaveManager source, bool created = false)
    {
        Event(created ? "created" : "loaded");
        if (!selected) { Revoke("no-solo-selection"); return; }
        if (generation != 0) { Revoke("unexpected-reload"); return; }
        loadedBy = source.Pointer;
        State("await-scene");
    }

    public long Current()
    {
        if (thread != Environment.CurrentManagedThreadId || !selected) return 0;
        try
        {
            if (!Disconnected) return Revoke("transport-active");
            if (loadedBy == default) return State("await-load");
            var game = SaveManager.HasInstance ? SaveManager.Instance : null;
            if (game != null && game.Pointer != loadedBy) return Revoke("manager-changed");
            // A missing singleton or slot cannot mint authority. Keep a confirmed
            // generation only while the transport, money and avatar still agree.
            var info = game?.m_SlotInfo;
            if (info != null && !info.IsCorrupt && info.SlotIndex >= 0)
            {
                if (slot.HasValue && info.SlotIndex != slot) return Revoke("selection-changed");
                slot = info.SlotIndex;
            }
            else if (generation == 0) return State("await-native");
            if (generation == 0 && game?.IsSaveFileLoaded != true) return State("await-native");
            if (!MoneyManager.HasInstance) return generation == 0 ? State("await-money") : Revoke("money-lost");
            if (!PlayerManager.HasInstance || !PlayerManager.Instance.LocalPlayer)
                return generation == 0 ? State("await-player") : Revoke("player-lost");
            if (generation == 0) generation = ++sequence;
            return State("local");
        }
        catch (Exception) { return Revoke("scene-unavailable"); }
    }
}
