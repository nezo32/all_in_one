using System;
using System.Collections.Generic;

namespace AllInOne.Core.Logistics;

/// <summary>Local X/Z footprint in millimetres. X and Z are the minimum corner.</summary>
public readonly struct Footprint
{
    public int X { get; }
    public int Z { get; }
    public int Width { get; }
    public int Depth { get; }
    public double CenterX => X + Width / 2.0;
    public double CenterZ => Z + Depth / 2.0;

    public Footprint(int x, int z, int width, int depth)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (depth <= 0) throw new ArgumentOutOfRangeException(nameof(depth));
        X = x;
        Z = z;
        Width = width;
        Depth = depth;
    }
}

/// <summary>
/// Size each cell for the largest incoming box. Survey accessible ground out to surveyedRows
/// before ordering, and include old boxes, obstacles and reserved paths in the blocked set.
/// </summary>
public sealed class DeliveryGrid
{
    private readonly int columns, initialRows, surveyedRows, width, depth, gap;
    private readonly int strideX, strideZ;

    public DeliveryGrid(int columns, int initialRows, int surveyedRows,
        int boxWidthMm, int boxDepthMm, int gapMm)
    {
        if (columns <= 0) throw new ArgumentOutOfRangeException(nameof(columns));
        if (initialRows <= 0) throw new ArgumentOutOfRangeException(nameof(initialRows));
        if (surveyedRows < initialRows) throw new ArgumentOutOfRangeException(nameof(surveyedRows));
        if (boxWidthMm <= 0) throw new ArgumentOutOfRangeException(nameof(boxWidthMm));
        if (boxDepthMm <= 0) throw new ArgumentOutOfRangeException(nameof(boxDepthMm));
        if (gapMm < 0) throw new ArgumentOutOfRangeException(nameof(gapMm));
        this.columns = columns;
        this.initialRows = initialRows;
        this.surveyedRows = surveyedRows;
        width = boxWidthMm;
        depth = boxDepthMm;
        gap = gapMm;
        checked
        {
            strideX = width + gap;
            strideZ = depth + gap;
            _ = columns * strideX;
            _ = surveyedRows * strideZ;
        }
    }

    /// <summary>Return a complete, repeatable plan or null. Never alter the supplied scene.</summary>
    public DeliveryPlan? Plan(int boxCount, IEnumerable<Footprint> blocked)
    {
        if (boxCount <= 0) throw new ArgumentOutOfRangeException(nameof(boxCount));
        if (blocked == null) throw new ArgumentNullException(nameof(blocked));
        long capacity = (long)columns * surveyedRows;
        if (boxCount > capacity) return null;

        // Only recompute the free columns where an obstacle starts or ends. Even a long
        // barrier spanning the whole survey contributes just two events.
        var events = new List<(int Row, int Left, int Right, int Delta)>();
        foreach (var item in blocked)
        {
            if (item.Width <= 0 || item.Depth <= 0) throw new ArgumentException(nameof(blocked));
            int left = Math.Max(0, item.X / strideX);
            int top = Math.Max(0, item.Z / strideZ);
            int right = EndCell(item.X, item.Width, strideX, columns);
            int bottom = EndCell(item.Z, item.Depth, strideZ, surveyedRows);
            if (left >= right || top >= bottom) continue;
            events.Add((top, left, right, 1));
            events.Add((bottom, left, right, -1));
        }
        events.Sort();
        events.Add((surveyedRows, 0, 0, 0));
        var edges = new SortedDictionary<int, int>();
        var bands = new List<(int Row, int Count, List<(int Left, int Right)> Spans)>();
        int start = 0;
        int remaining = boxCount;
        foreach (var change in events)
        {
            if (change.Row > start)
            {
                var spans = FreeColumns(edges, out int perRow);
                if (perRow > 0)
                {
                    int take = (int)Math.Min((long)(change.Row - start) * perRow, remaining);
                    bands.Add((start, take, spans));
                    remaining -= take;
                    if (remaining == 0)
                    {
                        int rows = start + (take - 1) / perRow + 1;
                        return new DeliveryPlan(boxCount, Math.Max(initialRows, rows), Positions(bands));
                    }
                }
                start = change.Row;
            }
            Adjust(change.Left, change.Delta);
            Adjust(change.Right, -change.Delta);
        }
        return null;

        void Adjust(int column, int delta)
        {
            edges.TryGetValue(column, out int value);
            if (value + delta == 0) edges.Remove(column);
            else edges[column] = value + delta;
        }
    }

    private List<(int Left, int Right)> FreeColumns(SortedDictionary<int, int> edges, out int count)
    {
        var spans = new List<(int Left, int Right)>();
        int previous = 0, coverage = 0;
        count = 0;
        foreach (var edge in edges)
        {
            if (coverage == 0 && previous < edge.Key)
            {
                spans.Add((previous, edge.Key));
                count += edge.Key - previous;
            }
            coverage += edge.Value;
            previous = edge.Key;
        }
        if (previous < columns)
        {
            spans.Add((previous, columns));
            count += columns - previous;
        }
        return spans;
    }

    private int EndCell(int start, int size, int stride, int limit)
    {
        long edge = (long)start + size + gap;
        return (int)Math.Min(limit, (Math.Max(0, edge) + stride - 1) / stride);
    }

    private IEnumerable<Footprint> Positions(
        List<(int Row, int Count, List<(int Left, int Right)> Spans)> bands)
    {
        foreach (var band in bands)
        {
            int remaining = band.Count;
            for (int row = band.Row; remaining > 0; row++)
            foreach (var span in band.Spans)
            for (int column = span.Left; column < span.Right && remaining > 0; column++)
            {
                yield return new Footprint(column * strideX, row * strideZ, width, depth);
                remaining--;
            }
        }
    }
}

public sealed class DeliveryPlan
{
    public int BoxCount { get; }
    public int Rows { get; }
    public IEnumerable<Footprint> Positions { get; }

    internal DeliveryPlan(int boxCount, int rows, IEnumerable<Footprint> positions)
    {
        BoxCount = boxCount;
        Rows = rows;
        Positions = positions;
    }
}
