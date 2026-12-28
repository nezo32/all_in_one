using System;
using System.Collections.Generic;
using AllInOne.Mod.Network;

namespace AllInOne.Mod.Delivery;

internal sealed partial class DeliveryController
{
    // A native factory can return before Box.Start/Setup subscribes the
    // object. Count only a verified return, never a prefix or an order in
    // transit. The game remains the sole owner of street subscriptions.
    private sealed record Pending(Box Box, int Product, BoxSize Size, StorageStreet Street);
    private readonly Dictionary<int, Pending> pending = new();
    private ShopSession pendingSession;
    private bool pendingOverflow;
    private DeliveryManifest? unplanned;

    // A mixed cart or a failed layout leaves all positions to the game.
    // Still take a pre-spawn UID snapshot when there is enough information
    // to recognize the product part of the current delivery.
    private DeliveryManifest? ObserveOnly(CartData cart)
    {
        if (!StorageStreet.HasInstance || !InventoryManager.HasInstance || !IDManager.HasInstance ||
            cart.ProductInCarts.Count > DeliverySurvey.MaxCells) return null;
        var expected = new DeliveryManifest();
        var lines = cart.ProductInCarts;
        for (int i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (line == null || line.Products?.Count != 1) return null;
            var product = IDManager.Instance.ProductSO(line.FirstItemID);
            if (!product || product.GridLayoutInBox == null ||
                !expected.Add(line.FirstItemID, line.FirstItemCount, product.ProductAmountOnPurchase,
                    (int)product.GridLayoutInBox.boxSize)) return null;
        }
        var stock = StorageStreet.Instance.GetAllBoxesFromStreet();
        var loose = InventoryManager.Instance.Boxes;
        if (stock == null || loose == null) return null;
        for (int i = 0; i < stock.Count; ++i)
        {
            var box = stock[i];
            if (!box || box.Data == null) return null;
            expected.Existing(box.Data.UID);
        }
        for (int i = 0; i < loose.Count; ++i)
        {
            var data = loose[i];
            if (data == null) return null;
            expected.Existing(data.UID);
        }
        foreach (int uid in pending.Keys) expected.Existing(uid);
        return expected;
    }

    private void Track(Box box, Reservation expected)
    {
        // The singleton may be temporarily unavailable between the factory
        // prefix and postfix. Keep the exact street from this delivery.
        if (deliveryStreet == null) return;
        if (pendingSession != session) ClearPending();
        pendingSession = session;
        if (pending.Count >= DeliverySurvey.MaxCells) PrunePending();
        if (pending.Count >= DeliverySurvey.MaxCells)
        {
            // An unknown count must not let the next limited purchase pass.
            pendingOverflow = true;
            return;
        }
        int uid = box.Data.UID;
        pending[uid] = new Pending(box, expected.Product, expected.Size, deliveryStreet);
    }

    public static int? CorrectStreetCount(int registered)
    {
        var self = active;
        if (self == null || self.pending.Count == 0 && !self.pendingOverflow) return registered;
        if (self.thread != Environment.CurrentManagedThreadId) return null;
        try
        {
            if (!self.Authorized() || self.session != self.pendingSession) return registered;
            if (self.pendingOverflow) return null;
            int actual = self.PrunePending();
            return actual < 0 ? null : checked(Math.Max(actual, registered) + self.pending.Count);
        }
        catch (Exception) { return null; }
    }

    private IEnumerable<Box> Unregistered()
    {
        if (pendingSession != session) ClearPending();
        if (pendingOverflow) throw new InvalidOperationException("Too many unregistered boxes.");
        if (pending.Count == 0) yield break;
        if (PrunePending() < 0) throw new InvalidOperationException("Cannot verify street registration.");
        foreach (var item in pending.Values) yield return item.Box;
    }

    private void ClearPending()
    {
        pending.Clear();
        pendingOverflow = false;
        pendingSession = default;
    }

    private int PrunePending()
    {
        if (!StorageStreet.HasInstance) return -1;
        var street = StorageStreet.Instance;
        var boxes = street.GetAllBoxesFromStreet();
        if (boxes == null) return -1;
        for (int i = 0; i < boxes.Count; ++i)
        {
            var box = boxes[i];
            if (!box || box.Data == null) return -1;
            pending.Remove(box.Data.UID);
        }
        foreach (var (uid, item) in pending)
        {
            var box = item.Box;
            // After verification the game can sort a box or take part of
            // its contents. Neither action frees space on this street.
            if (street != item.Street || !box || box.Data is not { } data || data.UID != uid ||
                data.ProductID != item.Product || data.Size != item.Size || !box.gameObject.activeInHierarchy ||
                box.Racked || box.IsBoxOccupied || box.OccupyOwner || box.TargetOwner ||
                !street.IsWithinRestockableArea(box.transform.position)) pending.Remove(uid);
        }
        return boxes.Count;
    }
}
