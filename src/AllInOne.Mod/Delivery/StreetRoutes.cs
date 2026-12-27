extern alias unity;

using System;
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
            left = Math.Min(left, min.x);
            right = Math.Max(right, max.x);
            back = Math.Min(back, min.z);
            front = Math.Max(front, max.z);
        }

        for (int i = 0; i < boxes.Length; ++i)
        {
            var (min, max) = boxes[i];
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
            if (ClearPath(target)) return true;
            const float turn = HalfLane + .02f;
            for (int i = 0; i < 2; ++i)
            {
                float x = i == 0 ? left - turn : right + turn;
                var corner = new Vector3(x, aisle.y, aisle.z);
                if (!WalkPoint(corner, out var bend, out _) || !Lane(bend, target)) continue;
                for (int j = 0; j < 2; ++j)
                {
                    float z = j == 0 ? front + turn : back - turn;
                    if (WalkPoint(new Vector3(x, aisle.y, z), out var entry, out _) &&
                        Lane(entry, bend) && CompletePath(approachStart, entry) && ClearPath(entry)) return true;
                }
            }
            return false;
        }

        bool ClearPath(Vector3 end)
        {
            var corners = path.corners;
            if (corners == null || corners.Length == 0) return false;
            var previous = approachStart;
            for (int i = 0; i < corners.Length; ++i)
            {
                var next = corners[i];
                if (!float.IsFinite(next.sqrMagnitude) || !Clear(previous, next)) return false;
                previous = next;
            }
            return (previous - end).sqrMagnitude <= .01f && Clear(previous, end);
        }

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
