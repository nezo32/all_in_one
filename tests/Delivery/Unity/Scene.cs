using System;

namespace UnityEngine
{
    public class Object
    {
        public static implicit operator bool(Object? obj) => obj != null;
    }

    public struct Vector3(float x, float y, float z)
    {
        public float x = x, y = y, z = z;
        public static Vector3 up => new(0, 1, 0);
        public static Vector3 down => new(0, -1, 0);
        public static Vector3 forward => new(0, 0, 1);
        public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x*b.x, a.y*b.y, a.z*b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x+b.x, a.y+b.y, a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => a + b * -1;
        public static Vector3 operator *(Vector3 a, float s) => new(a.x*s, a.y*s, a.z*s);
        public float sqrMagnitude => x*x + y*y + z*z;
    }

    public readonly record struct Quaternion(bool Tilted = false)
    {
        public static Quaternion identity => new();
        public static Vector3 operator *(Quaternion q, Vector3 v) => q.Tilted ? Vector3.down : v;
        public static float Dot(Quaternion a, Quaternion b) => 1;
    }

    public readonly record struct Bounds(Vector3 center, Vector3 size)
    {
        public Vector3 extents => size * .5f;
        public Vector3 min => center - extents;
        public Vector3 max => center + extents;
        public bool Intersects(Bounds other) =>
            min.x <= other.max.x && max.x >= other.min.x &&
            min.y <= other.max.y && max.y >= other.min.y &&
            min.z <= other.max.z && max.z >= other.min.z;
    }

    public class Transform : Object
    {
        public Vector3 position;
        public Vector3 lossyScale = new(1, 1, 1);
        public bool QuarterTurn;
        public Vector3 TransformPoint(Vector3 local)
        {
            var p = Vector3.Scale(local, lossyScale);
            return position + (QuarterTurn ? new Vector3(p.z, p.y, -p.x) : p);
        }
        public Vector3 InverseTransformPoint(Vector3 world)
        {
            var p = world - position;
            if (QuarterTurn) p = new Vector3(-p.z, p.y, p.x);
            return new Vector3(p.x / lossyScale.x, p.y / lossyScale.y, p.z / lossyScale.z);
        }
    }
    public readonly record struct Rect(float x, float y, float width, float height)
    {
        public static implicit operator Rect((float Width, float Height) size) =>
            new(-size.Width / 2, -size.Height / 2, size.Width, size.Height);
    }
    public class Collider : Object { }
    public class BoxCollider(Transform root) : Collider
    {
        public Transform transform = root;
        public Vector3 center, size;
        public bool isTrigger;
        public T? TryCast<T>() where T : class => this as T;
    }

    public enum QueryTriggerInteraction { Ignore }
    public readonly record struct RaycastHit(Vector3 point, Vector3 normal, Object? rigidbody);
    public static class Physics
    {
        public static Func<Vector3, float?> Floor = _ => 0;
        public static Func<Bounds, bool> Blocked = _ => false;
        private static Collider[]? buffer;
        public static void SyncTransforms() => buffer = null;
        public static bool Raycast(Vector3 from, Vector3 direction, out RaycastHit hit, float distance,
            int mask, QueryTriggerInteraction triggers)
        {
            var y = Floor(from);
            hit = new RaycastHit(new Vector3(from.x, y ?? 0, from.z), Vector3.up, null);
            return from.y >= y && from.y - distance <= y;
        }
        public static int OverlapBoxNonAlloc(Vector3 center, Vector3 extents, Collider[] results,
            Quaternion rotation, int mask, QueryTriggerInteraction triggers)
        {
            buffer ??= results;
            if (results.Length != 1 || results != buffer || rotation != Quaternion.identity ||
                mask != -1 || triggers != QueryTriggerInteraction.Ignore)
                throw new InvalidOperationException("Unexpected overlap query or per-cell buffer");
            return Blocked(new Bounds(center, extents * 2)) ? 1 : 0;
        }
    }
}

namespace UnityEngine.AI
{
    public enum NavMeshPathStatus { PathComplete, PathPartial }
    public sealed class NavMeshPath
    {
        public NavMeshPathStatus status;
        public Vector3[] corners = [];
    }
    public sealed class NavMeshAgent : Object { public int areaMask = -1; }
    public readonly record struct NavMeshHit(Vector3 position);
    public static class NavMesh
    {
        public static int Areas = -1;
        public static float Elevation, Drift;
        public static Func<Vector3, Vector3, bool> Route = (_, _) => true;
        public static Func<Vector3, Vector3, Vector3[]> Corners = (from, to) => [from, to];
        public static bool SamplePosition(Vector3 p, out NavMeshHit hit, float radius, int mask)
        {
            if (mask != Areas || mask == 0) throw new InvalidOperationException("Wrong sample areas");
            hit = new NavMeshHit(new Vector3(p.x, Elevation, p.z + (radius < 1 ? Drift : 0)));
            return Math.Abs(p.y - Elevation) <= radius;
        }
        public static bool CalculatePath(Vector3 from, Vector3 to, int mask, NavMeshPath path)
        {
            if (mask != Areas || mask == 0) throw new InvalidOperationException("Wrong route areas");
            path.status = Route(from, to) ? NavMeshPathStatus.PathComplete : NavMeshPathStatus.PathPartial;
            path.corners = Corners(from, to);
            return true;
        }
    }
}
