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
    private IntPtr freshManager;
    private bool awaitingLoad;
    private ShopSession session;
    private bool failed, reloadRequired;
    private long retryAt;
    private int? freshSlot;

    private sealed class Capture
    {
        public int Revision;
        public string SlotFile = "", SelectedFile = "";
        public NativeSnapshot? Before;
        public bool CheckedSlot;
        public NativeSnapshot? BeforeSlot;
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
    private readonly Dictionary<IntPtr, (int Count, long Shop)> outstanding = new();
    private long shopGeneration;
    private const int WarningFrames = 120;
    private int unansweredFrames;
    private SaveCall? call;
    private Capture? pending;
    private (Capture Request, NativeSnapshot After)? deferred;
    private int revision;
    private SaveKey? boundKey;
    private (int Slot, string File) bound;
    private (int Slot, string File)? disputed;
    // A later request can displace the capture before any Finish. Keep the
    // original key until a commit or a verified load resolves that write.
    private readonly Dictionary<(int Slot, string File), SaveKey?> unfinished = new();
    private string? lastFile, lastRoot;
    private string resolved = "";

    public bool Ready { get; private set; }
    public bool Paused { get; private set; }
    public bool WaitingForSave => Paused && pending?.State != null;
    public bool LoadFailed => failed || reloadRequired || disputed.HasValue;
    public bool CheckpointFailed { get; private set; }
    public bool InterruptedWrite { get; private set; }

    // Payroll and delivery hooks may run between two frames. Don't wait for
    // Update to notice a replacement manager, unload or change of selection.
    public bool MatchesCurrentShop()
    {
        if (!Ready || active != this || thread != Environment.CurrentManagedThreadId) return false;
        try
        {
            return session == PhotonAuthority.Current && manager != null &&
                SaveManager.HasInstance && SaveManager.Instance?.Pointer == manager.Pointer &&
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
            if (binding.pending == null && binding.deferred == null) return;
            // The error dialog doesn't consume a later OnSaveFinished.
            binding.pending = null;
            binding.deferred = null;
            binding.CheckpointFailed = true;
        }
    }

    private void Invalidate(SaveManager source, bool fresh)
    {
        // A load on a replacement singleton can finish before the next frame.
        // Subscribe in the prefix so the new manager's completion is observed.
        if (SaveManager.HasInstance && SaveManager.Instance is { } current && current.Pointer != source.Pointer)
            return;
        Attach(source);
        Reset();
        if (fresh) reloadRequired = false;
        freshManager = fresh ? source.Pointer : IntPtr.Zero;
        // During an asynchronous Load the old IsSaveFileLoaded can stay true.
        // Do not reattach the old store while waiting for this manager's event.
        awaitingLoad = !fresh;
        freshSlot = null;
    }

    private void Attach(SaveManager? next)
    {
        if (manager?.Pointer == next?.Pointer) return;
        Revoke();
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
        // Some loads announce completion after CreateLoadNewSave returns.
        // A later explicit Load/LoadLast/Clear invalidates the new-shop marker.
        onLoad = new Action(() =>
        {
            if (active != this || !ReferenceEquals(manager, next)) return;
            if (SaveManager.HasInstance && SaveManager.Instance?.Pointer != next.Pointer) return;
            if (KeepLiveShop(next)) return;
            awaitingLoad = false;
            reloadRequired = false;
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

    private bool KeepLiveShop(SaveManager game)
    {
        // Explicit loads and creation have already invalidated the binding in
        // their prefixes. An unpaired Loaded can arrive long after readiness
        // returned. Only the same authority and exact file can keep the host.
        if (!Ready && !Paused) return false;
        if (thread != Environment.CurrentManagedThreadId || !SaveManager.HasInstance ||
            !game.IsSaveFileLoaded || pending?.State != null || deferred.HasValue)
        {
            Pause();
            return true;
        }
        if (!PhotonAuthority.IsLocalMaster || session != PhotonAuthority.Current) return false;
        try
        {
            if (Selection(game) != bound) return false;
            // Before a new shop's first save the old slot is not its checkpoint.
            if (boundKey != null)
            {
                var snapshot = NativeSnapshot.Read(game, bound.Slot, bound.File) ?? throw new FileNotFoundException();
                if (snapshot.Key != boundKey) return false;
            }
            failed = false;
        }
        catch (Exception error) when (InvalidFile(error)) { Pause(); }
        return true;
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
            var next = SaveManager.HasInstance ? SaveManager.Instance : null;
            if (!isHost || !PhotonAuthority.IsLocalMaster)
            {
                Revoke();
                Attach(next);
                return false;
            }
            var current = PhotonAuthority.Current;
            if (session.Active && current != session) Revoke();
            if (next == null)
            {
                // Keep the subscription and in-flight capture until the source is
                // known. An absent singleton alone cannot authorize a fresh host.
                Pause();
                return false;
            }
            Attach(next);
            if (manager == null || reloadRequired || awaitingLoad) return false;
            if (current != session)
            {
                session = current;
                if (session.Native) solo.Binding("restoring");
            }
            if (!manager.IsSaveFileLoaded)
            {
                // Only a real load boundary invalidates the selected shop. Never
                // re-read an old sidecar on the strength of a rising ready flag.
                Pause();
                return false;
            }
            if (failed && Environment.TickCount64 < retryAt) return false;
            (int Slot, string File) selection;
            try { selection = Selection(manager); }
            catch (Exception error) when (InvalidFile(error))
            {
                // Slot metadata and paths can disappear independently of the
                // loaded flag. Revalidate the original file when they return.
                Pause();
                return false;
            }
            NativeSnapshot? switched = null;
            if ((Ready || Paused) && selection != bound)
            {
                // Never read a stale sidecar while the slot and path are being
                // updated independently. A backup alias is safe only when its
                // profile and bytes match the live native key.
                Pause();
                if (disputed == selection) return false;
                disputed = selection;
                try
                {
                    if (selection.Slot == bound.Slot)
                    {
                        if (boundKey == null || pending != null || deferred != null ||
                            NativeSnapshot.Read(manager, selection.Slot, selection.File)?.Key != boundKey)
                            return false;
                        bound = selection;
                    }
                    else
                    {
                        if (selection.File == bound.File ||
                            selection.File != CanonicalFile(GameSaveRoot.Path, manager.GetSlotPath(selection.Slot)))
                            return false;
                        switched = NativeSnapshot.Read(manager, selection.Slot, selection.File);
                        if (switched == null) return false;
                    }
                }
                catch (Exception error) when (InvalidFile(error)) { return false; }
            }
            disputed = null;
            if (Paused && selection == bound) return Resume(manager);
            if (Ready && selection == bound)
            {
                lock (outstanding)
                {
                    if (unansweredFrames < WarningFrames && outstanding.TryGetValue(manager.Pointer, out var writers) &&
                        writers.Shop == shopGeneration &&
                        ++unansweredFrames == WarningFrames) CheckpointFailed = true;
                }
                return true;
            }
            Ready = Paused = false;
            lock (outstanding)
            {
                shopGeneration++;
                unansweredFrames = 0;
                pending = null;
                deferred = null;
            }
            SaveKey? key = null;
            if (freshManager == manager.Pointer && (freshSlot == null || freshSlot == selection.Slot))
                freshSlot = selection.Slot;
            else
            {
                freshManager = IntPtr.Zero;
                var snapshot = switched ?? NativeSnapshot.Read(manager, selection.Slot, selection.File);
                key = snapshot?.Key ?? throw new FileNotFoundException();
            }
            bound = selection;
            boundKey = key;
            InterruptedWrite = key != null && unfinished.TryGetValue(selection, out var previous) && previous != key;
            restoring = true;
            loaded(key);
            unfinished.Remove(selection);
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
            lock (outstanding)
                if (!Paused) pending = null;
            return Ready = false;
        }
    }

    private void Pause()
    {
        if (!Ready) return;
        Ready = false;
        Paused = true;
    }

    private static bool InvalidFile(Exception error) => error is InvalidDataException or IOException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private bool Resume(SaveManager game)
    {
        (Capture Request, NativeSnapshot After)? finish;
        int token;
        // A native writer may already have replaced the file while its Finish
        // is still pending. Wait for that event instead of adopting its bytes.
        lock (outstanding)
        {
            if (pending?.State != null)
            {
                // Timeout is only diagnostic. Even a currently unchanged file
                // can still be replaced before the matching Finish arrives.
                if (unansweredFrames < WarningFrames && ++unansweredFrames == WarningFrames)
                    CheckpointFailed = true;
                return false;
            }
            finish = deferred;
            token = revision;
        }
        // Before the first save of a confirmed new game the old slot file,
        // if present, belongs to its predecessor. Never adopt it as a key.
        if (boundKey != null || finish.HasValue)
        {
            var current = NativeSnapshot.Read(game, bound.Slot, bound.File);
            if (finish is { } write ? write.After != current : current?.Key != boundKey)
                throw new InvalidDataException();
        }
        lock (outstanding)
        {
            // A new request or a late error invalidates the observed finish.
            if (!Paused || token != revision || finish.HasValue != deferred.HasValue) return false;
            Paused = failed = false;
            Ready = true;
            deferred = null;
        }
        if (finish is { } completed) Commit(completed.Request, completed.After);
        return Ready;
    }

    private Capture? Track(SaveManager game, IntPtr source, bool finished, SaveCall? completed)
    {
        lock (outstanding)
        {
            if (active != this || !ReferenceEquals(manager, game)) return null;
            bool main = thread == Environment.CurrentManagedThreadId;
            outstanding.TryGetValue(source, out var writers);
            var (count, shop) = writers;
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
                else if (count > 1) outstanding[source] = (count - 1, shop);
                pending = null;
                if (request?.State == null) return null;
                if (count > 1 && completed is not { SameTarget: true })
                {
                    CheckpointFailed = true;
                    return null;
                }
                if (main) return request;
                CheckpointFailed = true;
                return null;
            }

            // A different outer Save may also return before its writer
            // finishes. Only a timeout allows recovery from a missing event,
            // and never proves that the earlier writer actually ran.
            // Once a shop has changed there is no valid predecessor snapshot
            // to consult. Drain old writers even after the warning threshold.
            bool expired = main && Ready && count == 1 && shop == shopGeneration &&
                unansweredFrames >= WarningFrames;
            bool checkPredecessor = expired && pending?.State != null;
            var predecessor = pending?.Before;
            if (expired) count = 0;
            if (count == 0) unansweredFrames = 0;
            revision++;
            // Count both until we prove a write preceded the new request.
            // Otherwise an intervening Finish could release the next writer.
            outstanding[source] = (checkPredecessor ? 2 : count + 1, count == 0 ? shopGeneration : shop);
            if (main && (Ready || Paused) && boundKey != null)
                unfinished.TryAdd(bound, boundKey);
            pending = null;
            if (Paused)
            {
                // No live capture is authorized while the selection is unconfirmed.
                deferred = null;
                CheckpointFailed = true;
                return null;
            }
            if (!Ready) return null;
            // An earlier shop may never send its final notification. Permit
            // a synchronous Save on the new shop only if its own matching
            // native call returns normally. Keep the old writer outstanding.
            bool scopedRetry = count == 1 && shop != shopGeneration && call != null;
            if ((count != 0 && !scopedRetry) || !main)
            {
                CheckpointFailed = true;
                return null;
            }
            return pending = new Capture
            {
                Revision = revision,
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
            if ((!Ready && !Paused) || !PhotonAuthority.IsLocalMaster || session != PhotonAuthority.Current) return;
            var current = SaveManager.HasInstance ? SaveManager.Instance : null;
            if (current != null && current.Pointer != source)
            {
                Revoke();
                return;
            }
            // A missing singleton cannot be queried. For a pre-gap request,
            // observe only the original file and verify again on reattachment.
            if (current == null || !game.IsSaveFileLoaded) Pause();
            var selection = current == null ? bound : Selection(game);
            // The selection can change between Unity frames, before Update has
            // invalidated the previous host. Never export it to the other slot.
            bool slotWrite = finished && request.CheckedSlot && selection.Slot == bound.Slot &&
                selection.File == request.SlotFile;
            if (selection != bound && !slotWrite)
            {
                Pause();
                throw new InvalidDataException();
            }
            if (!finished)
            {
                if (Paused) throw new InvalidOperationException();
                request.SelectedFile = selection.File;
                request.SlotFile = CanonicalFile(GameSaveRoot.Path, game.GetSlotPath(selection.Slot));
                request.Before = NativeSnapshot.Read(selection.Slot, request.SlotFile, selection.File);
                // A confirmed new game has no key until its first native save.
                if (boundKey == null) unfinished.TryAdd(bound, request.Before?.Key);
                // The game can load a backup and then save to the primary slot.
                // Record the primary file as well to distinguish a real write.
                if (request.SlotFile != selection.File)
                {
                    try
                    {
                        request.BeforeSlot = NativeSnapshot.Read(selection.Slot, request.SlotFile, request.SlotFile);
                        request.CheckedSlot = true;
                        unfinished.TryAdd((selection.Slot, request.SlotFile), request.BeforeSlot?.Key);
                    }
                    catch (Exception error) when (InvalidFile(error)) { /* Only the selected file is eligible. */ }
                }
                // If even the previous native write hasn't been observed,
                // its late write could be mistaken for this one. Skip this
                // ambiguous pair and wait for the next isolated request.
                if (request.CheckPredecessor)
                {
                    if (request.Predecessor == request.Before) throw new InvalidDataException();
                    lock (outstanding)
                    {
                        if (pending != request) return;
                        outstanding[source] = (1, shopGeneration);
                    }
                }
                // Write only into the original token. A reentrant reset or
                // second request during capture must not revive it.
                request.State = capture() ?? throw new InvalidOperationException();
                return;
            }
            var after = NativeSnapshot.Read(selection.Slot, request.SlotFile, selection.File);
            if (selection != bound)
            {
                if (after == null || after == request.BeforeSlot ||
                    CanonicalFile(GameSaveRoot.Path, game.GetSlotPath(selection.Slot)) != request.SlotFile)
                    throw new InvalidDataException();
                bound = selection;
            }
            // A bare Finish with neither a write nor a completed Save call
            // might belong to the previous checkpoint. Keep the capture for
            // the real finish without modifying the old ledger.
            if (!after.HasValue || (!slotWrite && request.Before == after &&
                (completed is not { SameTarget: true } || after.Value.Key != boundKey)))
            {
                lock (outstanding)
                    if (completed == null && (Ready || Paused) && !outstanding.ContainsKey(source)) pending = request;
                CheckpointFailed = true;
                return;
            }
            // Do not capture, publish or mutate the store while paused. Pair this
            // finish only with its request and the exact observed native write.
            if (Paused)
            {
                lock (outstanding)
                    if (request.Revision == revision) deferred = (request, after.Value);
            }
            else Commit(request, after.Value);
        }
        catch (Exception error)
        {
            CheckpointFailed = true;
            log($"Shop checkpoint skipped ({error.GetType().Name}).");
        }
    }

    private void Commit(Capture request, NativeSnapshot after)
    {
        try
        {
            // The native file can be serialized on either side of a debit.
            // Keep request-time settings, never infer which balance was
            // serialized from the live balance or a changed file digest.
            var latest = capture() ?? throw new InvalidOperationException();
            if (request.Revision != revision || !MatchesCurrentShop()) throw new InvalidDataException();
            var state = request.State!;
            // Growth is monotonic within this shop. The native writer may already
            // have serialized boxes outside the bounds seen at request time.
            state.UnloadingArea = latest.UnloadingArea ?? state.UnloadingArea;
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
            boundKey = after.Key;
            freshManager = IntPtr.Zero;
            saved(after.Key, state);
            unfinished.Remove((bound.Slot, request.SelectedFile));
            if (request.CheckedSlot) unfinished.Remove((bound.Slot, request.SlotFile));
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
        before.HireRevision != after.HireRevision ||
        before.Roster.BuyerPaidPeriod != after.Roster.BuyerPaidPeriod ||
        before.Roster.PickerPaidPeriod != after.Roster.PickerPaidPeriod ||
        (!before.Roster.BuyerHired && after.Roster.BuyerHired) ||
        (!before.Roster.PickerHired && after.Roster.PickerHired) ||
        (after.Spent > 0 && (before.Day != after.Day || after.Spent > before.Spent)) ||
        !before.Invoices.SetEquals(after.Invoices) || !before.Placed.SetEquals(after.Placed);

    // Re-entry, even under the old room pointer, proves neither ownership of
    // the previous live state nor a rollback to the last native checkpoint.
    public void Revoke()
    {
        if (Ready || Paused)
        {
            reloadRequired = true;
            freshManager = IntPtr.Zero;
        }
        Reset();
    }

    public void Reset()
    {
        Ready = Paused = failed = CheckpointFailed = InterruptedWrite = false;
        lock (outstanding)
        {
            revision++;
            pending = null;
            deferred = null;
        }
        boundKey = null;
        disputed = null;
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
