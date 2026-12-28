using System;
using System.Collections.Generic;
using System.Linq;

namespace Il2CppInterop.Runtime
{
    public static class Il2CppType { public static Type Of<T>() => typeof(T); }
}

namespace UnityEngine
{
    public record struct Vector2(float x, float y)
    {
        public static Vector2 zero => default;
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
    }

    public readonly record struct Vector3(float x, float y, float z)
    {
        public static Vector3 Min(Vector3 a, Vector3 b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));
    }

    public readonly record struct Rect(float x, float y, float width, float height)
    {
        public float xMin => x;
        public float xMax => x + width;
        public float yMin => y;
        public float yMax => y + height;
        public bool Overlaps(Rect b) => xMin < b.xMax && xMax > b.xMin && yMin < b.yMax && yMax > b.yMin;
    }

    public readonly record struct Vector4(float x, float y, float z, float w);

    public readonly record struct Color(float r, float g, float b)
    {
        public static Color white => new(1, 1, 1);
    }

    public static class Time { public static int frameCount; public static float timeScale = 1; }
    public static class Resources { public static T[] FindObjectsOfTypeAll<T>() => []; }
    public class Object
    {
        private bool destroyed;
        public T? TryCast<T>() where T : Object => this as T;
        public static implicit operator bool(Object? value) => value != null && !value.destroyed;
        public static void Destroy(Object target) => target.destroyed = true;
    }

    public sealed class GameObject : Object
    {
        private readonly List<Component> components = new();
        public readonly RectTransform transform;
        public string name;
        public int layer;
        public bool activeSelf = true;
        public bool activeInHierarchy => this && activeSelf && (!transform.parent || transform.parent.gameObject.activeInHierarchy);

        public GameObject(string name, params Type[] types)
        {
            this.name = name;
            transform = AddComponent<RectTransform>();
        }

        public void SetActive(bool value) => activeSelf = value;
        public T AddComponent<T>() where T : Component, new()
        {
            T item = new() { gameObject = this };
            components.Add(item);
            return item;
        }
        public T GetComponent<T>() => components.OfType<T>().FirstOrDefault()!;
        public T GetComponentInChildren<T>(bool inactive = false) => GetComponentsInChildren<T>(inactive).FirstOrDefault()!;
        public IEnumerable<T> GetComponentsInChildren<T>(bool inactive = false)
        {
            if (!this || !inactive && !activeInHierarchy) yield break;
            foreach (var item in components.OfType<T>()) yield return item;
            foreach (var child in transform.Children)
                foreach (var item in child.gameObject.GetComponentsInChildren<T>(inactive)) yield return item;
        }
    }

    public class Component : Object
    {
        public GameObject gameObject = null!;
        public RectTransform transform => gameObject.transform;
        public bool enabled = true;
        public bool isActiveAndEnabled => enabled && gameObject.activeInHierarchy;
        public T GetComponent<T>() => gameObject.GetComponent<T>();
        public T GetComponentInChildren<T>(bool inactive = false) => gameObject.GetComponentInChildren<T>(inactive);
        public IEnumerable<T> GetComponentsInChildren<T>() => gameObject.GetComponentsInChildren<T>();
        public T GetComponentInParent<T>() => GetComponentsInParent<T>().FirstOrDefault()!;
        public IEnumerable<T> GetComponentsInParent<T>()
        {
            for (var node = transform; node != null; node = node.parent)
                if (node.GetComponent<T>() is { } item) yield return item;
        }
    }

    // Axis-aligned nodes with fixed anchors or a top-left pivot filling the parent.
    public sealed class RectTransform : Component
    {
        public enum Axis { Horizontal, Vertical }
        public readonly List<RectTransform> Children = new();
        public RectTransform parent = null!;
        public Vector2 sizeDelta, anchoredPosition, offsetMax, offsetMin, anchorMin, anchorMax, pivot;
        public bool StretchWithScroll;
        public Vector3 localScale = new(1, 1, 1);
        public Rect rect
        {
            get
            {
                var size = sizeDelta - (offsetMin - offsetMax);
                if (parent && anchorMax != anchorMin)
                {
                    size.x += parent.rect.width * (anchorMax.x - anchorMin.x);
                    size.y += parent.rect.height * (anchorMax.y - anchorMin.y);
                }
                if (StretchWithScroll) size.y += parent.offsetMax.y;
                return new(-size.x * pivot.x, -size.y * pivot.y, size.x, size.y);
            }
        }
        public Vector3 localPosition
        {
            get => new(anchoredPosition.x, anchoredPosition.y, 0);
            set => anchoredPosition = new(value.x, value.y);
        }
        public void SetParent(RectTransform owner, bool worldPositionStays)
        {
            parent = owner;
            parent.Children.Add(this);
        }
        public bool IsChildOf(RectTransform other) => this == other || parent && parent.IsChildOf(other);
        public void SetSizeWithCurrentAnchors(Axis axis, float size) => sizeDelta = axis == Axis.Horizontal
            ? new(size, sizeDelta.y) : new(sizeDelta.x, size);
        public Vector3 TransformPoint(Vector3 point)
        {
            var p = new Vector3(point.x * localScale.x + localPosition.x, point.y * localScale.y + localPosition.y, point.z);
            return parent ? parent.TransformPoint(p) : p;
        }
        public Vector3 InverseTransformPoint(Vector3 point)
        {
            var p = parent ? parent.InverseTransformPoint(point) : point;
            return new((p.x - localPosition.x) / localScale.x, (p.y - localPosition.y) / localScale.y, p.z);
        }
    }

    public sealed class Sprite : Object { }
    public sealed class Material : Object { }
    public enum RenderMode { ScreenSpaceOverlay }
    public sealed class Canvas : Component
    {
        public static Canvas? LastOverlay;
        public RenderMode renderMode { set { if (value == RenderMode.ScreenSpaceOverlay) LastOverlay = this; } }
        public int sortingOrder;
    }
    public sealed class CanvasGroup : Component { public bool interactable, blocksRaycasts; public float alpha; }
}

namespace UnityEngine.Events
{
    public sealed class UnityAction(Action callback)
    {
        public static implicit operator UnityAction(Action callback) => new(callback);
        public void Invoke() => callback();
    }
}

namespace UnityEngine.UI
{
    using UnityEngine.Events;
    public sealed class CanvasScaler : Component
    {
        public enum ScaleMode { ScaleWithScreenSize }
        public ScaleMode uiScaleMode;
        public Vector2 referenceResolution;
        public float matchWidthOrHeight;
    }
    public sealed class GraphicRaycaster : Component { }
    public sealed class LayoutElement : Component { public bool ignoreLayout; }
    public sealed class LayoutGroup : Component { }
    public sealed class RectMask2D : Component { public Vector4 padding; }
    public sealed class Mask : Component { }
    public sealed class Outline : Component { public Color effectColor; public Vector2 effectDistance; }
    public sealed class ScrollRect : Component
    {
        public enum MovementType { Elastic, Clamped }
        public RectTransform viewport = null!, content = null!;
        public MovementType movementType;
        public bool horizontal, vertical;
        public float scrollSensitivity;
        public void StopMovement() { }
    }
    public struct Navigation { public enum Mode { None } public Mode mode; }
    public readonly record struct SpriteState(Sprite? highlightedSprite, Sprite? pressedSprite);
    public class Selectable : Component
    {
        public enum Transition { None, ColorTint, SpriteSwap, Animation }
        public Transition transition;
        public SpriteState spriteState;
        public bool interactable = true;
        public Navigation navigation;
        public Graphic targetGraphic = null!;
        public bool IsInteractable() => interactable;
    }
    public sealed class Button : Selectable
    {
        public readonly ButtonEvent onClick = new();
        public int colors;
    }
    public sealed class ButtonEvent
    {
        private readonly List<UnityAction> actions = new();
        public int Count => actions.Count;
        public void AddListener(UnityAction action) => actions.Add(action);
        public void RemoveListener(UnityAction action) => actions.Remove(action);
        public void Click() { foreach (var action in actions.ToArray()) action.Invoke(); }
    }
    public class Graphic : Component
    {
        public RectTransform rectTransform => transform;
        public Color color;
        public Material? material;
        public bool raycastTarget = true;
    }
    public sealed class Image : Graphic
    {
        public enum Type { Simple, Sliced, Tiled, Filled }
        public enum FillMethod { Horizontal, Vertical, Radial90, Radial180, Radial360 }
        public Sprite? sprite;
        private Sprite? replacement;
        public Sprite? overrideSprite { get => replacement ?? sprite; set => replacement = value; }
        public Type type;
        public float pixelsPerUnitMultiplier = 1, alphaHitTestMinimumThreshold, fillAmount = 1;
        public bool fillCenter = true, preserveAspect, useSpriteMesh, fillClockwise = true;
        public int fillOrigin;
        public FillMethod fillMethod;
    }
}

namespace TMPro
{
    using UnityEngine;
    public enum TextAlignmentOptions { Left, Center, Right }
    public enum TextWrappingModes { Normal, NoWrap }
    public enum FontStyles { Normal, Bold }
    public sealed class TMP_FontAsset : UnityEngine.Object { public bool HasCharacter(char c) => true; }
    public class TMP_Text : UnityEngine.UI.Graphic
    {
        [System.Diagnostics.CodeAnalysis.AllowNull] public TMP_FontAsset font = new();
        public FontStyles fontStyle;
        public Material? fontSharedMaterial;
        public float fontSize = 24, fontSizeMin, fontSizeMax, characterSpacing;
        public bool enableAutoSizing, richText;
        public TextAlignmentOptions alignment;
        public TextWrappingModes textWrappingMode;
        public string text = "";
        public float preferredWidth => text.Length * fontSize * .55f;
    }
    public sealed class TextMeshProUGUI : TMP_Text { }
    public sealed class TMP_InputField : UnityEngine.UI.Selectable
    {
        public RectTransform textViewport = null!;
        public TMP_Text textComponent = null!;
        public bool richText, onFocusSelectAll, isFocused;
        public string text = "";
        public void ActivateInputField() => isFocused = true;
    }
}

namespace UnityEngine.EventSystems
{
    public sealed class EventSystem : Object
    {
        public static EventSystem current = new();
        public GameObject currentSelectedGameObject = null!;
        public void SetSelectedGameObject(GameObject? selection) => currentSelectedGameObject = selection!;
        public void Submit()
        {
            var button = currentSelectedGameObject?.GetComponent<UI.Button>();
            if (button != null && button.isActiveAndEnabled && button.IsInteractable()) button.onClick.Click();
        }
    }
}

namespace UnityEngine.InputSystem
{
    public sealed class Key { public bool wasPressedThisFrame, isPressed; }
    public sealed class Keyboard
    {
        public static Keyboard current = new();
        public readonly Key f8Key = new(), escapeKey = new(), tabKey = new(), shiftKey = new(),
            enterKey = new(), numpadEnterKey = new(), spaceKey = new();
    }
}
