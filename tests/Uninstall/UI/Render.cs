using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace AllInOne.Uninstall
{
    // Only this test executable substitutes the scanner and removal engine.
    internal static class SteamLocator
    {
        internal const string Game = @"D:\SteamLibrary\steamapps\common\Supermarket Simulator";
        internal const string LongGame = @"F:\Игры и приложения\Библиотека Steam\Российские игры и симуляторы\steamapps\common\Supermarket Simulator";
        internal static string[] Games;
        internal static string[] FindGames() => Games;
    }

    internal sealed class Inspection
    {
        internal string State, Game, Backup, Reason;
        internal string Version = "RC10";
        internal bool CanRemoveLoader, HasConfig;
        internal string[] ModPaths, LoaderPaths;
    }

    internal static class Removal
    {
        internal static readonly ManualResetEvent Complete = new ManualResetEvent(false);
        internal static readonly ManualResetEvent Slow = new ManualResetEvent(false);
        internal static readonly ManualResetEvent Started = new ManualResetEvent(false);
        internal static string State;
        internal static bool Fail, Full, Config, Shared;
        internal static int Calls;
        internal static Inspection Used;
        internal static Inspection Inspect(string path)
        {
            if (path == @"D:\slow")
            {
                Started.Set();
                if (!Slow.WaitOne(5000)) throw new TimeoutException();
                return new Inspection { State = "invalid", Reason = "Устаревший результат." };
            }
            if (State == "error") throw new IOException("Нет доступа к папке.");
            const string mod = @"BepInEx\plugins\AllInOne";
            const string settings = @"BepInEx\config\sms.allinone.cfg";
            return new Inspection {
                State = State, Game = path, HasConfig = Config, CanRemoveLoader = !Shared,
                Reason = Shared ? "В папке BepInEx найдены другие моды." :
                    State == "unknown" ? "Версия мода неизвестна." :
                    State == "invalid" ? "Выберите папку с файлом Supermarket Simulator.exe." :
                    State == "blocked" ? "Файл занят. Закройте другие программы." : "",
                Backup = Path.Combine(Path.GetDirectoryName(path), "AllInOne-Backup-20261228-000000-0123456789abcdef0123456789abcdef"),
                ModPaths = Config ? new[] { mod, settings } : new[] { mod },
                LoaderPaths = new[] { "winhttp.dll", ".doorstop_version", "changelog.txt", "doorstop_config.ini", "dotnet", "BepInEx" }
            };
        }
        internal static string Run(Inspection plan, bool full, Action<string> progress)
        {
            Used = plan;
            Full = full;
            Interlocked.Increment(ref Calls);
            progress("Проверяем права доступа…");
            if (!Complete.WaitOne(5000)) throw new TimeoutException();
            if (Fail) throw new IOException("Не удалось вернуть часть файлов. Сохраните резерв.\r\n" + plan.Backup);
            return plan.Backup + "-actual";
        }
    }

    internal static class Render
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

        [STAThread]
        private static int Main(string[] args)
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Control.CheckForIllegalCrossThreadCalls = true;
            var context = new WindowsFormsSynchronizationContext();
            Exception failure = null;
            context.Post(async _ => {
                try
                {
                    foreach (var scale in new[] { 100, 150 })
                    {
                        var output = Path.Combine(args[0], scale.ToString());
                        Directory.CreateDirectory(output);
                        await Check(output, scale, Array.Empty<string>());
                        await Check(output, scale, new[] { SteamLocator.Game, SteamLocator.LongGame });
                        await Check(output, scale, new[] { SteamLocator.Game });
                    }
                }
                catch (Exception ex) { failure = ex; }
                finally { Application.ExitThread(); }
            }, null);
            Application.Run();
            if (failure == null) return 0;
            Console.Error.WriteLine(failure);
            return 1;
        }

        private static void Require(bool ok, string check)
        {
            if (!ok) throw new InvalidOperationException(check);
        }

        private static async Task WaitFor(Func<bool> condition, string check)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                Require(watch.ElapsedMilliseconds < 8000, check);
                await Task.Delay(15);
            }
        }

        private static async Task Check(string output, int scale, string[] games)
        {
            SteamLocator.Games = games;
            Removal.State = "ready";
            Removal.Config = true;
            Removal.Fail = Removal.Shared = false;
            Removal.Calls = 0;
            Removal.Complete.Reset();
            using (var form = new MainForm(96f * scale / 100))
            {
                // Show a child of WinForms' invisible parking window. No desktop window or real input.
                var size = form.ClientSize;
                form.TopLevel = false;
                form.FormBorderStyle = FormBorderStyle.None;
                form.MinimumSize = Size.Empty;
                form.ClientSize = size;
                var controls = form.Controls.Cast<Control>().ToArray();
                var buttons = controls.OfType<Button>().ToArray();
                var browse = buttons.Single(b => b.Text == "Обзор…");
                var cancel = buttons.Single(b => b.Text == "Отмена");
                var remove = buttons.Single(b => b.Text == "Удалить мод");
                var primary = buttons.Single(b => b.Text == "Проверить");
                var folder = controls.OfType<ComboBox>().Single();
                var loader = controls.OfType<CheckBox>().Single();
                var bar = controls.OfType<ProgressBar>().Single();
                var boxes = controls.OfType<TextBox>().ToArray();
                var target = boxes.Single(b => b.AccessibleName == "Папка игры");
                var details = boxes.Single(b => b.AccessibleName == "Состояние удаления");
                var backup = boxes.Single(b => b.AccessibleName == "Папка резерва");
                var heading = controls.OfType<Label>().Single(c => c.Text == "Ищем игру в Steam…");
                Task Ready() => WaitFor(() => primary.Enabled && !bar.Visible, "Inspection: " + details.Text);
                void Save(string name)
                {
                    Require(!IsWindowVisible(form.Handle), "The test must remain invisible");
                    foreach (var control in controls.Where(c => c.Visible))
                    {
                        Require(form.ClientRectangle.Contains(control.Bounds), "Overflow: " + control.Text);
                        Require(!controls.Any(c => c != control && c.Visible &&
                            c.Bounds.IntersectsWith(control.Bounds)), "Overlap: " + control.Text);
                        if (control is Button || control is Label || control is CheckBox)
                            Require(TextRenderer.MeasureText(control.Text, control.Font).Width +
                                (control is CheckBox ? 24 : 0) < control.Width, "Clipped: " + control.Text);
                    }
                    using (var image = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, form.ClientRectangle);
                        image.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
                    }
                    Console.WriteLine("{0} {1} {2}", scale, name, heading.Text);
                }
                void Confirm(bool full)
                {
                    var first = primary.Bounds;
                    primary.PerformClick();
                    primary.PerformClick();
                    Require(form.CancelButton == cancel && form.ActiveControl == cancel && form.AcceptButton == null,
                        "Safe focus");
                    Require(cancel.Bounds == first && !remove.Bounds.IntersectsWith(first) && !primary.Visible &&
                        !browse.Enabled && !folder.Enabled && !loader.Visible, "Confirmation actions");
                    Require(target.Visible && target.ReadOnly && target.Text == folder.Text && target.TabStop &&
                        backup.ReadOnly && backup.TabStop, "Paths");
                    Require(remove.Text == (full ? "Удалить мод и BepInEx" : "Удалить мод"), "Scope");
                }
                void DialogKey(Keys key)
                {
                    var dialogKey = typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.NonPublic | BindingFlags.Instance);
                    Require((bool)dialogKey.Invoke(form, new object[] { key }), "Dialog key " + key);
                }
                form.Show();
                if (games.Length != 1)
                {
                    await WaitFor(() => !bar.Visible, "Steam search");
                    Require(!primary.Enabled && folder.Text == "" && folder.Items.Count == games.Length, "No auto-selection");
                    Save(games.Length == 0 ? "empty" : "multiple");
                    if (games.Length == 0)
                    {
                        folder.Text = SteamLocator.Game;
                        await Ready();
                        Confirm(false);
                        form.Close();
                        Require(form.IsDisposed && Removal.Calls == 0, "Close confirmation without deleting");
                        return;
                    }
                    folder.SelectedIndex = 1;
                    await Ready();
                    Require(folder.Text == games[1] && !loader.Checked, "Select game");
                    loader.Checked = true;
                    folder.SelectedIndex = 0;
                    Require(!loader.Checked && !primary.Enabled && !backup.Visible, "Reset on new destination");
                    await Ready();
                    Removal.Shared = true;
                    Removal.Config = false;
                    folder.SelectedIndex = 1;
                    await Ready();
                    Require(!loader.Visible && details.Text.Contains("другие моды") &&
                        !details.Text.Contains("настройки"), "Do not offer shared loader");
                    Save("shared");
                    Confirm(false);
                    Save("confirm-mod");
                    Removal.Complete.Set();
                    remove.PerformClick();
                    await Ready();
                    Require(!Removal.Full && Removal.Calls == 1 && !details.Text.Contains("настройки") &&
                        primary.Text == "Закрыть", "Only the mod");
                    Save("removed-mod");
                    return;
                }
                Save("search");
                await Ready();
                Require(folder.Text == SteamLocator.Game && primary.Text == "Удалить…" &&
                    loader.Visible && !loader.Checked && details.Text.Contains("настройки"), "Default scope");
                Save("ready");
                folder.Text = @"D:\slow";
                await WaitFor(() => Removal.Started.WaitOne(0), "Delayed inspection");
                folder.Text = SteamLocator.LongGame;
                await Ready();
                Removal.Slow.Set();
                await Task.Delay(80);
                Require(primary.Text == "Удалить…" && folder.Text == SteamLocator.LongGame, "Drop obsolete response");
                Removal.Slow.Reset();
                Removal.Started.Reset();
                loader.Checked = true;
                Require(details.Text.Contains("winhttp.dll") && details.Text.Contains("dotnet"), "Loader scope");
                Save("full");
                form.ClientSize = new Size(size.Width, size.Height - 34 * scale / 100);
                Require(details.ScrollBars == ScrollBars.None && details.TabStop &&
                    details.GetLineFromCharIndex(details.TextLength) == 1, "Scope fits on a short screen");
                Save("compact");
                form.ClientSize = size;
                Confirm(true);
                Save("confirm-full");
                DialogKey(Keys.Escape);
                await Ready();
                Require(Removal.Calls == 0 && !loader.Checked && folder.Enabled, "Escape");
                Confirm(false);
                DialogKey(Keys.Enter);
                await Ready();
                Require(Removal.Calls == 0 && folder.Enabled, "Enter on Cancel");
                Confirm(false);
                cancel.PerformClick();
                await Ready();
                Require(Removal.Calls == 0, "Double click coordinates cancel");
                foreach (var state in new[] { "invalid", "unknown", "blocked", "error", "running", "absent" })
                {
                    Removal.State = state;
                    folder.Text = folder.Text == SteamLocator.Game ? SteamLocator.LongGame : SteamLocator.Game;
                    await Ready();
                    Require(!loader.Visible && !remove.Visible && !backup.Visible && Removal.Calls == 0 &&
                        primary.Text == (state == "absent" ? "Закрыть" : "Проверить"), state);
                    Save(state);
                    if (state != "running") continue;
                    Removal.State = "ready";
                    primary.PerformClick();
                    await Ready();
                    Require(primary.Text == "Удалить…" && Removal.Calls == 0, "Retry after closing game");
                }
                Removal.State = "ready";
                folder.Text = "";
                folder.Text = SteamLocator.LongGame;
                await Ready();
                Confirm(false);
                Removal.Fail = true;
                remove.PerformClick();
                remove.PerformClick();
                await WaitFor(() => details.Text.StartsWith("Проверяем права"), "Progress");
                form.Close();
                Require(!form.IsDisposed && bar.Visible && !primary.Enabled && !folder.Enabled &&
                    !remove.Visible && !cancel.Visible && Removal.Calls == 1, "Close / repeat while moving");
                Save("progress");
                Removal.Complete.Set();
                await Ready();
                Require(details.Text.Contains(Removal.Used.Backup) && primary.Text == "Проверить" &&
                    !backup.Visible && folder.Enabled, "Partial failure destination visible");
                Save("partial-failure");
                Removal.Fail = false;
                primary.PerformClick();
                await Ready();
                Require(Removal.Calls == 1 && primary.Text == "Удалить…", "Require new confirmation");
                loader.Checked = true;
                Confirm(true);
                form.ClientSize += new Size(180, 90);
                Save("expanded");
                form.ClientSize = size;
                remove.PerformClick();
                await Ready();
                Require(Removal.Calls == 2 && Removal.Full && Removal.Used.Game == SteamLocator.LongGame &&
                    backup.Text == Removal.Used.Backup + "-actual" && backup.ReadOnly && backup.TabStop &&
                    primary.Text == "Закрыть", "Actual backup and target");
                Save("removed-full");
                primary.PerformClick();
                Require(form.IsDisposed, "Close after success");
            }
        }
    }
}
