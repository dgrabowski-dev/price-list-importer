using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PriceListImporter.Reading;

/// <summary>
/// Reads one worksheet row by row with the Open XML SDK's streaming reader, so a large sheet is never loaded whole.
/// Cells are placed by their reference ("C7"), because XLSX files leave empty cells out.
/// </summary>
internal static class XlsxSource
{
    public static (IReadOnlyList<RawRow> Rows, string SheetName) Read(Stream stream, string? sheetName)
    {
        using var document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbook = document.WorkbookPart ?? throw new InvalidDataException("The file has no workbook.");
        var sheets = workbook.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];

        var sheet = sheetName is null
            ? sheets.FirstOrDefault(s => s.State is null || s.State.Value == SheetStateValues.Visible)
            : sheets.FirstOrDefault(s => string.Equals(s.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"There is no sheet called '{sheetName}'. Sheets: {string.Join(", ", sheets.Select(s => s.Name?.Value))}.", nameof(sheetName));

        if (sheet?.Id?.Value is not { } id)
        {
            return ([], string.Empty);
        }

        var shared = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(i => i.InnerText).ToArray() ?? [];
        var part = (WorksheetPart)workbook.GetPartById(id);
        var rows = new List<RawRow>();

        using var reader = OpenXmlReader.Create(part);
        var nextRow = 1;
        while (reader.Read())
        {
            if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
            {
                continue;
            }

            var row = (Row)reader.LoadCurrentElement()!;
            var number = (int?)row.RowIndex?.Value ?? nextRow;
            nextRow = number + 1;

            var cells = new List<Cell>();
            var nextColumn = 0;
            foreach (var cell in row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>())
            {
                var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : nextColumn;
                nextColumn = column + 1;
                while (cells.Count < column)
                {
                    cells.Add(Cell.Empty);
                }

                cells.Add(ValueOf(cell, shared));
            }

            rows.Add(new RawRow(number, cells));
        }

        return (rows, sheet.Name?.Value ?? string.Empty);
    }

    internal static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference)
        {
            if (!char.IsAsciiLetter(c))
            {
                break;
            }

            index = (index * 26) + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        return index - 1;
    }

    private static Cell ValueOf(DocumentFormat.OpenXml.Spreadsheet.Cell cell, string[] shared)
    {
        var raw = cell.CellValue?.Text ?? string.Empty;
        var type = cell.DataType?.Value;

        if (type == CellValues.SharedString)
        {
            return int.TryParse(raw, out var index) && index >= 0 && index < shared.Length ? new Cell(shared[index]) : Cell.Empty;
        }

        if (type == CellValues.InlineString)
        {
            return new Cell(cell.InlineString?.InnerText ?? string.Empty);
        }

        if (type == CellValues.String || type == CellValues.Boolean || type == CellValues.Error)
        {
            return new Cell(raw);
        }

        return new Cell(raw, IsNumber: raw.Length > 0); // numbers (and dates, which these columns should not hold)
    }
}
