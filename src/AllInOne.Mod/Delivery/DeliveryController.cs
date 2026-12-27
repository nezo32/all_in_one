extern alias unity;

using System;
using AllInOne.Mod.Network;
using HarmonyLib;
using Photon.Pun;
using unity::UnityEngine;

namespace AllInOne.Mod.Delivery;

internal sealed class DeliveryController : IDisposable
{
    private readonly Harmony hooks = new("sms.allinone.delivery");
    private readonly Func<bool> isHost;
    private readonly Action<string> log;
    private static DeliveryController? active;
    private IntPtr room;
    private bool offline;
    private int thread;
    private bool delivering;
    private DeliveryManifest? manifest;
    private StreetSurvey? survey;
    private Landing[]? plan;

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
                hooks.Patch(spawn, prefix: Hook(nameof(Place))) == null)
                throw new InvalidOperationException("Native delivery hooks unavailable.");
            active = this;
        }
        catch
        {
            hooks.UnpatchSelf();
            throw;
        }
    }

    private static HarmonyMethod Hook(string method) => new(typeof(DeliveryController), method);

    public void Update()
    {
        if (active != this) return;
        thread = Environment.CurrentManagedThreadId;
        offline = PhotonAuthority.IsOfflineRoom;
        room = isHost() && PhotonAuthority.IsLocalMaster
            ? PhotonNetwork.CurrentRoom.Pointer : IntPtr.Zero;
    }

    private bool Authorized() => room != IntPtr.Zero && isHost() && PhotonAuthority.IsLocalMaster &&
        offline == PhotonAuthority.IsOfflineRoom && room == PhotonNetwork.CurrentRoom?.Pointer;

    private static void Begin(DeliveryManager __instance, CartData __0, ref bool __state)
    {
        var self = active;
        if (self == null || self.thread != Environment.CurrentManagedThreadId) return;
        try
        {
            if (self.delivering)
            {
                self.StopPlan("Nested delivery");
                return;
            }
            if (!self.Authorized() || !DeliveryManager.HasInstance || __instance != DeliveryManager.Instance ||
                __0?.ProductInCarts == null || __0.ProductInCarts.Count == 0) return;
            __state = self.delivering = true;
            self.manifest = new DeliveryManifest();
            self.survey = StreetSurvey.Read(__instance, __0, self.manifest, out var reason);
            if (self.survey != null) self.plan = self.survey.Plan(self.manifest.Total, out reason);
            if (self.plan == null) self.StopPlan(reason);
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
            self.plan == null || self.survey == null || self.manifest == null) return;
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
            if (!float.IsFinite(point.sqrMagnitude))
            {
                self.StopPlan("Invalid delivery position");
                return;
            }
            __2.Transform = new TransformData(point, __1);
            __0 = point;
        }
        catch (Exception error) { self.StopPlan($"Delivery placement failed ({error.GetType().Name})"); }
    }

    private static void End(bool __state)
    {
        var self = active;
        if (!__state || self == null) return;
        self.delivering = false;
        var batch = self.manifest;
        self.StopPlan(batch != null && batch.Placed != batch.Total
            ? $"Matched {batch.Placed}/{batch.Total} fresh delivery spawns" : null);
        if (batch != null && batch.Placed == batch.Total)
            self.log($"Assigned {batch.Placed} native delivery spawn positions.");
    }

    private void StopPlan(string? reason)
    {
        manifest = null;
        survey = null;
        plan = null;
        if (reason != null) log($"{reason}. Leaving remaining spawns to the game.");
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        StopPlan(null);
        hooks.UnpatchSelf();
    }
}
