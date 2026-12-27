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
    private static string NewWorker() => "aio-picker-" + Guid.NewGuid().ToString("N");
    private string worker = NewWorker();
    private bool registered;
    private readonly Func<bool> canAct;
    private readonly ShopLedger shop;
    private PickHistory History => PickHistory.For(shop);
    private readonly NetworkOrderManager? network;
    private readonly ShopSession room;
    private readonly bool native;
    private readonly int? slot;
    private OrderPaperBag? bag;
    private Vector3? parked;
    private bool inTransit;
    private readonly PickReservation reservation = new();
    private readonly BagHandover handover = new();
    public OrderListData Order { get; }
    public PickTicket Ticket { get; }
    public PickProgress Progress { get; }
    public HashSet<Vector3> FailedRoutes { get; } = new();
    public Dictionary<IntPtr, string> FailedSources { get; } = new();
    public List<Vector3> FailedCouriers { get; } = new();
    public Vector3? BagPosition => bag ? bag!.transform.position : null;
    public bool CurrentNetwork => native || (network && NetworkOrderManager.HasInstance && network == NetworkOrderManager.Instance);
    public bool CanAct() => canAct() && CurrentNetwork;
    public bool Retired { get; private set; }
    public bool CanRetryHandoff => !Retired && !handover.Started &&
        Progress.Order.Status == OnlineOrderStatus.Packed && History.Pending(Ticket)?.Stage == PickStage.Sealed;
    public long RetryAfter { get; set; }
    public string? Blocked { get; set; }
    public const string Unconfirmed = "Резерв не подтверждён";
    public const string Releasing = "Жду снятия прежнего резерва";

    public PickerBag(EmployeeRoster roster, Func<bool> canAct, OrderListData order, Dictionary<int, int> items,
        OrderPaperBag? restored = null)
    {
        this.canAct = canAct;
        shop = roster.Ledger;
        room = PhotonAuthority.Current;
        native = room.Native;
        slot = native ? null : PickRecovery.CurrentSlot();
        network = NetworkOrderManager.HasInstance ? NetworkOrderManager.Instance : null;
        Order = order;
        Ticket = new PickTicket(order.ID, order.OrderDay, order.OrderTime);
        bag = restored;
        parked = BagPosition;
        Progress = new PickProgress(roster, order.ID.ToString(), items,
            restored == null ? null : Contents(restored));
    }

    // View IDs are room-local. Never use them or a similar-looking loose
    // bag as a substitute for a restored native label.
    public static OrderPaperBag? FindSealed(OrderListData order, IReadOnlyDictionary<int, int> items,
        PickCheckpoint saved)
    {
        if (!order.IsAttachedToBag || !OnlineOrderPaperBagContainer.HasAttachedOrder(order)) return null;
        var bags = OnlineOrderPaperBagContainer.m_PaperBags;
        if (bags == null) return null;
        OrderPaperBag? found = null;
        for (int i = 0; i < bags.Count; ++i)
        {
            var candidate = bags[i];
            if (!candidate || !candidate.IsTagAttached || !SameTicket(order, candidate.OrderData)) continue;
            if (found || candidate.OrderData.Pointer != order.Pointer ||
                !candidate.NetworkOrderPaperBag || candidate.NetworkOrderPaperBag.HasHolder ||
                OnlineOrderPaperBagContainer.IsCarried(candidate) ||
                !saved.CanResume(items, Contents(candidate)))
                throw new InvalidOperationException("Ambiguous sealed bag");
            found = candidate;
        }
        return found;
    }

    // A previous day's label or parcel may still exist after the order
    // number is reused. A different object for this same ticket is ambiguous.
    private static bool SameTicket(OrderListData order, OrderListData? other) =>
        other != null && other.ID == order.ID &&
        other.OrderDay == order.OrderDay && other.OrderTime == order.OrderTime;

    private bool WithCourier()
    {
        if (CourierManager.Instance.IsClaimedByCourier(Ticket.Id)) return true;
        var couriers = EmployeeManager.Instance.ActiveCouriers;
        for (int i = 0; i < couriers.Count; ++i)
        {
            var courier = couriers[i];
            if (!courier) continue;
            if (SameTicket(Order, courier.ClaimedOrder) || SameTicket(Order, courier.ActiveParcel?.Order) ||
                (bag && courier.CurrentBag?.Pointer == bag!.Pointer)) return true;
            var parcels = courier.m_Parcels;
            if (parcels == null) continue;
            for (int j = 0; j < parcels.Count; ++j)
                if (SameTicket(Order, parcels[j]?.Order)) return true;
        }
        return false;
    }

    private bool OwnTag => bag && bag!.IsTagAttached && bag.OrderData?.Pointer == Order.Pointer &&
        Ticket == new PickTicket(bag.OrderData.ID, bag.OrderData.OrderDay, bag.OrderData.OrderTime);

    // A loose bag is deliberately accessible between actions. A player's
    // label on that bag is independent of the label flag on our own order.
    private bool ExpectedTag => Progress.Order.Status == OnlineOrderStatus.Packed
        ? OwnTag : bag && (!bag!.IsTagAttached || (Progress.Order.Status == OnlineOrderStatus.Uncertain && OwnTag));

    public string? Obstacle()
    {
        if (!CanAct() || !OrderManager.HasInstance || !OrderManager.Instance.m_Initialized ||
            Order.IsExpired || Ticket != new PickTicket(Order.ID, Order.OrderDay, Order.OrderTime) ||
            OrderManager.Instance.GetOrder(Ticket.Id)?.Pointer != Order.Pointer) return "Заказ изменился";
        if (WithCourier()) return "Заказ уже у курьера";
        bool claimed = (network && network!.IsBeingWorkedOn(Order.ID, worker, out _)) ||
            CourierManager.Instance.m_PlayerClaimedOrders?.Contains(Order.ID) == true;
        if (claimed && network && PickRecovery.AwaitingEcho && PickRecovery.Releasing(network!, room, Ticket))
            return Releasing;
        if (!reservation.Available(claimed, PhotonAuthority.IsOfflineRoom, SoleWorker))
            return claimed ? "Заказ занят" : Unconfirmed;
        if (bag is not null && (!bag || !bag.NetworkOrderPaperBag ||
            (bag.NetworkOrderPaperBag.HasHolder ? bag.NetworkOrderPaperBag.m_Holder != worker :
                OnlineOrderPaperBagContainer.IsCarried(bag)))) return "Пакет недоступен";
        if (bag is not null && !ExpectedTag) return "Проверьте этикетку";
        if (bag is not null && (!AtLastPosition() || bag.OnPlacementArea ||
            (!PhotonAuthority.IsOfflineRoom && !bag.NetworkOrderPaperBag.photonView.IsMine)))
            return "Пакет перемещён";
        if (Progress.Order.Status == OnlineOrderStatus.Packed)
            return bag && Order.IsAttachedToBag && OnlineOrderPaperBagContainer.HasAttachedOrder(Order)
                ? null : "Проверьте этикетку";
        return Order.IsAttachedToBag || OnlineOrderPaperBagContainer.HasAttachedOrder(Order)
            ? "Заказ уже упакован" : null;
    }

    private bool Available() => Obstacle() == null;

    // Gravity may settle a dropped bag on the floor. A bag moved across
    // the shop, put on a counter or taken by a player is no longer ours.
    private bool AtLastPosition() => AtPosition(bag!, parked);

    internal static bool AtPosition(OrderPaperBag bag, Vector3? parked)
    {
        if (parked is not Vector3 previous) return true;
        var current = bag.transform.position;
        float dx = current.x - previous.x, dz = current.z - previous.z;
        return dx * dx + dz * dz <= .25f * .25f &&
            current.y >= previous.y - 1.9f && current.y <= previous.y + .25f;
    }

    public bool Nearby(Vector3 hands)
    {
        if (BagPosition is not Vector3 current) return false;
        float dx = current.x - hands.x, dz = current.z - hands.z;
        return dx * dx + dz * dz <= 2f * 2f && Math.Abs(current.y - hands.y) <= 2.5f;
    }

    // Keep the registered world object saveable between ticks. Only the
    // actual withdrawal, seal and handoff take the native holder lock.
    public void Carry(Vector3 hands, bool arrived)
    {
        if (!FreeBag() || !Available() || bag!.ProductCount != Progress.Count ||
            OnlineOrderPaperBagContainer.m_PaperBags?.Contains(bag) != true)
            throw new InvalidOperationException("Bag moved during approach");
        if (!inTransit || arrived)
        {
            CheckContents();
            if (Progress.Order.Status == OnlineOrderStatus.Packed) VerifySealed(History.Pending(Ticket));
        }
        // Don't accumulate a fall for the entire walk. Leave gravity and
        // kinematic state intact so interruption needs no later cleanup.
        var body = bag.m_Rigidbody;
        if (body && !body.isKinematic)
        {
            body.linearVelocity = default;
            body.angularVelocity = default;
        }
        if (!bag.transform.position.Equals(hands))
        {
            inTransit = true;
            bag.transform.position = hands;
            parked = hands;
        }
        if (arrived) FinishCarry();
    }

    public void FinishCarry()
    {
        if (!inTransit) return;
        inTransit = false;
        // Normal movement uses the prefab's transform synchronizer. Flush
        // the endpoint once, without creating or placing another room bag.
        if (PhotonAuthority.IsOfflineRoom || !FreeBag() || !Available()) return;
        var sync = bag!.gameObject.GetComponent<PhotonTransformViewOptimized>();
        if (sync && sync.SyncEnabled) sync.BroadcastCurrentTransform();
    }

    private bool HoldsBag() => CanAct() && ExpectedTag &&
        bag!.NetworkOrderPaperBag && bag.NetworkOrderPaperBag.m_Holder == worker;

    private bool SoleWorker()
    {
        if (network?.m_WorkInfo == null || !network.m_WorkInfo.TryGetValue(Ticket.Id, out var workers) ||
            workers == null || workers.Count != 1 || !workers.Contains(worker)) return false;
        registered = true;
        return true;
    }

    public bool Reserve(long now)
    {
        if (!reservation.Requested && CanRetryHandoff) VerifySealed(History.Pending(Ticket));
        return reservation.Reserve(() =>
        {
            if (native) return;
            network!.RegisterWorking(worker, Ticket.Id);
            if (CanAct()) SoleWorker(); // The host may already have applied its registration locally.
        }, now);
    }
    public bool AwaitingConfirmation(long now) => reservation.AwaitingConfirmation(now);

    public void Interrupt()
    {
        if (room.Native) return; // No network registration to clean up in a later room.
        bool disputed = Ticket.Touched(shop) && Progress.Order.Status != OnlineOrderStatus.HandedOff;
        if (!reservation.Requested && !disputed) return;
        var seal = CanRetryHandoff && bag is not null
            ? new InterruptedSeal(bag.Pointer, parked, History.Pending(Ticket)!) : null;
        new PickRecovery(room, slot, worker, Ticket, Order.Pointer, disputed, registered, seal)
            .Remember(reservation.Requested);
    }

    public void ReleaseReservation(bool timedOut = false)
    {
        if (!canAct() || !reservation.Release(timedOut)) return;
        try
        {
            if (CurrentNetwork && !handover.Started && Progress.Count == 0 && bag && !bag!.HasProduct && !bag.IsTagAttached &&
                bag.NetworkOrderPaperBag.m_Holder == worker)
            {
                if (native) OnlineOrderPaperBagContainer.Despawn(bag);
                else PhotonNetwork.Destroy(bag.gameObject);
                bag = null;
                parked = null;
            }
        }
        finally
        {
            if (!native)
            {
                var cancelled = new PickRecovery(room, slot, worker, Ticket, Order.Pointer, false, registered);
                // A delayed echo must never authorize another request, even for
                // the very same order and bag.
                worker = NewWorker();
                registered = false;
                cancelled.Cancel(canAct);
            }
        }
    }

    private void Create(Vector3 point, OrderPaperBag prefab)
    {
        if (!Available() || !prefab) throw new InvalidOperationException("Cannot create bag");
        if (native)
        {
            // Use the game's own world container without taking over the player's interaction.
            bag = OnlineOrderPaperBagContainer.Create();
        }
        else
        {
            var instance = PhotonNetwork.InstantiateRoomObject(prefab.gameObject.name, point + Vector3.up,
                Quaternion.identity, 0, null);
            if (!instance) throw new InvalidOperationException("Missing room bag");
            bag = instance.GetComponent<OrderPaperBag>();
        }
        if (!bag || !bag.NetworkOrderPaperBag || (!native && bag.NetworkOrderPaperBag.photonView.ViewID <= 0) ||
            bag.HasProduct || bag.IsTagAttached || bag.NetworkOrderPaperBag.HasHolder)
        {
            bool empty = bag && bag.NetworkOrderPaperBag && !bag.HasProduct &&
                !bag.IsTagAttached && !bag.NetworkOrderPaperBag.HasHolder;
            if (empty && CanAct())
            {
                if (native) OnlineOrderPaperBagContainer.Despawn(bag);
                else PhotonNetwork.Destroy(bag.gameObject);
            }
            bag = null;
            throw new InvalidOperationException("Invalid room bag");
        }
        Acquire();
        // Room instantiation may already have registered the bag. Refuse
        // withdrawals until the native world-save container knows about it.
        var bags = OnlineOrderPaperBagContainer.m_PaperBags;
        if (bags == null || !bags.Contains(bag)) OnlineOrderPaperBagContainer.Add(bag);
        if (OnlineOrderPaperBagContainer.m_PaperBags?.Contains(bag) != true)
            throw new InvalidOperationException("Unregistered world bag");
    }

    private void Acquire()
    {
        if (!Available()) throw new InvalidOperationException("Bag unavailable");
        CheckContents();
        if (bag!.NetworkOrderPaperBag.m_Holder == worker) return;
        SetHolder(worker);
        if (!Available() || bag.NetworkOrderPaperBag.m_Holder != worker)
            throw new InvalidOperationException("Bag claimed");
        bag.OnHeld();
        if (!HoldsBag()) throw new InvalidOperationException("Bag claimed");
        bag.SetInteractable(false);
        if (!bag.IsTagAttached && !bag.IsOpen) bag.Open();
    }

    // Leave a world bag between actions so a normal save can include it even
    // if the native order manager runs before the mod's save callback.
    public void Park()
    {
        if (!bag || bag!.NetworkOrderPaperBag.m_Holder != worker || handover.Started) return;
        if (!Available()) throw new InvalidOperationException("Bag changed");
        CheckContents();
        if (Progress.Count == 0) return;
        try { SetHolder(string.Empty); }
        finally { if (FreeBag()) Drop(); }
        if (!FreeBag()) throw new InvalidOperationException("Bag release failed");
        if (!AtLastPosition()) throw new InvalidOperationException("Bag moved on release");
        parked = BagPosition;
        Publish();
        History.Record(Ticket, PickCheckpoint.Read(Progress));
    }

    private void SetHolder(string value)
    {
        if (!CanAct() || !ExpectedTag) throw new InvalidOperationException("Bag changed");
        var link = bag!.NetworkOrderPaperBag;
        link.SetHolder(value);
        if (!CanAct() || !ExpectedTag ||
            (value.Length == 0 ? link.HasHolder : link.m_Holder != value))
            throw new InvalidOperationException("Holder changed");
        if (!PhotonAuthority.IsOfflineRoom) link.SetHolder_Broadcast(value);
    }

    private void Publish()
    {
        if (!FreeBag()) throw new InvalidOperationException("Bag changed");
        if (PhotonAuthority.IsOfflineRoom) return;
        var data = bag!.CreateInstanceDataCopy();
        if (!FreeBag()) throw new InvalidOperationException("Bag changed");
        int orderId = bag.IsTagAttached ? bag.OrderData.ID : OrderListData.Empty.ID;
        network!.photonView.RPC(nameof(NetworkOrderManager.UpdatePaperBagData_RPC), RpcTarget.Others,
            bag.NetworkOrderPaperBag.photonView.ViewID, orderId, data.Cast<Il2CppSystem.Object>(), true);
    }

    // Check the entire manifest, not just the count, before sealing or moving
    // another piece. An external edit must never cause a second withdrawal.
    private static Dictionary<int, int> Contents(OrderPaperBag source)
    {
        var contents = source.CreateInstanceDataCopy();
        if (contents.Length != source.ProductCount) throw new InvalidOperationException("Bag size");
        var counts = new Dictionary<int, int>();
        foreach (var item in contents)
            counts[item.ProductID] = counts.GetValueOrDefault(item.ProductID) + 1;
        return counts;
    }

    private void CheckContents()
    {
        if (!bag || bag!.ProductCount != Progress.Count) throw new InvalidOperationException("Bag count");
        if (Progress.Count == 0) return;
        var counts = Contents(bag);
        foreach (int id in Progress.Order.Requested.Keys)
            if (counts.GetValueOrDefault(id) != Progress.InBag(id))
                throw new InvalidOperationException("Bag contents");
    }

    public bool Take(PickSources sources, PickerStep step, Vector3 point, PickTools tools)
    {
        if (bag is null) Create(point, tools.Prefab!);
        else Acquire();
        CheckContents();
        if (!HoldsBag()) throw new InvalidOperationException("Bag claimed");
        if (Progress.Count == 0)
        {
            bag!.transform.position = point + Vector3.up;
            parked = bag.transform.position;
        }
        if (!HoldsBag()) { Blocked = "Пакет недоступен"; return false; }
        if ((Blocked = Obstacle()) != null) return false;
        bool taken = History.Attempt(Ticket, () =>
            sources.Take(step.ProductId!.Value, step.Action, point, bag!, tools, HoldsBag));
        if (!taken) Blocked = sources.Refusal;
        return taken;
    }

    public bool Seal(PickTools tools)
    {
        CheckContents();
        if (!tools.CanBroadcast) return false;
        Acquire();
        if (!Available()) throw new InvalidOperationException("Bag changed");
        Ticket.Mark(shop);
        OnlineOrderService.SealBag(bag!, Order, new Action<int, bool>((id, value) =>
        {
            if (!CanAct() || id != Ticket.Id || (bag!.IsTagAttached && !OwnTag))
                throw new InvalidOperationException("Label changed");
            if (native) OnlineOrderService.RefreshLabelIconForLocalPlayer(Order);
            else tools.BroadcastLabel(id, value);
        }));
        if (!OwnTag || !Order.IsAttachedToBag || !OnlineOrderPaperBagContainer.HasAttachedOrder(Order))
            throw new InvalidOperationException("Unconfirmed label");
        return true;
    }

    public static bool FreeCourier(Courier courier) => courier && (PhotonAuthority.Current.Native || courier.NetworkCourier) &&
        courier.IsWaitingAtStore && !courier.IsFull && courier.CanReceiveBag &&
        !courier.CurrentBag && courier.ClaimedOrder == null && courier.ParcelCount == 0;

    private void VerifySealed(PickCheckpoint? saved)
    {
        if (saved == null || FindSealed(Order, Progress.Order.Requested, saved)?.Pointer != bag!.Pointer)
            throw new InvalidOperationException("Label no longer unique");
    }

    public bool GiveTo(Courier courier, Vector3 point)
    {
        CheckContents();
        bool Ready() => Available() && FreeCourier(courier) &&
            EmployeeManager.Instance.ActiveCouriers.Contains(courier) &&
            Vector3.Distance(courier.transform.position, point) <= .15f &&
            Vector3.Distance(bag!.transform.position, point + Vector3.up) <= 2f;
        if (!Ready()) return false;
        var saved = History.Pending(Ticket);
        VerifySealed(saved);
        Acquire();
        if (bag == null || !Courier.TryResolveHandOverOrder(bag, out var resolved) || resolved?.Pointer != Order.Pointer)
            throw new InvalidOperationException("Courier cannot resolve order");
        int viewId = native ? 0 : bag!.NetworkOrderPaperBag.photonView.ViewID;
        if (!native && viewId <= 0) throw new InvalidOperationException("Missing bag view");
        Ticket.Mark(shop);
        handover.Receive(() =>
        {
            SetHolder(string.Empty);
            if (!Ready()) throw new InvalidOperationException("Handover changed");
            VerifySealed(saved);
        }, FreeBag, Drop, () =>
        {
            bool accepted = false;
            try
            {
                accepted = courier.ReceiveBag(bag);
                return accepted;
            }
            finally
            {
                // An exception can occur on either side of acceptance. Restore
                // manual access only to the same free, uniquely sealed world bag.
                if (!accepted && FreeBag() && CourierManager.HasInstance && EmployeeManager.HasInstance &&
                    Ready() && !courier.IsDispatched && (native || bag.NetworkOrderPaperBag.photonView.ViewID == viewId) &&
                    courier.FindParcel(bag, viewId) == null)
                {
                    VerifySealed(saved);
                    bag.SetInteractable(true);
                }
            }
        });
        var parcel = courier.FindParcel(bag, viewId);
        if (!CanAct() || parcel == null || !SameTicket(Order, parcel.Order) ||
            (native ? parcel.Bag?.Pointer != bag!.Pointer : parcel.BagViewId != viewId))
            throw new InvalidOperationException("Unconfirmed parcel");
        if (!courier.IsDispatched && (!courier.CanDispatch || !courier.RequestDispatch()))
            throw new InvalidOperationException("Courier dispatch pending");
        History.Complete(Ticket);
        return true;
    }

    private bool FreeBag() => CanAct() && ExpectedTag && bag!.NetworkOrderPaperBag &&
        !bag.NetworkOrderPaperBag.HasHolder && !OnlineOrderPaperBagContainer.IsCarried(bag);

    private void Drop()
    {
        bag!.SetInteractable(true);
        bag.OnDropped();
    }

    // Never destroy goods or reclaim a parcel once the courier may have it.
    public void Retire()
    {
        Retired = true;
        if (Ticket.Touched(shop) && Progress.Order.Status != OnlineOrderStatus.HandedOff)
        {
            Ticket.Mark(shop);
            if (!Order.IsExpired) History.Review(Ticket);
        }
        try
        {
            if (!CanAct() || handover.Started || !ExpectedTag ||
                bag!.NetworkOrderPaperBag.m_Holder != worker) return;
            if (bag.HasProduct || bag.IsTagAttached)
            {
                try { SetHolder(string.Empty); }
                finally { if (FreeBag()) Drop(); }
                Publish();
            }
        }
        finally { ReleaseReservation(); }
    }
}
