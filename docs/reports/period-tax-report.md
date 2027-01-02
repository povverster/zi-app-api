# Tax report for any dates

A user chooses a year, a quarter or their own dates and gets every sale, every dividend and the tax on them. The report covers
one portfolio or all portfolios of the account.

Nothing is stored. The same dates give new figures after a trade, a dividend, an NBU rate or a tax rate is corrected.

## Endpoint

`GET /api/tax-report?from=2019-01-01&to=2019-12-31` needs a signed-in user. Add `&portfolioId={id}` for one portfolio. Without it
the report covers all portfolios, also archived ones, and leaves out those without trades and dividends.

`from` and `to` belong to the period. They are the broker's calendar dates, from 2000 to the end of the current year.

| Status | `code` | Meaning |
| --- | --- | --- |
| 400 | `InvalidInput` | The dates are missing, in the wrong order or out of range |
| 404 | | The portfolio does not exist or belongs to someone else |
| 409 | `InvalidLedger` | The trades cannot be calculated, for example more was sold than bought |
| 409 | `TooLarge` | A portfolio has more trades or splits than a report supports |

## When something is missing

The report is never calculated with a guessed rate. `report` is null, and the response says what to add:

- `missingRates` lists the portfolios with trades or dividends that have no NBU rate. The
  [trade](../trading/manual-trade-entry.md) and [dividend](../portfolios/dividends.md#missing-nbu-rates) endpoints get them.
- `yearsWithoutTaxRates` lists the years with income for which the user has saved no
  [tax rates](configured-tax-reports.md). It is filled only when no NBU rate is missing.

## Calculation

- Sales use the [FIFO rules](../holdings/splits-and-holdings.md) over the whole history of the asset. A purchase and its fee use the
  NBU rate of the purchase day. A sale and its fee use the rate of the sale day. Both fees are expenses.
- A sale that uses several purchases has a row for each of them.
- Dividends are the amounts before tax at the NBU rate of the payment day. Tax withheld abroad is shown but never reduces the tax.
- Each calendar year is taxed separately with its latest saved rates. Sales use the investment income rate, dividends the dividend
  rate, and both use the military levy.
- All portfolios in the report are added before the tax, so a loss in one reduces the profit of another.
- A loss on sales is taxed as zero and never reduces the tax on dividends.
- Each tax is rounded to two decimals, half away from zero. All other amounts keep ten decimals.

### Sales by asset

`assetSales` has a list for every year with sales. Each asset has one line with `proceedsUah`, `costUah` and `profitUah`, added up over all
portfolios in the report. Appendix Ф1 of the tax return needs exactly these lines:

- `proceedsUah` is the full sale amount.
- `costUah` is the purchase cost with the fees of the purchase and the sale.
- `profitUah` is the difference.

The form rounds every line to hundredths and adds the rounded lines, so `assetSales` does the same. Its total can differ from `incomeUah` by
some hundredths. The tax in `years` uses the exact amounts.

### Dividends by asset

`assetDividends` has a list for every year with dividends. Each asset has one line with `beforeTaxUsd`, `beforeTaxUah` and `withheldUsd`, added
up over all portfolios in the report. Dividends without an asset are the last line, with a null `symbol` and `name`.

These amounts are exact, so `total.beforeTaxUah` is always the `incomeUah` of the dividends in `years`. The tax is calculated from the total,
not for each asset, because separately rounded taxes could add up to a different amount.

### Losses of earlier years

A negative result of a year reduces the results of the following years until it is used up
([Tax Code](https://tax.gov.ua/nk/rozdil-iv--podatok-na-dohodi-fizichnih-o/), 170.2.6). The report calculates it from the sales of all
earlier years in the same portfolios:

- `earlierLossUah` is the loss left from earlier years. It is added to the income from sales before the tax.
- `taxableUah` is the amount that is taxed after that, never below zero.
- `nextYearsLossUah` is the loss left after this year.

Both losses are zero or negative. They are null when the period covers only a part of the year. Such a tax is an estimate, and it leaves
earlier losses out, so two quarters can never use the same loss.

Invented example with the rates 18 and 5:

| Year | Result of sales | Earlier loss | Taxed | Tax and levy | Left for later |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 2014 | -100 | 0 | 0 | 0.00 | -100 |
| 2015 | 60 | -100 | 0 | 0.00 | -40 |
| 2017 | 500 | -40 | 460 | 105.80 | 0 |

## Limits

- The report helps to fill in a declaration. It is not an official form.
- It knows only what is entered in the app. Investments elsewhere and losses from before the first entered trade are not included.
- It applies every loss. The Tax Code limits some losses, for example when the same securities are bought again within 30 days
  outside a stock exchange (170.2.4, 170.2.5). The report does not check this.
- It does not apply the exemption for small yearly sales (170.2.8).
- `dividendsFrom` and `dividendsThrough` show which days the cash statement of a portfolio covers. Dividends outside them may be missing.
