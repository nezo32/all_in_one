using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AllInOne.Core.Racks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace HarmonyLib
{
    public sealed record HarmonyMethod(Type Owner, string Name);
    public static class AccessTools
    {
        public static string Method(Type type, string name, Type[]? args = null)
        {
            if (args != null && type.GetMethod(name, args) == null) throw new InvalidOperationException(name);
            return type.Name + "." + name;
        }
    }
    public sealed class Harmony
    {
        private readonly Dictionary<string, MethodInfo> bound = new();
        public string Patch(string target, HarmonyMethod? prefix, HarmonyMethod? postfix, HarmonyMethod? finalizer)
        {
            void Bind(HarmonyMethod? hook, string phase)
            {
                if (hook != null) bound.Add(target + "." + phase, hook.Owner.GetMethod(hook.Name,
                    BindingFlags.NonPublic | BindingFlags.Static) ?? throw new InvalidOperationException(hook.Name));
            }
            Bind(prefix, "before");
            Bind(postfix, "after");
            Bind(finalizer, "finish");
            return target;
        }
        public object? Call(string hook, params object?[] args) => bound[hook].Invoke(null, args);
        public bool Allow(string hook, params object?[] args) => (bool)Call(hook + ".before", args)!;
    }
}

namespace Il2CppSystem.Collections.Generic
{
    public sealed class List<T> : System.Collections.Generic.List<T>
    {
        private static int next;
        public IntPtr Pointer { get; } = ++next;
    }
}

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    public sealed class Il2CppStructArray<T>(params T[] values)
    {
        public int Length => values.Length;
        public T this[int i] => values[i];
    }
}

namespace Photon.Pun
{
    public sealed class PhotonView : Component { }
    public static class PhotonNetwork
    {
        public static bool IsConnected;
        public static DefaultPool PrefabPool = new();
    }
    public sealed class DefaultPool : Object
    {
        public readonly Dictionary<string, GameObject> ResourceCache = new();
        public void Instantiate() { }
    }
}

namespace AllInOne.Mod.Network
{
    public static class PhotonAuthority
    {
        public static bool IsLocalMaster = true;
        public static readonly Room Current = new();
        public sealed class Room { public bool Native = true; }
    }
}

namespace AllInOne.Mod.UI
{
    public static class ComputerSurface
    {
        public static Component? Current;
        public static Component? Local(out object? interaction)
        {
            interaction = null;
            return Current;
        }
    }
}

namespace UnityEngine.InputSystem
{
    public sealed class Key { public bool isPressed, wasPressedThisFrame, wasReleasedThisFrame; }
    public sealed class Keyboard
    {
        public static Keyboard current = new();
        public Key enterKey = new(), numpadEnterKey = new(), spaceKey = new(), escapeKey = new();
    }
    public sealed class Gamepad
    {
        public static Gamepad current = new();
        public Key buttonSouth = new();
    }
    public sealed class Mouse
    {
        public static Mouse current = new();
        public Key leftButton = new();
    }
}

namespace AllInOne.Mod.Racks
{
    internal static class XlRackRuntime
    {
        internal static bool SessionReady = true, ReplicaReady;
    }
    internal static class XlRackPersistence
    {
        internal static bool Ready = true, Compatible = true, NeedsSave = false, NeedsReload = false;
        internal static bool ReviewRequired = false;
        internal static bool AcknowledgeReview()
        {
            if (!Ready) return false;
            ReviewRequired = false;
            return true;
        }
        internal static bool AllowsCart(CartData cart, ItemQuantity? addition) => Compatible;
    }

    internal static class XlRackModel
    {
        internal const string PrefabName = "AllInOne.Rack.XL.27105";
        public static int Built, Released;
        public static bool TryBuild(RackSO source, GameObject template, out RackSO model, out int n, out Vector3 offset)
        {
            ++Built;
            model = new RackSO { ID = XlRackSpec.Id, Cost = source.Cost * 2 };
            model.FurniturePrefab.name = PrefabName;
            model.FurniturePrefab.AddComponent<Rack>().m_ID = XlRackSpec.Id;
            offset = new(.795f, 0, 0);
            n = 2;
            return true;
        }
        public static void Release(RackSO model) { ++Released; Object.Destroy(model); }
    }
}

internal class FurnitureSO : Object
{
    public int ID;
    public float Cost = 200;
    public bool IsMainFurniture = true;
    public int BoxSize = 4;
    public GameObject FurniturePrefab = new() { name = "Rack7" };
    public Sprite FurnitureIcon = new();
}

internal sealed class EscapeMenuManager
{
    public static bool HasInstance => true;
    public static readonly EscapeMenuManager Instance = new();
    public bool IsPauseMenuOpened;
}

internal class RackSO : FurnitureSO { }
internal class Rack : Component
{
    public int m_ID = XlRackSpec.BaseId;
    public Placement m_PlacingMode = new();
    public Component[] m_RackSlots = [new(), new()];
    public Rack() => m_RackSlots[1].transform.position = Vector3.up;
}
internal class Placement
{
    public BoxCollider m_PlacingModeCollider = new(), m_PlacingCollider = new(), m_PlacingModeCollider2 = new();
}
internal class NetworkRack : Component { }
internal class IDManager : Object
{
    public static IDManager Instance = new();
    public static bool HasInstance => Instance;
    public Il2CppSystem.Collections.Generic.List<FurnitureSO> m_Furnitures = new();
    public Il2CppSystem.Collections.Generic.List<FurnitureSO> Furnitures => m_Furnitures;
    public bool WrongLookup;
    public FurnitureSO FurnitureSO(int id) => m_Furnitures.FirstOrDefault(x =>
        x.ID == (id == XlRackSpec.Id && WrongLookup ? XlRackSpec.BaseId : id))!;
}

internal enum SalesType { PRODUCT, SHELF }
internal class ItemQuantity(int id, int count, float price)
{
    public Dictionary<int, int> Products = new() { [id] = count };
    public Dictionary<int, float> ProductPrice = new() { [id] = price };
    public Dictionary<int, bool> ItemProcessData = new();
    public int FirstItemID => Products.Keys.First();
    public int FirstItemCount => Products[FirstItemID];
}
internal class CartData : Object
{
    public List<ItemQuantity> FurnituresInCarts = new(), ProductInCarts = new(), BucketsInCarts = new(), FloorBoxesInCarts = new();
}
internal class CartManager
{
    public static bool HasInstance => true;
    public static CartManager Instance = new();
    public MarketShoppingCart MarketShoppingCart = new();
    public CartData m_CartData => MarketShoppingCart.CartData;
}
internal class MarketShoppingCart : Component
{
    public CartData CartData = new();
    public int ItemCountInCart => CartData.FurnituresInCarts.Sum(row => row.FirstItemCount);
    public float CurrentShippingCost = 5, Amount = 405;
    public List<CartItem> m_CartItems = new();
    public Component m_computerRef = new();
    public Button m_PurchaseButton = new();
    public float GetTotalPrice() => Amount;
    public void TryAddProduct() { }
    public void Purchase() { }
    public void PurchaseNetwork() { }
    public void ReGenerateCartUI() { }
    public void UpdateTotalPrice() { }
}
internal class NetworkMarketShoppingCart
{
    public MarketShoppingCart MarketShoppingCart => CartManager.Instance.MarketShoppingCart;
    public void Purchase_Request() { }
    public void Purchase_Response() { }
    public void TryAddProduct_RPC() { }
    public void AddProduct_RPC() { }
}
internal class FurnituresViewer : Component
{
    public MarketShoppingCart ShoppingCart => CartManager.Instance.MarketShoppingCart;
    public Component m_computerRef => ShoppingCart.m_computerRef;
    public readonly List<FurnitureSalesItem> m_ShelvesSalesItems = new();
    public Transform m_ProductsContent = new();
    public FurnitureSalesItem m_FurnitureSalesItemPrefab = new();
    public int Refreshed;
    public void RefreshScrollers() => ++Refreshed;
    public void OnEnable() { }
    public void SpawnFurnitures() { }
    public void SwitchLayout() { }
}
internal class SalesRow : Component
{
    public int m_ProductID;
    public SalesType m_SalesType = SalesType.SHELF;
    public TMP_Text m_ProductNameText = new();
    public float m_TotalPrice = 400;
}
internal class CartItem : SalesRow
{
    public int ProductID => m_ProductID;
    public Image m_ItemVisual = new();
}
internal class FurnitureSalesItem : SalesRow, ICloneable
{
    public int m_ProductId;
    public ItemQuantity m_ProductQuantity = null!;
    public FurnituresViewer m_ShelvesViewer = null!;
    public Image m_ProductIcon = new();
    public TMP_Text Action;
    public FurnitureSalesItem()
    {
        gameObject.AddComponent<Button>();
        Action = gameObject.AddComponent<TMP_Text>();
        Action.text = "Add";
    }
    public object Clone() => new FurnitureSalesItem();
    public void Setup(int id, FurnituresViewer viewer)
    {
        m_ProductID = m_ProductId = id;
        m_ProductQuantity = new(id, 1, IDManager.Instance.FurnitureSO(id).Cost);
        m_ShelvesViewer = viewer;
    }
    public void AddToCart() { }
    public void ReSetup() { }
}
internal static class LocalizationManager { public static void LocalizedFurnitureName() { } }
internal class DeliveryManager
{
    public static bool HasInstance => true;
    public static DeliveryManager Instance = new();
    public Transform m_DeliveryPosition = new();
    public void Delivery() { }
}
internal class FurnitureBox : Object { public int Size = 4; }
internal class BoxGenerator
{
    public static bool HasInstance => true;
    public static BoxGenerator Instance = new();
    public FurnitureBox Box = new();
    public FurnitureBox GetShelfBoxBySize(int size) => Box;
}
internal static class FurnitureGenerator { public static bool HasInstance => true; }
internal static class NetworkObjectGenerator { public static bool HasInstance => true; }
internal class FurnitureBoxData : Object { public int FurnitureID = XlRackSpec.Id; }
internal class InventoryManager
{
    public static bool HasInstance => true;
    public static InventoryManager Instance = new();
    public List<FurnitureBoxData> m_ShelfBoxes = new();
}
internal class MoneyManager
{
    public static bool HasInstance => true;
    public static MoneyManager Instance = new();
    public float Money = 1000;
    public void MoneyTransition() { }
}
