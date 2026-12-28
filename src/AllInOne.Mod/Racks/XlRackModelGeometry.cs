extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Racks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using unity::UnityEngine;
using unity::UnityEngine.AI;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackModel
{
    private static void CheckEquivalent(Section original, Section pool)
    {
        var a = original.Root.transform;
        var b = pool.Root.transform;
        void Same(Vector3 x, Vector3 y) =>
            Require((a.InverseTransformDirection(x) - b.InverseTransformDirection(y)).magnitude < .001f);
        void Match(Transform first, Transform second)
        {
            Same(first.position - a.position, second.position - b.position);
            Same(first.forward, second.forward);
            Same(first.right, second.right);
            Same(first.TransformVector(Vector3.one), second.TransformVector(Vector3.one));
        }
        Require(original.Slots.Length == pool.Slots.Length);
        for (int i = 0; i < original.Slots.Length; ++i)
        {
            Match(original.Slots[i].transform, pool.Slots[i].transform);
            Match(original.Slots[i].m_InteractionPosition, pool.Slots[i].m_InteractionPosition);
        }
        var left = new RackFootprint(original.Rack, PlacementBoxes(original)[0], original.Snap!);
        var right = new RackFootprint(pool.Rack, PlacementBoxes(pool)[0], pool.Snap!);
        Same(left.Center - a.position, right.Center - b.position);
        Same(left.X, right.X);
        Same(left.Y, right.Y);
        Same(left.Z, right.Z);
        Same(left.Side, right.Side);
        Require(Math.Abs(left.SnapWidth - right.SnapWidth) < .001f);
    }

    // Do not scale the parent: boxes, labels, and interaction distances must
    // retain their ordinary size. Keep the original pivot midway between bays.
    private static Vector3 Join(Section left, Section right)
    {
        var root = left.Root.transform;
        var boxes = PlacementBoxes(left);
        var other = PlacementBoxes(right);
        Require(boxes.Count == other.Count && !left.Root.GetComponent<Renderer>());
        var shape = new RackFootprint(left.Rack, boxes[0], left.Snap!);
        float width = shape.Width;
        Require(width is > .2f and < 20 && float.IsFinite(shape.SnapWidth) && float.IsFinite(shape.Center.sqrMagnitude));
        if (shape.SnapWidth > 0)
        {
            Require(Math.Abs(shape.SnapWidth - width) < .25f);
            width = shape.SnapWidth;
        }
        var half = shape.Side * (width * .5f);
        var offset = root.InverseTransformDirection(half);
        Require(float.IsFinite(offset.sqrMagnitude) && Math.Abs(offset.y) < .001f);
        var local = root.InverseTransformVector(half);
        Require(float.IsFinite(local.sqrMagnitude));
        var frame = left.Root.GetComponentsInChildren<MeshRenderer>(true);
        Require(frame.Length > 0);

        BindSlots(left, right);
        for (int i = 0; i < root.childCount; i++) root.GetChild(i).localPosition -= local;
        // Root-mounted physical colliders haven't moved with the children.
        foreach (var collider in left.Root.GetComponents<Collider>())
        {
            var box = collider.TryCast<BoxCollider>();
            Require(box);
            if (!boxes.Contains(box!)) box!.center -= local;
        }
        foreach (var source in left.Root.GetComponents<NavmeshBuildSourceObject>())
        {
            Require(!source.m_MeshSource);
            source.m_Offset -= local;
        }
        foreach (var obstacle in left.Root.GetComponents<NavMeshObstacle>()) obstacle.center -= local;
        ExpandSnap(left, half);
        for (int i = 0; i < boxes.Count; i++)
        {
            ExpandBox(boxes[i], root, half);
            // Only discard components on the inactive second *copy*. A second
            // placement controller would otherwise try to move just one bay.
            Object.DestroyImmediate(other[i]);
        }

        if (right.Snap) Object.DestroyImmediate(right.Snap!);
        if (right.Networked)
        {
            Object.DestroyImmediate(right.Rack.m_NetworkRack);
            Object.DestroyImmediate(right.Rack.m_PhotonView);
        }
        MergePlacement(left, right);
        Object.DestroyImmediate(right.Rack);
        Object.DestroyImmediate(right.Mode);
        var bodies = right.Root.GetComponentsInChildren<Rigidbody>(true);
        Require(bodies.Length <= 1 && (bodies.Length == 0 || bodies[0].gameObject == right.Root));
        foreach (var body in bodies)
            Object.DestroyImmediate(body);
        right.Root.name = "XL.Right";
        right.Root.transform.SetParent(root, false);
        right.Root.transform.localPosition = local;
        right.Root.transform.localRotation = Quaternion.identity;
        right.Root.transform.localScale = Vector3.one;
        right.Root.SetActive(true);
        left.Rack.m_ID = XlRackSpec.Id;
        left.Mode.m_AllColliders = new();
        foreach (var collider in left.Root.GetComponentsInChildren<Collider>(true))
        {
            var box = collider.TryCast<BoxCollider>();
            if (box) ValidateBox(box!);
            left.Mode.m_AllColliders.Add(collider);
        }
        left.Mode.m_Objects = new(left.Root.GetComponentsInChildren<NavmeshBuildSourceObject>(true).ToArray());
        left.Mode.m_NavMeshObstacles = new(left.Root.GetComponentsInChildren<NavMeshObstacle>(true).ToArray());
        Require(left.Single<Rack>() == left.Rack && left.Single<FurniturePlacingMode>() == left.Mode &&
            left.Root.GetComponentsInChildren<NetworkRack>(true).Length == (left.Networked ? 1 : 0) &&
            left.Root.GetComponentsInChildren<PhotonView>(true).Length == (left.Networked ? 1 : 0) &&
            left.Root.GetComponentsInChildren<MeshRenderer>(true).Length == 2 * frame.Length);
        VerifySlots(left, half);
        return offset;
    }

    private static List<BoxCollider> PlacementBoxes(Section section)
    {
        var mode = section.Mode;
        var boxes = new List<BoxCollider>();
        void Add(Collider collider)
        {
            if (!collider) return;
            var box = collider.TryCast<BoxCollider>();
            Require(box && section.Contains(box));
            if (!boxes.Contains(box!)) boxes.Add(box!);
        }
        Add(mode.m_PlacingModeCollider);
        Add(mode.m_PlacingCollider);
        Add(mode.m_PlacingModeCollider2);
        Require(boxes.Count > 0);
        return boxes;
    }

    private static void ExpandBox(BoxCollider box, Transform root, Vector3 half)
    {
        ValidateBox(box);
        var delta = box.transform.InverseTransformVector(half);
        float x = Math.Abs(delta.x), z = Math.Abs(delta.z);
        Require(Math.Abs(delta.y) < .001f && Math.Min(x, z) < .001f && Math.Max(x, z) > .001f);
        var size = box.size;
        // Increase by one bay pitch, preserving native clearance and pivot.
        if (box.transform != root) box.center += delta;
        box.size = size + new Vector3(2 * x, 0, 2 * z);
        ValidateBox(box);
    }

    private static void ValidateBox(BoxCollider box)
    {
        var size = box.size;
        Require(size.x > 0 && size.y > 0 && size.z > 0 && float.IsFinite(size.sqrMagnitude) &&
            float.IsFinite(box.center.sqrMagnitude) && float.IsFinite(box.transform.TransformPoint(box.center).sqrMagnitude));
    }

    private static void ExpandSnap(Section left, Vector3 half)
    {
        var snap = left.Snap;
        if (snap == null) return;
        var corners = new HashSet<int>();
        foreach (var corner in new[] { snap.FrontLeft, snap.FrontRight, snap.BackLeft, snap.BackRight })
            Require(left.Contains(corner) && corner != left.Root.transform && corners.Add(corner.GetInstanceID()));
        Require((snap.BackRight.position - snap.BackLeft.position - half * 2).magnitude < .01f);
        var local = snap.transform.InverseTransformVector(half);
        var span = Quaternion.Inverse(Quaternion.Euler(snap.FootprintEuler)) * local;
        float x = Math.Abs(span.x), z = Math.Abs(span.z);
        var size = snap.FootprintSize;
        Require(Math.Abs(span.y) < .001f && Math.Min(x, z) < .001f && Math.Max(x, z) > .001f &&
            size.x > 0 && size.y > 0 && float.IsFinite(size.sqrMagnitude));
        if (snap.transform != left.Root.transform) snap.FootprintCenter += local;
        snap.FootprintSize = new Vector2(size.x + 2 * x, size.y + 2 * z);
        Require(float.IsFinite(snap.FootprintCenter.sqrMagnitude) && float.IsFinite(snap.FootprintSize.sqrMagnitude) &&
            float.IsFinite(snap.transform.TransformPoint(snap.FootprintCenter).sqrMagnitude));
        snap.FrontRight.position += half * 2;
        snap.BackRight.position += half * 2;
        Require((snap.FrontRight.position - snap.FrontLeft.position - half * 4).magnitude < .01f &&
            (snap.BackRight.position - snap.BackLeft.position - half * 4).magnitude < .01f);
    }

    private static void MergePlacement(Section left, Section right)
    {
        var placement = left.Mode;
        var physical = new List<Collider>();
        var visible = new List<Renderer>();
        var owners = new List<Collider>();
        void Include(Section section)
        {
            var mode = section.Mode;
            var own = mode.m_OwnerCollider;
            for (int i = 0; i < (own?.Count ?? 0); ++i)
            {
                var collider = own![i];
                if (!collider && section == right) continue;
                Require(section.Contains(collider));
                if (!owners.Contains(collider)) owners.Add(collider);
            }
            var colliders = mode.m_PhysicalColliders;
            if (colliders != null)
                foreach (var collider in colliders)
                {
                    if (!collider && section == right) continue; // duplicate placing box
                    Require(section.Contains(collider));
                    if (!physical.Contains(collider)) physical.Add(collider);
                }
            var renderers = mode.m_Renderers;
            if (renderers == null || renderers.Length == 0)
                renderers = new(section.Root.GetComponentsInChildren<Renderer>(true).ToArray());
            foreach (var renderer in renderers)
            {
                Require(section.Contains(renderer));
                if (!visible.Contains(renderer)) visible.Add(renderer);
            }
            // GetDefaultMaterial resolves each mask through the placement
            // renderer table. Preserve one independent renderer per atlas.
            foreach (var mask in section.Root.GetComponentsInChildren<RackLabelMaskController>(true))
                if (!visible.Contains(mask.m_Renderer)) visible.Add(mask.m_Renderer);
        }
        Include(left);
        Include(right);
        if (physical.Count == 0)
        {
            foreach (var section in new[] { left, right })
                foreach (var collider in section.Root.GetComponentsInChildren<Collider>(true))
                    if (!collider.isTrigger) physical.Add(collider);
        }
        Require(physical.Count > 0);
        if (owners.Count != 0)
        {
            placement.m_OwnerCollider = new();
            foreach (var owner in owners) placement.m_OwnerCollider.Add(owner);
        }
        placement.m_PhysicalColliders = new Il2CppReferenceArray<Collider>(physical.ToArray());
        placement.m_Renderers = new Il2CppReferenceArray<Renderer>(visible.ToArray());
        if (placement.m_Furniture) Require(placement.m_Furniture.transform.IsChildOf(left.Root.transform));
        var highlight = left.Rack.m_Highlightable;
        var other = right.Rack.m_Highlightable;
        if (highlight || other)
        {
            Require(left.Contains(highlight) && right.Contains(other));
            var merged = new Il2CppSystem.Collections.Generic.List<Renderer>();
            foreach (var item in new[] { highlight, other })
            {
                var parts = item.m_RenderersToHighlight;
                if (parts != null)
                    for (int i = 0; i < parts.Count; ++i)
                    {
                        Require((item == highlight ? left : right).Contains(parts[i]));
                        merged.Add(parts[i]);
                    }
            }
            if (merged.Count > 0) highlight.m_RenderersToHighlight = merged;
        }
    }
}
