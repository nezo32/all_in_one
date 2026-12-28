using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Threading.Tasks;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace AllInOne.Setup
{
    internal static class Installer
    {
        internal const string Game = @"D:\SteamLibrary\steamapps\common\Supermarket Simulator";
        internal const string LongGame = @"F:\Игры и приложения\Библиотека Steam\Российские игры и симуляторы\steamapps\common\Supermarket Simulator";
        internal static string[] Games = { Game };
        internal static string State, AfterRun;
        internal static bool Fail;
        internal static bool RecoveryAvailable;
        internal static readonly ManualResetEvent Complete = new ManualResetEvent(false);
        internal static int Calls;
        internal static string Operation;
        public static string[] FindGames() => Games;
        public static string Inspect(string game) => State;
        public static bool CanRollback(string game) => State == "installed" || RecoveryAvailable;

        public static string Run(string game, string action, Action<string> progress)
        {
            Interlocked.Increment(ref Calls);
            Operation = action;
            progress("Проверяем установленные файлы…");
            if (!Complete.WaitOne(5000)) throw new TimeoutException();
            if (AfterRun != null) State = AfterRun;
            if (Fail && action == "rollback")
                throw new Exception("Не удалось завершить откат. Проверьте файлы игры и резервную копию.");
            if (Fail)
                throw new Exception("Не удалось записать файлы.\r\nПроверьте права на запись в папку игры и профиль Windows.\r\nЗакройте другие установщики и повторите попытку.");
            RecoveryAvailable = action != "rollback";
            State = AfterRun ?? (action == "rollback" ? "install" : "installed");
            return action == "rollback" ? "Последнее изменение мода отменено. Сохранения игры остались на месте."
                : action == "install" ? "Мод установлен и проверен." : "Мод обновлён и проверен.";
        }
    }

    internal static class Payload
    {
        public static void ShowLicenses(IWin32Window owner) { throw new InvalidOperationException(); }
    }

    internal static class Render
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

        [STAThread]
        private static int Main(string[] args)
        {
            try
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
                        foreach (int scale in new[] { 100, 150 })
                        {
                            string output = Path.Combine(args[0], scale.ToString());
                            await CheckWindow(output, scale, Array.Empty<string>());
                            await CheckWindow(output, scale, new[] { Installer.Game, Installer.LongGame });
                            await CheckWindow(output, scale, new[] { Installer.Game });
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { Application.ExitThread(); }
                }, null);
                Application.Run();
                if (failure != null) throw failure;
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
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

        private static async Task CheckWindow(string output, int scale, string[] games)
        {
            Directory.CreateDirectory(output);
            using (var form = new MainForm(96f * scale / 100))
            {
                // Windowless desktop test: a child of WinForms' invisible parking window.
                form.TopLevel = false;
                form.FormBorderStyle = FormBorderStyle.None;
                form.MinimumSize = Size.Empty;
                form.ClientSize = new Size(620 * scale / 100, 360 * scale / 100);
                Installer.State = "install";
                Installer.AfterRun = null;
                Installer.Games = games;
                Installer.Fail = false;
                Installer.RecoveryAvailable = false;
                Installer.Calls = 0;
                Installer.Complete.Reset();
                var controls = form.Controls.Cast<Control>().ToArray();
                var buttons = controls.OfType<Button>().ToArray();
                var browse = buttons[0];
                var rollback = buttons[1];
                var primary = buttons[2];
                var path = controls.OfType<ComboBox>().Single();
                var status = controls.OfType<TextBox>().Single();
                var bar = controls.OfType<ProgressBar>().Single();
                Require(controls.OfType<Label>().Any(c => c.Text == "All In One 1.0.0-rc.10"), "Candidate version");

                void CheckBackupWarning(bool beforeUpdate)
                {
                    Require(status.Text.Contains(beforeUpdate ? "До обновления" : "Откат меняет только файлы мода") &&
                        status.Text.Contains("магазина и папки AllInOne из сохранений") &&
                        status.Text.Contains(beforeUpdate ? "Всем игрокам нужна RC10" : "до RC10") &&
                        (!beforeUpdate || status.Text.Contains("Версии до RC8 не читают снимок с расширенной зоной выгрузки")) &&
                        status.ScrollBars == ScrollBars.None, "Visible backup warning");
                }

                void CheckLoader(string state, bool receipt)
                {
                    string reason = state == "loaderEmpty" ? "Файл doorstop_config.ini пуст" :
                        state == "loaderDisabled" ? "Загрузчик BepInEx отключён" : "Не удалось проверить загрузчик BepInEx";
                    Require(primary.Text == "Проверить" && path.Enabled && rollback.Visible == receipt &&
                        status.Text.Contains(reason) && status.Text.Contains("doorstop_config.ini") &&
                        status.Text.Contains(state == "loaderEmpty" ? "be.794" : "enabled=true в разделе [General]") &&
                        !status.Text.Contains("установлен") && !status.Text.Contains("обновлён") &&
                        status.ScrollBars == ScrollBars.None, state + " diagnosis and actions");
                }

                void Save(string name)
                {
                    Require(!IsWindowVisible(form.Handle), "The test must remain invisible");
                    foreach (var control in controls.Where(c => c.Visible))
                    {
                        Require(form.ClientRectangle.Contains(control.Bounds), "Overflow: " + control.Text);
                        Require(!controls.Any(c => c != control && c.Visible &&
                            c.Bounds.IntersectsWith(control.Bounds)), "Overlap: " + control.Text);
                    }
                    using (var image = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, form.ClientRectangle);
                        // Font.Height can underestimate the native edit control's line spacing at 150%.
                        if (name == "confirm" || name == "recovery-confirm" || name == "error")
                        {
                            for (int y = status.Bottom - 2; y < status.Bottom; y++)
                                for (int x = status.Left; x < status.Right; x++)
                                    Require(image.GetPixel(x, y).ToArgb() == status.BackColor.ToArgb(),
                                        "Clipped status text: " + name);
                        }
                        image.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
                    }
                    Console.WriteLine("{0} {1} {2}", scale, name, primary.Text);
                }
                Task Ready() => WaitFor(() => primary.Enabled, "Inspection: " + status.Text);
                form.Show();
                if (games.Length != 1)
                {
                    await WaitFor(() => !bar.Visible, "FindGames");
                    Require(!primary.Enabled && path.Text == "" && path.Items.Count == games.Length, "Manual path");
                    Save(games.Length == 0 ? "empty" : "multiple");
                    if (games.Length > 1)
                    {
                        path.SelectedIndex = 1;
                        await Ready();
                        Require(path.Text == games[1] && Installer.Calls == 0, "Select without install");
                    }
                    return;
                }
                Save("search");
                await Ready();
                Require(path.Text == Installer.Game && primary.Text == "Установить" && !rollback.Visible, "FindGames");
                Save("install");
                primary.PerformClick();
                primary.PerformClick();
                await WaitFor(() => status.Text.StartsWith("Проверяем установленные"), "Progress");
                Require(bar.Visible && !path.Enabled && !browse.Enabled && !primary.Enabled, "Busy");
                form.Close();
                Require(!form.IsDisposed && Installer.Calls == 1 && Installer.Operation == "install", "Close / repeat");
                Save("progress");
                Installer.Complete.Set();
                await Ready();
                Require(status.Text.Contains("на каждом ПК") && rollback.Visible, "Post-install");
                Save("success");
                path.Text = Installer.LongGame;
                await Ready();
                Require(path.Text == Installer.LongGame && primary.Text == "Закрыть", "Installed");
                Save("installed");
                rollback.PerformClick();
                Require(status.Text.Contains(Installer.LongGame) && form.CancelButton == rollback &&
                    rollback.Text == "Отмена" && !path.Enabled, "Confirmation");
                CheckBackupWarning(false);
                Save("confirm");
                rollback.PerformClick();
                await Ready();
                Require(Installer.Calls == 1 && path.Enabled, "Cancel");
                rollback.PerformClick();
                primary.PerformClick();
                await Ready();
                Require(Installer.Operation == "rollback" && status.Text.Contains("отменено"), "Rollback");
                Save("rollback");
                foreach (var state in new[] { "loaderDisabled", "loaderEmpty", "loaderUnknown" })
                {
                    int calls = Installer.Calls;
                    Installer.State = state;
                    path.Text = path.Text == Installer.Game ? Installer.LongGame : Installer.Game;
                    await Ready();
                    CheckLoader(state, false);
                    Save(state);
                    primary.PerformClick();
                    await Ready();
                    Require(Installer.Calls == calls, "Recheck without mutation");
                    Installer.State = "update";
                    primary.PerformClick();
                    await Ready();
                    Require(primary.Text == "Обновить" && Installer.Calls == calls, "Repair and recheck");
                    CheckBackupWarning(true);

                    // A fresh diagnosis supersedes the obsolete success from the file operation.
                    Installer.AfterRun = state;
                    primary.PerformClick();
                    await Ready();
                    CheckLoader(state, true);
                    Save(state + "-after-update");
                    rollback.PerformClick();
                    Require(form.CancelButton == rollback && primary.Text == "Откатить" &&
                        rollback.Text == "Отмена" && !path.Enabled, "Loader rollback confirmation");
                    CheckBackupWarning(false);
                    rollback.PerformClick();
                    await Ready();
                    CheckLoader(state, true);
                    Require(Installer.Calls == calls + 1, "Cancelled rollback");
                    rollback.PerformClick();
                    primary.PerformClick();
                    await Ready();
                    CheckLoader(state, false);
                    Require(Installer.Calls == calls + 2 && status.Text.Contains("отменено"), "Loader rollback result");
                    Save(state + "-rollback");
                    Installer.AfterRun = null;
                }
                foreach (var state in new[] { "invalid", "conflict", "running", "update" })
                {
                    Installer.State = state;
                    if (state == "invalid") path.Text = @"D:\SteamLibrary";
                    else if (state == "conflict") path.Text = Installer.Game;
                    else primary.PerformClick();
                    await Ready();
                    Require(!rollback.Visible && primary.Text == (state == "update" ? "Обновить" : "Проверить"), state);
                    if (state == "update") CheckBackupWarning(true);
                    Save(state);
                    if (state != "conflict") continue;

                    Installer.RecoveryAvailable = true;
                    path.Text = Installer.LongGame;
                    await Ready();
                    Require(rollback.Visible && rollback.Text == "Восстановить…" && primary.Text == "Проверить" &&
                        status.Text.Contains("Можно попробовать восстановить файлы мода из резервной копии"), "Recovery offered");
                    Save("recovery");
                    int calls = Installer.Calls;
                    rollback.PerformClick();
                    Require(!path.Enabled && !browse.Enabled && form.CancelButton == rollback &&
                        rollback.Text == "Отмена" && primary.Text == "Восстановить" &&
                        status.Text.Contains(Installer.LongGame) && status.Text.Contains("магазина"), "Recovery confirmation");
                    CheckBackupWarning(false);
                    Save("recovery-confirm");
                    var dialogKey = typeof(Form).GetMethod("ProcessDialogKey",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    Require((bool)dialogKey.Invoke(form, new object[] { Keys.Escape }), "Escape handled");
                    await Ready();
                    Require(Installer.Calls == calls && path.Enabled && rollback.Text == "Восстановить…", "Cancel recovery");
                    Save("recovery-cancel");
                    Installer.Fail = true;
                    rollback.PerformClick();
                    primary.PerformClick();
                    await Ready();
                    Require(Installer.Calls == calls + 1 && Installer.Operation == "rollback" && rollback.Visible &&
                        status.Text.Contains("Не удалось завершить откат") && status.Text.Contains("Можно попробовать"), "Recovery failure");
                    Save("recovery-error");
                    Installer.Fail = false;
                    rollback.PerformClick();
                    primary.PerformClick();
                    await Ready();
                    Require(Installer.Calls == calls + 2 && Installer.Operation == "rollback" && !rollback.Visible &&
                        status.Text.Contains("отменено"), "Recovery success");
                    Save("recovery-done");
                    Installer.State = "running";
                    Installer.RecoveryAvailable = true;
                    path.Text = Installer.Game;
                    await Ready();
                    Require(!rollback.Visible && primary.Text == "Проверить", "Running blocks recovery");
                    Installer.RecoveryAvailable = false;
                }
                Installer.Fail = true;
                primary.PerformClick();
                await Ready();
                Require(Installer.Operation == "update" && status.Text.Contains("Проверьте права"), "Failure");
                Require(status.Text.Contains("До обновления") && status.Text.Contains("Всем игрокам нужна RC10") &&
                    status.Text.Contains("Версии до RC8 не читают снимок с расширенной зоной") && status.ScrollBars == ScrollBars.None,
                    "Failed update retains backup warning");
                Save("error");
                Installer.Fail = false;
                primary.PerformClick();
                await Ready();
                Require(status.Text.Contains("обновлён") && status.Text.Contains("на каждом ПК"), "Updated");
                Save("updated");
                form.Width += 180;
                Require(path.Width > 457 * scale / 100, "Stretch");
                Save("wide");
                primary.PerformClick();
                Require(form.IsDisposed, "Close");
            }
        }
    }
}
