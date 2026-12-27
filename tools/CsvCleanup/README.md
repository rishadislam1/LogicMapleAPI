# LogicMaple CSV Cleanup 1.1.0

Cleans a CSV file on your own computer: column mapping, whitespace normalization, duplicate preview and removal by key, a validation report and export to a new file. Nothing is uploaded and the original file is opened read-only.

## Requirements

.NET 10 runtime or newer. CI builds and tests it on Linux (Ubuntu); it is also tested on Windows 11. macOS has not been tested.

## Install

Unpack `logicmaple-csv-<version>.zip` into a folder and check it against the `.sha256` file. Run it with:

```
dotnet logicmaple-csv.dll --help
```

## Activate

Previews with `--dry-run` are free and work offline. Writing a file needs a licence that the server confirms each time, so export does not work offline.

1. Sign in on the website, open My licences and create an activation code. It works once and expires after ten minutes.
2. Run `dotnet logicmaple-csv.dll activate --server https://your-logicmaple-api --code CODE`.
3. `dotnet logicmaple-csv.dll status` checks the licence; `deactivate` frees the seat.

The device token is stored in your user profile (`LogicMaple/csv-cleanup.licence.json`). No password or shared secret is stored. Your CSV files are never sent anywhere.

## Use

Preview first. This writes nothing:

```
dotnet logicmaple-csv.dll customers.csv --key email --ignore-case --dry-run
```

Then export to a new file, with a saved report:

```
dotnet logicmaple-csv.dll customers.csv --key email --ignore-case --output clean.csv --report report.json
```

Rename and select columns with `--map name="Full name" --map email=Email`; keys then use the new names.

## Behaviour

- Input is UTF-8, with or without a byte order mark, comma separated, up to 50 MB. Quoted commas, quotes and line breaks are supported.
- Malformed input (unclosed or stray quotes, uneven field counts, duplicate column names, invalid UTF-8) is reported with line numbers and nothing is written.
- Spaces and tabs are trimmed and collapsed. Line breaks inside quoted cells are kept.
- The first row with a key is kept. Rows whose key is entirely empty are never treated as duplicates.
- Cells that a spreadsheet could run as a formula get a leading apostrophe. Plain numbers such as `-42` are unchanged.
- Output is UTF-8 with a byte order mark and CRLF line endings. The same input and options give the same bytes.
- Existing files are never replaced. A failed write leaves no partial file.

## Build and release

From this folder, `./package.ps1` builds a candidate. A release needs explicit approval of the exact version: `./package.ps1 -ApproveVersion 1.0.0`. Building a release does not publish or sell it.
