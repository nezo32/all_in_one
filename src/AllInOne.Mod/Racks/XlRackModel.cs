extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Racks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

// Build under an inactive parent. Awake/OnEnable must never register a temporary
// section. The actual prefab has activeSelf=true so a native spawn can wake it.
internal static partial class XlRackModel
{
    internal const string PrefabName = "AllInOne.Rack.XL.27105";
    private static readonly Dictionary<int, (RackSO Model, GameObject Owner)> owned = new();

    internal static bool TryBuild(RackSO source, out RackSO model, out int slotsPerSection, out Vector3 halfOffset) =>
        TryBuild(source, source ? source.FurniturePrefab : null!, out model, out slotsPerSection, out halfOffset);

    // A multiplayer pool can supply a different template with the native network
    // bindings. Never graft Photon components onto the solo prefab.
    internal static bool TryBuild(RackSO source, GameObject template, out RackSO model,
        out int slotsPerSection, out Vector3 halfOffset)
    {
        model = null!;
        slotsPerSection = 0;
        halfOffset = default;
        GameObject? owner = null;
        RackSO? copy = null;
        try
        {
            if (!source || source.ID != XlRackSpec.BaseId || !template || !source.FurniturePrefab ||
                !(source.Cost > 0) || !float.IsFinite(source.Cost * 2)) return false;

            owner = new GameObject(PrefabName + ".Template");
            owner.SetActive(false);
            var left = new Section(template, owner.transform);
            if (template != source.FurniturePrefab)
            {
                // A pool key and ID do not prove vanilla save compatibility.
                // Match a clean copy of the exact solo model before publishing.
                var ordinary = new Section(source.FurniturePrefab, owner.transform);
                Require(left.Networked);
                CheckEquivalent(ordinary, left);
                Object.Destroy(ordinary.Root);
            }
            var right = new Section(template, owner.transform);
            Require(left.Root != right.Root && left.Slots.Length == right.Slots.Length &&
                left.Networked == right.Networked);
            var offset = Join(left, right);
            left.Root.name = PrefabName;
            left.Root.SetActive(true);
            Require(!left.Root.activeInHierarchy);

            copy = Object.Instantiate((Object)source).TryCast<RackSO>();
            Require(copy && copy != source);
            copy!.name = PrefabName;
            copy.ID = XlRackSpec.Id;
            copy.Cost = source.Cost * 2;
            copy.FurniturePrefab = left.Root;
            Require(copy.ID == XlRackSpec.Id && copy.Cost == source.Cost * 2 && copy.FurniturePrefab == left.Root);
            owned.Add(copy.GetInstanceID(), (copy, owner));
            model = copy;
            slotsPerSection = left.Slots.Length;
            halfOffset = offset;
            return true;
        }
        catch (Exception)
        {
            // An unknown layout or IL2CPP failure cannot leak a half-built SKU.
            if (copy && copy != source) Object.Destroy(copy!);
            if (owner) Object.Destroy(owner!);
            return false;
        }
    }

    internal static void Release(RackSO model)
    {
        if (model is null || !owned.TryGetValue(model.GetInstanceID(), out var entry) || entry.Model != model) return;
        owned.Remove(model.GetInstanceID());
        if (entry.Owner) Object.Destroy(entry.Owner);
        if (entry.Model) Object.Destroy(entry.Model);
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Unsupported XL rack template.");
    }

    private sealed class Section
    {
        internal readonly GameObject Root;
        internal readonly Rack Rack;
        internal readonly FurniturePlacingMode Mode;
        internal readonly FurnitureSnapPointSetup? Snap;
        internal readonly Il2CppReferenceArray<RackSlot> Slots;
        internal readonly bool Networked;

        internal Section(GameObject source, Transform owner)
        {
            Root = Object.Instantiate((Object)source, owner, false).TryCast<GameObject>()!;
            Require(Root && Root != source && Root.transform.parent == owner && !Root.activeInHierarchy);
            Rack = Single<Rack>();
            Mode = Single<FurniturePlacingMode>();
            Require(Rack.gameObject == Root && Rack.m_ID == XlRackSpec.BaseId &&
                (!Rack.m_PlacingMode || Rack.m_PlacingMode == Mode) && !Mode.m_PlacingMode);
            Rack.m_PlacingMode = Mode;
            var snaps = Root.GetComponentsInChildren<FurnitureSnapPointSetup>(true);
            Require(snaps.Length <= 1);
            Snap = snaps.Length == 1 ? snaps[0] : null;
            var views = Root.GetComponentsInChildren<PhotonView>(true);
            var networks = Root.GetComponentsInChildren<NetworkRack>(true);
            Require(views.Length == networks.Length && views.Length <= 1);
            Networked = views.Length == 1;
            if (Networked)
            {
                var network = networks[0];
                var view = views[0];
                Require((!network.m_Rack || network.m_Rack == Rack) &&
                    (!network.m_PhotonView || network.m_PhotonView == view) &&
                    (!Mode.m_ParentPhotonView || Mode.m_ParentPhotonView == view) &&
                    (!Rack.m_PhotonView || Rack.m_PhotonView == view) &&
                    (!Rack.m_NetworkRack || Rack.m_NetworkRack == network));
                network.m_Rack = Rack;
                Rack.m_NetworkRack = network;
                Rack.m_PhotonView = network.m_PhotonView = view;
                Mode.m_ParentPhotonView = view;
            }
            else Require(!Rack.m_NetworkRack && !Rack.m_PhotonView && !Mode.m_ParentPhotonView);
            Slots = ReadSlots();
            Rack.m_RackSlots = Slots;
        }

        internal T Single<T>() where T : Component
        {
            var components = Root.GetComponentsInChildren<T>(true);
            Require(components.Length == 1 && components[0]);
            return components[0];
        }

        internal bool Contains(Component? part) => part && part!.transform.IsChildOf(Root.transform);

        private Il2CppReferenceArray<RackSlot> ReadSlots()
        {
            var children = Root.GetComponentsInChildren<RackSlot>(true);
            var listed = Rack.m_RackSlots;
            Require(children.Length > 0 && (listed == null || listed.Length == children.Length));
            var ids = new HashSet<int>();
            for (int i = 0; i < children.Length; i++)
            {
                var slot = children[i];
                Require(slot && ids.Add(slot.GetInstanceID()) && (!slot.m_Rack || slot.m_Rack == Rack) &&
                    Contains(slot.m_InteractionPosition) && slot.m_InteractionPosition != Root.transform &&
                    (listed == null || listed[i] == slot));
                for (var node = slot.transform; node != Root.transform; node = node.parent)
                    Require(node.gameObject.activeSelf);
            }
            // Rack.Initialize may enumerate the children again. Do not accept
            // contradictory orderings, even if the two sets happen to match.
            return new Il2CppReferenceArray<RackSlot>(children.ToArray());
        }
    }
}
