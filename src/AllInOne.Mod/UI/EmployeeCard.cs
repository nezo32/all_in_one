extern alias unity;

using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using static AllInOne.Mod.UI.PanelView;

namespace AllInOne.Mod.UI;

internal sealed partial class ShopPanel
{
    private static readonly Color CardBlue = new(.025f, .25f, .63f);
    private static readonly Color CardHeader = new(.025f, .17f, .43f);
    private static readonly Color CardLight = new(.76f, .91f, 1);

    private static void Portrait(PanelView ui, EmployeeRole role)
    {
        var name = HiringRow.TabName(role);
        Sprite? portrait = null;
        try
        {
            var template = StaffController.Template(role);
            if (template)
            {
                portrait = template!.Portrait;
                if (!string.IsNullOrWhiteSpace(template.RestockerName)) name = template.RestockerName;
                else if (HrLoc.Ready) name = HrLoc.EmployeeName(HrEmployeeKind.Restocker, template.ID);
            }
        }
        catch (Exception) { /* Catalog or localization not ready. Neither determines employment. */ }
        ui.Box(12, 10, 178, 246, CardHeader);
        if (portrait)
        {
            var picture = ui.Box(12, 10, 178, 246, Color.white);
            picture.sprite = portrait;
            picture.preserveAspect = true;
            picture.raycastTarget = false;
        }
        else ui.Label("Ждём портрет…", 16, 10, 170, 246, 19, false, CardLight, TextAlignmentOptions.Center);
        ui.Box(202, 10, 786, 46, CardHeader);
        ui.Label(name, 212, 10, 764, 46, 30, false, CardLight);
    }

    private void EmployeeCard(PanelView ui, EmployeeRole role, PanelFocus previous,
        bool wasConfirming, bool wasReviewing)
    {
        ActivityChanged();
        bool buyer = role == EmployeeRole.Buyer;
        bool reviewing = editor.ReviewingSupply;
        var row = HiringRow.For(role, bridge.Current, terms, editor.Busy || reviewing, bridge.HasFreshSnapshot);
        ui.Box(0, 0, ui.Width, ui.Height, CardBlue);
        Portrait(ui, role);
        ui.Label(HiringRow.NameOf(role), 212, 60, 518, 44, 26, true, Color.white);
        ui.Label(row.Status, 730, 60, 246, 44, 24, false, CardLight, TextAlignmentOptions.Right);

        inlineConfirmation = Modal && !reviewing;
        inlineSupply = reviewing;
        if (inlineConfirmation && bridge.Current is { } state)
        {
            if (editor.Confirming == role)
            {
                ui.Label(row.Terms, 212, 110, 762, 46, 24, false, Color.white);
                string explanation = row.Hired ? "Сотрудник перестанет получать задания и зарплату." :
                    buyer && state.DailyBudget == 0 ? "При бюджете $0 закупщик не будет делать заказы." :
                    "Стоимость найма спишется из общих средств магазина.";
                ui.Label(explanation, 212, 159, 762, 80, 24, false, Color.white);
                if (buyer && !row.Hired)
                    ui.Label($"Бюджет на день ${ShopEditor.Money(state.DailyBudget)}    Остаток ${ShopEditor.Money(state.MinimumBalance)}",
                        212, 239, 762, 45, 22, false, CardLight);
                ui.ActionButton("Отмена", 212, 295, 363, 54, Back, true, CardHeader, true);
                ui.ActionButton(row.Action, 599, 295, 377, 54,
                    () => { editor.Submit(state.Version); dirty = true; }, row.Enabled, row.Hired ? Danger : Primary, true);
                ui.RestoreFocus(previous.AfterRedraw(wasConfirming, true, 0), keepScroll: wasConfirming);
            }
            else if (editor.Editing is { } field) MoneyDraft(ui, state, field, previous, wasConfirming);
        }
        else
        {
            ui.Label(row.Terms, 212, 105, 764, 42, 23, false, Color.white);
            var reason = buyer ? buyerActivity : pickerActivity;
            string description = buyer ? "Заказывает недостающие ящики на склад. Их разносят грузчики." :
                "Собирает онлайн-заказы, упаковывает их и передаёт на доставку.";
            string activity = row.Hired && reason == StaffStatus.Missing ? StaffStatus.Missing :
                row.SupplyPaused ? reason ?? description : row.Activity(reason) ?? description;
            ui.Label(activity, 212, 148, 764, 60, 22, false, CardLight);
            ui.ActionButton(row.Action, 12, 271, 178, 58,
                () => { focusRow = 0; editor.Confirm(role); dirty = true; }, row.Enabled,
                row.Hired ? Danger : Primary, true);

            if (buyer && bridge.Current is { } shop)
            {
                for (int i = 2; i <= 3; ++i)
                {
                    var (field, title, _) = Rows[i];
                    int index = i - 1;
                    var amount = row.Known ? Display(field, ShopEditor.Value(shop, field)) : "…";
                    ui.ActionButton(title + "  " + amount, index == 1 ? 212 : 599, 213, 377, 54,
                        () => { focusRow = index; editor.Edit(field); dirty = true; },
                        !editor.Busy && !reviewing, CardHeader, true);
                }
            }
            var check = buyer && bridge.Current is { SupplyReview: > 0 }
                ? SupplyBand(ui, 212, 279, 764, 71) : null;
            if (check != null && input.RestoreSupplyFocus(previous, wasReviewing, reviewing, bridge.Refreshing))
                ui.Focus(check);
            else if (focusCard) ui.RestoreFocus(0, keepScroll: true);
            else ui.RestoreFocus(previous.AfterRedraw(wasConfirming, false, focusRow),
                keepScroll: !wasConfirming && wasReviewing == reviewing);
        }
        focusCard = false;
        string message = status.Length != 0 ? status : notice() ?? "";
        if (message.Length != 0)
            ui.Label(message, 14, 355, 962, 59, 21, false, Color.white, TextAlignmentOptions.Center);
    }

    private void MoneyDraft(PanelView ui, SessionSnapshot state, SessionAction field,
        PanelFocus previous, bool wasEditing)
    {
        var (_, title, hint) = Rows[field == SessionAction.SetDailyBudget ? 2 : 3];
        var current = Display(field, ShopEditor.Value(state, field));
        ui.Label(title + "  " + current, 212, 107, 764, 44, 24, true, Color.white);
        ui.Label(hint, 212, 152, 764, 50, 20, false, CardLight);
        ui.Input(editor.Text, 212, 207, 377, 48);
        ui.Label("$", 600, 207, 46, 48, 24, false, Color.white);
        var feedback = ui.Label("", 212, 257, 764, 40, 19);
        var cancel = ui.ActionButton("Отмена", 212, 301, 377, 50, Back, true, CardHeader, true);
        var apply = ui.ActionButton("Применить", 599, 301, 377, 50, () =>
        {
            if (ui.Field != null) editor.Text = ui.Field.text;
            editor.Submit(state.Version);
            dirty = true;
        }, true, Primary, true);
        BindValidation(ui, field, current, feedback, cancel.Label, apply.Button, apply.Label);
        ui.RestoreFocus(previous.AfterRedraw(wasEditing, true, 0), keepScroll: wasEditing);
    }
}
