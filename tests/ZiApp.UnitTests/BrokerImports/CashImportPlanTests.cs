using System.Globalization;

using ZiApp.Application.BrokerImports;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.UnitTests.BrokerImports;

public sealed class CashImportPlanTests
{
    private static readonly DateTimeOffset Day = new(2025, 7, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Portfolio Portfolio = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Invented", "USD", Day);
    private static readonly Instrument Demo = new(Guid.CreateVersion7(), "DEMO", "Example", InstrumentType.Etf, "USD");

    [Fact]
    public void TheFirstStatementOpensWithZeroBeforeEverything()
    {
        var plan = Plan(null, [Buy(Day.AddDays(-1), 3m, 0.335m, fee: 0.5m)], Deposit("1", 0, 98m, 2m), Dividend("2", 1, 17m, 3m));

        Assert.Equal((Day.AddDays(-1).AddSeconds(-1), 0m, 1), (plan.Merged.OpeningAtUtc, plan.Merged.OpeningUsd, plan.Merged.Revision));
        Assert.Equal((Day.AddDays(1), Day.AddDays(1)), (plan.Merged.FlowsConfirmedThroughUtc, plan.Merged.DividendsConfirmedThroughUtc));
        Assert.Equal((2, 0, 0, true, false), (plan.Added.Count, plan.Updated.Count, plan.Unchanged, plan.CanImport, plan.CanReplace));
        Assert.Equal([(1, 98m, 2m, "1", null), (2, 17m, 3m, "2", Demo.Id)], plan.Merged.Movements.Select(item =>
            (item.Line, item.AmountUsd, item.DeductedUsd, item.BrokerOperationIds, item.InstrumentId)));
        // The broker charged 1.01 for the trade, not 1.005.
        Assert.Equal((113.49m, new DateOnly(2025, 6, 30)), plan.Balance(plan.Merged));
    }

    [Fact]
    public void TheSameFileChangesNothingAndNewRowsAreAdded()
    {
        var first = Plan(null, [], Deposit("1", 0, 98m, 2m)).Merged;
        var again = Plan(first, [], Deposit("1", 0, 98m, 2m));
        Assert.Equal((1, false, false), (again.Unchanged, again.CanImport, again.CanReplace));

        var next = Plan(first, [], Deposit("1", 0, 98m, 2m), Fee("2", 1, 3m));
        Assert.Equal((1, 1, true, 2), (next.Unchanged, next.Added.Count, next.CanImport, next.Merged.Revision));
        Assert.Equal((95m, null), next.Balance(next.Merged));
    }

    [Fact]
    public void ALaterOperationThatMovesNoMoneyStillExtendsTheCoverage()
    {
        var first = Plan(null, [], Deposit("1", 0, 98m, 2m)).Merged;
        var file = File(Deposit("1", 0, 98m, 2m)) with { LastOperationAtUtc = Day.AddDays(30) };
        var plan = new CashImportPlan(file, new(Portfolio, [Demo], [], first));

        Assert.Equal((true, 0, Day.AddDays(30)), (plan.CanImport, plan.Added.Count, plan.Merged.FlowsConfirmedThroughUtc));
    }

    [Theory]
    // Nothing happened after the deposit, and the file shows it through the day before the export.
    [InlineData("2025-08-05T10:15:30Z", "2025-08-04T23:59:59Z")]
    [InlineData("2025-08-05T00:00:00Z", "2025-08-04T23:59:59Z")]
    // On the day of the export a dividend can still arrive, also on the last day of a year.
    [InlineData("2025-12-31T10:15:30Z", "2025-12-30T23:59:59Z")]
    [InlineData("2026-01-01T00:00:01Z", "2025-12-31T23:59:59Z")]
    // The whole file is from one day, so only its last operation is certain.
    [InlineData("2025-07-01T18:00:00Z", "2025-07-01T10:00:00Z")]
    // The time in the file is wrong, or there is none.
    [InlineData("2025-06-30T12:00:00Z", "2025-07-01T10:00:00Z")]
    [InlineData(null, "2025-07-01T10:00:00Z")]
    public void AFileIsCompleteThroughTheDayBeforeItsExport(string? exported, string through)
    {
        var file = File(Deposit("1", 0, 98m, 2m)) with { ExportedAtUtc = exported is null ? null : Utc(exported) };
        var plan = new CashImportPlan(file, new(Portfolio, [Demo], [], null));

        Assert.Equal(Utc(through), plan.KnownThroughUtc);
        Assert.Equal((Utc(through), Utc(through)), (plan.Merged.FlowsConfirmedThroughUtc, plan.Merged.DividendsConfirmedThroughUtc));
        Assert.Equal((Utc(through), Utc(through)), (plan.Replacement.FlowsConfirmedThroughUtc, plan.Replacement.DividendsConfirmedThroughUtc));
    }

    [Fact]
    public void ANewerExportWithoutNewOperationsExtendsTheCoverageAndNothingMovesItBack()
    {
        var file = File(Deposit("1", 0, 98m, 2m));
        var first = Plan(null, [], Deposit("1", 0, 98m, 2m)).Merged;
        var newer = new CashImportPlan(file with { ExportedAtUtc = Day.AddDays(30) }, new(Portfolio, [Demo], [], first));
        Assert.Equal((true, 0, 1), (newer.CanImport, newer.Added.Count, newer.Unchanged));

        var older = new CashImportPlan(file with { ExportedAtUtc = Day.AddDays(10) }, new(Portfolio, [Demo], [], newer.Merged));
        Assert.Equal((false, newer.KnownThroughUtc), (older.CanImport, older.Merged.DividendsConfirmedThroughUtc));
    }

    [Fact]
    public void AFileThatEndsBeforeTheOpeningBalanceConfirmsNothing()
    {
        var saved = Typed(50m, Day.AddDays(5));
        var plan = Plan(saved, [], Deposit("1", 0, 98m, 2m));

        Assert.Null(plan.KnownThroughUtc);
        Assert.Equal((null, null, false), (plan.Merged.FlowsConfirmedThroughUtc, plan.Merged.DividendsConfirmedThroughUtc, plan.CanImport));
        Assert.Equal(Day, plan.Replacement.FlowsConfirmedThroughUtc);
    }

    [Fact]
    public void MovementsTypedByHandAreKeptOrGetTheirBrokerNumbers()
    {
        var saved = Typed(50m, Day.AddDays(-1), (CashMovementKind.Deposit, 98m, Day.AddHours(3)),
            (CashMovementKind.NetDividend, 17m, Day.AddDays(1)), (CashMovementKind.Withdrawal, 5m, Day.AddDays(2)));
        var plan = Plan(saved, [], Deposit("1", 0, 98m, 2m), Dividend("2", 1, 17m, 3m), Deposit("3", 0, 98m, 0m));

        Assert.Equal((2, 1, 1), (plan.Updated.Count, plan.Added.Count, plan.NotInFile.Count));
        Assert.Equal("3", plan.Added[0].BrokerOperationIds);
        Assert.Equal((50m, 4), (plan.Merged.OpeningUsd, plan.Merged.Movements.Count));
        Assert.Equal((258m, null), plan.Balance(plan.Merged));

        Assert.True(plan.CanReplace);
        Assert.Equal((0m, 3), (plan.Replacement.OpeningUsd, plan.Replacement.Movements.Count));
        Assert.Equal((213m, null), plan.Balance(plan.Replacement));
    }

    [Fact]
    public void ABrokerNumberFindsItsMovementAgainAfterTheDataChanged()
    {
        var first = Plan(null, [], Dividend("1 2", 0, 17m, 3m), Dividend("3", 0, 17m, 3m)).Merged;
        var plan = Plan(first, [], Dividend("3", 0, 20m, 0m), Dividend("1 2 4", 0, 17m, 3m));

        Assert.Equal([("1 2", "1 2 4"), ("3", "3")], plan.Updated.Select(match => (match.Current.BrokerOperationIds!, match.File.BrokerOperationIds!))
            .Order());
        Assert.Equal((2, 37m), (plan.Merged.Movements.Count, plan.Balance(plan.Merged).CashUsd));
    }

    [Fact]
    public void TheSavedOpeningBalanceAlreadyContainsEarlierOperations()
    {
        var plan = Plan(Typed(500m, Day), [Buy(Day, 1m, 10m, 0m)], Deposit("1", 0, 98m, 2m), Deposit("2", 1, 10m, 0m));

        Assert.Equal((1, 1, true), (plan.BeforeOpening, plan.Added.Count, plan.CanReplace));
        Assert.Equal(510m, plan.Balance(plan.Merged).CashUsd);
        Assert.Equal(98m, plan.Balance(plan.Replacement).CashUsd);
    }

    private static CashImportPlan Plan(PortfolioCashStatement? saved, InvestmentTransaction[] trades, params BrokerCashMovement[] rows) =>
        new(File(rows), new(Portfolio, [Demo], trades, saved));

    private static PortfolioCashStatement Typed(
        decimal openingUsd, DateTimeOffset openingAt, params (CashMovementKind Kind, decimal Amount, DateTimeOffset At)[] movements)
    {
        var statement = new PortfolioCashStatement { PortfolioId = Portfolio.Id, Revision = 1, OpeningAtUtc = openingAt, OpeningUsd = openingUsd };
        statement.Movements.AddRange(movements.Select((item, index) => new PortfolioCashMovement
        {
            StatementId = statement.Id, Line = index + 1, Kind = item.Kind, AmountUsd = item.Amount,
            EffectiveAtOriginal = "typed", EffectiveAtUtc = item.At,
        }));
        return statement;
    }

    private static DateTimeOffset Utc(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);

    private static Freedom24Cash File(params BrokerCashMovement[] rows) => new(rows, rows.Max(item => item.AtUtc), 0m, [], []);

    private static BrokerCashMovement Deposit(string numbers, int day, decimal amount, decimal fee) =>
        new(CashMovementKind.Deposit, null, Day.AddDays(day), amount, fee, numbers);

    private static BrokerCashMovement Dividend(string numbers, int day, decimal amount, decimal tax) =>
        new(CashMovementKind.NetDividend, "DEMO", Day.AddDays(day), amount, tax, numbers);

    private static BrokerCashMovement Fee(string numbers, int day, decimal amount) =>
        new(CashMovementKind.Fee, null, Day.AddDays(day), amount, 0m, numbers);

    private static InvestmentTransaction Buy(DateTimeOffset at, decimal quantity, decimal price, decimal fee) =>
        new(Guid.CreateVersion7(), Portfolio.Id, Demo.Id, null, TradeSide.Buy, at, quantity, price, fee);
}