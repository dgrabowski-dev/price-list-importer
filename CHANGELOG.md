# Changelog

All notable changes to this package. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the package uses [semantic versioning](https://semver.org).

## [Unreleased]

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
