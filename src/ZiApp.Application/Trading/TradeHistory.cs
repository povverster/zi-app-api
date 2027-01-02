using ZiApp.Application.Ledger;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Trading;

public enum TradeSort { Date, Symbol, Side, Quantity, Price, Amount, Fee, Rate }

/// <summary>Sorting and filters cover all pages.</summary>
public sealed record TradeQuery
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public bool IncludeSuperseded { get; init; }
    public TradeSort Sort { get; init; }
    public bool Descending { get; init; }
    public Guid? InstrumentId { get; init; }
    public TradeSide? Side { get; init; }

    /// <summary>The first day, as the broker's calendar date.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day, as the broker's calendar date.</summary>
    public DateOnly? To { get; init; }

    public bool IsValid => TradingValidation.IsPageValid(Page, PageSize) && Enum.IsDefined(Sort)
        && (Side is not { } side || Enum.IsDefined(side)) && !(From > To);
}

/// <summary>A trade with everything that a history row shows.</summary>
public sealed record TradeListItem : TradeDetails
{
    public TradeListItem(InvestmentTransaction trade, string symbol, decimal? rate) : base(From(trade))
    {
        Symbol = symbol;
        AmountUsd = Amount(trade);
        RateToUah = rate is { } known ? LedgerDecimal.Format(known) : null;
    }

    public string Symbol { get; }

    /// <summary>Quantity times price in whole cents, without the fee. Null only when it is too large to calculate.</summary>
    public string? AmountUsd { get; }

    /// <summary>The attached NBU rate. Null while the trade has none.</summary>
    public string? RateToUah { get; }

    private static string? Amount(InvestmentTransaction trade)
    {
        try { return LedgerDecimal.Format(Math.Round(trade.Quantity * trade.UnitPriceUsd, 2, MidpointRounding.AwayFromZero)); }
        catch (OverflowException) { return null; }
    }
}

public sealed record TradeAsset(Guid Id, string Symbol);

/// <param name="Periods">The calendar years, quarters and months of all trades in the list before it is filtered, newest first.</param>
/// <param name="Assets">The assets of all trades in the list before it is filtered.</param>
public sealed record TradeHistory(IReadOnlyList<TradeListItem> Items, int Page, int PageSize, int TotalCount,
    IReadOnlyList<DayPeriod> Periods, IReadOnlyList<TradeAsset> Assets);
