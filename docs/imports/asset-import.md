# Import catalog assets from broker files

Super administrators can compare the catalog with the stocks and ETFs named in Freedom24 exports.
This reads assets only. It never saves trades, payments, account details or the files.
Users [import their own trades](trade-import.md) separately, after these assets exist.

There are two ways to save:

| Option | Adds missing assets | Corrects names | Deletes assets that are not in the files |
| --- | --- | --- | --- |
| Import | Yes | Yes | No |
| Replace (danger zone) | Yes | Yes | Yes, unless one of them is in use |

Either every change is saved, or none.

## Files

Two Freedom24 Excel exports are supported, with English column titles:

| Export | What is used |
| --- | --- |
| Trades | The `Ticker` column |
| Cash flow | The ticker and, for dividends, the asset name in the `Comment` column |

Upload both to get the most names. Columns are found by title, so their order does not matter.
A currency exchange such as `EUR/USD` is ignored. `DEMO.US` becomes the symbol `DEMO`.
Tickers from another market are returned as unsupported, because ZiApp holds USD assets only.

The files do not contain the ISIN or splits. The broker also labels the same ETF
both `stocks` and `funds`, so its label is not used. The administrator fills these in.
Splits are still [recorded separately](../holdings/splits-and-holdings.md).

## Endpoints

All require a super administrator, and the `POST` requests also need `X-CSRF-TOKEN`. Follow the
[authentication flow](../security/authentication.md). Responses are `no-store`.

| Method | Path | Result |
| --- | --- | --- |
| POST | `/api/instruments/import/preview` | 200, the comparison. Saves nothing |
| POST | `/api/instruments/import` | 200, the added assets and the numbers of renamed and deleted ones |
| GET | `/api/instruments/usage` | 200, every catalog asset with `isUsed` and `splits`, as in `notInFiles` below |
| POST | `/api/instruments/delete` | 200, the same result as an import |

Send 1–10 workbooks as `multipart/form-data` in the `files` field, at most 2 MB in total.
The public nginx site has the same limit. An invented response:

```json
{
  "missing": [{ "symbol": "DEMO", "name": "Invented Fund ETF" }, { "symbol": "TEST", "name": null }],
  "existing": [],
  "unsupportedTickers": ["FAKE.EU"],
  "renamed": [
    { "id": "019a0000-0000-7000-8000-000000000001", "symbol": "OLD", "name": "Old Name", "fileName": "New Name" }
  ],
  "notInFiles": [
    { "id": "019a0000-0000-7000-8000-000000000002", "symbol": "EXTRA", "name": "Unused Fund", "isUsed": false, "splits": 1 }
  ]
}
```

`renamed` lists assets whose name in the files differs from the catalog. `notInFiles` lists every other catalog asset.

Then send what the administrator confirmed. New assets are limited to 500 at once.
`names` and `delete` are optional and take IDs from the preview:

```json
{
  "instruments": [
    { "symbol": "DEMO", "name": "Invented Fund ETF", "type": "Etf", "isin": null }
  ],
  "names": [{ "id": "019a0000-0000-7000-8000-000000000001", "name": "New Name" }],
  "delete": ["019a0000-0000-7000-8000-000000000002"]
}
```

The rules are the same as for [one catalog instrument](../trading/manual-trade-entry.md#instrument-rules-and-corrections).

## Deleting assets

A replacement deletes assets that are not in the files. To delete chosen assets without any files, send their IDs to
`POST /api/instruments/delete` as `{ "ids": ["019a0000-0000-7000-8000-000000000002"] }`. Both are permanent, for every user,
and also delete the asset's splits and stored daily prices.

An asset is in use when any trade or dividend of any user points to it, including replaced trades and archived
portfolios. If one asset to delete is in use, the whole request is refused with `InUse` and nothing changes.
The check and the deletion hold the exclusive ledger lock, so no trade can start to use the asset in between.
Any future way to delete an asset must follow the same rule.

## Errors

| Status and code | Meaning | `subject` |
| --- | --- | --- |
| 400 `UnsupportedFile` | Not a supported export. No file was used | File name |
| 400 `InvalidInput` | No files, too many files, no changes, or an incomplete asset | Symbol, when known |
| 409 `Duplicate` | The symbol or ISIN is repeated or already taken | Symbol |
| 409 `InUse` | Trades or dividends use an asset to delete | Symbols |
| 409 `Changed` | An asset to rename or delete no longer exists | |

A request over the size limit returns 400 from the API, or 413 when nginx stops it first.
The connection closes early, so a browser may report a network error instead. Missing sessions return 401 and regular users 403.

## Private data

Exports contain a person's name and account numbers. Uploads stay in memory and are not logged.
Keep real files out of the repository. Tests build invented workbooks with
[TestWorkbook](../../tests/ZiApp.UnitTests/BrokerImports/TestWorkbook.cs).

[XlsxReader](../../src/ZiApp.Application/BrokerImports/XlsxReader.cs) needs no extra package. It returns plain cell
values, refuses DTDs and stops at 32 MB of expanded content. Dates stay Excel serial numbers.
