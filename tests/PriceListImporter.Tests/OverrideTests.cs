namespace PriceListImporter.Tests;

public sealed class OverrideTests
{
    [Fact]
    public void UseColumn_pins_a_field_when_detection_would_choose_another_column()
    {
        const string csv = "Code,Description,List Price,Our Price\nA1,Widget,10.00,8.50\nA2,Gadget,20.00,17.00\n";
        Assert.Equal("List Price", Files.Csv(csv).ColumnFor(Field.Price)!.Header); // detection: an exact synonym

        var result = Files.Csv(csv, new ImportOptions().UseColumn(Field.Price, "D"));

        var price = result.ColumnFor(Field.Price)!;
        Assert.Equal((3, MatchMethod.Override, "Our Price"), (price.Column, price.Method, price.Header));
        Assert.Equal([8.50m, 17.00m], result.Rows.Select(r => r.Price));
    }

    [Fact]
    public void A_pinned_column_is_never_given_to_another_field()
    {
        // Without a header, column A would be chosen as the part code by its values.
        const string csv = "WX-1,ALT-1,Copper pipe 15mm,18.40\nWX-2,ALT-2,Copper pipe 22mm,29.95\nWX-3,ALT-3,Elbow 15mm,6.10\n";

        var result = Files.Csv(csv, new ImportOptions().UseColumn(Field.PartCode, "b"));

        Assert.Equal(1, result.ColumnFor(Field.PartCode)!.Column);
        Assert.DoesNotContain(result.Columns, c => c.Column == 0);
        Assert.Equal(["ALT-1", "ALT-2", "ALT-3"], result.Rows.Select(r => r.PartCode));
    }

    [Fact]
    public void UseHeader_picks_a_header_the_synonyms_do_not_know()
    {
        var result = Files.Csv("SKU,Name,Netto €,Brutto €\nS1,Hammer,10.00,12.00\nS2,Saw,20.00,24.00\n", new ImportOptions().UseHeader(Field.Price, "netto €"));

        Assert.Equal(1, result.Source.HeaderRow);
        Assert.Equal(("Netto €", MatchMethod.Override), (result.ColumnFor(Field.Price)!.Header, result.ColumnFor(Field.Price)!.Method));
        Assert.Equal(MatchMethod.Header, result.ColumnFor(Field.PartCode)!.Method);
        Assert.Equal([10.00m, 20.00m], result.Rows.Select(r => r.Price));
    }

    [Fact]
    public void UseHeader_works_on_a_header_recognised_only_by_its_shape()
    {
        var result = Files.Csv("Art.-Nr.;Bezeichnung;Listenpreis;Preis netto\n4711;Schraube M6;0,20;0,12\n4712;Mutter M6;0,09;0,05\n", new ImportOptions().UseHeader(Field.Price, "Preis netto"));

        Assert.Equal(3, result.ColumnFor(Field.Price)!.Column);
        Assert.Equal([0.12m, 0.05m], result.Rows.Select(r => r.Price));
    }

    [Fact]
    public void A_header_that_is_not_in_the_file_makes_the_field_missing_rather_than_guessed()
    {
        var result = Files.Csv("Code,Description,Price\nA1,Widget,1.00\nA2,Gadget,2.00\n", new ImportOptions().UseHeader(Field.Price, "Net Price GBP"));

        Assert.False(result.Succeeded);
        Assert.Equal([Field.Price], result.MissingFields);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("A1")]
    [InlineData("XFE")]
    [InlineData("ABCD")]
    public void UseColumn_rejects_anything_but_a_column_letter(string letter)
    {
        Assert.Throws<ArgumentException>(() => new ImportOptions().UseColumn(Field.Price, letter));
    }

    [Fact]
    public void Two_fields_pinned_to_one_column_are_refused()
    {
        var options = new ImportOptions().UseColumn(Field.Price, "C").UseColumn(Field.PartCode, "C");

        var error = Assert.Throws<ArgumentException>(() => Files.Csv("a,b,c\n", options));
        Assert.Contains("column C", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_override_replaces_an_earlier_one_for_the_same_field()
    {
        var result = Files.Csv("Code,Description,Price,Promo\nA1,Widget,1.00,0.80\n", new ImportOptions().UseColumn(Field.Price, "C").UseHeader(Field.Price, "Promo"));

        Assert.Equal(0.80m, result.Rows.Single().Price);
    }
}
