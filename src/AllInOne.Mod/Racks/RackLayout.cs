using System;
using System.Collections.Generic;
using AllInOne.Core.Persistence;

namespace AllInOne.Mod.Racks;

// RackData has a furniture model and transform, but no persistent instance ID.
// Only the key crosses a save boundary. The live instance guards against replacing
// a section in the same spot, even if Photon reuses its view.
internal readonly record struct RackAnchor(string Key, int View, int Instance)
{
    public static string? Placement(int model, int slots, float x, float y, float z, float forwardX, float forwardZ)
    {
        if (slots <= 0 || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) ||
            !(forwardX * forwardX + forwardZ * forwardZ is > .99f and < 1.01f)) return null;
        // Millimetres and horizontal direction, insensitive to quaternion sign,
        // native float roundoff, locale, labels and box contents.
        static int Unit(float value) => checked((int)Math.Round(value * 1000d));
        if (Math.Abs(x) > 1e6f || Math.Abs(y) > 1e6f || Math.Abs(z) > 1e6f) return null;
        return FormattableString.Invariant($"xl1/{model}/{slots}/{Unit(x)}/{Unit(y)}/{Unit(z)}/{Unit(forwardX)}/{Unit(forwardZ)}");
    }
}

internal sealed class RackIndex
{
    private readonly Dictionary<string, RackAnchor> positions = new(StringComparer.Ordinal);
    private readonly Dictionary<int, RackAnchor> views = new();

    public void Add(RackAnchor anchor)
    {
        // A repeated list entry for the same live object is unambiguous.
        if (positions.TryGetValue(anchor.Key, out var previous) && previous == anchor) return;
        if (!positions.TryAdd(anchor.Key, anchor)) positions[anchor.Key] = default;
        if (!views.TryAdd(anchor.View, anchor)) views[anchor.View] = default;
    }

    public bool Unique(int view, out RackAnchor anchor) =>
        views.TryGetValue(view, out anchor) && anchor.View > 0 && positions[anchor.Key] == anchor;

    // A half not yet spawned is allowed to arrive later. Once seen, a moved,
    // missing, replaced or ambiguous half cancels the selection permanently.
    public bool Observe(string key, ref RackAnchor? seen)
    {
        if (!positions.TryGetValue(key, out var current)) return seen == null;
        if (current.View <= 0 || views[current.View] != current || (seen != null && seen != current))
            return false;
        seen = current;
        return true;
    }
}

// The host keeps the player's choices, including those awaiting native furniture.
// Clients only receive the projection onto current Photon views via RackPairs.
internal sealed class RackLayout
{
    private sealed class Choice
    {
        public readonly (string Left, string Right) Keys;
        public RackAnchor? Left, Right;
        public RackPair Active;

        public Choice((string Left, string Right) keys) => Keys = keys;
        public bool Uses(string key) => Keys.Left == key || Keys.Right == key;
    }

    private readonly List<Choice> choices = new();
    public RackPairs Pairs { get; }
    public bool HasChoices => choices.Count != 0;

    public RackLayout(ShopState? state = null, int previousRevision = 0)
    {
        // Also publish an empty baseline when reloading within the same room.
        Pairs = new RackPairs(state == null ? 0 : checked(previousRevision + 1));
        if (state != null)
            foreach (var keys in state.Racks) choices.Add(new Choice(keys));
    }

    public void Capture(ShopState state)
    {
        state.Racks.Clear();
        foreach (var choice in choices) state.Racks.Add(choice.Keys);
    }

    public bool Apply(ReadOnlySpan<byte> request, Func<RackIndex?> scan, Func<RackPair, bool> compatible)
    {
        // RackPairs validates the command, revision and occupancy before calling
        // this predicate. Only an explicit join may replace pending choices.
        bool Join(RackPair pair)
        {
            var index = scan();
            if (index == null || !index.Unique(pair.Left, out var left) ||
                !index.Unique(pair.Right, out var right) || !compatible(pair)) return false;
            bool Overlaps(Choice c) => c.Uses(left.Key) || c.Uses(right.Key);
            if (choices.Exists(c => c.Active.Valid && Overlaps(c)) ||
                (choices.Count >= RackPairs.MaxPairs && !choices.Exists(Overlaps))) return false;
            choices.RemoveAll(Overlaps);
            choices.Add(new Choice((left.Key, right.Key)) { Left = left, Right = right, Active = pair });
            return true;
        }

        if (!Pairs.Apply(request, Join)) return false;
        choices.RemoveAll(c => c.Active.Valid && !Pairs.Contains(c.Active));
        return true;
    }

    public void Reconcile(RackIndex index, Func<RackPair, bool?> compatible)
    {
        for (int i = choices.Count - 1; i >= 0; --i)
        {
            var choice = choices[i];
            if (index.Observe(choice.Keys.Left, ref choice.Left) &&
                index.Observe(choice.Keys.Right, ref choice.Right))
            {
                if (choice.Left == null || choice.Right == null) continue;
                var pair = new RackPair(choice.Left.Value.View, choice.Right.Value.View);
                bool? fits = compatible(pair);
                // Both anchors are still unique and unchanged. A temporarily
                // unavailable view hides the frame without undoing the join.
                if (fits == null) continue;
                if (fits == true && (choice.Active.Valid || Pairs.Apply(Pairs.Edit(pair, true), _ => true)))
                {
                    choice.Active = pair;
                    continue;
                }
            }
            if (choice.Active.Valid) Pairs.Remove(choice.Active);
            choices.RemoveAt(i);
        }
    }
}
