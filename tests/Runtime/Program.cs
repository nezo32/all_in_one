using System;
using System.Linq;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
}

var plugin = new Plugin();
var runtime = new GameRuntime(plugin, Trace.Record);
var bridge = ShopPanel.Bridge;
OfflineMode = true;
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "staff", "delivery:False", "racks", "panel" }), "menu");

InRoom = true;
CurrentRoom = new Room(1);
Trace.Events.Clear();
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "apply:3:4", "staff", "delivery:True", "racks",
    "panel", "buyer created", "buyer:0", "picker" }), "offline order without Photon client or actor");
var solo = bridge.Current!.Value;
MoneyManager.HasInstance = true;
runtime.Update();
Check(!Trace.Events.Any(e => e.StartsWith("ready:")), "no readiness before avatar");
PlayerManager.Instance.LocalPlayer = true;
runtime.Update();
runtime.Update();
Check(Trace.Events.Count(e => e == "ready:offline") == 1 && Sent.Count == 0, "offline readiness");
Trace.Events.Clear();
InRoom = false;
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore", "reset",
    "staff", "delivery:False", "racks", "panel" }) && bridge.Current == null, "exit");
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
Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
    SessionAction.SetDailyBudget, 123)), "submit");
runtime.Update();
Check(Trace.Events.Contains("buyer:123") && Trace.Events.Count(e => e == "buyer created") == 1 &&
    Trace.Events.Count(e => e == "ready:host") == 1, "fresh settings, same action history");
Console.WriteLine("PASS online authority, host, frame order and command propagation");

IsMasterClient = false;
LocalPlayer = new Player(2);
CurrentRoom = new Room(3);
CurrentRoom.Players[1] = MasterClient;
Trace.Events.Clear();
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore",
    "reset", "staff", "delivery:False", "racks", "panel" }), "client awaiting snapshot");
Check(SessionReply.TryRequest(Sent.Last().Payload, out var nonce), "request");
var reply = SessionReply.Encode(nonce, null, snapshot);
NetworkingClient.Handlers.Single().Invoke(new(175, 1, new Il2CppStructArray<byte>(reply)));
runtime.Update();
runtime.Update();
Check(Trace.Events.Count(e => e == "ready:client") == 1 && !Trace.Events.Contains("picker") &&
    !Trace.Events.Contains("buyer created") && bridge.Current.Equals(snapshot), "client cannot act");
Console.WriteLine("PASS host cleanup, client handshake, readiness and worker gating");

IsMasterClient = true;
LocalPlayer = MasterClient;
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
