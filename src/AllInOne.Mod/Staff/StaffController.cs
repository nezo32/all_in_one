extern alias unity;

using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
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
    private readonly StaffAvatar?[] avatars = new StaffAvatar?[2];
    private readonly Harmony payroll = new("sms.allinone.staff");
    private readonly StaffFunds funds = new();
    private SessionHost? authority;
    private SessionSnapshot? state;
    private LoadBalancingClient? client;
    private Il2CppSystem.Action<EventData>? handler;
    private long sequence, nextPose, nextSpawn;
    private bool publishPayroll;

    public EmployeeRoster? Roster { get; private set; }

    public StaffController(Action<string> log)
    {
        this.log = log;
        if (active != null) throw new InvalidOperationException("Staff already active.");
        var target = AccessTools.Method(typeof(EmployeeManager), nameof(EmployeeManager.ChargeDailyWages));
        if (target == null || payroll.Patch(target,
                postfix: new HarmonyMethod(typeof(StaffController), nameof(OnPayroll))) == null)
            throw new InvalidOperationException("Staff payroll hook unavailable.");
        active = this;
    }

    public SessionHost CreateHost()
    {
        Reset();
        var roster = Roster = new EmployeeRoster();
        return authority = new SessionHost(roster,
            (role, hire) => Roster == roster && ChangeEmployee(role, hire));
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

    private static bool IsAuthority() => PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient &&
        PhotonNetwork.LocalPlayer?.ActorNumber is > 0 &&
        PhotonNetwork.LocalPlayer.ActorNumber == PhotonNetwork.MasterClient?.ActorNumber;

    private bool Debit(long cents)
    {
        if (!IsAuthority() || !MoneyManager.HasInstance || funds.Uncertain) return false;
        var money = MoneyManager.Instance;
        if (!money || (!PhotonNetwork.OfflineMode && !money.NetworkMoneyManager) ||
            !money.HasMoney((float)(cents / 100d))) return false;
        try
        {
            return funds.TryDebit(cents, () => money.Money,
                amount => money.MoneyTransition(-amount, MoneyManager.TransitionType.STAFF, true));
        }
        finally
        {
            if (funds.Uncertain) log("Unconfirmed staff debit. Further charges blocked. Reconcile the shop balance.");
        }
    }

    private bool ChangeEmployee(EmployeeRole role, bool hire)
    {
        if (authority == null || !IsAuthority()) return false;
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
            if (!IsAuthority() || !EmployeeManager.HasInstance || EmployeeManager.Instance != __instance ||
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
        if (host == null && client == null)
        {
            client = PhotonNetwork.NetworkingClient;
            handler = new Action<EventData>(OnPose);
            client.add_EventReceived(handler);
        }
        long now = Environment.TickCount64;
        bool send = host != null && now >= nextPose && !PhotonNetwork.OfflineMode && IsAuthority();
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
        Roster = null;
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
