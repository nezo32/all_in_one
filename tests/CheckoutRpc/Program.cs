using System;
using System.Reflection;
using AllInOne.Mod.Logistics;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;
using Obj = Il2CppSystem.Object;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
}

const string response = nameof(NetworkMarketShoppingCart.Purchase_Response);
Obj key = (Il2CppSystem.String)"sms.allinone.checkout.v1";
var player = new Player(2);
var other = new Player(3);
foreach (var user in new[] { MasterClient, player, other }) CurrentRoom.Players.Add(user.ActorNumber, user);
var client = new LoadBalancingClient();
var host = new LoadBalancingClient();
long now = 1000;
Guid shop = Guid.NewGuid(), guestShop = shop;
var guest = new NetworkMarketShoppingCart();
var master = new NetworkMarketShoppingCart();
var cart = master.MarketShoppingCart;
var replica = guest.MarketShoppingCart;
using var limits = LimitAdapter.Install(typeof(Program).Assembly, default, Console.WriteLine);
limits.SetPurchaseGuard(() => true);
using var receiver = CheckoutRpc.Install(() => shop, () => now, Console.WriteLine)
    ?? throw new Exception("Harmony hooks unavailable");
using var sender = new CheckoutRpc(() => guestShop, () => now, Console.WriteLine);

// Two independent game-thread contexts share one set of real Harmony patches.
// Switch only the active node, never modify the channel, counters or callbacks.
var node = typeof(CheckoutRpc).GetField("active", BindingFlags.Static | BindingFlags.NonPublic)!;
void Switch(bool toHost)
{
    LocalPlayer = toHost ? MasterClient : player;
    NetworkingClient = toHost ? host : client;
    node.SetValue(null, toHost ? receiver : sender);
}

void Probe(bool dropProbe = false, bool dropReply = false, bool oldProbe = false, bool oldReply = false)
{
    Switch(true);
    receiver.Update();
    Switch(false);
    sender.Update();
    var probe = Events.Dequeue();
    Check(probe.Target == 1 && probe.Message.Code == 170 && probe.Message.Sender == 2, "private client probe");
    if (dropProbe) return;
    if (oldProbe) probe.Message.CustomData!.Cast<Il2CppStructArray<byte>>().AsSpan()[3] = 1;
    Switch(true);
    host.Receive(probe.Message);
    if (oldProbe) { Check(Events.Count == 0, "ignore old probe"); return; }
    var reply = Events.Dequeue();
    Check(reply.Target == 2 && reply.Message.Sender == 1, "private master reply");
    Switch(false);
    if (oldReply) reply.Message.CustomData!.Cast<Il2CppStructArray<byte>>().AsSpan()[3] = 1;
    if (!dropReply) client.Receive(reply.Message);
}

bool shortcut = false;
var route = new RaiseEventOptions { Receivers = ReceiverGroup.MasterClient };
var send = SendOptions.SendReliable;
void Pack(PhotonView view, string method, Il2CppReferenceArray<Obj> args)
{
    rpcEvent.Clear();
    rpcEvent[0] = new Obj(view.ViewID);
    rpcEvent[2] = new Obj(12345);
    if (shortcut) rpcEvent[5] = new Obj((byte)1);
    else rpcEvent[3] = (Il2CppSystem.String)method;
    rpcEvent[4] = args;
    RaiseEventInternal(PunEvent.RPC, rpcEvent, route, send);
}
SendRpc = Pack;
void Native(bool tablet) => RPC(guest.PhotonView, response, RpcTarget.MasterClient, null, false, new(new Obj(tablet)));
guest.Send = Native;

Hashtable Buy(bool tagged = true, bool tablet = false)
{
    Switch(false);
    Sent = null;
    guest.Purchase_Request(tablet);
    Check(Sent != null && Sent.ContainsKey(key) == tagged && !rpcEvent.ContainsKey(key) &&
        ReferenceEquals(rpcEvent, Sent) != tagged && Sent[2].Unbox<int>() == 12345, $"RPC copy tagged={tagged}");
    return Sent!;
}

void Pay(Hashtable table)
{
    Check(!table.ContainsKey(key), "original ExecuteRpc must receive a clean copy");
    master.Purchase_Response(table[4].Cast<Il2CppReferenceArray<Obj>>()[0].Unbox<bool>());
}

void Receive(Hashtable message, bool execute = true, Player? from = null)
{
    Switch(true);
    int before = Executions;
    ExecuteRpc(message, from ?? player);
    Check(Executions == before + (execute ? 1 : 0), $"ExecuteRpc expected={execute}");
}
Deliver = Pay;

OfflineMode = true;
Switch(false);
sender.Update();
Buy(false);
OfflineMode = false;
KickManager.KickEventCode = 170;
sender.Update();
Check(Events.Count == 0 && client.Listeners.Count == 0, "offline and event conflict are silent");
KickManager.KickEventCode = 9;
Probe(dropProbe: true);
Buy(false);
now += 3001;
Probe(dropReply: true);
Buy(false);
now += 3001;
Probe(oldProbe: true);
Buy(false);
now += 3001;
Probe(oldReply: true);
replica.FailRead = true;
Buy(false);
replica.FailRead = false;
now += 3001;
Probe();
Console.WriteLine("PASS solo, event conflict, unconfirmed client, lost or older probe and reply");

var a = Buy();
Receive(a);
Check(a.ContainsKey(key) && cart.Money.Balance == 99 && cart.Deliveries.Boxes == 1 && cart.ItemCountInCart == 0,
    "A debited, delivered and cleared once, original packet retained");
cart.ItemCountInCart = 1;
shortcut = true;
route.TargetActors = new[] { 1 };
var b = Buy();
Receive(a, false);
// The mod's extra key can be unreadable while PUN's native fields remain usable.
a.FailLookup = true;
Deliver = table => master.Purchase_Response(false);
Receive(a);
a.FailLookup = false;
Deliver = Pay;
Check(cart.Money.Calls == 1 && cart.ItemCountInCart == 1, "duplicate A cannot pay refilled B");
Receive(b);
cart.ItemCountInCart = 3;
rpcShortcuts.Clear();
Receive(b, false);
rpcShortcuts.Add(response, 1);
Check(cart.Money.Calls == 2 && cart.Money.Balance == 98 && cart.Deliveries.Boxes == 2 &&
    cart.ItemCountInCart == 3, "B paid once, replay blocked after reverse lookup changes");
Console.WriteLine("PASS A, same B, repeated A, legal B, repeated B with different cart, names and shortcuts");

replica.ItemCountInCart = 3;
var refused = Buy(tablet: true);
cart.HasMoney = false;
Receive(refused);
cart.HasMoney = true;
Receive(refused, false);
var lost = Buy();
var retry = Buy(tablet: true);
Receive(retry, false, other);
Receive(retry);
cart.ItemCountInCart = 1;
replica.ItemCountInCart = 1;
Receive(lost, false);
Check(cart.Money.Calls == 3 && cart.Money.Balance == 95 && cart.Deliveries.Boxes == 5, "refusal and new retry");
Console.WriteLine("PASS refusal, new intent, dropped order, older number and wrong actor");

var pending = Buy();
guestShop = Guid.Empty;
sender.Update();
guestShop = shop;
Probe();
var resumed = Buy();
Receive(pending);
cart.ItemCountInCart = 1;
Receive(resumed);
cart.ItemCountInCart = 1;
Receive(pending, false);
var old = Buy();
shop = guestShop = Guid.NewGuid();
Probe();
Receive(old, false);
Receive(a, false);
Receive(Buy());
Check(cart.Money.Calls == 6 && cart.Deliveries.Boxes == 8, "same session reconnect and new store");
Console.WriteLine("PASS replica refresh without counter reuse, old store, new store");

cart.ItemCountInCart = 1;
int paid = cart.Money.Calls;
var wrong = Buy(tablet: true);
Deliver = table => { master.Purchase_Response(false); master.Purchase_Response(true); };
Receive(wrong);
Check(cart.Money.Calls == paid, "wrong bool, no second entry");
Deliver = table => { master.PhotonView.ViewID++; Pay(table); master.PhotonView.ViewID--; };
Receive(Buy());
Check(cart.Money.Calls == paid, "wrong view");
Deliver = table =>
{
    Pay(table);
    cart.ItemCountInCart = 1;
    Pay(table);
};
Receive(Buy());
Check(cart.Money.Calls == ++paid && cart.ItemCountInCart == 1, "single admission even after refill inside callback");
var failure = Buy();
Deliver = table => throw new ArithmeticException();
try { Receive(failure); throw new Exception("native exception hidden"); }
catch (ArithmeticException) { }
Receive(failure, false);
master.Purchase_Response(false);
Check(cart.Money.Calls == ++paid, "direct input unaffected after exceptional dispatch");
cart.ItemCountInCart = 1;
var outer = Buy();
var nested = new NetworkMarketShoppingCart();
var normal = new Hashtable();
Deliver = table =>
{
    if (table == normal) nested.Purchase_Response(true);
    else { ExecuteRpc(normal, player); Pay(table); }
};
Switch(true);
ExecuteRpc(outer, player);
Check(cart.Money.Calls == ++paid && nested.MarketShoppingCart.Money.Calls == 1, "nested ordinary RPC has its own scope");
Console.WriteLine("PASS mismatched input, single response, native exception, direct input, nested dispatch");

// A nested request can be the first to send. A refusal of that one must
// leave the outer request usable, while two sends of it share one number.
Hashtable? inner = null, firstCopy = null;
SendRpc = (view, method, args) =>
{
    if (!args[0].Unbox<bool>())
    {
        guest.Purchase_Request(true);
        inner = Sent;
        Pack(view, method, args);
        firstCopy = Sent;
    }
    Pack(view, method, args);
};
var lastCopy = Buy();
SendRpc = Pack;
Deliver = Pay;
cart.HasMoney = false;
cart.ItemCountInCart = 1;
Receive(inner!);
cart.HasMoney = true;
Receive(firstCopy!);
cart.ItemCountInCart = 2;
Receive(lastCopy, false);
Check(cart.Money.Calls == ++paid && cart.ItemCountInCart == 2, "wire order and one number per intention");
var malformed = Buy();
malformed[key].Cast<Il2CppStructArray<byte>>().AsSpan()[48] = 2;
Receive(malformed, false);
Check(cart.Money.Calls == paid, "invalid tablet flag rejected");
Console.WriteLine("PASS nested requests, duplicate send of same request, malformed marker");

foreach (bool failFirst in new[] { true, false })
{
    SendRpc = (view, method, args) =>
    {
        Hashtable? success = null;
        foreach (bool fail in new[] { failFirst, !failFirst })
        {
            Sent = null;
            rpcEvent.FailCopy = fail;
            Pack(view, method, args);
            if (fail) Check(Sent == null, "failed copy must not send an unnumbered duplicate");
            else success = Sent;
        }
        rpcEvent.FailCopy = false;
        Sent = success;
    };
    replica.ItemCountInCart = cart.ItemCountInCart;
    var surviving = Buy();
    Receive(surviving);
    cart.ItemCountInCart = 1;
    Receive(surviving, false);
    Check(cart.Money.Calls == ++paid, "one payment despite failed copy");
}
SendRpc = Pack;
Console.WriteLine("PASS failed first or second outbound copy never falls back to unnumbered payment");

// The first delivery of an old request is not yet a replay. Reserve it
// even if the current cart must be rejected, then accept a fresh intent.
void Changed(CartData before, CartData after, string name)
{
    replica.CartData = before;
    var stale = Buy();
    int boxes = cart.Deliveries.Boxes, responses = master.Responses;
    float balance = cart.Money.Balance;
    cart.CartData = after;
    Receive(stale);
    Check(cart.Money.Calls == paid && cart.Deliveries.Boxes == boxes && cart.Money.Balance == balance &&
        master.Responses == responses && cart.CartData == after, $"first late delivery: {name}");
    cart.CartData = before;
    Receive(stale, false);
    Check(cart.Money.Calls == paid, $"refused number already used: {name}");
}
Changed(new(2), new(3), "two to three boxes");
Changed(new(2, 10), new(2, 11), "same count, another product");
Changed(new(2), new(), "empty host cart");
replica.ItemCountInCart = 2;
guest.Send = tablet => { replica.ItemCountInCart = 3; Native(tablet); };
var mutated = Buy();
guest.Send = Native;
cart.ItemCountInCart = 3;
Receive(mutated);
Check(cart.Money.Calls == paid, "guest mutation during Request must not replace the confirmed contents");
cart.ItemCountInCart = replica.ItemCountInCart = 3;
var fresh = Buy();
Receive(fresh);
cart.ItemCountInCart = 3;
Receive(fresh, false);
Check(cart.Money.Calls == ++paid && cart.ItemCountInCart == 3, "new intent charged once after stale refusal");
Console.WriteLine("PASS delayed first arrival, changed amount or SKU, empty cart, valid new intent");

var during = Buy();
master.CheckFunds = () => cart.CartData = new(3, 11);
Receive(during);
master.CheckFunds = null;
Check(cart.Money.Calls == paid && cart.ItemCountInCart == 3, "cart changed between Response and Purchase");
Receive(during, false);
cart.ItemCountInCart = 3;
var independent = new MarketShoppingCart();
master.CheckFunds = () => independent.Purchase(false);
Receive(Buy());
master.CheckFunds = null;
Check(cart.Money.Calls == ++paid && independent.Money.Calls == 1, "unrelated local cart during funds check");
cart.ItemCountInCart = 3;
var replacement = new MarketShoppingCart { ItemCountInCart = 3 };
master.CheckFunds = () => master.MarketShoppingCart = replacement;
var swapped = Buy();
Receive(swapped);
master.CheckFunds = null;
master.MarketShoppingCart = cart;
Receive(swapped, false);
Check(cart.Money.Calls == paid && replacement.Money.Calls == 0 && replacement.Deliveries.Boxes == 0,
    "cart replaced during funds check");
Console.WriteLine("PASS funds check: changed contents, independent purchase and replaced cart instance");

CartData Mixed(bool reverse)
{
    var data = new CartData(2);
    data.ProductInCarts.Add(new ItemQuantity(1, 12));
    var row = data.ProductInCarts[0];
    row.ProductPrice[10] = reverse ? 12.49f : 12.50f;
    foreach (int id in reverse ? new[] { 32, 31 } : new[] { 31, 32 }) row.Products[id] = 1;
    if (reverse) data.ProductInCarts.Reverse();
    data.FurnituresInCarts.Add(new ItemQuantity(1, 10));
    data.BucketsInCarts.Add(new ItemQuantity(1, 20));
    data.FloorBoxesInCarts!.Add(new ItemQuantity(1, 21));
    return data;
}
var edited = Mixed(false);
edited.FloorBoxesInCarts![0] = new ItemQuantity(1, 22);
Changed(Mixed(false), edited, "same total, another floor box");
edited = Mixed(false);
edited.ProductInCarts[0].Products[32] = 2;
Changed(Mixed(false), edited, "changed secondary dictionary entry");
var left = new CartData(1, 10);
var right = new CartData(1, 11);
left.ProductInCarts[0].Products[11] = right.ProductInCarts[0].Products[10] = 1;
Changed(left, right, "same dictionary, different native FirstItemID");
var shelf = new CartData { FurnituresInCarts = { new ItemQuantity(1, 10) } };
var paint = new CartData { BucketsInCarts = { new ItemQuantity(1, 10) } };
Changed(shelf, paint, "same ID and count, different category");
replica.CartData = Mixed(false);
cart.CartData = Mixed(true);
Receive(Buy(tablet: true));
Check(cart.Money.Calls == ++paid && cart.ItemCountInCart == 0, "row and key order, independent price calculation");
replica.CartData = shelf;
cart.CartData = new CartData { FurnituresInCarts = { new ItemQuantity(1, 10) }, FloorBoxesInCarts = null };
Receive(Buy());
Check(cart.Money.Calls == ++paid, "no product boxes, absent unused category");
Console.WriteLine("PASS four cart categories, mixed order, secondary SKU, reordering, furniture only");

void NoSend()
{
    Switch(false);
    Sent = null;
    guest.Purchase_Request(false);
    Check(Sent == null, "unreadable or empty guest cart must not send an unmarked RPC");
}
replica.ItemCountInCart = 0;
NoSend();
replica.ItemCountInCart = 1;
replica.CartData.ProductInCarts[0].Products.Clear();
NoSend();
replica.ItemCountInCart = 1;
replica.FailRead = true;
NoSend();
replica.FailRead = false;
var unreadable = Buy();
cart.ItemCountInCart = 1;
cart.FailRead = true;
Receive(unreadable);
cart.FailRead = false;
Receive(unreadable, false);
var shortTag = Buy();
shortTag[key] = new Il2CppStructArray<byte>(shortTag[key].Cast<Il2CppStructArray<byte>>().AsSpan()[..49].ToArray());
Receive(shortTag, false);
Check(cart.Money.Calls == paid && cart.ItemCountInCart == 1, "unreadable host or old ticket rejected");
Receive(Buy());
Check(cart.Money.Calls == ++paid, "fresh checkout after invalid snapshot");
Console.WriteLine("PASS empty, incomplete or unreadable snapshot, short ticket and recovery");

shortcut = false;
route.TargetActors = new[] { 1, 3 };
Buy(false);
route.TargetActors = null;
route.CachingOption = EventCaching.AddToRoomCache;
Buy(false);
route.CachingOption = EventCaching.DoNotCache;
send = new SendOptions(DeliveryMode.Unreliable);
Buy(false);
send = SendOptions.SendReliable;
guest.Send = t => RPC(new PhotonView(), response, RpcTarget.MasterClient, null, false, new(new Obj(t)));
Buy(false);
guest.Send = t => RPC(guest.PhotonView, "Other", RpcTarget.MasterClient, null, false, new(new Obj(t)));
var unrelated = Buy(false);
unrelated[key] = new Obj(4);
Deliver = table => Check(table == unrelated && table.ContainsKey(key), "other method unmodified");
Receive(unrelated);
guest.Send = Native;
SendRpc = (view, method, args) => throw new ArithmeticException();
try { Buy(); throw new Exception("RPC did not throw"); }
catch (ArithmeticException) { }
SendRpc = Pack;
Native(false);
Check(Sent == rpcEvent && !Sent.ContainsKey(key), "no leaked request after RPC exception");
now += 11000;
var vanilla = Buy(false);
cart.ItemCountInCart = 1;
Deliver = Pay;
Receive(vanilla);
Check(cart.Money.Calls == ++paid, "unconfirmed native response follows existing limits");
Receive(outer, false);
Switch(true);
receiver.Dispose();
sender.Dispose();
Check(client.Listeners.Count == 0 && host.Listeners.Count == 0 && LimitAdapter.AdmitResponse == null,
    "release event handlers and admission");
Console.WriteLine("PASS unknown routes, ordinary methods, exception cleanup, expired capability, unload");
