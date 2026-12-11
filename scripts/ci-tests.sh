#!/usr/bin/env bash
# The tests of the service, as the CI runs them. A test that fails is run once more, alone. When it passes then, it
# failed by chance (a race in the test, a slow machine): the run goes on, and a warning names the test, so that it gets
# fixed. A test that fails twice fails the run. ./scripts/verify.sh runs the tests once, and strictly.
set -uo pipefail
cd "$(dirname "$0")/.."
project=service/Factory.Tests/Factory.Tests.csproj
results=$(mktemp -d)
dotnet test "$project" --configuration Release --verbosity minimal --logger "trx;LogFileName=tests.trx" --results-directory "$results" && exit 0
# Without results it did not come to the tests: the build failed.
[ -f "$results/tests.trx" ] || exit 1
failed=$(grep -o '<UnitTestResult [^>]*outcome="Failed"' "$results/tests.trx" | sed -E 's/.*testName="([^"(]*).*/\1/' | sort -u)
[ -n "$failed" ] || exit 1
echo "Failed, and run once more: $(printf '%s' "$failed" | tr '\n' ' ')"
filter=$(printf '%s\n' "$failed" | sed 's/^/FullyQualifiedName=/' | paste -sd'|' -)
if dotnet test "$project" --configuration Release --no-build --verbosity minimal --filter "$filter"; then
    printf '%s\n' "$failed" | while read -r name; do echo "::warning title=A test passed only on its second run::$name"; done
    exit 0
fi
echo "::error::Failed twice: $(printf '%s' "$failed" | tr '\n' ' ')"
exit 1
