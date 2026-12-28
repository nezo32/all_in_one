using System;

namespace UnityEngine;

public class Object
{
    public bool Destroyed;
    public static implicit operator bool(Object? obj) => obj is { Destroyed: false };
    public static void Destroy(Object obj) => obj.Destroyed = true;
}

public class MonoBehaviour : Object
{
    public MonoBehaviour(IntPtr pointer) { }
}

public readonly record struct Vector3(float x, float y, float z)
{
    public float sqrMagnitude => x * x + y * y + z * z;
}
