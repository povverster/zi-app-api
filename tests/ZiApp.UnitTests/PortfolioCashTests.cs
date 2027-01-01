using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.UnitTests;

public sealed class PortfolioCashTests
{
    private const string Opening = "2025-02-03T21:00:00Z";
    private const string Later = "2025-02-04T21:00:00Z";

    [Theory]
    [InlineData("0", Later)]
    [InlineData("-1", Later)]
    [InlineData("1.1234567890123", Later)]
    [InlineData("1", Opening)]
    [InlineData("1", "2025-02-04T16:00:00")]
    public void RejectsInvalidMovementAmountOrInstant(string amount, string at)
    {
        var input = new CashStatementInput(0, Opening, "0", null, null, [new(CashMovementKind.Deposit, amount, at)]);
        Assert.Null(CashStatementBuilder.Build(Guid.CreateVersion7(), input));
    }

    [Fact]
    public void RequiresNonnegativeOpeningAndIndependentCoverageFromAnchor()
    {
        var id = Guid.CreateVersion7();
        var basis = new CashStatementInput(0, Opening, "0", null, Opening, []);
        Assert.NotNull(CashStatementBuilder.Build(id, basis));
        Assert.Null(CashStatementBuilder.Build(id, basis with { OpeningUsd = "-1" }));
        Assert.Null(CashStatementBuilder.Build(id, basis with { OpeningAt = Later }));
        Assert.Null(CashStatementBuilder.Build(id, basis with { ExpectedRevision = null }));
        Assert.Null(CashStatementBuilder.Build(id, basis with { Movements = [new(CashMovementKind.Withdrawal, "1", Later, id)] }));
        Assert.Null(CashStatementBuilder.Build(id, basis with { Movements = [new((CashMovementKind)0, "1", Later)] }));
        var result = CashStatementBuilder.Build(id, basis with
        {
            Movements = [new(CashMovementKind.NetDividend, "0.000000000001", Later, id)]
        });
        Assert.Equal(0.000000000001m, Assert.Single(result!.Movements).AmountUsd);
    }

    [Theory]
    [InlineData(CashMovementKind.Deposit, "98", "2", null, true)]
    [InlineData(CashMovementKind.Deposit, "98", "2", "1 2", true)]
    [InlineData(CashMovementKind.NetDividend, "-5", "-1", "1 2", true)]
    [InlineData(CashMovementKind.NetDividend, "3", "-3", "1 2", true)]
    [InlineData(CashMovementKind.Fee, "3", null, null, true)]
    // Only an imported dividend can be negative.
    [InlineData(CashMovementKind.NetDividend, "-5", null, null, false)]
    [InlineData(CashMovementKind.NetDividend, "3", "-3", null, false)]
    [InlineData(CashMovementKind.Deposit, "-5", null, "1", false)]
    [InlineData(CashMovementKind.Deposit, "5", "-1", "1", false)]
    [InlineData(CashMovementKind.NetDividend, "-0", null, "1", false)]
    [InlineData(CashMovementKind.NetDividend, "--5", null, "1", false)]
    [InlineData(CashMovementKind.Fee, "3", "1", null, false)]
    [InlineData(CashMovementKind.Withdrawal, "3", "1", null, false)]
    [InlineData(CashMovementKind.Deposit, "3", null, " ", false)]
    public void DeductedAmountsAndSignsFollowTheKind(CashMovementKind kind, string amount, string? deducted, string? numbers, bool valid)
    {
        var input = new CashStatementInput(0, Opening, "0", null, null, [new(kind, amount, Later, null, deducted, numbers)]);
        var movement = CashStatementBuilder.Build(Guid.CreateVersion7(), input)?.Movements[0];

        Assert.Equal(valid, movement is not null);
        if (movement is null) { return; }
        Assert.Equal((amount, deducted ?? "0", numbers), (movement.AmountUsd.ToString(System.Globalization.CultureInfo.InvariantCulture),
            movement.DeductedUsd.ToString(System.Globalization.CultureInfo.InvariantCulture), movement.BrokerOperationIds));
    }
}
