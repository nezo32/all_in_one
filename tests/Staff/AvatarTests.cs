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
        foreach (var role in new[] { Buyer, Picker })
            foreach (bool host in new[] { true, false })
                PartialModel(role, host);
        Session();
        Recovery();
        RouteRecoveryTests.Run();
        LabelTests.Run();
    }

    private static void PartialModel(EmployeeRole role, bool host)
    {
        var template = new Clerk();
        var skin = template.gameObject.GetComponentInChildren<SkinnedMeshRenderer>(true);
        var rig = template.m_Animation.m_Animator;
        if (role == Picker)
        {
            rig.Head = skin.bones[3];
            rig.Joints[HumanBodyBones.Spine] = skin.bones[2];
            rig.Joints[HumanBodyBones.LeftUpperArm] = skin.bones[4];
            rig.Joints[HumanBodyBones.RightUpperArm] = skin.bones[5];
            rig.Joints[HumanBodyBones.LeftUpperLeg] = skin.bones[6];
            rig.Joints[HumanBodyBones.RightUpperLeg] = skin.bones[7];
        }
        SkinnedMeshRenderer Part(string name, int count, Transform[] bones)
        {
            var item = new GameObject(name);
            item.transform.SetParent(template.transform, false);
            var part = item.AddComponent<SkinnedMeshRenderer>();
            part.sharedMesh = new Mesh { vertexCount = count };
            part.bones = bones;
            return part;
        }
        var hat = Part("cap", 3, []);
        skin.enabled = false;
        StaffAvatar Spawn() => new(role, template, new(1, 0, 1), host, _ => { });
        SkinnedMeshRenderer[] Live() => AvatarFixture.Root(role).GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(s => s.enabled && s.gameObject.activeInHierarchy && !s.forceRenderingOff).ToArray();
        using (var avatar = Spawn())
        {
            var body = Live().Single(s => s.sharedMesh == skin.sharedMesh);
            Check(avatar.Alive && !body.isVisible && !skin.enabled && Live().Length == 2);
            body.enabled = false;
            Check(!avatar.Alive && Live().Single().sharedMesh == hat.sharedMesh);
        }
        hat.sharedMesh.vertexCount = 20000;
        hat.bones = skin.bones;
        var original = skin.sharedMesh;
        var full = skin.localBounds;
        var small = new Bounds(new(-.1f, 1.15f, -.1f), new(.1f, 1.8f, .1f));
        foreach (var bounds in new[] { small, default })
        {
            hat.bounds = bounds;
            using (var avatar = Spawn())
                Check(avatar.Alive && Live().Any(s => s.sharedMesh == original));
            skin.sharedMesh = null!;
            try
            {
                using var invalid = Spawn();
                throw new Exception("A shared bone palette alone cannot establish a body.");
            }
            catch (InvalidOperationException) { Check(AvatarFixture.Live == 0); }
            skin.sharedMesh = original;
        }
        // Inactive prefabs may have no world bounds. Local skinned bounds are
        // in root-bone space, while Mesh.bounds uses the renderer's transform.
        skin.localBounds = default;
        skin.sharedMesh.bounds = new(new(-50, 0, -30), new(50, 175, 30));
        skin.transform.localScale = new(.01f, .01f, .01f);
        hat.rootBone = skin.bones[3];
        hat.rootBone.localScale = new(.1f, .1f, .1f);
        hat.localBounds = full;
        using (var avatar = Spawn())
            Check(avatar.Alive && Live().Any(s => s.sharedMesh == original));
        skin.transform.localScale = Vector3.one;
        skin.sharedMesh.bounds = default;
        skin.localBounds = full;
        hat.rootBone.localScale = Vector3.one;
        hat.bounds = small;
        var costume = Part("alternate", 30000, skin.bones);
        costume.bounds = full;
        costume.gameObject.SetActive(false);
        skin.enabled = true;
        using (var avatar = Spawn())
        {
            var body = Live().Single(s => s.sharedMesh == skin.sharedMesh);
            Check(avatar.Alive && Live().Length == 2 && !costume.gameObject.activeSelf);
            body.bones[5].gameObject.SetActive(false);
            Time.time += .5f;
            Check(!avatar.Alive);
            body.bones[5].gameObject.SetActive(true);
            body.bones = [];
            Check(!avatar.Alive);
        }
        var legs = Part("legs", 1500, skin.bones);
        skin.bounds = new(new(-.4f, .8f, -.3f), new(.4f, 1.75f, .3f));
        legs.bounds = new(new(-.4f, 0, -.3f), new(.4f, .9f, .3f));
        using (var avatar = Spawn())
            Check(avatar.Alive && Live().Length == 3 && !Live().Any(s => s.sharedMesh == costume.sharedMesh));
        skin.bounds = default;
        legs.forceRenderingOff = true;
        legs.bones = skin.bones[6..];
        hat.bones = [skin.bones[3]];
        skin.sharedMesh = costume.sharedMesh = null!;
        try
        {
            using var invalid = Spawn();
            throw new Exception("A head accessory alone cannot be a clerk.");
        }
        catch (InvalidOperationException) { Check(AvatarFixture.Live == 0); }
        skin.sharedMesh = new Mesh { vertexCount = 5000 };
        skin.bones = skin.bones[..6];
        using (var avatar = Spawn())
        {
            var bottom = Live().Single(s => s.sharedMesh == legs.sharedMesh);
            Check(avatar.Alive && legs.forceRenderingOff);
            bottom.sharedMesh = hat.sharedMesh;
            Check(!avatar.Alive);
        }
        Transform Opaque(int n, float x, float y)
        {
            var node = new GameObject($"j{n}").transform;
            node.SetParent(template.transform, false);
            node.position = new(x, y, 0);
            return node;
        }
        rig.Uninitialized = true;
        legs.sharedMesh = null!;
        costume.sharedMesh = new Mesh { vertexCount = 30000 };
        costume.bones = [null!]; // A broken inactive skin cannot veto another valid outfit.
        skin.bones = [Opaque(1, 0, 1), Opaque(2, 0, 1.6f), Opaque(3, -.45f, 1.3f),
            Opaque(4, .45f, 1.3f), Opaque(5, -.18f, .2f), Opaque(6, .18f, .2f)];
        skin.bounds = new(new(-.5f, 0, -.3f), new(.5f, 1.75f, .3f));
        hat.bones = skin.bones;
        hat.bounds = new(new(-.1f, 1.6f, -.1f), new(.1f, 1.8f, .1f));
        foreach (bool enabled in new[] { true, false })
        {
            skin.enabled = enabled;
            using var avatar = Spawn();
            Check(avatar.Alive && Live().Length == 2 && Live().Any(s => s.sharedMesh == skin.sharedMesh));
        }
        skin.sharedMesh = null!;
        try
        {
            using var invalid = Spawn();
            throw new Exception("A cap with an entire bone palette is still a cap.");
        }
        catch (InvalidOperationException) { Check(AvatarFixture.Live == 0); }
        Console.WriteLine($"PASS {role} host={host} cap-only repair, inactive alternate, missing body, joints, multipart and opaque rigs");
    }

    private static void Recovery()
    {
        int charges = MoneyManager.Instance.Transitions;
        PhotonNetwork.IsMasterClient = true;
        PhotonNetwork.LocalPlayer = PhotonNetwork.MasterClient;
        using var staff = new StaffController(_ => { });
        var host = staff.CreateHost(new ShopState { Roster = new(true, true, null, null) });
        var snapshot = host.Snapshot();
        staff.Apply(snapshot);
        void Tick() => staff.Update(host, () => throw new Exception("Unexpected payroll update."));
        var retries = (long[])typeof(StaffController).GetField("nextSpawn",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(staff)!;
        Tick();
        foreach (var role in new[] { Buyer, Picker })
        {
            var employee = AvatarFixture.Root(role);
            var template = IDManager.Instance.m_Restockers[(int)role].RestockerPrefab;
            var skin = template.gameObject.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var transit = new Vector3(77 + (int)role, 0, 13);
            employee.transform.position = transit;
            employee.transform.rotation = new Quaternion(78);
            Check(staff.MoveTo(role, transit));
            staff.Work(role, true);
            staff.SetActivity(role, "Иду к полке");
            Tick();
            employee.GetComponentInChildren<SkinnedMeshRenderer>(true).enabled = false;
            template.Destroyed = true;
            Tick();
            Check(employee.Destroyed && AvatarFixture.Live == 1 && StaffController.Activity(role) == StaffStatus.Missing);
            Check(retries[(int)role] > Environment.TickCount64);
            template.Destroyed = false;
            var mesh = skin.sharedMesh;
            skin.sharedMesh = null!;
            retries[(int)role] = 0;
            Tick();
            Check(AvatarFixture.Live == 1 && StaffController.Activity(role) == StaffStatus.Missing);
            skin.sharedMesh = mesh;
            retries[(int)role] = 0;
            Tick();
            var restored = AvatarFixture.Root(role);
            Check(restored.transform.position == transit && restored.transform.rotation.Yaw == 78 &&
                restored.GetComponent<Animator>().carrying && restored.GetComponent<Animator>().work == 0 &&
                !restored.Agent.hasPath && StaffController.Activity(role) == "Иду к полке");
            restored.Agent.isOnNavMesh = false;
            restored.transform.position = new(float.NaN, 0, 0);
            Tick();
            Check(restored.Destroyed && AvatarFixture.Root(role).transform.position == transit);
            Check(host.Snapshot().Equals(snapshot) && AvatarFixture.Live == 2 && MoneyManager.Instance.Transitions == charges);
        }
        var next = staff.CreateHost(new ShopState { Roster = snapshot.Roster });
        staff.Apply(next.Snapshot());
        staff.Update(next, () => { });
        foreach (var role in new[] { Buyer, Picker })
            Check(AvatarFixture.Root(role).transform.position.x < 70 && !AvatarFixture.Root(role).GetComponent<Animator>().carrying);
        Console.WriteLine("PASS both roles keep position, facing, task and balance across missing template, bad mesh and lost NavMesh, fresh shop resets");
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
            body.receiveShadows && body.shadowCastingMode == ShadowCastingMode.On && body.localBounds == skin.localBounds &&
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
