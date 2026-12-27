using System;
using System.Collections.Generic;

namespace AllInOne.Core.Logistics;

/// <summary>One box per place. Local origin is the lower rear left corner, front is +Z.</summary>
public sealed class LargeRack
{
    private readonly int levels, cellWidth, cellHeight;
    private readonly Dictionary<int, int> labels = new();
    private readonly Dictionary<int, string> boxes = new();
    private readonly HashSet<string> boxIds = new(StringComparer.Ordinal);

    public int RackId { get; }
    public int WidthMm { get; }
    public int HeightMm { get; }
    public int DepthMm { get; }
    public int ApproachZMm { get; }
    public int Capacity { get; }
    public int FreePlaces => Capacity - boxes.Count;

    /// <summary>Use stock cell dimensions and extend horizontally, keeping all levels accessible.</summary>
    public LargeRack(int rackId, int stockColumns, int extraColumns, int levels,
        int cellWidthMm, int cellHeightMm, int depthMm, int approachDistanceMm)
    {
        if (rackId <= 0) throw new ArgumentOutOfRangeException(nameof(rackId));
        if (stockColumns <= 0) throw new ArgumentOutOfRangeException(nameof(stockColumns));
        if (extraColumns <= 0) throw new ArgumentOutOfRangeException(nameof(extraColumns));
        if (levels <= 0) throw new ArgumentOutOfRangeException(nameof(levels));
        if (cellWidthMm <= 0) throw new ArgumentOutOfRangeException(nameof(cellWidthMm));
        if (cellHeightMm <= 0) throw new ArgumentOutOfRangeException(nameof(cellHeightMm));
        if (depthMm <= 0) throw new ArgumentOutOfRangeException(nameof(depthMm));
        if (approachDistanceMm <= 0) throw new ArgumentOutOfRangeException(nameof(approachDistanceMm));
        RackId = rackId;
        this.levels = levels;
        cellWidth = cellWidthMm;
        cellHeight = cellHeightMm;
        DepthMm = depthMm;
        checked
        {
            int columns = stockColumns + extraColumns;
            Capacity = columns * levels;
            WidthMm = columns * cellWidth;
            HeightMm = levels * cellHeight;
            ApproachZMm = depthMm + approachDistanceMm;
        }
    }

    // The replicated key is (RackId, index). Column-major indices stay stable as width grows.
    public (double X, double Y, double Z) CenterMm(int index)
    {
        ValidateIndex(index);
        return ((index / levels + 0.5) * cellWidth, (index % levels + 0.5) * cellHeight, DepthMm / 2.0);
    }

    public int? ProductAt(int index)
    {
        ValidateIndex(index);
        return labels.TryGetValue(index, out int productId) ? productId : null;
    }

    public string? BoxAt(int index)
    {
        ValidateIndex(index);
        return boxes.TryGetValue(index, out string? uid) ? uid : null;
    }

    public bool TryLabel(int index, int? productId)
    {
        ValidateIndex(index);
        if (productId < 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (boxes.ContainsKey(index)) return false;
        if (productId.HasValue) labels[index] = productId.Value;
        else labels.Remove(index);
        return true;
    }

    /// <summary>Target capacity for the buyer includes occupied places.</summary>
    public int PlacesFor(int productId)
    {
        if (productId < 0) throw new ArgumentOutOfRangeException(nameof(productId));
        int count = 0;
        foreach (int label in labels.Values)
            if (label == productId) count++;
        return count;
    }

    public bool TryStore(int index, int productId, string boxUid)
    {
        if (productId < 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (string.IsNullOrWhiteSpace(boxUid)) throw new ArgumentException(nameof(boxUid));
        if (ProductAt(index) != productId || boxes.ContainsKey(index) || !boxIds.Add(boxUid)) return false;
        boxes.Add(index, boxUid);
        return true;
    }

    public bool TryTake(int index, string boxUid)
    {
        if (string.IsNullOrWhiteSpace(boxUid)) throw new ArgumentException(nameof(boxUid));
        if (BoxAt(index) != boxUid) return false;
        boxes.Remove(index);
        boxIds.Remove(boxUid);
        return true;
    }

    private void ValidateIndex(int index)
    {
        if ((uint)index >= Capacity) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
