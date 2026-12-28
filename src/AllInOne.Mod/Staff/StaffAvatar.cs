extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;
using unity::UnityEngine.Rendering;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Staff;

// Activating a complete Clerk would also activate the restocking state machine,
// interaction handlers and NetworkClerk. Only bring over the visual hierarchy.
internal sealed class StaffAvatar : IDisposable
{
    private readonly GameObject root;
    private readonly Animator animator;
    private readonly List<SkinnedMeshRenderer> body = new();
    private readonly List<(Mesh Mesh, Transform[] Joints)> bindings = new();
    private float nextRigCheck;
    private readonly StaffNavigation? navigation;
    private readonly EmployeeRole role;
    private readonly Action<string> log;
    private Transform? boxHolder;
    private StaffLabel? label;
    private StaffPose? latest;
    private bool carrying;
    private uint gesture, played;

    public bool Alive
    {
        get
        {
            if (!root || !animator || !animator.isActiveAndEnabled || !animator.runtimeAnimatorController ||
                navigation is { Ready: false }) return false;
            // Renderer.isVisible also depends on the camera. A worker behind
            // the player or a wall is still present and must retain the job.
            float now = Time.time;
            for (int i = 0; i < body.Count; ++i)
            {
                var skin = body[i];
                var (mesh, joints) = bindings[i];
                if (!skin || !mesh || skin.sharedMesh != mesh || !skin.enabled || skin.forceRenderingOff ||
                    !skin.gameObject.activeInHierarchy || skin.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    return false;
                // Fetching Unity's bone array allocates. Alive also runs inside
                // route and action queries, so audit bindings at most twice/s.
                if (now < nextRigCheck) continue;
                var current = skin.bones;
                if (current.Length != joints.Length) return false;
                for (int j = 0; j < joints.Length; ++j)
                    if (!joints[j] || current[j] != joints[j] || !joints[j].gameObject.activeInHierarchy)
                        return false;
            }
            if (now >= nextRigCheck) nextRigCheck = now + .5f;
            return body.Count != 0;
        }
    }
    public Vector3 Position => root.transform.position;
    public Vector3 CarryPoint => boxHolder ? boxHolder!.position :
        Position + Vector3.up + root.transform.forward * .4f;
    public Vector3 Home => navigation?.Home ?? Position;
    public string? Obstacle => navigation?.Obstacle;
    public bool IsBlocked => navigation?.IsBlocked == true;

    public readonly record struct Placement(Vector3 Position, Vector3 Home, Quaternion Rotation,
        bool Idle, bool Carrying, uint Gesture);
    public Placement? Current
    {
        get
        {
            if (!root || navigation is not { Ready: true }) return null;
            var point = Position;
            return float.IsFinite(point.x) && float.IsFinite(point.y) && float.IsFinite(point.z)
                ? new(point, Home, root.transform.rotation, navigation.Idle, carrying, gesture) : null;
        }
    }

    // A work command can arrive after the last model tick and before the
    // agent loses its NavMesh. Keep that action with the last safe position.
    public Placement? Preserve(Placement? last) => Current ??
        (last is { } valid && navigation != null
            ? valid with { Idle = navigation.Idle, Carrying = carrying, Gesture = gesture } : null);

    public StaffAvatar(EmployeeRole role, Clerk prefab, Vector3 start, bool authoritative, Action<string> log,
        Placement? previous = null, StaffAvatar? other = null)
    {
        this.role = role;
        this.log = log;
        root = new GameObject($"AllInOne.Staff.{role}");
        try
        {
            root.SetActive(false);
            root.transform.position = start;
            if (previous is { } state)
            {
                root.transform.rotation = state.Rotation;
                carrying = state.Carrying;
                played = gesture = state.Gesture;
            }
            animator = CopyRig(prefab);
            if (authoritative)
                navigation = new StaffNavigation(root, prefab, previous?.Home ?? start, role, previous?.Idle ?? true);
            root.SetActive(true);
            if (navigation is { Ready: false } && previous is { } lost)
                navigation.Recover(root, prefab, other, lost.Position, lost.Rotation);
            if (!Alive) throw new InvalidOperationException("Staff model or navigation unavailable.");
            try
            {
                var info = prefab.m_InfoDisplay;
                label = new StaffLabel(root.transform, animator, role,
                    info && info.m_Text ? info.m_Text.font : null);
            }
            catch (Exception e) { log($"Staff label unavailable ({e.GetType().Name})."); }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Animator CopyRig(Clerk source)
    {
        var rig = source.m_Animation?.m_Animator ?? source.gameObject.GetComponentInChildren<Animator>(true);
        if (!rig || !rig.runtimeAnimatorController) throw new InvalidOperationException("Missing clerk animator.");
        var bones = new Dictionary<IntPtr, Transform>();
        void CopyNode(Transform node, Transform target)
        {
            bones.Add(node.Pointer, target);
            target.localScale = node.localScale;
            for (int i = 0; i < node.childCount; ++i)
            {
                var child = node.GetChild(i);
                var copy = new GameObject(child.name);
                copy.transform.SetParent(target, false);
                copy.transform.localPosition = child.localPosition;
                copy.transform.localRotation = child.localRotation;
                copy.SetActive(child.gameObject.activeSelf);
                CopyNode(child, copy.transform);
            }
        }
        CopyNode(source.transform, root.transform);
        if (source.m_BoxHolder) bones.TryGetValue(source.m_BoxHolder.Pointer, out boxHolder);
        void EnableBranch(Transform node)
        {
            while (node != root.transform)
            {
                node.gameObject.SetActive(true);
                node = node.parent;
            }
        }
        var rigNode = bones[rig.transform.Pointer];
        EnableBranch(rigNode);
        static void CopySurface(Renderer source, Renderer target)
        {
            target.sharedMaterials = source.sharedMaterials;
            target.shadowCastingMode = source.shadowCastingMode;
            target.receiveShadows = source.receiveShadows;
            target.enabled = source.enabled;
            target.forceRenderingOff = source.forceRenderingOff;
        }
        bool Active(Transform node)
        {
            while (node != root.transform && node.gameObject.activeSelf) node = node.parent;
            return node == root.transform;
        }
        bool Prop(Transform node) =>
            (source.m_InfoDisplay && node.IsChildOf(source.m_InfoDisplay.transform)) ||
            (source.m_BoostIndicator && node.IsChildOf(source.m_BoostIndicator.transform)) ||
            (source.m_BoxHolder && node.IsChildOf(source.m_BoxHolder));
        var skins = new List<SkinnedMeshRenderer>();
        foreach (var skin in source.gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!skin.sharedMesh || skin.sharedMesh.vertexCount == 0 || skin.sharedMaterials.Length == 0 ||
                Prop(skin.transform)) continue;
            skins.Add(skin);
        }
        foreach (var skin in StaffRig.Select(rig, skins, node => Active(bones[node.Pointer]), StaffNavigation.Height(source)))
        {
            var view = bones[skin.transform.Pointer].gameObject.AddComponent<SkinnedMeshRenderer>();
            view.sharedMesh = skin.sharedMesh;
            CopySurface(skin, view);
            var original = skin.bones;
            var mapped = new Il2CppReferenceArray<Transform>(original.Length);
            var joints = new Transform[original.Length];
            for (int i = 0; i < original.Length; i++)
            {
                var joint = bones[original[i].Pointer];
                mapped[i] = joint;
                joints[i] = joint;
            }
            view.bones = mapped;
            if (skin.rootBone) view.rootBone = bones[skin.rootBone.Pointer];
            view.localBounds = skin.localBounds;
            view.updateWhenOffscreen = true;
            for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                view.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
            EnableBranch(view.transform);
            view.enabled = true;
            view.forceRenderingOff = false;
            if (view.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                view.shadowCastingMode = ShadowCastingMode.On;
            body.Add(view);
            bindings.Add((skin.sharedMesh, joints));
        }
        // Keep rigid accessories attached to the rig, without copying a
        // floating name, boost icon or a prop under the box holder.
        foreach (var original in source.gameObject.GetComponentsInChildren<MeshRenderer>(true))
        {
            var node = original.transform;
            if (!original.enabled || original.forceRenderingOff || !node.IsChildOf(rig.transform) || Prop(node)) continue;
            var filter = original.gameObject.GetComponent<MeshFilter>();
            if (!filter || !filter.sharedMesh || original.sharedMaterials.Length == 0) continue;
            var target = bones[node.Pointer];
            if (!Active(target)) continue;
            target.gameObject.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            CopySurface(original, target.gameObject.AddComponent<MeshRenderer>());
        }
        var copy = rigNode.gameObject.AddComponent<Animator>();
        copy.avatar = rig.avatar;
        copy.runtimeAnimatorController = rig.runtimeAnimatorController;
        copy.applyRootMotion = false;
        return copy;
    }

    public bool MoveTo(Vector3 point) => navigation?.MoveTo(point) == true;

    public void Work(bool carryingBox)
    {
        carrying = carryingBox;
        gesture++;
    }

    public void Stop()
    {
        navigation?.ReturnHome();
        carrying = false;
    }

    private void Animate(float speed, bool box, bool work)
    {
        // Drive the native clerk controller directly. Constructing a boxed
        // IL2CPP locomotion struct here would require a second interop path.
        animator.SetFloat(ClerkAnimationController.SpeedHash, speed);
        animator.SetBool(ClerkAnimationController.CarryBoxHash, box);
        if (work) animator.SetTrigger(ClerkAnimationController.RemoveLabelHash);
    }

    public StaffPose Read(long sequence, string? activity)
    {
        var point = Position;
        return new StaffPose(role, sequence, point.x, point.y, point.z, root.transform.eulerAngles.y,
            navigation!.Speed, carrying, gesture, activity);
    }

    public void Update(StaffPose? remote, string? activity, StaffAvatar? other)
    {
        if (navigation != null)
        {
            navigation.Update(other);
            Animate(navigation.Speed, carrying, gesture != played);
            played = gesture;
        }
        else if (remote is StaffPose pose)
        {
            var tr = root.transform;
            var target = new Vector3(pose.X, pose.Y, pose.Z);
            bool snap = latest == null || Vector3.Distance(tr.position, target) > 3;
            float t = snap ? 1 : 1 - Mathf.Exp(-18 * Time.deltaTime);
            tr.position = Vector3.Lerp(tr.position, target, t);
            tr.rotation = Quaternion.Slerp(tr.rotation, Quaternion.Euler(0, pose.Yaw, 0), t);
            Animate(!snap && Vector3.Distance(tr.position, target) < .005f ? 0 : pose.Speed,
                pose.Carrying, pose.Gesture != 0 && latest.HasValue && latest.Value.Gesture != pose.Gesture);
            latest = pose;
        }
        try { label?.Update(activity); }
        catch (Exception e)
        {
            log($"Staff label update failed ({e.GetType().Name}).");
            label = null;
        }
    }

    public void Dispose()
    {
        if (!root) return;
        root.SetActive(false);
        Object.Destroy(root);
    }
}
