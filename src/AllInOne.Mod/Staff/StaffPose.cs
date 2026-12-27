using System;
using System.IO;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Staff;

// Animation-only messages are disposable. A newer pose always contains the
// complete state, so a lost packet cannot leave the replica running forever.
internal readonly record struct StaffPose(EmployeeRole Role, long Sequence, float X, float Y, float Z,
    float Yaw, float Speed, bool Carrying, uint Gesture, string? Activity = null, bool Visible = true)
{
    public const int Size = 4 + 16 + 8 + 1 + 8 + 5 * 4 + 1 + 4 + 1 + StaffStatus.Limit * 2;
    private const int Magic = 0x02534F41; // AOS v2, fixed-size UTF-16, no unbounded string reads

    public byte[] Encode(Guid session, long version)
    {
        using var stream = new MemoryStream(Size);
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        writer.Write(session.ToByteArray());
        writer.Write(version);
        writer.Write((byte)Role);
        writer.Write(Sequence);
        writer.Write(X);
        writer.Write(Y);
        writer.Write(Z);
        writer.Write(Yaw);
        writer.Write(Speed);
        writer.Write(Carrying);
        writer.Write(Gesture);
        writer.Write(Visible);
        for (int i = 0; i < StaffStatus.Limit; ++i)
            writer.Write((ushort)(Activity != null && i < Activity.Length ? Activity[i] : 0));
        return stream.ToArray();
    }

    public static bool TryRead(byte[]? bytes, Guid session, long version, out StaffPose pose)
    {
        pose = default;
        if (bytes == null || bytes.Length != Size) return false;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadInt32() != Magic || new Guid(reader.ReadBytes(16)) != session ||
            reader.ReadInt64() != version) return false;
        var role = (EmployeeRole)reader.ReadByte();
        if (role is not (EmployeeRole.Buyer or EmployeeRole.Picker)) return false;
        var sequence = reader.ReadInt64();
        float x = reader.ReadSingle(), y = reader.ReadSingle(), z = reader.ReadSingle();
        float yaw = reader.ReadSingle(), speed = reader.ReadSingle();
        var carrying = reader.ReadByte();
        var gesture = reader.ReadUInt32();
        var visible = reader.ReadByte();
        if (carrying > 1 || visible > 1) return false;
        Span<char> text = stackalloc char[StaffStatus.Limit];
        int length = 0;
        for (int i = 0; i < text.Length; ++i)
        {
            char c = (char)reader.ReadUInt16();
            if (c == 0) continue;
            if (i != length || !StaffStatus.Printable(c)) return false;
            text[length++] = c;
        }
        pose = new(role, sequence, x, y, z, yaw, speed, carrying == 1, gesture,
            length == 0 ? null : new string(text[..length]), visible == 1);
        return pose.Sequence > 0 && Math.Abs(pose.X) < 100000 && Math.Abs(pose.Y) < 100000 &&
            Math.Abs(pose.Z) < 100000 && Math.Abs(pose.Yaw) <= 360 && pose.Speed is >= 0 and <= 100;
    }
}
