using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;

static void Check(bool value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? why = null)
{
    if (!value) throw new InvalidOperationException(why);
}

foreach (var price in new[] { float.NaN, float.PositiveInfinity, -1f, 0f, 0.001f, 1.123f })
    Check(!StaffFunds.TryPrice(price, out _));
Check(StaffFunds.TryPrice(123.45f, out long cost) && cost == 12345);

var roster = new EmployeeRoster();
var funds = new StaffFunds(roster.Ledger);
var visible = new HashSet<EmployeeRole>();
float balance = 1000;
int charges = 0;
bool navReady = false;
bool Charge(long cents) => funds.TryDebit(cents, () => balance, amount =>
{
    charges++;
    StaffFunds.Observe(-amount, true, false);
    balance -= amount;
});
var host = new SessionHost(roster, (role, hire) => hire
    ? funds.TryHire(() => navReady && visible.Add(role), () => Charge(10000), () => visible.Remove(role))
    : visible.Remove(role));
SessionCommand Command(SessionAction action, EmployeeRole role)
{
    var state = host.Snapshot();
    return new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), action, (long)role,
        action == SessionAction.Hire ? 10000 : 0, action == SessionAction.Hire ? 5000 : 0);
}

Check(host.Apply(1, Command(SessionAction.Hire, EmployeeRole.Buyer)) == CommandResult.Rejected);
Check(visible.Count == 0 && charges == 0);
navReady = true;
foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
{
    var hire = Command(SessionAction.Hire, role);
    var race = Command(SessionAction.Hire, role);
    Check(host.Apply(2, hire) == CommandResult.Applied);
    Check(host.Apply(2, hire) == CommandResult.Duplicate);
    Check(host.Apply(1, race) == CommandResult.Conflict);
    Check(host.Apply(1, Command(SessionAction.Hire, role)) == CommandResult.Rejected);
    Check(roster.IsHired(role) && visible.Contains(role));
    Check(host.TryPay(role, 1, 5000, Charge));
    Check(!host.TryPay(role, 1, 5000, Charge));
    Check(host.Apply(1, Command(SessionAction.Fire, role)) == CommandResult.Applied);
    Check(!visible.Contains(role) && !roster.IsHired(role));
    Check(!host.TryPay(role, 2, 5000, Charge));
    Check(host.Apply(2, Command(SessionAction.Hire, role)) == CommandResult.Applied);
    Check(!host.TryPay(role, 1, 5000, Charge));
    Check(host.TryPay(role, 2, 5000, Charge));
}
Check(charges == 8 && balance == 400 && visible.Count == 2);
Console.WriteLine("PASS hire, concurrent requests, dismissal, rehire, repeated payroll");

balance = 1;
Check(!funds.TryHire(() => true, () => Charge(10000), () => visible.Clear()));
Check(visible.Count == 0 && charges == 8 && !funds.Uncertain);
balance = float.MaxValue;
Check(!Charge(10000) && charges == 8 && !funds.Uncertain);
balance = 100;
Check(!funds.TryDebit(1000, () => balance, _ => charges++));
Check(funds.Uncertain && !Charge(1000) && charges == 9);
bool cleaned = false;
var interrupted = new StaffFunds(new ShopLedger());
try
{
    interrupted.TryHire(() => true, () =>
        interrupted.TryDebit(1000, () => balance, _ => throw new TimeoutException()), () => cleaned = true);
    throw new InvalidOperationException("Expected exception");
}
catch (TimeoutException) { }
Check(cleaned && interrupted.Uncertain && !interrupted.TryDebit(1000, () => balance, _ => charges++));
Check(charges == 9);
Console.WriteLine("PASS affordability, precision, missing confirmation, no replay after timeout");

var ledger = new ShopLedger();
var payments = new StaffFunds(ledger);
balance = 100;
int attempts = 0;
bool Payroll(long cents) => payments.TryDebit(cents, () =>
{
    Check(!payments.TryDebit(100, () => balance, _ => attempts++));
    return balance;
}, amount =>
{
    StaffFunds.Observe(-amount, true, false);
    attempts++;
    balance -= amount;
});
var first = new EmployeeRoster(ledger);
Check(first.TryHire(EmployeeRole.Buyer, "first") && first.TryPay(EmployeeRole.Buyer, 7, 1500, Payroll));
var next = new EmployeeRoster(ledger);
Check(next.TryHire(EmployeeRole.Buyer, "next") && !next.TryPay(EmployeeRole.Buyer, 7, 1500, Payroll));
Check(next.TryPay(EmployeeRole.Buyer, 8, 1500, Payroll) && attempts == 2);
Check(!payments.TryHire(() =>
{
    Check(!payments.TryHire(() => true, () => Payroll(1000), () => throw new Exception()));
    return true;
}, () => payments.TryDebit(1000, () => balance, amount =>
{
    attempts++;
    StaffFunds.Observe(-amount, true, false);
}), () => attempts++));
balance -= 10;
Check(attempts == 4 && ledger.Uncertain && !next.TryPay(EmployeeRole.Buyer, 9, 1500, Payroll));
Check(!new StaffFunds(ledger).TryDebit(1000, () => balance, _ => attempts++));
Check(attempts == 4 && balance == 60);
Console.WriteLine("PASS delayed hire, recursive checks, shared payroll and pending debit after rejoin");

var checkpoint = new ShopState();
var current = SessionHost.Restore(null, (_, _) => true);
Check(current.Roster.TryHire(EmployeeRole.Picker, "picker"));
var salary = new StaffFunds(current.Roster.Ledger);
float cash = 100;
Check(current.TryPay(EmployeeRole.Picker, 9, 1500, cents =>
    salary.TryDebit(cents, () => cash, amount =>
    {
        StaffFunds.Observe(-amount, true, false);
        cash -= amount;
        current.Capture(checkpoint);
        Check(checkpoint.Uncertain && !current.Snapshot().PaymentBlocked);
    })));
var interruptedPay = SessionHost.Restore(checkpoint, (_, _) => throw new Exception());
Check(interruptedPay.Roster.Ledger.Uncertain && !interruptedPay.TryPay(EmployeeRole.Picker, 9, 1500,
    _ => throw new Exception()));
current.Capture(checkpoint);
var paid = SessionHost.Restore(checkpoint, (_, _) => throw new Exception());
Check(!paid.Roster.Ledger.Uncertain && paid.Snapshot().Roster.PickerPaidPeriod == 9 &&
    !current.Snapshot().PaymentBlocked && current.Snapshot().Version == 1);
Check(!paid.TryPay(EmployeeRole.Picker, 9, 1500, _ => throw new Exception()) && cash == 85);
Check(interruptedPay.Roster.Ledger.Uncertain);
Console.WriteLine("PASS nested payroll save, settled snapshot and no repeat debit");

var id = Guid.NewGuid();
var pose = new StaffPose(EmployeeRole.Picker, 98, -1, 2, 3, 90, 0.53f, true, 42);
byte[] packet = pose.Encode(id, 7);
Check(packet.Length == StaffPose.Size);
Check(StaffPose.TryRead(packet, id, 7, out var decoded) && decoded == pose);
Check(!StaffPose.TryRead(packet, Guid.NewGuid(), 7, out _));
Check(!StaffPose.TryRead(packet, id, 8, out _));
Check(!StaffPose.TryRead(packet[..^1], id, 7, out _));
packet[0] ^= 1;
Check(!StaffPose.TryRead(packet, id, 7, out _));
foreach (var invalid in new[]
{
    pose with { Role = (EmployeeRole)11 }, pose with { X = float.NaN },
    pose with { Y = float.PositiveInfinity }, pose with { Z = -1e6f },
    pose with { Sequence = 0 }, pose with { Speed = -1 }, pose with { Yaw = 500 }
})
    Check(!StaffPose.TryRead(invalid.Encode(id, 7), id, 7, out _));
Console.WriteLine("PASS pose round trip, stale session and version, malformed data");

var status = new StaffStatus();
Check(status.Description(null) == null);
status.Set("Иду к полке");
Check(status.Description(null) == "Иду к полке");
Check(status.Description("Нет пути к цели") == "Нет пути к цели");
status.Failed = true;
Check(status.Description("Нет пути к цели") == StaffStatus.Missing && StaffStatus.Missing.Length <= StaffStatus.Limit);
status.Failed = false;
Check(status.Description(null) == "Иду к полке");
status.Set(new string('Ж', 45));
Check(status.Action?.Length == 35 && status.Action.EndsWith("…"));
var narrated = pose with { Activity = status.Action };
var frame = narrated.Encode(id, 7);
Check(StaffPose.TryRead(frame, id, 7, out var received) && received == narrated);
var replica = new StaffStatus();
Check(replica.Receive(received) && replica.Description(null) == status.Action);
Check(!replica.Receive(received with { Activity = "Повтор" }));
Check(!replica.Receive(received with { Sequence = 87, Visible = false }));
var missing = narrated with { Sequence = 100, Visible = false, Activity = null };
Check(StaffPose.TryRead(missing.Encode(id, 7), id, 7, out received) && received == missing);
Check(replica.Receive(received) && replica.Description(null) == StaffStatus.Missing);
Check(replica.Receive(narrated with { Sequence = 101 }) && replica.Description(null) == status.Action);
foreach (var unsafeText in new[] { "<b>Имя", "Текст\nстрока", "Текст\0строка", "Текст\uD800" })
{
    status.Set(unsafeText);
    Check(status.Action == null);
    Check(!StaffPose.TryRead((pose with { Activity = unsafeText }).Encode(id, 7), id, 7, out _));
}
frame[^(StaffStatus.Limit * 2 + 1)] = 2;
Check(!StaffPose.TryRead(frame, id, 7, out _));
Console.WriteLine("PASS activity, missing model, replica ordering, bounded text and invalid payloads");
NavigationTests.Run();
HiringTests.Run();
AvatarTests.Run();
TwoPlayerStaffTests.Run();
