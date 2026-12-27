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
using unity::UnityEngine.AI;

namespace AllInOne.Mod.Staff;

internal sealed class StaffController : IDisposable
{
    private const byte PoseEvent = 176;
    private static readonly EmployeeRole[] Roles = { EmployeeRole.Buyer, EmployeeRole.Picker };
    private static StaffController? active;
    private readonly Action<string> log;
    private readonly Func<bool>? canAct;
    private readonly StaffAvatar?[] avatars = new StaffAvatar?[2];
    private readonly Harmony payroll = new("sms.allinone.staff");
    private StaffFunds funds = new(new ShopLedger());
    private IntPtr? hostRoom;
    private SessionHost? authority;
    private SessionSnapshot? state;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private long sequence, nextPose, nextSpawn;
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
            (role, hire) => authority == host && ChangeEmployee(role, hire));
        Roster = host.Roster;
        funds = new StaffFunds(Roster.Ledger);
        hostRoom = PhotonNetwork.CurrentRoom?.Pointer;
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
    private static RestockerSO? Template(EmployeeRole role)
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
        Remove(role);
        if (!EmployeeManager.HasInstance) return false;
        var item = Template(role);
        var spawn = EmployeeManager.Instance.m_RestockerSpawnPositions;
        if (!item || !item!.RestockerPrefab || spawn == null || spawn.Length <= index || !spawn[index])
            return false;
        var start = spawn[index].position;
        if (authority != null)
        {
            if (!NavMesh.SamplePosition(start, out var hit, 3, -1)) return false;
            start = hit.position;
        }
        avatars[index] = new StaffAvatar(role, item.RestockerPrefab, start, authority != null);
        return true;
    }

    private void Remove(EmployeeRole role)
    {
        avatars[(int)role]?.Dispose();
        avatars[(int)role] = null;
    }

    // Payroll hooks may run between a load request and the next controller update.
    private bool IsAuthority() => authority != null && (canAct?.Invoke() ?? true) && PhotonAuthority.IsLocalMaster &&
        hostRoom == PhotonNetwork.CurrentRoom?.Pointer;

    private bool Debit(long cents)
    {
        if (!IsAuthority() || !MoneyManager.HasInstance || funds.Uncertain) return false;
        var money = MoneyManager.Instance;
        if (!money || (!PhotonAuthority.IsOfflineRoom && !money.NetworkMoneyManager) ||
            !money.HasMoney((float)(cents / 100d))) return false;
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

    private bool ChangeEmployee(EmployeeRole role, bool hire)
    {
        if (!IsAuthority()) return false;
        if (!hire)
        {
            Remove(role);
            return true;
        }
        try
        {
            return TryQuote(role, out long fee, out _) &&
                funds.TryHire(() => EnsureAvatar(role), () => Debit(fee), () => Remove(role));
        }
        catch (Exception error)
        {
            log($"Staff hire failed ({error.GetType().Name}).");
            return false;
        }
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
                if (!controller.Roster!.IsHired(role) || !TryQuote(role, out _, out long wage)) continue;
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
    public void Work(EmployeeRole role, bool carrying) => Actor(role)?.Work(carrying);
    public void Stop(EmployeeRole role) => Actor(role)?.Stop();

    public void Apply(SessionSnapshot snapshot)
    {
        state = snapshot;
        if (!snapshot.Roster.BuyerHired) Remove(EmployeeRole.Buyer);
        if (!snapshot.Roster.PickerHired) Remove(EmployeeRole.Picker);
        nextSpawn = 0;
    }

    public void Update(SessionHost? host, Action publish)
    {
        if (state == null || host != authority) return;
        if (publishPayroll)
        {
            publish();
            publishPayroll = false;
        }
        if (state is not SessionSnapshot snapshot) return;
        if (host == null && client == null && !PhotonAuthority.IsOfflineRoom)
        {
            client = PhotonNetwork.NetworkingClient;
            handler = new Action<EventData>(OnPose);
            client.add_EventReceived(handler);
        }
        long now = Environment.TickCount64;
        bool send = host != null && now >= nextPose && !PhotonAuthority.IsOfflineRoom && IsAuthority();
        foreach (var role in Roles)
        {
            if (!(role == EmployeeRole.Buyer ? snapshot.Roster.BuyerHired : snapshot.Roster.PickerHired)) continue;
            var actor = avatars[(int)role];
            if (actor is not { Alive: true })
            {
                if (now < nextSpawn) continue;
                try
                {
                    if (!EnsureAvatar(role)) continue;
                    actor = avatars[(int)role]!;
                }
                catch (Exception error)
                {
                    log($"Staff model unavailable ({error.GetType().Name}).");
                    continue;
                }
            }
            actor.Update();
            if (!send) continue;
            var pose = actor.Read(++sequence);
            var data = new Il2CppStructArray<byte>(pose.Encode(snapshot.SessionId, snapshot.Version));
            PhotonNetwork.RaiseEvent(PoseEvent, data.Cast<Il2CppSystem.Object>(),
                new RaiseEventOptions { Receivers = ReceiverGroup.Others }, SendOptions.SendUnreliable);
        }
        if (now >= nextSpawn) nextSpawn = now + 2000;
        if (send) nextPose = now + 100;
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
                StaffPose.TryRead(data.AsSpan().ToArray(), snapshot.SessionId, snapshot.Version, out var pose))
                avatars[(int)pose.Role]?.Receive(pose);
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
        hostRoom = null;
        Roster = null;
        funds = new StaffFunds(new ShopLedger());
        publishPayroll = false;
        sequence = nextPose = nextSpawn = 0;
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
