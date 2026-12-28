extern alias unity;

using System;
using AllInOne.Core;
using AllInOne.Core.Session;
using AllInOne.Mod.Logistics;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using __Project__.Scripts.Computer;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.UI;

/// <summary>Explain the configured limits on the local product and checkout screens.</summary>
internal sealed class CartNotice : IDisposable
{
    private MarketShoppingCart? watched;
    private (int Products, int Limit)? rejected;
    private TMP_Text? text;
    private GameObject? node;
    private long nextRead;
    private OrderLimits limits;

    private static int? ReadStreet() => StorageStreet.HasInstance
        ? StreetOccupancy.Count(StorageStreet.Instance?.GetAllBoxesFromStreet()?.Count) : null;

    private void Rejected(object cart, int products, int limit)
    {
        if (cart is not MarketShoppingCart current || current != watched) return;
        rejected = (products, limit);
        nextRead = 0;
    }

    public void Update(Computer pc, SessionSnapshot? state, Action<string> log)
    {
        try
        {
            var cart = pc.MarketShoppingCart;
            if (!cart || state is { OrderLimit: 0, UnloadingLimit: 0 })
            {
                if (watched is not null || node is not null) Dispose();
                return;
            }
            var current = new OrderLimits(state?.OrderLimit ?? 0, state?.UnloadingLimit ?? 0);
            if (cart != watched || limits.OrderLimit != current.OrderLimit || limits.ZoneLimit != current.ZoneLimit)
            {
                Dispose();
                watched = cart;
                limits = current;
                if (limits.OrderLimit > 0) LimitAdapter.AdditionRejected += Rejected;
            }
            if (Environment.TickCount64 < nextRead) return;
            nextRead = Environment.TickCount64 + 250;
            int count = cart!.GetAllProductBoxCountInCart();
            if (rejected != (count, limits.OrderLimit)) rejected = null;

            // The checkout button can be hidden even while the player is adding boxes.
            var checkout = cart.m_CartWindow;
            RectTransform? surface = null;
            if (checkout && checkout.activeInHierarchy)
                surface = checkout.GetComponent<RectTransform>();
            else
            {
                var viewer = pc.GetComponentInChildren<ProductViewer>();
                if (viewer && viewer.isActiveAndEnabled && viewer.ShoppingCart == cart)
                    surface = viewer.GetComponent<RectTransform>();
            }
            if (node && (!surface || node!.transform.parent != surface)) Clear();
            var hint = !surface ? null : state == null && count > 0
                ? new CartMessage("Заказ товаров недоступен. Ждём подтверждения настроек магазина.")
                : CartMessage.Explain(limits, count, ReadStreet, rejected.HasValue);
            if (hint is not { } message)
            {
                if (node) node!.SetActive(false);
                return;
            }
            if (!text)
            {
                Clear();
                Create(surface!, cart);
            }
            text!.color = message.Error ? PanelView.Danger : PanelView.Ink;
            text.text = message.Text;
            node!.SetActive(true);
        }
        catch (Exception error)
        {
            nextRead = Environment.TickCount64 + 3000;
            Clear();
            log($"Cart hint unavailable ({error.GetType().Name}).");
        }
    }

    private void Create(RectTransform parent, MarketShoppingCart cart)
    {
        // Keep the lower checkout area free for prices and the native purchase button.
        node = new GameObject("AllInOne.Cart", Il2CppType.Of<RectTransform>());
        node.layer = parent.gameObject.layer;
        var rect = node.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(.05f, 1);
        rect.anchorMax = new Vector2(.95f, 1);
        rect.pivot = new Vector2(.5f, 1);
        rect.anchoredPosition = new Vector2(0, -4);
        rect.sizeDelta = new Vector2(0, 48);
        node.AddComponent<LayoutElement>().ignoreLayout = true;
        var sample = cart.m_PurchaseButton ? cart.m_PurchaseButton.GetComponentInChildren<TMP_Text>(true)
            : parent.GetComponentInChildren<TMP_Text>(true);
        var background = node.AddComponent<Image>();
        background.color = PanelView.Paper;
        background.raycastTarget = false;
        var label = new GameObject("Label", Il2CppType.Of<RectTransform>());
        label.layer = node.layer;
        var area = label.GetComponent<RectTransform>();
        area.SetParent(rect, false);
        area.anchorMin = Vector2.zero;
        area.anchorMax = Vector2.one;
        area.offsetMin = new Vector2(8, 0);
        area.offsetMax = new Vector2(-8, 0);
        text = label.AddComponent<TextMeshProUGUI>();
        if (sample) text.font = sample!.font;
        text.alignment = TextAlignmentOptions.Center;
        text.enableAutoSizing = true;
        text.fontSizeMin = 12;
        text.fontSizeMax = text.fontSize = 20;
        text.raycastTarget = false;
        text.richText = false;
    }

    private void Clear()
    {
        if (node)
        {
            node!.SetActive(false);
            Object.Destroy(node);
        }
        node = null;
        text = null;
    }

    public void Reset()
    {
        LimitAdapter.AdditionRejected -= Rejected;
        watched = null;
        rejected = null;
        nextRead = 0;
    }

    public void Dispose()
    {
        Reset();
        Clear();
    }
}
