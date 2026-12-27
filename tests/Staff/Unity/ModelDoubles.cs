using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off, On, ShadowsOnly }
}

namespace UnityEngine
{
    // Staff movement is horizontal. The fixture only needs a yaw angle.
    public readonly record struct Quaternion(float Yaw)
    {
        public Vector3 eulerAngles => new(0, Yaw, 0);
        public static Quaternion Euler(float x, float y, float z) => new(y);
        public static Quaternion LookRotation(Vector3 v) => new(MathF.Atan2(v.x, v.z) * 180 / MathF.PI);
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => new(a.Yaw + (b.Yaw - a.Yaw) * t);
        public static Quaternion RotateTowards(Quaternion a, Quaternion b, float step) =>
            new(a.Yaw + Math.Clamp(b.Yaw - a.Yaw, -step, step));
    }

    public class Object
    {
        private static int serial;
        public readonly IntPtr Pointer = ++serial;
        public bool Destroyed;
        public static implicit operator bool(Object? obj) => obj is { Destroyed: false };
        public static T[] FindObjectsOfType<T>() => Array.Empty<T>();
        public static void Destroy(Object target) => target.Destroyed = true;
    }

    public class Transform : Object
    {
        public GameObject gameObject = null!;
        public Vector3 position, localPosition, localScale = Vector3.one;
        public Quaternion rotation, localRotation;
        public Vector3 forward => new(0, 0, 1);
        public Vector3 up => Vector3.up;
        public Vector3 lossyScale => localScale;
        public Vector3 TransformPoint(Vector3 point)
        {
            var p = localPosition + new Vector3(point.x * localScale.x, point.y * localScale.y, point.z * localScale.z);
            return parent ? parent.TransformPoint(p) : position + p;
        }
        public void SetPositionAndRotation(Vector3 point, Quaternion facing) => (position, rotation) = (point, facing);
        public Vector3 eulerAngles => rotation.eulerAngles;
        public string name => gameObject.name;
        public Transform parent = null!;
        public readonly List<Transform> Children = new();
        public int childCount => Children.Count;
        public Transform GetChild(int i) => Children[i];
        public void SetParent(Transform node, bool preserve) { parent = node; parent.Children.Add(this); }
        public bool IsChildOf(Transform node) => this == node || parent != null && parent.IsChildOf(node);
    }

    public sealed class GameObject : Object
    {
        public static readonly List<GameObject> Roots = new();
        public static Action? OnSpawn;
        public readonly AI.NavMeshAgent Agent;
        public readonly Transform transform;
        public readonly string name;
        public bool activeSelf = true;
        public bool activeInHierarchy => activeSelf &&
            (transform.parent == null || transform.parent.gameObject.activeInHierarchy);
        private readonly List<Component> parts = new();

        public GameObject(string name = "", Type? type = null)
        {
            this.name = name;
            transform = type == typeof(RectTransform) ? new RectTransform() : new Transform();
            transform.gameObject = this;
            Agent = new() { transform = transform };
            if (name.StartsWith("AllInOne.Staff.")) Roots.Add(this);
        }
        public void SetActive(bool active)
        {
            activeSelf = active;
            if (active && Roots.Contains(this)) OnSpawn?.Invoke();
        }
        public T AddComponent<T>() where T : new()
        {
            if (typeof(T) == typeof(AI.NavMeshAgent)) return (T)(object)Agent;
            var component = new T();
            var part = (Component)(object)component;
            part.gameObject = this;
            parts.Add(part);
            return component;
        }
        public T GetComponent<T>() => transform is T t ? t : parts.OfType<T>().FirstOrDefault()!;
        public T[] GetComponentsInChildren<T>(bool inactive) => parts.OfType<T>()
            .Concat(transform.Children.SelectMany(child => child.gameObject.GetComponentsInChildren<T>(inactive))).ToArray();
        public T GetComponentInChildren<T>(bool inactive) => typeof(T) == typeof(AI.NavMeshAgent)
            ? (T)(object)Agent : GetComponentsInChildren<T>(inactive).FirstOrDefault()!;
    }

    public class Component : Object
    {
        public GameObject gameObject = null!;
        public Transform transform => gameObject.transform;
    }
    public sealed class Mesh : Object { public int blendShapeCount, vertexCount = 3; public Bounds bounds; }
    public readonly record struct Bounds(Vector3 min, Vector3 max)
    {
        public Vector3 size => max + min * -1;
    }
    public class Renderer : Component
    {
        public Bounds bounds;
        public Object[] sharedMaterials = [new()];
        public bool enabled = true, forceRenderingOff, receiveShadows, isVisible;
        public ShadowCastingMode shadowCastingMode;
    }
    public sealed class MeshRenderer : Renderer { }
    public sealed class MeshFilter : Component { public Mesh sharedMesh = null!; }
    public sealed class SkinnedMeshRenderer : Renderer
    {
        public Mesh sharedMesh = null!;
        public Transform[] bones = [];
        public Transform rootBone = null!;
        public Bounds localBounds;
        public bool updateWhenOffscreen;
        private readonly Dictionary<int, float> weights = new();
        public void SetBlendShapeWeight(int i, float value) => weights[i] = value;
        public float GetBlendShapeWeight(int i) => weights.GetValueOrDefault(i);
    }
    public sealed class Animator : Component
    {
        public Transform? Head { get; set; }
        public bool isHuman => Head != null;
        public readonly Dictionary<HumanBodyBones, Transform> Joints = new();
        public bool Uninitialized;
        public Transform? GetBoneTransform(HumanBodyBones bone) =>
            Uninitialized ? throw new InvalidOperationException("Uninitialized animator") :
                bone == HumanBodyBones.Head ? Head : Joints.GetValueOrDefault(bone);
        public Object avatar = null!, runtimeAnimatorController = null!;
        public bool applyRootMotion, isActiveAndEnabled = true, carrying;
        public float speed;
        public int work;
        public void SetFloat(int key, float value) { if (key != 1) throw new Exception(); speed = value; }
        public void SetBool(int key, bool value) { if (key != 2) throw new Exception(); carrying = value; }
        public void SetTrigger(int key) { if (key != 3) throw new Exception(); work++; }
    }
}
