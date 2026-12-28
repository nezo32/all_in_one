extern alias unity;

using System;
using System.Collections.Generic;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackUi
{
    // Draw a single three-quarter warehouse frame from the finished footprint
    // and bay heights. No camera, active preview object or shared atlas edit.
    internal static Sprite Icon(RackSO model, Vector3 offset)
    {
        var rack = model.FurniturePrefab.GetComponent<Rack>();
        var mode = rack.m_PlacingMode;
        var box = mode.m_PlacingModeCollider;
        if (!box) box = mode.m_PlacingCollider?.TryCast<BoxCollider>();
        if (!box) box = mode.m_PlacingModeCollider2;
        if (!box) throw new InvalidOperationException("Missing XL bounds.");
        var size = box!.size;
        float width = 4 * offset.magnitude;
        float height = box.transform.TransformVector(Vector3.up * size.y).magnitude;
        float depth = Math.Min(box.transform.TransformVector(Vector3.right * size.x).magnitude,
            box.transform.TransformVector(Vector3.forward * size.z).magnitude);
        float bottom = box.transform.TransformPoint(box.center).y - height / 2;
        var shelves = new SortedSet<int>();
        foreach (var slot in rack.m_RackSlots)
        {
            float level = (slot.transform.position.y - bottom) / height;
            if (level is >= 0 and <= 1) shelves.Add((int)Math.Round(level * 24));
        }
        if (!(width > 0 && height > 0 && depth > 0 && float.IsFinite(width + height + depth)))
            throw new InvalidOperationException("Invalid XL bounds.");

        const int n = 160;
        var pixels = new Color32[n * n];
        float scale = (n - 14) / Math.Max(width + .45f * depth, height + .13f * width + .3f * depth);
        var post = new Color32(99, 163, 211, 255);
        var dark = new Color32(47, 87, 129, 255);
        var deck = new Color32(199, 211, 216, 255);
        var edge = new Color32(241, 145, 59, 255);

        Vector2 Point(float x, float y, float z) => new(n / 2 + scale * (x + .45f * z),
            n / 2 + scale * (y - .13f * x + .3f * z));
        void Bar(Vector2 a, Vector2 b, Color32 tint, int radius)
        {
            int steps = 1 + (int)Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.y - b.y));
            for (int i = 0; i <= steps; ++i)
            {
                float f = (float)i / steps;
                int x = (int)Math.Round(a.x + (b.x - a.x) * f), y = (int)Math.Round(a.y + (b.y - a.y) * f);
                for (int row = y - radius; row <= y + radius; ++row)
                    for (int col = x - radius; col <= x + radius; ++col)
                        if ((uint)row < n && (uint)col < n) pixels[row * n + col] = tint;
            }
        }

        float w = width / 2, h = height / 2, d = depth / 2;
        foreach (float x in new[] { -w, 0, w }) Bar(Point(x, -h, d), Point(x, h, d), dark, 2);
        shelves.Add(24);
        foreach (int level in shelves)
        {
            float y = -h + height * level / 24;
            for (int i = 0; i <= 30; ++i)
            {
                float z = d - depth * i / 30;
                Bar(Point(-w, y, z), Point(w, y, z), deck, 0);
            }
            Bar(Point(w, y, d), Point(w, y, -d), dark, 1);
            Bar(Point(-w, y, -d), Point(w, y, -d), edge, 2);
        }
        foreach (float x in new[] { -w, 0, w }) Bar(Point(x, -h, -d), Point(x, h, -d), post, 2);

        var texture = new Texture2D(n, n, TextureFormat.RGBA32, false);
        try
        {
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            var sprite = Sprite.Create(texture, new Rect(0, 0, n, n), new Vector2(.5f, .5f));
            return sprite ? sprite : throw new InvalidOperationException("XL thumbnail unavailable.");
        }
        catch { Object.Destroy(texture); throw; }
    }

    internal static void Release(Sprite icon)
    {
        if (!icon) return;
        var texture = icon.texture;
        Object.Destroy(icon);
        if (texture) Object.Destroy(texture);
    }
}
