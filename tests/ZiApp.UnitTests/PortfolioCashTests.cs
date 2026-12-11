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
}
