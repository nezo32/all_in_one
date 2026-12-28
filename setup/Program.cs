using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;

[assembly: AssemblyTitle("All In One Setup")]
[assembly: AssemblyProduct("All In One")]
[assembly: AssemblyVersion("1.0.0.10")]
[assembly: AssemblyInformationalVersion("1.0.0-rc.10")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace AllInOne.Setup
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 1 && args[0] == "--licenses")
                Payload.ShowLicenses(null);
            else
                Application.Run(new MainForm());
        }
    }

    internal static class Payload
    {
        private const string Damaged = "Установщик повреждён. Заново скопируйте его и повторите попытку.";

        private static Stream OpenVerified(string name, string expected)
        {
            var stream = typeof(Payload).Assembly.GetManifestResourceStream(name);
            if (stream == null)
                throw new InvalidDataException(Damaged);

            try
            {
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (hash != expected)
                        throw new InvalidDataException(Damaged);
                }
                stream.Position = 0;
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        // The caller creates a private empty directory and owns its cleanup on every exit.
        internal static void Extract(string root)
        {
            var directory = new DirectoryInfo(root);
            for (var p = directory; p != null; p = p.Parent)
                if ((p.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Выберите временную папку без ссылок.");
            if (directory.EnumerateFileSystemInfos().Any())
                throw new IOException("Временная папка уже занята. Повторите попытку.");

            using (var package = OpenVerified("package.zip", PayloadHashes.Package))
            using (var loader = OpenVerified("loader.zip", PayloadHashes.Loader))
            using (var pwsh = OpenVerified("pwsh.zip", PayloadHashes.PowerShell))
            using (var license = OpenVerified("BepInEx-LICENSE.txt", PayloadHashes.License))
            {
                using (var zip = new ZipArchive(package))
                    zip.ExtractToDirectory(Path.Combine(directory.FullName, "package"));
                using (var zip = new ZipArchive(pwsh))
                    zip.ExtractToDirectory(Path.Combine(directory.FullName, "pwsh"));
                using (var output = new FileStream(Path.Combine(directory.FullName, "loader.zip"),
                                                   FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    loader.CopyTo(output);
            }
        }

        private static string ReadText(Stream stream)
        {
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        }

        internal static void ShowLicenses(IWin32Window owner)
        {
            try
            {
                using (var dialog = new Form {
                    Text = "Лицензии компонентов", Size = new Size(780, 540),
                    StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                    AutoScaleMode = AutoScaleMode.Dpi, Font = SystemFonts.MessageBoxFont
                })
                using (var license = OpenVerified("BepInEx-LICENSE.txt", PayloadHashes.License))
                using (var pwsh = OpenVerified("pwsh.zip", PayloadHashes.PowerShell))
                using (var zip = new ZipArchive(pwsh))
                {
                    var tabs = new TabControl { Dock = DockStyle.Fill };
                    dialog.Controls.Add(tabs);
                    void AddLicense(string title, string text)
                    {
                        var page = new TabPage(title);
                        page.Controls.Add(new TextBox {
                            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                            ScrollBars = ScrollBars.Vertical, Text = text
                        });
                        tabs.TabPages.Add(page);
                    }

                    AddLicense("BepInEx", "BepInEx 6.0.0-be.794+54792c7\r\n" +
                        "https://github.com/BepInEx/BepInEx/tree/54792c7\r\n\r\n" + ReadText(license));
                    AddLicense("PowerShell 7.6.4", ReadText(zip.GetEntry("LICENSE.txt").Open()));
                    AddLicense("ThirdPartyNotices", ReadText(zip.GetEntry("ThirdPartyNotices.txt").Open()));
                    AddLicense("Модули PowerShell", string.Join("\r\n\r\n", zip.Entries
                        .Where(e => e.FullName.StartsWith("Modules/", StringComparison.Ordinal) &&
                            (e.Name.StartsWith("License", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith("Notice.txt", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith("Notices.txt", StringComparison.OrdinalIgnoreCase)))
                        .Select(e => e.FullName + "\r\n" + ReadText(e.Open()))));
                    dialog.ShowDialog(owner);
                }
            }
            catch (InvalidDataException)
            {
                MessageBox.Show(owner, Damaged, "All In One", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
