using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public class Object
    {
        private static int next;
        private int id = ++next;
        public int GetInstanceID() => id;
        public string name = "";
        public bool Destroyed;
        public static implicit operator bool(Object? value) => value is { Destroyed: false };
        public T TryCast<T>() where T : class => (this as T)!;
        public static T[] FindObjectsOfType<T>(bool includeInactive) => throw new NotSupportedException();

        public static Object Instantiate(Object source)
        {
            var copy = (Object)source.MemberwiseClone();
            copy.id = ++next;
            return copy;
        }

        public static Object Instantiate(Object source, Transform parent, bool worldPositionStays)
        {
            if (worldPositionStays || parent.gameObject.activeInHierarchy) throw new InvalidOperationException();
            var clone = ((GameObject)source).CloneFixture();
            clone.transform.SetParent(parent, false);
            return clone;
        }

        public static void Destroy(Object value)
        {
            value.Destroyed = true;
            if (value is GameObject root)
            {
                foreach (var item in root.Parts) item.Destroyed = true;
                foreach (var child in root.transform.Children) Destroy(child.gameObject);
            }
        }
        public static void DestroyImmediate(Object value)
        {
            if (value is not Component part || part.gameObject.activeInHierarchy) throw new InvalidOperationException();
            Destroy(value);
        }
    }

    public sealed class GameObject : Object
    {
        public static readonly List<GameObject> Created = [];
        internal readonly List<Component> Parts = [];
        public Transform transform { get; }
        public bool activeSelf { get; private set; } = true;
        public bool activeInHierarchy => activeSelf && (transform.parent?.gameObject.activeInHierarchy ?? true);
        public Func<GameObject> CloneFixture = null!;
        public GameObject(string name)
        {
            this.name = name;
            transform = AddComponent<Transform>();
            Created.Add(this);
        }
        public static GameObject CreatePrimitive(PrimitiveType type) => throw new NotSupportedException();
        public void SetActive(bool active) => activeSelf = active;
        public T AddComponent<T>() where T : Component, new()
        {
            var part = new T { gameObject = this };
            Parts.Add(part);
            return part;
        }
        public T[] GetComponents<T>() => Parts.Where(part => part).OfType<T>().ToArray();
        public T GetComponent<T>() => GetComponents<T>().FirstOrDefault()!;
        public T[] GetComponentsInChildren<T>(bool includeInactive)
        {
            if (!includeInactive) throw new InvalidOperationException();
            return GetComponents<T>().Concat(transform.Children.SelectMany(child =>
                child.gameObject.GetComponentsInChildren<T>(true))).ToArray();
        }
        public T GetComponentInChildren<T>(bool includeInactive) =>
            GetComponentsInChildren<T>(includeInactive).FirstOrDefault()!;
    }

    public class Component : Object
    {
        public GameObject gameObject = null!;
        public Transform transform => gameObject.transform;
        public T GetComponentInChildren<T>(bool includeInactive = true) =>
            gameObject.GetComponentInChildren<T>(includeInactive);
    }
    public enum PrimitiveType { Cube }
    public readonly struct Color { public Color(float r, float g, float b) { } }
    public class MaterialPropertyBlock { public void SetColor(string name, Color color) => throw new NotSupportedException(); }
    public class Renderer : Component { public void SetPropertyBlock(MaterialPropertyBlock block) => throw new NotSupportedException(); }
    public class MeshRenderer : Renderer { }
    public class Rigidbody : Component { }
    public class Collider : Component { public bool isTrigger, enabled; }
    public class BoxCollider : Collider { public Vector3 center, size; }
    public sealed class Transform : Component
    {
        internal List<Transform> Children { get; } = [];
        public int childCount => Children.Count;
        public Transform GetChild(int i) => Children[i];
        public Transform parent { get; private set; } = null!;
        public Vector3 localPosition, localScale = Vector3.one;
        public Quaternion localRotation, rotation;
        public Vector3 right => Vector3.right;
        public Vector3 forward => Vector3.forward;
        public void SetParent(Transform next, bool worldPositionStays)
        {
            if (worldPositionStays) throw new InvalidOperationException();
            parent?.Children.Remove(this);
            parent = next;
            next.Children.Add(this);
        }
        public bool IsChildOf(Transform anchor) => this == anchor || parent?.IsChildOf(anchor) == true;
        public Vector3 position
        {
            get => parent?.TransformPoint(localPosition) ?? localPosition;
            set => localPosition = parent?.InverseTransformVector(value - parent.position) ?? value;
        }
        public Vector3 TransformPoint(Vector3 v) => position + TransformVector(v);
        public Vector3 TransformVector(Vector3 v)
        {
            var scaled = new Vector3(v.x * localScale.x, v.y * localScale.y, v.z * localScale.z);
            return parent?.TransformVector(scaled) ?? scaled;
        }
        public Vector3 InverseTransformVector(Vector3 v)
        {
            v = parent?.InverseTransformVector(v) ?? v;
            return new(v.x / localScale.x, v.y / localScale.y, v.z / localScale.z);
        }
        public Vector3 InverseTransformDirection(Vector3 v) => v;
    }
    public readonly struct Quaternion
    {
        public static Quaternion identity => default;
        public static Quaternion LookRotation(Vector3 f, Vector3 u) => throw new NotSupportedException();
        public static Quaternion Euler(float x, float y, float z) => throw new NotSupportedException();
        public static Quaternion Euler(Vector3 v) => v.sqrMagnitude == 0 ? default : throw new NotSupportedException();
        public static Quaternion Inverse(Quaternion q) => q;
        public static Vector3 operator *(Quaternion q, Vector3 v) => v;
    }
    public struct Vector2(float x, float y)
    {
        public float x = x, y = y;
        public readonly float sqrMagnitude => x * x + y * y;
    }
    public struct Vector3(float x, float y, float z)
    {
        public float x = x, y = y, z = z;
        public static Vector3 right => new(1, 0, 0);
        public static Vector3 forward => new(0, 0, 1);
        public static Vector3 up => new(0, 1, 0);
        public static Vector3 one => new(1, 1, 1);
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) =>
            new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public readonly float sqrMagnitude => Dot(this, this);
        public readonly float magnitude => MathF.Sqrt(sqrMagnitude);
        public readonly Vector3 normalized => this * (1 / magnitude);
        public static Vector3 operator *(Vector3 a, float b) => new(a.x * b, a.y * b, a.z * b);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    }
}

namespace UnityEngine.AI
{
    public class NavMeshObstacle : Component { public Vector3 center; }
}
