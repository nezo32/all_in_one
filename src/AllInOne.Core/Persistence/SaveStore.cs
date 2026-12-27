using System;
using System.IO;
using System.Security;

namespace AllInOne.Core.Persistence;

public enum SaveRead { Missing, Loaded, Recovered, Invalid, Unavailable, Unsupported }

/// <summary>Host-only sidecars. The caller supplies a mod-owned directory, never a native save path.</summary>
public sealed class SaveStore
{
    private static readonly object Gate = new();
    private readonly string directory;

    public SaveStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException(nameof(directory));
        this.directory = Path.GetFullPath(directory);
    }

    private string PathFor(SaveKey key) => Path.Combine(directory, key.Token + ".aio");

    public SaveRead Load(SaveKey key, out ShopState? state)
    {
        lock (Gate)
        {
            if (File.Exists(directory))
            {
                state = null;
                return SaveRead.Unavailable;
            }
            string path = PathFor(key);
            var primary = Read(path, key, out state);
            if (primary != SaveRead.Invalid && primary != SaveRead.Missing) return primary;
            var backup = Read(path + ".bak", key, out state);
            return backup switch
            {
                SaveRead.Loaded => SaveRead.Recovered,
                SaveRead.Missing => primary,
                _ => backup
            };
        }
    }

    public bool Save(SaveKey key, ShopState state)
    {
        lock (Gate)
        {
            if (state == null || Load(key, out _) is SaveRead.Invalid or SaveRead.Unavailable or SaveRead.Unsupported)
                return false;
            try
            {
                byte[] data = SaveCodec.Encode(key, state);
                Directory.CreateDirectory(directory);
                string path = PathFor(key);
                // Mirror the same generation, not an older ledger that could replay a payment.
                // Publish the primary last. Readers always prefer a valid primary.
                Publish(path + ".bak", data);
                Publish(path, data);
                return true;
            }
            catch (Exception error) when (StorageFailure(error) || error is InvalidDataException or ArgumentException)
            {
                return false;
            }
        }
    }

    private static void Publish(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static SaveRead Read(string path, SaveKey key, out ShopState? state)
    {
        state = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length == 0 || file.Length > SaveCodec.MaxSize) return SaveRead.Invalid;
            using var reader = new BinaryReader(file);
            byte[] data = reader.ReadBytes((int)file.Length);
            return SaveCodec.Decode(key, data, out state);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return SaveRead.Missing;
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or ArgumentException)
        {
            return SaveRead.Invalid;
        }
        catch (Exception error) when (StorageFailure(error))
        {
            return SaveRead.Unavailable;
        }
    }

    private static bool StorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException;
}
