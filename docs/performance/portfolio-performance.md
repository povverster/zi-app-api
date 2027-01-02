# Portfolio value and cash statement

ZiApp shows what a portfolio is worth, its profit, and what the same money would be worth in the S&P 500. It needs three things:

1. The trades and splits.
2. The [cash statement](#portfolio-cash-statements) with deposits, withdrawals, dividends and fees.
3. [Closing prices from Freedom24](../market-prices/freedom24-prices.md), which the API loads by itself.

Everything is calculated again with each request, so a corrected trade changes the past days too. Nothing is saved.

## Endpoints

| Path | Answer |
| --- | --- |
| `GET /api/portfolios/{portfolioId}/value` | One portfolio of the signed-in user. An archived one stays readable. Another user's portfolio is `404` |
| `GET /api/portfolios/value` | All portfolios of the user together, without archived ones |

`?from=2025-01-01&to=2025-12-31` limits the chart and its summary. Both days count. One day alone or a first day after the last one
returns `400` with the code `InvalidPeriod`. Administrators get `403`. Impossible trades, such as a sale of more than was bought, return
`409`. The response is `no-store`. Amounts are strings in dollars, rounded to cents.

An invented example, shortened to two days:

```json
{
  "knownThrough": "2025-02-06",
  "withoutCash": [],
  "missingPrices": [],
  "unusualPrices": [],
  "oldPrices": [],
  "updating": false,
  "periods": [{ "from": "2025-01-01", "to": "2025-12-31" }],
  "points": [
    { "date": "2025-02-03", "valueUsd": "1000", "indexUsd": "1000", "contributedUsd": "1000" },
    { "date": "2025-02-06", "valueUsd": "1122.1", "indexUsd": "1073", "contributedUsd": "1000" }
  ],
  "summary": {
    "from": "2025-02-03", "to": "2025-02-06", "valueUsd": "1122.1", "contributedUsd": "1000",
    "gainUsd": "122.1", "gainPercent": "12.21", "indexUsd": "1073", "differenceUsd": "49.1"
  },
  "now": {
    "date": "2025-02-06", "totalUsd": "1122.1", "cashUsd": "123.1", "cashPercent": "10.97",
    "assets": [{
      "symbol": "DEMO", "name": "Invented fund", "quantity": "18", "priceUsd": "55.5", "valueUsd": "999",
      "costUsd": "900", "gainUsd": "99", "gainPercent": "11", "sharePercent": "89.03"
    }],
    "portfolios": []
  }
}
```

- `points` has one entry per trading day. `valueUsd` is the cash plus all units at their closing price. `contributedUsd` is the value on
  the first day plus deposits less withdrawals. `indexUsd` is the same money in the S&P 500, moved in and out on the same days.
- All three start at the same value. The first day is the last close before the period, or the first day with money.
- `summary` compares the last point with the first one. `gainUsd` is `valueUsd` less `contributedUsd`. It includes dividends and fees.
  The index has no dividends, so the comparison is slightly in favor of the portfolio.
- `now` is the newest trading day and does not depend on the period. `gainUsd` of an asset is its value less the cost of the units that
  are still there, first in, first out. It has no sales or dividends. `portfolios` is filled only for all portfolios together.
- `periods` lists the years, quarters and months with points, the newest first.

## Missing and wrong prices

An amount that needs a missing price is null, and the chart has a gap there. Nothing is guessed.

| Field | Meaning |
| --- | --- |
| `updating` | A price is missing and the API is loading it. Ask again after a few seconds |
| `missingPrices` | Assets without a price for at least one shown day |
| `oldPrices` | Assets whose newest price stays in use although newer ones should exist, with the day of that price |
| `unusualPrices` | Assets whose prices do not fit the user's own trades, so they are not used |
| `withoutCash` | Portfolios without a cash statement. They are in `now`, but not in the chart |
| `knownThrough` | The last confirmed day of deposits and dividends. Null while a part is not confirmed |

- On a day without a price, the price of up to ten days before is used.
- A price is old when it is more than four weekdays behind, or behind at all after a failed update.
- Prices do not fit when a trade is below 60% or above 167% of the closes around it. The usual reason is a split that is missing in the
  catalog. Freedom24 divides its old prices after a split, so the API multiplies old quantities by the splits that came later.
- Cash below zero means that a deposit is missing. It counts as zero in the shares.

## Portfolio cash statements

Use `GET /api/portfolios/{portfolioId}/performance/cash` as the owner. A portfolio with no statement returns revision 0, a null opening balance and empty movements. A saved zero opening returns the string `"0"`. Add `?revision=1` to retrieve an immutable saved revision. Archived portfolios remain readable.

Send the complete statement to the same URL with `PUT`, the authenticated cookie and the usual CSRF header. An invented example:

```json
{
  "expectedRevision": 0,
  "openingAt": "2025-02-03T16:00:00-05:00",
  "openingUsd": "200",
  "flowsConfirmedThrough": "2025-02-06T16:00:00-05:00",
  "dividendsConfirmedThrough": "2025-02-06T16:00:00-05:00",
  "movements": [
    { "kind": "Deposit", "amountUsd": "100", "effectiveAt": "2025-02-04T09:30:00-05:00" },
    { "kind": "NetDividend", "amountUsd": "12.10", "effectiveAt": "2025-02-06T16:00:00-05:00" },
    { "kind": "Withdrawal", "amountUsd": "100", "effectiveAt": "2025-02-06T16:00:00-05:00" }
  ]
}
```

- Opening USD is the known nonnegative cash balance **at** the opening instant, including activity through that instant. Supply movements strictly after opening. Use positive USD decimal strings (up to 16 integer and 12 fractional digits). Deposits and withdrawals are external flows. A dividend is the net amount credited. Optionally attach a catalog USD `instrumentId` to a dividend. Derive trade proceeds, fees and reinvestment buys from trades. Settlement of an already-counted trade adds nothing to the cash.
- A `Fee` is a broker cost that belongs to no trade or deposit. Like a trading fee, it lowers the return. Trade cash is rounded to whole cents, as a broker settles it.
- `deductedUsd` is optional. It is the fee taken from a deposit or the tax withheld from a dividend. It is for information only, because `amountUsd` no longer contains it.
- `brokerOperationIds` marks a movement from the [broker file import](../imports/cash-import.md). Send such movements back unchanged. Only an imported dividend can have a negative `amountUsd` or `deductedUsd`, when the broker cancelled it or returned the tax. `symbol` in a response names the asset of a dividend.
- Both coverage fields are independently nullable. A supplied instant confirms **all** corresponding movements in the interval after opening through that instant, including a period with none. An empty list by itself establishes no coverage. Later known entries may be recorded while coverage ends earlier. The response retains the original movement timestamp including its offset and returns a UTC instant for valuation.
- A successful PUT returns the new revision. For an edit, read the current revision, supply that number as `expectedRevision` and submit the entire corrected list. Prior revisions remain readable. An identical retry against the same base revision and line order returns the already-saved revision while it is current. On a stale or conflicting edit (409), read the latest before reconciling. Archived portfolios reject edits (409). Other owners receive 404.
- The portfolio value, the dividends and the tax report use the latest revision.
- Migration `20261211203520_AddPortfolioCashStatements` follows `AddDailyCloses`. Both tables start empty. Downgrade refuses to erase a statement, including confirmed zero balances. The API tests cover the cash fixture, simultaneous edits, access control, validation and migration safety.
- Migration `20270101121348_ImportCashOperations` adds the `deducted_usd` and `broker_operation_ids` columns and the `Fee` kind. Saved statements keep their values. Downgrade refuses to run while a statement has imported data or a fee.

## Web pages and tests

The chart is on the [portfolio page and on Overview](../../../zi-app-web/docs/performance-ui.md). `PortfolioValueTests` and
`PortfolioValueApiTests` cover the calculation, the gaps and the access rules with invented prices. The web tests with the real API repeat
the example above, including a split of 2 to 1. Prices are seeded only in temporary databases.
