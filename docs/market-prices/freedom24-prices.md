# Closing prices from Freedom24

ZiApp gets the daily closing prices of stocks and ETFs, and the level of the S&P 500, from a public service of Freedom24. The
[portfolio value](../performance/portfolio-performance.md) needs them. Everything here was checked on 2027-01-02.

| | |
| --- | --- |
| Owner | Freedom24 (Freedom Finance), the broker. The service runs under its older name Tradernet |
| Documentation | [Get historical data (candles)](https://freedom24.com/tradernet-api/quotes-get-hloc) |
| Address | `POST https://tradernet.com/api/getHloc` with a JSON body |
| Account or key | None. Without one the quotes of the current day are 15 minutes late, which does not matter for closing prices |
| Limit | 100 requests per minute from one address, then status 429 |
| What ZiApp sends | The symbol of one asset and the first day. Never a name, an account, an amount or a quantity |
| What ZiApp keeps | One closing price per symbol and day in the table `market_closes` |
| Code | `Freedom24PriceClient`, `MarketPriceService` and `MarketPriceWorker` |

**Open question: may the prices be shown to other people?** The documentation has no rule about it. Ask Freedom24 support before
people outside the family use ZiApp.

## Request and answer

```json
{ "id": "AAPL.US", "timeframe": 1440, "date_from": "2025-06-02 00:00", "date_to": "2025-06-02 00:00", "count": -1, "intervalMode": "ClosedRay" }
```

- `id` is the symbol of the catalog with `.US`. The S&P 500 is `SP500.IDX`. Several symbols can be separated by commas, but one
  unknown symbol then fails the whole request, so ZiApp asks for one at a time.
- `timeframe` 1440 means one row per day. `ClosedRay` means from the first day until today, and `date_to` is ignored. The
  answer can also begin with an earlier day, which ZiApp skips.

The answer, with invented prices:

```json
{
  "hloc": { "DEMO.US": [[101.5, 99.2, 100, 101.1]] },
  "vl": { "DEMO.US": [51234] },
  "xSeries": { "DEMO.US": [1748811600] },
  "info": { "DEMO.US": { "currency": "USD" } }
}
```

- `hloc` has **high, low, open, close**, in this order. `vl` has the number of traded units.
- `xSeries` has the time of each row in Unix seconds. It is midnight in Moscow, so 21:00 UTC of the day before, or 20:00 UTC in
  the summers of older years. ZiApp adds four hours and takes the date.
- An unknown symbol returns status **200** with `{"error":"Failed to find instruments by tickers: …","code":0}`.

### Try it by hand

Run this in PowerShell:

```powershell
$body = '{"id":"AAPL.US","timeframe":1440,"date_from":"2025-06-02 00:00","date_to":"2025-06-02 00:00","count":-1,"intervalMode":"ClosedRay"}'
(Invoke-RestMethod -Method Post -Uri 'https://tradernet.com/api/getHloc' -ContentType 'application/json' -UserAgent 'portfolio-prices/1.0' -Body $body).hloc.'AAPL.US'.Count
```

Expected: a number of a few hundred, which grows by one every trading day. If it fails with status 403, run it again.

## What is special about the data

- **Some requests are refused.** The service is behind Cloudflare, which sometimes answers a program with status 403 and accepts the
  same request a few seconds later. ZiApp repeats it and never pretends to be a browser.
- **Old prices change after a split.** They are divided, so that the whole history is in today's units. Dividends do not change them.
- **The S&P 500 is the price index**, without dividends. Its history starts at the end of 1999.
- **Rows on weekends** exist, because some assets trade at night. ZiApp skips them.
- **Holidays** can have a row that repeats the last price, with the same high and low and no volume. ZiApp skips these too.
- **Some trading days are missing**, about five in a year for the S&P 500. The price of the day before is used for them.
- **The newest row can be unfinished** during the trading day. ZiApp only uses days that have ended, from 17:00 in New York.
- **The newest prices can still be corrected** by a few cents, so the last ten days are read again each time.

## When ZiApp asks

`MarketPriceWorker` checks every 15 minutes whether a traded asset or the index has no price for the last finished trading day. It
then asks once per symbol, with one second between symbols. The first request for a symbol covers the time since its first trade.
A page that finds no price at all starts the check at once.

If an old price differs by more than 1%, the source has adjusted its history after a split. ZiApp then reads the whole history of
this symbol again and replaces it.

## When it does not work

1. A refused request, status 429 or no answer within 20 seconds is repeated after 2, 6 and 18 seconds.
2. If that fails too, the next attempt is about 15 minutes later. After three symbols in a row without an answer, the others wait for
   that attempt too.
3. An unknown symbol or an answer that cannot be read is tried again after three hours.

Meanwhile the stored prices stay in use. People see which prices are old or missing above the sentence about the source, and values
that need a missing price are not shown. Administrators see the reason on their **Overview**:

| Message | What to do |
| --- | --- |
| Freedom24 did not answer | Wait. If it lasts a day, try the request by hand from the server and from home |
| Freedom24 does not know these symbols | Compare the symbol in the catalog with the one on Freedom24 |
| ZiApp could not read the answer | The service has probably changed. Compare the documentation with the client |

The reasons are kept in memory, so they are empty for a while after a restart. The log of the API has the same information as
`No market prices for {Symbol}: {Error}.`

`GET /api/market-prices/problems` returns them to administrators:

```json
[{ "symbol": "DEMO.US", "reason": "Unavailable", "pricesThrough": "2025-12-29" }]
```

`reason` is `Unavailable`, `UnknownSymbol` or `InvalidResponse`. `pricesThrough` is null without any stored price. Assets that are no
longer traded are not in this list, because nothing failed.

## If Freedom24 stops this service

Write another `IMarketPriceClient` with the symbols of the new source in `MarketSymbol`, and empty `market_closes`. The table holds
only public prices, and the worker fills it again. The new source must divide old prices after splits but not after dividends.

These were compared on 2027-01-02:

| Source | Why not |
| --- | --- |
| [Tiingo](https://www.tiingo.com/about/pricing) | The free plan is for internal use only |
| [Twelve Data](https://twelvedata.com/pricing) | The free plan does not allow showing the data to others |
| [Alpha Vantage](https://www.alphavantage.co/support/) | 25 requests per day are too few for a family's assets |

## Storage and tests

The migration `20270102124428_AddMarketCloses` creates `market_closes` with the symbol, the day and the price in dollars. It removes
the older table `daily_closes`, which was never filled, and stops if someone added rows there.

`Freedom24PriceClientTests` read invented answers with every special case above. `MarketPriceServiceTests` cover the repeats, the pauses
and the splits. No test sends a request to Freedom24, and the worker does not run in the `Testing` environment.
