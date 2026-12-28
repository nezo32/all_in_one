extern alias unity;

using System;
using System.Collections.Generic;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Delivery;

internal sealed partial class StreetSurvey
{
    // A complete NavMesh path before delivery may go straight through the
    // proposed boxes. Test its actual segments with the full load in place.
    // If necessary, try the ends of the rows as alternate entrances.
    private bool Accessible(Landing[] plan)
    {
        var boxes = new (Vector3 Min, Vector3 Max)[plan.Length + occupied.Count];
        // A row entrance is shared by many boxes. Reuse only the approach
        // to that exact point, within this one synchronous layout check.
        var entrances = new Dictionary<(float, float, float), bool>();
        List<Vector3>? pivots = null;
        float left = float.MaxValue, right = float.MinValue;
        float back = float.MaxValue, front = float.MinValue;
        for (int i = 0; i < boxes.Length; ++i)
        {
            Bounds bounds;
            if (i < plan.Length)
            {
                var p = plan[i];
                bounds = new Bounds(new Vector3(p.X, p.Y + .02f + height * .5f, p.Z),
                    new Vector3(side, height, side));
            }
            else bounds = occupied[i - plan.Length].Box;
            var min = bounds.min;
            var max = bounds.max;
            boxes[i] = (min, max);
            // Loose stock elsewhere in the shop can obstruct a segment,
            // but it must not move the ends of a delivery aisle.
            if (i >= plan.Length && i - plan.Length >= pickupCount) continue;
            left = Math.Min(left, min.x);
            right = Math.Max(right, max.x);
            back = Math.Min(back, min.z);
            front = Math.Max(front, max.z);
        }

        for (int i = 0; i < boxes.Length; ++i)
        {
            var (min, max) = boxes[i];
            if (i >= plan.Length && i - plan.Length >= pickupCount) continue;
            // An airborne or carried box is an obstacle, not a pickup target.
            if (i >= plan.Length && Math.Abs(min.y - .02f - origin.y) > .25f) continue;
            float x = (min.x + max.x) * .5f;
            float radius = (max.x - min.x) * .5f;
            bool Approach(float z) => CanEnter(new Vector3(x, min.y - .02f, z), radius);
            if (Approach(max.z + HalfLane) || Approach(min.z - HalfLane)) continue;
            // A registered box has its actual yaw-specific bounds. Its aisle
            // can still run along the wider envelope of the rest of its row.
            float extra = (side - (max.z - min.z)) * .5f;
            if (extra > .001f && (Approach(max.z + HalfLane + extra) ||
                Approach(min.z - HalfLane - extra))) continue;
            ++cutOff;
            return false;
        }
        return true;

        bool CanEnter(Vector3 aisle, float radius)
        {
            if (!Reachable(aisle, radius, out var target)) return false;
            if (ClearPath(approachStart, target)) return true;
            const float turn = HalfLane + .02f;
            for (int i = 0; i < 2; ++i)
            {
                float x = i == 0 ? left - turn : right + turn;
                var corner = new Vector3(x, aisle.y, aisle.z);
                if (!WalkPoint(corner, out var bend, out _) || !Lane(bend, target)) continue;
                // The end of this aisle may already be reachable without
                // walking around the entire perimeter of the load.
                if (CompletePath(approachStart, bend) && ClearPath(approachStart, bend)) return true;
                for (int j = 0; j < 2; ++j)
                {
                    float z = j == 0 ? front + turn : back - turn;
                    if (WalkPoint(new Vector3(x, aisle.y, z), out var entry, out _) &&
                        Lane(entry, bend) && Enter(entry)) return true;
                }
            }
            return false;
        }

        bool Enter(Vector3 entry)
        {
            var key = (entry.x, entry.y, entry.z);
            if (entrances.TryGetValue(key, out bool clear)) return clear;
            if (!CompletePath(approachStart, entry)) return entrances[key] = false;
            if (ClearPath(approachStart, entry)) return entrances[key] = true;
            // A shortest path through a doorway may graze a solid jamb.
            // Both legs of the detour must clear the walls and all boxes.
            pivots ??= FindPivots();
            foreach (var pivot in pivots)
                if (CompletePath(pivot, entry) && ClearPath(pivot, entry)) return entrances[key] = true;
            return entrances[key] = false;
        }

        List<Vector3> FindPivots()
        {
            var candidates = new List<Vector3>(4);
            var heading = origin - approachStart;
            float span = MathF.Sqrt(heading.x * heading.x + heading.z * heading.z);
            if (!(span > 1) || !CompletePath(approachStart, origin)) return candidates;
            var lateral = new Vector3(-heading.z / span, 0, heading.x / span);
            var corners = path.corners;
            var anchor = corners is { Length: > 2 } ? corners[1] : (approachStart + origin) * .5f;
            foreach (float distance in new[] { -.65f, .65f, -1.4f, 1.4f })
            {
                var point = anchor + lateral * distance;
                if (float.IsFinite(point.sqrMagnitude) && WalkPoint(point, out var pivot, out _) &&
                    !Blocked(pivot + Vector3.up, new Vector3(HalfLane, .95f, HalfLane)) &&
                    CompletePath(approachStart, pivot) && ClearPath(approachStart, pivot))
                    candidates.Add(pivot);
            }
            return candidates;
        }

        bool ClearPath(Vector3 start, Vector3 end)
        {
            var corners = path.corners;
            if (corners == null || corners.Length == 0 || corners.Length > 64) return false;
            var previous = start;
            for (int i = 0; i < corners.Length; ++i)
            {
                var next = corners[i];
                if (!float.IsFinite(next.sqrMagnitude) || !ApproachSegment(previous, next)) return false;
                previous = next;
            }
            return (previous - end).sqrMagnitude <= .01f && ApproachSegment(previous, end);
        }

        bool ApproachSegment(Vector3 a, Vector3 b) => Clear(a, b) &&
            ((a - b).sqrMagnitude == 0 || Corridor(a, b, 0));

        bool Lane(Vector3 a, Vector3 b)
        {
            if (!Clear(a, b)) return false;
            var center = (a + b) * .5f + Vector3.up;
            var extents = new Vector3(MathF.Abs(a.x - b.x) * .5f + HalfLane,
                .95f, MathF.Abs(a.z - b.z) * .5f + HalfLane);
            if (Blocked(center, extents) || !CompletePath(a, b)) return false;
            // Only the straight corridor was checked. Reject detours and
            // snapped endpoints even if Unity reports a complete path.
            const float tolerance = .001f;
            var corners = path.corners;
            return corners is { Length: 2 } &&
                (corners[0] - a).sqrMagnitude <= tolerance * tolerance &&
                (corners[1] - b).sqrMagnitude <= tolerance * tolerance;
        }

        bool Clear(Vector3 a, Vector3 b)
        {
            const float padding = HalfLane - .001f;
            foreach (var (min, max) in boxes)
            {
                // Intersect the segment with the box expanded by the walking
                // clearance. Only a shared parameter interval blocks the path.
                float low = 0, high = 1;
                if (Clip(a.x, b.x, min.x - padding, max.x + padding, ref low, ref high) &&
                    Clip(a.z, b.z, min.z - padding, max.z + padding, ref low, ref high) &&
                    Clip(a.y, b.y, min.y - 1.9f, max.y + .25f, ref low, ref high)) return false;
            }
            return true;
        }
    }

    private bool Corridor(Vector3 a, Vector3 b, int depth)
    {
        // A stale NavMesh may lead through a wall between the post and
        // the first bend. Cover the entire segment, including both ends.
        const float padding = HalfLane - .001f;
        var half = (a - b) * .5f;
        var mid = (a + b) * .5f;
        var extents = new Vector3(MathF.Abs(half.x) + padding, MathF.Abs(half.y) + .95f,
            MathF.Abs(half.z) + padding);
        if (!Blocked(mid + Vector3.up, extents)) return true;
        // A diagonal or sloped segment can have obstructions only in
        // the unused corners of its bounding box. Refine on hits only.
        if (depth >= 8 || (MathF.Abs(half.y) < .02f &&
            Math.Min(MathF.Abs(half.x), MathF.Abs(half.z)) < .02f)) return false;
        return Corridor(a, mid, depth + 1) && Corridor(mid, b, depth + 1);
    }

    private bool WalkPoint(Vector3 point, out Vector3 walk, out float ground)
    {
        walk = default;
        if (!Floor(point, out ground) || MathF.Abs(ground - point.y) > .12f) return false;
        point.y = ground;
        if (!NavMesh.SamplePosition(point, out var hit, .25f, areaMask)) return false;
        // Permit vertical mesh offsets while rejecting horizontal drift.
        var drift = hit.position - point;
        walk = hit.position;
        return float.IsFinite(drift.sqrMagnitude) && drift.x * drift.x + drift.z * drift.z <= .01f;
    }

    private static bool Clip(float a, float b, float min, float max, ref float low, ref float high)
    {
        if (a == b) return a >= min && a <= max;
        float t1 = (min - a) / (b - a), t2 = (max - a) / (b - a);
        low = Math.Max(low, Math.Min(t1, t2));
        high = Math.Min(high, Math.Max(t1, t2));
        return low <= high;
    }
}
