# Portfolio performance and S&P 500 comparison

This page covers daily results, which need market prices. Until a price source is chosen, users compare [balance records](../portfolios/balance-records.md) with the S&P 500.

## Scope and decision status

The worked baseline measures one owner's USD portfolio, including idle cash, trading fees and dividends actually credited. Its comparison series is the official S&P 500 **USD gross total return** index. The daily API implements this basis with synthetic observations. Live market data licensing remains open. The existing holdings API can supply split-aware quantities at an instant. Owners can now supply the cash inputs through the performance cash API. The trade ledger alone cannot establish opening cash or coverage.

The alternative for an explicitly price-only view is a securities-only measure and the S&P 500 USD **price** index. Its weights, trade flows and exclusions need their own fixture. Substituting price-index levels into the whole-account example would change what the comparison means. A fund tracking the index also has its own price, distributions and expenses. [S&P DJI explanation of return types](https://www.spglobal.com/spdji/en/research-insights/index-literacy/methodology-matters/)

## Inputs and observations

| Input | Available today | Rule for the first whole-portfolio series |
| --- | --- | --- |
| Positions | USD stock/ETF trades, fees, split ratios, corrections and historical holdings | Replay current effective revisions through each session close, including history before the requested start. Use existing event ordering and split arithmetic. |
| Cash | Trade amounts and fees plus owner-recorded opening cash, flows and flow coverage | Require an owner-confirmed opening cash balance and complete subsequent cash movements. An explicit zero opening balance is valid. Never infer deposits from buys or assume sale proceeds left the account. |
| Income | Owner-recorded net dividend credits and separate dividend coverage | Require actual broker cash credits or confirmed absence for the period. Use the net USD dividend once, on the credit date. Reinvestment is a separate buy. Gross amounts and withholding may be retained for reconciliation. A tax rate cannot establish a cash receipt. |
| Market prices | Execution prices and versioned close storage with synthetic test data | Value nonzero positions using the unadjusted, as-traded regular-session USD close. Stored split events already adjust shares. A split-adjusted or dividend-adjusted series requires a separately verified conversion before use. |
| Benchmark | Versioned index-level storage with synthetic test data | Require identified S&P 500 USD gross total-return closing levels and provenance on the same sessions. Portfolio returns include actual fees and withholding. The gross benchmark assumes reinvestment and can differ in dividend timing. |

Use the regular US equity session calendar for this first scope, including holidays, early closes and daylight-saving changes. Compare event instants to the exchange close in America/New_York. Include events at the close. Events after it first appear at the next valuation. This valuation cutoff leaves the original broker timestamp and broker calendar date intact for FIFO tax reporting. Initially support USD instruments with compatible regular-session closes. Other trading calendars require an explicit alignment policy. [Existing historical replay rules](../holdings/splits-and-holdings.md)

Record each observation's series or instrument identity, quote currency, session date, close timestamp, exact level, price adjustment or index return type, source and revision. Keep provider symbol mappings effective-dated. Corrections to marks or ledger inputs can change a historical performance view. Preserve provenance so a user can identify the inputs behind each point.

## Cash, return and comparison

1. Start from a known closing valuation. Roll cash forward on a trade-date basis. A buy consumes quantity × execution price plus fee. A sale adds proceeds less fee. Treat settlement movements as clearing the same obligation. Add net dividend receipts. A split changes quantity only. Use an opening balance consistent with this trade-date treatment.
2. For each close, compute `V = cash + Σ(quantity × raw close)`. For an external USD deposit or withdrawal, use its portfolio-effective instant. Assign it to the interval after the preceding close through the current close. For this daily approximation, treat deposits as beginning-of-period capital and withdrawals as end-of-period removals. Internal trades, fees and dividends are already in the valuation. Keep deposits and withdrawals as separate positive magnitudes even when both occur on the same day.
3. The daily growth factor is `(V_end + withdrawals) / (V_previous + deposits)`. Chain the factors over the requested range. Portfolio return in percent is `100 × (product − 1)`. This convention approximates intraday flow timing. An exact intraday time-weighted return would require valuations at the flows. [GIPS explanation of subperiod linking](https://www.gipsstandards.org/wp-content/uploads/2021/03/gips_standards_handbook_for_asset_owners.pdf)
4. Rebase both series to 100 at the same opening close. The benchmark factor at any later close is its level divided by its opening level. Show the difference between the two cumulative percentages in **percentage points**. This measures relative performance over the same interval. A simulation investing the user's deposits in index units would be a separate feature.
5. Keep financial inputs and outputs as decimal strings. Link using sufficient precision without rounding intermediate daily percentages to the UI display precision. Round only for presentation. The fixture supplies exact rational expectations for porting the calculation to .NET. Use checked arithmetic and report an unrepresentable result explicitly.

A prior close anchors the first measured interval. A closing valuation without an opening valuation is useful on its own. A zero denominator leaves that interval's return undefined. A fully invested loss to zero with a positive denominator is a valid −100%. A withdrawal of the entire unchanged balance gives a zero return. Start a separately labeled series after an unfunded gap or recapitalization following a total loss. An in-kind transfer with no supported position/flow valuation, incomplete cash history, negative cash or short exposure outside the supported cash-account scope makes the affected return unavailable.

Show missing amounts as unavailable. Do not fill missing marks with zero, a trade price or a future observation. Cash-only dates need no security mark. A missing close on an expected trading session creates a gap. Resume a new comparable segment at a complete common anchor and identify its actual date range. A missing benchmark by itself allows the verified portfolio figures to remain visible. On non-session days omit the point. Show independent coverage reasons for opening cash, flows/income, positions, security prices and benchmark. A source-data gap must never silently improve the chart by shortening its labeled period.

## Reproducible example

The example uses one invented instrument and an invented benchmark. From an opening value of $1,000, the portfolio receives $100, buys two shares at $99 and pays a $2 fee. A two-for-one split doubles its quantity the next day. On the final day the portfolio receives a $12.10 net dividend, sells two shares at $55.50 and withdraws $100.

| Close | Shares | Cash USD | Raw close USD | Account value USD | Daily return | Portfolio since start | Synthetic index level |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Feb 3, 2025 | 8 | 200 | 100 | 1,000 | — | 0% | 1,000 |
| Feb 4 | 10 | 100 | 111 | 1,210 | 10% | 10% | 1,050 |
| Feb 5 | 20 | 100 | 55.50 | 1,210 | 0% | 10% | 1,050 |
| Feb 6 | 18 | 123.10 | 55.50 | 1,122.10 | 1% | 11.1% | 1,071 |

The final portfolio growth factor is 1.10 × 1 × 1.01 = 1.111. The benchmark gains 7.1%, giving a spread of +4.0 percentage points. The account's ending cash and securities reconcile to its ending value.

From the API repository run `python -B docs/performance/verify_example.py`. It checks every row plus flow-only changes, full withdrawal, total loss, a missing close, a missing benchmark and zero capital. Python 3 is needed only to run this offline example. The web/API builds and Docker setup have no new dependency. [Machine-readable fixture](example.json) · [Reference calculation](verify_example.py)

## Data source assessment

| Source | Fit and next decision |
| --- | --- |
| S&P Dow Jones Indices or an authorized distributor | Candidate for the official USD total-return series. Verify the specific series, history, storage, derived-return and multi-user display rights before enabling a live adapter. [Index data services](https://www.spglobal.com/spdji/en/landing/topic/api-data-solutions/) · [Index licensing](https://www.spglobal.com/spdji/en/about-us/data-index-licensing/) |
| FRED SP500 | Documents ten years of price-index history and a prior-permission requirement for reproduction. It supplies a different return type from the worked baseline. [Series notes](https://fred.stlouisfed.org/series/sp500) |
| Twelve Data end-of-day equities/ETFs | Candidate for security prices. Confirm access to as-traded historical closes, delisted instruments, retention and external display under the intended plan. Its support material describes split adjustment of daily data and separate external distribution terms. [Price adjustments](https://support.twelvedata.com/en/articles/5179064-are-the-prices-adjusted) · [EOD usage](https://support.twelvedata.com/en/articles/12682324-end-of-day-eod-pricing-market-data) |

Synthetic data is available now for development and CI. The project has no recorded grant covering real market data for other app users. Keep provider secrets server-side and document the selected series, permitted audience, caching, attribution, exports and expiry when actual terms are available. User workbooks remain private FIFO references.

## Daily-close store

[IDailyCloseStore](../../src/ZiApp.Application/MarketData/IDailyCloseStore.cs) is the internal import and lookup contract. The table starts empty. Synthetic tests supply all observations. A future importer must identify the source, resolve its symbol to the correct asset on that session date, verify regular-session timing against the exchange calendar and select the correct adjustment or return basis.

- Store USD raw security closes against a catalog instrument. Split-adjusted and dividend-adjusted security inputs are rejected. S&P 500 price and gross total-return levels have distinct series identifiers and no instrument ID.
- Supply the US session date, actual close instant (microsecond precision), source identifier, observed provider symbol and positive integer source revision. Levels use exact `numeric(28,12)`. A security close may be zero. Index levels must be positive.
- A revision identifies one series, instrument, source and date. An identical retry returns the original UUID. A changed level, close time or provider symbol for the same revision raises a conflict. A correction uses a higher revision. Earlier revisions remain available in the table. The observed symbol is retained per session and revision. Within a session the store prevents a provider symbol from identifying two securities.
- `FindLatestAsync` returns the highest supplied revision for exactly the requested session, series, instrument and source, regardless of arrival order. A missing observation returns null. A caller selects its source explicitly.
- Migration `20261211202733_AddDailyCloses` follows `AddConfiguredTaxReports` and refuses downgrade while the table has observations. Run `dotnet test ZiApp.sln -c Release --filter FullyQualifiedName~DailyCloseTests` to exercise the domain rules and disposable PostgreSQL regression. There is no public ingestion endpoint or live data adapter.

## Portfolio cash statements

Use `GET /api/portfolios/{portfolioId}/performance/cash` as the owner. A portfolio with no statement returns revision 0, a null opening balance and empty movements. A saved zero opening returns the string `"0"`. Add `?revision=1` to retrieve an immutable saved revision. Archived portfolios remain readable.

Send the complete statement to the same URL with `PUT`, the authenticated cookie and the usual CSRF header. This example supplies the cash inputs for the worked comparison above.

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

- Opening USD is the known nonnegative cash balance **at** the opening instant, including activity through that instant. Supply movements strictly after opening. Use positive USD decimal strings (up to 16 integer and 12 fractional digits). Deposits and withdrawals are external flows. A dividend is the net amount credited. Optionally attach a catalog USD `instrumentId` to a dividend. Derive trade proceeds, fees and reinvestment buys from trades. Settlement of an already-counted trade creates no additional performance flow.
- A `Fee` is a broker cost that belongs to no trade or deposit. Like a trading fee, it lowers the return. Trade cash is rounded to whole cents, as a broker settles it.
- `deductedUsd` is optional. It is the fee taken from a deposit or the tax withheld from a dividend. It is for information only, because `amountUsd` no longer contains it.
- `brokerOperationIds` marks a movement from the [broker file import](../imports/cash-import.md). Send such movements back unchanged. Only an imported dividend can have a negative `amountUsd` or `deductedUsd`, when the broker cancelled it or returned the tax. `symbol` in a response names the asset of a dividend.
- Both coverage fields are independently nullable. A supplied instant confirms **all** corresponding movements in the interval after opening through that instant, including a period with none. An empty list by itself establishes no coverage. Later known entries may be recorded while coverage ends earlier. The response retains the original movement timestamp including its offset and returns a UTC instant for valuation.
- A successful PUT returns the new revision. For an edit, read the current revision, supply that number as `expectedRevision` and submit the entire corrected list. Prior revisions remain readable. An identical retry against the same base revision and line order returns the already-saved revision while it is current. On a stale or conflicting edit (409), read the latest before reconciling. Archived portfolios reject edits (409). Other owners receive 404.
- Performance consumers select **one revision per portfolio**. Use its opening cash once, classify credit/withdrawal/deposit lines separately, and account for effective trade revisions and fees when deriving a balance. Each coverage type must reach the valuation cutoff before treating its history as complete. Per-portfolio sales tax reports still exclude dividends. Dividend tax reports are a later stage.
- Migration `20261211203520_AddPortfolioCashStatements` follows `AddDailyCloses`. Both tables start empty. Downgrade refuses to erase a statement, including confirmed zero balances. The API tests cover the cash fixture, simultaneous edits, access control, validation and migration safety.
- Migration `20270101121348_ImportCashOperations` adds the `deducted_usd` and `broker_operation_ids` columns and the `Fee` kind. Saved statements keep their values. Downgrade refuses to run while a statement has imported data or a fee.

## Daily valuation API

```http
GET /api/portfolios/{portfolioId}/performance?from=2025-02-03&to=2025-02-06
```

Use the signed-in owner's cookie. This read-only route supports active and archived portfolios. The two inclusive dates identify the requested window. An empty list means the range contained no completed sessions. Other accounts receive 404. An unauthenticated request returns 401. The route rejects reversed ranges and dates outside the supported calendar with 400. An invalid ledger or decimal overflow returns 409.

The first version, `daily-usd-twr-v1`, uses the whole-account daily time-weighted approximation above. Only the synthetic `fixture` source is enabled. The benchmark key is `Sp500GrossTotalReturn`. Security prices must be raw closes. A fresh database has no prices or index levels. The integration tests provide synthetic inputs in an isolated database. [Worked API tests](../../tests/ZiApp.IntegrationTests/PortfolioPerformanceTests.cs)

### Reading a response

- The root gives the requested `from` and `to`, portfolio ID, method, source, benchmark, current cash revision and ordered `sessions`. All financial numbers are invariant decimal strings. The service reads current trades, splits, cash and observations in one repeatable-read transaction. Corrections can change historical points on the next request.
- Each session has a date and UTC cutoff, positions with quantities and observation references, `cashUsd`, `securitiesUsd`, `valueUsd` and `benchmarkClose`. An observation includes its ID, revision, symbol and level. The latest revision must match the session close instant. An older valid price never fills a newer mismatched close.
- The first known balance includes all movements and trade cash after the statement opening through that cutoff. The first cash point has null interval totals. Subsequent points expose deposits, withdrawals and net dividends since the preceding close. Trade cash uses execution time, deducts both buy and sell fees and requires no FX link. FIFO quantities include pre-window trades and effective splits.
- `dailyPercent` is the single-interval return. `portfolioPercent` accumulates from `portfolioSince`. For side-by-side display use the nested `comparison` fields together. Its `since` date can be later when benchmark data is incomplete. The final comparison in the example is shown below.

```json
{
  "since": "2025-02-03",
  "portfolioPercent": "11.1",
  "benchmarkPercent": "7.1",
  "spreadPercentagePoints": "4"
}
```

### Gaps and restarts

Display the requested window and actual segment dates. Keep nulls visible as gaps. A new funded anchor has a cumulative return of zero. There is no return for an interval lacking a prior valuation. After closing at zero, the next funded close starts a new cumulative segment. A complete withdrawal can thus end the old segment at 0% daily return, while a loss of the entire investment ends it at −100%.

| Session gap | Interpretation |
| --- | --- |
| `MissingOpeningCash` | No statement, or the opening instant is later than the close. |
| `MissingFlowCoverage`, `MissingDividendCoverage` | Explicit coverage ends too early. The opening balance itself is known at its exact instant. |
| `NegativeCash` | The signed cash amount is visible. This account is outside the supported cash-only funding model for that close. |
| `MissingSecurityClose` | At least one nonzero holding lacks an exact raw close. The affected position has a null price. |
| `MissingBenchmarkClose` | The independent portfolio series continues. The comparison resumes from a new common anchor. |
| `NoInvestedCapital` | The daily denominator is zero. |

### Calendar and maintenance

[UsEquityCalendar](../../src/ZiApp.Application/Ledger/UsEquityCalendar.cs) covers 2022–2028. It uses New York local time, with regular closes at 16:00 and early closes at 13:00. It omits weekends, full holidays and the exceptional January 9, 2025 closure. Check for extraordinary closures and extend the calendar before supporting a new year. [2022–24 calendar](https://ir.theice.com/press/news-details/2021/NYSE-Group-Announces-2022-2023-and-2024-Holiday-and-Early-Closings-Calendar/default.aspx) · [2024–26 calendar](https://ir.theice.com/press/news-details/2023/NYSE-Group-Announces-2024-2025-and-2026-Holiday-and-Early-Closings-Calendar/default.aspx) · [January 9 closure](https://ir.theice.com/press/news-details/2024/The-New-York-Stock-Exchange-Will-Close-Markets-on-January-9-to-Honor-the-Passing-of-Former-President-Jimmy-Carter-on-National-Day-of-Mourning/default.aspx) · [NYSE hours and 2026–28 calendar](https://www.nyse.com/trade/hours-calendars)

## Web integration

The [performance workspace](../../../zi-app-web/docs/performance-ui.md) supports English, Ukrainian and Russian. It separates the common comparison from independent returns and breaks lines when observations are missing or anchors change. Run `npm run test:api:real` from the web checkout with Docker to exercise the worked example against disposable PostgreSQL. The fixture belongs only in test databases. Confirm storage and display rights before enabling a live feed.
