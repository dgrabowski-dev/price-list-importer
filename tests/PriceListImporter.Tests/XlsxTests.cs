using PriceListImporter.Reading;

namespace PriceListImporter.Tests;

public sealed class XlsxTests
{
    [Fact]
    public void Reads_shared_strings_numbers_and_leaves_gaps_where_cells_are_missing()
    {
        var bytes = Files.Xlsx(Files.Sheet(
            "Prices",
            ["Acme Ltd price list", null, null, null],
            [null, null, null, null],
            ["Product Code", null, "Description", "Net Price"], // column B is empty and absent from the file
            ["AC-1", null, "Hammer", 12.5m],
            ["AC-2", "note", "Saw", 1234.75m],
            [100234, null, "Numeric code", 3m]));

        var result = Files.Bytes(bytes);

        Assert.Equal("xlsx", result.Source.Format);
        Assert.Equal("Prices", result.Source.Sheet);
        Assert.Equal(3, result.Source.HeaderRow);
        Assert.Equal((0, 2, 3), (result.ColumnFor(Field.PartCode)!.Column, result.ColumnFor(Field.Description)!.Column, result.ColumnFor(Field.Price)!.Column));
        Assert.Equal([12.5m, 1234.75m, 3m], result.Rows.Select(r => r.Price));
        Assert.Equal("100234", result.Rows[2].PartCode);
        Assert.Equal([4, 5, 6], result.Rows.Select(r => r.SourceRow));
    }

    [Fact]
    public void Reads_the_first_visible_sheet_unless_one_is_named()
    {
        var bytes = Files.Xlsx(
            Files.HiddenSheet("Lookup", ["x", "y"], ["1", "2"]),
            Files.Sheet("Cover", ["Code", "Description", "Price"], ["C-1", "From cover", 1m]),
            Files.Sheet("Clearance", ["Code", "Description", "Price"], ["K-1", "From clearance", 2m]));

        Assert.Equal("Cover", Files.Bytes(bytes).Source.Sheet);
        Assert.Equal("K-1", Files.Bytes(bytes, new ImportOptions { SheetName = "clearance" }).Rows.Single().PartCode);
    }

    [Fact]
    public void Asking_for_a_sheet_that_does_not_exist_lists_the_ones_that_do()
    {
        var bytes = Files.Xlsx(Files.Sheet("Prices", ["Code", "Description", "Price"]));

        var error = Assert.Throws<ArgumentException>(() => Files.Bytes(bytes, new ImportOptions { SheetName = "2027" }));
        Assert.Contains("Sheets: Prices", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Prices_typed_as_text_in_excel_are_parsed_like_csv()
    {
        var bytes = Files.Xlsx(Files.Sheet("Sheet1", ["SKU", "Name", "Price"], ["S1", "Text price", "£1,250.00"], ["S2", "Number price", 99.99m]));

        Assert.Equal([1250.00m, 99.99m], Files.Bytes(bytes).Rows.Select(r => r.Price));
    }

    [Theory]
    [InlineData("A1", 0)]
    [InlineData("Z9", 25)]
    [InlineData("AA10", 26)]
    [InlineData("AB3", 27)]
    [InlineData("XFD1048576", 16383)]
    public void Column_letters_map_to_indexes(string reference, int index)
    {
        Assert.Equal(index, XlsxRowReader.ColumnIndex(reference));
        Assert.Equal(reference.TrimEnd("0123456789".ToCharArray()), ColumnMatch.ToLetter(index));
    }

    [Fact]
    public void A_legacy_xls_file_gets_a_clear_message()
    {
        byte[] xls = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];

        var error = Assert.Throws<NotSupportedException>(() => Files.Bytes(xls));
        Assert.Contains("Save it as .xlsx or CSV", error.Message, StringComparison.Ordinal);
    }
}
