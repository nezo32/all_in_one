using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

// Invoked only by Run.ps1 in a new empty test directory. No registry discovery or UI.
internal static class Checks
{
    const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    const string Plugins = @"BepInEx\plugins\AllInOne";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Profile = Path.Combine(Root, "Профиль QA");
    static readonly string Apps = Path.Combine(Root, @"Игры & $x (QA)\steamapps");
    static readonly string Game = Path.Combine(Apps, @"common\Supermarket Simulator");
    static readonly string Mod = Path.Combine(Game, Plugins, "AllInOne.Mod.dll");
    static Type installer;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL " + text);
        Console.WriteLine("PASS " + text);
    }

    static string Hash(string file)
    {
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    static string State()
    {
        return (string)installer.GetMethod("Inspect", Static).Invoke(null, new object[] { Game });
    }

    static object Session()
    {
        Type type = installer.GetNestedType("Session", BindingFlags.NonPublic);
        return Activator.CreateInstance(type, Instance, null, new object[] { Game, Profile }, null);
    }

    static bool CanRollback()
    {
        object session = Session();
        return (bool)session.GetType().GetMethod("CanRollback", Instance).Invoke(session, null);
    }

    static void Run(string action, string expected, bool corruptBeforeVerify = false)
    {
        object session = Session();
        bool verifying = false;
        Action<string> progress = delegate(string message) {
            if (!message.Contains("Проверяем установленные файлы")) return;
            verifying = true;
            if (corruptBeforeVerify) File.AppendAllText(Mod, "changed");
        };
        string result;
        try
        {
            result = (string)session.GetType().GetMethod("Run", Instance).Invoke(session, new object[] { action, progress });
        }
        catch (TargetInvocationException error)
        {
            if (expected == null || !error.InnerException.Message.Contains(expected)) throw;
            Check(!error.InnerException.Message.Contains(Root) && (!corruptBeforeVerify || verifying),
                action + " rejected: " + expected);
            return;
        }
        Check(expected == null && (action == "rollback" || verifying), result);
    }

    static void TestLoader(string core, string ready)
    {
        string path = Path.Combine(Game, "doorstop_config.ini");
        byte[] original = File.ReadAllBytes(path);
        string pair = Hash(Mod) + Hash(core);
        bool receipt = CanRollback();
        foreach (string text in new[] { "", "[General]\nenabled = false\n[Other]\nenabled=true", "[General]" })
        {
            File.WriteAllText(path, text);
            string config = Hash(path);
            string expected = text == "" ? "loaderEmpty" : text == "[General]" ? "loaderUnknown" : "loaderDisabled";
            Check(State() == expected, ready + " reports " + expected);
            Run("update", "Состояние игры изменилось");
            Check(pair == Hash(Mod) + Hash(core) && config == Hash(path) && receipt == CanRollback(),
                "refusal preserves pair, configuration and recovery");
        }
        File.WriteAllBytes(path, original);
        Check(State() == ready, "restored INI returns to " + ready);
    }

    static void TestUpdate(string source, string label, bool interrupt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Mod));
        var core = Path.Combine(Game, Plugins, "AllInOne.Core.dll");
        foreach (string file in new[] { Mod, core })
            File.Copy(Path.Combine(source, Path.GetFileName(file)), file, true);
        string before = Hash(Mod) + Hash(core);
        Check(State() == "update", label + " recognized");
        if (label == "RC9" && !interrupt) TestLoader(core, "update");
        if (interrupt)
        {
            Run("update", "Проверка не пройдена", true);
            Check(CanRollback(), "verification failure retains receipt");
            Run("rollback", "Не удалось завершить откат");
            Check(CanRollback() && File.ReadAllBytes(Mod).Last() == (byte)'d', "foreign change preserved");
            File.Copy(Path.Combine(Root, "fixture", Plugins, Path.GetFileName(Mod)), Mod, true);
        }
        else Run("update", null);
        Check(State() == "installed" && CanRollback(), label + " updated to RC10 with persisted receipt");
        if (label == "RC9" && !interrupt) TestLoader(core, "installed");
        Run("rollback", null);
        Check(State() == "update" && !CanRollback() && before == Hash(Mod) + Hash(core), label + " restored byte-for-byte");
    }

    static int Main(string[] args)
    {
        try
        {
            Directory.CreateDirectory(Profile);
            foreach (string name in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                Environment.SetEnvironmentVariable(name, Profile);
            var metadata = Path.Combine(Game, @"Supermarket Simulator_Data\il2cpp_data\Metadata\global-metadata.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(metadata));
            foreach (string name in new[] { "Supermarket Simulator.exe", "GameAssembly.dll", "UnityPlayer.dll", "slot.sav", metadata })
                File.WriteAllText(Path.Combine(Game, name), "fixture");
            var exe = Assembly.Load(File.ReadAllBytes(args[0]));
            installer = exe.GetType("AllInOne.Setup.Installer", true);
            Check(State() == "invalid" && !CanRollback(), "original EXE refuses missing manifest");
            File.WriteAllText(Path.Combine(Apps, "appmanifest_2670630.acf"),
                "\"appid\" \"2670630\"\n\"installdir\" \"Supermarket Simulator\"\n\"buildid\" \"27571183\"\n");
            string state = State();
            Check(state == "running" || state == "install", "original EXE detects " + state);
            var extract = exe.GetType("AllInOne.Setup.Payload", true).GetMethod("Extract", Static);
            string unpack = Directory.CreateDirectory(Path.Combine(Root, "Ресурсы EXE")).FullName;
            extract.Invoke(null, new object[] { unpack });
            Check(Hash(Path.Combine(unpack, "loader.zip")) == "0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60" &&
                File.Exists(Path.Combine(unpack, @"pwsh\pwsh.exe")) && File.Exists(Path.Combine(unpack, @"pwsh\LICENSE.txt")) &&
                File.Exists(Path.Combine(unpack, @"pwsh\ThirdPartyNotices.txt")) &&
                File.Exists(Path.Combine(unpack, @"package\scripts\install.ps1")) &&
                File.Exists(Path.Combine(unpack, @"package\scripts\update.ps1")), "original embedded payload and licenses");
            bool refused = false;
            try { extract.Invoke(null, new object[] { unpack }); }
            catch (TargetInvocationException ex) { refused = ex.InnerException is IOException; }
            Check(refused, "no overwrite of extraction directory");

            installer = Assembly.Load(File.ReadAllBytes(args[1])).GetType("AllInOne.Setup.Installer", true);
            Check(State() == "install", "synthetic Steam game");
            string foreign = Path.Combine(Game, "winhttp.dll");
            File.WriteAllText(foreign, "external");
            Run("install", "Состояние игры изменилось");
            Check(File.ReadAllText(foreign) == "external", "existing bootstrap preserved");
            File.Delete(foreign);
            File.WriteAllText(metadata, "bad");
            Run("install", "27571183");
            Check(!CanRollback() && !File.Exists(foreign), "wrong metadata refused before mutation");
            File.WriteAllText(metadata, "fixture");
            Run("install", null);
            Check(State() == "installed" && CanRollback(), "RC10 installed");
            Run("install", "Состояние игры изменилось");
            Run("rollback", null);
            Check(State() == "install" && !CanRollback(), "clean after rollback");
            ZipFile.ExtractToDirectory(Path.Combine(unpack, "loader.zip"), Game);
            ZipFile.ExtractToDirectory(args[2], Path.Combine(Root, "rc1"));
            ZipFile.ExtractToDirectory(args[3], Path.Combine(Root, "rc2"));
            ZipFile.ExtractToDirectory(args[4], Path.Combine(Root, "rc3"));
            ZipFile.ExtractToDirectory(args[5], Path.Combine(Root, "rc4"));
            ZipFile.ExtractToDirectory(args[6], Path.Combine(Root, "rc5"));
            ZipFile.ExtractToDirectory(args[7], Path.Combine(Root, "rc6"));
            ZipFile.ExtractToDirectory(args[8], Path.Combine(Root, "rc7"));
            ZipFile.ExtractToDirectory(args[9], Path.Combine(Root, "rc8"));
            ZipFile.ExtractToDirectory(args[10], Path.Combine(Root, "rc9"));
            string other = Path.Combine(Game, @"BepInEx\plugins\other.dll");
            File.WriteAllText(other, "foreign plugin");
            string rc1 = Path.Combine(Root, "rc1", Plugins);
            string rc2 = Path.Combine(Root, "rc2", Plugins);
            string rc3 = Path.Combine(Root, "rc3", Plugins);
            string rc4 = Path.Combine(Root, "rc4", Plugins);
            string rc5 = Path.Combine(Root, "rc5", Plugins);
            string rc6 = Path.Combine(Root, "rc6", Plugins);
            string rc7 = Path.Combine(Root, "rc7", Plugins);
            string rc8 = Path.Combine(Root, "rc8", Plugins);
            string rc9 = Path.Combine(Root, "rc9", Plugins);
            TestUpdate(rc1, "RC1", false);
            File.Copy(Path.Combine(rc2, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC1 and RC2 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc2, "RC2", false);
            File.Copy(Path.Combine(rc3, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC2 and RC3 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc3, "RC3", false);
            File.Copy(Path.Combine(rc4, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC3 and RC4 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc4, "RC4", false);
            File.Copy(Path.Combine(rc5, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC4 and RC5 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc5, "RC5", false);
            File.Copy(Path.Combine(rc6, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC5 and RC6 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc6, "RC6", false);
            File.Copy(Path.Combine(rc7, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC6 and RC7 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc7, "RC7", false);
            File.Copy(Path.Combine(rc8, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC7 and RC8 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc8, "RC8", false);
            File.Copy(Path.Combine(rc9, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC8 and RC9 refused");
            Run("update", "Состояние игры изменилось");
            TestUpdate(rc9, "RC9", false);
            File.Copy(Path.Combine(Root, "fixture", Plugins, Path.GetFileName(Mod)), Mod, true);
            Check(State() == "conflict", "mixed RC9 and RC10 refused");
            Run("update", "Состояние игры изменилось");
            if (args.Length > 11) TestUpdate(args[11], "0.1.0", false);
            TestUpdate(rc9, "RC9", true);
            Check(File.ReadAllText(Path.Combine(Game, "slot.sav")) == "fixture" &&
                File.ReadAllText(other) == "foreign plugin", "foreign plugin and save preserved");
            Check(!Directory.EnumerateFiles(Profile, "pwsh.exe", SearchOption.AllDirectories).Any(), "temporary runtime cleaned");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
