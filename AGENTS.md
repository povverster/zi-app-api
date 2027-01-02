# ZiApp API: agent guide

## Public repository handoff, 2026-12-20

- FIFO and report tests now use invented trades and rates. The [worked examples](docs/domain/synthetic-examples.md) cover signed losses, fee allocation and independent FX. The API contract and EF migrations are unchanged.
- Release build and all 141 unit and 229 disposable PostgreSQL tests passed.
- Use fictional examples throughout. Keep private data, derived figures, machine paths and file hashes out of Git, PRs, logs and screenshots. Never add private records to a blocklist.
- Check the staged diff and run `python -B scripts/check_public_files.py` before pushing. The check covers common file paths only. Review JSON, text and images manually.
- Use GitHub noreply attribution. The shared history was rewritten for privacy. Keep older clones offline and start from the current main branch. [Contributor instructions](https://github.com/povverster/zi-app-deploy/blob/main/docs/08-public-repositories.md).
- Staging remains off pending VM setup and release verification. Preserve public visibility and protected main rules.

## Staging handoff

- The four checkouts are siblings. [zi-app-db](../zi-app-db/README.md) runs local PostgreSQL. Keep schema and EF migrations in zi-app-api. [zi-app-deploy](../zi-app-deploy/README.md) owns staging and the [backup and recovery guide](../zi-app-deploy/docs/06-backup-and-restore.md). A database-only merge never dispatches staging. Verify the deployment workflow on main before enabling either app's staging switch.

- Start new tasks on a separate short-lived branch from an up-to-date `main`. Keep one PR per affected repo. Commit, push, open a PR or change remote settings only when requested. Never push to `main` directly.
- See [API CI and staging](docs/ci-cd.md) and the [CI/CD installation tutorial](../zi-app-deploy/docs/02-ci-cd-setup-step-by-step.md). `build-and-test` and `image` run on PRs. App CI publishes tested GHCR digests after a verified PR merge. The separate request workflow requires the repository variable `AUTO_STAGING_ENABLED=true`. The deployment repo owns deployment and the server credentials. Keep secrets out of the repo.
- Verified locally with 141 unit tests, 229 disposable PostgreSQL integration tests, Release build and non-root API image checks. All 14 built-preview browser cases also passed against the real API and isolated PostgreSQL. The disposable three-repo rehearsal tested HTTPS, login, repeated migrations, backup restore and cookie continuity across API replacement. These tests used synthetic data.
- Image checks retry failed startup requests for 15 seconds. Local checks passed with normal and delayed starts, plus a simulated curl exit 56. An offline service, incorrect response body and incorrect 404 result all failed as expected. Both image checks passed on GitHub after merge.
- Publication update on 2026-12-12. Both image jobs use `scripts/build-ci-image.sh` to export and smoke-test a Linux amd64 OCI archive. Preserve the provenance, merged-PR gate and release JSON contract. Hosted CI passed, verified the published digest and uploaded `staging-release-1`. Staging was skipped as intended.
- .NET 11 needs an x86-64-v2 processor. The API ran on .NET 10 for a day from 2026-12-30, because the VM's virtual processor lacked SSSE3, SSE4 and POPCNT. The provider changed the processor type on 2026-12-31 and the API returned to .NET 11. If the API stops with `The current CPU is missing one or more of the following instruction sets`, check the VM's processor first.
- Stable updates on 2026-12-12. Use SDK 11.0.101 from `global.json`, ASP.NET Core and EF 11.0.1, Npgsql EF 11.0.0 and PostgreSQL 19.0. CI reads `global.json`. If the host SDK is too old, SDK lookup also checks an optional ignored `.dotnet` directory. See [local development](README.md#local-development) for direct runtime launches. The EF query API changes preserve parameter binding. No migration or snapshot edits were needed. Locked restore, Release build, 141 unit and 229 integration tests, EF pending-model check, NuGet audit, image smoke test and the disposable staging rehearsal passed.
- Review weekly Dependabot proposals with the [maintenance checklist](../zi-app-deploy/docs/05-dependency-updates.md). Keep the test image aligned with web, db and deploy. Before starting a local PostgreSQL 19 server over an existing setup, read the [upgrade guide](../zi-app-db/docs/04-postgresql-upgrade.md). Never recreate a personal database for a dependency update.
- GitHub Actions now use Node.js 24 internally. Keep release comments and pinned action commits in sync. Keep the SDK selection aligned with global.json. Verify the next hosted run has no Node.js 20 warnings.
- **Next release step** — confirm branch protection using the deployment setup guide, then commission the dedicated Ubuntu VM when available. Verify the real Actions runs, public HTTPS and an account-to-report journey on staging. Public staging and production remain unverified.

## Purpose and repository boundaries

ZiApp is a multi-user investment tracker for USD stocks and ETFs, with multiple
portfolios per account, mandatory FIFO matching, and Ukrainian tax reporting
based on transaction-date NBU UAH exchange rates. The product must support
English, Ukrainian, and Russian.

This repository owns the ASP.NET Core API, application use cases, domain rules,
EF Core migrations, integrations, backend tests, and API Dockerfile.
The sibling [web guide](../zi-app-web/AGENTS.md) covers the React client;
the [deployment guide](../zi-app-deploy/AGENTS.md) covers environments and deployment.
Keep all four checkouts separate.

## Working agreement

- When creating a branch, use `<type>/pvr-YYYYMMDD-<short-description>` with the local date of branch creation and a lowercase, hyphenated description. For example, `feat/pvr-20261212-staging-ci-cd`.
- Read this guide, the relevant design documents, and current code before changes.
  Inspect Git status and preserve unrelated work.
- Develop one testable stage at a time. The roadmap records direction; it does
  not authorize implementing every remaining stage in a single task.
- Keep LF line endings and follow `.editorconfig` and `.gitattributes`.
- Use the SDK selected by `global.json`, repository-local EF tooling, and package
  lock files. Do not change versions or relax analyzers just to bypass a failure.
- Keep the user's local HTTP port `5050` and HTTPS port `5051`.
- Preserve the explicit folder and `Compile Visible` entries used by Visual
  Studio. For new feature folders, follow the existing project convention and
  check file inclusion rather than assuming Solution Explorer is collapsed.
- Keep real credentials out of tracked files, command arguments and logs.
- Commit or push only when requested; verify and commit each repository separately.
- At the end of a stage, update this guide's status and relevant detailed docs.
  Record checks actually run and any remaining limitations. A completed code
  stage does not establish which migrations are applied to the user's database.

## Changelog maintenance

- Update [CHANGELOG.md](CHANGELOG.md) under `Unreleased` in the same task as each
  notable completed feature, behavior change, fix, or security improvement.
- Use the relevant Keep a Changelog categories: `Added`, `Changed`, `Deprecated`,
  `Removed`, `Fixed`, and `Security`. Omit empty categories and describe the
  effect for users or developers rather than copying commit messages.
- Document breaking changes and any required configuration or migration steps.
  Minor formatting edits do not need separate entries.
- Keep future work in this guide's development checklist, not in the changelog.
  For changes spanning repositories, update each affected repository's changelog.
- **Raise the [API version](docs/ci-cd.md#version) in every task that changes the API**, once for everything
  merged together. You decide which number: the first for a very big change, the second for something new,
  the third for a fix. Say which version it became and why. The web app has its own version. When people
  will notice an API change, raise that one too.
- Move unreleased entries into a version/date section when an actual release is
  made. Do not invent historical releases or treat a commit as a release.
  A changelog update alone does not authorize tagging, publishing, or deployment.

## Architecture and invariants

- Keep the modular monolith: Domain contains business rules; Application defines
  use cases and boundaries; Infrastructure implements persistence and integrations;
  Api handles HTTP, authentication/authorization, and composition.
  Domain and Application must stay independent of ASP.NET Core and EF Core.
- Generate new entity UUIDs with `Guid.CreateVersion7()` and store them as native
  PostgreSQL `uuid`. Keep existing IDs, deterministic seed IDs, fixed test
  fixtures, and Identity security/concurrency stamps intact. UUIDv7 generation
  alone needs no schema migration and is not an authorization mechanism.
- Only an administrator, or an operator running `create-user` on the server,
  provisions accounts. There is no public signup or first-admin setting.
  Use the existing Identity cookie and CSRF flow; do not replace it casually.
- Call the `SuperAdmin` role **Administrator** in messages and guides, because there is only one kind. Keep the
  `SuperAdmin` value in code, the API and the database.
- Administrators only administer: accounts, the instrument catalog and splits.
  Portfolio, trade, rate, holdings, performance, cash and tax endpoints use
  `[Authorize(Policy = AuthorizationPolicies.User)]` and return 403 to them.
  `RoleAccessTests` fails if a new controller has neither this policy nor a shared-list entry.
- Account changes go through `AccountManagementService`, one at a time under its advisory lock.
  Administrators never change their own role or status there, which keeps the last one in place.
  A change to an email, password, role or status must replace the security stamp:
  `SessionValidation` compares it on every request.
- Deleting an account removes everything it owns in one transaction. A new table that belongs to
  an account or portfolio needs a step in `DeleteWithRecordsAsync` and a row in the deletion test.
  Shared splits stay without a recorder.
- Authorize every future portfolio/trade/report operation against the signed-in
  domain account. Never trust a client-supplied owner ID. Add tests proving that
  another account cannot read or mutate the resource.
- Use `decimal` for quantities, fees, amounts, and rates. Do not round intermediate
  calculations or overwrite stored source values with display-rounded values.
- Portfolio names are trimmed and case-sensitive, unique per owner including
  archived portfolios. Creation uses USD. Prefer reversible archive/restore;
  there is no hard-delete endpoint. Trade creation/correction rejects archived portfolios.
- Manual trade amounts are invariant decimal JSON strings, limited to numeric(28,12)
  without rounding. Retain the submitted timestamp/offset as well as normalized UTC.
  New trades have pending nullable FX links; never invent a rate or claim tax readiness.
- The user confirmed all broker dates are correct, including old records: select
  the NBU rate by the original broker calendar date without timezone conversion.
  If the original string is absent, use the already stored date unchanged. Never
  reinterpret legacy dates as Kyiv time. UTC remains for chronological ordering.
- Every outside source of data needs its own guide in the same task: the owner, the link to its documentation, the address, what is
  sent and kept, limits, a request and an answer with invented data, known faults, what people see when it fails, the terms of use
  and how to replace it. The examples are the [Freedom24 prices](docs/market-prices/freedom24-prices.md) and the
  [NBU rates](docs/exchange-rates/nbu-exchange-rates.md). Write open questions down. Never send names, accounts, amounts or the
  name of this project to such a service, and never pretend to be a browser.
- NBU rates use exact-date retrieval, immutable source-response provenance, and
  decimal strings. No weekend fallback, cache overwrite, or legacy-link replacement.
  Resolve pending links explicitly under the portfolio lock; Resolved is not tax-ready.
- Corrections append a replacement and audit record, preserving original inputs. Use only current (not superseded) trades for current results.
  Preserve `FifoOrderId` across corrections and pass it to the FIFO calculator.
  The one exception is the owner's confirmed broker file replacement, which deletes trades
  that are not in the file, together with their corrections.
  Quantity-changing writers must take the shared ledger advisory lock BEFORE a
  portfolio row lock; global split writers take its exclusive side before locking
  affected portfolios in ID order. Future import/transfer/void writers must comply.
- FIFO is mandatory. Order by broker execution time and the documented stable-ID
  tie-breaker; UUID generation time does not replace trade execution time.
- Convert purchase amounts/fees at the purchase-date rate and sale amounts/fees at
  the sale-date rate. UAH profit is not USD profit multiplied by one rate.
- Splits preserve total acquisition cost, allocated purchase fees, and lot order.
  Preserve immutable trade inputs and reproducible, versioned calculation results.
- Shared instrument splits are readable by active users and writable only by
  administrators with CSRF. Corrections append revisions, retaining their FIFO key.
  Validate all affected owners/archived portfolios without exposing private IDs.
- Holdings use `fifo-uah-v2-remaining-cost`: track remaining lot cost/fees; split
  quantity is quantity * numerator / denominator, not quantity * rounded factor.
  Pending/unverified rates suppress an instrument's financials and portfolio totals.
  A historical cutoff uses current revisions, not what was recorded at that date.
  Holdings GET uses a consistent snapshot and never fetches rates.
- The [tax report for any dates](docs/reports/period-tax-report.md) is the only tax report. The user decided: one button,
  one portfolio or all of them, a year, a quarter or own dates, and nothing saved. Dividends are taxed with the saved dividend
  rate and the military levy. Tax withheld abroad never reduces them. A loss reduces the sales of later whole years.
- It selects sales by broker calendar date and replays all earlier trades and splits of the sold assets. Every one of them needs
  a verified rate. Reads use Repeatable Read, so a change in between cannot mix old and new data.
- Tax rates are private, append-only and saved for one year. Never use the rates of another year and never fill in legal defaults.
  A loss stays visible as a negative amount and is taxed as zero. Each final tax is rounded once to 2 places, half away from zero.
- [Open legal questions](docs/reports/ua-2025-filing-readiness.md) about official forms do not block the tax report (user, 2026-10-04).
  Never call it an official form.
- The user had the saved drafts, configured reports and annual summaries removed on 2027-01-02. Do not add saved reports again without a request.
- Use synthetic examples for fee allocation, prior-year purchases and splits.
  Keep private financial records and derived values out of Git and CI.

## Design references

- [FIFO decision](docs/decisions/0001-fifo-tax-lot-matching.md)
- [FIFO calculation specification](docs/domain/tax-calculation-specification.md)
- [Ledger model and database invariants](docs/domain/investment-ledger-model.md)
- [Authentication and first-admin setup](docs/security/authentication.md)
- [Portfolio API contract and acceptance checks](docs/portfolios/portfolio-management.md)
- [Instrument/trade contract, corrections, and migration](docs/trading/manual-trade-entry.md)
- [Catalog assets from broker files](docs/imports/asset-import.md)
- [Trades from broker files](docs/imports/trade-import.md)
- [Deposits and dividends from broker files](docs/imports/cash-import.md)
- [Balance records and the S&P 500](docs/portfolios/balance-records.md)
- [Dividends by year and by asset](docs/portfolios/dividends.md)
- [NBU rates, broker-date policy, provenance, and migration](docs/exchange-rates/nbu-exchange-rates.md)
- [Splits, holdings/FIFO results, concurrency, and migration](docs/holdings/splits-and-holdings.md)
- [Tax report for any dates, tax rates, dividends and earlier losses](docs/reports/period-tax-report.md)
- [2025 filing research and open questions](docs/reports/ua-2025-filing-readiness.md)
- [Synthetic FIFO examples](docs/domain/synthetic-examples.md)
- [Local setup](README.md) and [CI commands](.github/workflows/ci.yml)

Authentication, portfolios, manual trades, NBU resolution, splits, holdings and the tax report
are implemented. Use the dedicated guides/current code for contracts.
Official statutory policy/forms remain optional later scope.

## Development progress

The [portfolio value](docs/performance/portfolio-performance.md) uses real closing prices from [Freedom24](docs/market-prices/freedom24-prices.md).

At this stage the API and EF tool used Identity/EF 10.0.16. See the current handoff for today's SDK and runtime. Locked restore, Release build, all 348 tests (126 unit and 222 PostgreSQL), ten real browser cases and the EF pending-model check passed locally. The browser runner used a disposable PostgreSQL database.

- [x] Backend foundation: .NET 10 solution and layer references, Swagger/OpenAPI,
  health endpoints, PostgreSQL/EF Core, local migration tooling, Dockerfile,
  unit/integration test projects, and build/test CI.
- [x] FIFO calculation core: synthetic multi-lot transactions, fee allocation,
  separate buy/sell FX conversion, split adjustment, and overselling rejection.
  This is a domain calculator, not a finished tax-report feature.
- [x] Ledger persistence foundation: accounts, portfolios, instruments, trades,
  rates, splits, constraints, and persistence tests.
  Portfolio and manual trade HTTP workflows are now available.
- [x] Authentication: Identity credentials linked to domain accounts, login/logout,
  current-account and CSRF endpoints, administrator account creation, the
  `create-user` operator command, cookie settings, password/lockout policy, and integration tests.
  On 2026-12-28 the command replaced the startup admin settings. Release build, 141 unit
  and 238 integration tests, the staging rehearsal and 14 real-API browser tests passed.
  The same day administrators lost access to portfolio features. 141 unit and
  240 integration tests, the rehearsal and 14 real-API browser tests passed.
  On 2026-12-31 own-account changes and management of other accounts were added, including
  permanent deletion. Migration `AllowSplitsWithoutRecorder` relaxes two split checks and
  changes no rows. 144 unit, 263 integration and 17 real-API browser tests passed.
- [x] UUIDv7 for generated entity IDs and Visual Studio folder visibility fixes.
- [x] Portfolio management: owner-scoped create/list/get/rename/archive/restore,
  CSRF, active-account checks, pagination, duplicate-name handling, and data-preservation
  tests. No new migration was needed. Release build and all 51 tests passed.
- [x] Instrument catalog and manual trades: searchable catalog with admin-only
  additions; owner-scoped buys/sells, exact decimals, pagination, broker-ID conflicts,
  split-aware chronological validation, concurrent-write protection, and audited
  corrections. Original records/rates survive correction.
  `AddManualTradeEntry` is required. Release build and all 100 tests passed;
  EF reports no pending model changes. The user's database was not changed.
- [x] NBU exact-date USD/UAH retrieval/cache, immutable response provenance,
  bounded retries, owner-scoped one-time FX resolution, and documented broker-date
  policy for new and legacy records. Requires `AddNbuExchangeRates`.
  Fixed-response and PostgreSQL tests cover errors, concurrency, and audit retention.
  Locked restore and Release build passed (zero warnings/errors); all 162 tests
  passed (41 unit, 121 integration, none skipped). EF reports no pending model
  changes. Only disposable test databases were migrated, not the user's database.
  The Alpine Dockerfile includes timezone data for the current-date guard and
  copies the existing SDK/analyzer configuration into its build.
  Docker image build passed; a network-disabled check confirmed timezone data
  and non-root execution. Documentation links, LF endings, and diff checks passed.

- [x] Split management and holdings: admin-only global split creation/correction
  with provenance and stable ordering; owner-only positions, open lots and FIFO
  results with historical cutoffs and explicit rate blockers. Archived portfolios
  participate. The remaining-cost calculation is versioned.
  Requires `AddSplitManagement`; no reset or user-database migration was performed.
  PostgreSQL tests cover migration/audit preservation, account isolation, CSRF,
  concurrent sells/splits and the first-trade locking boundary. See the holdings
  guide for scope and verification.
  Tooling/locked restore and Release build passed (zero warnings/errors);
  all 206 tests passed (49 unit, 157 integration, none skipped). EF reports no
  pending model changes. Changed-file LF, documentation links and diff checks passed.

- [x] Filing research baseline: user-confirmed 2025 scope, official-source findings and
  unresolved legal/form/rounding gates. Review covers splits and prior-year lots.
  This is documentation/analysis only, not completed legal validation. No runtime,
  schema, user database or frontend change. Documentation checks are recorded in
  the research guide; the previous 241 tests were not rerun for this stage.

## Development steps

The API first had saved FIFO drafts (2026-10-03), annual preparation summaries and configured tax reports (2026-10-04). The
[tax report](docs/reports/period-tax-report.md) replaced them in the web app on 2027-01-01, and on 2027-01-02 they were removed from the API
together with their tables. Only the yearly tax rates stayed.

Previous shared stage (2026-10-16): frontend authentication in `zi-app-web`,
following its completed foundation. It provides en/uk/ru login, session restoration,
logout, protected routes, administrator account creation and safe error states.
See the [web handoff](../zi-app-web/docs/authentication-ui.md) for decisions,
verification and the exact next portfolio-stage brief. No investment screens yet.
66 web unit/component tests, 20 browser cases against both dev/preview, and 5 real
API browser cases passed. The latter build this API and use only a newly created,
migrated disposable PostgreSQL DB; the user's database was not touched.
API locked restore/Release build passed with zero warnings/errors. The full
348-test backend suite was not rerun; API changes in this stage are docs only.

Continue with the first unchecked step when asked to run the next step. Complete
one stage with relevant tests and a documented acceptance check before moving on.

1. [x] Portfolio management API: owner-scoped list/create/get/rename and reversible
   archive/restore. Hard deletion is unavailable. Account isolation, duplicate names,
   CSRF, and populated-portfolio preservation are tested.
2. [x] Instrument catalog and manual trade entry: stock/ETF selection, purchases,
   sales, fees, pagination, duplicate broker IDs, and audited replacement corrections.
   Ownership, archived portfolios, invalid/oversold trades, concurrency, and upgrade
   preservation are tested. Entries start pending FX resolution, not tax-ready.
3. [x] NBU exchange-rate integration: exact-date retrieval including weekends/
   holidays, missing-rate rejection, provenance, retries, and explicit resolution.
   Use broker dates without conversion, even for old records. Preserve source
   inputs and legacy links. No scheduler is included.
4. [x] Split management and holdings/realized-results workflows: audited global
   splits and corrections, private positions/open lots/FIFO matches, resolved-rate
   checks, current-revision historical cutoffs, and stable ordering. V2 preserves
   remaining acquisition cost/fees through partial sales and splits. Partial/multiple
   lots, concurrency, audit retention and migration preservation are tested.
5. [x] Yearly tax rates with their history, and the [research for 2025](docs/reports/ua-2025-filing-readiness.md).
   This does not mean legal validation is complete.
6. [x] [Tax report for any dates](docs/reports/period-tax-report.md), which replaced the saved reports of the first version.
7. [x] Frontend foundation in `zi-app-web`: React/TypeScript/Vite, pinned npm,
   routing, Radix/Tailwind primitive, en/uk/ru, API proxy at port 5050, environment
   example, typecheck/lint/build/UI/browser tests and CI. No production deployment.
8. [x] Account, portfolio, trading, holdings and reporting screens in `zi-app-web`:
   - [x] Authentication: localized login/restoration/logout, protected navigation,
     administrator provisioning and real cookie/CSRF acceptance on a disposable DB.
   - [x] Portfolio UI (web step 3). Owner-scoped
     list/create/detail/rename, pagination and reversible archive/restore,
     with empty/error/conflict states, persisted reload and two-account isolation.
     Follow the web handoff and portfolio contract; there is no hard delete.
   - [x] Instruments and manual trades (web step 4), including rate resolution and audited replacement.
   - [x] Holdings and shared split management (web step 5), including current and historical FIFO results.
   - [x] Yearly tax rates and the [tax report](../zi-app-web/docs/tax-report-ui.md) for one or all portfolios.
9. [x] [Portfolio value](docs/performance/portfolio-performance.md) and comparison with the S&P 500.
   - [x] Cash statements with revisions, an opening balance and confirmed days.
   - [x] Daily value, profit, the same money in the index and the share of each asset, for one or all portfolios.
   - [x] [Closing prices from Freedom24](docs/market-prices/freedom24-prices.md), with repeats, notices and a page with every answer. Ask Freedom24 support whether they may be shown to people outside the family.
10. [x] Freedom24 imports, in stages. Files are never stored. Use invented workbooks in tests.
    - [x] [Catalog assets from exports](docs/imports/asset-import.md), for administrators.
    - [x] [A user's trades](docs/imports/trade-import.md). The import adds and updates by broker number.
      The danger zone replacement also deletes trades that are not in the file.
    - [x] The same two options for catalog assets. An asset in use can never be deleted, by any route.
    - [x] [Deposits, deposit fees, dividends and withheld tax](docs/imports/cash-import.md), with broker numbers.
      A EUR deposit counts as the USD received. Outgoing transfers stop the import until an export shows their format.
    - [x] [NBU rates for all pending trades](docs/exchange-rates/nbu-exchange-rates.md#all-pending-trades-at-once).
      The client repeats short calls until `nextAfter` is null.
    - [x] [Balance records](docs/portfolios/balance-records.md): date, account balance and S&P 500 level, one per day.
      They compare the account with the same money in the index, using the imported deposits.
    - [x] [Dividends](docs/portfolios/dividends.md): received amounts and withheld tax in total, by year, by asset and per payment.
      The amount before tax is also in hryvnia, at the NBU rate of the payment's day. Nothing is stored except the shared rates.

    - [x] [Tax report for any dates](docs/reports/period-tax-report.md): sales, dividends and their tax for one or all portfolios, not stored.

    Other later workflows: transfers preserving original lots,
    audited trade cancellation, and account recovery/lifecycle.
    Refine their priority when needed by reporting or performance work.
11. [ ] Production readiness with deploy/web: persistent Data Protection keys,
   operational logging, authentication abuse controls, migration/deployment
   procedure, backups/restore, and an end-to-end acceptance test.
    The [web release checks](../zi-app-web/docs/release-checks.md) now exercise real Identity, broker-date rate resolution, FIFO, dividends, the tax report and its Excel file through the browser. Run them with disposable PostgreSQL. Local packaged HTTPS and login passed. Repeat authentication and report acceptance through the actual staging hostname after provisioning the VM.
12. [ ] Optional official filing support, only when requested: close the documented
    legal/form gates and implement a separately versioned statutory policy/form
    with reviewed fixtures. Do not relabel the tax report as official.

Verified on 2026-12-11: locked restore, Release build, EF model consistency, 131 unit tests, 223 disposable PostgreSQL integration tests and the three offline performance fixture checks passed.

Cash stage verified on 2026-12-11. Locked restore, Release build, EF model check, 137 unit tests and 226 integration tests passed on disposable databases.

Daily valuations verified on 2026-12-12 with locked restore, Release build, EF model check, 141 unit tests, 229 integration tests and three offline example checks. No new migration.

Portfolio value and closing prices verified on 2027-01-02 with 294 unit tests, 295 integration tests and 23 real-API browser cases on disposable databases. The tests never ask Freedom24. One update was also run by hand in a temporary database with `AAPL`, the index and an invented symbol: the prices of 72 trading days were stored, and the invented symbol was reported as missing.
Asset import verified on 2026-12-31 with a Release build, EF model check, 156 unit tests and 268 integration tests on disposable databases. No new migration.
Asset editing verified on 2026-12-31 with a Release build, EF model check, 197 unit tests and 272 integration tests on disposable databases. No new migration. `Instrument` holds the [catalog rules](docs/trading/manual-trade-entry.md#instrument-rules-and-corrections). Every catalog change takes one PostgreSQL advisory lock, so a taken symbol or ISIN is found and named before saving.
Trade import and asset replacement verified on 2026-12-31 with a Release build, EF model check, 232 unit tests and 286 integration tests on disposable databases. No new migration.
Exchange code removal and asset deletion verified on 2026-12-31 with a Release build, EF model check, 227 unit tests and 288 integration tests on disposable databases.
Bulk NBU rate resolution verified on 2027-01-01 with a Release build, EF model check, 227 unit tests and 296 integration tests on disposable databases. Tests use fixed NBU responses. No new migration.
Deposit and dividend import verified on 2027-01-01 with a Release build, EF model check, 272 unit tests and 301 integration tests on disposable databases. Migration `20270101121348_ImportCashOperations`.
Dividend overview verified on 2027-01-01 with a Release build, EF model check, 293 unit tests and 307 integration tests on disposable databases. No new migration.
Hryvnia amounts, the year filter and bulk NBU rates for dividends verified on 2027-01-01 with a Release build, EF model check, 296 unit tests and 311 integration tests on disposable databases. Tests use fixed NBU responses. No new migration.
Trade history sorting and filters, and the trades and splits in holdings, verified on 2027-01-01 with a Release build, EF model check, 296 unit tests and 312 integration tests on disposable databases. No new migration.
Import coverage through the day before the export verified on 2027-01-02 with a Release build, 263 unit tests and 279 integration tests on disposable databases, and the web app's 23 real API browser tests. No new migration.
Periods for dividends verified on 2027-01-02 with a Release build, 274 unit tests and 280 integration tests on disposable databases, and the web app's 23 real API browser tests. No new migration.
Years to choose from in the tax report verified on 2027-01-02 with a Release build, 274 unit tests and 280 integration tests on disposable databases, and the web app's 23 real API browser tests. No new migration.
Answers of Freedom24 for administrators verified on 2027-01-02 with a Release build, EF model check, 296 unit tests and 297 integration tests on disposable databases, and the web app's 23 real API browser tests. Migration `20270102153510_AddMarketPriceAnswers`. The tests never ask Freedom24.
Periods for the S&P 500 comparison and the trade history verified on 2027-01-02 with a Release build, 274 unit tests and 279 integration tests on disposable databases, and the web app's 23 real API browser tests. No new migration.
API version for administrators verified on 2027-01-02 with a Release build, 250 unit tests and 278 integration tests on disposable databases, the image check, and the web app's 23 real API browser tests. No new migration.
Annual summaries for any year verified on 2027-01-01 with a Release build, EF model check, 299 unit tests and 314 integration tests on disposable databases. Migration `20270101200520_AllowAnnualSummariesForAnyYear`.
Dividends by asset in the tax report verified on 2027-01-02 with a Release build, EF model check, 300 unit tests and 327 integration tests on disposable databases. No new migration.
Removal of the saved reports verified on 2027-01-02 with a Release build, EF model check, 250 unit tests and 277 integration tests on disposable databases, and with the web app's 22 real API browser tests. Migration `20270102021442_RemoveSavedTaxReports`.
Changing the preferred language verified on 2027-01-02 with a Release build, EF model check, 300 unit tests and 330 integration tests on disposable databases. No new migration.

Personal settings verified on 2027-01-02 with a Release build, EF model check, 300 unit tests and 326 integration tests on disposable databases. Migration `20270101225510_AddPersonalization`. A migration test that needs an account in an older database uses `OlderDatabase.AddOwnerAsync`, because the current model writes the newest columns.

Sales by asset in the tax report verified on 2027-01-02 with a Release build, EF model check, 299 unit tests and 322 integration tests on disposable databases. No new migration.

Tax report for any dates verified on 2027-01-01 with a Release build, EF model check, 299 unit tests and 321 integration tests on disposable databases. No new migration.
The web's `npm run test:api:real` covers Identity, CSRF, portfolio ownership,
trades, split revisions, verified-rate FIFO and historical results in a disposable database.

## Verification and migrations

Run from this repository root. For backend changes, use the CI sequence:

```powershell
dotnet tool restore
dotnet restore ZiApp.sln --locked-mode
dotnet build ZiApp.sln --configuration Release --no-restore
dotnet test ZiApp.sln --configuration Release --no-build
git diff --check
```

Integration tests need Docker and create disposable PostgreSQL containers with
real migrations. If Docker is unavailable, report that integration tests were
not run; unit tests alone are not a full verification result. For documentation-only
changes, check accuracy, paths, and whitespace; a full backend test run is unnecessary.

Migrations live in `src/ZiApp.Infrastructure/Persistence/Migrations`.
The current chain is `InitialFoundation`, `InitialInvestmentLedger`,
`AddIdentityAuthentication`, `AddManualTradeEntry`, `AddNbuExchangeRates`, then
`20261002125349_AddSplitManagement`, then `20261002140835_AddDraftTaxReports`,
then `20261003152645_AddAnnualPreparationDrafts`, then
`20261004144649_AddConfiguredTaxReports`, then `20261211202733_AddDailyCloses`, then `20261211203520_AddPortfolioCashStatements`, then `20261231094627_AllowSplitsWithoutRecorder`,
then `20261231180051_RemoveExchangeCodes`, then `20270101121348_ImportCashOperations`, then `20270101134049_AddPortfolioBalances`, then `20270101200520_AllowAnnualSummariesForAnyYear`, then `20270101225510_AddPersonalization`, then `20270102021442_RemoveSavedTaxReports`, then `20270102124428_AddMarketCloses`, then `20270102153510_AddMarketPriceAnswers`. The upgrade of `RemoveExchangeCodes` stops if two assets share a symbol, and its downgrade writes `UNKNOWN` instead of the removed codes. Cash statement downgrades refuse to erase any saved revision, imported movement or fee. The balance downgrade refuses to erase records.
`AddMarketCloses` replaces the empty table `daily_closes` and stops if it has rows. Its downgrade drops only public prices. `AddMarketPriceAnswers` adds the requests for prices, and its downgrade deletes them.
The model snapshot is not another migration. These upgrades preserve existing data, except `RemoveSavedTaxReports`: it drops four tables
with the old saved reports, and its downgrade creates them empty.
Manual-trade downgrade blocks loss of pending rates/correction history; NBU downgrade
blocks loss of response provenance/resolution history; split downgrade blocks loss
of split provenance/correction history. The downgrade of `AddConfiguredTaxReports` refuses to erase tax rates.
Use forward migrations and a controlled schema window, backing up the confirmed target.
Drain older API
writers before running the split stage: all quantity writers must use its new lock.

```powershell
dotnet ef migrations add MigrationName --project src/ZiApp.Infrastructure --startup-project src/ZiApp.Api --output-dir Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project src/ZiApp.Infrastructure --startup-project src/ZiApp.Api
dotnet ef migrations list --project src/ZiApp.Infrastructure --startup-project src/ZiApp.Api
dotnet ef database update --project src/ZiApp.Infrastructure --startup-project src/ZiApp.Api
```

Add a migration only for model/schema changes and inspect the generated operations.
Prefer forward migrations over rewriting applied history. For custom local
connections, the design-time factory reads `ConnectionStrings__Database`.
Inspect the target database before applying migrations or a destructive reset.
API startup does not automatically apply migrations; use the history table or
migration listing to distinguish existing files from applied migrations.
