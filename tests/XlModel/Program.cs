extern alias unity;

using System;
using System.Linq;
using AllInOne.Core.Racks;
using AllInOne.Mod.Racks;
using Photon.Pun;
using unity::UnityEngine;
using unity::UnityEngine.AI;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static GameObject Child(Transform parent, Vector3 local)
{
    var go = new GameObject("Part");
    go.transform.SetParent(parent, false);
    go.transform.localPosition = local;
    return go;
}

// Describe the original and instantiate a fresh copy with its internal links
// remapped, as Unity does. No test fixture implements the XL transformation.
static GameObject Fixture(bool network = false, bool snap = true, bool alongZ = false,
    Action<GameObject>? alter = null)
{
    var go = new GameObject("Ordinary");
    var root = go.transform;
    var side = alongZ ? Vector3.forward : Vector3.right;
    var front = alongZ ? Vector3.right : Vector3.forward;
    var rack = go.AddComponent<Rack>();
    rack.m_ID = XlRackSpec.BaseId;
    if (network)
    {
        go.AddComponent<PhotonView>();
        go.AddComponent<NetworkRack>();
    }
    var mode = rack.m_PlacingMode = go.AddComponent<FurniturePlacingMode>();
    mode.m_Furniture = go;
    var placing = Child(root, new(.1f, 1.3f, .3f)).AddComponent<BoxCollider>();
    placing.size = side * 1.59f + Vector3.up * 2.6f + front * 1.79f;
    placing.isTrigger = true;
    mode.m_PlacingModeCollider = placing;
    mode.m_PlacingCollider = placing;
    var body = go.AddComponent<BoxCollider>();
    body.size = placing.size;
    mode.m_PhysicalColliders = new([body]);
    mode.m_OwnerCollider = [body];
    var frame = Child(root, default).AddComponent<MeshRenderer>();
    mode.m_Renderers = new([frame]);
    rack.m_Highlightable = go.AddComponent<Highlightable>();
    rack.m_Highlightable.m_RenderersToHighlight = new() { frame };
    go.AddComponent<NavmeshBuildSourceObject>();
    go.AddComponent<NavMeshObstacle>();
    go.AddComponent<Rigidbody>();
    if (snap)
    {
        var points = go.AddComponent<FurnitureSnapPointSetup>();
        points.FootprintSize = alongZ ? new(1.8f, 1.6f) : new(1.6f, 1.8f);
        points.FrontLeft = Child(root, front * .9f - side * .8f).transform;
        points.FrontRight = Child(root, front * .9f + side * .8f).transform;
        points.BackLeft = Child(root, front * -.9f - side * .8f).transform;
        points.BackRight = Child(root, front * -.9f + side * .8f).transform;
    }
    var mask = frame.gameObject.AddComponent<RackLabelMaskController>();
    mask.m_Renderer = frame;
    foreach (var level in new[] { .35f, 1.5f })
    {
        var slot = Child(root, Vector3.up * level).AddComponent<RackSlot>();
        slot.m_InteractionPosition = Child(root, placing.transform.position + front * 1.2f).transform;
        var label = Child(slot.transform, front * .9f).AddComponent<Label>();
        label.m_Renderer = label.gameObject.AddComponent<MeshRenderer>();
        slot.m_LabelMaskController = mask;
    }
    go.CloneFixture = () => Fixture(network, snap, alongZ, alter);
    alter?.Invoke(go);
    return go;
}

static RackSO Source(GameObject prefab) => new() { ID = XlRackSpec.BaseId, Cost = 200, FurniturePrefab = prefab };

foreach (bool network in new[] { false, true })
foreach (bool snapped in new[] { false, true })
foreach (bool alongZ in new[] { false, true })
{
    var original = Fixture(false, snapped, alongZ);
    var source = Source(original);
    var template = network ? Fixture(true, snapped, alongZ) : original;
    Check(XlRackModel.TryBuild(source, template, out var copy, out int n, out var offset), "supported template");
    var result = copy.FurniturePrefab;
    var rack = result.GetComponentsInChildren<Rack>(true).Single();
    var slots = result.GetComponentsInChildren<RackSlot>(true);
    var mode = result.GetComponentsInChildren<FurniturePlacingMode>(true).Single();
    var side = alongZ ? Vector3.forward : Vector3.right;
    float pitch = snapped ? 1.6f : 1.59f;
    Check(copy != source && copy.ID == 27105 && copy.Cost == 400 && result.name == XlRackModel.PrefabName &&
        result != original && result.activeSelf && !result.activeInHierarchy && rack.m_ID == copy.ID &&
        source.Cost == 200 && source.ID == 7 && original.name == "Ordinary" && original.activeInHierarchy &&
        template.GetComponent<Rack>().m_RackSlots == null && template.GetComponent<Rack>().m_ID == 7, "isolation");
    Check(n == 2 && slots.Length == 4 && slots.SequenceEqual(rack.m_RackSlots) &&
        slots.All(s => s.m_Rack == rack && s.m_Label.m_RackSlot == s) &&
        slots.Select(s => s.m_Label).Distinct().Count() == 4, "order and labels");
    Check((offset - side * (pitch * .5f)).magnitude < .0001f, "projection offset");
    for (int i = 0; i < slots.Length; ++i)
    {
        var expected = side * (i < 2 ? -pitch * .5f : pitch * .5f);
        var before = template.GetComponentsInChildren<RackSlot>(true)[i % 2];
        Check((slots[i].transform.position - before.transform.position - expected).magnitude < .0001f &&
            (slots[i].m_InteractionPosition.position - before.m_InteractionPosition.position - expected).magnitude < .0001f,
            "slot and interaction point move together");
    }
    slots[3].m_Boxes.Add(421);
    slots[3].m_Data.RackedBoxDatas.Add(422);
    Check(slots.Take(3).All(s => s.m_Boxes.Count == 0 && s.m_Data.RackedBoxDatas.Count == 0), "private inventory");
    var masks = result.GetComponentsInChildren<RackLabelMaskController>(true);
    Check(masks.Length == 2 && masks[0].m_RackSlot.SequenceEqual(slots.Take(2)) &&
        masks[1].m_RackSlot.SequenceEqual(slots.Skip(2)) && masks.All(m => m.m_PlacingMode == mode) &&
        masks[0].m_Renderer != masks[1].m_Renderer, "independent native masks");
    var box = mode.m_PlacingModeCollider;
    Check(Math.Abs(Vector3.Dot(box.size, side) - 1.59f - pitch) < .0001f &&
        (box.transform.TransformPoint(box.center) - new Vector3(.1f, 1.3f, .3f)).magnitude < .0001f &&
        mode.m_PhysicalColliders.Length == 2 && mode.m_OwnerCollider.Count == 2 &&
        mode.m_AllColliders.Count == 3 && mode.m_Renderers.Length == 2 &&
        mode.m_Objects.Length == 2 && mode.m_NavMeshObstacles.Length == 2 &&
        result.GetComponentsInChildren<Rigidbody>(true).Length == 1 &&
        rack.m_Highlightable.m_RenderersToHighlight.Count == 2, "one placement box and two physical bays");
    if (snapped)
    {
        var snap = result.GetComponentsInChildren<FurnitureSnapPointSetup>(true).Single();
        Check(Math.Abs((alongZ ? snap.FootprintSize.y : snap.FootprintSize.x) - 3.2f) < .0001f &&
            (snap.FrontRight.position - snap.FrontLeft.position - side * 3.2f).magnitude < .0001f, "snap corners");
    }
    Check(result.GetComponentsInChildren<NetworkRack>(true).Length == (network ? 1 : 0) &&
        result.GetComponentsInChildren<PhotonView>(true).Length == (network ? 1 : 0) &&
        (!network || rack.m_NetworkRack.m_Rack == rack && rack.m_PhotonView == rack.m_NetworkRack.m_PhotonView),
        "network ownership");
    XlRackModel.Release(source);
    XlRackModel.Release(copy);
    XlRackModel.Release(copy);
    Check(source && original && template && !copy && !result, "release only owned model, exactly once");
}
Console.WriteLine("PASS XL prefab, 8 combinations of solo/network, snap/approach, local X/Z, dual masks, stock and placement");

var scaled = Source(Fixture(alter: go =>
{
    go.transform.localScale = new(2, .85f, .9f);
    var rack = go.GetComponent<Rack>();
    rack.m_RackSlots = new(go.GetComponentsInChildren<RackSlot>(true));
    rack.m_RackData = new() { FurnitureID = 7, RackSlots = [] };
    rack.m_PlacingMode.m_Renderers = new([rack.m_RackSlots[0].GetComponentInChildren<Label>().m_Renderer]);
}));
Check(XlRackModel.TryBuild(scaled, out var scaledModel, out _, out var scaledOffset) &&
    Math.Abs(scaledOffset.x - 1.6f) < .0001f, "world-metre offset excludes root scale in the save rotation");
var scaledRack = scaledModel.FurniturePrefab.GetComponent<Rack>();
Check(scaledRack.m_RackData.FurnitureID == XlRackSpec.Id &&
    scaledRack.m_RackData.RackSlots.SequenceEqual(scaledRack.m_RackSlots.Select(slot => slot.m_Data)) &&
    scaledRack.m_RackSlots.All(slot => scaledRack.m_PlacingMode.m_Renderers.Contains(slot.m_LabelMaskController.m_Renderer)) &&
    scaled.FurniturePrefab.GetComponent<Rack>().m_RackData.RackSlots.Count == 0, "initialized data, masks, and original isolation");
XlRackModel.Release(scaledModel);
Console.WriteLine("PASS XL nonuniform scale, explicit slot order, ordered RackData and placement material table");

static void Reject(RackSO source)
{
    int first = GameObject.Created.Count;
    Check(!XlRackModel.TryBuild(source, out var copy, out int count, out var offset) && copy == null &&
        count == 0 && offset.sqrMagnitude == 0 && GameObject.Created.Skip(first).All(go => go.Destroyed) &&
        source && source.FurniturePrefab, "fail without publishing a partial model");
}
Reject(Source(Fixture(alter: go => go.AddComponent<Rack>())));
Reject(Source(Fixture(alter: go => go.AddComponent<PhotonView>())));
Reject(Source(Fixture(alter: go => go.GetComponent<Rack>().m_ID = 9)));
Reject(Source(Fixture(alter: go => go.GetComponent<Rack>().m_RackSlots =
    new(go.GetComponentsInChildren<RackSlot>(true).Reverse().ToArray()))));
Reject(Source(Fixture(alter: go => go.GetComponentInChildren<RackSlot>(true).m_Boxes = new() { 123 })));
Reject(Source(Fixture(alter: go => go.GetComponentInChildren<RackSlot>(true).m_InteractionPosition = null!)));
Reject(Source(Fixture(alter: go => go.GetComponentInChildren<RackSlot>(true).gameObject.SetActive(false))));
Reject(Source(Fixture(alter: go =>
{
    foreach (var slot in go.GetComponentsInChildren<RackSlot>(true)) slot.m_LabelMaskController = null!;
    unity::UnityEngine.Object.Destroy(go.GetComponentInChildren<RackLabelMaskController>(true));
})));
Reject(Source(Fixture(alter: go =>
{
    var first = go.GetComponentInChildren<RackLabelMaskController>(true);
    var second = go.AddComponent<RackLabelMaskController>();
    second.m_Renderer = first.m_Renderer;
    var slots = go.GetComponentsInChildren<RackSlot>(true);
    first.m_RackSlot = new([slots[0]]);
    second.m_RackSlot = new([slots[1]]);
    slots[1].m_LabelMaskController = second;
})));
Reject(Source(Fixture(alter: go =>
{
    var slots = go.GetComponentsInChildren<RackSlot>(true);
    slots[1].m_Label = slots[0].gameObject.GetComponentInChildren<Label>(true);
})));
Reject(Source(Fixture(alter: go => go.GetComponent<FurnitureSnapPointSetup>().FrontRight =
    go.GetComponent<FurnitureSnapPointSetup>().FrontLeft)));
Reject(Source(Fixture(alter: go => go.GetComponent<FurniturePlacingMode>().m_PlacingModeCollider.size =
    new(float.NaN, 2, 1))));
Reject(Source(Fixture(alter: go => go.GetComponent<FurniturePlacingMode>().m_PlacingModeCollider.center =
    new(float.NaN, 1, 0))));
Reject(Source(Fixture(alter: go => go.GetComponent<FurnitureSnapPointSetup>().FootprintCenter =
    new(float.PositiveInfinity, 0, 0))));
Reject(Source(Fixture(alter: go => go.GetComponent<BoxCollider>().center = new(0, float.NaN, 0))));
var external = Fixture();
var foreign = external.GetComponent<FurniturePlacingMode>().m_PlacingModeCollider;
Reject(Source(Fixture(alter: go => go.GetComponent<FurniturePlacingMode>().m_PlacingCollider = foreign)));
Check(foreign && foreign.size.x == 1.59f, "external collider is untouched");
var invalid = Source(external);
invalid.Cost = float.MaxValue;
Reject(invalid);
Console.WriteLine("PASS XL refusal and cleanup for ambiguous hierarchy, network, data, labels, placement and price");

foreach (var network in new[]
{
    Fixture(network: true, alongZ: true),
    Fixture(network: true, alter: go => go.GetComponentInChildren<RackSlot>(true).transform.localPosition += Vector3.up),
    Fixture(network: true, alter: go => go.GetComponentInChildren<RackSlot>(true).m_InteractionPosition.localPosition += Vector3.forward),
    Fixture(network: true, alter: go => go.GetComponent<FurniturePlacingMode>().m_PlacingModeCollider.size += Vector3.up),
    Fixture(network: true, alter: go => unity::UnityEngine.Object.Destroy(go.GetComponentInChildren<RackSlot>(true)))
})
{
    var source = Source(Fixture());
    var start = GameObject.Created.Count;
    Check(!XlRackModel.TryBuild(source, network, out _, out _, out _) &&
        GameObject.Created.Skip(start).All(go => go.Destroyed), "pool must match the saved ordinary layout");
}
Console.WriteLine("PASS network template mismatch in axis, slot order/pose, approaches, dimensions or count");

var ordinary = Fixture().GetComponent<Rack>();
var xl = Fixture().GetComponent<Rack>();
xl.m_ID = XlRackSpec.Id;
foreach (var rack in new[] { ordinary, xl })
{
    rack.m_RackSlots = new(rack.gameObject.GetComponentsInChildren<RackSlot>(true));
    RackManager.Instance.m_Racks.Add(rack);
}
var index = RackSection.Scan()!;
Check(RackSection.Read(ordinary, out _) && !RackSection.Read(xl, out _) &&
    index.Unique(ordinary.GetInstanceID(), out _) && !index.Unique(xl.GetInstanceID(), out _),
    "exclude XL from legacy selection and reconciliation");
Console.WriteLine("PASS ordinary racks remain eligible for legacy pairing and XL cannot enter that path");
