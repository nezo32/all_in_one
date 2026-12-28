using System;

namespace AllInOne.Mod.Logistics;

// Delivery can observe physical boxes before StorageStreet registers them.
// Keep managed hosts independent of Unity when the game loop isn't running.
internal static class StreetOccupancy
{
    internal static Func<int, int?>? Adjust { get; set; }

    public static int? Count(int? registered)
    {
        if (registered is not int count || count < 0) return null;
        if (Adjust is not { } adjust) return count;
        int? corrected = adjust(count);
        return corrected >= count ? corrected : null;
    }
}
