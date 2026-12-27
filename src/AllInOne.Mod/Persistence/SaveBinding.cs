using System;
using System.Collections.Generic;
using System.IO;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Network;
using AllInOne.Mod.Picking;
using HarmonyLib;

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
    private readonly NativeSolo solo;
    private SaveManager? manager;
    private Il2CppSystem.Action? onLoad, onRequest, onFinish;
    private IntPtr freshManager, loadingManager;
    private ShopSession session;
    private bool failed;
    private long retryAt;
    private int? freshSlot;

    private sealed class Capture
    {
        public NativeSnapshot? Before;
        public bool CheckPredecessor;
        public NativeSnapshot? Predecessor;
        public ShopState? State;
        public SaveCall? Owner;
    }

    // Save overloads may call one another. A normal return of the outer
    // invocation gives a synchronous request/finish pair a common identity.
    private sealed class SaveCall
    {
        public int Depth;
        public bool Finished, Failed;
        public bool SameTarget = true;
    }

    // Request/finish are unnumbered. Keep the count for each native event
    // source across resets, including a temporary detach of the same manager.
    private readonly Dictionary<IntPtr, int> outstanding = new();
    private const int WarningFrames = 120;
    private int unansweredFrames;
    private SaveCall? call;
    private Capture? pending;
    private int revision;
    private SaveKey? boundKey;
    private (int Slot, string File) bound;
    private string? lastFile, lastRoot;
    private string resolved = "";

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
            return session == PhotonAuthority.Current && manager != null &&
                SaveManager.HasInstance && SaveManager.Instance.Pointer == manager.Pointer &&
                manager.IsSaveFileLoaded && Selection(manager) == bound;
        }
        catch (Exception) { return false; }
    }

    public SaveBinding(Action<string> log, Action<SaveKey?> loaded,
        Func<ShopState?> capture, Action<SaveKey, ShopState> saved, Action<string>? trace = null)
    {
        if (active != null) throw new InvalidOperationException("Duplicate save binding.");
        this.log = log;
        this.loaded = loaded;
        this.capture = capture;
        this.saved = saved;
        solo = new NativeSolo(trace);
        try
        {
            // A new shop may overwrite a slot whose old file still exists. Never infer a
            // new game from a missing/unreadable file, a default name or an empty room.
            Observe(nameof(SaveManager.CreateLoadNewSave), nameof(NewShop), true);
            Observe(nameof(SaveManager.CreateLoadNewSave_MP), nameof(NewMultiplayerShop), true);
            Observe(nameof(SaveManager.Load), nameof(Loading));
            Observe(nameof(SaveManager.LoadLast), nameof(Loading));
            Observe(nameof(SaveManager.Clear), nameof(Loading));
            Observe(nameof(SaveManager.ShowSaveErrorMessage), nameof(SaveFailed));
            ObserveSave(nameof(EnterSave));
            ObserveSave(nameof(EnterSlotSave), typeof(SaveInfo));
            ObserveSave(nameof(EnterNamedSave), typeof(string));
            ObserveMenu(typeof(SaveSlotsLoadBehaviour), nameof(SaveSlotsLoadBehaviour.OnSlotPressed), nameof(Selected));
            ObserveMenu(typeof(SaveSlotsLoadBehaviour), nameof(SaveSlotsLoadBehaviour.OnSlotPressed_MP), nameof(Multiplayer));
            ObserveMenu(typeof(MainMenuManager), nameof(MainMenuManager.Continue), nameof(Continued));
            active = this;
            PhotonAuthority.NativeGeneration = solo.Current;
            solo.Event("hooks-ready");
        }
        catch
        {
            hooks.UnpatchSelf();
            throw;
        }
    }

    private void ObserveMenu(Type type, string name, string handler)
    {
        var method = AccessTools.Method(type, name);
        if (method == null || hooks.Patch(method, prefix: new HarmonyMethod(typeof(SaveBinding), handler)) == null)
            throw new InvalidOperationException("Native selection hook unavailable.");
    }

    private void ObserveSave(string prefix, params Type[] parameters)
    {
        var method = typeof(SaveManager).GetMethod(nameof(SaveManager.Save), parameters);
        if (method == null || hooks.Patch(method,
            prefix: new HarmonyMethod(typeof(SaveBinding), prefix),
            finalizer: new HarmonyMethod(typeof(SaveBinding), nameof(LeaveSave))) == null)
            throw new InvalidOperationException("Save boundary unavailable.");
    }

    private static void EnterSlotSave(SaveManager __instance, SaveInfo __0, ref SaveBinding? __state)
    {
        EnterSave(__instance, ref __state);
        if (__state?.call is not { } invocation) return;
        try
        {
            if (__0 == null || __0.IsCorrupt || __0.SlotIndex != __state.bound.Slot)
                invocation.Failed = true;
            else if (!string.IsNullOrWhiteSpace(__0.Path))
                invocation.SameTarget &= CanonicalFile(GameSaveRoot.Path, __0.Path) == __state.bound.File;
        }
        catch (Exception) { invocation.Failed = true; }
    }

    private static void EnterNamedSave(SaveManager __instance, string __0, ref SaveBinding? __state)
    {
        EnterSave(__instance, ref __state);
        if (__state?.call is not { } invocation) return;
        // A name may not be a path. Require evidence from the selected
        // native file if the target cannot be identified unambiguously.
        try { invocation.SameTarget &= CanonicalFile(GameSaveRoot.Path, __0) == __state.bound.File; }
        catch (Exception) { invocation.SameTarget = false; }
    }

    private static void EnterSave(SaveManager __instance, ref SaveBinding? __state)
    {
        var binding = active;
        if (binding == null || binding.thread != Environment.CurrentManagedThreadId ||
            binding.manager?.Pointer != __instance.Pointer) return;
        __state = binding;
        (binding.call ??= new SaveCall()).Depth++;
    }

    private static void LeaveSave(SaveBinding? __state, Exception? __exception)
    {
        if (__state?.call is not { } invocation) return;
        if (__exception != null) invocation.Failed = true;
        if (--invocation.Depth != 0) return;
        __state.call = null;
        if (active != __state || __state.manager is not { } game) return;
        // A finish deferred until return must also be consumed if the
        // enclosing call threw. Its capture will be discarded below.
        if (invocation.Finished) __state.Save(game, game.Pointer, true, invocation);
        else if (invocation.Failed) SaveFailed(game);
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

    private static void Selected(SaveSlotsLoadBehaviour __instance, SaveInfo __0) =>
        active?.solo.Select(__instance, __0);
    private static void Continued() => active?.solo.Select();
    private static void Multiplayer() => active?.solo.Revoke("multiplayer");
    private static void NewShop(SaveManager __instance)
    {
        active?.Invalidate(__instance, true);
        active?.solo.Loaded(__instance, created: true);
    }
    private static void NewMultiplayerShop(SaveManager __instance)
    {
        Multiplayer();
        active?.Invalidate(__instance, true);
    }
    private static void Loading(SaveManager __instance)
    {
        active?.solo.Loading();
        active?.Invalidate(__instance, false);
    }
    private static void SaveFailed(SaveManager __instance)
    {
        var binding = active;
        if (binding?.manager?.Pointer != __instance.Pointer) return;
        lock (binding.outstanding)
        {
            if (binding.call != null) binding.call.Failed = true;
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
        // During an asynchronous Load the old IsSaveFileLoaded can stay true.
        // Do not reattach the old store while waiting for this manager's event.
        loadingManager = !fresh && manager?.Pointer == source.Pointer ? source.Pointer : IntPtr.Zero;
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
            onLoad = onRequest = onFinish = null;
        }
        manager = next;
        unansweredFrames = 0;
        if (next == null) return;
        if (freshManager != next.Pointer) freshManager = IntPtr.Zero;
        if (loadingManager != next.Pointer) loadingManager = IntPtr.Zero;
        // Some loads announce completion after CreateLoadNewSave returns.
        // A later explicit Load/LoadLast/Clear invalidates the new-shop marker.
        onLoad = new Action(() =>
        {
            if (active != this || !ReferenceEquals(manager, next)) return;
            loadingManager = IntPtr.Zero;
            Reset();
            solo.Loaded(next);
        });
        var source = next.Pointer;
        onRequest = new Action(() => Save(next, source, false));
        onFinish = new Action(() => Save(next, source, true));
        next.OnSaveLoaded += onLoad;
        next.OnSaveRequested += onRequest;
        next.OnSaveFinished += onFinish;
    }

    private static string CanonicalFile(string root, string file)
    {
        var full = NativeSnapshot.Resolve(root, file);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private (int Slot, string File) Selection(SaveManager game)
    {
        var info = game.m_SlotInfo;
        if (info == null || info.IsCorrupt || info.SlotIndex < 0) throw new InvalidDataException();
        var file = game.CurrentSaveFilePath;
        if (string.IsNullOrWhiteSpace(file)) file = info.Path;
        var root = GameSaveRoot.Path;
        if (file != lastFile || root != lastRoot)
        {
            resolved = CanonicalFile(root, file);
            lastFile = file;
            lastRoot = root;
        }
        return (info.SlotIndex, resolved);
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
            if (!isHost || !PhotonAuthority.IsLocalMaster || manager == null ||
                loadingManager == manager.Pointer || !manager.IsSaveFileLoaded)
            {
                Reset();
                return false;
            }
            var current = PhotonAuthority.Current;
            if (current != session)
            {
                Reset();
                session = current;
                if (session.Native) solo.Binding("restoring");
            }
            if (failed && Environment.TickCount64 < retryAt) return false;
            var selection = Selection(manager);
            if (Ready && selection == bound)
            {
                lock (outstanding)
                {
                    if (unansweredFrames < WarningFrames && outstanding.ContainsKey(manager.Pointer) &&
                        ++unansweredFrames == WarningFrames) CheckpointFailed = true;
                }
                return true;
            }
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
            if (session.Native) solo.Binding("ready");
            return Ready = true;
        }
        catch (Exception error)
        {
            if (session.Native) solo.Binding(restoring ? "restore-failed" : "snapshot-failed");
            if (!failed) log($"Shop loading paused ({error.GetType().Name}).");
            failed = true;
            // A file can still be locked during native initialization. Never
            // repeat a failed consumer restore without a new load signal.
            retryAt = !restoring && error is IOException ? Environment.TickCount64 + 1000 : long.MaxValue;
            lock (outstanding) pending = null;
            return Ready = false;
        }
    }

    private Capture? Track(SaveManager game, IntPtr source, bool finished, SaveCall? completed)
    {
        lock (outstanding)
        {
            if (active != this || !ReferenceEquals(manager, game)) return null;
            bool main = thread == Environment.CurrentManagedThreadId;
            outstanding.TryGetValue(source, out var count);
            if (finished)
            {
                var request = pending;
                if (completed != null && request?.Owner != completed) return null;
                if (main && call != null && request?.Owner == call && request.State != null)
                {
                    // A second notification can arrive before the native
                    // writer closes its file. Inspect it on normal return.
                    call.Finished = true;
                    return null;
                }
                if (count == 1) outstanding.Remove(source);
                else if (count > 1) outstanding[source] = count - 1;
                pending = null;
                if (count > 1 || request?.State == null) return null;
                if (main) return request;
                CheckpointFailed = true;
                return null;
            }

            // A different outer Save may also return before its writer
            // finishes. Only a timeout allows recovery from a missing event,
            // and never proves that the earlier writer actually ran.
            bool expired = main && count != 0 && unansweredFrames >= WarningFrames;
            bool checkPredecessor = expired && pending?.State != null;
            var predecessor = pending?.Before;
            if (expired) count = 0;
            if (count == 0) unansweredFrames = 0;
            revision++;
            // Count both until we prove a write preceded the new request.
            // Otherwise an intervening Finish could release the next writer.
            outstanding[source] = checkPredecessor ? 2 : count + 1;
            pending = null;
            if (!Ready) return null;
            if (count != 0 || !main)
            {
                CheckpointFailed = true;
                return null;
            }
            return pending = new Capture
            {
                Owner = call,
                CheckPredecessor = checkPredecessor,
                Predecessor = predecessor
            };
        }
    }

    private void Save(SaveManager game, IntPtr source, bool finished, SaveCall? completed = null)
    {
        var request = Track(game, source, finished, completed);
        if (request == null) return;
        if (completed is { Failed: true })
        {
            CheckpointFailed = true;
            return;
        }
        try
        {
            if (!Ready || !PhotonAuthority.IsLocalMaster || session != PhotonAuthority.Current ||
                !SaveManager.HasInstance ||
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
                // If even the previous native write hasn't been observed,
                // its late write could be mistaken for this one. Skip this
                // ambiguous pair and wait for the next isolated request.
                if (request.CheckPredecessor)
                {
                    if (request.Predecessor == request.Before) throw new InvalidDataException();
                    lock (outstanding)
                    {
                        if (pending != request) return;
                        outstanding[source] = 1;
                    }
                }
                // Write only into the original token. A reentrant reset or
                // second request during capture must not revive it.
                request.State = capture() ?? throw new InvalidOperationException();
                return;
            }
            var after = NativeSnapshot.Read(game, selection.Slot, selection.File);
            // A bare Finish with neither a write nor a completed Save call
            // might belong to the previous checkpoint. Keep the capture for
            // the real finish without modifying the old ledger.
            if (!after.HasValue || (request.Before == after &&
                (completed is not { SameTarget: true } || after.Value.Key != boundKey)))
            {
                lock (outstanding)
                    if (completed == null && Ready && !outstanding.ContainsKey(source)) pending = request;
                CheckpointFailed = true;
                return;
            }
            // The native file can be serialized on either side of a debit.
            // Keep request-time settings, never infer which balance was
            // serialized from the live balance or a changed file digest.
            int token = revision;
            var latest = capture() ?? throw new InvalidOperationException();
            if (token != revision || !MatchesCurrentShop()) throw new InvalidDataException();
            var state = request.State!;
            GuardPicker(state, latest);
            // Manual checkout may start and finish during a single native save.
            // Only the detached checkpoint needs review, never block all payments.
            if (state.SupplyRevision != latest.SupplyRevision)
            {
                state.SupplyRevision = latest.SupplyRevision;
                state.SupplyPending = true;
            }
            if (!state.Uncertain && NewPayment(state, latest))
            {
                state.Uncertain = true;
                log("Payment during checkpoint. Save again after settlement or reconcile on reload.");
            }
            boundKey = after.Value.Key;
            freshManager = IntPtr.Zero;
            saved(after.Value.Key, state);
            CheckpointFailed = false;
        }
        catch (Exception error)
        {
            CheckpointFailed = true;
            log($"Shop checkpoint skipped ({error.GetType().Name}).");
        }
    }

    private static void GuardPicker(ShopState before, ShopState after)
    {
        if (before.PickerUncertain == after.PickerUncertain &&
            before.PickerState.AsSpan().SequenceEqual(after.PickerState) &&
            before.Tickets.SetEquals(after.Tickets)) return;

        // Native serialization may fall on either side of a withdrawal or
        // courier transfer. Merge only replay guards into the detached copy.
        var original = new PickHistory();
        var latest = new PickHistory();
        original.Restore(before);
        latest.Restore(after);
        foreach (var (id, day, time) in after.Tickets)
        {
            var ticket = new PickTicket(id, day, time);
            if (!original.Touched(ticket)) original.Mark(ticket);
        }
        foreach (var (id, day, time) in before.Tickets)
        {
            var ticket = new PickTicket(id, day, time);
            var prior = original.Pending(ticket);
            var current = latest.Pending(ticket);
            // Loose and review records already block replay. Retain their
            // original evidence. A sealed bag can resume only if unchanged.
            if (prior?.Stage is PickStage.Loose or PickStage.Review) continue;
            if (prior == null && current == null) continue;
            if (prior?.Stage == PickStage.Sealed && current?.Stage == PickStage.Sealed &&
                SameContents(prior, current)) continue;
            original.Mark(ticket);
        }
        original.Capture(before);
    }

    private static bool SameContents(PickCheckpoint a, PickCheckpoint b)
    {
        if (a.Lines.Count != b.Lines.Count) return false;
        foreach (var (product, line) in a.Lines)
            if (!b.Lines.TryGetValue(product, out var other) || line != other) return false;
        return true;
    }

    private static bool NewPayment(ShopState before, ShopState after) =>
        after.Uncertain ||
        before.Roster.BuyerPaidPeriod != after.Roster.BuyerPaidPeriod ||
        before.Roster.PickerPaidPeriod != after.Roster.PickerPaidPeriod ||
        (!before.Roster.BuyerHired && after.Roster.BuyerHired) ||
        (!before.Roster.PickerHired && after.Roster.PickerHired) ||
        (after.Spent > 0 && (before.Day != after.Day || after.Spent > before.Spent)) ||
        !before.Invoices.SetEquals(after.Invoices) || !before.Placed.SetEquals(after.Placed);

    public void Reset()
    {
        Ready = failed = CheckpointFailed = false;
        lock (outstanding)
        {
            revision++;
            pending = null;
        }
        boundKey = null;
        session = default;
        bound = default;
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        PhotonAuthority.NativeGeneration = null;
        try { Attach(null); }
        finally { hooks.UnpatchSelf(); }
    }
}
