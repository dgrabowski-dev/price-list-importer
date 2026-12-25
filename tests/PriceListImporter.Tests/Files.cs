using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PriceListImporter.Tests;

/// <summary>Builds test files in memory.</summary>
internal static class Files
{
    public static ImportResult Csv(string text, ImportOptions? options = null) =>
        PriceListReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), options);

    public static ImportResult Bytes(byte[] bytes, ImportOptions? options = null) =>
        PriceListReader.Read(new MemoryStream(bytes), options);

    /// <summary>
    /// An XLSX workbook. Strings go in the shared-string table (as Excel writes them), numbers as numeric cells,
    /// null leaves the cell out entirely (as Excel does for empty cells).
    /// </summary>
    public static byte[] Xlsx(params (string Name, object?[][] Rows, bool Hidden)[] sheets)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook(new Sheets());
            var strings = workbook.AddNewPart<SharedStringTablePart>();
            strings.SharedStringTable = new SharedStringTable();
            var index = new Dictionary<string, int>();

            uint sheetId = 1;
            foreach (var (name, rows, hidden) in sheets)
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                var data = new SheetData();
                for (var r = 0; r < rows.Length; r++)
                {
                    var row = new Row { RowIndex = (uint)(r + 1) };
                    for (var c = 0; c < rows[r].Length; c++)
                    {
                        var reference = ColumnMatch.ToLetter(c) + (r + 1);
                        switch (rows[r][c])
                        {
                            case null:
                                break;
                            case string s:
                                if (!index.TryGetValue(s, out var i))
                                {
                                    i = index[s] = index.Count;
                                    strings.SharedStringTable.AppendChild(new SharedStringItem(new Text(s)));
                                }

                                row.AppendChild(new Cell { CellReference = reference, DataType = CellValues.SharedString, CellValue = new CellValue(i) });
                                break;
                            case IConvertible number:
                                row.AppendChild(new Cell { CellReference = reference, CellValue = new CellValue(Convert.ToDecimal(number, System.Globalization.CultureInfo.InvariantCulture)) });
                                break;
                        }
                    }

                    data.AppendChild(row);
                }

                part.Worksheet = new Worksheet(data);
                workbook.Workbook.Sheets!.AppendChild(new Sheet
                {
                    Id = workbook.GetIdOfPart(part),
                    SheetId = sheetId++,
                    Name = name,
                    State = hidden ? SheetStateValues.Hidden : null,
                });
            }
        }

        return stream.ToArray();
    }

    public static (string, object?[][], bool) Sheet(string name, params object?[][] rows) => (name, rows, false);

    public static (string, object?[][], bool) HiddenSheet(string name, params object?[][] rows) => (name, rows, true);
}
