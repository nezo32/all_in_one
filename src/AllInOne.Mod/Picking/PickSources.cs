extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;
using unity::UnityEngine;
using Shelves = Il2CppSystem.Collections.Generic.List<DisplaySlot>;
using TakeStatus = OnlineOrderService.TakeProductStatus;

namespace AllInOne.Mod.Picking;

// Only valid during one scan on the game thread. Rebuild after every walk.
internal sealed class PickSources
{
    private readonly Dictionary<int, DisplaySlot> shelves = new();
    private readonly Dictionary<int, RackSlot> racks = new();
    private readonly HashSet<Vector3> failedRoutes;
    private readonly Dictionary<IntPtr, string> failedSources;
    private readonly Func<bool> canAct;
    public HashSet<int> Blocked { get; } = new();
    public HashSet<int> Unreachable { get; } = new();
    public Dictionary<int, string> Skipped { get; } = new();
    public string? Refusal { get; private set; }
    public TakeStatus? NativeStatus { get; private set; }

    public PickSources(PickerBag job)
    {
        failedRoutes = job.FailedRoutes;
        failedSources = job.FailedSources;
        canAct = job.CanAct;
    }

    // A declined slot can share its approach with other, usable shelves.
    // Only a navigation failure excludes the whole approach.
    private bool Reachable(int id, IntPtr slot, Transform anchor)
    {
        if (failedSources.TryGetValue(slot, out var reason))
        {
            Skipped.TryAdd(id, reason);
            return false;
        }
        if (anchor && (failedRoutes.Count == 0 || !failedRoutes.Contains(anchor.position))) return true;
        Unreachable.Add(id);
        return false;
    }

    private bool Refuse(string reason, IntPtr slot = default)
    {
        Refusal = reason;
        if (slot != IntPtr.Zero) failedSources[slot] = reason;
        return false;
    }

    public (long Shelf, long Warehouse) Observe(int id)
    {
        long shelf = 0, warehouse = 0;
        // IL2CPP can return multiple wrappers for one live slot. Different
        // slots may share the same approach, and stock changes between scans.
        var seen = new HashSet<IntPtr>();
        var displays = new Shelves();
        DisplayManager.Instance.GetDisplaySlots(id, true, displays);
        for (int i = 0; i < displays.Count; ++i)
        {
            var slot = displays[i];
            if (!slot || !seen.Add(slot.Pointer) || !slot.HasProduct || slot.ProductID != id || slot.ProductCount <= 0)
                continue;
            if (!Available(slot))
            {
                Blocked.Add(id);
                continue;
            }
            if (!Reachable(id, slot.Pointer, slot.m_InteractionPosition)) continue;
            shelf += slot.ProductCount;
            shelves.TryAdd(id, slot);
        }

        var slots = RackManager.Instance.GetAllRackslots(id);
        if (slots == null) return (shelf, 0);
        seen.Clear();
        for (int i = 0; i < slots.Count; ++i)
        {
            var slot = slots[i];
            if (!slot || !seen.Add(slot.Pointer)) continue;
            int count = Available(slot, id);
            if (count <= 0)
            {
                if (slot.HasProduct && slot.Data.ProductID == id) Blocked.Add(id);
                continue;
            }
            if (!Reachable(id, slot.Pointer, slot.m_InteractionPosition)) continue;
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

    // DisplaySlot.InteractionPosition has a margin. Plan and revalidate
    // against the same fixed anchor, including after a long walk.
    public Vector3 Position(int id, PickerAction action) => action == PickerAction.TakeFromShelf
        ? shelves[id].m_InteractionPosition.position : racks[id].m_InteractionPosition.position;

    private static bool At(Transform anchor, Vector3 point) =>
        anchor && Vector3.Distance(anchor.position, point) < .01f;

    public bool Take(int id, PickerAction action, Vector3 point, OrderPaperBag bag, PickTools tools,
        Func<bool> ownsBag)
    {
        int initial = bag.ProductCount;
        if (initial >= tools.Capacity) return Refuse("Пакет заполнен");
        if (!tools.CanBroadcast) return Refuse("Нет связи с упаковкой");
        int previous = initial == 0 ? 0 : CountProduct(bag, id);
        bool Staged() => ownsBag() && bag.ProductCount == initial + 1 && CountProduct(bag, id) == previous + 1;
        bool Unchanged() => ownsBag() && bag.ProductCount == initial && (initial == 0 || CountProduct(bag, id) == previous);
        if (action == PickerAction.TakeFromShelf)
        {
            var slot = shelves[id];
            if (!slot) return Refuse("Полка недоступна");
            int before = slot.ProductCount;
            if (before <= 0 || slot.ProductID != id || !slot.HasProduct)
                return Refuse($"На полке нет №{id}", slot.Pointer);
            if (!Available(slot)) return Refuse("Полка занята", slot.Pointer);
            if (!At(slot.m_InteractionPosition, point)) return Refuse("Полка перемещена", slot.Pointer);

            // The service may call back before its result is known. Never
            // decrement a peer's shelf on a no-op or a repeated callback.
            (int Display, int Index)? update = null;
            bool moved = false;
            try
            {
                NativeStatus = OnlineOrderService.TryTakeProductIntoBag(slot, bag, tools.Capacity,
                    slot.transform.position, new Action<int, int>((display, index) => update ??= (display, index)));
            }
            finally
            {
                // Even an exception can follow a confirmed transfer. Publish
                // it once, then let the caller quarantine the interrupted order.
                moved = slot && slot.ProductCount == before - 1 && Staged();
                if (moved && !PhotonAuthority.IsOfflineRoom)
                {
                    var (view, index) = update ?? (slot.Display.OwnNetworkDisplay.ViewId, slot.GetIndexFromDisplay());
                    if (view <= 0 || index < 0 || !canAct() || !tools.CanBroadcast)
                        throw new InvalidOperationException("Shelf update unavailable");
                    tools.BroadcastTake(view, index);
                }
            }
            if (!moved && NativeStatus != TakeStatus.Success && slot.ProductCount == before && Unchanged())
                return NativeStatus switch
                {
                    TakeStatus.NoProduct => Refuse($"На полке нет №{id}", slot.Pointer),
                    TakeStatus.ItemNull => Refuse($"Не найден товар №{id}", slot.Pointer),
                    TakeStatus.BagFull => Refuse("Пакет заполнен"),
                    _ => Refuse($"Полка отклонила №{id}", slot.Pointer)
                };
            if (!moved) throw new InvalidOperationException("Shelf transfer delta");
        }
        else
        {
            var slot = racks[id];
            if (!slot) return Refuse("Стеллаж недоступен");
            int before = Available(slot, id);
            if (before <= 0) return Refuse($"Недоступен ящик №{id}", slot.Pointer);
            if (!At(slot.m_InteractionPosition, point)) return Refuse("Стеллаж перемещён", slot.Pointer);
            bool refusedAppend = false;
            bool taken = RackTransfer.TakeOne(before, () => CountUnits(slot), () => bag.AddProduct(id), Staged,
                () =>
                {
                    bag.RemoveProductById(id);
                    if (bag.ProductCount != initial || (initial > 0 && CountProduct(bag, id) != previous))
                        throw new InvalidOperationException("Bag rollback");
                },
                () =>
                {
                    if (ownsBag() && At(slot.m_InteractionPosition, point) && Available(slot, id) == before)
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
                }, () => refusedAppend = Unchanged());
            if (!taken)
            {
                if (!Unchanged()) throw new InvalidOperationException("Bag rollback");
                if (refusedAppend) return Refuse("Пакет не принял товар");
                return Refuse($"Ящик не выдал №{id}", slot.Pointer);
            }
        }
        if (bag.ProductCount != initial + 1) throw new InvalidOperationException("Bag delta");
        return true;
    }
}
