using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllInOne.Uninstall
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Ink = Color.FromArgb(28, 40, 47);
        private static readonly Color Accent = Color.FromArgb(0, 102, 83);
        private static readonly Color Warning = Color.FromArgb(157, 47, 28);
        private readonly ComboBox folder = new ComboBox();
        private readonly Button browse = new Button();
        private readonly TextBox target = new TextBox();
        private readonly Label heading = new Label();
        private readonly TextBox details = new TextBox();
        private readonly CheckBox loader = new CheckBox();
        private readonly Label backupLabel = new Label();
        private readonly TextBox backup = new TextBox();
        private readonly Button primary = new Button();
        private readonly Button cancel = new Button();
        private readonly Button remove = new Button();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Timer debounce = new Timer { Interval = 350 };
        private Inspection plan;
        private int revision;
        private enum Stage { Checking, Ready, Confirming, Removing, Finished }
        private Stage stage;

        internal MainForm() : this(SystemDpi())
        {
            // At 150% a 768 px screen may have less room after the taskbar and caption.
            Height = Math.Min(Height, Screen.PrimaryScreen.WorkingArea.Height);
        }

        private static float SystemDpi()
        {
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                return graphics.DpiX;
        }

        internal MainForm(float dpi)
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "Удаление All In One";
            StartPosition = FormStartPosition.CenterScreen;
            ShowIcon = false;
            BackColor = Color.White;
            ForeColor = Ink;
            int Px(int value) => (int)Math.Round(value * dpi / 96);
            Font Typeface(int points, FontStyle style) =>
                new Font("Segoe UI", points * dpi / 72, style, GraphicsUnit.Pixel);
            Font = Typeface(10, FontStyle.Regular);
            var bold = Typeface(10, FontStyle.Bold);
            ClientSize = new Size(Px(660), Px(456));
            MinimumSize = new Size(Width, Height - Px(34));

            const AnchorStyles Across = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            const AnchorStyles Footer = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            const AnchorStyles BottomRight = AnchorStyles.Bottom | AnchorStyles.Right;
            void Place(Control c, int x, int y, int width, int height, AnchorStyles anchor)
            {
                c.TabIndex = Controls.Count;
                Controls.Add(c);
                c.SetBounds(Px(x), Px(y), Px(width), Px(height));
                c.Anchor = anchor;
            }
            void StyleButton(Button button, string text)
            {
                button.Text = text;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Color.FromArgb(158, 174, 178);
                button.BackColor = Color.White;
            }
            void ReadOnlyField(TextBox field, string name)
            {
                field.AccessibleName = name;
                field.Multiline = field.ReadOnly = true;
                field.BorderStyle = BorderStyle.None;
                field.BackColor = Color.White;
                field.KeyDown += (s, e) => {
                    if (e.KeyData != (Keys.Control | Keys.A)) return;
                    field.SelectAll();
                    e.SuppressKeyPress = true;
                };
                field.SizeChanged += (s, e) => AdjustScrollBar(field);
            }

            Place(new Label { Text = Text, Font = Typeface(17, FontStyle.Bold) }, 21, 15, 615, 35, Across);
            Place(new Label { Text = "Supermarket Simulator · Steam", ForeColor = Color.FromArgb(74, 91, 99) },
                22, 51, 614, 25, Across);
            Place(new Label { Text = "Папка игры", Font = bold }, 22, 87, 614, 22, Across);
            folder.AccessibleName = "Папка игры";
            folder.TextChanged += (s, e) => ScheduleInspection();
            Place(folder, 24, 115, 497, 30, Across);
            StyleButton(browse, "Обзор…");
            browse.Click += Browse;
            Place(browse, 533, 111, 103, 33, AnchorStyles.Right | AnchorStyles.Top);
            ReadOnlyField(target, "Папка игры");
            Place(target, 24, 111, 612, 43, Across);
            heading.Font = bold;
            Place(heading, 22, 160, 614, 24, Across);
            ReadOnlyField(details, "Состояние удаления");
            Place(details, 24, 187, 612, 74, Across | AnchorStyles.Bottom);
            loader.Text = "Удалить также загрузчик BepInEx";
            loader.CheckedChanged += (s, e) => {
                if (stage == Stage.Ready) ShowPlan();
            };
            Place(loader, 24, 263, 612, 26, Footer);
            backupLabel.Text = "Папка резерва";
            backupLabel.Font = bold;
            Place(backupLabel, 22, 295, 614, 22, Footer);
            ReadOnlyField(backup, backupLabel.Text);
            Place(backup, 24, 318, 612, 43, Footer);
            Place(new Label { Text = "Утилита не меняет сохранения и другие моды." },
                22, 366, 614, 23, Footer);
            progress.Style = ProgressBarStyle.Marquee;
            Place(progress, 24, 392, 612, 5, Footer);

            StyleButton(remove, "Удалить мод");
            remove.FlatAppearance.BorderSize = 0;
            remove.BackColor = Warning;
            remove.ForeColor = Color.White;
            remove.Font = bold;
            remove.Click += Remove;
            Place(remove, 24, 404, 224, 36, AnchorStyles.Left | AnchorStyles.Bottom);
            StyleButton(cancel, "Отмена");
            cancel.Click += async (s, e) => {
                if (stage == Stage.Confirming) await InspectAsync();
            };
            Place(cancel, 480, 404, 156, 36, BottomRight);
            StyleButton(primary, "Проверить");
            primary.Font = bold;
            primary.FlatAppearance.BorderSize = 0;
            primary.Click += Primary;
            Place(primary, 480, 404, 156, 36, BottomRight);

            debounce.Tick += async (s, e) => await InspectAsync();
            Shown += async (s, e) => await FindAsync();
            FormClosing += (s, e) => { if (stage == Stage.Removing) e.Cancel = true; };
            ResetPlan("Ищем игру в Steam…", true);
            ResumeLayout(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) debounce.Dispose();
            base.Dispose(disposing);
        }

        private static void AdjustScrollBar(TextBox field)
        {
            if (!field.IsHandleCreated || field.IsDisposed) return;
            int lines = field.GetLineFromCharIndex(field.TextLength) + 1;
            field.ScrollBars = lines * field.Font.Height > field.Height
                ? ScrollBars.Vertical : ScrollBars.None;
        }

        private static void Display(TextBox field, string text)
        {
            field.Text = text;
            field.Select(0, 0);
            AdjustScrollBar(field);
            field.ScrollToCaret();
        }

        private void SetPrimary(string text, bool enabled)
        {
            primary.Text = text;
            primary.Enabled = enabled;
            primary.BackColor = enabled ? Accent : Color.FromArgb(230, 235, 236);
            primary.ForeColor = enabled ? Color.White : Ink;
        }

        private void LockTarget(bool locked)
        {
            folder.Visible = browse.Visible = folder.Enabled = browse.Enabled = !locked;
            target.Visible = locked;
            if (locked) Display(target, plan.Game);
        }

        private void ResetPlan(string title, bool busy)
        {
            plan = null;
            stage = Stage.Checking;
            CancelButton = null;
            cancel.Visible = remove.Visible = loader.Visible = false;
            loader.Checked = false;
            LockTarget(false);
            backup.Visible = backupLabel.Visible = false;
            details.Height = backup.Bottom - details.Top;
            progress.Visible = busy;
            primary.Visible = true;
            SetPrimary("Проверить", false);
            heading.Text = title;
            heading.ForeColor = Ink;
            Display(details, "");
        }

        private void Browse(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog {
                Description = "Выберите папку Supermarket Simulator",
                ShowNewFolderButton = false,
                SelectedPath = plan == null ? "" : plan.Game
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
            try { games = await Task.Run(SteamLocator.FindGames); }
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
            foreach (string game in games)
                folder.DropDownWidth = Math.Max(folder.DropDownWidth,
                    TextRenderer.MeasureText(game, folder.Font).Width + SystemInformation.VerticalScrollBarWidth);
            ResetPlan(games.Length == 0 ? "Выберите папку Supermarket Simulator."
                : "Найдено несколько копий игры. Выберите папку из списка.", false);
            folder.Focus();
        }

        private void ScheduleInspection()
        {
            if (stage == Stage.Removing || stage == Stage.Confirming) return;
            revision++;
            debounce.Stop();
            bool empty = string.IsNullOrWhiteSpace(folder.Text);
            ResetPlan(empty ? "Выберите папку Supermarket Simulator." : "Проверяем папку игры…", !empty);
            if (!empty) debounce.Start();
        }

        private async Task InspectAsync()
        {
            debounce.Stop();
            int current = ++revision;
            string game = folder.Text.Trim();
            ResetPlan("Проверяем папку игры…", true);
            Inspection next;
            try { next = await Task.Run(() => Removal.Inspect(game)); }
            catch (Exception ex)
            {
                if (!IsDisposed && current == revision) ShowError("Не удалось проверить игру.", ex.Message);
                return;
            }
            if (!IsDisposed && current == revision) ShowInspection(next);
        }

        private void ShowError(string title, string message)
        {
            ResetPlan(title, false);
            heading.ForeColor = Warning;
            Display(details, message + "\r\nПосле исправления нажмите «Проверить».");
            SetPrimary("Проверить", true);
        }

        private void ShowInspection(Inspection next)
        {
            progress.Visible = false;
            switch (next.State)
            {
                case "ready":
                    plan = next;
                    stage = Stage.Ready;
                    ShowPlan();
                    SetPrimary("Удалить…", true);
                    break;
                case "absent":
                    plan = next;
                    stage = Stage.Finished;
                    heading.Text = "All In One не найден в этой папке.";
                    Display(details, "Можно выбрать другую папку игры или закрыть окно.");
                    SetPrimary("Закрыть", true);
                    break;
                case "running":
                    heading.Text = "Игра запущена.";
                    Display(details, "Закройте Supermarket Simulator и нажмите «Проверить».");
                    SetPrimary("Проверить", true);
                    break;
                default:
                    ShowError(next.State == "invalid" ? "Не удалось найти игру в этой папке."
                        : "Удаление недоступно.", next.Reason);
                    break;
            }
        }

        private void ShowPlan()
        {
            bool full = loader.Checked && plan.CanRemoveLoader;
            heading.Text = stage == Stage.Confirming
                ? (full ? "Удалить All In One и BepInEx?" : "Удалить только All In One?")
                : "All In One " + plan.Version + (full ? " и загрузчик BepInEx" : " · Только мод");
            string message = "В резерв перейдут обе DLL мода";
            if (full)
                message += (plan.HasConfig ? ", его настройки" : "") + " и загрузчик BepInEx целиком.\r\n"
                    + string.Join(", ", plan.LoaderPaths) + ".";
            else
                message += (plan.HasConfig ? " и его настройки." : ".") + " Загрузчик BepInEx не трогаем.\r\n"
                    + string.Join(", ", plan.ModPaths)
                    + (string.IsNullOrWhiteSpace(plan.Reason) ? "" : "\r\n" + plan.Reason);
            loader.Visible = plan.CanRemoveLoader && stage == Stage.Ready;
            details.Height = (loader.Visible ? loader.Top : backupLabel.Top) - details.Top - 2;
            Display(details, message);
            backup.Visible = backupLabel.Visible = true;
            Display(backup, plan.Backup);
        }

        private async void Primary(object sender, EventArgs e)
        {
            if (stage == Stage.Finished) { Close(); return; }
            if (stage == Stage.Checking) { await InspectAsync(); return; }
            if (stage != Stage.Ready) return;
            stage = Stage.Confirming;
            LockTarget(true);
            ShowPlan();
            primary.Visible = false;
            remove.Text = loader.Checked ? "Удалить мод и BepInEx" : "Удалить мод";
            remove.Visible = cancel.Visible = true;
            CancelButton = cancel;
            cancel.Select();
        }

        private async void Remove(object sender, EventArgs e)
        {
            if (stage != Stage.Confirming) return;
            var snapshot = plan;
            bool full = loader.Checked && snapshot.CanRemoveLoader;
            stage = Stage.Removing;
            CancelButton = null;
            cancel.Visible = remove.Visible = false;
            SetPrimary("Подождите…", false);
            primary.Visible = progress.Visible = true;
            heading.Text = "Удаляем All In One…";
            Display(details, "Проверяем файлы перед переносом…");
            IProgress<string> updates = new Progress<string>(text => {
                if (stage == Stage.Removing && !IsDisposed) Display(details, text);
            });
            string destination;
            try { destination = await Task.Run(() => Removal.Run(snapshot, full, updates.Report)); }
            catch (Exception ex)
            {
                if (!IsDisposed) ShowError("Удаление не завершено.", ex.Message);
                return;
            }
            if (IsDisposed) return;
            stage = Stage.Finished;
            progress.Visible = false;
            heading.Text = full ? "All In One и BepInEx удалены." : "All In One удалён.";
            Display(details, "В резерв перемещены обе DLL мода" + (snapshot.HasConfig ? " и его настройки." : ".")
                + (full ? "\r\nТам же находятся папки и файлы BepInEx." : "\r\nЗагрузчик BepInEx не меняли."));
            Display(backup, destination);
            SetPrimary("Закрыть", true);
            primary.Select();
        }
    }
}
