using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;

static void Check(bool condition, string test)
{
    if (!condition) throw new Exception(test);
}

static SaveKey Key(string slot, string native) => new(slot, SHA256.HashData(Encoding.UTF8.GetBytes(native)));

static ShopState Example()
{
    var state = new ShopState
    {
        OrderLimit = 65, UnloadingLimit = 80,
        DailyBudget = 1000, MinimumBalance = long.MaxValue, Day = 7, Spent = 1250,
        Roster = new RosterSnapshot(true, false, 0, 6),
        SupplyRevision = 5_000_000_000, SupplyPending = true,
        Uncertain = true, PickerUncertain = true, PickerState = new byte[] { 0, 255, 17 }
    };
    state.Placed.UnionWith(new[] { "order", "ORDER" });
    state.Invoices.Add("зарплата:6");
    state.Tickets.Add((45, 7, 15.25f));
    state.Racks.Add(("10/11/12/13", "10/21/22/23"));
    return state;
}

static ShopState Read(SaveStore store, SaveKey key, SaveRead expected = SaveRead.Loaded)
{
    Check(store.Load(key, out var state) == expected && state != null, "read " + expected);
    return state!;
}

static void Absent(SaveStore store, SaveKey key, SaveRead expected)
{
    Check(store.Load(key, out var state) == expected && state == null, "no partial state on " + expected);
}

static void InvalidKey(string slot, byte[] digest)
{
    try { _ = new SaveKey(slot, digest); }
    catch (ArgumentException) { return; }
    throw new Exception("accepted invalid key");
}

var a = Key("shop-a", "day 7");
var b = Key("shop-b", "day 7");
var next = Key("shop-a", "day 8");
var growth = Key("shop-a", "day 9");
var area = (X: -9.25f, Z: 2.125f, Width: 14.5f, Height: 6.75f);
if (args.Length == 2 && args[0] == "restart")
{
    var reopened = new SaveStore(args[1]);
    var state = Read(reopened, a);
    Check(state.OrderLimit == 65 && state.UnloadingLimit == 80 && state.DailyBudget == 1000 &&
        state.MinimumBalance == long.MaxValue && state.Day == 7 && state.Spent == 1250, "settings and overspent day");
    Check(state.Roster.BuyerHired && !state.Roster.PickerHired && state.Roster.BuyerPaidPeriod == 0 &&
        state.Roster.PickerPaidPeriod == 6, "dismissed worker retains paid period");
    Check(state.Uncertain && state.PickerUncertain && state.Placed.SetEquals(Example().Placed) &&
        state.Invoices.SetEquals(Example().Invoices), "blocked debit and order history");
    Check(SessionHost.Restore(state, (_, _) => false).Snapshot().SupplyReview == 5_000_000_000,
        "unresolved manual order survives restart");
    Check(state.Tickets.SetEquals(Example().Tickets) && state.PickerState.SequenceEqual(Example().PickerState) &&
        state.Racks.SequenceEqual(Example().Racks), "ticket, picker progress, rack keys");
    var defaults = Read(reopened, b);
    Check(defaults.Day == null && defaults.Roster.BuyerPaidPeriod == null && !defaults.Uncertain &&
        defaults.Racks.Count == 0 && defaults.OrderLimit == 0 && !defaults.SupplyPending &&
        defaults.SupplyRevision == 0, "independent slot");
    Check(Read(reopened, next).OrderLimit == 11 && state.UnloadingArea == null && defaults.UnloadingArea == null,
        "independent revision, v2 has no area");
    var expanded = Read(reopened, growth);
    Check(expanded.UnloadingArea == area && expanded.SupplyRevision == state.SupplyRevision &&
        expanded.SupplyPending && expanded.Racks.SequenceEqual(state.Racks), "expanded bounds survive restart");
    Absent(reopened, Key("shop-a", "new world"), SaveRead.Missing);
    return;
}

Check(a == Key("shop-a", "day 7") && a != b && a != next, "key equality");
InvalidKey("", SHA256.HashData(new byte[] { 1 }));
InvalidKey("slot", SHA256.HashData(Array.Empty<byte>()));
InvalidKey("slot", new byte[31]);

var root = Directory.CreateTempSubdirectory("aio-save-test-");
try
{
    string path = Path.Combine(root.FullName, "mod");
    var store = new SaveStore(path);
    Absent(store, a, SaveRead.Missing);
    Check(!Directory.Exists(path), "load does not create files");
    Check(store.Save(a, Example()), "first save");
    string primary = Directory.GetFiles(path, "*.aio").Single();
    string backup = primary + ".bak";
    byte[] original = File.ReadAllBytes(primary);
    Check(Convert.ToHexString(SHA256.HashData(original)) ==
        "7841C66DA45E5D7AF104FA0CAD037D78EA1F70486026299AB8ADA9BB2A385499", "unchanged RC7 v2 fixture");
    Check(File.ReadAllBytes(backup).SequenceEqual(original), "first save has mirror");
    Check(store.Save(b, new ShopState()) && store.Save(next, new ShopState { OrderLimit = 11 }), "other keys");
    var expanded = Example();
    expanded.UnloadingArea = area;
    Check(store.Save(growth, expanded), "save expanded shop");

    using (var process = Process.Start(new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        ArgumentList = { Assembly.GetExecutingAssembly().Location, "restart", path }
    })!)
        Check(process.WaitForExit(30000) && process.ExitCode == 0, "fresh process");
    Console.WriteLine("PASS restart, isolation and rollback");

    var changed = Example();
    changed.OrderLimit = 51;
    Check(store.Save(a, changed), "replace");
    File.WriteAllBytes(primary, Array.Empty<byte>());
    Check(Read(store, a, SaveRead.Recovered).OrderLimit == 51, "mirror tracks latest generation");
    Check(store.Save(a, Example()), "heal recovered primary");
    File.Delete(primary);
    Check(Read(store, a, SaveRead.Recovered).OrderLimit == 65, "missing primary recovered");
    Check(store.Save(a, Example()), "rewrite missing primary");
    Check(Directory.GetFiles(path, "*.tmp").Length == 0, "no leaked staging files");
    Console.WriteLine("PASS atomic replacement and mirror recovery");

    string undo = primary + ".rollback";
    if (OperatingSystem.IsWindows())
    {
        // Windows permits the store to read a locked file but denies replacement.
        foreach (bool damaged in new[] { false, true })
        {
            if (damaged) File.WriteAllText(primary, "broken");
            using (File.Open(primary, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!store.Save(a, changed), "locked first replacement");
            Check(!File.Exists(undo) && File.ReadAllBytes(backup).SequenceEqual(original) &&
                Read(store, a, damaged ? SaveRead.Recovered : SaveRead.Loaded).OrderLimit == 65,
                "a rejected generation never becomes the only good mirror");
            File.WriteAllText(primary, "broken");
            Check(Read(store, a, SaveRead.Recovered).OrderLimit == 65, "old mirror still authoritative");
            File.WriteAllBytes(primary, original);
        }
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!store.Save(a, changed), "locked second replacement");
        Check(!File.Exists(undo) && File.ReadAllBytes(primary).SequenceEqual(original) &&
            File.ReadAllBytes(backup).SequenceEqual(original), "rollback after failed second replacement");
        Console.WriteLine("PASS locked primary, only surviving mirror and rollback on locked mirror");
    }

    Check(store.Save(a, changed), "prepare interrupted generation");
    byte[] candidate = File.ReadAllBytes(primary);
    File.WriteAllBytes(undo, original);
    File.WriteAllBytes(backup, original);
    Check(Read(new SaveStore(path), a, SaveRead.Recovered).OrderLimit == 65,
        "interruption between the two replacements");
    File.WriteAllBytes(backup, candidate);
    Check(Read(new SaveStore(path), a, SaveRead.Recovered).OrderLimit == 65,
        "interruption before commit after both replacements");
    File.WriteAllText(primary, "broken");
    Check(Read(new SaveStore(path), a, SaveRead.Recovered).OrderLimit == 65,
        "damage during interrupted commit cannot expose a rejected mirror");
    File.WriteAllText(undo, "Absent:" + Path.GetFileNameWithoutExtension(primary));
    Absent(new SaveStore(path), a, SaveRead.Missing);
    File.WriteAllText(undo, "Absent:" + new string('x', 64));
    Absent(new SaveStore(path), a, SaveRead.Invalid);
    File.WriteAllBytes(undo, original);
    Check(store.Save(a, Example()) && !File.Exists(undo) && Read(store, a).OrderLimit == 65 &&
        File.ReadAllBytes(backup).SequenceEqual(original), "successful retry removes undo");
    File.WriteAllBytes(undo, Array.Empty<byte>());
    Absent(store, a, SaveRead.Invalid);
    Check(!store.Save(a, changed), "corrupt undo cannot authorize partial commit");
    File.Delete(undo);
    Console.WriteLine("PASS interruption after either replacement, damaged undo, retry");

    // v1 ended at the rack list and had four flag bits. Simulate a shop
    // with an active buyer, no payment block and no supply provenance.
    const int flags = 8 + 64 + 4 + 4 + 8 + 8;
    static void Sign(byte[] data) => SHA256.HashData(data.AsSpan(0, data.Length - 32), data.AsSpan(data.Length - 32));
    var legacy = original[..^8];
    BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(4), 1);
    legacy[flags] = 1;
    Sign(legacy);
    void CheckLegacy(SaveRead expected)
    {
        var saved = Read(store, a, expected);
        var restored = SessionHost.Restore(saved, (_, _) => throw new Exception("replayed legacy hire"));
        Check(restored.Snapshot().SupplyReview > 0 && !restored.Snapshot().PaymentBlocked &&
            saved.Roster.BuyerHired && saved.Roster.BuyerPaidPeriod == 0 && saved.DailyBudget == 1000 &&
            saved.Invoices.SetEquals(Example().Invoices) && saved.Racks.SequenceEqual(Example().Racks) &&
            saved.UnloadingArea == null,
            "v1 requires an initial supply check without inventing a blocked payment");
    }
    File.WriteAllBytes(undo, legacy);
    CheckLegacy(SaveRead.Recovered);
    File.Delete(undo);
    File.WriteAllBytes(backup, legacy);
    File.Delete(primary);
    CheckLegacy(SaveRead.Recovered);
    File.WriteAllBytes(primary, legacy);
    CheckLegacy(SaveRead.Loaded);
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!store.Save(a, changed), "locked mirror denies migration");
        Check(File.ReadAllBytes(primary).SequenceEqual(legacy) && File.ReadAllBytes(backup).SequenceEqual(legacy) &&
            !File.Exists(undo), "failed migration leaves v1 byte-for-byte intact");
    }
    var migrated = SessionHost.Restore(Read(store, a), (_, _) => false);
    Check(migrated.Roster.TryCompleteSupply(migrated.Snapshot().SupplyReview), "verify old shop");
    var reviewed = new ShopState();
    migrated.Capture(reviewed);
    Check(store.Save(a, reviewed), "upgrade after review");
    var current = Read(store, a);
    Check(!current.SupplyPending && current.SupplyRevision == reviewed.SupplyRevision &&
        current.SupplyRevision > 0 && BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(primary).AsSpan(4)) == 2 &&
        File.ReadAllBytes(primary).SequenceEqual(File.ReadAllBytes(backup)), "no repeated initial review on v2");
    Check(store.Save(a, Example()), "restore original fixture");
    Console.WriteLine("PASS v1 primary, mirror, rollback, denied migration, initial review and clean v2 reload");

    if (OperatingSystem.IsWindows())
    {
        using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!store.Save(a, expanded), "locked mirror denies v3 migration");
        Check(File.ReadAllBytes(primary).SequenceEqual(original) && File.ReadAllBytes(backup).SequenceEqual(original)
            && !File.Exists(undo), "failed migration leaves v2 intact");
    }
    Check(store.Save(a, expanded), "upgrade after expansion");
    var v3 = File.ReadAllBytes(primary);
    Check(BinaryPrimitives.ReadInt32LittleEndian(v3.AsSpan(4)) == 3 && v3.Length == original.Length + 16 &&
        v3.AsSpan(8, original.Length - 40).SequenceEqual(original.AsSpan(8, original.Length - 40)) &&
        File.ReadAllBytes(backup).SequenceEqual(v3), "all v2 fields intact, only four new floats");
    File.WriteAllBytes(undo, original);
    Check(Read(store, a, SaveRead.Recovered).UnloadingArea == null, "interrupted v3 upgrade restores v2");
    File.Delete(undo);
    File.WriteAllBytes(primary, v3[..^1]);
    Check(Read(store, a, SaveRead.Recovered).UnloadingArea == area, "v3 mirror after torn write");
    File.WriteAllBytes(undo, v3);
    File.WriteAllBytes(backup, original);
    Check(Read(store, a, SaveRead.Recovered).UnloadingArea == area, "v3 undo precedes older mirror");
    Check(store.Save(a, expanded) && !File.Exists(undo), "retry from v3 undo");
    expanded.UnloadingArea = (4096, -4096, 0.1f, 128);
    Check(store.Save(a, expanded) && Read(store, a).UnloadingArea == expanded.UnloadingArea, "inclusive bounds");
    Check(store.Save(a, Example()) && File.ReadAllBytes(primary).SequenceEqual(original), "plain checkpoint is v2");
    Console.WriteLine("PASS v3 expansion, v2 byte compatibility, locked mirror, interruption, rollback and bounds");

    foreach (var invalid in new ShopState[]
    {
        new() { OrderLimit = -1 }, new() { UnloadingLimit = -1 }, new() { DailyBudget = -1 },
        new() { MinimumBalance = -1 }, new() { Day = -1 }, new() { Spent = 1 },
        new() { SupplyRevision = -1 }, new() { SupplyPending = true },
        new() { Day = 0, Spent = -1 }, new() { Placed = { " " } },
        new() { Invoices = { new string('я', 129) } }, new() { PickerState = new byte[1024 * 1024 + 1] },
        new() { Racks = { ("a", "a") } }, new() { Racks = { ("a", "b"), ("c", "a") } },
        new() { Tickets = { (1, 2, float.NaN) } }
    })
        Check(!store.Save(a, invalid), "invalid state rejected");
    Check(original.SequenceEqual(File.ReadAllBytes(primary)) && original.SequenceEqual(File.ReadAllBytes(backup)),
        "validation leaves both files intact");
    using (File.Open(primary, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Absent(store, a, SaveRead.Unavailable);
        Check(!store.Save(a, changed), "exclusive lock blocks saves");
    }
    var wrongDirectory = new SaveStore(primary);
    Absent(wrongDirectory, a, SaveRead.Unavailable);
    Check(!wrongDirectory.Save(a, changed), "file in place of directory");
    File.Delete(backup);
    Directory.CreateDirectory(backup);
    Check(!store.Save(a, changed) && File.ReadAllBytes(primary).SequenceEqual(original),
        "failed mirror does not overwrite primary");
    Check(Directory.GetFiles(path, "*.tmp").Length == 0, "failed publish cleans staging files");
    Directory.Delete(backup);
    File.WriteAllBytes(backup, original);
    Console.WriteLine("PASS invalid input and unavailable storage");

    void Reject(byte[] bytes, SaveRead reason)
    {
        File.WriteAllBytes(primary, bytes);
        Absent(store, a, reason);
        Check(!store.Save(a, changed) && File.ReadAllBytes(primary).SequenceEqual(bytes), "protect " + reason);
    }

    // Unknown schemas stay read-only even if an older mirror looks valid.
    var newer = original.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(newer.AsSpan(4), 4);
    SHA256.HashData(newer.AsSpan(0, newer.Length - 32), newer.AsSpan(newer.Length - 32));
    foreach (string target in new[] { backup, undo })
    {
        File.WriteAllBytes(target, newer);
        Absent(store, a, SaveRead.Unsupported);
        Check(!store.Save(a, changed) && File.ReadAllBytes(target).SequenceEqual(newer) &&
            File.ReadAllBytes(primary).SequenceEqual(original), "unknown mirror or undo blocks old writer");
        File.Delete(target);
    }
    File.WriteAllBytes(backup, newer[..8]);
    Absent(store, a, SaveRead.Unsupported);
    Check(!store.Save(a, changed), "unknown header takes priority over old format limits");
    File.WriteAllBytes(backup, original);
    Reject(newer, SaveRead.Unsupported);
    File.Delete(backup);
    File.WriteAllBytes(primary, original);
    for (int field = 0; field < 4; field++)
    {
        float[] outside = field < 2 ? [-4096.5f, 4096.5f] : [-1, 0, 0.0999f, 128.01f];
        foreach (var value in outside.Concat(new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity }))
        {
            var invalid = v3.ToArray();
            BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(invalid.Length - 48 + field * 4), value);
            Sign(invalid);
            var bounds = new[] { area.X, area.Z, area.Width, area.Height };
            bounds[field] = value;
            expanded.UnloadingArea = (bounds[0], bounds[1], bounds[2], bounds[3]);
            Check(!store.Save(a, expanded) && File.ReadAllBytes(primary).SequenceEqual(original),
                "invalid expansion blocked before publication");
            Reject(invalid, SaveRead.Invalid);
            File.WriteAllBytes(primary, original);
        }
    }
    foreach (var malformed in new[] { v3[..^1], v3[..^16], v3.Append((byte)0).ToArray() })
    {
        Sign(malformed);
        Reject(malformed, SaveRead.Invalid);
    }
    var wrongVersion = v3.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(wrongVersion.AsSpan(4), 2);
    Sign(wrongVersion);
    Reject(wrongVersion, SaveRead.Invalid);
    Console.WriteLine("PASS invalid v3 coordinates, dimensions, nonfinite values, short and extra fields");
    Reject(Array.Empty<byte>(), SaveRead.Invalid);
    Reject(original[..^1], SaveRead.Invalid);
    Reject(new byte[8 * 1024 * 1024 + 9], SaveRead.Invalid);
    foreach (long invalid in new[] { -1L, 0L })
    {
        var malformed = original.ToArray();
        BinaryPrimitives.WriteInt64LittleEndian(malformed.AsSpan(malformed.Length - 40), invalid);
        Sign(malformed);
        Reject(malformed, SaveRead.Invalid);
    }
    var invalidLegacy = legacy.ToArray();
    invalidLegacy[flags] |= 16;
    Sign(invalidLegacy);
    Reject(invalidLegacy, SaveRead.Invalid);
    var noRevision = legacy.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(noRevision.AsSpan(4), 2);
    Sign(noRevision);
    Reject(noRevision, SaveRead.Invalid);
    var corrupt = original.ToArray();
    corrupt[^33] ^= 1;
    Reject(corrupt, SaveRead.Invalid);
    // A correct checksum still does not permit invalid state or extra fields.
    var invalidBudget = original.ToArray();
    BinaryPrimitives.WriteInt64LittleEndian(invalidBudget.AsSpan(8 + 64 + 8), -1);
    SHA256.HashData(invalidBudget.AsSpan(0, invalidBudget.Length - 32), invalidBudget.AsSpan(invalidBudget.Length - 32));
    Reject(invalidBudget, SaveRead.Invalid);
    var junk = original.Append((byte)1).ToArray();
    SHA256.HashData(junk.AsSpan(0, junk.Length - 32), junk.AsSpan(junk.Length - 32));
    Reject(junk, SaveRead.Invalid);
    foreach (string foreign in Directory.GetFiles(path, "*.aio").Where(file => file != primary))
        Reject(File.ReadAllBytes(foreign), SaveRead.Invalid);
    File.WriteAllBytes(backup, corrupt);
    Absent(store, a, SaveRead.Invalid);
    Check(Read(store, b).OrderLimit == 0 && Read(store, next).OrderLimit == 11, "other slots still valid");
    Console.WriteLine("PASS foreign, damaged, empty, oversized, malformed and future snapshots");
    PurchaseHistory.Run(Path.Combine(root.FullName, "history"), a);
}
finally { root.Delete(true); }
