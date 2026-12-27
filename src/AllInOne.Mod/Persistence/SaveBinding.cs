using System;
using System.Collections.Generic;
using System.IO;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Network;
using HarmonyLib;
using Photon.Pun;

namespace AllInOne.Mod.Persistence;

/// <summary>Run before entering the host session and dispatching commands on the game thread.</summary>
internal sealed class SaveBinding : IDisposable
{
    private readonly Action<string> log;
    private readonly Action<SaveKey?> loaded;
    private readonly Func<ShopState?> capture;
    private readonly Action<SaveKey, ShopState> saved;
    private readonly Harmony hooks = new("sms.allinone.persistence");
    private readonly int thread = Environment.CurrentManagedThreadId;
    private static SaveBinding? active;
    private SaveManager? manager;
    private Il2CppSystem.Action? onLoad, onRequest, onFinish;
    private IntPtr room, freshManager;
    private bool offline, failed;
    private long retryAt;
    private int? freshSlot;

    private sealed class Capture
    {
        public NativeSnapshot? Before;
        public ShopState? State;
    }

    // Request/finish are unnumbered. Keep the count for each native event
    // source across resets, including a temporary detach of the same manager.
    private readonly Dictionary<IntPtr, int> outstanding = new();
    private Capture? pending;
    private SaveKey? boundKey;
    private (int Slot, string File) bound;

    public bool Ready { get; private set; }
    public bool LoadFailed => failed;
    public bool CheckpointFailed { get; private set; }

    // Payroll and delivery hooks may run between two frames. Don't wait for
    // Update to notice a replacement manager, unload or change of selection.
    public bool MatchesCurrentShop()
    {
        if (!Ready || active != this || thread != Environment.CurrentManagedThreadId) return false;
        try
        {
            return manager != null && SaveManager.HasInstance && SaveManager.Instance.Pointer == manager.Pointer &&
                manager.IsSaveFileLoaded && Selection(manager) == bound;
        }
        catch (Exception) { return false; }
    }

    public SaveBinding(Action<string> log, Action<SaveKey?> loaded,
        Func<ShopState?> capture, Action<SaveKey, ShopState> saved)
    {
        if (active != null) throw new InvalidOperationException("Duplicate save binding.");
        this.log = log;
        this.loaded = loaded;
        this.capture = capture;
        this.saved = saved;
        try
        {
            // A new shop may overwrite a slot whose old file still exists. Never infer a
            // new game from a missing/unreadable file, a default name or an empty room.
            Observe(nameof(SaveManager.CreateLoadNewSave), nameof(NewShop), true);
            Observe(nameof(SaveManager.CreateLoadNewSave_MP), nameof(NewShop), true);
            Observe(nameof(SaveManager.Load), nameof(Loading));
            Observe(nameof(SaveManager.LoadLast), nameof(Loading));
            Observe(nameof(SaveManager.Clear), nameof(Loading));
            Observe(nameof(SaveManager.ShowSaveErrorMessage), nameof(SaveFailed));
            active = this;
        }
        catch
        {
            hooks.UnpatchSelf();
            throw;
        }
    }

    private void Observe(string name, string handler, bool after = false)
    {
        var method = AccessTools.Method(typeof(SaveManager), name);
        var hook = new HarmonyMethod(typeof(SaveBinding), handler);
        // Creation may itself request a native save. Detach the previous shop
        // before that call, and recognize the new one only on normal return.
        var prefix = after ? new HarmonyMethod(typeof(SaveBinding), nameof(Loading)) : hook;
        if (method == null || hooks.Patch(method, prefix: prefix, postfix: after ? hook : null) == null)
            throw new InvalidOperationException("Save hook unavailable.");
    }

    private static void NewShop(SaveManager __instance) => active?.Invalidate(__instance, true);
    private static void Loading(SaveManager __instance) => active?.Invalidate(__instance, false);
    private static void SaveFailed()
    {
        var binding = active;
        if (binding == null) return;
        lock (binding.outstanding)
        {
            if (binding.pending == null) return;
            // The error dialog doesn't consume a later OnSaveFinished.
            binding.pending = null;
            binding.CheckpointFailed = true;
        }
    }

    private void Invalidate(SaveManager source, bool fresh)
    {
        Reset();
        freshManager = fresh ? source.Pointer : IntPtr.Zero;
        freshSlot = null;
    }

    private void Attach(SaveManager? next)
    {
        if (manager?.Pointer == next?.Pointer) return;
        Reset();
        if (manager != null)
        {
            manager.OnSaveLoaded -= onLoad;
            manager.OnSaveRequested -= onRequest;
            manager.OnSaveFinished -= onFinish;
        }
        manager = next;
        if (next == null) return;
        if (freshManager != next.Pointer) freshManager = IntPtr.Zero;
        // Some loads announce completion after CreateLoadNewSave returns.
        // A later explicit Load/LoadLast/Clear invalidates the new-shop marker.
        onLoad = new Action(Reset);
        var source = next.Pointer;
        onRequest = new Action(() => Save(next, source, false));
        onFinish = new Action(() => Save(next, source, true));
        next.OnSaveLoaded += onLoad;
        next.OnSaveRequested += onRequest;
        next.OnSaveFinished += onFinish;
    }

    private static (int Slot, string File) Selection(SaveManager game)
    {
        var info = game.m_SlotInfo;
        if (info == null || info.IsCorrupt || info.SlotIndex < 0) throw new InvalidDataException();
        var file = game.CurrentSaveFilePath;
        return (info.SlotIndex, string.IsNullOrWhiteSpace(file) ? info.Path : file);
    }

    // Observe load events even before entering a room. Only the local authority
    // reads files or invokes consumers. No file system access on unchanged frames.
    public bool Update(bool isHost)
    {
        if (active != this) return false;
        bool restoring = false;
        try
        {
            Attach(SaveManager.HasInstance ? SaveManager.Instance : null);
            if (!isHost || !PhotonAuthority.IsLocalMaster || manager == null || !manager.IsSaveFileLoaded)
            {
                Reset();
                return false;
            }
            var current = PhotonNetwork.CurrentRoom!.Pointer;
            if (current != room || PhotonNetwork.OfflineMode != offline)
            {
                Reset();
                room = current;
                offline = PhotonNetwork.OfflineMode;
            }
            if (failed && Environment.TickCount64 < retryAt) return false;
            var selection = Selection(manager);
            if (Ready && selection == bound) return true;
            Ready = false;
            lock (outstanding) pending = null;
            SaveKey? key = null;
            if (freshManager == manager.Pointer && (freshSlot == null || freshSlot == selection.Slot))
                freshSlot = selection.Slot;
            else
            {
                freshManager = IntPtr.Zero;
                var snapshot = NativeSnapshot.Read(manager, selection.Slot, selection.File);
                key = snapshot?.Key ?? throw new FileNotFoundException();
            }
            bound = selection;
            boundKey = key;
            restoring = true;
            loaded(key);
            failed = CheckpointFailed = false;
            return Ready = true;
        }
        catch (Exception error)
        {
            if (!failed) log($"Shop loading paused ({error.GetType().Name}).");
            failed = true;
            // A file can still be locked during native initialization. Never
            // repeat a failed consumer restore without a new load signal.
            retryAt = !restoring && error is IOException ? Environment.TickCount64 + 1000 : long.MaxValue;
            lock (outstanding) pending = null;
            return Ready = false;
        }
    }

    private Capture? Track(SaveManager game, IntPtr source, bool finished)
    {
        lock (outstanding)
        {
            if (active != this || !ReferenceEquals(manager, game)) return null;
            outstanding.TryGetValue(source, out var count);
            if (finished)
            {
                if (count == 0) return null;
                if (count == 1) outstanding.Remove(source);
                else outstanding[source] = count - 1;
                var request = pending;
                pending = null;
                if (count != 1 || request?.State == null) return null;
                if (thread == Environment.CurrentManagedThreadId) return request;
                CheckpointFailed = true;
                return null;
            }

            // Even ignored requests can finish after the next load. Once
            // requests overlap, discard all captures until the count drains.
            outstanding[source] = count + 1;
            pending = null;
            if (!Ready) return null;
            if (count != 0 || thread != Environment.CurrentManagedThreadId)
            {
                CheckpointFailed = true;
                return null;
            }
            return pending = new Capture();
        }
    }

    private void Save(SaveManager game, IntPtr source, bool finished)
    {
        var request = Track(game, source, finished);
        if (request == null) return;
        try
        {
            if (!Ready || !PhotonAuthority.IsLocalMaster || PhotonNetwork.CurrentRoom?.Pointer != room ||
                offline != PhotonNetwork.OfflineMode || !SaveManager.HasInstance ||
                SaveManager.Instance.Pointer != game.Pointer || manager?.Pointer != game.Pointer ||
                !game.IsSaveFileLoaded) return;
            var selection = Selection(game);
            // The selection can change between Unity frames, before Update has
            // invalidated the previous host. Never export it to the other slot.
            if (selection != bound)
            {
                Reset();
                throw new InvalidDataException();
            }
            if (!finished)
            {
                request.Before = NativeSnapshot.Read(game, selection.Slot, selection.File);
                // Write only into the original token. A reentrant reset or
                // second request during capture must not revive it.
                request.State = capture() ?? throw new InvalidOperationException();
                return;
            }
            var after = NativeSnapshot.Read(game, selection.Slot, selection.File);
            // A mod-only setting can change without changing native bytes.
            // An unchanged foreign file is not evidence of a successful overwrite.
            if (!after.HasValue || (request.Before == after && after.Value.Key != boundKey))
                throw new InvalidDataException();
            boundKey = after.Value.Key;
            freshManager = IntPtr.Zero;
            saved(after.Value.Key, request.State!);
            CheckpointFailed = false;
        }
        catch (Exception error)
        {
            CheckpointFailed = true;
            log($"Shop checkpoint skipped ({error.GetType().Name}).");
        }
    }

    public void Reset()
    {
        Ready = failed = CheckpointFailed = false;
        lock (outstanding) pending = null;
        boundKey = null;
        room = IntPtr.Zero;
        bound = default;
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        try { Attach(null); }
        finally { hooks.UnpatchSelf(); }
    }
}
