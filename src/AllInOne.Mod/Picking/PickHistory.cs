using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;

namespace AllInOne.Mod.Picking;

// The native world save has a TaggedOrderID only after sealing. Coordinates and
// product counts alone cannot establish ownership of an unlabelled bag.
internal enum PickStage : byte { Review, Loose, Sealed }

internal sealed class PickCheckpoint
{
    public PickStage Stage { get; }
    public Dictionary<int, (int Requested, int Collected)> Lines { get; } = new();

    public PickCheckpoint(PickStage stage) => Stage = stage;

    public static PickCheckpoint Read(PickProgress progress)
    {
        var result = new PickCheckpoint(progress.Order.Status == OnlineOrderStatus.Packed
            ? PickStage.Sealed : PickStage.Loose);
        foreach (var pair in progress.Order.Requested)
            result.Lines.Add(pair.Key, (pair.Value, progress.InBag(pair.Key)));
        return result;
    }

    public bool CanResume(IReadOnlyDictionary<int, int> requested, IReadOnlyDictionary<int, int> contents)
    {
        if (Stage != PickStage.Sealed || Lines.Count == 0 || Lines.Count != requested.Count ||
            Lines.Count != contents.Count) return false;
        foreach (var (id, line) in Lines)
            if (line.Collected != line.Requested || requested.GetValueOrDefault(id) != line.Requested ||
                contents.GetValueOrDefault(id) != line.Collected) return false;
        return true;
    }
}

internal sealed class PickHistory
{
    private const byte Version = 1;
    private const int Limit = 1024 * 1024;
    private static readonly ConditionalWeakTable<ShopLedger, PickHistory> Shops = new();
    private readonly HashSet<PickTicket> touched = new();
    private readonly Dictionary<PickTicket, PickCheckpoint> pending = new();
    public int? ReviewOrder { get; private set; }

    public static PickHistory For(ShopLedger ledger) => Shops.GetOrCreateValue(ledger);
    public bool Touched(PickTicket ticket) => touched.Contains(ticket);
    public PickCheckpoint? Pending(PickTicket ticket) => pending.GetValueOrDefault(ticket);

    // Review is rebuilt from live, unexpired orders, independently of which
    // order the worker happens to visit first on this scan.
    public void BeginScan() => ReviewOrder = null;
    public void Review(PickTicket ticket)
    {
        if (pending.ContainsKey(ticket)) ReviewOrder ??= ticket.Id;
    }

    public void Mark(PickTicket ticket)
    {
        if (!Touched(ticket) && touched.Count >= 65536)
            throw new InvalidOperationException("Picker history full");
        touched.Add(ticket);
        pending[ticket] = new PickCheckpoint(PickStage.Review);
    }

    public void Record(PickTicket ticket, PickCheckpoint checkpoint)
    {
        touched.Add(ticket);
        pending[ticket] = checkpoint;
    }

    public void Complete(PickTicket ticket) => pending.Remove(ticket);

    // A synchronous save can be requested *inside* a native mutation. In
    // that interval even a previously confirmed seal must not be replayed.
    public bool Attempt(PickTicket ticket, Func<bool> apply)
    {
        bool previous = Touched(ticket);
        var checkpoint = Pending(ticket);
        Mark(ticket);
        if (apply()) return true;
        // Only a verified no-op may restore the preceding checkpoint.
        if (!previous) touched.Remove(ticket);
        if (checkpoint == null) pending.Remove(ticket);
        else pending[ticket] = checkpoint;
        return false;
    }

    public void Capture(ShopState state)
    {
        state.Tickets.Clear();
        foreach (var ticket in touched) state.Tickets.Add((ticket.Id, ticket.Day, ticket.Time));
        state.PickerUncertain = false;
        state.PickerState = Array.Empty<byte>();
        if (pending.Count == 0) return;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Version);
        writer.Write(pending.Count);
        foreach (var (ticket, checkpoint) in pending)
        {
            if (stream.Length + 17 + 12L * checkpoint.Lines.Count > Limit)
            {
                // Preserve every ticket even if the optional details cannot fit.
                state.PickerUncertain = true;
                return;
            }
            writer.Write(ticket.Id);
            writer.Write(ticket.Day);
            writer.Write(ticket.Time);
            writer.Write((byte)checkpoint.Stage);
            writer.Write(checkpoint.Lines.Count);
            foreach (var (id, line) in checkpoint.Lines)
            {
                writer.Write(id);
                writer.Write(line.Requested);
                writer.Write(line.Collected);
            }
        }
        state.PickerState = stream.ToArray();
    }

    public void Restore(ShopState state)
    {
        BeginScan();
        touched.Clear();
        pending.Clear();
        foreach (var (id, day, time) in state.Tickets) touched.Add(new PickTicket(id, day, time));
        if (state.PickerUncertain)
        {
            RequireReview();
            return;
        }
        if (state.PickerState.Length == 0) return;
        try
        {
            using var stream = new MemoryStream(state.PickerState, false);
            using var reader = new BinaryReader(stream);
            if (stream.Length > Limit || reader.ReadByte() != Version) throw new InvalidDataException();
            int count = reader.ReadInt32();
            if (count <= 0 || count > touched.Count) throw new InvalidDataException();
            for (int i = 0; i < count; i++)
            {
                var ticket = new PickTicket(reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle());
                var stage = (PickStage)reader.ReadByte();
                var checkpoint = new PickCheckpoint(stage);
                int length = reader.ReadInt32();
                if (!touched.Contains(ticket) || !pending.TryAdd(ticket, checkpoint) ||
                    stage > PickStage.Sealed || length < 0 || length > (stream.Length - stream.Position) / 12 ||
                    (length == 0) != (stage == PickStage.Review)) throw new InvalidDataException();
                for (int j = 0; j < length; j++)
                {
                    int id = reader.ReadInt32(), requested = reader.ReadInt32(), collected = reader.ReadInt32();
                    if (id < 0 || requested <= 0 || collected < 0 || collected > requested ||
                        (stage == PickStage.Sealed && collected != requested) ||
                        !checkpoint.Lines.TryAdd(id, (requested, collected))) throw new InvalidDataException();
                }
            }
            if (stream.Position != stream.Length) throw new InvalidDataException();
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
        {
            RequireReview();
        }
    }

    private void RequireReview()
    {
        // A bad progress blob must not poison new, unrelated orders on every
        // later load. Keep the fallback specific to the original tickets.
        pending.Clear();
        foreach (var ticket in touched) pending.Add(ticket, new PickCheckpoint(PickStage.Review));
    }
}
