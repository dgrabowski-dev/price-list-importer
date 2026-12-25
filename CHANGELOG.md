# Changelog

All notable changes to this package. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the package uses [semantic versioning](https://semver.org).

## [Unreleased]

First release, to be published as 1.0.0.

### Added

- `PriceListReader.Read(Stream)` and `ReadFile(path)` for CSV and XLSX, detected from the content.
- Header detection below title rows; content-based column detection when headers are missing or unknown.
- Price parsing with currency symbols and codes, decimal commas, thousands separators and accounting negatives; per-column handling of ambiguous values.
- Encoding detection for CSV: BOM, strict UTF-8, Windows-1252.
- `RowProblem` for missing codes, missing, unreadable or negative prices, missing descriptions and duplicate codes.
- `ImportOptions` for synonyms, sheet, delimiter, default currency and whether a description is required.
