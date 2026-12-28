using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AllInOne.Uninstall
{
    // Discovery only. Removal.Inspect validates the selected installation again.
    internal static class SteamLocator
    {
        private const string GameName = "Supermarket Simulator";
        private const string Manifest = @"steamapps\appmanifest_2670630.acf";
        private const string Libraries = @"steamapps\libraryfolders.vdf";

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
                catch (Exception) { /* A blocked key need not prevent manual selection. */ }
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            return FindLibraries(roots);
        }

        internal static string[] FindLibraries(IEnumerable<string> roots)
        {
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                try
                {
                    string steam = Local(root);
                    if (!scanned.Add(steam)) continue;
                    libraries.Add(steam);
                    string vdf = Local(Path.Combine(steam, Libraries));
                    if (new FileInfo(vdf).Length > 4 * 1024 * 1024) continue;
                    // Steam's current "path" keys and legacy numbered library entries.
                    foreach (Match match in Regex.Matches(File.ReadAllText(vdf),
                        @"(?im)^[ \t]*""(?:path|\d+)""[ \t]*""([a-z]:[\\/][^""\r\n]*)"""))
                    {
                        try { libraries.Add(Local(match.Groups[1].Value.Replace(@"\\", @"\"))); }
                        catch (Exception) { /* Ignore stale or unsupported library paths. */ }
                    }
                }
                catch (Exception) { /* A missing VDF still leaves the main library. */ }
            }

            var games = new List<string>();
            foreach (string library in libraries)
            {
                try
                {
                    string game = Path.Combine(library, @"steamapps\common", GameName);
                    if (File.Exists(Local(Path.Combine(library, Manifest))) &&
                        File.Exists(Local(Path.Combine(game, GameName + ".exe"))))
                        games.Add(game);
                }
                catch (Exception) { /* No game, unavailable drive or redirected directory. */ }
            }
            games.Sort(StringComparer.OrdinalIgnoreCase);
            return games.ToArray();
        }

        private static string Local(string path)
        {
            if (string.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/]") ||
                Regex.IsMatch(path.Substring(2), @"[:~]|[. ](?:[\\/]|$)"))
                throw new IOException();
            string full = Path.GetFullPath(path);
            string part = Path.GetPathRoot(full);
            var type = new DriveInfo(part).DriveType;
            if (type != DriveType.Fixed && type != DriveType.Removable) throw new IOException();
            // Check ancestors first so that VDF discovery never follows a junction.
            foreach (string name in full.Substring(part.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                part = Path.Combine(part, name);
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            }
            return part;
        }
    }
}
