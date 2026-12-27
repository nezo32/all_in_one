using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AllInOne.Core.Persistence;

namespace AllInOne.Mod.Persistence;

// The slot identifies the profile. The selected file (possibly a restored backup)
// identifies the version. Neither the original path nor any save data is logged.
internal readonly record struct NativeSnapshot(SaveKey Key, DateTime Written)
{
    public static NativeSnapshot? Read(SaveManager manager, int slot, string selected) =>
        Read(slot, manager.GetSlotPath(slot), selected);

    internal static NativeSnapshot? Read(int slot, string slotFile, string selected)
    {
        var root = GameSaveRoot.Path;
        string slotPath = Resolve(root, slotFile);
        string file = Resolve(root, selected);
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.SequentialScan);
            if (stream.Length == 0) throw new InvalidDataException();
            using var hash = SHA256.Create();
            string profile = FormattableString.Invariant($"{slot}|{slotPath.ToUpperInvariant()}");
            string shop = Convert.ToHexString(hash.ComputeHash(Encoding.UTF8.GetBytes(profile)));
            var key = new SaveKey(shop, hash.ComputeHash(stream));
            return new NativeSnapshot(key, File.GetLastWriteTimeUtc(file));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static string Resolve(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException();
        var full = Path.GetFullPath(path, root);
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relative)) throw new InvalidDataException();
        return full;
    }
}
