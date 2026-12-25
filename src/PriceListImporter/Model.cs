namespace PriceListImporter;

/// <summary>The columns the importer looks for.</summary>
public enum Field
{
    /// <summary>The supplier's code for the item: SKU, part number, stock code.</summary>
    PartCode,

    /// <summary>What the item is.</summary>
    Description,

    /// <summary>The unit price.</summary>
    Price,
}

/// <summary>How a column was identified.</summary>
public enum MatchMethod
{
    /// <summary>Its header matched one of the field's synonyms.</summary>
    Header,

    /// <summary>No header matched, so the column was chosen by what its values look like.</summary>
    Content,
}

/// <summary>Why a row was not imported.</summary>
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
public sealed record PriceRow(int SourceRow, string PartCode, string Description, decimal Price, string? Currency);

/// <summary>A row that was not imported, with enough detail to fix it at the source.</summary>
/// <param name="SourceRow">The 1-based row number in the file.</param>
/// <param name="Kind">What is wrong.</param>
/// <param name="Message">A sentence that can be shown to the person who sent the file.</param>
/// <param name="Values">The row's raw cell values.</param>
public sealed record RowProblem(int SourceRow, ProblemKind Kind, string Message, IReadOnlyList<string> Values);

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
    internal ImportResult(SourceInfo source, IReadOnlyList<ColumnMatch> columns, IReadOnlyList<Field> missingFields, IReadOnlyList<PriceRow> rows, IReadOnlyList<RowProblem> problems, int skippedRows)
    {
        Source = source;
        Columns = columns;
        MissingFields = missingFields;
        Rows = rows;
        Problems = problems;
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

    /// <summary>Rows ignored without a problem: blank rows, title rows, repeated headers, section headings.</summary>
    public int SkippedRows { get; }

    /// <summary>True when every required column was found. Individual rows may still have <see cref="Problems"/>.</summary>
    public bool Succeeded => MissingFields.Count == 0;

    /// <summary>The column a field was read from, if one was found.</summary>
    public ColumnMatch? ColumnFor(Field field) => Columns.FirstOrDefault(c => c.Field == field);
}
