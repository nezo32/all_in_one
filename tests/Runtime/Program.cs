using System;
using System.Linq;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Runtime;
using Photon.Pun;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
}

var plugin = new Plugin();
var runtime = new GameRuntime(plugin, Trace.Record);
var bridge = PhotonBridge.Instance;
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "network", "staff", "delivery:False", "racks", "panel" }), "menu");
PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = true;
bridge.Next = () => bridge.Join(1);
Trace.Events.Clear();
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "network", "apply:3:4", "staff", "delivery:True", "racks",
    "panel", "buyer created", "buyer:0", "picker" }), "host order");
var snapshot = bridge.Current!.Value;
Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
    SessionAction.SetDailyBudget, 123)), "submit");
runtime.Update();
Check(Trace.Events.Contains("buyer:123") && Trace.Events.Count(e => e == "buyer created") == 1,
    "fresh settings, same action history");
Console.WriteLine("PASS menu, host, frame order and command propagation");

PhotonNetwork.IsMasterClient = false;
bridge.Next = () => { bridge.Exit(); bridge.Join(2); };
Trace.Events.Clear();
runtime.Update();
Check(Trace.Events.SequenceEqual(new[] { "network", "picker disposed", "buyer disposed", "restore",
    "reset", "staff", "delivery:False", "racks", "panel" }), "client cannot act");
PhotonNetwork.IsMasterClient = true;
bridge.Next = () => { bridge.Exit(); bridge.Join(1); };
runtime.Update();
Check(bridge.Current!.Value.SessionId != snapshot.SessionId && Trace.Events.Contains("buyer:0"),
    "new shop");
Console.WriteLine("PASS host loss, cleanup, client gating and new roster");

Trace.Events.Clear();
Trace.FailPurchase = true;
runtime.Update();
int afterFault = Trace.Events.Count;
runtime.Update();
runtime.Dispose();
Check(Trace.Events.Count == afterFault && Trace.Events.Count(e => e == "buyer:0") == 1 &&
    !Trace.Events.Contains("picker") && Trace.Events.Contains("unload") &&
    Trace.Events.IndexOf("panel disposed") < Trace.Events.IndexOf("network disposed") &&
    Trace.Events.Contains("staff disposed") && Trace.Events.Contains("delivery disposed"),
    "stop before retry even after cleanup exception");
Console.WriteLine("PASS uncertain native operation, no retry, idempotent unload");

Trace.Events.Clear();
Trace.FailConstruction = true;
try { _ = new GameRuntime(plugin, Trace.Record); throw new Exception("Expected constructor failure"); }
catch (InvalidOperationException) { }
Check(Trace.Events.SequenceEqual(new[] { "racks disposed", "delivery disposed", "network disposed",
    "staff disposed" }), "partial startup rollback");
Console.WriteLine("PASS partial startup rollback");
