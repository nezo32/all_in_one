extern alias unity;

using System;
using AllInOne.Core.Employees;
using SupermarketSimulator.Courier;
using unity::UnityEngine;
using Computer = __Project__.Scripts.Computer.Computer;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Staff;

// Read the real interaction transforms. Do not reserve a PC, a courier bag
// slot or a clerk's job just to place or turn a visual model.
internal readonly record struct StaffStation(Vector3 Point, float Yaw, CourierBagDropArea? Bags)
{
    public static StaffStation? Find(EmployeeRole role)
    {
        try
        {
            if (role == EmployeeRole.Buyer)
            {
                var cart = CartManager.HasInstance ? CartManager.Instance.MarketShoppingCart : null;
                if (!cart) return null;
                var pc = cart!.m_computerRef;
                if (!pc)
                    foreach (var candidate in Object.FindObjectsOfType<Computer>())
                        if (candidate && candidate.MarketShoppingCart == cart) { pc = candidate; break; }
                if (!pc || pc.IsInPlacingMode || !pc.m_PlayerPosition) return null;
                var seat = pc.m_PlayerPosition;
                return new(seat.position, seat.eulerAngles.y, null);
            }
            var areas = CourierBagDropArea.s_Areas;
            for (int i = 0; areas != null && i < areas.Count; i++)
            {
                var area = areas[i];
                if (!area || !area.isActiveAndEnabled) continue;
                var slots = area.m_Slots;
                if (slots != null)
                    foreach (var slot in slots)
                        if (slot) return new(slot.position, slot.eulerAngles.y, area);
                return new(area.transform.position, area.transform.eulerAngles.y, area);
            }
        }
        catch (Exception) { /* Scene references can disappear during placement or loading. */ }
        return null;
    }

    public bool Reserved(Vector3 point, float radius)
    {
        bool Near(Vector3 p) => !RouteWatch.Separated(point.x - p.x, point.z - p.z, radius);
        if (Near(Point)) return true;
        if (!Bags) return false;
        var stands = Bags!.m_CourierStandPoints;
        if (stands != null)
            foreach (var stand in stands) if (stand && Near(stand.position)) return true;
        var slots = Bags.m_Slots;
        if (slots != null)
            foreach (var slot in slots) if (slot && Near(slot.position)) return true;
        return false;
    }

    // Resolve at arrival. Use the authored centre, as a new read of the
    // randomized DisplaySlot.InteractionPosition can differ from the target.
    public static float? Facing(EmployeeRole role, Vector3 point)
    {
        try
        {
            bool Matches(Vector3 position) => Vector3.Distance(position, point) < .08f;
            if (role == EmployeeRole.Buyer && Find(role) is { } pc && Matches(pc.Point)) return pc.Yaw;
            var racks = RackManager.HasInstance ? RackManager.Instance.m_Racks : null;
            for (int i = 0; racks != null && i < racks.Count; i++)
            {
                var rack = racks[i];
                if (!rack || rack.IsPlacingMode || rack.m_RackSlots == null) continue;
                foreach (var slot in rack.m_RackSlots)
                    if (slot && slot.m_InteractionPosition && Matches(slot.m_InteractionPosition.position))
                        return slot.InteractionRotation.eulerAngles.y;
            }
            if (role != EmployeeRole.Picker) return null;
            var displays = DisplayManager.HasInstance ? DisplayManager.Instance.m_Displays : null;
            for (int i = 0; displays != null && i < displays.Count; i++)
            {
                var display = displays[i];
                if (!display || display.IsPlacingMode || display.m_DisplaySlots == null) continue;
                foreach (var slot in display.m_DisplaySlots)
                    if (slot && slot.m_InteractionPosition && Matches(slot.m_InteractionPosition.position))
                        return slot.InteractionRotation.eulerAngles.y;
            }
        }
        catch (Exception) { /* A removed fixture must not interrupt a transaction. */ }
        return null;
    }
}
