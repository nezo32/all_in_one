using System;
using System.Linq;

namespace UnityEngine;

public class Object
{
    private static int next;
    private readonly int id = ++next;
    public int GetInstanceID() => id;
    public static implicit operator bool(Object? value) => value != null;
    public T TryCast<T>() where T : class => (this as T)!;
    public T? GetComponentInParent<T>() where T : class => this as T;

    public static Object[] Scene = [];
    public static int Searches;
    public static T[] FindObjectsOfType<T>() => Scene.OfType<T>().ToArray();
    public static T[] FindObjectsOfType<T>(bool includeInactive)
    {
        if (!includeInactive) throw new InvalidOperationException();
        ++Searches;
        return Scene.OfType<T>().ToArray();
    }
}

public static class Time { public static float timeScale => 1; }
public static class Cursor { public static bool visible => false; }

public sealed class GameObject(params Object[] parts) : Object
{
    public int Scans { get; private set; }
    public T[] GetComponentsInChildren<T>(bool includeInactive)
    {
        if (!includeInactive) throw new InvalidOperationException();
        ++Scans;
        return parts.OfType<T>().ToArray();
    }
    public T GetComponentInChildren<T>(bool includeInactive) =>
        GetComponentsInChildren<T>(includeInactive).FirstOrDefault()!;
}

public struct Vector3(float x, float y, float z)
{
    public float x = x, y = y, z = z;
    public static Vector3 right => new(1, 0, 0);
    public static Vector3 forward => new(0, 0, 1);
    public static Vector3 up => new(0, 1, 0);
    public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    public readonly float sqrMagnitude => Dot(this, this);
    public readonly float magnitude => MathF.Sqrt(sqrMagnitude);
    public readonly Vector3 normalized => this * (1 / magnitude);
    public static Vector3 operator *(Vector3 a, float b) => new(a.x * b, a.y * b, a.z * b);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
}

public sealed class Transform : Object
{
    public Vector3 position;
    public Vector3 right => Vector3.right;
    public Vector3 forward => Vector3.forward;
    public Vector3 TransformPoint(Vector3 v) => v;
    public Vector3 TransformVector(Vector3 v) => v;
}

public sealed class BoxCollider : Object
{
    public Transform transform = new();
    public Vector3 size, center;
}
