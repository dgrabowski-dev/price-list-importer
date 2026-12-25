using System.Globalization;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PriceListImporter.Reading;

/// <summary>
/// Reads one worksheet row by row with the Open XML SDK's streaming reader, so a large sheet is never loaded whole.
/// Cells are placed by their reference ("C7"), because XLSX files leave empty cells out.
/// </summary>
/// <remarks>
/// An XLSX file is a zip, so a small upload can expand enormously (a "zip bomb"). Three limits stop that: the sizes the zip
/// declares are checked before anything is read; shared strings and cells are counted against the same budget while reading, in
/// case those declarations lie; and a cell reference past column XFD, which would otherwise make the reader pad millions of empty
/// cells, is refused.
/// </remarks>
internal static class XlsxSource
{
    private const int UncompressedFactor = 10;

    public static (IReadOnlyList<RawRow> Rows, string SheetName) Read(MemoryStream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        // A damaged or fake workbook surfaces from the zip, packaging or XML layers in many forms; callers get one.
        try
        {
            return ReadWorkbook(stream, options, cancellationToken);
        }
        catch (Exception e) when (e is System.Xml.XmlException or OpenXmlPackageException || (e is InvalidDataException && !IsOwn(e)))
        {
            throw new InvalidDataException("The file is not a valid XLSX workbook, or it is damaged: " + e.Message, e);
        }
    }

    /// <summary>Thrown here with a message of our own (no workbook, a cell beyond XFD), as opposed to by the zip or packaging code.</summary>
    private static bool IsOwn(Exception e) => e.TargetSite?.DeclaringType?.Assembly == typeof(XlsxSource).Assembly;

    private static (IReadOnlyList<RawRow> Rows, string SheetName) ReadWorkbook(MemoryStream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        var budget = new Budget(options.MaxBytes * UncompressedFactor);
        CheckDeclaredSize(stream, budget);

        using var document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbook = document.WorkbookPart ?? throw new InvalidDataException("The file has no workbook.");
        var sheets = workbook.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];
        var sheetName = options.SheetName;

        var sheet = sheetName is null
            ? sheets.FirstOrDefault(s => s.State is null || s.State.Value == SheetStateValues.Visible)
            : sheets.FirstOrDefault(s => string.Equals(s.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"There is no sheet called '{sheetName}'. Sheets: {string.Join(", ", sheets.Select(s => s.Name?.Value))}.", nameof(options));

        if (sheet?.Id?.Value is not { } id)
        {
            return ([], string.Empty);
        }

        var shared = workbook.SharedStringTablePart is { } sharedPart ? ReadSharedStrings(sharedPart, budget, cancellationToken) : [];
        var part = (WorksheetPart)workbook.GetPartById(id);
        var rows = new List<RawRow>();

        using var reader = OpenXmlReader.Create(part);
        var nextRow = 1;
        while (reader.Read())
        {
            if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
            {
                continue;
            }

            if (rows.Count == options.MaxRows)
            {
                throw new PriceListTooLargeException(nameof(ImportOptions.MaxRows), options.MaxRows, string.Create(CultureInfo.InvariantCulture, $"The sheet has more than {options.MaxRows:N0} rows (ImportOptions.MaxRows)."));
            }

            cancellationToken.ThrowIfCancellationRequested(); // per row: a row can hold 16,384 cells, so every 4,096 rows was too coarse

            var row = (Row)reader.LoadCurrentElement()!;
            var number = (int?)row.RowIndex?.Value ?? nextRow;
            nextRow = number + 1;

            var cells = new List<Cell>();
            var nextColumn = 0;
            foreach (var cell in row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>())
            {
                var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : nextColumn;
                if (column is < 0 or > ImportOptions.MaxColumnIndex)
                {
                    throw new InvalidDataException($"Cell {cell.CellReference?.Value} on row {number} is beyond column XFD, Excel's last column.");
                }

                nextColumn = column + 1;
                budget.Spend(column + 1 - cells.Count); // the cell and the empty ones padded before it
                while (cells.Count < column)
                {
                    cells.Add(Cell.Empty);
                }

                var value = ValueOf(cell, shared);
                budget.Spend(value.Text.Length);
                cells.Add(value);
            }

            rows.Add(new RawRow(number, cells));
        }

        return (rows, sheet.Name?.Value ?? string.Empty);
    }

    internal static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference)
        {
            if (!char.IsAsciiLetter(c))
            {
                break;
            }

            if (index > ImportOptions.MaxColumnIndex)
            {
                return int.MaxValue; // stop before "ZZZZZZZZ…" overflows
            }

            index = (index * 26) + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        return index - 1;
    }

    /// <summary>Refuses a zip whose entries say they expand past the budget, before decompressing any of them.</summary>
    private static void CheckDeclaredSize(MemoryStream stream, Budget budget)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            budget.Spend(zip.Entries.Sum(e => e.Length));
        }
        finally
        {
            stream.Position = 0;
        }
    }

    /// <summary>Streams the shared-string table, counting its text against the budget, rather than loading the whole part.</summary>
    private static string[] ReadSharedStrings(SharedStringTablePart part, Budget budget, CancellationToken cancellationToken)
    {
        var strings = new List<string>();
        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            if (reader.ElementType != typeof(SharedStringItem) || !reader.IsStartElement)
            {
                continue;
            }

            if (strings.Count % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var text = reader.LoadCurrentElement()!.InnerText;
            budget.Spend(text.Length);
            strings.Add(text);
        }

        return [.. strings];
    }

    private static Cell ValueOf(DocumentFormat.OpenXml.Spreadsheet.Cell cell, string[] shared)
    {
        var raw = cell.CellValue?.Text ?? string.Empty;
        var type = cell.DataType?.Value;

        if (type == CellValues.SharedString)
        {
            return int.TryParse(raw, out var index) && index >= 0 && index < shared.Length ? new Cell(shared[index]) : Cell.Empty;
        }

        if (type == CellValues.InlineString)
        {
            return new Cell(cell.InlineString?.InnerText ?? string.Empty);
        }

        if (type == CellValues.String || type == CellValues.Boolean || type == CellValues.Error)
        {
            return new Cell(raw);
        }

        return new Cell(raw, IsNumber: raw.Length > 0); // numbers (and dates, which these columns should not hold)
    }

    /// <summary>How much uncompressed content (characters and cells) may still be read.</summary>
    private sealed class Budget(long limit)
    {
        private long used;

        public void Spend(long amount)
        {
            used += amount;
            if (used > limit)
            {
                throw new PriceListTooLargeException(nameof(ImportOptions.MaxBytes), limit, string.Create(CultureInfo.InvariantCulture,
                    $"The XLSX file expands to more than {limit:N0} bytes when uncompressed (10 × ImportOptions.MaxBytes). It may be a zip bomb."));
            }
        }
    }
}
