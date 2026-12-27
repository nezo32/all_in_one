using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.UI;

// The native tab and the full employee page must offer the same operation.
internal readonly record struct HiringRow(EmployeeRole Role, Quote? Price, bool Known, bool Hired,
    bool Paused, bool Enabled, bool SupplyPaused)
{
    public const string BudgetPath = "Закупки → Бюджет на день";
    public const string PauseReason = "Пауза · бюджет $0";
    public const string SupplyPause = "Автозакупки на паузе.\nПроверьте списание и доставку.";
    public const string SupplyRisk = "Если ящик ещё в пути, закупщик\nможет купить его повторно.";
    public static string NameOf(EmployeeRole role) =>
        role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик онлайн-заказов";
    public string Status => !Known ? "Проверяем штат…" : Hired ? "В штате" : "Вакансия";
    public string Action => Hired ? "Уволить" : "Нанять";
    public string? Activity(string? reason) => SupplyPaused ? SupplyPause : !Hired ? null :
        Paused && reason != StaffStatus.Missing ? PauseReason + "\n" + BudgetPath : reason;
    public string Terms => Price is { } q
        ? $"Наём ${ShopEditor.Money(q.Cost)}   ·   ${ShopEditor.Money(q.Wage)} в день"
        : Known ? "Цена и ставка пока недоступны." : "Ждём данные магазина…";

    public static HiringRow For(EmployeeRole role, SessionSnapshot? state, Quote? price, bool busy)
    {
        bool hired = state is { } snapshot && ShopEditor.Hired(snapshot, role);
        return new(role, state.HasValue ? price : null, state.HasValue, hired,
            hired && role == EmployeeRole.Buyer && state?.DailyBudget == 0,
            state.HasValue && !busy && (hired || price.HasValue),
            role == EmployeeRole.Buyer && state?.SupplyReview > 0);
    }
}

// Scale around the existing pivot without moving layout-driven anchors. Use the larger
// of the two resulting margins. All dimensions here are local to the unscaled tab.
internal readonly record struct HiringLayout(float Fraction, float CentreY, float Scale)
{
    public const float Width = 1000, Height = 104;

    // With a status line the role action is 34 units high and the status text
    // is 17. Aim for at least 24 and 12 screen pixels, respectively.
    public static bool Readable(float scale, float? pixelsPerUnit) =>
        pixelsPerUnit is not > 0 || 34 * scale * pixelsPerUnit.Value >= 24;

    public static HiringLayout Fit(float width, float height, float pivot)
    {
        bool bottom = pivot >= .5f;
        float distance = height * (bottom ? pivot : 1 - pivot);
        float scale = Math.Min(width / Width, distance * .27f / Height);
        float band = scale * Height;
        return new(1 - band / distance, (bottom ? -1 : 1) * (distance - band / 2), scale);
    }
}
