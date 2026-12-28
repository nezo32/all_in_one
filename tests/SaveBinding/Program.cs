using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Persistence;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

static void Check(bool ok, string what)
{
    if (!ok) throw new Exception(what);
}

var dir = Directory.CreateTempSubdirectory("aio-binding-");
try
{
    GameSaveRoot.Path = dir.FullName;
    var store = new SaveStore(Path.Combine(dir.FullName, "mod"));
    var logs = new List<string>();
    var loads = new List<SaveKey?>();
    var saves = new List<SaveKey>();
    int limit = 0;
    (float X, float Z, float Width, float Height)? area = null;
    void Load(SaveKey? key)
    {
        loads.Add(key);
        var loaded = key != null && store.Load(key, out var state) == SaveRead.Loaded ? state : null;
        limit = loaded?.OrderLimit ?? 0;
        area = loaded?.UnloadingArea;
    }
    bool captureEnabled = true;
    Action? duringCapture = null;
    SessionHost? supplyHost = null;
    ShopState? Capture()
    {
        duringCapture?.Invoke();
        if (!captureEnabled) return null;
        var state = new ShopState();
        supplyHost?.Capture(state);
        state.OrderLimit = limit;
        state.UnloadingArea = area;
        return state;
    }
    void Save(SaveKey key, ShopState state)
    {
        if (store.Save(key, state)) saves.Add(key);
    }
    var game = SaveManager.Instance;
    game.CurrentSaveFilePath = game.GetSlotPath(0);
    var file = Path.Combine(dir.FullName, game.CurrentSaveFilePath);
    File.WriteAllText(file, "original");
    using var binding = new SaveBinding(logs.Add, Load, Capture, Save);
    Check(!binding.Update(true), "no manager");
    SaveManager.HasInstance = true;
    Check(!binding.Update(true), "menu");
    InRoom = OfflineMode = true;
    CurrentRoom = new Room(1);
    Check(!binding.Update(true), "wait for game load");
    game.IsSaveFileLoaded = true;
    Check(binding.Update(true) && loads.Count == 1 && loads[0] != null, "late host attach");
    int reads = game.SlotLookups;
    for (int i = 0; i < 100; i++) Check(binding.Update(true), "steady session");
    Check(game.SlotLookups == reads && loads.Count == 1, "no per-frame hashing");
    limit = 72;
    game.DuringSave = () => limit = 73;
    game.Save();
    game.DuringSave = null;
    Check(saves.Count == 1 && File.ReadAllText(file) == "original" &&
        store.Load(saves[0], out var captured) == SaveRead.Loaded && captured!.OrderLimit == 72,
        "save mod-only changes on unchanged bytes, capture settings on request");
    game.OnSaveRequested!.Invoke();
    // A real rewrite with identical bytes is independent evidence when
    // the callbacks are asynchronous and no Save frame is available.
    var written = File.GetLastWriteTimeUtc(file);
    File.WriteAllText(file, "original");
    File.SetLastWriteTimeUtc(file, written.AddSeconds(2));
    game.OnSaveFinished!.Invoke();
    Check(saves.Count == 2 && saves[0] == saves[1] &&
        store.Load(saves[0], out captured) == SaveRead.Loaded && captured!.OrderLimit == 73,
        "same exact snapshot tracks last confirmed settings");
    captureEnabled = false;
    game.OnSaveRequested.Invoke();
    game.OnSaveFinished.Invoke();
    Check(saves.Count == 2, "absent capture cannot replace saved state");
    Check(binding.CheckpointFailed, "incomplete snapshot warning");
    game.m_SlotInfo.SlotIndex = 1;
    game.CurrentSaveFilePath = game.GetSlotPath(1);
    Check(!binding.MatchesCurrentShop(), "native hooks refuse a different selection immediately");
    game.OnSaveRequested.Invoke();
    game.OnSaveFinished.Invoke();
    Check(!binding.Ready && binding.CheckpointFailed && saves.Count == 2,
        "slot switch between frames cancels old capture");
    game.m_SlotInfo.SlotIndex = 0;
    game.CurrentSaveFilePath = game.GetSlotPath(0);
    Check(binding.Update(true) && binding.CheckpointFailed && limit == 73 && loads.Count == 1,
        "return to the live shop without clearing a failed checkpoint or reloading the old roster");
    captureEnabled = true;
    game.OnSaveRequested.Invoke();
    game.OnSaveRequested.Invoke();
    game.OnSaveFinished.Invoke();
    game.OnSaveFinished.Invoke();
    Check(binding.CheckpointFailed && saves.Count == 2, "overlapping saves are ambiguous");

    void Request(int value)
    {
        limit = value;
        game.OnSaveRequested!.Invoke();
    }
    void Finish(string bytes)
    {
        File.WriteAllText(Path.Combine(dir.FullName, game.CurrentSaveFilePath), bytes);
        game.OnSaveFinished!.Invoke();
    }
    void Recover(int before, int value, Action? prepare = null)
    {
        Check(binding.CheckpointFailed && saves.Count == before, "no ambiguous capture published");
        prepare?.Invoke();
        Request(value);
        Finish("confirmed " + value);
        Check(!binding.CheckpointFailed && saves.Count == before + 1 &&
            store.Load(saves.Last(), out var state) == SaveRead.Loaded && state!.OrderLimit == value,
            "single request works after all finishes");
    }
    Request(1);
    Request(2);
    Request(3);
    Finish("first");
    Finish("third");
    Finish("second");
    Recover(2, 4);
    Request(5);
    Request(6);
    Finish("five");
    Request(7);
    Finish("six");
    Finish("seven");
    Recover(3, 8);
    Request(9);
    game.IsSaveFileLoaded = false;
    Check(!binding.Update(true), "temporary unload with a save pending");
    game.IsSaveFileLoaded = true;
    for (int i = 0; i < 240; ++i) Check(!binding.Update(true), "still waiting for the first shop");
    game.LoadLast();
    game.m_SlotInfo.SlotIndex = 1;
    game.CurrentSaveFilePath = game.GetSlotPath(1);
    var otherFile = Path.Combine(dir.FullName, game.CurrentSaveFilePath);
    File.WriteAllText(otherFile, "11");
    Check(!binding.Update(true) && !binding.Update(true) && !binding.MatchesCurrentShop(),
        "stale IsSaveFileLoaded cannot reactivate a shop before OnSaveLoaded");
    game.OnSaveLoaded!.Invoke();
    Check(binding.Update(true), "load second shop while saving first");
    for (int i = 0; i < 240; ++i) Check(binding.Update(true), "the second shop stays available");
    Request(12);
    File.WriteAllText(otherFile, "second write still in progress");
    game.OnSaveFinished.Invoke();
    Check(saves.Count == 4 && store.Load(loads.Last()!, out _) == SaveRead.Missing,
        "old finish past the warning threshold cannot publish an unfinished write in the new shop");
    Finish("12");
    Recover(4, 13);
    Request(14);
    game.ShowSaveErrorMessage("failure");
    Request(15);
    Finish("partial");
    Finish("15");
    Recover(5, 16);
    captureEnabled = false;
    Request(17);
    captureEnabled = true;
    Request(18);
    Finish("17");
    Finish("18");
    Recover(6, 19);
    binding.Reset();
    Request(20);
    Check(binding.Update(true), "shop ready after reset");
    Request(21);
    Finish("20");
    Finish("21");
    Recover(7, 22);
    Request(23);
    SaveManager.HasInstance = false;
    Check(!binding.Update(true) && binding.Paused, "temporary absence preserves capture");
    SaveManager.HasInstance = true;
    Check(!binding.Update(true), "wait for the outstanding writer");
    for (int i = 0; i < 120; i++) binding.Update(true);
    Check(!binding.Update(true) && binding.Paused && binding.CheckpointFailed && !binding.LoadFailed,
        "timeout alone cannot prove that a still unchanged file is final");
    Request(24);
    Finish("23");
    Finish("24");
    Check(!binding.Update(true) && binding.LoadFailed, "overlap while paused cannot bind either write");
    Recover(8, 25, () =>
    {
        game.LoadLast();
        game.OnSaveLoaded.Invoke();
        Check(binding.Update(true), "explicit reload after ambiguous overlapping saves");
    });
    duringCapture = () => Request(27);
    Request(26);
    duringCapture = null;
    Finish("26");
    Finish("27");
    Recover(9, 28);
    Request(29);
    System.Threading.Tasks.Task.Run(() => game.OnSaveFinished!.Invoke()).GetAwaiter().GetResult();
    Recover(10, 30);
    game.CurrentSaveFilePath = game.GetSlotPath(0);
    game.m_SlotInfo.SlotIndex = 0;
    Check(binding.Update(true), "return to original shop");
    Console.WriteLine("PASS overlapping requests, interleaved finishes, late finish after load, errors, reset and recovery");
    saves.Clear();
    Console.WriteLine("PASS request-time capture, unchanged bytes, last confirmed settings, missing capture");

    void NativeSave(string data, int orderLimit)
    {
        limit = orderLimit;
        game.OnSaveRequested!.Invoke();
        File.WriteAllText(file, data);
        game.OnSaveFinished!.Invoke();
        game.OnSaveFinished.Invoke();
        Check(File.ReadAllText(file) == data, "original preserved");
    }
    NativeSave("day one", 25);
    NativeSave("day two", 45);
    Check(saves.Count == 2 && saves[0] != saves[1], "two distinct checkpoints, no duplicate finish");
    binding.Dispose();
    Check(game.OnSaveLoaded == null && game.OnSaveRequested == null && game.OnSaveFinished == null,
        "detach callbacks");
    using var restarted = new SaveBinding(logs.Add, Load, Capture, Save);
    limit = 0;
    Check(restarted.Update(true) && limit == 45 && loads.Last() == saves[1], "restart");
    int activeLoads = loads.Count;
    limit = 46;
    game.OnSaveLoaded!.Invoke();
    Check(restarted.Update(true) && loads.Count == activeLoads && limit == 46,
        "duplicate Loaded on the current key does not undo live changes");
    using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        game.OnSaveLoaded.Invoke();
        Check(!restarted.MatchesCurrentShop() && !restarted.Update(true) && loads.Count == activeLoads,
            "unreadable file pauses an unpaired Loaded");
    }
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && loads.Count == activeLoads && limit == 46,
        "matching bytes after lock keep the live host");
    game.LoadLast();
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && loads.Count == activeLoads + 1 && limit == 45,
        "explicit reload of identical bytes still restores the sidecar");
    Console.WriteLine("PASS repeated Loaded with same bytes, temporary file lock and explicit same-file rollback");
    File.WriteAllText(file, "day one");
    game.OnSaveLoaded!.Invoke();
    Check(!restarted.Ready && restarted.Update(true) && limit == 25 && loads.Last() == saves[0], "same-slot rollback");
    var backup = Path.Combine(dir.FullName, "backup.es3");
    File.WriteAllText(backup, "day two");
    game.CurrentSaveFilePath = backup;
    Check(!restarted.Update(true) && restarted.Paused && restarted.LoadFailed,
        "a different version at a different path needs confirmation");
    game.OnSaveLoaded!.Invoke();
    Check(restarted.Update(true) && limit == 45, "same slot restored from a backup filename");
    var other = Directory.CreateDirectory(Path.Combine(dir.FullName, "profile-two"));
    GameSaveRoot.Path = other.FullName;
    game.CurrentSaveFilePath = "backup.es3";
    File.WriteAllText(Path.Combine(other.FullName, "backup.es3"), "day two");
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && limit == 0 && loads.Last() != saves[1], "same slot in another profile");
    GameSaveRoot.Path = dir.FullName;
    game.CurrentSaveFilePath = game.GetSlotPath(1);
    game.m_SlotInfo.SlotIndex = 1;
    File.WriteAllText(Path.Combine(dir.FullName, game.CurrentSaveFilePath), "day two");
    Check(restarted.Update(true) && limit == 0 && loads.Last() != saves[1], "identical bytes in a different slot");
    Console.WriteLine("PASS exact bytes, host restart, rollback, late attach, distinct slots and backup");

    game.m_SlotInfo.SlotIndex = 0;
    game.CurrentSaveFilePath = file;
    game.CreateLoadNewSave(game.m_SlotInfo);
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Ready && restarted.Update(true) && loads.Last() == null && limit == 0, "new shop over old file");
    game.OnSaveRequested!.Invoke();
    game.OnSaveFinished!.Invoke();
    Check(saves.Count == 2 && store.Load(saves[0], out var old) == SaveRead.Loaded && old!.OrderLimit == 25,
        "no new-shop data over untouched old bytes");
    NativeSave("fresh shop", 66);
    game.LoadLast();
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && limit == 66, "new shop first save");
    game.CreateLoadNewSave_MP(game.m_SlotInfo);
    Check(restarted.Update(true) && loads.Last() == null, "new multiplayer shop");
    game.Load(game.m_SlotInfo);
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && limit == 66, "explicit same slot load");
    game.OnSaveRequested!.Invoke();
    game.LoadLast();
    game.OnSaveFinished!.Invoke();
    game.OnSaveLoaded.Invoke();
    Check(saves.Count == 3 && restarted.Update(true) && limit == 66, "load cancels pending checkpoint");
    game.OnSaveRequested!.Invoke();
    game.ShowSaveErrorMessage("failure");
    File.WriteAllText(file, "partial");
    game.OnSaveFinished!.Invoke();
    Check(saves.Count == 3 && restarted.CheckpointFailed, "native failure");
    game.OnSaveRequested.Invoke();
    CurrentRoom = new Room(2);
    File.WriteAllText(file, "other");
    game.OnSaveFinished.Invoke();
    Check(saves.Count == 3, "room changed during save");
    Check(!restarted.Update(true) && restarted.LoadFailed, "new owner must confirm the shop");
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && limit == 0, "unmodded bytes have no checkpoint");
    game.OnSaveRequested.Invoke();
    OfflineMode = false;
    NetworkingClient = new LoadBalancingClient(1);
    IsMasterClient = false;
    LocalPlayer = new Player(2);
    MasterClient = new Player(1);
    File.WriteAllText(file, "lost authority");
    game.OnSaveFinished.Invoke();
    reads = game.SlotLookups;
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Update(true) && !restarted.Update(false), "client never ready");
    game.OnSaveRequested.Invoke();
    game.OnSaveFinished.Invoke();
    Check(saves.Count == 3 && reads == game.SlotLookups, "client no read or write");
    Console.WriteLine("PASS new game, failure, authority loss, unmodded save, client isolation");

    LocalPlayer = MasterClient;
    IsMasterClient = true;
    Check(restarted.Update(true), "online host");
    game.m_SlotInfo.IsCorrupt = true;
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Update(true), "corrupt file");
    game.m_SlotInfo.IsCorrupt = false;
    File.Delete(file);
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Update(true) && !File.Exists(file), "missing is not new");
    File.WriteAllText(file, "");
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Update(true), "empty is not new");
    game.CurrentSaveFilePath = "../outside.es3";
    game.OnSaveLoaded.Invoke();
    Check(!restarted.Update(true) && logs.All(m => !m.Contains(dir.FullName) && !m.Contains(".es3")),
        "outside root rejected and logs sanitized");
    game.CurrentSaveFilePath = backup;
    game.OnSaveLoaded.Invoke();
    Check(restarted.Update(true), "original manager ready");
    game.OnSaveRequested!.Invoke();
    var late = game.OnSaveFinished!;
    var staleLoad = game.OnSaveLoaded!;
    SaveManager.Instance = new SaveManager(2) { IsSaveFileLoaded = true, CurrentSaveFilePath = backup };
    Check(!restarted.Update(true) && restarted.LoadFailed && game.OnSaveRequested == null,
        "a replacement manager cannot restore an old checkpoint without a load");
    staleLoad.Invoke();
    Check(!restarted.Update(true), "a detached manager cannot authorize its replacement");
    SaveManager.Instance.OnSaveLoaded!.Invoke();
    Check(restarted.Update(true) && !restarted.LoadFailed && limit == 45, "new manager confirms explicit load");
    SaveManager.Instance.DuringSave = () =>
    {
        late.Invoke();
        Check(saves.Count == 3, "old manager cannot finish new manager's capture");
    };
    SaveManager.Instance.Save();
    Check(saves.Count == 4, "independent manager has an unambiguous capture");
    Console.WriteLine("PASS damaged and missing saves, sanitized logging, manager replacement");

    var current = SaveManager.Instance;
    current.DuringSave = null;
    var previous = saves.Last();
    limit = 101;
    current.Save(new SaveInfo { SlotIndex = 1 });
    current.Save("slot1.es3");
    Check(saves.Count == 4 && restarted.CheckpointFailed, "foreign Save arguments cannot confirm unchanged file");
    current.DuringSave = () =>
    {
        current.OnSaveFinished!.Invoke();
        Check(saves.Count == 4, "wait for outermost Save");
        throw new IOException("save failed after callback");
    };
    try { current.Save(); }
    catch (IOException) { }
    Check(saves.Count == 4 && restarted.CheckpointFailed, "failed outer Save rejects early callback");
    current.DuringSave = null;
    current.Save();
    Check(saves.Count == 5 && saves.Last() == previous && !restarted.CheckpointFailed,
        "same bytes, same modification time, confirmed native invocation");
    limit = 102;
    current.OnSaveRequested!.Invoke();
    current.OnSaveFinished!.Invoke();
    Check(saves.Count == 5 && store.Load(previous, out var untouched) == SaveRead.Loaded &&
        untouched!.OrderLimit == 101, "duplicate cannot overwrite previous version");
    current.CurrentSaveFilePath = "./backup.es3";
    File.WriteAllText(backup, "after duplicate");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == 6 && restarted.MatchesCurrentShop() && saves.Last() != previous &&
        store.Load(saves.Last(), out var newer) == SaveRead.Loaded && newer!.OrderLimit == 102,
        "real finish after duplicate and equivalent path");
    foreach (bool error in new[] { false, true })
    {
        int confirmed = saves.Count;
        current.OnSaveRequested.Invoke();
        if (error) current.ShowSaveErrorMessage("disk");
        else File.WriteAllText(backup, "unconfirmed");
        for (int i = 0; i < 120; i++) Check(restarted.Update(true), "loaded while awaiting finish");
        Check(restarted.CheckpointFailed && saves.Count == confirmed, "missing Finish warns without publishing");
        limit++;
        current.OnSaveRequested.Invoke();
        current.OnSaveFinished.Invoke();
        Check(saves.Count == confirmed, "late callback after timeout is not write evidence");
        File.WriteAllText(backup, "recovered " + limit);
        current.OnSaveFinished.Invoke();
        Check(!restarted.CheckpointFailed && saves.Count == confirmed + 1 &&
            store.Load(saves.Last(), out var recovery) == SaveRead.Loaded && recovery!.OrderLimit == limit,
            "isolated save recovers after lost finish");
    }
    int complete = saves.Count;
    current.OnSaveRequested.Invoke();
    for (int i = 0; i < 120; i++) restarted.Update(true);
    current.OnSaveRequested.Invoke();
    File.WriteAllText(backup, "late writer");
    current.OnSaveFinished.Invoke();
    File.WriteAllText(backup, "ambiguous writer");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete && restarted.CheckpointFailed,
        "timeout cannot identify a writer that is still running");
    current.Save();
    Check(saves.Count == complete && restarted.CheckpointFailed,
        "unchanged unbound file cannot be adopted by Save");
    current.DuringSave = () =>
    {
        current.OnSaveFinished.Invoke();
        Check(saves.Count == complete, "duplicate waits for normal native return");
        File.WriteAllText(backup, "new complete version");
    };
    current.Save();
    Check(saves.Count == complete + 1 && !restarted.CheckpointFailed,
        "next completed outer Save recovers after ambiguity");
    Console.WriteLine("PASS Save scope, foreign target, exception, duplicate, equivalent path and lost finish recovery");

    void BeginSave(int value)
    {
        limit = value;
        HarmonyLib.Harmony.InvokeSave(current, null, () => current.OnSaveRequested!.Invoke());
    }
    complete = saves.Count;
    BeginSave(10);
    BeginSave(80);
    File.WriteAllText(backup, "first native save 10");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete && restarted.CheckpointFailed,
        "late first Finish cannot attach limit 80 to the first file");
    File.WriteAllText(backup, "second native save 80");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete && restarted.CheckpointFailed, "both overlapping writes stay unbound");
    BeginSave(90);
    File.WriteAllText(backup, "isolated save 90");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete + 1 && !restarted.CheckpointFailed &&
        store.Load(saves.Last(), out var isolated) == SaveRead.Loaded && isolated!.OrderLimit == 90,
        "first isolated outer invocation after both finishes is accepted");
    complete = saves.Count;
    BeginSave(91);
    for (int i = 0; i < 120; i++) restarted.Update(true);
    BeginSave(92);
    File.WriteAllText(backup, "delayed 91");
    current.OnSaveFinished.Invoke();
    BeginSave(93);
    File.WriteAllText(backup, "delayed 92");
    current.OnSaveFinished.Invoke();
    File.WriteAllText(backup, "delayed 93");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete && restarted.CheckpointFailed,
        "timeout without write evidence cannot forget either outstanding writer");
    BeginSave(94);
    File.WriteAllText(backup, "missing finish 94");
    for (int i = 0; i < 120; i++) restarted.Update(true);
    BeginSave(95);
    File.WriteAllText(backup, "recovery 95");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete + 1 && !restarted.CheckpointFailed &&
        store.Load(saves.Last(), out isolated) == SaveRead.Loaded && isolated!.OrderLimit == 95,
        "lost callback after an observed outer write allows later recovery");
    Console.WriteLine("PASS delayed Finish across two outer Save calls, no settings attached to the wrong file");

    supplyHost = new SessionHost(new EmployeeRoster(), (_, _) => throw new Exception("Unexpected native action"));
    var roster = supplyHost.Roster;
    void CheckSupply(int prior, bool pending)
    {
        Check(saves.Count == prior + 1 && !restarted.CheckpointFailed, "published supply checkpoint");
        Check(store.Load(saves.Last(), out var saved) == SaveRead.Loaded && saved != null, "reload supply guard");
        var live = new ShopState();
        supplyHost.Capture(live);
        Check(saved!.SupplyPending == pending && saved.SupplyRevision == live.SupplyRevision &&
            !saved.Uncertain && !saved.PickerUncertain && saved.Spent == 0 && saved.Invoices.Count == 0,
            "only the captured manual order needs review");
        var restored = SessionHost.Restore(saved, (_, _) => false);
        Check(restored.Snapshot().SupplyReview == (pending ? live.SupplyRevision : 0) &&
            !restored.Snapshot().PaymentBlocked, "review after restore is scoped to the buyer");
    }
    void SaveSupply(Action? during, bool pending)
    {
        int prior = saves.Count;
        current.DuringSave = during;
        current.Save();
        current.DuringSave = null;
        CheckSupply(prior, pending);
    }
    SaveSupply(null, false);
    SaveSupply(roster.RequireSupplyReview, true);
    long first = roster.SupplyReview;
    SaveSupply(null, true);
    SaveSupply(roster.RequireSupplyReview, true);
    Check(roster.SupplyReview != first && !roster.TryCompleteSupply(first), "new evidence supersedes old evidence");
    SaveSupply(() => Check(roster.TryCompleteSupply(roster.SupplyReview), "exact completion"), true);
    Check(roster.SupplyReview == 0, "checkpoint review does not mutate the live shop");
    SaveSupply(null, false);
    complete = saves.Count;
    BeginSave(96);
    roster.RequireSupplyReview();
    Check(roster.TryCompleteSupply(roster.SupplyReview), "entire manual order completed during async save");
    File.WriteAllText(backup, "manual purchase inside native save");
    current.OnSaveFinished.Invoke();
    CheckSupply(complete, true);
    Check(roster.SupplyReview == 0 && !roster.Ledger.Uncertain, "no block in live shop");
    SaveSupply(null, false);
    Console.WriteLine("PASS manual order start, update, completion and full cycle during native save");

    var firstArea = (-5f, -3f, 11f, 6f);
    var widerArea = (-7f, -4f, 15f, 9f);
    limit = 105;
    SaveSupply(() => { area = firstArea; limit = 106; }, false);
    Check(store.Load(saves.Last(), out var enlarged) == SaveRead.Loaded &&
        enlarged!.OrderLimit == 105 && enlarged.UnloadingArea == firstArea,
        "first expansion during save, request-time settings and no spurious payment guard");
    complete = saves.Count;
    BeginSave(107);
    area = widerArea;
    limit = 108;
    roster.RequireSupplyReview();
    File.WriteAllText(backup, "growth and delivery while saving");
    current.OnSaveFinished.Invoke();
    CheckSupply(complete, true);
    Check(store.Load(saves.Last(), out enlarged) == SaveRead.Loaded &&
        enlarged!.OrderLimit == 107 && enlarged.UnloadingArea == widerArea,
        "negative-side growth and supply review survive the same async checkpoint");
    SaveSupply(() => area = null, true);
    Check(store.Load(saves.Last(), out enlarged) == SaveRead.Loaded && enlarged!.UnloadingArea == widerArea,
        "an absent late reading cannot erase an already captured expansion");
    Check(roster.TryCompleteSupply(roster.SupplyReview), "complete delivery after growth");
    area = widerArea;
    Console.WriteLine("PASS first and subsequent expansions during save, temporary gap, settings and supply guard");

    var primary = current.GetSlotPath(current.m_SlotInfo.SlotIndex);
    var primaryFile = Path.Combine(dir.FullName, primary);
    File.WriteAllText(primaryFile, "old primary");
    complete = saves.Count;
    int restores = loads.Count;
    limit = 167;
    current.OnSaveRequested!.Invoke();
    current.CurrentSaveFilePath = primary;
    Check(!restarted.Update(true) && restarted.Paused, "path change alone cannot confirm a write");
    File.WriteAllText(primaryFile, "autosave from backup");
    current.OnSaveFinished!.Invoke();
    Check(restarted.Update(true) && !restarted.LoadFailed && !restarted.CheckpointFailed &&
        saves.Count == complete + 1 && loads.Count == restores && store.Load(saves.Last(), out var moved) ==
        SaveRead.Loaded && moved!.OrderLimit == 167 && moved.UnloadingArea == widerArea,
        "backup to primary autosave keeps the live state");
    File.WriteAllText(backup, "autosave from backup");
    current.CurrentSaveFilePath = backup;
    Check(restarted.Update(true) && loads.Count == restores && limit == 167,
        "same slot and bytes under a backup alias do not reload a sidecar");
    current.OnSaveRequested.Invoke();
    current.CurrentSaveFilePath = primary;
    current.OnSaveFinished.Invoke();
    Check(restarted.CheckpointFailed && saves.Count == complete + 1, "unwritten target cannot bind a checkpoint");
    Console.WriteLine("PASS backup-to-primary autosave, equivalent alias, no proof from a path change alone");

    current.CurrentSaveFilePath = backup;
    current.LoadLast();
    current.OnSaveLoaded!.Invoke();
    area = null;
    Check(restarted.Update(true) && area == widerArea, "reload for save recovery with expanded bounds");
    complete = saves.Count;
    current.OnSaveRequested.Invoke();
    current.IsSaveFileLoaded = false;
    Check(!restarted.Update(true), "pause before lost finish");
    current.IsSaveFileLoaded = true;
    for (int i = 0; i < 240; ++i) Check(!restarted.Update(true), "pause before explicit load");
    current.LoadLast();
    current.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && !restarted.InterruptedWrite, "explicit load of unchanged bytes wins over lost finish");
    current.Save("slot1.es3");
    Check(saves.Count == complete && restarted.CheckpointFailed, "foreign call cannot bypass stale writer");
    limit = 168;
    current.Save();
    Check(saves.Count == complete + 1 && !restarted.CheckpointFailed &&
        store.Load(saves.Last(), out var recovered) == SaveRead.Loaded && recovered!.OrderLimit == 168,
        "matching synchronous save works after explicit load even without the old finish");
    current.OnSaveFinished.Invoke();
    Check(saves.Count == complete + 1, "delayed stale notification cannot republish after recovery");
    Console.WriteLine("PASS explicit load and synchronous save after a lost finish, foreign and stale events ignored");

    var ledger = new ShopLedger();
    supplyHost = new SessionHost(new EmployeeRoster(ledger), (_, hire) => hire && ledger.TryCharge(
        () => true, () => { current.Save(); return true; }));
    var beforeHire = supplyHost.Snapshot();
    complete = saves.Count;
    Check(supplyHost.Apply(1, new SessionCommand(beforeHire.SessionId, beforeHire.Version, Guid.NewGuid(),
        SessionAction.Hire, (long)EmployeeRole.Buyer, 10000, 100)) == CommandResult.Applied,
        "successful hiring callback with nested save");
    Check(!ledger.Uncertain && saves.Count == complete + 1 && store.Load(saves.Last(), out var nested) ==
        SaveRead.Loaded && nested is { Uncertain: true, Roster.BuyerHired: false } &&
        SessionHost.Restore(nested, (_, _) => false).Snapshot().PaymentBlocked,
        "save inside the charge is protected before the role is installed");
    current.Save();
    Check(store.Load(saves.Last(), out var settled) == SaveRead.Loaded &&
        settled is { Uncertain: false, Roster.BuyerHired: true, HireRevision: 0 },
        "confirmed hire is safe on the next save and its live revision is never serialized");
    Console.WriteLine("PASS nested save inside hire debit, next settled save, no revision on disk");

    current.OnSaveRequested.Invoke();
    File.WriteAllText(primaryFile, "new primary with no finish");
    current.LoadLast();
    current.CurrentSaveFilePath = primary;
    current.OnSaveLoaded.Invoke();
    Check(restarted.Update(true) && restarted.InterruptedWrite && store.Load(loads.Last()!, out _) == SaveRead.Missing,
        "interrupted backup-to-primary save is not a normal first load");
    current.OnSaveFinished.Invoke();
    current.CreateLoadNewSave_MP(current.m_SlotInfo);
    Check(restarted.Update(true) && !restarted.InterruptedWrite && loads.Last() == null && area == null,
        "a new shop in the same slot has no unresolved checkpoint");
    Console.WriteLine("PASS changed primary after interrupted backup save and fresh shop in an occupied slot");

    var detached = DetachTemporaryManager(restarted);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    Check(!detached.IsAlive, "binding must release detached manager and callback closures");
    GC.KeepAlive(restarted);
    Console.WriteLine("PASS detached manager unsubscribed and collectible while binding remains live");
}
finally { dir.Delete(true); }

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static WeakReference DetachTemporaryManager(SaveBinding binding)
{
    var previous = SaveManager.Instance;
    var next = SaveManager.Instance = new SaveManager(3);
    binding.Update(false);
    Check(previous.OnSaveLoaded == null && previous.OnSaveRequested == null && previous.OnSaveFinished == null &&
        next.OnSaveLoaded != null && next.OnSaveRequested != null && next.OnSaveFinished != null,
        "manager replacement transfers all subscriptions");
    SaveManager.HasInstance = false;
    binding.Update(false);
    SaveManager.Instance = previous;
    Check(next.OnSaveLoaded == null && next.OnSaveRequested == null && next.OnSaveFinished == null,
        "manager detach removes all subscriptions");
    return new WeakReference(next);
}
