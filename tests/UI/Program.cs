using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.UI;

static void Check(bool condition, string scope)
{
    if (!condition) throw new InvalidOperationException(scope);
}

Check(ComputerAccess.Hint.Contains("компьютер") && ComputerAccess.Hint.Contains("F8") &&
      ComputerAccess.Hint.Contains("Наём"), "Outside PC hint explains both entry points");
Check(!ComputerAccess.Allowed(null, null, false, true, true) &&
      !ComputerAccess.Allowed(false, true, false, true, true, directOpen: true) &&
      !ComputerAccess.Allowed(true, false, false, true, true, directOpen: true),
      "A stale reference or remote computer does not grant control");
Check(ComputerAccess.Allowed(null, null, false, true, false, directOpen: true),
      "Original local CurrentComputer + m_IsOpen path works before occupancy is populated");
Check(!ComputerAccess.Allowed(true, true, true, true, true) &&
      !ComputerAccess.Allowed(true, null, false, false, false) &&
      !ComputerAccess.Allowed(null, true, false, false, true),
      "No editing while placing the computer, watching the door, or outside the PC");
Check(ComputerAccess.Allowed(true, null, false, true, false) &&
      ComputerAccess.Allowed(null, true, false, true, false) &&
      ComputerAccess.Allowed(true, true, false, false, true),
      "Local open PC, replicated ownership, and late open flag with local active screen");
Check(ComputerAccess.InHiring(true, true, null) && ComputerAccess.InHiring(true, null, true) &&
      ComputerAccess.InHiring(true, null, null) && !ComputerAccess.InHiring(false, true, true) &&
      !ComputerAccess.InHiring(true, false, true) && !ComputerAccess.InHiring(true, null, false),
      "Current tab and visible hiring content, with fallback for standalone PC");
Console.WriteLine("PASS F8 outside hint, local and remote computer guards, hiring tab selection");
HiringTests.Run();
HiringTabsTests.Run();
SupplyTests.Run();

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
foreach (var (amount, expected) in new[] { ("0", 0L), ("1,45", 145L), ("12.5", 1250L),
         ("92233720368547758.07", long.MaxValue) })
{
    owner.Text = amount;
    Check(owner.TryValue(out long actual) && actual == expected, "Exact money: " + amount);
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
Check(!owner.Status.Contains("Применено"), "No success while queued");
host.Frame();
const string applied = "Применено в магазине. Прогресс записывается при сохранении игры.";
Check(owner.Status == applied && host.State.OrderLimit == 65, "Applied, pending game save");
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
    Check(ShopEditor.Hired(peer.State, role) && client.Status == applied, "Hire acknowledged, pending game save");
    var price = offer;
    offer = null;
    owner.Confirm(role);
    client.Confirm(role);
    Check(client.Confirming == role, "Both see the same dismissal");
    Check(owner.Confirming == role && owner.Offer == null, "Dismissal requires no price");
    owner.CheckOffer();
    Check(owner.Submit(host.State.Version) && !owner.Submit(host.State.Version), "Fire only once");
    host.Frame();
    host.Transfer(peer);
    Check(!ShopEditor.Hired(peer.State, role), "Fire acknowledged");
    Check(!client.Confirming.HasValue && !client.Submit(peer.State.Version), "Concurrent dismissal invalidated");
    owner.Confirm(role);
    Check(owner.Confirming == null, "Vacancy still requires price");
    offer = price;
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
      !client.Status.Contains("Применено") && !client.Status.Contains("Сохранено") &&
      client.Status.Contains("штат") && client.Status.Contains("баланс"), "No false receipt after timeout");
peer.CanSend = false;
client.Confirm(EmployeeRole.Picker);
Check(!client.CanRefresh && !client.Submit(peer.State.Version) && !client.Confirming.HasValue &&
      client.CanRefresh && !client.Submit(peer.State.Version), "Failed fire drops confirmation");
client.Confirm(EmployeeRole.Buyer);
Check(!client.Submit(peer.State.Version) && !client.Confirming.HasValue && client.CanRefresh,
    "Failed hire drops confirmation");
client.Edit(SessionAction.SetMinimumBalance);
client.Text = "200,37";
var previousVersion = peer.State.Version;
Check(!client.Submit(previousVersion) && client.Status.Contains("Обновите") && client.CanRefresh &&
    client.Text == "200,37" && !client.Busy && peer.Outbox.Count == 0, "Draft survives send refusal");
owner.Edit(SessionAction.SetMinimumBalance);
owner.Text = "11.00";
Check(owner.Submit(previousVersion), "Other user modifies shop");
host.Frame();
host.Outbox.Clear();
peer.CanSend = true;
client.Refresh();
Check(peer.Outbox.Count == 1 && SessionReply.TryRequest(peer.Outbox.Peek(), out _) &&
      client.Busy && !client.Submit(previousVersion), "Refresh only reads");
peer.Transfer(host);
host.Transfer(peer);
Check(!client.Busy && client.Conflict && client.Text == "200,37" && !client.Submit(previousVersion)
    && peer.State.MinimumBalance == 1100 && paidActions == 5, "Refresh preserves draft and detects new version");
Check(client.Submit(peer.State.Version) && !client.CanRefresh, "Explicitly accept new version");
peer.Transfer(host);
host.Transfer(peer);
Check(peer.State.MinimumBalance == 20037 && paidActions == 5, "Apply once without replaying staff actions");
Console.WriteLine("PASS transport refusal, refresh, draft conflict, no staff replay");

client.Edit(SessionAction.SetDailyBudget);
client.Text = "20";
Check(client.Submit(peer.State.Version), "Delayed receipt queued");
peer.Transfer(host);
host.Outbox.Dequeue(); // Drop the original broadcast and deliver the newer one first.
var delayed = host.Outbox.Dequeue();
owner.Edit(SessionAction.SetDailyBudget);
owner.Text = "25";
Check(owner.Submit(host.State.Version), "Newer command");
host.Frame();
host.Outbox.Enqueue(delayed);
host.Transfer(peer);
Check(client.Status == "Применено. Магазин уже обновлён." && peer.State.DailyBudget == 2500,
    "Superseded success reflects the current store");
client.Edit(SessionAction.SetDailyBudget);
client.Text = "30";
Check(client.Submit(peer.State.Version), "Duplicate receipt queued");
peer.Outbox.Clear();
host.Outbox.Enqueue(SessionReply.Encode(peer.Pending!.Value, CommandResult.Duplicate, host.State));
host.Transfer(peer);
Check(peer.Refreshing && !client.Status.Contains("Применено"), "Duplicate triggers a read, not success");
peer.Transfer(host);
host.Transfer(peer);
Check(!client.Status.Contains("Применено") && peer.State.DailyBudget == 2500, "Read is not a receipt");
Console.WriteLine("PASS late acknowledgement, duplicate and refresh");

client.Edit(SessionAction.SetDailyBudget);
peer.Exit();
Check(client.Busy && !client.Editing.HasValue && client.Text == "", "Room reset");
Console.WriteLine("PASS timeout recovery, no false success, room reset");

var reconnect = new Node(() => throw new Exception(), () => now);
using var returning = new ShopEditor(reconnect, _ => offer);
reconnect.Join(2);
reconnect.Transfer(host);
host.Transfer(reconnect);
returning.Confirm(EmployeeRole.Buyer);
Check(returning.Submit(reconnect.State.Version), "Hire before disconnect");
reconnect.Transfer(host);
host.Outbox.Clear();
reconnect.Exit();
returning.Cancel(); // Closing the PC while disconnected must not acknowledge an unseen warning.
Check(returning.Status == "" && returning.Busy, "No old shop notice while offline");
reconnect.Join(2);
reconnect.Transfer(host);
host.Transfer(reconnect);
var review = returning.Status;
Check(review.Contains("штат") && review.Contains("баланс") && reconnect.State.Roster.BuyerHired &&
    paidActions == 6, "Check the roster and balance after an interrupted hire");
owner.Edit(SessionAction.SetOrderLimit);
owner.Text = "17";
owner.Unlimited = false;
Check(owner.Submit(host.State.Version), "Another edit after recovery");
host.Frame();
host.Transfer(reconnect);
Check(reconnect.State.OrderLimit == 17 && returning.Status == review, "A later snapshot hid the warning");
host.Exit();
host.Join(1);
host.Publish();
host.Transfer(reconnect);
reconnect.Transfer(host);
host.Transfer(reconnect);
Check(!returning.Busy && returning.Status == "" && !reconnect.State.Roster.BuyerHired &&
    paidActions == 6, "Warning or command leaked to another shop");
Console.WriteLine("PASS disconnected hire, same-shop warning across redraws, no replay or cross-shop notice");

int roomLimit = 60;
var other = new Node(() => new SessionHost(new EmployeeRoster(), (_, _) => true), () => now, () => roomLimit);
other.Join(1);
var first = other.State;
var input = new PanelInput();
input.Bind(first, 1);
Check(input.TryActivate(first, 2), "Initial action");
input.Bind(first, 2);
Check(!input.TryActivate(first, 2) && !input.TryUse(2), "No repeat Enter or Cancel across redraw");
Check(input.TryUse(3) && !input.TryUse(3) && !input.TryActivate(first, 3), "OnCancel and Escape handled once");
other.Exit();
roomLimit = 65;
other.Join(1);
Check(other.State.OrderLimit == 65 && first.OrderLimit == 60 &&
      other.State.Version == first.Version && other.State.SessionId != first.SessionId &&
      !input.Current(other.State) && !input.TryActivate(other.State, 4), "Same version in a different room");
other.Reset += input.Reset;
input.Bind(other.State, 4);
Check(!input.TryActivate(other.State, 4) && input.TryActivate(other.State, 5), "New view takes fresh input");
var prior = other.State;
other.Exit();
Check(!input.Current(prior) && !input.TryActivate(prior, 6), "Reset invalidates old callbacks immediately");
Console.WriteLine("PASS frame guard, session identity, reset invalidation");

var menuInput = new PanelInput();
Check(menuInput.Control(10, true, false, false, false) == PanelControl.GamePause &&
      menuInput.Control(11, false, true, true, true) == PanelControl.ResumeEscape &&
      menuInput.Control(11, false, false, true, true) == PanelControl.ResumeEscape &&
      menuInput.Control(12, false, false, false, true) == PanelControl.ResumeEscape &&
      menuInput.Control(13, false, false, true, true) == PanelControl.Available,
      "A lagging time scale or repeated callback leaked resume Escape or lost a fresh press");
Check(menuInput.Control(14, true, false, false, false) == PanelControl.GamePause &&
      menuInput.Control(15, false, false, false, false) == PanelControl.Available &&
      menuInput.Control(16, false, false, true, true) == PanelControl.Available,
      "Closing pause without Escape swallowed the next key");
Console.WriteLine("PASS pause menu transitions with delayed time scale, held Escape and mouse resume");

var waiting = new PanelNotices(false, null, null);
const string failure = "Прогресс мода не записан. Проверьте доступ и сохраните игру ещё раз.";
Check(waiting.Shop!.Contains("Синхронизация") && (waiting with { Notice = failure }).Shop == failure,
    "Specific failure replaces synchronization hint");
var notices = new PanelNotices(true, failure, 42);
Check(notices.Height == 96 && notices.Shop == failure &&
      notices.Review == "Заказ №42. Вручную сверьте пакет и статус доставки.", "Two independent notices");
Check((notices with { Order = 43 }).Review!.Contains("№43") &&
      (notices with { Order = 0, Notice = null }).Review!.Contains("№0") &&
      (notices with { Order = null }).Height == 48 &&
      (notices with { Order = null, Notice = null }).Height == 0, "Order updates and recovery");
foreach (int h in new[] { 600, 720, 810 })
foreach (int extra in new[] { 0, 48, 96 })
foreach (float draft in new[] { 118f, 192f, 309f, 383f })
foreach (float initial in new[] { 0f, 690f - (h - 168 - extra) })
foreach (int y in new[] { 50, 150 })
{
    float viewport = h - 168 - extra;
    float offset = PanelLayout.Scroll(initial, viewport, 690, draft + y, y == 50 ? 50 : 46, draft);
    Check(offset >= 0 && offset <= 690 - viewport && offset <= draft - 68 &&
          offset + viewport >= draft + 196, "Whole draft visible on field, toggle and action focus");
}
Check(PanelLayout.Scroll(48, 432, 480, 59, 48, null) == 47, "Ordinary focus margin");
Console.WriteLine("PASS draft scrolling, all four rows, heights 600/720/810");

var limits = new OrderLimits(60, 80);
int reads = 0;
int? street = 79;
int? Read() { reads++; return street; }
Check(CartMessage.Explain(limits, 0, Read) == null &&
    CartMessage.Explain(new OrderLimits(60, 0), 60, Read) is { Error: false } &&
    CartMessage.Explain(limits, 61, Read)!.Value.Text.Contains("61") && reads == 0, "Only relevant product orders read street");
Check(CartMessage.Explain(limits, 60, Read) is { Error: false } && reads == 1, "60 boxes and 79 waiting");
street = 80;
Check(CartMessage.Explain(limits, 60, Read) is { Error: true } blocked && blocked.Text.Contains("80"),
    "80 already waiting outranks neutral cart hint");
street = null;
Check(CartMessage.Explain(limits, 60, Read)!.Value.Text.Contains("Ждём") &&
    CartMessage.Explain(limits, 1, () => throw new InvalidOperationException())!.Value.Text.Contains("Ждём"),
    "Missing street or failed probe");
street = 79;
Check(CartMessage.Explain(limits, 1, Read) == null, "Warning removed after recovery");
var fifty = new OrderLimits(50, 50);
street = 49;
Check(CartMessage.Explain(fifty, 2, Read) == null &&
    CartMessage.Explain(fifty, 50, Read) is { Error: false, Text: "В заказе 50 из 50. Больше добавить нельзя." },
    "Crossing the unloading threshold and reaching the order cap are allowed");
foreach (int products in new[] { 0, 49, 50 })
{
    var warning = CartMessage.Explain(fifty, products, Read, true);
    Check(warning is { Error: true } refused && refused.Text.StartsWith($"Не добавлено. В заказе {products} из 50.") &&
        (products == 50 || refused.Text.EndsWith($"Можно добавить {50-products}.")), "Refused addition");
}
Console.WriteLine("PASS cart messages at 60/61, 79/80, unavailable street and recovery");

sealed class Node : SessionChannel
{
    public readonly Queue<byte[]> Outbox = new();
    public bool CanSend = true;
    private int actor;
    public SessionSnapshot State => Current!.Value;
    public Node(Func<SessionHost> host, Func<long> clock, Func<int>? order = null)
        : base(host, () => (order?.Invoke() ?? 0, 0, 0, 0), clock) {}
    public void Join(int id) { actor = id; Enter(id, 1); }
    public void Exit() => Leave();
    public void Frame() => Tick();
    public void Transfer(Node other)
    {
        while (Outbox.TryDequeue(out var packet)) other.Receive(actor, packet);
        other.Frame();
    }
    protected override bool IsMember(int id) => id is 1 or 2;
    protected override bool Send(int target, byte[] packet)
    {
        if (!CanSend) return false;
        Outbox.Enqueue(packet);
        return true;
    }
}
