# Changelog

All notable changes to this package. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the package uses [semantic versioning](https://semver.org).

## [Unreleased]

## [1.2.1] - 2026-12-25

### Added

- A package icon, shown on nuget.org and in the README. No code changes.

## [1.2.0] - 2026-12-25

Binary compatible with 1.1.x. `Read`, `ReadAsync` and the others give the same results as in 1.1.2.

### Added

- Streaming for large files: `PriceListReader.OpenAsync(stream)` and `OpenFileAsync(path)` choose the columns from the first
  rows and return a `StreamedPriceList`, whose `ReadRowsAsync()` is an `IAsyncEnumerable<PriceListEntry>`: one entry per data
  row, holding the imported `Row` (and its `Warnings`) or the `Problem` that rejected it. The results are the same as `Read`'s,
  checked by tests on every kind of file. At 1,000,000 rows the peak heap is 116 MB rather than 742 MB (CSV), and 107 MB rather
  than 583 MB (XLSX). Duplicate detection still keeps each part code, about 100 bytes a row.
- A non-seekable XLSX stream is copied to a temporary file, deleted when the `StreamedPriceList` is disposed.
- The benchmark measures streaming and the peak heap.

### Changed

- The CSV parser reads text in chunks of any size; it gives exactly the rows the 1.1 parser gave (checked against it on a
  million random inputs).
- `Read` and the streaming API share one row importer, so they cannot drift apart.
## [1.1.2] - 2026-12-25

Documentation only; the code is unchanged from 1.1.1.

### Changed

- The XML documentation (IntelliSense) of `ReadAsync` and `ReadFileAsync` now says in its summary that only the I/O is
  asynchronous and parsing runs synchronously on the calling thread, with timings.
- README: an example near the top of pinning columns and of mixed currencies with `DefaultCurrency`; the pipe delimiter is
  written out, because `\|` showed its backslash on nuget.org; the `DefaultCurrency` comment says where the sample's GBP
  comes from.

## [1.1.1] - 2026-12-25

Hardening against hostile uploads, found by testing 1.1.0 with crafted files. No API changes; files that imported with 1.1.0
import the same way.

### Fixed

- A CSV line with millions of delimiters (9 MB of commas took 9 seconds and 4 GB of allocations) is now refused past Excel's
  16,384 columns with `InvalidDataException`, as XLSX already was.
- Very wide files: header matching allocated two strings per cell and synonym (a 9 MB file of 8,000-column rows allocated
  4.8 GB). It now allocates 10× less, and column profiling samples at most 200,000 cells. Files up to 1,000 columns are sampled
  as before.
- Cancellation is checked on every XLSX row and every 256 CSV rows, rather than every 4,096, so a timeout stops a sheet of very
  wide rows promptly.
- Cells longer than any price or barcode are rejected before they are copied.

### Added

- A Security section in the README: what was tested, and how to size `MaxBytes` for uploads.

## [1.1.0] - 2026-12-25

Binary compatible with 1.0.0 (checked by package validation against the published package). Files that imported with 1.0.0 give
the same part codes, descriptions and prices.

### Added

- `PriceListReader.ReadAsync(Stream, …)` and `ReadFileAsync(path, …)` with a `CancellationToken`, for uploads and blob downloads.
- Optional fields `Field.PackSize`, `Field.Barcode`, `Field.VatRate` and `Field.Brand`, read into the new `PriceRow` properties of the same names. Barcodes are validated GTINs (EAN-8, UPC-A, EAN-13, GTIN-14), also found by content, and filled from the part code when the part codes are GTINs. The optional fields only take columns the core fields leave, so those are chosen as in 1.0.0.
- `ImportResult.Warnings`: optional values that could not be read (`ProblemKind.InvalidBarcode`, `UnreadablePackSize`, `UnreadableVatRate`). The row is still imported.
- `ImportOptions.UseColumn(field, "D")` and `UseHeader(field, "Net €")` to pin a field when detection guesses wrong, reported as `MatchMethod.Override`.
- `ImportOptions.IncludeOtherColumns` and `PriceRow.OtherColumns` for the columns the importer does not map.
- `ImportOptions.MaxBytes` (default 100 MB) and `MaxRows` (default 1,000,000), and `PriceListTooLargeException`. Reading stops as soon as a limit is passed.

### Fixed

- An XLSX cell reference past column XFD (such as `ZZZZZZ1`) made the reader allocate millions of empty cells. It is now refused with `InvalidDataException`.
- XLSX zip bombs: the uncompressed size is limited to 10 × `MaxBytes`, checked from the zip directory and again while reading.
- A damaged or fake XLSX file now throws `InvalidDataException`, instead of an `XmlException` or `OpenXmlPackageException` from the libraries underneath.

### Changed

- Files larger than 100 MB or longer than 1,000,000 rows, which 1.0.0 tried to read, now throw `PriceListTooLargeException`. Raise `MaxBytes` or `MaxRows` to read them.
- The shared-string table of an XLSX file is streamed rather than loaded whole.

## [1.0.0] - 2026-12-25

First release.

### Added

- `PriceListReader.Read(Stream)` and `ReadFile(path)` for CSV and XLSX, detected from the content.
- Header detection below title rows; content-based column detection when headers are missing or unknown.
- Price parsing with currency symbols and codes, decimal commas, thousands separators and accounting negatives; per-column handling of ambiguous values.
- Encoding detection for CSV: BOM, strict UTF-8, Windows-1252.
- `RowProblem` for missing codes, missing, unreadable or negative prices, missing descriptions and duplicate codes.
- `ImportOptions` for synonyms, sheet, delimiter, default currency and whether a description is required.
