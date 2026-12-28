extern alias unity;

using System.Collections.Generic;
using AllInOne.Core.Racks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackModel
{
    private static void BindSlots(Section left, Section right)
    {
        var rack = left.Rack;
        int count = left.Slots.Length;
        var slots = new Il2CppReferenceArray<RackSlot>(checked(2 * count));
        var labels = new HashSet<int>();
        var data = new RackData { FurnitureID = XlRackSpec.Id, RackSlots = new() };
        foreach (var side in new[] { left, right })
        {
            // Never turn a live or stocked instance into a catalogue template.
            Require(side.Rack.m_RackData?.RackSlots is not { Count: > 0 });
            var masks = side.Root.GetComponentsInChildren<RackLabelMaskController>(true);
            var bySlot = new Dictionary<int, RackLabelMaskController>();
            var renderers = new HashSet<int>();
            foreach (var mask in masks)
            {
                Require(side.Contains(mask.m_Renderer) && renderers.Add(mask.m_Renderer.GetInstanceID()) &&
                    (!mask.m_PlacingMode || mask.m_PlacingMode == side.Mode));
                mask.m_PlacingMode = left.Mode;
                var members = mask.m_RackSlot;
                if (members == null || members.Length == 0)
                {
                    // One native atlas for this bay. Never give a single mask
                    // a 2N array, its shader has the original icon capacity.
                    Require(masks.Length == 1);
                    members = mask.m_RackSlot = side.Slots;
                }
                foreach (var member in members)
                    Require(side.Contains(member) && bySlot.TryAdd(member.GetInstanceID(), mask));
            }
            Require(bySlot.Count == count);
            for (int i = 0; i < count; i++)
            {
                var slot = side.Slots[i];
                var label = slot.m_Label;
                if (!label)
                {
                    var children = slot.gameObject.GetComponentsInChildren<Label>(true);
                    Require(children.Length == 1);
                    label = children[0];
                }
                Require(side.Contains(label) && labels.Add(label.GetInstanceID()) &&
                    (!label.m_RackSlot || label.m_RackSlot == slot) &&
                    (!label.m_Renderer || side.Contains(label.m_Renderer)));
                label.m_RackSlot = slot;
                slot.m_Label = label;
                var mask = bySlot[slot.GetInstanceID()];
                Require(!slot.m_LabelMaskController || slot.m_LabelMaskController == mask);
                slot.m_LabelMaskController = mask;
                Require(slot.m_Boxes is not { Count: > 0 } && slot.m_Buckets is not { Count: > 0 } &&
                    slot.m_Data?.RackedBoxDatas is not { Count: > 0 });
                slot.m_Boxes = new();
                slot.m_Buckets = new();
                slot.m_Data = new RackSlotData { RackedBoxDatas = new() };
                slot.m_Rack = rack;
                slots[data.RackSlots.Count] = slot;
                data.RackSlots.Add(slot.m_Data);
            }
        }
        rack.m_RackSlots = slots;
        // Preserve the native lazy initialization path for templates without data.
        if (rack.m_RackData != null) rack.m_RackData = data;
    }

    private static void VerifySlots(Section left, Vector3 half)
    {
        var slots = left.Rack.m_RackSlots;
        var children = left.Root.GetComponentsInChildren<RackSlot>(true);
        int count = left.Slots.Length;
        Require(children.Length == slots.Length && slots.Length == 2 * count);
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            Require(children[i] == slot && slot.m_Rack == left.Rack && slot.m_Label.m_RackSlot == slot &&
                left.Contains(slot.m_InteractionPosition));
            if (i < count) continue;
            var first = slots[i - count];
            Require((slot.transform.position - first.transform.position - half * 2).magnitude < .001f &&
                (slot.m_InteractionPosition.position - first.m_InteractionPosition.position - half * 2).magnitude < .001f &&
                (slot.m_Label.transform.position - first.m_Label.transform.position - half * 2).magnitude < .001f &&
                slot.m_InteractionPosition != first.m_InteractionPosition && slot.m_Data.Pointer != first.m_Data.Pointer &&
                slot.m_Boxes.Pointer != first.m_Boxes.Pointer &&
                slot.m_LabelMaskController != first.m_LabelMaskController &&
                slot.m_LabelMaskController.m_Renderer != first.m_LabelMaskController.m_Renderer);
        }
    }
}
