using System;
using System.IO;
using System.Security;
using System.Text;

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
        lock (Gate) return Inspect(key, out state, out _, out _);
    }

    private SaveRead Inspect(SaveKey key, out ShopState? state, out bool interrupted, out byte[]? original)
    {
        state = null;
        original = null;
        interrupted = false;
        if (File.Exists(directory)) return SaveRead.Unavailable;
        string path = PathFor(key);
        var primary = Read(path, key, out var current, out var primaryBytes);
        var backup = Read(path + ".bak", key, out var mirror, out var mirrorBytes);
        // An interrupted upgrade may leave a newer schema in either copy.
        if (primary == SaveRead.Unsupported || backup == SaveRead.Unsupported) return SaveRead.Unsupported;
        if (primary == SaveRead.Unavailable || backup == SaveRead.Unavailable) return SaveRead.Unavailable;

        // Removing the undo file commits both copies. After a crash before
        // that point, neither newly published copy is authoritative.
        var undo = Read(path + ".rollback", key, out var previous, out var undoBytes, undo: true);
        if (undo != SaveRead.Missing)
        {
            interrupted = true;
            if (undo != SaveRead.Loaded) return undo;
            state = previous;
            original = undoBytes;
            return previous == null ? SaveRead.Missing : SaveRead.Recovered;
        }
        if (primary == SaveRead.Loaded)
        {
            state = current;
            original = primaryBytes;
            return SaveRead.Loaded;
        }
        state = mirror;
        original = mirrorBytes;
        return backup == SaveRead.Loaded ? SaveRead.Recovered :
            backup == SaveRead.Missing ? primary : backup;
    }

    public bool Save(SaveKey key, ShopState state)
    {
        lock (Gate)
        {
            if (state == null || Inspect(key, out var old, out var interrupted, out var original)
                is SaveRead.Invalid or SaveRead.Unavailable or SaveRead.Unsupported)
                return false;
            try
            {
                byte[] data = SaveCodec.Encode(key, state);
                Directory.CreateDirectory(directory);
                string path = PathFor(key);
                string undo = path + ".rollback";
                // Flush a verified old generation (or a key-specific absence
                // marker on first save) before changing either public file.
                // A failed upgrade must leave an older installation able to read v1.
                byte[] prior = old == null ? MissingMarker(key) : original!;
                if (!interrupted) Publish(undo, prior, replace: false);
                bool swapped = false;
                try
                {
                    Publish(path, data);
                    swapped = true;
                    Publish(path + ".bak", data);
                }
                catch
                {
                    // Restore the old primary if the mirror was locked. If
                    // rollback itself fails, the undo file still wins on load.
                    if (swapped)
                    {
                        if (old == null) File.Delete(path);
                        else Publish(path, prior);
                    }
                    if (!interrupted) File.Delete(undo);
                    throw;
                }
                File.Delete(undo);
                return true;
            }
            catch (Exception error) when (StorageFailure(error) || error is InvalidDataException or ArgumentException)
            {
                return false;
            }
        }
    }

    private static byte[] MissingMarker(SaveKey key) => Encoding.ASCII.GetBytes("Absent:" + key.Token);

    private static void Publish(string path, byte[] data, bool replace = true)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            if (replace && File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static SaveRead Read(string path, SaveKey key, out ShopState? state, out byte[]? original, bool undo = false)
    {
        state = null;
        original = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(file);
            if (file.Length >= 8 && SaveCodec.UnknownVersion(reader)) return SaveRead.Unsupported;
            if (file.Length == 0 || file.Length > SaveCodec.MaxSize) return SaveRead.Invalid;
            file.Position = 0;
            byte[] data = reader.ReadBytes((int)file.Length);
            if (undo && data.AsSpan().SequenceEqual(MissingMarker(key))) return SaveRead.Loaded;
            var result = SaveCodec.Decode(key, data, out state);
            if (result == SaveRead.Loaded) original = data;
            return result;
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
