using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;

internal static class HiringTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        Keyboard();
        foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
        {
            var quote = new Quote(12345, 678);
            var pending = HiringRow.For(role, null, quote, false);
            Check(!pending.Enabled && pending.Status == "Проверяем штат…" && pending.Price == null &&
                pending.Activity("Старая смена") == null,
                "No action or stale terms before a snapshot");
            Check(HiringRow.NameOf(role) == (role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик онлайн-заказов"),
                "Both role names available during sync");
            int charges = 0;
            var host = new Node(() => new SessionHost(new EmployeeRoster(), (_, _) =>
            {
                ++charges;
                return true;
            }), () => 0);
            using var editor = new ShopEditor(host, _ => quote);
            host.Join(1);
            HiringRow Read() => HiringRow.For(role, host.Current, quote, editor.Busy);
            Check(Read() is { Enabled: true, Paused: false, Action: "Нанять", Status: "Вакансия" } &&
                Read().Terms.Contains("$123.45") && Read().Terms.Contains("$6.78 в день"),
                "Visible hiring terms");
            Check(!HiringRow.For(role, host.Current, null, false).Enabled, "No blind hire");
            Check(HiringRow.For(role, host.Current, quote, false, fresh: false) is
                { Enabled: false, Known: false, Status: "Проверяем штат…", Action: "Ожидание", Price: null },
                "A cached vacancy is never offered while ownership is uncertain");
            editor.Confirm(role);
            Check(charges == 0 && editor.Offer == quote, "The row opens a review only");
            editor.Cancel();
            Check(!editor.Submit(0) && charges == 0, "Cancel without payment");
            editor.Confirm(role);
            Check(editor.Submit(0) && !Read().Enabled && !editor.Submit(0), "Pending hire cannot repeat");
            host.Frame();
            Check(charges == 1 && Read() is { Enabled: true, Status: "В штате", Action: "Уволить" } &&
                Read().Paused == (role == EmployeeRole.Buyer), "Zero budget pauses only hired buyer");
            Check(Read().Activity("Ждёт заказ") == (role == EmployeeRole.Buyer
                ? "Пауза · бюджет $0" : "Ждёт заказ"),
                "Budget pause takes precedence over a previous status");
            var status = new StaffStatus { Failed = true };
            Check(Read().Activity(status.Description(null)) == "Восстанавливаем модель сотрудника…",
                "Local avatar failure takes precedence even at zero budget");
            status.Failed = false;
            var snapshot = host.Current!.Value;
            bool Receive(StaffPose pose) => StaffPose.TryRead(pose.Encode(snapshot.SessionId, snapshot.Version),
                snapshot.SessionId, snapshot.Version, out var decoded) && status.Receive(decoded);
            var missing = new StaffPose(role, 1, 0, 0, 0, 0, 0, false, 0, Visible: false);
            Check(Receive(missing) && Read().Activity(status.Description(null)) == StaffStatus.Missing,
                "Replicated avatar failure takes precedence even at zero budget");
            Check(Receive(missing with { Sequence = 2, Visible = true, Activity = "Ждёт заказ" }) &&
                !Receive(missing) && Read().Activity(status.Description(null)) == Read().Activity("Ждёт заказ"),
                "New pose restores the pause or activity and stale failure cannot override it");
            Check(HiringRow.For(role, host.Current, null, false).Enabled, "Dismissal needs no hire quote");
            editor.Edit(SessionAction.SetDailyBudget);
            editor.Text = "5";
            Check(editor.Submit(1), "Set positive budget");
            host.Frame();
            Check(!Read().Paused && Read().Status == "В штате" && Read().Activity(null) == null &&
                Read().Activity("Нет заданий") == "Нет заданий", "No promise of an active order");
            editor.Confirm(role);
            Check(editor.Offer == null && editor.Submit(2) && !Read().Enabled, "Review then fire");
            host.Frame();
            Check(Read() is { Status: "Вакансия", Paused: false } && Read().Activity(StaffStatus.Missing) == null,
                "Vacancy restored without stale spawn errors");
        }

        foreach (float width in new[] { 640, 995, 1000, 1280, 1920 })
        foreach (float height in new[] { 33, 44, 54 })
        foreach (float gap in new[] { 0, 6, 10 })
        {
            var layout = new HiringLayout(width, height, gap, 8);
            float[] tabs = [18, 67, 46, 58, 44, 35, 70, 50, 54, 49];
            var measured = (float[])tabs.Clone();
            float scale = layout.Fit(tabs);
            Check(layout.Columns == 10 && scale >= HiringLayout.MinimumScale && scale <= 1,
                "All ten professions share a readable text scale");
            float edge = 0;
            for (int i = 0; i < 10; i++)
            {
                Check(tabs[i] >= height && tabs[i] >= measured[i] * scale + 3.99f,
                    "Square minimum hit area and space on both sides of every caption");
                edge += tabs[i] + (i == 0 ? 0 : gap);
            }
            Check(Math.Abs(edge - width) < .01f && tabs[6] >= tabs[0],
                "The single row fills the native strip without moving its edges");
        }
        float[] ink = [161, 178, 98, 191, 127, 98, 141, 95, 141, 128];
        float fit = new HiringLayout(1362, 58, 10.5f, 8).Fit(ink);
        Check(fit is > .84f and < .86f && ink[3] is > 170 and < 176 && ink[7] is > 90 and < 94,
            "Reference ink widths get proportional space in the original 1425x951 frame");
        for (int width = 1362; width >= 1230; --width)
        {
            float[] sample = [161, 178, 98, 191, 127, 98, 141, 95, 141, 128];
            float next = new HiringLayout(width, 58, 10.5f, 8).Fit(sample);
            Check(next >= HiringLayout.MinimumScale && next <= fit + .00001f,
                "A narrower mask cannot enlarge text or reject a fitting row at " + width);
            fit = next;
        }
        Check(new HiringLayout(995, 44, 5, 8).Fit([1000, 150, 70, 85, 50, 40, 55, 60, 60, 90]) == 0,
            "An unreadable strip falls back instead of clipping an oversized caption");
        foreach (var layout in new[] { new HiringLayout(636.16f, 30, 5, 8), new HiringLayout(686.16f, 30, 5, 8),
            new HiringLayout(1362, 58, 10.5f, 8), new HiringLayout(1364, 60, 10.25f, 8) })
        {
            float[] widths = new float[10];
            Check(layout.Fallback(widths) == HiringLayout.MinimumScale && widths[3] > widths[1] &&
                widths[1] > widths[0] && widths[0] > widths[8] && widths[8] > widths[9] && widths[9] > widths[7],
                "Fallback lost Cyrillic proportions on a stock strip");
            float edge = 9 * layout.Gap;
            foreach (float width in widths)
            {
                Check(width >= layout.Height, "Fallback lost a full rectangular target");
                edge += width;
            }
            Check(Math.Abs(edge - layout.Width) < .01f, "Fallback changed the stock strip edges");
        }
        Check(new HiringLayout(764, 60, 10.25f, 8).Fallback(new float[10]) == 0,
            "A severely clipped mask cannot host legible fallback captions");
        Console.WriteLine("PASS proportional fallback at stock and screenshot sizes, clipped mask rejected");
        Check(HiringLayout.Extent(975, 424) == 424 && HiringLayout.Extent(975, 190) > 340,
            "The reference card has no empty scroll tail, short viewports can scroll");
        Check(PanelLayout.Scroll(0, 40, 420, 327, 50, null) == 315, "Very short masks stay valid");
        Console.WriteLine("PASS proportional single row, synchronized vacancies, one payment, budget and masked card");
    }
    private static void Keyboard()
    {
        PanelFocus empty = default;
        var native = new PanelFocus(null, Foreign: true);
        Check(empty.CanTab(false, true) && !empty.CanTab(false, false) &&
            empty.CanCancel(false, true) && !empty.CanCancel(false, false) && empty.AfterRedraw(true, false, 2) == 2 &&
            empty.AfterRedraw(false, false, 0) == null,
            "Empty focus dismisses an active review and otherwise leaves Escape to the computer");
        Check(!native.CanTab(false, true) && !native.CanCancel(false, true) &&
            native.Next(4, false, _ => true) == null && native.AfterRedraw(true, false, 1) == null &&
            native.AfterRedraw(false, true, 1) == null, "Native controls keep keys and focus");
        Check(empty.Next(4, false, _ => true) == 0 && empty.Next(4, true, _ => true) == 3 &&
            empty.Next(4, false, i => i >= 2) == 2 && empty.Next(4, true, i => i == 2) == 2 &&
            empty.Next(4, false, _ => false) == null, "Tab and Shift+Tab enter only enabled controls");
        Check(new PanelFocus(0).Next(4, true, _ => true) == 3 &&
            new PanelFocus(3).Next(4, false, _ => true) == 0 &&
            new PanelFocus(0).Next(4, false, i => i != 1) == 2, "Wrap and skip disabled buttons");

        foreach (int role in new[] { (int)EmployeeRole.Buyer, (int)EmployeeRole.Picker })
        {
            var row = new PanelFocus(role);
            Check(row.CanTab(false, true) && !row.CanCancel(false, false) &&
                row.AfterRedraw(false, false, role) == role, "Status update retains role, Escape stays native");
            var input = new PanelInput();
            input.Bind(null, 10);
            Check(input.TryActivate(null, 11) && !input.TryActivate(null, 11) && !input.Cancelled(11),
                "Keyboard and native submit open only one review");
            var cancel = new PanelFocus(row.AfterRedraw(false, true, role));
            Check(cancel.Index == 0 && cancel.CanCancel(false, true) &&
                cancel.Next(3, true, _ => true) == 2 && cancel.Next(3, false, _ => true) == 1,
                "Confirmation starts at Cancel with both directions available");
            var confirm = new PanelFocus(1);
            Check(confirm.AfterRedraw(true, true, role) == 1 &&
                input.TryCancel(12) && input.Cancelled(12) && !input.TryCancel(12) &&
                !input.TryActivate(null, 12) && !input.Cancelled(13) &&
                confirm.AfterRedraw(true, false, role) == role && cancel.AfterRedraw(true, false, role) == role,
                "Escape or Cancel returns to the same row exactly once");
        }
        Console.WriteLine("PASS embedded keyboard, native focus, disabled rows, redraw, review and Escape");
    }
}
