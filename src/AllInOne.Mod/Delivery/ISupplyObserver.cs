namespace AllInOne.Mod.Delivery;

// Synchronous boundaries only. No cart or native box is retained by the hooks.
internal interface ISupplyObserver
{
    void EnterPurchase();
    void LeavePurchase(bool failed);
    bool EnterDelivery(CartData cart);
    void Spawned(BoxData data, int view, int slot);
    void LeaveDelivery(bool failed);
    void Invalidate();
}
