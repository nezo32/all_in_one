using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AllInOne.Core.Persistence;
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
    void Load(SaveKey? key)
    {
        loads.Add(key);
        limit = key != null && store.Load(key, out var state) == SaveRead.Loaded ? state!.OrderLimit : 0;
    }
    bool captureEnabled = true;
    Action? duringCapture = null;
    ShopState? Capture()
    {
        duringCapture?.Invoke();
        return captureEnabled ? new() { OrderLimit = limit } : null;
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
    game.OnSaveRequested!.Invoke();
    limit = 73;
    game.OnSaveFinished!.Invoke();
    Check(saves.Count == 1 && File.ReadAllText(file) == "original" &&
        store.Load(saves[0], out var captured) == SaveRead.Loaded && captured!.OrderLimit == 72,
        "save mod-only changes on unchanged bytes, capture settings on request");
    game.OnSaveRequested.Invoke();
    game.OnSaveFinished.Invoke();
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
    Check(binding.Update(true) && !binding.CheckpointFailed && limit == 73,
        "return to last confirmed checkpoint");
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
    void Recover(int before, int value)
    {
        Check(binding.CheckpointFailed && saves.Count == before, "no ambiguous capture published");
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
    game.LoadLast();
    game.m_SlotInfo.SlotIndex = 1;
    game.CurrentSaveFilePath = game.GetSlotPath(1);
    var otherFile = Path.Combine(dir.FullName, game.CurrentSaveFilePath);
    File.WriteAllText(otherFile, "11");
    Check(binding.Update(true), "load second shop while saving first");
    Request(12);
    game.OnSaveFinished.Invoke();
    Check(saves.Count == 4 && store.Load(loads.Last()!, out _) == SaveRead.Missing,
        "late finish cannot pair file 11 with capture 12");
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
    Check(!binding.Update(true), "temporary detach");
    SaveManager.HasInstance = true;
    Check(binding.Update(true), "reattach same manager");
    Request(24);
    Finish("23");
    Finish("24");
    Recover(8, 25);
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
    File.WriteAllText(file, "day one");
    game.OnSaveLoaded!.Invoke();
    Check(!restarted.Ready && restarted.Update(true) && limit == 25 && loads.Last() == saves[0], "same-slot rollback");
    var backup = Path.Combine(dir.FullName, "backup.es3");
    File.WriteAllText(backup, "day two");
    game.CurrentSaveFilePath = backup;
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
    Check(restarted.Update(true) && limit == 66, "new shop first save");
    game.CreateLoadNewSave_MP(game.m_SlotInfo);
    Check(restarted.Update(true) && loads.Last() == null, "new multiplayer shop");
    game.Load(game.m_SlotInfo);
    Check(restarted.Update(true) && limit == 66, "explicit same slot load");
    game.OnSaveRequested!.Invoke();
    game.LoadLast();
    game.OnSaveFinished!.Invoke();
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
    SaveManager.Instance = new SaveManager(2) { IsSaveFileLoaded = true, CurrentSaveFilePath = backup };
    Check(restarted.Update(true) && game.OnSaveRequested == null && limit == 45, "replace native manager");
    SaveManager.Instance.OnSaveRequested!.Invoke();
    late.Invoke();
    Check(saves.Count == 3, "old manager cannot finish new manager's capture");
    SaveManager.Instance.OnSaveFinished!.Invoke();
    Check(saves.Count == 4, "independent manager has an unambiguous capture");
    Console.WriteLine("PASS damaged and missing saves, sanitized logging, manager replacement");
}
finally { dir.Delete(true); }
