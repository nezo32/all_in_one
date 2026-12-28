extern alias unity;

using System;
using AllInOne.Core.Racks;
using HarmonyLib;
using Photon.Pun;
using unity::UnityEngine;
using FurnitureList = Il2CppSystem.Collections.Generic.List<FurnitureSO>;

namespace AllInOne.Mod.Racks;

// Registration makes an ID resolvable, never authorizes a transaction. Both
// save restoration and the room handshake need to see the model before that.
internal static partial class XlRackCatalog
{
    private sealed record Entry(FurnitureList List, RackSO Source, RackSO Model,
        int Slots, Vector3 Offset, Sprite Icon, DefaultPool? Pool, string? Key);

    private static Entry? current;
    private static FurnitureList? published;
    private static string? observedKey;
    private static bool installed, building;
    private static long retryAt, refreshAt;
    private static int thread;
    internal static string? NetworkKey => current?.Key;

    internal static void Install(Harmony harmony)
    {
        installed = false;
        thread = Environment.CurrentManagedThreadId;
        void Patch(Type type, string name, string? prefix, string? postfix = null, string? finalizer = null)
        {
            static HarmonyMethod? Bind(string? hook) =>
                hook == null ? null : new HarmonyMethod(typeof(XlRackCatalog), hook);
            var original = type == typeof(FurnitureSalesItem) && name == nameof(FurnitureSalesItem.Setup)
                ? AccessTools.Method(type, name, new[] { typeof(int), typeof(FurnituresViewer) })
                : AccessTools.Method(type, name);
            if (original == null || harmony.Patch(original, prefix: Bind(prefix),
                    postfix: Bind(postfix), finalizer: Bind(finalizer)) == null)
                throw new InvalidOperationException($"Missing XL hook {type.Name}.{name}");
        }

        Patch(typeof(FurnitureSalesItem), nameof(FurnitureSalesItem.AddToCart), nameof(Click));
        Patch(typeof(MarketShoppingCart), nameof(MarketShoppingCart.TryAddProduct), nameof(Add));
        Patch(typeof(MarketShoppingCart), nameof(MarketShoppingCart.Purchase), nameof(Buy), null, nameof(Finish));
        Patch(typeof(MarketShoppingCart), nameof(MarketShoppingCart.PurchaseNetwork), nameof(NetworkBuy));
        Patch(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_Request), nameof(Request));
        Patch(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_Response), nameof(Response));
        Patch(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.TryAddProduct_RPC), nameof(RemoteAdd));
        Patch(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.AddProduct_RPC), nameof(Replicate));
        Patch(typeof(MoneyManager), nameof(MoneyManager.MoneyTransition), nameof(Debit));
        Patch(typeof(DeliveryManager), nameof(DeliveryManager.Delivery), nameof(Deliver));
        Patch(typeof(LocalizationManager), nameof(LocalizationManager.LocalizedFurnitureName), nameof(Name));
        Patch(typeof(FurnituresViewer), nameof(FurnituresViewer.SpawnFurnitures), nameof(Prepare), nameof(View));
        Patch(typeof(FurnituresViewer), nameof(FurnituresViewer.OnEnable), null, nameof(View));
        Patch(typeof(FurnituresViewer), nameof(FurnituresViewer.SwitchLayout), null, nameof(View));
        Patch(typeof(FurnitureSalesItem), nameof(FurnitureSalesItem.Setup), null, nameof(Rebound));
        Patch(typeof(FurnitureSalesItem), nameof(FurnitureSalesItem.ReSetup), null, nameof(Rebound));
        Patch(typeof(MarketShoppingCart), nameof(MarketShoppingCart.ReGenerateCartUI), null, nameof(Cart));
        Patch(typeof(DefaultPool), nameof(DefaultPool.Instantiate), nameof(PreparePool));
        installed = true;
    }

    internal static bool TryGet(out RackSO model, out int slotsPerSection, out Vector3 halfOffset)
    {
        model = null!;
        slotsPerSection = 0;
        halfOffset = default;
        if (!installed || building || Environment.CurrentManagedThreadId != thread) return false;
        try
        {
            var manager = IDManager.HasInstance ? IDManager.Instance : null;
            if (!manager || manager!.m_Furnitures == null) return false;
            bool network = PhotonNetwork.IsConnected;
            if (current is { } old && !Valid(manager, old)) Unregister();

            if (current == null && !network && Environment.TickCount64 >= retryAt)
            {
                retryAt = Environment.TickCount64 + 5_000;
                if (Source(manager, null) is { } source) Register(manager, source, source.FurniturePrefab, null, null);
            }
            if (current == null && network && Environment.TickCount64 >= retryAt)
            {
                retryAt = Environment.TickCount64 + 2_000;
                var pool = PhotonNetwork.PrefabPool?.TryCast<DefaultPool>();
                if (Source(manager, null) is { } original && pool != null)
                    Discover(pool, original);
            }
            if (current is not { } entry) return false;
            model = entry.Model;
            slotsPerSection = entry.Slots;
            halfOffset = entry.Offset;
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static void PrepareNetwork(string key)
    {
        if (key == null || !key.Contains(XlRackModel.PrefabName, StringComparison.Ordinal)) return;
        try
        {
            var pool = PhotonNetwork.PrefabPool?.TryCast<DefaultPool>();
            if (pool != null) PreparePool(pool, key);
        }
        catch (Exception) { }
    }

    private static void Discover(DefaultPool pool, RackSO source)
    {
        string? key = null;
        foreach (var path in pool.ResourceCache.Keys)
        {
            var prefab = pool.ResourceCache[path];
            if (!prefab || prefab.GetComponent<Rack>()?.m_ID != XlRackSpec.BaseId ||
                !prefab.GetComponent<NetworkRack>() || !prefab.GetComponent<PhotonView>()) continue;
            if (!Keys(path, source.FurniturePrefab.name, out var original, out var proposed) &&
                !Keys(path, source.name, out original, out proposed)) continue;
            if (original != path || (key != null && key != proposed)) return;
            key = proposed;
        }
        if ((key ?? observedKey) is { } candidate) PreparePool(pool, candidate);
    }

    private static RackSO? Source(IDManager manager, RackSO? expected)
    {
        var list = manager.m_Furnitures;
        if (list == null || manager.Furnitures?.Pointer != list.Pointer) return null;
        RackSO? source = null;
        bool found = false;
        for (int i = 0; i < list.Count; ++i)
        {
            var item = list[i];
            if (!item) continue;
            if (item.ID == XlRackSpec.BaseId)
            {
                if (source) return null;
                source = item.TryCast<RackSO>();
                if (!source) return null;
            }
            else if (item.ID == XlRackSpec.Id)
            {
                if (expected == null || found || item != expected) return null;
                found = true;
            }
        }
        return found == (expected != null) && source && source!.IsMainFurniture &&
            source.FurniturePrefab && manager.FurnitureSO(XlRackSpec.BaseId) == source ? source : null;
    }

    // A pre-existing SKU belongs to its original owner. Never grant this
    // exception after losing our own registration in the same catalogue.
    internal static bool Foreign()
    {
        try
        {
            if (current != null || building || !IDManager.HasInstance) return false;
            var manager = IDManager.Instance;
            var list = manager.m_Furnitures;
            if (list == null || list.Pointer == published?.Pointer) return false;
            FurnitureSO? foreign = null;
            for (int i = 0; i < list.Count; ++i)
            {
                var item = list[i];
                if (!item || item.ID != Id) continue;
                if (foreign) return false;
                foreign = item;
            }
            return foreign && manager.FurnitureSO(Id) == foreign;
        }
        catch (Exception) { return false; }
    }

    private static bool Valid(IDManager manager, Entry entry)
    {
        if (!entry.Model || !entry.Icon || !entry.Model.FurniturePrefab || entry.Model.ID != XlRackSpec.Id ||
            !entry.Source || entry.Model.BoxSize != entry.Source.BoxSize || entry.Model.Cost <= 0 ||
            !float.IsFinite(entry.Model.Cost) || entry.Source.Cost * 2 != entry.Model.Cost ||
            entry.List.Pointer != manager.m_Furnitures.Pointer || Source(manager, entry.Model) != entry.Source ||
            manager.FurnitureSO(XlRackSpec.Id) != entry.Model) return false;
        if (entry.Key == null) return !PhotonNetwork.IsConnected;
        var pool = PhotonNetwork.PrefabPool?.TryCast<DefaultPool>();
        return PhotonNetwork.IsConnected && pool != null && entry.Pool?.Pointer == pool.Pointer &&
            pool.ResourceCache.ContainsKey(entry.Key) && pool.ResourceCache[entry.Key] == entry.Model.FurniturePrefab;
    }

    private static void Register(IDManager manager, RackSO source, GameObject template, DefaultPool? pool, string? key)
    {
        if (building || current != null || (key != null && (pool == null || pool.ResourceCache.ContainsKey(key))))
            return;
        building = true;
        RackSO? made = null;
        Sprite? icon = null;
        Entry? candidate = null;
        try
        {
            if (!XlRackModel.TryBuild(source, template, out var model, out int count, out var offset)) return;
            made = model;
            if (!made || made == source || made.FurniturePrefab == template || made.ID != XlRackSpec.Id ||
                count <= 0 || Source(manager, null) != source) return;
            icon = XlRackUi.Icon(model, offset);
            if (!icon) return;
            model.FurnitureIcon = icon;
            candidate = new Entry(manager.m_Furnitures, source, model, count, offset, icon, pool, key);
            if (key != null) pool!.ResourceCache.Add(key, made.FurniturePrefab);
            candidate.List.Add(made);
            if (Valid(manager, candidate))
            {
                published = candidate.List;
                if (key != null) observedKey = key;
                current = candidate;
                retryAt = 0;
            }
        }
        finally
        {
            if (current == null)
            {
                if (candidate != null) Detach(candidate);
                if (icon) XlRackUi.Release(icon!);
                if (made && made != source) XlRackModel.Release(made!);
            }
            building = false;
        }
    }

    // Observe the key the game actually requested. PUN prefixes OR suffixes
    // the name, so a bare name guessed from a ScriptableObject is insufficient.
    // This runs before the pool lookup, also on a joining peer's first spawn.
    private static void PreparePool(DefaultPool __instance, string __0)
    {
        if (!installed || building || Environment.CurrentManagedThreadId != thread ||
            string.IsNullOrEmpty(__0) || __0.Length > 256) return;
        try
        {
            if (!PhotonNetwork.IsConnected || PhotonNetwork.PrefabPool?.Pointer != __instance.Pointer ||
                !IDManager.HasInstance || __instance.ResourceCache == null) return;
            var manager = IDManager.Instance;
            if (current?.Key is { } prior)
            {
                if (__0 != prior || Valid(manager, current)) return;
                Unregister();
            }
            var basis = manager.FurnitureSO(XlRackSpec.BaseId);
            if (!basis || !basis.FurniturePrefab) return;
            var cache = __instance.ResourceCache;
            string? key = null;
            GameObject? template = null;
            foreach (var name in new[] { basis.FurniturePrefab.name, basis.name })
            {
                if (!Keys(__0, name, out var original, out var proposed)) continue;
                var resolved = cache.ContainsKey(original) ? cache[original] : Resources.Load<GameObject>(original);
                if (!resolved || resolved.GetComponent<Rack>()?.m_ID != XlRackSpec.BaseId ||
                    !resolved.GetComponent<PhotonView>() || !resolved.GetComponent<NetworkRack>()) continue;
                if (template && (template != resolved || key != proposed)) return;
                template = resolved;
                key = proposed;
            }
            if (!template || key == null) return;
            if (cache.ContainsKey(key) || Resources.Load<GameObject>(key)) return;
            if (current != null) Unregister();
            if (Source(manager, null) is { } source) Register(manager, source, template!, __instance, key);
        }
        catch (Exception) { /* Never interfere with the game's normal pool lookup. */ }
    }

    internal static bool Keys(string request, string baseName, out string original, out string key)
    {
        original = key = "";
        if (string.IsNullOrEmpty(baseName) || baseName == XlRackModel.PrefabName ||
            request.Contains("..", StringComparison.Ordinal) || request.IndexOfAny(new[] { '\\', ':', '\0' }) >= 0)
            return false;
        string name = request.Contains(XlRackModel.PrefabName, StringComparison.Ordinal)
            ? XlRackModel.PrefabName : baseName;
        int start = request.IndexOf(name, StringComparison.Ordinal);
        if (start < 0 || (start > 0 && start + name.Length != request.Length) ||
            request.LastIndexOf(name, StringComparison.Ordinal) != start) return false;
        string before = request[..start], after = request[(start + name.Length)..];
        original = before + baseName + after;
        key = before + XlRackModel.PrefabName + after;
        return original != key;
    }

    private static void Detach(Entry entry)
    {
        try
        {
            for (int i = entry.List.Count - 1; i >= 0; --i)
                if (entry.List[i]?.Pointer == entry.Model.Pointer) entry.List.RemoveAt(i);
        }
        catch (Exception) { }
        try
        {
            var pool = entry.Pool;
            if (pool != null && entry.Key is { } key && pool.ResourceCache.ContainsKey(key) &&
                pool.ResourceCache[key]?.Pointer == entry.Model.FurniturePrefab?.Pointer) pool.ResourceCache.Remove(key);
        }
        catch (Exception) { }
    }

    private static void Unregister()
    {
        var entry = current;
        current = null;
        try { XlRackUi.Reset(); } catch (Exception) { }
        if (entry == null) return;
        Detach(entry);
        try { XlRackUi.Release(entry.Icon); } catch (Exception) { }
        try { XlRackModel.Release(entry.Model); } catch (Exception) { }
    }

    internal static void Reset()
    {
        ResetCheckout();
        Unregister();
        published = null;
        observedKey = null;
        retryAt = refreshAt = 0;
    }

    internal static void ChangeSession()
    {
        ResetCheckout();
        retryAt = refreshAt = 0;
        try
        {
            XlRackUi.Reset();
            if (current != null && (!IDManager.HasInstance || !Valid(IDManager.Instance, current)))
                Unregister();
        }
        catch (Exception) { Unregister(); }
    }

    private static void Prepare() => TryGet(out _, out _, out _);

    internal static void Update()
    {
        XlRackUi.ReviewTick();
        long now = Environment.TickCount64;
        if (now < refreshAt) return;
        refreshAt = now + 400;
        if (!TryGet(out _, out _, out _) || current == null) return;
        try { XlRackUi.Refresh(current.Model, DisplayStatus()); }
        catch (Exception) { /* A stale PC must not break the shop loop. */ }
    }
}
