extern alias unity;

using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using ExitGames.Client.Photon;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using unity::UnityEngine;

namespace AllInOne.Mod.Staff;

internal sealed class StaffController : IDisposable
{
    private const byte PoseEvent = 176;
    private static readonly EmployeeRole[] Roles = { EmployeeRole.Buyer, EmployeeRole.Picker };
    private static StaffController? active;
    private readonly Action<string> log;
    private readonly Func<bool>? canAct;
    private readonly StaffAvatar?[] avatars = new StaffAvatar?[2];
    private readonly StaffAvatar.Placement?[] placements = new StaffAvatar.Placement?[2];
    private readonly StaffStatus[] statuses = { new(), new() };
    private readonly Harmony payroll = new("sms.allinone.staff");
    private StaffFunds funds = new(new ShopLedger());
    private ShopSession hostRoom;
    private SessionHost? authority;
    private SessionSnapshot? state;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private long sequence, nextPose, nextNetworkWarning;
    private readonly long[] nextSpawn = new long[2];
    private bool publishPayroll;

    public EmployeeRoster? Roster { get; private set; }

    public StaffController(Action<string> log, Func<bool>? canAct = null)
    {
        this.log = log;
        this.canAct = canAct;
        if (active != null) throw new InvalidOperationException("Staff already active.");
        try
        {
            var target = AccessTools.Method(typeof(EmployeeManager), nameof(EmployeeManager.ChargeDailyWages));
            var transition = AccessTools.Method(typeof(MoneyManager), nameof(MoneyManager.MoneyTransition));
            var request = AccessTools.Method(typeof(__Project__.Scripts.Multiplayer.NetworkMoneyManager),
                nameof(__Project__.Scripts.Multiplayer.NetworkMoneyManager.OnMoneyTransition_MasterRequest));
            if (target == null || transition == null || request == null ||
                payroll.Patch(target, postfix: Hook(nameof(OnPayroll))) == null ||
                payroll.Patch(transition, prefix: Hook(nameof(OnTransition))) == null ||
                payroll.Patch(request, prefix: Hook(nameof(OnRequest))) == null)
                throw new InvalidOperationException("Staff payroll or payment hook unavailable.");
            active = this;
        }
        catch
        {
            payroll.UnpatchSelf();
            throw;
        }
    }

    private static HarmonyMethod Hook(string method) => new(typeof(StaffController), method);

    private static void OnTransition(float __0, MoneyManager.TransitionType __1) =>
        StaffFunds.Observe(__0, __1 == MoneyManager.TransitionType.STAFF,
            __1 == MoneyManager.TransitionType.SUPPLY_COSTS);

    private static void OnRequest(float __0, MoneyManager.TransitionType __1) =>
        StaffFunds.Observe(__0, __1 == MoneyManager.TransitionType.STAFF,
            __1 == MoneyManager.TransitionType.SUPPLY_COSTS, request: true);

    public SessionHost CreateHost() => CreateHost(null);

    public SessionHost CreateHost(ShopState? saved)
    {
        Reset();
        // A Unity singleton may survive a slot change. Only the loaded snapshot
        // identifies this shop, including any interrupted payments.
        SessionHost? host = null;
        host = SessionHost.Restore(saved,
            command => authority == host ? ChangeEmployee(command) : CommandResult.Rejected);
        Roster = host.Roster;
        funds = new StaffFunds(Roster.Ledger);
        hostRoom = PhotonAuthority.Current;
        if (funds.Uncertain) log("Unconfirmed payment restored. Staff charges and purchases remain blocked.");
        return authority = host;
    }

    public void Capture(ShopState state)
    {
        if (!IsAuthority()) throw new InvalidOperationException("No local shop authority.");
        authority!.Capture(state);
    }

    // The two mod positions reference catalog models and prices, never the
    // corresponding vanilla hire slots, progress, employee IDs or payroll rows.
    internal static RestockerSO? Template(EmployeeRole role)
    {
        if (role is not (EmployeeRole.Buyer or EmployeeRole.Picker) || !IDManager.HasInstance) return null;
        var templates = IDManager.Instance.m_Restockers;
        if (templates == null || templates.Count <= (int)role) return null;
        return templates[(int)role];
    }

    public static bool TryQuote(EmployeeRole role, out long hiringCost, out long dailyWage)
    {
        hiringCost = dailyWage = 0;
        try
        {
            var item = Template(role);
            return active is { funds.Uncertain: false } && item && item!.RestockerPrefab &&
                StaffFunds.TryPrice(item.HiringCost, out hiringCost) &&
                StaffFunds.TryPrice(item.DailyWage, out dailyWage);
        }
        catch (Exception) { return false; } // Scene may still be loading.
    }

    private bool EnsureAvatar(EmployeeRole role)
    {
        int index = (int)role;
        if (avatars[index] is { Alive: true }) return true;
        var status = statuses[index];
        PreserveAndDrop(index);
        var previous = placements[index];
        var item = Template(role);
        if (!item || !item!.RestockerPrefab) return false;
        Vector3 start;
        if (previous.HasValue) start = previous.Value.Position;
        else if (authority != null)
        {
            if (!StaffNavigation.TryHome(role, item.RestockerPrefab, avatars[1 - index], out start)) return false;
        }
        else if (statuses[index].Latest is { Visible: true } pose) start = new Vector3(pose.X, pose.Y, pose.Z);
        else return false;
        var actor = new StaffAvatar(role, item.RestockerPrefab, start, authority != null, log, previous,
            avatars[1 - index]);
        // Activation can run native callbacks. Dismissal and session changes
        // replace this role's status, invalidating the in-flight repair.
        if (status != statuses[index])
        {
            actor.Dispose();
            return false;
        }
        avatars[index] = actor;
        placements[index] = actor.Current;
        status.Failed = false;
        nextSpawn[index] = 0;
        return true;
    }

    private void DropAvatar(int index)
    {
        var actor = avatars[index];
        avatars[index] = null;
        actor?.Dispose();
    }

    // The template can disappear for several retries. Keep the last valid
    // host placement until dismissal or a session change. Peers use Latest.
    private void PreserveAndDrop(int index)
    {
        try
        {
            if (avatars[index] is { } actor) placements[index] = actor.Preserve(placements[index]);
        }
        finally { DropAvatar(index); }
    }

    private void Remove(EmployeeRole role)
    {
        int index = (int)role;
        placements[index] = null;
        DropAvatar(index);
        statuses[index] = new StaffStatus();
        nextSpawn[index] = 0;
    }

    // Payroll hooks may run between a load request and the next controller update.
    private bool IsAuthority() => authority != null && (canAct?.Invoke() ?? true) && PhotonAuthority.IsLocalMaster &&
        hostRoom == PhotonAuthority.Current;

    private bool Debit(long cents) => Debit(cents, out _);

    private bool Debit(long cents, out bool insufficient)
    {
        insufficient = false;
        if (!IsAuthority() || !MoneyManager.HasInstance || funds.Uncertain) return false;
        var money = MoneyManager.Instance;
        if (!money || (!PhotonAuthority.IsOfflineRoom && !money.NetworkMoneyManager)) return false;
        if (!money.HasMoney((float)(cents / 100d)))
        {
            insufficient = true;
            return false;
        }
        var host = authority;
        try
        {
            return funds.TryDebit(cents, () => host == authority && IsAuthority() && MoneyManager.HasInstance &&
                money == MoneyManager.Instance ? money.Money : float.NaN,
                amount => money.MoneyTransition(-amount, MoneyManager.TransitionType.STAFF, true));
        }
        finally
        {
            if (funds.Uncertain) log("Unconfirmed staff debit. Further charges blocked. Reconcile the shop balance.");
        }
    }

    private CommandResult ChangeEmployee(SessionCommand command)
    {
        if (!IsAuthority()) return CommandResult.Rejected;
        var role = (EmployeeRole)command.Value;
        if (command.Action == SessionAction.Fire)
        {
            Remove(role);
            return CommandResult.Applied;
        }
        bool SameTerms() => TryQuote(role, out long fee, out long wage) &&
            fee == command.HiringCost && wage == command.DailyWage;
        var failure = CommandResult.StaffUnavailable;
        bool Charge()
        {
            // Creating a model can run native callbacks. Check again at the
            // payment boundary and debit only the amount the player confirmed.
            if (!SameTerms()) { failure = CommandResult.TermsChanged; return false; }
            if (Debit(command.HiringCost, out bool insufficient)) return true;
            failure = insufficient ? CommandResult.InsufficientFunds : CommandResult.Rejected;
            return false;
        }
        try
        {
            if (!SameTerms()) return CommandResult.TermsChanged;
            return funds.TryHire(() => EnsureAvatar(role), Charge, () => Remove(role))
                ? CommandResult.Applied : failure;
        }
        catch (Exception error)
        {
            log($"Staff hire failed ({error.GetType().Name}).");
            return CommandResult.Rejected;
        }
    }

    // A hired employee still earns wages while the model is unavailable.
    private static bool TryDailyWage(EmployeeRole role, out long wage)
    {
        wage = 0;
        try
        {
            var item = Template(role);
            return item && StaffFunds.TryPrice(item!.DailyWage, out wage);
        }
        catch (Exception) { return false; } // A missing catalog entry must not skip the other role.
    }

    private static void OnPayroll(EmployeeManager __instance)
    {
        var controller = active;
        if (controller?.authority == null) return;
        try
        {
            if (!controller.IsAuthority() || !EmployeeManager.HasInstance || EmployeeManager.Instance != __instance ||
                !DayCycleManager.HasInstance) return;
            int period = DayCycleManager.Instance.CurrentDay;
            if (period < 0) return;
            foreach (var role in Roles)
            {
                if (!controller.Roster!.IsHired(role) || !TryDailyWage(role, out long wage)) continue;
                if (controller.authority.TryPay(role, period, wage, controller.Debit))
                    controller.publishPayroll = true;
            }
        }
        catch (Exception error)
        {
            controller.log($"Staff payroll unavailable ({error.GetType().Name}).");
        }
    }

    private StaffAvatar? Actor(EmployeeRole role) =>
        Roster?.IsHired(role) == true && avatars[(int)role] is { Alive: true } actor ? actor : null;

    public bool MoveTo(EmployeeRole role, Vector3 position) => Actor(role)?.MoveTo(position) == true;
    public static Vector3? PickerHands => active?.Actor(EmployeeRole.Picker)?.CarryPoint;
    public static bool IsBlocked(EmployeeRole role) => active?.Actor(role)?.IsBlocked == true;
    public void Work(EmployeeRole role, bool carrying) => Actor(role)?.Work(carrying);
    public void Stop(EmployeeRole role) => Actor(role)?.Stop();

    public void SetActivity(EmployeeRole role, string status)
    {
        if (Roster?.IsHired(role) == true) statuses[(int)role].Set(status);
    }

    public static string? Activity(EmployeeRole role) =>
        active?.statuses[(int)role].Description(active.avatars[(int)role]?.Obstacle);

    public void Apply(SessionSnapshot snapshot)
    {
        if (state is { } previous && previous.SessionId != snapshot.SessionId)
            foreach (var role in Roles) Remove(role);
        state = snapshot;
        if (!snapshot.Roster.BuyerHired) Remove(EmployeeRole.Buyer);
        if (!snapshot.Roster.PickerHired) Remove(EmployeeRole.Picker);
    }

    public void Update(SessionHost? host, Action publish)
    {
        if (state == null || host != authority) return;
        if (publishPayroll || (host != null && state.Value.PaymentBlocked != host.Roster.Ledger.PaymentBlocked))
        {
            publish();
            publishPayroll = false;
        }
        if (state is not SessionSnapshot snapshot) return;
        if (host == null && client == null && !PhotonAuthority.IsOfflineRoom &&
            PhotonNetwork.NetworkingClient is { } network)
        {
            client = network;
            handler = new Action<EventData>(OnPose);
            client.add_EventReceived(handler);
        }
        long now = Environment.TickCount64;
        bool send = host != null && now >= nextPose && !PhotonAuthority.IsOfflineRoom && IsAuthority();
        foreach (var role in Roles)
        {
            if (!(role == EmployeeRole.Buyer ? snapshot.Roster.BuyerHired : snapshot.Roster.PickerHired)) continue;
            int index = (int)role;
            var status = statuses[index];
            if (host == null && status.Latest is not { Visible: true })
            {
                DropAvatar(index);
                continue;
            }
            try
            {
                if (now >= nextSpawn[index])
                {
                    bool ready = EnsureAvatar(role);
                    if (status != statuses[index]) return;
                    if (!ready) Unavailable(role, now, "model or spawn point");
                    else
                    {
                        var actor = avatars[index]!;
                        actor.Update(status.Latest, Activity(role), avatars[1 - index]);
                        placements[index] = actor.Current ?? placements[index];
                    }
                }
            }
            catch (Exception error)
            {
                if (status != statuses[index]) return;
                Unavailable(role, now, error.GetType().Name);
            }
            if (!send || !IsAuthority()) continue;
            try
            {
                long serial = ++sequence;
                var pose = avatars[index]?.Read(serial, Activity(role)) ??
                    new StaffPose(role, serial, 0, 0, 0, 0, 0, false, 0, null, false);
                var data = new Il2CppStructArray<byte>(pose.Encode(snapshot.SessionId, snapshot.Version));
                if (!PhotonNetwork.RaiseEvent(PoseEvent, data.Cast<Il2CppSystem.Object>(),
                    new RaiseEventOptions { Receivers = ReceiverGroup.Others }, SendOptions.SendUnreliable))
                    PoseWarning(now, "not queued");
            }
            catch (Exception error)
            {
                PoseWarning(now, error.GetType().Name);
            }
        }
        if (send) nextPose = now + 100;
    }

    private void Unavailable(EmployeeRole role, long now, string detail)
    {
        int index = (int)role;
        var status = statuses[index];
        if (!status.Failed) log($"Staff {role} unavailable ({detail}). Retrying.");
        status.Failed = true;
        nextSpawn[index] = now + 2000;
        PreserveAndDrop(index);
    }

    private void PoseWarning(long now, string detail)
    {
        if (now >= nextNetworkWarning)
        {
            nextNetworkWarning = now + 30000;
            log($"Staff pose unavailable ({detail}).");
        }
    }

    private void OnPose(EventData message)
    {
        if (message.Code != PoseEvent || authority != null || state is not SessionSnapshot snapshot) return;
        try
        {
            if (message.Sender <= 0 || message.Sender != PhotonNetwork.MasterClient?.ActorNumber ||
                PhotonNetwork.CurrentRoom?.GetPlayer(message.Sender, false) is not { IsInactive: false }) return;
            var data = message.CustomData?.TryCast<Il2CppStructArray<byte>>();
            if (data is { Length: StaffPose.Size } &&
                StaffPose.TryRead(data.AsSpan().ToArray(), snapshot.SessionId, snapshot.Version, out var pose) &&
                (pose.Role == EmployeeRole.Buyer ? snapshot.Roster.BuyerHired : snapshot.Roster.PickerHired))
                statuses[(int)pose.Role].Receive(pose);
        }
        catch (Exception error)
        {
            log($"Ignored staff pose ({error.GetType().Name}).");
        }
    }

    public void Reset()
    {
        state = null;
        authority = null;
        hostRoom = default;
        Roster = null;
        funds = new StaffFunds(new ShopLedger());
        publishPayroll = false;
        sequence = nextPose = nextNetworkWarning = 0;
        if (client != null && handler != null) client.remove_EventReceived(handler);
        client = null;
        handler = null;
        foreach (var role in Roles) Remove(role);
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        try { Reset(); }
        finally { payroll.UnpatchSelf(); }
    }
}
