# Security policy

PriceListImporter is meant to read files that other people upload, so I treat anything a hostile file can do as a security issue.

## Supported versions

| Version | Security fixes |
|---|---|
| 1.2.x (latest) | Yes |
| Older 1.x | No: upgrade to the latest 1.x, which stays binary compatible |

## Reporting a vulnerability

**Please don't open a public issue.** Report it privately through GitHub:
[Security → Report a vulnerability](https://github.com/dgrabowski-dev/price-list-importer/security/advisories/new).

It helps to include:

- the package version and .NET version
- the file that triggers it, or a script that generates it (zipped, if it's a zip bomb)
- what happened: memory or CPU used, time taken, exception, or anything read or fetched

I'll acknowledge the report within 7 days, keep you updated, publish a fix and a GitHub security advisory, and credit you
unless you'd rather not be named. This is a one-person, spare-time project, so there's no bug bounty.

## In scope

- A file that makes the library read any file other than the one you passed, or make a network request
- A file that gets past `MaxBytes` or `MaxRows`, or uses far more memory or CPU than the
  [README's security section](README.md#security) says (about 55 × the file size for CSV in the worst case)
- A file that crashes the process (for example a stack overflow) instead of throwing an exception you can catch
- A file that keeps reading after its `CancellationToken` was cancelled

## Not in scope

- Values returned as the supplier wrote them, such as `=HYPERLINK(…)` in a description. Escape them where you write them out
  (CSV injection, HTML); the README explains how.
- Limits you raised yourself: a 2 GB `MaxBytes` lets a 2 GB file through, as intended.
- Vulnerabilities in your own app's upload handling, or in .NET itself (report those to Microsoft).