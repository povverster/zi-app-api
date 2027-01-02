using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ZiApp.UnitTests.BrokerImports;

/// <summary>Builds small invented workbooks. Never copy rows from a real broker export into a test.</summary>
public static class TestWorkbook
{
    public static readonly string[] TradeHeader = ["Number", "Date", "Settlement", "Ticker", "Direction", "Quantity",
        "Price", "Amount", "Currency", "Profit", "Fee", "Commission currency"];
    public static readonly string[] CashHeader = ["Operation №", "Date", "Direction", "Comment", "Amount", "Currency"];

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static byte[] Trades(params string[] tickers) => Create([TradeHeader, .. tickers.Select((ticker, index) =>
        new[] { $"{9000 + index}", "45000.5", "45001", ticker, " Buy ", "2", "10.5", "21", "USD", "0", "1.02", "USD" })]);

    /// <summary>One row as the broker writes it. <paramref name="time"/> is the file's own time, without a zone.</summary>
    public static string[] Trade(string number, DateTime time, string ticker, string side, decimal quantity, decimal price,
        decimal fee = 1m, DateTime? settlement = null) =>
        [number, Serial(time), settlement is null ? "" : Serial(settlement.Value), ticker, $" {side} ", Text(quantity), Text(price),
            Text(quantity * price), "USD", "0", Text(fee), "USD"];

    public static byte[] TradeRows(params string[][] rows) => Create([TradeHeader, .. rows]);

    /// <summary>One row of the "cash flow" file as the broker writes it.</summary>
    public static string[] Cash(string number, DateTime time, string direction, decimal amount, string comment = "", string currency = "USD") =>
        [number, Serial(time), $" {direction} ", comment, Text(amount), currency];

    public static byte[] CashRows(params string[][] rows) => Create([CashHeader, .. rows]);

    private static string Serial(DateTime time) => time.ToOADate().ToString("R", CultureInfo.InvariantCulture);

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static byte[] CashFlow(params string[] comments) => Create([CashHeader, .. comments.Select((comment, index) =>
        new[] { $"{8000 + index}", "45000.5", "Dividends", comment, "1.5", "USD" })]);

    public static byte[] Create(params string[][] rows)
    {
        var texts = rows.SelectMany(row => row).Distinct().ToList();
        return Zip(
            ("xl/sharedStrings.xml", new XElement(Main + "sst", texts.Select(text =>
                new XElement(Main + "si", new XElement(Main + "t", text)))).ToString()),
            ("xl/worksheets/sheet1.xml", new XElement(Main + "worksheet", new XElement(Main + "sheetData",
                rows.Select((row, index) => new XElement(Main + "row", new XAttribute("r", index + 1),
                    row.Select((text, column) => new XElement(Main + "c",
                        new XAttribute("r", $"{(char)('A' + column)}{index + 1}"), new XAttribute("t", "s"),
                        new XElement(Main + "v", texts.IndexOf(text)))))))).ToString()));
    }

    /// <summary>The same workbook with the time the broker created it.</summary>
    public static byte[] ExportedAt(byte[] workbook, string created)
    {
        using var stream = new MemoryStream();
        stream.Write(workbook);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var target = archive.CreateEntry("docProps/core.xml").Open();
            target.Write(Encoding.UTF8.GetBytes("<p:coreProperties xmlns:p=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" "
                + $"xmlns:dcterms=\"http://purl.org/dc/terms/\"><dcterms:created>{created}</dcterms:created></p:coreProperties>"));
        }

        return stream.ToArray();
    }

    public static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var target = archive.CreateEntry(name).Open();
                target.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return stream.ToArray();
    }
}
