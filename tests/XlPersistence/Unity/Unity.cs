using System.Linq;
using Numerics = System.Numerics;

namespace UnityEngine;

public static class Time { public static int frameCount; }

public readonly record struct Vector3(float x, float y, float z)
{
    public float sqrMagnitude => x * x + y * y + z * z;
    public float magnitude => System.MathF.Sqrt(sqrMagnitude);
    public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x*b.x, a.y*b.y, a.z*b.z);
    public static Vector3 down => new(0, -1, 0);
    public static Vector3 operator *(Vector3 a, float b) => new(a.x * b, a.y * b, a.z * b);
    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
}

public readonly record struct Quaternion(float x, float y, float z, float w)
{
    public static Quaternion identity => new(0, 0, 0, 1);
    public static float Dot(Quaternion a, Quaternion b) => a.x*b.x + a.y*b.y + a.z*b.z + a.w*b.w;
    public static Vector3 operator *(Quaternion q, Vector3 p)
    {
        var v = Numerics.Vector3.Transform(new Numerics.Vector3(p.x, p.y, p.z), new Numerics.Quaternion(q.x, q.y, q.z, q.w));
        return new Vector3(v.X, v.Y, v.Z);
    }
}

public class Object
{
    public static Object[] Scene = [];
    public static T[] FindObjectsOfType<T>() => Scene.OfType<T>().ToArray();
    public static implicit operator bool(Object? obj) => obj != null;
    public T? TryCast<T>() where T : Object => this as T;
}

public sealed class Transform : Object
{
    public Vector3 position;
    public Quaternion rotation;
    public Vector3 lossyScale = new(1, 1, 1);
}

public class Collider : Object { public Transform transform = new(); public bool isTrigger; }
public class BoxCollider : Collider { public Vector3 center; public Vector3 size = new(1, 1, 1); }
public readonly record struct Bounds(Vector3 center, Vector3 size)
{
    public Vector3 extents => size * .5f;
    public bool Intersects(Bounds other)
    {
        var diff = center - other.center;
        var sum = extents + other.extents;
        return System.MathF.Abs(diff.x) < sum.x && System.MathF.Abs(diff.y) < sum.y && System.MathF.Abs(diff.z) < sum.z;
    }
}
public enum QueryTriggerInteraction { Ignore }
public readonly record struct RaycastHit(Vector3 point, Vector3 normal, bool rigidbody);
public static class Physics
{
    public static bool Blocked, MissingFloor, OnVehicle, Slope;
    public static void SyncTransforms() { }
    public static int OverlapBoxNonAlloc(Vector3 pos, Vector3 extent, object colliders, Quaternion rot, int mask,
        QueryTriggerInteraction query) => Blocked ? 1 : 0;
    public static bool Raycast(Vector3 point, Vector3 direction, out RaycastHit hit, float distance, int mask,
        QueryTriggerInteraction query)
    {
        hit = new(new(point.x, 0, point.z), new(0, Slope ? .9f : 1, 0), OnVehicle);
        return !MissingFloor;
    }
}

public static class Debug
{
    public static void LogWarning(object warning) { }
}
