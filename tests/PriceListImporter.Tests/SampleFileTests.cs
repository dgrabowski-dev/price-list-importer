namespace PriceListImporter.Tests;

/// <summary>The files in /samples, read end to end from disk.</summary>
public sealed class SampleFileTests
{
    private static ImportResult Read(string name) => PriceListReader.ReadFile(Path.Combine(AppContext.BaseDirectory, "samples", name));

    [Fact]
    public void Northwind_electrical()
    {
        var result = Read("northwind-electrical.csv");

        Assert.Equal(4, result.Source.HeaderRow);
        Assert.Equal(["NW-100", "NW-101", "NW-102", "NW-200", "NW-203", "NW-300", "NW-301", "NW-302"], result.Rows.Select(r => r.PartCode));
        Assert.Equal(1089.00m, result.Rows.Single(r => r.PartCode == "NW-200").Price);
        Assert.All(result.Rows, r => Assert.Equal("GBP", r.Currency)); // from the header "Trade Price (£)"
        Assert.Equal(
            [ProblemKind.UnreadablePrice, ProblemKind.MissingPrice, ProblemKind.DuplicatePartCode],
            result.Problems.Select(p => p.Kind));
    }

    [Fact]
    public void Brennerei_werkzeug()
    {
        var result = Read("brennerei-werkzeug.csv");

        Assert.Equal((';', ','), (result.Source.Delimiter, result.Source.DecimalSeparator));
        Assert.Equal(3, result.ColumnFor(Field.Price)!.Column); // "VE" (pack size) is numeric too, but has no decimals
        Assert.Equal(1249.00m, result.Rows.Single(r => r.PartCode == "BW-6100").Price);
        Assert.All(result.Rows, r => Assert.Equal("EUR", r.Currency));
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void Harbour_plumbing()
    {
        var result = Read("harbour-plumbing.csv");

        Assert.Equal("windows-1252", result.Source.Encoding);
        Assert.Null(result.Source.HeaderRow);
        Assert.Equal(5, result.Rows.Count);
        Assert.Equal("Copper pipe 15mm, 3m length", result.Rows[0].Description);
        Assert.All(result.Rows, r => Assert.Equal("GBP", r.Currency));
    }
}
