using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace AllInOne.Uninstall
{
    internal sealed class Inspection
    {
        internal string State = "invalid", Game = "", Version = "", Reason = "", Backup = "";
        internal bool HasConfig, CanRemoveLoader;
        internal string[] ModPaths = new string[0], LoaderPaths = new string[0];
        internal string GameStamp, ModStamp, LoaderStamp;
        internal readonly List<string> Restored = new List<string>();
    }

    internal static partial class Removal
    {
        private const string Name = "Supermarket Simulator";
        private const string Folder = @"BepInEx\plugins\AllInOne";
        private const string Mod = Folder + @"\AllInOne.Mod.dll", Core = Folder + @"\AllInOne.Core.dll";
        private const string Config = @"BepInEx\config\sms.allinone.cfg";
        private const string Pending = "Uninstall.pending";
        private const string Recovered = "Uninstall.recovered";
        private const string BackupPattern = @"^(?:AllInOne-Backup-\d{8}-\d{6}-[0-9a-f]{32}|AIO-Backup-[0-9a-f]{10})$";
        private const string Running = "Закройте игру и повторите проверку.";
        private const string Changed = "Файлы или папка игры изменились. Повторите проверку.";
        private const string Blocked = "Проверьте доступ к файлам и папке игры. Закройте программы, которые их используют.";
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        // Disable the bootstrap first. Restore it last, only if everything else is back.
        private static readonly string[] Loader = {
            "winhttp.dll", ".doorstop_version", "changelog.txt", "doorstop_config.ini", "dotnet", "BepInEx"
        };
        private static readonly HashSet<string> Folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "dotnet", "BepInEx", @"BepInEx\core", @"BepInEx\plugins", Folder, @"BepInEx\patchers",
            @"BepInEx\config", @"BepInEx\cache", @"BepInEx\interop", @"BepInEx\unity-libs"
        };

        private static string Digest(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        // Walk from the volume down, never through a junction or symlink. Missing and
        // inaccessible are different: only the former is an absent component.
        private static bool Exists(string path)
        {
            string part = Path.GetPathRoot(path);
            try
            {
                foreach (string name in path.Substring(part.Length).Split('\\'))
                {
                    part = Path.Combine(part, name);
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                }
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static string LocalGame(string path)
        {
            if (string.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/]") ||
                Regex.IsMatch(path.Substring(2), @"[:~]|[. ](?:[\\/]|$)")) throw new IOException();
            string game = Path.GetFullPath(path).TrimEnd('\\');
            var drive = new DriveInfo(Path.GetPathRoot(game));
            if ((drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) ||
                !Same.Equals(Path.GetFileName(game), Name) || !Exists(game)) throw new IOException();
            return game;
        }

        private static string GameStamp(string game)
        {
            var common = Directory.GetParent(game);
            if (common == null || common.Parent == null || !Same.Equals(common.Name, "common") ||
                !Same.Equals(common.Parent.Name, "steamapps")) throw new IOException();
            string manifest = Path.Combine(common.Parent.FullName, "appmanifest_2670630.acf");
            if (!Exists(manifest) || new FileInfo(manifest).Length > 4 * 1024 * 1024) throw new IOException();
            string acf = File.ReadAllText(manifest);
            foreach (string[] pair in new[] { new[] { "appid", "2670630" }, new[] { "installdir", Name } })
            {
                MatchCollection matches = Regex.Matches(acf,
                    @"(?im)^[ \t]*""" + pair[0] + @"""[ \t]+""([^""\r\n]*)""[ \t]*\r?$");
                if (matches.Count != 1 || !Same.Equals(matches[0].Groups[1].Value, pair[1])) throw new IOException();
            }
            var stamp = new StringBuilder(game).Append('\n').Append(acf);
            foreach (string file in new[] { Name + ".exe", "GameAssembly.dll", "UnityPlayer.dll",
                @"Supermarket Simulator_Data\il2cpp_data\Metadata\global-metadata.dat" })
            {
                string path = Path.Combine(game, file);
                if (!Exists(path)) throw new IOException();
                var info = new FileInfo(path);
                stamp.Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
            }
            return stamp.ToString();
        }

        private static string HashFile(string path, Catalog.Entry pin)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (pin != null && pin.Size != stream.Length) throw new IOException();
                string hash = Digest(stream);
                if (pin != null && pin.Hash != hash) throw new IOException();
                return hash;
            }
        }

        // All names in a moved directory must be accounted for. Do not descend
        // into or hash an unknown plugin, patcher, directory or reparse point.
        private static void Inventory(string root, string relative, SortedDictionary<string, string> files)
        {
            string path = Path.Combine(root, relative);
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException();
            if ((attrs & FileAttributes.Directory) != 0)
            {
                if (!Folders.Contains(relative)) throw new IOException();
                files.Add(relative, "directory");
                foreach (string item in Directory.GetFileSystemEntries(path))
                {
                    string name = Path.GetFileName(item);
                    if (name.EndsWith(".") || name.EndsWith(" ")) throw new IOException();
                    Inventory(root, Path.Combine(relative, name), files);
                }
                return;
            }

            Catalog.Entry pin;
            if (!Catalog.Loader.TryGetValue(relative, out pin) && !Same.Equals(relative, Mod) &&
                !Same.Equals(relative, Core) && !Same.Equals(relative, Config) && !Generated(relative))
                throw new IOException();
            files.Add(relative, HashFile(path, pin));
        }

        private static string Stamp(string root, string relative, Dictionary<string, string> seen)
        {
            if (!Exists(Path.Combine(root, relative))) throw new IOException();
            var files = new SortedDictionary<string, string>(Same);
            Inventory(root, relative, files);
            var text = new StringBuilder();
            foreach (var file in files)
            {
                if (seen != null) seen.Add(file.Key, file.Value);
                text.Append(file.Key).Append('|').Append(file.Value).Append('\n');
            }
            using (var data = new MemoryStream(Encoding.UTF8.GetBytes(text.ToString()))) return Digest(data);
        }

        // Probe DELETE access without opening for delete-on-close or changing a file.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);

        private static void CheckMove(string path)
        {
            if (!Exists(path)) throw new IOException();
            const uint delete = 0x10000, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            using (var handle = CreateFile(path, delete, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
                FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero))
                if (handle.IsInvalid) throw new IOException();
        }

        private static void CheckIsolation(string game)
        {
            foreach (string name in new[] { "MelonLoader", "Mods", "Plugins", "version.dll", "dobby.dll" })
                if (Exists(Path.Combine(game, name))) throw new IOException();
        }

        private static bool Fits(string backup, Dictionary<string, string> seen)
        {
            // A directory rename can succeed even if the destination makes a child
            // unreachable by .NET Framework. Check *all* children before committing.
            if (backup.Length > 247 || Path.Combine(backup, Recovered).Length > 259) return false;
            foreach (var pair in seen)
            {
                string target = Path.Combine(backup, pair.Key);
                if (target.Length > (pair.Value == "directory" ? 247 : 259) ||
                    Path.GetDirectoryName(target).Length > 247) return false;
            }
            return true;
        }

        private static string Snapshot(Inspection plan, string[] paths, bool full)
        {
            var seen = new Dictionary<string, string>(Same);
            var receipt = new StringBuilder();
            foreach (string relative in paths)
            {
                CheckMove(Path.Combine(plan.Game, relative));
                receipt.Append(relative).Append('|').Append(Stamp(plan.Game, relative, seen)).Append('\n');
            }
            string version = Catalog.ModVersion(seen[Mod], seen[Core]);
            if (version == null || version.Replace("1.0.0-rc.", "RC") != plan.Version ||
                seen.ContainsKey(Config) != plan.HasConfig) throw new IOException();
            if (full)
            {
                foreach (string file in Catalog.Loader.Keys)
                    if (!seen.ContainsKey(file)) throw new IOException();
                CheckIsolation(plan.Game);
            }
            if (!Fits(plan.Backup, seen))
            {
                plan.Backup = Path.Combine(Path.GetDirectoryName(plan.Game),
                    "AIO-Backup-" + Guid.NewGuid().ToString("N").Substring(0, 10));
                if (!Fits(plan.Backup, seen)) throw new PathTooLongException();
            }
            return receipt.ToString();
        }

        private static void InspectMod(Inspection plan)
        {
            string game = plan.Game;
            string mod = Path.Combine(game, Mod), core = Path.Combine(game, Core);
            bool hasMod = Exists(mod), hasCore = Exists(core);
            if (!hasMod && !hasCore)
            {
                plan.State = "absent";
                plan.Reason = "All In One не найден в папке плагинов.";
                return;
            }
            string version = hasMod && hasCore ? Catalog.ModVersion(HashFile(mod, null), HashFile(core, null)) : null;
            if (version == null)
            {
                plan.State = "unknown";
                plan.Reason = "Пара DLL All In One неполная или изменена. Файлы оставлены на месте.";
                return;
            }
            plan.Version = version.Replace("1.0.0-rc.", "RC");
            plan.HasConfig = Exists(Path.Combine(game, Config));
            bool alone = Directory.GetFileSystemEntries(Path.Combine(game, Folder)).Length == 2;
            var paths = new List<string>(alone ? new[] { Folder } : new[] { Mod, Core });
            if (plan.HasConfig) paths.Add(Config);
            plan.ModPaths = paths.ToArray();
            plan.Backup = Path.Combine(Path.GetDirectoryName(game),
                "AllInOne-Backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            plan.ModStamp = Snapshot(plan, plan.ModPaths, false);
            try
            {
                if (!alone) throw new IOException();
                plan.LoaderStamp = Snapshot(plan, Loader, true);
                plan.LoaderPaths = (string[])Loader.Clone();
                plan.CanRemoveLoader = true;
            }
            catch (Exception)
            {
                plan.Reason = "Загрузчик используется другими модами, изменён или недоступен.";
            }
            plan.State = "ready";
        }

        private static string Unfinished(Inspection plan)
        {
            var pending = new List<string>();
            var resolved = new HashSet<string>(Same);
            foreach (string folder in Directory.GetDirectories(Path.GetDirectoryName(plan.Game), "A*"))
            {
                if (!Regex.IsMatch(Path.GetFileName(folder), BackupPattern) ||
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                if (Exists(Path.Combine(folder, Pending))) pending.Add(folder);
                string recovered = Path.Combine(folder, Recovered);
                if (Exists(recovered) && new FileInfo(recovered).Length < 64 * 1024)
                    resolved.UnionWith(File.ReadAllLines(recovered));
            }
            foreach (string folder in pending)
            {
                if (resolved.Contains(Path.GetFileName(folder))) continue;
                string marker = Path.Combine(folder, Pending);
                // This is data, never a list of paths to act upon. Permit a new run
                // once the original targets have all been restored byte for byte.
                if (plan.State == "ready" && new FileInfo(marker).Length < 2048)
                {
                    string receipt = File.ReadAllText(marker);
                    if (receipt == plan.ModStamp || receipt == plan.LoaderStamp)
                    {
                        plan.Restored.Add(Path.GetFileName(folder));
                        continue;
                    }
                }
                return folder;
            }
            return null;
        }

        internal static Inspection Inspect(string game)
        {
            var plan = new Inspection();
            try
            {
                plan.Game = LocalGame(game);
                plan.GameStamp = GameStamp(plan.Game);
            }
            catch (Exception)
            {
                plan.Reason = "Выберите папку Supermarket Simulator в библиотеке Steam без ссылок и перенаправлений.";
                return plan;
            }

            try
            {
                if (GameProcess.IsRunning())
                {
                    plan.State = "running";
                    plan.Reason = Running;
                    return plan;
                }
                InspectMod(plan);
                string pending = Unfinished(plan);
                if (pending != null)
                {
                    plan.State = "blocked";
                    plan.Backup = pending;
                    plan.Reason = "Удаление было прервано. До запуска игры восстановите файлы из резерва " + pending;
                }
            }
            catch (Exception)
            {
                plan.State = "blocked";
                plan.Reason = Blocked;
            }
            return plan;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectory(string path, IntPtr security);

        private static void Verify(string root, string relative, string receipt)
        {
            string line = relative + "|" + Stamp(root, relative, null) + "\n";
            if (!("\n" + receipt).Contains("\n" + line)) throw new IOException(Changed);
        }

        private static void Guard(Inspection plan)
        {
            if (GameProcess.IsRunning()) throw new IOException(Running);
            if (!Exists(plan.Game) || GameStamp(plan.Game) != plan.GameStamp) throw new IOException(Changed);
        }

        private static void Transfer(Inspection plan, string from, string to, string relative, string receipt)
        {
            string source = Path.Combine(from, relative), target = Path.Combine(to, relative);
            Verify(from, relative, receipt);
            CheckMove(source);
            if (!Exists(Path.GetDirectoryName(target)) || Exists(target)) throw new IOException(Changed);
            Guard(plan);
            if (from == plan.Game && receipt == plan.LoaderStamp) CheckIsolation(plan.Game);
            if (Folders.Contains(relative)) Directory.Move(source, target);
            else File.Move(source, target);
        }

        private static void WriteIndex(string path, string text)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] data = Encoding.UTF8.GetBytes(text);
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }
        }

        private static string MoveToBackup(Inspection plan, bool full, string backup, Action<string> progress)
        {
            string[] paths = full ? plan.LoaderPaths : plan.ModPaths;
            string receipt = full ? plan.LoaderStamp : plan.ModStamp;
            string pending = Path.Combine(backup, Pending);
            var moved = new Stack<string>();
            Guard(plan);
            if (Exists(backup) || !CreateDirectory(backup, IntPtr.Zero)) throw new IOException(Blocked);
            try
            {
                if (!Exists(backup)) throw new IOException();
                WriteIndex(pending, receipt);
                // Keep earlier backups untouched. Remember verified restorations
                // here so an old pending marker does not block future inspections.
                if (plan.Restored.Count > 0)
                    WriteIndex(Path.Combine(backup, Recovered), string.Join("\n", plan.Restored));
                foreach (string path in paths)
                {
                    string parent = Path.GetDirectoryName(Path.Combine(backup, path));
                    if (!Exists(parent)) Directory.CreateDirectory(parent);
                    Transfer(plan, plan.Game, backup, path, receipt);
                    moved.Push(path);
                    if (progress != null) progress("В резерве " + path);
                }
                foreach (string path in paths)
                {
                    Verify(backup, path, receipt);
                    if (Exists(Path.Combine(plan.Game, path))) throw new IOException();
                }
                Guard(plan);
                if (full) CheckIsolation(plan.Game);
                if (!Exists(pending)) throw new IOException();
                File.Move(pending, Path.Combine(backup, "Uninstall.complete"));
                return backup;
            }
            catch (Exception error)
            {
                try
                {
                    while (moved.Count > 0)
                    {
                        Transfer(plan, backup, plan.Game, moved.Peek(), receipt);
                        moved.Pop();
                    }
                    if (Exists(pending)) File.Move(pending, Path.Combine(backup, "Uninstall.reverted"));
                }
                catch (Exception)
                {
                    throw new IOException("Не удалось вернуть все файлы. Закройте игру и восстановите файлы из резерва " +
                        backup, error);
                }
                throw new IOException("Удаление прервано. Перенесённые файлы возвращены. " + Blocked, error);
            }
        }

        internal static string Run(Inspection plan, bool includeLoader, Action<string> progress)
        {
            if (plan == null || plan.State != "ready" || (includeLoader && !plan.CanRemoveLoader))
                throw new IOException("Сначала проверьте папку игры и доступный способ удаления.");
            if (progress != null) progress("Повторная проверка файлов…");
            Inspection current = Inspect(plan.Game);
            if (current.State != "ready") throw new IOException(current.Reason);
            if (current.GameStamp != plan.GameStamp || current.ModStamp != plan.ModStamp ||
                (includeLoader && (!current.CanRemoveLoader || current.LoaderStamp != plan.LoaderStamp)) ||
                !Same.Equals(Path.GetDirectoryName(plan.Backup), Path.GetDirectoryName(current.Game)) ||
                plan.Backup.Length > current.Backup.Length || !Regex.IsMatch(Path.GetFileName(plan.Backup), BackupPattern))
                throw new IOException(Changed);

            FileStream gameLock;
            try
            {
                // Serializes other runs for this installation and prevents normal
                // launches between the process check and the last rename.
                gameLock = File.Open(Path.Combine(current.Game, Name + ".exe"), FileMode.Open, FileAccess.Read, FileShare.None);
            }
            catch (Exception error) { throw new IOException(Blocked, error); }
            using (gameLock) return MoveToBackup(current, includeLoader, plan.Backup, progress);
        }
    }
}
