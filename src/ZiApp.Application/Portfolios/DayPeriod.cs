namespace ZiApp.Application.Portfolios;

/// <param name="To">The last day, which belongs to the period.</param>
public sealed record DayPeriod(DateOnly From, DateOnly To)
{
    /// <summary>The calendar years, quarters and months that these days are in, newest first. A longer period comes before its parts.</summary>
    public static IEnumerable<DayPeriod> Around(IEnumerable<DateOnly> days)
    {
        static DayPeriod Of(DateOnly day, int months)
        {
            DateOnly from = new(day.Year, ((day.Month - 1) / months * months) + 1, 1);
            return new(from, from.AddMonths(months).AddDays(-1));
        }

        return days.SelectMany(day => new[] { Of(day, 12), Of(day, 3), Of(day, 1) }).Distinct()
            .OrderByDescending(period => period.To).ThenBy(period => period.From);
    }
}
