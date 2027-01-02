# Changelog

Notable changes to the ZiApp backend are recorded here, using the
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format.

The initial entries summarize completed development work from Git history.
They remain unreleased until assigned to an actual versioned release.
Planned work and development instructions are in [AGENTS.md](AGENTS.md).

## [Unreleased]

### Changed

- The [portfolio value](docs/performance/portfolio-performance.md) replaces the daily performance with test prices. `GET /api/portfolios/{id}/value` and `GET /api/portfolios/value` return the value at each close, the profit, the same money in the S&P 500 and the share of each asset. `GET /api/portfolios/{id}/performance` is gone, and the cash statement keeps its address. Deploy the matching web release right after the API.

- [Dividends](docs/portfolios/dividends.md#endpoint) are limited by `from` and `to` instead of `year`, and `years` has only the years of this period. `periods` lists the years, quarters and months with dividends. Deploy the matching web release right after the API.

- Trade history is filtered by `from` and `to`, two calendar days of the broker, instead of `year`. `periods` replaces `years` and lists the years, quarters and months with trades. Deploy the matching web release right after the API.

- Importing deposits and dividends confirms them [through the day before the export](docs/imports/cash-import.md#how-movements-are-matched), not only through the last operation in the file. The preview has the new field `knownThroughUtc`.

- `create-user` now says **Administrator** instead of `SuperAdmin`, and the guides use the same name. The role value in the API and the database stays `SuperAdmin`.

- The cash of a trade is rounded to whole cents, as the broker settles it. Performance values can change by a fraction of a cent.
- Catalog symbols, names and ISINs have [stricter rules](docs/trading/manual-trade-entry.md#instrument-rules-and-corrections). Cyrillic look-alike letters, stray punctuation and ISINs with a wrong check digit are refused. A symbol can be used once. Existing assets still load.
- The API runs on .NET 11 again after a day on .NET 10. The VM's processor now supports x86-64-v2, which .NET 11 needs. The schema and the API contract are unchanged.
- Administrators now only administer accounts, the stock/ETF catalog and splits. Portfolio, trade, exchange-rate, holdings, performance, cash and tax endpoints return `403` to them. Use a [separate user account](docs/security/authentication.md#what-each-role-can-do) for your own portfolios. Existing records are kept, but portfolios owned by an administrator can no longer be opened. No migration is needed.

### Security

- Every request now checks the session against the database. Disabling an account, or changing its password, email or role, signs it out at once instead of within 30 minutes. A disabled account gets `401` from every protected endpoint. Current sessions stay valid after the upgrade.
- FIFO and report tests now use invented trades and rates. The [worked examples](docs/domain/synthetic-examples.md) cover signed losses, fee allocation and independent FX. The API contract and EF migrations are unchanged.
- Added ignore rules and a CI check for common private files. Contributor guidance covers safe examples and fresh clones after the public history cleanup.

- Updated ASP.NET Core Identity and the related EF Core dependencies and tools to 10.0.16. Use the patched ASP.NET Core runtime for framework-dependent deployments. [Microsoft advisory](https://github.com/advisories/GHSA-47j5-f64q-w7xc)

### Removed

- The saved FIFO drafts, configured tax reports and annual summaries, which the [tax report](docs/reports/period-tax-report.md) replaced. Their addresses under `/api/portfolios/{id}/tax-reports`, `/api/portfolios/{id}/configured-tax-reports` and `/api/annual-summaries` return `404`. Migration `20270102021442_RemoveSavedTaxReports` deletes their tables and everything saved in them. Trades, portfolios and yearly tax rates stay. A downgrade creates the tables again without the reports.
- A trade that a replacement from a broker file deletes no longer stays in the database because an old saved report used it. Trades kept that way before this release stay until their account is deleted.

- Assets no longer have an exchange code. The symbol identifies an asset, and nothing else used the code. It is gone from the API, the catalog and daily prices. Migration `RemoveExchangeCodes` deletes the stored codes. It stops without changes if two assets share a symbol. A downgrade cannot restore the codes and writes `UNKNOWN`. Deploy the matching web release right after the API.

- Removed the `BootstrapAdmin` settings that created the first administrator at startup. Use `create-user <email> <display name> --admin` instead. Leftover `BootstrapAdmin__*` variables are ignored and can be deleted. Existing accounts are unchanged.

### Added

- [Closing prices from Freedom24](docs/market-prices/freedom24-prices.md) for the traded assets and the S&P 500. The API loads them after each trading day, without a key, and repeats refused requests. Only symbols and dates are sent. The server needs outgoing HTTPS to `tradernet.com`. The migration `20270102124428_AddMarketCloses` adds the table `market_closes` and removes the empty table `daily_closes`.
- `GET /api/market-prices/problems` tells administrators which prices could not be loaded and why.
- Administrators can read [every answer of Freedom24](docs/market-prices/freedom24-prices.md#see-every-answer) of the last 90 days. `GET /api/market-prices/state` has the state of each asset, and `GET /api/market-prices/answers` lists the requests by asset, result and period. The migration `20270102153510_AddMarketPriceAnswers` adds the table `market_price_answers`.
- Dividends have `bars`, the received amount by month, quarter or year.

- [`GET /api/tax-report/years`](docs/reports/period-tax-report.md#years-to-choose-from) lists the years from the first record to the current one, so the web app no longer offers every year since 2000.

- The comparison with the S&P 500 can be limited to a period with [`from` and `to`](docs/portfolios/balance-records.md#one-period). It starts again with the balance at the beginning of the period. `periods` lists the years, quarters and months that have a result.

- The API has a [version](docs/ci-cd.md#version), now 1.3.0. `GET /api/admin/version` returns it to administrators.

- Everyone can change their [preferred language](docs/security/authentication.md#change-your-own-account), and administrators can change it for other accounts. `preferredLanguage` is optional in `PUT /api/account` and `PUT /api/admin/accounts/{id}`. No migration is needed.

- Every account has [personal settings](docs/security/authentication.md#personal-settings), now light or dark and a color theme. `PUT /api/account/personalization` saves them, and `GET /api/auth/me` returns them. Migration `20270101225510_AddPersonalization` adds one JSON column.

- `GET /api/tax-report` calculates a [tax report for any dates](docs/reports/period-tax-report.md): every sale, every dividend and the tax on them, for one portfolio or all portfolios. A whole year also counts losses left from earlier years. `assetSales` has one line for each asset and year, as appendix Ф1 of the tax return needs them. `assetDividends` has the same lines for dividends. Nothing is stored and no migration is needed.

- `GET /api/portfolios/{portfolioId}/dividends` shows the [dividends](docs/portfolios/dividends.md) of a portfolio with the received amounts and the withheld tax, in total, by year, by asset and for each payment. It reads the latest cash statement. No migration is needed.

- [Holdings](docs/holdings/splits-and-holdings.md#holdings-response-and-cutoffs) include the time, side and rate of their trades and the time and ratio of their splits, so a client can name them without more requests. Existing fields are unchanged.

- The [trade list](docs/trading/manual-trade-entry.md#trade-history) can be sorted by any column and filtered by asset, side and year. Each trade also has its symbol, amount and NBU rate, and the response lists the available years and assets. The default order is unchanged. No migration is needed.

- [Dividends](docs/portfolios/dividends.md) also have the amount before tax in dollars and in hryvnia, at the NBU rate of each payment's day. `GET …/dividends/exchange-rates/pending` and `POST …/dividends/exchange-rates/resolve-pending` count and get the missing rates. No migration is needed.

- Users can record their [account balance and the S&P 500 level](docs/portfolios/balance-records.md) of a day. `/api/portfolios/{portfolioId}/balances` compares the account with the same money in the S&P 500, using the deposits of the cash statement. Migration `AddPortfolioBalances` adds one table.

- Users can [import deposits and dividends](docs/imports/cash-import.md) from the Freedom24 cash flow and Trades files into the cash statement. Deposits are saved after their fee, euros as the dollars received, and dividends after the withheld tax. The broker's operation numbers are kept, so the same files never add anything twice. The preview shows the calculated cash to compare with the broker. A separate replacement deletes movements that are not in the files. Migration `ImportCashOperations` adds two columns and the movement kind `Fee`. Saved statements are unchanged.

- Users can [get the NBU rates of all pending trades](docs/exchange-rates/nbu-exchange-rates.md#all-pending-trades-at-once) with `POST /api/portfolios/{portfolioId}/trades/exchange-rates/resolve-pending`. `GET .../exchange-rates/pending` counts the trades without a rate. The date rules and the stored proof of each rate are the same as for a single trade. No migration is needed.

- Administrators can [delete one or several unused assets](docs/imports/asset-import.md#deleting-assets) with `POST /api/instruments/delete`. `GET /api/instruments/usage` lists the catalog and shows which assets are in use. If trades or dividends use any chosen asset, nothing is deleted.

- Users can [import trades from a Freedom24 file](docs/imports/trade-import.md). A preview shows every change first. The normal import adds new trades and updates changed ones by broker number. A separate replacement also deletes trades that are not in the file and overwrites the owner's corrections. Trades used by a saved tax report stay in the database. The import stops when an asset or earlier purchases are missing. No migration is needed.

- The [asset import](docs/imports/asset-import.md) can also correct names and replace the catalog. A replacement deletes assets that are not in the files, with their splits and stored prices. It is refused as a whole when trades or dividends use any of them. `POST /api/instruments/import` now returns `added`, `renamed` and `deleted`.

- Administrators can [correct a catalog asset](docs/trading/manual-trade-entry.md#instrument-rules-and-corrections) with `PUT /api/instruments/{id}`. Trades and splits stay linked, and saved tax reports keep the earlier details.

- Administrators can [add catalog assets from Freedom24 exports](docs/imports/asset-import.md). The API compares the Trades and cash flow files with the catalog and lists the missing stocks and ETFs. The administrator completes them, and all are added or none. Files, trades and payments are not saved. No migration is needed.

- Everyone can [change their own name, email and password](docs/security/authentication.md#change-your-own-account). Changing the email or password needs the current password. An email address that another account uses is refused with `409 EmailTaken`.

- Administrators can [manage the other accounts](docs/security/authentication.md#manage-other-accounts): list them, change the name, email or role, reset a password, and disable, enable or permanently delete an account. Deleting needs the account name and also removes the person's portfolios, trades, cash records and tax reports. Shared stocks, exchange rates and splits stay. Portfolio data is never included. An administrator cannot disable, demote or delete their own account, so at least one always remains. Apply the `AllowSplitsWithoutRecorder` migration before starting this version. It changes no rows.

- Added a [`create-user` command](docs/security/authentication.md#create-a-user-from-the-command-line) for operators. It creates a regular user or administrator, asks for the password without showing it and exits without starting the web listener. No migration is needed.

- Added a pull request template for review steps, test results and related changes across repositories.

- Added container startup checks, reviewed-merge image publication and an opt-in [staging workflow](docs/ci-cd.md). The API supports an explicit one-shot `--migrate` command, persistent cookie keys and HTTPS scheme forwarding from one configured proxy. Ordinary startup and the database schema are unchanged.

- Documented the real browser checks from account provisioning through FIFO drafts, configured tax and annual preparation exports. The checks use the existing API and disposable PostgreSQL.

- Documented the localized cash and performance screens and the end-to-end worked example. The API contract and database schema are unchanged.

- Added daily portfolio valuations and an S&P 500 gross total-return comparison using synthetic closes. The owner-only performance endpoint reports independent data gaps, actual comparison dates, and cash-flow-adjusted USD returns.

- Owners can save and correct a portfolio’s opening USD cash, deposits, withdrawals and net dividend credits through the performance cash API. Separate coverage confirmations and immutable revisions support reconciliation. Apply `AddPortfolioCashStatements` after `AddDailyCloses`.

- Added a versioned USD close-price store for stock/ETF listings and S&P 500 price and gross total-return series. The `AddDailyCloses` migration creates the observation history. Replaying a source revision is idempotent.

- Added the portfolio performance methodology and an executable synthetic comparison covering deposits, withdrawals, fees, dividends and a stock split.

- Documented the 2025 annual preparation web workflow and its browser coverage of signed subtotals, outside investments, prior-loss claims, preserved exports and owner-only access.

- Documented the configured tax web client and end-to-end coverage for yearly rates, signed losses, historical exports and owner isolation.

- Documented the web workflow for saved annual portfolio drafts and its reconciliation against the existing report, comparison and export endpoints.

- Linked the web holdings and splits screens to the FIFO contract and documented disposable browser coverage for exact results, shared corrections, archived holdings and owner access.

- Documented the web trading client and disposable browser acceptance for the existing catalog, trade, correction and exchange-rate contracts.

- Documented the web client's use of the portfolio endpoints and real-browser
  verification of persisted changes and account isolation. The existing schema
  and endpoints support this workflow.

- Updated cross-repository authentication handoff after localized login, session
  handling and administrator provisioning were implemented in the web app. Documented
  five passing real-API browser acceptance cases with a disposable database and
  portfolio UI as the next stage. No API runtime, schema or user-database changes.

- Cross-repository handoff for the completed web foundation and the next
  authentication UI stage. API contracts, code and migrations are unchanged by
  this frontend-stage documentation update; real browser login/CSRF tests follow.

- User-configurable income, military and reserved dividend percentages per
  account/year, with append-only settings revisions and no implicit historical defaults.
- Saved one-portfolio/year configured reports with positive-net tax calculations,
  separate final-rounded taxes, signed losses (including -10000 with zero taxes),
  full source/settings snapshots, JSON/CSV exports and current-source comparisons.
- `AddConfiguredTaxReports` additive migration, guarded downgrade, and regression
  tests for rates/years, losses, precision, access/CSRF, snapshots and sample results.
  Existing draft/annual preparation APIs remain unchanged; dividend calculations
  and official forms are not enabled. The user's database was not migrated.
- Updated cross-repository handoff: user-configured reporting does not require
  the previously proposed specialist review; frontend foundation is the next stage.

- Separate owner-only 2025 annual preparation drafts: explicitly selected portfolio
  reports, preserved hashes/policies, exact signed subtotals, external-coverage
  inputs and unverified prior-loss claims. Unknown is distinct from zero; loss
  claims do not reduce results and every draft remains non-filing-ready.
- Immutable annual snapshots, paginated history, exact JSON downloads, separate
  current-source comparisons, compatible-policy and known-overlap checks, bounded
  inputs and arithmetic that rejects overflow or precision loss.
- `AddAnnualPreparationDrafts` migration after `AddDraftTaxReports`. It preserves
  existing data and refuses a downgrade that would erase annual drafts.
- Annual account isolation, CSRF, integrity, correction and migration tests plus
  a synthetic loss regression across three portfolios.

- A 2025 Ukrainian filing-readiness research baseline with official sources,
  user-confirmed scope, unresolved validation gates and the approved separate
  annual-summary design. Research does not enable tax payable or filing readiness.
- Documented split and year-selection checks using invented examples.

- Owner-only saved draft tax reports for one portfolio and broker calendar year,
  replaying prior FIFO history while totaling only that year's sales. Archived
  portfolios are supported; missing verified rates block creation without partial rows.
- Immutable, versioned JSON input/result snapshots, exact split/rate provenance,
  integrity digests, paginated report history, current-input comparison and CSV/JSON
  downloads. Creation uses a consistent database snapshot; corrections never rewrite
  older reports. CSV protects user-controlled text against formula injection.
- `AddDraftTaxReports` migration after `AddSplitManagement`, preserving existing runs
  and source data. Apply before using reports; no reset is needed. Downgrade protects
  saved snapshots and calculated values that cannot safely return to numeric(28,12).
- Report regression tests for annual synthetic FIFO reconciliation, broker-year/legacy
  dates, prior-year lot consumption, precision, isolation/CSRF, snapshot retention,
  CSV safety, migration guards and simultaneous ledger corrections.

- Administrator split creation and audited replacement corrections with retained
  source/actor/time, immutable originals, stable FIFO ordering and paginated history.
  Shared corporate actions validate affected holdings across all owners, including
  archived portfolios, without granting access to private portfolios.
- Owner-only holdings with inclusive historical cutoffs, quantities, open FIFO lots,
  realized matches, exact decimal-string USD/UAH results and source trade/rate IDs.
  Pending/unverified rates suppress incomplete financial results; GET never fetches
  rates or persists reports. Historical projections use current corrected inputs.
- `AddSplitManagement` forward migration after `AddNbuExchangeRates`, preserving
  existing split IDs/ratios and protecting new provenance/correction history against
  downgrade. Apply before using the workflow; no database reset is required.
- Regression coverage for split precision, rate readiness, historical recalculation,
  isolation/CSRF, simultaneous trade/split writes, audit history and migration safety.

- Exact-date NBU USD/UAH retrieval and immutable database cache, with original JSON,
  response digest, source URL, calculation date, retrieval time, strict payload
  validation, bounded timeouts/retries, and missing-rate handling without fallback.
- Owner-scoped, CSRF-protected trade-rate resolution and provenance endpoints,
  preserving broker calendar dates without timezone conversion, including old
  records. One-time assignment records policy, selected date, actor, and time;
  legacy links and corrected originals keep their existing history.
- `AddNbuExchangeRates` migration after `AddManualTradeEntry`, plus date, API,
  cache-concurrency, audit, and data-preserving migration regression tests.
  Apply before using the rate workflow; no reset is needed. Downgrade is blocked
  when new provenance/resolution history exists.

- Shared, searchable stock/ETF catalog with administrator creation and owner-scoped
  manual buy/sell endpoints, fees, pagination, exact decimal-string contracts,
  preserved broker timestamp offsets, and explicit pending exchange-rate status.
- Audited trade corrections that retain original inputs and report snapshots;
  stable FIFO ordering across replacements, broker-ID conflict handling, archived
  portfolio protection, and transaction-safe concurrent overselling checks.
- `AddManualTradeEntry` forward migration and regression tests for existing-data
  upgrades, audit preservation, access control, precision, splits, and concurrency.
  Apply the migration before using the new API; no database reset is required.
- Authenticated, owner-scoped portfolio creation, paginated listing, retrieval,
  renaming, and reversible archive/restore, with USD defaults, UUIDv7 IDs, CSRF
  protection, active-account checks, and duplicate-name conflict responses.
  Archived portfolios retain their trades and report snapshots; hard deletion
  is unavailable. The existing schema supports these operations without a new migration.
- Portfolio API documentation and regression coverage for ownership, validation,
  pagination, concurrent duplicate names, archiving, and historical-data preservation.

- ASP.NET Core/.NET 10 backend with separate API, Application, Domain, and
  Infrastructure projects, PostgreSQL persistence through EF Core/Npgsql,
  and development setup documentation.
- Swagger/OpenAPI in Development and Testing, with process liveness and
  database readiness endpoints.
- Repository-local EF Core tooling and the `InitialFoundation`,
  `InitialInvestmentLedger`, and `AddIdentityAuthentication` migrations.
- FIFO realized-gain calculator with partial and multiple-lot matching,
  proportional fee allocation, independent purchase/sale USD-to-UAH conversions,
  split adjustments that preserve acquisition cost, and overselling rejection.
  Regression tests cover multi-lot losses and different USD and UAH outcomes.
- Investment-ledger entities and persistence for accounts, portfolios,
  instruments, trades, exchange-rate records, splits, calculation runs, and
  FIFO match snapshots, including ownership relationships and database constraints.
- ASP.NET Core Identity linked to domain accounts, cookie-based login/logout,
  current-account lookup, administrator account provisioning, and first-admin
  bootstrap. Public registration is unavailable.
- CSRF protection for login, logout, and account creation; HTTP-only cookies,
  HTTPS-required production cookies, password requirements, failed-login lockout,
  and API-friendly unauthorized/forbidden responses.
- Unit tests, PostgreSQL integration tests using disposable containers and real
  migrations, CI builds/tests, package lock files, and a non-root API Docker image.
- Architecture decisions, calculation/persistence/authentication documentation,
  and an `AGENTS.md` guide with development milestones and changelog maintenance rules.

### Changed

- Updated local PostgreSQL instructions for `zi-app-db`. Staging requests now target `povverster/zi-app-deploy`. The local database repository has no deployment role.

- Upgraded to .NET 11, ASP.NET Core and EF Core 11.0.1, Npgsql EF 11.0.0 and PostgreSQL 19.0 test containers. Updated Swagger and test tooling. CI reads `global.json`, which also supports an optional project-local SDK in `.dotnet`. The schema is unchanged.
- Replaced obsolete EF method names with `FromSql` and `ExecuteSqlAsync` for parameterized statements.
- Added weekly Dependabot proposals for NuGet, Docker and GitHub Actions.
- Pinned the checkout, .NET setup and artifact upload actions to releases that run on Node.js 24.

- Calculated report match columns now use unconstrained PostgreSQL `numeric` to
  retain .NET decimal results without extra database rounding; source input precision
  is unchanged. Reports remain drafts, without tax payable, official forms or filing
  rounding. Legacy runs without full snapshots are preserved, not reconstructed.

- Holdings use the versioned `fifo-uah-v2-remaining-cost` calculator: keep remaining
  cost/fees through splits and allocate the final remainder on lot exhaustion.
  The original v1 match calculator and stored historical reports are preserved.
- Quantity writers coordinate using a shared/exclusive ledger advisory lock before
  portfolio row locks, including first trades during global split changes. Drain
  old API writers before upgrading. Holdings use a consistent Repeatable Read snapshot.

- Trade FX links may be null until explicit NBU resolution; statuses distinguish
  Pending, LinkedUnverified, and Resolved, all still not tax-ready.
  Broker IDs are unique per portfolio
  among current trades, while superseded source records remain available for audit.
- Fixed local API addresses at HTTP port `5050` and HTTPS port `5051`.
- New account and Identity user IDs, plus generated test IDs, use UUIDv7.
  Existing IDs and deterministic seed IDs are preserved; the database type
  remains `uuid`, so this generation change requires no schema migration.
- Standardized text files on LF line endings through Git and editor settings.

### Fixed

- **Request staging** no longer turns red when GitHub is slow to show the deployment it has just started. It waits 10 seconds before the first check and tries again if a check fails. A failed deployment is still reported.
- CI now publishes the tested container archive and its build provenance together. It verifies the tagged image in GitHub Container Registry before recording a staging release.

- Fixed intermittent Docker image check failures when a connection resets or returns an empty response while the API starts.

- Reverse-split quantity adjustment multiplies before division, avoiding a rounded
  split factor that could make three units in a 1-for-3 split insufficient to sell
  one unit. Positive quantities below decimal precision and overflow fail safely.

- Include timezone data in the Alpine API image for the NBU current-date guard.
  Broker transaction dates themselves are never timezone-converted.
- Copy the existing SDK policy and analyzer configuration into Docker builds so
  container publishing uses the same migration-specific rules as local builds.

- Visual Studio visibility of domain source files and Application/Infrastructure
  feature folders through explicit project folder and compile-item visibility settings.
