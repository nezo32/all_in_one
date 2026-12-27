extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;
using unity::UnityEngine.AI;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Staff;

// Build a visual rig in the scene. Never instantiate a Clerk, its state machine,
// PhotonView, interaction scripts or inventory. All mesh references stay in game.
internal sealed class StaffAvatar : IDisposable
{
    private readonly GameObject root;
    private readonly Animator animator;
    private readonly NavMeshAgent? agent;
    private readonly EmployeeRole role;
    private StaffPose? latest;
    private Vector3? destination;
    private bool carrying;
    private uint gesture;

    public bool Alive => root && animator && root.activeInHierarchy;

    public StaffAvatar(EmployeeRole role, Clerk prefab, Vector3 start, bool authoritative)
    {
        this.role = role;
        root = new GameObject($"AllInOne.Staff.{role}");
        try
        {
            root.SetActive(false);
            root.transform.position = start;
            animator = CopyRig(prefab);
            if (authoritative)
            {
                agent = root.AddComponent<NavMeshAgent>();
                var original = prefab.m_NavmeshAgent;
                if (original)
                {
                    agent.agentTypeID = original.agentTypeID;
                    agent.areaMask = original.areaMask;
                    agent.radius = original.radius;
                    agent.height = original.height;
                    agent.baseOffset = original.baseOffset;
                    if (original.speed > 0) agent.speed = original.speed;
                }
                agent.stoppingDistance = 0.25f;
            }
            root.SetActive(true);
            if (!animator.isActiveAndEnabled || (agent != null && !agent.isOnNavMesh))
                throw new InvalidOperationException("Staff model or navigation unavailable.");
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
        int visible = 0;
        foreach (var skin in source.gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!skin.enabled || !skin.sharedMesh) continue;
            var view = bones[skin.transform.Pointer].gameObject.AddComponent<SkinnedMeshRenderer>();
            view.sharedMesh = skin.sharedMesh;
            view.sharedMaterials = skin.sharedMaterials;
            var mapped = skin.bones;
            for (int i = 0; i < mapped.Length; i++)
                if (mapped[i]) mapped[i] = bones[mapped[i].Pointer];
            view.bones = mapped;
            if (skin.rootBone) view.rootBone = bones[skin.rootBone.Pointer];
            view.localBounds = skin.localBounds;
            var parent = view.transform;
            while (parent != root.transform && parent.gameObject.activeSelf) parent = parent.parent;
            if (parent == root.transform) visible++;
        }
        if (visible == 0) throw new InvalidOperationException("No visible employee model.");
        var copy = bones[rig.transform.Pointer].gameObject.AddComponent<Animator>();
        copy.avatar = rig.avatar;
        copy.runtimeAnimatorController = rig.runtimeAnimatorController;
        copy.applyRootMotion = false;
        copy.fireEvents = false;
        return copy;
    }

    public bool MoveTo(Vector3 point)
    {
        if (agent == null || !agent.isOnNavMesh ||
            !NavMesh.SamplePosition(point, out var hit, 1.5f, agent.areaMask)) return false;
        var target = hit.position;
        if (Vector3.Distance(root.transform.position, target) <= agent.stoppingDistance + 0.15f)
        {
            if (agent.hasPath || agent.pathPending) agent.ResetPath();
            destination = null;
            return true;
        }
        if (destination == null || Vector3.Distance(destination.Value, target) > 0.1f ||
            (!agent.pathPending && !agent.hasPath))
        {
            if (agent.SetDestination(target)) destination = target;
        }
        return false;
    }

    public void Work(bool carryingBox)
    {
        carrying = carryingBox;
        gesture++;
        Animate(0, carrying, true);
    }

    public void Stop()
    {
        if (agent != null && agent.isOnNavMesh) agent.ResetPath();
        destination = null;
        carrying = false;
        Animate(0, false, false);
    }

    private void Animate(float speed, bool box, bool work)
    {
        animator.SetFloat(ClerkAnimationController.SpeedHash, speed);
        animator.SetBool(ClerkAnimationController.CarryBoxHash, box);
        if (work) animator.SetTrigger(ClerkAnimationController.RemoveLabelHash);
    }

    public StaffPose Read(long sequence)
    {
        var point = root.transform.position;
        return new StaffPose(role, sequence, point.x, point.y, point.z, root.transform.eulerAngles.y,
            agent!.velocity.magnitude, carrying, gesture);
    }

    public void Receive(StaffPose pose)
    {
        if (latest.HasValue && pose.Sequence <= latest.Value.Sequence) return;
        if (!latest.HasValue)
            root.transform.position = new Vector3(pose.X, pose.Y, pose.Z);
        latest = pose;
    }

    public void Update()
    {
        if (agent != null)
        {
            Animate(agent.velocity.magnitude, carrying, false);
            return;
        }
        if (latest is not StaffPose pose) return;
        float t = 1 - Mathf.Exp(-18 * Time.deltaTime);
        var target = new Vector3(pose.X, pose.Y, pose.Z);
        var tr = root.transform;
        tr.position = Vector3.Lerp(tr.position, target, t);
        tr.rotation = Quaternion.Slerp(tr.rotation, Quaternion.Euler(0, pose.Yaw, 0), t);
        Animate(Vector3.Distance(tr.position, target) < 0.005f ? 0 : pose.Speed, pose.Carrying,
            pose.Gesture != gesture);
        gesture = pose.Gesture;
    }

    public void Dispose()
    {
        if (!root) return;
        root.SetActive(false);
        Object.Destroy(root);
    }
}
