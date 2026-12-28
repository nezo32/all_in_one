extern alias unity;

using System;
using unity::UnityEngine;

namespace AllInOne.Mod.Delivery;

// Own only the rectangle installed on this particular street. Never restore an
// old scene's rectangle over another writer's value, even on the same object.
internal sealed class StreetBoundary
{
    internal const float MaxGrowth = 16;
    private StorageStreet? owner;
    private DeliveryArea original;
    public DeliveryArea? Area { get; private set; }

    public static DeliveryArea Read(StorageStreet street)
    {
        var r = street.m_RestockableArea;
        return new DeliveryArea(r.x, r.y, r.width, r.height);
    }

    public bool Installed(StorageStreet street) =>
        owner == street && Area is { } area && Read(street) == area;

    public DeliveryArea Baseline(StorageStreet street) => Installed(street) ? original : Read(street);

    // The native predicate uses InverseTransformPoint. Validate that this
    // build really uses the Rect as local X/Z, including its origin. No
    // writes or replacement of the native predicate during calibration.
    public static bool Calibrated(StorageStreet street, DeliveryArea area)
    {
        if (!area.IsValid || Read(street) != area) return false;
        var frame = street.transform;
        bool Inside(float x, float z)
        {
            var p = frame.TransformPoint(new Vector3(x, 0, z));
            return float.IsFinite(p.sqrMagnitude) && street.IsWithinRestockableArea(p);
        }

        const float margin = .005f;
        float x = area.X + area.Width / 2, z = area.Z + area.Height / 2;
        if (!Inside(x, z)) return false;
        foreach (int sign in new[] { -1, 1 })
        {
            if (!Edge(sign, true, area.Width) || !Edge(sign, false, area.Height)) return false;
            float cornerX = sign < 0 ? area.X + margin : area.Right - margin;
            if (!Inside(cornerX, area.Z + margin) || !Inside(cornerX, area.Front - margin)) return false;
        }
        return true;

        bool Edge(int sign, bool horizontal, float span)
        {
            bool Hit(float distance) => horizontal ? Inside(x + sign * distance, z) :
                Inside(x, z + sign * distance);
            float low = 0, high = span / 2 + margin;
            if (Hit(high) || !Hit(span / 2 - margin)) return false;
            for (int i = 0; i < 18; i++)
            {
                float mid = (low + high) * .5f;
                if (Hit(mid)) low = mid;
                else high = mid;
            }
            return MathF.Abs((low + high - span) / 2) < .002f;
        }
    }

    public bool TrySet(StorageStreet street, DeliveryArea next, Func<bool>? verify = null, Action? commit = null)
    {
        if (!next.IsValid || !StorageStreet.HasInstance || street == null ||
            street != StorageStreet.Instance) return false;
        var before = Read(street);
        if (Installed(street) && before == next)
        {
            if (verify?.Invoke() == false || !StorageStreet.HasInstance ||
                street != StorageStreet.Instance || !Installed(street)) return false;
            commit?.Invoke();
            return true;
        }
        var basis = Baseline(street);
        if ((Area is { } old && (!next.Contains(old) ||
                owner == street && before != old && before != original)) || !next.Contains(before) ||
            basis.X - next.X > MaxGrowth || basis.Z - next.Z > MaxGrowth ||
            next.Right - basis.Right > MaxGrowth || next.Front - basis.Front > MaxGrowth ||
            !Calibrated(street, before)) return false;

        bool committed = false;
        try
        {
            Write(street, next);
            if (!Calibrated(street, next) || verify?.Invoke() == false ||
                !StorageStreet.HasInstance || StorageStreet.Instance != street || Read(street) != next)
                return false;
            if (owner != null && owner != street && Installed(owner)) Write(owner, original);
            commit?.Invoke();
            owner = street;
            original = basis;
            Area = next;
            committed = true;
            return true;
        }
        finally
        {
            if (!committed && street != null && Read(street) == next) Write(street, before);
        }
    }

    public void Reset()
    {
        try
        {
            if (owner != null && Installed(owner)) Write(owner, original);
        }
        finally { Area = null; owner = null; }
    }

    private static void Write(StorageStreet street, DeliveryArea area) =>
        street.m_RestockableArea = new Rect(area.X, area.Z, area.Width, area.Height);
}
