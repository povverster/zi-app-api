# Dividends

A user can see the dividends of a portfolio with totals by year and by asset. They come from the latest
[cash statement](../performance/portfolio-performance.md#portfolio-cash-statements), which the
[broker import](../imports/cash-import.md) fills. Nothing is stored or changed here, so no migration is needed.

## Endpoint

`GET /api/portfolios/{portfolioId}/dividends` needs a signed-in user and their own portfolio. Another user's portfolio is
`404`. An archived portfolio stays readable. The response is `no-store`.

An invented example:

```json
{
  "knownFrom": null,
  "knownThrough": "2025-07-01",
  "total": { "receivedUsd": "12.75", "withheldUsd": "2.25" },
  "years": [
    { "year": 2025, "receivedUsd": "8.5", "withheldUsd": "1.5" },
    { "year": 2024, "receivedUsd": "4.25", "withheldUsd": "0.75" }
  ],
  "assets": [{ "symbol": "DEMO", "name": "Invented fund", "receivedUsd": "12.75", "withheldUsd": "2.25" }],
  "payments": [
    { "date": "2025-06-02", "symbol": "DEMO", "receivedUsd": "8.5", "withheldUsd": "1.5" },
    { "date": "2024-12-20", "symbol": "DEMO", "receivedUsd": "4.25", "withheldUsd": "0.75" }
  ]
}
```

- `receivedUsd` is what the account received, after the withheld tax. `withheldUsd` is that tax. Their sum is the dividend before tax.
- All amounts are exact sums. Nothing is rounded.
- Days and years are in UTC.
- A cancelled dividend is negative in both fields. A tax refund has a positive `receivedUsd` and the same amount as a negative
  `withheldUsd`. Both count in the year in which they happened.
- `symbol` and `name` are null for dividends entered by hand without an asset.
- Years and payments start with the newest. Assets start with the largest received amount.
- `knownThrough` is the last confirmed day of dividends, or null when none are confirmed. `knownFrom` is the day of the opening
  balance, because earlier dividends are missing. It is null when the statement opens with 0 USD.

This is not a tax report. It has no hryvnia amounts, NBU rates or tax rates. Dividend tax reporting is still a later stage.
