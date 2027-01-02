namespace ZiApp.Application.Portfolios;

/// <param name="To">The last day, which belongs to the period.</param>
public sealed record DayPeriod(DateOnly From, DateOnly To)
{
    public bool Contains(DateOnly day) => day >= From && day <= To;

    /// <param name="period">Null without both days, which means all time.</param>
    /// <returns>False for one day alone and when the first day is after the last one.</returns>
    public static bool TryRead(DateOnly? from, DateOnly? to, out DayPeriod? period)
    {
        period = from is { } first && to is { } last ? new(first, last) : null;
        return from.HasValue == to.HasValue && !(from > to);
    }

    /// <summary>The calendar month, quarter or year of a day.</summary>
    /// <param name="months">1, 3 or 12.</param>
    public static DayPeriod Of(DateOnly day, int months)
    {
        DateOnly from = new(day.Year, ((day.Month - 1) / months * months) + 1, 1);
        return new(from, from.AddMonths(months).AddDays(-1));
    }

    /// <summary>The calendar years, quarters and months that these days are in, newest first. A longer period comes before its parts.</summary>
    public static IEnumerable<DayPeriod> Around(IEnumerable<DateOnly> days)
    {
        return days.SelectMany(day => new[] { Of(day, 12), Of(day, 3), Of(day, 1) }).Distinct()
            .OrderByDescending(period => period.To).ThenBy(period => period.From);
    }
}
