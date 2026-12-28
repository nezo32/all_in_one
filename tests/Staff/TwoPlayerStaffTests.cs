extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using unity::UnityEngine;
using unity::UnityEngine.AI;
using Exchange = System.Func<byte[][], byte[][]>;
using PoseFrame = (byte Code, byte[] Payload)[];

internal static class TwoPlayerStaffTests
{
    private const EmployeeRole Buyer = EmployeeRole.Buyer, Picker = EmployeeRole.Picker;

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? why = null)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    public static void Run()
    {
        using var host = new PlayerContext();
        host.Bind((Action)RunHost)();
    }

    private static void CheckBodies()
    {
        Check(AvatarFixture.Live == 2);
        foreach (var role in new[] { Buyer, Picker })
        {
            var template = IDManager.Instance.m_Restockers[(int)role].RestockerPrefab;
            var expected = template.gameObject.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var skin = AvatarFixture.Root(role).GetComponentInChildren<SkinnedMeshRenderer>(true);
            Check(skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeInHierarchy && skin.sharedMesh &&
                skin.sharedMesh == expected.sharedMesh && skin.bones.Length == expected.bones.Length);
        }
    }

    private static HiringTests.Node Connect(int actor, StaffController staff)
    {
        PhotonNetwork.InRoom = true;
        PhotonNetwork.IsMasterClient = actor == 1;
        var room = PhotonNetwork.CurrentRoom = new Room(1);
        PhotonNetwork.MasterClient = room.Players[1] = new Player(1);
        room.Players[2] = new Player(2);
        PhotonNetwork.LocalPlayer = room.Players[actor];
        PhotonNetwork.NetworkingClient = new LoadBalancingClient(actor);
        var channel = new HiringTests.Node(actor, staff.CreateHost);
        channel.Changed += staff.Apply;
        channel.Reset += staff.Reset;
        channel.Join();
        return channel;
    }

    private static void RunHost()
    {
        var warnings = new List<string>();
        using var staff = new StaffController(warnings.Add);
        var host = Connect(1, staff);
        var money = MoneyManager.Instance;
        byte[][] ExchangePackets(byte[][] packets)
        {
            host.Process(2, packets);
            return host.Drain();
        }
        PoseFrame NextFrame()
        {
            // Let the production 100 ms sender choose the event code, session,
            // snapshot version, sequence and contents of both unreliable poses.
            PhotonNetwork.Sent.Clear();
            Check(SpinWait.SpinUntil(() =>
            {
                staff.Update(host.Host, host.Publish);
                return PhotonNetwork.Sent.Count > 0;
            }, 2000));
            Check(PhotonNetwork.Sent.Count == 2 &&
                PhotonNetwork.Sent.All(p => p.Options.Receivers == ReceiverGroup.Others));
            return PhotonNetwork.Sent.Select(p => (p.Code, p.Payload)).ToArray();
        }
        void Work()
        {
            foreach (var role in new[] { Buyer, Picker })
            {
                var root = AvatarFixture.Root(role);
                root.transform.position = new(role == Buyer ? 18 : 25, 0, 3);
                staff.SetActivity(role, role == Buyer ? "На складе" : "К курьеру");
                staff.Work(role, role == Picker);
            }
            AvatarFixture.Root(Buyer).GetComponentInChildren<SkinnedMeshRenderer>(true).enabled = false;
        }
        PoseFrame LoseBuyer()
        {
            CheckBodies();
            var template = IDManager.Instance.m_Restockers[(int)Buyer].RestockerPrefab;
            AvatarFixture.Root(Buyer).GetComponentInChildren<SkinnedMeshRenderer>(true).enabled = false;
            template.Destroyed = true;
            var hidden = NextFrame();
            template.Destroyed = false;
            Check(AvatarFixture.Live == 1 && host.State.Roster.BuyerHired && StaffController.Activity(Buyer) == StaffStatus.Missing);
            return hidden;
        }
        void LoseBothRoutes()
        {
            foreach (var role in new[] { Buyer, Picker })
            {
                var root = AvatarFixture.Root(role);
                Check(staff.MoveTo(role, root.transform.position));
                root.transform.rotation = new(role == Buyer ? 60 : 90);
            }
            staff.Update(host.Host, host.Publish);
            AvatarFixture.Root(Buyer).Agent.isOnNavMesh = AvatarFixture.Root(Picker).Agent.isOnNavMesh = false;
            GameObject.OnSpawn = () =>
            {
                var root = GameObject.Roots[^1];
                root.Agent.isOnNavMesh = root.transform.position.x < 10;
            };
            try { staff.Update(host.Host, host.Publish); }
            finally { GameObject.OnSpawn = null; }
            CheckBodies();
            var buyer = AvatarFixture.Root(Buyer);
            var picker = AvatarFixture.Root(Picker);
            Check(buyer.transform.position.x < 10 && picker.transform.position.x < 10 &&
                Vector3.Distance(buyer.transform.position, picker.transform.position) >= .95f &&
                buyer.GetComponent<Animator>() is { carrying: false, work: 0 } &&
                picker.GetComponent<Animator>() is { carrying: true, work: 0 } &&
                money.Transitions == 2 && money.Money == 800);
        }
        void SwitchShop()
        {
            Check(money.Transitions == 2 && money.Money == 800 && AvatarFixture.Live == 2);
            host.Exit();
            Check(AvatarFixture.Live == 0);
            host.Join();
            Check(host.State.Version == 0 && !host.State.Roster.BuyerHired && !host.State.Roster.PickerHired);
        }

        using var peer = new PlayerContext();
        peer.Bind((Action<Exchange, Func<PoseFrame>, Action, Func<PoseFrame>, Action, Action>)RunPeer)(
            ExchangePackets, NextFrame, Work, LoseBuyer, LoseBothRoutes, SwitchShop);
        Check(money.Transitions == 4 && money.Money == 600 && AvatarFixture.Live == 0 &&
            !host.State.Roster.BuyerHired && !host.State.Roster.PickerHired);
        Check(warnings.Single().Contains("Buyer unavailable"));
        Console.WriteLine("PASS two live staff controllers, paid hires, real pose loss, duplicates, repair, reconnect, same-version shop change and dismissal");
    }

    private static void RunPeer(Exchange exchange, Func<PoseFrame> nextFrame, Action work,
        Func<PoseFrame> loseBuyer, Action loseBothRoutes, Action switchShop)
    {
        var warnings = new List<string>();
        using var staff = new StaffController(warnings.Add);
        var peer = Connect(2, staff);
        using var editor = new ShopEditor(peer, _ => new Quote(10000, 2500));
        var network = PhotonNetwork.NetworkingClient!;
        void Tick() => staff.Update(null, () => throw new InvalidOperationException("Client published payroll"));
        void Sync()
        {
            peer.Process(1, exchange(peer.Drain()));
            Check(peer.HasFreshSnapshot && !peer.Pending.HasValue);
            Tick();
            Check(network.Handlers.Count == 1);
        }
        void Receive(params PoseFrame poses)
        {
            foreach (var (code, payload) in poses)
            {
                network.Handlers.Single().Invoke(new EventData(code, 1, new Il2CppStructArray<byte>(payload)));
                Tick();
            }
        }
        void Change(EmployeeRole role)
        {
            long version = peer.State.Version;
            editor.Confirm(role);
            Check(editor.Submit(version));
            var request = peer.Drain().Single();
            var reply = exchange([request, request]);
            peer.Process(1, reply);
            Check(peer.HasFreshSnapshot && !peer.Pending.HasValue && peer.State.Version == version + 1);
            Tick();
        }

        Sync();
        Change(Buyer);
        Change(Picker);
        var original = peer.State;
        Check(original.Roster.BuyerHired && original.Roster.PickerHired && AvatarFixture.Live == 0);
        var first = nextFrame();
        Receive(first[1], first[1]); // Buyer lost, picker delivered twice.
        Check(AvatarFixture.Live == 1 && AvatarFixture.Root(Picker));
        var second = nextFrame();
        Receive(second[1], second[0]);
        CheckBodies();
        work();
        var moved = nextFrame();
        Receive(moved[1], moved[0], moved[1], first[0], second[1], moved[0]);
        foreach (var role in new[] { Buyer, Picker })
        {
            var root = AvatarFixture.Root(role);
            Check(root.transform.position == new Vector3(role == Buyer ? 18 : 25, 0, 3));
            Check(root.GetComponent<Animator>().work == 1 && root.GetComponent<Animator>().carrying == (role == Picker));
            Check(StaffController.Activity(role) == (role == Buyer ? "На складе" : "К курьеру"));
            root.GetComponentInChildren<SkinnedMeshRenderer>(true).forceRenderingOff = true;
            Tick();
            Check(root.Destroyed && AvatarFixture.Live == 2 && AvatarFixture.Root(role).GetComponent<Animator>().work == 0);
        }

        CheckBodies();
        var hidden = loseBuyer();
        Receive(hidden);
        Receive(moved);
        Check(AvatarFixture.Live == 1 && AvatarFixture.Root(Picker) && peer.State.Equals(original) &&
            StaffController.Activity(Buyer) == StaffStatus.Missing);
        // Exercise the actual 2 s spawn retry. Every intervening frame must
        // keep the picker visible, without a second gesture or roster change.
        Check(SpinWait.SpinUntil(() =>
        {
            Receive(nextFrame());
            Check(AvatarFixture.Root(Picker).GetComponent<Animator>() is { carrying: true, work: 0 } &&
                peer.State.Equals(original));
            return AvatarFixture.Live == 2;
        }, 5000));
        Receive(hidden);
        CheckBodies();
        Check(AvatarFixture.Root(Buyer).transform.position == new Vector3(18, 0, 3) &&
            StaffController.Activity(Buyer) == "На складе");

        peer.Exit();
        Check(network.Handlers.Count == 0 && AvatarFixture.Live == 0);
        peer.Join();
        Sync();
        Check(peer.State.Equals(original) && AvatarFixture.Live == 0);
        Receive(nextFrame());
        Check(AvatarFixture.Live == 2 && AvatarFixture.Root(Picker).GetComponent<Animator>() is { carrying: true, work: 0 } &&
            AvatarFixture.Root(Buyer).transform.position == new Vector3(18, 0, 3));

        // Both host agents permanently lose P. A peer without local NavMesh
        // must follow the new authoritative placements even after reconnect.
        int samples = NavMesh.Samples;
        NavMesh.Available = false;
        loseBothRoutes();
        var relocated = nextFrame();
        void CheckRelocated()
        {
            CheckBodies();
            Check(peer.State.Equals(original) && NavMesh.Samples == samples);
            foreach (var (code, payload) in relocated)
            {
                Check(StaffPose.TryRead(payload, original.SessionId, original.Version, out var pose) && pose.Visible &&
                    pose.X < 10 && pose.Gesture == 1 && pose.Yaw == (pose.Role == Buyer ? 60 : 90));
                var root = AvatarFixture.Root(pose.Role);
                Check(Vector3.Distance(root.transform.position, new(pose.X, pose.Y, pose.Z)) < .001f &&
                    root.transform.rotation.Yaw == pose.Yaw && root.GetComponent<Animator>().work == 0 &&
                    root.GetComponent<Animator>().carrying == (pose.Role == Picker) &&
                    StaffController.Activity(pose.Role) == (pose.Role == Buyer ? "На складе" : "К курьеру"));
            }
        }
        Receive(relocated[1], moved[1], relocated[0], moved[0], relocated[1]);
        CheckRelocated();
        peer.Exit();
        peer.Join();
        Sync();
        Receive(nextFrame());
        Receive(moved);
        CheckRelocated();
        NavMesh.Available = true;
        Console.WriteLine("PASS both host routes lost together, peer follows new poses, ignores late originals and reconnects");

        switchShop();
        peer.Refresh();
        Sync();
        Check(peer.State.SessionId != original.SessionId && AvatarFixture.Live == 0);
        Change(Buyer);
        Change(Picker);
        Check(peer.State.Version == original.Version && peer.State.Roster.Equals(original.Roster));
        Receive(moved);
        Receive(relocated);
        Check(AvatarFixture.Live == 0);
        Receive(nextFrame());
        Check(AvatarFixture.Live == 2 && !AvatarFixture.Root(Picker).GetComponent<Animator>().carrying &&
            StaffController.Activity(Buyer) == null && StaffController.Activity(Picker) == null);
        Change(Buyer);
        Check(AvatarFixture.Live == 1 && AvatarFixture.Root(Picker));
        Change(Picker);
        Check(AvatarFixture.Live == 0 && MoneyManager.Instance.Transitions == 0 && PhotonNetwork.Sent.Count == 0 &&
            warnings.Count == 0);
    }
}
