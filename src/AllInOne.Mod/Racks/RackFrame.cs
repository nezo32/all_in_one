extern alias unity;

using System;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using Photon.Pun;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

// Read the placement footprint, never the renderer bounds of a loaded rack.
// The latter can include protruding boxes, labels and interaction canvases.
internal readonly record struct RackSection(int View, RackSize Size, Vector3 Center, Vector3 Side)
{
    // Only placement keys are persisted. Local instance numbers never cross
    // a scene or go on the wire. RackIndex rejects ambiguous live numbers.
    private static int LiveId(Rack rack)
    {
        if (!PhotonAuthority.Current.Native) return rack.OwnNetworkRack ? rack.OwnNetworkRack.ViewId : 0;
        int instance = rack.GetInstanceID();
        return instance == int.MinValue ? 0 : Math.Abs(instance);
    }

    public static bool Read(Rack rack, out RackSection section)
    {
        section = default;
        if (!rack || rack.m_ID == XlRackSpec.Id || !rack.isActiveAndEnabled || rack.IsPlacingMode || !rack.PlacingMode ||
            rack.PlacingMode.IsPlacingMode || LiveId(rack) <= 0 ||
            rack.m_RackSlots is not { Length: > 0 } slots) return false;
        var placement = rack.PlacingMode;
        var box = placement.m_PlacingModeCollider;
        if (!box) box = placement.m_PlacingCollider?.TryCast<BoxCollider>();
        if (!box && placement.PhysicalColliders is { Length: 1 } physical)
            box = physical[0]?.TryCast<BoxCollider>();
        if (box == null || !box) return false;
        var snap = rack.GetComponentInChildren<FurnitureSnapPointSetup>(true);
        var shape = new RackFootprint(rack, box, snap);
        float width = shape.Width;
        if (!float.IsFinite(width) || width <= 0) return false;
        if (shape.SnapWidth > 0 && Math.Abs(shape.SnapWidth - width) < .25f) width = shape.SnapWidth;
        var size = new RackSize(rack.ID, slots.Length, width, shape.Length(Vector3.up),
            shape.Length(Vector3.Cross(shape.Side, Vector3.up)));
        section = new RackSection(LiveId(rack), size, shape.Center, shape.Side);
        return true;
    }

    public bool Fits(RackSection other)
    {
        var gap = other.Center - Center;
        return Size.Fits(other.Size, Math.Abs(Vector3.Dot(gap, Side)), gap.y,
            Vector3.Dot(gap, Vector3.Cross(Side, Vector3.up)), Vector3.Dot(Side, other.Side));
    }

    public static RackIndex? Scan()
    {
        if (!RackManager.HasInstance || RackManager.Instance.m_Racks is not { } racks) return null;
        var index = new RackIndex();
        for (int i = 0; i < racks.Count; i++)
        {
            var rack = racks[i];
            if (!rack || rack.m_ID == XlRackSpec.Id || !rack.isActiveAndEnabled || rack.IsPlacingMode ||
                LiveId(rack) <= 0 || rack.m_RackSlots is not { Length: > 0 } slots) continue;
            var root = rack.transform;
            var p = root.position;
            var f = root.forward;
            var key = RackAnchor.Placement(rack.ID, slots.Length, p.x, p.y, p.z, f.x, f.z);
            if (key != null) index.Add(new RackAnchor(key, LiveId(rack), rack.GetInstanceID()));
        }
        return index;
    }

    public static bool? Inspect(RackPair pair, out RackSection first, out RackSection second)
    {
        first = second = default;
        if (PhotonAuthority.Current.Native)
        {
            if (!RackManager.HasInstance || RackManager.Instance.m_Racks is not { } racks) return null;
            Rack? a = null, b = null;
            for (int i = 0; i < racks.Count; ++i)
            {
                var candidate = racks[i];
                if (!candidate) continue;
                int id = LiveId(candidate);
                if (id == pair.Left)
                {
                    if (a && a != candidate) return false;
                    a = candidate;
                }
                if (id == pair.Right)
                {
                    if (b && b != candidate) return false;
                    b = candidate;
                }
            }
            if (!a || !b || !Read(a!, out first) || !Read(b!, out second)) return null;
            return first.Fits(second);
        }
        var left = PhotonView.Find(pair.Left);
        var right = PhotonView.Find(pair.Right);
        if (!left || !right || !Read(left.GetComponentInChildren<Rack>(), out first) ||
            !Read(right.GetComponentInChildren<Rack>(), out second)) return null;
        return first.View == pair.Left && second.View == pair.Right && first.Fits(second);
    }
}

internal sealed class RackFrame : IDisposable
{
    private readonly GameObject root = new("AllInOne.Rack.XL");
    private readonly RackSection left, right;

    public bool Matches(RackSection first, RackSection second) =>
        root && left == first && right == second;

    public RackFrame(RackSection first, RackSection second)
    {
        left = first;
        right = second;
        try
        {
            root.SetActive(false);
            var side = right.Center - left.Center;
            side.y = 0;
            float width = side.magnitude + left.Size.Width;
            float depth = left.Size.Depth;
            float height = left.Size.Height;
            root.transform.position = (left.Center + right.Center) * .5f;
            root.transform.rotation = Quaternion.LookRotation(Vector3.Cross(side, Vector3.up), Vector3.up);
            var steel = new Color(.05f, .26f, .32f);
            var amber = new Color(1f, .63f, .08f);
            var paint = new MaterialPropertyBlock();
            void Beam(Vector3 pos, Vector3 dimensions, Color color, float angle = 0)
            {
                var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                part.transform.SetParent(root.transform, false);
                var collider = part.GetComponent<Collider>();
                collider.enabled = false;
                Object.Destroy(collider);
                part.transform.localPosition = pos;
                part.transform.localScale = dimensions;
                part.transform.localRotation = Quaternion.Euler(0, 0, angle);
                paint.SetColor("_Color", color);
                paint.SetColor("_BaseColor", color);
                part.GetComponent<Renderer>().SetPropertyBlock(paint);
            }

            float top = height * .5f + .055f;
            foreach (int sign in new[] { -1, 1 })
            {
                float edge = sign * (depth * .5f - .018f);
                Beam(new Vector3(0, top, edge), new Vector3(width, .14f, .05f), steel);
                Beam(new Vector3(0, top - .052f, edge), new Vector3(width, .02f, .055f), amber);
                Beam(new Vector3(0, 0, edge), new Vector3(.05f, height, .046f), steel);
                Beam(new Vector3(sign * (width * .5f - .02f), top, 0), new Vector3(.05f, .14f, depth), steel);
                // Raised XL stamp on the common lintel.
                float face = edge + sign * .032f;
                Beam(new Vector3(sign * .045f, top + .01f, face), new Vector3(.016f, .11f, .012f), amber, 36);
                Beam(new Vector3(sign * .045f, top + .01f, face), new Vector3(.016f, .11f, .012f), amber, -36);
                Beam(new Vector3(sign * -.02f, top + .01f, face), new Vector3(.016f, .092f, .012f), amber);
                Beam(new Vector3(sign * -.048f, top - .028f, face), new Vector3(.065f, .016f, .012f), amber);
            }
            root.SetActive(true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (!root) return;
        root.SetActive(false);
        Object.Destroy(root);
    }
}

