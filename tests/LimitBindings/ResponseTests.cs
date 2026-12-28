using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AllInOne.Mod;

static class ResponseTests
{
    public static void Run(Plugin plugin, Action<Func<bool>?> setGuard, Action<bool, string> check)
    {
        var boxes = StorageStreet.Instance.Boxes;
        boxes.AddRange(new Box[49]);
        check(plugin.ApplySynchronizedLimits(50, 50), "response limits");
        foreach (bool tablet in new[] { false, true })
        {
            var cart = new MarketShoppingCart { Products = 1 };
            var network = new NetworkMarketShoppingCart(cart);
            var duplicate = new NetworkMarketShoppingCart(cart);
            network.Sent = () => network.Purchase_Response(tablet);
            network.Received = () => duplicate.Purchase_Response(tablet);
            cart.AfterDebit = () => duplicate.Purchase_Response(!tablet);
            cart.Delivery.DuringDelivery = () => duplicate.Purchase_Response(tablet);
            network.Purchase_Request(tablet);
            network.Purchase_Response(tablet);
            check(network.Requests == 1 && network.Responses == 1 && duplicate.Responses == 0 &&
                cart.Money.Debits == 1 && cart.Money.Balance == 99 && cart.Delivery.Boxes == 1 &&
                cart.Delivery.Calls == 1 && cart.FromTablet == tablet && cart.NetworkCalls == 0 &&
                cart.StockLimit == 50 && boxes.Count == 49, "1 request, repeated/reentrant response, 1 debit and 1 box");

            // A different wrapper for the same Unity cart and a second request
            // must not reset an uncleared generation.
            var alias = new MarketShoppingCart { Products = 1, InstanceId = cart.InstanceId };
            new NetworkMarketShoppingCart(alias).Purchase_Response(tablet);
            cart.IgnoreClean = true;
            cart.CleanCart();
            cart.IgnoreClean = false;
            check(plugin.ApplySynchronizedLimits(60, 80), "limits changed in same session");
            network.Purchase_Request(tablet);
            check(cart.Money.Debits == 1 && alias.Money.Debits == 0, "no replay on no-op clean, changed settings or wrapper");
            cart.CleanCart();
            network.Purchase_Response(tablet);
            check(network.Responses == 1, "empty response after clean");
            check(cart.TryAddProduct(new(1), SalesType.PRODUCT), "refill same product");
            network.Purchase_Request(tablet);
            check(cart.Money.Debits == 2 && cart.Money.Balance == 98 && cart.Delivery.Boxes == 2 &&
                network.Responses == 2 && cart.Delivery.Issued[0].UID != cart.Delivery.Issued[1].UID,
                "identical purchase after verified clean");
            check(plugin.ApplySynchronizedLimits(50, 50), "restore response limits");
        }
        boxes.Clear();
        Console.WriteLine("PASS both sources, repeated and reentrant Response, two identical purchases after refill");

        var host = new MarketShoppingCart { Products = 1, Other = 2, ClearOnPurchase = true };
        var remote = new NetworkMarketShoppingCart(host);
        var guest = new MarketShoppingCart { Products = 1, Other = 2, ClearOnPurchase = true };
        var sender = new NetworkMarketShoppingCart(guest);
        var emptySender = new NetworkMarketShoppingCart(new MarketShoppingCart())
        {
            Sent = () => remote.Purchase_Response(false)
        };
        emptySender.Purchase_Request(false);
        check(emptySender.Requests == 0 && host.Money.Debits == 0, "empty sender cannot purchase a nonempty remote cart");
        sender.Purchase_Request(false);
        remote.Purchase_Response(false);
        remote.Purchase_Response(false);
        sender.Purchase_RPC(false);
        check(sender.Requests == 1 && sender.Responses == 0 && remote.Requests == 0 && remote.Responses == 1 &&
            host.Money.Balance == 97 && host.Delivery.Boxes == 1 && host.Delivery.Other == 2 &&
            guest.Money.Debits == 0 && guest.NetworkCalls == 1 && guest.ItemCountInCart == 0,
            "guest request, host mixed purchase, guest RPC without second debit");

        var outer = new MarketShoppingCart { Products = 1, HasMoney = false };
        var inner = new MarketShoppingCart { Products = 1 };
        var first = new NetworkMarketShoppingCart(outer);
        var second = new NetworkMarketShoppingCart(inner);
        first.Received = () => second.Purchase_Response(true);
        second.Received = () => first.Purchase_Response(false);
        first.Purchase_Response(false);
        check(outer.Money.Debits == 0 && first.Responses == 1 && inner.Money.Debits == 1 &&
            inner.Delivery.Boxes == 1, "nested independent cart, outer refused by funds");
        outer.HasMoney = true;
        first.Purchase_Response(false);
        check(outer.Money.Debits == 1 && outer.Delivery.Boxes == 1 && inner.Money.Debits == 1,
            "nested effect did not consume outer cart");
        Console.WriteLine("PASS guest/host/RPC, mixed purchase, independent nested carts and funds retry");
        CheckDirectPurchase(check);

        foreach (var kind in new[] { "debit", "request", "delivery", "exception" })
        {
            var cart = new MarketShoppingCart { Products = 1, HasMoney = false };
            var network = new NetworkMarketShoppingCart(cart);
            var queue = new __Project__.Scripts.Multiplayer.NetworkMoneyManager();
            network.Received = () =>
            {
                switch (kind)
                {
                    case "debit":
                        cart.Money.MoneyTransition(-1, MoneyManager.TransitionType.SUPPLY_COSTS, true);
                        break;
                    case "request":
                        queue.OnMoneyTransition_MasterRequest(-1, MoneyManager.TransitionType.SUPPLY_COSTS, true);
                        break;
                    case "delivery":
                        cart.Delivery.Delivery(new(1, 0));
                        break;
                    default: throw new ArithmeticException();
                }
            };
            try
            {
                network.Purchase_Response(true);
                check(kind != "exception", "original exception propagated");
            }
            catch (ArithmeticException) when (kind == "exception") { }
            network.Received = null;
            cart.HasMoney = true;
            network.Purchase_Request(true);
            network.Purchase_Response(true);
            check(network.Responses == 1 && cart.StockLimit == 50 && cart.Money.Debits == (kind == "debit" ? 1 : 0) &&
                queue.Requests == (kind == "request" ? 1 : 0) && cart.Delivery.Boxes == (kind == "delivery" ? 1 : 0),
                $"no retry after uncertain {kind}");
        }
        var broken = new MarketShoppingCart { Products = 1, AfterDebit = () => throw new ArithmeticException() };
        var interrupted = new NetworkMarketShoppingCart(broken);
        try { interrupted.Purchase_Response(false); throw new Exception("debit exception swallowed"); }
        catch (ArithmeticException) { }
        broken.AfterDebit = null;
        interrupted.Purchase_Response(false);
        broken.Purchase(true);
        check(broken.Money.Debits == 1 && broken.Delivery.Calls == 0 && broken.StockLimit == 50,
            "exception between payment and delivery never repeats debit");
        Console.WriteLine("PASS queued debit, payment only, delivery only, interrupted checkout and restore");

        var refill = new MarketShoppingCart { Products = 1, ClearOnPurchase = true };
        var rapid = new NetworkMarketShoppingCart(refill);
        refill.AfterClean = () =>
        {
            refill.Products = 1;
            rapid.Purchase_Response(false);
        };
        rapid.Purchase_Response(false);
        check(rapid.Responses == 1 && refill.Money.Debits == 1, "clean cannot release in-flight response");
        refill.AfterClean = null;
        rapid.Purchase_Response(false);
        check(refill.Money.Debits == 2 && refill.Delivery.Boxes == 2, "refilled after last effect");
        refill.ClearOnPurchase = false;
        refill.Products = 1;
        refill.AfterDebit = () => { refill.CleanCart(); refill.Products = 1; };
        rapid.Purchase_Response(false);
        rapid.Purchase_Response(false);
        check(refill.Money.Debits == 3 && refill.Delivery.Calls == 3, "clean before delivery cannot rearm later effects");

        bool ready = true;
        setGuard(() => ready);
        foreach (bool furnitureOnly in new[] { true, false })
        foreach (bool immediatelyReady in new[] { true, false })
        {
            var old = new MarketShoppingCart { Products = furnitureOnly ? 0 : 1, Other = furnitureOnly ? 1 : 0 };
            var oldChannel = new NetworkMarketShoppingCart(old);
            oldChannel.Received = () =>
            {
                ready = false;
                plugin.RestoreLocalLimits();
                if (immediatelyReady) ready = plugin.ApplySynchronizedLimits(0, 0);
                oldChannel.Purchase_Request(false);
            };
            oldChannel.Purchase_Response(false);
            check(oldChannel.Requests == 0 && old.Money.Debits == 0 && old.Delivery.Calls == 0 && old.StockLimit == 50,
                "old response cannot initiate payment after reset, even in a ready replacement shop");
            ready = plugin.ApplySynchronizedLimits(0, 0);
            oldChannel.Received = null;
            oldChannel.Purchase_Response(false);
            check(old.Money.Debits == 1 && old.Delivery.Calls == 1, "new shop has no stale frame");
        }
        var switching = new MarketShoppingCart { Products = 1 };
        var channel = new NetworkMarketShoppingCart(switching);
        channel.Purchase_Request(false);
        switching.AfterDebit = () => { ready = false; plugin.RestoreLocalLimits(); };
        channel.Purchase_Response(false);
        switching.AfterDebit = null;
        channel.Purchase_Response(false);
        var furniture = new MarketShoppingCart { Other = 1 };
        var furnitureNetwork = new NetworkMarketShoppingCart(furniture);
        furnitureNetwork.Purchase_Response(false);
        check(switching.Money.Debits == 1 && furniture.Money.Debits == 0, "no late response while shop unconfirmed");
        check(plugin.ApplySynchronizedLimits(1, 1), "new shop confirmed");
        ready = true;
        channel.Purchase_Request(false);
        channel.Purchase_Response(false);
        check(switching.Money.Debits == 2, "reset during checkout invalidates prior finalizer");
        boxes.Add(new());
        furnitureNetwork.Received = () => ready = false;
        furnitureNetwork.Purchase_Response(false);
        check(furniture.Money.Debits == 0, "nested furniture purchase rechecks lost authority");
        ready = true;
        furnitureNetwork.Received = null;
        furnitureNetwork.Purchase_Response(false);
        check(furniture.Money.Debits == 1, "confirmed furniture outside product thresholds");
        furniture.Other = 0;
        check(furniture.TryAddProduct(new(1), SalesType.SHELF), "refill manually emptied furniture cart");
        furniture.Other = 1;
        furnitureNetwork.Purchase_Response(true);
        check(furniture.Money.Debits == 2, "fresh furniture checkout after empty observation");
        switching.CleanCart();
        switching.Products = 1;
        channel.Purchase_Response(false);
        check(switching.Money.Debits == 2, "zone refused before debit");
        boxes.Clear();
        channel.Purchase_Response(false);
        check(switching.Money.Debits == 3, "zone refusal allows retry");
        setGuard(null);
        plugin.RestoreLocalLimits();
        Console.WriteLine("PASS clear ordering, session switch, fresh authority, furniture and zone retry");
        CheckLateResponse(check);
    }

    private static void CheckDirectPurchase(Action<bool, string> check)
    {
        foreach (bool directFirst in new[] { true, false })
        {
            var cart = new MarketShoppingCart { Products = 1 };
            var network = new NetworkMarketShoppingCart(cart);
            cart.AfterDebit = () => cart.Purchase(false);
            cart.Delivery.DuringDelivery = () => network.Purchase_Response(true);
            if (directFirst) cart.Purchase(true);
            network.Purchase_Response(false);
            if (!directFirst) cart.Purchase(true);
            check(cart.Money.Debits == 1 && cart.Delivery.Boxes == 1 && cart.Delivery.Calls == 1 &&
                cart.StockLimit == 50, "one debit across direct Purchase and Response in either order");
            cart.CleanCart();
            cart.Products = 1;
            cart.Purchase(false);
            check(cart.Money.Debits == 2 && cart.Delivery.Boxes == 2, "new direct checkout after clear");
        }

        var outer = new MarketShoppingCart { Products = 1, HasMoney = false };
        var other = new MarketShoppingCart { Products = 1 };
        var networkA = new NetworkMarketShoppingCart(outer) { Received = () => other.Purchase(true) };
        networkA.Purchase_Response(false);
        networkA.Received = null;
        outer.HasMoney = true;
        networkA.Purchase_Response(false);
        check(outer.Money.Debits == 1 && other.Money.Debits == 1 && outer.Delivery.Boxes == 1 &&
            other.Delivery.Boxes == 1, "direct effect on B does not consume refused A");
        Console.WriteLine("PASS direct and response checkout share one admission and separate independent effects");
    }

    private static void CheckLateResponse(Action<bool, string> check)
    {
        var host = new MarketShoppingCart { Products = 1, ClearOnPurchase = true };
        var old = new NetworkMarketShoppingCart(host);
        var fresh = new NetworkMarketShoppingCart(host);
        var sender = new NetworkMarketShoppingCart(new MarketShoppingCart { Products = 1 });
        sender.Purchase_Request(false);
        old.Purchase_Response(false);
        host.Products = 1;
        sender.Purchase_Request(false);
        // These labels exist only in this test. Both native messages are
        // Purchase_Response(false) on the same refilled cart.
        old.Purchase_Response(false);
        fresh.Purchase_Response(false);
        check(host.Money.Debits == 2 && host.Delivery.Boxes == 2, "at most one debit per fill despite late message");
        Console.WriteLine($"LIMIT no operation ID after refill: late accepted={old.Responses - 1}, fresh accepted={fresh.Responses}");
    }
}

sealed class MoneyManager
{
    public enum TransitionType { SUPPLY_COSTS }
    public float Balance = 100;
    public int Debits;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void MoneyTransition(float delta, TransitionType type, bool show)
    {
        Balance += delta;
        if (delta < 0) ++Debits;
    }
}

sealed record CartData(int Products, int Other);
sealed class DeliveryManager
{
    public readonly List<Box> Issued = new();
    public Action? DuringDelivery;
    public int Boxes => Issued.Count;
    public int Calls, Other;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Delivery(CartData cart)
    {
        ++Calls;
        DuringDelivery?.Invoke();
        for (int i = 0; i < cart.Products; ++i) Issued.Add(new Box());
        Other += cart.Other;
    }
}

namespace __Project__.Scripts.Multiplayer
{
    sealed class NetworkMoneyManager
    {
        public int Requests;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void OnMoneyTransition_MasterRequest(float delta, MoneyManager.TransitionType type, bool show) => ++Requests;
    }
}
