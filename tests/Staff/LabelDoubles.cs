extern alias unity;

using unity::UnityEngine;

namespace Il2CppInterop.Runtime
{
    internal static class Il2CppType
    {
        public static System.Type Of<T>() => typeof(T);
    }
}

namespace TMPro
{
    internal sealed class TMP_FontAsset : Object { }
    internal enum FontStyles { Bold, Normal }
    internal enum TextAlignmentOptions { Center }
    internal enum TextWrappingModes { NoWrap }
    internal sealed class TextMeshProUGUI : TMP_Text { }
    internal class TMP_Text : Component
    {
        public TMP_FontAsset? font;
        public FontStyles fontStyle;
        public bool richText = true, raycastTarget = true, enableAutoSizing = true;
        public float fontSize, outlineWidth;
        public string text = "";
        public Color color;
        public Color32 outlineColor;
        public TextAlignmentOptions alignment;
        public TextWrappingModes textWrappingMode;
        public RectTransform rectTransform => (RectTransform)transform;

        // Synthetic metrics only. Include pathological font sizes and
        // unavailable glyph measurements in the overflow tests.
        public Vector2? Metrics { get; set; }
        public Vector2 GetPreferredValues(string value) =>
            Metrics ?? new Vector2(fontSize * .62f * value.Length, fontSize * 1.2f);
    }
}
