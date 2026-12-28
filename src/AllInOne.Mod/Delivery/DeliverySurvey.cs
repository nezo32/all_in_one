using System;
using System.Collections.Generic;

namespace AllInOne.Mod.Delivery;

internal readonly record struct Landing(float X, float Y, float Z);

internal static class DeliverySurvey
{
    // The physics and NavMesh queries run on the game thread. Bound the work even
    // for malformed scene extents. No game objects are changed by surveying.
    public const int MaxCells = 4096;
    public const int AisleMm = 900;

    public static Landing[]? Plan(int count, int sideMm, int columns, int rows,
        Func<int, int, Landing?> inspect) => Plan(count, sideMm, columns, rows, inspect, out _, out _);

    public static Landing[]? Plan(int count, int sideMm, int columns, int rows,
        Func<int, int, Landing?> inspect, out int probes, out int best,
        Func<Landing[], bool>? accessible = null, (int X, int Z) prior = default,
        (int X, int Z)[]? retryShifts = null, int budget = MaxCells)
    {
        probes = best = 0;
        budget = Math.Min(MaxCells, budget);
        if (count <= 0 || count > budget || sideMm <= 0 || sideMm > int.MaxValue / MaxCells - AisleMm ||
            columns <= 0 || rows <= 0 ||
            count > MaxCells || (long)columns * rows < count) return null;

        // Budget actual probes, not whole rows. A wide obstructed first row
        // must not hide usable ground one step away from the marker.
        int stride = sideMm + AisleMm;
        var result = new Landing[count];
        // A marker near a kerb can put the whole grid astride the only usable
        // strip. Try half cells, then quarter rows under the same budget.
        // A row includes the aisle, so its phase matters even on a wide lot.
        // Keep grids independent so boxes and aisles cannot overlap.
        for (int phase = -1; phase < 8; ++phase)
        {
            int dx = phase < 0 ? prior.X : (phase & 1) != 0 ? sideMm / 2 : 0;
            int dz = phase < 0 ? prior.Z :
                (phase / 2) switch { 1 => stride / 2, 2 => stride / 4, 3 => -stride / 4, _ => 0 };
            if (phase >= 0 && (dx, dz) == prior) continue;
            // Retry only the first full grid that seals a route. Each
            // alternative starts from scratch under the original budget.
            var shifts = retryShifts;
            for (int attempt = 0; attempt <= (shifts?.Length ?? 0); ++attempt)
            {
                var shift = attempt == 0 ? default : shifts![attempt - 1];
                int found = 0;
                foreach (var (x, z) in Outwards(columns, rows))
                {
                    if (probes == budget) return null;
                    ++probes;
                    var point = inspect(Offset(x) * sideMm + dx + shift.X, Offset(z) * stride + dz + shift.Z);
                    if (point == null) continue;
                    result[found++] = point.Value;
                    best = Math.Max(best, found);
                    if (found == count) break;
                }
                if (found < count)
                {
                    if (attempt == 0) break;
                    continue;
                }
                if (accessible == null || accessible(result)) return result;
                retryShifts = null;
            }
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

    public bool Expects(int product, int pack, int size) =>
        products.TryGetValue(product, out var line) && line.Remaining > 0 &&
        line.Pack == pack && line.Size == size;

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
