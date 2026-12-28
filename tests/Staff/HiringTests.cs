extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;
using Photon.Pun;
using Photon.Realtime;
using unity::UnityEngine.AI;

internal static class HiringTests
{
    internal sealed class Node(int actor, Func<SessionHost> create) : SessionChannel(create, () => default, () => 0)
    {
        private readonly Queue<byte[]> sent = new();
        protected override bool IsMember(int id) => id is 1 or 2;
        protected override bool Send(int target, byte[] packet) { sent.Enqueue(packet); return true; }
        public void Join() => Enter(actor, 1);
        public void Exit() => Leave();
        public byte[][] Drain()
        {
            var packets = sent.ToArray();
            sent.Clear();
            return packets;
        }
        public void Process(int sender, byte[][] packets)
        {
            foreach (var packet in packets) Receive(sender, packet);
            Tick();
        }
        public void Deliver(Node target) => target.Process(actor, Drain());
        public SessionSnapshot State => Current!.Value;
    }

    private static void Check(bool pass, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(pass))] string? why = null)
    {
        if (!pass) throw new Exception(why);
    }

    public static void Run()
    {
        PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = true;
        PhotonNetwork.OfflineMode = false;
        PhotonNetwork.LocalPlayer = PhotonNetwork.MasterClient = new Player(1);
        PhotonNetwork.NetworkingClient = new LoadBalancingClient(1);
        PhotonNetwork.CurrentRoom = new Room(1);
        using var staff = new StaffController(_ => { });
        var host = new Node(1, staff.CreateHost);
        var peer = new Node(2, () => throw new Exception());
        host.Changed += staff.Apply;
        host.Join();
        peer.Join();
        void Deliver() { peer.Deliver(host); host.Deliver(peer); }
        Deliver();
        static Quote? Catalog(EmployeeRole role) =>
            StaffController.TryQuote(role, out long cost, out long wage) ? new Quote(cost, wage) : null;
        var clientPrice = new Quote(10000, 2500);
        using var owner = new ShopEditor(host, Catalog);
        using var client = new ShopEditor(peer, _ => clientPrice);
        const EmployeeRole buyer = EmployeeRole.Buyer, picker = EmployeeRole.Picker;
        var template = IDManager.Instance.m_Restockers[0];
        var money = MoneyManager.Instance;
        void Submit(ShopEditor editor, EmployeeRole role)
        {
            editor.Confirm(role);
            Check(editor.Submit(host.State.Version));
        }
        void Unchanged()
        {
            Check(money.Transitions == 0 && AvatarFixture.Live == 0 && !host.State.Roster.BuyerHired &&
                host.State.Equals(peer.State) && !host.State.PaymentBlocked && host.State.Version == 0);
        }

        Submit(owner, buyer);
        template.HiringCost = 300;
        template.DailyWage = 90;
        Deliver();
        EmployeeManager.Instance.ChargeDailyWages();
        Check(owner.HiringStatus.Contains("ставка") && money.Money == 1000);
        Unchanged();
        template.HiringCost = 100;
        Submit(client, buyer);
        Deliver();
        Check(client.HiringStatus.Contains("ставка"));
        Unchanged();
        template.DailyWage = 25;
        template.HiringCost = 300;
        Submit(client, buyer);
        Deliver();
        Check(client.HiringStatus.Contains("Цена"));
        Unchanged();
        template.HiringCost = 100;
        AvatarFixture.OnSpawn = () => template.DailyWage = 90;
        Submit(client, buyer);
        Deliver();
        AvatarFixture.OnSpawn = null;
        Check(client.HiringStatus.Contains("ставка"));
        Unchanged();
        template.DailyWage = 25;
        NavMesh.Available = false;
        Submit(client, buyer);
        Deliver();
        NavMesh.Available = true;
        Check(client.HiringStatus.Contains("разместить"));
        Unchanged();
        var skin = template.RestockerPrefab.gameObject
            .GetComponentInChildren<unity::UnityEngine.SkinnedMeshRenderer>(true);
        var mesh = skin.sharedMesh;
        skin.sharedMesh = null!;
        Submit(client, buyer);
        Deliver();
        skin.sharedMesh = mesh;
        Unchanged();
        money.Money = 99.99f;
        Submit(client, buyer);
        Deliver();
        Check(client.HiringStatus.Contains("недостаточно"));
        Unchanged();
        Console.WriteLine("PASS owner and peer price/wage mismatch, change during spawn, placement, missing mesh and funds");

        money.Money = 1000;
        Submit(client, picker);
        Deliver();
        Check(money.Money == 900 && money.Transitions == 1 && AvatarFixture.Live == 1);
        money.Deferred = true;
        Submit(client, buyer);
        Deliver();
        Check(host.State.Equals(peer.State) && peer.State.PaymentBlocked && peer.State.Version == 2 &&
            !peer.State.Roster.BuyerHired && peer.State.Roster.PickerHired && AvatarFixture.Live == 1);
        Check(money.Money == 900 && money.Pending == -100 && money.Transitions == 2 &&
            money.NetworkMoneyManager.Requests == 1);
        money.Finish();
        foreach (var editor in new[] { owner, client })
        {
            editor.Cancel();
            editor.Confirm(buyer);
            Check(editor.Confirming == null && !editor.Submit(2) && editor.HiringStatus.Contains("не подтверждён") &&
                editor.HiringStatus.Contains("штат") && editor.HiringStatus.Contains("баланс"));
            Check(!HiringRow.For(buyer, peer.State, editor.Price(buyer), editor.Busy).Enabled);
            Check(HiringRow.For(picker, peer.State, editor.Price(picker), editor.Busy).Enabled);
        }
        client.Refresh();
        Deliver();
        Check(client.HiringStatus.Contains("не подтверждён"));
        Submit(client, picker);
        Deliver();
        Check(!peer.State.Roster.PickerHired && AvatarFixture.Live == 0 && client.HiringStatus.Contains("не подтверждён"));
        var saved = new ShopState();
        staff.Capture(saved);
        var restored = staff.CreateHost(saved);
        var state = restored.Snapshot();
        Check(saved.Uncertain && state.PaymentBlocked);
        var retry = new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(), SessionAction.Hire,
            (long)buyer, 10000, 2500);
        Check(restored.Apply(2, retry) == CommandResult.PaymentBlocked);
        Check(restored.Apply(2, retry) == CommandResult.Duplicate);
        Check(money.Money == 800 && money.Transitions == 2 && money.NetworkMoneyManager.Requests == 1);
        Console.WriteLine("PASS deferred debit, shared hiring warning, no retry after refresh or reload, dismissal available");

        // A payroll hook has no command receipt. Both players still need the block before the next hire.
        var wages = new Node(1, () => staff.CreateHost(new ShopState { Roster = new(true, false, null, null) }));
        var worker = new Node(2, () => throw new Exception());
        wages.Changed += staff.Apply;
        wages.Join();
        worker.Join();
        worker.Deliver(wages);
        wages.Deliver(worker);
        using var coworker = new ShopEditor(worker, _ => clientPrice);
        coworker.Confirm(picker);
        Check(coworker.Confirming == picker);
        EmployeeManager.Instance.ChargeDailyWages();
        staff.Update(wages.Host, wages.Publish);
        wages.Deliver(worker);
        Check(wages.State.Equals(worker.State) && worker.State.PaymentBlocked && worker.State.Version == 1 &&
            worker.State.Roster.BuyerPaidPeriod == null && coworker.Confirming == null &&
            coworker.HiringStatus.Contains("не подтверждён"));
        money.Finish();
        EmployeeManager.Instance.ChargeDailyWages();
        Check(money.Money == 775 && money.Transitions == 3 && money.NetworkMoneyManager.Requests == 2);
        Console.WriteLine("PASS deferred payroll publishes a block, cancels peer hire and cannot charge twice");

        money.Deferred = false;
        PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = false;
        PhotonNetwork.CurrentRoom = null;
        PhotonNetwork.LocalPlayer = PhotonNetwork.MasterClient = null;
        PhotonNetwork.Sent.Clear();
        long generation = 1;
        PhotonAuthority.NativeGeneration = () => generation;
        var local = staff.CreateHost();
        var solo = local.Snapshot();
        var hire = new SessionCommand(solo.SessionId, solo.Version, Guid.NewGuid(),
            SessionAction.Hire, (long)buyer, 10000, 2500);
        Check(local.Apply(1, hire) == CommandResult.Applied && local.Apply(1, hire) == CommandResult.Duplicate);
        staff.Apply(local.Snapshot());
        staff.Update(local, () => { });
        Check(money.Transitions == 4 && money.Money == 675 && AvatarFixture.Live == 1 &&
            PhotonNetwork.Sent.Count == 0 && PhotonNetwork.NetworkingClient.Handlers.Count == 0);
        ++generation;
        EmployeeManager.Instance.ChargeDailyWages();
        Check(money.Transitions == 4 && money.Money == 675 && money.NetworkMoneyManager.Requests == 2);
        Console.WriteLine("PASS native hiring once without poses, payroll cannot cross local loads");
        PayrollWithoutPrefab(staff);
        PhotonAuthority.NativeGeneration = null;
    }

    private static void PayrollWithoutPrefab(StaffController staff)
    {
        var host = staff.CreateHost();
        var money = MoneyManager.Instance;
        int before = money.Transitions;
        float balance = money.Money;
        CommandResult Hire(EmployeeRole role)
        {
            var state = host.Snapshot();
            return host.Apply(1, new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(),
                SessionAction.Hire, (long)role, 10000, 2500));
        }
        var buyer = IDManager.Instance.m_Restockers[(int)EmployeeRole.Buyer];
        var picker = IDManager.Instance.m_Restockers[(int)EmployeeRole.Picker];
        buyer.RestockerPrefab.Destroyed = true;
        Check(!StaffController.TryQuote(EmployeeRole.Buyer, out _, out _) &&
            Hire(EmployeeRole.Buyer) == CommandResult.TermsChanged && money.Transitions == before);
        buyer.RestockerPrefab.Destroyed = false;
        Check(Hire(EmployeeRole.Buyer) == CommandResult.Applied && Hire(EmployeeRole.Picker) == CommandResult.Applied);
        Check(money.Transitions == before + 2 && money.Money == balance - 200);

        buyer.RestockerPrefab.Destroyed = picker.RestockerPrefab.Destroyed = true;
        buyer.Destroyed = true;
        picker.DailyWage = float.NaN;
        EmployeeManager.Instance.ChargeDailyWages();
        var roster = host.Snapshot().Roster;
        Check(money.Transitions == before + 2 && money.Money == balance - 200 &&
            roster.BuyerHired && roster.PickerHired && roster.BuyerPaidPeriod == null && roster.PickerPaidPeriod == null);

        buyer.Destroyed = false;
        EmployeeManager.Instance.ChargeDailyWages();
        roster = host.Snapshot().Roster;
        Check(money.Transitions == before + 3 && money.Money == balance - 225 &&
            roster.BuyerPaidPeriod == 7 && roster.PickerPaidPeriod == null);
        picker.HiringCost = float.NaN;
        picker.DailyWage = 31;
        EmployeeManager.Instance.ChargeDailyWages();
        roster = host.Snapshot().Roster;
        Check(money.Transitions == before + 4 && money.Money == balance - 256 &&
            roster.BuyerPaidPeriod == 7 && roster.PickerPaidPeriod == 7);

        var saved = new ShopState();
        staff.Capture(saved);
        buyer.RestockerPrefab.Destroyed = picker.RestockerPrefab.Destroyed = false;
        picker.HiringCost = 100;
        picker.DailyWage = 25;
        var restored = staff.CreateHost(saved);
        EmployeeManager.Instance.ChargeDailyWages();
        Check(restored.Snapshot().Roster.Equals(roster) && money.Transitions == before + 4 && money.Money == balance - 256);
        Console.WriteLine("PASS payroll without prefabs, missing template, invalid wage, repeat event and reload");
    }
}
