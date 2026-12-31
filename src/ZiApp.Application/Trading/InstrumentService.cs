using System.Diagnostics.CodeAnalysis;

using ZiApp.Application.Security;
using ZiApp.Domain.Instruments;

namespace ZiApp.Application.Trading;

public sealed class InstrumentService(ICurrentAccount currentAccount, ITradingRepository repository)
{
    public async Task<TradingResult<TradingPage<InstrumentDetails>>> ListAsync(
        string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, TradingError.AccountUnavailable);
        }

        if (!TradingValidation.IsPageValid(page, pageSize)
            || search is not null && (search.Length > 100 || search.Contains('\0', StringComparison.Ordinal)))
        {
            return new(null, TradingError.InvalidInput);
        }

        return new(await repository.ListInstrumentsAsync(search?.Trim(), page, pageSize, cancellationToken));
    }

    public async Task<TradingResult<InstrumentDetails>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, TradingError.AccountUnavailable);
        }

        Instrument? instrument = await repository.FindInstrumentAsync(id, cancellationToken);
        return instrument is null ? new(null, TradingError.NotFound) : new(InstrumentDetails.From(instrument));
    }

    // Called only through the SuperAdmin-authorized catalog endpoint.
    public async Task<TradingResult<InstrumentDetails>> CreateAsync(InstrumentInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, TradingError.AccountUnavailable);
        }

        if (Build(input) is not { } instrument)
        {
            return new(null, TradingError.InvalidInput);
        }

        return await repository.AddInstrumentsAsync([instrument], cancellationToken) is null
            ? new(InstrumentDetails.From(instrument)) : new(null, TradingError.Duplicate);
    }

    // Called only through the SuperAdmin-authorized catalog endpoint.
    public async Task<TradingResult<InstrumentDetails>> UpdateAsync(
        Guid id, InstrumentInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, TradingError.AccountUnavailable);
        }

        return !IsValid(input) ? new(null, TradingError.InvalidInput) : await repository.UpdateInstrumentAsync(id,
            instrument => instrument.Update(input.Symbol, input.ExchangeCode, input.Name, input.Type, input.Isin), cancellationToken);
    }

    // Shared by single creation and the broker file import, so both apply the same rules.
    internal static Instrument? Build(InstrumentInput? input) => IsValid(input)
        ? new Instrument(Guid.CreateVersion7(), input.Symbol, input.ExchangeCode, input.Name, input.Type, "USD", input.Isin)
        : null;

    private static bool IsValid([NotNullWhen(true)] InstrumentInput? input) => input is not null
        && Instrument.NormalizeSymbol(input.Symbol) is not null
        && Instrument.NormalizeExchangeCode(input.ExchangeCode) is not null
        && Instrument.NormalizeName(input.Name) is not null
        && Enum.IsDefined(input.Type) && Instrument.IsIsinValid(input.Isin);
}