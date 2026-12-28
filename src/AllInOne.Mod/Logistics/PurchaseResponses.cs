using System;
using System.Collections.Generic;

namespace AllInOne.Mod.Logistics;

internal sealed partial class LimitAdapter
{
    // Purchase_Request sends a Photon RPC. The host can receive Purchase_Response
    // without ever seeing the sender's Request. Its only argument is fromTablet,
    // not a transaction ID. Guard one non-empty cart until a verified clear.
    private readonly int gameThread = Environment.CurrentManagedThreadId;
    private readonly HashSet<int> consumed = new();
    private Checkout? current;
    internal static Func<object, bool, bool>? AdmitResponse { get; set; }

    // Keep Unity references only on the synchronous stack. Nested responses
    // for other carts must not attribute their effects to the outer checkout.
    private sealed class Checkout
    {
        public readonly LimitAdapter Owner;
        public readonly object Cart;
        public readonly int Id;
        public readonly Checkout? Parent;
        public Action? Restore;
        public bool AllowPurchase, Effect, Cleared, Cancelled;

        public Checkout(LimitAdapter owner, object cart, int id)
        {
            Owner = owner;
            Cart = cart;
            Id = id;
            Parent = owner.current;
        }
    }

    private void HookResponses()
    {
        Hook(game.Response, nameof(BeforeResponse), nameof(EndCheckout));
        Hook(game.Buy, nameof(BeforePurchase), nameof(EndCheckout));
        Hook(game.Clean, null, null, nameof(AfterClean));
        Hook(game.Debit, nameof(BeforeDebit), null);
        Hook(game.DebitRequest, nameof(BeforeDebit), null);
        Hook(game.Delivery, nameof(ObserveEffect), null);
    }

    public void ResetPurchases()
    {
        // A reset may run synchronously inside Response, before its original
        // invokes Purchase. Keep the old stack inert until its own finalizers
        // unwind, even if the next shop already has a fresh snapshot.
        for (var frame = current; frame != null; frame = frame.Parent) frame.Cancelled = true;
        consumed.Clear();
    }

    private Checkout? Find(int id)
    {
        for (var frame = current; frame != null; frame = frame.Parent)
            if (frame.Id == id) return frame;
        return null;
    }

    private static bool BeforeResponse(object __instance, bool __0, ref Checkout? __state) =>
        BeginCheckout(__instance, true, ref __state, __0);

    private static bool BeforePurchase(object __instance, ref Checkout? __state) =>
        BeginCheckout(__instance, false, ref __state);

    private static bool BeginCheckout(object instance, bool response, ref Checkout? state, bool tablet = false)
    {
        var self = active;
        if (self == null) return true;
        if (self.gameThread != Environment.CurrentManagedThreadId || self.current?.Cancelled == true) return false;
        try
        {
            if (response && AdmitResponse?.Invoke(instance, tablet) == false) return false;
            var cart = response ? self.game.NetworkCart.GetValue(instance) : instance;
            if (cart == null) return false;
            int id = (int)self.game.CartId.Invoke(cart, null)!;
            if (self.Find(id) is { } prior)
            {
                // Response calls Purchase exactly once. Never give a second
                // entry to a callback or an intervening cart's checkout.
                if (response || self.current != prior || !prior.AllowPurchase || prior.Effect) return false;
                prior.AllowPurchase = false;
            }
            self.current = state = new Checkout(self, cart, id);
            int count = (int)self.game.ItemCount.GetValue(cart)!;
            if (count == 0) self.consumed.Remove(id);
            if (count <= 0 || self.consumed.Contains(id)) return false;
            bool network = response || state.Parent?.Id == id;
            if (!self.Cart(cart, null, true, ref state.Restore, network) || state.Cancelled) return false;
            state.AllowPurchase = response;
            return true;
        }
        catch (Exception error)
        {
            self.NetworkFailure(error);
            return false;
        }
    }

    // A queued debit or attempted delivery can take effect even when the
    // native call fails. Neither a balance delta nor a timeout proves refusal.
    private static void BeforeDebit(float __0)
    {
        if (__0 < 0) ObserveEffect();
    }

    private static void ObserveEffect()
    {
        var self = active;
        if (self?.gameThread != Environment.CurrentManagedThreadId || self.current is not { } frame) return;
        frame.Effect = true;
        frame.Cleared = false;
    }

    private static void AfterClean(object __instance)
    {
        var self = active;
        if (self?.gameThread != Environment.CurrentManagedThreadId ||
            (self.current == null && self.consumed.Count == 0)) return;
        try
        {
            if ((int)self.game.ItemCount.GetValue(__instance)! == 0) self.ObserveEmpty(__instance);
        }
        catch (Exception error) { self.NetworkFailure(error); }
    }

    private void ObserveEmpty(object cart)
    {
        if (gameThread != Environment.CurrentManagedThreadId) return;
        int id = (int)game.CartId.Invoke(cart, null)!;
        // Never release the in-flight frame here, even if the cart is
        // refilled from a callback before the native Response returns.
        if (Find(id) is { } frame) frame.Cleared = true;
        else consumed.Remove(id);
    }

    private static void EndCheckout(Checkout? __state, Exception? __exception)
    {
        if (__state == null) return;
        var self = __state.Owner;
        __state.Restore?.Invoke();
        if (self.current != __state) return;
        try
        {
            if (__state.Cancelled) return;
            if (__state.Parent is { } response && response.Id == __state.Id)
            {
                // This direct Purchase belongs to the surrounding Response.
                // The outer finalizer owns the decision even if its original
                // catches an exception from Purchase.
                response.Effect = __state.Effect || __exception != null;
                response.Cleared = __state.Cleared && __exception == null;
                return;
            }
            // A normal refusal (limits, funds, market closed) remains retryable.
            if (!__state.Effect && __exception == null) return;
            if (__state.Cleared && __exception == null) return;
            self.consumed.Add(__state.Id);
            if ((int)self.game.ItemCount.GetValue(__state.Cart)! == 0)
                self.consumed.Remove(__state.Id);
            else
                self.report("Checkout ended with an uncleared cart. Check payment and delivery before retrying.");
        }
        catch (Exception error) { self.NetworkFailure(error); }
        finally
        {
            if (self.current == __state) self.current = __state.Parent;
        }
    }

    private void NetworkFailure(Exception error)
    {
        try { report($"Network checkout observation failed. {error.GetBaseException().GetType().Name}"); }
        catch (Exception) { /* Preserve the native exception and the purchase decision. */ }
    }
}
