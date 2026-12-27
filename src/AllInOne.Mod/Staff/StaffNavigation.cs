extern alias unity;

using System;
using AllInOne.Core.Employees;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Staff;

internal sealed class StaffNavigation
{
    private readonly NavMeshAgent agent;
    private readonly int areaMask;
    private readonly NavMeshPath path = new();
    private readonly RouteWatch watch = new();
    private Vector3? requested;
    private Vector3 target;
    private float retry, returnAt;
    private bool idle = true;
    public string? Obstacle { get; private set; }
    public bool IsBlocked => retry > 0;
    public Vector3 Home { get; }
    public bool Ready => agent && agent.isOnNavMesh;
    public float Speed => agent.velocity.magnitude;

    // Serialized references can be wired in Clerk.Awake, which we deliberately
    // never invoke on the catalog template.
    private static NavMeshAgent Source(Clerk prefab) => prefab.m_NavmeshAgent
        ? prefab.m_NavmeshAgent : prefab.gameObject.GetComponentInChildren<NavMeshAgent>(true);

    // Reserve neither the actual vanilla post nor the other role's home while
    // that role is away on a job. A single native post can serve as both anchors.
    public static bool TryHome(EmployeeRole role, Clerk prefab, StaffAvatar? other, out Vector3 home)
    {
        home = default;
        if (!prefab || !EmployeeManager.HasInstance) return false;
        var manager = EmployeeManager.Instance;
        var posts = manager.m_RestockerSpawnPositions;
        var agent = Source(prefab);
        if (!agent || posts == null || posts.Length == 0) return false;
        // The Steam IL2CPP build retains the int overloads. The filter overload
        // and agentTypeID getter are reconstructed bindings in its interop DLL.
        int areaMask = agent.areaMask;
        if (areaMask == 0) return false;
        var path = new NavMeshPath();
        var clerks = manager.m_ActiveRestockers;
        float radius = agent.radius;
        bool Free(Vector3 point)
        {
            bool Near(Vector3 p) => !RouteWatch.Separated(point.x - p.x, point.z - p.z, radius);
            if (other is { Alive: true } && (Near(other.Position) || Near(other.Home))) return false;
            foreach (var post in posts) if (post && Near(post.position)) return false;
            if (clerks != null)
                for (int i = 0; i < clerks.Count; i++)
                    if (clerks[i] && Near(clerks[i].transform.position)) return false;
            return true;
        }

        for (int i = 0; i < posts.Length; ++i)
        {
            var post = posts[(i + (int)role) % posts.Length];
            if (!post || !NavMesh.SamplePosition(post.position, out var anchor, 3, areaMask)) continue;
            for (int j = 0; j < 24; ++j)
            {
                float angle = (j + (int)role * 4) * Mathf.PI / 4;
                var offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (1.2f + j / 8);
                if (!NavMesh.SamplePosition(anchor.position + offset, out var hit, .65f, areaMask) ||
                    !Free(hit.position) || !NavMesh.CalculatePath(anchor.position, hit.position, areaMask, path) ||
                    path.status != NavMeshPathStatus.PathComplete) continue;
                home = hit.position;
                return true;
            }
        }
        return false;
    }

    public StaffNavigation(GameObject root, Clerk prefab, Vector3 start)
    {
        Home = start;
        var original = Source(prefab);
        areaMask = original.areaMask;
        agent = root.AddComponent<NavMeshAgent>();
        // Use the default agent type paired with the static int overloads.
        // Restrict paths explicitly if the template has a narrower area mask.
        agent.radius = original.radius;
        if (original.acceleration > 0) agent.acceleration = original.acceleration;
        var speeds = prefab.m_RestockerWalkingSpeeds;
        var speed = speeds != null && speeds.Count > 0 && speeds[0] > 0 ? speeds[0] : original.speed;
        if (speed > 0) agent.speed = speed;
        agent.stoppingDistance = Math.Clamp(original.stoppingDistance, .15f, .3f);
    }

    public void ReturnHome()
    {
        if (idle) return;
        Clear();
        idle = true;
        returnAt = Time.time + 1;
    }

    public void Update()
    {
        if (idle && Time.time >= returnAt && Navigate(Home)) returnAt = Time.time + 2;
    }

    public bool MoveTo(Vector3 point)
    {
        idle = false;
        return Navigate(point);
    }

    private void Clear()
    {
        if (Ready && (agent.hasPath || agent.pathPending)) agent.ResetPath();
        requested = null;
        Obstacle = null;
        retry = 0;
    }

    private bool Navigate(Vector3 point)
    {
        if (!Ready) { Obstacle = "Нет доступа к маршруту"; return false; }
        float now = Time.time;
        bool changed = requested == null || Vector3.Distance(requested.Value, point) > .08f;
        if (changed)
        {
            Clear();
            requested = point;
        }
        if (now < retry) return false;
        bool detour = false;
        if (!changed && retry == 0)
        {
            if (AtTarget() && Project(point, out var current) && CanReach(current)) return Arrive();
            if (!watch.Stalled(agent.remainingDistance, now) &&
                (agent.pathPending || (agent.hasPath &&
                    agent.pathStatus == NavMeshPathStatus.PathComplete))) return false;
            if (agent.hasPath || agent.pathPending) agent.ResetPath();
            detour = true;
        }

        retry = 0;
        watch.Begin(now, detour);
        // Slot interaction positions can be vertically offset from the floor.
        // Keep the actual interaction local and never accept a partial path.
        if (Project(point, out var centre))
        {
            for (int i = 0; i < 9; ++i)
            {
                var candidate = centre;
                if (i != (detour ? 8 : 0))
                {
                    float angle = (i + watch.Detours) * Mathf.PI / 4;
                    var offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * .65f;
                    if (!NavMesh.SamplePosition(centre + offset, out var side, .25f, areaMask) ||
                        !Direct(centre, side.position) ||
                        new Vector2(side.position.x - point.x, side.position.z - point.z).magnitude > .9f)
                        continue;
                    candidate = side.position;
                }
                target = candidate;
                if (AtTarget() && CanReach(centre)) return Arrive();
                if (!Calculate(target) || !agent.SetPath(path)) continue;
                Obstacle = detour ? "Обходит препятствие" : null;
                return false;
            }
        }
        Obstacle = "Нет пути к цели";
        retry = now + 1;
        return false;
    }

    private bool Project(Vector3 point, out Vector3 centre)
    {
        bool found = NavMesh.SamplePosition(point, out var hit, 2, areaMask);
        centre = hit.position;
        return found && Math.Abs(centre.y - point.y) < 1.9f &&
            new Vector2(centre.x - point.x, centre.z - point.z).magnitude <= .8f;
    }

    private bool Calculate(Vector3 point) =>
        agent.CalculatePath(point, path) && path.status == NavMeshPathStatus.PathComplete &&
        (agent.areaMask == areaMask ||
            (NavMesh.CalculatePath(agent.transform.position, point, areaMask, path) &&
                path.status == NavMeshPathStatus.PathComplete));

    // Both NavMesh raycasts use reconstructed injections on this build. For a
    // short interaction require a complete path with no intervening corner.
    private bool Direct(Vector3 from, Vector3 to) =>
        Vector3.Distance(from, to) < .001f ||
        (NavMesh.CalculatePath(from, to, areaMask, path) && path.status == NavMeshPathStatus.PathComplete &&
            path.corners is { Length: 2 });

    // A door can close between a side approach and the interaction point
    // while the employee is walking, or between arrival and the stock check.
    private bool CanReach(Vector3 centre) =>
        Direct(agent.transform.position, centre) && Direct(target, centre);

    private bool AtTarget()
    {
        var here = agent.transform.position;
        return Math.Abs(here.y - target.y) <= .45f &&
            new Vector2(here.x - target.x, here.z - target.z).magnitude <= agent.stoppingDistance + .13f &&
            Direct(here, target);
    }

    private bool Arrive()
    {
        // The picker verifies the same point again when re-reading stock.
        // Keep the reached side approach until the requested slot changes.
        if (agent.hasPath || agent.pathPending) agent.ResetPath();
        Obstacle = null;
        return true;
    }
}
