extern alias unity;

using System;
using System.Reflection;
using System.Threading;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using SupermarketSimulator.Courier;
using unity::UnityEngine;
using unity::UnityEngine.AI;

internal static class RouteRecoveryTests
{
    private static void Check(bool ok,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? why = null)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    public static void Run()
    {
        foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
        {
            using var shop = new PlayerContext();
            shop.Bind((Action<int>)RunShop)((int)role);
        }
    }

    private static void RunShop(int index)
    {
        var role = (EmployeeRole)index;
        var money = MoneyManager.Instance;
        PhotonAuthority.NativeGeneration = () => 1;
        using var staff = new StaffController(_ => { });
        var host = staff.CreateHost(new ShopState { Roster = new(index == 0, index == 1, null, null) });
        var initial = host.Snapshot();
        void Publish() => staff.Apply(host.Snapshot());
        void Tick() => staff.Update(host, Publish);
        Publish();
        Tick();
        var worker = AvatarFixture.Root(role);
        var oldHome = worker.transform.position;
        var lost = new Vector3(77, 0, 13);
        NavMesh.Partial = true;
        Check(!staff.MoveTo(role, new(8, 0, 0)) && StaffController.IsBlocked(role));
        Tick();
        Check(worker == AvatarFixture.Root(role) && worker.transform.position == oldHome);
        NavMesh.Partial = false;
        worker.transform.SetPositionAndRotation(lost, new(78));
        Check(staff.MoveTo(role, lost));
        staff.SetActivity(role, "Иду к полке");
        staff.Work(role, true);
        Tick();

        // A rebuilt NavMesh can still sample a point where the activated
        // agent cannot bind. The original location never comes back.
        var template = IDManager.Instance.m_Restockers[index].RestockerPrefab;
        Check(StaffNavigation.TryHome(role, template, null, out var home) && home == oldHome);
        int samples = NavMesh.Samples;
        worker.Agent.isOnNavMesh = false;
        int attempts = 0, peak = 0;
        GameObject.OnSpawn = () =>
        {
            var root = GameObject.Roots[^1];
            peak = Math.Max(peak, AvatarFixture.Live);
            ++attempts;
            root.Agent.isOnNavMesh = root.transform.position.x < 70;
        };
        Tick();
        Check(worker.Destroyed && AvatarFixture.Live == 1 && NavMesh.Samples > samples);
        var replacement = AvatarFixture.Root(role);
        for (int i = 0; i < 4; ++i) Tick();
        Check(peak == 1 && attempts == 2 && replacement == AvatarFixture.Root(role) &&
            replacement.transform.position == home && replacement.transform.rotation.Yaw == 78 &&
            !replacement.Agent.hasPath && replacement.GetComponent<Animator>() is { carrying: true, work: 0 } &&
            StaffController.Activity(role) == "Иду к полке" && host.Snapshot().Equals(initial) && money.Transitions == 0);
        Console.WriteLine($"PASS {role} permanently lost P, safe Q in first update, one body, pose, job, no replay or debit");

        // Rebuilding the original idle post must not pick that same rejected
        // post again, nor a second spot occupied by a player.
        staff.Stop(role);
        Tick();
        var player = new Fixture();
        player.transform.position = home * -1;
        PlayerManager.Instance.PlayerInstances.Add(player);
        GameObject.OnSpawn = () =>
        {
            var root = GameObject.Roots[^1];
            root.Agent.isOnNavMesh = Vector3.Distance(root.transform.position, home) > .05f;
        };
        replacement.Agent.isOnNavMesh = false;
        Tick();
        var idle = AvatarFixture.Root(role);
        var safe = idle.transform.position;
        Check(AvatarFixture.Live == 1 && safe != home && Vector3.Distance(safe, player.transform.position) >= .95f &&
            !idle.Agent.hasPath && !idle.GetComponent<Animator>().carrying);
        var next = new Vector3(8, 0, 0);
        Check(!staff.MoveTo(role, next) && idle.Agent.hasPath && idle.Agent.target == next);
        idle.transform.position = next;
        Check(staff.MoveTo(role, next));
        staff.Work(role, true);
        Tick();
        Check(idle.GetComponent<Animator>().work == 1);
        staff.Stop(role);
        Time.time += 2;
        Tick();
        Check(idle.Agent.hasPath && idle.Agent.target == safe);
        Console.WriteLine($"PASS {role} lost idle post, player clearance, new route and gesture, return to replacement home");

        // Five failed recovery cycles, then only an alternative becomes
        // reachable. Skip the delay between attempts, not the retry gate.
        var retries = (long[])typeof(StaffController).GetField("nextSpawn",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(staff)!;
        idle.transform.SetPositionAndRotation(lost, new(90));
        Check(staff.MoveTo(role, lost));
        Tick();
        staff.Work(role, true); // Lost between a gameplay command and the next model tick.
        idle.Agent.isOnNavMesh = false;
        GameObject.OnSpawn = () =>
        {
            var root = GameObject.Roots[^1];
            root.Agent.isOnNavMesh = root.transform.position.x < 70;
        };
        NavMesh.Partial = true;
        for (int i = 0; i < 5; ++i)
        {
            retries[index] = 0;
            long before = Environment.TickCount64;
            Tick();
            Check(AvatarFixture.Live == 0 && StaffController.Activity(role) == StaffStatus.Missing &&
                host.Snapshot().Equals(initial) && !staff.MoveTo(role, lost) && retries[index] >= before + 2000);
        }
        NavMesh.Partial = false;
        Tick();
        Check(AvatarFixture.Live == 0 && money.Transitions == 0);
        EmployeeManager.Instance.ChargeDailyWages();
        EmployeeManager.Instance.ChargeDailyWages();
        long due = retries[index];
        Check(SpinWait.SpinUntil(() => { Tick(); return AvatarFixture.Live == 1; }, 5000) &&
            Environment.TickCount64 >= due);
        var resumed = AvatarFixture.Root(role);
        Check(AvatarFixture.Live == 1 && resumed.transform.position.x < 70 && resumed.transform.rotation.Yaw == 90 &&
            resumed.GetComponent<Animator>() is { carrying: true, work: 0 } && StaffController.Activity(role) == "Иду к полке");
        EmployeeManager.Instance.ChargeDailyWages();
        Check(money.Money == 975 && money.Transitions == 1);

        resumed.transform.position = lost;
        Tick();
        resumed.Agent.isOnNavMesh = false;
        NavMesh.Available = false;
        Tick();
        Check(AvatarFixture.Live == 0 && StaffController.Activity(role) == StaffStatus.Missing);
        var state = host.Snapshot();
        Check(host.Apply(1, new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), SessionAction.Fire, index))
            == CommandResult.Applied);
        Publish();
        NavMesh.Available = true;
        GameObject.OnSpawn = null;
        DayCycleManager.Instance.CurrentDay++;
        Tick();
        EmployeeManager.Instance.ChargeDailyWages();
        Check(!host.Roster.IsHired(role) && AvatarFixture.Live == 0 && StaffController.Activity(role) == null &&
            money.Money == 975 && money.Transitions == 1);
        Console.WriteLine($"PASS {role} five blocked retries, resume carrying, wage once, dismissal cancels retry and payroll");

        // The workstation can remain where it was while furniture removes
        // its preferred side. An idle update must not route back to that side.
        var station = new Transform { position = new(20, 0, 1) };
        if (role == EmployeeRole.Buyer)
            CartManager.Instance.MarketShoppingCart = new() { m_computerRef = new() { m_PlayerPosition = station } };
        else CourierBagDropArea.s_Areas.Add(new() { m_Slots = [station] });
        host = staff.CreateHost(new ShopState { Roster = initial.Roster });
        Publish();
        Tick();
        var first = AvatarFixture.Root(role);
        var side = first.transform.position;
        float yaw = first.transform.rotation.Yaw;
        first.Agent.isOnNavMesh = false;
        GameObject.OnSpawn = () =>
        {
            var root = GameObject.Roots[^1];
            root.Agent.isOnNavMesh = root.transform.position.x < station.position.x &&
                root.transform.position.z < station.position.z - .2f;
        };
        Tick();
        var alternate = AvatarFixture.Root(role);
        Check(side.x > station.position.x && alternate.transform.position.x < station.position.x &&
            !alternate.Agent.hasPath && alternate.transform.rotation.Yaw == yaw);
        Time.time += 3;
        Tick();
        Check(!alternate.Agent.hasPath);

        // Activation can run a native callback before the new model is
        // committed. A cancellation there must also win over this repair.
        alternate.Agent.isOnNavMesh = false;
        var dismissal = CommandResult.Rejected;
        GameObject.OnSpawn = () =>
        {
            var root = GameObject.Roots[^1];
            root.Agent.isOnNavMesh = root.transform.position != alternate.transform.position;
            if (!root.Agent.isOnNavMesh) return;
            var current = host.Snapshot();
            dismissal = host.Apply(1, new SessionCommand(current.SessionId, current.Version, Guid.NewGuid(),
                SessionAction.Fire, index));
            Publish();
        };
        Tick();
        GameObject.OnSpawn = null;
        Check(dismissal == CommandResult.Applied && !host.Roster.IsHired(role) && AvatarFixture.Live == 0 &&
            StaffController.Activity(role) == null && money.Transitions == 1);
        Console.WriteLine($"PASS {role} idle workstation recovery, dismissal during activation wins");
    }
}
