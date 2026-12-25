using System.Globalization;
using PriceListImporter;

// price-list <file> [--sheet <name>] [--currency <ISO code>] [--no-description] [--rows <n>] [--column Field=Letter] [--header Field=Text]
// Shows how a file was read: the columns chosen and why, the prices, and every row that could not be read.

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: price-list <file.csv|file.xlsx> [--sheet <name>] [--currency <ISO code>] [--no-description] [--rows <n>] [--column Price=D] [--header Price=\"Net €\"]");
    return args.Length == 0 ? 2 : 0;
}

var options = new ImportOptions();
var show = 10;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--sheet": options.SheetName = args[++i]; break;
        case "--currency": options.DefaultCurrency = args[++i]; break;
        case "--no-description": options.RequireDescription = false; break;
        case "--rows": show = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--column": { var (field, letter) = FieldAndValue(args[++i]); options.UseColumn(field, letter); break; }
        case "--header": { var (field, header) = FieldAndValue(args[++i]); options.UseHeader(field, header); break; }
        default: Console.Error.WriteLine($"Unknown option {args[i]}"); return 2;
    }
}

var result = PriceListReader.ReadFile(args[0], options);
var source = result.Source;
Console.WriteLine($"{Path.GetFileName(args[0])}: {source.Format}"
    + (source.Encoding is null ? "" : $", {source.Encoding}")
    + (source.Delimiter is { } d ? $", delimiter {(d == '\t' ? "tab" : $"'{d}'")}" : "")
    + (source.Sheet is null ? "" : $", sheet \"{source.Sheet}\"")
    + $", decimal '{source.DecimalSeparator}', header row {source.HeaderRow?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
Console.WriteLine();

foreach (var column in result.Columns)
{
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"  {column.Field,-12} column {column.ColumnLetter,-3} {column.Method,-8} {column.Confidence:0.00}  {column.Reason}"));
}

foreach (var field in result.MissingFields)
{
    Console.WriteLine($"  {field,-12} NOT FOUND");
}

if (!result.Succeeded)
{
    return 1;
}

Console.WriteLine();
Console.WriteLine($"{Plural(result.Rows.Count, "price")}, {Plural(result.Problems.Count, "problem")}, "
    + (result.Warnings.Count > 0 ? $"{Plural(result.Warnings.Count, "warning")}, " : "")
    + $"{Plural(result.SkippedRows, "row")} skipped (titles, blanks, headings)");
Console.WriteLine();
foreach (var row in result.Rows.Take(show))
{
    var extras = string.Join(", ", new[]
    {
        row.PackSize is { } pack ? $"pack {pack}" : null,
        row.Barcode is { } gtin ? $"GTIN {gtin}" : null,
        row.VatRate is { } vat ? string.Create(CultureInfo.InvariantCulture, $"VAT {vat:0.##%}") : null,
        row.Brand,
    }.Where(e => e is not null));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  row {row.SourceRow,4}  {row.PartCode,-14} {row.Price,10:0.00} {row.Currency,-3}  {row.Description}{(extras.Length > 0 ? $"  [{extras}]" : "")}"));
}

if (result.Rows.Count > show)
{
    Console.WriteLine($"  … {result.Rows.Count - show} more");
}

if (result.Problems.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("Problems:");
    foreach (var problem in result.Problems)
    {
        Console.WriteLine($"  {problem.Kind,-18} {problem.Message}");
    }
}

if (result.Warnings.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("Warnings (rows imported, value left out):");
    foreach (var warning in result.Warnings)
    {
        Console.WriteLine($"  {warning.Kind,-18} {warning.Message}");
    }
}

return 0;

static (Field Field, string Value) FieldAndValue(string argument)
{
    var parts = argument.Split('=', 2);
    return parts.Length == 2 && Enum.TryParse<Field>(parts[0], ignoreCase: true, out var field)
        ? (field, parts[1])
        : throw new ArgumentException($"Expected Field=Value, such as Price=D, not '{argument}'. Fields: {string.Join(", ", Enum.GetNames<Field>())}.");
}

static string Plural(int count, string noun) =>
    string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");
