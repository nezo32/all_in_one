using System;
using System.Collections.Generic;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.Buying;

// A native checkout can nest several Purchase_* calls. Only the outer call
// ties a debit to the Delivery argument and its returned, fresh spawn UIDs.
// Never associate independent RPCs by elapsed time, amount, or product ID.
internal sealed class ManualSupply : ISupplyObserver
{
    private sealed class Checkout
    {
        public readonly float Before = MoneyManager.Instance.Money;
        public readonly DeliveryManifest Expected = new();
        public readonly Dictionary<int, (int Product, int Units, int Size)> Boxes;
        public Checkout(Checkout? prior) => Boxes = prior?.Boxes ?? new();
        public long Version;
        public float Amount;
        public bool Transition, Request, Delivered;
    }

    private readonly SupplyWatch watch;
    private readonly BoxInventory.Deliveries deliveries;
    private readonly Func<BoxInventory> inventory;
    private Checkout? checkout, registering;
    private int depth;
    private bool direct;
    private long token, transitReview;
    private long nextCheck;
    public IntPtr OwnCart { get; set; }
    public bool Busy => depth > 0;
    public bool Registering => registering != null && token == watch.Review;
    public bool CheckingTransit => transitReview != 0 && transitReview == watch.Review;

    public ManualSupply(SupplyWatch watch, BoxInventory.Deliveries deliveries, Func<BoxInventory> inventory)
    {
        this.watch = watch;
        this.deliveries = deliveries;
        this.inventory = inventory;
        watch.Payment += Payment;
    }

    public void Invalidate()
    {
        checkout = registering = null;
        watch.Change();
    }

    public void EnterPurchase()
    {
        if (++depth != 1) return;
        FlushSignals();
        // A second distinct checkout may finish while the first set of
        // proven UIDs is still being registered. Preserve both sets, but
        // never allow a new checkout to clear an unrelated dispute.
        checkout = (watch.Review == 0 || Registering) && MoneyManager.HasInstance
            ? new Checkout(registering) { Version = watch.Version } : null;
    }

    private void Payment(float amount, bool request)
    {
        registering = null;
        if (checkout is not { } order) return;
        if (++order.Version != watch.Version || !float.IsFinite(amount) ||
            (order.Amount != 0 && amount != order.Amount) || (request ? order.Request : order.Transition))
        {
            checkout = null;
            return;
        }
        order.Amount = amount;
        if (request) order.Request = true;
        else order.Transition = true;
    }

    public bool EnterDelivery(CartData cart)
    {
        if (OwnCart != IntPtr.Zero && OwnCart == cart.Pointer) return false;
        // A direct Delivery may itself run a complete purchase. An unrelated
        // debit before or after that call is never sufficient evidence.
        direct = depth == 0;
        if (direct) EnterPurchase();
        watch.Change();
        registering = null;
        var order = checkout;
        checkout = null;
        if (order == null || ++order.Version != watch.Version || order.Delivered ||
            !IDManager.HasInstance || cart.FurnituresInCarts?.Count > 0 ||
            cart.BucketsInCarts?.Count > 0 || cart.FloorBoxesInCarts?.Count > 0) return true;
        var items = cart.ProductInCarts;
        if (items == null || items.Count is <= 0 or > DeliverySurvey.MaxCells) return true;
        for (int i = 0; i < items.Count; ++i)
        {
            var item = items[i];
            if (item == null || item.Products?.Count != 1) return true;
            int id = item.FirstItemID;
            var product = IDManager.Instance.ProductSO(id);
            if (!product || product.GridLayoutInBox == null ||
                !order.Expected.Add(id, item.FirstItemCount, product.ProductAmountOnPurchase,
                    (int)product.GridLayoutInBox.boxSize) ||
                order.Expected.Total > DeliverySurvey.MaxCells - order.Boxes.Count)
                return true;
        }
        foreach (int uid in order.Boxes.Keys) order.Expected.Existing(uid);
        foreach (int uid in inventory().Identities) order.Expected.Existing(uid);
        foreach (int uid in deliveries.InTransit) order.Expected.Existing(uid);
        checkout = order;
        return true;
    }

    public void Spawned(BoxData data, int view, int slot)
    {
        if (checkout is not { } order) return;
        int size = (int)data.Size;
        if (data.IsOpen || !order.Expected.Claim(data.UID, data.ProductID, data.ProductCount, size, view, slot))
        {
            checkout = null;
            return;
        }
        order.Boxes.Add(data.UID, (data.ProductID, data.ProductCount, size));
    }

    public void LeaveDelivery(bool failed)
    {
        if (failed || checkout is not { } order || order.Expected.Placed != order.Expected.Total)
            checkout = null;
        else order.Delivered = true;
        if (direct) LeavePurchase(failed);
        direct = false;
    }

    public void LeavePurchase(bool failed)
    {
        if (failed) checkout = null;
        if (--depth != 0) return;
        var order = checkout;
        checkout = null;
        if (order == null || !order.Delivered || !order.Transition || !watch.Current ||
            order.Version != watch.Version || !MoneyManager.HasInstance) return;
        long cost = StaffFunds.Cents(order.Amount);
        if (cost <= 0 || StaffFunds.Cents(order.Before) - StaffFunds.Cents(MoneyManager.Instance.Money) != cost)
            return;
        registering = order;
        token = watch.Review;
        nextCheck = 0;
        Verify();
    }

    public void FlushSignals()
    {
        watch.Flush();
        if (token != watch.Review) registering = null;
    }

    // Save callbacks can run between two buyer scans. A live UID cannot be
    // reconstructed from a checkpoint taken while the box is out of sight.
    public void Flush()
    {
        FlushSignals();
        if (CheckingTransit || watch.Review == 0) CheckTransit();
    }

    private void CheckTransit()
    {
        try
        {
            deliveries.Confirm(inventory());
            if (!deliveries.HasMissing)
            {
                // Only the original controller knows which UIDs went missing.
                // A restored or superseding review needs player confirmation.
                if (CheckingTransit) watch.Complete(transitReview);
                return;
            }
        }
        catch (Exception)
        {
            // A partial inventory cannot prove receipt. Keep the checkpoint safe.
        }
        if (watch.Review != 0) return;
        watch.Change();
        // Before the first observation, an unreadable source leaves no UID
        // to verify. A later empty inventory is not proof of receipt.
        if (deliveries.HasPending) transitReview = watch.Review;
        nextCheck = 0;
    }

    public void Update(long now)
    {
        FlushSignals();
        if ((!Registering && !CheckingTransit) || now < nextCheck) return;
        nextCheck = now + 500; // Throttle stock reads only. Time cannot release a payment.
        if (CheckingTransit) CheckTransit();
        else Verify();
    }

    private void Verify()
    {
        if (registering is not { } order || !watch.Current || token != watch.Review) return;
        var boxes = inventory();
        deliveries.Confirm(boxes);
        int before = order.Boxes.Count;
        foreach (var (uid, line) in order.Boxes)
        {
            if (!boxes.Contains(uid)) continue;
            if (!boxes.Filled(uid, line.Product, line.Units, line.Size))
            {
                Invalidate();
                return;
            }
            order.Boxes.Remove(uid);
        }
        if (token != watch.Review || !watch.Current) return;
        if (order.Boxes.Count == 0)
        {
            registering = null;
            watch.Complete(token);
        }
        else if (order.Boxes.Count != before)
        {
            watch.Change();
            token = watch.Review;
        }
    }
}
