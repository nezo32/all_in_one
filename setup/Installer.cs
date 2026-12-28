using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AllInOne.Setup
{
    internal static class Installer
    {
        private const string Name = "Supermarket Simulator";
        private const string Manifest = "appmanifest_2670630.acf";
        private const string Plugins = @"BepInEx\plugins\AllInOne";
        private const string Metadata = @"Supermarket Simulator_Data\il2cpp_data\Metadata\global-metadata.dat";
        private const string CloseGame = "Закройте игру и повторите попытку.";
        private static readonly string[] LoaderPaths = {
            "BepInEx", "dotnet", "winhttp.dll", ".doorstop_version", "doorstop_config.ini", "changelog.txt"
        };
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

        internal static string[] FindGames()
        {
            var roots = new List<string>();
            foreach (string key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam" })
            {
                try
                {
                    roots.Add(Registry.GetValue(key, "SteamPath", null) as string);
                    roots.Add(Registry.GetValue(key, "InstallPath", null) as string);
                }
                catch (Exception) { /* Manual selection remains available. */ }
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            return FindLibraries(roots);
        }

        internal static string[] FindLibraries(IEnumerable<string> roots)
        {
            var libraries = new HashSet<string>(Same);
            foreach (string root in roots)
            {
                try
                {
                    string steam = Local(root);
                    if (!libraries.Add(steam)) continue;
                    string vdf = ReadText(Path.Combine(steam, @"steamapps\libraryfolders.vdf"));
                    // Both Steam's current "path" keys and legacy numeric entries.
                    foreach (Match match in Regex.Matches(vdf, @"(?im)^\s*""(?:path|\d+)""\s*""([a-z]:[\\/][^""]+)"""))
                    {
                        try { libraries.Add(Local(match.Groups[1].Value.Replace(@"\\", @"\"))); }
                        catch (Exception) { /* Ignore stale library entries. */ }
                    }
                }
                catch (Exception) { /* Missing Steam/VDF or unavailable drive. */ }
            }
            var games = new List<string>();
            foreach (string library in libraries)
            {
                string game = Path.Combine(library, @"steamapps\common", Name);
                if (File.Exists(Path.Combine(library, "steamapps", Manifest)) && File.Exists(Path.Combine(game, Name + ".exe")))
                    games.Add(game);
            }
            games.Sort(Same);
            return games.ToArray();
        }

        // Apply the same local-path restrictions as the packaged scripts before opening files.
        private static string Local(string path)
        {
            if (string.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/]") ||
                Regex.IsMatch(path.Substring(2), @"[:~]|[. ](?:[\\/]|$)") || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                throw new IOException();
            string full = Path.GetFullPath(path);
            if (full.Length > 3) full = full.TrimEnd('\\');
            for (string item = full; item != null; item = Path.GetDirectoryName(item))
            {
                try
                {
                    if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return full;
        }

        private static string ReadText(string path)
        {
            if (new FileInfo(Local(path)).Length > 4 * 1024 * 1024) throw new IOException();
            return File.ReadAllText(path);
        }

        private static string Digest(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static string Hash(string folder, string file)
        {
            using (var stream = File.OpenRead(Local(Path.Combine(folder, file)))) return Digest(stream);
        }

        // Keep in sync with update.ps1. Only a single explicit [General] enabled=true
        // confirms the setting. Other sections and commented examples do not count.
        private static string CheckDoorstop(string game, string ready)
        {
            string text = ReadText(Path.Combine(game, "doorstop_config.ini"));
            if (string.IsNullOrWhiteSpace(text)) return "loaderEmpty";
            bool general = false, seen = false;
            string enabled = null;
            using (var reader = new StringReader(text))
            {
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    string line = raw.Trim();
                    if (line.StartsWith("[", StringComparison.Ordinal))
                    {
                        general = Same.Equals(line, "[General]");
                        if (general && seen) return "loaderUnknown";
                        if (general) seen = true;
                        continue;
                    }
                    int split = line.IndexOf('=');
                    if (!general || split < 0 || !Same.Equals(line.Substring(0, split).Trim(), "enabled")) continue;
                    if (enabled != null) return "loaderUnknown";
                    enabled = line.Substring(split + 1).Trim();
                }
            }
            if (Same.Equals(enabled, "true")) return ready;
            return Same.Equals(enabled, "false") ? "loaderDisabled" : "loaderUnknown";
        }

        internal static string Inspect(string game)
        {
            bool supported;
            try
            {
                game = Local(game);
                if (!Same.Equals(Path.GetFileName(game), Name)) return "invalid";
                foreach (string file in new[] { Name + ".exe", "UnityPlayer.dll", "GameAssembly.dll", Metadata })
                    if (!File.Exists(Local(Path.Combine(game, file)))) return "invalid";
                var parent = Directory.GetParent(game).Parent;
                if (parent == null) return "invalid";
                string acf = ReadText(Path.Combine(parent.FullName, Manifest));
                if (!Regex.IsMatch(acf, @"(?im)^\s*""appid""\s+""2670630""\s*$") ||
                    !Regex.IsMatch(acf, @"(?im)^\s*""installdir""\s+""Supermarket Simulator""\s*$")) return "invalid";
                supported = Regex.IsMatch(acf, @"(?im)^\s*""buildid""\s+""27571183""\s*$");
            }
            catch (Exception) { return "invalid"; }

            try
            {
                var processes = Process.GetProcessesByName(Name);
                foreach (var process in processes) process.Dispose();
                if (processes.Length > 0) return "running";
                if (!supported) return "conflict";
                foreach (string name in new[] { "MelonLoader", "Mods", "Plugins", "version.dll", "dobby.dll" })
                    if (Exists(game, name)) return "conflict";
                if (!Exists(game, "BepInEx"))
                {
                    foreach (string name in LoaderPaths)
                        if (Exists(game, name)) return "conflict";
                    return "install";
                }
                // Match update.ps1's be.794 pins. Never load an assembly from the game.
                if (!File.Exists(Local(Path.Combine(game, "doorstop_config.ini"))) ||
                    Hash(game, @"dotnet\coreclr.dll") != "04377968C540F704AAE92ECB0EC9BBFD5FDDFE226DFCA30AA3EEB52006A44FD8" ||
                    Hash(game, "winhttp.dll") != "0F39399EBA05DEA9419781187AE2A6B0555AFCDF1859F1319B6213BE7729013B" ||
                    Hash(game, @"BepInEx\core\BepInEx.Core.dll") != "8C3FF9591881426EB4A271CDD1969EEC5B7E3F29F164EE070FBDDAED18A465AF" ||
                    Hash(game, @"BepInEx\core\BepInEx.Unity.IL2CPP.dll") != "E46B8D51D34F09317897AD0797302055E193C5FDAD7DD2CAC8710C41C28A76B7")
                    return "conflict";
                string mod = Hash(game, Plugins + @"\AllInOne.Mod.dll");
                string core = Hash(game, Plugins + @"\AllInOne.Core.dll");
                if (mod == "95462383C0ED9D821B32F5BDC67B66D2AAB0DD036596500D76D8CD223BBFBBB9" &&
                    core == "6459DAE04AF8BC0D029649ED30AA19EE41CB0018072A0102DC4AA12DB8E59D3F") return CheckDoorstop(game, "installed");
                // Only complete, known pairs from RC9 through RC1 and the original 0.1.0 with Core 1.0.0.
                if ((mod == "63091D342780B51597CD34CFB9B143D7C220CDD74CD361D4FEE61B81B74AB357" &&
                     core == "7383AFA0277A4CE3ACA0F6D83F96638A9BDE28C2F7A1303CECBADF5E18AB29F8") ||
                    (mod == "0F97AFE07D6C63DC10CABB7D10DC23C4580D21BC9B3F3E1C67669C4D9C001FA7" &&
                     core == "D6E7C9966A90ACFA5B4DCA5AB1684EEFFA9452427A22B8F1D3890FB6382994A2") ||
                    (mod == "026B36BEB4D50FC709B99F3FADD5CC0E5D0C220C4FE953E5829E422600AC7A73" &&
                     core == "1074415BE82FD417C73C44DD7AAAD8FA299F57A9C9E6729A819C58C7C059AD87") ||
                    (mod == "EA0D86BCDCB80F9256B723F990246C3B09A36542F739E29FE95B0702E665170C" &&
                     core == "1685F4795D6DAFD2B7DAE40DC4826C0FF9BCD67DD56FD74712322B9F4E84EF71") ||
                    (mod == "2DB19DF80C055FEBB1DC60829B3ECF84EC411C47A8A6DBCACCF29C092E75D734" &&
                     core == "67714EFC74F87E8070DBAF1CA2C618EFCD217FCC5C6D4B0890644D84C5675C22") ||
                    (mod == "CA3C669AF2DAE4EFC771D484C932A887B1724275D384C3ADB04394C5D4872E99" &&
                     core == "A47BFF87B3879E8461E08F56D1FBCD42FD42074A66B592B11DC577A17045E0CC") ||
                    (mod == "7DDA880A8F4246F1683A679DEB25EE089873D836C7DBCA099558AC442F3F0A92" &&
                     core == "84B10C0B6185441249ECBE61F9CA02DDCF7880240D2618388D550E0369E9FB2B") ||
                    (mod == "90B3311AB93BC3498C822200A613B57DD2A165942ACE2C0F5F65F3BAEA6B1E9D" &&
                     core == "FBC5CA14BAD7365416C12CBA9B4D5EDD07D31A2FD27247748B0DB2CDC75A0ACF") ||
                    (mod == "177BB73D8BFCF7DF22010AF805072C6949E9A8236EF587376D0C6386756DFB10" &&
                     core == "01748BD36B98C4877B8AE3FE916B5158FE34E67E51A9AF89649C6BC7916209F6") ||
                    (mod == "3C205E454D815DA556FCA4977CD9B70996751AA82A16E1012B1AC6BDEB110945" &&
                     core == "3E92328BC25242511716E6B718F1D0D33B677F816B845E9F598BEB0B6B76067B")) return CheckDoorstop(game, "update");
                return "conflict";
            }
            catch (Exception) { return "conflict"; }
        }

        private static bool Exists(string game, string name)
        {
            string path = Local(Path.Combine(game, name));
            return Directory.Exists(path) || File.Exists(path);
        }

        private static Session ForGame(string game)
        {
            return new Session(game, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        internal static bool CanRollback(string game)
        {
            try { return ForGame(game).CanRollback(); }
            catch (Exception) { return false; }
        }

        internal static string Run(string game, string action, Action<string> progress)
        {
            Session session;
            try { session = ForGame(game); }
            catch (Exception) { throw new SetupError("Проверьте путь к игре и доступ к локальной папке пользователя."); }
            return session.Run(action, progress);
        }

        private sealed class SetupError : Exception
        {
            internal SetupError(string message) : base(message) { }
        }

        internal sealed class Session
        {
            private readonly string game, home, receipts, last;

            internal Session(string gamePath, string localAppData)
            {
                game = Local(gamePath);
                home = Local(Path.Combine(localAppData, "AllInOne"));
                if (home.StartsWith(game + @"\", StringComparison.OrdinalIgnoreCase)) throw new IOException();
                using (var bytes = new MemoryStream(Encoding.UTF8.GetBytes(game.ToUpperInvariant())))
                    receipts = Local(Path.Combine(home, "Setup", Digest(bytes)));
                last = Local(Path.Combine(receipts, "last.txt"));
            }

            private string Backups(string operation)
            {
                return Local(Path.Combine(home, operation == "install" ? "Backups" : "Updates"));
            }

            // Bind a receipt to a fixed snapshot directory, never take a command or path from disk.
            private sealed class Receipt
            {
                internal string Operation, Backup, Hash, Previous;
            }

            private Receipt ReadReceipt()
            {
                return ValidateReceipt(ReadText(last).TrimEnd('\r', '\n'));
            }

            private Receipt ValidateReceipt(string value)
            {
                string[] fields = value.Split('|');
                if (fields.Length != 3 || (fields[0] != "install" && fields[0] != "update") ||
                    !Regex.IsMatch(fields[1], @"\A[0-9a-fA-F]{32}\z") || !Regex.IsMatch(fields[2], @"\A[0-9A-F]{64}\z"))
                    throw new IOException();
                string backup = Local(Path.Combine(Backups(fields[0]), fields[1]));
                if (Hash(backup, "manifest.json") != fields[2]) throw new IOException();
                return new Receipt { Operation = fields[0], Backup = backup, Hash = fields[2] };
            }

            internal bool CanRollback()
            {
                try { ReadReceipt(); return true; }
                catch (Exception) { return false; }
            }

            // Both scripts can fail even after a successful automatic rollback.
            // Compare the affected files directly, independently of Steam or a running game.
            private bool Restored(Receipt snapshot)
            {
                try
                {
                    if (snapshot.Operation == "install")
                    {
                        foreach (string name in LoaderPaths)
                            if (Exists(game, name)) return false;
                    }
                    else
                    {
                        foreach (string dll in new[] { "AllInOne.Mod.dll", "AllInOne.Core.dll" })
                            if (Hash(game, Path.Combine(Plugins, dll)) != Hash(snapshot.Backup, dll)) return false;
                    }
                    return true;
                }
                catch (Exception) { return false; }
            }

            private Receipt SaveReceipt(string action, string value)
            {
                Receipt snapshot = ValidateReceipt(value);
                if (snapshot.Operation != action) throw new IOException();
                string temp = Path.Combine(receipts, Guid.NewGuid().ToString("N"));
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(value + Environment.NewLine);
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    {
                        file.Write(bytes, 0, bytes.Length);
                        file.Flush(true);
                    }
                    if (File.Exists(Local(last)))
                    {
                        snapshot.Previous = temp + ".previous";
                        File.Replace(temp, last, snapshot.Previous);
                    }
                    else File.Move(temp, last);
                    return snapshot;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }

            private void ConfirmSnapshot(Process process, string operation, out Receipt snapshot)
            {
                // The script waits for one byte. EOF (including a crashed EXE) must abort it.
                snapshot = null;
                using (var input = process.StandardInput)
                {
                    string value = process.StandardOutput.ReadLine();
                    if (value == null) return; // Preflight failed before taking a snapshot.
                    snapshot = SaveReceipt(operation, value);
                    input.BaseStream.WriteByte(1);
                    input.BaseStream.Flush();
                }
            }

            internal string Run(string action, Action<string> progress)
            {
                try
                {
                    if (progress == null) progress = delegate { };
                    if (action != "install" && action != "update" && action != "rollback")
                        throw new SetupError("Выберите действие ещё раз.");
                    progress("Проверяем папку игры…");
                    string state = Inspect(game);
                    if (state == "running") throw new SetupError(CloseGame);
                    if (state == "invalid" || (action != "rollback" && action != state))
                        throw new SetupError("Состояние игры изменилось. Проверьте папку ещё раз.");
                    Directory.CreateDirectory(receipts);
                    using (File.Open(Local(Path.Combine(receipts, "setup.lock")), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    {
                        Receipt receipt = null;
                        if (action == "rollback")
                        {
                            try { receipt = ReadReceipt(); }
                            catch (Exception) { throw new SetupError("Не удалось проверить резервную копию. Сохраните её для диагностики."); }
                        }
                        string root = Local(Path.Combine(home, Guid.NewGuid().ToString("N")));
                        if (Directory.Exists(root)) throw new IOException();
                        Directory.CreateDirectory(root);
                        try
                        {
                            progress("Распаковываем установщик…");
                            Payload.Extract(root);
                            if (receipt != null)
                            {
                                progress("Проверяем резервную копию и отменяем изменение…");
                                Invoke(root, receipt.Operation, "Rollback", receipt);
                                File.Delete(last);
                                return "Последнее изменение мода отменено. Сохранения игры остались на месте.";
                            }
                            progress(action == "install" ? "Создаём копию и устанавливаем мод…" : "Сохраняем прежнюю версию и обновляем мод…");
                            receipt = Invoke(root, action, null, null);
                            progress("Проверяем установленные файлы…");
                            Invoke(root, action, "Verify", receipt);
                            return action == "install" ? "Мод установлен и проверен." : "Мод обновлён и проверен.";
                        }
                        finally
                        {
                            try { Directory.Delete(root, true); }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                catch (SetupError) { throw; }
                catch (InvalidDataException) { throw new SetupError("Установщик повреждён. Заново скопируйте его и повторите попытку."); }
                catch (PathTooLongException) { throw new SetupError("Путь слишком длинный. Выберите библиотеку Steam с более коротким путём."); }
                catch (UnauthorizedAccessException) { throw new SetupError("Нет доступа к файлам. Проверьте права на запись в папку игры и профиль Windows."); }
                catch (Exception) { throw new SetupError("Операция не завершена. Проверьте свободное место, доступ к файлам и закройте другие установщики."); }
            }

            private Receipt Invoke(string root, string operation, string mode, Receipt receipt)
            {
                string pwsh = Path.Combine(root, "pwsh");
                string script = Path.Combine(root, "package", "scripts", operation + ".ps1");
                // Every path is absolute, has no quotes or trailing slash and is passed as data via -File.
                string args = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script +
                    "\" -GamePath \"" + game + "\"";
                if (receipt == null)
                {
                    args += " -WaitForReceipt -BackupRoot \"" + Backups(operation) + "\"";
                    if (operation == "install") args += " -LoaderZip \"" + Path.Combine(root, "loader.zip") + "\"";
                }
                else args += " -" + mode + " \"" + receipt.Backup + "\" -ManifestHash " + receipt.Hash;

                var start = new ProcessStartInfo(Path.Combine(pwsh, "pwsh.exe"), args)
                {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = mode == null,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                var env = start.EnvironmentVariables;
                // Don't inherit SDK startup hooks or profilers from the launching shell.
                foreach (string key in new[] { "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE",
                    "CORECLR_ENABLE_PROFILING", "COR_ENABLE_PROFILING", "DOTNET_ENABLE_PROFILING" }) env.Remove(key);
                env["PATH"] = pwsh + ";" + Environment.SystemDirectory;
                env["PSModulePath"] = Path.Combine(pwsh, "Modules");
                env["POWERSHELL_TELEMETRY_OPTOUT"] = "1";
                env["POWERSHELL_UPDATECHECK"] = "Off";
                env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                env["NO_COLOR"] = "1";
                using (var process = Process.Start(start))
                {
                    var error = process.StandardError.ReadToEndAsync();
                    bool receiptError = false;
                    if (mode == null)
                    {
                        try { ConfirmSnapshot(process, operation, out receipt); }
                        catch (Exception) { receiptError = true; }
                    }
                    process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    bool failed = process.ExitCode != 0;
                    if (mode == null)
                    {
                        // The new receipt is already durable even if the child exited abruptly.
                        // Only revert it when both original files (or a clean game) are confirmed.
                        if (receipt != null && failed && Restored(receipt))
                        {
                            if (receipt.Previous != null) File.Replace(receipt.Previous, last, null);
                            else File.Delete(last);
                            receipt = null;
                        }
                        else if (receipt != null && receipt.Previous != null) File.Delete(receipt.Previous);
                        if (receiptError || (!failed && receipt == null))
                            throw new SetupError("Не удалось сохранить данные для отката. Не запускайте игру. Сохраните папку AllInOne в %LOCALAPPDATA%.");
                        if (failed && receipt != null)
                            throw new SetupError("Операция прервана. Закройте игру и попробуйте отменить изменение из резервной копии.");
                    }
                    if (!failed) return receipt;
                    string message = error.GetAwaiter().GetResult();
                    if (message.Contains("Game is running")) throw new SetupError(CloseGame);
                    if (message.Contains("Unexpected game binary") || message.Contains("Expected Steam build") ||
                        message.Contains("GameAssembly.dll") || message.Contains("global-metadata.dat"))
                        throw new SetupError("Файлы игры не совпадают со сборкой Steam 27571183. Проверьте версию игры.");
                    if (mode == "Verify") throw new SetupError("Проверка не пройдена. Не запускайте игру. Сохраните резервную копию и попробуйте откат.");
                    if (mode == "Rollback") throw new SetupError("Не удалось завершить откат. Проверьте файлы игры и резервную копию.");
                    throw new SetupError("Операция прервана. Не запускайте игру. Проверьте файлы, права на запись и свободное место.");
                }
            }
        }
    }
}
