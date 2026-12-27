namespace UnityEngine;

public readonly record struct Vector3(int Id);
public static class Time { public static float timeScale = 1; }
public class Object
{
    private static int nextId;
    public int InstanceId { get; init; } = System.Threading.Interlocked.Increment(ref nextId);
    public int GetInstanceID() => InstanceId;
    public static Object[] Scene = [];
    public static int Finds { get; private set; }
    public static T[] FindObjectsOfType<T>()
    {
        ++Finds;
        return System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OfType<T>(Scene));
    }
    public static implicit operator bool(Object? obj) => obj != null;
}
public sealed class Transform(Vector3 point) : Object { public Vector3 position => point; }
