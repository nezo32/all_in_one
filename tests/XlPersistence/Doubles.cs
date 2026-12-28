extern alias unity;

using System;
using System.Collections.Generic;
using System.IO;
using AllInOne.Mod.Racks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;
using Native = Il2CppSystem.Object;
using Progression = SaveManager.ProgressionContainer;

namespace Il2CppSystem
{
    public class Object
    {
        private static long next;
        public IntPtr Pointer { get; private set; } = new(++next);
        public new Object MemberwiseClone()
        {
            var copy = (Object)base.MemberwiseClone();
            copy.Pointer = new(++next);
            return copy;
        }
        public T Cast<T>() where T : Object => (T)this;
    }

    public sealed class String { public static explicit operator String(string _) => new(); }
}

namespace Il2CppSystem.Collections.Generic
{
    public sealed class List<T> : Native
    {
        private readonly System.Collections.Generic.List<T> data = [];
        public T this[int i] { get => data[i]; set => data[i] = value; }
        public void Add(T value) => data.Add(value);
        public int Count => data.Count;
    }
}

public enum BoxSize { Large }

public class TransformData(Vector3 position, Quaternion rotation)
{
    public Vector3 Position = position;
    public Quaternion Rotation = rotation;
}

public class BoxData : Native
{
    public int m_UID, ProductID, ProductCount;
    public BoxSize Size;
    public bool IsOpen;
    public TransformData? Transform;
}

public class RackSlotData : Native
{
    public Il2CppSystem.Collections.Generic.List<BoxData> RackedBoxDatas = new();
    public int ProductID, BoxID;
}

public class RackData : Native
{
    public int FurnitureID;
    public TransformData Transform = null!;
    public Il2CppSystem.Collections.Generic.List<RackSlotData> RackSlots = new();
}

public class Auxiliary
{
    public List<int>? DisplaySlots, VendingSlots;
    public float CollectedMoney;
    public int paintAmount;
    public string? SignName;
    public int[]? FlavourData, ConeCounts;
}

public sealed class FurnitureBoxData(BoxSize size, int id) : Native
{
    public BoxSize Size = size;
    public int FurnitureID = id;
    public TransformData Transform = null!;
    public RackData rackData = null!;
    public Auxiliary? bucketData, displayData, vendingData, categorySignData, iceCreamStandData;
}

public class FurnitureData { public int FurnitureID; }

public class ItemQuantity(int id, float price)
{
    public Dictionary<int, int> Products = new() { [id] = 1 };
    public Dictionary<int, float> ProductPrice = new() { [id] = price };
    public Dictionary<int, bool> ItemProcessData = [];
    public int FirstItemID => id;
    public int FirstItemCount { get => Products[id]; set => Products[id] = value; }
    public void SetItemProcessed(int key, bool value) => ItemProcessData[key] = value;
}

public class CartData : Native
{
    public Il2CppSystem.Collections.Generic.List<ItemQuantity> FurnituresInCarts = new();
}

public class SaveInfo
{
    public bool IsCorrupt;
    public int SlotIndex;
    public string Path = "fixture";
}

public class SaveManager : Native
{
    public class ProgressionContainer : Native
    {
        public float Money;
        public CartData CartData = new();
        public Il2CppSystem.Collections.Generic.List<RackData> RackDatas = new();
        public Il2CppSystem.Collections.Generic.List<BoxData> BoxDatas = new();
        public Il2CppSystem.Collections.Generic.List<FurnitureBoxData> FurnitureBoxDatas = new();
        public Il2CppSystem.Collections.Generic.List<FurnitureBoxData> BucketBoxDatas = new();
        public Il2CppSystem.Collections.Generic.List<FurnitureData> FurnitureDatas = new();
        public void CopyFrom(Progression source)
        {
            Money = source.Money;
            CartData = new CartData { FurnituresInCarts = Copy(source.CartData.FurnituresInCarts) };
            RackDatas = Copy(source.RackDatas);
            BoxDatas = Copy(source.BoxDatas);
            FurnitureBoxDatas = Copy(source.FurnitureBoxDatas);
            static Il2CppSystem.Collections.Generic.List<T> Copy<T>(Il2CppSystem.Collections.Generic.List<T> rows)
            {
                var result = new Il2CppSystem.Collections.Generic.List<T>();
                for (int i = 0; i < rows.Count; i++) result.Add(rows[i]);
                return result;
            }
        }
    }
    public static bool HasInstance => true;
    public static SaveManager Instance = new();
    public SaveInfo m_SlotInfo = new();
    public string CurrentSaveFilePath => m_SlotInfo.Path;
    public string GetSlotPath(int slot) => CurrentSaveFilePath;
    public Progression Progression = new();
    public bool IsSaveFileLoaded => true;
    public ES3Settings m_ES3Settings = new();
    public Il2CppSystem.Action? OnSaveFinished;
    public int Warnings;
    public void ShowSaveErrorMessage(string _) => Warnings++;
    public void CreateLoadNewSave(SaveInfo _) { }
    public void CreateLoadNewSave_MP(SaveInfo _) { }
    public void ApplySaveData() { }
    public void Save(string _) { }
}

public sealed class Rack : unity::UnityEngine.Object
{
    public int m_ID;
    public RackData m_RackData = null!;
    public Mode m_PlacingMode = new();
    public Transform transform = new();
    public sealed class Mode : unity::UnityEngine.Object { public bool m_PlacingMode; }
}

public sealed class RackInteraction
{
    public Rack? m_Rack;
    public void BoxUpRack() { }
    public void BoxUpRackNetwork() { }
}

public sealed class FurnitureBoxInteraction
{
    public FurnitureBoxData? m_FurnitureBoxData;
    public void SellFurniture() { }
    public void SellFurnitureOrder() { }
}

public sealed class FurnitureBox : unity::UnityEngine.Object
{
    public FurnitureBoxData m_Data = null!;
    public BoxSize m_Size;
    public Collider m_Collider = new BoxCollider();
    public T[] GetComponentsInChildren<T>(bool _) where T : Collider => [(T)m_Collider];
    public Transform transform = new();
    public FurnitureBox() => m_Collider.transform = transform;
}

public class BoxGenerator
{
    public static bool HasInstance => true;
    public static BoxGenerator Instance = new();
    public readonly FurnitureBox Template = new();
    public FurnitureBox GetShelfBoxBySize(BoxSize size) => Template;
}

public class DeliveryManager
{
    public static bool HasInstance => true;
    public static DeliveryManager Instance = new();
    public Transform m_DeliveryPosition = new();
}

public class RackSO { public BoxSize BoxSize; public float Cost = 20; }
public class RackManager
{
    public static bool HasInstance => true;
    public static RackManager Instance = new();
    public Il2CppSystem.Collections.Generic.List<RackData> m_RackDatas = null!;
}
public class InventoryManager
{
    public static bool HasInstance => true;
    public static InventoryManager Instance = new();
    public Il2CppSystem.Collections.Generic.List<FurnitureBoxData> m_ShelfBoxes = null!;
}
public class CartManager
{
    public static bool HasInstance => true;
    public static CartManager Instance = new();
    public CartData m_CartData = null!;
}

namespace AllInOne.Mod.Racks
{
    public static class XlRackCatalog
    {
        public static bool CheckoutInProgress, Other, Registered = true;
        public static bool RequiresReview;
        public static string? NetworkKey;
        public static void PrepareNetwork(string key) => NetworkKey = key;
        public static bool Foreign() => Other;
        public static bool TryGet(out RackSO model, out int slots, out Vector3 offset)
        {
            model = new();
            slots = 2;
            offset = new(1, 0, 0);
            return Registered;
        }
    }
}

namespace AllInOne.Mod.Persistence
{
    public static class GameSaveRoot
    {
        public static string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures");
    }
}
namespace AllInOne.Mod.Network
{
    public record struct ShopSession(int Id);
    public static class PhotonAuthority
    {
        public static bool IsLocalMaster = true;
        public static ShopSession Current = new(1);
    }
}
namespace Photon.Pun { public static class PhotonNetwork { public static bool InRoom, IsConnected; } }
namespace Il2CppSystem
{
    public sealed class Action
    {
        private System.Action? callback;
        public static implicit operator Action(System.Action fn) => new() { callback = fn };
        public static Action? operator +(Action? a, Action? b) => new() { callback = a?.callback + b?.callback };
        public static Action? operator -(Action? a, Action? b) => new() { callback = a?.callback - b?.callback };
        public void Invoke() => callback?.Invoke();
    }
}
namespace HarmonyLib
{
    public class Harmony
    {
        public object Patch(object target, HarmonyMethod? prefix, HarmonyMethod? postfix, HarmonyMethod? finalizer) => target;
    }
    public class HarmonyMethod { public HarmonyMethod(Type type, string name) { } }
}
namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    public sealed class Il2CppReferenceArray<T> { public Il2CppReferenceArray(int count) { } }
    public sealed class Il2CppStructArray<T>(int count)
    {
        private readonly T[] values = new T[count];
        public Span<T> AsSpan() => values;
    }
}
namespace Il2CppInterop.Runtime { public static class Il2CppType { public static Native Of<T>() => Type<T>.Value; private static class Type<T> { public static Native Value = new(); } } }
namespace ES3Types { public sealed class ES3Type { public Native type = Il2CppInterop.Runtime.Il2CppType.Of<Progression>(); } }

public class ES3Settings
{
    public ES3.Location location = ES3.Location.Cache;
    public string path = "fixture";
}
public class ES3File : Native
{
    public class Entry(Progression value)
    {
        public Progression Graph = Copy(value);
        private static Progression Copy(Progression graph)
        {
            var snapshot = new Progression();
            snapshot.CopyFrom(graph);
            return snapshot;
        }
        public ES3Types.ES3Type type = new();
        public Il2CppStructArray<byte> bytes = Bytes(value);
        public static Il2CppStructArray<byte> Bytes(Progression graph)
        {
            var result = new Il2CppStructArray<byte>(32);
            XlRackProjection.Fingerprint(graph).CopyTo(result.AsSpan());
            return result;
        }
    }
    public class Table : Dictionary<string, Entry>
    {
        private static int next;
        public IntPtr Pointer = new(++next);
    }
    public static Dictionary<string, ES3File> cachedFiles = [];
    public static ES3File GetOrCreateCachedFile(ES3Settings settings) => cachedFiles[settings.path];
    public Table cache = new();
    public bool syncWithFile = true;
    public string[] GetKeys() => System.Linq.Enumerable.ToArray(cache.Keys);
    public void Save<T>(string key, T value) where T : Progression => cache[key] = new Entry(value);
    public void LoadInto<T>(string key, T target) where T : Progression => target.CopyFrom(cache[key].Graph);
}
public static class ES3
{
    public enum Location { Cache, File }
    public static void Serialize(Native value, ES3Types.ES3Type type, ES3Settings settings) { }
    public static void StoreCachedFile(string filePath) { }
}
