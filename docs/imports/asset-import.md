# Add catalog assets from broker files

Super administrators can find the stocks and ETFs named in Freedom24 exports that the
catalog does not have yet, complete them and add them together. This reads assets only.
It never saves trades, payments, account details or the files. Importing a person's own
operations is a later stage and will need these assets to exist first.

## Files

Two Freedom24 Excel exports are supported, with English column titles:

| Export | What is used |
| --- | --- |
| Trades | The `Ticker` column |
| Cash flow | The ticker and, for dividends, the asset name in the `Comment` column |

Upload both to get the most names. Columns are found by title, so their order does not matter.
A currency exchange such as `EUR/USD` is ignored. `DEMO.US` becomes the symbol `DEMO`.
Tickers from another market are returned as unsupported, because ZiApp holds USD assets only.

The files do not contain the exchange, the ISIN or splits. The broker also labels the same ETF
both `stocks` and `funds`, so its label is not used. The administrator fills these in.
Splits are still [recorded separately](../holdings/splits-and-holdings.md).

## Endpoints

Both require a super administrator and `X-CSRF-TOKEN`. Follow the
[authentication flow](../security/authentication.md). Responses are `no-store`.

| Method | Path | Result |
| --- | --- | --- |
| POST | `/api/instruments/import/preview` | 200, the comparison. Saves nothing |
| POST | `/api/instruments/import` | 200, the added assets |

Send 1–10 workbooks as `multipart/form-data` in the `files` field, at most 2 MB in total.
The public nginx site has the same limit. An invented response:

```json
{
  "missing": [{ "symbol": "DEMO", "name": "Invented Fund ETF" }, { "symbol": "TEST", "name": null }],
  "existing": [],
  "unsupportedTickers": ["FAKE.EU"]
}
```

The files do not name the exchange, so a symbol already in the catalog on any exchange counts as existing.
Then send the completed assets, up to 500 at once:

```json
{
  "instruments": [
    { "symbol": "DEMO", "exchangeCode": "ARCA", "name": "Invented Fund ETF", "type": "Etf", "isin": null }
  ]
}
```

The rules are the same as for [one catalog instrument](../trading/manual-trade-entry.md#endpoints).
All assets are added, or none.

## Errors

| Status and code | Meaning | `subject` |
| --- | --- | --- |
| 400 `UnsupportedFile` | Not a supported export. No file was used | File name |
| 400 `InvalidInput` | No files, too many files, or an incomplete asset | Symbol, when known |
| 409 `Duplicate` | The symbol and exchange, or the ISIN, is repeated or already taken | Symbol, when repeated in the request |

A request over the size limit returns 400 from the API, or 413 when nginx stops it first.
The connection closes early, so a browser may report a network error instead. Missing sessions return 401 and regular users 403.

## Private data

Exports contain a person's name and account numbers. Uploads stay in memory and are not logged.
Keep real files out of the repository. Tests build invented workbooks with
[TestWorkbook](../../tests/ZiApp.UnitTests/BrokerImports/TestWorkbook.cs).

[XlsxReader](../../src/ZiApp.Application/BrokerImports/XlsxReader.cs) needs no extra package. It returns plain cell
values, refuses DTDs and stops at 32 MB of expanded content. Dates stay Excel serial numbers.
