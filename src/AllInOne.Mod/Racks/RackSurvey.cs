extern alias unity;

using System;
using System.Collections.Generic;
using Photon.Pun;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

// Both placed sections and inactive catalogue prefabs use the same footprint.
internal readonly struct RackFootprint
{
    public readonly Vector3 Center, X, Y, Z, Side;
    public readonly float SnapWidth;
    public float Width => Side.sqrMagnitude >= .01f ? Length(Side) : -1;

    public RackFootprint(Rack rack, BoxCollider box, FurnitureSnapPointSetup snap)
    {
        var body = box.transform;
        var size = box.size;
        Center = body.TransformPoint(box.center);
        X = body.TransformVector(Vector3.right * size.x);
        Y = body.TransformVector(Vector3.up * size.y);
        Z = body.TransformVector(Vector3.forward * size.z);
        bool snapped = snap && snap.FrontLeft && snap.FrontRight;
        var side = snapped ? snap.FrontRight.position - snap.FrontLeft.position :
            FromRow(rack, Center, body.right, body.forward, X.magnitude, Z.magnitude);
        side.y = 0;
        float length = side.magnitude;
        Side = float.IsFinite(length) && length >= .1f ? side.normalized : default;
        SnapWidth = snapped ? length : 0;
    }

    public float Length(Vector3 axis) => Math.Abs(Vector3.Dot(X, axis)) +
        Math.Abs(Vector3.Dot(Y, axis)) + Math.Abs(Vector3.Dot(Z, axis));

    private static Vector3 FromRow(Rack rack, Vector3 center, Vector3 right, Vector3 forward,
        float sizeX, float sizeZ)
    {
        var slots = rack.m_RackSlots;
        if (slots == null) return default;
        var row = new RackApproaches();
        for (int i = 0; i < slots.Length; ++i)
        {
            var slot = slots[i];
            if (!slot) continue;
            var approach = slot.m_InteractionPosition;
            if (!approach) continue;
            var offset = approach.position - center;
            row.Add(Vector3.Dot(offset, right), Vector3.Dot(offset, forward));
        }
        return row.WidthAlongX(sizeX, sizeZ) switch
        {
            true => right,
            false => forward,
            null => default
        };
    }
}

// One read-only sample of catalogue assets per room, including inactive parts.
// A prefab need not have run Awake. Never initialize or instantiate it to fill gaps.
internal sealed class RackSurvey
{
    private readonly long deadline = Environment.TickCount64 + 15000;

    // Called on the existing rack scan timer. Only readiness checks may retry.
    public bool Record(long now, Action<string> log)
    {
        try
        {
            var models = IDManager.HasInstance ? IDManager.Instance.m_Furnitures : null;
            int count = models?.Count ?? 0;
            if (now < deadline && (count == 0 || !PlayerManager.HasInstance ||
                !PlayerManager.Instance.LocalPlayer)) return false;
            var listed = count == 0 ? null : ListedModels();
            int racks = 0, errors = 0;
            for (int i = 0; i < count; ++i)
            {
                try
                {
                    var model = models![i]?.TryCast<RackSO>();
                    if (!model) continue;
                    ++racks;
                    int id = model!.ID;
                    int sale = listed == null ? -1 : listed.Contains(id) ? 1 : 0;
                    string entry = FormattableString.Invariant(
                        $"Rack survey id={id} cost={model.Cost} main={(model.IsMainFurniture ? 1 : 0)} listed={sale}");
                    try { entry += Measure(model.FurniturePrefab); }
                    catch (Exception) { ++errors; }
                    log(entry);
                }
                catch (Exception) { ++errors; }
            }
            log($"Rack survey furniture={count} racks={racks} errors={errors}");
        }
        catch (Exception)
        {
            // Neither an interop failure nor a broken logger may disable XL frames.
            try { log("Rack survey errors=1"); }
            catch (Exception) { }
        }
        return true;
    }

    // Membership of a populated sales list, not proof that purchase is unlocked.
    private static HashSet<int>? ListedModels()
    {
        var ids = new HashSet<int>();
        try
        {
            foreach (var viewer in Object.FindObjectsOfType<FurnituresViewer>(true))
            {
                var items = viewer.m_ShelvesSalesItems;
                if (items == null) continue;
                for (int i = 0; i < items.Count; ++i)
                {
                    var item = items[i];
                    if (item) ids.Add(item.m_ProductId);
                }
            }
        }
        catch (Exception) { return null; }
        return ids.Count == 0 ? null : ids;
    }

    private static string Measure(GameObject prefab)
    {
        if (!prefab) return " prefab=0";
        var sections = prefab.GetComponentsInChildren<Rack>(true);
        int network = prefab.GetComponentsInChildren<NetworkRack>(true).Length;
        int views = prefab.GetComponentsInChildren<PhotonView>(true).Length;
        string counts = $" prefab=1 sections={sections.Length} network={network} views={views}";
        if (sections.Length != 1 || !sections[0]) return counts;

        var rack = sections[0];
        var slots = rack.m_RackSlots;
        counts += $" slots={slots?.Length ?? -1}";
        var placement = rack.m_PlacingMode;
        if (!placement) placement = prefab.GetComponentInChildren<FurniturePlacingMode>(true);
        if (!placement) return counts + " collider=-1";
        var box = placement.m_PlacingModeCollider;
        if (!box) box = placement.m_PlacingCollider?.TryCast<BoxCollider>();
        if (!box && placement.m_PhysicalColliders is { Length: 1 } physical)
            box = physical[0]?.TryCast<BoxCollider>();
        if (!box) return counts + " collider=-1";

        var snap = prefab.GetComponentInChildren<FurnitureSnapPointSetup>(true);
        var shape = new RackFootprint(rack, box!, snap);
        return counts + FormattableString.Invariant(
            $" collider=1 width={shape.Width:F3} x={shape.X.magnitude:F3} y={shape.Y.magnitude:F3} z={shape.Z.magnitude:F3}");
    }
}
