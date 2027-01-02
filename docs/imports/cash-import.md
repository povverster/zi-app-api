# Import deposits and dividends from broker files

A user can import the deposits, dividends, withheld tax and broker fees of a Freedom24 account into the
[cash statement](../performance/portfolio-performance.md#portfolio-cash-statements) of their own USD portfolio.
The files are compared with the statement first. Nothing is saved until the user confirms that comparison.
[Import the trades](trade-import.md) before, otherwise the calculated cash is wrong.

There are two ways to save:

| Option | Adds and updates | Movements that are not in the files | Opening balance |
| --- | --- | --- | --- |
| Import | Yes | Stay | Stays. A first statement opens with 0 USD |
| Replace (danger zone) | Yes | Deleted, also those entered by hand | Becomes 0 USD |

Each save creates the next revision of the statement, so either every change is saved, or none.

## Files

Both files are required, as Excel with English column titles, for the whole period since the account was opened.
The limit is 2 MB for both together.

| Form field | Export | Used for |
| --- | --- | --- |
| `file` | **Cash flow** | Deposits, dividends, taxes and fees |
| `trades` | **Trades** | The dollars received for euros, and the time zone of the cash flow file |

This is how the operations are read:

| Operation | Result |
| --- | --- |
| Card payment, bank transfer, digital assets, commission paid with points | `Deposit` |
| Other fees that name the amount of a deposit made within a day before | Deducted from that deposit |
| Any other fee, negative cash balance fee | `Fee` |
| Dividends and taxes | `NetDividend` |
| Trading fee | Skipped. The trades already contain it |
| Anything else, including outgoing transfers | The import stops and names the operation |

- A deposit is the amount after its fee. The fee is kept in `deductedUsd`.
- A deposit in euros counts as the **dollars received**, at the time of the exchange. Euros are sold in the order
  they arrived. Euros that are not exchanged yet are reported in `unconvertedEur` and not imported.
- Dividends and taxes with the same asset, record date and UTC day are one movement. Its amount is what the account
  received, and the tax is in `deductedUsd`.
- A broker can cancel a dividend and pay it again later. The result is then a negative amount, or a tax refund with
  a negative `deductedUsd`.
- A row that repeats a number or cannot be read exactly stops the import. The error names the row.

Fees of the sending bank are not in the files, so they are not imported.

### Time zone

The cash flow file names no time zone. Each trading fee has the time of its trade, whose UTC time is known from the
Trades file. The shift is read from these pairs, separately for the European summer and winter. Without a pair, summer
times are taken as UTC and winter times as one hour ahead of UTC.

## How movements are matched

Each movement keeps the broker's operation numbers in `brokerOperationIds`, separated by spaces.
A movement in the files takes at most one saved movement, by the first rule that fits:

1. The same kind and the same first broker number.
2. A movement entered by hand: same kind, amount and UTC day, and no other asset. It then gets the broker's numbers.

The same files imported again change nothing. Movements up to the time of a saved opening balance are counted in
`beforeOpening` and skipped, because that balance already contains them.

An import also confirms deposits and dividends, so that quiet weeks do not look like missing data.
The cash flow file contains the time of its export (`dcterms:created` in `docProps/core.xml`). Everything is confirmed
**through the day before the export**, in UTC, because more can still happen on the day itself. To confirm a whole year,
export the files on January 1 or later. `knownThroughUtc` in the preview shows the result.

- Without a usable export time, the last operation in the file counts. A time before that operation or in the future is not usable.
- The file does not say which period was chosen in Freedom24. Always export the whole period, up to today.
- An import never moves a later confirmation back.

## Check the result

The preview shows `cashUsd`, the calculated cash after all movements and trades. Compare it with the cash in Freedom24.
If it is different, something is missing. `negativeOn` is the first UTC day that ends below zero.
Neither stops the import.

## Endpoints

Both need a signed-in user, `X-CSRF-TOKEN` and the user's own portfolio. Responses are `no-store`.

| Method | Path | Form fields | Result |
| --- | --- | --- | --- |
| POST | `/api/portfolios/{portfolioId}/performance/cash/import/preview` | `file`, `trades` | 200, the comparison. Saves nothing |
| POST | `/api/portfolios/{portfolioId}/performance/cash/import` | `file`, `trades`, `version`, `replace` | 200, `added`, `updated`, `deleted` and `cashUsd` |

An invented preview:

```json
{
  "version": "5F1C…",
  "lastOperationAtUtc": "2025-01-20T12:00:00+00:00",
  "knownThroughUtc": "2025-02-02T23:59:59+00:00",
  "missingAssets": [],
  "unsupportedTickers": [],
  "unsupportedOperations": [],
  "totals": { "deposits": "98", "depositFees": "2", "dividends": "17", "withheldTax": "3", "otherFees": "0" },
  "unconvertedEur": "0",
  "beforeOpening": 0,
  "added": [
    {
      "kind": "Deposit", "symbol": null, "effectiveAtUtc": "2025-01-15T12:00:00+00:00",
      "amountUsd": "98", "deductedUsd": "2", "brokerOperationIds": "1 2"
    },
    {
      "kind": "NetDividend", "symbol": "DEMO", "effectiveAtUtc": "2025-01-20T12:00:00+00:00",
      "amountUsd": "17", "deductedUsd": "3", "brokerOperationIds": "3 4"
    }
  ],
  "updated": [],
  "unchanged": 0,
  "notInFile": [],
  "balance": { "openingAtUtc": "2025-01-15T11:59:59+00:00", "openingUsd": "0", "cashUsd": "115", "negativeOn": null },
  "balanceAfterReplacement": { "openingAtUtc": "2025-01-15T11:59:59+00:00", "openingUsd": "0", "cashUsd": "115", "negativeOn": null },
  "canImport": true,
  "canReplace": false
}
```

`updated` holds pairs of `current` and `file`.

To save, send the same files again with the `version` of their preview. If the portfolio, the catalog, the trades or
the files changed in the meantime, the import is refused with `Changed`.

## Errors

| Status and code | Meaning |
| --- | --- |
| 400 `UnsupportedFile`, `UnsupportedTradesFile` | Not the Freedom24 export expected in that field |
| 400 `InvalidRow`, `InvalidTradesRow` | A row cannot be read exactly. `subject` is its row number |
| 400 `UnfundedConversion` | An exchange sells more euros than were deposited. `subject` is its number |
| 400 `NoOperations` | The cash flow file has nothing to import. It can never empty a statement |
| 400 `UnsupportedCurrency` | The portfolio or an asset is not in USD |
| 409 `Archived` | Restore the portfolio first |
| 409 `NotReady` | An asset is missing or an operation is not supported |
| 409 `Changed` | Something changed after the preview. Check the files again |

Missing assets must be [added by an administrator](asset-import.md) first.
Another person's portfolio returns 404. Administrators get 403.

## Private data

The uploads stay in memory and are neither stored nor logged. Comments can name people and accounts, so they are never
saved or returned. See the [rules for broker files](asset-import.md#private-data).
