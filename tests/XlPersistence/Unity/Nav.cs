namespace UnityEngine.AI;

public enum NavMeshPathStatus { PathComplete, PathPartial }
public class NavMeshPath { public NavMeshPathStatus status; }
public readonly record struct NavMeshHit(Vector3 position);

public static class NavMesh
{
    public static bool Isolated;
    public static bool SamplePosition(Vector3 point, out NavMeshHit sample, float radius, int mask)
    {
        sample = new(new(point.x, 0, point.z));
        return true;
    }
    public static bool CalculatePath(Vector3 from, Vector3 to, int mask, NavMeshPath path)
    {
        path.status = Isolated ? NavMeshPathStatus.PathPartial : NavMeshPathStatus.PathComplete;
        return true;
    }
}
