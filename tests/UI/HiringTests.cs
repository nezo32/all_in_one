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
                ? "Пауза · бюджет $0\nЗакупки → Бюджет на день" : "Ждёт заказ"),
                "Budget pause takes precedence over a previous status");
            var status = new StaffStatus { Failed = true };
            Check(Read().Activity(status.Description(null)) == "Не удалось показать сотрудника",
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

        foreach (float width in new[] { 640, 1000, 1280, 1920 })
        foreach (float height in new[] { 360, 600, 720, 1080 })
        foreach (float pivot in new[] { 0f, .25f, .5f, .75f, 1f })
        {
            var layout = HiringLayout.Fit(width, height, pivot);
            float lower = -height * pivot, upper = height * (1 - pivot);
            float half = HiringLayout.Height * layout.Scale / 2;
            Check(layout.Fraction is >= .72999f and < 1 && layout.Scale > 0 &&
                layout.Scale * HiringLayout.Width <= width + .001f &&
                layout.CentreY - half >= lower - .001f && layout.CentreY + half <= upper + .001f &&
                (layout.CentreY + half <= lower * layout.Fraction + .001f ||
                 layout.CentreY - half >= upper * layout.Fraction - .001f),
                "Both rows fit in the margin without covering the native tab");
        }
        float small = HiringLayout.Fit(640, 360, .5f).Scale;
        Check(!HiringLayout.Readable(small, 1) && HiringLayout.Readable(small, 2) &&
            HiringLayout.Readable(small, null) && HiringLayout.Readable(small, 0),
            "Tiny rows use fallback only with a reliable screen projection");
        Check(HiringLayout.Readable(HiringLayout.Fit(1280, 720, .5f).Scale, 1) &&
            HiringLayout.Readable(HiringLayout.Fit(1920, 1080, .5f).Scale, 1) &&
            !HiringLayout.Readable(.8f, .6f), "Both reference sizes fit, tiny free band does not");
        Console.WriteLine("PASS hiring rows, sync, review, one payment, budget pause, native layout margins");
    }

    private static void Keyboard()
    {
        PanelFocus empty = default;
        var native = new PanelFocus(null, Foreign: true);
        Check(empty.CanTab(false, true) && !empty.CanTab(false, false) &&
            !empty.CanCancel(false, true) && !empty.CanCancel(false, false) &&
            empty.AfterRedraw(false, false, 0) == null,
            "Rows never take focus on arrival or consume Escape without focus");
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
