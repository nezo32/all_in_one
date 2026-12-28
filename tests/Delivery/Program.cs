using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Mod.Delivery;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}

const int side = 750;
const int stride = side + DeliverySurvey.AisleMm;
var old = new HashSet<Landing>();
Landing? Probe(int x, int z)
{
    var point = new Landing(x, .02f, z);
    if (old.Contains(point) || x > 3000 || z < -5000) return null;
    return point;
}

void Receive(int boxes)
{
    var plan = DeliverySurvey.Plan(boxes, side, 11, 15, Probe);
    Check(plan?.Length == boxes, "incomplete delivery");
    Check(plan!.SequenceEqual(DeliverySurvey.Plan(boxes, side, 11, 15, Probe)!), "different replay");
    foreach (var point in plan!)
    {
        Check(point.X <= 3000 && point.Z >= -5000, "used inaccessible ground");
        Check(old.All(prior => Math.Abs(prior.X - point.X) >= side ||
            Math.Abs(prior.Z - point.Z) >= stride), "blocked a box or aisle");
        Check(old.Add(point), "duplicate landing");
    }
}

foreach (var count in new[] { 49, 50, 51, 60, 80 })
{
    old.Clear();
    Receive(count);
    Check(old.Count == count, "empty lot");
}
Console.WriteLine("PASS 49/50/51/60/80 and full layouts with blocked cells and clear aisles");
foreach (var count in new[] { 49, 50 })
{
    old.Clear();
    Receive(count);
    var saved = old.ToArray();
    Receive(51 - count);
    Check(old.Count == 51 && saved.All(old.Contains), "lost an earlier box");
    Receive(1);
    Check(old.Count == 52 && saved.All(old.Contains), "second extension");
}
Console.WriteLine("PASS 49+2, 50+1 and 51+1 preserving old positions");

old.Clear();
Check(DeliverySurvey.Plan(3, side, 2, 2, (x, z) => x == 0 ? Probe(x, z) : null) == null,
    "partially filled an impossible order");
int probes = 0;
Check(DeliverySurvey.Plan(int.MaxValue, side, int.MaxValue, int.MaxValue,
    (_, _) => { ++probes; return null; }) == null && probes == 0, "unbounded survey");
Check(DeliverySurvey.Plan(2, side, 4, 4, (x, z) => { ++probes; return Probe(x, z); })?.Length == 2 &&
    probes == 2, "did not stop at complete layout");
Console.WriteLine("PASS unavailable area, bounded work, early completion");

var wide = DeliverySurvey.Plan(2, side, 5000, 3,
    (x, z) => x == 0 && z != 0 ? new Landing(x, 0, z) : null);
Check(wide?.Length == 2 && wide[0].Z == stride && wide[1].Z == -stride,
    "wide blocked first row hid clear adjacent rows");
foreach (var (columns, rows) in new[] { (1, 11), (12, 1), (4, 6), (5, 8), (13, 9) })
{
    var cells = DeliverySurvey.Plan(columns * rows, side, columns, rows, (x, z) => new Landing(x, 0, z));
    Check(cells?.Distinct().Count() == columns * rows, "uneven area coverage");
}
probes = 0;
Check(DeliverySurvey.Plan(1, side, int.MaxValue, int.MaxValue,
    (_, _) => { ++probes; return null; }) == null && probes == 4096, "exceeded probe budget");
Check(DeliverySurvey.Plan(1, int.MaxValue, 2, 2, Probe) == null, "invalid spacing");
Console.WriteLine("PASS bounded outward search, wide blocked row, narrow and uneven lots");

var shifted = DeliverySurvey.Plan(2, side, 5, 5, (x, z) => z == -stride / 2 &&
    Math.Abs(x) == side / 2 ? new Landing(x, 0, z) : null, out probes, out var best);
Check(shifted is { Length: 2 } && best == 2 && probes <= 100, "two-axis grid shift");
Check(DeliverySurvey.Plan(2, side, 5, 5, (x, z) => x == 0 && (z == 0 || z == stride / 2)
    ? new Landing(x, 0, z) : null, out probes, out best) == null && best == 1 && probes == 200,
    "overlapping phases mixed");
Check(DeliverySurvey.Plan(1, side, 50, 50, (_, _) => null, out probes, out best) == null &&
    probes == 4096 && best == 0, "shifted search multiplied budget");
Check(DeliverySurvey.Plan(3, side, 3, 3, (x, z) => new Landing(x, 0, z), out probes,
    out best, cells => cells[0].Z != 0, (3, 0)) is { Length: 3 } && probes == 12,
    "route rejection did not advance from prior to alternate grids");
Console.WriteLine("PASS shifted layouts remain independent and share one probe budget");

int checks = 0;
var alternate = DeliverySurvey.Plan(3, side, 9, 9, (x, z) => new Landing(x, 0, z),
    out probes, out best, cells => { ++checks; return cells[0].Z == -3 * stride; },
    retryShifts: [(0, -3 * stride)]);
Check(alternate is { Length: 3 } && checks == 2 && probes == 6 && best == 3,
    "cut-off load did not retry the same grid from the far side");
checks = 0;
alternate = DeliverySurvey.Plan(3, side, 3, 3,
    (x, z) => x >= 3 * side || (x == 2 * side && z < 0) ? null : new Landing(x, 0, z),
    out probes, out best, cells => { ++checks; return cells.All(c => c.X < -2 * side); },
    retryShifts: [(3 * side, 0), (-4 * side, 0)]);
Check(alternate is { Length: 3 } && checks == 2 && probes == 15,
    "incomplete retry hid a clear direction or leaked cells into the next layout");
checks = 0;
Check(DeliverySurvey.Plan(3, side, 3, 3, (x, z) => new Landing(x, 0, z), out probes, out best,
    _ => { ++checks; return false; }, retryShifts: [(3 * side, 0), (-4 * side, 0)]) == null &&
    checks == 10 && probes == 30, "repeated alternate centres on every phase or skipped route checks");
checks = 0;
int inspected = 0;
Check(DeliverySurvey.Plan(2050, side, 100, 100, (x, z) =>
    { ++inspected; return new Landing(x, 0, z); }, out probes, out best,
    _ => { ++checks; return false; }, retryShifts: [(0, -3 * stride), (7 * side, 0)]) == null &&
    checks == 1 && probes == DeliverySurvey.MaxCells && inspected == probes && best == 2050,
    "retry reset the budget or checked an incomplete load");
Console.WriteLine("PASS cut-off retry rechecks the whole layout and cannot exceed the original 4096 probes");

var order = new DeliveryManifest();
order.Existing(44);
Check(order.Add(2, 1, 12, 1) && order.Add(2, 1, 12, 1) && order.Add(3, 1, 5, 2), "cart");
Check(!order.Add(2, int.MaxValue, 12, 1) && !order.Add(2, 1, 12, 3) &&
    !order.Add(2, 1, 11, 1) && !order.Add(2, -1, 12, 1) && order.Total == 3, "invalid line");
Check(!order.Claim(44, 2, 12, 1, -1, -1) && !order.Claim(45, 2, 12, 1, 234, -1) &&
    !order.Claim(45, 2, 12, 1, -1, 0) && !order.Claim(45, 2, 11, 1, -1, -1) &&
    !order.Claim(45, 2, 12, 2, -1, -1) && !order.Claim(45, 4, 12, 1, -1, -1) &&
    order.Placed == 0, "old, restored, racked or unrelated box claimed");
Check(order.Claim(45, 2, 12, 1, -1, -1) && !order.Claim(45, 2, 12, 1, -1, -1) &&
    order.Claim(46, 3, 5, 2, -1, -1) && order.Claim(47, 2, 12, 1, -1, -1) &&
    !order.Claim(48, 2, 12, 1, -1, -1) && order.Placed == order.Total, "batch accounting");
Console.WriteLine("PASS current purchase only, repeated lines, UID, view, slot, product, pack and size");
StreetRouteTests.Run();
BoundaryTests.Run();
HostTests.Run();
