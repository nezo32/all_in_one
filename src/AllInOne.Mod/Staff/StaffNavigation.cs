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
    private readonly EmployeeRole role;
    private readonly int areaMask;
    private readonly NavMeshPath path = new();
    private readonly RouteWatch watch = new();
    private Vector3? requested;
    private Vector3 target;
    private float retry, returnAt, checkStationAt;
    private StaffStation? station;
    private Quaternion? facing;
    public bool Idle { get; private set; }
    public string? Obstacle { get; private set; }
    public bool IsBlocked => retry > 0;
    public Vector3 Home { get; private set; }
    public bool Ready => agent && agent.isOnNavMesh;
    public float Speed => agent.velocity.magnitude;

    // Serialized references can be wired in Clerk.Awake, which we deliberately
    // never invoke on the catalog template.
    private static NavMeshAgent Source(Clerk prefab) => prefab.m_NavmeshAgent
        ? prefab.m_NavmeshAgent : prefab.gameObject.GetComponentInChildren<NavMeshAgent>(true);

    public static float Height(Clerk prefab)
    {
        var agent = Source(prefab);
        float height = agent ? agent.height * Math.Abs(agent.transform.lossyScale.y) : 0;
        return height > 0 && float.IsFinite(height) ? height : 1.8f;
    }

    // Furniture may invalidate an old position even though the same agent
    // can bind elsewhere. Reuse the one uncommitted model, never an actor
    // already walking a route or a client replica.
    public void Recover(GameObject root, Clerk prefab, StaffAvatar? other, Vector3 rejected, Quaternion rotation)
    {
        bool Bind(Vector3 point)
        {
            if (Vector3.Distance(point, rejected) < .05f) return false;
            root.SetActive(false);
            root.transform.SetPositionAndRotation(point, rotation);
            root.SetActive(true);
            return Ready;
        }
        if (!FindHome(role, prefab, other, out var home, Bind, out station)) return;
        Home = home;
        // Do not immediately turn toward the station or recompute the same
        // rejected side when restoring an idle worker.
        returnAt = Time.time + 1;
    }

    public static bool TryHome(EmployeeRole role, Clerk prefab, StaffAvatar? other, out Vector3 home) =>
        FindHome(role, prefab, other, out home, null, out _);

    private static bool FindHome(EmployeeRole role, Clerk prefab, StaffAvatar? other, out Vector3 home,
        Func<Vector3, bool>? bind, out StaffStation? workstation)
    {
        home = default;
        workstation = null;
        if (!prefab || !EmployeeManager.HasInstance) return false;
        var agent = Source(prefab);
        if (!agent || agent.areaMask == 0) return false;
        var station = StaffStation.Find(role);
        if (station is { } site &&
            TryNearby(site.Point, site.Yaw, site, agent.radius, agent.areaMask, other, out home, bind))
        {
            workstation = site;
            return true;
        }
        // A PC can still be in placement mode when the shop is loaded.
        // Use a free spot off the vanilla posts and walk over when ready.
        var posts = EmployeeManager.Instance.m_RestockerSpawnPositions;
        for (int i = 0; posts != null && i < posts.Length; ++i)
        {
            var post = posts[(i + (int)role) % posts.Length];
            if (post && TryNearby(post.position, (int)role * 180, station, agent.radius, agent.areaMask, other, out home, bind))
                return true;
        }
        return false;
    }

    private static bool TryNearby(Vector3 centre, float yaw, StaffStation? station,
        float radius, int areaMask, StaffAvatar? other, out Vector3 home, Func<Vector3, bool>? bind = null)
    {
        home = default;
        // The Steam IL2CPP build retains the int overloads. The filter overload
        // and agentTypeID getter are reconstructed bindings in its interop DLL.
        if (!NavMesh.SamplePosition(centre, out var anchor, 2, areaMask) ||
            Math.Abs(anchor.position.y - centre.y) > 1.9f) return false;
        var manager = EmployeeManager.Instance;
        var posts = manager.m_RestockerSpawnPositions;
        var path = new NavMeshPath();
        var clerks = manager.m_ActiveRestockers;
        var players = PlayerManager.HasInstance ? PlayerManager.Instance.PlayerInstances : null;
        bool Free(Vector3 point)
        {
            bool Near(Vector3 p) => !RouteWatch.Separated(point.x - p.x, point.z - p.z, radius);
            if (Near(centre) || station?.Reserved(point, radius) == true) return false;
            if (other is { Alive: true } && (Near(other.Position) || Near(other.Home))) return false;
            if (posts != null)
                foreach (var post in posts) if (post && Near(post.position)) return false;
            if (clerks != null)
                for (int i = 0; i < clerks.Count; i++)
                    if (clerks[i] && Near(clerks[i].transform.position)) return false;
            if (players != null)
                for (int i = 0; i < players.Count; i++)
                    if (players[i] && Near(players[i].transform.position)) return false;
            return true;
        }

        // Prefer either side over standing between the player and their work.
        ReadOnlySpan<int> directions = stackalloc int[] { 0, 4, -1, 5, -2, 1, 3, 2 };
        for (int j = 0; j < 24; ++j)
        {
            float angle = (directions[j % 8] * 45 - yaw) * Mathf.PI / 180;
            var offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (1.2f + j / 8);
            if (!NavMesh.SamplePosition(anchor.position + offset, out var hit, .65f, areaMask) ||
                !Free(hit.position) || !NavMesh.CalculatePath(anchor.position, hit.position, areaMask, path) ||
                path.status != NavMeshPathStatus.PathComplete ||
                (station?.Point == centre && path.corners is not { Length: 2 }) ||
                (bind != null && !bind(hit.position))) continue;
            home = hit.position;
            return true;
        }
        return false;
    }

    public StaffNavigation(GameObject root, Clerk prefab, Vector3 start, EmployeeRole role, bool idle = true)
    {
        this.role = role;
        Idle = idle;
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
        if (Idle) return;
        Clear();
        Idle = true;
        returnAt = Time.time + 1;
    }

    public void Update(StaffAvatar? other)
    {
        if (Idle && Time.time >= returnAt)
        {
            if (Time.time >= checkStationAt && EmployeeManager.HasInstance)
            {
                checkStationAt = Time.time + 2;
                var current = StaffStation.Find(role);
                if (current == null) station = null;
                else if ((current != station || IsBlocked) &&
                    TryNearby(current.Value.Point, current.Value.Yaw, current, agent.radius, areaMask, other, out var home)
                    && (Vector3.Distance(agent.transform.position, home) < .05f || Calculate(home)))
                {
                    station = current;
                    Home = home;
                }
            }
            if (Navigate(Home))
            {
                returnAt = Time.time + 2;
                if (station is { } site)
                {
                    var here = agent.transform.position;
                    var look = new Vector3(site.Point.x - here.x, 0, site.Point.z - here.z);
                    if (look.magnitude > .1f) Face(Quaternion.LookRotation(look));
                }
            }
        }
        if (facing is { } direction)
            agent.transform.rotation = Quaternion.RotateTowards(agent.transform.rotation, direction, 360 * Time.deltaTime);
    }

    public bool MoveTo(Vector3 point)
    {
        Idle = false;
        if (!Navigate(point)) return false;
        if (facing == null && StaffStation.Facing(role, point) is float yaw)
            Face(Quaternion.Euler(0, yaw, 0));
        return true;
    }

    private void Face(Quaternion direction)
    {
        agent.updateRotation = false;
        facing = direction;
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
            facing = null;
            agent.updateRotation = true;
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
