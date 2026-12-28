using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;

internal static class PurchaseHistory
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static ShopState Shop() => new() { Roster = new RosterSnapshot(true, false, null, null) };

    private static Buyer BuyerFor(SessionHost host)
    {
        var stock = new EmployeeStock();
        stock.Set(new ProductStock(1, 1, 5, 100));
        return new Buyer(host.Roster, stock);
    }

    private static bool Unexpected() => throw new Exception("External action before reserving history");

    public static void Run(string directory, SaveKey key)
    {
        var store = new SaveStore(directory);
        SessionHost Reload(ShopState state)
        {
            Check(store.Save(key, state), "Could not save purchase history");
            Check(store.Load(key, out var loaded) == SaveRead.Loaded && loaded != null &&
                loaded.Placed.SetEquals(state.Placed) && loaded.Invoices.SetEquals(state.Invoices) &&
                loaded.Spent == state.Spent && loaded.UnloadingArea == state.UnloadingArea,
                "History or expansion changed on disk");
            return SessionHost.Restore(loaded, (_, _) => true);
        }

        void LastOrder(ShopState state)
        {
            var host = Reload(state);
            var ledger = host.Roster.Ledger;
            var buyer = BuyerFor(host);
            string id = new string('a', 32);
            Check(!ledger.HistoryFull && !buyer.TryPurchase(id, 5, 200, 200, 0, _ => false),
                "Preview filled history");
            Check(buyer.TryPurchase(id, 5, 200, 200, 0, order =>
                ledger.TryCharge(() => true, () => true, order.OrderId)), "Last valid purchase refused");
            Check(ledger.HistoryFull && buyer.SpentToday == 100, "Missing purchase or full-history notice");
            host.Capture(state);
            Check(state.Placed.Contains(id) && state.Invoices.Contains(id), "Lost last order or invoice");
            Blocked(state);
        }

        void Blocked(ShopState state)
        {
            var host = Reload(state);
            var ledger = host.Roster.Ledger;
            Check(ledger.HistoryFull && !BuyerFor(host).TryPurchase("new", 5, 200, 200, 0, _ => Unexpected()),
                "Paid without space for history");
            Check(!ledger.TryCharge(Unexpected, Unexpected, "new") && !ledger.Uncertain,
                "Invoice overflow tainted the shop");
            Check(ledger.TryCharge(() => true, () => true), "Full purchase history blocked payroll");
            int orders = state.Placed.Count, invoices = state.Invoices.Count;
            long spent = state.Spent;
            host.Capture(state);
            Check(state.Placed.Count == orders && state.Invoices.Count == invoices && state.Spent == spent,
                "Declined purchase mutated financial history");
            Check(Reload(state).Roster.Ledger.HistoryFull, "Capacity changed on reload");
        }

        var byCount = Shop();
        for (int i = 0; i < 65535; ++i)
        {
            byCount.Placed.Add(i.ToString("x32"));
            byCount.Invoices.Add(i.ToString("x32"));
        }
        LastOrder(byCount);
        byCount.Placed.Clear();
        Blocked(byCount);
        Console.WriteLine("PASS order and invoice 65536 persist, 65537 blocked before delivery, payroll still works");

        // 254 ASCII bytes plus a two-byte length. Leave exactly two 32-byte IDs and their lengths.
        var bySize = Shop();
        for (int i = 0; i < 20479; ++i) bySize.Invoices.Add(i.ToString("x254"));
        bySize.Invoices.Add(new string('я', 93));
        bySize.PickerState = new byte[1024 * 1024];
        for (int i = 0; i < 65536; ++i) bySize.Tickets.Add((i, 1, 1));
        for (int i = 0; i < 512; ++i) bySize.Racks.Add(((2 * i).ToString("x256"), (2 * i + 1).ToString("x256")));
        LastOrder(bySize);

        // Exactly 8 MiB in v1: 169 bytes of framing and 32767 * 256 + 87 bytes of invoices.
        var legacy = Shop();
        for (int i = 0; i < 32767; ++i) legacy.Invoices.Add(i.ToString("x254"));
        legacy.Invoices.Add(new string('b', 85));
        Blocked(legacy);
        legacy.Invoices.Add("x");
        Check(!store.Save(key, legacy), "v2 must not use the v3 allowance");
        legacy.Invoices.Remove("x");
        string primary = Directory.GetFiles(directory, "*.aio").Single();
        var v1 = File.ReadAllBytes(primary)[..^8];
        Check(v1.Length == 8 * 1024 * 1024, "full v2 minus supply revision");
        BinaryPrimitives.WriteInt32LittleEndian(v1.AsSpan(4), 1);
        SHA256.HashData(v1.AsSpan(0, v1.Length - 32), v1.AsSpan(v1.Length - 32));
        File.WriteAllBytes(primary, v1);
        Check(store.Load(key, out var migrated) == SaveRead.Loaded && migrated!.UnloadingArea == null &&
            migrated.SupplyPending && migrated.Invoices.SetEquals(legacy.Invoices), "maximum v1 read");
        migrated!.UnloadingArea = (-4096, 4096, 128, 0.1f);
        Check(store.Save(key, migrated) && new FileInfo(primary).Length == v1.Length + 24 &&
            store.Load(key, out var upgraded) == SaveRead.Loaded && upgraded!.SupplyPending &&
            upgraded.UnloadingArea == migrated.UnloadingArea && upgraded.Invoices.SetEquals(legacy.Invoices),
            "direct v1 to v3 upgrade retains all history and the initial review");
        legacy.UnloadingArea = migrated.UnloadingArea;
        Blocked(legacy);
        legacy.Invoices.Add("x");
        Check(!store.Save(key, legacy) && store.Load(key, out var full) == SaveRead.Loaded &&
            full!.UnloadingArea == legacy.UnloadingArea && full.Invoices.Count == 32768,
            "v3 overrun must preserve the full checkpoint");
        var fresh = SessionHost.Restore(Shop(), (_, _) => true);
        foreach (var id in new[] { new string('я', 129), "\ud800" })
        {
            Check(!BuyerFor(fresh).TryPurchase(id, 5, 200, 200, 0, _ => Unexpected()) &&
                !fresh.Roster.Ledger.TryCharge(Unexpected, Unexpected, id), "Invalid UTF-8 history ID");
        }
        Console.WriteLine("PASS shared byte budget, full picker and rack data, exact v1/v2/v3 limits and invalid IDs");
    }
}
