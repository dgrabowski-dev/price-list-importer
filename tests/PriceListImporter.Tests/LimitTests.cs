using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PriceListImporter.Tests;

public sealed class LimitTests
{
    [Fact]
    public void The_defaults_allow_any_realistic_price_list()
    {
        var options = new ImportOptions();

        Assert.Equal(100L * 1024 * 1024, options.MaxBytes);
        Assert.Equal(1_000_000, options.MaxRows);
    }

    [Fact]
    public void A_file_over_MaxBytes_is_refused()
    {
        var csv = "Code,Description,Price\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"A{i},Widget {i},1.00\n"));

        var error = Assert.Throws<PriceListTooLargeException>(() => Files.Csv(csv, new ImportOptions { MaxBytes = 1000 }));

        Assert.Equal(("MaxBytes", 1000L), (error.LimitName, error.Limit));
    }

    [Fact]
    public void An_oversized_upload_is_not_read_to_the_end()
    {
        var upload = new ForwardOnlyStream(new byte[10_000_000], chunkSize: 4096);

        Assert.Throws<PriceListTooLargeException>(() => PriceListReader.Read(upload, new ImportOptions { MaxBytes = 100_000 }));

        Assert.InRange(upload.BytesRead, 100_000, 100_000 + 4096);
    }

    [Fact]
    public void A_file_on_disk_over_MaxBytes_is_refused_before_it_is_read()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[5000]);

            Assert.Throws<PriceListTooLargeException>(() => PriceListReader.ReadFile(path, new ImportOptions { MaxBytes = 4999 }));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_csv_over_MaxRows_is_refused()
    {
        var csv = "Code,Description,Price\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"A{i},Widget,1.00\n"));

        Assert.Equal(20, Files.Csv(csv, new ImportOptions { MaxRows = 21 }).Rows.Count);
        var error = Assert.Throws<PriceListTooLargeException>(() => Files.Csv(csv, new ImportOptions { MaxRows = 20 }));
        Assert.Equal("MaxRows", error.LimitName);
    }

    [Fact]
    public void An_xlsx_sheet_over_MaxRows_is_refused()
    {
        var rows = new[] { new object?[] { "Code", "Description", "Price" } }.Concat(Enumerable.Range(0, 20).Select(i => new object?[] { $"A{i}", "Widget", 1m })).ToArray();
        var bytes = Files.Xlsx(Files.Sheet("Prices", rows));

        Assert.Throws<PriceListTooLargeException>(() => Files.Bytes(bytes, new ImportOptions { MaxRows = 20 }));
    }

    [Fact]
    public void A_zip_bomb_is_refused_although_the_file_itself_is_small()
    {
        // 20 MB of one repeated character compresses to a few kilobytes.
        var bytes = Files.Xlsx(Files.Sheet("Prices", ["Code", "Description", "Price"], ["A1", new string('x', 20_000_000), 1m]));
        var options = new ImportOptions { MaxBytes = 1_000_000 };
        Assert.True(bytes.Length < options.MaxBytes, $"the test file should be small, not {bytes.Length:N0} bytes");

        var error = Assert.Throws<PriceListTooLargeException>(() => Files.Bytes(bytes, options));

        Assert.Equal(10_000_000L, error.Limit);
        Assert.Contains("zip bomb", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zip_that_hides_its_real_size_cannot_expand_past_what_it_declares()
    {
        // The shared strings declare 1 KB in the zip directory but hold 20 MB. .NET's zip reader stops at the declared size, so the
        // entry reads as truncated XML: a damaged file, reported as one, and never 20 MB in memory.
        var bytes = WithFakedEntrySize(Files.Xlsx(Files.Sheet("Prices", ["Code", "Description", "Price"], ["A1", new string('x', 20_000_000), 1m])), "xl/sharedStrings.xml", fakedSize: 1024);

        var error = Assert.Throws<InvalidDataException>(() => Files.Bytes(bytes, new ImportOptions { MaxBytes = 1_000_000 }));

        Assert.StartsWith("The file is not a valid XLSX workbook, or it is damaged", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zip_that_is_not_a_workbook_is_reported_as_invalid()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open());
            writer.Write("not a spreadsheet");
        }

        Assert.Throws<InvalidDataException>(() => Files.Bytes(stream.ToArray()));
    }

    [Fact]
    public void A_cell_beyond_column_XFD_is_refused_instead_of_padding_millions_of_cells()
    {
        var bytes = XlsxWithCellAt("ZZZZZZ1");

        var error = Assert.Throws<InvalidDataException>(() => Files.Bytes(bytes));

        Assert.Contains("beyond column XFD", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_last_column_XFD_is_still_read()
    {
        var bytes = XlsxWithCellAt("XFD1");

        var result = Files.Bytes(bytes, new ImportOptions { RequireDescription = false });

        Assert.Empty(result.Rows);
    }

    private static byte[] XlsxWithCellAt(string reference)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook(new Sheets());
            var part = workbook.AddNewPart<WorksheetPart>();
            part.Worksheet = new Worksheet(new SheetData(new Row(new Cell { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text("x")) }) { RowIndex = 1 }));
            workbook.Workbook.Sheets!.AppendChild(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = 1, Name = "Sheet1" });
        }

        return stream.ToArray();
    }

    /// <summary>Rewrites one entry's uncompressed size in the zip's local header and central directory, as a crafted zip bomb would.</summary>
    private static byte[] WithFakedEntrySize(byte[] zip, string entryName, uint fakedSize)
    {
        var name = Encoding.ASCII.GetBytes(entryName);
        var patched = (byte[])zip.Clone();
        var found = 0;
        for (var i = 0; i + 46 < patched.Length; i++)
        {
            // Local file header: signature PK\3\4, uncompressed size at +22, name length at +26, name at +30.
            if (patched[i] == 0x50 && patched[i + 1] == 0x4B && patched[i + 2] == 3 && patched[i + 3] == 4 && NameAt(patched, i + 30, BitConverter.ToUInt16(patched, i + 26), name))
            {
                BitConverter.GetBytes(fakedSize).CopyTo(patched, i + 22);
                found++;
            }

            // Central directory header: signature PK\1\2, uncompressed size at +24, name length at +28, name at +46.
            if (patched[i] == 0x50 && patched[i + 1] == 0x4B && patched[i + 2] == 1 && patched[i + 3] == 2 && NameAt(patched, i + 46, BitConverter.ToUInt16(patched, i + 28), name))
            {
                BitConverter.GetBytes(fakedSize).CopyTo(patched, i + 24);
                found++;
            }
        }

        Assert.True(found >= 1, $"entry {entryName} not found");
        using (var check = new ZipArchive(new MemoryStream(patched), ZipArchiveMode.Read))
        {
            Assert.Equal(fakedSize, check.GetEntry(entryName)!.Length);
        }

        return patched;
    }

    private static bool NameAt(byte[] bytes, int offset, int length, byte[] name) =>
        length == name.Length && offset + length <= bytes.Length && bytes.AsSpan(offset, length).SequenceEqual(name);
}
