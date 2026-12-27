using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
}

var dir = Directory.CreateTempSubdirectory("aio-runtime-");
try
{
    GameSaveRoot.Path = dir.FullName;
    SaveManager.HasInstance = true;
    var manager = SaveManager.Instance;
    manager.m_SlotInfo = new SaveInfo { SlotIndex = 0, IsCorrupt = false };
    manager.CurrentSaveFilePath = manager.GetSlotPath(0);
    var file = Path.Combine(dir.FullName, manager.CurrentSaveFilePath);
    File.WriteAllText(file, "solo");
    Lifecycle(manager);
    Checkpoints.Run(manager, file);
}
finally { dir.Delete(true); }

static void Lifecycle(SaveManager manager)
{
    var plugin = new Plugin();
    var runtime = new GameRuntime(plugin, Trace.Record);
    var bridge = ShopPanel.Bridge;
    Check(!plugin.CanPurchase(), "checkout blocked before first frame");
    OfflineMode = true;
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "staff", "delivery:False", "panel" }), "menu");

    InRoom = true;
    CurrentRoom = new Room(1);
    runtime.Update();
    Check(!plugin.CanPurchase() && bridge.Current == null && !Trace.Events.Contains("picker") && ShopPanel.Notice() != null,
        "wait for native load before activating any worker");
    manager.IsSaveFileLoaded = true;
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "apply:3:4", "staff", "delivery:True", "racks",
        "panel", "buyer created", "buyer:0", "picker" }), "offline order without Photon client or actor");
    var solo = bridge.Current!.Value;
    Check(plugin.CanPurchase(), "confirmed solo checkout");
    manager.m_SlotInfo.SlotIndex++;
    Check(!plugin.CanPurchase(), "slot switch blocks before the next frame");
    manager.m_SlotInfo.SlotIndex--;
    Check(plugin.CanPurchase(), "confirmed selection restored");
    MoneyManager.HasInstance = true;
    runtime.Update();
    Check(!Trace.Events.Any(e => e.StartsWith("ready:")), "no readiness before avatar");
    PlayerManager.Instance.LocalPlayer = true;
    runtime.Update();
    runtime.Update();
    Check(Trace.Events.Count(e => e == "ready:offline") == 1 && Sent.Count == 0, "offline readiness");
    Trace.Events.Clear();
    InRoom = false;
    Check(!plugin.CanPurchase(), "checkout blocked on exit before update");
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore", "reset",
        "staff", "delivery:False", "panel" }) && bridge.Current == null, "exit");
    InRoom = true;
    runtime.Update();
    Check(bridge.Current!.Value.SessionId != solo.SessionId && Trace.Events.Count(e => e == "ready:offline") == 1,
        "offline re-entry");
    Console.WriteLine("PASS menu, solo authority without network, delayed readiness, exit and re-entry");

    OfflineMode = false;
    CurrentRoom = new Room(2);
    NetworkingClient = new LoadBalancingClient(1);
    LocalPlayer = MasterClient = new Player(0);
    IsMasterClient = true;
    Trace.Events.Clear();
    runtime.Update();
    Check(bridge.Current == null && !Trace.Events.Contains("picker") && Trace.Events.Contains("delivery:False"),
        "no online authority without valid actors");
    LocalPlayer = MasterClient = new Player(1);
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "apply:3:4", "staff", "delivery:True", "racks",
        "panel", "ready:host", "buyer created", "buyer:0", "picker" }), "host order");
    var snapshot = bridge.Current!.Value;
    Check(plugin.CanPurchase(), "confirmed online host checkout");
    Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
        SessionAction.SetDailyBudget, 123)), "submit");
    runtime.Update();
    Check(Trace.Events.Contains("buyer:123") && Trace.Events.Count(e => e == "buyer created") == 1 &&
        Trace.Events.Count(e => e == "ready:host") == 1, "fresh settings, same action history");
    snapshot = bridge.Current!.Value;
    Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
        SessionAction.SetOrderLimit, 46)), "remote order limit");
    runtime.Update();
    snapshot = bridge.Current!.Value;
    Check(snapshot.OrderLimit == 46 && plugin.CanPurchase(), "host uses changed limit");
    Console.WriteLine("PASS online authority, host, frame order and command propagation");

    IsMasterClient = false;
    LocalPlayer = new Player(2);
    CurrentRoom = new Room(3);
    CurrentRoom.Players[1] = MasterClient;
    Check(!plugin.CanPurchase(), "new room cannot reuse old confirmation");
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore",
        "reset", "staff", "delivery:False", "panel" }), "client awaiting snapshot");
    Check(SessionReply.TryRequest(Sent.Last().Payload, out var nonce), "request");
    Check(!plugin.CanPurchase(), "client local limits cannot authorize early checkout");
    var reply = SessionReply.Encode(nonce, null, snapshot);
    NetworkingClient.Handlers.Single().Invoke(new(175, 1, new Il2CppStructArray<byte>(reply)));
    Check(!plugin.CanPurchase(), "queued answer has not applied host limits");
    runtime.Update();
    runtime.Update();
    Check(Trace.Events.Count(e => e == "ready:client") == 1 && !Trace.Events.Contains("picker") &&
        !Trace.Events.Contains("buyer created") && bridge.Current.Equals(snapshot), "client cannot act");
    Check(plugin.CanPurchase() && plugin.MatchesSynchronizedLimits(46, 4), "confirmed client uses host limits");
    plugin.ApplySynchronizedLimits(3, 4);
    Check(!plugin.CanPurchase(), "mismatched limits block checkout");
    plugin.ApplySynchronizedLimits(46, 4);
    Check(plugin.CanPurchase(), "matching limits restore checkout");
    Console.WriteLine("PASS host cleanup, client handshake, readiness and worker gating");

    int reads = manager.SlotLookups;
    MasterClient = LocalPlayer;
    IsMasterClient = true;
    Check(!plugin.CanPurchase(), "migration blocks checkout before update");
    runtime.Update();
    manager.OnSaveRequested!.Invoke();
    manager.OnSaveFinished!.Invoke();
    Check(bridge.Suspended && bridge.Current == null && manager.SlotLookups == reads && ShopPanel.Notice() != null,
        "new master cannot bind or save a client shop");
    Console.WriteLine("PASS migration blocked before reading a native slot");

    IsMasterClient = true;
    LocalPlayer = MasterClient = new Player(1);
    CurrentRoom = new Room(4);
    Trace.Events.Clear();
    Trace.FailReport = true;
    runtime.Update();
    runtime.Update();
    Check(bridge.Current!.Value.SessionId != snapshot.SessionId && Trace.Events.Count(e => e == "buyer:0") == 2 &&
        Trace.Events.Count(e => e == "Shop readiness check unavailable (InvalidOperationException).") == 1 &&
        !Trace.Events.Any(e => e.Contains("private")), "new shop with isolated diagnostic failure");
    Console.WriteLine("PASS fresh roster and single sanitized diagnostic after failure");

    Trace.Events.Clear();
    Trace.FailPurchase = true;
    runtime.Update();
    int afterFault = Trace.Events.Count;
    runtime.Update();
    runtime.Dispose();
    Check(!plugin.CanPurchase(), "disposed runtime blocks checkout");
    Check(Trace.Events.Count == afterFault && Trace.Events.Count(e => e == "buyer:0") == 1 &&
        !Trace.Events.Contains("picker") && Trace.Events.Contains("unload") &&
        Trace.Events.Contains("Could not release ShopPanel (InvalidOperationException).") &&
        Trace.Events.IndexOf("panel disposed") < Trace.Events.IndexOf("reset") &&
        NetworkingClient.Handlers.Count == 0 && bridge.Current == null &&
        Trace.Events.Contains("staff disposed") && Trace.Events.Contains("delivery disposed"),
        "stop before retry even after cleanup exception");
    Console.WriteLine("PASS uncertain native operation, no retry, idempotent unload");

    Trace.Events.Clear();
    Trace.FailConstruction = true;
    try { _ = new GameRuntime(plugin, Trace.Record); throw new Exception("Expected constructor failure"); }
    catch (InvalidOperationException) { }
    Check(Trace.Events.SequenceEqual(new[] { "racks disposed", "delivery disposed", "staff disposed" }),
        "partial startup rollback");
    Console.WriteLine("PASS partial startup rollback");
}
