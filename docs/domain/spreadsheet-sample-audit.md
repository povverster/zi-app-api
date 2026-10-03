# Synthetic FIFO examples

The prices, timestamps, fees, exchange rates and instrument labels here are invented.
Use them to check the arithmetic without connecting to a broker or a live rate service.

## Three purchases and one sale

| Event | Units | USD price | USD fee | UAH per USD |
| --- | ---: | ---: | ---: | ---: |
| Buy A | 3 | 50 | 1.25 | 36.125 |
| Buy B | 5 | 48 | 1.50 | 37.50 |
| Buy C | 4 | 45 | 1.75 | 38.25 |
| Sell | 12 | 40 | 2.10 | 39.625 |

The buys cost 570 USD and the sale brings in 480 USD before fees. Fees total
6.60 USD, leaving a loss of 96.60 USD. Convert each amount at its own rate.
The purchase cost is 21,303.75 UAH and proceeds are 19,020 UAH. After
251.55625 UAH in fees, the signed result is **−2,535.30625 UAH**.

The [FIFO tests](../../tests/ZiApp.UnitTests/Tax/FifoRealizedGainCalculatorTests.cs)
verify lot order and totals. A second case spans 21 purchases and five sales
with changing rates. It produces a USD loss and a UAH gain. A separate split
example checks that a split preserves purchase costs and fees.

## Reproduce the checks

From the API directory, run `dotnet test ZiApp.sln --filter FullyQualifiedName~FifoRealizedGainCalculatorTests`.
For the full suite use Docker and follow the [API instructions](../../README.md).

For another regression, choose invented lots that demonstrate the behavior.
Calculate expected results independently. Keep private data, identifying
filenames, local paths and file fingerprints out of commits and test output.
