extern alias unity;

using System;
using System.Globalization;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using TMPro;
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

    private static string Name(EmployeeRole role) =>
        role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик онлайн-заказов";

    private void Draw(PanelView ui)
    {
        updateValidation = null;
        float w = ui.Width, h = ui.Height;
        if (!open)
        {
            ui.ActionButton(hiringActive ? "Сотрудники · F8" : "Закупки · F8",
                w - 210, h - 54, 198, 44, () => Open(hiringActive));
            return;
        }

        bool selecting = !editor.Editing.HasValue && !editor.Confirming.HasValue;
        ui.Box(0, 0, w, 98, Navy);
        ui.Label("Общий магазин", 28, 7, 400, 46, 34, true, Color.white);
        ui.Label("Изменения действуют для всех", 28, 50, 405, 35, 21, false, Color.white);
        ui.ActionButton("Сотрудники", w - 525, 23, 178, 51, () => Open(true), selecting,
            staff ? Primary : Muted);
        ui.ActionButton("Закупки", w - 335, 23, 152, 51, () => Open(false), selecting,
            !staff ? Primary : Muted);
        var close = ui.ActionButton("Назад · Esc", w - 171, 23, 148, 51, Back, true, Muted);
        Selectable? focus = null;
        if (bridge.Current is { } state)
        {
            if (editor.Confirming is { } role)
                focus = Confirmation(ui, state, role, editor.Offer);
            else if (staff) focus = Employees(ui, state);
            else focus = Settings(ui, state);
        }
        else ui.Label("Синхронизация…", 28, 135, w - 56, 75, 28, true);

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

    private Selectable? Employees(PanelView ui, SessionSnapshot state)
    {
        var w = ui.Width;
        Selectable? focus = null;
        ui.BeginList(98, ui.Height - 168, 430);
        for (int i = 0; i < 2; ++i)
        {
            var role = i == 0 ? EmployeeRole.Buyer : EmployeeRole.Picker;
            var quote = i == 0 ? buyer : picker;
            bool hired = ShopEditor.Hired(state, role);
            float y = 18 + i * 206;
            ui.Box(20, y, w - 40, 189, Color.white);
            ui.Label(Name(role), 42, y + 13, w - 298, 47, 28, true);
            ui.Label(i == 0 ? "Заказывает недостающие товары. Ящики разносят грузчики."
                : "Собирает и упаковывает заказы, передаёт их курьеру.",
                42, y + 58, w - 295, 58, 22, false, Muted);
            ui.Label(quote.HasValue
                    ? $"Наём   ${ShopEditor.Money(quote.Value.Cost)}       Зарплата   ${ShopEditor.Money(quote.Value.Wage)} в день"
                    : "Цена и ставка пока недоступны.",
                42, y + 121, w - 298, 48, 23, true, quote.HasValue ? Ink : Danger);
            ui.Label(hired ? "В штате" : "Вакансия", w - 237, y + 31, 194, 52, 22, true,
                hired ? Primary : Muted, TextAlignmentOptions.Center);
            var row = ui.ActionButton(hired ? "Уволить" : "Нанять", w - 237, y + 99, 194, 58,
                () => { focusRow = (int)role; editor.Confirm(role); dirty = true; },
                !editor.Busy && (hired || quote.HasValue), hired ? Danger : Primary);
            if (row.Button.interactable && (focus == null || focusRow == i)) focus = row.Button;
        }
        ui.EndList();
        return focus;
    }

    private Selectable Confirmation(PanelView ui, SessionSnapshot state, EmployeeRole role, Quote? offer)
    {
        bool fire = ShopEditor.Hired(state, role);
        float w = ui.Width;
        ui.BeginList(98, ui.Height - 168, 430);
        ui.Box(20, 18, w - 40, 396, Color.white);
        ui.Label((fire ? "Увольнение" : "Наём") + " · " + Name(role), 48, 34, w - 96, 63,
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
                ui.Label("Закупщик не будет делать заказы.", 48, 231, w - 96, 55, 23, true, Danger);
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
        ui.BeginList(98, ui.Height - 168, editing ? 690 : 480);
        Selectable? focus = null;
        for (int i = 0; i < Rows.Length; ++i)
        {
            var (field, title, hint) = Rows[i];
            if (i == 0 || i == 2)
            {
                ui.Label(i == 0 ? "Заказы" : "Закупщик", 27, y, w - 54, 43, 24, true, Navy);
                y += 43;
            }
            bool expanded = editing && field == editor.Editing;
            string current = Display(field, ShopEditor.Value(state, field));
            ui.Box(20, y, w - 40, expanded ? PanelLayout.ExpandedHeight : 66, Color.white);
            ui.Label(title, 38, y + 4, w - 548, 58, 22, true);
            ui.Label(current, w - 512, y + 4, 285, 58, 23, false, Ink, TextAlignmentOptions.Right);
            var row = ui.ActionButton("Изменить", w - 207, y + 9, 166, 48,
                () => { focusRow = Array.FindIndex(Rows, r => r.Field == field); editor.Edit(field); dirty = true; },
                !editor.Busy && !editing);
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
