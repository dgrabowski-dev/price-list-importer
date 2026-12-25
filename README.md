# PriceListImporter

[![CI](https://github.com/dgrabowski-dev/price-list-importer/actions/workflows/ci.yml/badge.svg)](https://github.com/dgrabowski-dev/price-list-importer/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/PriceListImporter.svg)](https://www.nuget.org/packages/PriceListImporter)

Supplier price lists are never in the format you'd like. I wrote this library from scratch to read the ones suppliers actually send, as CSV or XLSX:

- **Finds the header row** even under titles, logos and dates, and copes when there is no header at all.
- **Works out which columns hold the part code, description and price**, from header names or, failing that, from what the values look like. It says how sure it is and why.
- **Parses prices in any common format**: `£1,234.50`, `1.234,50 €`, `EUR 12.50`, `1 234,50`, `(3.20)`.
- **Reports every row it could not read**, with the row number the supplier sees and a sentence you can send back to them.

```csharp
var result = PriceListReader.ReadFile("supplier-prices.xlsx");

if (!result.Succeeded)
{
    // e.g. MissingFields = [Price]: no column looked like prices
    return;
}

foreach (var row in result.Rows)
{
    Console.WriteLine($"{row.PartCode}: {row.Price} {row.Currency}");   // NW-200: 1089.00 GBP
}

foreach (var problem in result.Problems)
{
    Console.WriteLine(problem.Message);   // Row 10 (NW-201): "POA" is not a price.
}
```

## What it handles

| The supplier's file has | What happens |
|---|---|
| Company name, dates and blank rows above the header | The header is the row in the first 25 that names the most fields |
| Headers like `Stock Code`, `Item Description`, `Trade Price (£)` | Matched against [synonyms](src/PriceListImporter/ImportOptions.cs), ignoring case and punctuation; add your own |
| Headers in a language it does not know | An all-text row directly above rows with prices counts as the header; columns are then chosen by content |
| No header at all | Columns chosen by content: prices parse and usually have decimals; codes are unique single tokens with digits; descriptions are longer text with spaces |
| Numeric part codes (`100234`) beside prices | Codes score low as prices (no decimals) and high as codes (unique), so they are not confused |
| Extra columns (pack size, VAT rate, brand) in any order | Ignored |
| `;` or tab or `\|` delimiters, quoted fields with commas and line breaks | Delimiter detected from the most consistent split |
| Excel's default CSV encoding (Windows-1252), UTF-8, UTF-16 | Byte-order mark, then strict UTF-8, then Windows-1252, so `£` and `€` survive |
| Decimal commas, thousands separators, currency symbols | Per value, and per column for ambiguous values like `1,234` |
| Currency in the header (`Price (£)`) | Applied to the column's rows that do not name their own |
| Section headings (`CABLE & FLEX`), the header repeated on every printed page | Skipped and counted, not reported as problems |
| `POA`, blank prices, negative prices, missing codes, duplicate codes | Each one a `RowProblem`; for duplicates the first row is kept |
| A legacy `.xls` file | `NotSupportedException` telling the user to save it as .xlsx or CSV |

Here it is on one of the files in [samples](samples/), using the small CLI I included:

```
$ dotnet run --project tools/PriceListImporter.Cli -- samples/northwind-electrical.csv --rows 3
northwind-electrical.csv: csv, utf-8, delimiter ',', decimal '.', header row 4

  PartCode     column A   Header   1.00  Header "Stock Code" is a known name for a part code.
  Description  column B   Header   1.00  Header "Item Description" is a known name for a description.
  Price        column D   Header   1.00  Header "Trade Price (£)" is a known name for a price.

8 prices, 3 problems, 5 rows skipped (titles, blanks, headings)

  row    5  NW-100               2.10 GBP  Cable tie 100mm natural
  row    6  NW-101               3.40 GBP  Cable tie 200mm black
  row    7  NW-102               5.95 GBP  Cable tie 300mm black
  … 5 more

Problems:
  UnreadablePrice    Row 10 (NW-201): "POA" is not a price.
  MissingPrice       Row 11 (NW-202) has no price.
  DuplicatePartCode  Row 16: part code NW-100 already appeared on row 5; the first was kept.
```

## Options

```csharp
var options = new ImportOptions
{
    SheetName = "Clearance",        // XLSX: default is the first visible sheet
    DefaultCurrency = "GBP",        // when neither the cell nor the header names one
    RequireDescription = false,     // code + price is enough
    Delimiter = ';',                // CSV: default is detected
};
options.Synonyms[Field.Price].Add("Preis netto");
```

## Performance

`dotnet run -c Release --project tools/PriceListImporter.Benchmark -- 100000` generates a 100,000-row list in each format and reads it 7 times after 2 warm-ups, reporting the median. I measured it on a Ryzen 7 2700X, .NET 10:

| Format | File size | Median | Rows per second | Allocated per read |
|---|---:|---:|---:|---:|
| CSV | 6.0 MB | 224 ms | 445,558 | 116 MB |
| XLSX | 2.2 MB | 1,067 ms | 93,738 | 462 MB |

XLSX is slower because Open XML parsing dominates. Worksheet rows are streamed, but every row is kept, because column detection needs a sample and duplicate checks need the whole file. Allocations are about 20× the CSV file size, so a 100 MB file needs a streaming API ([limitations](#known-limitations)).

## Versioning and compatibility

I treat the public API as a promise, so:

- [Semantic versioning](https://semver.org). The public API is tracked in [`PublicAPI.Shipped.txt`](src/PriceListImporter/PublicAPI.Shipped.txt) and `PublicAPI.Unshipped.txt` by Microsoft's PublicApiAnalyzers, so **any change to the public surface fails the build** until it is declared. Breaking changes show up in review, not after release.
- Package validation checks the net8.0 and net10.0 builds expose the same API. After 1.0.0, the release also compares against the previous version.
- Symbols (`.snupkg`) and Source Link are published, so you can step into the library's code when debugging.
- Release notes: [CHANGELOG.md](CHANGELOG.md).

## Known limitations

- **The whole file is read into memory**, and all rows are kept. Fine for price lists (thousands to hundreds of thousands of rows); a streaming `IAsyncEnumerable` API would suit bigger files.
- **Three fields only.** Many lists also have pack size, VAT rate, barcode and brand. I wrote the detector per field so it would extend, but the public `Field` enum would gain values, which is a minor version.
- **Dates in XLSX** are returned as their serial number if a date ends up in a text field. The fields read here should not hold dates.
- **No `.xls` (BIFF) or `.ods`**: the user is told to re-save.
- **Content detection needs at least two data rows** to be confident. A one-row headerless file will often report missing fields.

## Licence

MIT
