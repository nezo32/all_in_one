extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;
using Photon.Pun;
using SupermarketSimulator.Courier;
using unity::UnityEngine;

namespace AllInOne.Mod.Picking;

internal sealed class PickerBag
{
    private readonly string worker;
    private readonly ShopLedger shop;
    private readonly NetworkOrderManager network;
    private OrderPaperBag? bag;
    private readonly PickReservation reservation = new();
    private readonly BagHandover handover = new();
    public OrderListData Order { get; }
    public PickTicket Ticket { get; }
    public PickProgress Progress { get; }
    public bool Retired { get; private set; }
    public long RetryAfter { get; set; }

    public PickerBag(EmployeeRoster roster, string worker, OrderListData order, Dictionary<int, int> items)
    {
        this.worker = worker;
        shop = roster.Ledger;
        network = NetworkOrderManager.Instance;
        Order = order;
        Ticket = new PickTicket(order.ID, order.OrderDay, order.OrderTime);
        Progress = new PickProgress(roster, order.ID.ToString(), items);
    }

    public bool Available()
    {
        if (!PhotonAuthority.IsLocalMaster || !network || network != NetworkOrderManager.Instance ||
            Order.IsExpired || Ticket != new PickTicket(Order.ID, Order.OrderDay, Order.OrderTime) ||
            OrderManager.Instance.GetOrder(Ticket.Id)?.Pointer != Order.Pointer) return false;
        bool claimed = CourierManager.Instance.IsClaimedByCourier(Order.ID) ||
            network.IsBeingWorkedOn(Order.ID, worker, out _) ||
            CourierManager.Instance.m_PlayerClaimedOrders?.Contains(Order.ID) == true;
        if (!reservation.Available(claimed, PhotonAuthority.IsOfflineRoom, SoleWorker)) return false;
        if (bag is not null && (!bag || bag.NetworkOrderPaperBag.m_Holder != worker)) return false;
        if (Progress.Order.Status == OnlineOrderStatus.Packed)
            return bag && bag!.IsTagAttached && bag.OrderData?.ID == Order.ID;
        return !Order.IsAttachedToBag && !OnlineOrderPaperBagContainer.HasAttachedOrder(Order);
    }

    private bool SoleWorker() => network.m_WorkInfo != null &&
        network.m_WorkInfo.TryGetValue(Order.ID, out var workers) &&
        workers != null && workers.Count == 1 && workers.Contains(worker);

    public bool Reserve() => reservation.Reserve(() => network.RegisterWorking(worker, Order.ID));

    public void ReleaseReservation()
    {
        if (!reservation.Release()) return;
        try
        {
            if (!handover.Started && Progress.Count == 0 && bag && !bag!.HasProduct && !bag.IsTagAttached &&
                bag.NetworkOrderPaperBag.m_Holder == worker)
            {
                PhotonNetwork.Destroy(bag.gameObject);
                bag = null;
            }
        }
        finally
        {
            if (network) network.UnregisterWorking(worker, Ticket.Id);
        }
    }

    private void Create(Vector3 point)
    {
        var prefab = OrderManager.Instance.m_OrderPaperBagPrefab;
        if (!prefab) throw new InvalidOperationException("Missing bag prefab");
        var instance = PhotonNetwork.InstantiateRoomObject(prefab.gameObject.name, point + Vector3.up,
            Quaternion.identity, 0, null);
        if (!instance) throw new InvalidOperationException("Missing room bag");
        bag = instance.GetComponent<OrderPaperBag>();
        if (!bag || !bag.NetworkOrderPaperBag || bag.NetworkOrderPaperBag.photonView.ViewID <= 0 ||
            bag.HasProduct || bag.IsTagAttached || bag.NetworkOrderPaperBag.HasHolder)
        {
            bag = null;
            PhotonNetwork.Destroy(instance);
            throw new InvalidOperationException("Invalid room bag");
        }
        SetHolder(worker);
        bag.OnHeld();
        bag.SetInteractable(false);
        if (!bag.IsOpen) bag.Open();
    }

    private void SetHolder(string value)
    {
        var link = bag!.NetworkOrderPaperBag;
        link.SetHolder(value);
        if (!PhotonAuthority.IsOfflineRoom) link.SetHolder_Broadcast(value);
    }

    private void Publish()
    {
        if (PhotonAuthority.IsOfflineRoom) return;
        var data = bag!.CreateInstanceDataCopy();
        int orderId = bag.IsTagAttached ? Order.ID : OrderListData.Empty.ID;
        network.photonView.RPC(nameof(NetworkOrderManager.UpdatePaperBagData_RPC), RpcTarget.Others,
            bag.NetworkOrderPaperBag.photonView.ViewID, orderId, data.Cast<Il2CppSystem.Object>(), true);
    }

    // Check the entire manifest, not just the count, before sealing or moving
    // another piece. An external edit must never cause a second withdrawal.
    private void CheckContents()
    {
        if (!bag || bag!.ProductCount != Progress.Count) throw new InvalidOperationException("Bag count");
        if (Progress.Count == 0) return;
        var contents = bag.CreateInstanceDataCopy();
        if (contents.Length != Progress.Count) throw new InvalidOperationException("Bag size");
        var counts = new Dictionary<int, int>();
        foreach (var item in contents)
            counts[item.ProductID] = counts.GetValueOrDefault(item.ProductID) + 1;
        foreach (int id in Progress.Order.Requested.Keys)
            if (counts.GetValueOrDefault(id) != Progress.InBag(id))
                throw new InvalidOperationException("Bag contents");
    }

    public bool Take(PickSources sources, PickerStep step, Vector3 point, OnlineOrderInteraction interaction)
    {
        if (bag is null) Create(point);
        CheckContents();
        bag!.transform.position = point + Vector3.up;
        if (!Available()) return false;
        try
        {
            if (!sources.Take(step.ProductId!.Value, step.Action, bag, interaction)) return false;
        }
        catch
        {
            Ticket.Mark(shop);
            throw;
        }
        Ticket.Mark(shop);
        Publish();
        return true;
    }

    public bool Seal(OnlineOrderInteraction interaction)
    {
        CheckContents();
        var link = interaction.m_NetworkOrderInteraction;
        if (!link) return false;
        OnlineOrderService.SealBag(bag!, Order, new Action<int, bool>(link.RequestLabelIconEvent_All));
        if (!bag!.IsTagAttached || bag.OrderData?.ID != Order.ID)
            throw new InvalidOperationException("Unconfirmed label");
        Publish();
        return true;
    }

    public bool GiveTo(Courier courier)
    {
        CheckContents();
        if (!courier.CanReceiveBag || courier.ParcelCount != 0 || !courier.IsWaitingAtStore ||
            courier.IsFull || !Available()) return false;
        if (!Courier.TryResolveHandOverOrder(bag!, out var resolved) || resolved?.Pointer != Order.Pointer)
            throw new InvalidOperationException("Courier cannot resolve order");
        int viewId = bag!.NetworkOrderPaperBag.photonView.ViewID;
        if (viewId <= 0) throw new InvalidOperationException("Missing bag view");
        handover.Receive(() => SetHolder(string.Empty), Unheld, Drop, () => courier.ReceiveBag(bag));
        var parcel = courier.FindParcel(bag, viewId);
        if (parcel?.Order?.ID != Order.ID || parcel.BagViewId != viewId)
            throw new InvalidOperationException("Unconfirmed parcel");
        if (!courier.IsDispatched && (!courier.CanDispatch || !courier.RequestDispatch()))
            throw new InvalidOperationException("Courier dispatch pending");
        return true;
    }

    private bool Unheld() => bag && !bag!.NetworkOrderPaperBag.HasHolder;

    private void Drop()
    {
        bag!.SetInteractable(true);
        bag.OnDropped();
    }

    // Never destroy goods or reclaim a parcel once the courier may have it.
    public void Retire()
    {
        Retired = true;
        try
        {
            if (handover.Started || !bag || bag!.NetworkOrderPaperBag.m_Holder != worker) return;
            if (bag.HasProduct || bag.IsTagAttached)
            {
                try { SetHolder(string.Empty); }
                finally { if (Unheld()) Drop(); }
                Publish();
            }
        }
        finally { ReleaseReservation(); }
    }
}
