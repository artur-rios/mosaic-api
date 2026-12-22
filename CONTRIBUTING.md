# Contributing

How work reaches this repository. The process across Mosaic's repositories, its issue statuses and stage gates, is
the [Development Workflow Document](https://git.techcraftsmen.net/artur-rios/mosaic-docs/src/branch/develop/docs/requirements/Development%20Workflow%20Document.md);
how tests are written is the
[Testing Specification Document](https://git.techcraftsmen.net/artur-rios/mosaic-docs/src/branch/develop/docs/requirements/Testing%20Specification%20Document.md).

## Prerequisites

- The .NET 10 SDK (`global.json`).
- Docker, for the functional tests (Testcontainers starts PostgreSQL) and the image.
- Python 3, for `scripts/` (the coverage gate and the vulnerability scan; standard library only).

## Project structure

```
src/
├── Domain/ArturRios.Mosaic.Domain                     entities, enums, the daily schedule
├── Application/ArturRios.Mosaic.Command               commands and their handlers
├── Application/ArturRios.Mosaic.Query                 queries, their handlers, health checks
├── Application/ArturRios.Mosaic.Shared                contracts shared by the layers, messages, metrics
├── Infrastructure/ArturRios.Mosaic.Data               EF Core: AppDbContext, maps, migrations
├── Infrastructure/ArturRios.Mosaic.Infrastructure     settings, Heimdall client and billing, storage, jobs, tokens
└── Presentation/ArturRios.Mosaic.WebApi               startup, controllers, the sync hub, metrics, rate limits
tests/                                                 one test project per source project with logic
```

## Build, format and test

```bash
cd src
dotnet build ArturRios.Mosaic.sln
dotnet format ArturRios.Mosaic.sln --exclude-diagnostics CS8618      # what the test check verifies
dotnet test ArturRios.Mosaic.sln --filter "Category=Unit"
dotnet test ArturRios.Mosaic.sln --filter "Category=Functional"
```

- Write the failing test first, then the code.
- Name tests `GivenX_WhenY_ThenZ`, with `// Arrange`, `// Act` and `// Assert`.
- Mark every test `[UnitFact]`/`[UnitTheory]` or `[FunctionalFact]`/`[FunctionalTheory]` (ArturRios.Util.Test), so
  it has a Category: the test check fails on a test without one.
- Functional tests run the whole server in memory (`WebApiHost<Program>`) against a real PostgreSQL, a temporary
  storage directory, a fake Heimdall, a fake Moneta (`FakeMoneta`) and Moneta's events signed with a test secret
  (`MonetaEvents`). They configure the server through environment variables, so they share one collection and run
  one class at a time.

### Coverage

`python3 scripts/coverage.py` runs the suites with coverage and writes the HTML report to `docs/coverage-report`
(ignored by git). It needs ReportGenerator (`dotnet tool install --global dotnet-reportgenerator-globaltool`). The
build fails under 90% merged line coverage, in CI and locally alike.

## Migrations

The schema is EF Core's, with snake_case names. After changing an entity or its map:

```bash
cd src
MOSAIC_DATA_CONNECTIONSTRING="Host=localhost;Database=mosaic;Username=placeholder" \
  dotnet ef migrations add <Name> \
  --project Infrastructure/ArturRios.Mosaic.Data \
  --startup-project Infrastructure/ArturRios.Mosaic.Data \
  --output-dir Migrations
```

Nothing connects to that connection string. `dotnet tool restore` installs the pinned `dotnet-ef`. The test check
fails when the model has changes no migration holds. The server applies migrations with `--migrate`, which the
image's entrypoint runs before it starts.

## Branches and pull requests

```
feature/<name> ─┐
fix/<name> ─────┴─▶ develop ──▶ release/x.y.z ──▶ main  (tag vx.y.z)
```

- `develop` and `main` are protected. Work branches from `develop` as `feature/uc-##-use-case-name`,
  `feature/<topic>` or `fix/<topic>`, and arrives through a pull request into `develop`.
- A pull request says what changes and why, how it was tested, and what the owner must do after merging.
- Jenkins runs every check of `yggdrasil.yml` and posts it as a commit status.
- The owner reviews and merges with a merge commit. A pull request that changes `yggdrasil.yml` is merged by the
  owner.

## Commits and the changelog

- Commit messages are lowercase [Conventional Commits](https://www.conventionalcommits.org/) (`feat`, `fix`,
  `docs`, `chore`, `build`, `test`, `refactor`).
- The subject is at most 50 characters in the imperative, followed by a blank line and a body wrapped at 72 that
  says why.
- Every change a client or an operator would notice goes under `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md),
  in the pull request that makes it.

## Versioning and releases

The server follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Its public surface is its HTTP and
hub contract, its configuration and its database.

- Major: a change that breaks it.
- Minor: a backwards-compatible addition.
- Patch: a fix.

The version is `<Version>` in `Directory.Build.shared.props`, which `GET /api/about` reports.

1. On `develop`, through a normal pull request, rename `## [Unreleased]` to `## [x.y.z] - <yyyy-mm-dd>` above a
   fresh `## [Unreleased]`, and set `<Version>` to match. `AboutControllerTests` fails when the two differ.
2. Push `release/x.y.z` from `develop`. Jenkins deploys it to homologation.
3. Open its pull request into `main`.
4. With every check green, Jenkins waits for the owner's approval, deploys to production, merges and tags `vx.y.z`.

Releases, merges into `main` and tags are never made by hand.
