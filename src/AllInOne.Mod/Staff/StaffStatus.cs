using System;

namespace AllInOne.Mod.Staff;

// The host owns the action and the client can independently fail to render it.
// Neither changes the roster. A lost pose is superseded by the next full pose.
internal sealed class StaffStatus
{
    public const string Missing = "Восстанавливаем модель сотрудника…";
    public const int Limit = 35;
    public StaffPose? Latest { get; private set; }
    public bool Failed { get; set; }
    public string? Action { get; private set; }
    public string? Description(string? route) =>
        Failed || Latest is { Visible: false } ? Missing : route ?? Action;

    // Scale in the plane of the label. A fixed world-space ceiling shrinks
    // the activity to a few pixels at the far end of the visible range.
    public const float LabelHeight = 76;
    public static float LabelScale(float depth, float fov)
    {
        if (!(depth is >= 1.1f and < 7 && fov is > 0 and < 180)) return 0;
        float height = 2 * depth * MathF.Tan(fov * MathF.PI / 360);
        return height * .055f / LabelHeight;
    }

    public static bool Printable(char c) => !char.IsControl(c) && !char.IsSurrogate(c) &&
        c != '<' && c != '>' && c != '\u2028' && c != '\u2029';

    public void Set(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) { Action = null; return; }
        if (message.Length > Limit) message = message[..(Limit - 1)] + "…";
        foreach (char c in message)
            if (!Printable(c)) { Action = null; return; }
        Action = message;
    }

    public bool Receive(StaffPose pose)
    {
        if (Latest.HasValue && Latest.Value.Sequence >= pose.Sequence) return false;
        Latest = pose;
        Action = pose.Activity;
        return true;
    }
}

// Detect a blocked agent by progress along its path, including corners. Recompute
// a full route to a different approach point instead of warping past an obstacle.
internal sealed class RouteWatch
{
    private float best, since;
    public int Detours { get; private set; }

    public void Begin(float now, bool detour)
    {
        Detours = detour ? Detours + 1 : 0;
        since = now;
        best = float.PositiveInfinity;
    }

    public bool Stalled(float remaining, float now)
    {
        if (remaining + .1f < best) { best = remaining; since = now; }
        return now - since >= 3;
    }

    public static bool Separated(float dx, float dz, float radius) =>
        dx * dx + dz * dz >= MathF.Pow(Math.Max(.95f, radius * 2 + .15f), 2);
}
