using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static HiringScene;

const string Budget = "Бюджет на день  $0.00";
const string Minimum = "Неснижаемый остаток  $0.00";

foreach (bool client in new[] { false, true })
{
    using var ui = new HiringScene(client);
    Check(ui.Active<Button>().Count() == 10 && !ui.Has("Общий магазин"), "Expected direct access from hiring");
    ui.Click("Закупщик");
    if (client)
    {
        Check(ui.Has("Проверяем штат…") && !ui.Has("Нанять") && !ui.Has("Вакансия") &&
            !ui.Find("Ожидание").interactable, "Unknown roster exposed a vacancy");
        ui.Sync();
    }
    int actions = 0;
    foreach (var role in new[] { EmployeeRole.Buyer, EmployeeRole.Picker })
    {
        bool buyer = role == EmployeeRole.Buyer;
        if (!buyer) ui.Click("Сборщик");
        Check(ui.Has("Вакансия") && ui.Has(buyer ? "Вера" : "Матвей") &&
            ui.Has(buyer ? "Наём $110.00   ·   $70.00 в день" : "Наём $120.00   ·   $75.00 в день") &&
            ui.Active<Image>().Single(image => image.sprite).preserveAspect,
            "Expected profile, portrait, price and wage");
        ui.Click("Нанять", twice: true);
        ui.Focused("Отмена");
        Check(!ui.Local.Pending.HasValue && ui.StaffActions.Count == actions, "First click hired immediately");
        ui.Click("Нанять", twice: true);
        Check(ui.Local.Pending.HasValue && !ui.Find("Нанять").interactable &&
            ui.StaffActions.Count == actions && (!client || ui.Local.Packets == 1), "Repeated submission");
        ui.Sync();
        // ShopPanel samples activity every 500 ms on Environment.TickCount64.
        long timeout = Environment.TickCount64 + 2000;
        while (!buyer && !ui.Has("Собирает заказ") && Environment.TickCount64 < timeout)
        {
            System.Threading.Thread.Sleep(25);
            ui.Frame();
        }
        var command = ui.StaffActions.Single(c => c.Action == SessionAction.Hire && c.Value == (long)role);
        Check(command.HiringCost == (buyer ? 11000 : 12000) && command.DailyWage == (buyer ? 7000 : 7500) &&
            ui.StaffActions.Count == ++actions && ui.Has("В штате") &&
            ui.Has(buyer ? "Ставка $70.00 в день" : "Ставка $75.00 в день") &&
            ui.Has(buyer ? HiringRow.PauseReason : "Собирает заказ"), "Incorrect hire receipt or activity " +
                string.Join(" | ", ui.Active<TMP_Text>().Select(x => x.text)));
        ui.Click("Уволить");
        ui.Click("Уволить", twice: true);
        ui.Sync();
        Check(ui.StaffActions.Count == ++actions && ui.StaffActions[^1].Action == SessionAction.Fire &&
            ui.StaffActions[^1].Value == (long)role && ui.Has("Вакансия") && !ui.Has("Уволить"),
            "Dismissal did not return to vacancy");
    }
    ui.Click("Охранник");
    Check(ui.Scroll.content == ui.Original && ui.Original.anchoredPosition.y == 600 && !ui.Has("Нанять"),
        "Native roster did not return");
    Console.WriteLine($"PASS direct hiring, quote, wage, duplicate clicks and dismissal for both roles (client={client})");
}

foreach (bool nativeFirst in new[] { true, false })
{
    using var ui = new HiringScene();
    ui.Click("Закупщик");
    ui.Click("Нанять");
    Time.timeScale = 0;
    ui.Escape(nativeFirst, forwarded: true);
    ui.Focused("Отмена");
    Time.timeScale = 1;
    ui.Escape(nativeFirst, forwarded: false);
    ui.Focused("Нанять");
    ui.Escape(nativeFirst, forwarded: true);
    ui.Click(Budget);
    Check(ui.Selected == ui.Field.gameObject && ui.Field.isFocused, "Draft has no input focus");
    ui.Field.text = "19,75";
    EventSystem.current.SetSelectedGameObject(null);
    ui.Escape(nativeFirst, forwarded: false);
    ui.Focused(Budget);
    Check(!ui.Active<TMP_InputField>().Any() && ui.State.Version == 0 && !ui.Local.Pending.HasValue,
        "Esc committed a draft or a hire");
    ui.Click(Minimum);
    var foreign = new GameObject("Other window");
    EventSystem.current.SetSelectedGameObject(foreign);
    ui.Escape(nativeFirst, forwarded: true);
    Check(ui.Selected == foreign && ui.Field.text == "0.00", "Interfered with another window");
    EventSystem.current.SetSelectedGameObject(ui.Scroll.viewport.gameObject);
    ui.Escape(nativeFirst, forwarded: false);
    ui.Focused(Minimum);
    ui.Escape(nativeFirst, forwarded: true);
    ui.Frame(keys => keys.f8Key.wasPressedThisFrame = true);
    Check(ui.Has("Общий магазин"), "F8 did not open settings");
    ui.Escape(nativeFirst, forwarded: false);
    Check(!ui.Has("Общий магазин"), "Esc did not close settings");
    ui.Escape(nativeFirst, forwarded: true);
    Console.WriteLine($"PASS pause, focus, blank area, foreign focus, settings and single-level Esc (nativeFirst={nativeFirst})");
}

using (var ui = new HiringScene(client: true))
{
    ui.Sync();
    ui.Click("Закупщик");
    ui.Click(Budget);
    ui.Field.text = "17.345";
    ui.Frame();
    Check(!ui.Find("Применить").interactable, "More than two decimal places accepted");
    ui.Field.text = "17,34";
    ui.Frame();
    ui.Click("Применить");
    ui.Sync();
    Check(ui.State.DailyBudget == 1734 && ui.Has("Бюджет на день  $17.34"), "Draft did not reach host");
    ui.Click(Minimum);
    ui.Field.text = "88";
    var apply = ui.Find("Применить");
    ui.Click("Сборщик");
    ui.Frame(_ => apply.onClick.Click());
    Check(!ui.Active<TMP_InputField>().Any() && !ui.Has("Отмена") && !ui.Local.Pending.HasValue,
        "Switched role accepted a stale draft");
    ui.Click("Нанять");
    var accept = ui.Find("Нанять");
    ui.Click("Закупщик");
    ui.Frame(_ => accept.onClick.Click());
    ui.Click(Minimum);
    Check(ui.Field.text == "0.00" && ui.Local.Packets == 0, "Stale consent or text leaked across roles");
    ui.Field.text = "19";
    var prior = ui.State.SessionId;
    var stale = ui.Find("Применить");
    ui.Local.Exit();
    ui.Host.Exit();
    ui.Host.Join();
    ui.Local.Join();
    ui.Frame(_ => stale.onClick.Click());
    Check(!ui.Active<TMP_InputField>().Any() && !ui.Has("Нанять") && !ui.Local.Pending.HasValue,
        "Session reset kept old callbacks");
    ui.Sync();
    ui.Click("Закупщик");
    Check(prior != ui.State.SessionId && ui.State.Version == 0 && ui.Has(Budget) &&
        ui.Has(Minimum) && ui.StaffActions.Count == 0, "New shop inherited draft or consent");
    ui.Click("Нанять");
    var confirm = ui.Find("Нанять");
    ui.Local.Exit();
    ui.Host.Exit();
    ui.Host.Join();
    ui.Local.Join();
    ui.Frame(_ => confirm.onClick.Click());
    ui.Sync();
    ui.Click("Закупщик");
    Check(!ui.Has("Отмена") && ui.Has("Вакансия") && ui.StaffActions.Count == 0 &&
        !ui.Local.Pending.HasValue, "Confirmation survived a room change");
    Console.WriteLine("PASS budget validation, peer update, role change, stale callbacks and new shop");
}

foreach (bool nativeFirst in new[] { true, false })
{
    const long token = (1L << 49) + 11;
    using var ui = new HiringScene(client: true, saved: new ShopState
    {
        SupplyRevision = token, SupplyPending = true, Roster = new RosterSnapshot(true, true, null, null)
    });
    ui.Sync();
    ui.Click("Закупщик");
    ui.Click("Сверить поставку");
    ui.Focused("Отмена");
    Check(!ui.Find("Снять паузу").interactable && ui.Local.Refreshing && ui.Local.Packets == 1,
        "Confirmation accepted before fresh read");
    ui.Escape(nativeFirst, forwarded: false);
    Check(!ui.Has("Снять паузу") && !ui.Find("Сверить поставку").interactable, "Late consent remained active");
    ui.Sync();
    ui.Focused("Сверить поставку");
    Check(ui.State.SupplyReview == token, "Cancelled review unpaused the buyer");
    ui.Click("Сверить поставку");
    ui.Sync();
    ui.Click("Снять паузу", twice: true);
    Check(ui.Local.Packets == 1, "Duplicate consent");
    ui.Sync();
    Check(ui.State.SupplyReview == 0 && !ui.Has("Сверить поставку") && !ui.Has("Снять паузу") &&
        ui.Has("В штате") && ui.Has("Уволить"), "Buyer not restored after unpausing supply");
    ui.Escape(nativeFirst, forwarded: true);
    Console.WriteLine($"PASS delayed supply read, cancellation, resumed purchasing and first Esc (nativeFirst={nativeFirst})");
}

using (var ui = new HiringScene(viewportHeight: 175))
{
    ui.Click("Закупщик");
    EventSystem.current.SetSelectedGameObject(null);
    ui.Frame();
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    ui.Frame(keys => keys.enterKey.wasPressedThisFrame = true);
    ui.Frame();
    ui.Focused("Отмена");
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    var confirm = ui.Find("Нанять").transform;
    float Top() => -ui.Scroll.viewport.InverseTransformPoint(confirm.TransformPoint(default)).y;
    float Bottom() => -ui.Scroll.viewport.InverseTransformPoint(confirm.TransformPoint(new(0, -confirm.rect.height, 0))).y;
    Check(Top() >= 0 && Bottom() <= ui.Scroll.viewport.rect.height, "Tab focused a clipped confirmation");
    ui.Scroll.content.anchoredPosition = Vector2.zero;
    ui.Frame();
    Check(Top() > ui.Scroll.viewport.rect.height, "Manual scroll did not hide the button");
    float top = Top();
    ui.Frame(keys => keys.enterKey.wasPressedThisFrame = true);
    Check(!ui.Local.Pending.HasValue && ui.Has("Отмена"),
        $"Enter accepted hidden confirmation at y={top} outside viewport={ui.Scroll.viewport.rect.height}");
    Console.WriteLine("PASS keyboard reveal and no hidden hire after manual scrolling");
}

foreach (bool nativeFirst in new[] { true, false })
{
    using var ui = new HiringScene(client: true, viewportHeight: 175, headerHeight: 70);
    ui.Sync();
    ui.Click("Сборщик");
    var list = ui.Scroll.content;
    Check(!ui.Selected && list.anchoredPosition.y == 0, "Initial selection took focus below the viewport");
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    list.anchoredPosition = Vector2.zero;
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    Check(list.anchoredPosition.y > 0, "Tab did not reveal the only enabled action");
    ui.Frame(keys => keys.spaceKey.wasPressedThisFrame = true);
    ui.Frame();
    ui.Focused("Отмена");
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    void Both()
    {
        ui.Frame(keys =>
        {
            keys.enterKey.isPressed = keys.enterKey.wasPressedThisFrame = true;
            if (nativeFirst) EventSystem.current.Submit();
        }, () => { if (!nativeFirst) EventSystem.current.Submit(); });
    }
    foreach (float hiddenOffset in new[] { 0f, 96f })
    {
        list.anchoredPosition = new(0, hiddenOffset);
        Both();
        Check(ui.Has("Отмена") && ui.Local.Packets == 0 && !ui.Local.Pending.HasValue &&
            list.anchoredPosition.y > hiddenOffset, "Submit and Enter accepted hidden or clipped consent");
        ui.Focused("Нанять");
        ui.Frame(keys =>
        {
            keys.enterKey.isPressed = true;
            EventSystem.current.Submit();
        });
        Check(!ui.Local.Pending.HasValue && ui.Local.Packets == 0, "Held Submit supplied fresh consent");
    }
    Both();
    Check(ui.Local.Pending.HasValue && ui.Local.Packets == 1, "Fresh visible Submit should send exactly one command");
    ui.Sync();
    Check(ui.StaffActions.Single().Value == (long)EmployeeRole.Picker, "Wrong accepted role");
    Console.WriteLine($"PASS hidden/partial/visible Submit and Enter, held key, Tab with one action (nativeFirst={nativeFirst})");
}

foreach (int padding in new[] { 13, 18, 24 })
{
    using var ui = new HiringScene(client: true, viewportHeight: 175, headerHeight: 70);
    ui.Sync();
    var viewport = ui.Scroll.viewport;
    viewport.GetComponent<RectMask2D>().padding = new(0, padding, 0, 0);
    ui.Click("Сборщик");
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    var button = ui.Find("Нанять").transform;
    var bottom = viewport.InverseTransformPoint(button.TransformPoint(new(0, button.rect.yMin, 0))).y;
    Check(bottom >= viewport.rect.yMin + padding - .01f, $"Button clipped at {bottom} with padding {padding}");
    ui.Frame(keys => keys.enterKey.wasPressedThisFrame = true);
    ui.Frame();
    ui.Focused("Отмена");
    Check(ui.Local.Packets == 0 && !ui.Local.Pending.HasValue, "First Enter submitted a hire");
    var outer = ui.Scroll.gameObject.AddComponent<RectMask2D>();
    outer.padding = new(0, outer.transform.rect.height - 125, 0, 70);
    ui.Scroll.content.anchoredPosition = Vector2.zero;
    ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
    ui.Focused("Нанять");
    var confirm = ui.Find("Нанять").transform;
    float Y(float y) => viewport.InverseTransformPoint(confirm.TransformPoint(new(0, y, 0))).y;
    Check(Y(confirm.rect.yMin) >= -125 && Y(confirm.rect.yMax) <= -70, "Ignored an outer viewport mask");
    ui.Scroll.content.anchoredPosition = new(0, ui.Scroll.content.rect.height - viewport.rect.height);
    Check(Y(confirm.rect.yMax) > -70, "Manual scrolling did not clip the top of the button");
    ui.Frame(keys => keys.enterKey.wasPressedThisFrame = true);
    Check(Y(confirm.rect.yMax) <= -70 && ui.Local.Packets == 0 && ui.Has("Отмена"),
        "Enter accepted clipped consent or failed to move below the outer top inset");
    Console.WriteLine($"PASS Tab reveals action above mask padding {padding}, Enter asks for consent");
}

using (var ui = new HiringScene(viewportHeight: 175, headerHeight: 70))
{
    var buyer = ui.Find("Закупщик");
    var picker = ui.Find("Сборщик");
    ui.Click("Закупщик");
    var card = ui.Scroll.content;
    card.anchoredPosition = new(0, 150);
    ui.Click(Budget);
    var field = ui.Field;
    field.text = "18,99";
    float oldOffset = card.anchoredPosition.y;
    foreach (float height in new[] { 110f, 70f, 110f, 44f })
    {
        ui.Header.sizeDelta = new(995, height);
        ui.Frame();
        Check(ui.Strip.rect.height == (height >= 93 ? 93 : 44) && ui.Find("Закупщик") == buyer &&
            ui.Find("Сборщик") == picker && ui.Scroll.content == card && card.anchoredPosition.y == oldOffset &&
            ui.Field == field && field.text == "18,99" && ui.Selected == field.gameObject,
            "A live header resize replaced a tab, card, offset, editor, focus or draft");
    }
    // The viewport stretches with the ScrollRect. Shrink its *native* height to 100
    // after the extra row has already borrowed 49. Only 51 are currently visible.
    ui.Scroll.viewport.StretchWithScroll = true;
    ui.Header.sizeDelta = new(995, 110);
    ui.Frame();
    Check(ui.Scroll.viewport.rect.height == 126, "Expected the second row to borrow 49");
    ui.Scroll.viewport.sizeDelta = new(975, 100);
    Check(ui.Scroll.viewport.rect.height == 51, "Viewport not initially compressed");
    for (int pass = 0; pass < 10; ++pass)
    {
        ui.Frame();
        Check(ui.Strip.rect.height == 44 && ui.Scroll.viewport.rect.height == 100 &&
            ui.Scroll.content == card && ui.Field == field && ui.Selected == field.gameObject &&
            field.text == "18,99" && card.anchoredPosition.y == oldOffset,
            "Viewport shrink detached the card or oscillated between layouts");
    }
    ui.Scroll.viewport.sizeDelta = new(960, 175);
    ui.Frame();
    Check(ui.Strip.rect.height == 93 && ui.Scroll.viewport.rect.height == 126 &&
        ui.Field == field && ui.Selected == field.gameObject && field.text == "18,99",
        "Returning space recreated the draft or failed to restore two rows");
    ui.Escape(nativeFirst: true, forwarded: false);
    ui.Focused(Budget);
    ui.Click("Сборщик");
    Check(ui.Scroll.content == card && card.anchoredPosition.y == 0 && !ui.Has(Budget),
        "New role kept the previous role's controls or scroll");
    ui.Click("Охранник");
    Check(ui.Scroll.content == ui.Original && ui.Original.anchoredPosition.y == 600,
        "Live reflow lost original scroll");
    Console.WriteLine("PASS live 70/110/70/110/44 and viewport 126/51/100/126 preserve role, scroll, draft, controls and focus");
}

using (var ui = new HiringScene(headerHeight: 43))
{
    int Notices() => ui.Active<TMP_Text>().Count(t => t.text.Contains("Увеличьте размер окна игры"));
    Check(ui.Active<Button>().Count() == 8 && Notices() == 1 && ui.Scroll.content == ui.Original,
        "Missing or duplicate size explanation");
    System.Threading.Thread.Sleep(430);
    ui.Frame();
    Check(Notices() == 1 && !ui.Selected, "Repeated hint stole focus or duplicated text");
    ui.Header.sizeDelta = new(995, 70);
    System.Threading.Thread.Sleep(430);
    ui.Frame();
    Check(ui.Active<Button>().Count() == 10 && Notices() == 0, "Hiring did not recover after more space");
    ui.Click("Сборщик");
    ui.Header.sizeDelta = new(995, 43);
    ui.Frame();
    Check(ui.Active<Button>().Count() == 8 && Notices() == 1 && ui.Scroll.content == ui.Original,
        "Lost the stock roster when the mask became too short");
    Console.WriteLine("PASS no-space notice, bounded retries and automatic recovery");
}

using (var ui = new HiringScene(headerHeight: 43, noHeaderSpace: true))
{
    var notice = Canvas.LastOverlay!.gameObject;
    var label = notice.GetComponentInChildren<TMP_Text>();
    Check(notice.activeInHierarchy && label.text == PanelView.NoHiringSpace && !label.raycastTarget &&
        !notice.GetComponentInChildren<Image>().raycastTarget && !notice.GetComponent<GraphicRaycaster>() &&
        !ui.Selected && !ui.Has(PanelView.NoHiringSpace), "Fallback message is missing or blocks the native controls");
    ui.Header.sizeDelta = new(995, 110);
    System.Threading.Thread.Sleep(430);
    ui.Frame();
    Check(!notice.activeInHierarchy && ui.Active<Button>().Count() == 10, "Fallback notice left after recovery");
    Console.WriteLine("PASS occupied header uses a noninteractive notice outside the mask and removes it on recovery");
}

using (var ui = new HiringScene(client: true, viewportHeight: 175, headerHeight: 70))
{
    ui.Sync();
    ui.Click("Закупщик");
    ui.Scroll.content.anchoredPosition = new(0, 150);
    ui.Click(Budget);
    ui.Field.text = "12,34";
    ui.Frame();
    ui.Scroll.content.anchoredPosition = Vector2.zero;
    var foreign = new GameObject("Other app");
    EventSystem.current.SetSelectedGameObject(foreign);
    Check(ui.Host.Submit(new SessionCommand(ui.State.SessionId, ui.State.Version, Guid.NewGuid(),
        SessionAction.SetOrderLimit, 45)), "Host state change failed");
    ui.Sync();
    Check(ui.State.OrderLimit == 45 && ui.Field.text == "12,34" && ui.Selected == foreign &&
        ui.Scroll.content.anchoredPosition.y == 0, "A passive redraw took focus, scrolled or lost the draft");
    ui.Escape(nativeFirst: false, forwarded: true);
    EventSystem.current.SetSelectedGameObject(null);
    ui.Escape(nativeFirst: false, forwarded: false);
    ui.Focused(Budget);
    Check(ui.Scroll.content.anchoredPosition.y > 0 && ui.State.DailyBudget == 0, "Lost visible return to draft origin");
    Console.WriteLine("PASS host redraw keeps manual scroll, client draft and focus in a different window");
}

TwoPlayerHiringTests.Run();
ComputerExitTests.Run();
