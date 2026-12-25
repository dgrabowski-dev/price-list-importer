namespace PriceListImporter.Reading;

/// <summary>A whole CSV text, already decoded: the delimiter is detected, then the rows are split by <see cref="CsvRowParser"/>.</summary>
internal static class CsvSource
{
    /// <summary>How many rows <see cref="DetectDelimiter"/> looks at.</summary>
    internal const int DetectionRows = 30;

    private const int ChunkLength = 16 * 1024;
    private static readonly char[] Candidates = [',', ';', '\t', '|'];

    public static (IReadOnlyList<RawRow> Rows, char Delimiter) Parse(string text, char? delimiter = null, int maxRows = int.MaxValue, CancellationToken cancellationToken = default)
    {
        var chosen = delimiter ?? DetectDelimiter(text);
        var rows = new List<RawRow>();
        foreach (var row in Split(text, chosen))
        {
            if (rows.Count == maxRows)
            {
                throw TooManyRows(maxRows);
            }

            if (rows.Count % 256 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested(); // 256 rows of up to 16,384 cells
            }

            rows.Add(row);
        }

        return (rows, chosen);
    }

    internal static PriceListTooLargeException TooManyRows(int maxRows) =>
        new(nameof(ImportOptions.MaxRows), maxRows, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The file has more than {maxRows:N0} rows (ImportOptions.MaxRows)."));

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
                widths = Split(text, candidate).Take(DetectionRows).Select(r => r.Cells.Count).Where(w => w > 1).ToList();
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

    /// <summary>Lazily, a chunk at a time, so delimiter detection stops after its first rows.</summary>
    internal static IEnumerable<RawRow> Split(string text, char delimiter)
    {
        var parser = new CsvRowParser(delimiter);
        var output = new List<RawRow>();
        for (var start = 0; start < text.Length; start += ChunkLength)
        {
            parser.Feed(text, start, Math.Min(ChunkLength, text.Length - start), output);
            foreach (var row in output)
            {
                yield return row;
            }

            output.Clear();
        }

        parser.Complete(output);
        foreach (var row in output)
        {
            yield return row;
        }
    }
}
