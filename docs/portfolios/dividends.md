# Dividends

A user can see the dividends of a portfolio in dollars and hryvnia, with totals by year and by asset. They come from the latest
[cash statement](../performance/portfolio-performance.md#portfolio-cash-statements), which the
[broker import](../imports/cash-import.md) fills. The hryvnia amounts use the stored
[NBU rates](../exchange-rates/nbu-exchange-rates.md). Both are read together, so no migration is needed.

## Endpoint

`GET /api/portfolios/{portfolioId}/dividends` needs a signed-in user and their own portfolio. Another user's portfolio is
`404`. An archived portfolio stays readable. The response is `no-store`.

`?from=2025-04-01&to=2025-06-30` limits all amounts to these days. Both days count. Without them the response has all dividends.
One day alone or a first day after the last one returns `400` with the code `InvalidPeriod`. A period without dividends has zero
totals and empty lists.

`periods` does not depend on `from` and `to`. It lists every calendar year, quarter and month with dividends, the newest first and
the longer ones before their parts. The first one is the newest year.

An invented example:

```json
{
  "knownFrom": null,
  "knownThrough": "2025-07-01",
  "periods": [
    { "from": "2025-01-01", "to": "2025-12-31" }, { "from": "2025-04-01", "to": "2025-06-30" }, { "from": "2025-06-01", "to": "2025-06-30" },
    { "from": "2024-01-01", "to": "2024-12-31" }, { "from": "2024-10-01", "to": "2024-12-31" }, { "from": "2024-12-01", "to": "2024-12-31" }
  ],
  "total": { "receivedUsd": "12.75", "withheldUsd": "2.25", "beforeTaxUsd": "15", "beforeTaxUah": "627.5" },
  "years": [
    { "year": 2025, "receivedUsd": "8.5", "withheldUsd": "1.5", "beforeTaxUsd": "10", "beforeTaxUah": "415" },
    { "year": 2024, "receivedUsd": "4.25", "withheldUsd": "0.75", "beforeTaxUsd": "5", "beforeTaxUah": "212.5" }
  ],
  "assets": [
    { "symbol": "DEMO", "name": "Invented fund", "receivedUsd": "12.75", "withheldUsd": "2.25", "beforeTaxUsd": "15", "beforeTaxUah": "627.5" }
  ],
  "payments": [
    { "date": "2025-06-02", "symbol": "DEMO", "receivedUsd": "8.5", "withheldUsd": "1.5", "beforeTaxUsd": "10", "rateToUah": "41.5", "beforeTaxUah": "415" },
    { "date": "2024-12-20", "symbol": "DEMO", "receivedUsd": "4.25", "withheldUsd": "0.75", "beforeTaxUsd": "5", "rateToUah": "42.5", "beforeTaxUah": "212.5" }
  ],
  "bars": [
    { "from": "2024-12-01", "to": "2024-12-31", "receivedUsd": "4.25" }
  ]
}
```

- `receivedUsd` is what the account received, after the withheld tax. `withheldUsd` is that tax. `beforeTaxUsd` is their sum.
- `beforeTaxUah` of a payment is `beforeTaxUsd` at the NBU rate of its day, `rateToUah`. The other hryvnia amounts add these up.
- `rateToUah` is null while the rate of the day is not stored. Every hryvnia amount that needs it is then null too, so a sum is
  never too small.
- All amounts are exact sums. Nothing is rounded.
- A day is the calendar date that the broker recorded, the [same rule as for trades](../exchange-rates/nbu-exchange-rates.md#agreed-broker-date-policy).
  The broker import stores its times in UTC, so imported dividends use the UTC date.
- A cancelled dividend is negative in every amount and uses the rate of the day on which it was cancelled. A tax refund has a
  positive `receivedUsd` and the same amount as a negative `withheldUsd`. It has nothing before tax, so it is 0 UAH and needs no
  rate. Both count on the day on which they happened.
- `symbol` and `name` are null for dividends entered by hand without an asset.
- `bars` is for a chart. It lists `receivedUsd` by month, oldest first, also for months without dividends. More than 24 months become
  quarters, and more than 72 become years. It is empty when there would be only one bar. The example shows only the first one.
- Years and payments start with the newest. Assets start with the largest amount before tax.
- `knownThrough` is the last confirmed day of dividends, or null when none are confirmed. `knownFrom` is the day of the opening
  balance, because earlier dividends are missing. It is null when the statement opens with 0 USD.

## Missing NBU rates

Reading dividends never downloads a rate. Two endpoints count and get the missing ones. They have the same bodies, steps and
failures as those for [all pending trades](../exchange-rates/nbu-exchange-rates.md#all-pending-trades-at-once):

| Method | Path | Behavior |
| --- | --- | --- |
| GET | `/api/portfolios/{portfolioId}/dividends/exchange-rates/pending` | Count dividends whose day has no stored rate |
| POST | `/api/portfolios/{portfolioId}/dividends/exchange-rates/resolve-pending` | Get the missing rates, a few dates per call |

They only store public rates and never change the portfolio, so they also work for an archived one.

This is not a tax report, and the withheld tax has no hryvnia amount. The [tax report](../reports/period-tax-report.md) calculates
the tax on dividends.
