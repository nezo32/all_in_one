using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllInOne.Setup
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 102, 83);
        private static readonly Color Ink = Color.FromArgb(28, 40, 47);
        private readonly ComboBox folder = new ComboBox();
        private readonly Button browse = new Button();
        private readonly LinkLabel licenses = new LinkLabel();
        private readonly TextBox status = new TextBox();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Button rollback = new Button();
        private readonly Button primary = new Button();
        private readonly Timer debounce = new Timer { Interval = 350 };
        private string action;
        private bool running;
        private bool confirming;
        private int revision;

        internal MainForm() : this(SystemDpi()) { }

        private static float SystemDpi()
        {
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                return graphics.DpiX;
        }

        internal MainForm(float dpi)
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "Установка All In One";
            StartPosition = FormStartPosition.CenterScreen;
            ShowIcon = false;
            BackColor = Color.White;
            ForeColor = Ink;
            int Px(int value) => (int)Math.Round(value * dpi / 96);
            Font Typeface(int points, FontStyle style) =>
                new Font("Segoe UI", points * dpi / 72, style, GraphicsUnit.Pixel);
            Font = Typeface(10, FontStyle.Regular);
            var bold = Typeface(10, FontStyle.Bold);
            ClientSize = new Size(Px(620), Px(360));
            MinimumSize = Size;

            const AnchorStyles Across = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            const AnchorStyles RightTop = AnchorStyles.Top | AnchorStyles.Right;
            void Place(Control c, int x, int y, int width, int height, AnchorStyles anchor)
            {
                c.TabIndex = Controls.Count;
                Controls.Add(c);
                c.SetBounds(Px(x), Px(y), Px(width), Px(height));
                c.Anchor = anchor;
            }
            void StyleButton(Button b, string text)
            {
                b.Text = text;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Color.FromArgb(158, 174, 178);
                b.BackColor = Color.White;
            }

            Place(new Label { Text = "All In One 1.0.0-rc.10", Font = Typeface(17, FontStyle.Bold) },
                21, 19, 575, 34, Across);
            Place(new Label { Text = "Supermarket Simulator · Steam", ForeColor = Color.FromArgb(74, 91, 99) },
                22, 55, 456, 26, Across);
            licenses.Text = "Лицензии";
            licenses.LinkColor = licenses.VisitedLinkColor = licenses.ActiveLinkColor = Accent;
            licenses.TextAlign = ContentAlignment.TopRight;
            licenses.LinkClicked += (s, e) => Payload.ShowLicenses(this);
            Place(licenses, 486, 55, 112, 26, RightTop);

            Place(new Label { Text = "Папка игры", Font = bold }, 22, 98, 574, 24, Across);
            folder.AccessibleName = "Папка игры";
            folder.TextChanged += (s, e) => ScheduleInspection();
            Place(folder, 24, 129, 457, 30, Across);
            StyleButton(browse, "Обзор…");
            browse.Click += Browse;
            Place(browse, 493, 125, 103, 33, RightTop);

            status.AccessibleName = "Состояние установки";
            status.Multiline = status.ReadOnly = true;
            status.BorderStyle = BorderStyle.None;
            status.BackColor = Color.White;
            status.TabStop = false;
            Place(status, 24, 178, 572, 96, Across | AnchorStyles.Bottom);
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            Place(progress, 24, 276, 572, 6, AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right);

            StyleButton(rollback, "Откатить…");
            rollback.Click += Rollback;
            Place(rollback, 24, 296, 132, 40, AnchorStyles.Left | AnchorStyles.Bottom);
            StyleButton(primary, "Проверить");
            primary.Font = bold;
            primary.FlatAppearance.BorderSize = 0;
            primary.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 83, 68);
            primary.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 66, 54);
            primary.Click += Primary;
            Place(primary, 440, 296, 156, 40, AnchorStyles.Right | AnchorStyles.Bottom);

            debounce.Tick += async (s, e) => await InspectAsync();
            Shown += async (s, e) => await FindAsync();
            FormClosing += (s, e) => { if (running) e.Cancel = true; };
            WaitForCheck("Ищем игру в Steam…");
            ResumeLayout(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) debounce.Dispose();
            base.Dispose(disposing);
        }

        private void ShowStatus(string text, bool error = false)
        {
            status.ForeColor = error ? Color.FromArgb(157, 47, 28) : Ink;
            status.Text = text;
            status.Select(0, 0);
            status.ScrollBars = status.GetLineFromCharIndex(status.TextLength) * status.Font.Height
                + status.Font.Height > status.Height ? ScrollBars.Vertical : ScrollBars.None;
        }

        private void SetPrimary(string text, bool enabled)
        {
            primary.Text = text;
            primary.Enabled = enabled;
            primary.BackColor = enabled ? Accent : Color.FromArgb(230, 235, 236);
            primary.ForeColor = enabled ? Color.White : Ink;
        }

        private void WaitForCheck(string message)
        {
            action = null;
            rollback.Visible = false;
            progress.Visible = true;
            SetPrimary("Проверить", false);
            ShowStatus(message);
        }

        private void Browse(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog {
                Description = "Выберите папку Supermarket Simulator",
                ShowNewFolderButton = false,
                SelectedPath = folder.Text
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                folder.Text = dialog.SelectedPath;
                ScheduleInspection();
            }
        }

        private async Task FindAsync()
        {
            int current = revision;
            string[] games;
            try { games = await Task.Run(Installer.FindGames); }
            catch (Exception) { games = Array.Empty<string>(); }
            if (IsDisposed || current != revision) return;
            if (games.Length == 1)
            {
                folder.Text = games[0];
                folder.Select(0, 0);
                await InspectAsync();
                return;
            }
            folder.Items.AddRange(games);
            foreach (var game in games)
                folder.DropDownWidth = Math.Max(folder.DropDownWidth,
                    TextRenderer.MeasureText(game, folder.Font).Width + SystemInformation.VerticalScrollBarWidth);
            progress.Visible = false;
            ShowStatus(games.Length == 0 ? "Выберите папку Supermarket Simulator."
                : "Найдено несколько копий игры. Выберите папку из списка.");
            folder.Focus();
        }

        private void ScheduleInspection()
        {
            revision++;
            debounce.Stop();
            WaitForCheck("Проверяем папку игры…");
            if (string.IsNullOrWhiteSpace(folder.Text))
            {
                progress.Visible = false;
                ShowStatus("Выберите папку Supermarket Simulator.");
                return;
            }
            debounce.Start();
        }

        private static bool LoaderIssue(string state)
        {
            return state == "loaderDisabled" || state == "loaderEmpty" || state == "loaderUnknown";
        }

        private async Task InspectAsync(string result = null, bool failed = false, bool rolledBack = false)
        {
            debounce.Stop();
            int current = ++revision;
            string game = folder.Text.Trim();
            WaitForCheck("Проверяем папку игры…");
            string next;
            bool canRollback;
            try
            {
                next = await Task.Run(() => Installer.Inspect(game));
                if (IsDisposed || current != revision) return;
                canRollback = (next == "installed" || next == "update" || next == "install" ||
                    next == "conflict" || LoaderIssue(next))
                    && await Task.Run(() => Installer.CanRollback(game));
            }
            catch (Exception)
            {
                next = null;
                canRollback = false;
            }
            if (IsDisposed || current != revision) return;
            progress.Visible = false;
            action = next;
            rollback.Text = next == "conflict" ? "Восстановить…" : "Откатить…";
            rollback.Visible = canRollback;
            string message;
            string button = "Проверить";
            bool error = false;
            const string backup = "До обновления сделайте копию магазина и папки AllInOne из сохранений.";
            switch (next)
            {
                case "install":
                    message = "Игра найдена. Установим мод All In One и загрузчик BepInEx.";
                    button = "Установить";
                    break;
                case "update":
                    message = backup + (failed
                        ? "\r\nВерсии до RC8 не читают снимок с расширенной зоной. Всем игрокам нужна RC10."
                        : "\r\nВерсии до RC8 не читают снимок с расширенной зоной выгрузки.\r\nВсем игрокам нужна RC10.");
                    button = "Обновить";
                    break;
                case "installed":
                    message = "Эта версия All In One уже установлена.";
                    button = "Закрыть";
                    break;
                case "invalid":
                    message = "В этой папке игра не найдена. Выберите другую папку.";
                    error = true;
                    break;
                case "loaderDisabled":
                case "loaderUnknown":
                    message = (next == "loaderDisabled" ? "Загрузчик BepInEx отключён." : "Не удалось проверить загрузчик BepInEx.")
                        + "\r\nПроверьте enabled=true в разделе [General] файла doorstop_config.ini."
                        + "\r\nНажмите «Проверить».";
                    error = true;
                    break;
                case "loaderEmpty":
                    message = "Файл doorstop_config.ini пуст.\r\n"
                        + "Восстановите его из копии BepInEx be.794 и нажмите «Проверить».";
                    error = true;
                    break;
                case "conflict":
                    message = canRollback
                        ? "Файлы не совпадают. Возможно, откат прервался.\r\nМожно попробовать восстановить файлы мода из резервной копии."
                        : "Файлы не совпадают. Проверьте папку игры и версию в Steam. Нужна сборка 27571183.";
                    error = true;
                    break;
                case "running":
                    message = "Закройте игру и нажмите «Проверить».";
                    break;
                default:
                    message = "Не удалось проверить игру. Проверьте доступ к папке и повторите попытку.";
                    error = true;
                    break;
            }
            SetPrimary(button, true);
            if (LoaderIssue(next))
            {
                // A successful file operation must not mask the loader's current state.
                if (result != null && (failed || rolledBack)) message += Environment.NewLine + result;
                ShowStatus(message, true);
                return;
            }
            if (result != null && (error || next == "running" || (failed && next == "update")))
                result += Environment.NewLine + message;
            ShowStatus(result ?? message, failed || error);
        }

        private void LockFolder(bool locked)
        {
            folder.Enabled = browse.Enabled = licenses.Enabled = !locked;
        }

        private async void Rollback(object sender, EventArgs e)
        {
            if (running) return;
            confirming = !confirming;
            LockFolder(confirming);
            if (!confirming)
            {
                CancelButton = null;
                await InspectAsync();
                return;
            }
            rollback.Text = "Отмена";
            bool recovery = action == "conflict";
            ShowStatus((recovery ? "Восстановить файлы мода из резервной копии?\r\n"
                : "Отменить последнее изменение мода в этой папке?\r\n")
                + "Откат меняет только файлы мода. Для старой версии нужна копия магазина "
                + "и папки AllInOne из сохранений до RC10.\r\n" + folder.Text.Trim());
            SetPrimary(recovery ? "Восстановить" : "Откатить", true);
            CancelButton = rollback;
            rollback.Focus();
        }

        private async void Primary(object sender, EventArgs e)
        {
            if (running) return;
            string operation = confirming ? "rollback" : action;
            if (operation == "installed") { Close(); return; }
            if (operation != "install" && operation != "update" && operation != "rollback")
            {
                await InspectAsync();
                return;
            }

            running = true;
            confirming = false;
            CancelButton = null;
            LockFolder(true);
            rollback.Visible = false;
            SetPrimary("Подождите…", false);
            progress.Visible = true;
            ShowStatus("Подготовка файлов…");
            string game = folder.Text.Trim();
            IProgress<string> updates = new Progress<string>(text => {
                if (running && !IsDisposed) ShowStatus(text);
            });
            string result;
            bool failed = false;
            try
            {
                result = await Task.Run(() => Installer.Run(game, operation, updates.Report));
                if (operation != "rollback")
                    result += "\r\nДля совместной игры установите ту же версию на каждом ПК.";
            }
            catch (Exception ex)
            {
                failed = true;
                result = ex.Message;
            }
            if (IsDisposed) return;
            running = false;
            LockFolder(false);
            await InspectAsync(result, failed, operation == "rollback");
        }
    }
}
