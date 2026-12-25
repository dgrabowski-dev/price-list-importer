using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

internal static class Importer
{
    public static ImportResult Import(IReadOnlyList<RawRow> rows, ImportOptions options, string format, string? encoding, char? delimiter, string? sheet)
    {
        var detection = ColumnDetector.Detect(rows, options);
        var source = new SourceInfo(format, encoding, delimiter, sheet, detection.HeaderIndex is { } h ? rows[h].Number : null, detection.DecimalSeparator);

        var required = options.RequireDescription ? new[] { Field.PartCode, Field.Description, Field.Price } : [Field.PartCode, Field.Price];
        var missing = required.Where(f => detection.Columns.All(c => c.Field != f)).ToList();
        if (missing.Count > 0)
        {
            return new ImportResult(source, detection.Columns, missing, [], [], 0);
        }

        var code = detection.Columns.Single(c => c.Field == Field.PartCode).Column;
        var price = detection.Columns.Single(c => c.Field == Field.Price).Column;
        var description = detection.Columns.FirstOrDefault(c => c.Field == Field.Description)?.Column;
        var header = detection.HeaderIndex is { } hi ? rows[hi] : null;
        var columnCurrency = header is null ? null : PriceParser.CurrencyIn(header[price].Text);

        var imported = new List<PriceRow>();
        var problems = new List<RowProblem>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var start = detection.HeaderIndex + 1 ?? 0;
        skipped += detection.HeaderIndex ?? 0; // title rows above the header

        for (var i = start; i < rows.Count; i++)
        {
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
            imported.Add(new PriceRow(row.Number, codeText, descriptionText, value, currency ?? columnCurrency ?? options.DefaultCurrency));
        }

        return new ImportResult(source, detection.Columns, [], imported, problems, skipped);
    }

    private static bool IsRepeatedHeader(RawRow row, RawRow? header, int code, int price) =>
        header is not null
        && string.Equals(row[code].Text.Trim(), header[code].Text.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(row[price].Text.Trim(), header[price].Text.Trim(), StringComparison.OrdinalIgnoreCase);
}
