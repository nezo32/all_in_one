using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

// Only the native adapters are replaced. GameRuntime drives the real session queue and host.
internal static class Trace
{
    public static readonly List<string> Events = new();
    public static bool FailPurchase, FailConstruction;
    public static void Record(string message) => Events.Add(message);
}

namespace Photon.Pun
{
    internal record Player(int ActorNumber);
    internal static class PhotonNetwork
    {
        public static bool InRoom, IsMasterClient;
        public static Player LocalPlayer => new(IsMasterClient ? 1 : 2);
        public static Player MasterClient => new(1);
    }
}

namespace AllInOne.Mod
{
    internal class Plugin
    {
        public OrderLimits LocalLimits() => new(3, 4);
        public bool ApplySynchronizedLimits(int order, int zone)
        {
            Trace.Record($"apply:{order}:{zone}");
            return true;
        }
        public void RestoreLocalLimits() => Trace.Record("restore");
        public void Unload() => Trace.Record("unload");
    }
}

namespace AllInOne.Mod.Network
{
    internal class PhotonBridge : SessionChannel, IDisposable
    {
        public static PhotonBridge Instance = null!;
        public Action? Next;
        public PhotonBridge(Func<SessionHost> host, Func<(int, int, long, long)> defaults, Action<string> log)
            : base(host, defaults, () => 100) => Instance = this;
        protected override bool IsMember(int actor) => true;
        protected override bool Send(int target, byte[] data) => true;
        public void Join(int actor) => Enter(actor, 1);
        public void Exit() => Leave();
        public void Update()
        {
            Trace.Record("network");
            Next?.Invoke();
            Next = null;
            Tick();
        }
        public void Dispose() { Trace.Record("network disposed"); Leave(); }
    }
}

namespace AllInOne.Mod.Staff
{
    internal class StaffController : IDisposable
    {
        public StaffController(Action<string> log) { }
        public EmployeeRoster? Roster { get; private set; }
        public SessionHost CreateHost() => new(Roster = new(), (_, _) => true);
        public void Apply(SessionSnapshot state) { }
        public void Update(SessionHost? host, Action publish) => Trace.Record("staff");
        public bool MoveTo(EmployeeRole role, int destination) => true;
        public void Work(EmployeeRole role, bool carrying) { }
        public void Stop(EmployeeRole role) { }
        public void Reset() { Trace.Record("reset"); Roster = null; }
        public void Dispose() => Trace.Record("staff disposed");
    }
}

namespace AllInOne.Mod.Delivery
{
    internal class DeliveryController(Func<bool> host, Action<string> log) : IDisposable
    {
        public void Update() => log($"delivery:{host()}");
        public void Dispose() => log("delivery disposed");
    }
}

namespace AllInOne.Mod.Racks
{
    internal class RackController(Action<string> log) : IDisposable
    {
        public void Update() => log("racks");
        public void Dispose() => log("racks disposed");
    }
}

namespace AllInOne.Mod.UI
{
    internal class ShopPanel : IDisposable
    {
        public ShopPanel(PhotonBridge bridge, Action<string> log)
        {
            if (Trace.FailConstruction) throw new InvalidOperationException();
        }
        public void Update() => Trace.Record("panel");
        public void Dispose()
        {
            Trace.Record("panel disposed");
            if (Trace.FailPurchase) throw new InvalidOperationException();
        }
    }
}

namespace AllInOne.Mod.Buying
{
    internal class BuyingController : IDisposable
    {
        public BuyingController(EmployeeRoster roster, Func<EmployeeRole, int, bool> move,
            Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log) =>
            Trace.Record("buyer created");
        public void Update(SessionSnapshot state)
        {
            Trace.Record($"buyer:{state.DailyBudget}");
            if (Trace.FailPurchase) throw new InvalidOperationException();
        }
        public void Dispose() => Trace.Record("buyer disposed");
    }
}

namespace AllInOne.Mod.Picking
{
    internal class PickingController : IDisposable
    {
        public PickingController(EmployeeRoster roster, Func<EmployeeRole, int, bool> move,
            Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log) { }
        public void Update(SessionSnapshot state) => Trace.Record("picker");
        public void Dispose() => Trace.Record("picker disposed");
    }
}
