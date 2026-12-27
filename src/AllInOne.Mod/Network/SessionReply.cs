using System;
using AllInOne.Core.Session;

namespace AllInOne.Mod.Network;

// A read carries a nonce so a delayed broadcast cannot release a timed-out command.
// Both kinds of reply include the exact snapshot the master saw when answering.
internal static class SessionReply
{
    private const int Header = 5, IdSize = 16;
    private const byte Receipt = 4, Read = 5, Paused = 6;
    private const int Payload = Header + IdSize + 1;

    public static byte[] Request(Guid nonce)
    {
        var bytes = new byte[Header + IdSize];
        SessionCodec.SnapshotRequest().CopyTo(bytes, 0);
        nonce.TryWriteBytes(bytes.AsSpan(Header));
        return bytes;
    }

    public static bool TryRequest(byte[] bytes, out Guid nonce)
    {
        nonce = default;
        if (bytes.Length != Header + IdSize || !SessionCodec.IsSnapshotRequest(bytes[..Header])) return false;
        nonce = new Guid(bytes.AsSpan(Header));
        return nonce != Guid.Empty;
    }

    // Invalidate only this session, never the next shop a client might have joined.
    public static byte[] Pause(Guid sessionId)
    {
        var bytes = Request(sessionId);
        bytes[4] = Paused;
        return bytes;
    }

    public static bool TryPause(byte[] bytes, out Guid sessionId)
    {
        sessionId = default;
        if (bytes.Length != Header + IdSize || bytes[0] != 'A' || bytes[1] != 'I' || bytes[2] != 'O' ||
            bytes[3] != SessionCodec.ProtocolVersion || bytes[4] != Paused) return false;
        sessionId = new Guid(bytes.AsSpan(Header));
        return sessionId != Guid.Empty;
    }

    public static byte[] Encode(Guid id, CommandResult? result, SessionSnapshot state)
    {
        var snapshot = SessionCodec.Encode(state);
        var bytes = new byte[Payload + snapshot.Length];
        SessionCodec.SnapshotRequest().CopyTo(bytes, 0);
        bytes[4] = result.HasValue ? Receipt : Read;
        id.TryWriteBytes(bytes.AsSpan(Header, IdSize));
        bytes[Header + IdSize] = (byte)result.GetValueOrDefault();
        snapshot.CopyTo(bytes, Payload);
        return bytes;
    }

    public static bool TryDecode(byte[] bytes, out Guid id, out CommandResult? result, out SessionSnapshot state)
    {
        id = default;
        result = null;
        state = default;
        if (bytes.Length <= Payload || bytes[0] != 'A' || bytes[1] != 'I' || bytes[2] != 'O' ||
            bytes[3] != SessionCodec.ProtocolVersion || bytes[4] is not (Receipt or Read)) return false;
        id = new Guid(bytes.AsSpan(Header, IdSize));
        var code = (CommandResult)bytes[Header + IdSize];
        if (bytes[4] == Receipt)
        {
            if (code > CommandResult.PaymentBlocked) return false;
            result = code;
        }
        else if (code != 0) return false;
        return id != Guid.Empty && SessionCodec.TryDecodeSnapshot(bytes[Payload..], out state);
    }
}
