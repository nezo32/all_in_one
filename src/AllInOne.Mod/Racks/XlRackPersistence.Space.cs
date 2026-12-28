extern alias unity;

using System;
using System.Collections.Generic;
using System.IO;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Racks;

// Choose a second vanilla package pose only in the detached disk projection.
// The first package retains its exact live pose, even when the mod is removed.
internal sealed class XlRackSpace
{
    private readonly List<Bounds> reserved = new();
    private readonly Il2CppReferenceArray<Collider> hits = new(1);

    internal static bool Supported(BoxSize size) => Measure(size, out _);

    internal static bool CanFit(BoxSize size, int count)
    {
        if (count <= 0 || !DeliveryManager.HasInstance || !DeliveryManager.Instance.m_DeliveryPosition ||
            !Measure(size, out var shape)) return false;
        // Next examines 48 cells. The delivery itself also needs a separate
        // footprint for each original package. Recheck against the real scene
        // at save time, as players may move either furniture or obstacles.
        if (count > 24) return false;
        var space = new XlRackSpace();
        var origin = DeliveryManager.Instance.m_DeliveryPosition.position;
        for (int i = 0; i < count * 2; i++) space.Find(shape, origin);
        return true;
    }

    private static bool Measure(BoxSize size, out Bounds shape)
    {
        shape = default;
        if (!BoxGenerator.HasInstance) return false;
        var template = BoxGenerator.Instance.GetShelfBoxBySize(size);
        if (!template || template.m_Size != size) return false;
        var collider = template.m_Collider?.TryCast<BoxCollider>();
        if (!collider || collider!.isTrigger || collider.transform != template.transform) return false;
        foreach (var other in template.GetComponentsInChildren<Collider>(true))
            if (other && !other.isTrigger && other != collider) return false;
        var scale = template.transform.lossyScale;
        var center = Vector3.Scale(collider.center, scale);
        var extent = Vector3.Scale(collider.size, scale);
        if (!(extent.x > 0 && extent.y > 0 && extent.z > 0) || !float.IsFinite(extent.sqrMagnitude) ||
            !float.IsFinite(center.sqrMagnitude)) return false;
        shape = new Bounds(center, extent);
        return true;
    }

    internal TransformData Next(FurnitureBoxData box)
    {
        if (!Measure(box.Size, out var shape)) throw new InvalidDataException();
        Vector3 position = box.Transform.Position;
        Quaternion rotation = box.Transform.Rotation;
        if (!float.IsFinite(position.sqrMagnitude) || !(MathF.Abs(Quaternion.Dot(rotation, rotation) - 1) < .001f))
            throw new InvalidDataException();
        Vector3 source = position + rotation * shape.center;
        return Find(shape, source);
    }

    private TransformData Find(Bounds shape, Vector3 source)
    {
        Physics.SyncTransforms();
        float step = shape.size.magnitude + .12f;
        var extents = shape.extents + new Vector3(.025f, 0, .025f);
        var path = new NavMeshPath();
        if (!NavMesh.SamplePosition(source, out var start, step, -1)) throw new InvalidDataException();
        for (int radius = 1; radius <= 3; radius++)
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var point = new Vector3(source.x + x * step, start.position.y, source.z + z * step);
            if (!NavMesh.SamplePosition(point, out var end, .2f, -1) ||
                !NavMesh.CalculatePath(start.position, end.position, -1, path) ||
                path.status != NavMeshPathStatus.PathComplete ||
                !Support(point, extents, out float ground)) continue;
            var center = new Vector3(point.x, ground + extents.y + .025f, point.z);
            var volume = new Bounds(center, extents * 2);
            if (reserved.Exists(previous => previous.Intersects(volume)) ||
                Physics.OverlapBoxNonAlloc(center, extents, hits, Quaternion.identity, -1,
                    QueryTriggerInteraction.Ignore) != 0) continue;
            reserved.Add(volume);
            return new TransformData(center - shape.center, Quaternion.identity);
        }
        throw new InvalidDataException("No separate safe position for the second native package.");
    }

    private static bool Support(Vector3 point, Vector3 extents, out float ground)
    {
        ground = point.y;
        for (int i = -1; i <= 1; i++)
        for (int j = -1; j <= 1; j++)
        {
            var start = point + new Vector3(i * extents.x, .3f, j * extents.z);
            if (!Physics.Raycast(start, Vector3.down, out var hit, .6f, -1, QueryTriggerInteraction.Ignore) ||
                hit.rigidbody || !(hit.normal.y >= .995f) || !(MathF.Abs(ground - hit.point.y) <= .02f))
                return false;
            if (i == -1 && j == -1) ground = hit.point.y;
        }
        return true;
    }
}
