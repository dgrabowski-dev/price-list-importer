using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

/// <summary>
/// Finds the header row and the column for each field. Columns the caller fixed come first, then headers; any core field still
/// unmatched is chosen from the remaining columns by what its values look like. Optional fields come from headers only, except the
/// barcode, whose check digit makes it recognisable by content.
/// </summary>
/// <remarks>
/// The core fields (part code, description, price) are detected first and exactly as in 1.0: they alone decide the header row, and
/// the optional fields only get the columns they leave. So a file that imported with 1.0 gives the same part codes, descriptions and
/// prices. The barcode may share the part code's column, when the part codes are themselves GTINs.
/// </remarks>
internal static class ColumnDetector
{
    internal static readonly Field[] CoreFields = [Field.PartCode, Field.Description, Field.Price];
    internal static readonly Field[] OptionalFields = [Field.PackSize, Field.Barcode, Field.VatRate, Field.Brand];
    private static readonly Field[] AllFields = [.. CoreFields, .. OptionalFields];

    /// <summary>Barcodes are chosen by content only when nearly every value is a valid GTIN.</summary>
    private const double BarcodeContentThreshold = 0.8;
    private const int MaxSampledCells = 200_000;
    private const int MinimumSampleRows = 20;

    public sealed record Detection(int? HeaderIndex, IReadOnlyList<ColumnMatch> Columns, char DecimalSeparator);

    public static Detection Detect(IReadOnlyList<RawRow> rows, ImportOptions options)
    {
        var fixedColumns = options.Overrides.Where(o => o.Value.Column is not null).ToDictionary(o => o.Key, o => o.Value.Column!.Value);
        var headerOverrides = options.Overrides.Where(o => o.Value.Header is not null).ToDictionary(o => o.Key, o => o.Value.Header!);

        var synonyms = new Synonyms(options);
        var (headerIndex, headerMatches) = FindHeader(rows, options, synonyms, fixedColumns, headerOverrides);
        var matches = headerMatches.ToDictionary(m => m.Field);

        var dataStart = headerIndex is { } h ? h + 1 : FirstDataRow(rows);
        if (headerIndex is null && dataStart + 1 < rows.Count && LooksLikeHeader(rows[dataStart], rows[dataStart + 1]))
        {
            headerIndex = dataStart++; // a header whose names we do not know, such as "Art.-Nr.;Bezeichnung;Preis netto"
            foreach (var match in MatchOverriddenHeaders(rows[headerIndex.Value], headerOverrides, fixedColumns.Values))
            {
                matches[match.Field] = match;
            }
        }

        string? HeaderAt(int column) => headerIndex is { } hi && rows[hi][column].Text.Trim() is { Length: > 0 } text ? text : null;

        foreach (var (field, column) in fixedColumns)
        {
            matches[field] = new ColumnMatch(field, column, HeaderAt(column), 1.0, MatchMethod.Override, $"Set to column {ColumnMatch.ToLetter(column)} by ImportOptions.UseColumn.");
        }

        // Profiling is columns × sample rows of parsing, so a very wide file gets fewer sample rows: 200 rows of 8,000 columns took
        // seconds and gigabytes. Price lists (up to 1,000 columns at the default 200 rows) are sampled exactly as before.
        var width = rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count);
        var sampleRows = Math.Min(options.SampleRows, Math.Max(MinimumSampleRows, MaxSampledCells / Math.Max(width, 1)));
        var sample = rows.Skip(dataStart).Where(r => r.NonBlankCount >= 2).Take(sampleRows).ToList();
        var profiles = Enumerable.Range(0, width).Select(c => ColumnProfile.Of(c, sample)).ToList();
        var taken = matches.Values.Select(m => m.Column).ToHashSet();

        // Content matching for the core fields, best-scoring field first, each column used once. Fields the caller pinned to a header
        // are never guessed: if that header is missing, the field is missing.
        var candidates =
            from field in CoreFields
            where !matches.ContainsKey(field) && !headerOverrides.ContainsKey(field)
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
                matches[field] = new ColumnMatch(field, profile.Column, HeaderAt(profile.Column), Math.Round(score.Value, 2), MatchMethod.Content, score.Reason);
            }
        }

        // Only now the optional fields, from the columns the core fields left: the core columns are exactly what 1.0 chose.
        if (headerIndex is { } headerRow)
        {
            foreach (var match in MatchOptionalHeaders(rows[headerRow], synonyms, taken, matches.Keys.Concat(options.Overrides.Keys).ToHashSet()))
            {
                matches[match.Field] = match;
                taken.Add(match.Column);
            }
        }

        if (!matches.ContainsKey(Field.Barcode) && !options.Overrides.ContainsKey(Field.Barcode))
        {
            var threshold = Math.Max(options.MinimumConfidence, BarcodeContentThreshold);
            var best = profiles
                .Where(p => !taken.Contains(p.Column))
                .Select(p => (Profile: p, Score: p.Score(Field.Barcode)))
                .Where(s => s.Score.Value >= threshold)
                .OrderByDescending(s => s.Score.Value)
                .FirstOrDefault();
            if (best.Profile is { } barcode)
            {
                matches[Field.Barcode] = new ColumnMatch(Field.Barcode, barcode.Column, HeaderAt(barcode.Column), Math.Round(best.Score.Value, 2), MatchMethod.Content, best.Score.Reason);
            }

            // Some suppliers identify items only by EAN, so the part code column is the barcode column too.
            else if (matches.TryGetValue(Field.PartCode, out var code) && profiles.ElementAtOrDefault(code.Column)?.Score(Field.Barcode) is { } shared && shared.Value >= threshold)
            {
                matches[Field.Barcode] = new ColumnMatch(Field.Barcode, code.Column, code.Header, Math.Round(shared.Value, 2), MatchMethod.Content, "The part codes are barcodes: " + shared.Reason);
            }
        }

        var decimalSeparator = matches.TryGetValue(Field.Price, out var price) ? profiles.ElementAtOrDefault(price.Column)?.DecimalSeparator ?? '.' : '.';
        return new Detection(headerIndex, AllFields.Where(matches.ContainsKey).Select(f => matches[f]).ToList(), decimalSeparator);
    }

    /// <summary>
    /// The row in the first <see cref="ImportOptions.HeaderSearchRows"/> that names the most core fields (at least two), or, before
    /// that, the row holding a header the caller named.
    /// </summary>
    private static (int? Index, List<ColumnMatch> Matches) FindHeader(IReadOnlyList<RawRow> rows, ImportOptions options, Synonyms synonyms, Dictionary<Field, int> fixedColumns, Dictionary<Field, string> headerOverrides)
    {
        // The row is chosen on the core fields alone (as in 1.0), so an optional header can never change which row is the header.
        (int? Index, int Score) best = (null, 0);
        for (var i = 0; i < Math.Min(rows.Count, options.HeaderSearchRows); i++)
        {
            var matches = MatchHeaders(rows[i], synonyms, fixedColumns, headerOverrides);
            var overridden = matches.Count(m => m.Method == MatchMethod.Override);
            var core = matches.Count(m => m.Method == MatchMethod.Header);
            var score = (overridden * 100) + core;
            if ((overridden > 0 || core >= 2) && score > best.Score)
            {
                best = (i, score);
            }
        }

        return best.Index is { } index ? (index, MatchHeaders(rows[index], synonyms, fixedColumns, headerOverrides)) : (null, []);
    }

    /// <summary>
    /// Each field's synonyms, normalised once per file. Matching a header compares every cell of up to 25 rows with every synonym,
    /// so normalising the synonyms inside that loop cost millions of string allocations on a wide file.
    /// </summary>
    private sealed class Synonyms(ImportOptions options)
    {
        private readonly Dictionary<Field, (string Synonym, string Normalised, string Phrase)[]> byField = AllFields.ToDictionary(
            f => f,
            f => (options.Synonyms.TryGetValue(f, out var list) ? list : [])
                .Select(s => (s, HeaderText.Normalise(s), PaddedWords(s)))
                .ToArray());

        public (string Synonym, string Normalised, string Phrase)[] For(Field field) => byField[field];
    }

    /// <summary>Optional fields by header, among the columns still free, best match first.</summary>
    private static List<ColumnMatch> MatchOptionalHeaders(RawRow row, Synonyms synonyms, HashSet<int> taken, HashSet<Field> done)
    {
        var scored = new List<(Field Field, int Column, double Score, string Synonym)>();
        for (var column = 0; column < row.Cells.Count; column++)
        {
            var text = row[column].Text;
            if (taken.Contains(column) || row[column].IsNumber || string.IsNullOrWhiteSpace(text) || text.Length > 60)
            {
                continue;
            }

            var normalised = HeaderText.Normalise(text);
            var words = PaddedWords(text);
            foreach (var field in OptionalFields.Where(f => !done.Contains(f)))
            {
                foreach (var (synonym, target, phrase) in synonyms.For(field))
                {
                    var score = normalised == target ? 1.0 : ContainsPhrase(words, phrase) ? 0.8 : 0;
                    if (score > 0)
                    {
                        scored.Add((field, column, score, synonym));
                    }
                }
            }
        }

        var matches = new List<ColumnMatch>();
        foreach (var (field, column, score, synonym) in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Column).ThenBy(s => Array.IndexOf(AllFields, s.Field)))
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

    /// <summary>The core fields by synonym, as in 1.0, plus any field whose header the caller named.</summary>
    private static List<ColumnMatch> MatchHeaders(RawRow row, Synonyms synonyms, Dictionary<Field, int> fixedColumns, Dictionary<Field, string> headerOverrides)
    {
        var scored = new List<(Field Field, int Column, double Score, string Synonym)>();
        var reserved = fixedColumns.Values.ToHashSet();
        for (var column = 0; column < row.Cells.Count; column++)
        {
            var text = row[column].Text;
            if (reserved.Contains(column) || row[column].IsNumber || string.IsNullOrWhiteSpace(text) || text.Length > 60)
            {
                continue;
            }

            var normalised = HeaderText.Normalise(text);
            var words = PaddedWords(text);
            foreach (var field in AllFields)
            {
                if (fixedColumns.ContainsKey(field) || (!CoreFields.Contains(field) && !headerOverrides.ContainsKey(field)))
                {
                    continue;
                }

                if (headerOverrides.TryGetValue(field, out var wanted))
                {
                    if (normalised == HeaderText.Normalise(wanted)) // at most one override per field
                    {
                        scored.Add((field, column, 2.0, wanted)); // the caller said so: beats any synonym
                    }

                    continue;
                }

                foreach (var (synonym, target, phrase) in synonyms.For(field))
                {
                    var score = normalised == target ? 1.0
                        : ContainsPhrase(words, phrase) ? 0.8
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
        foreach (var (field, column, score, synonym) in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Column).ThenBy(s => Array.IndexOf(AllFields, s.Field)))
        {
            if (matches.All(m => m.Field != field && m.Column != column))
            {
                var header = row[column].Text.Trim();
                matches.Add(score > 1.0
                    ? new ColumnMatch(field, column, header, 1.0, MatchMethod.Override, $"Header \"{header}\" was chosen by ImportOptions.UseHeader.")
                    : new ColumnMatch(field, column, header, score, MatchMethod.Header, score == 1.0
                        ? $"Header \"{header}\" is a known name for {Describe(field)}."
                        : $"Header \"{header}\" contains \"{synonym}\"."));
            }
        }

        return matches;
    }

    /// <summary>For a header row recognised by its shape: the columns whose header the caller named.</summary>
    private static IEnumerable<ColumnMatch> MatchOverriddenHeaders(RawRow header, Dictionary<Field, string> headerOverrides, IEnumerable<int> reservedColumns)
    {
        var reserved = reservedColumns.ToHashSet();
        foreach (var (field, wanted) in headerOverrides)
        {
            for (var column = 0; column < header.Cells.Count; column++)
            {
                if (!reserved.Contains(column) && HeaderText.Normalise(header[column].Text) == HeaderText.Normalise(wanted))
                {
                    reserved.Add(column);
                    var text = header[column].Text.Trim();
                    yield return new ColumnMatch(field, column, text, 1.0, MatchMethod.Override, $"Header \"{text}\" was chosen by ImportOptions.UseHeader.");
                    break;
                }
            }
        }
    }

    /// <summary>" trade price gbp ": the words of a header between spaces, so a phrase matches whole words only.</summary>
    private static string PaddedWords(string text) => " " + string.Join(' ', HeaderText.Words(text)) + " ";

    /// <summary>Both sides come from <see cref="PaddedWords"/>, made once per cell and once per synonym, not once per comparison.</summary>
    private static bool ContainsPhrase(string paddedWords, string paddedPhrase) =>
        paddedPhrase.Length > 2 && paddedWords.Contains(paddedPhrase, StringComparison.Ordinal);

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
        Field.Price => "a price",
        Field.PackSize => "a pack size",
        Field.Barcode => "a barcode",
        Field.VatRate => "a VAT rate",
        _ => "a brand",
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
        private int barcodes;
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
                profile.barcodes += OptionalValues.TryParseBarcode(cell, out _) ? 1 : 0;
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

                case Field.Barcode:
                    {
                        var value = Ratio(barcodes) * fill;
                        return (value, $"{Percent(Ratio(barcodes))} of values are GTIN barcodes with a valid check digit.");
                    }

                case Field.Description:
                    {
                        var averageLength = (double)totalLength / nonBlank;
                        var value = Ratio(withLetters) * Math.Min(1.0, averageLength / 10) * (0.5 + (0.5 * Ratio(withSpaces))) * fill;
                        return (value, $"{Percent(Ratio(withLetters))} of values are text, {averageLength:0} characters on average.");
                    }

                default:
                    return (0, string.Empty); // the other optional fields are found by header only
            }
        }

        /// <summary>"AB-1234", "100234", "M8X40/ZP": one token of 2–30 letters, digits and -_./, containing a digit.</summary>
        private static bool IsCodeLike(string text) =>
            text.Length is >= 2 and <= 30
            && text.Any(char.IsAsciiDigit)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');
    }
}
