namespace PriceListImporter;

/// <summary>The columns the importer looks for.</summary>
/// <remarks>
/// <see cref="PartCode"/>, <see cref="Description"/> and <see cref="Price"/> are the core fields. The others are
/// optional: they are read when the file has them, and a row is never rejected because of them.
/// </remarks>
public enum Field
{
    /// <summary>The supplier's code for the item: SKU, part number, stock code.</summary>
    PartCode,

    /// <summary>What the item is.</summary>
    Description,

    /// <summary>The unit price.</summary>
    Price,

    /// <summary>Optional: how many units the price buys, such as 10 for "Pack of 10".</summary>
    PackSize,

    /// <summary>Optional: the GTIN (EAN-8, UPC-A, EAN-13 or GTIN-14), with its check digit validated.</summary>
    Barcode,

    /// <summary>Optional: the VAT or sales-tax rate.</summary>
    VatRate,

    /// <summary>Optional: the brand or manufacturer.</summary>
    Brand,
}

/// <summary>How a column was identified.</summary>
public enum MatchMethod
{
    /// <summary>Its header matched one of the field's synonyms.</summary>
    Header,

    /// <summary>No header matched, so the column was chosen by what its values look like.</summary>
    Content,

    /// <summary>The caller chose it with <see cref="ImportOptions.UseColumn(Field, string)"/> or <see cref="ImportOptions.UseHeader(Field, string)"/>.</summary>
    Override,
}

/// <summary>Why a row was not imported, or, for the optional fields, which value was left out.</summary>
public enum ProblemKind
{
    /// <summary>The row has a price but no part code.</summary>
    MissingPartCode,

    /// <summary>The row has a part code but no price.</summary>
    MissingPrice,

    /// <summary>The price cell holds something that is not a price, such as "POA" or "see note".</summary>
    UnreadablePrice,

    /// <summary>The price is below zero.</summary>
    NegativePrice,

    /// <summary>The part code appeared on an earlier row; the first one was kept.</summary>
    DuplicatePartCode,

    /// <summary>A description is required (<see cref="ImportOptions.RequireDescription"/>) and this row has none.</summary>
    MissingDescription,

    /// <summary>A warning: the barcode is not a valid GTIN (wrong length or check digit). The row is imported without it.</summary>
    InvalidBarcode,

    /// <summary>A warning: the pack size is not a whole number of units. The row is imported without it.</summary>
    UnreadablePackSize,

    /// <summary>A warning: the VAT rate is not a percentage or fraction between 0 and 100%. The row is imported without it.</summary>
    UnreadableVatRate,
}

/// <summary>Which source column a field was read from, and how sure the importer is.</summary>
/// <param name="Field">The field.</param>
/// <param name="Column">Zero-based column index.</param>
/// <param name="Header">The header text, when the file has a header row.</param>
/// <param name="Confidence">From 0 to 1. Header matches score 1 for an exact synonym, less for a partial one.</param>
/// <param name="Method">Whether the header or the values decided it.</param>
/// <param name="Reason">A sentence a person can check, such as "97% of values are prices".</param>
public sealed record ColumnMatch(Field Field, int Column, string? Header, double Confidence, MatchMethod Method, string Reason)
{
    /// <summary>The column as a spreadsheet letter: 0 is A, 27 is AB.</summary>
    public string ColumnLetter => ToLetter(Column);

    internal static string ToLetter(int column)
    {
        var letters = string.Empty;
        for (var n = column + 1; n > 0; n = (n - 1) / 26)
        {
            letters = (char)('A' + ((n - 1) % 26)) + letters;
        }

        return letters;
    }
}

/// <summary>One imported price.</summary>
/// <param name="SourceRow">The 1-based row number in the file, as the supplier would see it.</param>
/// <param name="PartCode">The part code, trimmed.</param>
/// <param name="Description">The description, trimmed; empty when the file has no description column.</param>
/// <param name="Price">The unit price.</param>
/// <param name="Currency">ISO 4217 code: from the cell ("£4.50", "EUR 12"), else from the price header ("Price (£)"), else <see cref="ImportOptions.DefaultCurrency"/>.</param>
public sealed record PriceRow(int SourceRow, string PartCode, string Description, decimal Price, string? Currency)
{
    private static readonly IReadOnlyDictionary<string, string> NoOtherColumns = new Dictionary<string, string>();

    /// <summary>Units the price buys, such as 10 for "Pack of 10"; null when the file has no pack-size column or the value could not be read.</summary>
    public int? PackSize { get; init; }

    /// <summary>The GTIN, digits only, with a valid check digit; null when the file has no barcode column or the value is not a valid GTIN.</summary>
    public string? Barcode { get; init; }

    /// <summary>The VAT rate as a fraction: 0.2 for 20%. Null when the file has no VAT column or the value could not be read.</summary>
    public decimal? VatRate { get; init; }

    /// <summary>The brand or manufacturer, trimmed; null when the file has no brand column or the cell is empty.</summary>
    public string? Brand { get; init; }

    /// <summary>
    /// With <see cref="ImportOptions.IncludeOtherColumns"/>: every non-empty cell in a column the importer did not map, keyed by its
    /// header (or its column letter when there is no header). Otherwise empty.
    /// </summary>
    public IReadOnlyDictionary<string, string> OtherColumns { get; init; } = NoOtherColumns;
}

/// <summary>A row that was not imported, or a value that was left out, with enough detail to fix it at the source.</summary>
/// <param name="SourceRow">The 1-based row number in the file.</param>
/// <param name="Kind">What is wrong.</param>
/// <param name="Message">A sentence that can be shown to the person who sent the file.</param>
/// <param name="Values">The row's raw cell values.</param>
public sealed record RowProblem(int SourceRow, ProblemKind Kind, string Message, IReadOnlyList<string> Values);

/// <summary>
/// One data row of a streamed price list (<see cref="StreamedPriceList.ReadRowsAsync"/>): either the price it imported, or the
/// problem that kept it out.
/// </summary>
/// <remarks>Blank rows, title rows, repeated headers and section headings produce no entry; they are counted in <see cref="StreamedPriceList.SkippedRows"/>.</remarks>
public sealed class PriceListEntry
{
    private static readonly IReadOnlyList<RowProblem> NoWarnings = [];

    internal PriceListEntry(int sourceRow, PriceRow? row, RowProblem? problem, IReadOnlyList<RowProblem>? warnings)
    {
        SourceRow = sourceRow;
        Row = row;
        Problem = problem;
        Warnings = warnings ?? NoWarnings;
    }

    /// <summary>The 1-based row number in the file.</summary>
    public int SourceRow { get; }

    /// <summary>The imported price, or null when the row was rejected.</summary>
    public PriceRow? Row { get; }

    /// <summary>Why the row was rejected, or null when it was imported.</summary>
    public RowProblem? Problem { get; }

    /// <summary>Optional values (pack size, barcode, VAT rate) of an imported row that could not be read and were left out.</summary>
    public IReadOnlyList<RowProblem> Warnings { get; }

    /// <summary>True when <see cref="Row"/> holds a price; false when <see cref="Problem"/> says why not.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Row))]
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(false, nameof(Problem))]
    public bool IsImported => Row is not null;
}

/// <summary>Where the data came from and how it was read.</summary>
/// <param name="Format">"csv" or "xlsx".</param>
/// <param name="Encoding">For CSV: the detected text encoding.</param>
/// <param name="Delimiter">For CSV: the detected delimiter.</param>
/// <param name="Sheet">For XLSX: the worksheet read.</param>
/// <param name="HeaderRow">The 1-based header row, or null when the file has none.</param>
/// <param name="DecimalSeparator">The decimal separator the price column uses: '.' or ','.</param>
public sealed record SourceInfo(string Format, string? Encoding, char? Delimiter, string? Sheet, int? HeaderRow, char DecimalSeparator);

/// <summary>The outcome of reading one price list.</summary>
public sealed class ImportResult
{
    internal ImportResult(SourceInfo source, IReadOnlyList<ColumnMatch> columns, IReadOnlyList<Field> missingFields, IReadOnlyList<PriceRow> rows, IReadOnlyList<RowProblem> problems, IReadOnlyList<RowProblem> warnings, int skippedRows)
    {
        Source = source;
        Columns = columns;
        MissingFields = missingFields;
        Rows = rows;
        Problems = problems;
        Warnings = warnings;
        SkippedRows = skippedRows;
    }

    /// <summary>How the file was read.</summary>
    public SourceInfo Source { get; }

    /// <summary>The columns found, one per field.</summary>
    public IReadOnlyList<ColumnMatch> Columns { get; }

    /// <summary>Required fields with no column. When not empty, <see cref="Rows"/> is empty.</summary>
    public IReadOnlyList<Field> MissingFields { get; }

    /// <summary>The prices read.</summary>
    public IReadOnlyList<PriceRow> Rows { get; }

    /// <summary>Rows that looked like data but could not be imported.</summary>
    public IReadOnlyList<RowProblem> Problems { get; }

    /// <summary>
    /// Values in the optional columns (pack size, barcode, VAT rate) that could not be read. Each row named here was still
    /// imported, with that value left null.
    /// </summary>
    public IReadOnlyList<RowProblem> Warnings { get; }

    /// <summary>Rows ignored without a problem: blank rows, title rows, repeated headers, section headings.</summary>
    public int SkippedRows { get; }

    /// <summary>True when every required column was found. Individual rows may still have <see cref="Problems"/>.</summary>
    public bool Succeeded => MissingFields.Count == 0;

    /// <summary>The column a field was read from, if one was found.</summary>
    public ColumnMatch? ColumnFor(Field field) => Columns.FirstOrDefault(c => c.Field == field);
}

/// <summary>
/// The file is bigger than <see cref="ImportOptions.MaxBytes"/> or has more rows than <see cref="ImportOptions.MaxRows"/>, or an
/// XLSX file would expand to more than <see cref="ImportOptions.MaxBytes"/> × 10 when uncompressed (a "zip bomb"). Nothing is imported.
/// </summary>
/// <remarks>In a web API, map it to 413 Content Too Large. It derives from <see cref="IOException"/>, like <see cref="InvalidDataException"/>.</remarks>
public sealed class PriceListTooLargeException : IOException
{
    /// <summary>Creates the exception.</summary>
    public PriceListTooLargeException()
        : this("The price list is too large.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public PriceListTooLargeException(string message)
        : base(message)
    {
        LimitName = string.Empty;
    }

    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public PriceListTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
        LimitName = string.Empty;
    }

    internal PriceListTooLargeException(string limitName, long limit, string message)
        : base(message)
    {
        LimitName = limitName;
        Limit = limit;
    }

    /// <summary>The <see cref="ImportOptions"/> setting that was exceeded: "MaxBytes" or "MaxRows".</summary>
    public string LimitName { get; }

    /// <summary>That setting's value: bytes for MaxBytes (the uncompressed limit for a zip bomb), rows for MaxRows.</summary>
    public long Limit { get; }
}
