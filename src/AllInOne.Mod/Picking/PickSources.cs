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

    public (long Shelf, long Warehouse) Observe(int id)
    {
        long shelf = 0, warehouse = 0;
        var displays = new Shelves();
        DisplayManager.Instance.GetDisplaySlots(id, true, displays);
        for (int i = 0; i < displays.Count; ++i)
        {
            var slot = displays[i];
            if (!slot || !slot.HasProduct || slot.ProductID != id || slot.m_OccupiedRestocker ||
                slot.OccupiedBaker || !slot.Display || slot.Display.IsPlacingMode || slot.Display.m_IsOccupied ||
                !slot.Display.OwnNetworkDisplay || slot.Display.OwnNetworkDisplay.IsNetworkOccupied) continue;
            shelf += slot.ProductCount;
            shelves.TryAdd(id, slot);
        }

        var slots = RackManager.Instance.GetAllRackslots(id);
        if (slots == null) return (shelf, 0);
        for (int i = 0; i < slots.Count; ++i)
        {
            var slot = slots[i];
            int count = Available(slot, id);
            if (count <= 0) continue;
            warehouse += count;
            racks.TryAdd(id, slot);
        }
        return (shelf, warehouse);
    }

    private static int Available(RackSlot slot, int id)
    {
        if (!slot || !slot.OwnRack || slot.OwnRack.IsPlacingMode || !slot.OwnRack.OwnNetworkRack ||
            slot.OwnRack.OwnNetworkRack.IsNetworkOccupied || !slot.HasProduct || slot.Data.ProductID != id)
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

    public bool Take(int id, PickerAction action, OrderPaperBag bag, OnlineOrderInteraction interaction)
    {
        int initial = bag.ProductCount;
        if (initial >= interaction.m_MaxBagItemCount) return false;
        if (action == PickerAction.TakeFromShelf)
        {
            var slot = shelves[id];
            int before = slot.ProductCount;
            var network = interaction.m_NetworkOrderInteraction;
            if (!network || before <= 0 || slot.ProductID != id) return false;
            var status = OnlineOrderService.TryTakeProductIntoBag(slot, bag, interaction.m_MaxBagItemCount,
                slot.transform.position, new Action<int, int>(network.TakeProductFromDisplay_Broadcast));
            if (status != OnlineOrderService.TakeProductStatus.Success &&
                slot.ProductCount == before && bag.ProductCount == initial) return false;
            if (slot.ProductCount != before - 1) throw new InvalidOperationException("Shelf delta");
        }
        else
        {
            var slot = racks[id];
            int before = Available(slot, id);
            if (before <= 0) return false;
            int previous = initial == 0 ? 0 : CountProduct(bag, id);
            bool taken = RackTransfer.TakeOne(before, () => CountUnits(slot), () => bag.AddProduct(id),
                () => bag.ProductCount == initial + 1 && CountProduct(bag, id) == previous + 1,
                () =>
                {
                    bag.RemoveProductById(id);
                    if (bag.ProductCount != initial || (initial > 0 && CountProduct(bag, id) != previous))
                        throw new InvalidOperationException("Bag rollback");
                },
                () =>
                {
                    if (PhotonAuthority.IsLocalMaster && Available(slot, id) == before)
                        slot.WholesaleOrderRemoveProductFromBox(1);
                },
                () =>
                {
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
