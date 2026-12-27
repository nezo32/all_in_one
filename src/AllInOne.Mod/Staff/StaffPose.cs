using System;
using System.IO;
using AllInOne.Core.Employees;

namespace AllInOne.Mod.Staff;

// Animation-only messages are disposable. A newer pose always contains the
// complete state, so a lost packet cannot leave the replica running forever.
internal readonly record struct StaffPose(EmployeeRole Role, long Sequence, float X, float Y, float Z,
    float Yaw, float Speed, bool Carrying, uint Gesture)
{
    public const int Size = 4 + 16 + 8 + 1 + 8 + 5 * 4 + 1 + 4;
    private const int Magic = 0x01534F41; // AOS v1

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
        pose = new(role, reader.ReadInt64(), reader.ReadSingle(), reader.ReadSingle(),
            reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadBoolean(), reader.ReadUInt32());
        return pose.Sequence > 0 && Math.Abs(pose.X) < 100000 && Math.Abs(pose.Y) < 100000 &&
            Math.Abs(pose.Z) < 100000 && Math.Abs(pose.Yaw) <= 360 && pose.Speed is >= 0 and <= 100;
    }
}
