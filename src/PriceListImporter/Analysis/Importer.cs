using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

internal static class Importer
{
    public static ImportResult Import(IReadOnlyList<RawRow> rows, ImportOptions options, string format, string? encoding, char? delimiter, string? sheet, CancellationToken cancellationToken)
    {
        var detection = ColumnDetector.Detect(rows, options);
        var source = new SourceInfo(format, encoding, delimiter, sheet, detection.HeaderIndex is { } h ? rows[h].Number : null, detection.DecimalSeparator);

        var required = options.RequireDescription ? new[] { Field.PartCode, Field.Description, Field.Price } : [Field.PartCode, Field.Price];
        var missing = required.Where(f => detection.Columns.All(c => c.Field != f)).ToList();
        if (missing.Count > 0)
        {
            return new ImportResult(source, detection.Columns, missing, [], [], [], 0);
        }

        int? ColumnOf(Field field) => detection.Columns.FirstOrDefault(c => c.Field == field)?.Column;
        var code = ColumnOf(Field.PartCode)!.Value;
        var price = ColumnOf(Field.Price)!.Value;
        var description = ColumnOf(Field.Description);
        var packSize = ColumnOf(Field.PackSize);
        var barcode = ColumnOf(Field.Barcode);
        var vatRate = ColumnOf(Field.VatRate);
        var brand = ColumnOf(Field.Brand);
        var header = detection.HeaderIndex is { } hi ? rows[hi] : null;
        var columnCurrency = header is null ? null : PriceParser.CurrencyIn(header[price].Text);
        var otherColumns = options.IncludeOtherColumns ? OtherColumnKeys(rows, header, detection.Columns) : null;

        var imported = new List<PriceRow>();
        var problems = new List<RowProblem>();
        var warnings = new List<RowProblem>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var start = detection.HeaderIndex + 1 ?? 0;
        skipped += detection.HeaderIndex ?? 0; // title rows above the header

        for (var i = start; i < rows.Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var row = rows[i];
            var codeText = row[code].Text.Trim();
            var priceCell = row[price];
            var descriptionText = description is { } d ? row[d].Text.Trim() : string.Empty;

            // Blank, a header repeated on each printed page, or a section heading such as "FIXINGS - SCREWS"
            // (one cell of text and no price, in whichever column the supplier put it).
            if (row.NonBlankCount == 0 || IsRepeatedHeader(row, header, code, price) || (priceCell.IsBlank && (codeText.Length == 0 || row.NonBlankCount == 1)))
            {
                skipped++;
                continue;
            }

            var values = row.Cells.Select(c => c.Text).ToList();
            RowProblem Problem(ProblemKind kind, string message) => new(row.Number, kind, message, values);

            if (codeText.Length == 0)
            {
                problems.Add(Problem(ProblemKind.MissingPartCode, $"Row {row.Number} has a price but no part code."));
                continue;
            }

            if (priceCell.IsBlank)
            {
                problems.Add(Problem(ProblemKind.MissingPrice, $"Row {row.Number} ({codeText}) has no price."));
                continue;
            }

            if (!PriceParser.TryParse(priceCell, detection.DecimalSeparator, out var value, out var currency))
            {
                problems.Add(Problem(ProblemKind.UnreadablePrice, $"Row {row.Number} ({codeText}): \"{priceCell.Text.Trim()}\" is not a price."));
                continue;
            }

            if (value < 0)
            {
                problems.Add(Problem(ProblemKind.NegativePrice, string.Create(CultureInfo.InvariantCulture, $"Row {row.Number} ({codeText}) has a negative price, {value}.")));
                continue;
            }

            if (options.RequireDescription && descriptionText.Length == 0)
            {
                problems.Add(Problem(ProblemKind.MissingDescription, $"Row {row.Number} ({codeText}) has no description."));
                continue;
            }

            if (seen.TryGetValue(codeText, out var firstRow))
            {
                problems.Add(Problem(ProblemKind.DuplicatePartCode, $"Row {row.Number}: part code {codeText} already appeared on row {firstRow}; the first was kept."));
                continue;
            }

            seen[codeText] = row.Number;

            // Optional values never reject the row: an unreadable one is left null and reported as a warning.
            int? pack = null;
            if (packSize is { } p && !row[p].IsBlank && !OptionalValues.TryParsePackSize(row[p], out pack))
            {
                warnings.Add(Problem(ProblemKind.UnreadablePackSize, $"Row {row.Number} ({codeText}): pack size \"{row[p].Text.Trim()}\" is not a whole number of units; it was left out."));
            }

            string? gtin = null;
            if (barcode is { } b && !row[b].IsBlank && !OptionalValues.TryParseBarcode(row[b], out gtin))
            {
                warnings.Add(Problem(ProblemKind.InvalidBarcode, $"Row {row.Number} ({codeText}): barcode \"{row[b].Text.Trim()}\" is not a valid GTIN (wrong length or check digit); it was left out."));
            }

            decimal? vat = null;
            if (vatRate is { } v && !row[v].IsBlank && !OptionalValues.TryParseVatRate(row[v], out vat))
            {
                warnings.Add(Problem(ProblemKind.UnreadableVatRate, $"Row {row.Number} ({codeText}): VAT rate \"{row[v].Text.Trim()}\" is not a percentage; it was left out."));
            }

            var priceRow = new PriceRow(row.Number, codeText, descriptionText, value, currency ?? columnCurrency ?? options.DefaultCurrency)
            {
                PackSize = pack,
                Barcode = gtin,
                VatRate = vat,
                Brand = brand is { } br && row[br].Text.Trim() is { Length: > 0 } brandText ? brandText : null,
            };

            // Off by default: a dictionary per row is the biggest cost here, so rows share one empty instance unless asked.
            imported.Add(otherColumns is null ? priceRow : priceRow with { OtherColumns = OtherValues(row, otherColumns) });
        }

        return new ImportResult(source, detection.Columns, [], imported, problems, warnings, skipped);
    }

    /// <summary>For every unmapped column: its key in <see cref="PriceRow.OtherColumns"/>, the header or else the column letter.</summary>
    private static List<(int Column, string Key)> OtherColumnKeys(IReadOnlyList<RawRow> rows, RawRow? header, IReadOnlyList<ColumnMatch> mapped)
    {
        var used = mapped.Select(m => m.Column).ToHashSet();
        var width = rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count);
        var keys = new List<(int, string)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var column = 0; column < width; column++)
        {
            if (used.Contains(column))
            {
                continue;
            }

            var letter = ColumnMatch.ToLetter(column);
            var name = header?[column].Text.Trim() is { Length: > 0 } text ? text : letter;
            keys.Add((column, names.Add(name) ? name : $"{name} ({letter})")); // two columns with the same header stay apart
        }

        return keys;
    }

    private static Dictionary<string, string> OtherValues(RawRow row, List<(int Column, string Key)> columns)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, key) in columns)
        {
            if (row[column].Text.Trim() is { Length: > 0 } text)
            {
                values[key] = text;
            }
        }

        return values;
    }

    private static bool IsRepeatedHeader(RawRow row, RawRow? header, int code, int price) =>
        header is not null
        && string.Equals(row[code].Text.Trim(), header[code].Text.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(row[price].Text.Trim(), header[price].Text.Trim(), StringComparison.OrdinalIgnoreCase);
}
