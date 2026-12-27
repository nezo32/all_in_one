using System;
using System.Collections.Generic;
using System.Linq;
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

var promoted = new RackPairs();
Check(promoted.Restore(old), "successor receives first confirmed join");
var delayed = promoted.Edit(next, true);
promoted.ChangeMaster(true);
Check(promoted.Contains(first) && !promoted.Apply(delayed, _ => true), "inherit pairs, reject pre-migration edit");
guest.ChangeMaster(false);
Check(guest.Restore(promoted.Capture()) && guest.Contains(first), "old revision does not block migrated host");
Check(promoted.Apply(guest.Edit(first, false), _ => false) && guest.Restore(promoted.Capture()) &&
    !guest.All.Any(), "split under migrated host");
var emptyHost = new RackPairs();
emptyHost.ChangeMaster(true);
Check(emptyHost.Revision > 0, "promoted empty host publishes an initial state");
Console.WriteLine("PASS master migration, prior revisions and empty successor");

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
