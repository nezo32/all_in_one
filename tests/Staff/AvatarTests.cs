extern alias unity;

using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Staff;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using Photon.Realtime;
using SupermarketSimulator.Clerk;
using SupermarketSimulator.Courier;
using unity::UnityEngine;
using unity::UnityEngine.Rendering;
using Computer = __Project__.Scripts.Computer.Computer;

internal static class AvatarTests
{
    private const EmployeeRole Buyer = EmployeeRole.Buyer, Picker = EmployeeRole.Picker;
    private static void Check(bool value,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? why = null)
    {
        if (!value) throw new Exception(why);
    }

    public static void Run()
    {
        Stations();
        Model();
        Session();
        LabelTests.Run();
    }

    private static void Stations()
    {
        var pc = new Computer { m_PlayerPosition = new() { position = new(10, 0, 1) } };
        CartManager.Instance.MarketShoppingCart = new() { m_computerRef = pc };
        var player = new Fixture();
        player.transform.position = new Vector3(11.2f, 0, 1);
        PlayerManager.Instance.PlayerInstances.Add(player);
        var area = new CourierBagDropArea
        {
            m_Slots = [new() { position = new(20, 0, 1) }],
            m_CourierStandPoints = [new() { position = new(21.2f, 0, 1) }]
        };
        CourierBagDropArea.s_Areas.Add(area);
        var template = new Clerk();
        Check(StaffNavigation.TryHome(Buyer, template, null, out var buyer));
        Check(Vector3.Distance(buyer, pc.m_PlayerPosition.position) is > 1 and < 1.4f && buyer.x < 10);
        Check(StaffNavigation.TryHome(Picker, template, null, out var picker));
        Check(Vector3.Distance(picker, area.m_Slots[0].position) is > 1 and < 1.4f && picker.x < 20);
        pc.IsInPlacingMode = true;
        Check(StaffNavigation.TryHome(Buyer, template, null, out var temporary) && temporary.x < 3);
        var root = new GameObject();
        root.transform.position = temporary;
        var route = new StaffNavigation(root, template, temporary, Buyer);
        route.Update(null);
        pc.IsInPlacingMode = false;
        Time.time += 3;
        route.Update(null);
        Check(root.Agent.hasPath && root.Agent.target == buyer && root.transform.position == temporary);
        root.transform.position = buyer;
        route.Update(null);
        Check(!root.Agent.hasPath && !root.Agent.updateRotation && root.transform.rotation.Yaw is > 0 and < 90);
        pc.m_PlayerPosition.position = new Vector3(13, 0, 4);
        pc.m_PlayerPosition.rotation = new Quaternion(80);
        Time.time += 3;
        route.Update(null);
        Check(root.Agent.hasPath && route.Home != buyer && root.Agent.updateRotation);
        Check(!route.MoveTo(pc.m_PlayerPosition.position));
        root.transform.position = pc.m_PlayerPosition.position;
        Check(route.MoveTo(root.transform.position));
        route.ReturnHome(); // A purchase calls Stop in the same frame.
        route.Update(null);
        Check(!root.Agent.updateRotation && root.transform.rotation.Yaw > 36);
        var slot = new Fixture { m_InteractionPosition = new() { position = new(30, 0, 0), rotation = new(91) } };
        var display = new Fixture { m_InteractionPosition = new() { position = new(31, 0, 0), rotation = new(125) } };
        RackManager.Instance.m_Racks.Add(new() { m_RackSlots = [slot] });
        DisplayManager.Instance.m_Displays.Add(new() { m_DisplaySlots = [display] });
        DisplayManager.Reads = 0;
        Check(StaffStation.Facing(Buyer, slot.m_InteractionPosition.position) == 91 &&
            StaffStation.Facing(Buyer, display.m_InteractionPosition.position) == null && DisplayManager.Reads == 0);
        Check(StaffStation.Facing(Picker, slot.m_InteractionPosition.position) == 91 &&
            StaffStation.Facing(Picker, display.m_InteractionPosition.position) == 125 &&
            StaffStation.Facing(Picker, display.InteractionPosition) == null);
        Console.WriteLine("PASS roles beside PC and bag area, player and courier clearance, placement, return and work rotation");
    }

    private static void Model()
    {
        var template = new Clerk();
        var skin = template.gameObject.GetComponentInChildren<SkinnedMeshRenderer>(true);
        skin.shadowCastingMode = ShadowCastingMode.On;
        var cap = new GameObject("cap");
        cap.transform.SetParent(template.transform, false);
        foreach (var node in new[] { cap, template.m_BoxHolder.gameObject, template.m_InfoDisplay.transform.gameObject,
            template.m_BoostIndicator.transform.gameObject })
        {
            node.AddComponent<MeshRenderer>();
            node.AddComponent<MeshFilter>().sharedMesh = new Mesh();
        }
        using var avatar = new StaffAvatar(Buyer, template, default, true, _ => { });
        var root = AvatarFixture.Root(Buyer);
        var body = root.GetComponentInChildren<SkinnedMeshRenderer>(true);
        Check(!body.isVisible && avatar.Alive && body.updateWhenOffscreen && body.sharedMesh == skin.sharedMesh &&
            body.receiveShadows && body.shadowCastingMode == ShadowCastingMode.On && body.localBounds == 9 &&
            body.GetBlendShapeWeight(0) == 23 && body.rootBone == root.transform && body.bones[0] == root.transform &&
            body.bones[1] != template.m_BoxHolder);
        Check(root.GetComponentsInChildren<MeshRenderer>(true).Single().gameObject.name == "cap");
        body.forceRenderingOff = true;
        Check(!avatar.Alive);
        body.forceRenderingOff = false;
        body.gameObject.SetActive(false);
        Check(!avatar.Alive);
        body.gameObject.SetActive(true);
        body.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        Check(!avatar.Alive);
        body.shadowCastingMode = ShadowCastingMode.On;
        root.Agent.velocity = new(1.5f, 0, 0);
        avatar.Work(true);
        avatar.Update(null, null, null);
        avatar.Update(null, null, null);
        var anim = root.GetComponent<Animator>();
        Check(anim.work == 1 && anim.carrying && anim.speed == 1.5f && !anim.applyRootMotion);
        Check(avatar.Read(9, "Проверяю") is { Gesture: 1, Carrying: true, Speed: 1.5f });
        Check(template.m_Animation.m_Animator.work == 0 && !skin.updateWhenOffscreen);
        body.sharedMesh = null!;
        Check(!avatar.Alive);
        Console.WriteLine("PASS visible rig, joints, weights, accessory exclusions, off-camera, damaged body, host animation");
    }

    private static void Session()
    {
        int charges = MoneyManager.Instance.Transitions;
        PhotonNetwork.InRoom = PhotonNetwork.IsMasterClient = true;
        PhotonNetwork.LocalPlayer = PhotonNetwork.MasterClient = new Player(1);
        var room = PhotonNetwork.CurrentRoom = new Room(4);
        room.Players[1] = PhotonNetwork.LocalPlayer;
        room.Players[2] = new Player(2);
        var network = PhotonNetwork.NetworkingClient = new LoadBalancingClient(5);
        using var staff = new StaffController(_ => { });
        var host = staff.CreateHost(new ShopState { Roster = new(true, true, null, null) });
        var snapshot = host.Snapshot();
        staff.Apply(snapshot);
        staff.Update(host, () => { });
        Check(AvatarFixture.Live == 2 && PhotonNetwork.Sent.Count == 2);
        var buyer = AvatarFixture.Root(Buyer);
        var picker = AvatarFixture.Root(Picker);
        var inTransit = new Vector3(24, 0, 2);
        picker.transform.position = inTransit;
        Check(staff.MoveTo(Picker, inTransit));
        staff.Work(Picker, true);
        picker.GetComponentInChildren<SkinnedMeshRenderer>(true).enabled = false;
        Check(StaffController.PickerHands == null && !staff.MoveTo(Picker, inTransit));
        staff.Update(host, () => { });
        var restored = AvatarFixture.Root(Picker);
        Check(picker.Destroyed && restored != picker && restored.transform.position == inTransit &&
            restored.GetComponent<Animator>().carrying && restored.GetComponent<Animator>().work == 0 && !restored.Agent.hasPath &&
            AvatarFixture.Root(Buyer) == buyer && AvatarFixture.Live == 2 && host.Snapshot().Equals(snapshot));
        var buyerPacket = PhotonNetwork.Sent[0];
        Check(StaffPose.TryRead(buyerPacket.Payload, snapshot.SessionId, snapshot.Version, out var pose) &&
            pose.Role == Buyer && pose.Visible);
        staff.Reset();
        Check(AvatarFixture.Live == 0);
        PhotonNetwork.IsMasterClient = false;
        PhotonNetwork.LocalPlayer = room.Players[2];
        staff.Apply(snapshot);
        void Tick() => staff.Update(null, () => throw new InvalidOperationException());
        Tick();
        void Send(StaffPose sample, int sender = 1)
        {
            var bytes = sample.Encode(snapshot.SessionId, snapshot.Version);
            network.Handlers.Single().Invoke(new EventData(buyerPacket.Code, sender, new Il2CppStructArray<byte>(bytes)));
            Tick();
        }
        Send(pose, 2);
        Check(AvatarFixture.Live == 0);
        Send(pose);
        var remote = AvatarFixture.Root(Buyer);
        var moved = pose with { Sequence = 4, X = pose.X + 1, Yaw = 90, Speed = 2, Gesture = 1, Carrying = true };
        Send(moved);
        var animator = remote.GetComponent<Animator>();
        Check(remote.transform.position.x > pose.X && remote.transform.position.x < moved.X &&
            animator.work == 1 && animator.carrying && animator.speed == 2);
        Send(pose with { Sequence = 3, Visible = false });
        Check(AvatarFixture.Root(Buyer) == remote && animator.work == 1);
        for (int i = 0; i < 6; ++i) Tick();
        Check(animator.speed == 0 && Math.Abs(remote.transform.eulerAngles.y - 90) < .01f);
        Send(moved with { Sequence = 5, Gesture = 0 });
        Check(animator.work == 1);
        remote.GetComponentInChildren<SkinnedMeshRenderer>(true).forceRenderingOff = true;
        Tick();
        Check(remote.Destroyed && AvatarFixture.Live == 1 && AvatarFixture.Root(Buyer).transform.position.x == moved.X);
        Send(moved with { Sequence = 6, Visible = false });
        Check(AvatarFixture.Live == 0 && StaffController.Activity(Buyer) == StaffStatus.Missing);
        Send(moved with { Sequence = 7 });
        Check(AvatarFixture.Live == 1 && AvatarFixture.Root(Buyer).GetComponent<Animator>().work == 0);
        staff.Reset();
        Check(AvatarFixture.Live == 0 && network.Handlers.Count == 0 && MoneyManager.Instance.Transitions == charges);
        Console.WriteLine("PASS roster recovery, no charge or gesture replay, ordered peer poses, interpolation, loss and reset");
    }
}
