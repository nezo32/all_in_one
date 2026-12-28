extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using SupermarketSimulator.Courier;
using unity::UnityEngine;
using Native = unity::UnityEngine.Object;

namespace AllInOne.Core.Session
{
    internal record SessionSnapshot(Employees.RosterSnapshot Roster, int DailyBudget = 0);
}

namespace AllInOne.Mod.Staff
{
    internal static class StaffController
    {
        public static Vector3? PickerHands { get; set; }
        public static bool Blocked { get; set; }
        public static bool IsBlocked(AllInOne.Core.Employees.EmployeeRole role) => Blocked;
    }
}

internal class PhotonTransformViewOptimized : Native
{
    public bool SyncEnabled { get; set; } = true;
    public List<int> Endpoints { get; } = [];
    public Transform Target { get; init; } = null!;
    public void BroadcastCurrentTransform() => Endpoints.Add(Target.position.Id);
}

namespace Il2CppSystem
{
    internal class Object { }
    namespace Collections.Generic { internal class List<T> : System.Collections.Generic.List<T> { } }
}

namespace Photon.Pun
{
    internal record Room(IntPtr Pointer);
    internal record Player(int ActorNumber);
    internal enum RpcTarget { Others }
    internal static class PhotonNetwork
    {
        public static Room CurrentRoom { get; set; } = new(1);
        public static Player LocalPlayer { get; } = new(1);
        public static Player MasterClient { get; } = new(1);
        public static bool IsMasterClient { get; set; } = true;
        public static bool InRoom { get; set; } = true;
        public static bool OfflineMode { get; set; }
        public static GameObject InstantiateRoomObject(string name, Vector3 point, Quaternion rotation,
            int group, object? data) => InRoom ? new() { Child = new OrderPaperBag { transform = { position = point } } }
                : throw new InvalidOperationException("Photon spawn without room");
        public static void Destroy(GameObject instance)
        {
            if (!InRoom) throw new InvalidOperationException("Photon destroy without room");
            OnlineOrderPaperBagContainer.m_PaperBags.RemoveAll(b => b.gameObject == instance);
        }
    }
}

internal abstract class Singleton<T> : Native where T : new()
{
    public static T Instance { get; set; } = new();
    public static bool HasInstance { get; set; } = true;
}

internal class PlayerManager : Singleton<PlayerManager> { public PlayerInstance LocalPlayer { get; } = new(); }
internal class PlayerInstance : Native
{
    public OnlineOrderInteraction OnlineOrderInteraction { get; } = new();
    public GameObject NetworkObjectsContainer { get; } = new();
}
internal class OnlineOrderInteraction : Native
{
    public PlayerInstance PlayerInstance { get; set; } = null!;
    public int m_MaxBagItemCount { get; set; } = 10;
    public NetworkOnlineOrderInteraction m_NetworkOrderInteraction { get; set; } = null!;
    public OrderPaperBag m_OrderPaperBagPrefab { get; } = new();
}
internal class NetworkOnlineOrderInteraction : Native
{
    public PlayerInstance m_PlayerInstance { get; set; } = null!;
    public int Takes { get; private set; }
    public int Labels { get; private set; }
    public void TakeProductFromDisplay_Broadcast(int id, int slot) => ++Takes;
    public void RequestLabelIconEvent_All(int id, bool value) => ++Labels;
}

internal class DayCycleManager : Singleton<DayCycleManager> { public bool EndOfDay => false; }
internal class SaveInfo { public bool IsCorrupt { get; set; } public int SlotIndex { get; set; } }
internal class SaveManager : Singleton<SaveManager>
{
    public bool IsSaveFileLoaded { get; set; } = true;
    public SaveInfo m_SlotInfo { get; set; } = new();
}
internal record OrderData(int ProductID, int ProductCount);
internal class OrderListData(int id, params OrderData[] lines)
{
    public static OrderListData Empty { get; } = new(-1);
    private static int nextPointer;
    public IntPtr Pointer { get; } = new(++nextPointer);
    public int ID => id;
    public int OrderDay { get; init; } = 1;
    public float OrderTime { get; init; } = 1;
    public bool IsRead { get; set; }
    public bool IsExpired { get; set; }
    public bool IsAttachedToBag { get; set; }
    public List<OrderData> OrderItems { get; } = new(lines);
}
internal class OrderManager : Singleton<OrderManager>
{
    public List<OrderListData> GeneratedOrderLists { get; } = [];
    public OnlineOrderInteraction m_Interaction { get; set; } = null!;
    public OrderPaperBag m_OrderPaperBagPrefab => null!;
    public bool m_Initialized { get; set; } = true;
    public int Lookups { get; private set; }
    public OrderListData? GetOrder(int id)
    {
        ++Lookups;
        return GeneratedOrderLists.Find(x => x.ID == id);
    }
}

internal class View
{
    public bool IsMine { get; set; } = true;
    public int ViewID { get; set; } = 1;
    public List<int> PublishedOrders { get; } = [];
    public int LastPublishedOrder => PublishedOrders.LastOrDefault(-1);
    public void RPC(string name, Photon.Pun.RpcTarget target, params object[] data) =>
        PublishedOrders.Add((int)data[1]);
}
internal class NetworkOrderManager : Singleton<NetworkOrderManager>
{
    public OrderPaperBag m_OrderPaperBagPrefab => null!;
    public Dictionary<int, HashSet<string>> m_WorkInfo { get; } = [];
    public int Registrations { get; private set; }
    public int Releases { get; private set; }
    public bool DelayRelease { get; set; }
    public string Worker { get; private set; } = "";
    public bool Echo { get; set; } = true;
    public View photonView { get; } = new();
    public void UpdatePaperBagData_RPC() { }
    public void RaiseLabelIconRequest(int id, bool value) { }
    public bool IsBeingWorkedOn(int id, string except, out string other)
    {
        other = "";
        return m_WorkInfo.TryGetValue(id, out var workers) && workers.Any(x => x != except);
    }
    public void RegisterWorking(string worker, int id)
    {
        Worker = worker;
        ++Registrations;
        if (!Echo) return;
        if (!m_WorkInfo.TryGetValue(id, out var workers)) m_WorkInfo[id] = workers = [];
        workers.Add(worker);
    }
    public void UnregisterWorking(string worker, int id)
    {
        Releases++;
        if (!DelayRelease) m_WorkInfo.GetValueOrDefault(id)?.Remove(worker);
    }
}
internal class NetworkBag : Native
{
    public View photonView { get; } = new();
    public string m_Holder { get; private set; } = "";
    public bool HasHolder => m_Holder != "";
    public void SetHolder(string value) => m_Holder = value;
    public Action<string>? OnBroadcast { get; set; }
    public void SetHolder_Broadcast(string value) => OnBroadcast?.Invoke(value);
}
internal class BagProducts : List<OrderData>
{
    public int Length => Count;
    public T Cast<T>() where T : new() => new();
}
internal class OrderPaperBag : Native
{
    public bool OnPlacementArea { get; set; }
    public Rigidbody m_Rigidbody { get; } = new();
    public IntPtr Pointer => new(GetHashCode());
    public GameObject gameObject { get; } = new();
    public Transform transform { get; } = new();
    public NetworkBag NetworkOrderPaperBag { get; } = new();
    public OrderListData OrderData { get; set; } = null!;
    public bool IsOpen { get; private set; }
    public bool IsTagAttached => OrderData != null;
    private readonly BagProducts contents = [];
    public int ProductCount => contents.Count;
    public bool HasProduct => ProductCount != 0;
    public BagProducts CreateInstanceDataCopy() => contents;
    public bool RefuseAppend { get; set; }
    public void AddProduct(int id)
    {
        if (!RefuseAppend) contents.Add(new(id, 1));
    }
    public void RemoveProductById(int id) => contents.Remove(new(id, 1));
    public void OnHeld() { }
    public void OnDropped() { }
    public void Open() => IsOpen = true;
    public bool Interactable { get; private set; } = true;
    public void SetInteractable(bool value) => Interactable = value;
}
internal static class OnlineOrderPaperBagContainer
{
    public static OrderPaperBag Prefab { get; } = new();
    public static OrderPaperBag Create() => new();
    public static void Despawn(OrderPaperBag bag) => m_PaperBags.Remove(bag);
    public static List<OrderPaperBag> m_PaperBags { get; } = [];
    public static bool IsCarried(OrderPaperBag bag) => bag.NetworkOrderPaperBag.HasHolder;
    public static void Add(OrderPaperBag bag) => m_PaperBags.Add(bag);
    public static bool HasAttachedOrder(OrderListData order) => m_PaperBags.Any(x => x.OrderData == order);
}
internal static class OnlineOrderService
{
    public static int LocalLabels { get; set; }
    public static void RefreshLabelIconForLocalPlayer(OrderListData order) => ++LocalLabels;
    public enum TakeProductStatus { Success, NoProduct, BagFull, ItemNull }
    public static bool FailAfterTake { get; set; }
    public static TakeProductStatus TryTakeProductIntoBag(DisplaySlot slot, OrderPaperBag bag,
        int capacity, Vector3 position, Action<int,int> broadcast)
    {
        ++slot.Attempts;
        if (slot.OnTake != null) return slot.OnTake(bag, broadcast);
        slot.ProductCount--;
        bag.AddProduct(slot.ProductID);
        if (FailAfterTake) throw new TimeoutException();
        broadcast(1, 1);
        return TakeProductStatus.Success;
    }
    public static void SealBag(OrderPaperBag bag, OrderListData order, Action<int,bool> broadcast)
    {
        order.IsAttachedToBag = true;
        bag.OrderData = order;
        broadcast(order.ID, true);
    }
}

internal class DisplayManager : Singleton<DisplayManager>
{
    public DisplaySlot Shelf { get; } = new();
    public List<DisplaySlot> Others { get; } = [];
    public bool Fail { get; set; }
    public void GetDisplaySlots(int product, bool full, List<DisplaySlot> slots)
    {
        if (Fail) throw new TimeoutException();
        if (Shelf.ProductID == product) slots.Add(Shelf);
        slots.AddRange(Others.Where(slot => slot.ProductID == product));
    }
}
internal abstract class StockSlot : Native
{
    private static int nextPointer;
    public IntPtr Pointer { get; } = new(++nextPointer);
}
internal class DisplaySlot : StockSlot
{
    // Two managed wrappers can reference a single native stock counter.
    private sealed class Stock { public int Count = 2; }
    private readonly Stock stock = new();
    public DisplaySlot Wrap() => (DisplaySlot)MemberwiseClone();
    public int Attempts { get; set; }
    public Func<OrderPaperBag, Action<int, int>, OnlineOrderService.TakeProductStatus>? OnTake { get; set; }
    public int GetIndexFromDisplay() => 1;
    public int ProductID { get; set; } = 7;
    public int ProductCount { get => stock.Count; set => stock.Count = value; }
    public bool HasProduct => ProductCount > 0;
    public bool m_OccupiedRestocker { get; set; }
    public bool OccupiedBaker => false;
    public Fixture Display { get; } = new();
    public Transform m_InteractionPosition { get; } = new() { position = new(1) };
    public bool Jitter { get; set; }
    private int reads;
    public Vector3 InteractionPosition
    {
        get => Jitter ? new Vector3(100 + ++reads) : m_InteractionPosition.position;
        set => m_InteractionPosition.position = value;
    }
    public Transform transform { get; } = new();
}
internal class Fixture : Native
{
    public int ViewId => 1;
    public int RackUpdates { get; private set; }
    public bool IsPlacingMode => false;
    public bool m_IsOccupied => false;
    public bool IsNetworkOccupied => false;
    public Fixture OwnNetworkDisplay => this;
    public Fixture OwnNetworkRack => this;
    public void RackDataUpdate_Broadcast() => RackUpdates++;
}
internal class RackManager : Singleton<RackManager>
{
    public RackSlot Slot { get; } = new();
    public List<RackSlot> Others { get; } = [];
    public List<RackSlot> GetAllRackslots(int id) => id == 7 ? [Slot, .. Others] : [];
}
internal class RackSlot : StockSlot
{
    public RackSlot Wrap() => (RackSlot)MemberwiseClone();
    public bool Decline { get; set; }
    public int Attempts { get; private set; }
    public Fixture OwnRack { get; } = new();
    public bool HasProduct => TotalProductCount > 0;
    public RackSlot Data => this;
    public int ProductID => 7;
    public int TotalProductCount => Boxes[0].ProductCount;
    public List<Box> Boxes { get; } = [new()];
    public Transform m_InteractionPosition { get; } = new() { position = new(2) };
    public Vector3 InteractionPosition { get => m_InteractionPosition.position; set => m_InteractionPosition.position = value; }
    public void UpdateRackedBoxDatas() { }
    public int WholesaleOrderRemoveProductFromBox(int units)
    {
        Attempts++;
        if (Decline) return 0;
        Boxes[0].ProductCount -= units;
        return units;
    }
}
internal class Box : Native
{
    public bool Racked => true;
    public bool IsBoxOccupied => false;
    public Box Data => this;
    public int ProductID => 7;
    public int ProductCount { get; set; } = 1;
    public Fixture NetworkBox { get; } = new();
}

internal class EmployeeManager : Singleton<EmployeeManager> { public List<Courier> ActiveCouriers { get; } = []; }
namespace SupermarketSimulator.Courier
{
    internal class CourierManager : Singleton<CourierManager>
    {
        public HashSet<int> m_PlayerClaimedOrders { get; } = [];
        public bool IsClaimedByCourier(int id) => false;
    }
    internal record Parcel(OrderListData Order, int BagViewId, OrderPaperBag? Bag = null);
    internal class Courier : Native
    {
        public Transform transform { get; } = new() { position = new Vector3(3) };
        public bool NetworkCourier => true;
        public bool IsWaitingAtStore => !IsDispatched;
        public bool CanReceiveBag => true;
        public bool IsFull => false;
        public OrderPaperBag? CurrentBag { get; set; }
        public OrderListData? ClaimedOrder => null;
        public Parcel? ActiveParcel => null;
        public List<Parcel> m_Parcels { get; } = [];
        public int ParcelCount => m_Parcels.Count;
        public Func<OrderPaperBag, bool>? Receipt { get; set; }
        public int ReceiveCalls { get; private set; }
        public bool IsDispatched { get; private set; }
        public bool CanDispatch => true;
        public bool RequestDispatch() => IsDispatched = true;
        public bool ReceiveBag(OrderPaperBag bag)
        {
            ++ReceiveCalls;
            if (Receipt != null) return Receipt(bag);
            if (bag.NetworkOrderPaperBag.HasHolder) return false;
            m_Parcels.Add(new(bag.OrderData, bag.NetworkOrderPaperBag.photonView.ViewID, bag));
            return true;
        }
        public Parcel? FindParcel(OrderPaperBag bag, int view) => m_Parcels.Find(p => p.Bag == bag || p.BagViewId == view);
        public static bool TryResolveHandOverOrder(OrderPaperBag bag, out OrderListData result)
        {
            result = bag.OrderData;
            return bag.IsTagAttached;
        }
    }
}
