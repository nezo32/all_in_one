using System;

namespace UnityEngine
{
    public static class Time { public static float time; }
    public static class Mathf
    {
        public const float PI = MathF.PI;
        public static float Cos(float a) => MathF.Cos(a);
        public static float Sin(float a) => MathF.Sin(a);
    }

    public readonly record struct Vector2(float x, float y)
    {
        public float magnitude => MathF.Sqrt(x * x + y * y);
    }
    public readonly record struct Vector3(float x, float y, float z)
    {
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x+b.x, a.y+b.y, a.z+b.z);
        public static Vector3 operator *(Vector3 a, float n) => new(a.x*n, a.y*n, a.z*n);
        public float magnitude => MathF.Sqrt(x*x + y*y + z*z);
        public static float Distance(Vector3 a, Vector3 b) => (a + b * -1).magnitude;
    }
    public class Object
    {
        public static implicit operator bool(Object? obj) => obj != null;
    }
    public class Transform : Object { public Vector3 position; }
    public class GameObject
    {
        public readonly AI.NavMeshAgent Agent = new();
        public T AddComponent<T>() => (T)(object)Agent;
        public T GetComponentInChildren<T>(bool inactive) => (T)(object)Agent;
    }
}

namespace UnityEngine.AI
{
    public enum NavMeshPathStatus { PathComplete, PathPartial }
    public sealed class NavMeshQueryFilter { public int agentTypeID, areaMask; }
    public sealed class NavMeshPath { public NavMeshPathStatus status; public Vector3 target; }
    public readonly record struct Hit(Vector3 position);

    public static class NavMesh
    {
        public static bool Available = true, DoorClosed;
        public static bool SamplePosition(Vector3 point, out Hit hit, float radius, NavMeshQueryFilter filter)
        {
            hit = new Hit(point);
            return Available && filter.agentTypeID == 7 && filter.areaMask == 11;
        }
        public static bool CalculatePath(Vector3 from, Vector3 to, NavMeshQueryFilter filter, NavMeshPath path)
            => Available;
        public static bool Raycast(Vector3 from, Vector3 to, out Hit hit, NavMeshQueryFilter filter)
        {
            hit = default;
            return DoorClosed && (to.x < 8.2f) != (from.x < 8.2f);
        }
    }

    public sealed class NavMeshAgent : Object
    {
        public int agentTypeID, areaMask, obstacleAvoidanceType, avoidancePriority, attempts;
        public bool hasPath, pathPending, isPathStale, autoTraverseOffMeshLink, autoRepath, partial, reject;
        public bool isOnNavMesh = true;
        public float speed, stoppingDistance, height, radius, baseOffset, angularSpeed, acceleration;
        public Vector3 nextPosition, velocity, target;
        public float remainingDistance => Vector3.Distance(nextPosition, target);
        public NavMeshPathStatus pathStatus;
        public void ResetPath() => hasPath = false;
        public bool Raycast(Vector3 point, out Hit hit) =>
            NavMesh.Raycast(nextPosition, point, out hit, new NavMeshQueryFilter());
        public bool CalculatePath(Vector3 point, NavMeshPath path)
        {
            attempts++;
            path.status = partial || Raycast(point, out _) ? NavMeshPathStatus.PathPartial : NavMeshPathStatus.PathComplete;
            path.target = point;
            return true;
        }
        public bool SetPath(NavMeshPath path)
        {
            if (reject) return false;
            if (path.status != NavMeshPathStatus.PathComplete) throw new Exception("Partial route");
            target = path.target;
            return hasPath = true;
        }
    }
}
