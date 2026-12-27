namespace UnityEngine;

public enum HumanBodyBones { Head, Spine, LeftUpperArm, RightUpperArm, LeftUpperLeg, RightUpperLeg }
public enum RenderMode { WorldSpace }
public enum QueryTriggerInteraction { Ignore }
public readonly record struct Color32(byte R, byte G, byte B, byte A);
public readonly struct Color { public static Color white => new(); }
public sealed class Canvas : Component { public RenderMode renderMode; }
public sealed class RectTransform : Transform { public Vector2 sizeDelta, anchoredPosition; }

public sealed class Camera : Component
{
    public static Camera main = null!;
    public float fieldOfView;
    // Test view faces +Z. The label uses only the projected depth.
    public Vector3 WorldToViewportPoint(Vector3 point) => new(.5f, .5f, point.z - transform.position.z);
}

public static class Physics
{
    public const int DefaultRaycastLayers = -5;
    public static bool Occluded;
    public static bool Linecast(Vector3 from, Vector3 to, int mask, QueryTriggerInteraction triggers) => Occluded;
}
