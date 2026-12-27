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

// The inactive prefab has not necessarily run Awake. Count its components once,
// then wait for the game's own sales rows and placed racks, without creating any.
internal sealed class RackSurvey
{
    private readonly long deadline = Environment.TickCount64 + 15_000;
    private readonly HashSet<int> unlisted = new(), unmeasured = new();
    private readonly List<FurnituresViewer> viewers = new();
    private long stop, nextSample, nextSearch;
    private int cursor;

    // Called on the existing rack timer. Keep a bounded observation window even
    // if the player never opens Furniture or never places one of the models.
    public bool Record(long now, Action<string> log)
    {
        try
        {
            if (stop == 0)
            {
                if (!Catalogue(now, log)) return false;
                stop = now + 300_000;
            }
            else if (now >= stop) return true;
            else if (now < nextSample) return false;
            else if (unlisted.Count != 0 && ListedModels(now) is { } listed)
                foreach (int id in listed)
                    if (unlisted.Remove(id)) log($"Rack survey id={id} listed=1");

            nextSample = now + 2_000;
            if (unmeasured.Count != 0) Placed(log);
            return unmeasured.Count == 0 && unlisted.Count == 0;
        }
        catch (Exception)
        {
            // Neither an interop failure nor a broken logger may disable XL frames.
            try { log("Rack survey errors=1"); }
            catch (Exception) { }
        }
        return true;
    }

    private bool Catalogue(long now, Action<string> log)
    {
        var models = IDManager.HasInstance ? IDManager.Instance.m_Furnitures : null;
        int count = models?.Count ?? 0;
        if (now < deadline && (count == 0 || !PlayerManager.HasInstance ||
            !PlayerManager.Instance.LocalPlayer)) return false;
        var listed = count == 0 ? null : ListedModels(now);
        var known = new HashSet<int>();
        var duplicates = new HashSet<int>();
        int racks = 0, errors = 0;
        for (int i = 0; i < count; ++i)
        {
            try
            {
                var furniture = models![i];
                if (!furniture) continue;
                int id = furniture.ID;
                if (!known.Add(id)) duplicates.Add(id);
                var model = furniture.TryCast<RackSO>();
                if (!model) continue;
                ++racks;
                unmeasured.Add(id);
                int sale = listed == null ? -1 : listed.Contains(id) ? 1 : 0;
                if (sale != 1) unlisted.Add(id);
                string entry = FormattableString.Invariant(
                    $"Rack survey id={id} cost={model!.Cost} main={(model.IsMainFurniture ? 1 : 0)} listed={sale}");
                try { entry += Measure(model.FurniturePrefab); }
                catch (Exception) { ++errors; }
                log(entry);
            }
            catch (Exception) { ++errors; }
        }
        // A sales row or placed rack only carries a model ID. Do not attribute
        // it to an ambiguous catalogue entry, even if the other entry is not a rack.
        foreach (int id in duplicates)
            if (unmeasured.Remove(id))
            {
                unlisted.Remove(id);
                log($"Rack survey id={id} ambiguous=1");
            }
        log($"Rack survey furniture={count} racks={racks} errors={errors}");
        return true;
    }

    // Membership of a populated sales list, not proof that purchase is unlocked.
    private HashSet<int>? ListedModels(long now)
    {
        var ids = new HashSet<int>();
        try
        {
            // A PC may build a new viewer while an empty template still exists.
            // Don't repeatedly search the whole scene while the PC is closed.
            if (nextSearch == 0 || (now >= nextSearch && ComputerOpen()))
            {
                nextSearch = now + 15_000;
                viewers.Clear();
                foreach (var viewer in Object.FindObjectsOfType<FurnituresViewer>(true))
                    if (viewer) viewers.Add(viewer);
            }
            foreach (var viewer in viewers)
            {
                if (!viewer) continue;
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

    private static bool ComputerOpen()
    {
        var player = PlayerManager.HasInstance ? PlayerManager.Instance.LocalPlayer : null;
        var interaction = player ? player!.ComputerInteraction : null;
        var pc = interaction ? interaction!.m_Computer : null;
        return pc && pc!.m_IsOpen;
    }

    private void Placed(Action<string> log)
    {
        var racks = RackManager.HasInstance ? RackManager.Instance.m_Racks : null;
        int count = racks?.Count ?? 0;
        // Only a few manager entries per sample, even in a large warehouse.
        for (int i = 0; i < Math.Min(count, 16) && unmeasured.Count != 0; ++i)
        {
            if (cursor >= count) cursor = 0;
            var rack = racks![cursor++];
            if (!rack || !rack.isActiveAndEnabled || !unmeasured.Contains(rack.m_ID) ||
                !rack.m_PlacingMode || rack.m_PlacingMode.m_PlacingMode ||
                rack.m_RackSlots is not { Length: > 0 } slots || rack.m_RackData == null) continue;

            var unique = new HashSet<int>();
            int owned = 0, approaches = 0, matched = 0;
            var stored = rack.m_RackData.RackSlots;
            for (int j = 0; j < slots.Length; ++j)
            {
                var slot = slots[j];
                if (!slot || !unique.Add(slot.GetInstanceID())) continue;
                if (slot.m_Rack == rack) ++owned;
                if (slot.m_InteractionPosition) ++approaches;
                if (stored != null && j < stored.Count && slot.m_Data != null &&
                    stored[j]?.Pointer == slot.m_Data.Pointer) ++matched;
            }
            var network = rack.m_NetworkRack;
            var view = rack.m_PhotonView;
            bool linked = network && view && network.m_Rack == rack && network.m_PhotonView == view;
            unmeasured.Remove(rack.m_ID);
            log($"Rack placed id={rack.m_ID} slots={slots.Length} unique={unique.Count} owned={owned} approaches={approaches}" +
                $" stored={stored?.Count ?? -1} matched={matched} sameModel={(rack.m_RackData.FurnitureID == rack.m_ID ? 1 : 0)}" +
                $" networkRef={(network ? 1 : 0)} viewRef={(view ? 1 : 0)} linked={(linked ? 1 : 0)}");
        }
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
        // Hierarchy count is a structural hint only. It does not replace the
        // runtime slot array, whose order and contents must match RackData.
        var children = prefab.GetComponentsInChildren<RackSlot>(true);
        int approaches = 0;
        foreach (var slot in children)
            if (slot && slot.m_InteractionPosition) ++approaches;
        counts += $" slots={slots?.Length ?? -1} children={children.Length} approaches={approaches}";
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
