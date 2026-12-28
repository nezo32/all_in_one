using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AllInOne.Core.Employees;

namespace AllInOne.Core.Persistence;

internal static class SaveCodec
{
    private const int Magic = 0x534f4941; // AIOS
    private const int AreaVersion = 3;
    private const int ChecksumLength = 32;
    private const int MaxEntries = ShopLedger.MaxEntries, MaxIdBytes = ShopLedger.MaxIdBytes, MaxPairs = 512;
    private const int MaxProgress = 1024 * 1024;
    private const int LegacyMaxSize = 8 * 1024 * 1024;
    // Each upgrade must accommodate even a full checkpoint of the previous version.
    private const int V2MaxSize = LegacyMaxSize + sizeof(long);
    internal const int MaxSize = V2MaxSize + 4 * sizeof(float);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException();
    }

    private static void Validate(ShopState state)
    {
        Require(state.OrderLimit >= 0 && state.UnloadingLimit >= 0 &&
            state.DailyBudget >= 0 && state.MinimumBalance >= 0 && state.Spent >= 0 &&
            (state.Day.HasValue ? state.Day >= 0 : state.Spent == 0));
        Require(state.SupplyRevision >= 0 && (!state.SupplyPending || state.SupplyRevision > 0));
        if (state.UnloadingArea is { } area)
            Require(Math.Abs(area.X) <= 4096 && Math.Abs(area.Z) <= 4096 &&
                area.Width is >= 0.1f and <= 128 && area.Height is >= 0.1f and <= 128);
        // Lowering a budget below today's spending must not invalidate the snapshot.
        Require(state.Placed.Count <= MaxEntries && state.Invoices.Count <= MaxEntries &&
            state.Tickets.Count <= MaxEntries && state.Racks.Count <= MaxPairs &&
            state.PickerState != null && state.PickerState.Length <= MaxProgress);
        foreach (var ticket in state.Tickets)
            Require(ticket.Day >= 0 && float.IsFinite(ticket.Time));
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in state.Racks)
            Require(used.Add(pair.Left) && used.Add(pair.Right));
    }

    internal static byte[] Encode(SaveKey key, ShopState state)
    {
        Validate(state);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        writer.Write(state.UnloadingArea.HasValue ? AreaVersion : 2);
        writer.Write(Encoding.ASCII.GetBytes(key.Token));
        writer.Write(state.OrderLimit);
        writer.Write(state.UnloadingLimit);
        writer.Write(state.DailyBudget);
        writer.Write(state.MinimumBalance);
        writer.Write((byte)((state.Roster.BuyerHired ? 1 : 0) | (state.Roster.PickerHired ? 2 : 0) |
            (state.Uncertain ? 4 : 0) | (state.PickerUncertain ? 8 : 0) | (state.SupplyPending ? 16 : 0)));
        writer.Write(state.Roster.BuyerPaidPeriod ?? -1);
        writer.Write(state.Roster.PickerPaidPeriod ?? -1);
        writer.Write(state.Day ?? -1);
        writer.Write(state.Spent);
        WriteIds(writer, state.Placed);
        WriteIds(writer, state.Invoices);
        writer.Write(state.Tickets.Count);
        foreach (var ticket in state.Tickets)
        {
            writer.Write(ticket.Id);
            writer.Write(ticket.Day);
            writer.Write(ticket.Time);
        }
        writer.Write(state.PickerState.Length);
        writer.Write(state.PickerState);
        writer.Write(state.Racks.Count);
        foreach (var pair in state.Racks)
        {
            WriteId(writer, pair.Left);
            WriteId(writer, pair.Right);
        }
        writer.Write(state.SupplyRevision);
        Require(stream.Length + ChecksumLength <= V2MaxSize);
        if (state.UnloadingArea is { } area)
        {
            writer.Write(area.X);
            writer.Write(area.Z);
            writer.Write(area.Width);
            writer.Write(area.Height);
        }
        using var hash = SHA256.Create();
        writer.Write(hash.ComputeHash(stream.GetBuffer(), 0, (int)stream.Length));
        return stream.ToArray();
    }

    // Probe before applying our size limits. Newer schemas may be larger.
    internal static bool UnknownVersion(BinaryReader reader) =>
        reader.ReadInt32() == Magic && reader.ReadInt32() is < 1 or > AreaVersion;

    internal static SaveRead Decode(SaveKey key, byte[] data, out ShopState? result)
    {
        result = null;
        Require(data.Length >= 8 + ChecksumLength && data.Length <= MaxSize);
        int length = data.Length - ChecksumLength;
        using var stream = new MemoryStream(data, 0, length, false);
        using var reader = new BinaryReader(stream);
        Require(reader.ReadInt32() == Magic);
        int version = reader.ReadInt32();
        if (version is < 1 or > AreaVersion) return SaveRead.Unsupported;
        if (version == 1) Require(data.Length <= LegacyMaxSize);
        if (version == 2) Require(data.Length <= V2MaxSize);
        using var hash = SHA256.Create();
        Require(data.AsSpan(length).SequenceEqual(hash.ComputeHash(data, 0, length)));
        Require(reader.ReadBytes(key.Token.Length).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(key.Token)));
        var state = new ShopState
        {
            OrderLimit = reader.ReadInt32(),
            UnloadingLimit = reader.ReadInt32(),
            DailyBudget = reader.ReadInt64(),
            MinimumBalance = reader.ReadInt64()
        };
        int flags = reader.ReadByte();
        Require(flags < (version == 1 ? 16 : 32));
        state.Roster = new RosterSnapshot((flags & 1) != 0, (flags & 2) != 0, ReadDay(reader), ReadDay(reader));
        state.Uncertain = (flags & 4) != 0;
        state.PickerUncertain = (flags & 8) != 0;
        state.Day = ReadDay(reader);
        state.Spent = reader.ReadInt64();
        ReadIds(reader, state.Placed);
        ReadIds(reader, state.Invoices);
        int count = ReadCount(reader, MaxEntries);
        for (int i = 0; i < count; i++)
            Require(state.Tickets.Add((reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle())));
        state.PickerState = reader.ReadBytes(ReadCount(reader, MaxProgress));
        count = ReadCount(reader, MaxPairs);
        for (int i = 0; i < count; i++)
            state.Racks.Add((ReadId(reader), ReadId(reader)));
        // v1 knew nothing about manual purchases, even before hiring a buyer.
        // Ask for one initial review without stopping wages or the picker.
        state.SupplyPending = version == 1 || (flags & 16) != 0;
        state.SupplyRevision = version == 1 ? 1 : reader.ReadInt64();
        if (version == AreaVersion)
            state.UnloadingArea = (reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        Require(stream.Position == length);
        Validate(state);
        result = state;
        return SaveRead.Loaded;
    }

    private static int? ReadDay(BinaryReader reader)
    {
        int day = reader.ReadInt32();
        Require(day >= -1);
        return day == -1 ? null : day;
    }

    private static int ReadCount(BinaryReader reader, int maximum)
    {
        int count = reader.ReadInt32();
        Require(count >= 0 && count <= maximum);
        return count;
    }

    private static void WriteIds(BinaryWriter writer, HashSet<string> ids)
    {
        writer.Write(ids.Count);
        foreach (var id in ids) WriteId(writer, id);
    }

    private static void WriteId(BinaryWriter writer, string id)
    {
        Require(!string.IsNullOrWhiteSpace(id) && id.Length <= MaxIdBytes &&
            Utf8.GetByteCount(id) <= MaxIdBytes && writer.BaseStream.Position < MaxSize);
        var data = Utf8.GetBytes(id);
        writer.Write((ushort)data.Length);
        writer.Write(data);
    }

    private static void ReadIds(BinaryReader reader, HashSet<string> ids)
    {
        int count = ReadCount(reader, MaxEntries);
        for (int i = 0; i < count; i++) Require(ids.Add(ReadId(reader)));
    }

    private static string ReadId(BinaryReader reader)
    {
        int length = reader.ReadUInt16();
        Require(length <= MaxIdBytes);
        string id = Utf8.GetString(reader.ReadBytes(length));
        Require(!string.IsNullOrWhiteSpace(id));
        return id;
    }
}
