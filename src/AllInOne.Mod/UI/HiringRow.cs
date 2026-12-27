using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.UI;

// Occupancy comes exclusively from the host, never from a local avatar or portrait.
internal readonly record struct HiringRow(EmployeeRole Role, Quote? Price, bool Known, bool Hired,
    bool Paused, bool Enabled, bool SupplyPaused)
{
    public const string PauseReason = "Пауза · бюджет $0";
    public const string SupplyPause = "Требуется сверка.\nПроверьте ящики и списание.";
    public const string SupplyRisk = "Если ящик ещё в пути, закупщик\nможет купить его повторно.";
    public static string NameOf(EmployeeRole role) =>
        role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик онлайн-заказов";
    public static string TabName(EmployeeRole role) =>
        role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик";
    public string Status => !Known ? "Проверяем штат…" : Hired ? "В штате" : "Вакансия";
    public string Action => !Known ? "Ожидание" : Hired ? "Уволить" : "Нанять";
    public string? Activity(string? reason) => SupplyPaused ? SupplyPause : !Hired ? null :
        Paused && reason != StaffStatus.Missing ? PauseReason : reason;
    public string Terms => Price is { } q
        ? (Hired ? "Ставка " : $"Наём ${ShopEditor.Money(q.Cost)}   ·   ") + $"${ShopEditor.Money(q.Wage)} в день"
        : Known ? "Цена и ставка пока недоступны." : "Ждём данные магазина…";

    public static HiringRow For(EmployeeRole role, SessionSnapshot? state, Quote? price, bool busy,
        bool fresh = true)
    {
        if (!fresh) state = null;
        bool hired = state is { } snapshot && ShopEditor.Hired(snapshot, role);
        return new(role, state.HasValue ? price : null, state.HasValue, hired,
            hired && role == EmployeeRole.Buyer && state?.DailyBudget == 0,
            state.HasValue && !busy && (hired || (price.HasValue && !state.Value.PaymentBlocked)),
            role == EmployeeRole.Buyer && state?.SupplyReview > 0);
    }
}

// Measure in the strip's own units. Keep its original top, width and button height.
internal readonly record struct HiringLayout(float Width, float Height, float Gap, int NativeCount,
    bool SingleRow = false)
{
    public const float CardWidth = 1000, CardHeight = 422;
    public int Columns => SingleRow ? NativeCount + 2 : (NativeCount + 3) / 2;
    public float CellWidth => (Width - (Columns - 1) * Gap) / Columns;
    public float ExtraHeight => SingleRow ? 0 : Height + Gap;
    public float Left(int index) => index % Columns * (CellWidth + Gap);
    public float Top(int index) => index / Columns * ExtraHeight;
    public static float CardScale(float viewportWidth) => viewportWidth * .84f / CardWidth;
    public static float Extent(float viewportWidth, float viewportHeight) =>
        Math.Max(viewportHeight, CardScale(viewportWidth) * (CardHeight + 20));
}
