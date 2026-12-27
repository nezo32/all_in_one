extern alias unity;

using System;
using System.Globalization;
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
        surface.HiringNotice(!open && hiringActive && hiringTooSmall && !ui.ShowHiringNotice());
        if (!open)
        {
            if (ui.HiringEmbedded && professions?.Role is { } role)
                EmployeeCard(ui, role, previous, wasConfirming, wasReviewing);
            else if (!hiringActive)
                ui.Entrance("Закупки · F8", Open);
            return;
        }
        ui.Box(0, 0, w, 98, Navy);
        ui.Label("Общий магазин", 28, 7, 400, 46, 34, true, Color.white);
        ui.Label("Изменения действуют для всех", 28, 50, 405, 35, 21, false, Color.white);
        var close = ui.ActionButton("Назад · Esc", w - 171, 23, 148, 51, Back, true, Muted, darkBackground: true);
        ui.ShowNotices(ReadNotices());
        Selectable? focus = null;
        if (bridge.Current is { } state) focus = Settings(ui, state);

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

    private Selectable SupplyBand(PanelView ui, float x, float y, float width, float height)
    {
        var layout = new SupplyLayout(width, height);
        bool reviewing = editor.ReviewingSupply;
        ui.Box(x, y, width, height, Navy).raycastTarget = false;
        ui.Label(reviewing ? HiringRow.SupplyRisk : HiringRow.SupplyPause,
            x + layout.Inset, y, layout.TextWidth, height, 20, false, Color.white);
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

    private static bool HeldSubmit()
    {
        var keys = Keyboard.current;
        return keys != null && ((keys.enterKey.isPressed && !keys.enterKey.wasPressedThisFrame) ||
            (keys.numpadEnterKey.isPressed && !keys.numpadEnterKey.wasPressedThisFrame) ||
            (keys.spaceKey.isPressed && !keys.spaceKey.wasPressedThisFrame));
    }

    private void ConfirmSupply()
    {
        // A repeated native Submit from a held key cannot provide new consent.
        if (HeldSubmit()) return;
        editor.ConfirmSupply();
        dirty = true;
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
        BindValidation(ui, field, current, feedback, cancel.Label, apply.Button, apply.Label);
        return ui.Field != null ? ui.Field : toggle!;
    }

    private void BindValidation(PanelView ui, SessionAction field, string current, TMP_Text feedback,
        TMP_Text cancel, Button apply, TMP_Text applyLabel)
    {
        string? last = null;
        updateValidation = () =>
        {
            if (last == editor.Text) return;
            last = editor.Text;
            var valid = editor.TryValue(out long value);
            string formatted = valid ? Display(field, value) : "";
            feedback.color = ui.HiringEmbedded ? Color.white : valid ? Ink : Danger;
            feedback.text = valid ? editor.Conflict ? $"Магазин обновлён. Сейчас {current}, вы ввели {formatted}." : ""
                : editor.IsLimit ? "Введите целое число от 1 до 2 147 483 647."
                : "Введите сумму от 0 до 92233720368547758.07 с точностью до цента.";
            cancel.text = editor.Conflict ? $"Оставить {current}" : "Отмена";
            applyLabel.text = editor.Conflict && valid ? $"Применить {formatted}" : "Применить";
            apply.interactable = valid;
        };
        updateValidation();
    }
}
