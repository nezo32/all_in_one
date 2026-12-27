using System;
using System.Globalization;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;

namespace AllInOne.Mod.UI;

internal readonly record struct Quote(long Cost, long Wage);

/// <summary>Only acknowledged snapshots are authoritative. Drafts belong to one room.</summary>
internal sealed class ShopEditor : IDisposable
{
    private const string Applied = "Применено в магазине. Прогресс записывается при сохранении игры.";
    private const string Updated = "Применено. Магазин уже обновлён.";
    private const string Blocked = "Платёж не подтверждён. Сверьте штат и баланс. Наём приостановлен.";
    private readonly SessionChannel bridge;
    private readonly Func<EmployeeRole, Quote?> quote;
    private long version;
    private SessionCommand? sent;
    private (Guid Shop, bool Staff)? review;
    private string message = "";

    public ShopEditor(SessionChannel bridge, Func<EmployeeRole, Quote?> quote)
    {
        this.bridge = bridge;
        this.quote = quote;
        bridge.Completed += Complete;
        bridge.Uncertain += Uncertain;
        bridge.Changed += OnSnapshot;
        bridge.Reset += Reset;
    }

    public SessionAction? Editing { get; private set; }
    public EmployeeRole? Confirming { get; private set; }
    public Quote? Offer { get; private set; }
    public bool Unlimited { get; set; }
    public string Text { get; set; } = "";
    public bool IsLimit => Editing is SessionAction.SetOrderLimit or SessionAction.SetUnloadingLimit;
    public bool Conflict => Editing.HasValue && version != bridge.Current?.Version;
    public bool Busy => !bridge.HasFreshSnapshot || bridge.Pending.HasValue;
    public bool CanRefresh => !bridge.Pending.HasValue && !Confirming.HasValue;
    public string HiringStatus => !Busy && bridge.Current is { PaymentBlocked: true } ? Blocked : Status;
    public Quote? Price(EmployeeRole role) => bridge.Current is { PaymentBlocked: false } ? quote(role) : null;
    public string Status
    {
        get
        {
            if (bridge.Current is not { } state) return "";
            if (bridge.Pending.HasValue) return "Ждём ответа…";
            if (!bridge.HasFreshSnapshot) return "Проверяем состояние магазина…";
            if (state.PaymentBlocked && message.Length == 0) return Blocked;
            if (message.Length > 0 || review is not { } check || check.Shop != state.SessionId) return message;
            return check.Staff ? "Ответ не получен. Сверьте штат и баланс магазина."
                : "Ответ не получен. Проверьте настройки магазина.";
        }
    }

    public static long Value(SessionSnapshot state, SessionAction field) => field switch
    {
        SessionAction.SetOrderLimit => state.OrderLimit,
        SessionAction.SetUnloadingLimit => state.UnloadingLimit,
        SessionAction.SetDailyBudget => state.DailyBudget,
        SessionAction.SetMinimumBalance => state.MinimumBalance,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    public static bool Hired(SessionSnapshot state, EmployeeRole role) =>
        role == EmployeeRole.Buyer ? state.Roster.BuyerHired : state.Roster.PickerHired;

    public static string Money(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public void Edit(SessionAction field)
    {
        if (Busy || Editing.HasValue || Confirming.HasValue || bridge.Current is not { } state) return;
        long value = Value(state, field);
        version = state.Version;
        Editing = field;
        Unlimited = IsLimit && value == 0;
        Text = Unlimited ? "" : IsLimit ? value.ToString(CultureInfo.InvariantCulture) : Money(value);
        message = "";
    }

    public void Confirm(EmployeeRole role)
    {
        if (Busy || Editing.HasValue || Confirming.HasValue || bridge.Current is not { } state) return;
        bool hired = Hired(state, role);
        if (!hired && state.PaymentBlocked) { message = Blocked; return; }
        Offer = hired ? null : Price(role);
        if (!hired && !Offer.HasValue) { message = "Данные сотрудника пока недоступны."; return; }
        Confirming = role;
        version = state.Version;
        message = "";
    }

    public void CheckOffer()
    {
        // A confirmation without an offer is strictly a dismissal, never a hire.
        if (Confirming is { } role && (bridge.Current is not { } state || version != state.Version ||
            Hired(state, role) != (Offer == null) || (Offer.HasValue && Offer != Price(role))))
        {
            Cancel();
            message = "Условия изменились. Проверьте данные сотрудника.";
        }
    }

    public void Refresh()
    {
        if (!CanRefresh) return;
        if (bridge.HasFreshSnapshot) review = null;
        message = "";
        bridge.Refresh();
    }

    public void Cancel()
    {
        Editing = null;
        Confirming = null;
        Offer = null;
        message = Text = "";
        Unlimited = false;
    }

    public bool TryValue(out long value)
    {
        value = 0;
        if (!Editing.HasValue) return false;
        if (IsLimit && Unlimited) return true;
        // Reject signs, exponents, grouping, partial input and excess precision before parsing.
        int separator = -1;
        for (var i = 0; i < Text.Length; ++i)
        {
            if (Text[i] is >= '0' and <= '9') continue;
            if (IsLimit || Text[i] is not ('.' or ',') || separator >= 0 || i == 0) return false;
            separator = i;
        }
        if (separator >= 0 && (Text.Length - separator is < 2 or > 3)) return false;
        if (IsLimit)
            return long.TryParse(Text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value is > 0 and <= int.MaxValue;
        if (!decimal.TryParse(Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount) || amount > long.MaxValue / 100m) return false;
        value = (long)(amount * 100);
        return true;
    }

    // Pass the version displayed on the button, including when explicitly resolving a conflict.
    public bool Submit(long shownVersion)
    {
        if (Busy || bridge.Current is not { } state || state.Version != shownVersion) return false;
        SessionAction action;
        long value;
        if (Editing.HasValue)
        {
            if (!TryValue(out value)) return false;
            action = Editing.Value;
        }
        else
        {
            CheckOffer();
            if (Confirming is not { } role) return false;
            action = Hired(state, role) ? SessionAction.Fire : SessionAction.Hire;
            value = (long)role;
        }
        var command = new SessionCommand(state.SessionId, shownVersion, Guid.NewGuid(), action, value,
            Offer?.Cost ?? 0, Offer?.Wage ?? 0);
        if (!bridge.Submit(command))
        {
            if (Confirming.HasValue) Cancel();
            message = "Не удалось отправить. Обновите данные.";
            return false;
        }
        sent = command;
        review = null;
        Confirming = null;
        Offer = null;
        message = "";
        return true;
    }

    private void OnSnapshot(SessionSnapshot state)
    {
        if (review?.Shop != state.SessionId) review = null;
        if (Confirming.HasValue) CheckOffer();
        else message = message == Applied ? Updated : "";
    }

    private void Complete(Guid id, CommandResult result, long acknowledged)
    {
        if (id != sent?.CommandId) return;
        sent = null;
        if (result is CommandResult.Applied or CommandResult.Duplicate) Cancel();
        message = result switch
        {
            CommandResult.Applied when bridge.Current?.Version == acknowledged => Applied,
            CommandResult.Applied => Updated,
            CommandResult.Conflict => "Магазин обновлён. Проверьте текущие значения.",
            CommandResult.Duplicate => "Проверьте текущее состояние магазина.",
            CommandResult.Busy => "Магазин занят. Повторите после обновления.",
            CommandResult.TermsChanged => "Цена или ставка изменилась. Проверьте условия найма ещё раз.",
            CommandResult.StaffUnavailable => "Не удалось разместить сотрудника. Проверьте проходы в магазине.",
            CommandResult.InsufficientFunds => "В магазине недостаточно денег для найма.",
            CommandResult.PaymentBlocked => Blocked,
            _ => "Изменение не принято."
        };
    }

    private void Uncertain(Guid id)
    {
        if (sent is not { } command || id != command.CommandId) return;
        sent = null;
        Cancel();
        // A read restores the roster, but cannot prove whether this operation was paid.
        // Keep the warning across reset and redraw only for the originating shop.
        review = (command.SessionId, command.Action is SessionAction.Hire or SessionAction.Fire);
    }

    private void Reset()
    {
        sent = null;
        Cancel();
    }

    public void Dispose()
    {
        bridge.Completed -= Complete;
        bridge.Uncertain -= Uncertain;
        bridge.Changed -= OnSnapshot;
        bridge.Reset -= Reset;
    }
}
