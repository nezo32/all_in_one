using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace AllInOne.Mod.Racks;

// A place keeps its native (Photon view ID, slot index). The join owns neither
// inventory nor furniture. Destroying it never removes a rack or its labels.
internal readonly record struct RackPair(int Left, int Right)
{
    public bool Valid => Left > 0 && Right > 0 && Left != Right;
    public bool Contains(int id) => Left == id || Right == id;
}

internal readonly record struct RackSize(int Model, int Slots, float Width, float Height, float Depth)
{
    public bool Fits(RackSize other, float lateral, float rise, float offset, float alignment)
    {
        // All dimensions in world metres. Allow the small clearance left by the placement grid.
        return Slots > 0 && Model == other.Model && Slots == other.Slots &&
            Width is > .2f and < 20 && Depth is > .1f and < 10 && Height is > .5f and < 10 &&
            Math.Abs(Width - other.Width) <= .025f && Math.Abs(Height - other.Height) <= .025f &&
            Math.Abs(Depth - other.Depth) <= .025f && alignment >= .9998f &&
            Math.Abs(rise) <= .025f && Math.Abs(offset) <= .055f &&
            lateral >= Width - .035f && lateral <= Width + .15f;
    }
}

// Without snap corners, a row of interaction points identifies the front
// of the collider. Project into its local axes in world metres, ignoring Y.
internal struct RackApproaches
{
    private float minX, maxX, minZ, maxZ;
    private bool any;

    public void Add(float x, float z)
    {
        if (!any)
        {
            minX = maxX = x;
            minZ = maxZ = z;
            any = true;
            return;
        }
        minX = Math.Min(minX, x);
        maxX = Math.Max(maxX, x);
        minZ = Math.Min(minZ, z);
        maxZ = Math.Max(maxZ, z);
    }

    public readonly bool? WidthAlongX(float sizeX, float sizeZ)
    {
        if (!any || !float.IsFinite(sizeX) || !float.IsFinite(sizeZ) || sizeX <= 0 || sizeZ <= 0 ||
            !float.IsFinite(minX) || !float.IsFinite(maxX) ||
            !float.IsFinite(minZ) || !float.IsFinite(maxZ)) return null;
        // Require one straight row outside a face. A shared point is useful
        // only if it is centered. Diagonals and conflicting faces are unknown.
        static bool Row(float low, float high, float near, float far, float depth)
        {
            const float tolerance = .055f;
            float edge = Math.Max(.1f, depth * .5f - tolerance);
            return far - near <= tolerance && (near >= edge || far <= -edge) &&
                (high - low >= .1f || (low >= -tolerance && high <= tolerance));
        }
        bool x = Row(minX, maxX, minZ, maxZ, sizeZ);
        bool z = Row(minZ, maxZ, minX, maxX, sizeX);
        return x == z ? null : x;
    }
}

// Reliable, full snapshots. An edit states the intended result at a known
// revision, so two simultaneous joins cannot toggle the same pair back off.
internal sealed class RackPairs
{
    private const int Header = 9;
    internal const int MaxPairs = 512;
    internal const int MaxLength = Header + MaxPairs * 8;
    private const int Magic = 0x014c5841; // AXL v1
    private const byte Snapshot = 0, Join = 1, Split = 2;
    private HashSet<RackPair> pairs = new();
    public IEnumerable<RackPair> All => pairs;
    public int Revision { get; private set; }
    public bool Contains(RackPair pair) => pairs.Contains(pair);

    public RackPairs(int revision = 0) => Revision = revision;

    public RackPair Find(int view)
    {
        foreach (var pair in pairs)
            if (pair.Contains(view)) return pair;
        return default;
    }

    public bool Remove(RackPair pair)
    {
        if (!pairs.Remove(pair)) return false;
        Revision++;
        return true;
    }

    public bool Apply(ReadOnlySpan<byte> message, Func<RackPair, bool> compatible)
    {
        if (message.Length != Header + 8 || Read(message) != Magic || Read(message[5..]) != Revision)
            return false;
        RackPair pair = Entry(message[Header..]);
        if (!pair.Valid) return false;
        if (message[4] == Split) return Remove(pair);
        if (message[4] != Join || pairs.Count >= MaxPairs || Find(pair.Left).Valid ||
            Find(pair.Right).Valid || !compatible(pair)) return false;
        pairs.Add(pair);
        Revision++;
        return true;
    }

    public bool Restore(ReadOnlySpan<byte> message)
    {
        if (message.Length < Header || message.Length > MaxLength || (message.Length - Header) % 8 != 0 ||
            Read(message) != Magic || message[4] != Snapshot || Read(message[5..]) < Revision) return false;
        var incoming = new HashSet<RackPair>();
        var used = new HashSet<int>();
        for (int start = Header; start < message.Length; start += 8)
        {
            RackPair pair = Entry(message[start..]);
            if (!pair.Valid || !used.Add(pair.Left) || !used.Add(pair.Right)) return false;
            incoming.Add(pair);
        }
        if (Read(message[5..]) == Revision) return pairs.SetEquals(incoming);
        pairs = incoming;
        Revision = Read(message[5..]);
        return true;
    }

    public byte[] Edit(RackPair pair, bool join)
    {
        var data = Packet(join ? Join : Split, 1);
        Write(data.AsSpan(Header), pair);
        return data;
    }

    public byte[] Capture()
    {
        var data = Packet(Snapshot, pairs.Count);
        int offset = Header;
        foreach (var pair in pairs)
        {
            Write(data.AsSpan(offset), pair);
            offset += 8;
        }
        return data;
    }

    private byte[] Packet(byte kind, int count)
    {
        var data = new byte[Header + 8 * count];
        BinaryPrimitives.WriteInt32LittleEndian(data, Magic);
        data[4] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(5), Revision);
        return data;
    }

    private static int Read(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32LittleEndian(data);
    private static RackPair Entry(ReadOnlySpan<byte> data) => new(Read(data), Read(data[4..]));

    private static void Write(Span<byte> data, RackPair pair)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data, pair.Left);
        BinaryPrimitives.WriteInt32LittleEndian(data[4..], pair.Right);
    }
}
