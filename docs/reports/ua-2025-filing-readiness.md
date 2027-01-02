# Ukrainian 2025 filing-readiness review

Official sources were checked on 2026-10-03 for income of 2025. This is a list of findings and open questions, not a tax opinion.

On 2026-10-04 the user decided that these questions do not block ZiApp. The [tax report](period-tax-report.md) calculates with the rates that
the user enters and helps to fill in a declaration. The questions matter only if ZiApp should create an **official** form one day.

## Confirmed product scope

- First target: income year **2025**, with filing in 2026. This does not approve
  rules for 2024, 2026 or any other year.
- Ukrainian tax-resident individuals investing personally through foreign brokers,
  initially stock/ETF sales. Dividends, derivatives and business activity are excluded.
  ETF labels alone do not establish the legal classification of every fund/trust.
- FIFO remains the user's selected matching method. Its legal applicability,
  identical-asset grouping and treatment across brokers still need review.
- Broker calendar dates remain as recorded, including legacy records. No timezone
  conversion is authorized. Determining which broker event a future filing rule
  requires is separate from changing the calendar date of that event.

## Official-source findings and limits

Sources below were consulted on 2026-10-03. Legislative requirements, explanatory
articles and software design decisions are distinct. A current webpage does not
prove the exact consolidated legislation or form applicable to a historical year.

| Topic | Finding | Consequence for this app |
| --- | --- | --- |
| Rates | DPS explicitly lists 18% general PIT and 5% military levy for 2025, subject to exceptions. [2026 campaign rates](https://www.tax.gov.ua/deklaratsiyna-kampaniya-2026/stavki-podatku-na-dohodi-fizichnih-osib-ta-viyskovogo-zboru) | Record separately by tax year. Known rates alone do not certify a statutory tax base or form. |
| Effective period | DPS distinguishes annual 2024 income from annual 2025 income for military levy. [Transition guidance](https://tax.gov.ua/nove-pro-podatki--novini-/856165.html) | A historical report must never inherit today's default rate. |
| Annual result | Sections 170.2.1/170.2.6 describe taxpayer-level annual investment results, eligible gain/loss netting and negative-result carryforward. [Tax Code, official DPS mirror](https://tax.gov.ua/nk/rozdil-iv--podatok-na-dohodi-fizichnih-o/) | The tax of one portfolio is not the tax of the person. The report for all portfolios adds them before the tax. |
| Evidence and restrictions | Sections 170.2.2, 170.2.4-170.2.8 address documented acquisition costs, loss restrictions, exchange-related distinctions/exceptions and exemptions. [Tax Code](https://tax.gov.ua/nk/rozdil-iv--podatok-na-dohodi-fizichnih-o/) | Require evidence and reviewed classification. Listing exchange, execution venue and eligibility are not interchangeable. Do not mechanically import a US wash-sale rule. |
| Partial disposals | DPS describes proportional documented acquisition costs for partial disposals. [Kyiv guidance](https://kyiv.tax.gov.ua/media-ark/news-ark/923065.html) | This supports testing partial allocation; it does not independently validate the chosen FIFO lot-selection method. |
| FX timing | DPS discusses conversion at income receipt for foreign investment profit. [Zaporizhzhia guidance](https://zp.tax.gov.ua/media-ark/news-ark/797858.html) | Validate execution versus settlement/receipt, acquisition FX, currency differences and fee dates. This article alone does not settle the app's complete two-date algorithm. |
| Form family | DPS identifies appendix F1 for foreign investment profits and refers to main-declaration row 10.8. [Vinnytsia guidance, 2025-01-31](https://vin.tax.gov.ua/media-ark/news-ark/865243.html) | F1 is a research starting point. Row numbers are not an approved field mapping for the filing-time form. |
| Form revision | The registry lists a declaration effective 2026-01-01. [Official forms registry](https://www.tax.gov.ua/zakonodavstvo/elektronni-formi-dokumentiv/podatok-na-dohodi-fizichnih-osib/) | Obtain and pin the actual applicable declaration, F1 and electronic schema before implementing exports. |
| Monetary presentation | DPS describes hryvnias with kopecks for monetary fields. [Rivne instructions](https://rv.tax.gov.ua/media-ark/news-ark/854148.html) | Two decimal places do not establish midpoint rounding or whether rounding occurs per match, line, annual base or tax. Those remain open. |

The Code's exemption threshold refers to annual income from disposals, not simply
per-portfolio profit (section 170.2.8). Do not configure a numeric threshold until its
2025 value and applicability are independently pinned.

### Access and version limitations

- The DPS Code mirror was readable, but the Rada historical consolidation for
  2025-12-31 could not be retrieved. A year-specific legislative audit is incomplete.
- The registry's [2026 declaration workbook](https://www.tax.gov.ua/data/material/000/054/90753/Podatkova_deklarats_2026.xls)
  could not be downloaded (access denied). Its worksheets/cells and schema were
  **not inspected**; no mapping or template checksum has been verified.
- An [Odesa article dated 2025-04-30](https://od.tax.gov.ua/deklaratsiyna-kampaniya-2025/informatsiyni-povidomlennya/892466.html)
  refers to an older form/row 10.5, unlike the Vinnytsia article above.
  Publication date alone is not a reliable form-version selector.
- Synthetic examples only test calculation behavior. Legal questions remain open.

## Review gates before official calculations or exports

Obtain a Ukrainian tax specialist's documented review of these questions against
the legislation and form applicable to 2025. User approval of product scope is
not a substitute for validating the rules.

1. **Coverage and classification:** define the supported legal asset categories,
   exchange/non-exchange distinctions, exemption treatment and required evidence.
   ZiApp stores neither the listing exchange nor each trade's execution venue.
2. **Losses:** determine applicable restrictions/exceptions, cross-category netting,
   eligible prior-year balances and evidence, including military-levy treatment.
   Keep claims separate from accepted balances; avoid deducting the same loss twice.
3. **Dates and FX:** work through actual broker execution, settlement and receipt
   records, including a year boundary and both directions of exchange-rate change.
   Preserve original dates and rate provenance. Any new filing-date policy must
   be a separate version.
4. **Fees and FIFO:** review purchase/sale commissions, custody/subscription/FX
   charges, identical-asset scope, allocation across brokers and transfers.
   The deduction of fees is the behavior of the app, not approved tax treatment.
5. **Rounding:** specify the rounding mode, stage, treatment of negative values,
   line-to-total reconciliation and PIT/levy calculations independently.
   Approve examples around `1.005`, `-1.005` and repeated fractional lot allocations.
6. **Forms and withholding:** inspect the applicable main declaration and F1,
   row/column transfer rules, withholding/foreign-tax-credit handling and schema
   validation. Do not infer that a limited investment worksheet is a complete return.
   Filing, signatures, amended returns and submission are outside this stage.

A version for official forms needs reviewed examples and the explicit confirmation of the user first.
