using System.Globalization;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PriceListImporter.Reading;

/// <summary>Reads a whole worksheet into memory, for <see cref="PriceListReader.Read"/>.</summary>
internal static class XlsxSource
{
    public static (IReadOnlyList<RawRow> Rows, string SheetName) Read(Stream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        using var reader = XlsxRowReader.Open(stream, options, cancellationToken);
        var rows = new List<RawRow>();
        while (reader.Next(cancellationToken) is { } row)
        {
            rows.Add(row);
        }

        return (rows, reader.SheetName);
    }
}

/// <summary>
/// Reads one worksheet row by row with the Open XML SDK's streaming reader, so a large sheet is never loaded whole.
/// Cells are placed by their reference ("C7"), because XLSX files leave empty cells out.
/// </summary>
/// <remarks>
/// An XLSX file is a zip, so a small upload can expand enormously (a "zip bomb"). Three limits stop that: the sizes the zip
/// declares are checked before anything is read; shared strings and cells are counted against the same budget while reading, in
/// case those declarations lie; and a cell reference past column XFD, which would otherwise make the reader pad millions of empty
/// cells, is refused. A damaged or fake workbook surfaces from the zip, packaging or XML layers in many forms; callers get one,
/// <see cref="InvalidDataException"/>.
/// </remarks>
internal sealed class XlsxRowReader : IDisposable
{
    private const int UncompressedFactor = 10;

    private readonly ImportOptions options;
    private readonly Budget budget;
    private SpreadsheetDocument? document;
    private OpenXmlReader? reader;
    private string[] shared = [];
    private int rowsRead;
    private int nextRow = 1;

    private XlsxRowReader(ImportOptions options)
    {
        this.options = options;
        budget = new Budget(options.MaxBytes * UncompressedFactor);
    }

    /// <summary>The worksheet being read; empty when the workbook has no visible sheet.</summary>
    public string SheetName { get; private set; } = string.Empty;

    /// <summary>Opens the workbook in a seekable stream positioned at its start. The stream is not disposed with the reader.</summary>
    public static XlsxRowReader Open(Stream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        var xlsx = new XlsxRowReader(options);
        try
        {
            Translated(() => xlsx.OpenWorkbook(stream, options, cancellationToken));
            return xlsx;
        }
        catch
        {
            xlsx.Dispose();
            throw;
        }
    }

    /// <summary>The next row, or null after the last.</summary>
    public RawRow? Next(CancellationToken cancellationToken) => reader is null ? null : Translated(() => ReadRow(cancellationToken));

    public void Dispose()
    {
        reader?.Dispose();
        document?.Dispose();
        reader = null;
        document = null;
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

    private static T Translated<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is System.Xml.XmlException or OpenXmlPackageException || (e is InvalidDataException && !IsOwn(e)))
        {
            throw new InvalidDataException("The file is not a valid XLSX workbook, or it is damaged: " + e.Message, e);
        }
    }

    private static void Translated(Action open) => Translated(() =>
    {
        open();
        return 0;
    });

    /// <summary>Thrown here with a message of our own (no workbook, a cell beyond XFD), as opposed to by the zip or packaging code.</summary>
    private static bool IsOwn(Exception e) => e.TargetSite?.DeclaringType?.Assembly == typeof(XlsxRowReader).Assembly;

    private void OpenWorkbook(Stream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        CheckDeclaredSize(stream);

        document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbook = document.WorkbookPart ?? throw new InvalidDataException("The file has no workbook.");
        var sheets = workbook.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];
        var sheetName = options.SheetName;

        var sheet = sheetName is null
            ? sheets.FirstOrDefault(s => s.State is null || s.State.Value == SheetStateValues.Visible)
            : sheets.FirstOrDefault(s => string.Equals(s.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"There is no sheet called '{sheetName}'. Sheets: {string.Join(", ", sheets.Select(s => s.Name?.Value))}.", nameof(options));

        if (sheet?.Id?.Value is not { } id)
        {
            return; // no rows
        }

        SheetName = sheet.Name?.Value ?? string.Empty;
        shared = workbook.SharedStringTablePart is { } sharedPart ? ReadSharedStrings(sharedPart, cancellationToken) : [];
        reader = OpenXmlReader.Create((WorksheetPart)workbook.GetPartById(id));
    }

    private RawRow? ReadRow(CancellationToken cancellationToken)
    {
        while (reader!.Read())
        {
            if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
            {
                continue;
            }

            if (rowsRead == options.MaxRows)
            {
                throw new PriceListTooLargeException(nameof(ImportOptions.MaxRows), options.MaxRows, string.Create(CultureInfo.InvariantCulture, $"The sheet has more than {options.MaxRows:N0} rows (ImportOptions.MaxRows)."));
            }

            cancellationToken.ThrowIfCancellationRequested(); // per row: a row can hold 16,384 cells
            rowsRead++;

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

            return new RawRow(number, cells);
        }

        return null;
    }

    /// <summary>Refuses a zip whose entries say they expand past the budget, before decompressing any of them.</summary>
    private void CheckDeclaredSize(Stream stream)
    {
        var start = stream.Position;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            budget.Spend(zip.Entries.Sum(e => e.Length));
        }
        finally
        {
            stream.Position = start;
        }
    }

    /// <summary>Streams the shared-string table, counting its text against the budget, rather than loading the whole part.</summary>
    private string[] ReadSharedStrings(SharedStringTablePart part, CancellationToken cancellationToken)
    {
        var strings = new List<string>();
        using var stringReader = OpenXmlReader.Create(part);
        while (stringReader.Read())
        {
            if (stringReader.ElementType != typeof(SharedStringItem) || !stringReader.IsStartElement)
            {
                continue;
            }

            if (strings.Count % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var text = stringReader.LoadCurrentElement()!.InnerText;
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
