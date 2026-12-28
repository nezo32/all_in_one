extern alias unity;

using System;
using unity::UnityEngine;

namespace AllInOne.Mod.Delivery;

internal sealed partial class DeliveryController
{
    private sealed record Reservation(int Product, int Pack, BoxSize Size, Vector3 Point, int? Uid = null);
    private Reservation? local, network;

    private static bool Matches(Box box, Reservation expected) =>
        box && !box.Racked && box.Data is { IsOpen: false } data &&
        (expected.Uid == null || expected.Uid == data.UID) && data.ProductID == expected.Product &&
        data.ProductCount == expected.Pack && data.Size == expected.Size &&
        (box.transform.position - expected.Point).sqrMagnitude <= .01f;

    // The four-argument product overload creates its own UID. In a native
    // shop reserve only its position. A networked shop always waits for
    // SpawnNetworkBox, where the fresh UID, view and slot are already known.
    private static void ReserveLocal(BoxGenerator __instance, ProductSO __0, ref Vector3 __1,
        Quaternion __2, ref bool __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId || !self.session.Native ||
            (self.manifest ?? self.unplanned) is not { } order) return;
        try
        {
            if (!self.Authorized() || !BoxGenerator.HasInstance || BoxGenerator.Instance != __instance ||
                self.local != null || !__0 || __0.GridLayoutInBox == null ||
                !(MathF.Abs(Quaternion.Dot(__2, __2) - 1) <= .00001f && (__2 * Vector3.up).y >= .99999f) ||
                !order.Expects(__0.ID, __0.ProductAmountOnPurchase, (int)__0.GridLayoutInBox.boxSize))
            {
                self.StopPlan("Unrecognized local delivery product");
                return;
            }
            var size = __0.GridLayoutInBox.boxSize;
            if (self.unplanned != null)
            {
                self.local = new Reservation(__0.ID, __0.ProductAmountOnPurchase, size, __1);
                __state = true;
                return;
            }
            if (self.survey == null || self.plan == null) return;
            var point = self.survey.Position(self.plan[order.Placed], size, __2);
            var reservation = new Reservation(__0.ID, __0.ProductAmountOnPurchase, size, point);
            if (!float.IsFinite(point.sqrMagnitude) || !self.Prepare(point))
            {
                self.StopPlan("Invalid local delivery position");
                return;
            }
            self.local = reservation;
            __state = true;
            __1 = point;
        }
        catch (Exception error) { self.StopPlan($"Local delivery placement failed ({error.GetType().Name})"); }
    }

    private static void ReturnedLocal(bool __state, Box? __result)
    {
        var self = active;
        if (!__state || self == null || self.thread != Environment.CurrentManagedThreadId) return;
        var expected = self.local;
        self.local = null;
        try
        {
            if (expected == null || !self.Authorized() || (self.manifest ?? self.unplanned) is not { } order ||
                !__result || !Matches(__result!, expected) || __result!.Data is not { } data ||
                !order.Claim(data.UID, data.ProductID, data.ProductCount, (int)data.Size, -1, -1))
            {
                self.receiving?.Invalidate();
                self.StopPlan("Unverified local delivery box");
                return;
            }
            self.Track(__result, expected);
            if (self.Observer == self.receiving) self.receiving?.Spawned(data, -1, -1);
            else self.receiving?.Invalidate();
        }
        catch (Exception error)
        {
            self.receiving?.Invalidate();
            self.StopPlan($"Local delivery verification failed ({error.GetType().Name})");
        }
    }

    private static void LocalFailed(bool __state, Exception? __exception)
    {
        var self = active;
        if (!__state || __exception == null || self == null ||
            self.thread != Environment.CurrentManagedThreadId) return;
        self.StopPlan("Local delivery spawn failed");
        self.receiving?.Invalidate();
    }
}
