using System.Globalization;
using System.Text;

namespace PriceListImporter.Reading;

/// <summary>
/// RFC 4180 CSV, fed in chunks of any size: quoted fields may contain delimiters, doubled quotes and line breaks, and a chunk may
/// end anywhere, even between the two characters of <c>""</c> or <c>\r\n</c>. The same rows come out however the text is split.
/// </summary>
internal sealed class CsvRowParser(char delimiter)
{
    private readonly StringBuilder field = new();
    private List<Cell> cells = [];
    private bool inQuotes;
    private bool quotePending; // a quote inside a quoted field: the next character says whether it was "" or the closing quote
    private bool skipLineFeed; // the row ended at \r, so a \n straight after it belongs to the same line break
    private int lineNumber = 1;
    private int rowStartLine = 1;

    public void Feed(string text, int start, int count, List<RawRow> output) => Feed(text.AsSpan(start, count), output);

    public void Feed(char[] buffer, int start, int count, List<RawRow> output) => Feed(buffer.AsSpan(start, count), output);

    public void Feed(ReadOnlySpan<char> chars, List<RawRow> output)
    {
        foreach (var c in chars)
        {
            Step(c, output);
        }
    }

    /// <summary>The end of the text: the last row, if it has no line break after it.</summary>
    public void Complete(List<RawRow> output)
    {
        quotePending = false;
        inQuotes = false;
        if (field.Length > 0 || cells.Count > 0)
        {
            EndRow(output);
        }
    }

    private void Step(char c, List<RawRow> output)
    {
        if (skipLineFeed)
        {
            skipLineFeed = false;
            if (c == '\n')
            {
                return;
            }
        }

        if (quotePending)
        {
            quotePending = false;
            if (c == '"')
            {
                field.Append('"');
                return;
            }

            inQuotes = false; // that quote closed the field; c is outside it
        }

        if (inQuotes)
        {
            if (c == '"')
            {
                quotePending = true;
            }
            else
            {
                if (c == '\n')
                {
                    lineNumber++;
                }

                field.Append(c);
            }

            return;
        }

        if (c == '"' && field.Length == 0)
        {
            inQuotes = true;
        }
        else if (c == delimiter)
        {
            // Excel's limit, as for XLSX. Without it, 10 MB of commas is 10 million cells and gigabytes of column profiles.
            if (cells.Count == ImportOptions.MaxColumnIndex)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                    $"Line {rowStartLine} has more than {ImportOptions.MaxColumnIndex + 1:N0} columns, Excel's limit."));
            }

            cells.Add(new Cell(field.ToString()));
            field.Clear();
        }
        else if (c is '\r' or '\n')
        {
            EndRow(output);
            lineNumber++;
            rowStartLine = lineNumber;
            skipLineFeed = c == '\r';
        }
        else
        {
            field.Append(c);
        }
    }

    private void EndRow(List<RawRow> output)
    {
        cells.Add(new Cell(field.ToString()));
        field.Clear();
        output.Add(new RawRow(rowStartLine, cells));
        cells = [];
    }
}
