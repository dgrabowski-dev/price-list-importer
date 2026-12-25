using PriceListImporter.Analysis;
using PriceListImporter.Reading;

namespace PriceListImporter.Tests;

public sealed class OptionalFieldTests
{
    [Fact]
    public void Pack_size_barcode_vat_and_brand_are_read_from_their_headers()
    {
        var result = Files.Csv("""
            Stock Code,Description,Trade Price,Pack,EAN,VAT %,Brand
            NW-100,Cable tie 100mm,2.10,Pack of 100,5012345678900,20%,Northwind
            NW-101,Cable tie 200mm,3.40,50,96385074,5,  Northwind
            """);

        Assert.Empty(result.Warnings);
        var first = result.Rows[0];
        Assert.Equal((100, "5012345678900", 0.2m, "Northwind"), (first.PackSize, first.Barcode, first.VatRate, first.Brand));
        var second = result.Rows[1];
        Assert.Equal((50, "96385074", 0.05m, "Northwind"), (second.PackSize, second.Barcode, second.VatRate, second.Brand));
        Assert.All(result.Columns.Where(c => c.Field >= Field.PackSize), c => Assert.Equal(MatchMethod.Header, c.Method));
    }

    [Fact]
    public void Files_without_the_optional_columns_leave_them_null()
    {
        var row = Files.Csv("Code,Description,Price\nA1,Widget,1.00\n").Rows.Single();

        Assert.Equal((null, null, null, null), (row.PackSize, row.Barcode, row.VatRate, row.Brand));
        Assert.Empty(row.OtherColumns);
    }

    [Fact]
    public void An_unreadable_optional_value_is_a_warning_and_the_row_is_still_imported()
    {
        var result = Files.Csv("""
            Code,Description,Price,Pack,Barcode,VAT
            A1,Widget,1.00,1 x 10,5012345678901,lots
            """);

        var row = Assert.Single(result.Rows);
        Assert.Equal((null, null, null), (row.PackSize, row.Barcode, row.VatRate));
        Assert.Empty(result.Problems);
        Assert.Equal([ProblemKind.UnreadablePackSize, ProblemKind.InvalidBarcode, ProblemKind.UnreadableVatRate], result.Warnings.Select(w => w.Kind));
        Assert.Contains("barcode \"5012345678901\" is not a valid GTIN", result.Warnings[1].Message, StringComparison.Ordinal);
        Assert.All(result.Warnings, w => Assert.Equal(2, w.SourceRow));
    }

    [Fact]
    public void Core_headers_win_over_optional_ones_that_share_a_word()
    {
        // "Trade Price ex VAT" names VAT too; "Pack Price" names a pack. Both are the price.
        var vat = Files.Csv("Code,Description,Trade Price ex VAT\nA1,Widget,1.00\n");
        var pack = Files.Csv("Code,Description,Pack Price\nA1,Widget,1.00\n");

        Assert.Equal(2, vat.ColumnFor(Field.Price)!.Column);
        Assert.Null(vat.ColumnFor(Field.VatRate));
        Assert.Equal(2, pack.ColumnFor(Field.Price)!.Column);
        Assert.Null(pack.ColumnFor(Field.PackSize));
    }

    [Fact]
    public void A_barcode_column_without_a_header_is_found_by_its_check_digits()
    {
        var result = Files.Csv("""
            WX-1001,5012345678900,Copper pipe 15mm x 3m,18.40
            WX-1002,96385074,Copper pipe 22mm x 3m,29.95
            WX-1003,036000291452,Elbow 15mm (bag of 10),6.10
            """);

        Assert.Equal(0, result.ColumnFor(Field.PartCode)!.Column);
        var barcode = result.ColumnFor(Field.Barcode)!;
        Assert.Equal((1, MatchMethod.Content), (barcode.Column, barcode.Method));
        Assert.Equal(["5012345678900", "96385074", "036000291452"], result.Rows.Select(r => r.Barcode));
    }

    [Fact]
    public void Optional_fields_never_take_a_column_the_core_fields_chose_in_1_0()
    {
        // 1.0 chose "EAN Code" as the part code (a partial "code" match, first by column). It still does, and the barcode shares it.
        var result = Files.Csv("EAN Code,Our Ref,Description,Price\n5012345678900,R-1,Widget,1.00\n96385074,R-2,Gadget,2.00\n");

        Assert.Equal(0, result.ColumnFor(Field.PartCode)!.Column);
        Assert.Equal(0, result.ColumnFor(Field.Barcode)!.Column);
        Assert.Equal(["5012345678900", "96385074"], result.Rows.Select(r => r.PartCode));
        Assert.Equal(["5012345678900", "96385074"], result.Rows.Select(r => r.Barcode));
    }

    [Fact]
    public void When_the_only_code_is_the_ean_it_is_also_the_part_code()
    {
        var result = Files.Csv("EAN,Description,Price\n5012345678900,Widget,1.00\n96385074,Gadget,2.00\n");

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.ColumnFor(Field.PartCode)!.Column);
        Assert.Equal(0, result.ColumnFor(Field.Barcode)!.Column);
        Assert.Equal(["5012345678900", "96385074"], result.Rows.Select(r => r.PartCode));
    }

    [Fact]
    public void Excel_number_cells_are_read_including_a_upc_that_lost_its_leading_zero()
    {
        var bytes = Files.Xlsx(Files.Sheet("Prices", ["SKU", "Name", "Price", "UPC", "VAT rate", "Pack size"], ["S1", "Hammer", 12.5m, 36000291452m, 0.2m, 6m]));

        var row = Files.Bytes(bytes).Rows.Single();

        Assert.Equal(("036000291452", 0.2m, 6), (row.Barcode, row.VatRate, row.PackSize));
    }

    [Fact]
    public void Other_columns_are_kept_when_asked_for()
    {
        const string csv = "Code,Description,Price,Colour,Weight,Colour\nA1,Widget,1.00,Red,,Dark red\n";

        var row = Files.Csv(csv, new ImportOptions { IncludeOtherColumns = true }).Rows.Single();

        Assert.Equal(new Dictionary<string, string> { ["Colour"] = "Red", ["Colour (F)"] = "Dark red" }, row.OtherColumns);
        Assert.Empty(Files.Csv(csv).Rows.Single().OtherColumns);
    }

    [Fact]
    public void Without_a_header_other_columns_are_keyed_by_column_letter()
    {
        var row = Files.Csv("WX-1,Copper pipe 15mm,18.40,blue\nWX-2,Copper pipe 22mm,29.95,green\n", new ImportOptions { IncludeOtherColumns = true }).Rows[0];

        Assert.Equal("blue", row.OtherColumns["D"]);
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("Pack of 10", 10)]
    [InlineData("10 pcs", 10)]
    [InlineData("x12", 12)]
    [InlineData("100/box", 100)]
    [InlineData("1 x 10", null)]
    [InlineData("2.5", null)]
    [InlineData("0", null)]
    [InlineData("each", null)]
    public void Pack_sizes(string text, int? expected)
    {
        Assert.Equal(expected is not null, OptionalValues.TryParsePackSize(new Cell(text), out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("5012345678900", "5012345678900")] // EAN-13
    [InlineData("5 012345 678900", "5012345678900")]
    [InlineData("96385074", "96385074")] // EAN-8
    [InlineData("036000291452", "036000291452")] // UPC-A
    [InlineData("10012345678902", "10012345678902")] // GTIN-14
    [InlineData("5012345678901", null)] // wrong check digit
    [InlineData("50123456789", null)] // 11 digits as text: not padded
    [InlineData("00000000", null)]
    [InlineData("5.01235E+12", null)] // what Excel's CSV export makes of a long number
    public void Barcodes(string text, string? expected)
    {
        Assert.Equal(expected is not null, OptionalValues.TryParseBarcode(new Cell(text), out var gtin));
        Assert.Equal(expected, gtin);
    }

    [Theory]
    [InlineData("20%", "0.2")]
    [InlineData("20", "0.2")]
    [InlineData("17.5%", "0.175")]
    [InlineData("0.05", "0.05")]
    [InlineData("Z", "0")]
    [InlineData("Exempt", "0")]
    [InlineData("S", null)] // a code for the standard rate: no rate in the file, but not an error
    public void Vat_rates(string text, string? expected)
    {
        Assert.True(OptionalValues.TryParseVatRate(new Cell(text), out var rate));
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), rate);
    }

    [Theory]
    [InlineData("lots")]
    [InlineData("150%")]
    [InlineData("-5%")]
    [InlineData("£20")]
    public void Unreadable_vat_rates(string text)
    {
        Assert.False(OptionalValues.TryParseVatRate(new Cell(text), out _));
    }
}
