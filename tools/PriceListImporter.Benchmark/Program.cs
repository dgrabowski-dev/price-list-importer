using System.Diagnostics;
using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PriceListImporter;

// Times PriceListReader on generated price lists: dotnet run -c Release --project tools/PriceListImporter.Benchmark -- [rows]
var rowCount = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 100_000;
var csv = Csv(rowCount);
var xlsx = Xlsx(rowCount);

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{rowCount:N0} rows; CSV {csv.Length / 1024.0 / 1024:0.0} MB, XLSX {xlsx.Length / 1024.0 / 1024:0.0} MB; median of 7 runs after 2 warm-ups"));
Console.WriteLine();
Console.WriteLine("| Format | Median | Rows per second | Allocated per run |");
Console.WriteLine("|---|---:|---:|---:|");
Report("CSV", csv);
Report("XLSX", xlsx);
return;

void Report(string name, byte[] file)
{
    var times = new List<double>();
    long allocated = 0;
    for (var run = 0; run < 9; run++)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var result = PriceListReader.Read(new MemoryStream(file));
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (result.Rows.Count != rowCount)
        {
            throw new InvalidOperationException($"{name}: expected {rowCount} rows, got {result.Rows.Count}.");
        }

        if (run >= 2)
        {
            times.Add(elapsed);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    var median = times.Order().ElementAt(times.Count / 2);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {median:N0} ms | {rowCount / (median / 1000):N0} | {allocated / 1024.0 / 1024:N0} MB |"));
}

static (string Code, string Description, decimal Price) Item(int i) =>
    ($"PX-{i:000000}", $"Item {i} widget, size {i % 40} mm, pack of {(i % 5 + 1) * 10}", 0.25m + (i % 5000 / 7m));

static byte[] Csv(int rows)
{
    var text = new StringBuilder("Supplier price list\nPart No,Description,Pack,Unit Price\n");
    for (var i = 0; i < rows; i++)
    {
        var (code, description, price) = Item(i);
        text.Append(CultureInfo.InvariantCulture, $"{code},\"{description}\",1,{price:0.00}\n");
    }

    return Encoding.UTF8.GetBytes(text.ToString());
}

static byte[] Xlsx(int rows)
{
    using var stream = new MemoryStream();
    using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
    {
        var workbook = document.AddWorkbookPart();
        workbook.Workbook = new Workbook(new Sheets());
        var part = workbook.AddNewPart<WorksheetPart>();
        using (var writer = OpenXmlWriter.Create(part))
        {
            writer.WriteStartElement(new Worksheet());
            writer.WriteStartElement(new SheetData());
            WriteRow(writer, 1, ["Part No", "Description", "Pack", "Unit Price"]);
            for (var i = 0; i < rows; i++)
            {
                var (code, description, price) = Item(i);
                WriteRow(writer, i + 2, [code, description, 1m, Math.Round(price, 2)]);
            }

            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        workbook.Workbook.Sheets!.AppendChild(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = 1, Name = "Prices" });
    }

    return stream.ToArray();
}

static void WriteRow(OpenXmlWriter writer, int number, object[] values)
{
    writer.WriteStartElement(new Row { RowIndex = (uint)number });
    for (var c = 0; c < values.Length; c++)
    {
        var reference = (char)('A' + c) + number.ToString(CultureInfo.InvariantCulture);
        writer.WriteElement(values[c] is decimal d
            ? new Cell { CellReference = reference, CellValue = new CellValue(d) }
            : new Cell { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text((string)values[c])) });
    }

    writer.WriteEndElement();
}
