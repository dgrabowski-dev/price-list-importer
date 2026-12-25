using System.Runtime.CompilerServices;
using PriceListImporter.Analysis;
using PriceListImporter.Reading;

namespace PriceListImporter;

/// <summary>
/// A price list read as a stream, from <see cref="PriceListReader.OpenAsync"/>: the columns are chosen from its first rows, then
/// <see cref="ReadRowsAsync"/> reads the rest one row at a time, so a large file is never held in memory.
/// </summary>
/// <remarks>
/// <para>
/// The columns, prices and problems are the same as <see cref="PriceListReader.Read"/> gives, because both choose the columns from
/// the same first rows (<see cref="ImportOptions.HeaderSearchRows"/> plus <see cref="ImportOptions.SampleRows"/>) and then apply
/// the same rules to each row.
/// </para>
/// <para>
/// Memory stays flat as the file is read, apart from the part codes seen so far, which duplicate detection needs: about 100 bytes
/// for each. A non-seekable XLSX stream is copied to a temporary file first, because a zip needs random access; the file is deleted
/// when this object is disposed.
/// </para>
/// <para>
/// A CSV file's encoding is chosen from its first 64 KB. When those are valid UTF-8, a later byte that is not is read as
/// Windows-1252, as Excel writes; <see cref="PriceListReader.Read"/> sees the whole file and may report windows-1252 instead.
/// </para>
/// </remarks>
public sealed class StreamedPriceList : IAsyncDisposable
{
    private readonly RowSource source;
    private readonly RowImporter importer;
    private List<RawRow>? firstRows;
    private bool reading;

    internal StreamedPriceList(RowSource source, RowImporter importer, List<RawRow> firstRows)
    {
        this.source = source;
        this.importer = importer;
        this.firstRows = firstRows;
    }

    /// <summary>How the file is being read.</summary>
    public SourceInfo Source => importer.Source;

    /// <summary>The columns found, one per field.</summary>
    public IReadOnlyList<ColumnMatch> Columns => importer.Columns;

    /// <summary>Required fields with no column. When not empty, <see cref="ReadRowsAsync"/> returns no rows.</summary>
    public IReadOnlyList<Field> MissingFields => importer.MissingFields;

    /// <summary>True when every required column was found. Individual rows may still have problems.</summary>
    public bool Succeeded => importer.Succeeded;

    /// <summary>
    /// Rows ignored without a problem (blank rows, title rows, repeated headers, section headings) among the rows read so far: the
    /// file's total once <see cref="ReadRowsAsync"/> has finished.
    /// </summary>
    public int SkippedRows => importer.SkippedRows;

    /// <summary>The column a field is read from, if one was found.</summary>
    public ColumnMatch? ColumnFor(Field field) => Columns.FirstOrDefault(c => c.Field == field);

    /// <summary>
    /// The data rows, in file order: each one either imported (<see cref="PriceListEntry.Row"/>) or rejected
    /// (<see cref="PriceListEntry.Problem"/>). The rows can be read once.
    /// </summary>
    /// <remarks>
    /// The stream is read asynchronously as rows are requested; each row is parsed synchronously on the thread that asks for it.
    /// A file over <see cref="ImportOptions.MaxBytes"/> or <see cref="ImportOptions.MaxRows"/> throws
    /// <see cref="PriceListTooLargeException"/> when the limit is reached, after the rows before it have been returned.
    /// </remarks>
    /// <param name="cancellationToken">Stops the read between rows.</param>
    /// <exception cref="InvalidOperationException">The rows have already been read.</exception>
    /// <exception cref="PriceListTooLargeException">The file passes <see cref="ImportOptions.MaxBytes"/> or <see cref="ImportOptions.MaxRows"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async IAsyncEnumerable<PriceListEntry> ReadRowsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (reading)
        {
            throw new InvalidOperationException("The rows of a StreamedPriceList can be read once. Open the file again to read it again.");
        }

        reading = true;
        if (!Succeeded)
        {
            yield break;
        }

        var first = firstRows!;
        firstRows = null; // let the rows used for detection go once they have been returned
        foreach (var row in first)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (importer.Process(row) is { } entry)
            {
                yield return entry;
            }
        }

        first.Clear(); // the iterator keeps this local alive until the last row

        while (await source.NextAsync(cancellationToken).ConfigureAwait(false) is { } row)
        {
            if (importer.Process(row) is { } entry)
            {
                yield return entry;
            }
        }
    }

    /// <summary>Closes the file, or the temporary copy of a non-seekable XLSX stream. A stream passed in by the caller stays open.</summary>
    public ValueTask DisposeAsync() => source.DisposeAsync();
}
