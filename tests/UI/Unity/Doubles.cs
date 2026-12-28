using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    // Axis-aligned canvas in local units, without rendering, Unity's layout pass or animation.
    public readonly record struct Vector2(float x, float y)
    {
        public static Vector2 zero => default;
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
    }
    public readonly record struct Vector3(float x, float y, float z);
    public readonly record struct Vector4(float x, float y, float z, float w);
    public readonly record struct Rect(float width, float height)
    {
        public float xMin => 0;
        public float xMax => width;
        public float yMax => 0;
        public float yMin => -height;
    }

    public class Object
    {
        public T? TryCast<T>() where T : class => this as T;
        public bool Destroyed { get; private set; }
        public static void Destroy(Object target) => target.Destroyed = true;
        public static implicit operator bool(Object? value) => value is { Destroyed: false };
    }

    public sealed class GameObject : Object
    {
        private readonly List<Component> components = new();
        public readonly RectTransform transform;
        public string name;
        public bool activeSelf = true;
        public bool activeInHierarchy => activeSelf && !Destroyed &&
            (!transform.parent || transform.parent.gameObject.activeInHierarchy);
        public GameObject(string name)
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
        public T GetComponentInChildren<T>(bool inactive = false)
        {
            if (!inactive && !activeInHierarchy) return default!;
            if (GetComponent<T>() is { } item) return item;
            foreach (var child in transform.Children)
                if (child.gameObject.GetComponentInChildren<T>(inactive) is { } found) return found;
            return default!;
        }
    }

    public class Component : Object
    {
        public GameObject gameObject = null!;
        public bool enabled = true;
        public bool isActiveAndEnabled => enabled && gameObject.activeInHierarchy;
        public T GetComponent<T>() => gameObject.GetComponent<T>();
        public T GetComponentInChildren<T>(bool inactive = false) => gameObject.GetComponentInChildren<T>(inactive);
        public T GetComponentInParent<T>()
        {
            for (var node = gameObject.transform; node != null; node = node.parent)
                if (node.GetComponent<T>() is { } item) return item;
            return default!;
        }
        public IEnumerable<T> GetComponentsInParent<T>()
        {
            for (var node = gameObject.transform; node != null; node = node.parent)
                if (node.GetComponent<T>() is { } item) yield return item;
        }
    }

    public sealed class RectTransform : Component
    {
        public enum Axis { Horizontal, Vertical }
        public readonly List<RectTransform> Children = new();
        public RectTransform parent = null!;
        public Vector2 sizeDelta, anchoredPosition, offsetMax;
        public Vector2 offsetMin;
        public Rect rect => new(sizeDelta.x, sizeDelta.y - offsetMin.y + offsetMax.y);
        public Vector3 localScale = new(1, 1, 1);
        public Vector3 localPosition
        {
            get => new(anchoredPosition.x, anchoredPosition.y, 0);
            set => anchoredPosition = new(value.x, value.y);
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
    public sealed class LayoutGroup : Component { }
    public sealed class RectMask2D : Component { public Vector4 padding; }
    public sealed class Mask : Component { }
    public sealed class ScrollRect : Component
    {
        public enum MovementType { Elastic, Clamped }
        public RectTransform viewport = null!, content = null!;
        public MovementType movementType;
        public int Stops;
        public void StopMovement() => Stops++;
    }
    public sealed class Button : Component
    {
        public readonly ButtonEvent onClick = new();
        public bool interactable = true;
        public int colors, transition, spriteState;
        public Graphic targetGraphic = null!;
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
        public RectTransform rectTransform => gameObject.transform;
        public bool raycastTarget = true;
        public int color, material;
    }
    public sealed class Image : Graphic
    {
        public enum Type { Simple, Sliced, Tiled, Filled }
        public Type type;
        public int sprite, overrideSprite, fillMethod, fillOrigin;
        public bool fillCenter = true, preserveAspect, useSpriteMesh, fillClockwise = true;
        public float pixelsPerUnitMultiplier = 1, fillAmount = 1;
        private float threshold;
        public int ThresholdWrites { get; private set; }
        public float alphaHitTestMinimumThreshold
        {
            get => threshold;
            set { ThresholdWrites++; threshold = value; }
        }
    }
}

namespace TMPro
{
    public enum TextAlignmentOptions { Center }
    public enum TextWrappingModes { Normal, NoWrap }
    public sealed class TMP_FontAsset : UnityEngine.Object { }
    public class TMP_Text : UnityEngine.UI.Graphic
    {
        public TMP_FontAsset font = new();
        public UnityEngine.Vector4 margin;
        public int fontStyle, fontSharedMaterial;
        public float fontSize = 24, fontSizeMin, fontSizeMax, characterSpacing;
        public bool enableAutoSizing;
        public TextAlignmentOptions alignment;
        public TextWrappingModes textWrappingMode;
        public string text = "";
        public float preferredWidth => text.Length * fontSize * .55f;
    }
    public sealed class TextMeshProUGUI : TMP_Text { }
}

namespace __Project__.Scripts.Computer.Management.Hiring_Tab
{
    using UnityEngine;
    using UnityEngine.UI;
    using TMPro;
    public sealed class ListPanel : Object { public RectTransform m_Content = null!; }
    public sealed class ColorState : Object
    {
        public bool m_IsSelected;
        public Image m_Background = null!, m_Icon = null!;
        public void Apply(bool instant) { }
    }
    public sealed class HiringTab : Component
    {
        public int m_CurrentIndex = 6;
        public bool Available(int index) => index == m_CurrentIndex;
        public bool m_Opening;
        public List<Button> m_TabButtons = new();
        public ListPanel[] m_Lists = new ListPanel[8];
        public GameObject OpenPanel = null!;
        public ColorState[] m_TabColorStates = [];
        public Graphic[] m_TabBackgrounds = new Graphic[8];
        public TMP_Text[] m_TabLabels = new TMP_Text[8];
        public int m_NormalTabColor = 10, m_SelectedTabColor = 20;
        public int m_NormalTabTextColor = 30, m_SelectedTabTextColor = 40;
        public void PaintTabStrip()
        {
            for (int i = 0; i < 8; i++)
            {
                m_TabBackgrounds[i].color = i == m_CurrentIndex ? m_SelectedTabColor : m_NormalTabColor;
                m_TabLabels[i].color = i == m_CurrentIndex ? m_SelectedTabTextColor : m_NormalTabTextColor;
            }
        }
    }
}
