namespace ZiApp.Application.Ledger;

public sealed record EquitySession(DateOnly Date, DateTimeOffset CloseUtc);

public static class UsEquityCalendar
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    // NYSE cash-equity calendar, including the 2025 national day of mourning.
    // Source links and maintenance instructions are in docs/performance/portfolio-performance.md.
    private static readonly HashSet<int> Holidays =
    [
        20220117, 20220221, 20220415, 20220530, 20220620, 20220704, 20220905, 20221124, 20221226,
        20230102, 20230116, 20230220, 20230407, 20230529, 20230619, 20230704, 20230904, 20231123, 20231225,
        20240101, 20240115, 20240219, 20240329, 20240527, 20240619, 20240704, 20240902, 20241128, 20241225,
        20250101, 20250109, 20250120, 20250217, 20250418, 20250526, 20250619, 20250704, 20250901, 20251127, 20251225,
        20260101, 20260119, 20260216, 20260403, 20260525, 20260619, 20260703, 20260907, 20261126, 20261225,
        20270101, 20270118, 20270215, 20270326, 20270531, 20270618, 20270705, 20270906, 20271125, 20271224,
        20280117, 20280221, 20280414, 20280529, 20280619, 20280704, 20280904, 20281123, 20281225,
    ];

    private static readonly HashSet<int> EarlyCloses =
    [
        20221125, 20230703, 20231124, 20240703, 20241129, 20241224, 20250703, 20251128,
        20251224, 20261127, 20261224, 20271126, 20280703, 20281124,
    ];

    public static bool Supports(DateOnly from, DateOnly to) => from.Year >= 2022 && to.Year <= 2028 && from <= to;

    public static IReadOnlyList<EquitySession> Completed(DateOnly from, DateOnly to, DateTimeOffset now)
    {
        if (!Supports(from, to)) { throw new ArgumentOutOfRangeException(nameof(from)); }
        var sessions = new List<EquitySession>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            int key = date.Year * 10000 + date.Month * 100 + date.Day;
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || Holidays.Contains(key)) { continue; }
            var local = date.ToDateTime(new TimeOnly(EarlyCloses.Contains(key) ? 13 : 16, 0));
            DateTimeOffset close = TimeZoneInfo.ConvertTimeToUtc(local, Eastern);
            if (close <= now) { sessions.Add(new(date, close)); }
        }
        return sessions;
    }
}
