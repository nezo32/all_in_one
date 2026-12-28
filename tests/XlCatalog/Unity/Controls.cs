using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public record struct Vector2(float x, float y);
    public record struct Vector3(float x, float y, float z)
    {
        public static Vector3 up => new(0, 1, 0);
        public static Vector3 right => new(1, 0, 0);
        public static Vector3 forward => new(0, 0, 1);
        public static Vector3 operator *(Vector3 a, float k) => new(a.x * k, a.y * k, a.z * k);
        public float magnitude => MathF.Sqrt(x * x + y * y + z * z);
    }
    public record struct Color32(byte r, byte g, byte b, byte a);
    public record struct Rect(float x, float y, float width, float height);
    public enum SystemLanguage { Russian, English }
    public static class Application { public static SystemLanguage systemLanguage; }
    public static class Time { public static int frameCount; public static float timeScale = 1; }
    public enum TextureFormat { RGBA32 }
    public class Object
    {
        private static int next;
        public IntPtr Pointer { get; } = ++next;
        public string name = "";
        public bool Destroyed;
        public static implicit operator bool(Object? obj) => obj != null && !obj.Destroyed;
        public int GetInstanceID() => (int)Pointer;
        public static void Destroy(Object obj) => obj.Destroyed = true;
        public T? TryCast<T>() where T : class => this as T;
        public static Object Instantiate(Object source, Transform parent, bool world) =>
            (Object)((ICloneable)source).Clone();
    }

    public static class Resources
    {
        public static readonly Dictionary<string, Object> Assets = new();
        public static T Load<T>(string key) where T : Object => (Assets.GetValueOrDefault(key) as T)!;
    }
    public sealed class Texture2D(int width, int height, TextureFormat format, bool mip) : Object
    {
        public Color32[] Pixels = [];
        public void SetPixels32(Color32[] pixels)
        {
            if (pixels.Length != width * height || mip || format != TextureFormat.RGBA32)
                throw new InvalidOperationException();
            Pixels = pixels;
        }
        public void Apply(bool update, bool discard) { }
    }
    public sealed class Sprite : Object
    {
        public Texture2D texture = null!;
        public static Sprite Create(Texture2D data, Rect rect, Vector2 pivot) => new() { texture = data };
    }
    public sealed class GameObject : Object
    {
        public readonly List<Component> Components = new();
        public bool Active = true;
        public T AddComponent<T>() where T : Component, new()
        {
            T item = new() { gameObject = this };
            Components.Add(item);
            return item;
        }
        public T GetComponent<T>() where T : Component => Components.OfType<T>().FirstOrDefault()!;
        public void SetActive(bool enabled) => Active = enabled;
    }
    public class Component : Object
    {
        public GameObject gameObject = new();
        private Transform? pose;
        public Transform transform => pose ??= new();
        public bool isActiveAndEnabled => gameObject && gameObject.Active;
        public T[] GetComponentsInChildren<T>(bool inactive) where T : Component =>
            gameObject.Components.OfType<T>().Where(c => c).ToArray();
        public T GetComponentInChildren<T>(bool inactive) where T : Component =>
            GetComponentsInChildren<T>(inactive).FirstOrDefault()!;
    }
    public sealed class CanvasGroup : Component { public bool interactable; }
    public sealed class Transform : Component
    {
        public Vector3 position;
        public Vector3 TransformPoint(Vector3 value) => value;
        public Vector3 TransformVector(Vector3 value) => value;
    }
    public sealed class BoxCollider : Component
    {
        public Vector3 size = new(3.18f, 2.6f, 1.79f), center = new(0, 1.3f, 0);
    }
}

namespace UnityEngine.UI
{
    public sealed class Button : Component
    {
        public bool IsInteractable() => GetComponentsInChildren<CanvasGroup>(true).All(item => item.interactable);
        public readonly Click onClick = new();
        public sealed class Click
        {
            public int GetPersistentEventCount() => 1;
            public string GetPersistentMethodName(int index) => "AddToCart";
        }
    }
    public sealed class Image : Component { public Sprite sprite = null!; }
}

namespace TMPro
{
    public enum TextWrappingModes { NoWrap, Normal }
    public sealed class TMP_Text : UnityEngine.Component
    {
        public bool isTextOverflowing;
        public readonly Renderer canvasRenderer = new();
        public sealed class Renderer { public bool cull; }
        public string text = "";
        public bool enableAutoSizing;
        public float fontSize = 18, fontSizeMin = 10, fontSizeMax = 20;
        public TextWrappingModes textWrappingMode;
    }
}
