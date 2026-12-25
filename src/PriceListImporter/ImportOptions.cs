namespace PriceListImporter;

/// <summary>Settings for <see cref="PriceListReader"/>. The defaults suit most UK and European supplier files.</summary>
public sealed class ImportOptions
{
    /// <summary>Excel's last column, XFD.</summary>
    internal const int MaxColumnIndex = 16383;

    private readonly Dictionary<Field, ColumnOverride> overrides = [];

    /// <summary>Header names for each field. Compared ignoring case, spaces and punctuation, so "Part No." matches "partno".</summary>
    public IDictionary<Field, IList<string>> Synonyms { get; } = new Dictionary<Field, IList<string>>
    {
        [Field.PartCode] = ["part code", "part no", "part number", "sku", "item code", "product code", "stock code", "article number", "article no", "cat no", "catalogue number", "catalog number", "mpn", "ref", "reference", "code", "item no", "item number"],
        [Field.Description] = ["description", "desc", "product description", "item description", "product name", "item name", "name", "details", "product", "item"],
        [Field.Price] = ["price", "unit price", "net price", "trade price", "list price", "cost", "unit cost", "price each", "each", "price ex vat", "net", "rrp", "amount"],
        [Field.PackSize] = ["pack size", "pack", "pack qty", "pack quantity", "units per pack", "qty per pack", "case qty", "case size", "pack of"],
        [Field.Barcode] = ["barcode", "bar code", "ean", "ean13", "ean 13", "ean code", "gtin", "upc", "ean upc"],
        [Field.VatRate] = ["vat", "vat rate", "vat percent", "tax rate", "sales tax"],
        [Field.Brand] = ["brand", "manufacturer", "make", "mfr", "brand name"],
    };

    /// <summary>How many rows from the top to search for the header. Title rows, logos and dates usually come first.</summary>
    public int HeaderSearchRows { get; set; } = 25;

    /// <summary>How many data rows to examine when choosing columns by content.</summary>
    public int SampleRows { get; set; } = 200;

    /// <summary>Content matches below this confidence count as not found.</summary>
    public double MinimumConfidence { get; set; } = 0.5;

    /// <summary>Whether a description column, and a description on every row, is required.</summary>
    public bool RequireDescription { get; set; } = true;

    /// <summary>The currency to report when a price names none. Null leaves <see cref="PriceRow.Currency"/> null.</summary>
    public string? DefaultCurrency { get; set; }

    /// <summary>For XLSX: the sheet to read. Null reads the first visible sheet.</summary>
    public string? SheetName { get; set; }

    /// <summary>For CSV: the delimiter. Null detects it.</summary>
    public char? Delimiter { get; set; }

    /// <summary>
    /// The largest file accepted, in bytes; 100 MB by default. Reading stops as soon as the limit is passed, so an oversized upload is
    /// never read in full. An XLSX file may also expand to at most 10 times this when uncompressed. Larger files throw
    /// <see cref="PriceListTooLargeException"/>.
    /// </summary>
    public long MaxBytes { get; set; } = 100L * 1024 * 1024;

    /// <summary>The most rows accepted, counting title and blank rows; 1,000,000 by default. More throws <see cref="PriceListTooLargeException"/>.</summary>
    public int MaxRows { get; set; } = 1_000_000;

    /// <summary>Whether to copy the columns the importer did not map into <see cref="PriceRow.OtherColumns"/>. Off by default, to save memory.</summary>
    public bool IncludeOtherColumns { get; set; }

    /// <summary>Reads a field from a fixed column, skipping detection for it. Use it when detection picks the wrong column.</summary>
    /// <param name="field">The field.</param>
    /// <param name="columnLetter">The spreadsheet column letter, such as "D" or "AB".</param>
    /// <returns>These options, so calls can be chained.</returns>
    /// <exception cref="ArgumentException"><paramref name="columnLetter"/> is not a column from A to XFD.</exception>
    public ImportOptions UseColumn(Field field, string columnLetter)
    {
        ArgumentNullException.ThrowIfNull(columnLetter);
        var letters = columnLetter.Trim();
        if (letters.Length is 0 or > 3 || !letters.All(char.IsAsciiLetter) || Reading.XlsxRowReader.ColumnIndex(letters) > MaxColumnIndex)
        {
            throw new ArgumentException($"'{columnLetter}' is not a column letter from A to XFD.", nameof(columnLetter));
        }

        overrides[field] = new ColumnOverride(Reading.XlsxRowReader.ColumnIndex(letters), null);
        return this;
    }

    /// <summary>
    /// Reads a field from the column with this exact header (ignoring case, spaces and punctuation), and from no other.
    /// If no row near the top has this header, the field counts as missing.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="header">The header text, such as "Net €".</param>
    /// <returns>These options, so calls can be chained.</returns>
    /// <exception cref="ArgumentException"><paramref name="header"/> has no letters or digits.</exception>
    public ImportOptions UseHeader(Field field, string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (Analysis.HeaderText.Normalise(header).Length == 0)
        {
            throw new ArgumentException("The header must contain at least one letter or digit.", nameof(header));
        }

        overrides[field] = new ColumnOverride(null, header);
        return this;
    }

    internal IReadOnlyDictionary<Field, ColumnOverride> Overrides => overrides;

    internal void Validate()
    {
        if (HeaderSearchRows < 1 || SampleRows < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(HeaderSearchRows), "HeaderSearchRows and SampleRows must be at least 1.");
        }

        if (MinimumConfidence is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumConfidence), "MinimumConfidence must be between 0 and 1.");
        }

        if (MaxBytes < 1 || MaxRows < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBytes), "MaxBytes and MaxRows must be at least 1.");
        }

        var fixedColumns = overrides.Where(o => o.Value.Column is not null).GroupBy(o => o.Value.Column).FirstOrDefault(g => g.Count() > 1);
        if (fixedColumns is not null)
        {
            throw new ArgumentException($"{string.Join(" and ", fixedColumns.Select(o => o.Key))} are both set to column {ColumnMatch.ToLetter(fixedColumns.Key!.Value)}.");
        }
    }

    /// <summary>A column chosen by the caller: by index or by header.</summary>
    internal sealed record ColumnOverride(int? Column, string? Header);
}
