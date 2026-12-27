extern alias unity;

using System;
using System.Globalization;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using TMPro;
using UnityEngine.InputSystem;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using static AllInOne.Mod.UI.PanelView;

namespace AllInOne.Mod.UI;

internal sealed partial class ShopPanel
{
    private static readonly (SessionAction Field, string Title, string Hint)[] Rows =
    {
        (SessionAction.SetOrderLimit, "Максимум ящиков в заказе", "Можно заказать ровно столько или меньше."),
        (SessionAction.SetUnloadingLimit, "Порог ящиков на выгрузке",
            "Заказ недоступен, если на выгрузке уже столько ящиков или больше."),
        (SessionAction.SetDailyBudget, "Бюджет на день", "Включает доставку. При нуле закупки остановлены."),
        (SessionAction.SetMinimumBalance, "Неснижаемый остаток",
            "После автоматической покупки в магазине должно остаться не меньше этой суммы.")
    };

    private Action? updateValidation;

    private static string Display(SessionAction field, long value) =>
        field is SessionAction.SetOrderLimit or SessionAction.SetUnloadingLimit
            ? value == 0 ? "Без лимита" : value.ToString(CultureInfo.InvariantCulture)
            : "$" + ShopEditor.Money(value);

    private bool inlineConfirmation, inlineSupply;
    private const int SupplyRow = -1;

    private void Draw(PanelView ui, PanelFocus previous)
    {
        updateValidation = null;
        bool wasConfirming = inlineConfirmation;
        bool wasReviewing = inlineSupply;
        inlineConfirmation = inlineSupply = false;
        if (focusRow == SupplyRow && bridge.Current is not { SupplyReview: > 0 }) focusRow = 0;
        float w = ui.Width, h = ui.Height;
        if (!open)
        {
            if (hiringActive && hiring && ui.DockHiring(hiring!))
            {
                if (editor.Confirming is { } selected && bridge.Current is { } snapshot)
                {
                    inlineConfirmation = true;
                    InlineConfirmation(ui, snapshot, selected);
                }
                else
                {
                    inlineSupply = editor.ReviewingSupply;
                    var check = HiringRows(ui);
                    if (check != null && input.RestoreSupplyFocus(previous, wasReviewing, inlineSupply, bridge.Refreshing))
                    {
                        ui.Focus(check);
                        return;
                    }
                }
                ui.RestoreFocus(previous.AfterRedraw(wasConfirming, inlineConfirmation, focusRow));
            }
            else
            {
                if (editor.Confirming.HasValue || editor.ReviewingSupply) editor.Cancel();
                ui.Entrance(hiringActive ? "Сотрудники · F8" : "Закупки · F8", () => Open(hiringActive));
            }
            return;
        }

        bool selecting = !editor.Editing.HasValue && !editor.Confirming.HasValue;
        ui.Box(0, 0, w, 98, Navy);
        ui.Label("Общий магазин", 28, 7, 400, 46, 34, true, Color.white);
        ui.Label("Изменения действуют для всех", 28, 50, 405, 35, 21, false, Color.white);
        if (hiringFallback)
            ui.ActionButton("Сотрудники", w - 525, 23, 178, 51, () => Open(true), selecting,
                staff ? Primary : Muted, darkBackground: true);
        ui.ActionButton("Закупки", w - 335, 23, 152, 51, () => Open(false), selecting,
            !staff ? Primary : Muted, darkBackground: true);
        var close = ui.ActionButton("Назад · Esc", w - 171, 23, 148, 51, Back, true, Muted, darkBackground: true);
        ui.ShowNotices(ReadNotices());
        Selectable? focus = null;
        if (editor.Confirming is { } role && bridge.Current is { } current)
            focus = Confirmation(ui, current, role, editor.Offer);
        else if (staff) focus = Employees(ui);
        else if (bridge.Current is { } state) focus = Settings(ui, state);

        ui.Box(0, h - 70, w, 70, Color.white);
        ui.Label(status.Length != 0 ? status : "Tab · выбор     Enter · действие     Esc · назад",
            28, h - 65, w - 244, 60, 20, false, status.Length != 0 ? Ink : Muted);
        var refresh = ui.ActionButton("Обновить", w - 192, h - 58, 164, 46, () =>
        {
            if (ui.Field != null) editor.Text = ui.Field.text;
            editor.Refresh();
            dirty = true;
        }, editor.CanRefresh, Navy);
        ui.Focus(focus ?? (refresh.Button.interactable ? refresh.Button : close.Button));
    }

    private HiringRow Employee(int index) => HiringRow.For(
        index == 0 ? EmployeeRole.Buyer : EmployeeRole.Picker, bridge.Current,
        index == 0 ? buyer : picker, editor.Busy || editor.ReviewingSupply);

    private void ReviewEmployee(EmployeeRole role)
    {
        focusRow = (int)role;
        editor.Confirm(role);
        dirty = true;
    }

    private Selectable? HiringRows(PanelView ui)
    {
        ActivityChanged();
        float step = status.Length == 0 ? 52 : 41;
        float height = step - 3;
        for (int i = 0; i < 2; ++i)
        {
            var row = Employee(i);
            float y = 1 + i * step;
            ui.Box(0, y, 828, height, Color.white).raycastTarget = false;
            if (row.SupplyPaused)
                ui.Label(HiringRow.NameOf(row.Role) + "\n" + row.Status, 6, y, 106, height, 18, true);
            else
            {
                ui.Label(HiringRow.NameOf(row.Role), 10, y, 251, height, 19, true);
                ui.Label(row.Activity(i == 0 ? buyerActivity : pickerActivity) ?? row.Terms,
                    268, y, 282, height, 18, row.Paused, row.Paused ? Danger : Ink);
                ui.Label(row.Status, 556, y, 140, height, 18, true, row.Hired ? Primary : Muted,
                    TextAlignmentOptions.Center);
            }
            ui.ActionButton(row.Action, 702, y + 2, 122, height - 4, () => ReviewEmployee(row.Role),
                row.Enabled, row.Hired ? Danger : Primary);
        }
        ui.ActionButton("Закупки · F8", 834, 1, 166, height, () => Open(false), true, Navy);
        ui.ActionButton("Обновить", 834, step + 1, 166, height,
            () => { editor.Refresh(); dirty = true; }, editor.CanRefresh && !bridge.Refreshing, Muted);
        if (status.Length != 0)
        {
            ui.Box(0, 82, 1000, 22, Navy).raycastTarget = false;
            ui.Label(status, 10, 82, 980, 22, 17, false, Color.white);
        }
        // Append after the two row actions so Escape still restores either
        // employee by its original keyboard index.
        return bridge.Current is { SupplyReview: > 0 }
            ? SupplyBand(ui, 116, 1, 580, height, compact: true) : null;
    }

    private Selectable SupplyBand(PanelView ui, float x, float y, float width, float height, bool compact = false)
    {
        var layout = new SupplyLayout(width, height, compact);
        bool reviewing = editor.ReviewingSupply;
        ui.Box(x, y, width, height, Navy).raycastTarget = false;
        ui.Label(reviewing ? HiringRow.SupplyRisk : HiringRow.SupplyPause,
            x + layout.Inset, y, layout.TextWidth, height, compact ? 18 : 20, false, Color.white);
        float top = y + layout.ButtonTop;
        var first = ui.ActionButton(reviewing ? "Отмена" : "Сверить поставку",
            x + layout.FirstX, top, layout.FirstWidth, layout.ButtonHeight,
            reviewing ? Back : ReviewSupply, reviewing || editor.CanReviewSupply, Primary, darkBackground: true);
        if (reviewing)
            ui.ActionButton("Снять паузу", x + layout.ConfirmX, top, layout.ConfirmWidth, layout.ButtonHeight,
                ConfirmSupply, editor.CanConfirmSupply, Danger, darkBackground: true);
        return first.Button;
    }

    private void ReviewSupply()
    {
        focusRow = SupplyRow;
        editor.ReviewSupply();
        dirty = true;
    }

    private void ConfirmSupply()
    {
        // A repeated native Submit from a held key cannot provide new consent.
        var keys = Keyboard.current;
        if (keys != null && ((keys.enterKey.isPressed && !keys.enterKey.wasPressedThisFrame) ||
            (keys.numpadEnterKey.isPressed && !keys.numpadEnterKey.wasPressedThisFrame) ||
            (keys.spaceKey.isPressed && !keys.spaceKey.wasPressedThisFrame))) return;
        editor.ConfirmSupply();
        dirty = true;
    }

    private void InlineConfirmation(PanelView ui, SessionSnapshot state, EmployeeRole role)
    {
        var row = HiringRow.For(role, state, editor.Offer, editor.Busy);
        ui.Box(0, 2, 1000, 100, Color.white).raycastTarget = false;
        ui.Label(row.Action + " · " + HiringRow.NameOf(role), 12, 4, 642, 30, 21, true,
            row.Hired ? Danger : Ink);
        ui.Label(row.Hired ? "Сотрудник перестанет получать задания и зарплату." : row.Terms,
            12, 34, 642, 32, 19, true);
        // The safe default comes first in keyboard order. The final payment
        // target stays outside the original row buttons.
        ui.ActionButton("Отмена", 666, 8, 156, 44, Back, true, Navy);
        ui.ActionButton(row.Action, 834, 8, 156, 44,
            () => { editor.Submit(state.Version); dirty = true; }, row.Enabled, row.Hired ? Danger : Primary);
        if (!row.Hired && role == EmployeeRole.Buyer)
        {
            string budget = state.DailyBudget == 0 ? "При бюджете $0 заказов не будет."
                : $"Бюджет ${ShopEditor.Money(state.DailyBudget)}.";
            ui.Label(budget + $" Остаток ${ShopEditor.Money(state.MinimumBalance)}.",
                12, 66, 642, 32, 18, false, state.DailyBudget == 0 ? Danger : Muted);
            ui.ActionButton("Настроить закупки", 666, 58, 324, 38, () => { editor.Cancel(); Open(false); },
                true, Muted);
        }
    }

    private Selectable? Employees(PanelView ui)
    {
        ActivityChanged();
        var w = ui.Width;
        Selectable? focus = null;
        ui.BeginList(430);
        for (int i = 0; i < 2; ++i)
        {
            var employee = Employee(i);
            float y = 18 + i * 206;
            ui.Box(20, y, w - 40, 189, Color.white);
            ui.Label(HiringRow.NameOf(employee.Role), 42, y + 13, w - 298, 47, 28, true);
            if (employee.SupplyPaused)
            {
                var check = SupplyBand(ui, 42, y + 60, w - 295, 58);
                if (focusRow == SupplyRow && check.interactable) focus = check;
            }
            else
                ui.Label(employee.Activity(i == 0 ? buyerActivity : pickerActivity) ??
                    (i == 0 ? "Заказывает недостающие товары. Ящики разносят грузчики."
                    : "Собирает и упаковывает заказы, передаёт их курьеру."),
                    42, y + 58, w - 295, 58, 22, employee.Paused, employee.Paused ? Danger : Muted);
            ui.Label(employee.Terms, 42, y + 121, w - 298, 48, 23, true,
                employee.Known && !employee.Price.HasValue ? Danger : Ink);
            ui.Label(employee.Status, w - 237, y + 31, 194, 52, 22, true,
                employee.Hired ? Primary : Muted, TextAlignmentOptions.Center);
            var row = ui.ActionButton(employee.Action, w - 237, y + 99, 194, 58,
                () => ReviewEmployee(employee.Role), employee.Enabled, employee.Hired ? Danger : Primary);
            if (row.Button.interactable && (focus == null || focusRow == i)) focus = row.Button;
        }
        ui.EndList();
        return focus;
    }

    private Selectable Confirmation(PanelView ui, SessionSnapshot state, EmployeeRole role, Quote? offer)
    {
        bool fire = ShopEditor.Hired(state, role);
        float w = ui.Width;
        ui.BeginList(430);
        ui.Box(20, 18, w - 40, 396, Color.white);
        ui.Label((fire ? "Увольнение" : "Наём") + " · " + HiringRow.NameOf(role), 48, 34, w - 96, 63,
            30, true, fire ? Danger : Ink);
        ui.Label(offer is { } price
            ? $"Разовый платёж   ${ShopEditor.Money(price.Cost)}      Зарплата   ${ShopEditor.Money(price.Wage)} в день"
            : "Сотрудник перестанет получать задания и зарплату.",
            48, 110, w - 96, 57, 23, true);
        if (!fire && role == EmployeeRole.Buyer)
        {
            ui.Label($"Бюджет на день   ${ShopEditor.Money(state.DailyBudget)}      Остаток   ${ShopEditor.Money(state.MinimumBalance)}",
                48, 172, w - 96, 54, 22);
            if (state.DailyBudget == 0)
                ui.Label("Закупщик не будет делать заказы. Укажите сумму больше нуля в разделе «" +
                    HiringRow.BudgetPath + "».", 48, 231, w - 96, 55, 23, true, Danger);
            ui.ActionButton("Настроить закупки", 48, 322, 270, 58, () => { editor.Cancel(); Open(false); });
        }
        var cancel = ui.ActionButton("Отмена", w - 476, 322, 192, 58, Back, true, Navy);
        ui.ActionButton(fire ? "Уволить" : "Нанять", w - 260, 322, 212, 58,
            () => { editor.Submit(state.Version); dirty = true; }, !editor.Busy, fire ? Danger : Primary);
        ui.EndList();
        return cancel.Button;
    }

    private Selectable? Settings(PanelView ui, SessionSnapshot state)
    {
        float w = ui.Width, y = 7;
        bool editing = editor.Editing.HasValue && !editor.Busy;
        ui.BeginList((editing ? 690 : 480) + (state.SupplyReview > 0 ? 74 : 0));
        Selectable? focus = null;
        for (int i = 0; i < Rows.Length; ++i)
        {
            var (field, title, hint) = Rows[i];
            if (i == 0 || i == 2)
            {
                ui.Label(i == 0 ? "Заказы" : "Закупщик", 27, y, w - 54, 43, 24, true, Navy);
                y += 43;
            }
            if (i == 2 && state.SupplyReview > 0)
            {
                var check = SupplyBand(ui, 20, y, w - 40, 66);
                if (focusRow == SupplyRow && check.interactable) focus = check;
                y += 74;
            }
            bool expanded = editing && field == editor.Editing;
            string current = Display(field, ShopEditor.Value(state, field));
            ui.Box(20, y, w - 40, expanded ? PanelLayout.ExpandedHeight : 66, Color.white);
            ui.Label(title, 38, y + 4, w - 548, 58, 22, true);
            ui.Label(current, w - 512, y + 4, 285, 58, 23, false, Ink, TextAlignmentOptions.Right);
            var row = ui.ActionButton("Изменить", w - 207, y + 9, 166, 48,
                () => { focusRow = Array.FindIndex(Rows, r => r.Field == field); editor.Edit(field); dirty = true; },
                !editor.Busy && !editing && !editor.ReviewingSupply);
            if (!editing && focusRow == i && row.Button.interactable) focus = row.Button;
            if (expanded)
            {
                focus = Draft(ui, state, field, hint, current, y + PanelLayout.DraftInset);
                y += PanelLayout.ExpandedHeight - 66;
            }
            y += 74;
        }
        ui.Label("Стеллаж XL · поставьте две одинаковые секции вплотную бок о бок. Наведитесь на левую " +
            "и нажмите Ctrl+K. Повторите для разборки.", 28, y + 5, w - 56, 73, 20, false, Muted);
        ui.EndList();
        return focus;
    }

    private Selectable Draft(PanelView ui, SessionSnapshot state, SessionAction field,
        string hint, string current, float y)
    {
        var w = ui.Width;
        ui.RevealDraft(y);
        ui.Label(hint, 38, y, w - 76, 44, 20, false, Muted);
        Selectable? toggle = null;
        if (editor.IsLimit)
            toggle = ui.ActionButton(editor.Unlimited ? "Без лимита ↔" : "Ограничить ↔", 38, y + 50, 204, 50,
                () => { editor.Unlimited = !editor.Unlimited; dirty = true; }, true, Navy).Button;
        if (!editor.Unlimited)
        {
            float x = editor.IsLimit ? 260 : 38;
            ui.Input(editor.Text, x, y + 50, 381, 50);
            ui.Label(editor.IsLimit ? "ящиков" : "$", x + 395, y + 50, 116, 50);
        }
        var feedback = ui.Label("", 38, y + 101, w - 76, 49, 20);
        var cancel = ui.ActionButton("Отмена", 38, y + 150, (w - 96) / 2, 46, Back, true, Navy);
        var apply = ui.ActionButton("Применить", w / 2 + 10, y + 150, (w - 96) / 2, 46,
            () =>
            {
                if (ui.Field != null) editor.Text = ui.Field.text;
                editor.Submit(state.Version);
                dirty = true;
            });
        string? last = null;
        updateValidation = () =>
        {
            if (last == editor.Text) return;
            last = editor.Text;
            var valid = editor.TryValue(out long value);
            string formatted = valid ? Display(field, value) : "";
            feedback.color = valid ? Ink : Danger;
            feedback.text = valid ? editor.Conflict ? $"Магазин обновлён. Сейчас {current}, вы ввели {formatted}." : ""
                : editor.IsLimit ? "Введите целое число от 1 до 2 147 483 647."
                : "Введите сумму от 0 до 92233720368547758.07 с точностью до цента.";
            cancel.Label.text = editor.Conflict ? $"Оставить {current}" : "Отмена";
            apply.Label.text = editor.Conflict && valid ? $"Применить {formatted}" : "Применить";
            apply.Button.interactable = valid;
        };
        updateValidation();
        return ui.Field != null ? ui.Field : toggle!;
    }
}
