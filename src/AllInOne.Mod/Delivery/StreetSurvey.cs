extern alias unity;

using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Delivery;

internal sealed partial class StreetSurvey
{
    private const float HalfLane = DeliverySurvey.AisleMm / 2000f;
    private readonly StorageStreet street;
    private readonly Vector3 origin, approachStart;
    private readonly int areaMask;
    private readonly NavMeshPath path = new();
    private readonly Il2CppReferenceArray<Collider> overlaps = new(1);
    private readonly List<(Bounds Box, Bounds Front, Bounds Back)> occupied = new();
    private readonly List<BoxData> outsideInventory = new();
    private readonly Dictionary<BoxSize, Bounds> shapes = new();
    private float side, height;
    private int outside, floor, blocked, route, cutOff;

    private StreetSurvey(StorageStreet street, Vector3 origin, Vector3 approachStart, int areaMask)
    {
        this.street = street;
        this.origin = origin;
        this.approachStart = approachStart;
        this.areaMask = areaMask;
    }

    public static StreetSurvey? Read(DeliveryManager manager, CartData cart, DeliveryManifest manifest,
        out string reason, bool native = false, IEnumerable<Box>? pending = null)
    {
        reason = "No box generator for delivery placement";
        if (native ? !BoxGenerator.HasInstance : !NetworkObjectGenerator.HasInstance) return null;
        reason = "Delivery marker, street, inventory or catalog unavailable";
        if (!manager.m_DeliveryPosition || !StorageStreet.HasInstance || !IDManager.HasInstance ||
            !InventoryManager.HasInstance) return null;
        // Furniture, paint and floor boxes have separate generators and could
        // otherwise be placed by the game in an already reserved product cell.
        reason = "Mixed delivery uses the game's shared placement";
        if (cart.FurnituresInCarts?.Count > 0 || cart.BucketsInCarts?.Count > 0 ||
            cart.FloorBoxesInCarts?.Count > 0) return null;
        reason = "No walkable areas for the restocker";
        int areaMask = RestockerAreas();
        if (areaMask == 0) return null;
        reason = "Delivery marker outside the restocker NavMesh";
        var marker = manager.m_DeliveryPosition.position;
        if (!float.IsFinite(marker.sqrMagnitude) ||
            !NavMesh.SamplePosition(marker, out var start, 3f, areaMask) ||
            !float.IsFinite(start.position.sqrMagnitude)) return null;
        var survey = new StreetSurvey(StorageStreet.Instance, start.position,
            RestockerStart(start.position, areaMask), areaMask);
        var items = cart.ProductInCarts;
        for (int i = 0; i < items.Count; ++i)
        {
            reason = "Invalid delivery product line or packaging";
            var line = items[i];
            if (line == null || line.Products == null || line.Products.Count != 1) return null;
            var product = IDManager.Instance.ProductSO(line.FirstItemID);
            if (!product || product.GridLayoutInBox == null) return null;
            var size = product.GridLayoutInBox.boxSize;
            if (!manifest.Add(line.FirstItemID, line.FirstItemCount, product.ProductAmountOnPurchase,
                    (int)size)) return null;
            if (!survey.Measure(size, out reason)) return null;
            var shape = survey.shapes[size];
            var extent = shape.size;
            // Enclose every yaw the game may choose for the incoming batch.
            survey.side = Math.Max(survey.side, MathF.Sqrt(extent.x * extent.x + extent.z * extent.z) + .08f);
            // Restockers test transform.position, which need not be at the
            // collider centre. Include the pivot at every possible yaw.
            var pivot = shape.center;
            survey.side = Math.Max(survey.side, 2 * MathF.Sqrt(pivot.x * pivot.x + pivot.z * pivot.z) + .08f);
            survey.height = Math.Max(survey.height, extent.y);
        }

        Physics.SyncTransforms();
        reason = "Cannot identify existing street boxes or their bounds";
        var boxes = survey.street.GetAllBoxesFromStreet();
        if (boxes == null) return null;
        var registered = new HashSet<int>();
        for (int i = 0; i < boxes.Count; ++i)
        {
            var box = boxes[i];
            if (!box || box.Data == null) return null;
            manifest.Existing(box.Data.UID);
            registered.Add(box.Data.UID);
            var bounds = box.Bounds;
            if (!Valid(bounds.size) || !float.IsFinite(bounds.center.sqrMagnitude)) return null;
            survey.Occupy(bounds);
        }
        if (pending != null)
            foreach (var box in pending)
            {
                if (!box || box.Data == null) return null;
                if (!registered.Add(box.Data.UID)) continue;
                manifest.Existing(box.Data.UID);
                var bounds = box.Bounds;
                if (!Valid(bounds.size) || !float.IsFinite(bounds.center.sqrMagnitude)) return null;
                survey.Occupy(bounds);
            }
        // Inventory can know the spawn transform before either StorageStreet or
        // physics registers a box. A live street bound wins over stale save data.
        var loose = InventoryManager.Instance.Boxes;
        reason = "Cannot identify existing inventory boxes";
        if (loose == null) return null;
        for (int i = 0; i < loose.Count; ++i)
        {
            reason = "Cannot identify existing inventory boxes";
            var data = loose[i];
            if (data == null) return null;
            manifest.Existing(data.UID);
            if (registered.Contains(data.UID)) continue;
            reason = "Invalid pending inventory box transform";
            var pose = data.Transform;
            if (pose == null) return null;
            Vector3 position = pose.Position;
            if (!float.IsFinite(position.sqrMagnitude)) return null;
            if (!survey.street.IsWithinRestockableArea(position))
                survey.outsideInventory.Add(data);
            else if (!survey.OccupyInventory(data, out reason)) return null;
        }
        return survey;
    }

    private bool OccupyInventory(BoxData data, out string reason)
    {
        reason = "Invalid pending inventory box transform";
        var pose = data.Transform;
        if (pose == null) return false;
        Quaternion rotation = pose.Rotation;
        if (!(MathF.Abs(Quaternion.Dot(rotation, rotation) - 1) <= .00001f)) return false;
        if (!Measure(data.Size, out reason)) return false;
        var shape = shapes[data.Size];
        var size = shape.size;
        static Vector3 Abs(Vector3 v) => new(MathF.Abs(v.x), MathF.Abs(v.y), MathF.Abs(v.z));
        var rotated = Abs(rotation * new Vector3(size.x, 0, 0)) +
            Abs(rotation * new Vector3(0, size.y, 0)) + Abs(rotation * new Vector3(0, 0, size.z));
        Vector3 position = pose.Position;
        var bounds = new Bounds(position + rotation * shape.center, rotated);
        reason = "Invalid pending inventory box bounds";
        if (!Valid(bounds.size) || !float.IsFinite(bounds.center.sqrMagnitude)) return false;
        Occupy(bounds);
        return true;
    }

    private void Occupy(Bounds bounds)
    {
        // Inventory spans the whole shop. A different floor in the same X/Z
        // rectangle cannot block a box or a path on this level.
        if (bounds.max.y < origin.y - .25f ||
            bounds.min.y > origin.y + .25f + Math.Max(2f, height + .02f)) return;
        // Approach direction isn't persisted. Protect both possible aisles
        // even when the next delivery uses different box sizes or offsets.
        Bounds Approach(float z) => new(new Vector3(bounds.center.x, bounds.min.y + 1, z),
            new Vector3(Math.Max(bounds.size.x, .7f), 2, 2 * HalfLane));
        occupied.Add((bounds, Approach(bounds.max.z + HalfLane), Approach(bounds.min.z - HalfLane)));
    }

    private static int RestockerAreas()
    {
        // Like StaffNavigation, use the default surface with the prefab's
        // area restrictions. The int overloads are retained in Steam IL2CPP.
        var templates = IDManager.Instance.m_Restockers;
        if (templates != null)
            for (int i = 0; i < templates.Count; ++i)
            {
                var prefab = templates[i]?.RestockerPrefab;
                if (!prefab) continue;
                var agent = prefab!.m_NavmeshAgent;
                if (!agent) agent = prefab.gameObject.GetComponentInChildren<NavMeshAgent>(true);
                if (agent) return agent.areaMask;
            }
        return -1;
    }

    private static Vector3 RestockerStart(Vector3 fallback, int areaMask)
    {
        // Prefer a real staff post. The delivery marker alone may be on
        // an isolated NavMesh island, unreachable from the shop.
        var posts = EmployeeManager.HasInstance ? EmployeeManager.Instance.m_RestockerSpawnPositions : null;
        if (posts != null)
            foreach (var post in posts)
                if (post && NavMesh.SamplePosition(post.position, out var hit, 3, areaMask) &&
                    float.IsFinite(hit.position.sqrMagnitude)) return hit.position;
        return fallback;
    }

    private bool Measure(BoxSize size, out string reason)
    {
        reason = $"Missing delivery box template for size {(int)size}";
        if (shapes.ContainsKey(size)) return true;
        var templates = IDManager.Instance.Boxes;
        if (templates == null) return false;
        Box? prefab = null;
        for (int i = 0; i < templates.Count; ++i)
        {
            var entry = templates[i];
            if (!entry || entry.BoxSize != size) continue;
            if (prefab && prefab != entry.BoxPrefab)
            {
                reason = $"Ambiguous delivery box templates for size {(int)size}";
                return false;
            }
            prefab = entry.BoxPrefab;
        }
        if (!prefab) return false;
        reason = $"Invalid delivery box bounds for size {(int)size}";
        // Catalog prefabs need not have run Awake or have live Box.Data.
        // Use the size from BoxSO, then verify BoxData.Size at the actual spawn.
        var main = prefab!.m_MainCollider;
        var collider = main ? main!.TryCast<BoxCollider>() : prefab.GetComponent<BoxCollider>();
        var local = collider && !collider!.isTrigger && collider.transform == prefab.transform && Valid(collider.size)
            ? new Bounds(collider.center, collider.size) : prefab.LocalBounds;
        var scale = prefab.transform.lossyScale;
        var extent = Vector3.Scale(local.size, scale);
        var center = Vector3.Scale(local.center, scale);
        if (!Valid(extent) || !float.IsFinite(center.sqrMagnitude)) return false;
        shapes.Add(size, new Bounds(center, extent));
        return true;
    }

    private static bool Valid(Vector3 size) => size.x > 0 && size.y > 0 && size.z > 0 &&
        float.IsFinite(size.sqrMagnitude);

    public Landing[]? Plan(int count, out string reason, StreetBoundary? boundary = null)
    {
        reason = $"Delivery of {count} boxes exceeds the {DeliverySurvey.MaxCells}-cell survey budget";
        if (count > DeliverySurvey.MaxCells) return null;
        var area = street.m_RestockableArea;
        reason = "Invalid delivery area dimensions";
        if (!float.IsFinite(area.width) || !float.IsFinite(area.height) ||
            area.width == 0 || area.height == 0) return null;
        int width = checked((int)MathF.Ceiling(side * 1000));
        int columns = checked(1 + 2 * (int)MathF.Ceiling(MathF.Abs(area.width) / side));
        int rows = checked(1 + 2 * (int)MathF.Ceiling(MathF.Abs(area.height) /
            (side + DeliverySurvey.AisleMm / 1000f)));
        var prior = PriorGrid(width, area.width, area.height, out var markerGrid);
        // Reserve part of the same work budget for probing beyond a full
        // street. A normal fit never calibrates or writes the rectangle.
        int budget = boundary == null ? DeliverySurvey.MaxCells :
            Math.Max(count, DeliverySurvey.MaxCells * 3 / 4);
        var result = DeliverySurvey.Plan(count, width, columns, rows, Inspect, out int probes,
            out int best, Accessible, prior, RetryShifts(width, area.width, area.height, prior, markerGrid),
            budget);
        string? expansionFailure = null;
        if (result == null && boundary != null && count <= DeliverySurvey.MaxCells - probes)
            result = Expand(boundary, count, width, prior, ref probes, ref best, out expansionFailure);
        if (result == null)
        {
            var limit = probes == DeliverySurvey.MaxCells ? " (survey budget reached)" : "";
            reason = $"Delivery layout incomplete: best={best}/{count}, probes={probes}{limit}, " +
                $"outside={outside}, floor={floor}, blocked={blocked}, route={route}, cutOff={cutOff}" +
                (expansionFailure == null ? "" : $", {expansionFailure}");
        }
        return result;
    }

    // Continue the most common existing grid before trying a new one. A
    // single box placed between two vacant rows can otherwise consume both.
    private (int X, int Z) PriorGrid(int width, float spanX, float spanZ, out (int X, int Z) markerGrid)
    {
        var votes = new Dictionary<(int, int), int>();
        (int X, int Z) best = default;
        int most = 0;
        foreach (var old in occupied)
        {
            var delta = old.Box.center - origin;
            var phase = ((int)Math.IEEERemainder(Math.Round(delta.x * 1000d), width),
                (int)Math.IEEERemainder(Math.Round(delta.z * 1000d), width + DeliverySurvey.AisleMm));
            votes.TryGetValue(phase, out int count);
            votes[phase] = ++count;
            if (count <= most) continue;
            most = count;
            best = phase;
        }
        if (most > 0) return markerGrid = best;

        // Choose the grid for a full lot even when the first order is one
        // box. The delivery marker need not be at the centre of the lot.
        var post = approachStart - origin;
        var x = Phase(Math.Abs(spanX), width, post.x, new Vector3(1, 0, 0), out int markerX);
        var z = Phase(Math.Abs(spanZ), width + DeliverySurvey.AisleMm, post.z, Vector3.forward, out int markerZ);
        markerGrid = (markerX, markerZ);
        return (x, z);

        int Phase(float span, int step, float direction, Vector3 axis, out int phase)
        {
            int slots = 1 + (int)Math.Floor((span * 1000d - width) / step);
            phase = slots > 0 && slots % 2 == 0 ? (direction > 0 ? -step : step) / 2 : 0;
            if (slots <= 0) return 0;
            float reach = (float)(((slots - 1d) * step + width) / 2000d);
            bool Inside(float offset) => street.IsWithinRestockableArea(origin + axis * offset);
            bool positive = Inside(reach), negative = Inside(-reach);
            if (positive == negative || !Inside(0)) return phase;

            // Locate the nearer edge through the game's world-space test.
            // Keep the marker as the search origin and adjust only the
            // phase. Inspect still checks every corner, floor and route.
            int sign = positive ? -1 : 1;
            float low = 0, high = reach;
            for (int i = 0; i < 16 && high - low > .0005f; ++i)
            {
                float mid = (low + high) * .5f;
                if (Inside(sign * mid)) low = mid;
                else high = mid;
            }
            float shift = sign * ((low + high - span) * .5f);
            if (!Inside(shift - reach) || !Inside(shift + reach)) return phase;
            return (int)Math.IEEERemainder(Math.Round(shift * 1000d) + phase, step);
        }
    }

    private (int X, int Z)[] RetryShifts(int width, float spanX, float spanZ,
        (int X, int Z) prior, (int X, int Z) markerGrid)
    {
        var away = origin - approachStart;
        // Keep the same grid and aisles. Try away from the post first,
        // then either side and finally towards the post. Even an empty
        // street may have a barrier through the middle of the first plan.
        static int Shift(float direction, int step, float span)
        {
            double distanceMm = Math.Min(5000d, Math.Abs(span) * 1000d / 2);
            return (direction < 0 ? -1 : 1) * (int)Math.Round(distanceMm / step) * step;
        }
        int dx = Shift(away.x, width, spanX);
        int dz = Shift(away.z, width + DeliverySurvey.AisleMm, spanZ);
        var shifts = new List<(int, int)>(5);
        bool horizontal = MathF.Abs(away.x) > MathF.Abs(away.z);
        // On a wide street the first clear strip can be well beyond the
        // shop entrance. Start eleven columns away on the marker grid,
        // independent of the near-edge correction for a full empty lot.
        // With existing stock both centres keep its original aisles.
        const int farColumns = 11;
        if (horizontal && Math.Abs(spanX) * 1000d >= 2d * farColumns * width)
            shifts.Add((Math.Sign(away.x) * farColumns * width + markerGrid.X - prior.X,
                markerGrid.Z - prior.Z));
        (int X, int Z) forward = horizontal ? (dx, 0) : (0, dz);
        (int X, int Z) lateral = horizontal ? (0, dz) : (dx, 0);
        if (forward != default) shifts.Add(forward);
        if (lateral != default)
        {
            shifts.Add(lateral);
            shifts.Add((-lateral.X, -lateral.Z));
        }
        if (forward != default) shifts.Add((-forward.X, -forward.Z));
        return shifts.ToArray();
    }

    private Landing? Inspect(int x, int z)
    {
        var spot = origin + new Vector3(x * .001f, 0, z * .001f);
        if (!Inside(spot)) { ++outside; return null; }
        float radius = side / 2;
        // Do not use the top of another box, a vehicle, a step or a void as ground.
        if (!Floor(spot, out var ground)) { ++floor; return null; }
        for (int dx = -1; dx <= 1; dx += 2)
        for (int dz = -1; dz <= 1; dz += 2)
        {
            var corner = spot + new Vector3(dx * radius, 0, dz * radius);
            if (!Inside(corner)) { ++outside; return null; }
            if (!Floor(corner, out var y) || MathF.Abs(y - ground) > .012f) { ++floor; return null; }
        }
        spot.y = ground;
        // Leave the route origin available even when no staff post is loaded
        // and only the delivery marker can be used as the approach anchor.
        if (MathF.Abs(approachStart.x - spot.x) < radius + HalfLane &&
            MathF.Abs(approachStart.z - spot.z) < radius + HalfLane &&
            MathF.Abs(approachStart.y - spot.y) <= .25f) { ++blocked; return null; }
        var center = spot + Vector3.up * (height * .5f + .02f);
        var extents = new Vector3(radius, height * .5f, radius);
        var box = new Bounds(center, extents * 2);
        foreach (var other in occupied)
            if (other.Box.Intersects(box) || other.Front.Intersects(box) || other.Back.Intersects(box))
                { ++blocked; return null; }
        if (Blocked(center, extents))
            { ++blocked; return null; }

        // Both adjacent gaps are wide enough for the aisle, including
        // between two opposing rows in this same not-yet-spawned batch.
        var offset = Vector3.forward * (radius + HalfLane);
        if (!Reachable(spot + offset, radius, out _) && !Reachable(spot - offset, radius, out _))
            { ++route; return null; }
        return new Landing(spot.x, spot.y, spot.z);
    }

    private bool Reachable(Vector3 aisle, float radius, out Vector3 target)
    {
        if (!WalkPoint(aisle, out target, out var ground)) return false;
        aisle.y = ground;
        // Leave one millimetre at a touching face. Bounds.Intersects includes
        // the face of the box whose own aisle is being checked.
        var lane = new Bounds(aisle + Vector3.up, new Vector3(Math.Max(2 * radius, .7f),
            1.9f, 2 * HalfLane - .002f));
        foreach (var other in occupied)
            if (other.Box.Intersects(lane)) return false;
        return !Blocked(lane.center, lane.extents) && CompletePath(approachStart, target);
    }

    // CheckBox uses a reconstructed binding on this build. A single hit is
    // enough to reject a cell, an approach or an entire side lane.
    private bool Blocked(Vector3 center, Vector3 extents) =>
        Physics.OverlapBoxNonAlloc(center, extents, overlaps, Quaternion.identity, -1,
            QueryTriggerInteraction.Ignore) != 0;

    private bool CompletePath(Vector3 from, Vector3 to) =>
        NavMesh.CalculatePath(from, to, areaMask, path) && path.status == NavMeshPathStatus.PathComplete;

    private static bool Floor(Vector3 point, out float y)
    {
        y = 0;
        if (!Physics.Raycast(point + Vector3.up * .35f, Vector3.down, out var hit, .7f, -1,
                QueryTriggerInteraction.Ignore) || !(hit.normal.y >= .995f) || hit.rigidbody ||
            !(MathF.Abs(hit.point.y - point.y) <= .25f)) return false;
        y = hit.point.y;
        return true;
    }

    public Vector3 Position(Landing landing, BoxSize size, Quaternion rotation)
    {
        var bounds = shapes[size];
        return new Vector3(landing.X, landing.Y + bounds.extents.y + .02f, landing.Z)
            - rotation * bounds.center;
    }
}
