using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.UI;

static void Check(bool condition, string scope)
{
    if (!condition) throw new InvalidOperationException(scope);
}

int paidActions = 0;
long now = 0;
bool accept = true;
Quote? offer = new Quote(11000, 7000);
var host = new Node(() => new SessionHost(new EmployeeRoster(), (_, _) =>
{
    if (accept) paidActions++;
    return accept;
}), () => now);
var peer = new Node(() => throw new Exception(), () => now);
using var owner = new ShopEditor(host, _ => offer);
using var client = new ShopEditor(peer, _ => offer);
host.Join(1);
peer.Join(2);
Check(client.Busy && !client.Submit(0), "No edits during join");
peer.Transfer(host);
host.Transfer(peer);
Check(!owner.Busy && !client.Busy, "Both can edit");
owner.Edit(SessionAction.SetOrderLimit);
Check(owner.Unlimited && owner.TryValue(out long off) && off == 0, "Initial limit off");
owner.Unlimited = false;
foreach (var bad in new[] { "", " ", "2.1", "10.0", "-1", "0", "+1", "2147483648", "12\0", "1e2" })
{
    owner.Text = bad;
    Check(!owner.TryValue(out _) && !owner.Submit(0) && owner.Text == bad, "Invalid limit: " + bad);
}
owner.Text = "2147483647";
Check(owner.TryValue(out var cap) && cap == int.MaxValue, "Maximum limit");
owner.Edit(SessionAction.SetDailyBudget);
Check(owner.Editing == SessionAction.SetOrderLimit, "Only one draft");
owner.Cancel();
owner.Edit(SessionAction.SetMinimumBalance);
foreach (var bad in new[] { "", "1.2.3", "1,2.3", "3.", ",1", "1.000", "-1", "0.001", "92233720368547758.08" })
{
    owner.Text = bad;
    Check(!owner.TryValue(out _) && !owner.Submit(0) && owner.Text == bad, "Invalid money: " + bad);
}
foreach (var (input, expected) in new[] { ("0", 0L), ("1,45", 145L), ("12.5", 1250L),
         ("92233720368547758.07", long.MaxValue) })
{
    owner.Text = input;
    Check(owner.TryValue(out long actual) && actual == expected, "Exact money: " + input);
}
owner.Cancel();
Console.WriteLine("PASS validation, exact cents, disabled limit, single draft");

owner.Edit(SessionAction.SetOrderLimit);
owner.Unlimited = false;
owner.Text = "65";
client.Edit(SessionAction.SetOrderLimit);
client.Unlimited = false;
client.Text = "60";
Check(owner.Submit(0) && !owner.Submit(0) && owner.Busy && host.State.Version == 0, "Queue host");
host.Frame();
Check(owner.Status == "Сохранено" && host.State.OrderLimit == 65, "Applied");
host.Transfer(peer);
Check(client.Conflict && !client.Submit(0) && client.Text == "60", "Changed before applying");
Check(client.Submit(1) && !client.Submit(1) && client.Busy, "Explicit resolution");
peer.Transfer(host);
host.Transfer(peer);
Check(peer.State.OrderLimit == 60 && !client.Editing.HasValue && !client.Busy, "Resolution applied");

owner.Edit(SessionAction.SetUnloadingLimit);
owner.Unlimited = false;
owner.Text = "80";
client.Edit(SessionAction.SetDailyBudget);
client.Text = "123.45";
Check(client.Submit(2) && owner.Submit(2), "Competing edits queued");
peer.Transfer(host);
host.Transfer(peer);
Check(client.Conflict && client.Text == "123.45" && peer.State.DailyBudget == 0, "Conflict preserved");
client.Cancel();
Check(!client.Editing.HasValue && peer.State is { OrderLimit: 60, UnloadingLimit: 80 }, "Keep current");
client.Edit(SessionAction.SetOrderLimit);
client.Unlimited = true;
Check(client.Submit(3), "Remove one limit");
peer.Transfer(host);
host.Transfer(peer);
Check(peer.State is { OrderLimit: 0, UnloadingLimit: 80 }, "Other limit retained");
Console.WriteLine("PASS host queue, peer edits, conflicts before and after submission, independent limits");

offer = null;
client.Confirm(EmployeeRole.Buyer);
Check(!client.Confirming.HasValue, "Unavailable quote");
offer = new Quote(11000, 7000);
client.Confirm(EmployeeRole.Buyer);
offer = new Quote(11500, 7100);
Check(!client.Submit(4) && !client.Confirming.HasValue, "Stale quote");
client.Confirm(EmployeeRole.Buyer);
owner.Edit(SessionAction.SetDailyBudget);
owner.Text = "10.50";
Check(owner.Submit(4), "Budget");
host.Frame();
host.Transfer(peer);
Check(!client.Confirming.HasValue && peer.State.DailyBudget == 1050, "Stale hire confirmation");
foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
{
    client.Confirm(role);
    client.Cancel();
    Check(!client.Submit(peer.State.Version), "Hire cancelled");
    client.Confirm(role);
    Check(client.Submit(peer.State.Version) && !client.Submit(peer.State.Version), "Single hire");
    peer.Transfer(host);
    host.Transfer(peer);
    Check(ShopEditor.Hired(peer.State, role), "Hire acknowledged");
    owner.Confirm(role);
    Check(owner.Submit(host.State.Version), "Fire");
    host.Frame();
    host.Transfer(peer);
    Check(!ShopEditor.Hired(peer.State, role), "Fire acknowledged");
}
Check(paidActions == 4, "Exactly one action per confirmation");
accept = false;
client.Confirm(EmployeeRole.Picker);
Check(client.Submit(peer.State.Version), "Rejected hire submitted");
peer.Transfer(host);
host.Transfer(peer);
Check(!client.Busy && client.Status == "Изменение не принято." && !peer.State.Roster.PickerHired, "Rejection");
Console.WriteLine("PASS quote guard, changed conditions, two roles, cancellation, rejection, no replay");

accept = true;
client.Confirm(EmployeeRole.Picker);
Check(client.Submit(peer.State.Version), "Request");
peer.Transfer(host);
host.Outbox.Clear();
now += 8100;
peer.Frame();
Check(client.Busy && peer.Refreshing && peer.Outbox.Count == 1 &&
      SessionReply.TryRequest(peer.Outbox.Peek(), out _), "Timeout only reads");
peer.Transfer(host);
host.Transfer(peer);
Check(!client.Busy && peer.State.Roster.PickerHired && paidActions == 5 &&
      !client.Status.Contains("Сохранено"), "No false receipt");
client.Edit(SessionAction.SetDailyBudget);
peer.Exit();
Check(client.Busy && !client.Editing.HasValue && client.Text == "", "Room reset");
Console.WriteLine("PASS timeout recovery, no false success, room reset");

sealed class Node : SessionChannel
{
    public readonly Queue<byte[]> Outbox = new();
    private int actor;
    public SessionSnapshot State => Current!.Value;
    public Node(Func<SessionHost> host, Func<long> clock) : base(host, () => (0, 0, 0, 0), clock) {}
    public void Join(int id) { actor = id; Enter(id, 1); }
    public void Exit() => Leave();
    public void Frame() => Tick();
    public void Transfer(Node other)
    {
        while (Outbox.TryDequeue(out var packet)) other.Receive(actor, packet);
        other.Frame();
    }
    protected override bool IsMember(int id) => id is 1 or 2;
    protected override bool Send(int target, byte[] packet) { Outbox.Enqueue(packet); return true; }
}
