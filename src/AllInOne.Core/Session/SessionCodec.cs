using System;
using AllInOne.Core.Employees;
using static System.Buffers.Binary.BinaryPrimitives;

namespace AllInOne.Core.Session;

/// <summary>Fixed-size Photon payloads. Little-endian integers, GUIDs in .NET byte order.</summary>
public static class SessionCodec
{
    // v1 lacks hire prices and v2 cannot display or confirm a supply review.
    public const byte ProtocolVersion = 3;
    private const byte Request = 1, Command = 2, Snapshot = 3;
    private const int HeaderSize = 5; // AIO, protocol version, message kind
    private const int PrefixSize = HeaderSize + 16 + 8; // room epoch, state version
    private const int CommandSize = PrefixSize + 16 + 1 + 8;
    private const int HireSize = CommandSize + 8 + 8;
    private const int SnapshotSize = PrefixSize + 4 + 4 + 8 + 8 + 1 + 4 + 4 + 8;

    public static byte[] SnapshotRequest() => new byte[] { (byte)'A', (byte)'I', (byte)'O', ProtocolVersion, Request };

    public static bool IsSnapshotRequest(byte[]? data) => Matches(data, Request, HeaderSize);

    private static bool Matches(byte[]? data, byte kind, int length) => data != null && data.Length == length &&
        data[0] == 'A' && data[1] == 'I' && data[2] == 'O' && data[3] == ProtocolVersion && data[4] == kind;

    private static byte[] Create(byte kind, int length, Guid sessionId, long version)
    {
        var data = new byte[length];
        data[0] = (byte)'A';
        data[1] = (byte)'I';
        data[2] = (byte)'O';
        data[3] = ProtocolVersion;
        data[4] = kind;
        sessionId.TryWriteBytes(data.AsSpan(HeaderSize, 16));
        WriteInt64LittleEndian(data.AsSpan(HeaderSize + 16), version);
        return data;
    }

    public static byte[] Encode(SessionCommand command)
    {
        if (!command.IsValid) throw new ArgumentException(nameof(command));
        bool hire = command.Action == SessionAction.Hire;
        var data = Create(Command, hire ? HireSize : CommandSize, command.SessionId, command.ExpectedVersion);
        var payload = data.AsSpan(PrefixSize);
        command.CommandId.TryWriteBytes(payload);
        payload[16] = (byte)command.Action;
        WriteInt64LittleEndian(payload.Slice(17), command.Value);
        if (hire)
        {
            WriteInt64LittleEndian(payload.Slice(25), command.HiringCost);
            WriteInt64LittleEndian(payload.Slice(33), command.DailyWage);
        }
        return data;
    }

    public static bool TryDecodeCommand(byte[]? data, out SessionCommand command)
    {
        command = default;
        if (!Matches(data, Command, CommandSize) && !Matches(data, Command, HireSize)) return false;
        var payload = data.AsSpan(PrefixSize);
        var action = (SessionAction)payload[16];
        bool hire = action == SessionAction.Hire;
        if (hire != (data!.Length == HireSize)) return false;
        var candidate = new SessionCommand(new Guid(data.AsSpan(HeaderSize, 16)),
            ReadInt64LittleEndian(data.AsSpan(HeaderSize + 16)), new Guid(payload.Slice(0, 16)),
            action, ReadInt64LittleEndian(payload.Slice(17)),
            hire ? ReadInt64LittleEndian(payload.Slice(25)) : 0,
            hire ? ReadInt64LittleEndian(payload.Slice(33)) : 0);
        if (!candidate.IsValid) return false;
        command = candidate;
        return true;
    }

    public static byte[] Encode(SessionSnapshot snapshot)
    {
        if (!snapshot.IsValid) throw new ArgumentException(nameof(snapshot));
        var data = Create(Snapshot, SnapshotSize, snapshot.SessionId, snapshot.Version);
        var payload = data.AsSpan(PrefixSize);
        WriteInt32LittleEndian(payload, snapshot.OrderLimit);
        WriteInt32LittleEndian(payload.Slice(4), snapshot.UnloadingLimit);
        WriteInt64LittleEndian(payload.Slice(8), snapshot.DailyBudget);
        WriteInt64LittleEndian(payload.Slice(16), snapshot.MinimumBalance);
        var roster = snapshot.Roster;
        payload[24] = (byte)((roster.BuyerHired ? 1 : 0) | (roster.PickerHired ? 2 : 0) |
            (snapshot.PaymentBlocked ? 4 : 0));
        WriteInt32LittleEndian(payload.Slice(25), roster.BuyerPaidPeriod ?? -1);
        WriteInt32LittleEndian(payload.Slice(29), roster.PickerPaidPeriod ?? -1);
        WriteInt64LittleEndian(payload.Slice(33), snapshot.SupplyReview);
        return data;
    }

    public static bool TryDecodeSnapshot(byte[]? data, out SessionSnapshot snapshot)
    {
        snapshot = default;
        if (!Matches(data, Snapshot, SnapshotSize)) return false;
        var payload = data.AsSpan(PrefixSize);
        byte flags = payload[24];
        int buyerPaid = ReadInt32LittleEndian(payload.Slice(25));
        int pickerPaid = ReadInt32LittleEndian(payload.Slice(29));
        if (flags > 7 || buyerPaid < -1 || pickerPaid < -1) return false;
        var roster = new RosterSnapshot((flags & 1) != 0, (flags & 2) != 0,
            buyerPaid == -1 ? null : buyerPaid, pickerPaid == -1 ? null : pickerPaid);
        var candidate = new SessionSnapshot(new Guid(data.AsSpan(HeaderSize, 16)),
            ReadInt64LittleEndian(data.AsSpan(HeaderSize + 16)), ReadInt32LittleEndian(payload),
            ReadInt32LittleEndian(payload.Slice(4)), ReadInt64LittleEndian(payload.Slice(8)),
            ReadInt64LittleEndian(payload.Slice(16)), roster, (flags & 4) != 0,
            ReadInt64LittleEndian(payload.Slice(33)));
        if (!candidate.IsValid) return false;
        snapshot = candidate;
        return true;
    }
}
