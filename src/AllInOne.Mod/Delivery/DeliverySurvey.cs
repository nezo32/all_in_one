using System;
using System.Collections.Generic;
using AllInOne.Core.Logistics;

namespace AllInOne.Mod.Delivery;

internal readonly record struct Landing(float X, float Y, float Z);

internal static class DeliverySurvey
{
    // The physics and NavMesh queries run on the game thread. Bound the work even
    // for malformed scene extents. No game objects are changed by surveying.
    private const int MaxCells = 4096;
    public const int AisleMm = 900;

    public static Landing[]? Plan(int count, int sideMm, int columns, int rows,
        Func<int, int, Landing?> inspect)
    {
        if (count <= 0 || sideMm <= 0 || columns <= 0 || rows <= 0 ||
            count > MaxCells || (long)columns * rows < count) return null;
        columns = Math.Min(columns, MaxCells);
        rows = Math.Min(rows, MaxCells / columns);
        if (count > columns * rows) return null;

        // Survey outwards from the game's delivery marker. Each row includes
        // its own clear strip so a restocker can stand next to every box.
        int stride = checked(sideMm + AisleMm);
        var grid = new DeliveryGrid(columns, 1, rows, sideMm, stride, 0);
        var blocked = new List<Footprint>();
        var landings = new Landing[columns * rows];
        int found = 0;
        for (int index = 0; index < landings.Length; ++index)
        {
            int x = index % columns, z = index / columns;
            var point = inspect(Offset(x) * sideMm, Offset(z) * stride);
            if (point == null)
                blocked.Add(new Footprint(x * sideMm, z * stride, sideMm, stride));
            else
            {
                landings[index] = point.Value;
                if (++found == count) break;
            }
        }
        if (found < count) return null;
        var plan = grid.Plan(count, blocked);
        if (plan == null) return null;
        var result = new Landing[count];
        int cursor = 0;
        foreach (var cell in plan.Positions)
            result[cursor++] = landings[cell.Z / stride * columns + cell.X / sideMm];
        return result;
    }

    // 0, +1, -1, +2, -2, ...
    private static int Offset(int index) => (index & 1) == 0 ? -index / 2 : (index + 1) / 2;
}

internal sealed class DeliveryManifest
{
    private readonly HashSet<int> known = new();
    private readonly Dictionary<int, (int Remaining, int Pack, int Size)> products = new();
    public int Total { get; private set; }
    public int Placed { get; private set; }

    public void Existing(int uid) => known.Add(uid);

    public bool Add(int product, int count, int pack, int size)
    {
        if (count <= 0 || pack <= 0 || count > int.MaxValue - Total) return false;
        if (products.TryGetValue(product, out var old) && (old.Pack != pack || old.Size != size))
            return false;
        products[product] = (old.Remaining + count, pack, size);
        Total += count;
        return true;
    }

    public bool Claim(int uid, int product, int pack, int size, int view, int rackSlot)
    {
        // Passing an existing view or rack slot means restoration or
        // materialization, not the default fresh spawn for a purchase.
        if (view != -1 || rackSlot != -1 || !products.TryGetValue(product, out var line) ||
            line.Remaining == 0 || line.Pack != pack || line.Size != size || !known.Add(uid)) return false;
        products[product] = (line.Remaining - 1, pack, size);
        ++Placed;
        return true;
    }
}
