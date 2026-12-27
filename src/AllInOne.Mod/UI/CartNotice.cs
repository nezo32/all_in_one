extern alias unity;

using System;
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
    private long nextRead;
    private bool failed;

    public void Update(Computer pc, SessionSnapshot? state, Action<string> log)
    {
        if (failed || Environment.TickCount64 < nextRead) return;
        nextRead = Environment.TickCount64 + 250;
        try
        {
            var cart = pc.MarketShoppingCart;
            var button = cart ? cart!.m_PurchaseButton : null;
            string? reason = null;
            if (button && button!.gameObject.activeInHierarchy && state is { } shop &&
                (shop.OrderLimit != 0 || shop.UnloadingLimit != 0))
            {
                int count = cart!.GetAllProductBoxCountInCart();
                if (shop.OrderLimit > 0 && count > shop.OrderLimit)
                    reason = $"Ящиков в заказе · {count}. Максимум · {shop.OrderLimit}.";
                else if (count > 0 && shop.UnloadingLimit > 0 && StorageStreet.HasInstance &&
                         StorageStreet.Instance.GetAllBoxesFromStreet()?.Count is int waiting &&
                         waiting >= shop.UnloadingLimit)
                    reason = $"На выгрузке · {waiting}. Для заказа оставьте меньше {shop.UnloadingLimit}.";
            }
            if (reason == null)
            {
                if (text) text!.gameObject.SetActive(false);
                return;
            }
            if (!text)
            {
                var node = new GameObject("AllInOne.Cart", Il2CppType.Of<RectTransform>());
                node.layer = button!.gameObject.layer;
                var rect = node.GetComponent<RectTransform>();
                rect.SetParent(button.transform, false);
                rect.anchorMin = new Vector2(0, 1);
                rect.anchorMax = new Vector2(1, 1);
                rect.pivot = new Vector2(.5f, 0);
                rect.anchoredPosition = new Vector2(0, 4);
                rect.sizeDelta = new Vector2(0, Math.Max(44, button.GetComponent<RectTransform>().rect.height));
                node.AddComponent<LayoutElement>().ignoreLayout = true;
                text = node.AddComponent<TextMeshProUGUI>();
                var sample = button.GetComponentInChildren<TMP_Text>(true);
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
            Dispose();
            failed = true;
            log($"Cart hint unavailable ({error.GetType().Name}).");
        }
    }

    public void Dispose()
    {
        if (text) Object.Destroy(text!.gameObject);
        text = null;
        failed = false;
        nextRead = 0;
    }
}
