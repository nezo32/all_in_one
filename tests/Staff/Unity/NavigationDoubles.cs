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
    // Deliberately expose only the methods retained in the Steam IL2CPP build.
    public sealed class NavMeshPath
    {
        public NavMeshPathStatus status;
        public Vector3 target;
        public Vector3[] corners = [];
    }
    public readonly record struct Hit(Vector3 position);

    public static class NavMesh
    {
        public static bool Available = true, DoorClosed, Detour, Partial;
        public static int LastMask, Samples;
        public static bool SamplePosition(Vector3 point, out Hit hit, float radius, int areaMask)
        {
            Samples++;
            hit = new Hit(point);
            return Available && areaMask == 11;
        }
        public static bool CrossesDoor(Vector3 from, Vector3 to) => (to.x < 8.2f) != (from.x < 8.2f);
        public static bool CalculatePath(Vector3 from, Vector3 to, int areaMask, NavMeshPath path)
        {
            LastMask = areaMask;
            path.status = Partial || (DoorClosed && CrossesDoor(from, to))
                ? NavMeshPathStatus.PathPartial : NavMeshPathStatus.PathComplete;
            path.target = to;
            path.corners = Detour && CrossesDoor(from, to) ? [from, new Vector3(8, 0, 4), to] : [from, to];
            return Available && areaMask == 11;
        }
    }

    public sealed class NavMeshAgent : Object
    {
        public int areaMask = -1, attempts;
        public bool hasPath, pathPending, partial, reject;
        public bool isOnNavMesh = true;
        public float speed, stoppingDistance, radius, acceleration;
        public Vector3 velocity, target;
        public readonly Transform transform = new();
        public float remainingDistance => Vector3.Distance(transform.position, target);
        public NavMeshPathStatus pathStatus;
        public void ResetPath() => hasPath = false;
        public bool CalculatePath(Vector3 point, NavMeshPath path)
        {
            attempts++;
            path.status = partial || (NavMesh.DoorClosed && NavMesh.CrossesDoor(transform.position, point))
                ? NavMeshPathStatus.PathPartial : NavMeshPathStatus.PathComplete;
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
