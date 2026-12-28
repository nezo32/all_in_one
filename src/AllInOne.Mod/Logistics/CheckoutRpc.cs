using System;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using Obj = Il2CppSystem.Object;
using Dict = Il2CppSystem.Collections.Generic.Dictionary<Il2CppSystem.Object, Il2CppSystem.Object>;

namespace AllInOne.Mod.Logistics;

// PUN reuses rpcEvent. Only substitute a copy on the verified synchronous
// Request -> RPC -> RaiseEventInternal path. Never replace or resend an RPC.
internal sealed class CheckoutRpc : IDisposable
{
    private const string Response = nameof(NetworkMarketShoppingCart.Purchase_Response);
    // Keep recognizing the original key so a stale, shorter ticket is refused
    // instead of being dispatched as an unmarked native purchase.
    private static Obj Key => (Il2CppSystem.String)"sms.allinone.checkout.v1";
    private readonly Harmony hooks = new("sms.allinone.checkout");
    private static CheckoutRpc? active;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly byte rpcCode = PunEvent.RPC;
    private readonly CheckoutRpcPeers peers;
    private readonly Action<string> report;
    private Pending? request, sending;
    private Dispatch? dispatch;
    private bool warned;

    private sealed class Pending
    {
        public readonly IntPtr View;
        public CheckoutTicket Ticket;
        public Pending(IntPtr view, CheckoutTicket ticket) => (View, Ticket) = (view, ticket);
    }

    private sealed class Dispatch
    {
        public readonly CheckoutTicket Ticket;
        public bool Used, Purchased;
        public NetworkMarketShoppingCart? Source;
        public int ApprovedCart;
        public Dispatch(CheckoutTicket ticket) => Ticket = ticket;
    }

    internal CheckoutRpc(Func<Guid> session, Func<long> clock, Action<string> report)
    {
        this.report = report;
        peers = new CheckoutRpcPeers(session, clock);
    }

    public static CheckoutRpc? Install(Func<Guid> session, Func<long> clock, Action<string> report)
    {
        if (active != null) throw new InvalidOperationException("Checkout RPC hooks already active.");
        CheckoutRpc? self = null;
        try
        {
            self = new CheckoutRpc(session, clock, report);
            self.Patch(AccessTools.Method(typeof(NetworkMarketShoppingCart),
                nameof(NetworkMarketShoppingCart.Purchase_Request), new[] { typeof(bool) }), nameof(Request));
            self.Patch(AccessTools.Method(typeof(MarketShoppingCart),
                nameof(MarketShoppingCart.Purchase), new[] { typeof(bool) }), nameof(VerifyPurchase), false);
            Action<PhotonView, string, RpcTarget, Player, bool, Il2CppReferenceArray<Obj>> rpc = PhotonNetwork.RPC;
            Func<byte, Obj, RaiseEventOptions, SendOptions, bool> raise = PhotonNetwork.RaiseEventInternal;
            Action<Hashtable, Player> execute = PhotonNetwork.ExecuteRpc;
            self.Patch(rpc.Method, nameof(Rpc));
            self.Patch(raise.Method, nameof(Raise), false);
            self.Patch(execute.Method, nameof(Execute));
            active = self;
            LimitAdapter.AdmitResponse = Admit;
            return self;
        }
        catch (Exception error)
        {
            self?.Dispose();
            report($"Checkout RPC identity unavailable ({error.GetType().Name}).");
            return null;
        }
    }

    private void Patch(MethodInfo original, string prefix, bool restore = true)
    {
        if (original == null || hooks.Patch(original, prefix: new HarmonyMethod(typeof(CheckoutRpc), prefix),
            finalizer: restore ? new HarmonyMethod(typeof(CheckoutRpc), nameof(Restore)) : null) == null)
            throw new MissingMethodException(prefix);
    }

    public void Update()
    {
        try { peers.Update(); }
        catch (Exception error) { Warn(error); }
    }

    private void Warn(Exception error)
    {
        if (warned) return;
        warned = true;
        try { report($"Checkout RPC route unavailable ({error.GetType().Name})."); }
        catch (Exception) { }
    }

    private static void Restore(Action? __state) => __state?.Invoke();

    private static void Request(NetworkMarketShoppingCart __instance, bool __0, ref Action? __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId) return;
        var parent = self.request;
        var rpc = self.sending;
        __state = () => (self.request, self.sending) = (parent, rpc);
        self.request = self.sending = null;
        try
        {
            var view = __instance.PhotonView;
            if (view != null && view.ViewID > 0 && self.peers.Prepare(view.ViewID, __0) is { } ticket)
            {
                // Keep the pending scope even if the cart read throws. A failed
                // snapshot must not turn into an unmarked send on this route.
                var pending = self.request = new Pending(view.Pointer, ticket);
                pending.Ticket = ticket with { Contents = CheckoutRpcCart.Capture(__instance.MarketShoppingCart) };
            }
        }
        catch (Exception error) { self.Warn(error); }
    }

    private static void Rpc(PhotonView __0, string __1, RpcTarget __2, Player? __3,
        Il2CppReferenceArray<Obj> __5, ref Action? __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId ||
            (self.request == null && self.sending == null)) return;
        var parent = self.sending;
        __state = () => self.sending = parent;
        self.sending = null;
        try
        {
            if (self.request is { } call && __1 == Response && __2 == RpcTarget.MasterClient &&
                __3 == null && __0.Pointer == call.View && __0.ViewID == call.Ticket.View &&
                __5 is { Length: 1 } && __5[0].Unbox<bool>() == call.Ticket.Tablet)
                self.sending = call;
        }
        catch (Exception error) { self.Warn(error); }
    }

    private static bool ToMaster(RaiseEventOptions options, SendOptions send)
    {
        var targets = options.TargetActors;
        return send.DeliveryMode == DeliveryMode.Reliable && send.Channel == 0 && options.SequenceChannel == 0 &&
            options.CachingOption == EventCaching.DoNotCache && options.InterestGroup == 0 &&
            (targets is { Length: 1 } ? targets[0] == 1 :
                (targets == null || targets.Length == 0) && options.Receivers == ReceiverGroup.MasterClient);
    }

    private static bool Purchase(Hashtable data, bool outgoing)
    {
        bool named = data.ContainsKey((byte)3);
        if (named == data.ContainsKey((byte)5)) return false;
        if (named)
        {
            string? name = data[(byte)3].TryCast<Il2CppSystem.String>();
            return name == Response;
        }
        byte id = data[(byte)5].Unbox<byte>();
        var names = PhotonNetwork.PhotonServerSettings.RpcList;
        return id < names.Count && names[id] == Response &&
            (!outgoing || PhotonNetwork.rpcShortcuts.TryGetValue(Response, out int match) && match == id);
    }

    private static bool Matches(Hashtable data, CheckoutTicket t) => t.View > 0 &&
        data.ContainsKey((byte)0) && data[(byte)0].Unbox<int>() == t.View &&
        data.ContainsKey((byte)4) && data[(byte)4].TryCast<Il2CppReferenceArray<Obj>>() is { Length: 1 } args &&
        args[0].Unbox<bool>() == t.Tablet;

    private static Hashtable Copy(Hashtable original)
    {
        var copy = new Hashtable(original.Count);
        var it = original.GetEnumerator();
        try { while (it.MoveNext()) copy[it.Key] = it.Value; }
        finally { it.Dispose(); }
        return copy;
    }

    private static bool Raise(byte __0, ref Obj __1, RaiseEventOptions __2, SendOptions __3)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId || __0 != self.rpcCode ||
            self.sending is not { } call) return true;
        try
        {
            // Do not downgrade a negotiated send to a second, unnumbered
            // payment if the interop read or the private copy fails.
            if (!ToMaster(__2, __3) || __1.TryCast<Hashtable>() is not { } data ||
                data.Pointer != PhotonNetwork.rpcEvent.Pointer || !Purchase(data, true) ||
                !Matches(data, call.Ticket) || ((Dict)data).ContainsKey(Key)) return true;
            if (call.Ticket.Contents == null || !self.peers.Sending(call.Ticket)) return false;
            var copy = Copy(data);
            call.Ticket = self.peers.Number(call.Ticket);
            copy[Key] = new Il2CppStructArray<byte>(call.Ticket.Encode()).Cast<Obj>();
            __1 = copy;
        }
        catch (Exception error) { self.Warn(error); return false; }
        return true;
    }

    private static bool Execute(ref Hashtable __0, Player __1, ref Action? __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId) return true;
        var parent = self.dispatch;
        if (parent != null)
        {
            __state = () => self.dispatch = parent;
            self.dispatch = null;
        }
        bool recognized = false;
        try
        {
            var key = Key;
            if (!((Dict)__0).TryGetValue(key, out var value)) return true;
            // An unknown method still runs unchanged. If PUN does resolve it
            // to a purchase, an unverified tag must never authorize payment.
            __state ??= () => self.dispatch = null;
            self.dispatch = new Dispatch(default) { Used = true };
            if (!Purchase(__0, false)) return true;
            recognized = true;
            var bytes = value.TryCast<Il2CppStructArray<byte>>();
            if (bytes is not { Length: CheckoutTicket.Size } || bytes.AsSpan()[48] > 1) return false;
            var ticket = CheckoutTicket.Decode(bytes.AsSpan());
            // Reserve before dispatch, including native refusals and exceptions.
            if (!Matches(__0, ticket) || !self.peers.Reserve(ticket, __1)) return false;
            var copy = Copy(__0);
            if (!((Dict)copy).Remove(key)) return false;
            __0 = copy;
            self.dispatch = new Dispatch(ticket);
            return true;
        }
        catch (Exception error)
        {
            // An interop error reading the key is not evidence of an untagged
            // RPC. Let other methods run, but never fall back to an unchecked
            // purchase while this unreadable packet is being dispatched.
            __state ??= () => self.dispatch = null;
            self.dispatch = new Dispatch(default) { Used = true };
            self.Warn(error);
            return !recognized;
        }
    }

    private static bool Admit(object instance, bool tablet)
    {
        var self = active;
        if (self?.dispatch is not { } call) return true;
        if (call.Used) return false;
        call.Used = true;
        var t = call.Ticket;
        if (t.Tablet != tablet || instance is not NetworkMarketShoppingCart network ||
            network.PhotonView.ViewID != t.View || !self.peers.Receiving(t)) return false;
        var cart = network.MarketShoppingCart;
        if (!t.MatchesCart(cart)) return false;
        call.ApprovedCart = cart.GetInstanceID();
        call.Source = network;
        return true;
    }

    // The native funds check runs between Response and Purchase. Its callbacks
    // must not replace the approved cart or spend the same approval twice.
    private static bool VerifyPurchase(MarketShoppingCart __instance)
    {
        var self = active;
        if (self?.dispatch is not { Source: { } source } call) return true;
        if (self.thread != Environment.CurrentManagedThreadId) return false;
        try
        {
            int id = __instance.GetInstanceID(), current = source.MarketShoppingCart.GetInstanceID();
            // An independent local checkout can run inside a callback. Protect
            // both the originally approved cart and any replacement on this view.
            if (id != call.ApprovedCart && id != current) return true;
            if (call.Purchased) return false;
            call.Purchased = true;
            return id == call.ApprovedCart && current == id && source.PhotonView.ViewID == call.Ticket.View &&
                self.peers.Receiving(call.Ticket) && call.Ticket.MatchesCart(__instance);
        }
        catch (Exception error) { call.Purchased = true; self.Warn(error); return false; }
    }

    public void Dispose()
    {
        if (active == this)
        {
            active = null;
            LimitAdapter.AdmitResponse = null;
        }
        try { peers.Dispose(); }
        finally { hooks.UnpatchSelf(); }
    }
}
