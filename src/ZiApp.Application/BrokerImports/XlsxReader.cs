using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace ZiApp.Application.BrokerImports;

/// <summary>
/// Reads the plain cell values of a small .xlsx workbook. Formulas, styles and dates are not interpreted:
/// a date stays the serial number Excel stores. Throws <see cref="InvalidDataException"/> for anything else.
/// </summary>
public static class XlsxReader
{
    // Broker exports are far below these limits. They stop a small archive from expanding into a huge one.
    public const int MaximumExpandedBytes = 32 * 1024 * 1024;
    private const int MaximumSheets = 20;

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static readonly XNamespace Terms = "http://purl.org/dc/terms/";

    /// <summary>Returns each worksheet as rows of values keyed by column letters, such as "A" or "AB".</summary>
    public static IReadOnlyList<IReadOnlyList<IReadOnlyDictionary<string, string>>> Read(Stream workbook) => Read(workbook, out _);

    /// <param name="created">When the workbook was created, if it says so. Saving it again in Excel keeps this time.</param>
    public static IReadOnlyList<IReadOnlyList<IReadOnlyDictionary<string, string>>> Read(Stream workbook, out DateTimeOffset? created)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        try
        {
            // Upload streams throw an unrelated error when the archive reader seeks before their start.
            using var file = new MemoryStream();
            workbook.CopyTo(file);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            int remaining = MaximumExpandedBytes;
            var sharedEntry = archive.GetEntry("xl/sharedStrings.xml");
            string[] shared = sharedEntry is null ? [] : Load(sharedEntry, ref remaining)
                .Elements(Main + "si").Select(Text).ToArray();
            var sheets = archive.Entries
                .Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)
                    && entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
                .OrderBy(entry => entry.FullName, StringComparer.Ordinal).ToArray();
            if (sheets.Length is 0 or > MaximumSheets)
            {
                throw new InvalidDataException("The workbook has no worksheets, or too many.");
            }

            var result = new List<IReadOnlyList<IReadOnlyDictionary<string, string>>>();
            foreach (var sheet in sheets)
            {
                result.Add(Load(sheet, ref remaining).Descendants(Main + "row").Select(row => Row(row, shared)).ToList());
            }

            created = archive.GetEntry("docProps/core.xml") is { } properties ? Created(properties, ref remaining) : null;
            return result;
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("The workbook contains invalid XML.", exception);
        }
    }

    // Only a note about the file, so a broken one does not stop an import.
    private static DateTimeOffset? Created(ZipArchiveEntry properties, ref int remaining)
    {
        try
        {
            return DateTimeOffset.TryParse(Load(properties, ref remaining).Element(Terms + "created")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> Row(XElement row, string[] shared)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cell in row.Elements(Main + "c"))
        {
            string column = new((cell.Attribute("r")?.Value ?? "").TakeWhile(char.IsAsciiLetterUpper).ToArray());
            string? value = (string?)cell.Attribute("t") switch
            {
                "s" => Shared(cell.Element(Main + "v")?.Value, shared),
                "inlineStr" => cell.Element(Main + "is") is { } inline ? Text(inline) : null,
                _ => cell.Element(Main + "v")?.Value,
            };
            if (value is not null && (column.Length == 0 || !values.TryAdd(column, value)))
            {
                throw new InvalidDataException("A worksheet cell has no usable address.");
            }
        }

        return values;
    }

    private static string? Shared(string? index, string[] shared) => index is null ? null
        : int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out int position)
            && position < shared.Length ? shared[position]
            : throw new InvalidDataException("A worksheet cell refers to missing text.");

    // Rich text is split into runs. Phonetic hints (rPh) are not part of the visible value.
    private static string Text(XElement item) => string.Concat(item.Descendants(Main + "t")
        .Where(text => text.Parent!.Name != Main + "rPh").Select(text => text.Value));

    private static XElement Load(ZipArchiveEntry entry, ref int remaining)
    {
        using var source = entry.Open();
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = source.Read(chunk)) > 0)
        {
            // Count the real bytes. The size written in the archive can be wrong on purpose.
            remaining -= read;
            if (remaining < 0) { throw new InvalidDataException("The workbook is too large."); }
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var reader = XmlReader.Create(buffer, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        return XElement.Load(reader);
    }
}
