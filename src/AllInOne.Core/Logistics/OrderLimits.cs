using System;

namespace AllInOne.Core;

/// <summary>Zero disables either limit independently. The default value disables both.</summary>
public readonly struct OrderLimits
{
    public int OrderLimit { get; }
    public int ZoneLimit { get; }

    public OrderLimits(int orderLimit, int zoneLimit)
    {
        if (orderLimit < 0) throw new ArgumentOutOfRangeException(nameof(orderLimit));
        if (zoneLimit < 0) throw new ArgumentOutOfRangeException(nameof(zoneLimit));
        OrderLimit = orderLimit;
        ZoneLimit = zoneLimit;
    }

    public bool AllowsOrder(int boxCount) =>
        boxCount >= 0 && (OrderLimit == 0 || boxCount <= OrderLimit);

    // F1b considers only purchases already in the zone, never the incoming batch.
    public bool AllowsZone(int purchasedInZone) =>
        purchasedInZone >= 0 && (ZoneLimit == 0 || purchasedInZone < ZoneLimit);

    public bool Allows(int boxCount, int purchasedInZone) =>
        AllowsOrder(boxCount) && AllowsZone(purchasedInZone);
}
