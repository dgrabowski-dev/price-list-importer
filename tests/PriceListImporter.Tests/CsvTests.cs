using System.Text;
using PriceListImporter.Reading;

namespace PriceListImporter.Tests;

public sealed class CsvTests
{
    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('\t')]
    [InlineData('|')]
    public void Detects_the_delimiter(char delimiter)
    {
        var d = delimiter.ToString();
        var result = Files.Csv($"Part No{d}Description{d}Price\nAB-1{d}Widget{d}1.50\nAB-2{d}Gadget{d}2.75\n");

        Assert.Equal(delimiter, result.Source.Delimiter);
        Assert.Equal(2, result.Rows.Count);
    }

    [Fact]
    public void A_european_file_with_commas_in_descriptions_and_prices_still_splits_on_semicolons()
    {
        var result = Files.Csv("Artikelnummer;Description;Price\nM8-40;Bolt, hex, zinc plated;0,45\nM8-50;Bolt, hex, stainless;1,20\nM10-50;Nut, nylon insert;0,30\n");

        Assert.Equal(';', result.Source.Delimiter);
        Assert.Equal(',', result.Source.DecimalSeparator);
        Assert.Equal([0.45m, 1.20m, 0.30m], result.Rows.Select(r => r.Price));
        Assert.Equal("Bolt, hex, zinc plated", result.Rows[0].Description);
    }

    [Fact]
    public void Quoted_fields_can_hold_delimiters_quotes_and_line_breaks()
    {
        var result = Files.Csv("Code,Description,Price\r\nX1,\"Cable, 3 core \"\"heavy\"\" duty\nsold per metre\",4.20\r\nX2,Plug,1.10\r\n");

        Assert.Equal("Cable, 3 core \"heavy\" duty\nsold per metre", result.Rows[0].Description);
        Assert.Equal(4, result.Rows[1].SourceRow); // the line break inside quotes moved the next row down
    }

    [Fact]
    public void Windows_1252_files_from_excel_keep_their_pound_signs()
    {
        var windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        var bytes = windows1252.GetBytes("Part Code,Description,Price\nP-1,Café table,£45.00\nP-2,Chair,€30.00\n");

        var result = Files.Bytes(bytes);

        Assert.Equal("windows-1252", result.Source.Encoding);
        Assert.Equal("Café table", result.Rows[0].Description);
        Assert.Equal(["GBP", "EUR"], result.Rows.Select(r => r.Currency));
    }

    [Theory]
    [InlineData("utf-8 (BOM)")]
    [InlineData("utf-16LE (BOM)")]
    public void Byte_order_marks_are_honoured(string expected)
    {
        var encoding = expected.StartsWith("utf-16", StringComparison.Ordinal) ? Encoding.Unicode : Encoding.UTF8;
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("SKU,Name,Price\nZ-9,Żarówka LED,9.99\n")).ToArray();

        var result = Files.Bytes(bytes);

        Assert.Equal(expected, result.Source.Encoding);
        Assert.Equal("Żarówka LED", result.Rows.Single().Description);
    }

    [Fact]
    public void Row_numbers_count_lines_from_one()
    {
        var (rows, _) = CsvSource.Parse("a,b\n\"multi\nline\",c\nd,e", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([1, 2, 4], rows.Select(r => r.Number));
    }
}
