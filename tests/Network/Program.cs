using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

long now = 0;
int changes = 0;
SessionHost CreateHost() => new(new EmployeeRoster(), (_, _) => { changes++; return true; });
var master = new Endpoint(CreateHost, () => now);
var peer = new Endpoint(() => throw new Exception("Client created a host"), () => now);
var results = new List<(Guid Id, CommandResult Code, long Version)>();
var uncertain = new List<Guid>();
peer.Completed += (id, result, version) =>
{
    Check(peer.Current?.Version >= version, "Receipt before snapshot");
    results.Add((id, result, version));
};
peer.Uncertain += uncertain.Add;
master.Join(1, 1);
peer.Join(2, 1);
Check(peer.Current == null && peer.Refreshing, "Client ready without challenge response");
Check(master.State is { OrderLimit: 60, UnloadingLimit: 80, DailyBudget: 2000, MinimumBalance: 700 }, "Defaults");
var request = peer.Take(1);
master.AcceptFrom(2, request);
master.Frame();
var first = master.Take(2);
peer.AcceptFrom(3, first);
peer.AcceptFrom(1, SessionCodec.Encode(master.State));
peer.Frame();
Check(peer.Current == null, "Joined through spoofed reply or stale broadcast");
peer.AcceptFrom(1, first);
peer.Frame();
Check(peer.State.Equals(master.State) && !peer.Refreshing, "Initial convergence");
Console.WriteLine("PASS authoritative join, defaults, targeted synchronization");

var order = peer.Command(SessionAction.SetOrderLimit, 65);
Check(peer.Submit(order) && !peer.Submit(order) && peer.Pending == order.CommandId, "Double submit");
var packet = peer.Take(1);
master.AcceptFrom(0, packet);
master.AcceptFrom(8, packet);
master.AcceptFrom(3, packet);
master.Members.Remove(3);
master.Frame();
Check(master.State.OrderLimit == 60, "Invalid or departed sender");
master.Members.Add(3);
master.AcceptFrom(2, packet);
var competing = master.Command(SessionAction.SetUnloadingLimit, 81);
var hostResults = new List<CommandResult>();
master.Completed += (_, code, _) => hostResults.Add(code);
Check(master.Submit(competing) && master.State.OrderLimit == 60, "Master bypassed the queue");
master.Frame();
Check(hostResults.Single() == CommandResult.Conflict && master.State.UnloadingLimit == 80, "Stale write");
var receipt = master.Take(2);
var broadcast = master.Take(0);
peer.AcceptFrom(1, broadcast);
peer.AcceptFrom(3, receipt);
peer.AcceptFrom(1, SessionReply.Encode(Guid.NewGuid(), CommandResult.Applied, master.State));
var inconsistent = (byte[])receipt.Clone();
inconsistent[22 + 29] = 61; // v1 reply prefix and snapshot header precede OrderLimit
peer.AcceptFrom(1, inconsistent);
peer.Frame();
Check(peer.State.OrderLimit == 65 && results.Count == 0, "False success without valid receipt");
peer.AcceptFrom(1, receipt);
peer.AcceptFrom(1, receipt);
peer.Frame();
Check(results.Single() == (order.CommandId, CommandResult.Applied, master.State.Version), "Matching receipt");
Check(master.Submit(master.Command(SessionAction.SetUnloadingLimit, 82)), "Master submit");
master.Frame();
peer.AcceptFrom(1, master.Take(0));
peer.Frame();
Check(peer.State.UnloadingLimit == 82 && peer.State.OrderLimit == 65, "Independent settings");
Console.WriteLine("PASS equal rights, queue, membership, conflict, receipt validation");

var hire = peer.Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
Check(peer.Submit(hire), "Hire");
var hirePacket = peer.Take(1);
master.AcceptFrom(2, hirePacket);
master.AcceptFrom(2, hirePacket);
master.Frame();
var lost = master.Take(2);
var duplicate = master.Take(2);
Check(SessionReply.TryDecode(duplicate, out var id, out var code, out _) &&
    id == hire.CommandId && code == CommandResult.Duplicate && changes == 1, "Duplicate execution");
now += 8001;
peer.Frame();
Check(uncertain.Single() == hire.CommandId && peer.Refreshing && !peer.Submit(hire), "Timeout unlocked writes");
var read = peer.Take(1);
Check(SessionReply.TryRequest(read, out _), "Timeout replayed mutation");
peer.AcceptFrom(1, first);
peer.AcceptFrom(1, lost);
peer.AcceptFrom(1, master.Take(0));
peer.Frame();
Check(peer.Refreshing && results.Count == 1, "Delayed response falsely confirmed action");
now += 3001;
peer.Frame();
Check(peer.Take(1).SequenceEqual(read), "Read retry changed identity");
master.AcceptFrom(2, read);
master.Frame();
peer.AcceptFrom(1, master.Take(2));
peer.Frame();
Check(!peer.Refreshing && peer.State.Roster.BuyerHired && changes == 1, "Reconciliation");
Console.WriteLine("PASS lost acknowledgment, read-only recovery, delayed replies, single hire");

Check(master.Host!.TryPay(EmployeeRole.Buyer, 1, 10, _ => true), "Payroll");
master.Publish();
peer.AcceptFrom(1, master.Take(0));
peer.Frame();
Check(peer.State.Roster.BuyerPaidPeriod == 1, "Published payroll");
peer.Online = false;
Check(!peer.Submit(peer.Command(SessionAction.Fire, (long)EmployeeRole.Buyer)) && peer.Pending == null, "Send failure");
peer.Online = true;
int resets = 0;
peer.Reset += () => resets++;
peer.Exit();
peer.Join(2, 1);
peer.AcceptFrom(1, first);
peer.Frame();
Check(peer.Current == null && resets == 1, "Old room leaked");
master.AcceptFrom(2, peer.Take(1));
master.Frame();
peer.AcceptFrom(1, master.Take(2));
peer.Frame();
Check(peer.State.Equals(master.State), "Reconnect failed");
var old = SessionCodec.Encode(master.State);
peer.Exit();
master.Exit();
peer.Join(2, 1);
master.Join(1, 1);
master.AcceptFrom(2, peer.Take(1));
master.Frame();
peer.AcceptFrom(1, master.Take(2));
peer.AcceptFrom(1, old);
peer.Frame();
Check(peer.State.Equals(master.State) && !peer.State.Roster.BuyerHired, "Old snapshot after room change");
Console.WriteLine("PASS payroll, failed send, reconnect, room replacement");

master.Online = false;
Check(master.Submit(master.Command(SessionAction.SetDailyBudget, 3700)), "Budget submit");
master.Frame();
Check(peer.State.DailyBudget == 2000 && master.State.DailyBudget == 3700, "Missed broadcast fixture");
master.Online = true;
now += 3001;
master.Frame();
peer.AcceptFrom(1, master.Take(0));
peer.Frame();
Check(peer.State.DailyBudget == 3700 && changes == 1, "Broadcast recovery");
Console.WriteLine("PASS missed broadcast recovery");

for (int i = 0; i < receipt.Length; ++i)
    Check(!SessionReply.TryDecode(receipt[..i], out _, out _, out _), "Truncated receipt");
var malformed = (byte[])receipt.Clone();
malformed[21] = 255;
Check(!SessionReply.TryDecode(malformed, out _, out _, out _), "Unknown result");
Check(!SessionReply.TryRequest(SessionReply.Request(Guid.Empty), out _), "Empty nonce");
now += 1001;
for (int i = 0; i < 100; ++i) master.AcceptFrom(2, request);
master.Frame();
Check(master.Outbox.Count == 16, "Request rate limit");
Console.WriteLine("PASS malformed packets and traffic bounds");

sealed class Endpoint : SessionChannel
{
    public readonly HashSet<int> Members = new() { 1, 2, 3 };
    public readonly List<(int Actor, byte[] Data)> Outbox = new();
    public bool Online = true;
    public Endpoint(Func<SessionHost> host, Func<long> clock) : base(host, () => (60, 80, 2000, 700), clock) { }
    public SessionSnapshot State => Current ?? throw new InvalidOperationException("Missing state");
    public SessionCommand Command(SessionAction action, long value) =>
        new(State.SessionId, State.Version, Guid.NewGuid(), action, value);
    public void Join(int self, int master) => Enter(self, master);
    public void Exit() => Leave();
    public void Frame() => Tick();
    public void AcceptFrom(int sender, byte[] bytes) => Receive(sender, bytes);
    protected override bool IsMember(int actor) => Members.Contains(actor);
    protected override bool Send(int target, byte[] data)
    {
        if (Online) Outbox.Add((target, data));
        return Online;
    }
    public byte[] Take(int target)
    {
        var item = Outbox.First(x => x.Actor == target);
        Outbox.Remove(item);
        return item.Data;
    }
}
