# Tax calculation specification: FIFO UAH realized gains

- Version: `fifo-uah-v2-remaining-cost`, used by holdings and the [tax report](../reports/period-tax-report.md)
- Test data comes from [synthetic examples](synthetic-examples.md).

## Purpose and scope

This specification records the calculation behavior that ZiApp must reproduce.
It covers FIFO tax-lot matching, transaction fees, USD-to-UAH conversion, and
stock splits. The calculator is invoked for one account, portfolio, and
instrument at a time.

These rules describe software behavior. Official filing requires separate validation.

## Required immutable inputs

Every purchase and sale keeps:

- a stable unique event ID;
- the broker execution timestamp;
- the executed quantity;
- the USD unit price;
- the total broker fee in USD; and
- the official USD-to-UAH rate selected for that transaction date.

Every split keeps its stable ID, effective timestamp, numerator, and denominator.
For example, a 5-for-1 split has numerator `5` and denominator `1`.

Manual-entry records may exist with unresolved exchange rates; these are not
valid tax-calculation inputs and must not be supplied to the calculator with
placeholder rates. The [trade API](../trading/manual-trade-entry.md) preserves
submitted numeric timezone offsets and normalized UTC. The user confirmed that
all broker calendar dates are already correct, including old records: do not
convert them for NBU selection. Use the original timestamp's date when available;
otherwise use the stored date unchanged. The
[NBU integration guide](../exchange-rates/nbu-exchange-rates.md) defines both
versioned policies, exact-date weekend/holiday lookup, and missing-rate rejection.
Resolved rates still do not establish filing readiness.

Broker imports must preserve the broker calendar date and establish an absolute
instant for ordering; do not shift the rate date during normalization. The
[Freedom24 trade import](../imports/trade-import.md#time-zone) reads the time shift from the file itself.
The synthetic regression tests specify their own UTC timestamps.

## Event ordering and FIFO

All purchases, sales, and splits are processed chronologically. Events with the
same timestamp are ordered by stable event ID. Audited trade and split replacements retain
their original `FifoOrderId` for this tie-breaker (the calculator accepts it as an
optional input, defaulting to the record ID for existing callers). Only current,
nonsuperseded trades and splits participate. The adapter uses canonical D-format
UUID strings and ordinal comparison, with actual record ID as the final
tie-breaker. Match records still use actual source record IDs.
A sale consumes the oldest open
purchase lot first. A sale spanning lots creates one match per consumed lot, and
a partially consumed lot remains open with its original FIFO position.

Selling more units than are currently available is rejected. Future purchases
cannot satisfy an earlier sale.

## Split handling

A split changes only the quantity of the open lots:

```text
remaining quantity = remaining quantity × numerator ÷ denominator
```

Remaining cost, remaining fee, purchase-date FX and the FIFO position stay unchanged. Multiplying first avoids turning 3 units in a
1-for-3 split into 0.999... units. Source trades are never rewritten.

## Calculation for one FIFO match

Each lot begins with quantity × unit price as its remaining cost and the whole purchase fee as its remaining fee. Let:

```text
q       = matched quantity
lotQty  = remaining quantity of the lot before this match
lotCost = remaining cost of the lot in USD
lotFee  = remaining purchase fee of the lot in USD
saleQty = remaining quantity of the sale before this match
saleFee = remaining fee of the sale in USD
sellUsd = sale unit price in USD
buyFx   = USD-to-UAH rate for the purchase date
sellFx  = USD-to-UAH rate for the sale date
```

Calculate:

```text
purchase cost USD   = lotCost × q ÷ lotQty
purchase fee USD    = lotFee × q ÷ lotQty
sale fee USD        = saleFee × q ÷ saleQty
sale proceeds USD   = q × sellUsd

purchase cost UAH   = purchase cost USD × buyFx
sale proceeds UAH   = sale proceeds USD × sellFx
purchase fee UAH    = purchase fee USD × buyFx
sale fee UAH        = sale fee USD × sellFx

gross difference USD = sale proceeds USD - purchase cost USD
gross difference UAH = sale proceeds UAH - purchase cost UAH
expenses USD         = purchase fee USD + sale fee USD
expenses UAH         = purchase fee UAH + sale fee UAH
profit USD           = gross difference USD - expenses USD
profit UAH           = gross difference UAH - expenses UAH
```

The last part of a lot or a sale takes the whole remaining amount, so nothing is lost to division. The allocated amounts are then
subtracted from the lot and the sale. Open lots expose the remaining quantity, cost and fee with the purchase FX provenance.

UAH profit is not USD profit multiplied by a single exchange rate. Purchase
amounts and purchase fees use the purchase-date rate; sale amounts and sale fees
use the sale-date rate.

The [holdings workflow](../holdings/splits-and-holdings.md) does not pass unresolved
or unverified FX into this calculator: quantities remain available, but the
instrument's financial results and portfolio-wide totals are withheld. A cutoff
uses current revisions effective through that instant, not what was known then.

## Regression examples

| Case | Sold units | Gross USD | Gross UAH | Expenses USD | Expenses UAH | Profit USD | Profit UAH |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Three FIFO lots | 12 | -90 | -2283.75 | 6.60 | 251.55625 | -96.60 | -2535.30625 |
| Independent FX | 51 | -78 | 12560.25 | 22.50 | 800.875 | -100.50 | 11759.375 |

Both cases use invented transactions. The second case produces a USD loss
and a UAH gain because the purchase and sale rates differ. A separate 5-for-1
split test checks quantity adjustment and preservation of costs and fees.

## Precision, rounding, and reproducibility

All quantities, money, fees, rates, and intermediate results use base-10 decimal
arithmetic. There is no explicit intermediate rounding, but .NET decimal has
finite precision and cannot represent every fraction exactly. The calculator preserves
remaining USD cost/fee totals through split events and allocates final remainders.
Overflow or a positive split quantity rounded down to zero is rejected,
not silently treated as a zero holding. Rounded display values must never replace
stored source values or calculation results.

The [tax report](../reports/period-tax-report.md) selects sales by the original broker calendar date. Preceding trades and splits are replayed in
UTC order to consume earlier FIFO lots. It applies the rates that the user saved for the year and rounds each final tax to two decimals, half
away from zero. This rounding is a product rule, not a statement about official forms.

## Decisions still required before official forms

The [2025 filing-readiness review](../reports/ua-2025-filing-readiness.md) is the
current record of official-source findings and unresolved review gates.

- broker imports other than [Freedom24 trades](../imports/trade-import.md);
- the official report-level rounding rules;
- treatment of non-trading charges and transfers;
- legal review of the calculation and generated Ukrainian tax-report format.
