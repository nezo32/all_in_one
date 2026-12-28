extern alias unity;

using System;
using System.Collections.Generic;
using System.Reflection;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    sealed class Il2CppReferenceArray<T>(int length)
    {
        private readonly T[] items = new T[length];
        public static implicit operator T[](Il2CppReferenceArray<T> buffer) => buffer.items;
    }
}

namespace Photon.Pun
{
    sealed class Room { public IntPtr Pointer = new(1); }
    sealed record Player(int ActorNumber);
    static class PhotonNetwork
    {
        public static Room? CurrentRoom = new();
        public static Player LocalPlayer = new(1), MasterClient = new(1);
        public static bool InRoom = true, IsMasterClient = true, OfflineMode;
    }
}
namespace HarmonyLib
{
    sealed class Harmony(string id)
    {
        public object Patch(MethodInfo target, HarmonyMethod prefix, HarmonyMethod? finalizer = null,
            HarmonyMethod? postfix = null) => id;
        public void UnpatchSelf() { }
    }
    sealed class HarmonyMethod
    {
        public HarmonyMethod(Type type, string name) => _ = AccessTools.Method(type, name);
    }
    static class AccessTools
    {
        public static MethodInfo Method(Type type, string name, Type[] parameters) =>
            type.GetMethod(name, parameters) ?? throw new MissingMethodException(name);
        public static MethodInfo Method(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.Static) ?? throw new MissingMethodException(name);
    }
}

class Singleton<T> where T : new()
{
    public static bool HasInstance = true;
    public static T Instance = new();
}
sealed class MarketShoppingCart
{
    public void Purchase(bool tablet) { }
    public void PurchaseNetwork(bool tablet) { }
}
sealed class NetworkMarketShoppingCart
{
    public void Purchase_Request(bool tablet) { }
    public void Purchase_Response(bool tablet) { }
    public void Purchase_Broadcast(bool tablet) { }
    public void Purchase_RPC(bool tablet) { }
}
sealed class NetworkObjectGenerator : Singleton<NetworkObjectGenerator>
{
    public void SpawnNetworkBox() => throw new InvalidOperationException("Unexpected extra spawn");
}
sealed class BoxGenerator : Singleton<BoxGenerator>
{
    public Box SpawnBox(ProductSO product, Vector3 point, Quaternion rotation, Transform parent) =>
        throw new InvalidOperationException("Unexpected local spawn");
    public Box SpawnBox(Vector3 point, Quaternion rotation, BoxData existing) =>
        throw new InvalidOperationException("Unexpected restoration");
}
sealed class DeliveryManager : Singleton<DeliveryManager>
{
    public Transform m_DeliveryPosition = new();
    public void Delivery() => throw new InvalidOperationException("Unexpected extra delivery");
}
sealed class EmployeeManager : Singleton<EmployeeManager>
{
    public Transform[] m_RestockerSpawnPositions = [new() { position = new Vector3(0, 0, 8) }];
}
sealed class RestockerSO : unity::UnityEngine.Object { public Clerk RestockerPrefab = new(); }
sealed class Clerk : unity::UnityEngine.Object
{
    public NavMeshAgent m_NavmeshAgent = new();
    public Clerk gameObject => this;
    public T GetComponentInChildren<T>(bool inactive) => (T)(object)m_NavmeshAgent;
}
sealed class CartData
{
    public List<ItemQuantity> ProductInCarts = [], FurnituresInCarts = [], BucketsInCarts = [],
        FloorBoxesInCarts = [];
}
sealed record ItemQuantity(int FirstItemID, int FirstItemCount)
{
    public Dictionary<int, int> Products = new() { [FirstItemID] = FirstItemCount };
}
sealed class StorageStreet : Singleton<StorageStreet>
{
    public List<Box> Stock = [];
    public List<Box> GetAllBoxesFromStreet() => Stock;
    public Rect m_RestockableArea = (20, 20);
    public Transform transform = new();
    public Vector3 Center { get => transform.position; set => transform.position = value; }
    public Func<Vector3, bool>? Predicate { get; set; }
    public bool IsWithinRestockableArea(Vector3 p)
    {
        if (Predicate != null) return Predicate(p);
        var local = transform.InverseTransformPoint(p);
        var r = m_RestockableArea;
        return local.x >= r.x && local.x < r.x + r.width && local.z >= r.y && local.z < r.y + r.height;
    }
}
sealed class InventoryManager : Singleton<InventoryManager> { public List<BoxData> Boxes = []; }
sealed class IDManager : Singleton<IDManager>
{
    public List<BoxSO> Boxes = [new()];
    public List<RestockerSO> m_Restockers = [new()];
    public ProductSO ProductSO(int id) => new() { ID = id, GridLayoutInBox = new() { boxSize = (BoxSize)id } };
}
sealed class ProductSO : unity::UnityEngine.Object
{
    public int ID;
    public GridLayout GridLayoutInBox = new();
    public int ProductAmountOnPurchase = 12;
}
sealed class GridLayout { public BoxSize boxSize; }
enum BoxSize { Standard, Large }
sealed class BoxSO : unity::UnityEngine.Object
{
    public BoxSize BoxSize = BoxSize.Standard;
    public Box BoxPrefab = new();
}
sealed class Box : unity::UnityEngine.Object
{
    public bool Racked { get; set; }
    public bool IsBoxOccupied { get; set; }
    public Transform? OccupyOwner { get; set; }
    public Transform? TargetOwner { get; set; }
    public Box gameObject => this;
    public bool activeInHierarchy = true;
    public BoxData Data = new();
    public BoxSize Size = BoxSize.Standard;
    public Transform transform = new();
    public Bounds Bounds, LocalBounds = new(default, new Vector3(.45f, .4f, .45f));
    public BoxCollider? m_MainCollider { get; set; }
    public BoxCollider? Component { get; set; }
    public T? GetComponent<T>() where T : class => Component as T;
}
sealed class BoxData
{
    public bool IsOpen = false;
    public int UID, ProductID = 0, ProductCount = 12;
    public BoxSize Size = BoxSize.Standard;
    public TransformData? Transform;
}
sealed record TransformData(Vector3 Position, Quaternion Rotation);
