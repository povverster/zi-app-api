using System.Text;

using ZiApp.Application.BrokerImports;

namespace ZiApp.UnitTests.BrokerImports;

public sealed class Freedom24ExportTests
{
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void TradesListEachAssetOnceWithoutCurrencyExchanges()
    {
        var export = Read(TestWorkbook.Trades("DEMO.US", "EUR/USD", " aaa.us ", "DEMO.US", "BRK.B.US"));

        Assert.Equal([new("AAA", null), new("BRK.B", null), new("DEMO", null)], export.Assets);
        Assert.Empty(export.UnsupportedTickers);
    }

    [Fact]
    public void AssetsOutsideTheUsMarketAreReportedInsteadOfDropped()
    {
        var export = Read(TestWorkbook.Trades("DEMO.US", "FAKE.EU", "FAKE.EU", "NOSUFFIX", ".US"));

        Assert.Equal([new("DEMO", null)], export.Assets);
        Assert.Equal([".US", "FAKE.EU", "NOSUFFIX"], export.UnsupportedTickers);
    }

    [Theory]
    [InlineData("Dividends on security (Example 500 Index ETF (DEMO.US)), record date 2025-01-02. Per security 0.5 USD. ", "Example 500 Index ETF")]
    [InlineData("Dividends on paper ( Example & Sons (Class A) ( DEMO.US ) ), cut date 2025-01-02 00:00:00.", "Example & Sons (Class A)")]
    [InlineData("Дивіденди за папером (Example 500 Index ETF (DEMO.US)), дата 2025-01-02", "Example 500 Index ETF")]
    [InlineData("Corporate action tax on security ( DEMO.US ), record date 2025-01-02 . Tax rate 15 ", null)]
    [InlineData("(Trade 9001 buy DEMO.US ) Market: usa, security type: stocks, commission currency: USD.", null)]
    public void CashCommentsGiveTheTickerAndTheNameWhenPresent(string comment, string? name) =>
        Assert.Equal([new("DEMO", name)], Read(TestWorkbook.CashFlow(comment)).Assets);

    [Fact]
    public void DepositsAndFeesNameNoAssetsAndTheNewestNameWins()
    {
        var export = Read(TestWorkbook.CashFlow(
            "Deposit with a bank card",
            "Account deposit commission. Date 2025-01-02, amount for calculating the commission 100  Commission is 2 (2%) ",
            "Brokerage account N 0000000 BANKXX00XXX /XX000000000000000000",
            "Corporate action tax on security ( DEMO.US ), record date 2025-03-02",
            "Dividends on security (New Name ETF (DEMO.US)), record date 2025-03-02",
            "Dividends on security (Old Name ETF (DEMO.US)), record date 2024-03-02"));

        Assert.Equal([new("DEMO", "New Name ETF")], export.Assets);
        Assert.Empty(export.UnsupportedTickers);
    }

    [Fact]
    public void ColumnsAreFoundByTitle()
    {
        string[] header = ["Extra", .. TestWorkbook.TradeHeader.Reverse()];
        string[] row = ["", .. header.Skip(1).Select(title => title == "Ticker" ? "DEMO.US" : "1")];

        Assert.Equal([new("DEMO", null)], Read(TestWorkbook.Create(header, row)).Assets);
    }

    [Fact]
    public void OtherWorkbooksAndDamagedFilesAreNotAccepted()
    {
        byte[] valid = TestWorkbook.Trades("DEMO.US");
        byte[][] files =
        [
            [],
            Encoding.UTF8.GetBytes("Number,Date,Ticker"),
            valid[..(valid.Length / 2)],
            TestWorkbook.Zip(("readme.txt", "no worksheets")),
            TestWorkbook.Zip(("xl/worksheets/sheet1.xml", "<worksheet")),
            TestWorkbook.Zip(("xl/worksheets/sheet1.xml", $"<!DOCTYPE x [<!ENTITY e 'x'>]><worksheet xmlns='{Sheet}'/>")),
            TestWorkbook.Zip(("xl/worksheets/sheet1.xml",
                $"<worksheet xmlns='{Sheet}'><sheetData><row><c r='A1' t='s'><v>7</v></c></row></sheetData></worksheet>")),
            TestWorkbook.Create(["Date", "Deposit", "Fee", "Balance"], ["2025-01-02", "1", "0", "1"]),
            TestWorkbook.Create(TestWorkbook.TradeHeader[..^1]),
        ];

        Assert.All(files, file => Assert.Null(Freedom24Export.TryRead(new MemoryStream(file))));
    }

    [Fact]
    public void ASmallArchiveCannotExpandWithoutLimit()
    {
        byte[] bomb = TestWorkbook.Zip(("xl/worksheets/sheet1.xml", new string(' ', XlsxReader.MaximumExpandedBytes + 1)));

        Assert.True(bomb.Length < 100_000);
        Assert.Throws<InvalidDataException>(() => XlsxReader.Read(new MemoryStream(bomb)));
    }

    [Fact]
    public void ReaderSupportsInlineRichAndNumericCells()
    {
        byte[] file = TestWorkbook.Zip(
            ("xl/sharedStrings.xml", $"<sst xmlns='{Sheet}'><si><r><t>Rich </t></r><r><t>text</t></r><rPh><t>hint</t></rPh></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns='{Sheet}'><sheetData><row r='1'><c r='A1' t='s'><v>0</v></c>"
                + "<c r='B1' t='inlineStr'><is><t>Inline</t></is></c><c r='C1'/><c r='AB1'><v>45000.5</v></c></row></sheetData></worksheet>"));

        var row = Assert.Single(Assert.Single(XlsxReader.Read(new MemoryStream(file))));

        Assert.Equal(new Dictionary<string, string> { ["A"] = "Rich text", ["B"] = "Inline", ["AB"] = "45000.5" }, row);
    }

    private static Freedom24Export Read(byte[] file) =>
        Assert.IsType<Freedom24Export>(Freedom24Export.TryRead(new MemoryStream(file)));
}
