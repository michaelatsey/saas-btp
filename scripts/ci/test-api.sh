#!/usr/bin/env bash
#
# The one entry point for the API tests, locally and in CI: checks that Docker is reachable,
# then runs dotnet test with the arguments it is given.
#
#   scripts/ci/test-api.sh --solution SaasBtp.slnx -c Release --no-build
#
# The integration tests start PostgreSQL through Testcontainers. Without Docker each of them
# fails on its own, deep in a stack trace; this script reports the cause once instead, before
# any test runs. The tests then run behind scripts/ci/docker-lock.sh, one run at a time on the
# machine, since concurrent Docker workloads lost test containers (issue #442).

set -euo pipefail

if ! docker info > /dev/null 2>&1; then
  echo "Docker is unavailable: the API tests start PostgreSQL through Testcontainers, so no test was run. Start Docker, or run 'docker info' to see why it cannot be reached, then run this command again." >&2
  exit 1
fi

# A run limited to one project, without the solution, is a targeted workload: it passes the
# full suites waiting for the lock (issue #495). The class comes from the arguments only.
class=full; project=0; solution=0
for a in "$@"; do
  case "$a" in --project|--project=*) project=1 ;; --solution|--solution=*) solution=1 ;; esac
done
[ "$project" -eq 1 ] && [ "$solution" -eq 0 ] && class=targeted

SAAS_BTP_DOCKER_LOCK_CLASS="$class" exec bash "$(dirname "$(realpath "$0")")/docker-lock.sh" dotnet test "$@"
