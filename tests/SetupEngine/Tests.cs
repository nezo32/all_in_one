using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace AllInOne.Setup
{
    // Change process/game pins and inject failures only in disposable copies of the RC10 scripts.
    internal static class Payload
    {
        internal static string[] Archives;
        internal static string Game;
        internal static bool Corrupt;
        private static string failure;
        internal const string Metadata = @"Supermarket Simulator_Data\il2cpp_data\Metadata\global-metadata.dat";

        private static string Hash(string relative)
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(Path.Combine(Game, relative)))
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }

        internal static void Extract(string root)
        {
            if (Corrupt) throw new InvalidDataException();
            ZipFile.ExtractToDirectory(Archives[1], Path.Combine(root, "package"));
            File.Copy(Archives[2], Path.Combine(root, "loader.zip"));
            ZipFile.ExtractToDirectory(Archives[3], Path.Combine(root, "pwsh"));
            foreach (string name in new[] { "install", "update" })
            {
                string script = Path.Combine(root, "package", "scripts", name + ".ps1");
                string source = File.ReadAllText(script)
                    .Replace("$processName = 'Supermarket Simulator'", "$processName = 'SetupFixtureGame'")
                    .Replace("10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52", Hash("GameAssembly.dll"))
                    .Replace("D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6", Hash(Metadata));
                if (name == "update" && failure != null)
                {
                    if (failure == "before")
                        source = source.Replace("$ManifestHash = New-Snapshot", "throw 'fixture before snapshot'");
                    else
                    {
                        const string write = "Set-Plugin $dll \"$package/$relative/$dll\" $plan.After[$dll] $plan.Before[$dll]";
                        if (failure == "exit")
                        {
                            // Confirm last.txt already points at this snapshot, then terminate
                            // the disposable PowerShell child without running its catch block.
                            string probe = "$last = Get-ChildItem -LiteralPath \"$env:LOCALAPPDATA/AllInOne/Setup\" -Recurse -Filter last.txt\n" +
                                "if ([IO.File]::ReadAllText($last.FullName).Trim() -cne \"update|$([IO.Path]::GetFileName($backup))|$ManifestHash\") { throw 'missing receipt' }\n";
                            source = source.Replace(write, probe + write + "\n[Environment]::Exit(91)");
                        }
                        else source = source.Replace(write, write + "\nthrow 'fixture after first write'");
                        if (failure == "partial")
                            source = source.Replace("function Restore-Snapshot {", "function Restore-Snapshot { throw 'fixture rollback failure'");
                    }
                }
                File.WriteAllText(script, source);
            }
        }

        private static void Check(bool valid, string text)
        {
            if (!valid) throw new Exception("FAIL " + text);
            Console.WriteLine("PASS " + text);
        }

        private static void Reject(Installer.Session session, string action, Action<string> progress = null)
        {
            try { session.Run(action, progress ?? Console.WriteLine); }
            catch (Exception ex)
            {
                Check(!ex.Message.Contains(Game) && ex.Message.Length > 0, "safe rejection of " + action);
                return;
            }
            throw new Exception("Expected rejection");
        }

        private static void BlockReceipt(Installer.Session session, string action, string receipt)
        {
            Directory.CreateDirectory(receipt);
            try { Reject(session, action); }
            finally { Directory.Delete(receipt); }
            Check(!session.CanRollback() && Installer.Inspect(Game) == action,
                "unwritable last.txt blocks " + action + " before any game change");
        }

        private static void IncompleteLoader(string expected)
        {
            foreach (string name in new[] { "doorstop_config.ini", @"dotnet\coreclr.dll" })
            {
                string path = Path.Combine(Game, name);
                File.Move(path, path + ".off");
                Check(Installer.Inspect(Game) == "conflict", expected + " missing " + name);
                File.Move(path + ".off", path);
                Check(Installer.Inspect(Game) == expected, "restored " + name);
            }
            string runtime = Path.Combine(Game, @"dotnet\coreclr.dll");
            byte[] original = File.ReadAllBytes(runtime);
            File.WriteAllBytes(runtime, new byte[0]);
            Check(Installer.Inspect(Game) == "conflict", expected + " empty runtime refused");
            File.WriteAllBytes(runtime, original);
            File.AppendAllText(runtime, "external edit");
            Check(Installer.Inspect(Game) == "conflict", expected + " modified runtime refused");
            File.WriteAllBytes(runtime, original);
            Check(Installer.Inspect(Game) == expected, "restored exact runtime");

            string ini = Path.Combine(Game, "doorstop_config.ini");
            byte[] settings = File.ReadAllBytes(ini);
            const string general = "[General]\nenabled=true";
            foreach (string text in new[] { "[General]\n# enabled=true", "[Other]\nenabled=true",
                general + "\nenabled=false", general + "\n[General]", "[General]\nenabled=unknown" })
            {
                File.WriteAllText(ini, text);
                Check(Installer.Inspect(Game) == "loaderUnknown", expected + " ambiguous loader refused");
            }
            File.WriteAllText(ini, "[General]\nenabled=false\n[Other]\nenabled=true");
            Check(Installer.Inspect(Game) == "loaderDisabled", expected + " disabled loader refused");
            File.WriteAllText(ini, "");
            Check(Installer.Inspect(Game) == "loaderEmpty", expected + " empty config refused");
            File.WriteAllBytes(ini, settings);
            Check(Installer.Inspect(Game) == expected, "restored original loader settings");
        }

        public static int Main(string[] args)
        {
            try
            {
                Archives = args;
                string root = AppDomain.CurrentDomain.BaseDirectory;
                foreach (string name in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                    Environment.SetEnvironmentVariable(name, root);
                string library = Path.Combine(root, "Игры & $x (1)");
                string apps = Path.Combine(library, "steamapps");
                Game = Path.Combine(apps, @"common\Supermarket Simulator");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Game, Metadata)));
                foreach (string file in new[] { "Supermarket Simulator.exe", "UnityPlayer.dll", "GameAssembly.dll", Metadata, "slot.sav" })
                    File.WriteAllText(Path.Combine(Game, file), "test");
                Check(Installer.Inspect(Game) == "invalid", "missing ACF");
                const string acf = "\"appid\" \"2670630\"\n\"installdir\" \"Supermarket Simulator\"\n\"buildid\" \"27571183\"\n";
                string path = Path.Combine(apps, "appmanifest_2670630.acf");
                File.WriteAllText(path, acf.Replace("27571183", "11111111"));
                Check(Installer.Inspect(Game) == "conflict", "unsupported build");
                File.WriteAllText(path, acf);
                string steam = Directory.CreateDirectory(Path.Combine(root, "steamapps")).FullName;
                File.WriteAllText(Path.Combine(steam, "libraryfolders.vdf"),
                    "\"path\" \"" + library.Replace(@"\", @"\\") + "\"\n\"1\" \"" + library + "\"\n\"path\" \"..\\bad\"");
                string[] found = Installer.FindLibraries(new[] { null, root, root });
                Check(found.Length == 1 && found[0] == Game, "Steam library + deduplication");
                Check(Installer.Inspect(Game + @"\") == "install", "clean game");
                Check(Installer.Inspect(Game + @"\..") == "invalid", "no alias traversal");
                string foreign = Path.Combine(Game, "version.dll");
                File.WriteAllText(foreign, "other");
                Check(Installer.Inspect(Game) == "conflict", "foreign loader");
                var session = new Installer.Session(Game, root);
                Reject(session, "install");
                File.Delete(foreign);
                Reject(session, "install -File");
                Corrupt = true;
                Reject(session, "install");
                Corrupt = false;
                Check(!session.CanRollback(), "no receipt");
                string receiptDir = Directory.GetDirectories(Path.Combine(root, "AllInOne", "Setup"))[0];
                string receipt = Path.Combine(receiptDir, "last.txt");
                BlockReceipt(session, "install", receipt);
                Console.WriteLine(session.Run("install", Console.WriteLine));
                Check(Installer.Inspect(Game) == "installed", "installed");
                IncompleteLoader("installed");
                Reject(session, "install");
                session = new Installer.Session(Game, root);
                Check(session.CanRollback(), "fresh session reads receipt");
                string trusted = File.ReadAllText(receipt);
                File.WriteAllText(receipt, trusted.Replace(trusted.Split('|')[1], @"..\other"));
                Check(!session.CanRollback(), "no traversal through receipt");
                Reject(session, "rollback");
                File.WriteAllText(receipt, trusted);
                string manifest = Path.Combine(root, "AllInOne", "Backups", trusted.Split('|')[1], "manifest.json");
                byte[] original = File.ReadAllBytes(manifest);
                File.AppendAllText(manifest, "x");
                Check(!session.CanRollback(), "manifest tampering");
                File.WriteAllBytes(manifest, original);
                File.Delete(Path.Combine(Game, "winhttp.dll"));
                Check(Installer.Inspect(Game) == "conflict" && session.CanRollback(), "interrupted removal of bootstrap");
                Console.WriteLine(new Installer.Session(Game, root).Run("rollback", Console.WriteLine));
                Check(!session.CanRollback() && Installer.Inspect(Game) == "install", "rollback of installation");

                ZipFile.ExtractToDirectory(args[2], Game);
                string old = Path.Combine(root, "old");
                ZipFile.ExtractToDirectory(args[0], old);
                const string plugins = @"BepInEx\plugins\AllInOne";
                Directory.CreateDirectory(Path.Combine(Game, plugins));
                foreach (string dll in Directory.GetFiles(Path.Combine(old, plugins), "*.dll"))
                    File.Copy(dll, Path.Combine(Game, plugins, Path.GetFileName(dll)));
                Check(Installer.Inspect(Game) == "update", "RC9 recognized");
                IncompleteLoader("update");
                string mod = Path.Combine(Game, plugins, "AllInOne.Mod.dll");
                string core = Path.Combine(Game, plugins, "AllInOne.Core.dll");
                string oldMod = Path.Combine(old, plugins, "AllInOne.Mod.dll");
                string oldCore = Path.Combine(old, plugins, "AllInOne.Core.dll");
                string ini = Path.Combine(Game, "doorstop_config.ini");
                byte[] settings = File.ReadAllBytes(ini);
                const string disabled = "[General]\nenabled=false";
                Reject(session, "update", delegate(string message) {
                    if (message.StartsWith("Сохраняем прежнюю версию")) File.WriteAllText(ini, disabled);
                });
                Check(File.ReadAllText(ini) == disabled && Hash(mod) == Hash(oldMod) && Hash(core) == Hash(oldCore)
                    && !session.CanRollback(), "loader disabled after Inspect blocks update before snapshot");
                File.WriteAllBytes(ini, settings);
                Reject(session, "update", delegate(string message) {
                    if (message.StartsWith("Проверяем установленные файлы")) File.WriteAllText(ini, "");
                });
                Check(Installer.Inspect(Game) == "loaderEmpty" && session.CanRollback() &&
                    Hash(mod) != Hash(oldMod) && Hash(core) != Hash(oldCore), "empty INI before Verify retains receipt");
                Console.WriteLine(new Installer.Session(Game, root).Run("rollback", Console.WriteLine));
                Check(!session.CanRollback() && File.ReadAllText(ini) == "" && Hash(mod) == Hash(oldMod)
                    && Hash(core) == Hash(oldCore), "rollback restores RC9 pair and preserves empty INI");
                File.WriteAllBytes(ini, settings);
                BlockReceipt(session, "update", receipt);
                failure = "partial";
                BlockReceipt(session, "update", receipt);
                failure = null;
                string changed = null;
                Reject(session, "update", delegate(string message) {
                    if (message.StartsWith("Сохраняем прежнюю версию"))
                    {
                        File.AppendAllText(mod, "external edit");
                        changed = Hash(mod);
                    }
                });
                Check(changed != null && Hash(mod) == changed && Hash(core) == Hash(oldCore) && !session.CanRollback(),
                    "pair changed after Inspect refused under lock");
                File.Copy(oldMod, mod, true);
                Console.WriteLine(session.Run("update", Console.WriteLine));
                Check(Installer.Inspect(Game) == "installed", "RC10 after update");
                string previous = File.ReadAllText(receipt);
                File.Copy(oldMod, mod, true);
                Check(Installer.Inspect(Game) == "conflict" && session.CanRollback(), "interrupted rollback of one DLL");
                Console.WriteLine(new Installer.Session(Game, root).Run("rollback", Console.WriteLine));
                Check(Installer.Inspect(Game) == "update" && Hash(mod) == Hash(oldMod) && Hash(core) == Hash(oldCore),
                    "RC9 after rollback");

                // A previous receipt may survive if the original pair was restored outside this setup.
                File.WriteAllText(receipt, previous);
                using (File.OpenRead(receipt)) Reject(session, "update");
                Check(Installer.Inspect(Game) == "update" && File.ReadAllText(receipt) == previous,
                    "locked last.txt preserves both original DLLs and previous receipt");
                string updates = Path.Combine(root, "AllInOne", "Updates");
                int count = Directory.GetDirectories(updates).Length;
                foreach (string mode in new[] { "before", "full", "partial" })
                {
                    failure = mode;
                    Reject(session, "update");
                    failure = null;
                    session = new Installer.Session(Game, root);
                    if (mode != "before") count++;
                    Check(Directory.GetDirectories(updates).Length == count, mode + " snapshot count");
                    Check(session.CanRollback(), mode + " failure retains a valid receipt");
                    if (mode != "partial")
                        Check(Installer.Inspect(Game) == "update" && File.ReadAllText(receipt) == previous,
                            mode + " failure leaves previous receipt intact");
                }
                string current = File.ReadAllText(receipt);
                Check(Installer.Inspect(Game) == "conflict" && current != previous &&
                    Hash(mod) != Hash(oldMod) && Hash(core) == Hash(oldCore), "partial auto-rollback saves new snapshot");
                string updated = Hash(mod);
                File.AppendAllText(core, "x");
                string foreignHash = Hash(core);
                Reject(session, "rollback");
                Check(Hash(core) == foreignHash && Hash(mod) == updated
                    && File.ReadAllText(receipt) == current, "foreign DLL blocks all writes and preserves recovery");
                File.Copy(oldCore, core, true);
                Console.WriteLine(new Installer.Session(Game, root).Run("rollback", Console.WriteLine));
                Check(!session.CanRollback() && Hash(mod) == Hash(oldMod) && Hash(core) == Hash(oldCore),
                    "recovery after partial auto-rollback restores both DLLs");
                failure = "exit";
                Reject(session, "update");
                failure = null;
                session = new Installer.Session(Game, root);
                Check(session.CanRollback() && Hash(mod) == updated && Hash(core) == Hash(oldCore),
                    "receipt persisted before first write survives abrupt child exit");
                Console.WriteLine(session.Run("rollback", Console.WriteLine));
                Check(!session.CanRollback() && Hash(mod) == Hash(oldMod) && Hash(core) == Hash(oldCore),
                    "restarted session restores both DLLs after abrupt exit");
                Check(File.ReadAllText(Path.Combine(Game, "slot.sav")) == "test", "foreign file preserved");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
