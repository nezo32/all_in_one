extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Staff;

// Activating a complete Clerk would also activate the restocking state machine,
// interaction handlers and NetworkClerk. Only bring over the visual hierarchy.
internal sealed class StaffAvatar : IDisposable
{
    private readonly GameObject root;
    private readonly Animator animator;
    private readonly StaffNavigation? navigation;
    private readonly EmployeeRole role;
    private readonly Action<string> log;
    private Transform? boxHolder;
    private EmployeeLocomotionAnimation? locomotion;
    private StaffLabel? label;
    private StaffPose? latest;
    private bool carrying;
    private uint gesture, played;

    public bool Alive => root && animator && animator.isActiveAndEnabled &&
        (navigation == null || navigation.Ready);
    public Vector3 Position => root.transform.position;
    public Vector3 CarryPoint => boxHolder ? boxHolder!.position :
        Position + Vector3.up + root.transform.forward * .4f;
    public Vector3 Home => navigation?.Home ?? Position;
    public string? Obstacle => navigation?.Obstacle;
    public bool IsBlocked => navigation?.IsBlocked == true;

    public StaffAvatar(EmployeeRole role, Clerk prefab, Vector3 start, bool authoritative, Action<string> log)
    {
        this.role = role;
        this.log = log;
        root = new GameObject($"AllInOne.Staff.{role}");
        try
        {
            root.SetActive(false);
            root.transform.position = start;
            animator = CopyRig(prefab);
            if (authoritative) navigation = new StaffNavigation(root, prefab, start, role);
            root.SetActive(true);
            if (!Alive) throw new InvalidOperationException("Staff model or navigation unavailable.");
            try
            {
                // The game uses this value type in ClerkAnimationController.
                // Keep the baseline speed and no boost or borrowed employee XP.
                locomotion = new EmployeeLocomotionAnimation();
                locomotion.SetWalkSpeedMultiplier(1, EmployeeLevelManager.HasInstance
                    ? EmployeeLevelManager.Instance.LocomotionAnimation : null);
                locomotion.SetStationaryPlaybackSpeed(1);
            }
            catch (Exception e) { Fallback(e); }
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
        bool visible = false;
        SkinnedMeshRenderer? fallback = null;
        foreach (var skin in source.gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!skin.sharedMesh || skin.sharedMaterials.Length == 0) continue;
            var view = bones[skin.transform.Pointer].gameObject.AddComponent<SkinnedMeshRenderer>();
            view.sharedMesh = skin.sharedMesh;
            view.sharedMaterials = skin.sharedMaterials;
            var original = skin.bones;
            var mapped = new Il2CppReferenceArray<Transform>(original.Length);
            for (int i = 0; i < original.Length; i++)
                if (original[i]) mapped[i] = bones[original[i].Pointer];
            view.bones = mapped;
            if (skin.rootBone) view.rootBone = bones[skin.rootBone.Pointer];
            view.localBounds = skin.localBounds;
            view.enabled = skin.enabled;
            var parent = view.transform;
            while (parent != root.transform && parent.gameObject.activeSelf) parent = parent.parent;
            if (parent == root.transform && view.enabled) visible = true;
            if (!fallback || view.sharedMesh.vertexCount > fallback!.sharedMesh.vertexCount) fallback = view;
        }
        if (!visible)
        {
            if (!fallback) throw new InvalidOperationException("No employee mesh.");
            EnableBranch(fallback!.transform);
            fallback.enabled = true;
        }
        var copy = rigNode.gameObject.AddComponent<Animator>();
        copy.avatar = rig.avatar;
        copy.runtimeAnimatorController = rig.runtimeAnimatorController;
        copy.applyRootMotion = false;
        copy.fireEvents = false;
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

    private void Fallback(Exception e)
    {
        locomotion = null;
        animator.speed = 1;
        log($"Using basic staff animation ({e.GetType().Name}).");
    }

    private void Animate(float speed, bool box, bool work)
    {
        if (locomotion != null)
        {
            try { locomotion.Apply(animator, ClerkAnimationController.SpeedHash, speed); }
            catch (Exception e) { Fallback(e); }
        }
        if (locomotion == null) animator.SetFloat(ClerkAnimationController.SpeedHash, speed);
        animator.SetBool(ClerkAnimationController.CarryBoxHash, box);
        if (work) animator.SetTrigger(ClerkAnimationController.RemoveLabelHash);
    }

    public StaffPose Read(long sequence, string? activity)
    {
        var point = Position;
        return new StaffPose(role, sequence, point.x, point.y, point.z, root.transform.eulerAngles.y,
            navigation!.Speed, carrying, gesture, activity);
    }

    public void Update(StaffPose? remote, string? activity)
    {
        if (navigation != null)
        {
            navigation.Update();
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
                pose.Carrying, latest.HasValue && latest.Value.Gesture != pose.Gesture);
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
