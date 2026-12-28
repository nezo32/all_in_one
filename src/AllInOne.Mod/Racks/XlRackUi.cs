extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Racks;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackCatalog
{
    private static bool Name(int __0, ref string __result)
    {
        if (__0 != Id || current == null) return true;
        try
        {
            if (!TryGet(out _, out _, out _)) return true;
            __result = XlRackUi.Title;
            return false;
        }
        catch (Exception) { return true; }
    }

    private static void View(FurnituresViewer __instance)
    {
        try { XlRackUi.Watch(__instance); refreshAt = 0; }
        catch (Exception) { }
    }

    private static void Rebound(FurnitureSalesItem __instance)
    {
        try { XlRackUi.Rebound(__instance); refreshAt = 0; }
        catch (Exception) { }
    }

    private static void Cart(MarketShoppingCart __instance) => refreshAt = 0;
}

internal static partial class XlRackUi
{
    private const int Id = XlRackSpec.Id;
    private static readonly List<FurnituresViewer> viewers = new();
    private static readonly Dictionary<int, FurnitureSalesItem> owned = new();
    private static readonly Dictionary<int, Guard> guards = new();
    private static MarketShoppingCart? watched;
    private static long readLocale;
    private static bool russian;

    // Unity.Localization is optional in GameReferences.props. Ask the game's
    // selected locale, not Windows culture, on each language change.
    internal static string Title => Russian ? "Стеллаж XL" : "XL Rack";
    private static bool Russian
    {
        get
        {
            if (Environment.TickCount64 >= readLocale)
            {
                readLocale = Environment.TickCount64 + 300;
                try
                {
                    var type = Type.GetType("UnityEngine.Localization.Settings.LocalizationSettings, Unity.Localization");
                    var locale = type?.GetProperty("SelectedLocale")?.GetValue(null);
                    var id = locale?.GetType().GetProperty("Identifier")?.GetValue(locale);
                    var code = id?.GetType().GetProperty("Code")?.GetValue(id) as string;
                    russian = code?.StartsWith("ru", StringComparison.OrdinalIgnoreCase)
                        ?? Application.systemLanguage == SystemLanguage.Russian;
                }
                catch (Exception) { russian = Application.systemLanguage == SystemLanguage.Russian; }
            }
            return russian;
        }
    }

    private static string Reason(XlAvailability state) => state switch
    {
        XlAvailability.HostOnly => Russian ? "XL может купить ведущий" : "Host can buy XL",
        XlAvailability.Reload => Russian ? "Сохраните и загрузите магазин" : "Save and reload the store",
        XlAvailability.Save => Russian ? "Сохраните магазин для XL" : "Save the store to enable XL",
        XlAvailability.Waiting => Russian ? "Ждём ответа…" : "Waiting for reply…",
        XlAvailability.Verify => Russian ? "Сверьте баланс и доставку" : "Check balance and delivery",
        XlAvailability.Confirm => Russian ? "Проверил, разрешить XL" : "Checked, enable XL",
        XlAvailability.Remove => Russian ? "Сверьте оплату. Уберите XL" : "Check payment. Remove XL",
        XlAvailability.PriceChanged => Russian ? "Цена изменилась. Проверьте итог." : "Price changed. Check the total.",
        XlAvailability.CheckCart => Russian ? "Проверьте корзину и место выгрузки" : "Check cart and delivery space",
        _ => Russian ? "XL недоступен в этом магазине" : "XL unavailable in this store"
    };

    // A temporary CanvasGroup leaves native button.enabled/interactable,
    // listeners, navigation and the original layout under the game's control.
    private sealed class Guard
    {
        private readonly TMP_Text? label;
        private readonly CanvasGroup group;
        private readonly Button owner;
        private readonly float minimum, maximum, size;
        private readonly bool auto;
        private readonly TextWrappingModes wrap;
        private string previous = "", message = "";
        internal Guard(Button button, TMP_Text? text, string reason)
        {
            owner = button;
            label = text;
            group = button.gameObject.AddComponent<CanvasGroup>();
            group.interactable = false;
            if (!label) return;
            previous = label!.text;
            (minimum, maximum, size, auto, wrap) = (label.fontSizeMin, label.fontSizeMax, label.fontSize,
                label.enableAutoSizing, label.textWrappingMode);
            label.textWrappingMode = TextWrappingModes.Normal;
            label.enableAutoSizing = true;
            label.fontSizeMax = size;
            label.fontSizeMin = Math.Min(size, Math.Max(12, size * .62f));
            label.text = message = reason;
        }
        internal bool StillBound(Button button, TMP_Text? text) => owner == button && group && label == text;
        internal void AllowReview(bool allow) => group.interactable = allow && label;
        internal void Change(string reason)
        {
            if (!label) return;
            if (label!.text != message) previous = label.text;
            label.text = message = reason;
        }
        internal void Remove()
        {
            if (label)
            {
                if (label!.text == message) label.text = previous;
                label.enableAutoSizing = auto;
                label.textWrappingMode = wrap;
                label.fontSizeMax = maximum;
                label.fontSizeMin = minimum;
                label.fontSize = size;
            }
            if (group)
            {
                group.interactable = true;
                Object.Destroy(group);
            }
        }
    }

    private static bool Action(int id, Button? button, XlAvailability state, bool allowReview = false)
    {
        if (!button || state == XlAvailability.Ready)
        {
            Clear(id);
            return false;
        }
        var label = button!.GetComponentInChildren<TMP_Text>(true);
        if (guards.TryGetValue(id, out var old) && old.StillBound(button, label)) old.Change(Reason(state));
        else
        {
            Clear(id);
            guards[id] = new Guard(button, label, Reason(state));
        }
        guards[id].AllowReview(allowReview);
        return label;
    }

    private static void Clear(int id)
    {
        if (guards.Remove(id, out var guard)) guard.Remove();
    }

    internal static void Watch(FurnituresViewer viewer)
    {
        if (!viewer) return;
        foreach (var seen in viewers) if (seen == viewer) return;
        viewers.Add(viewer);
    }

    internal static void Rebound(FurnitureSalesItem row)
    {
        if (row == confirm || prompt?.Row == row) CancelPrompt();
        int id = row.GetInstanceID();
        if (row.m_ProductId != Id || row.m_ProductID != Id)
        {
            owned.Remove(id);
            Clear(id);
        }
        Watch(row.m_ShelvesViewer);
    }

    internal static void Refresh(RackSO model, XlAvailability state)
    {
        var cart = CartManager.HasInstance ? CartManager.Instance.MarketShoppingCart : null;
        if (state != XlAvailability.Verify && !AwaitingNewClick) CancelPrompt();
        if (cart != watched)
        {
            CancelPrompt();
            if (watched) Clear(watched!.GetInstanceID());
            watched = cart;
            if (cart && cart!.m_computerRef)
                foreach (var viewer in cart.m_computerRef.GetComponentsInChildren<FurnituresViewer>(true))
                    Watch(viewer);
        }
        for (int i = viewers.Count - 1; i >= 0; --i)
        {
            var viewer = viewers[i];
            if (!viewer) { viewers.RemoveAt(i); continue; }
            if (viewer.isActiveAndEnabled && viewer.ShoppingCart == cart && cart) Show(viewer, model, state);
        }
        if (!cart) return;
        var rows = cart!.m_CartItems;
        CartItem? found = null;
        for (int i = 0; i < (rows?.Count ?? 0); ++i)
        {
            var row = rows![i];
            if (!row || row.m_SalesType != SalesType.SHELF || row.ProductID != Id || row.m_ProductID != Id) continue;
            found = row;
            if (state == XlAvailability.PriceChanged && row.isActiveAndEnabled)
                XlRackCatalog.QuoteVisible(cart);
            if (row.m_ProductNameText) row.m_ProductNameText.text = Title;
            if (row.m_ItemVisual) row.m_ItemVisual.sprite = model.FurnitureIcon;
        }
        if (!found && cart.CartData?.FurnituresInCarts?.Count == 0) XlRackCatalog.QuoteVisible(cart);
        bool shown = Action(cart.GetInstanceID(), cart.m_PurchaseButton, found ? state : XlAvailability.Ready);
        if (!shown && found && state != XlAvailability.Ready && found!.m_ProductNameText)
            found.m_ProductNameText.text = Title + "\n" + Reason(state);
    }

    private static void Show(FurnituresViewer viewer, RackSO model, XlAvailability state)
    {
        var rows = viewer.m_ShelvesSalesItems;
        if (rows == null || rows.Count == 0 || !viewer.m_ProductsContent) return;
        FurnitureSalesItem? item = null;
        bool listed = false;
        for (int i = 0; i < rows.Count; ++i)
        {
            var row = rows[i];
            if (!row) continue;
            if (row.m_ProductId == XlRackSpec.BaseId && row.m_ProductID == row.m_ProductId &&
                row.m_SalesType == SalesType.SHELF) listed = true;
            if (row.m_ProductId != Id && row.m_ProductID != Id)
            {
                int ordinary = row.GetInstanceID();
                if (owned.Remove(ordinary)) Clear(ordinary);
                continue;
            }
            if (row.m_ProductID != Id || row.m_ProductId != Id || row.m_SalesType != SalesType.SHELF) return;
            if (item)
            {
                if (item != row) Remove(row);
                rows.RemoveAt(i--);
                continue;
            }
            item = row;
        }
        // Only append after a completed native population that included the
        // ordinary rack. Never add a second listener or call AddToCart here.
        if (!item && listed && viewer.m_FurnitureSalesItemPrefab)
        {
            var copy = Object.Instantiate((Object)viewer.m_FurnitureSalesItemPrefab, viewer.m_ProductsContent, false)
                .TryCast<FurnitureSalesItem>();
            if (!copy) return;
            try
            {
                copy!.Setup(Id, viewer);
                if (copy.m_ProductId != Id || copy.m_ProductID != Id || copy.m_SalesType != SalesType.SHELF)
                    throw new InvalidOperationException("XL row binding failed.");
                if (!rows.Contains(copy)) rows.Add(copy);
                copy.gameObject.SetActive(true);
                viewer.RefreshScrollers();
                item = copy;
            }
            catch
            {
                rows.Remove(copy!);
                Remove(copy!);
                throw;
            }
        }
        if (!item) return;
        int id = item!.GetInstanceID();
        owned[id] = item;
        if (item.m_ProductNameText) item.m_ProductNameText.text = Title;
        if (item.m_ProductIcon) item.m_ProductIcon.sprite = model.FurnitureIcon;
        if (state == XlAvailability.Ready && !AwaitingNewClick) { Clear(id); return; }
        Button? action = null;
        foreach (var button in item.GetComponentsInChildren<Button>(true))
        {
            if (!button) continue;
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); ++i)
                if (button.onClick.GetPersistentMethodName(i) == nameof(FurnitureSalesItem.AddToCart))
                    action = button;
        }
        if (state == XlAvailability.Verify && confirm == item) state = XlAvailability.Confirm;
        bool review = state is XlAvailability.Verify or XlAvailability.Confirm;
        if (!Action(id, action, state, review) && state != XlAvailability.Ready && item.m_ProductNameText)
            item.m_ProductNameText.text = Title + "\n" + Reason(state);
        Present(item, action, state);
    }

    private static void Remove(FurnitureSalesItem row)
    {
        int id = row.GetInstanceID();
        owned.Remove(id);
        Clear(id);
        row.gameObject.SetActive(false);
        Object.Destroy(row.gameObject);
    }

    internal static void Reset()
    {
        CancelPrompt();
        AwaitingNewClick = false;
        foreach (var guard in guards.Values) guard.Remove();
        guards.Clear();
        foreach (var row in owned.Values)
        {
            if (!row || row.m_ProductId != Id || row.m_ProductID != Id) continue;
            var viewer = row.m_ShelvesViewer;
            if (viewer) viewer.m_ShelvesSalesItems?.Remove(row);
            row.gameObject.SetActive(false);
            Object.Destroy(row.gameObject);
        }
        owned.Clear();
        viewers.Clear();
        watched = null;
        readLocale = 0;
    }
}
