using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AllInOne.Core.Persistence;

namespace AllInOne.Core.Racks;

/// <summary>Immutable links to one exact native checkpoint. Never contains the stock itself.</summary>
public sealed class XlRackJournal
{
    private const int Limit = 1024 * 1024;
    private readonly string directory;

    public XlRackJournal(string directory) => this.directory = Path.GetFullPath(directory);

    // A vanilla save can replace two XL halves with two indistinguishable ordinary
    // sections. Even byte-identical rewrites must not inherit the old association.
    private static string Identity(SaveKey key, DateTime written)
    {
        if (written.Kind != DateTimeKind.Utc || written.Ticks <= 0) throw new InvalidDataException();
        return key.Token + "-" + written.Ticks.ToString("X16", CultureInfo.InvariantCulture);
    }

    private static byte[] Seal(string identity, byte[] links)
    {
        if (links.Length == 0 || links.Length > Limit) throw new InvalidDataException();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write(XlRackSpec.Schema);
        writer.Write(Encoding.ASCII.GetBytes(identity));
        writer.Write(links);
        using var hash = SHA256.Create();
        writer.Write(hash.ComputeHash(stream.ToArray()));
        return stream.ToArray();
    }

    public void Publish(SaveKey key, DateTime written, byte[] links)
    {
        string identity = Identity(key, written);
        byte[] data = Seal(identity, links);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, identity + ".xl");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    public byte[]? Read(SaveKey key, DateTime written)
    {
        string identity = Identity(key, written);
        string path = Path.Combine(directory, identity + ".xl");
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(file);
            int header = sizeof(int) + identity.Length;
            long length = file.Length - header - 32;
            if (length <= 0 || length > Limit) throw new InvalidDataException();
            var data = reader.ReadBytes((int)file.Length);
            var payload = data.AsSpan(header, (int)length).ToArray();
            if (!data.AsSpan().SequenceEqual(Seal(identity, payload))) throw new InvalidDataException();
            return payload;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
