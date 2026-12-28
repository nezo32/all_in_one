extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;

namespace AllInOne.Mod.Racks;

internal enum XlAvailability { Ready, Unavailable, HostOnly, PriceChanged, Waiting, Verify, CheckCart, Save, Remove, Confirm, Reload }

internal static partial class XlRackCatalog
{
    private const int Id = XlRackSpec.Id;
    private static long nextClick, nextBuy, noticeUntil;
    private static XlAvailability notice;
    private static MarketShoppingCart? changedQuote;
    private static bool uncertain;
    private static Checkout? active;
    internal static bool CheckoutInProgress => active != null;
    internal static bool RequiresReview => uncertain;

    private sealed class Checkout
    {
        public readonly HashSet<IntPtr> Before = Boxes();
        public readonly float Money = MoneyManager.Instance.Money;
        public readonly int Ordered;
        public readonly float Expected;
        public int Deliveries;
        public float Debits;
        public Checkout(int ordered, float expected) => (Ordered, Expected) = (ordered, expected);
    }

    private static HashSet<IntPtr> Boxes()
    {
        var list = InventoryManager.Instance.m_ShelfBoxes;
        var ids = new HashSet<IntPtr>();
        for (int i = 0; i < list.Count; ++i)
            if (list[i]?.FurnitureID == Id && !ids.Add(list[i].Pointer))
                throw new InvalidOperationException("Ambiguous furniture box.");
        return ids;
    }

    private static void ResetCheckout()
    {
        active = null;
        changedQuote = null;
        uncertain = false;
        nextClick = nextBuy = noticeUntil = 0;
    }

    private static bool Refuse(XlAvailability reason)
    {
        notice = reason;
        noticeUntil = Environment.TickCount64 + 3_000;
        refreshAt = 0;
        return false;
    }

    private static XlAvailability DisplayStatus()
    {
        var status = Status();
        if (changedQuote && status == XlAvailability.Ready) return XlAvailability.PriceChanged;
        return status == XlAvailability.Ready && Environment.TickCount64 < noticeUntil ? notice : status;
    }

    // Waiting for the next frame alone is insufficient if the player closed
    // the PC. Release only after showing that cart, with time to read the quote.
    internal static void QuoteVisible(MarketShoppingCart cart)
    {
        if (!changedQuote || changedQuote != cart) return;
        changedQuote = null;
        nextBuy = noticeUntil = Environment.TickCount64 + 3_000;
        notice = XlAvailability.PriceChanged;
    }

    private static XlAvailability Status()
    {
        if (active != null) return XlAvailability.Waiting;
        if (PhotonNetwork.IsConnected && !PhotonAuthority.IsLocalMaster) return XlAvailability.HostOnly;
        if (XlRackPersistence.NeedsReload) return XlAvailability.Reload;
        if (XlRackPersistence.NeedsSave) return XlAvailability.Save;
        if (!TryGet(out var model, out _, out _) || !XlRackPersistence.Ready || !XlRackRuntime.SessionReady ||
            !DeliveryManager.HasInstance || !DeliveryManager.Instance.m_DeliveryPosition ||
            !BoxGenerator.HasInstance || !FurnitureGenerator.HasInstance || !InventoryManager.HasInstance ||
            InventoryManager.Instance.m_ShelfBoxes == null || !MoneyManager.HasInstance)
            return XlAvailability.Unavailable;
        if (PhotonNetwork.IsConnected
                ? NetworkKey == null || !NetworkObjectGenerator.HasInstance
                : !PhotonAuthority.Current.Native)
            return XlAvailability.Unavailable;
        var box = BoxGenerator.Instance.GetShelfBoxBySize(model.BoxSize);
        if (!box || box.Size != model.BoxSize) return XlAvailability.Unavailable;
        if (!(uncertain || XlRackPersistence.ReviewRequired)) return XlAvailability.Ready;
        var cart = CartManager.HasInstance ? CartManager.Instance.m_CartData : null;
        if (cart?.FurnituresInCarts == null) return XlAvailability.Unavailable;
        return InCart(cart, model.Cost) == 0 ? XlAvailability.Verify : XlAvailability.Remove;
    }

    private static bool Contains(ItemQuantity? item) => item != null &&
        (item.Products?.ContainsKey(Id) == true || item.ProductPrice?.ContainsKey(Id) == true ||
         item.ItemProcessData?.ContainsKey(Id) == true);

    // A stock addition may carry only ID and quantity. A supplied price must
    // agree with the unique live RackSO. Never accept a second ID in that row.
    private static int Quantity(ItemQuantity row, float cost)
    {
        if (row.Products?.Count != 1 || !row.Products.ContainsKey(Id) || row.FirstItemID != Id ||
            row.FirstItemCount <= 0 || row.Products[Id] != row.FirstItemCount ||
            !float.IsFinite(cost * row.FirstItemCount)) return -1;
        if (row.ProductPrice is { Count: > 0 } prices &&
            (prices.Count != 1 || !prices.ContainsKey(Id) || prices[Id] != cost)) return -1;
        if (row.ItemProcessData is { Count: > 0 } flags &&
            (flags.Count != 1 || !flags.ContainsKey(Id) || flags[Id])) return -1;
        return row.FirstItemCount;
    }

    private static int InCart(CartData? data, float cost)
    {
        var rows = data?.FurnituresInCarts;
        int count = 0;
        for (int i = 0; i < (rows?.Count ?? 0); ++i)
        {
            var row = rows![i];
            if (!Contains(row)) continue;
            if (count != 0) return -1;
            count = Quantity(row, cost);
        }
        return count;
    }

    private static bool Click(FurnitureSalesItem __instance)
    {
        try
        {
            if (__instance.m_ProductId != Id && __instance.m_ProductID != Id) return true;
            if (Foreign()) return true;
            long now = Environment.TickCount64;
            if (current == null || now < nextClick || !__instance.isActiveAndEnabled ||
                __instance.m_ProductId != Id || __instance.m_ProductID != Id ||
                __instance.m_SalesType != SalesType.SHELF) return false;
            var state = Status();
            if (state == XlAvailability.Verify)
            {
                if (XlRackUi.Review(__instance))
                {
                    uncertain = false;
                    noticeUntil = 0;
                }
                refreshAt = 0;
                return false;
            }
            if (state != XlAvailability.Ready || Quantity(__instance.m_ProductQuantity, current.Model.Cost) <= 0 ||
                !XlRackUi.FreshAfterReview(__instance)) return false;
            nextClick = now + 350;
            return true;
        }
        catch (Exception) { return false; }
    }

    private static bool Add(MarketShoppingCart __instance, ItemQuantity __0, SalesType __1)
    {
        if (__1 != SalesType.SHELF || Foreign()) return true;
        try
        {
            bool xl = Contains(__0);
            if (!xl && (__0?.Products?.ContainsKey(XlRackSpec.BaseId) != true || Ordinary(__instance))) return true;
            if (current == null || (xl && XlRackUi.AwaitingNewClick) ||
                Status() != XlAvailability.Ready || !CartManager.HasInstance ||
                __instance != CartManager.Instance.MarketShoppingCart ||
                !XlRackPersistence.AllowsCart(__instance.CartData, __0))
                return Refuse(XlAvailability.CheckCart);
            if (!xl) return true;
            float cost = current.Model.Cost;
            int add = Quantity(__0, cost), prior = InCart(__instance.CartData, cost);
            if (add <= 0 || prior < 0 || (long)prior + add > int.MaxValue / 2 ||
                !float.IsFinite(cost * (prior + add))) return Refuse(XlAvailability.CheckCart);
            noticeUntil = 0;
            return true;
        }
        catch (Exception) { return false; }
    }

    // GetTotalPrice also consults affordability and shipping. Derive the
    // expected charge independently from the displayed native line totals.
    private static bool Quote(MarketShoppingCart cart, float xlLine, out float expected)
    {
        expected = 0;
        float shipping = cart.CurrentShippingCost, quote = cart.GetTotalPrice();
        if (!(shipping >= 0 && float.IsFinite(shipping) && float.IsFinite(quote))) return false;
        var data = cart.CartData;
        int count = data.FurnituresInCarts.Count + (data.ProductInCarts?.Count ?? 0) +
            (data.BucketsInCarts?.Count ?? 0) + (data.FloorBoxesInCarts?.Count ?? 0);
        float subtotal = xlLine;
        if (count > 1)
        {
            var items = cart.m_CartItems;
            if (items == null || items.Count != count) return false;
            int xlRows = 0;
            for (int i = 0; i < items.Count; ++i)
            {
                var row = items[i];
                if (!row || !(row.m_TotalPrice >= 0)) return false;
                if (row.m_SalesType == SalesType.SHELF && row.ProductID == Id)
                {
                    if (row.m_ProductID != Id || Math.Abs(row.m_TotalPrice - xlLine) > .01f) return false;
                    ++xlRows;
                }
                else subtotal += row.m_TotalPrice;
            }
            if (xlRows != 1) return false;
        }
        expected = subtotal + shipping;
        return float.IsFinite(expected) &&
            (Math.Abs(quote - expected) <= .01f || Math.Abs(quote - subtotal) <= .01f);
    }

    private static bool Buy(MarketShoppingCart __instance, ref Checkout? __state)
    {
        try
        {
            int count = InCart(__instance.CartData, current?.Model.Cost ?? float.NaN);
            long now = Environment.TickCount64;
            if (count == 0)
            {
                if (changedQuote == __instance) changedQuote = null;
                return now >= nextBuy || __instance.ItemCountInCart != 0;
            }
            if (current == null) return Foreign();
            if (changedQuote || now < nextBuy || XlRackUi.AwaitingNewClick) return false;
            if (Status() != XlAvailability.Ready || !CartManager.HasInstance ||
                __instance != CartManager.Instance.MarketShoppingCart || __instance.CartData == null ||
                __instance.CartData.Pointer != CartManager.Instance.m_CartData?.Pointer)
                return Refuse(XlAvailability.CheckCart);
            if (count < 0)
            {
                // Re-quote only an otherwise valid single line. A fresh click
                // is required even when the new price is lower.
                var rows = __instance.CartData.FurnituresInCarts;
                ItemQuantity? stale = null;
                for (int i = 0; i < rows.Count; ++i)
                {
                    var row = rows[i];
                    if (!Contains(row)) continue;
                    if (stale != null || row.ProductPrice?.ContainsKey(Id) != true ||
                        !float.IsFinite(row.ProductPrice[Id]) || !(row.ProductPrice[Id] > 0) ||
                        Quantity(row, row.ProductPrice[Id]) < 1) return Refuse(XlAvailability.CheckCart);
                    stale = row;
                }
                if (stale == null) return Refuse(XlAvailability.CheckCart);
                changedQuote = __instance;
                stale.ProductPrice[Id] = current.Model.Cost;
                __instance.ReGenerateCartUI();
                __instance.UpdateTotalPrice();
                return Refuse(XlAvailability.PriceChanged);
            }
            if (!XlRackPersistence.AllowsCart(__instance.CartData, null) ||
                count > int.MaxValue / 2 || !Quote(__instance, count * current.Model.Cost, out var expected))
                return Refuse(XlAvailability.CheckCart);
            noticeUntil = 0;
            active = __state = new Checkout(count, expected);
            nextBuy = now + 350;
            return true; // Native checks, debit, delivery and clear run exactly once.
        }
        catch (Exception) { return false; }
    }

    private static void Debit(float __0)
    {
        if (active != null && __0 < 0) active.Debits -= __0;
    }

    private static void Deliver(CartData __0)
    {
        if (active == null) return;
        try
        {
            if (current == null || InCart(__0, current.Model.Cost) != active.Ordered)
                active.Deliveries = -1;
            else ++active.Deliveries;
        }
        catch (Exception) { active.Deliveries = -1; }
    }

    private static void Finish(MarketShoppingCart __instance, Checkout? __state, Exception? __exception)
    {
        if (__state == null || active != __state) return;
        try
        {
            var after = Boxes();
            float spent = __state.Money - MoneyManager.Instance.Money;
            if (__exception == null && __state.Deliveries == 0 && __state.Debits == 0 &&
                spent == 0 && after.SetEquals(__state.Before) && current != null &&
                InCart(__instance.CartData, current.Model.Cost) == __state.Ordered) return;
            uncertain = __exception != null || __state.Deliveries != 1 || !float.IsFinite(spent) ||
                !(spent > 0) || !(Math.Abs(spent - __state.Debits) <= .01f) ||
                !(Math.Abs(__state.Expected - __state.Debits) <= .01f) ||
                !after.IsSupersetOf(__state.Before) || after.Count - __state.Before.Count != __state.Ordered ||
                __instance.ItemCountInCart != 0;
        }
        catch (Exception) { uncertain = true; }
        finally { active = null; refreshAt = 0; }
    }

    // These request methods carry no sender or cart generation. A delayed
    // Response must not check out a new XL cart. Only a local host may buy.
    private static bool Request(NetworkMarketShoppingCart __instance) => Ordinary(__instance.MarketShoppingCart);
    private static bool Response(NetworkMarketShoppingCart __instance) => Ordinary(__instance.MarketShoppingCart);
    private static bool Ordinary(MarketShoppingCart cart)
    {
        try { return Foreign() || InCart(cart.CartData, current?.Model.Cost ?? float.NaN) == 0; }
        catch (Exception) { return false; }
    }

    private static bool RemoteAdd(Il2CppStructArray<int> __0, int __2) =>
        __2 != (int)SalesType.SHELF || !HasId(__0) || Foreign();

    private static bool HasId(Il2CppStructArray<int> ids)
    {
        if (ids == null) return false;
        for (int i = 0; i < ids.Length; ++i) if (ids[i] == Id) return true;
        return false;
    }

    // Replica handlers only update the native presentation. They never
    // authorize a request, a debit or another delivery.
    private static bool Replicate(Il2CppStructArray<int> __0, Il2CppStructArray<int> __1,
        Il2CppStructArray<float> __2, int __3)
    {
        if (__3 != (int)SalesType.SHELF || !HasId(__0) || Foreign()) return true;
        try
        {
            return current != null && XlRackRuntime.ReplicaReady && __0.Length == 1 && __1?.Length == 1 &&
                __1[0] > 0 && __1[0] <= int.MaxValue / 2 && (__2 == null || __2.Length == 0 ||
                    (__2.Length == 1 && __2[0] == current.Model.Cost));
        }
        catch (Exception) { return false; }
    }

    private static bool NetworkBuy(MarketShoppingCart __instance) =>
        Ordinary(__instance) || (current != null && XlRackRuntime.ReplicaReady);
}
