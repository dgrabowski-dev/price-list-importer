namespace PriceListImporter;

/// <summary>Settings for <see cref="PriceListReader"/>. The defaults suit most UK and European supplier files.</summary>
public sealed class ImportOptions
{
    /// <summary>Header names for each field. Compared ignoring case, spaces and punctuation, so "Part No." matches "partno".</summary>
    public IDictionary<Field, IList<string>> Synonyms { get; } = new Dictionary<Field, IList<string>>
    {
        [Field.PartCode] = ["part code", "part no", "part number", "sku", "item code", "product code", "stock code", "article number", "article no", "cat no", "catalogue number", "catalog number", "mpn", "ref", "reference", "code", "item no", "item number"],
        [Field.Description] = ["description", "desc", "product description", "item description", "product name", "item name", "name", "details", "product", "item"],
        [Field.Price] = ["price", "unit price", "net price", "trade price", "list price", "cost", "unit cost", "price each", "each", "price ex vat", "net", "rrp", "amount"],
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
    }
}
