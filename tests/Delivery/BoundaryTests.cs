extern alias unity;

using System;
using AllInOne.Mod.Delivery;
using unity::UnityEngine;

static class BoundaryTests
{
    private static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception(test);
    }

    public static void Run()
    {
        var saved = StorageStreet.Instance;
        var street = StorageStreet.Instance = new StorageStreet { m_RestockableArea = (10, 6) };
        var boundary = new StreetBoundary();
        var original = StreetBoundary.Read(street);
        var wider = new DeliveryArea(-6, -3, 12, 6);
        var other = new StorageStreet { m_RestockableArea = (10, 6) };
        try
        {
            foreach (var invalid in new[] { new DeliveryArea(float.NaN, 0, 10, 6),
                new(-5, -3, float.PositiveInfinity, 6), new(-5, -3, 5, 6), new(-22, -3, 28, 6),
                new(4097, -3, 10, 6), new(-5, -3, 129, 6) })
                Check(!boundary.TrySet(street, invalid) && StreetBoundary.Read(street) == original,
                    "non-finite, truncated, shifted or oversize rectangle");

            street.Predicate = p => Math.Abs(p.x) < 5 && Math.Abs(p.z) < 3 && !(p.x > 4 && p.z > 2);
            Check(!boundary.TrySet(street, wider) && StreetBoundary.Read(street) == original,
                "accepted clipped corner");
            street.Predicate = null;
            try
            {
                boundary.TrySet(street, wider, () => true, () => throw new InvalidOperationException());
                throw new Exception("commit did not run");
            }
            catch (InvalidOperationException)
            {
                Check(StreetBoundary.Read(street) == original && boundary.Area == null,
                    "failed pre-spawn assignment kept trial area");
            }
            foreach (bool valid in new[] { true, false })
            {
                bool result = boundary.TrySet(street, wider, () =>
                {
                    street.m_RestockableArea = (18, 14);
                    return valid;
                });
                Check(!result && street.m_RestockableArea.width == 18 && boundary.Area == null,
                    "overwrote another writer during validation");
                street.m_RestockableArea = (10, 6);
            }
            Check(boundary.TrySet(street, wider), "failed to set first area");
            StorageStreet.Instance = other;
            Check(boundary.TrySet(other, wider) && StreetBoundary.Read(street) == original,
                "leaked previous live street");
            boundary.Reset();
            Check(StreetBoundary.Read(other) == original, "did not reset new street");
            Check(boundary.TrySet(other, wider), "failed second install");
            other.m_RestockableArea = (18, 14);
            boundary.Reset();
            Check(other.m_RestockableArea.width == 18, "reset a foreign area");
            Console.WriteLine("PASS invalid area, clipped corner, rollback, concurrent writer, replacement scene and reset");
        }
        finally { StorageStreet.Instance = saved; }
    }
}
