using System;

namespace AllInOne.Mod.Delivery;

// StorageStreet's local X/Z plane. Never send a world-space bounding box
// for a rotated street, or it will grow again on each round trip.
internal readonly record struct DeliveryArea(float X, float Z, float Width, float Height)
{
    public bool IsValid => MathF.Abs(X) <= 4096 && MathF.Abs(Z) <= 4096 &&
        Width is >= .1f and <= 128 && Height is >= .1f and <= 128;

    internal float Right => X + Width;
    internal float Front => Z + Height;

    internal bool Contains(DeliveryArea inner) => X <= inner.X && Z <= inner.Z &&
        Right >= inner.Right && Front >= inner.Front;
}
