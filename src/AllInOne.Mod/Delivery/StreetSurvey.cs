extern alias unity;

using System;
using System.Collections.Generic;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Delivery;

internal sealed class StreetSurvey
{
    private readonly StorageStreet street;
    private readonly Vector3 origin;
    private readonly NavMeshPath path = new();
    private readonly List<(Bounds Box, Bounds Approach)> occupied = new();
    private readonly Dictionary<BoxSize, Bounds> shapes = new();
    private float side, height;

    private StreetSurvey(StorageStreet street, Vector3 origin)
    {
        this.street = street;
        this.origin = origin;
    }

    public static StreetSurvey? Read(DeliveryManager manager, CartData cart, DeliveryManifest manifest)
    {
        if (!manager.m_DeliveryPosition || !StorageStreet.HasInstance || !IDManager.HasInstance ||
            !InventoryManager.HasInstance || !NetworkObjectGenerator.HasInstance ||
            cart?.ProductInCarts == null || cart.ProductInCarts.Count == 0) return null;
        // Furniture, paint and floor boxes have separate generators and could
        // otherwise be placed by the game in an already reserved product cell.
        if (cart.FurnituresInCarts?.Count > 0 || cart.BucketsInCarts?.Count > 0 ||
            cart.FloorBoxesInCarts?.Count > 0) return null;
        var marker = manager.m_DeliveryPosition.position;
        if (!NavMesh.SamplePosition(marker, out var start, 3f, -1)) return null;
        var survey = new StreetSurvey(StorageStreet.Instance, start.position);
        var items = cart.ProductInCarts;
        for (int i = 0; i < items.Count; ++i)
        {
            var line = items[i];
            if (line.Products == null || line.Products.Count != 1) return null;
            var product = IDManager.Instance.ProductSO(line.FirstItemID);
            if (!product || product.GridLayoutInBox == null) return null;
            var size = product.GridLayoutInBox.boxSize;
            if (!manifest.Add(line.FirstItemID, line.FirstItemCount, product.ProductAmountOnPurchase,
                    (int)size) || !survey.Measure(size)) return null;
        }

        Physics.SyncTransforms();
        var loose = InventoryManager.Instance.Boxes;
        for (int i = 0; i < loose.Count; ++i) manifest.Existing(loose[i].UID);
        var boxes = survey.street.GetAllBoxesFromStreet();
        for (int i = 0; i < boxes.Count; ++i)
        {
            var box = boxes[i];
            if (!box || box.Data == null) return null;
            manifest.Existing(box.Data.UID);
            var bounds = box.Bounds;
            if (!Valid(bounds.size) || !float.IsFinite(bounds.center.sqrMagnitude)) return null;
            // The new batch may use a different box size and therefore a
            // different grid. Keep the original forward approaches clear.
            const float lane = DeliverySurvey.AisleMm / 1000f;
            var approach = new Bounds(
                new Vector3(bounds.center.x, bounds.min.y + 1, bounds.max.z + lane * .5f),
                new Vector3(Math.Max(bounds.size.x, .7f), 2, lane));
            survey.occupied.Add((bounds, approach));
        }
        return survey;
    }

    private bool Measure(BoxSize size)
    {
        if (shapes.ContainsKey(size)) return true;
        var templates = IDManager.Instance.Boxes;
        Box? prefab = null;
        for (int i = 0; i < templates.Count; ++i)
        {
            var entry = templates[i];
            if (!entry || entry.BoxSize != size) continue;
            if (prefab && prefab != entry.BoxPrefab) return false;
            prefab = entry.BoxPrefab;
        }
        if (!prefab || prefab!.Size != size) return false;
        var local = prefab.LocalBounds;
        if (!Valid(local.size))
        {
            var collider = prefab.m_MainCollider?.TryCast<BoxCollider>();
            if (!collider || collider!.transform != prefab.transform) return false;
            local = new Bounds(collider.center, collider.size);
        }
        var scale = prefab.transform.lossyScale;
        var extent = Vector3.Scale(local.size, scale);
        var center = Vector3.Scale(local.center, scale);
        if (!Valid(extent) || !float.IsFinite(center.sqrMagnitude)) return false;
        // An enclosing square is safe for any yaw chosen by the game.
        side = Math.Max(side, MathF.Sqrt(extent.x * extent.x + extent.z * extent.z) + .08f);
        height = Math.Max(height, extent.y);
        shapes.Add(size, new Bounds(center, extent));
        return true;
    }

    private static bool Valid(Vector3 size) => size.x > 0 && size.y > 0 && size.z > 0 &&
        float.IsFinite(size.sqrMagnitude);

    public Landing[]? Plan(int count)
    {
        var area = street.m_RestockableArea;
        int width = checked((int)MathF.Ceiling(side * 1000));
        int columns = checked(1 + 2 * (int)MathF.Ceiling(MathF.Abs(area.width) / side));
        int rows = checked(1 + 2 * (int)MathF.Ceiling(MathF.Abs(area.height) /
            (side + DeliverySurvey.AisleMm / 1000f)));
        return DeliverySurvey.Plan(count, width, columns, rows, Inspect);
    }

    private Landing? Inspect(int x, int z)
    {
        var spot = origin + new Vector3(x * .001f, 0, z * .001f);
        if (!street.IsWithinRestockableArea(spot)) return null;
        float radius = side / 2;
        const float halfLane = DeliverySurvey.AisleMm / 2000f;
        var aisle = spot + Vector3.forward * (radius + halfLane);
        if (!NavMesh.SamplePosition(aisle, out var stand, .18f, -1) ||
            !NavMesh.CalculatePath(origin, stand.position, -1, path) ||
            path.status != NavMeshPathStatus.PathComplete) return null;

        // Do not use the top of another box, a vehicle, a step or a void as ground.
        if (!Floor(spot, out var ground)) return null;
        for (int dx = -1; dx <= 1; dx += 2)
        for (int dz = -1; dz <= 1; dz += 2)
        {
            var corner = spot + new Vector3(dx * radius, 0, dz * radius);
            if (!street.IsWithinRestockableArea(corner) || !Floor(corner, out var y) ||
                MathF.Abs(y - ground) > .012f) return null;
        }
        spot.y = ground;
        var center = spot + Vector3.up * (height * .5f + .02f);
        var extents = new Vector3(radius, height * .5f, radius);
        var laneCenter = new Vector3(aisle.x, stand.position.y + 1, aisle.z);
        var laneExtents = new Vector3(Math.Max(radius, .35f), .95f, halfLane);
        var box = new Bounds(center, extents * 2);
        var lane = new Bounds(laneCenter, laneExtents * 2);
        foreach (var other in occupied)
            if (other.Box.Intersects(box) || other.Box.Intersects(lane) ||
                other.Approach.Intersects(box)) return null;
        if (Physics.CheckBox(center, extents, Quaternion.identity, -1, QueryTriggerInteraction.Ignore) ||
            Physics.CheckBox(laneCenter, laneExtents, Quaternion.identity, -1, QueryTriggerInteraction.Ignore))
            return null;
        return new Landing(spot.x, spot.y, spot.z);
    }

    private static bool Floor(Vector3 point, out float y)
    {
        y = 0;
        if (!Physics.Raycast(point + Vector3.up * .35f, Vector3.down, out var hit, .7f, -1,
                QueryTriggerInteraction.Ignore) || hit.normal.y < .995f || hit.rigidbody ||
            MathF.Abs(hit.point.y - point.y) > .12f) return false;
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
