extern alias unity;

using System;
using AllInOne.Core;
using AllInOne.Core.Session;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using __Project__.Scripts.Computer;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.UI;

/// <summary>Read-only explanation beside the native purchase button. LimitAdapter owns enforcement.</summary>
internal sealed class CartNotice : IDisposable
{
    private TMP_Text? text;
    private GameObject? node;
    private long nextRead;

    private static int? ReadStreet() => StorageStreet.HasInstance
        ? StorageStreet.Instance?.GetAllBoxesFromStreet()?.Count : null;

    public void Update(Computer pc, SessionSnapshot? state, Action<string> log)
    {
        if (Environment.TickCount64 < nextRead) return;
        nextRead = Environment.TickCount64 + 250;
        try
        {
            var cart = pc.MarketShoppingCart;
            var button = cart ? cart!.m_PurchaseButton : null;
            if (node && (!button || node!.transform.parent != button!.transform)) Clear();
            string? reason = null;
            if (button && button!.gameObject.activeInHierarchy && state is { } shop &&
                (shop.OrderLimit != 0 || shop.UnloadingLimit != 0))
            {
                reason = CartMessage.Explain(new OrderLimits(shop.OrderLimit, shop.UnloadingLimit),
                    cart!.GetAllProductBoxCountInCart(), ReadStreet);
            }
            if (reason == null)
            {
                if (text) text!.gameObject.SetActive(false);
                return;
            }
            if (!text)
            {
                Clear();
                node = new GameObject("AllInOne.Cart", Il2CppType.Of<RectTransform>());
                node.layer = button!.gameObject.layer;
                var rect = node.GetComponent<RectTransform>();
                rect.SetParent(button.transform, false);
                rect.anchorMin = new Vector2(0, 1);
                rect.anchorMax = new Vector2(1, 1);
                rect.pivot = new Vector2(.5f, 0);
                rect.anchoredPosition = new Vector2(0, 4);
                rect.sizeDelta = new Vector2(0, Math.Max(44, button.GetComponent<RectTransform>().rect.height));
                node.AddComponent<LayoutElement>().ignoreLayout = true;
                var sample = button.GetComponentInChildren<TMP_Text>(true);
                text = node.AddComponent<TextMeshProUGUI>();
                if (sample) text.font = sample!.font;
                text.alignment = TextAlignmentOptions.Center;
                text.fontStyle = FontStyles.Bold;
                text.enableAutoSizing = true;
                text.fontSizeMin = 10;
                text.fontSizeMax = 22;
                text.color = PanelView.Danger;
                text.raycastTarget = false;
            }
            text!.text = reason;
            text.gameObject.SetActive(true);
        }
        catch (Exception error)
        {
            nextRead = Environment.TickCount64 + 3000;
            Clear();
            log($"Cart hint unavailable ({error.GetType().Name}).");
        }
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

    public void Dispose()
    {
        Clear();
        nextRead = 0;
    }
}
