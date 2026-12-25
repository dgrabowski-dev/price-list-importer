using System.Buffers;
using System.Globalization;
using System.Text;

namespace PriceListImporter.Reading;

/// <summary>Rows read from a stream one at a time, for <see cref="StreamedPriceList"/>.</summary>
internal abstract class RowSource : IAsyncDisposable
{
    public abstract string Format { get; }

    public virtual string? Encoding => null;

    public virtual char? Delimiter => null;

    public virtual string? Sheet => null;

    /// <summary>The next row, or null after the last.</summary>
    public abstract ValueTask<RawRow?> NextAsync(CancellationToken cancellationToken);

    public abstract ValueTask DisposeAsync();
}

/// <summary>A stream read in chunks, counting bytes against <see cref="ImportOptions.MaxBytes"/>.</summary>
internal sealed class LimitedReader(Stream stream, long maxBytes)
{
    public long BytesRead { get; private set; }

    public Stream Stream => stream;

    public async ValueTask<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        var read = await stream.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        BytesRead += read;
        if (BytesRead > maxBytes)
        {
            throw TooManyBytes(maxBytes);
        }

        return read;
    }

    /// <summary>Fills as much of the buffer as the stream has; less only at its end.</summary>
    public async ValueTask<int> FillAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var filled = 0;
        int read;
        while (filled < buffer.Length && (read = await ReadAsync(buffer, filled, buffer.Length - filled, cancellationToken).ConfigureAwait(false)) > 0)
        {
            filled += read;
        }

        return filled;
    }

    internal static PriceListTooLargeException TooManyBytes(long maxBytes) =>
        new(nameof(ImportOptions.MaxBytes), maxBytes, string.Create(CultureInfo.InvariantCulture, $"The file is larger than {maxBytes:N0} bytes (ImportOptions.MaxBytes)."));
}

/// <summary>
/// CSV decoded and split as it arrives. The encoding and delimiter are chosen from the start of the stream: at least 64 KB, and
/// enough lines for delimiter detection.
/// </summary>
internal sealed class CsvStreamSource : RowSource
{
    private const int ChunkBytes = 64 * 1024;

    private readonly LimitedReader input;
    private readonly bool ownsStream;
    private readonly Decoder decoder;
    private readonly CsvRowParser parser;
    private readonly int maxRows;
    private readonly byte[] bytes;
    private readonly char[] chars;
    private readonly List<RawRow> ready = [];
    private int readyIndex;
    private int rowsReturned;
    private bool finished;

    private CsvStreamSource(LimitedReader input, bool ownsStream, Decoder decoder, string encoding, char delimiter, int maxRows)
    {
        this.input = input;
        this.ownsStream = ownsStream;
        this.decoder = decoder;
        this.maxRows = maxRows;
        Encoding = encoding;
        Delimiter = delimiter;
        parser = new CsvRowParser(delimiter);
        bytes = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        chars = ArrayPool<char>.Shared.Rent(ChunkBytes + 16); // every decoder here gives at most one character per byte, plus any held back
    }

    public override string Format => "csv";

    public override string? Encoding { get; }

    public override char? Delimiter { get; }

    /// <param name="input">The stream, past <paramref name="prefix"/>.</param>
    /// <param name="ownsStream">Whether to dispose the stream with this source.</param>
    /// <param name="prefix">The bytes already read from the start of the stream.</param>
    /// <param name="ended">Whether <paramref name="prefix"/> is the whole stream.</param>
    /// <param name="options">The delimiter, if set, and the row limit.</param>
    /// <param name="cancellationToken">Stops reading the start of the stream.</param>
    public static async Task<CsvStreamSource> OpenAsync(LimitedReader input, bool ownsStream, byte[] prefix, bool ended, ImportOptions options, CancellationToken cancellationToken)
    {
        var (decoder, bomLength, encoding) = TextDecoder.ForStream(prefix, ended);
        var text = new StringBuilder(Decode(decoder, prefix, bomLength, prefix.Length - bomLength, ended));

        // Delimiter detection looks at the first 30 rows: read until there are that many lines, unless the caller set it.
        var chunk = new byte[ChunkBytes];
        while (options.Delimiter is null && !ended && LineBreaks(text) <= CsvSource.DetectionRows)
        {
            var read = await input.FillAsync(chunk, cancellationToken).ConfigureAwait(false);
            ended = read < chunk.Length;
            text.Append(Decode(decoder, chunk, 0, read, ended));
        }

        var start = text.ToString();
        var delimiter = options.Delimiter ?? CsvSource.DetectDelimiter(ended ? start : start[..(start.LastIndexOf('\n') + 1)]);

        var source = new CsvStreamSource(input, ownsStream, decoder, encoding, delimiter, options.MaxRows);
        source.parser.Feed(start, 0, start.Length, source.ready);
        if (ended)
        {
            source.parser.Complete(source.ready);
            source.finished = true;
        }

        return source;
    }

    public override async ValueTask<RawRow?> NextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (readyIndex == ready.Count)
        {
            if (finished)
            {
                return null;
            }

            ready.Clear();
            readyIndex = 0;
            var read = await input.ReadAsync(bytes, 0, ChunkBytes, cancellationToken).ConfigureAwait(false);
            var count = decoder.GetChars(bytes, 0, read, chars, 0, flush: read == 0);
            parser.Feed(chars, 0, count, ready);
            if (read == 0)
            {
                parser.Complete(ready);
                finished = true;
            }
        }

        if (rowsReturned == maxRows)
        {
            throw CsvSource.TooManyRows(maxRows);
        }

        rowsReturned++;
        return ready[readyIndex++];
    }

    public override async ValueTask DisposeAsync()
    {
        ArrayPool<byte>.Shared.Return(bytes);
        ArrayPool<char>.Shared.Return(chars);
        if (ownsStream)
        {
            await input.Stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string Decode(Decoder decoder, byte[] buffer, int offset, int count, bool flush)
    {
        var chars = new char[decoder.GetCharCount(buffer, offset, count, flush)];
        var written = decoder.GetChars(buffer, offset, count, chars, 0, flush);
        return new string(chars, 0, written);
    }

    private static int LineBreaks(StringBuilder text)
    {
        var count = 0;
        foreach (var chunk in text.GetChunks())
        {
            count += chunk.Span.Count('\n');
        }

        return count;
    }
}

/// <summary>
/// XLSX read row by row. A zip needs random access, so a stream that is not seekable is first copied to a temporary file, which
/// is deleted when the source is disposed.
/// </summary>
internal sealed class XlsxStreamSource : RowSource
{
    private readonly XlsxRowReader reader;
    private readonly Stream? temporaryFile;
    private readonly Stream? ownedStream;

    private XlsxStreamSource(XlsxRowReader reader, Stream? temporaryFile, Stream? ownedStream)
    {
        this.reader = reader;
        this.temporaryFile = temporaryFile;
        this.ownedStream = ownedStream;
    }

    public override string Format => "xlsx";

    public override string? Sheet => reader.SheetName;

    /// <param name="input">The stream, past <paramref name="prefix"/>.</param>
    /// <param name="ownsStream">Whether to dispose the stream with this source.</param>
    /// <param name="prefix">The bytes already read from the start of the stream.</param>
    /// <param name="start">Where the stream started, when it is seekable and the workbook can be read from it directly.</param>
    /// <param name="options">The sheet and the limits.</param>
    /// <param name="cancellationToken">Stops the copy to a temporary file and the reading of shared strings.</param>
    public static async Task<XlsxStreamSource> OpenAsync(LimitedReader input, bool ownsStream, byte[] prefix, long? start, ImportOptions options, CancellationToken cancellationToken)
    {
        Stream? temporaryFile = null;
        try
        {
            Stream workbook;
            if (start is { } position)
            {
                workbook = input.Stream;
                workbook.Position = position;
            }
            else
            {
                temporaryFile = await CopyToTemporaryFileAsync(input, prefix, cancellationToken).ConfigureAwait(false);
                workbook = temporaryFile;
            }

            var reader = XlsxRowReader.Open(workbook, options, cancellationToken);
            return new XlsxStreamSource(reader, temporaryFile, ownsStream ? input.Stream : null);
        }
        catch
        {
            if (temporaryFile is not null)
            {
                await temporaryFile.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    public override ValueTask<RawRow?> NextAsync(CancellationToken cancellationToken) => new(reader.Next(cancellationToken));

    public override async ValueTask DisposeAsync()
    {
        reader.Dispose();
        if (temporaryFile is not null)
        {
            await temporaryFile.DisposeAsync().ConfigureAwait(false);
        }

        if (ownedStream is not null)
        {
            await ownedStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<Stream> CopyToTemporaryFileAsync(LimitedReader input, byte[] prefix, CancellationToken cancellationToken)
    {
        // A random name, created new, readable only through this handle, and deleted when it is closed (even if the process dies
        // on Windows; on Linux the name is removed when the handle closes).
        var path = Path.Combine(Path.GetTempPath(), "PriceListImporter-" + Path.GetRandomFileName());
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 81920, FileOptions.DeleteOnClose);
        try
        {
            await file.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                int read;
                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
