![PriceListImporter icon](https://raw.githubusercontent.com/dgrabowski-dev/price-list-importer/main/icon.png)

# PriceListImporter

[![CI](https://github.com/dgrabowski-dev/price-list-importer/actions/workflows/ci.yml/badge.svg)](https://github.com/dgrabowski-dev/price-list-importer/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/PriceListImporter.svg)](https://www.nuget.org/packages/PriceListImporter)

Supplier price lists are never in the format you'd like. I wrote this library from scratch to read the ones suppliers actually send, as CSV or XLSX:

- **Finds the header row** even under titles, logos and dates, and copes when there is no header at all.
- **Works out which columns hold the part code, description and price**, from header names or, failing that, from what the values look like. It says how sure it is and why.
- **Parses prices in any common format**: `£1,234.50`, `1.234,50 €`, `EUR 12.50`, `1 234,50`, `(3.20)`.
- **Also reads pack size, barcode, VAT rate and brand** when the file has them, with GTIN check digits validated.
- **Reports every row it could not read**, with the row number the supplier sees and a sentence you can send back to them.
- **Is safe to point at uploads**: async reading with cancellation, size and row limits, and protection against XLSX zip bombs.
- **Streams large files** row by row, so a million-row list doesn't need gigabytes of memory.
- **Lets you correct it** when it guesses a column wrong: pin a field to a column letter or a header.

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

### When it guesses wrong, or prices mix currencies

Detection is a starting point, not a cage. Pin a field for one supplier, and give a currency to the prices that name none:

```csharp
var options = new ImportOptions { DefaultCurrency = "EUR" }   // "4.00" → EUR; "£3.00" stays GBP, "$7.25" USD
    .UseColumn(Field.Price, "F")                              // their price is always column F
    .UseHeader(Field.PartCode, "Our Ref");                    // and their codes are under "Our Ref"

var result = PriceListReader.ReadFile("supplier-prices.csv", options);

foreach (var currency in result.Rows.GroupBy(r => r.Currency))
{
    Console.WriteLine($"{currency.Key}: {currency.Count()} prices");   // EUR: 412 prices, GBP: 3 prices
}
```

Every row keeps the currency written in its cell, or in the column header (`Price (£)`); `DefaultCurrency` only fills the
gaps. `result.Columns` says which column was chosen for each field and why, so you can see what to pin.

### Reading an upload

In a web API, read the upload asynchronously, and turn an oversized file into a 413:

```csharp
app.MapPost("/price-lists", async (IFormFile file, CancellationToken cancellationToken) =>
{
    try
    {
        await using var stream = file.OpenReadStream();
        var result = await PriceListReader.ReadAsync(stream, new ImportOptions { MaxBytes = 20_000_000 }, cancellationToken);
        return result.Succeeded ? Results.Ok(result.Rows) : Results.UnprocessableEntity(result.MissingFields);
    }
    catch (PriceListTooLargeException e)
    {
        return Results.Problem(e.Message, statusCode: StatusCodes.Status413PayloadTooLarge);
    }
}).DisableAntiforgery();
```

Reading stops as soon as a limit is passed, so an oversized upload is never read in full. XLSX files are also checked for what
they expand to, because a few kilobytes of zip can hold gigabytes of XML.

### Streaming a large file

`Read` keeps the whole file and every row in memory, which is simplest for typical price lists. For large ones, open the file
and read its rows one at a time:

```csharp
await using var list = await PriceListReader.OpenFileAsync("full-catalogue.csv", new ImportOptions { MaxRows = 5_000_000 });

if (!list.Succeeded)
{
    return; // list.MissingFields says which; list.Columns says what was found
}

await foreach (var entry in list.ReadRowsAsync(cancellationToken))
{
    if (entry.IsImported)
    {
        await SaveAsync(entry.Row);               // plus entry.Warnings: values left out of this row
    }
    else
    {
        logger.LogWarning(entry.Problem.Message); // Row 10 (NW-201): "POA" is not a price.
    }
}
```

The columns are chosen when the file is opened, from the same first rows `Read` uses, so you can check them before reading on.
The prices, problems and warnings are the same as `Read` gives; the tests check that on every kind of file. `OpenAsync` takes a
stream, such as an upload. A non-seekable XLSX stream is copied to a temporary file first, because a zip needs random access, and
the copy is deleted when the list is disposed.

## What it handles

| The supplier's file has | What happens |
|---|---|
| Company name, dates and blank rows above the header | The header is the row in the first 25 that names the most fields |
| Headers like `Stock Code`, `Item Description`, `Trade Price (£)` | Matched against [synonyms](src/PriceListImporter/ImportOptions.cs), ignoring case and punctuation; add your own |
| Headers in a language it does not know | An all-text row directly above rows with prices counts as the header; columns are then chosen by content |
| No header at all | Columns chosen by content: prices parse and usually have decimals; codes are unique single tokens with digits; descriptions are longer text with spaces |
| Numeric part codes (`100234`) beside prices | Codes score low as prices (no decimals) and high as codes (unique), so they are not confused |
| Pack size (`Pack of 10`, `x12`, `100/box`), VAT (`20%`, `0.2`, `Z`), brand columns | Read into `PackSize`, `VatRate` and `Brand` when there is a header for them. They only get the columns the part code, description and price leave, so those are chosen exactly as before |
| A barcode column (`EAN`, `GTIN`, `UPC`, or no header at all) | Read into `Barcode` after the GS1 check digit is validated; a UPC that Excel stored as a number gets its leading zero back. When the part codes are themselves EANs, they fill `Barcode` too |
| An unreadable pack size, VAT rate or barcode | A warning in `Warnings`; the row is still imported, with that value null |
| Any other columns (colour, weight, …) | Ignored, or kept in `PriceRow.OtherColumns` with `IncludeOtherColumns = true` |
| Semicolon, tab or pipe delimiters, quoted fields with commas and line breaks | Delimiter detected from the most consistent split |
| Excel's default CSV encoding (Windows-1252), UTF-8, UTF-16 | Byte-order mark, then strict UTF-8, then Windows-1252, so `£` and `€` survive |
| Decimal commas, thousands separators, currency symbols | Per value, and per column for ambiguous values like `1,234` |
| Currency in the header (`Price (£)`) | Applied to the column's rows that do not name their own |
| Section headings (`CABLE & FLEX`), the header repeated on every printed page | Skipped and counted, not reported as problems |
| `POA`, blank prices, negative prices, missing codes, duplicate codes | Each one a `RowProblem`; for duplicates the first row is kept |
| A legacy `.xls` file | `NotSupportedException` telling the user to save it as .xlsx or CSV |
| A damaged or fake `.xlsx` | `InvalidDataException` |
| A file over `MaxBytes` or `MaxRows`, or an XLSX zip bomb | `PriceListTooLargeException`, before the file is read in full |

Here it is on one of the files in [samples](samples/), using the small CLI I included:

```
$ dotnet run --project tools/PriceListImporter.Cli -- samples/northwind-electrical.csv --rows 3
northwind-electrical.csv: csv, utf-8, delimiter ',', decimal '.', header row 4

  PartCode     column A   Header   1.00  Header "Stock Code" is a known name for a part code.
  Description  column B   Header   1.00  Header "Item Description" is a known name for a description.
  Price        column D   Header   1.00  Header "Trade Price (£)" is a known name for a price.
  PackSize     column C   Header   1.00  Header "Pack" is a known name for a pack size.

8 prices, 3 problems, 5 rows skipped (titles, blanks, headings)

  row    5  NW-100               2.10 GBP  Cable tie 100mm natural  [pack 100]
  row    6  NW-101               3.40 GBP  Cable tie 200mm black  [pack 100]
  row    7  NW-102               5.95 GBP  Cable tie 300mm black  [pack 100]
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
    DefaultCurrency = "GBP",        // only when neither the cell nor the header names one (the sample above gets GBP from "Trade Price (£)")
    RequireDescription = false,     // code + price is enough
    Delimiter = ';',                // CSV: default is detected
    MaxBytes = 20_000_000,          // default 100 MB; XLSX may expand to 10× this
    MaxRows = 200_000,              // default 1,000,000
    IncludeOtherColumns = true,     // keep unmapped columns in PriceRow.OtherColumns
};
options.Synonyms[Field.Price].Add("Preis netto");

// When detection picks the wrong column for one supplier, pin it:
options.UseColumn(Field.Price, "F")              // always column F
       .UseHeader(Field.PartCode, "Our Ref");    // or the column headed "Our Ref", and no other
```

A pinned field shows up in `result.Columns` with `MatchMethod.Override`. A header that isn't in the file makes the field
missing rather than letting detection guess.

## Performance

`dotnet run -c Release --project tools/PriceListImporter.Benchmark -- 100000` generates a 100,000-row list in each format (part code, description, pack, price) and reads it 7 times after 2 warm-ups with `Read` and streamed, reporting the median. Peak heap is the largest managed heap seen during a read, above where it started. I measured version 1.2.0 on a Ryzen 7 2700X, .NET 10:

| Format | File size | API | Median | Rows per second | Allocated per read | Peak heap |
|---|---:|---|---:|---:|---:|---:|
| CSV | 6.0 MB | `Read` | 210 ms | 477,043 | 124 MB | 76 MB |
| CSV | 6.0 MB | Streamed | 120 ms | 832,860 | 103 MB | 17 MB |
| XLSX | 2.2 MB | `Read` | 1,109 ms | 90,155 | 480 MB | 62 MB |
| XLSX | 2.2 MB | Streamed | 1,002 ms | 99,803 | 468 MB | 14 MB |

With 1,000,000 rows, `Read` peaked at 742 MB (CSV) and 583 MB (XLSX); streamed, 116 MB and 107 MB, at the same rows per second. What streaming still holds is the part codes seen so far, about 100 bytes each, because duplicate detection needs them. Streaming is also faster, because it never builds the whole file as one string. XLSX is slower than CSV in both because Open XML parsing dominates.

Run back to back against 1.0.0 on the same files, 1.1.0 was about 5–15% slower on CSV and 0–10% on XLSX (the runs are noisy). It does more work: the benchmark file has a `Pack` column, which 1.1.0 now parses on every row and 1.0.0 ignored, and each `PriceRow` carries the new optional fields (about 5 MB more for 100,000 rows).

## Security

The library only reads: it opens no files other than the path you pass, makes no network calls, uses no reflection or regexes,
and evaluates no formulas. I tested it against hostile files, and the tests keep those cases covered:

| Attack | What happens |
|---|---|
| XXE (`<!ENTITY x SYSTEM "file:///etc/passwd">`), billion laughs | Refused: the XML reader prohibits DTDs, so nothing is read or fetched (`InvalidDataException`) |
| XLSX zip bomb, including one that lies about its sizes | Refused from the zip directory, and again while reading, at 10 × `MaxBytes` (`PriceListTooLargeException`) |
| A cell at column `ZZZZZZ`, or a CSV line of millions of commas | Refused past Excel's 16,384 columns (`InvalidDataException`) |
| Huge cells, unclosed quotes, millions of blank lines | Bounded by `MaxBytes` and `MaxRows` |

For uploads:

- **Set `MaxBytes` to what your suppliers really send**, not the 100 MB default. In my worst-case tests a CSV allocated about
  55 × its size (normal files 20–35 ×), and an XLSX, which may expand to 10 × `MaxBytes` of XML, about 20 × that XML and up to
  0.7 s of CPU per MB of `MaxBytes`. A 1–5 MB limit covers almost every price list.
- **Pass the request's `CancellationToken`**, with a timeout if you have one. Reading stops at the next row.
- **Values come back as the supplier wrote them.** A description like `=HYPERLINK(…)` is returned unchanged. If you write the
  values to CSV or Excel later, escape cells starting with `=`, `+`, `-` or `@` there (CSV injection); HTML-encode them for a web
  page, as with any user input.

To report a vulnerability, see [SECURITY.md](https://github.com/dgrabowski-dev/price-list-importer/blob/main/SECURITY.md).

## Versioning and compatibility

I treat the public API as a promise, so:

- [Semantic versioning](https://semver.org). The public API is tracked in [`PublicAPI.Shipped.txt`](src/PriceListImporter/PublicAPI.Shipped.txt) and `PublicAPI.Unshipped.txt` by Microsoft's PublicApiAnalyzers, so **any change to the public surface fails the build** until it is declared. Breaking changes show up in review, not after release.
- Package validation checks the net8.0 and net10.0 builds expose the same API, and compares each release with the previous published one, so a 1.x release can't break code compiled against an earlier one. The tests run on both targets.
- Symbols (`.snupkg`) and Source Link are published, so you can step into the library's code when debugging.
- Release notes: [CHANGELOG.md](CHANGELOG.md).

## Known limitations

- **`Read` keeps the whole file in memory**, and all its rows, up to `MaxBytes` and `MaxRows`. For bigger files, [stream them](#streaming-a-large-file); that still keeps each part code, about 100 bytes a row, to find duplicates.
- **`ReadAsync` and `ReadFileAsync` read asynchronously, but parse synchronously on the calling thread**, as their IntelliSense summaries also say; streamed rows are parsed on the thread that reads them. Parsing is CPU work (about 0.25 s for 100,000 CSV rows, 1 s for XLSX); wrap the call in `Task.Run` if that thread must stay free.
- **Pack size, VAT rate and brand need a header** to be found. Only the barcode is recognised by its values, because its check digit makes that reliable.
- **VAT letter codes** (`S`, `R`) give no rate, because the rate itself isn't in the file; `Z` and `Exempt` give 0.
- **A streamed CSV's encoding is chosen from its first 64 KB.** If those are valid UTF-8, a later byte that isn't is read as Windows-1252, so the text is right, but `Source.Encoding` says utf-8 where `Read` would say windows-1252.
- **Dates in XLSX** are returned as their serial number if a date ends up in a text field. The fields read here should not hold dates.
- **No `.xls` (BIFF) or `.ods`**: the user is told to re-save.
- **Content detection needs at least two data rows** to be confident. A one-row headerless file will often report missing fields.

## Support

I maintain this in my spare time.

- **Bugs and questions:** [open an issue](https://github.com/dgrabowski-dev/price-list-importer/issues/new/choose). An anonymised sample file gets the fastest fix. I usually reply within a week.
- **Security problems:** report them privately, as [SECURITY.md](https://github.com/dgrabowski-dev/price-list-importer/blob/main/SECURITY.md) explains, not in a public issue.
- **Fixes go into the latest 1.x release**, which stays binary compatible, so upgrading is the way to get them.

## Licence

MIT
