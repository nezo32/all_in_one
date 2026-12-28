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
internal readonly record struct HiringLayout(float Width, float Height, float Gap, int NativeCount)
{
    public const float CardWidth = 1000, CardHeight = 422;
    public int Columns => NativeCount + 2;
    public float CellWidth => (Width - (Columns - 1) * Gap) / Columns;

    public const float MinimumScale = .8f;
    public const float FallbackScale = .6f;

    // Reserve a square hit area for short names. Reduce the side margins
    // before giving up the readable minimum for the common font size.
    public float Fit(Span<float> widths, float minimum = MinimumScale)
    {
        float space = Width - (Columns - 1) * Gap;
        float padding = Math.Max(4, Height * .2f);
        if (Required(widths, minimum, 4) > space) return 0;

        // At the minimum font size, vary the margins continuously instead of
        // making the font jump up as the strip narrows. On wide strips use
        // surplus width for proportional spacing, never for larger text.
        bool fitMargins = Required(widths, minimum, padding) > space;
        float weight = 0;
        foreach (float width in widths) weight += width;
        float low = fitMargins ? 4 : minimum;
        float high = fitMargins ? padding : space / weight;
        for (int i = 0; i < 20; ++i)
        {
            float value = (low + high) / 2;
            float needed = fitMargins ? Required(widths, minimum, value) : Required(widths, value, padding);
            if (needed <= space) low = value;
            else high = value;
        }
        float scale = fitMargins ? minimum : low;
        if (fitMargins) padding = low;
        for (int i = 0; i < widths.Length; ++i)
            widths[i] = Math.Max(Height, widths[i] * scale + padding);
        return Math.Min(1, scale);
    }

    // Relative widths of the ten Russian captions on the stock strip. If the
    // shortest cell would be too narrow, reduce the spread around the mean.
    private static readonly int[] RussianWidths = { 148, 163, 95, 174, 119, 95, 131, 92, 131, 120 };

    public float Fallback(Span<float> widths)
    {
        float cell = CellWidth;
        widths.Fill(cell);
        if (widths.Length != RussianWidths.Length) return MinimumScale;
        const float mean = 126.8f;
        // A 58-unit reference row has a mean width of 126.8 at the normal
        // minimum. A badly clipped mask cannot support even the smaller size.
        if (cell < Height * (mean / 58) * (FallbackScale / MinimumScale)) return 0;
        float scale = Math.Min(cell / mean, (cell - Height) / (mean - 92));
        for (int i = 0; i < widths.Length; i++)
            widths[i] += scale * (RussianWidths[i] - mean);
        return MinimumScale;
    }

    private float Required(ReadOnlySpan<float> widths, float scale, float padding)
    {
        float total = 0;
        foreach (float width in widths) total += Math.Max(Height, width * scale + padding);
        return total;
    }

    public static float CardScale(float viewportWidth) => viewportWidth * .84f / CardWidth;
    public static float Extent(float viewportWidth, float viewportHeight) =>
        Math.Max(viewportHeight, CardScale(viewportWidth) * (CardHeight + 20));
}
