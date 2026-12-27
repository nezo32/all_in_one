using System;
using System.Collections.Generic;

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
        if (count <= 0 || sideMm <= 0 || sideMm > int.MaxValue / MaxCells - AisleMm ||
            columns <= 0 || rows <= 0 ||
            count > MaxCells || (long)columns * rows < count) return null;

        // Budget actual probes, not whole rows. A wide obstructed first row
        // must not hide usable ground one step away from the marker.
        int stride = sideMm + AisleMm;
        var result = new Landing[count];
        int found = 0, probes = 0;
        foreach (var (x, z) in Outwards(columns, rows))
        {
            var point = inspect(Offset(x) * sideMm, Offset(z) * stride);
            if (point != null)
            {
                result[found++] = point.Value;
                if (found == count) return result;
            }
            if (++probes == MaxCells) break;
        }
        return null;
    }

    private static IEnumerable<(int X, int Z)> Outwards(int columns, int rows)
    {
        // Extend the rectangle by one column and one row at a time, visiting
        // their shared corner only once. Offset alternates the expansion side.
        for (int edge = 0; edge < Math.Max(columns, rows); ++edge)
        {
            if (edge < columns)
                for (int z = 0; z < Math.Min(edge, rows); ++z) yield return (edge, z);
            if (edge < rows)
                for (int x = 0; x <= edge && x < columns; ++x) yield return (x, edge);
        }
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
