using System.Text.RegularExpressions;

using ZiApp.Domain.Common;

namespace ZiApp.Domain.Instruments;

public enum InstrumentType
{
    Stock = 1,
    Etf = 2,
}

public sealed partial class Instrument
{
    private const int MaximumNameLength = 300;

    private Instrument()
    {
    }

    public Instrument(
        Guid id,
        string symbol,
        string exchangeCode,
        string name,
        InstrumentType type,
        string currencyCode,
        string? isin = null)
    {
        Id = DomainGuard.RequiredId(id, nameof(id));
        CurrencyCode = NormalizeCurrencyCode(currencyCode);
        Update(symbol, exchangeCode, name, type, isin);
    }

    public Guid Id { get; private set; }

    public string Symbol { get; private set; } = null!;

    public string ExchangeCode { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public InstrumentType Type { get; private set; }

    public string CurrencyCode { get; private set; } = null!;

    public string? Isin { get; private set; }

    /// <summary>Corrects the catalog details. The ID, the currency and every linked record stay the same.</summary>
    public void Update(string symbol, string exchangeCode, string name, InstrumentType type, string? isin)
    {
        // Check everything first, so a rejected change leaves the asset as it was.
        string newSymbol = NormalizeSymbol(symbol) ?? throw new ArgumentException("Symbol is not valid.", nameof(symbol));
        string newExchangeCode = NormalizeExchangeCode(exchangeCode)
            ?? throw new ArgumentException("Exchange code is not valid.", nameof(exchangeCode));
        string newName = NormalizeName(name) ?? throw new ArgumentException("Name is not valid.", nameof(name));
        InstrumentType newType = DomainGuard.DefinedEnum(type, nameof(type));
        if (!IsIsinValid(isin)) { throw new ArgumentException("ISIN is not valid.", nameof(isin)); }

        Symbol = newSymbol;
        ExchangeCode = newExchangeCode;
        Name = newName;
        Type = newType;
        Isin = string.IsNullOrWhiteSpace(isin) ? null : isin.Trim().ToUpperInvariant();
    }

    /// <summary>Returns the stored form, such as BRK.B, or null when the text is not a symbol.</summary>
    public static string? NormalizeSymbol(string? value) => Accept(SymbolPattern(), value?.Trim())?.ToUpperInvariant();

    /// <summary>Returns the stored form, such as NASDAQ, or null when the text is not an exchange code.</summary>
    public static string? NormalizeExchangeCode(string? value) => Accept(ExchangeCodePattern(), value?.Trim())?.ToUpperInvariant();

    /// <summary>
    /// Returns the name with single spaces, or null when it is empty, too long or has characters outside
    /// Latin text. Similar Cyrillic letters would look right but never match a search.
    /// </summary>
    public static string? NormalizeName(string? value)
    {
        string? name = value is null ? null : WhitespacePattern().Replace(value, " ").Trim();
        return name?.Length > MaximumNameLength ? null : Accept(NamePattern(), name);
    }

    /// <summary>An empty ISIN is valid because it is optional. Otherwise the check digit must match.</summary>
    public static bool IsIsinValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) { return true; }
        if (Accept(IsinPattern(), value.Trim())?.ToUpperInvariant() is not { } isin) { return false; }

        // Letters count as two digits, A = 10 to Z = 35. Then every second digit from the right is doubled.
        string digits = string.Concat(isin.Select(item => char.IsAsciiDigit(item) ? item - '0' : item - 'A' + 10));
        int sum = 0;
        for (int index = 0; index < digits.Length; index++)
        {
            int digit = digits[^(index + 1)] - '0';
            int weighted = index % 2 == 0 ? digit : digit * 2;
            sum += weighted > 9 ? weighted - 9 : weighted;
        }

        return sum % 10 == 0;
    }

    private static string? Accept(Regex pattern, string? value) => value is not null && pattern.IsMatch(value) ? value : null;

    private static string NormalizeCurrencyCode(string value)
    {
        string currencyCode = DomainGuard.RequiredText(value, 3, nameof(value)).ToUpperInvariant();
        if (currencyCode.Length != 3)
        {
            throw new ArgumentException("Currency code must contain exactly three characters.", nameof(value));
        }

        return currencyCode;
    }

    [GeneratedRegex(@"\A(?=.{1,32}\z)[A-Za-z0-9]+(?:[.\-][A-Za-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9]{2,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExchangeCodePattern();

    // Printable ASCII, accented Latin letters, and the ®, –, ’ and ™ signs, with at least one plain letter.
    [GeneratedRegex(@"\A(?=.*[A-Za-z])[ -~\u00AE\u00C0-\u024F\u2013\u2019\u2122]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\A[A-Za-z]{2}[A-Za-z0-9]{9}[0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsinPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
