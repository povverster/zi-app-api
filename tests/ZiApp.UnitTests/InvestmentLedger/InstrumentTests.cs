using ZiApp.Domain.Instruments;

namespace ZiApp.UnitTests.InvestmentLedger;

public sealed class InstrumentTests
{
    [Theory]
    [InlineData(" brk.b ", "BRK.B")]
    [InlineData("BF-B", "BF-B")]
    [InlineData("3M", "3M")]
    [InlineData("", null)]
    [InlineData("VO O", null)]
    [InlineData("VOO.", null)]
    [InlineData("-VOO", null)]
    [InlineData("A..B", null)]
    [InlineData("$VOO", null)]
    [InlineData("EUR/USD", null)]
    [InlineData("V\u041E\u041E", null)] // Cyrillic letters that look like VOO.
    [InlineData("VOO\n", "VOO")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ1234567", null)]
    public void SymbolsUseOneFormAndRejectOtherCharacters(string value, string? expected) =>
        Assert.Equal(expected, Instrument.NormalizeSymbol(value));

    [Theory]
    [InlineData(" nasdaq ", "NASDAQ")]
    [InlineData("XNYS", "XNYS")]
    [InlineData("N", null)]
    [InlineData("NYSE ARCA", null)]
    [InlineData("NYSE-ARCA", null)]
    [InlineData("\u0410RCA", null)]
    public void ExchangeCodesUseOneFormAndRejectOtherCharacters(string value, string? expected) =>
        Assert.Equal(expected, Instrument.NormalizeExchangeCode(value));

    [Theory]
    [InlineData("  Invented\u00A0 Total \t Fund  ", "Invented Total Fund")]
    [InlineData("AT&T Inc. (Class A)", "AT&T Inc. (Class A)")]
    [InlineData("L\u2019Or\u00E9al 20+ Year \u2013 Fund\u00AE", "L\u2019Or\u00E9al 20+ Year \u2013 Fund\u00AE")]
    [InlineData(" ", null)]
    [InlineData("123 - 456", null)]
    [InlineData("V\u0430nguard", null)] // A Cyrillic letter in a Latin word.
    [InlineData("Fund\u200B", null)]
    [InlineData("Fund\0", null)]
    [InlineData("Fund \uD83D\uDE80", null)]
    public void NamesKeepLatinTextWithSingleSpaces(string value, string? expected) =>
        Assert.Equal(expected, Instrument.NormalizeName(value));

    [Fact]
    public void NamesHaveALengthLimit()
    {
        Assert.NotNull(Instrument.NormalizeName(new string('x', 300)));
        Assert.Null(Instrument.NormalizeName(new string('x', 301)));
    }

    // Published ISINs, used only to check the standard's check digit.
    [Theory]
    [InlineData(null, true)]
    [InlineData(" ", true)]
    [InlineData("US0378331005", true)]
    [InlineData(" us0378331005 ", true)]
    [InlineData("AU0000XVGZA3", true)]
    [InlineData("GB0002634946", true)]
    [InlineData("US0378331006", false)]
    [InlineData("US0373831005", false)]
    [InlineData("US037833100", false)]
    [InlineData("120378331005", false)]
    [InlineData("US03783310#5", false)]
    public void IsinsNeedTheRightShapeAndCheckDigit(string? value, bool expected) =>
        Assert.Equal(expected, Instrument.IsIsinValid(value));

    [Fact]
    public void ARejectedUpdateChangesNothing()
    {
        var instrument = new Instrument(Guid.CreateVersion7(), "DEMO", "NYSE", "Demo", InstrumentType.Stock, "USD", "US0378331005");
        Assert.Throws<ArgumentException>(() => instrument.Update("OTHER", "ARCA", "Other", InstrumentType.Etf, "US0378331006"));
        Assert.Equal(("DEMO", "NYSE", "Demo", InstrumentType.Stock, "US0378331005"),
            (instrument.Symbol, instrument.ExchangeCode, instrument.Name, instrument.Type, instrument.Isin));

        instrument.Update(" new ", "arca", " New  name ", InstrumentType.Etf, " ");
        Assert.Equal(("NEW", "ARCA", "New name", InstrumentType.Etf, null, "USD"),
            (instrument.Symbol, instrument.ExchangeCode, instrument.Name, instrument.Type, instrument.Isin, instrument.CurrencyCode));
    }
}
