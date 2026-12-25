using System.Text;

namespace PriceListImporter.Reading;

/// <summary>RFC 4180 CSV: quoted fields may contain delimiters, doubled quotes and line breaks. The delimiter is detected.</summary>
internal static class CsvSource
{
    private static readonly char[] Candidates = [',', ';', '\t', '|'];

    public static (IReadOnlyList<RawRow> Rows, char Delimiter) Parse(string text, char? delimiter = null, int maxRows = int.MaxValue, CancellationToken cancellationToken = default)
    {
        var chosen = delimiter ?? DetectDelimiter(text);
        var rows = new List<RawRow>();
        foreach (var row in Split(text, chosen))
        {
            if (rows.Count == maxRows)
            {
                throw new PriceListTooLargeException(nameof(ImportOptions.MaxRows), maxRows, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The file has more than {maxRows:N0} rows (ImportOptions.MaxRows)."));
            }

            if (rows.Count % 256 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested(); // 256 rows of up to 16,384 cells
            }

            rows.Add(row);
        }

        return (rows, chosen);
    }

    /// <summary>
    /// The delimiter that splits the first lines into the most columns most consistently.
    /// A European file such as <c>ABC-1;Widget, large;12,50</c> has commas too, but splits consistently only on ';'.
    /// </summary>
    internal static char DetectDelimiter(string text)
    {
        var best = ',';
        var bestScore = 0.0;
        foreach (var candidate in Candidates)
        {
            List<int> widths;
            try
            {
                widths = Split(text, candidate).Take(30).Select(r => r.Cells.Count).Where(w => w > 1).ToList();
            }
            catch (InvalidDataException)
            {
                continue; // wider than Excel allows on this delimiter, so it isn't this one
            }

            if (widths.Count == 0)
            {
                continue;
            }

            var commonest = widths.GroupBy(w => w).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First();
            var score = (double)commonest.Count() / widths.Count * Math.Log2(commonest.Key) * widths.Count;
            if (score > bestScore)
            {
                (best, bestScore) = (candidate, score);
            }
        }

        return best;
    }

    private static IEnumerable<RawRow> Split(string text, char delimiter)
    {
        var cells = new List<Cell>();
        var field = new StringBuilder();
        var inQuotes = false;
        var rowNumber = 1;
        var rowStartLine = 1;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    if (c == '\n')
                    {
                        rowNumber++;
                    }

                    field.Append(c);
                }
            }
            else if (c == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                // Excel's limit, as for XLSX. Without it, 10 MB of commas is 10 million cells and gigabytes of column profiles.
                if (cells.Count == ImportOptions.MaxColumnIndex)
                {
                    throw new InvalidDataException(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"Line {rowStartLine} has more than {ImportOptions.MaxColumnIndex + 1:N0} columns, Excel's limit."));
                }

                cells.Add(new Cell(field.ToString()));
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                cells.Add(new Cell(field.ToString()));
                field.Clear();
                yield return new RawRow(rowStartLine, cells);
                cells = [];
                rowNumber++;
                rowStartLine = rowNumber;
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || cells.Count > 0)
        {
            cells.Add(new Cell(field.ToString()));
            yield return new RawRow(rowStartLine, cells);
        }
    }
}
