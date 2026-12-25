using PriceListImporter.Analysis;
using PriceListImporter.Reading;

namespace PriceListImporter;

/// <summary>Reads a supplier price list from CSV or XLSX.</summary>
public static class PriceListReader
{
    /// <summary>Reads a file. The format comes from its content, not its extension, because suppliers rename files.</summary>
    /// <param name="path">Path to a .csv, .txt, .tsv or .xlsx file.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    public static ImportResult ReadFile(string path, ImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return Read(stream, options);
    }

    /// <summary>Reads a price list from a stream, detecting CSV or XLSX from the first bytes.</summary>
    /// <param name="stream">The file's content. It does not need to be seekable.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    /// <exception cref="NotSupportedException">The stream is a legacy binary .xls workbook.</exception>
    public static ImportResult Read(Stream stream, ImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new ImportOptions();
        options.Validate();

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))
        {
            throw new NotSupportedException("This is a legacy .xls workbook. Save it as .xlsx or CSV and try again.");
        }

        if (bytes.StartsWith("PK\x03\x04"u8))
        {
            buffer.Position = 0;
            var (rows, sheet) = XlsxSource.Read(buffer, options.SheetName);
            return Importer.Import(rows, options, format: "xlsx", encoding: null, delimiter: null, sheet);
        }

        var (text, encoding) = TextDecoder.Decode(bytes);
        var (csvRows, delimiter) = CsvSource.Parse(text, options.Delimiter);
        return Importer.Import(csvRows, options, format: "csv", encoding, delimiter, sheet: null);
    }
}
