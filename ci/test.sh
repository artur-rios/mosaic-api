#!/usr/bin/env bash
# The `test` check: the whole suite, then the coverage report and its minimum. yggdrasil.yml runs it in the pinned
# .NET SDK image from the repository's root, with the CI engine's socket (`docker: true`): the functional tests start
# their PostgreSQL container through Testcontainers.
#
# Unit and functional tests run in one pass, every test project in a process of its own and all of them side by side,
# after one restore and one build. No path filter: the suite runs for every change.
#
# The coverage report is written to docs/coverage-report (scripts/coverage.py), which the check archives. It is
# written before the minimum is evaluated, so a build that fails the minimum still has the report that shows why.
#
# REPORTGENERATOR_LICENSE, when set and not empty, is ReportGenerator's PRO license (yggdrasil.yml binds the Jenkins
# credential reportgenerator-license to it). Without it -- a renovate/* build binds no credential, nor does a run on
# your machine -- scripts/coverage.py makes the free report and says so. It is never printed.
set -euo pipefail

# Renovate follows this version (the comment below); it is a tool, so there is no checksum to update with it.
# renovate: datasource=nuget depName=dotnet-reportgenerator-globaltool
REPORTGENERATOR_VERSION=5.6.1
SOLUTION=src/ArturRios.Mosaic.sln

# The repository's root, wherever this is run from.
cd "$(dirname "${BASH_SOURCE[0]}")/.."

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# shellcheck source=ci/python.sh
. ci/python.sh
ensure_python3

# The helpers' own tests (the vulnerability parser). First, because they cost milliseconds and need no build.
python3 -m unittest discover -s scripts -p "test_*.py" --verbose

dotnet restore "$SOLUTION"

# `dotnet list package --vulnerable` exits 0 whether or not it found anything, so the script parses what it printed.
# Straight after restore: it needs the resolved graph and nothing else, and runs on every build, since an advisory
# arrives on its own schedule.
python3 scripts/vulnerabilities.py

# Fails when `dotnet format` (whitespace, code style and analyzers, at the severities .editorconfig sets) would change
# a file; `dotnet format src/ArturRios.Mosaic.sln --exclude-diagnostics CS8618` applies the same fixes. CS8618 is left
# out: dotnet format does not run EF Core's suppressor for uninitialized DbSet properties.
dotnet format "$SOLUTION" --verify-no-changes --no-restore --exclude-diagnostics CS8618

# Built once so the test runs can use --no-build.
dotnet build "$SOLUTION" --configuration Release --no-restore

# A change to an entity or its map committed without `dotnet ef migrations add` builds, and fails on the first
# deployment that needs the column. The command reads no database, but the design-time factory insists on a
# connection string, so a placeholder is passed: nothing connects to it. The tool is the version
# .config/dotnet-tools.json pins.
export MOSAIC_DATA_CONNECTIONSTRING='Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x'
dotnet tool restore
dotnet ef migrations has-pending-model-changes \
  --project src/Infrastructure/ArturRios.Mosaic.Data \
  --startup-project src/Infrastructure/ArturRios.Mosaic.Data \
  --configuration Release --no-build
unset MOSAIC_DATA_CONNECTIONSTRING

# Every test has a Category trait. The run below takes every test, but the documented way to run one kind
# (`--filter "Category=Unit"` or `"Category=Functional"`, CONTRIBUTING.md) selects by it, so a test without one would
# be missed by both.
uncategorized=$(dotnet test "$SOLUTION" --configuration Release --no-build --list-tests \
  --filter "Category!=Unit&Category!=Functional" | sed -n 's/^    //p')
if [ -n "$uncategorized" ]; then
  echo "ci/test.sh: these tests have no Category trait (Unit or Functional), so neither category filter runs them:" >&2
  echo "$uncategorized" >&2
  exit 1
fi

# Every test once: each test project in a process of its own, all of them side by side. The functional tests of
# WebApi.Tests configure the server through process-wide environment variables, so they run one class at a time
# inside their one process (FunctionalCollection). Each run writes its .trx (tests/default.runsettings) and a
# coverage.cobertura.xml under its project's TestResults/, which the report below merges.
RUN_LOGS=$(mktemp -d)
CLEANUP_DIRS=("$RUN_LOGS")
cleanup() {
  rm -rf "${CLEANUP_DIRS[@]}"
}
trap cleanup EXIT
runs=()
for project in $(find tests -name '*.Tests.csproj' | sort); do
  name=$(basename "$project" .csproj)
  dotnet test "$project" --configuration Release --no-build \
    --logger "trx;LogFilePrefix=$name" \
    --results-directory "$(dirname "$project")/TestResults" \
    --collect:"XPlat Code Coverage" >"$RUN_LOGS/$name.log" 2>&1 &
  runs+=("$!:$name")
done
failed=0
for run in "${runs[@]}"; do
  if wait "${run%%:*}"; then status=passed; else status=FAILED; failed=1; fi
  echo "== ${run#*:}: $status"
  # Each run's output in one piece, rather than the runs' lines interleaved.
  cat "$RUN_LOGS/${run#*:}.log"
done
[ "$failed" -eq 0 ]

# scripts/coverage.py calls the tool by name, so it is put on the PATH. It is installed into a directory of its own,
# not the user's global tools: the check runs as whoever the CI engine runs it as, with no promise about a writable
# home.
tools=$(mktemp -d)
CLEANUP_DIRS+=("$tools")
dotnet tool install dotnet-reportgenerator-globaltool --version "$REPORTGENERATOR_VERSION" --tool-path "$tools"
export PATH="$tools:$PATH"

# --report-only builds the HTML from the coverage files the runs above wrote and fails when merged line coverage
# is below the minimum in scripts/coverage.py, so a local run and this one answer the same question.
python3 scripts/coverage.py --report-only
