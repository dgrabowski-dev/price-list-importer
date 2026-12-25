using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

/// <summary>
/// Finds the header row and the column for each field. Headers win when they match; any field still unmatched
/// is chosen from the remaining columns by what their values look like.
/// </summary>
internal static class ColumnDetector
{
    private static readonly Field[] Fields = [Field.PartCode, Field.Description, Field.Price];

    public sealed record Detection(int? HeaderIndex, IReadOnlyList<ColumnMatch> Columns, char DecimalSeparator);

    public static Detection Detect(IReadOnlyList<RawRow> rows, ImportOptions options)
    {
        var (headerIndex, headerMatches) = FindHeader(rows, options);
        var matches = headerMatches.ToDictionary(m => m.Field);

        var dataStart = headerIndex is { } h ? h + 1 : FirstDataRow(rows);
        if (headerIndex is null && dataStart + 1 < rows.Count && LooksLikeHeader(rows[dataStart], rows[dataStart + 1]))
        {
            headerIndex = dataStart++; // a header whose names we do not know, such as "Art.-Nr.;Bezeichnung;Preis netto"
        }

        var sample = rows.Skip(dataStart).Where(r => r.NonBlankCount >= 2).Take(options.SampleRows).ToList();
        var width = rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count);
        var profiles = Enumerable.Range(0, width).Select(c => ColumnProfile.Of(c, sample)).ToList();

        // Content matching, best-scoring field first, each column used once.
        var taken = matches.Values.Select(m => m.Column).ToHashSet();
        var candidates =
            from field in Fields
            where !matches.ContainsKey(field)
            from profile in profiles
            where !taken.Contains(profile.Column)
            let score = profile.Score(field)
            where score.Value >= options.MinimumConfidence
            orderby score.Value descending
            select (field, profile, score);

        foreach (var (field, profile, score) in candidates.ToList())
        {
            if (!matches.ContainsKey(field) && taken.Add(profile.Column))
            {
                var header = headerIndex is { } hi ? rows[hi][profile.Column].Text.Trim() : null;
                matches[field] = new ColumnMatch(field, profile.Column, string.IsNullOrEmpty(header) ? null : header, Math.Round(score.Value, 2), MatchMethod.Content, score.Reason);
            }
        }

        var decimalSeparator = matches.TryGetValue(Field.Price, out var price) ? profiles.ElementAtOrDefault(price.Column)?.DecimalSeparator ?? '.' : '.';
        return new Detection(headerIndex, Fields.Where(matches.ContainsKey).Select(f => matches[f]).ToList(), decimalSeparator);
    }

    /// <summary>The row in the first <see cref="ImportOptions.HeaderSearchRows"/> that names the most fields (at least two).</summary>
    private static (int? Index, List<ColumnMatch> Matches) FindHeader(IReadOnlyList<RawRow> rows, ImportOptions options)
    {
        (int? Index, List<ColumnMatch> Matches) best = (null, []);
        for (var i = 0; i < Math.Min(rows.Count, options.HeaderSearchRows); i++)
        {
            var matches = MatchHeaders(rows[i], options);
            if (matches.Count >= 2 && matches.Count > best.Matches.Count)
            {
                best = (i, matches);
            }
        }

        return best;
    }

    private static List<ColumnMatch> MatchHeaders(RawRow row, ImportOptions options)
    {
        var scored = new List<(Field Field, int Column, double Score, string Synonym)>();
        for (var column = 0; column < row.Cells.Count; column++)
        {
            var text = row[column].Text;
            if (row[column].IsNumber || string.IsNullOrWhiteSpace(text) || text.Length > 60)
            {
                continue;
            }

            var normalised = HeaderText.Normalise(text);
            var words = string.Join(' ', HeaderText.Words(text));
            foreach (var field in Fields)
            {
                foreach (var synonym in options.Synonyms.TryGetValue(field, out var list) ? list : [])
                {
                    var target = HeaderText.Normalise(synonym);
                    var score = normalised == target ? 1.0
                        : ContainsPhrase(words, string.Join(' ', HeaderText.Words(synonym))) ? 0.8
                        : 0;
                    if (score > 0)
                    {
                        scored.Add((field, column, score, synonym));
                    }
                }
            }
        }

        // Best pairs first, so "Unit Price" (exact) beats "Price ex VAT" (partial) and "Description" is not taken by "item".
        var matches = new List<ColumnMatch>();
        foreach (var (field, column, score, synonym) in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Column))
        {
            if (matches.All(m => m.Field != field && m.Column != column))
            {
                var header = row[column].Text.Trim();
                matches.Add(new ColumnMatch(field, column, header, score, MatchMethod.Header, score == 1.0
                    ? $"Header \"{header}\" is a known name for {Describe(field)}."
                    : $"Header \"{header}\" contains \"{synonym}\"."));
            }
        }

        return matches;
    }

    private static bool ContainsPhrase(string words, string phrase) =>
        phrase.Length > 0 && $" {words} ".Contains($" {phrase} ", StringComparison.Ordinal);

    /// <summary>All text (no numbers, no prices) directly above a row that has a price: a header row by its shape.</summary>
    private static bool LooksLikeHeader(RawRow candidate, RawRow next) =>
        candidate.NonBlankCount >= 2
        && candidate.Cells.Where(c => !c.IsBlank).All(c => !c.IsNumber && c.Text.Any(char.IsLetter) && !PriceParser.TryParse(c, '.', out _, out _))
        && next.Cells.Any(c => !c.IsBlank && PriceParser.TryParse(c, '.', out _, out _));

    /// <summary>Without a header, data starts at the first row with at least two values: titles above it are skipped.</summary>
    private static int FirstDataRow(IReadOnlyList<RawRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].NonBlankCount >= 2)
            {
                return i;
            }
        }

        return rows.Count;
    }

    internal static string Describe(Field field) => field switch
    {
        Field.PartCode => "a part code",
        Field.Description => "a description",
        _ => "a price",
    };

    /// <summary>What a column's sample values look like.</summary>
    private sealed class ColumnProfile
    {
        public int Column { get; private init; }

        private int nonBlank;
        private int prices;
        private int withDecimals;
        private int codeLike;
        private int withSpaces;
        private int withLetters;
        private long totalLength;
        private readonly HashSet<string> distinct = new(StringComparer.OrdinalIgnoreCase);

        public char DecimalSeparator { get; private set; } = '.';

        public static ColumnProfile Of(int column, IReadOnlyList<RawRow> sample)
        {
            var profile = new ColumnProfile { Column = column };
            var separators = new Dictionary<char, int> { ['.'] = 0, [','] = 0 };
            foreach (var row in sample)
            {
                var cell = row[column];
                if (!cell.IsBlank && !cell.IsNumber && PriceParser.DecimalSeparatorOf(cell.Text.Trim()) is { } separator)
                {
                    separators[separator]++;
                }
            }

            profile.DecimalSeparator = separators[','] > separators['.'] ? ',' : '.';

            foreach (var row in sample)
            {
                var cell = row[column];
                if (cell.IsBlank)
                {
                    continue;
                }

                var text = cell.Text.Trim();
                profile.nonBlank++;
                profile.totalLength += text.Length;
                profile.distinct.Add(text);
                profile.withSpaces += text.Contains(' ', StringComparison.Ordinal) ? 1 : 0;
                profile.withLetters += text.Any(char.IsLetter) ? 1 : 0;
                profile.codeLike += IsCodeLike(text) ? 1 : 0;
                if (PriceParser.TryParse(cell, profile.DecimalSeparator, out var value, out _) && value >= 0)
                {
                    profile.prices++;
                    profile.withDecimals += value != decimal.Truncate(value) || text.Contains('.', StringComparison.Ordinal) || text.Contains(',', StringComparison.Ordinal) ? 1 : 0;
                }
            }

            return profile;
        }

        public (double Value, string Reason) Score(Field field)
        {
            if (nonBlank == 0)
            {
                return (0, string.Empty);
            }

            double Ratio(int count) => (double)count / nonBlank;
            var fill = nonBlank >= 2 ? 1.0 : 0.6; // a column with one value in it proves little
            string Percent(double ratio) => (ratio * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

            switch (field)
            {
                case Field.Price:
                    {
                        // Prices parse as numbers and usually have pence; whole-number codes parse too but score lower.
                        var value = Ratio(prices) * (0.6 + (0.4 * Ratio(withDecimals))) * fill;
                        return (value, $"{Percent(Ratio(prices))} of values are prices, {Percent(Ratio(withDecimals))} with decimals.");
                    }

                case Field.PartCode:
                    {
                        var unique = (double)distinct.Count / nonBlank;
                        var value = Ratio(codeLike) * unique * (1 - Ratio(withSpaces)) * (1 - (0.3 * Ratio(withDecimals))) * fill;
                        return (value, $"{Percent(Ratio(codeLike))} of values look like codes, {Percent(unique)} unique.");
                    }

                default:
                    {
                        var averageLength = (double)totalLength / nonBlank;
                        var value = Ratio(withLetters) * Math.Min(1.0, averageLength / 10) * (0.5 + (0.5 * Ratio(withSpaces))) * fill;
                        return (value, $"{Percent(Ratio(withLetters))} of values are text, {averageLength:0} characters on average.");
                    }
            }
        }

        /// <summary>"AB-1234", "100234", "M8X40/ZP": one token of 2–30 letters, digits and -_./, containing a digit.</summary>
        private static bool IsCodeLike(string text) =>
            text.Length is >= 2 and <= 30
            && text.Any(char.IsAsciiDigit)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');
    }
}
