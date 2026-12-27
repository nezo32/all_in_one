namespace UnityEngine;

public static class Time { public static float timeScale = 1; }
public readonly record struct Vector3(int Id)
{
    public float x => Id;
    public float y => 0;
    public float z => 0;
    public static float Distance(Vector3 a, Vector3 b) => System.Math.Abs(a.Id - b.Id);
    public static Vector3 up => new(0);
    public static Vector3 operator +(Vector3 position, Vector3 delta) => new(position.Id + delta.Id);
}
public struct Quaternion { public static Quaternion identity => new(); }
public class Object
{
    public static implicit operator bool(Object? value) => value != null;
    public object? Child { get; set; }
    public T GetComponentInChildren<T>(bool includeInactive) => (T)Child!;
    public T[] GetComponentsInChildren<T>(bool includeInactive) =>
        Child is T[] children ? children : Child is T child ? [child] : [];
}
public sealed class GameObject : Object
{
    public string name => "bag";
    public T GetComponent<T>() => (T)Child!;
}
public sealed class Transform : Object { public Vector3 position { get; set; } }
public sealed class Rigidbody : Object
{
    public bool isKinematic { get; set; }
    public Vector3 linearVelocity { get; set; }
    public Vector3 angularVelocity { get; set; }
}
