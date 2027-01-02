# Balance records and the S&P 500

A user can record what the broker shows from time to time: the value of the whole account and the S&P 500 level.
The API then calculates what the same money would be worth in the S&P 500. It needs no market prices.
The [daily performance](../performance/portfolio-performance.md) is separate and still needs a price source.

## Records

A portfolio has at most one record per day.

| Field | Rule |
| --- | --- |
| `date` | From 2000-01-01 to today. The day can have started already somewhere in the world |
| `balanceUsd` | Cash, stocks and ETFs together. From 0 to 1,000,000,000,000 in whole cents |
| `indexLevel` | The level of the price index, from 500 to 1,000,000 with up to 4 decimals. It was never below 500 since 2000 |

Deposits and withdrawals are not entered here. They come from the latest
[cash statement](../performance/portfolio-performance.md#portfolio-cash-statements), so an
[import](../imports/cash-import.md) changes the comparison at once.

## Calculation

1. The index balance starts with the balance of the first record.
2. For each later record it grows by `index level / previous index level`.
3. Deposits after the previous record are added, and withdrawals are subtracted, up to and including the day of the record.
   Days are in UTC. Money that arrives on the day of a record counts as part of its balance.
4. A deposit on the day of a record is added as it is. On a day between two records, the index level is estimated on a
   straight line between them, and the deposit grows from that level.

Gain is the last balance less the total paid in, which is the first balance and all later deposits less withdrawals.
Both percentages are shares of the total paid in. They are not annualized or time-weighted.
The price index has no dividends, so a fund that follows it would earn a little more.

An invented example with a deposit on the day of the second record and one halfway to the third:

| Date | Balance | Index level | Deposits | Index balance | Difference |
| --- | --- | --- | --- | --- | --- |
| 2025-01-01 | 1000 | 5000 | 0 | 1000 | 0 |
| 2025-02-01 | 1600 | 5500 | 550 | 1000 × 1.1 + 550 = 1650 | −50 |
| 2025-03-03 | 1900 | 6050 | 115.5 | 1650 × 1.1 + 115.5 × 6050 / 5775 = 1936 | −36 |

### Missing deposits

A deposit that ZiApp does not know looks like a gain. The response therefore says which days are covered:

- `depositsKnownThrough` is the last confirmed day of deposits, or null when none are confirmed. An import confirms them
  [through the day before the export](../imports/cash-import.md#how-movements-are-matched).
- `depositsKnownFrom` is the day of the opening balance. It is null when the statement opens with 0 USD,
  because then nothing came before.

## Endpoints

All need a signed-in user and their own portfolio. Changes also need `X-CSRF-TOKEN`. Responses are `no-store`.
Every call returns the whole comparison, because one record changes all later ones.

| Method | Path | Body |
| --- | --- | --- |
| GET | `/api/portfolios/{portfolioId}/balances` | |
| POST | `/api/portfolios/{portfolioId}/balances` | `date`, `balanceUsd`, `indexLevel` |
| PUT | `/api/portfolios/{portfolioId}/balances/{date}` | `balanceUsd`, `indexLevel` |
| POST | `/api/portfolios/{portfolioId}/balances/{date}/delete` | |

The first two records of the example return:

```json
{
  "depositsKnownFrom": null,
  "depositsKnownThrough": "2025-02-01",
  "records": [
    {
      "date": "2025-01-01", "balanceUsd": "1000", "indexLevel": "5000", "depositsUsd": "0",
      "indexBalanceUsd": "1000", "differenceUsd": "0"
    },
    {
      "date": "2025-02-01", "balanceUsd": "1600", "indexLevel": "5500", "depositsUsd": "550",
      "indexBalanceUsd": "1650", "differenceUsd": "-50"
    }
  ],
  "summary": {
    "startUsd": "1000", "depositsUsd": "550", "contributedUsd": "1550", "balanceUsd": "1600",
    "gainUsd": "50", "gainPercent": "3.23", "indexBalanceUsd": "1650", "indexGainUsd": "100",
    "indexGainPercent": "6.45", "differenceUsd": "-50", "indexChangePercent": "10"
  }
}
```

`summary` is null until there are two records. The percentages are null when nothing was paid in.

| Status and code | Meaning |
| --- | --- |
| 400 `InvalidInput` | A value breaks the rules above |
| 404 | The portfolio or the record does not exist, or belongs to someone else |
| 409 `DateTaken` | This day already has a record. Change it with `PUT` |
| 409 `Archived` | Restore the portfolio first. Reading still works |

Administrators get 403.

## Migration

`20270101134049_AddPortfolioBalances` adds the table `portfolio_balances`, which starts empty. Downgrade refuses to run
while it has records. Deleting an account deletes its records too.
