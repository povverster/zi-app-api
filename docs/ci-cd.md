# API changes from branch to staging

**New to GitHub?** Start with the [step-by-step team guide](https://github.com/povverster/zi-app-deploy/blob/main/docs/01-team-workflow.md) for the Git commands, who reviews a change and how to find a failed check. Work in `zi-app-api` on a new branch for each change. Open a pull request (PR) into `main`. Use a separate PR for changes to another repository.

## Before requesting review

Use the .NET 11 SDK selected by `global.json`. CI reads the same file. For dependency updates, review the [maintenance checklist](https://github.com/povverster/zi-app-deploy/blob/main/docs/05-dependency-updates.md) and keep the EF tool and packages aligned. Start Docker Desktop in Linux container mode for the integration tests. From the API repository's root, run each command in PowerShell. Stop if a command fails.

```powershell
dotnet tool restore
dotnet restore ZiApp.sln --locked-mode
dotnet build ZiApp.sln --configuration Release --no-restore
dotnet test ZiApp.sln --configuration Release --no-build
```

CI runs the unit tests and PostgreSQL integration tests with disposable database containers. For schema changes also follow the migration instructions in the [API README](../README.md). Review the generated migration and its rollback implications, and include required data handling or downtime in your PR. Preserve compatibility with the currently deployed web client.

To check the image, start Docker and run the following in Bash from this repository's root. Docker, Bash and curl must be available in that terminal. The test starts the image on a temporary loopback port and removes its own test container. It retries failed requests to `/health/live` once per second during a 15-second startup window. Each request has a three-second timeout. The first successful response must contain the expected health result, and `/swagger/index.html` must return 404.

```bash
docker build -t zi-api:check .
bash scripts/smoke-image.sh zi-api:check
```

The [Dockerfile](../Dockerfile) runs the API as a non-root user. The check verifies `/health/live` and that Swagger stays unavailable outside development and testing. Database readiness is checked separately through `/health`.

### What happens to staging data?

- Ordinary API startup does not migrate the database. The staging workflow stops the old API when its image changes, checks a pre-migration backup, then runs the new API image once with `--migrate`. That command applies pending EF Core migrations and exits without starting a web listener or provisioning users. It targets the configured database. Do not run it against a personal or live database for a smoke test.
- After successful migration the normal API starts. Create the first staging admin with the [server script](https://github.com/povverster/zi-app-deploy/blob/main/docs/03-operations.md#create-a-user). Use separate staging credentials.
- `DataProtection__KeyDirectory=/keys` points to a private persistent volume for cookie keys. `ReverseProxy__Address` identifies the single trusted Caddy proxy for the forwarded HTTPS scheme. Keep the API private. The local development ports and manual EF workflow stay unchanged.

To verify HTTPS, a real login, backup restore and API replacement in the packaged stack, follow the [local rehearsal](https://github.com/povverster/zi-app-deploy/blob/main/docs/03-operations.md#test-locally-without-a-server).

## Which green check means what?

1. **Pull request** — [API CI](../.github/workflows/ci.yml) runs `build-and-test` and then `image`. Check **Files changed**, request review and wait for both. No PR job deploys anything.
2. **After merge** — CI checks the merged commit again. The `publish` job verifies the merged PR, builds and tests the release image, publishes it to `ghcr.io/povverster/zi-app-api` and saves its exact digest in `release.json`. A green build alone does not mean the site has changed.
3. **After staging is enabled** — [Request staging](../.github/workflows/request-staging.yml) asks `zi-app-deploy` to deploy and prints the exact run link for [Deploy staging](https://github.com/povverster/zi-app-deploy/actions/workflows/staging.yml) in its log. It checks that run every 10 seconds. A `404` in the log means GitHub did not show the run yet, and the job keeps trying. The deployment workflow independently checks the latest reviewed, passing builds of the API, web and deployment repositories. It can refuse the deployment if another build is unfinished. Open the newest run before retrying.
4. **Once the deployment passes** — open the staging URL and try the change with fictional data. There is no production release in this workflow.

## Version

The API has a version such as `1.2.3`, the `<Version>` in [ZiApp.Api.csproj](../src/ZiApp.Api/ZiApp.Api.csproj). `GET /api/admin/version` returns it to administrators, and the web app shows it on the **Connection** page. It is separate from the [version of the web app](../../zi-app-web/docs/ci-cd.md#app-version), so the two numbers can differ.

Raise it once for everything that is merged together, by its biggest change:

| Change | Number | Example |
| --- | --- | --- |
| Very big: clients must be rewritten, or the API works in a new way | The first | `1.2.3 → 2.0.0` |
| New: an endpoint, a field or a feature | The second | `1.2.3 → 1.3.0` |
| Small: a fix, or a change nobody sees | The third | `1.2.3 → 1.2.4` |

Before raising it, compare with `git show origin/main:src/ZiApp.Api/ZiApp.Api.csproj`: a branch that already has a higher version needs another raise only when a bigger change joins it. Changes of documents or tests alone and the PRs of Dependabot keep the version.

## Verify image publication

The PR and merged builds both run [the image build script](../scripts/build-ci-image.sh). It creates a Linux amd64 archive with the runnable image and build provenance, then loads and tests it. Only the merged build uploads its tested archive. Skopeo copies every manifest, including provenance, before assigning the tag. CI reads the tag back and compares its digest with the tested archive. A mismatch stops the release.

To verify a merge, open **Actions → API CI** for the merged commit. Check that **publish** is green and the run has a `staging-release-<attempt>` artifact. Under **Packages → zi-app-api**, look for the matching `sha-<commit>-<run>-<attempt>` tag. A successful login, uploaded layers or an untagged version alone cannot confirm publication.

If GitHub denies an upload, check **Package settings → Manage Actions access** for this repository and confirm the job shows `Packages: write`. Record the failed step and run link. Keep staging disabled until both application repositories have verified releases. No VM or personal access token is needed for this job.

## Maintainer setup

The repository variable `AUTO_STAGING_ENABLED` controls staging requests. Image publication runs independently after verified merges. Follow the [complete CI/CD setup tutorial](https://github.com/povverster/zi-app-deploy/blob/main/docs/02-ci-cd-setup-step-by-step.md). This repo needs only `DEPLOY_DISPATCH_TOKEN` in its `staging` environment for the deployment request. Keep SSH credentials in `zi-app-deploy` and database passwords on the VM. For a skipped request, expired artifact or unsuccessful deployment, see [troubleshooting](https://github.com/povverster/zi-app-deploy/blob/main/docs/03-operations.md).
