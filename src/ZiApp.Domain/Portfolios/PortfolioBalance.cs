namespace ZiApp.Domain.Portfolios;

/// <summary>What the owner saw at the broker on one day: the whole account and the S&amp;P 500.</summary>
public sealed class PortfolioBalance
{
    public required Guid PortfolioId { get; init; }
    public required DateOnly Date { get; init; }

    /// <summary>Cash and securities together.</summary>
    public required decimal BalanceUsd { get; set; }

    /// <summary>The level of the price index, which has no dividends.</summary>
    public required decimal IndexLevel { get; set; }
}