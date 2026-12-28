extern alias unity;

using System;
using unity::UnityEngine;

namespace AllInOne.Mod.Delivery;

internal sealed partial class StreetSurvey
{
    private DeliveryArea? search;
    private int pickupCount = int.MaxValue;
    private DeliveryArea before;
    private DeliveryArea? proposed;

    private bool Inside(Vector3 point)
    {
        if (search is not { } limit) return street.IsWithinRestockableArea(point);
        var p = street.transform.InverseTransformPoint(point);
        return p.x >= limit.X && p.x <= limit.Right && p.z >= limit.Z && p.z <= limit.Front;
    }

    private Landing[]? Expand(StreetBoundary boundary, int count, int width, (int X, int Z) prior,
        ref int probes, ref int best, out string? failure)
    {
        failure = "unverified street boundary";
        before = StreetBoundary.Read(street);
        if (!StreetBoundary.Calibrated(street, before)) return null;
        // Only enlarge a horizontal plane. A tilted projection would depend
        // on the height of each pivot and on the post-physics resting height.
        var frame = street.transform;
        var up = frame.InverseTransformPoint(origin + Vector3.up) - frame.InverseTransformPoint(origin);
        if (!float.IsFinite(up.sqrMagnitude) || MathF.Abs(up.x) + MathF.Abs(up.z) > .0001f) return null;
        const float pad = .01f;
        const float extra = StreetBoundary.MaxGrowth - 2 * pad;
        var basis = boundary.Baseline(street);
        search = new DeliveryArea(basis.X - extra, basis.Z - extra,
            basis.Width + 2 * extra, basis.Height + 2 * extra);

        // A loose UID can precede physics and street registration. Outside
        // inventory is an obstacle, never a newly inferred delivery.
        pickupCount = occupied.Count;
        foreach (var data in outsideInventory)
        {
            if (!OccupyInventory(data, out var reason)) { failure = reason; return null; }
        }
        failure = "no safe extension";
        int budget = DeliverySurvey.MaxCells - probes;
        var result = DeliverySurvey.Plan(count, width, budget, budget, Inspect,
            out int tested, out int found, Accessible, prior,
            RetryShifts(width, before.Width, before.Height, prior, prior), budget);
        probes += tested;
        best = Math.Max(best, found);
        if (result == null) return null;

        // Bound only the verified load and the current street, never the
        // search rectangle. Pad new edges for Rect's exclusive upper bound.
        float x = before.X, z = before.Z, right = before.Right, front = before.Front;
        foreach (var landing in result)
        {
            for (int dx = -1; dx <= 1; dx += 2)
            for (int dz = -1; dz <= 1; dz += 2)
            {
                var p = frame.InverseTransformPoint(Corner(landing, dx, dz));
                x = Math.Min(x, p.x - pad);
                z = Math.Min(z, p.z - pad);
                right = Math.Max(right, p.x + pad);
                front = Math.Max(front, p.z + pad);
            }
        }
        // Avoid rounding a previous boundary down when the minimum moves.
        static float Span(float min, float max)
        {
            float size = max - min;
            return min + size < max ? MathF.BitIncrement(size) : size;
        }
        var next = new DeliveryArea(x, z, Span(x, right), Span(z, front));
        if (!next.IsValid || !next.Contains(before)) return null;
        proposed = next;
        failure = null;
        return result;
    }

    private Vector3 Corner(Landing p, int dx, int dz) =>
        new(p.X + dx * side / 2, p.Y, p.Z + dz * side / 2);

    // Called at the first recognized spawn, never for an unclaimed cart.
    // No native spawn can observe a trial rectangle on a failed check.
    public bool Prepare(StreetBoundary boundary, Landing[] plan, Vector3 pivot, Func<bool> authorized,
        Action? commit)
    {
        if (!StorageStreet.HasInstance || street != StorageStreet.Instance) return false;
        if (proposed is not { } next)
        {
            if (!street.IsWithinRestockableArea(pivot)) return false;
            commit?.Invoke();
            return true;
        }
        if (StreetBoundary.Read(street) != before ||
            !boundary.TrySet(street, next, Verify, commit)) return false;
        proposed = null;
        return true;

        bool Verify()
        {
            if (!street.IsWithinRestockableArea(pivot)) return false;
            foreach (var p in plan)
            {
                if (!street.IsWithinRestockableArea(Corner(p, 0, 0))) return false;
                for (int dx = -1; dx <= 1; dx += 2)
                for (int dz = -1; dz <= 1; dz += 2)
                    if (!street.IsWithinRestockableArea(Corner(p, dx, dz))) return false;
            }
            for (int i = 0; i < pickupCount; i++)
                if (!street.IsWithinRestockableArea(occupied[i].Box.center)) return false;
            return authorized();
        }
    }
}
