# Import trades from a broker file

A user can import the stock and ETF trades of one Freedom24 export into their own USD portfolio.
The file is compared with the portfolio first. Nothing is saved until the user confirms that comparison.
[Deposits and dividends](cash-import.md) have their own import.

There are two ways to save:

| Option | Adds new trades | Updates changed trades | Deletes trades that are not in the file | Overwrites the owner's corrections |
| --- | --- | --- | --- | --- |
| Import | Yes | Yes | No | No |
| Replace (danger zone) | Yes | Yes | Yes | Yes |

Either every change of an import is saved, or none.

## File

Only the Freedom24 **Trades** export is supported, as Excel with English column titles.
Columns are found by title, so their order does not matter. The limit is 2 MB.

- `DEMO.US` becomes the symbol `DEMO`. Tickers from another market stop the import.
- Currency exchanges such as `EUR/USD` are counted and skipped.
- The broker's number is kept as `brokerTransactionId`.
- A row stops the whole file when it repeats a number, is not in USD, or cannot be read exactly.
  This includes an amount that differs from quantity × price by more than 0.01. The error names the row.

### Time zone

The file names no time zone. Its settlement date is a midnight shifted by the same hours as the trade time,
so the shift is read from the file, separately for the European summer and winter.
Without a usable settlement date, summer times are taken as UTC and winter times as one hour behind UTC.
Trades are stored in UTC. The shift is at most three hours, so a trade in regular US market hours keeps its date.
The NBU rate uses that [calendar date](../trading/manual-trade-entry.md#precision-and-source-timestamps).

## How trades are matched

Each trade in the file takes at most one trade of the portfolio, by the first rule that fits:

1. The same broker number.
2. A trade the owner corrected, when the file still shows what an earlier version said.
3. A trade entered by hand without a number: same asset, side, quantity, price and calendar date.

A match by the second rule keeps the owner's correction. Only a replacement overwrites it.
Any other difference is an update. It is saved as an [audited correction](../trading/manual-trade-entry.md#audited-corrections)
with the reason `Freedom24 import`, so it keeps the FIFO order and needs its NBU rate resolved again.

Imported trades start without an NBU rate. The owner can then
[resolve all of them together](../exchange-rates/nbu-exchange-rates.md#all-pending-trades-at-once).

## What stops an import

- **Missing assets.** Nothing is compared until an administrator [adds them](asset-import.md).
- **Too few purchases.** A sale larger than the earlier purchases is listed by symbol, separately for each option.
  Often a [split is not recorded](../holdings/splits-and-holdings.md) or the file does not cover the whole period.

## Replacement

A replacement permanently deletes every current trade that is not in the file, together with its correction history.
This includes trades entered by hand. The preview lists them in `notInFile`.

Trades used by a saved tax report are the exception. They leave all current results but stay
in the database as superseded trades, so the report still has its sources.

A file without any trade is refused. It can never empty a portfolio.

## Endpoints

Both need a signed-in user, `X-CSRF-TOKEN` and the user's own portfolio. Responses are `no-store`.

| Method | Path | Form fields | Result |
| --- | --- | --- | --- |
| POST | `/api/portfolios/{portfolioId}/trades/import/preview` | `file` | 200, the comparison. Saves nothing |
| POST | `/api/portfolios/{portfolioId}/trades/import` | `file`, `version`, `replace` | 200, the numbers of added, updated and deleted trades |

An invented preview:

```json
{
  "version": "5F1C…",
  "firstTradeAtUtc": "2025-01-15T14:30:05+00:00",
  "lastTradeAtUtc": "2025-01-15T14:30:05+00:00",
  "currencyExchanges": 1,
  "missingAssets": [],
  "unsupportedTickers": [],
  "added": [
    {
      "id": null, "symbol": "DEMO", "side": "Buy", "executedAtUtc": "2025-01-15T14:30:05+00:00",
      "quantity": "2", "unitPriceUsd": "10.5", "feeUsd": "1", "brokerTransactionId": "101"
    }
  ],
  "updated": [],
  "keptCorrections": [],
  "unchanged": 0,
  "notInFile": [],
  "oversold": [],
  "oversoldAfterReplacement": []
}
```

`updated` and `keptCorrections` hold pairs of `current` and `file`.

To save, send the same file again with the `version` of its preview. The version covers the whole comparison.
If the portfolio, the catalog, the splits or the file changed in the meantime, the import is refused with `Changed`.

## Errors

| Status and code | Meaning |
| --- | --- |
| 400 `UnsupportedFile` | Not a Freedom24 Trades export in English |
| 400 `InvalidRow` | A row cannot be read exactly. `subject` is its row number |
| 400 `NoTrades` | The file has no stock or ETF trade |
| 400 `UnsupportedCurrency` | The portfolio or an asset is not in USD |
| 409 `Archived` | Restore the portfolio first |
| 409 `NotReady` | Assets or earlier purchases are missing |
| 409 `Changed` | Something changed after the preview. Check the file again |

Another person's portfolio returns 404. Administrators get 403.
Files over the limit behave as in the [asset import](asset-import.md#errors).

## Private data

The upload stays in memory and is neither stored nor logged. See the
[rules for broker files](asset-import.md#private-data).
