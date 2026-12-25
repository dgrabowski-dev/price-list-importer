using PriceListImporter.Analysis;
using PriceListImporter.Reading;

namespace PriceListImporter.Tests;

public sealed class PriceParserTests
{
    [Theory]
    [InlineData("12.50", '.', "12.50", null)]
    [InlineData("12,50", '.', "12.50", null)] // a single comma with two digits after is a decimal comma, whatever the column says
    [InlineData("£1,234.50", '.', "1234.50", "GBP")]
    [InlineData("1.234,50 €", ',', "1234.50", "EUR")]
    [InlineData("EUR 12.50", '.', "12.50", "EUR")]
    [InlineData("12,50 zł", ',', "12.50", "PLN")]
    [InlineData("1 234,50", ',', "1234.50", null)]
    [InlineData("1\u00A0234,50", ',', "1234.50", null)] // non-breaking space, as French and Polish exports use
    [InlineData("1'234.50", '.', "1234.50", null)] // Swiss
    [InlineData("1.234.567", '.', "1234567", null)]
    [InlineData("1,234", '.', "1234", null)] // ambiguous: the column uses '.' for decimals, so this comma groups thousands
    [InlineData("1,234", ',', "1.234", null)] // ...and here the column uses ',' for decimals
    [InlineData("(3.20)", '.', "-3.20", null)]
    [InlineData("-3.20", '.', "-3.20", null)]
    [InlineData("7", '.', "7", null)]
    public void Parses_the_formats_suppliers_send(string text, char columnDecimal, string expected, string? currency)
    {
        Assert.True(PriceParser.TryParse(new Cell(text), columnDecimal, out var value, out var parsedCurrency));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
        Assert.Equal(currency, parsedCurrency);
    }

    [Theory]
    [InlineData("POA")]
    [InlineData("call for price")]
    [InlineData("TBC")]
    [InlineData("12.50 each")]
    [InlineData("12.")]
    [InlineData("£")]
    [InlineData("")]
    public void Rejects_text_that_is_not_a_price(string text)
    {
        Assert.False(PriceParser.TryParse(new Cell(text), '.', out _, out _));
    }

    [Fact]
    public void Numeric_xlsx_cells_are_invariant_whatever_the_column_separator()
    {
        Assert.True(PriceParser.TryParse(new Cell("1234.5", IsNumber: true), ',', out var value, out _));
        Assert.Equal(1234.5m, value);
    }
}
