extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using Photon.Pun;
using SupermarketSimulator.Courier;
using unity::UnityEngine;

namespace AllInOne.Mod.Picking;

internal sealed class PickerBag
{
    private readonly string worker;
    private readonly NetworkOrderManager network;
    private OrderPaperBag? bag;
    private bool reserved, transferred;
    public OrderListData Order { get; }
    public PickProgress Progress { get; }
    public bool Retired { get; private set; }
    public long RetryAfter { get; set; }

    public PickerBag(EmployeeRoster roster, string worker, OrderListData order, Dictionary<int, int> items)
    {
        this.worker = worker;
        network = NetworkOrderManager.Instance;
        Order = order;
        Progress = new PickProgress(roster, order.ID.ToString(), items);
    }

    public bool Available()
    {
        if (Order.IsExpired || CourierManager.Instance.IsClaimedByCourier(Order.ID) ||
            network.IsBeingWorkedOn(Order.ID, worker, out _) ||
            (!reserved && CourierManager.Instance.m_PlayerClaimedOrders?.Contains(Order.ID) == true)) return false;
        if (bag is not null && (!bag || bag.NetworkOrderPaperBag.m_Holder != worker)) return false;
        if (Progress.Order.Status == OnlineOrderStatus.Packed)
            return bag && bag!.IsTagAttached && bag.OrderData?.ID == Order.ID;
        return !Order.IsAttachedToBag && !OnlineOrderPaperBagContainer.HasAttachedOrder(Order);
    }

    // Wait for another scan after registration so concurrent players have a
    // chance to publish their claim before the first physical change.
    public bool Reserve()
    {
        if (reserved) return true;
        reserved = true;
        network.RegisterWorking(worker, Order.ID);
        return false;
    }

    public void ReleaseReservation()
    {
        if (!reserved) return;
        if (Progress.Count == 0 && bag && !bag!.HasProduct && !bag.IsTagAttached &&
            bag.NetworkOrderPaperBag.m_Holder == worker)
        {
            PhotonNetwork.Destroy(bag.gameObject);
            bag = null;
        }
        if (network) network.UnregisterWorking(worker, Order.ID);
        reserved = false;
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
        link.SetHolder_Broadcast(value);
    }

    private void Publish()
    {
        if (PhotonNetwork.OfflineMode) return;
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
        if (!sources.Take(step.ProductId!.Value, step.Action, bag, interaction)) return false;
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
        if (!courier.CanReceiveBag || courier.ParcelCount != 0 || !courier.IsWaitingAtStore) return false;
        int viewId = bag!.NetworkOrderPaperBag.photonView.ViewID;
        SetHolder(string.Empty);
        // ReceiveBag is the host operation. Do not also send GiveBag_Master.
        if (!courier.ReceiveBag(bag))
        {
            if (courier.FindParcel(bag, viewId) != null || bag.NetworkOrderPaperBag.HasHolder)
                throw new InvalidOperationException("Conflicting handover");
            SetHolder(worker);
            return false;
        }
        transferred = true;
        var parcel = courier.FindParcel(bag, viewId);
        if (parcel?.Order?.ID != Order.ID || parcel.BagViewId != viewId)
            throw new InvalidOperationException("Unconfirmed parcel");
        if (!courier.IsDispatched && (!courier.CanDispatch || !courier.RequestDispatch()))
            throw new InvalidOperationException("Courier dispatch pending");
        return true;
    }

    // Never destroy goods or reclaim a parcel once a courier has accepted it.
    public void Retire()
    {
        Retired = true;
        try
        {
            if (transferred || !bag || bag!.NetworkOrderPaperBag.m_Holder != worker) return;
            if (bag.HasProduct || bag.IsTagAttached)
            {
                SetHolder(string.Empty);
                bag.SetInteractable(true);
                bag.OnDropped();
                Publish();
            }
        }
        finally { ReleaseReservation(); }
    }
}
