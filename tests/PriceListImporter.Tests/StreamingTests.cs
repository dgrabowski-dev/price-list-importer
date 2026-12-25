using System.Globalization;
using System.Text;
using PriceListImporter.Reading;

namespace PriceListImporter.Tests;

/// <summary>Tests that measure memory or count temporary files must not run beside other tests.</summary>
[CollectionDefinition(nameof(NotParallel), DisableParallelization = true)]
public sealed class NotParallel;

[Collection(nameof(NotParallel))]
public sealed class StreamingTests
{
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static TheoryData<string> Files_both_ways_must_agree_on => new(
        "sample northwind-electrical.csv", "sample harbour-plumbing.csv", "sample brennerei-werkzeug.csv",
        "large messy csv", "large messy csv, other columns", "large messy csv, no description required",
        "semicolons and decimal commas in windows-1252", "utf-16 with a byte-order mark", "headerless csv",
        "missing a price column", "rows wider later on, other columns", "xlsx", "xlsx, not seekable", "xlsx, other columns");

    [Theory]
    [MemberData(nameof(Files_both_ways_must_agree_on))]
    public async Task Streaming_gives_the_same_result_as_reading_the_whole_file(string file)
    {
        var (bytes, options, seekable) = Make(file);

        var whole = PriceListReader.Read(new MemoryStream(bytes), options);
        await using var streamed = await PriceListReader.OpenAsync(seekable ? new MemoryStream(bytes) : new ForwardOnlyStream(bytes, chunkSize: 7000), options, TestContext.Current.CancellationToken);
        var entries = await ToListAsync(streamed);

        Assert.Equal(whole.Source, streamed.Source);
        Assert.Equal(whole.Columns, streamed.Columns);
        Assert.Equal(whole.MissingFields, streamed.MissingFields);
        Assert.Equal(whole.Rows.Select(Describe), entries.Where(e => e.IsImported).Select(e => Describe(e.Row!)));
        Assert.Equal(whole.Problems.Select(Describe), entries.Where(e => !e.IsImported).Select(e => Describe(e.Problem!)));
        Assert.Equal(whole.Warnings.Select(Describe), entries.SelectMany(e => e.Warnings).Select(Describe));
        Assert.Equal(whole.SkippedRows, streamed.SkippedRows);
        Assert.True(whole.Rows.Count > 0 || whole.MissingFields.Count > 0, "The file should test something.");
    }

    [Fact]
    public async Task Each_entry_is_either_a_price_or_the_reason_it_was_rejected()
    {
        var csv = "Code,Description,Price,Barcode\nA1,Widget,1.00,123\nA2,Gadget,POA,\nA3,Gizmo,3.00,\n";

        await using var list = await PriceListReader.OpenAsync(new MemoryStream(Encoding.UTF8.GetBytes(csv)), cancellationToken: TestContext.Current.CancellationToken);
        var entries = await ToListAsync(list);

        Assert.Equal([2, 3, 4], entries.Select(e => e.SourceRow));
        Assert.True(entries[0].IsImported);
        Assert.Equal(ProblemKind.InvalidBarcode, Assert.Single(entries[0].Warnings).Kind);
        Assert.False(entries[1].IsImported);
        Assert.Equal(ProblemKind.UnreadablePrice, entries[1].Problem!.Kind);
        Assert.Empty(entries[2].Warnings);
    }

    [Fact]
    public async Task The_columns_are_known_before_any_row_is_read()
    {
        var bytes = Encoding.UTF8.GetBytes(MessyCsv(rows: 50_000));
        var stream = new ForwardOnlyStream(bytes, chunkSize: 4096);

        await using var list = await PriceListReader.OpenAsync(stream, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(list.Succeeded);
        Assert.Equal("D", list.ColumnFor(Field.Price)!.ColumnLetter);
        Assert.True(stream.BytesRead < bytes.Length / 20, $"Opening read {stream.BytesRead:N0} of {bytes.Length:N0} bytes."); // the first 64 KB and a few rows more
    }

    [Fact]
    public async Task Memory_stays_flat_while_a_large_file_streams()
    {
        const int Rows = 300_000;
        var cancellationToken = TestContext.Current.CancellationToken;

        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var whole = await PriceListReader.ReadAsync(new GeneratedCsv(Rows), cancellationToken: cancellationToken);
        var heldByRead = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        Assert.Equal(Rows, whole.Rows.Count);
        whole = null;

        baseline = GC.GetTotalMemory(forceFullCollection: true);
        long heldByStream = 0;
        var count = 0;
        await using (var list = await PriceListReader.OpenAsync(new GeneratedCsv(Rows), cancellationToken: cancellationToken))
        {
            await foreach (var entry in list.ReadRowsAsync(cancellationToken))
            {
                if (++count == Rows * 9 / 10)
                {
                    heldByStream = GC.GetTotalMemory(forceFullCollection: true) - baseline;
                }
            }
        }

        Assert.Equal(Rows, count);
        GC.KeepAlive(whole);

        // What is left is the part codes seen so far, for duplicate detection: under 100 bytes a row, as documented, and a
        // fraction of what Read's result holds, before even counting the whole file Read has in memory while it parses.
        var message = $"Read held {heldByRead / 1048576.0:0.0} MB; streaming held {heldByStream / 1048576.0:0.0} MB after {Rows * 9 / 10:N0} rows.";
        Assert.True(heldByStream < Rows * 9 / 10 * 100L, message);
        Assert.True(heldByStream < heldByRead / 3, message);
    }

    [Fact]
    public async Task MaxRows_stops_the_stream_when_it_is_reached()
    {
        var bytes = Encoding.UTF8.GetBytes(MessyCsv(rows: 2_000));
        var cancellationToken = TestContext.Current.CancellationToken;
        var returned = 0;

        var error = await Assert.ThrowsAsync<PriceListTooLargeException>(async () =>
        {
            await using var list = await PriceListReader.OpenAsync(new MemoryStream(bytes), new ImportOptions { MaxRows = 1_000 }, cancellationToken);
            await foreach (var entry in list.ReadRowsAsync(cancellationToken))
            {
                returned++;
            }
        });

        Assert.Equal(nameof(ImportOptions.MaxRows), error.LimitName);
        Assert.InRange(returned, 900, 1_000);
    }

    [Fact]
    public async Task MaxBytes_stops_a_stream_that_does_not_say_how_long_it_is()
    {
        var bytes = Encoding.UTF8.GetBytes(MessyCsv(rows: 20_000));
        var cancellationToken = TestContext.Current.CancellationToken;

        var error = await Assert.ThrowsAsync<PriceListTooLargeException>(async () =>
        {
            await using var list = await PriceListReader.OpenAsync(new ForwardOnlyStream(bytes, chunkSize: 8192), new ImportOptions { MaxBytes = bytes.Length / 2 }, cancellationToken);
            await foreach (var entry in list.ReadRowsAsync(cancellationToken))
            {
            }
        });

        Assert.Equal(nameof(ImportOptions.MaxBytes), error.LimitName);
    }

    [Fact]
    public async Task A_seekable_stream_over_MaxBytes_is_refused_unread()
    {
        var stream = new MemoryStream(new byte[2_000]);

        await Assert.ThrowsAsync<PriceListTooLargeException>(() => PriceListReader.OpenAsync(stream, new ImportOptions { MaxBytes = 1_000 }, TestContext.Current.CancellationToken));

        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public async Task Cancelling_stops_the_rows()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var list = await PriceListReader.OpenAsync(new MemoryStream(Encoding.UTF8.GetBytes(MessyCsv(rows: 5_000))), cancellationToken: cancellation.Token);
        var returned = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var entry in list.ReadRowsAsync(cancellation.Token))
            {
                if (++returned == 10)
                {
                    await cancellation.CancelAsync();
                }
            }
        });

        Assert.Equal(10, returned);
    }

    [Fact]
    public async Task The_rows_can_be_read_once()
    {
        await using var list = await PriceListReader.OpenAsync(new MemoryStream(Encoding.UTF8.GetBytes(MessyCsv(rows: 10))), cancellationToken: TestContext.Current.CancellationToken);
        await ToListAsync(list);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ToListAsync(list));
    }

    [Fact]
    public async Task Without_the_required_columns_there_are_no_rows()
    {
        await using var list = await PriceListReader.OpenAsync(new MemoryStream(Encoding.UTF8.GetBytes("Name,Colour\nWidget,Red\nGadget,Blue\n")), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(list.Succeeded);
        Assert.Contains(Field.Price, list.MissingFields);
        Assert.Empty(await ToListAsync(list));
    }

    [Fact]
    public async Task A_legacy_xls_file_is_refused()
    {
        var xls = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

        await Assert.ThrowsAsync<NotSupportedException>(() => PriceListReader.OpenAsync(new MemoryStream(xls), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_callers_stream_stays_open()
    {
        var csv = new MemoryStream(Encoding.UTF8.GetBytes(MessyCsv(rows: 10)));
        var xlsx = new MemoryStream(MessyXlsx(rows: 10));

        foreach (var stream in new[] { csv, xlsx })
        {
            await using (var list = await PriceListReader.OpenAsync(stream, cancellationToken: TestContext.Current.CancellationToken))
            {
                await ToListAsync(list);
            }

            Assert.True(stream.CanRead);
        }
    }

    [Fact]
    public async Task A_non_seekable_xlsx_stream_is_copied_to_a_temporary_file_that_is_deleted()
    {
        var before = TemporaryCopies();
        await using (var list = await PriceListReader.OpenAsync(new ForwardOnlyStream(MessyXlsx(rows: 200)), cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.Single(TemporaryCopies().Except(before));
            Assert.NotEmpty(await ToListAsync(list));
        }

        Assert.Empty(TemporaryCopies().Except(before));
    }

    [Fact]
    public async Task OpenFileAsync_closes_the_file_when_disposed()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".csv");
        await File.WriteAllTextAsync(path, MessyCsv(rows: 100), TestContext.Current.CancellationToken);
        try
        {
            await using (var list = await PriceListReader.OpenFileAsync(path, cancellationToken: TestContext.Current.CancellationToken))
            {
                Assert.NotEmpty(await ToListAsync(list));
            }

            File.Delete(path); // fails while the file is open
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_windows_1252_byte_after_64_KB_of_plain_text_still_reads_as_its_character()
    {
        var text = new StringBuilder("Code,Description,Price\n");
        for (var i = 0; text.Length < 100_000; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"A{i},Plain widget {i},1.00\n");
        }

        text.Append("Z1,Pipe £ cutter,9.99\n");
        var bytes = Windows1252.GetBytes(text.ToString());

        await using var list = await PriceListReader.OpenAsync(new ForwardOnlyStream(bytes, chunkSize: 5000), cancellationToken: TestContext.Current.CancellationToken);
        var last = (await ToListAsync(list))[^1];

        Assert.Equal("Pipe £ cutter", last.Row!.Description);
        Assert.Equal("utf-8", list.Source.Encoding); // decided from the first 64 KB
    }

    [Fact]
    public void The_csv_parser_gives_the_same_rows_however_the_text_is_split()
    {
        const string Text = "a,\"b,\"\"c\"\"\r\nd\",e\r\n\"\"\"\",\r\r\n,x\n\"unclosed";
        var whole = Parse(Text, Text.Length);

        for (var chunk = 1; chunk <= 8; chunk++)
        {
            Assert.Equal(whole, Parse(Text, chunk));
        }

        static List<string> Parse(string text, int chunk)
        {
            var parser = new CsvRowParser(',');
            var rows = new List<RawRow>();
            for (var i = 0; i < text.Length; i += chunk)
            {
                parser.Feed(text, i, Math.Min(chunk, text.Length - i), rows);
            }

            parser.Complete(rows);
            return rows.Select(r => r.Number + ":" + string.Join("|", r.Cells.Select(c => c.Text))).ToList();
        }
    }

    private static async Task<List<PriceListEntry>> ToListAsync(StreamedPriceList list)
    {
        var entries = new List<PriceListEntry>();
        await foreach (var entry in list.ReadRowsAsync(TestContext.Current.CancellationToken))
        {
            entries.Add(entry);
        }

        return entries;
    }

    private static string[] TemporaryCopies() => Directory.GetFiles(Path.GetTempPath(), "PriceListImporter-*");

    private static string Describe(PriceRow row) => string.Create(CultureInfo.InvariantCulture,
        $"{row.SourceRow}|{row.PartCode}|{row.Description}|{row.Price}|{row.Currency}|{row.PackSize}|{row.Barcode}|{row.VatRate}|{row.Brand}|{string.Join(";", row.OtherColumns.Select(c => c.Key + "=" + c.Value))}");

    private static string Describe(RowProblem problem) => $"{problem.SourceRow}|{problem.Kind}|{problem.Message}|{string.Join(";", problem.Values)}";

    private static (byte[] Bytes, ImportOptions? Options, bool Seekable) Make(string file) => file switch
    {
        _ when file.StartsWith("sample ", StringComparison.Ordinal) => (File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "samples", file["sample ".Length..])), null, false),
        "large messy csv" => (Encoding.UTF8.GetBytes(MessyCsv(rows: 5_000)), null, false),
        "large messy csv, other columns" => (Encoding.UTF8.GetBytes(MessyCsv(rows: 5_000)), new ImportOptions { IncludeOtherColumns = true }, true),
        "large messy csv, no description required" => (Encoding.UTF8.GetBytes(MessyCsv(rows: 3_000)), new ImportOptions { RequireDescription = false }, false),
        "semicolons and decimal commas in windows-1252" => (Windows1252.GetBytes(MessyCsv(rows: 4_000).Replace(',', ';').Replace(".", ",", StringComparison.Ordinal).Replace("Code", "Code €", StringComparison.Ordinal)), null, false),
        "utf-16 with a byte-order mark" => ([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(MessyCsv(rows: 2_000))], null, false),
        "headerless csv" => (Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 3_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"WX-{i},Copper pipe {i}mm x 3m,{i % 90}.{i % 100:00}\n")))), null, false),
        "missing a price column" => (Encoding.UTF8.GetBytes("Name,Colour\n" + string.Concat(Enumerable.Range(0, 500).Select(i => $"Widget {i},Red\n"))), null, false),
        "rows wider later on, other columns" => (Encoding.UTF8.GetBytes(MessyCsv(rows: 3_000) + "LATE-1,Late arrival,5.00,1,,20%,Acme,Blue,Extra,Wider still\n"), new ImportOptions { IncludeOtherColumns = true }, false),
        "xlsx" => (MessyXlsx(rows: 2_000), null, true),
        "xlsx, not seekable" => (MessyXlsx(rows: 2_000), null, false),
        "xlsx, other columns" => (MessyXlsx(rows: 1_000), new ImportOptions { IncludeOtherColumns = true }, false),
        _ => throw new ArgumentOutOfRangeException(nameof(file), file, null),
    };

    /// <summary>Everything a supplier's file does wrong, repeated: titles, section headings, repeated headers, bad and duplicate rows, quoting.</summary>
    private static string MessyCsv(int rows)
    {
        var text = new StringBuilder("Northwind Electrical Ltd,,,\r\nPrice list,,,\r\n,,,\r\nCode,Description,Pack,Trade Price (£),Barcode,VAT,Brand,Colour\r\n");
        for (var i = 0; i < rows; i++)
        {
            text.Append((i % 10) switch // integers only, so no culture is involved
            {
                _ when i % 997 == 500 => "CABLE & FLEX\r\n",
                _ when i % 1000 == 999 => "Code,Description,Pack,Trade Price (£),Barcode,VAT,Brand,Colour\r\n",
                1 => $"NW-{i},\"Cable tie, {i}mm \"\"heavy\"\"\",Pack of {i % 50 + 1},£{i % 300}.{i % 100:00},5012345678900,20%,Acme,Red\r\n",
                2 => $"NW-{i},\"Two-line\ndescription {i}\",x{i % 12 + 1},POA,,S,,\r\n",
                3 => $"NW-{i - 3},Duplicate of an earlier code,10,1.{i % 100:00},12345,ZERO,Bolt,\r\n",
                4 => $",No code here,1,2.50,,,,\r\n",
                5 => $"NW-{i},Refund line,1,(3.20),,,,\r\n",
                6 => $"NW-{i},,1,4.00,,,,Green\r\n",
                7 => $"NW-{i},Bad pack and VAT,dozen,{i % 70}.99,96385074,lots,Acme,\r\n",
                _ => $"NW-{i},Item {i} widget,{i % 20 + 1},{i % 500}.{i % 100:00},,5%,Bolt,Black\r\n",
            });
        }

        return text.ToString();
    }

    private static byte[] MessyXlsx(int rows)
    {
        var data = new List<object?[]> { new object?[] { "Northwind Electrical Ltd" }, Array.Empty<object?>(), new object?[] { "Code", "Description", "Pack", "Price", "Barcode", "Colour" } };
        for (var i = 0; i < rows; i++)
        {
            data.Add((i % 7) switch
            {
                1 => ["NW-" + i, "Widget " + i, 10m, "POA", null, "Red"],
                2 => ["NW-" + (i - 2), "Duplicate", 5m, 1.5m, 5012345678900m, null],
                3 => [null, null, "FIXINGS", null, null, null],
                4 => ["NW-" + i, "Bad barcode", "x6", 2.25m, "123", "Blue"],
                _ => ["NW-" + i, "Item " + i, (decimal)(i % 12 + 1), Math.Round(i % 400 + 0.49m, 2), 96385074m, "Black"],
            });
        }

        return Files.Xlsx(Files.Sheet("Prices", [.. data]));
    }

    /// <summary>A large CSV made as it is read, so the test itself never holds the file: like a big upload arriving.</summary>
    private sealed class GeneratedCsv(int rows) : Stream
    {
        private byte[] pending = Encoding.UTF8.GetBytes("Code,Description,Pack,Price\n");
        private int offset;
        private int next;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (offset == pending.Length)
            {
                if (next == rows)
                {
                    return 0;
                }

                var block = new StringBuilder();
                for (var end = Math.Min(rows, next + 500); next < end; next++)
                {
                    block.Append(CultureInfo.InvariantCulture, $"PX-{next:000000},Item {next} widget size {next % 40} mm,{next % 5 + 1},{next % 5000 / 7m:0.00}\n");
                }

                (pending, offset) = (Encoding.UTF8.GetBytes(block.ToString()), 0);
            }

            var n = Math.Min(buffer.Length, pending.Length - offset);
            pending.AsSpan(offset, n).CopyTo(buffer);
            offset += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
