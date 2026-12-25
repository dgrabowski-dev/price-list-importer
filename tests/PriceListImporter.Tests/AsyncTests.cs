using System.Text;

namespace PriceListImporter.Tests;

public sealed class AsyncTests
{
    private const string Csv = "Code,Description,Price\nA1,Widget,1.50\nA2,Gadget,2.75\n";

    [Fact]
    public async Task ReadAsync_gives_the_same_result_as_Read()
    {
        var expected = Files.Csv(Csv);

        var actual = await PriceListReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(Csv)), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Equal(expected.Columns, actual.Columns);
        Assert.Equal(expected.Source, actual.Source);
    }

    [Fact]
    public async Task ReadAsync_reads_xlsx_from_a_stream_that_cannot_seek()
    {
        var bytes = Files.Xlsx(Files.Sheet("Prices", ["SKU", "Name", "Price"], ["S1", "Hammer", 12.5m]));

        var result = await PriceListReader.ReadAsync(new ForwardOnlyStream(bytes), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("xlsx", result.Source.Format);
        Assert.Equal(12.5m, result.Rows.Single().Price);
    }

    [Fact]
    public async Task ReadFileAsync_reads_a_file_from_disk()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, Csv, TestContext.Current.CancellationToken);

            var result = await PriceListReader.ReadFileAsync(path, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(["A1", "A2"], result.Rows.Select(r => r.PartCode));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_cancelled_token_stops_before_reading()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PriceListReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(Csv)), cancellationToken: cancelled.Token));
    }

    [Fact]
    public async Task Cancelling_while_an_upload_is_arriving_stops_the_read()
    {
        using var cancellation = new CancellationTokenSource();
        var upload = new ForwardOnlyStream(Encoding.UTF8.GetBytes(Csv), onFirstRead: cancellation.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PriceListReader.ReadAsync(upload, cancellationToken: cancellation.Token));
    }
}
