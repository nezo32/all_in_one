extern alias unity;

using System;
using AllInOne.Mod.Network;
using HarmonyLib;
using unity::UnityEngine;

namespace AllInOne.Mod.Delivery;

internal sealed partial class DeliveryController : IDisposable
{
    private readonly Harmony hooks = new("sms.allinone.delivery");
    private readonly Func<bool> isHost;
    private readonly Action<string> log;
    private readonly StreetBoundary boundary = new();
    private ShopSession areaSession;
    private static DeliveryController? active;
    private ShopSession session;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private bool delivering;
    private StorageStreet? deliveryStreet;
    private DeliveryManifest? manifest;
    private StreetSurvey? survey;
    private Landing[]? plan;
    public ISupplyObserver? Observer { get; set; }
    private ISupplyObserver? receiving;

    public DeliveryController(Func<bool> isHost, Action<string> log)
    {
        if (active != null) throw new InvalidOperationException("Delivery hooks already installed.");
        this.isHost = isHost;
        this.log = log;
        try
        {
            var delivery = AccessTools.Method(typeof(DeliveryManager), nameof(DeliveryManager.Delivery));
            var spawn = AccessTools.Method(typeof(NetworkObjectGenerator), nameof(NetworkObjectGenerator.SpawnNetworkBox));
            if (delivery == null || spawn == null ||
                hooks.Patch(delivery, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End))) == null ||
                hooks.Patch(spawn, prefix: Hook(nameof(Place)), postfix: Hook(nameof(Spawned)),
                    finalizer: Hook(nameof(SpawnFailed))) == null)
                throw new InvalidOperationException("Native delivery hooks unavailable.");
            var local = AccessTools.Method(typeof(BoxGenerator), nameof(BoxGenerator.SpawnBox),
                new[] { typeof(ProductSO), typeof(Vector3), typeof(Quaternion), typeof(Transform) });
            if (local == null || hooks.Patch(local, prefix: Hook(nameof(ReserveLocal)),
                    postfix: Hook(nameof(ReturnedLocal)), finalizer: Hook(nameof(LocalFailed))) == null)
                throw new InvalidOperationException("Local delivery hook unavailable.");
            Purchase(typeof(MarketShoppingCart), nameof(MarketShoppingCart.Purchase));
            Purchase(typeof(MarketShoppingCart), nameof(MarketShoppingCart.PurchaseNetwork));
            Purchase(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_Request));
            Purchase(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_Response));
            Purchase(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_Broadcast));
            Purchase(typeof(NetworkMarketShoppingCart), nameof(NetworkMarketShoppingCart.Purchase_RPC));
            active = this;
        }
        catch
        {
            hooks.UnpatchSelf();
            throw;
        }
    }

    private static HarmonyMethod Hook(string method) => new(typeof(DeliveryController), method);

    private void Purchase(Type type, string name)
    {
        var method = AccessTools.Method(type, name);
        if (method == null || hooks.Patch(method, prefix: Hook(nameof(EnterPurchase)),
                finalizer: Hook(nameof(LeavePurchase))) == null)
            throw new InvalidOperationException($"Missing purchase hook {name}.");
    }

    private static void EnterPurchase(ref ISupplyObserver? __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId) return;
        try
        {
            if (!self.Authorized() || self.Observer == null) return;
            __state = self.Observer;
            __state.EnterPurchase();
        }
        catch (Exception) { __state?.Invalidate(); }
    }

    private static void LeavePurchase(ISupplyObserver? __state, Exception? __exception)
    {
        if (__state == null) return;
        try
        {
            var self = active;
            __state.LeavePurchase(__exception != null || self?.Observer != __state || !self.Authorized());
        }
        catch (Exception) { __state.Invalidate(); }
    }

    public void Update()
    {
        if (active != this) return;
        if (Area != null && areaSession != PhotonAuthority.Current) ResetArea();
        // GameRuntime retries a saved area only after validating the shop.
        // The same Photon room can span several loads of different slots.
        session = isHost() && PhotonAuthority.IsLocalMaster ? PhotonAuthority.Current : default;
        if (pendingSession.Active && pendingSession != PhotonAuthority.Current) ClearPending();
        else if (pending.Count > 0)
        {
            try { PrunePending(); }
            catch (Exception) { /* Keep the evidence and retry when the scene is readable. */ }
        }
    }

    public DeliveryArea? Area => boundary.Area;

    public bool AreaReady
    {
        get
        {
            try { return Area == null || StorageStreet.HasInstance && boundary.Installed(StorageStreet.Instance); }
            catch (Exception) { return false; }
        }
    }

    public bool ApplyArea(DeliveryArea? area)
    {
        if (active != this || thread != Environment.CurrentManagedThreadId) return false;
        if (area == null) return Area == null;
        try
        {
            var current = PhotonAuthority.Current;
            if (!current.Active || delivering || !StorageStreet.HasInstance ||
                Area != null && current != areaSession ||
                !boundary.TrySet(StorageStreet.Instance, area.Value)) return false;
            areaSession = current;
            return true;
        }
        catch (Exception) { return false; }
    }

    public void ResetArea()
    {
        StopPlan(null);
        deliveryStreet = null;
        ClearPending();
        areaSession = default;
        try { boundary.Reset(); }
        catch (Exception error) { log($"Cannot restore delivery area ({error.GetType().Name})."); }
    }

    private bool Authorized() => session.Active && isHost() && PhotonAuthority.IsLocalMaster &&
        session == PhotonAuthority.Current;

    private static void Begin(DeliveryManager __instance, CartData __0, ref bool __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId) return;
        try
        {
            if (self.delivering)
            {
                self.Observer?.Invalidate();
                self.StopPlan("Nested delivery");
                return;
            }
            if (!self.Authorized() || !DeliveryManager.HasInstance || __instance != DeliveryManager.Instance ||
                __0?.ProductInCarts == null || __0.ProductInCarts.Count == 0) return;
            __state = self.delivering = true;
            // Receipt verification must also work when the normal game
            // places the boxes, e.g. with an unavailable street marker.
            self.receiving = self.Observer;
            try
            {
                if (self.receiving?.EnterDelivery(__0) != true) self.receiving = null;
            }
            catch (Exception) { self.receiving?.Invalidate(); }
            self.manifest = new DeliveryManifest();
            self.deliveryStreet = StorageStreet.HasInstance ? StorageStreet.Instance : null;
            if (!self.AreaReady) { self.StopPlan("Waiting for the saved street boundary"); return; }
            self.survey = StreetSurvey.Read(__instance, __0, self.manifest, out var reason,
                self.session.Native, self.Unregistered());
            if (self.survey != null)
                self.plan = self.survey.Plan(self.manifest.Total, out reason, self.boundary);
            if (self.plan == null)
            {
                self.StopPlan(reason);
                self.unplanned = self.ObserveOnly(__0);
            }
        }
        catch (Exception error) { self.StopPlan($"Delivery survey failed ({error.GetType().Name})"); }
    }

    // Change only the arguments of the game's own fresh network spawn.
    // Never move a live PhotonView or create another copy on the client.
    private static void Place(NetworkObjectGenerator __instance, ref Vector3 __0, Quaternion __1,
        BoxData __2, int __3, int __4)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId ||
            self.plan == null || self.survey == null || self.manifest == null || self.local != null) return;
        try
        {
            if (!self.Authorized() || !NetworkObjectGenerator.HasInstance ||
                __instance != NetworkObjectGenerator.Instance)
            {
                self.StopPlan("Delivery authority changed");
                return;
            }
            if (__2 == null || __2.IsOpen || __3 != -1 || __4 != -1) return;
            int index = self.manifest.Placed;
            if (!(MathF.Abs(Quaternion.Dot(__1, __1) - 1) <= .00001f &&
                  (__1 * Vector3.up).y >= .99999f) ||
                !self.manifest.Claim(__2.UID, __2.ProductID, __2.ProductCount, (int)__2.Size, __3, __4))
            {
                self.StopPlan("Unrecognized delivery box");
                return;
            }
            var point = self.survey.Position(self.plan[index], __2.Size, __1);
            self.network = new Reservation(__2.ProductID, __2.ProductCount, __2.Size, point, __2.UID);
            var pose = new TransformData(point, __1);
            if (!float.IsFinite(point.sqrMagnitude) || !self.Prepare(point, () => __2.Transform = pose))
            {
                self.StopPlan("Invalid delivery position");
                return;
            }
            __0 = point;
        }
        catch (Exception error) { self.StopPlan($"Delivery placement failed ({error.GetType().Name})"); }
    }

    private bool Prepare(Vector3 point, Action? commit = null)
    {
        if (!Authorized() || !survey!.Prepare(boundary, plan!, point, Authorized, commit)) return false;
        if (Area != null) areaSession = session;
        return true;
    }

    private static void Spawned(NetworkObjectGenerator __instance, BoxData __2, int __3, int __4, Box? __result)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId ||
            self.local != null || !self.delivering) return;
        var receipt = self.receiving;
        var expected = self.network;
        self.network = null;
        if (receipt == null && expected == null && self.unplanned == null) return;
        try
        {
            if (!self.Authorized() || !NetworkObjectGenerator.HasInstance ||
                __instance != NetworkObjectGenerator.Instance || !__result || __result!.Data is not { } data ||
                __2 == null || __2.IsOpen || data.UID != __2.UID || data.ProductID != __2.ProductID ||
                data.ProductCount != __2.ProductCount || data.Size != __2.Size ||
                expected != null && (__3 != -1 || __4 != -1 || !Matches(__result, expected)))
            {
                if (expected != null) self.StopPlan("Unverified network delivery box");
                receipt?.Invalidate();
                return;
            }
            if (expected != null) self.Track(__result, expected);
            else if (!__result.Racked && !data.IsOpen && data.Transform is { } pose &&
                self.unplanned?.Claim(data.UID, data.ProductID, data.ProductCount, (int)data.Size,
                    __3, __4) == true)
            {
                var original = new Reservation(data.ProductID, data.ProductCount, data.Size, pose.Position, data.UID);
                if (Matches(__result, original)) self.Track(__result, original);
            }
            if (self.Observer == receipt) receipt?.Spawned(data, __3, __4);
            else receipt?.Invalidate();
        }
        catch (Exception)
        {
            if (expected != null) self.StopPlan("Network delivery verification failed");
            receipt?.Invalidate();
        }
    }

    private static void SpawnFailed(Exception? __exception)
    {
        var self = active;
        if (__exception == null || self == null || self.thread != Environment.CurrentManagedThreadId ||
            self.network == null) return;
        self.StopPlan("Network delivery spawn failed");
        self.receiving?.Invalidate();
    }

    private static void End(bool __state, Exception? __exception)
    {
        var self = active;
        if (!__state || self == null) return;
        self.delivering = false;
        self.deliveryStreet = null;
        if (self.receiving is { } receipt)
        {
            self.receiving = null;
            try
            {
                receipt.LeaveDelivery(__exception != null || self.Observer != receipt || !self.Authorized());
            }
            catch (Exception) { receipt.Invalidate(); }
        }
        var batch = self.manifest;
        self.StopPlan(batch != null && batch.Placed != batch.Total
            ? $"Matched {batch.Placed}/{batch.Total} fresh delivery spawns" : null);
        if (batch != null && batch.Placed == batch.Total)
            self.log($"Assigned {batch.Placed} native delivery spawn positions.");
    }

    private void StopPlan(string? reason)
    {
        manifest = unplanned = null;
        network = local = null;
        survey = null;
        plan = null;
        if (reason != null) log($"{reason}. Leaving remaining spawns to the game.");
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        ResetArea();
        hooks.UnpatchSelf();
    }
}
