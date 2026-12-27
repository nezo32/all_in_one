extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using __Project__.Scripts.Computer;
using __Project__.Scripts.Computer.Management.Hiring_Tab;

namespace AllInOne.Mod.UI;

internal sealed partial class ShopPanel
{
    // The staff controller supplies a short reason only when it has evidence.
    static partial void ReadActivity(EmployeeRole role, ref string? status);
    private long nextActivity;
    private Guid? activitySession;
    private string? buyerActivity, pickerActivity;

    private bool ActivityChanged()
    {
        var session = bridge.Current?.SessionId;
        if (session == activitySession && Environment.TickCount64 < nextActivity) return false;
        nextActivity = Environment.TickCount64 + 500;
        activitySession = session;
        string? first = null, second = null;
        if (bridge.Current is { } state)
        {
            if (state.Roster.BuyerHired) ReadActivity(EmployeeRole.Buyer, ref first);
            if (state.Roster.PickerHired) ReadActivity(EmployeeRole.Picker, ref second);
        }
        if (buyerActivity == first && pickerActivity == second) return false;
        buyerActivity = first;
        pickerActivity = second;
        return true;
    }
}

internal sealed partial class PanelView
{
    private RectTransform? native;
    private Vector3 originalScale, fittedScale, dockOffset;
    private Rect nativeRect;
    private long retryDock;
    public bool HiringEmbedded { get; private set; }

    public bool DockHiring(HiringTab hiring)
        => HiringEmbedded = TryDockHiring(hiring);

    private bool TryDockHiring(HiringTab hiring)
    {
        // Only a dedicated tab or roster panel can lend space. Never resize an
        // application window, shared desktop, canvas, or the computer itself.
        var windowTab = hiring.m_Tab;
        if ((windowTab && Dock(windowTab.gameObject)) || Dock(hiring.gameObject)) return true;
        var panel = hiring.OpenPanel;
        if (panel && Dock(panel)) return true;
        // No separate tab rectangle, e.g. the PC uses the fallback canvas.
        // Try a free band without modifying a shared surface.
        const float compact = .8f;
        var space = HiringLayout.Readable(compact, PixelsPerUnit(root))
            ? Vacant(HiringLayout.Width * compact, HiringLayout.Height * compact) : null;
        if (space is { } band)
        {
            root.localScale *= compact;
            root.sizeDelta = new Vector2(HiringLayout.Width, HiringLayout.Height);
            root.localPosition += new Vector3(band.center.x - Width / 2, Height / 2 - band.center.y, 0)
                * (root.localScale.x / compact);
            return true;
        }
        // A newly activated tab can still be waiting for Unity's first layout.
        retryDock = Environment.TickCount64 + 500;
        return false;
    }

    private static float? PixelsPerUnit(RectTransform target)
    {
        // A world-space PC or a render texture may be magnified by a separate
        // game camera. Local dimensions alone cannot establish screen size.
        var canvas = target.GetComponentInParent<Canvas>()?.rootCanvas;
        if (!canvas || canvas!.renderMode == RenderMode.WorldSpace) return null;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceCamera ? canvas.worldCamera : null;
        if (camera && camera!.targetTexture) return null;
        Vector2 Project(float x, float y) => RectTransformUtility.WorldToScreenPoint(camera,
            target.TransformPoint(new Vector3(x, y, 0)));
        var origin = Project(0, 0);
        return Math.Min(Vector2.Distance(origin, Project(100, 0)),
            Vector2.Distance(origin, Project(0, 100))) / 100;
    }

    private bool Dock(GameObject target)
    {
        if (!target.activeInHierarchy || target.GetComponent<AppWindow>() ||
            target.GetComponent<Canvas>() || target.GetComponent<Computer>() ||
            target.GetComponent<DesktopCanvas>()) return false;
        var tab = target.GetComponent<RectTransform>();
        if (!tab || !tab.parent || !tab.IsChildOf(root.parent) ||
            tab.rect.width < 1 || tab.rect.height < 1 || tab.localScale.x <= 0 || tab.localScale.y <= 0)
            return false;

        nativeRect = tab.rect;
        originalScale = tab.localScale;
        var layout = HiringLayout.Fit(nativeRect.width, nativeRect.height, tab.pivot.y);
        if (!HiringLayout.Readable(layout.Scale, PixelsPerUnit(tab))) return false;
        fittedScale = new Vector3(originalScale.x * layout.Fraction,
            originalScale.y * layout.Fraction, originalScale.z);
        // Sibling (not content) so the roster's masks, scroll and rebuilds do not
        // consume the extra rows. The root already has ignoreLayout enabled.
        root.SetParent(tab.parent, false);
        root.sizeDelta = new Vector2(HiringLayout.Width, HiringLayout.Height);
        root.localScale = new Vector3(originalScale.x * layout.Scale, originalScale.y * layout.Scale, 1);
        dockOffset = new Vector3(nativeRect.center.x * originalScale.x, layout.CentreY * originalScale.y, 0);
        Align(tab);
        native = tab;
        tab.localScale = fittedScale;
        return true;
    }

    private void Align(RectTransform tab)
    {
        var position = tab.localPosition + tab.localRotation * dockOffset;
        if (root.localRotation != tab.localRotation) root.localRotation = tab.localRotation;
        if (root.localPosition != position) root.localPosition = position;
    }

    private bool HiringCurrent()
    {
        if (native is null) return retryDock == 0 || Environment.TickCount64 < retryDock;
        if (!native || !native.gameObject.activeInHierarchy || native.parent != root.parent ||
            native.rect != nativeRect || native.localScale != fittedScale) return false;
        Align(native); // Parent layout groups can move the tab after our first frame.
        return true;
    }

    private void RestoreHiring()
    {
        if (native && native!.localScale == fittedScale) native.localScale = originalScale;
        native = null;
    }

    public void Entrance(string title, Action click)
    {
        if ((Vacant(198, 44) ?? Vacant(122, 44)) is { } area)
            ActionButton(title, area.x, area.y, area.width, area.height, click);
    }

    private Rect? Vacant(float width, float height)
    {
        // Work in the root's own coordinates. Leave native controls and scrolling
        // areas usable even if the application puts a button in our usual corner.
        var occupied = new List<Rect>();
        void Reserve(Component item)
        {
            if (!item.gameObject.activeInHierarchy) return;
            var rt = item.GetComponent<RectTransform>();
            if (!rt) return;
            var rect = rt.rect;
            Vector3 Corner(float x, float y) => root.InverseTransformPoint(rt.TransformPoint(new Vector3(x, y, 0)));
            var a = Corner(rect.xMin, rect.yMin);
            var b = Corner(rect.xMax, rect.yMax);
            var c = Corner(rect.xMin, rect.yMax);
            var d = Corner(rect.xMax, rect.yMin);
            var min = Vector3.Min(Vector3.Min(a, b), Vector3.Min(c, d));
            var max = Vector3.Max(Vector3.Max(a, b), Vector3.Max(c, d));
            occupied.Add(new Rect(min.x + Width / 2, Height / 2 - max.y, max.x - min.x, max.y - min.y));
        }
        foreach (var item in root.parent.GetComponentsInChildren<Selectable>()) Reserve(item);
        foreach (var item in root.parent.GetComponentsInChildren<ScrollRect>()) Reserve(item);
        for (float y = Height - height - 10; y >= 0; y -= 22)
        for (float x = Width - width - 12; x >= 0; x -= 36)
        {
            var area = new Rect(x, y, width, height);
            if (!occupied.Exists(other => other.Overlaps(area))) return area;
        }
        return null;
    }
}
