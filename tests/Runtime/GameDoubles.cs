using System;
using System.Collections.Generic;
using AllInOne.Core;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

// Only the native adapters are replaced. GameRuntime drives the real session queue and host.
internal static class Trace
{
    public static readonly List<string> Events = new();
    public static readonly List<string> SessionEvents = new();
    public static bool FailPurchase, FailConstruction, FailReport, FailCapture;
    public static int Hires;
    public static void Record(string message) => Events.Add(message);
}

namespace AllInOne.Mod
{
    internal class Plugin
    {
        public Func<bool> CanPurchase { get; private set; } = static () => true;
        private (int Order, int Zone)? synchronized;
        public void SetPurchaseGuard(Func<bool> guard) => CanPurchase = guard;
        public bool MatchesSynchronizedLimits(int order, int zone) => synchronized == (order, zone);
        public OrderLimits LocalLimits() => new(3, 4);
        public bool ApplySynchronizedLimits(int order, int zone)
        {
            synchronized = (order, zone);
            Trace.Record($"apply:{order}:{zone}");
            return true;
        }
        public void RestoreLocalLimits()
        {
            synchronized = null;
            Trace.Record("restore");
        }
        public void Unload() => Trace.Record("unload");
        public void ReportSession(string message) => Trace.SessionEvents.Add(message);
        public void ReportReady(string role)
        {
            if (Trace.FailReport) throw new InvalidOperationException("private");
            Trace.Record($"ready:{role}");
        }
    }
}

namespace AllInOne.Mod.Logistics
{
    // The interop and Harmony side is exercised by tests/CheckoutRpc.
    internal sealed class CheckoutRpc : IDisposable
    {
        public static CheckoutRpc Install(Func<Guid> session, Func<long> clock, Action<string> report) => new();
        public void Update() { }
        public void Dispose() { }
    }
}

namespace AllInOne.Mod.Staff
{
    internal class StaffController : IDisposable
    {
        private static readonly StaffStatus[] statuses = { new(), new() };
        private readonly Func<bool> canAct;
        private SessionHost? owner;
        public StaffController(Action<string> log, Func<bool> canAct) => this.canAct = canAct;
        public EmployeeRoster? Roster => owner?.Roster;
        public SessionHost CreateHost(ShopState? state) => owner = SessionHost.Restore(state, (_, hire) =>
        {
            if (!canAct()) throw new InvalidOperationException();
            if (hire) Trace.Hires++;
            return true;
        });
        public void Capture(ShopState state)
        {
            if (!canAct() || owner == null) throw new InvalidOperationException();
            owner.Capture(state);
        }
        public void Apply(SessionSnapshot state)
        {
            if (!state.Roster.BuyerHired) statuses[(int)EmployeeRole.Buyer].Set(null);
            if (!state.Roster.PickerHired) statuses[(int)EmployeeRole.Picker].Set(null);
        }
        public void SetActivity(EmployeeRole role, string status)
        {
            if (Roster?.IsHired(role) == true) statuses[(int)role].Set(status);
        }
        public static string? Activity(EmployeeRole role) => statuses[(int)role].Description(null);
        public void Update(SessionHost? host, Action publish) => Trace.Record("staff");
        public bool MoveTo(EmployeeRole role, int destination) => true;
        public void Work(EmployeeRole role, bool carrying) { }
        public void Stop(EmployeeRole role) { }
        public void Reset()
        {
            Trace.Record("reset");
            owner = null;
            foreach (var status in statuses) status.Set(null);
        }
        public void Dispose() => Trace.Record("staff disposed");
    }
}

namespace AllInOne.Mod.Delivery
{
    internal class DeliveryController(Func<bool> host, Action<string> log) : IDisposable
    {
        public static DeliveryArea? Installed;
        public static bool StreetPresent = true;
        public static int Attempts;
        public DeliveryArea? Area => Installed;
        public bool AreaReady => Area == null || StreetPresent;
        public bool ApplyArea(DeliveryArea? area)
        {
            Attempts++;
            if (!StreetPresent || area is { IsValid: false }) return false;
            Installed = area;
            return true;
        }
        public void ResetArea() => Installed = null;
        public Buying.SupplyWatch? Observer { get; set; }
        public void Update() => log($"delivery:{host()}");
        public void Dispose() => log("delivery disposed");
    }
}

namespace AllInOne.Mod.Racks
{
    internal class RackController(Action<string> log, Func<bool> hostReady) : IDisposable
    {
        public static RackLayout? Layout;
        public void Restore(ShopState state) => Layout = new RackLayout(state);
        public void Capture(ShopState state)
        {
            if (!hostReady() || Trace.FailCapture) throw new InvalidOperationException("private");
            Layout!.Capture(state);
        }
        public void Reset() => Layout = null;
        public void Update() => log("racks");
        public void Dispose() => log("racks disposed");
    }
}

namespace AllInOne.Mod.UI
{
    internal sealed partial class ShopPanel : IDisposable
    {
        static partial void ReadActivity(EmployeeRole role, ref string? status);
        public static string? Read(EmployeeRole role)
        {
            string? status = null;
            ReadActivity(role, ref status);
            return status;
        }
        public static PhotonBridge Bridge = null!;
        public static Func<string?> Notice = null!;
        public static Func<int?> Review = null!;
        public ShopPanel(PhotonBridge bridge, Action<string> log, Func<string?> notice, Func<int?> review)
        {
            Bridge = bridge;
            Notice = notice;
            Review = review;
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
        public SupplyWatch Supply { get; }
        private readonly Action<string>? activity;
        public BuyingController(EmployeeRoster roster, Func<EmployeeRole, int, bool> move,
            Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log, Func<bool> canAct,
            Action<string>? activity = null)
        {
            this.activity = activity;
            Supply = new SupplyWatch(roster, canAct);
            Trace.Record("buyer created");
        }
        public void FlushSignals() => Supply.Flush();
        public void Update(SessionSnapshot state)
        {
            Trace.Record($"buyer:{state.DailyBudget}");
            if (Trace.FailPurchase) throw new InvalidOperationException();
            if (state.Roster.BuyerHired) activity?.Invoke($"Бюджет {state.DailyBudget}");
        }
        public void Dispose()
        {
            Supply.Dispose();
            Trace.Record("buyer disposed");
        }
    }
}

namespace AllInOne.Mod.Picking
{
    internal class PickingController : IDisposable
    {
        private readonly Action<string>? activity;
        public PickingController(EmployeeRoster roster, Func<EmployeeRole, int, bool> move,
            Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log, Func<bool> canAct,
            Action<string>? activity = null) => this.activity = activity;
        public static void Restore(EmployeeRoster roster, ShopState state) => PickHistory.For(roster.Ledger).Restore(state);
        public static void Capture(EmployeeRoster roster, ShopState state) => PickHistory.For(roster.Ledger).Capture(state);
        public static int? ReviewOrder(EmployeeRoster roster) => PickHistory.For(roster.Ledger).ReviewOrder;
        public void Update(SessionSnapshot state)
        {
            Trace.Record("picker");
            if (state.Roster.PickerHired) activity?.Invoke("Ждёт заказ");
        }
        public void Dispose() => Trace.Record("picker disposed");
    }
}
