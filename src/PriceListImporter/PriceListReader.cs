using System.Buffers;
using System.Globalization;
using PriceListImporter.Analysis;
using PriceListImporter.Reading;

namespace PriceListImporter;

/// <summary>Reads a supplier price list from CSV or XLSX.</summary>
/// <remarks>
/// Files are limited by <see cref="ImportOptions.MaxBytes"/> and <see cref="ImportOptions.MaxRows"/>, so reading an upload from an
/// untrusted source cannot exhaust memory: an oversized file throws <see cref="PriceListTooLargeException"/> as soon as the limit is passed.
/// </remarks>
public static class PriceListReader
{
    /// <summary>Reads a file. The format comes from its content, not its extension, because suppliers rename files.</summary>
    /// <param name="path">Path to a .csv, .txt, .tsv or .xlsx file.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    /// <exception cref="PriceListTooLargeException">The file is larger than <see cref="ImportOptions.MaxBytes"/> or has more than <see cref="ImportOptions.MaxRows"/> rows.</exception>
    public static ImportResult ReadFile(string path, ImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        options = Prepare(options);
        using var stream = OpenFile(path, options, FileOptions.SequentialScan);
        return Parse(Buffer(stream, options), options, CancellationToken.None);
    }

    /// <summary>Reads a price list from a stream, detecting CSV or XLSX from the first bytes.</summary>
    /// <param name="stream">The file's content. It does not need to be seekable.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    /// <exception cref="NotSupportedException">The stream is a legacy binary .xls workbook.</exception>
    /// <exception cref="PriceListTooLargeException">The content is larger than <see cref="ImportOptions.MaxBytes"/> or has more than <see cref="ImportOptions.MaxRows"/> rows.</exception>
    public static ImportResult Read(Stream stream, ImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options = Prepare(options);
        return Parse(Buffer(stream, options), options, CancellationToken.None);
    }

    /// <summary>
    /// Reads a file asynchronously, then parses it <b>synchronously on the calling thread</b>: only the disk I/O is asynchronous.
    /// </summary>
    /// <remarks>
    /// Parsing is CPU work: about 0.25 s for 100,000 CSV rows and about 1 s for 100,000 XLSX rows. It runs on the thread that awaits
    /// this call, after the file has been read. Wrap the call in <c>Task.Run</c> if that thread must stay free, such as a UI thread.
    /// </remarks>
    /// <param name="path">Path to a .csv, .txt, .tsv or .xlsx file.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    /// <param name="cancellationToken">Stops the read, between chunks of the file and between rows.</param>
    /// <returns>The result, once the file has been read and parsed.</returns>
    /// <exception cref="PriceListTooLargeException">The file is larger than <see cref="ImportOptions.MaxBytes"/> or has more than <see cref="ImportOptions.MaxRows"/> rows.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ImportResult> ReadFileAsync(string path, ImportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        options = Prepare(options);
        await using var stream = OpenFile(path, options, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Parse(await BufferAsync(stream, options, cancellationToken).ConfigureAwait(false), options, cancellationToken);
    }

    /// <summary>
    /// Reads a stream asynchronously, then parses it <b>synchronously on the calling thread</b>: only the I/O is asynchronous.
    /// Suited to an upload in a web request (<c>IFormFile.OpenReadStream()</c>) or a blob download.
    /// </summary>
    /// <remarks>
    /// No thread is blocked while the content arrives. Parsing is CPU work: about 0.25 s for 100,000 CSV rows and about 1 s for
    /// 100,000 XLSX rows. It runs on the thread that awaits this call, once the whole stream has been read. In ASP.NET Core that is
    /// fine for typical price lists; wrap the call in <c>Task.Run</c> if that thread must stay free, such as a UI thread.
    /// </remarks>
    /// <returns>The result, once the stream has been read and parsed.</returns>
    /// <param name="stream">The file's content. It does not need to be seekable.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    /// <param name="cancellationToken">Stops the read, between chunks of the stream and between rows.</param>
    /// <exception cref="NotSupportedException">The stream is a legacy binary .xls workbook.</exception>
    /// <exception cref="PriceListTooLargeException">The content is larger than <see cref="ImportOptions.MaxBytes"/> or has more than <see cref="ImportOptions.MaxRows"/> rows.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ImportResult> ReadAsync(Stream stream, ImportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options = Prepare(options);
        return Parse(await BufferAsync(stream, options, cancellationToken).ConfigureAwait(false), options, cancellationToken);
    }

    private static ImportOptions Prepare(ImportOptions? options)
    {
        options ??= new ImportOptions();
        options.Validate();
        return options;
    }

    private static FileStream OpenFile(string path, ImportOptions options, FileOptions fileOptions)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, fileOptions);
        if (stream.Length > options.MaxBytes)
        {
            stream.Dispose();
            throw TooManyBytes(options.MaxBytes);
        }

        return stream;
    }

    private static MemoryStream Buffer(Stream stream, ImportOptions options)
    {
        var buffer = CreateBuffer(stream, options);
        var chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                Append(buffer, chunk, read, options.MaxBytes);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        buffer.Position = 0;
        return buffer;
    }

    private static async Task<MemoryStream> BufferAsync(Stream stream, ImportOptions options, CancellationToken cancellationToken)
    {
        var buffer = CreateBuffer(stream, options);
        var chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                Append(buffer, chunk, read, options.MaxBytes);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        buffer.Position = 0;
        return buffer;
    }

    /// <summary>A buffer sized from the stream's length when it has one; a seekable stream over the limit is refused unread.</summary>
    private static MemoryStream CreateBuffer(Stream stream, ImportOptions options)
    {
        if (!stream.CanSeek)
        {
            return new MemoryStream();
        }

        var remaining = stream.Length - stream.Position;
        if (remaining > options.MaxBytes)
        {
            throw TooManyBytes(options.MaxBytes);
        }

        return new MemoryStream((int)Math.Max(remaining, 0));
    }

    private static void Append(MemoryStream buffer, byte[] chunk, int count, long maxBytes)
    {
        if (buffer.Length + count > maxBytes)
        {
            throw TooManyBytes(maxBytes);
        }

        buffer.Write(chunk, 0, count);
    }

    private static PriceListTooLargeException TooManyBytes(long maxBytes) =>
        new(nameof(ImportOptions.MaxBytes), maxBytes, string.Create(CultureInfo.InvariantCulture, $"The file is larger than {maxBytes:N0} bytes (ImportOptions.MaxBytes)."));

    private static ImportResult Parse(MemoryStream buffer, ImportOptions options, CancellationToken cancellationToken)
    {
        using (buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);

            if (bytes.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))
            {
                throw new NotSupportedException("This is a legacy .xls workbook. Save it as .xlsx or CSV and try again.");
            }

            if (bytes.StartsWith("PK\x03\x04"u8))
            {
                var (rows, sheet) = XlsxSource.Read(buffer, options, cancellationToken);
                return Importer.Import(rows, options, format: "xlsx", encoding: null, delimiter: null, sheet, cancellationToken);
            }

            var (text, encoding) = TextDecoder.Decode(bytes);
            var (csvRows, delimiter) = CsvSource.Parse(text, options.Delimiter, options.MaxRows, cancellationToken);
            return Importer.Import(csvRows, options, format: "csv", encoding, delimiter, sheet: null, cancellationToken);
        }
    }
}
