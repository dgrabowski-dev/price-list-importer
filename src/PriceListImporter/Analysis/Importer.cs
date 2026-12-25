using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

/// <summary>Reads a whole file's rows into an <see cref="ImportResult"/>.</summary>
internal static class Importer
{
    public static ImportResult Import(IReadOnlyList<RawRow> rows, ImportOptions options, string format, string? encoding, char? delimiter, string? sheet, CancellationToken cancellationToken)
    {
        var importer = RowImporter.Create(rows, options, format, encoding, delimiter, sheet);
        if (!importer.Succeeded)
        {
            return new ImportResult(importer.Source, importer.Columns, importer.MissingFields, [], [], [], 0);
        }

        var imported = new List<PriceRow>();
        var problems = new List<RowProblem>();
        var warnings = new List<RowProblem>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (importer.Process(rows[i]) is not { } entry)
            {
                continue;
            }

            if (entry.IsImported)
            {
                imported.Add(entry.Row);
                warnings.AddRange(entry.Warnings);
            }
            else
            {
                problems.Add(entry.Problem);
            }
        }

        return new ImportResult(importer.Source, importer.Columns, [], imported, problems, warnings, importer.SkippedRows);
    }
}

/// <summary>
/// Turns rows into prices, one row at a time, after choosing the columns from the first rows. <see cref="Importer"/> feeds it a
/// whole file; <see cref="StreamedPriceList"/> feeds it a stream, so the two give the same result.
/// </summary>
internal sealed class RowImporter
{
    private readonly ImportOptions options;
    private readonly int? headerIndex;
    private readonly RawRow? header;
    private readonly char decimalSeparator;
    private readonly int code;
    private readonly int price;
    private readonly int? description;
    private readonly int? packSize;
    private readonly int? barcode;
    private readonly int? vatRate;
    private readonly int? brand;
    private readonly string? columnCurrency;
    private readonly OtherColumnKeys? otherColumns;
    private readonly Dictionary<string, int> seen = new(StringComparer.OrdinalIgnoreCase);
    private int index;

    private RowImporter(ImportOptions options, SourceInfo source, ColumnDetector.Detection detection, RawRow? header, IReadOnlyList<Field> missing, IReadOnlyList<RawRow> firstRows)
    {
        this.options = options;
        Source = source;
        Columns = detection.Columns;
        MissingFields = missing;
        headerIndex = detection.HeaderIndex;
        this.header = header;
        decimalSeparator = detection.DecimalSeparator;
        if (missing.Count > 0)
        {
            return;
        }

        int? ColumnOf(Field field) => detection.Columns.FirstOrDefault(c => c.Field == field)?.Column;
        code = ColumnOf(Field.PartCode)!.Value;
        price = ColumnOf(Field.Price)!.Value;
        description = ColumnOf(Field.Description);
        packSize = ColumnOf(Field.PackSize);
        barcode = ColumnOf(Field.Barcode);
        vatRate = ColumnOf(Field.VatRate);
        brand = ColumnOf(Field.Brand);
        columnCurrency = header is null ? null : PriceParser.CurrencyIn(header[price].Text);
        otherColumns = options.IncludeOtherColumns ? new OtherColumnKeys(firstRows, header, detection.Columns) : null;
    }

    public SourceInfo Source { get; }

    public IReadOnlyList<ColumnMatch> Columns { get; }

    public IReadOnlyList<Field> MissingFields { get; }

    public bool Succeeded => MissingFields.Count == 0;

    /// <summary>Title rows above the header, blank rows, repeated headers and section headings, so far.</summary>
    public int SkippedRows { get; private set; }

    /// <summary>Chooses the columns from <paramref name="firstRows"/>: the whole file, or as much of a stream as detection looks at.</summary>
    public static RowImporter Create(IReadOnlyList<RawRow> firstRows, ImportOptions options, string format, string? encoding, char? delimiter, string? sheet)
    {
        var detection = ColumnDetector.Detect(firstRows, options);
        var header = detection.HeaderIndex is { } h ? firstRows[h] : null;
        var source = new SourceInfo(format, encoding, delimiter, sheet, header?.Number, detection.DecimalSeparator);
        var required = options.RequireDescription ? new[] { Field.PartCode, Field.Description, Field.Price } : [Field.PartCode, Field.Price];
        var missing = required.Where(f => detection.Columns.All(c => c.Field != f)).ToList();
        return new RowImporter(options, source, detection, header, missing, firstRows);
    }

    /// <summary>The next row of the file, in order from the first: its entry, or null for a row that is skipped.</summary>
    public PriceListEntry? Process(RawRow row)
    {
        var at = index++;
        if (at <= headerIndex)
        {
            SkippedRows += at < headerIndex ? 1 : 0; // title rows above the header; the header itself is not counted
            return null;
        }

        var codeText = row[code].Text.Trim();
        var priceCell = row[price];
        var descriptionText = description is { } d ? row[d].Text.Trim() : string.Empty;

        // Blank, a header repeated on each printed page, or a section heading such as "FIXINGS - SCREWS"
        // (one cell of text and no price, in whichever column the supplier put it).
        if (row.NonBlankCount == 0 || IsRepeatedHeader(row) || (priceCell.IsBlank && (codeText.Length == 0 || row.NonBlankCount == 1)))
        {
            SkippedRows++;
            return null;
        }

        var values = row.Cells.Select(c => c.Text).ToList();
        PriceListEntry Rejected(ProblemKind kind, string message) => new(row.Number, null, new RowProblem(row.Number, kind, message, values), null);

        if (codeText.Length == 0)
        {
            return Rejected(ProblemKind.MissingPartCode, $"Row {row.Number} has a price but no part code.");
        }

        if (priceCell.IsBlank)
        {
            return Rejected(ProblemKind.MissingPrice, $"Row {row.Number} ({codeText}) has no price.");
        }

        if (!PriceParser.TryParse(priceCell, decimalSeparator, out var value, out var currency))
        {
            return Rejected(ProblemKind.UnreadablePrice, $"Row {row.Number} ({codeText}): \"{priceCell.Text.Trim()}\" is not a price.");
        }

        if (value < 0)
        {
            return Rejected(ProblemKind.NegativePrice, string.Create(CultureInfo.InvariantCulture, $"Row {row.Number} ({codeText}) has a negative price, {value}."));
        }

        if (options.RequireDescription && descriptionText.Length == 0)
        {
            return Rejected(ProblemKind.MissingDescription, $"Row {row.Number} ({codeText}) has no description.");
        }

        if (seen.TryGetValue(codeText, out var firstRow))
        {
            return Rejected(ProblemKind.DuplicatePartCode, $"Row {row.Number}: part code {codeText} already appeared on row {firstRow}; the first was kept.");
        }

        seen[codeText] = row.Number;

        // Optional values never reject the row: an unreadable one is left null and reported as a warning.
        List<RowProblem>? warnings = null;
        void Warn(ProblemKind kind, string message) => (warnings ??= []).Add(new RowProblem(row.Number, kind, message, values));

        int? pack = null;
        if (packSize is { } p && !row[p].IsBlank && !OptionalValues.TryParsePackSize(row[p], out pack))
        {
            Warn(ProblemKind.UnreadablePackSize, $"Row {row.Number} ({codeText}): pack size \"{row[p].Text.Trim()}\" is not a whole number of units; it was left out.");
        }

        string? gtin = null;
        if (barcode is { } b && !row[b].IsBlank && !OptionalValues.TryParseBarcode(row[b], out gtin))
        {
            Warn(ProblemKind.InvalidBarcode, $"Row {row.Number} ({codeText}): barcode \"{row[b].Text.Trim()}\" is not a valid GTIN (wrong length or check digit); it was left out.");
        }

        decimal? vat = null;
        if (vatRate is { } v && !row[v].IsBlank && !OptionalValues.TryParseVatRate(row[v], out vat))
        {
            Warn(ProblemKind.UnreadableVatRate, $"Row {row.Number} ({codeText}): VAT rate \"{row[v].Text.Trim()}\" is not a percentage; it was left out.");
        }

        var priceRow = new PriceRow(row.Number, codeText, descriptionText, value, currency ?? columnCurrency ?? options.DefaultCurrency)
        {
            PackSize = pack,
            Barcode = gtin,
            VatRate = vat,
            Brand = brand is { } br && row[br].Text.Trim() is { Length: > 0 } brandText ? brandText : null,
        };

        // Off by default: a dictionary per row is the biggest cost here, so rows share one empty instance unless asked.
        return new PriceListEntry(row.Number, otherColumns is null ? priceRow : priceRow with { OtherColumns = otherColumns.ValuesOf(row) }, null, warnings);
    }

    private bool IsRepeatedHeader(RawRow row) =>
        header is not null
        && string.Equals(row[code].Text.Trim(), header[code].Text.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(row[price].Text.Trim(), header[price].Text.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// For every unmapped column, its key in <see cref="PriceRow.OtherColumns"/>: the header, or else the column letter. A stream
    /// can have rows wider than its first ones; their extra columns get keys when they first appear, the same keys a whole-file
    /// read gives them.
    /// </summary>
    private sealed class OtherColumnKeys
    {
        private readonly HashSet<int> mapped;
        private readonly RawRow? header;
        private readonly List<(int Column, string Key)> keys = [];
        private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        private int width;

        public OtherColumnKeys(IReadOnlyList<RawRow> rows, RawRow? header, IReadOnlyList<ColumnMatch> columns)
        {
            mapped = columns.Select(m => m.Column).ToHashSet();
            this.header = header;
            Extend(rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count));
        }

        public Dictionary<string, string> ValuesOf(RawRow row)
        {
            Extend(row.Cells.Count);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (column, key) in keys)
            {
                if (row[column].Text.Trim() is { Length: > 0 } text)
                {
                    values[key] = text;
                }
            }

            return values;
        }

        private void Extend(int newWidth)
        {
            for (; width < newWidth; width++)
            {
                if (mapped.Contains(width))
                {
                    continue;
                }

                var letter = ColumnMatch.ToLetter(width);
                var name = header?[width].Text.Trim() is { Length: > 0 } text ? text : letter;
                keys.Add((width, names.Add(name) ? name : $"{name} ({letter})")); // two columns with the same header stay apart
            }
        }
    }
}
