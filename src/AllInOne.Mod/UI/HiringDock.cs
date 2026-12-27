extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using unity::UnityEngine;
using unity::UnityEngine.UI;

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
    public void Entrance(string title, Action click)
    {
        if ((Vacant(198, 44) ?? Vacant(122, 44)) is { } area)
            ActionButton(title, area.x, area.y, area.width, area.height, click);
    }

    public const string NoHiringSpace =
        "Для вкладок „Закупщик“ и „Сборщик“ мало места. Увеличьте размер окна игры.";

    public bool ShowHiringNotice()
    {
        var spot = Vacant(700, 50, header: true) ?? Vacant(430, 60, header: true);
        if (spot is not { } area) return false;
        Box(area.x, area.y, area.width, area.height, Navy).raycastTarget = false;
        Label(NoHiringSpace, area.x + 5, area.y, area.width - 10, area.height, 19, false, Color.white,
            TMPro.TextAlignmentOptions.Center);
        return true;
    }

    private Rect? Vacant(float width, float height, bool header = false)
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
        if (header)
        {
            foreach (var item in root.parent.GetComponentsInChildren<TMPro.TMP_Text>()) Reserve(item);
            for (float y = 0; y + height <= Height / 4; y += 12)
            for (float x = (Width - width) / 2; x >= 0; x -= 30)
            {
                var area = new Rect(x, y, width, height);
                if (!occupied.Exists(other => other.Overlaps(area))) return area;
                area = new Rect(Width - width - x, y, width, height);
                if (!occupied.Exists(other => other.Overlaps(area))) return area;
            }
            return null;
        }
        for (float y = Height - height - 10; y >= 0; y -= 22)
        for (float x = Width - width - 12; x >= 0; x -= 36)
        {
            var area = new Rect(x, y, width, height);
            if (!occupied.Exists(other => other.Overlaps(area))) return area;
        }
        return null;
    }
}
