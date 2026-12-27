using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Racks;

static void Check(bool test, string scenario)
{
    if (!test) throw new InvalidOperationException(scenario);
}

var size = new RackSize(11, 8, 1.65f, 2.5f, .65f);
Check(size.Fits(size, 1.65f, 0, 0, 1), "snapped sections");
Check(size.Fits(size, 1.7f, .01f, .015f, .9999f), "small placement clearance");
Check(!size.Fits(size, .8f, 0, 0, 1), "overlap");
Check(!size.Fits(size, 2.5f, 0, 0, 1), "aisle");
Check(!size.Fits(size, 1.65f, .06f, 0, 1), "different floor");
Check(!size.Fits(size, 1.65f, 0, -.25f, 1), "offset");
Check(!size.Fits(size, 1.65f, 0, 0, -1), "opposite direction");
Check(!size.Fits(size, 1.65f, 0, 0, .99f), "angled");
Check(!size.Fits(size with { Model = 23 }, 1.65f, 0, 0, 1), "mismatched type");
Check(!size.Fits(size with { Slots = 4 }, 1.65f, 0, 0, 1), "mismatched slots");
Check(!size.Fits(size with { Width = float.NaN }, 1.65f, 0, 0, 1), "invalid footprint");
Check(!size.Fits(size, float.NaN, 0, 0, 1), "invalid transform");
Console.WriteLine("PASS paired rack geometry and rejected placements");

static RackApproaches Approaches(params (float X, float Z)[] points)
{
    var result = new RackApproaches();
    foreach (var point in points) result.Add(point.X, point.Z);
    return result;
}

var row = Approaches((-1.5f, 1), (-.5f, 1), (.5f, 1), (1.5f, 1));
Check(row.WidthAlongX(4, .75f) == true, "off-center first approach still yields a four metre front");
Check(Approaches((1.5f, -1), (1.5f, -1), (-1.5f, -.99f)).WidthAlongX(4, .75f) == true,
    "reversed row, repeated references, slight depth jitter");
Check(Approaches((-1, -1.5f), (-1, 1.5f)).WidthAlongX(.75f, 4) == false, "width on local Z");
Check(Approaches((0, 1), (0, 1)).WidthAlongX(4, .75f) == true, "shared centered approach");
Check(Approaches((2.5f, 0)).WidthAlongX(4, .75f) == false, "central approach on the narrow face");
foreach (var unclear in new[] {
    Approaches(), Approaches((-1.5f, 1)), Approaches((0, 0)), Approaches((-1, 0), (1, 0)),
    Approaches((-1, -1), (1, 1)), Approaches((-1, 1), (1, 1), (1, -1)),
    Approaches((0, 1), (float.NaN, 1)), Approaches((0, float.PositiveInfinity))
})
    Check(unclear.WidthAlongX(4, .75f) == null, "unknown or conflicting front must not choose an axis");
Check(row.WidthAlongX(float.NaN, .75f) == null && row.WidthAlongX(4, 0) == null, "invalid scale");
Console.WriteLine("PASS rack width from all interaction points, shared approach and ambiguous geometry");

var host = new RackPairs();
var guest = new RackPairs();
var first = new RackPair(17, 20);
var next = new RackPair(22, 19);
Check(!host.All.Any() && !guest.All.Any(), "no automatic joining");
var command = guest.Edit(first, true);
Check(!host.Apply(command, _ => false) && host.Revision == 0, "host rechecks placement");
Check(host.Apply(command, _ => true), "client joins two sections");
Check(!host.Apply(command, _ => true), "simultaneous / duplicate join");
Check(!guest.Restore(command), "edit is not a snapshot");
var old = host.Capture();
Check(!host.Apply(old, _ => true), "snapshot is not an edit");
Check(guest.Restore(old) && guest.Find(first.Right) == first, "client finds either half");
foreach (var invalid in new RackPair[] { new(1, 1), new(0, 1), new(1, -1), new(17, 22), new(22, 20) })
    Check(!host.Apply(guest.Edit(invalid, true), _ => true), "invalid or overlapping pair");
Check(host.Apply(host.Edit(next, true), _ => true), "host joins a second rack");
Check(!host.Apply(guest.Edit(first, false), _ => true), "stale split");
Check(guest.Restore(host.Capture()) && !guest.Restore(old), "newer host state wins");
var reconnect = new RackPairs();
Check(reconnect.Restore(host.Capture()) && reconnect.All.ToHashSet().SetEquals(host.All), "late join");
Check(host.Apply(reconnect.Edit(first, false), _ => false), "explicit split");
Check(!host.Apply(command, _ => true), "stale join cannot resurrect pair");
Check(host.Remove(next) && !host.Remove(next), "unplaced rack removal");
Check(guest.Restore(host.Capture()) && !guest.All.Any(), "empty state replaces both");
Console.WriteLine("PASS host, client, simultaneous edits, reconnect, unplacement and replay");

var reset = new RackLayout(new ShopState(), reconnect.Revision);
Check(!reset.Apply(reconnect.Edit(first, true), () => null, _ => true) &&
    new RackPairs().Restore(reset.Pairs.Capture()), "new shop rejects delayed edits and publishes empty state");
var previous = new RackPairs();
Check(previous.Restore(reconnect.Capture()) && previous.Restore(reset.Pairs.Capture()) &&
    !previous.All.Any(), "same-room reload clears previous client frames");
Console.WriteLine("PASS new shop and old client revisions");

var snapshot = reconnect.Capture();
Check(reconnect.Restore(snapshot), "identical periodic snapshot");
Check(!reconnect.Restore(snapshot.AsSpan(0, snapshot.Length - 8)), "same revision but missing pair");
var invalidVersion = snapshot.ToArray();
invalidVersion[3]++;
Check(!reconnect.Restore(invalidVersion), "version mismatch");
var sharedSection = snapshot.ToArray();
snapshot.AsSpan(9, 4).CopyTo(sharedSection.AsSpan(21));
Check(!reconnect.Restore(sharedSection), "overlapping restored pair");
for (int n = 0; n < 9; n++)
    Check(!reconnect.Restore(snapshot.AsSpan(0, n)), "truncated header");
Check(!reconnect.Restore(snapshot.AsSpan(0, snapshot.Length - 1)), "truncated pair");
Check(!reconnect.Restore(new byte[RackPairs.MaxLength + 1]), "oversized snapshot");
Check(reconnect.All.Count() == 2 && reconnect.Revision == 2, "atomic restore");
var many = new RackPairs();
for (int i = 1; i <= 1023; i += 2)
    Check(many.Apply(many.Edit(new RackPair(i, i+1), true), _ => true), "add within bound");
Check(many.Capture().Length == RackPairs.MaxLength, "bounded snapshot");
Check(!many.Apply(many.Edit(new(2001, 2002), true), _ => true), "reject beyond bound");
Check(reconnect.Restore(many.Capture()) && reconnect.All.Count() == 512, "restore full packet");
Console.WriteLine("PASS malformed payloads, atomic restore and 512 independent XL racks");

static RackIndex Scan(params RackAnchor[] anchors)
{
    var index = new RackIndex();
    foreach (var anchor in anchors) index.Add(anchor);
    return index;
}

static RackAnchor Rack(float x, int view, int instance) =>
    new(RackAnchor.Placement(11, 8, x, 0, -3, 0, 1)!, view, instance);

static ShopState SaveAndLoad(RackLayout layout)
{
    var directory = Path.Combine(AppContext.BaseDirectory, "xl-" + Guid.NewGuid().ToString("N"));
    var store = new SaveStore(directory);
    var key = new SaveKey("test-xl", new byte[32]);
    try
    {
        var state = new ShopState { OrderLimit = 60 };
        layout.Capture(state);
        Check(store.Save(key, state), "encode XL with the host serializer");
        Check(store.Load(key, out var restored) == SaveRead.Loaded && restored!.OrderLimit == 60,
            "load XL and preserve unrelated host progress");
        return restored!;
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}

var a = Rack(1, 17, 100);
var b = Rack(2.65f, 20, 200);
var c = Rack(4.3f, 21, 300);
var original = new RackLayout();
var originalIndex = Scan(a, b, c);
Check(original.Apply(original.Pairs.Edit(first, true), () => originalIndex, _ => true), "explicit selection");
var saved = SaveAndLoad(original);
Check(saved.Racks.Single() == (a.Key, b.Key), "only selected placements saved");
var currentCulture = CultureInfo.CurrentCulture;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
Check(Rack(2.650001f, 999, 414).Key == b.Key && Rack(-0f, 1, 1).Key == Rack(0f, 2, 2).Key,
    "stable keys across view and instance changes, locale, roundoff and signed zero");
CultureInfo.CurrentCulture = currentCulture;
Check(RackAnchor.Placement(11, 8, 1, 0, -3, 0, -1) != a.Key &&
    RackAnchor.Placement(11, 7, 1, 0, -3, 0, 1) != a.Key &&
    RackAnchor.Placement(12, 8, 1, 0, -3, 0, 1) != a.Key &&
    RackAnchor.Placement(11, 8, float.NaN, 0, -3, 0, 1) == null, "identity validates model, pose and slots");

var loaded = new RackLayout(saved);
var left = Rack(1, 50, 400);
var right = Rack(2.65f, 60, 500);
var third = Rack(4.3f, 17, 600); // Reuses the old left view.
var live = new RackPair(left.View, right.View);
var complete = Scan(third, right, left);
loaded.Reconcile(Scan(), _ => true);
loaded.Reconcile(Scan(third, right), _ => true);
Check(!loaded.Pairs.All.Any() && SaveAndLoad(loaded).Racks.Single() == (a.Key, b.Key),
    "save before delayed half retains intent and never borrows a neighbour");
loaded.Reconcile(complete, _ => null);
Check(!loaded.Pairs.All.Any() && loaded.HasChoices, "wait for PhotonViews and native geometry");
loaded.Reconcile(complete, pair => pair == live);
int revision = loaded.Pairs.Revision;
loaded.Reconcile(complete, _ => true);
var lateClient = new RackPairs();
Check(loaded.Pairs.Revision == revision && lateClient.Restore(loaded.Pairs.Capture()) &&
    lateClient.All.Single() == live, "restore once in reverse order and broadcast current views only");
Check(loaded.Apply(lateClient.Edit(live, false), () => null, _ => false), "client splits restored pair");
loaded.Reconcile(complete, _ => true);
Check(SaveAndLoad(loaded).Racks.Count == 0 && lateClient.Restore(loaded.Pairs.Capture()) &&
    !lateClient.All.Any(), "split persists and propagates without rejoining");
Console.WriteLine("PASS XL host serializer, delayed sections, view remapping, client split and reload");

var fourth = Rack(5.95f, 80, 700);
var all = Scan(left, right, third, fourth);
var second = new RackPair(third.View, fourth.View);
var stable = new RackLayout(saved);
stable.Reconcile(all, _ => true);
Check(stable.Apply(stable.Pairs.Edit(second, true), () => all, _ => true), "join adjacent pair");
int stableRevision = stable.Pairs.Revision;
stable.Reconcile(Scan(left, right, left, third, fourth), pair => pair == live ? null : true);
var paused = SaveAndLoad(stable);
Check(paused.Racks.Count == 2 && stable.Pairs.Revision == stableRevision &&
    stable.Pairs.Contains(live) && stable.Pairs.Contains(second), "save while one unchanged pair cannot be inspected");
stable.Reconcile(all, _ => true);
var resumed = new RackLayout(paused);
resumed.Reconcile(all, _ => true);
Check(stable.Pairs.Revision == stableRevision && resumed.Pairs.All.ToHashSet().SetEquals([live, second]),
    "resuming or reloading preserves both pairs without a new join");
stable.Reconcile(all, _ => null);
Check(stable.Apply(stable.Pairs.Edit(live, false), () => null, _ => false), "split during unknown inspection");
stable.Reconcile(all, _ => true);
Check(stable.Pairs.All.Single() == second && SaveAndLoad(stable).Racks.Single() == (third.Key, fourth.Key),
    "inspection recovery cannot resurrect a split");
resumed.Reconcile(all, pair => pair != live);
resumed.Reconcile(all, _ => true);
Check(resumed.Pairs.All.Single() == second && SaveAndLoad(resumed).Racks.Count == 1,
    "definitively incompatible active pair is removed");
Console.WriteLine("PASS XL transient view loss, repeated references, save during inspection and explicit removal");

foreach (bool? inspection in new bool?[] { true, null })
foreach (var changed in new[] {
    Scan(left), Scan(left, Rack(5, right.View, right.Instance)),
    Scan(left, right with { Instance = 701 }), Scan(left, right, right with { View = 61, Instance = 702 }),
    Scan(left, right, third with { View = left.View })
})
{
    var layout = new RackLayout(saved);
    layout.Reconcile(complete, _ => true);
    layout.Reconcile(changed, _ => inspection);
    layout.Reconcile(complete, _ => true);
    Check(!layout.HasChoices && !layout.Pairs.All.Any(), "removed, moved, replaced or ambiguous stays split");
}
var pending = new RackLayout(saved);
pending.Reconcile(Scan(right), _ => true);
pending.Reconcile(Scan(left, right with { Instance = 777 }), _ => true);
Check(!pending.HasChoices, "replaced pending half does not join");
var ambiguous = new RackLayout(saved);
ambiguous.Reconcile(Scan(left, right, right with { View = 62, Instance = 703 }), _ => true);
ambiguous.Reconcile(complete, _ => true);
Check(!ambiguous.HasChoices, "duplicate placement cannot attach even if one later disappears");
var incompatible = new RackLayout(saved);
incompatible.Reconcile(complete, _ => false);
Check(!incompatible.HasChoices, "incompatible geometry drops choice");
var replacement = new RackLayout(saved);
replacement.Reconcile(Scan(right, third), _ => true);
var alternate = new RackPair(right.View, third.View);
Check(replacement.Apply(replacement.Pairs.Edit(alternate, true), () => Scan(right, third), _ => true),
    "explicit join can supersede a pending choice");
replacement.Reconcile(complete, _ => true);
Check(SaveAndLoad(replacement).Racks.Single() == (b.Key, c.Key), "new pair wins on disk");
var moved = new RackLayout(saved);
moved.Reconcile(complete, _ => true);
var movedIndex = Scan(Rack(12, left.View, left.Instance), Rack(13.65f, right.View, right.Instance));
moved.Reconcile(movedIndex, _ => true);
Check(!moved.HasChoices && moved.Apply(moved.Pairs.Edit(live, true), () => movedIndex, _ => true),
    "moving both sections still requires an explicit rejoin");
var relocated = new RackLayout(SaveAndLoad(moved));
relocated.Reconcile(complete, _ => true);
Check(!relocated.Pairs.All.Any(), "relocated selection cannot bind to old coordinates");
relocated.Reconcile(Scan(Rack(12, 82, 810), Rack(13.65f, 83, 820)), _ => true);
Check(relocated.Pairs.All.Single() == new RackPair(82, 83), "restore explicitly rejoined pair in new place");
Console.WriteLine("PASS XL movement, removal, ambiguity, replacement, compatibility and explicit rejoin");

var full = new ShopState();
for (int i = 0; i < 512; ++i) full.Racks.Add(($"left-{i}", $"right-{i}"));
var delayedFull = new RackLayout(full);
Check(!delayedFull.Apply(delayedFull.Pairs.Edit(first, true), () => originalIndex, _ => true) &&
    SaveAndLoad(delayedFull).Racks.Count == 512, "pending choices count against the save limit");
Console.WriteLine("PASS 512 pending XL choices retain a serializable host snapshot");
SurveyTests.Run();
ControllerTests.Run();
