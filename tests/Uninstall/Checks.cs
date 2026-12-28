using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace AllInOne.Uninstall
{
    // Compiled instead of Removal.GameProcess.cs, never into the distributed EXE.
    internal static class GameProcess
    {
        internal static bool Running;
        internal static bool IsRunning() { return Running; }
    }

    internal static class Checks
    {
        private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        private const string GameName = "Supermarket Simulator";
        private const string Manifest = @"steamapps\appmanifest_2670630.acf";
        private const string Metadata = @"Supermarket Simulator_Data\il2cpp_data\Metadata\global-metadata.dat";
        private const string Plugins = @"BepInEx\plugins\AllInOne";
        private const string Mod = Plugins + @"\AllInOne.Mod.dll";
        private const string Core = Plugins + @"\AllInOne.Core.dll";
        private const string Config = @"BepInEx\config\sms.allinone.cfg";
        private const string Acf = "\"AppState\"\n{\n\"appid\" \"2670630\"\n\"installdir\" \"Supermarket Simulator\"\n\"buildid\" \"27571183\"\n}\n";
        private static readonly string[] Loader = { "BepInEx", "dotnet", "winhttp.dll", ".doorstop_version", "doorstop_config.ini", "changelog.txt" };

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        private static string Write(string directory, string name, string text)
        {
            string path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return path;
        }

        private static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        // Only called on ordinary synthetic trees. Never enumerate the redirected test paths.
        private static Dictionary<string, string> Snapshot(string directory)
        {
            return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path.Substring(directory.Length + 1), Hash, StringComparer.OrdinalIgnoreCase);
        }

        private static void Unchanged(string directory, Dictionary<string, string> before)
        {
            var after = Snapshot(directory);
            foreach (var file in before)
                Require(after.ContainsKey(file.Key) && after[file.Key] == file.Value, "Missing or changed " + file.Key);
            Require(after.Count == before.Count, "Unexpected files in " + Path.GetFileName(directory));
        }

        private static void CheckOriginals(Inspection plan, Dictionary<string, string> before)
        {
            foreach (var item in before)
            {
                string path = Path.Combine(plan.Backup, item.Key);
                if (!File.Exists(path)) path = Path.Combine(plan.Game, item.Key);
                Require(Hash(path) == item.Value, "Original missing after interruption " + item.Key);
            }
        }

        private static string Game(string library)
        {
            string game = Path.Combine(library, @"steamapps\common", GameName);
            Write(library, Manifest, Acf);
            foreach (string name in new[] { GameName + ".exe", "UnityPlayer.dll", "GameAssembly.dll", Metadata, "slot.sav" })
                Write(game, name, "original " + name);
            return game;
        }

        private static void Install(string game, string version, bool config)
        {
            Directory.CreateDirectory(Path.Combine(game, Plugins));
            foreach (string file in new[] { Mod, Core })
                File.Copy(Path.Combine(Root, version, Path.GetFileName(file)), Path.Combine(game, file));
            if (config) Write(game, Config, "[Settings]\nLanguage = Русский");
        }

        private static Inspection Inspect(string game, string state)
        {
            Inspection plan = Removal.Inspect(game);
            Require(plan.State == state, "Expected " + state + ", got " + plan.State + " " + plan.Reason);
            return plan;
        }

        private static string Reject(Inspection plan, bool full, Action<string> progress = null)
        {
            try { Removal.Run(plan, full, progress); }
            catch (Exception error)
            {
                Require(!string.IsNullOrWhiteSpace(error.Message), "Silent refusal");
                return error.Message;
            }
            throw new InvalidOperationException("Unexpected success, plan state " + plan.State);
        }

        private static void NoChange(Inspection plan, bool full)
        {
            var before = Snapshot(plan.Game);
            Reject(plan, full);
            Unchanged(plan.Game, before);
        }

        private static void MoveBack(string game, string backup, string name)
        {
            string source = Path.Combine(backup, name);
            string target = Path.Combine(game, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target);
        }

        // Construct expected file sets independently of the plan supplied by Removal.
        private static void RemoveAndCheck(Inspection plan, bool full, bool restore)
        {
            string game = plan.Game;
            var before = Snapshot(game);
            var kept = new Dictionary<string, string>(before);
            var removed = new List<string>();
            foreach (string name in before.Keys)
            {
                bool move = full ? Loader.Contains(name.Split('\\')[0]) : name == Mod || name == Core || name == Config;
                if (move) { removed.Add(name); kept.Remove(name); }
            }
            Require(plan.HasConfig == before.ContainsKey(Config), "Config preview mismatch");
            if (full) Require(plan.CanRemoveLoader && new HashSet<string>(plan.LoaderPaths).SetEquals(Loader),
                "Expected exactly six loader roots " + plan.Reason);

            string backup = Removal.Run(plan, full, null);
            Require(backup == plan.Backup && Path.GetDirectoryName(backup) == Path.GetDirectoryName(game) &&
                backup != game && Directory.Exists(backup), "Backup must be a sibling of the game");
            Require(File.Exists(Path.Combine(backup, "Uninstall.complete")) &&
                !File.Exists(Path.Combine(backup, "Uninstall.pending")), "Backup not marked complete");
            Unchanged(game, kept);
            foreach (string name in removed)
                Require(Hash(Path.Combine(backup, name)) == before[name], "Backup mismatch " + name);
            if (full)
                foreach (string name in Loader)
                    Require(!Directory.Exists(Path.Combine(game, name)) && !File.Exists(Path.Combine(game, name)),
                        "Loader remains " + name);
            Inspect(game, "absent");
            Reject(plan, full);
            Unchanged(game, kept);

            if (!restore) return;
            if (full) foreach (string name in Loader) MoveBack(game, backup, name);
            else foreach (string name in removed) MoveBack(game, backup, name);
            Unchanged(game, before);
            Require(Inspect(game, "ready").Backup != backup, "Old backup path reused");
        }

        private static void Discovery(string primary, string game)
        {
            string steam = Path.Combine(Root, "Steam");
            string other = Game(steam);
            string third = Path.Combine(Root, "Библиотека 3");
            string legacy = Game(third);
            string alias = Path.Combine(Root, "alias");
            Write(steam, @"steamapps\libraryfolders.vdf", "\"libraryfolders\"\n{\n\"0\"\n{\n\"path\" \"" +
                primary.Replace(@"\", @"\\") + "\"\n}\n\"1\" \"" + third + "\"\n\"2\" \"" + alias + "\"\n\"3\" \"..\\bad\"\n}");
            string[] found = SteamLocator.FindLibraries(new[] { null, steam, steam, alias });
            Require(found.Length == 3 && new HashSet<string>(found).SetEquals(new[] { game, other, legacy }),
                "Wrong Steam discovery result, aliases or duplicate entries");
            Inspect(other, "absent");
            Inspection invalid = Inspect(Path.Combine(alias, @"steamapps\common", GameName), "invalid");
            Reject(invalid, false);
            Reject(Inspect(game + @"\..", "invalid"), false);
            string linked = Game(Path.Combine(Root, "linked"));
            Inspection nested = Removal.Inspect(linked);
            Require(nested.State != "ready", "Accepted redirected BepInEx");
            Reject(nested, false);
            Write(primary, Manifest, Acf.Replace("2670630", "0000000"));
            Reject(Inspect(game, "invalid"), false);
            Write(primary, Manifest, Acf.Replace("27571183", "55555555"));
            Inspection plan = Inspect(game, "ready");
            Write(primary, Manifest, Acf);
            NoChange(plan, false);
            string metadata = Path.Combine(game, Metadata);
            File.Move(metadata, metadata + ".missing");
            try { Reject(Inspect(game, "invalid"), false); }
            finally { File.Move(metadata + ".missing", metadata); }
            Console.WriteLine("PASS Steam roots, current/legacy VDF, duplicate entries, wrong path, wrong app and junctions");
        }

        private static void InvalidPairs(string game)
        {
            string core = Path.Combine(game, Core);
            string original = Path.Combine(Root, "original.dll");
            File.Move(core, original);
            NoChange(Inspect(game, "unknown"), false);
            File.Copy(Path.Combine(Root, "RC1", Path.GetFileName(Core)), core);
            NoChange(Inspect(game, "unknown"), false);
            File.WriteAllText(core, "unrecognized bytes");
            NoChange(Inspect(game, "unknown"), false);
            File.Copy(original, core, true);
            Console.WriteLine("PASS incomplete, mixed and unknown DLL pairs rejected");
        }

        private static void Changes(string game)
        {
            Inspection plan = Inspect(game, "ready");
            GameProcess.Running = true;
            try
            {
                Inspect(game, "running");
                NoChange(plan, false);
            }
            finally { GameProcess.Running = false; }
            plan = Inspect(game, "ready");
            string cfg = Path.Combine(game, Config);
            DateTime timestamp = File.GetLastWriteTimeUtc(cfg);
            byte[] bytes = File.ReadAllBytes(cfg);
            bytes[0] ^= 1;
            File.WriteAllBytes(cfg, bytes);
            File.SetLastWriteTimeUtc(cfg, timestamp);
            NoChange(plan, false);

            plan = Inspect(game, "ready");
            string dll = Path.Combine(game, Mod);
            File.AppendAllText(dll, "changed after inspection");
            NoChange(plan, false);
            File.Copy(Path.Combine(Root, "RC10", Path.GetFileName(Mod)), dll, true);

            plan = Inspect(game, "ready");
            var before = Snapshot(game);
            using (File.Open(Path.Combine(game, Core), FileMode.Open, FileAccess.Read, FileShare.None))
                Reject(plan, false);
            Unchanged(game, before);
            plan = Inspect(game, "ready");
            string existing = Write(plan.Backup, "keep.txt", "previous operation");
            NoChange(plan, false);
            Require(File.ReadAllText(existing) == "previous operation", "Existing backup changed");
            Console.WriteLine("PASS process started before confirmation, same-sized edit with old timestamp, locked DLL, occupied backup");
        }

        private static void Interrupt(string game, bool full, bool conflict)
        {
            Inspection plan = Inspect(game, "ready");
            var before = Snapshot(game);
            int moves = 0;
            string replaced = null;
            string error = Reject(plan, full, delegate(string stage)
            {
                if (!stage.StartsWith("В резерве ", StringComparison.Ordinal)) return;
                if (++moves < (full ? 2 : 1)) return;
                if (conflict)
                {
                    replaced = before.Keys.First(name => File.Exists(Path.Combine(plan.Backup, name)));
                    Write(game, replaced, "new file from another application");
                }
                throw new IOException("Test interruption");
            });
            Require(moves >= (full ? 2 : 1), "Interruption was not reached");
            if (!conflict)
            {
                Unchanged(game, before);
                Require(File.Exists(Path.Combine(plan.Backup, "Uninstall.reverted")), "Missing rollback marker");
                Inspect(game, "ready");
                Console.WriteLine("PASS automatic recovery after interrupted " + (full ? "loader" : "mod") + " removal");
                return;
            }
            Require(replaced != null && error.Contains(plan.Backup) &&
                File.Exists(Path.Combine(plan.Backup, "Uninstall.pending")), "Partial backup not reported");
            Reject(Inspect(game, "blocked"), false);
            Require(File.ReadAllText(Path.Combine(game, replaced)) == "new file from another application",
                "Rollback overwrote a new file");
            CheckOriginals(plan, before);
            Console.WriteLine("PASS restore collision preserves both originals and replacement and reports backup");

            // Simulate manual recovery. Nothing outside the game and its original
            // payload needs editing, including the interrupted operation's marker.
            File.Move(Path.Combine(game, replaced), Path.Combine(Root, "preserved-replacement"));
            foreach (string name in before.Keys)
                if (File.Exists(Path.Combine(plan.Backup, name))) MoveBack(game, plan.Backup, name);
            Unchanged(game, before);
            RemoveAndCheck(Inspect(game, "ready"), false, false);
            Console.WriteLine("PASS complete manual recovery, retry and fresh inspection after interrupted rollback");
        }

        private static void GameDuringRemoval()
        {
            string game = Game(Path.Combine(Root, "running"));
            Install(game, "RC10", true);
            Inspection plan = Inspect(game, "ready");
            var before = Snapshot(game);
            int moves = 0;
            try
            {
                string error = Reject(plan, false, delegate(string stage)
                {
                    if (!stage.StartsWith("В резерве ", StringComparison.Ordinal)) return;
                    ++moves;
                    GameProcess.Running = true;
                });
                Require(moves == 1 && error.Contains(plan.Backup), "Removal did not stop when game started");
            }
            finally { GameProcess.Running = false; }
            Inspection blocked = Inspect(game, "blocked");
            Require(blocked.Reason.Contains(plan.Backup), "Pending recovery path not shown");
            CheckOriginals(plan, before);
            Console.WriteLine("PASS game started during transfer, immediate stop with intact files and backup path");
        }

        private static void WithLoader(string game, string archive)
        {
            ZipFile.ExtractToDirectory(archive, game);
            Install(game, "RC1", false);
            RemoveAndCheck(Inspect(game, "ready"), true, true);
            Console.WriteLine("PASS RC1 + stock be.794 full removal before first game launch and restore");
            foreach (string name in new[] { Mod, Core })
                File.Copy(Path.Combine(Root, "RC10", Path.GetFileName(name)), Path.Combine(game, name), true);
            Write(game, Config, "modified by player");
            foreach (string generated in new[] { @"cache\chainloader_typeloader.dat", @"config\BepInEx.cfg",
                "ErrorLog.log", "LogOutput.log", @"interop\Assembly-CSharp.dll", @"interop\assembly-hash.txt",
                @"interop\MethodAddressToToken.db", @"interop\MethodXrefScanCache.db",
                @"unity-libs\UnityEngine.CoreModule.dll", @"unity-libs\6000.3.6.zip" })
                Write(game, @"BepInEx\" + generated, "synthetic " + generated);
            Inspection plan = Inspect(game, "ready");
            Require(plan.CanRemoveLoader, "Stock be.794 rejected " + plan.Reason);
            RemoveAndCheck(plan, false, true);
            Console.WriteLine("PASS RC10 with generated be.794 files, explicit mod-only removal and restore");
            Interrupt(game, true, false);

            plan = Inspect(game, "ready");
            string ini = Path.Combine(game, "doorstop_config.ini");
            byte[] stock = File.ReadAllBytes(ini);
            File.AppendAllText(ini, "\n; local customization\n");
            NoChange(plan, true);
            plan = Inspect(game, "ready");
            Require(!plan.CanRemoveLoader && plan.Reason.Length > 0, "Custom doorstop accepted");
            NoChange(plan, true);
            RemoveAndCheck(plan, false, true);
            File.WriteAllBytes(ini, stock);
            Console.WriteLine("PASS customized loader retained, stale full-removal confirmation rejected");

            foreach (string extra in new[] { @"BepInEx\plugins\Other.dll", Plugins + @"\keep.txt",
                @"BepInEx\patchers\Patch.dll", @"BepInEx\config\Other.cfg", @"dotnet\Extra.dll" })
            {
                string foreign = Write(game, extra, "another owner");
                plan = Inspect(game, "ready");
                Require(!plan.CanRemoveLoader && plan.Reason.Length > 0, "Foreign file not protected " + extra);
                NoChange(plan, true);
                if (extra.Contains("plugins")) RemoveAndCheck(plan, false, true);
                File.Move(foreign, Path.Combine(Root, Path.GetRandomFileName()));
            }
            Console.WriteLine("PASS other plugins, own-folder extras, patchers, configuration and runtime additions protected");
            var before = Snapshot(game);
            bool added = false;
            Reject(Inspect(game, "ready"), true, delegate(string stage)
            {
                if (added || !stage.StartsWith("В резерве ", StringComparison.Ordinal)) return;
                Write(game, @"Mods\Another.dll", "late addition");
                added = true;
            });
            Require(added && File.ReadAllText(Path.Combine(game, @"Mods\Another.dll")) == "late addition",
                "Late mod missing after transfer");
            Directory.Move(Path.Combine(game, "Mods"), Path.Combine(Root, "other-mods"));
            Unchanged(game, before);
            Console.WriteLine("PASS foreign Mods created mid-operation prevents full removal and survives rollback");
            RemoveAndCheck(Inspect(game, "ready"), true, true);
            Console.WriteLine("PASS RC10 + be.794 full removal, repeated attempt refused, byte-identical restoration");

            // All source files fit MAX_PATH. Several would exceed it inside a longer backup path.
            string library = Path.Combine(Root, new string('д', Math.Max(1, 130 - Root.Length)));
            string longGame = Game(library);
            foreach (string name in Loader) MoveBack(longGame, game, name);
            Inspection longPlan = Removal.Inspect(longGame);
            if (longPlan.CanRemoveLoader) RemoveAndCheck(longPlan, true, true);
            else NoChange(longPlan, true);
            Unchanged(longGame, before);
            Console.WriteLine("PASS overlong backup names handled without stranding loader files ("
                + (longPlan.CanRemoveLoader ? "short backup" : "refused") + ")");
        }

        public static int Main(string[] args)
        {
            try
            {
                string profile = Directory.CreateDirectory(Path.Combine(Root, "profile")).FullName;
                foreach (string variable in new[] { "USERPROFILE", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP" })
                    Environment.SetEnvironmentVariable(variable, profile);
                foreach (string file in new[] { "slot.sav", "slot.sav.aio.rollback", @"AllInOne\shop.aios",
                    @"AllInOne\XL\slot.xl", @"Steam\userdata\123\2670630\remote\shop.sav" })
                    Write(profile, file, "synthetic save " + file);
                var saves = Snapshot(profile);

                string primary = Path.Combine(Root, "Игры & (1)");
                string game = Game(primary);
                string previous = Write(Path.GetDirectoryName(game), @"AllInOne-Backup-old\keep", "previous backup");
                Install(game, "RC10", true);
                var original = Snapshot(game);
                Discovery(primary, game);
                Unchanged(game, original);
                InvalidPairs(game);
                Changes(game);
                Interrupt(game, false, false);
                Interrupt(game, false, true);
                GameDuringRemoval();

                foreach (string version in args.Skip(1))
                {
                    string old = Game(Path.Combine(Root, "test-" + version));
                    Install(old, version, false);
                    Inspection plan = Inspect(old, "ready");
                    Require(plan.Version == version && !plan.CanRemoveLoader, "Unexpected version or loader " + version);
                    RemoveAndCheck(plan, false, false);
                    Console.WriteLine("PASS " + version + " pair without loader, config or prior receipt");
                }
                string clean = Game(Path.Combine(Root, "clean"));
                Write(clean, Config, "config only");
                NoChange(Inspect(clean, "absent"), false);
                Console.WriteLine("PASS lone config retained");

                // Use a separate store after the destructive failure simulation.
                string loaderGame = Game(Path.Combine(Root, "Загрузчик"));
                WithLoader(loaderGame, args[0]);
                Unchanged(profile, saves);
                Require(File.ReadAllText(previous) == "previous backup", "Older backup changed");
                Console.WriteLine("PASS game files, synthetic saves, sidecars, Cloud and older backup preserved");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("FAIL " + error);
                return 1;
            }
        }
    }
}
