namespace PriceListImporter.Tests;

public sealed class DetectionTests
{
    [Fact]
    public void Finds_the_header_below_title_rows()
    {
        var result = Files.Csv("""
            Northwind Electrical Supplies Ltd
            Trade price list,,valid from 1 January 2027
            ,,
            Stock Code,Item Description,Trade Price (£)
            NW-100,Cable tie 100mm (pack of 100),2.10
            NW-101,Cable tie 200mm (pack of 100),3.40
            """);

        Assert.Equal(4, result.Source.HeaderRow);
        Assert.All(result.Columns, c => Assert.Equal(MatchMethod.Header, c.Method));
        Assert.Equal("Trade Price (£)", result.ColumnFor(Field.Price)!.Header);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(3, result.SkippedRows);
    }

    [Fact]
    public void Columns_can_be_in_any_order_with_extra_columns_around_them()
    {
        var result = Files.Csv("""
            Brand,Price,VAT rate,Part Number,Pack,Description
            Acme,12.00,20%,AC-1,1,Hammer claw 16oz
            Acme,8.50,20%,AC-2,1,Screwdriver set
            """);

        Assert.Equal((1, 3, 5), (result.ColumnFor(Field.Price)!.Column, result.ColumnFor(Field.PartCode)!.Column, result.ColumnFor(Field.Description)!.Column));
        Assert.Equal("AC-2", result.Rows[1].PartCode);
    }

    [Fact]
    public void An_exact_header_beats_a_partial_one()
    {
        var result = Files.Csv("""
            Code,Description,Price (incl. delivery),Unit Price
            A1,Widget,10.00,12.00
            A2,Gadget,20.00,24.00
            """);

        Assert.Equal("Unit Price", result.ColumnFor(Field.Price)!.Header);
        Assert.Equal(1.0, result.ColumnFor(Field.Price)!.Confidence);
    }

    [Fact]
    public void Without_a_header_columns_are_chosen_by_their_values()
    {
        var result = Files.Csv("""
            Spring 2027 prices
            WX-1001,Copper pipe 15mm x 3m,18.40
            WX-1002,Copper pipe 22mm x 3m,29.95
            WX-1003,Elbow 15mm (bag of 10),6.10
            WX-1004,Elbow 22mm (bag of 10),11.25
            """);

        Assert.Null(result.Source.HeaderRow);
        Assert.True(result.Succeeded);
        Assert.All(result.Columns, c => Assert.Equal(MatchMethod.Content, c.Method));
        Assert.Equal([0, 1, 2], result.Columns.OrderBy(c => c.Field).Select(c => c.Column));
        Assert.Equal(4, result.Rows.Count);
        Assert.Contains("of values are prices", result.ColumnFor(Field.Price)!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Numeric_part_codes_are_not_mistaken_for_prices()
    {
        var result = Files.Csv("""
            100234,Bearing 6204-2RS,4.85
            100235,Bearing 6205-2RS,5.10
            100236,Bearing 6206-2RS,6.40
            100237,Bearing 6304-2RS,7.95
            """);

        Assert.Equal(0, result.ColumnFor(Field.PartCode)!.Column);
        Assert.Equal(2, result.ColumnFor(Field.Price)!.Column);
    }

    [Fact]
    public void Headers_and_content_combine_when_only_some_headers_are_known()
    {
        var result = Files.Csv("""
            SKU,Wording on label,Price
            S-1,Garden hose 15m with fittings,19.99
            S-2,Hose reel wall mounted,34.50
            S-3,Spray gun 7 pattern,8.75
            """);

        Assert.Equal(MatchMethod.Header, result.ColumnFor(Field.PartCode)!.Method);
        Assert.Equal(MatchMethod.Content, result.ColumnFor(Field.Description)!.Method);
        Assert.Equal("Wording on label", result.ColumnFor(Field.Description)!.Header);
    }

    [Fact]
    public void A_missing_column_is_reported_and_nothing_is_imported()
    {
        var result = Files.Csv("""
            Part No,Description,Colour
            P1,Paint 5L,White
            P2,Paint 5L,Black
            """);

        Assert.False(result.Succeeded);
        Assert.Equal([Field.Price], result.MissingFields);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void Custom_synonyms_teach_it_a_suppliers_own_headers()
    {
        var options = new ImportOptions();
        options.Synonyms[Field.Price].Add("Preis netto");
        options.Synonyms[Field.PartCode].Add("Art.-Nr.");

        var result = Files.Csv("Art.-Nr.;Bezeichnung;Preis netto\n4711;Schraube M6;0,12\n4712;Mutter M6;0,05\n", options);

        Assert.Equal(MatchMethod.Header, result.ColumnFor(Field.Price)!.Method);
        Assert.Equal(MatchMethod.Header, result.ColumnFor(Field.PartCode)!.Method);
        Assert.Equal(0.12m, result.Rows[0].Price);
    }

    [Fact]
    public void A_header_with_unknown_names_is_recognised_by_its_shape()
    {
        var result = Files.Csv("Art.-Nr.;Bezeichnung;Preis netto\n4711;Schraube M6;0,12\n4712;Mutter M6;0,05\n");

        Assert.Equal(1, result.Source.HeaderRow);
        Assert.All(result.Columns, c => Assert.Equal(MatchMethod.Content, c.Method));
        Assert.Equal(["Art.-Nr.", "Bezeichnung", "Preis netto"], result.Columns.Select(c => c.Header));
        Assert.Empty(result.Problems);
        Assert.Equal(2, result.Rows.Count);
    }

    [Fact]
    public void A_description_is_optional_when_configured()
    {
        var result = Files.Csv("Part No,Price\nP1,1.00\nP2,2.00\n", new ImportOptions { RequireDescription = false });

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(string.Empty, result.Rows[0].Description);
    }
}
