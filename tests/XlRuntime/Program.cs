using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Racks;
using AllInOne.Mod.Runtime;
using BepInEx.Unity.IL2CPP;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    ++checks;
}

var warnings = new List<string>();
var plugin = new Plugin();
plugin.Unload = GameLoop.Attach(plugin, warnings.Add);
var driver = IL2CPPChainloader.Driver;
var game = plugin.Game;
driver.Update();
Check(XlRackCatalog.Installs == 1 && XlRackCatalog.Updates == 1 && !XlRackRuntime.SessionReady,
    "Register before first snapshot, no sale in menu");

long generation = 1;
PhotonAuthority.NativeGeneration = () => generation;
game.XlSession = Guid.NewGuid();
game.XlReady = true;
XlRackCatalog.Registered = true;
driver.Update();
Check(!XlRackRuntime.SessionReady && XlRackCatalog.Resets == 0, "Unproven persistence");
XlRackPersistence.Ready = true;
Check(XlRackRuntime.SessionReady && !XlRackRuntime.ReplicaReady, "Bound native solo");
Check(!Task.Run(() => XlRackRuntime.SessionReady).GetAwaiter().GetResult(), "Foreign thread");
game.XlReady = false;
Check(!XlRackRuntime.SessionReady, "Paused between ticks");
driver.Update();
game.XlReady = true;
Check(XlRackRuntime.SessionReady && XlRackCatalog.Resets == 0, "Resume without destroying model");
XlRackCatalog.Registered = false;
Check(!XlRackRuntime.SessionReady, "Live pool loss");
XlRackCatalog.Registered = true;
generation++;
Check(!XlRackRuntime.SessionReady, "Reload before Update");
driver.Update();
Check(XlRackCatalog.Resets == 1 && XlRackPersistence.Resets == 1, "New native generation");
game.XlSession = Guid.NewGuid();
Check(!XlRackRuntime.SessionReady, "Changed snapshot before Update");
driver.Update();
Check(XlRackCatalog.Resets == 2, "New shop on same transport");

var room = CurrentRoom = new Room(32);
room.Actors[1] = new Player(1, 10);
room.Actors[2] = new Player(2, 20);
room.Actors[3] = new Player(3, 30);
var host = new LoadBalancingClient(10);
var guest = new LoadBalancingClient(20);
void As(int actor, LoadBalancingClient client)
{
    LocalPlayer = room.Actors[actor];
    MasterClient = room.Actors[1];
    IsMasterClient = actor == 1;
    NetworkingClient = client;
}

generation = 0;
InRoom = OfflineMode = true;
As(1, host);
driver.Update();
Check(!XlRackRuntime.SessionReady && host.Handlers.Count == 0, "PUN offline is not native solo");
OfflineMode = false;
driver.Update();
Check(!XlRackRuntime.SessionReady && Sent.Single().Destination == ReceiverGroup.Others,
    "Host waits for all actors");
byte[] challenge = Sent.Single().Payload;
Guid initialShop = game.XlSession;
Sent.Clear();
As(2, guest);
long now = 100;
using var client = XlRackRuntimePeers.Attach(game, game.XlSession, PhotonAuthority.Current, () => now)!;
guest.Fire(3, challenge);
guest.Fire(1, challenge, 174);
guest.Fire(1, new byte[500]);
guest.Fire(1, new byte[1]);
guest.Handlers.Single().Invoke(new EventData(171, 1, null));
guest.Handlers.Single().Invoke(new EventData(171, 1, new Il2CppSystem.Object()));
Check(Sent.Count == 0 && !client.Confirmed, "Foreign actor, legacy event and malformed payloads");
for (int i = 0; i < challenge.Length; i++)
{
    // The random ticket is chosen by the host and must not be interpreted as a local value.
    if (i >= 5 && i < 21) continue;
    var changed = challenge.ToArray();
    changed[i] ^= 1;
    guest.Fire(1, changed);
    Check(Sent.Count == 0, "Changed manifest byte " + i);
}
XlRackCatalog.Slots++;
guest.Fire(1, challenge);
XlRackCatalog.Slots--;
XlRackCatalog.Model.Cost++;
guest.Fire(1, challenge);
XlRackCatalog.Model.Cost--;
XlRackCatalog.Registered = false;
guest.Fire(1, challenge);
XlRackCatalog.Registered = true;
Check(Sent.Count == 0, "Unregistered model or different price/slots");
XlRackPersistence.Ready = false;
XlRackCatalog.NetworkKey = null;
var otherShop = challenge.ToArray();
otherShop[21] ^= 1;
guest.Fire(1, otherShop);
guest.Fire(3, challenge);
Check(XlRackCatalog.Preparations == 0, "Unknown sender or old shop cannot suggest a pool key");
guest.Fire(1, challenge);
guest.Fire(1, challenge);
Check(!client.Confirmed && Sent.Single().Destination == ReceiverGroup.MasterClient &&
    XlRackCatalog.Preparations == 1, "Late guest registers the key and answers once without local saves");
var reply = Sent.Single().Payload;
As(1, host);
XlRackPersistence.Ready = true;
host.Fire(999, reply);
host.Fire(2, challenge);
host.Fire(2, reply);
host.Fire(2, reply);
Check(!XlRackRuntime.SessionReady, "One actor cannot answer for two");
var stale = reply.ToArray();
stale[5] ^= 1;
host.Fire(3, stale);
Check(!XlRackRuntime.SessionReady, "Different challenge");
host.Fire(3, reply);
Check(XlRackRuntime.SessionReady && !XlRackRuntime.ReplicaReady, "Every active actor confirmed");
var confirmation = Sent.Last().Payload;
Check(Sent.Count == 2 && Sent.Last().Destination == ReceiverGroup.Others, "Announcement of unanimous decision");
As(2, guest);
guest.Fire(3, confirmation);
var oldConfirmation = confirmation.ToArray();
oldConfirmation[5] ^= 1;
guest.Fire(1, oldConfirmation);
Check(!client.Confirmed, "Guest waits for actual owner and matching ticket");
guest.Fire(1, confirmation);
Check(client.Confirmed, "Original owner confirmed every participant");
now += 13_000;
guest.Fire(1, confirmation);
Check(!client.Confirmed, "Replaying a confirmation cannot extend an expired proof");
As(1, host);
XlRackPersistence.Ready = false;
Check(!XlRackRuntime.SessionReady, "Storage loss after handshake");
XlRackPersistence.Ready = true;
room.Actors.Add(4, new Player(4, 40));
Check(!XlRackRuntime.SessionReady, "Late join invalidates before next Update");
Sent.Clear();
driver.Update();
host.Fire(2, reply);
host.Fire(3, reply);
host.Fire(4, reply);
Check(!XlRackRuntime.SessionReady, "Old proofs do not authorize new roster");
var replacement = Sent.Single().Payload.ToArray();
replacement[4] = 1;
foreach (int actor in new[] { 2, 3, 4 }) host.Fire(actor, replacement);
Check(XlRackRuntime.SessionReady, "New unanimous decision");
room.Actors[4] = room.Actors[4] with { HasRejoined = true };
Check(!XlRackRuntime.SessionReady, "Rejoin with reused actor number and unchanged pointer");
Sent.Clear();
driver.Update();
var oldHandler = host.Handlers.Single();
game.XlSession = Guid.NewGuid();
driver.Update();
Check(host.Handlers.Count == 1 && oldHandler != host.Handlers.Single(), "Room reused across shops");
oldHandler.Invoke(new EventData(171, 2, null));
foreach (int actor in new[] { 2, 3, 4 }) host.Fire(actor, replacement);
Check(!XlRackRuntime.SessionReady, "Old shop proof");
int resets = XlRackCatalog.Resets;
var unchanged = game.XlSession;
game.XlSession = Guid.Empty;
game.XlReady = false;
driver.Update();
Check(host.Handlers.Count == 0 && resets == XlRackCatalog.Resets, "Refresh retains the registered model");
game.XlSession = unchanged;
game.XlReady = true;

using (var timed = XlRackRuntimePeers.Attach(game, game.XlSession, PhotonAuthority.Current, () => now)!)
{
    Sent.Clear();
    Reject = true;
    timed.Update();
    Check(!timed.Confirmed && Sent.Count == 0, "Rejected local send");
    Reject = false;
    now += 1100;
    timed.Update();
    var current = Sent.Single().Payload.ToArray();
    current[4] = 1;
    foreach (int actor in new[] { 2, 3, 4 }) host.Fire(actor, current);
    Check(timed.Confirmed, "Retry after local send failed");
    now += 13_000;
    Check(!timed.Confirmed, "Host proof expires without another round");
    room.Actors[4] = room.Actors[4] with { IsInactive = true };
    timed.Update();
    Check(!timed.Confirmed && Sent.Count == 2, "Inactive member blocks renewal");
    room.Actors.Remove(4);
    room.Actors.Remove(3);
    room.Actors.Remove(2);
    now += 1100;
    timed.Update();
    Check(timed.Confirmed, "Host alone, no pending participants");
    host.Fire(4, Array.Empty<byte>(), EventCode.Join);
    host.Fire(4, Array.Empty<byte>(), EventCode.Leave);
    Check(!timed.Confirmed, "Transient departure or arrival between frames revokes the proof");
    timed.Update();
    Check(timed.Confirmed, "Fresh roster after leave");
    MasterClient = room.Actors[1] with { HasRejoined = true };
    Check(!timed.Confirmed, "Cannot inherit owner after migration");
    As(1, host);
}

driver.Update();
Check(XlRackRuntime.SessionReady && host.Handlers.Count == 1, "Recovered after pause");
NetworkingClient = new LoadBalancingClient(333);
Check(!XlRackRuntime.SessionReady, "Transport replacement revokes synchronously");
driver.Update();
Check(host.Handlers.Count == 0 && NetworkingClient.Handlers.Count == 1, "Single subscription on replacement");
driver.OnDestroy();
Check(game.Disposed && NetworkingClient.Handlers.Count == 0 && !XlRackRuntime.SessionReady &&
    Harmony.Removed == 1 && XlRackCatalog.Unloads == 1 && XlRackPersistence.Unloads == 1 &&
    warnings.Count == 0, "Shutdown");

XlRackPersistence.Failure = true;
plugin.Unload = GameLoop.Attach(plugin, warnings.Add);
IL2CPPChainloader.Driver.Update();
Check(plugin.Game.Updates == 1 && warnings.Count == 1 && Harmony.Removed == 2 && !XlRackRuntime.SessionReady,
    "Partial hook install rolls back without disabling the rest of the mod");
plugin.Unload();
XlRackPersistence.Failure = false;
XlRackCatalog.Failure = true;
plugin.Unload = GameLoop.Attach(plugin, warnings.Add);
IL2CPPChainloader.Driver.Update();
IL2CPPChainloader.Driver.Update();
Check(plugin.Game.Updates == 2 && warnings.Count == 2 && Harmony.Removed == 2 && !XlRackRuntime.SessionReady,
    "Runtime fault pauses sales and retains installed guards");
plugin.Unload();
Check(Harmony.Removed == 3, "Failed session unpatches on unload");

client.Dispose();
XlRackCatalog.Failure = false;
XlRackPersistence.Ready = false;
room.Actors[2] = new Player(2, 20);
room.Actors[3] = new Player(3, 30);
As(2, guest);
plugin.Unload = GameLoop.Attach(plugin, warnings.Add);
plugin.Game.XlSession = initialShop;
plugin.Game.XlReady = true;
IL2CPPChainloader.Driver.Update();
guest.Fire(1, challenge);
Check(!XlRackRuntime.ReplicaReady && !XlRackRuntime.SessionReady, "Local acknowledgement grants nothing");
guest.Fire(1, confirmation);
Check(XlRackRuntime.ReplicaReady && !XlRackRuntime.SessionReady, "Replica may reflect but not initiate");
XlRackCatalog.NetworkKey = "changed";
Check(!XlRackRuntime.ReplicaReady, "Pool key changed before a replica callback");
plugin.Unload();
Check(guest.Handlers.Count == 0 && Harmony.Removed == 4, "Client cleanup");
Console.WriteLine($"PASS XL lifecycle, roster, capability packet and revocation ({checks} checks)");
