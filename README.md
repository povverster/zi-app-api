# ZiApp API

[![CI](https://github.com/povverster/zi-app-api/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/povverster/zi-app-api/actions/workflows/ci.yml)

Track USD portfolios and reconstruct each realized gain from its FIFO lots, fees and transaction-date exchange rates. The ASP.NET Core API stores versioned trades and reports in PostgreSQL. [Walk through a synthetic example](docs/domain/synthetic-examples.md) or [see the web app](https://github.com/povverster/zi-app-web).

```mermaid
flowchart LR
  Web[React web app] --> API[ASP.NET Core]
  API --> Ledger[Trades and splits]
  NBU[NBU rates] --> Ledger
  Ledger --> FIFO[FIFO matching]
  FIFO --> Reports[Draft reports]
  Reports --> DB[(PostgreSQL)]
```

**Public repository.** Use synthetic data for examples, tests and screenshots. See [how to keep your data private](https://github.com/povverster/zi-app-deploy/blob/main/docs/08-public-repositories.md) before pushing changes.

**Making a change?** Follow the [API CI and staging guide](docs/ci-cd.md). Use a new branch and a pull request into `main`. After review and merge, a successful build publishes the tested image. Follow the [CI/CD tutorial](https://github.com/povverster/zi-app-deploy/blob/main/docs/02-ci-cd-setup-step-by-step.md) to configure automatic delivery to the Ubuntu test site. Production is separate.

The `image` check runs in Docker on the CI runner and needs no staging VM. See [local image checks](docs/ci-cd.md#before-requesting-review) to reproduce a failure.

ASP.NET Core backend for the Zorjd Investments application.

## Foundation

- .NET 11 and ASP.NET Core controllers
- PostgreSQL 19 through Entity Framework Core 11 and Npgsql 11
- Swagger/OpenAPI in Development and Testing
- Repository-local EF Core migration tooling
- Unit tests plus PostgreSQL integration tests
- Multi-stage, non-root Docker image
- ASP.NET Core Identity with admin-controlled account provisioning

## Repository layout

```text
src/
  ZiApp.Api/             HTTP endpoints and application startup
  ZiApp.Application/     use cases and application boundaries
  ZiApp.Domain/          investment and tax domain model
  ZiApp.Infrastructure/  PostgreSQL and external integrations
tests/
  ZiApp.UnitTests/
  ZiApp.IntegrationTests/
```

The backend starts as a modular monolith. Domain and Application remain independent
of ASP.NET Core, PostgreSQL, and other infrastructure details.

## Local development

Prerequisites:

- [the .NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) selected by `global.json` (11.0.101 or a compatible 11.0 feature band)
- Docker Desktop
- the sibling [`zi-app-db`](https://github.com/povverster/zi-app-db) repository

Run `dotnet --version` from this repository to check your SDK.
If the installed SDK is too old, install 11.0.101 or a later 11.0 patch.
For a project-only installation, extract the official SDK archive for your
platform into `zi-app-api/.dotnet`. With a .NET 11 host, [SDK lookup](https://learn.microsoft.com/dotnet/core/tools/global-json#paths)
checks your installed SDKs first and then this folder. Git and Docker ignore it.
For direct DLL launches, use the matching runtime. In PowerShell, you can
select the local tools for the current terminal before running browser tests.

```powershell
$env:DOTNET_ROOT = (Resolve-Path .dotnet).Path
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
dotnet --version
```

**Already using PostgreSQL 18?** Follow the [database upgrade guide](https://github.com/povverster/zi-app-db/blob/main/docs/04-postgresql-upgrade.md)
before starting the new server. Keep your original volume and backup.

For a new database, run these commands from `zi-app-db`.

```powershell
if (-not (Test-Path .env)) { Copy-Item .env.example .env }
docker compose up -d --wait postgres
```

Then, from this repository:

```powershell
dotnet tool restore
dotnet restore --locked-mode
dotnet ef database update --project src/ZiApp.Infrastructure --startup-project src/ZiApp.Api
dotnet run --project src/ZiApp.Api --urls http://localhost:5050
```

Useful endpoints:

- `GET /health/live` confirms that the API process is running
- `GET /health` confirms that PostgreSQL is reachable
- `GET /swagger` opens interactive API documentation

## Authentication

Accounts are created by a super administrator or with the `create-user` command on
the server; there is no public registration endpoint. Everyone can change their own
name, email and password. Super administrators can also list the other accounts, change
their details or role, reset a password, and disable, enable or delete an account. See [the authentication guide](docs/security/authentication.md) for the
first-admin setup, cookie and CSRF flow, and security defaults.

## Portfolios

Signed-in users can create, list, retrieve, rename, archive, and restore their own
portfolios. These endpoints include CSRF protection and account ownership checks.
See the [portfolio guide](docs/portfolios/portfolio-management.md) for the contract,
archive policy, and acceptance checks. This stage uses the existing migrations;
there is no new database migration to apply for portfolio management.

## Instruments and manual trades

The [trade-entry guide](docs/trading/manual-trade-entry.md) documents catalog search,
admin-only catalog additions, owner-scoped buys/sells, fees, audited corrections,
decimal-string inputs, and initially pending exchange rates. Trades are not
tax-ready yet; the rate-resolution workflow is available below.

Apply `20260920125916_AddManualTradeEntry` using the procedure below before using
these endpoints. It preserves existing data; no reset is required. Correction
history and pending-rate trades prevent an unsafe downgrade.

## NBU exchange rates

The [NBU guide](docs/exchange-rates/nbu-exchange-rates.md) covers exact-date USD/UAH
fetching and caching, source-response provenance, and owner-scoped trade resolution.
Use the broker's recorded calendar date without timezone conversion, including
older records. Missing official rates stay pending; there is no weekend fallback.
Rates are decimal JSON strings, and resolving a rate does not mean filing readiness.

Apply `20260920191527_AddNbuExchangeRates` after `AddManualTradeEntry`; no database
reset is required. The API needs outbound HTTPS access to `bank.gov.ua`, without
an API key. GET reads cached data/status; CSRF-protected POST fetches/resolves:

- `GET /api/exchange-rates/usd/{date}`
- `POST /api/exchange-rates/usd/{date}/fetch`
- `GET /api/portfolios/{portfolioId}/trades/{tradeId}/exchange-rate`
- `POST /api/portfolios/{portfolioId}/trades/{tradeId}/exchange-rate/resolve`
- `GET /api/portfolios/{portfolioId}/trades/exchange-rates/pending`
- `POST /api/portfolios/{portfolioId}/trades/exchange-rates/resolve-pending`

The last one resolves [all pending trades](docs/exchange-rates/nbu-exchange-rates.md#all-pending-trades-at-once).
No background rate import, cache overwrite, or automatic resolution is enabled.

## Splits and holdings

The [split/holdings guide](docs/holdings/splits-and-holdings.md) documents:

- Admin-only shared split creation and audited corrections at
  `/api/instruments/{instrumentId}/splits`.
- Owner-only `GET /api/portfolios/{portfolioId}/holdings`, with optional `asOf`,
  quantities, remaining FIFO lots, realized matches and USD/UAH totals.
- Explicit PendingRates results instead of incomplete financial totals.

Apply `20261002125349_AddSplitManagement` after `AddNbuExchangeRates`; existing
data are preserved. Stop older API writers before upgrading because this stage
introduces shared/exclusive ledger locking for trade/split coordination.
Split corrections preserve original inputs and saved reports. Historical cutoffs
use current revisions, not the data known at that date. These calculations use
`fifo-uah-v2-remaining-cost` and are not saved or filing-ready tax reports.

## Tax report for any dates

`GET /api/tax-report?from=2019-01-01&to=2019-12-31` returns every sale and dividend of those dates and the tax on them, for one
portfolio or all portfolios. The web app uses this report. Nothing is stored. Read the
[tax report guide](docs/reports/period-tax-report.md) for the calculation and its limits.

## Saved draft tax reports

The [report guide](docs/reports/draft-tax-reports.md) describes saved reports for
one portfolio and broker calendar year, including prior-year FIFO lot consumption,
full-precision USD/UAH results and the exact source inputs/rates/splits used.

- `POST /api/portfolios/{portfolioId}/tax-reports` with `{ "taxYear": 2025 }`
  saves a draft; requires the portfolio owner's active session and CSRF token.
- GET the same collection for history, or `/{id}` for a saved report.
- GET `/{id}/current-status` to detect changed inputs without updating the report.
- GET `/{id}/export?format=csv` or `json` to download saved results.

Resolve all included trade rates first. Corrections never change existing reports;
generate another draft to capture revised data. All reports have `isTaxReady: false`:
official forms, taxes payable and final filing rounding are not included.

Apply `20261002140835_AddDraftTaxReports` after `AddSplitManagement`. The migration
preserves existing data and widens calculated match precision. Stop/drain old API
writers and back up the confirmed target before applying it. No reset is required.
CSV financial columns should be imported as text to prevent spreadsheet precision loss.

## Annual preparation drafts and filing-readiness limits

The [2025 review](docs/reports/ua-2025-filing-readiness.md) records official-source
findings and open legal, FX, fee, loss, rounding and form-version questions.
The separate [annual preparation API](docs/reports/annual-preparation-drafts.md)
is implemented for any year up to the current one. POST `/api/annual-summaries` with explicit owned report
IDs, reviewed coverage/overlap confirmations, external inputs and prior-loss
claims. GET history, `/{id}`, `/{id}/export` (JSON) and `/{id}/current-status`.
Existing one-portfolio reports remain unchanged. Both workflows are drafts:
no official tax payable, accepted loss deduction or filing form is implemented.

Apply `20261003152645_AddAnnualPreparationDrafts` after `AddDraftTaxReports`
before using these endpoints. It adds a separate snapshot table without changing
existing data; downgrade protects saved drafts. Years other than 2025 also need
`20270101200520_AllowAnnualSummariesForAnyYear`. Your local database is not
automatically migrated by application startup or the automated test suite.

The [worked FIFO example](docs/domain/synthetic-examples.md) shows how to verify both currencies with invented trades. The three-portfolio regression covers both reporting workflows.

## Development handoff

For current development state and the exact next stage, read [AGENTS.md](AGENTS.md).

The [portfolio performance methodology](docs/performance/portfolio-performance.md) explains the USD return calculation, synthetic S&P 500 comparison and market-data requirements. Run `python -B docs/performance/verify_example.py` to reproduce the figures offline. The [daily-close store](docs/performance/portfolio-performance.md#daily-close-store) supplies versioned exact-session observations for backend development. Its additive migration is `20261211202733_AddDailyCloses`. The [portfolio cash API and example request](docs/performance/portfolio-performance.md#portfolio-cash-statements) require the following migration, `20261211203520_AddPortfolioCashStatements`. The [deposit and dividend import](docs/imports/cash-import.md) requires `20270101121348_ImportCashOperations`.

[Balance records](docs/portfolios/balance-records.md) compare an account with the S&P 500 without any market prices. They require the migration `20270101134049_AddPortfolioBalances`.

[Dividends](docs/portfolios/dividends.md) of the cash statement are available in USD and UAH with totals by year and by asset.

The [daily valuation API](docs/performance/portfolio-performance.md#daily-valuation-api) reads the existing tables at `GET /api/portfolios/{portfolioId}/performance?from=2025-02-03&to=2025-02-06`. Synthetic observations drive the worked comparison. Run `dotnet test ZiApp.sln -c Release --filter FullyQualifiedName~Performance` with Docker to reproduce the example. The [web performance guide](../zi-app-web/docs/performance-ui.md) covers the cash editor, interactive charts, comparison tables and disposable browser example.

The [browser release checks](../zi-app-web/docs/release-checks.md) start this API and exercise the account-to-report journey against a new temporary PostgreSQL database. Run `npm run test:api:real` from the web repository. The tests include gains, signed losses with zero payable tax, and saved exports using synthetic rates. No API configuration or schema change is required.

## Configurable yearly tax reports

The [configured-report guide](docs/reports/configured-tax-reports.md) documents
private yearly rates and saved tax/loss reports based on the existing FIFO drafts.
For example, enter income 18%, military 5% and dividend 9% for a chosen year.
These are your settings, not automatic legal defaults; historical years keep
their own rates. Saved reports cover sales only. The [tax report for any dates](docs/reports/period-tax-report.md)
also uses the dividend rate.

1. POST `/api/tax-settings/{year}` with the three percentage strings.
2. Save a portfolio draft for that year using `/api/portfolios/{id}/tax-reports`.
3. POST `/api/portfolios/{id}/configured-tax-reports` with its `sourceReportId`
   and the returned `settingsId`; read/export the saved JSON or CSV.

A net loss of -10000 UAH remains visible as `lossUah: "-10000"`, with both
taxes and total `"0.00"`. On positive net profit, each tax is rounded to two
places; source FIFO values stay unchanged. Rate edits append revisions and never
rewrite old reports. Official filing forms are not part of this workflow.

Apply `20261004144649_AddConfiguredTaxReports` after `AddAnnualPreparationDrafts`.
No existing data reset is needed. This task did not migrate your local database.
The web app saves the yearly rates here and uses them in the [tax report screens](../zi-app-web/docs/tax-report-ui.md). It no longer uses the saved reports and the [annual summary API](docs/reports/annual-preparation-drafts.md).

Use ASP.NET Core 11.0.1 or a newer 11.0 patch. Identity, EF Core and the repository EF tool are pinned to 11.0.1. Refresh the base images when rebuilding the container. [Microsoft Identity security advisory](https://github.com/advisories/GHSA-47j5-f64q-w7xc)

## Tests

```powershell
dotnet test ZiApp.sln --configuration Release
```

Integration tests create a temporary PostgreSQL container and apply real migrations.
NBU tests use fixed HTTP responses; they do not depend on live external rates.

## Apply pending migrations

Run this after pulling changes that include new migrations. API startup does not
apply migrations automatically.

Start PostgreSQL as described in [Local development](#local-development), then run
the following commands from the `zi-app-api` repository root:

```powershell
dotnet tool restore
dotnet restore --locked-mode
```

The migration tool defaults to the local database at `localhost:5432` with database
and username `zi_app` and password `zi_app_local_dev`. If your database settings
differ, set `ConnectionStrings__Database` in the same PowerShell session before
running the EF commands. Replace the placeholders with your database settings:

```powershell
$env:ConnectionStrings__Database = "Host=<host>;Port=<port>;Database=<database>;Username=<username>;Password=<password>"
```

Confirm the connection targets the intended database, then list migrations:

```powershell
dotnet ef migrations list `
  --project src/ZiApp.Infrastructure `
  --startup-project src/ZiApp.Api
```

Migrations marked `(Pending)` have not been applied to that database. Apply all
pending migrations in order:

```powershell
dotnet ef database update `
  --project src/ZiApp.Infrastructure `
  --startup-project src/ZiApp.Api
```

EF Core tracks applied migrations in `__EFMigrationsHistory` and skips them on
subsequent runs. If the database is already up to date, this command makes no
schema changes. Run `dotnet ef migrations list` again with the same project
options to verify that no migrations remain marked `(Pending)`.

## Add a migration

```powershell
dotnet ef migrations add MigrationName `
  --project src/ZiApp.Infrastructure `
  --startup-project src/ZiApp.Api `
  --output-dir Persistence/Migrations
```

## Build the API image

```powershell
docker build --tag zi-app-api:dev .
```
