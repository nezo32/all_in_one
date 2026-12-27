extern alias unity;

using System;
using System.Collections.Generic;
using unity::UnityEngine;
using unity::UnityEngine.Rendering;

namespace AllInOne.Mod.Staff;

// A hat can have more vertices than a low-detail uniform. Establish which
// parts of the skeleton the visible set actually binds before copying it.
internal static class StaffRig
{
    [Flags]
    private enum Region
    {
        None = 0, Torso = 1, Head = 2, LeftArm = 4, RightArm = 8, LeftLeg = 16, RightLeg = 32,
        Complete = Torso | Head | LeftArm | RightArm | LeftLeg | RightLeg
    }

    private static Dictionary<IntPtr, Region> Humanoid(Animator rig)
    {
        var parts = new Dictionary<IntPtr, Region>();
        // A catalog prefab can have an Avatar but no initialized Animator yet.
        void Bind(HumanBodyBones id, Region region)
        {
            var joint = rig.GetBoneTransform(id);
            if (joint) parts[joint!.Pointer] = region;
        }
        try
        {
            if (!rig.isHuman) return parts;
            Bind(HumanBodyBones.Spine, Region.Torso);
            Bind(HumanBodyBones.Head, Region.Head);
            Bind(HumanBodyBones.LeftUpperArm, Region.LeftArm);
            Bind(HumanBodyBones.RightUpperArm, Region.RightArm);
            Bind(HumanBodyBones.LeftUpperLeg, Region.LeftLeg);
            Bind(HumanBodyBones.RightUpperLeg, Region.RightLeg);
            if (parts.Count != 6) parts.Clear();
        }
        catch (Exception) { parts.Clear(); }
        return parts;
    }

    // Generic rigs do not expose a Humanoid mapping. Recognize common
    // Mixamo, Biped and Blender joint names, never renderer or outfit names.
    private static Region Generic(string name)
    {
        string bone = name.ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace(".", "");
        bool Ends(string part) => bone.EndsWith(part, StringComparison.Ordinal);
        if (Ends("head")) return Region.Head;
        if (Ends("spine") || Ends("spine01") || Ends("chest")) return Region.Torso;
        if (Ends("leftarm") || Ends("leftupperarm") || Ends("lupperarm") || Ends("upperarml")) return Region.LeftArm;
        if (Ends("rightarm") || Ends("rightupperarm") || Ends("rupperarm") || Ends("upperarmr")) return Region.RightArm;
        if (Ends("leftupleg") || Ends("leftupperleg") || Ends("lthigh") || Ends("thighl")) return Region.LeftLeg;
        if (Ends("rightupleg") || Ends("rightupperleg") || Ends("rthigh") || Ends("thighr")) return Region.RightLeg;
        return Region.None;
    }

    // Inactive catalog entries can lack a world AABB. Skinned local bounds
    // follow the root bone, while Mesh.bounds is in the mesh's own space.
    private static bool VerticalRange(SkinnedMeshRenderer skin, out float low, out float high)
    {
        static bool Valid(float min, float max) => max > min && float.IsFinite(min) && float.IsFinite(max);
        static bool Project(Bounds box, Transform space, out float min, out float max)
        {
            var a = box.min;
            var b = box.max;
            min = float.MaxValue;
            max = float.MinValue;
            // Rotation and negative scale can put the extrema on any corner.
            for (int i = 0; i < 8; ++i)
            {
                var corner = new Vector3((i & 1) == 0 ? a.x : b.x, (i & 2) == 0 ? a.y : b.y,
                    (i & 4) == 0 ? a.z : b.z);
                float y = space.TransformPoint(corner).y;
                min = Math.Min(min, y);
                max = Math.Max(max, y);
            }
            return Valid(min, max);
        }
        var world = skin.bounds;
        low = world.min.y;
        high = world.max.y;
        return Valid(low, high) ||
            Project(skin.localBounds, skin.rootBone ? skin.rootBone : skin.transform, out low, out high) ||
            Project(skin.sharedMesh.bounds, skin.transform, out low, out high);
    }

    // Several active meshes can form one suit. Count their union, excluding
    // overlap and gaps (a cap and shoes alone don't cover a person's height).
    private static bool CoversHeight(List<(float Low, float High)> ranges, float height)
    {
        ranges.Sort((a, b) => a.Low.CompareTo(b.Low));
        float end = float.MinValue, covered = 0;
        foreach (var (low, high) in ranges)
        {
            if (high <= end) continue;
            covered += high - Math.Max(low, end);
            end = high;
        }
        return covered >= height * .7f;
    }

    // Opaque bone names: require both a body-sized rendered envelope and
    // distinct bound joints spanning the height and width of a person.
    private static bool SpansBody(IEnumerable<SkinnedMeshRenderer> skins, float height)
    {
        var ranges = new List<(float, float)>();
        float bottom = float.MaxValue, top = float.MinValue;
        var joints = new HashSet<IntPtr>();
        Vector3 first = default;
        float spread = 0;
        foreach (var skin in skins)
        {
            if (skin.sharedMesh.vertexCount < 6 || !VerticalRange(skin, out float low, out float high)) continue;
            foreach (var joint in skin.bones)
            {
                if (!joints.Add(joint.Pointer)) continue;
                var point = joint.position;
                if (joints.Count == 1) first = point;
                bottom = Math.Min(bottom, point.y);
                top = Math.Max(top, point.y);
                spread = Math.Max(spread, new Vector2(point.x - first.x, point.z - first.z).magnitude);
            }
            ranges.Add((low, high));
        }
        return joints.Count >= 6 && top - bottom >= height * .5f && spread >= height * .1f &&
            CoversHeight(ranges, height);
    }

    public static List<SkinnedMeshRenderer> Select(Animator rig, List<SkinnedMeshRenderer> skins,
        Func<Transform, bool> active, float height)
    {
        var parts = Humanoid(rig);
        var selected = new List<SkinnedMeshRenderer>();
        var hidden = new List<(SkinnedMeshRenderer Skin, Region Regions)>();
        var activePieces = new List<(float, float)>();
        Region covered = Region.None;
        foreach (var skin in skins)
        {
            Region regions = Region.None;
            bool valid = true;
            foreach (var joint in skin.bones)
            {
                if (!joint || !joint.IsChildOf(rig.transform)) { valid = false; break; }
                regions |= parts.Count == 0 ? Generic(joint.name) : parts.GetValueOrDefault(joint.Pointer);
            }
            if (!valid) continue;
            bool visible = active(skin.transform) && skin.enabled && !skin.forceRenderingOff &&
                skin.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
            // A triangle with an untrimmed bone palette is still a prop.
            if (skin.sharedMesh.vertexCount < 6) regions = Region.None;
            else if (regions == Region.Complete)
            {
                // Accessories may share every bone with an outfit. Don't copy
                // an unmeasurable alternative over a verified body either.
                if (!VerticalRange(skin, out float low, out float high)) continue;
                if (high - low < height * .7f)
                {
                    if (visible) activePieces.Add((low, high));
                    regions = Region.None;
                }
            }
            if (visible)
            {
                selected.Add(skin);
                covered |= regions;
            }
            else hidden.Add((skin, regions));
        }

        // Preserve a complete active outfit, even if an inactive one is
        // larger. Never activate an alternative on top of an existing suit.
        if (covered == Region.Complete || CoversHeight(activePieces, height) ||
            (parts.Count == 0 && SpansBody(selected, height))) return selected;
        if ((covered & ~Region.Head) == 0)
            foreach (var (skin, regions) in hidden)
                if (regions == Region.Complete || (parts.Count == 0 && SpansBody(new[] { skin }, height)))
                {
                    selected.Insert(0, skin);
                    return selected;
                }
        foreach (var (skin, regions) in hidden)
        {
            if ((regions & ~covered) == 0 || (regions & covered & ~Region.Head) != 0) continue;
            selected.Add(skin);
            covered |= regions;
            if (covered == Region.Complete) return selected;
        }
        throw new InvalidOperationException("Incomplete employee skeleton.");
    }
}
