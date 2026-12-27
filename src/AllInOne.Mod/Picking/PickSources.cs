extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;
using unity::UnityEngine;
using Shelves = Il2CppSystem.Collections.Generic.List<DisplaySlot>;

namespace AllInOne.Mod.Picking;

// Only valid during one scan on the game thread. Rebuild after every walk.
internal sealed class PickSources
{
    private readonly Dictionary<int, DisplaySlot> shelves = new();
    private readonly Dictionary<int, RackSlot> racks = new();
    private readonly HashSet<Vector3> failedRoutes;
    private readonly Func<bool> canAct;
    public HashSet<int> Blocked { get; } = new();
    public HashSet<int> Unreachable { get; } = new();

    public PickSources(HashSet<Vector3> failedRoutes, Func<bool> canAct)
    {
        this.failedRoutes = failedRoutes;
        this.canAct = canAct;
    }

    // A timed-out point cannot contribute to the planner's available stock.
    // Keep other shelves first, then allow the warehouse to cover the rest.
    private bool Reachable(int id, Vector3 point)
    {
        if (!failedRoutes.Contains(point)) return true;
        Unreachable.Add(id);
        return false;
    }

    public (long Shelf, long Warehouse) Observe(int id)
    {
        long shelf = 0, warehouse = 0;
        var displays = new Shelves();
        DisplayManager.Instance.GetDisplaySlots(id, true, displays);
        for (int i = 0; i < displays.Count; ++i)
        {
            var slot = displays[i];
            if (!slot || !slot.HasProduct || slot.ProductID != id || slot.ProductCount <= 0) continue;
            if (!Available(slot))
            {
                Blocked.Add(id);
                continue;
            }
            if (failedRoutes.Count != 0 && !Reachable(id, slot.InteractionPosition)) continue;
            shelf += slot.ProductCount;
            shelves.TryAdd(id, slot);
        }

        var slots = RackManager.Instance.GetAllRackslots(id);
        if (slots == null) return (shelf, 0);
        for (int i = 0; i < slots.Count; ++i)
        {
            var slot = slots[i];
            int count = Available(slot, id);
            if (count <= 0)
            {
                if (slot && slot.HasProduct && slot.Data.ProductID == id) Blocked.Add(id);
                continue;
            }
            if (failedRoutes.Count != 0 && !Reachable(id, slot.InteractionPosition)) continue;
            warehouse += count;
            racks.TryAdd(id, slot);
        }
        return (shelf, warehouse);
    }

    private static bool Available(DisplaySlot slot) => !slot.m_OccupiedRestocker &&
        !slot.OccupiedBaker && slot.Display && !slot.Display.IsPlacingMode && !slot.Display.m_IsOccupied &&
        (slot.Display.OwnNetworkDisplay ? !slot.Display.OwnNetworkDisplay.IsNetworkOccupied : PhotonAuthority.Current.Native);

    private static int Available(RackSlot slot, int id)
    {
        if (!slot || !slot.OwnRack || slot.OwnRack.IsPlacingMode ||
            (slot.OwnRack.OwnNetworkRack ? slot.OwnRack.OwnNetworkRack.IsNetworkOccupied : !PhotonAuthority.Current.Native) ||
            !slot.HasProduct || slot.Data.ProductID != id)
            return 0;
        var boxes = slot.Boxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            if (!box || !box.Racked || box.IsBoxOccupied || box.Data.ProductID != id ||
                (box.NetworkBox && box.NetworkBox.IsNetworkOccupied)) return 0;
        }
        int physical = CountUnits(slot);
        return physical == slot.Data.TotalProductCount ? physical : 0;
    }

    private static int CountUnits(RackSlot slot)
    {
        var boxes = slot.Boxes;
        int total = 0;
        for (int i = 0; i < boxes.Count; i++) total = checked(total + boxes[i].ProductCount);
        return total;
    }

    private static int CountProduct(OrderPaperBag bag, int id)
    {
        int count = 0;
        foreach (var item in bag.CreateInstanceDataCopy())
            if (item.ProductID == id) ++count;
        return count;
    }

    public Vector3 Position(int id, PickerAction action) => action == PickerAction.TakeFromShelf
        ? shelves[id].InteractionPosition : racks[id].InteractionPosition;

    public bool Take(int id, PickerAction action, Vector3 point, OrderPaperBag bag, PickTools tools,
        Func<bool> ownsBag)
    {
        int initial = bag.ProductCount;
        if (initial >= tools.Capacity || !tools.CanBroadcast) return false;
        if (action == PickerAction.TakeFromShelf)
        {
            var slot = shelves[id];
            int before = slot.ProductCount;
            if (before <= 0 || slot.ProductID != id || !Available(slot) ||
                !slot.InteractionPosition.Equals(point)) return false;
            var status = OnlineOrderService.TryTakeProductIntoBag(slot, bag, tools.Capacity,
                slot.transform.position, new Action<int, int>((display, index) =>
                {
                    if (!canAct()) throw new InvalidOperationException("Lost authority during withdrawal");
                    tools.BroadcastTake(display, index);
                }));
            if (status != OnlineOrderService.TakeProductStatus.Success &&
                slot.ProductCount == before && bag.ProductCount == initial) return false;
            if (slot.ProductCount != before - 1) throw new InvalidOperationException("Shelf delta");
        }
        else
        {
            var slot = racks[id];
            int before = Available(slot, id);
            if (before <= 0 || !slot.InteractionPosition.Equals(point)) return false;
            int previous = initial == 0 ? 0 : CountProduct(bag, id);
            bool taken = RackTransfer.TakeOne(before, () => CountUnits(slot), () => bag.AddProduct(id),
                () => ownsBag() && bag.ProductCount == initial + 1 && CountProduct(bag, id) == previous + 1,
                () =>
                {
                    bag.RemoveProductById(id);
                    if (bag.ProductCount != initial || (initial > 0 && CountProduct(bag, id) != previous))
                        throw new InvalidOperationException("Bag rollback");
                },
                () =>
                {
                    if (ownsBag() && slot.InteractionPosition.Equals(point) && Available(slot, id) == before)
                        slot.WholesaleOrderRemoveProductFromBox(1);
                },
                () =>
                {
                    if (!canAct()) throw new InvalidOperationException("Lost authority during withdrawal");
                    slot.UpdateRackedBoxDatas();
                    if (CountUnits(slot) != slot.Data.TotalProductCount)
                        throw new InvalidOperationException("Rack state");
                    // An absolute update avoids a second removal on the client.
                    if (!PhotonAuthority.IsOfflineRoom) slot.OwnRack.OwnNetworkRack.RackDataUpdate_Broadcast();
                });
            if (!taken)
            {
                if (bag.ProductCount != initial) throw new InvalidOperationException("Bag rollback");
                return false;
            }
        }
        if (bag.ProductCount != initial + 1) throw new InvalidOperationException("Bag delta");
        return true;
    }
}
