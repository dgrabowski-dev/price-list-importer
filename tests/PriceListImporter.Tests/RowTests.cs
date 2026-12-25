namespace PriceListImporter.Tests;

public sealed class RowTests
{
    private const string Messy = """
        Part No,Description,Price
        FX-1,Wall plug brown (100),1.95

        FIXINGS - SCREWS,,
        FX-2,Wood screw 4x40 (200),POA
        FX-3,Wood screw 4x50 (200),
        ,Wood screw 5x60 (200),6.30
        FX-4,Masonry bit 6mm,-2.00
        FX-1,Wall plug brown (100),1.99
        Part No,Description,Price
        FX-5,Masonry bit 8mm,3.15
        FX-6,,1.00
        """;

    [Fact]
    public void Every_unreadable_row_is_reported_with_its_row_number_and_reason()
    {
        var result = Files.Csv(Messy);

        Assert.Equal(
            [
                (5, ProblemKind.UnreadablePrice),
                (6, ProblemKind.MissingPrice),
                (7, ProblemKind.MissingPartCode),
                (8, ProblemKind.NegativePrice),
                (9, ProblemKind.DuplicatePartCode),
                (12, ProblemKind.MissingDescription),
            ],
            result.Problems.Select(p => (p.SourceRow, p.Kind)));
        Assert.Equal("Row 5 (FX-2): \"POA\" is not a price.", result.Problems[0].Message);
        Assert.Equal("Row 9: part code FX-1 already appeared on row 2; the first was kept.", result.Problems[4].Message);
        Assert.Equal(["FX-2", "Wood screw 4x40 (200)", "POA"], result.Problems[0].Values);
    }

    [Fact]
    public void Blank_rows_section_headings_and_repeated_headers_are_skipped_silently()
    {
        var result = Files.Csv(Messy);

        Assert.Equal(["FX-1", "FX-5"], result.Rows.Select(r => r.PartCode));
        Assert.Equal(1.95m, result.Rows[0].Price); // the first FX-1 kept
        Assert.Equal(3, result.SkippedRows); // blank line, "FIXINGS - SCREWS", repeated header
    }

    [Fact]
    public void The_default_currency_applies_only_when_a_cell_names_none()
    {
        var result = Files.Csv("Code,Description,Price\nA,Thing one,€5.00\nB,Thing two,6.00\n", new ImportOptions { DefaultCurrency = "GBP" });

        Assert.Equal(["EUR", "GBP"], result.Rows.Select(r => r.Currency));
    }

    [Theory]
    [InlineData("Price (£)", "GBP")]
    [InlineData("Price EUR", "EUR")]
    [InlineData("Europe price", null)]
    [InlineData("Price", null)]
    public void A_currency_in_the_price_header_applies_to_the_column(string header, string? currency)
    {
        var result = Files.Csv($"Code,Description,{header}\nA,Thing one,5.00\nB,Thing two,€6.00\n");

        Assert.Equal([currency, "EUR"], result.Rows.Select(r => r.Currency));
    }

    [Fact]
    public void Part_codes_are_compared_ignoring_case_for_duplicates()
    {
        var result = Files.Csv("Code,Description,Price\nab-1,One,1.00\nAB-1,One again,1.00\n");

        Assert.Single(result.Rows);
        Assert.Equal(ProblemKind.DuplicatePartCode, result.Problems.Single().Kind);
    }
}
