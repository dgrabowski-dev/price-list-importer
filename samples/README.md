# Sample price lists

Made-up suppliers and products, each shaped like a real problem file. `SampleFileTests` reads every one, so these stay correct.

| File | What makes it awkward |
|---|---|
| `northwind-electrical.csv` | Title and date rows above the header; a section heading; "POA" and blank prices; a duplicate code; a header repeated mid-file, as exports of printed lists do |
| `brennerei-werkzeug.csv` | Semicolons, decimal commas, euro signs and German headers the importer has no synonyms for; commas inside descriptions |
| `harbour-plumbing.csv` | No header at all; Windows-1252 encoding with £ signs; quoted descriptions with commas |
