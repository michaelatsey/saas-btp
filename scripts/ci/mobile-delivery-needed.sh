#!/usr/bin/env bash
#
# Whether a push to main spends an EAS build of the field application (#313): only when the push
# changes the application, either client package or the theme's registry item. Run by CI mobile's
# delivery-decision job, in a clone that holds both commits (fetch-depth 0), with the push event's
# own range, so every commit of the push counts:
#
#   scripts/ci/mobile-delivery-needed.sh <before> <after>
#
# Prints one line, `build: <reason>` or `skip: <reason>`, and exits 0. Every path the push changed
# is listed with renames off, so a move out of apps/mobile/ counts its old path and a deletion counts,
# and NUL-delimited, so a name git would quote (an accent, a tab, a newline) is matched as it is.
# When the range cannot be known (<before> is the all-zero SHA or not a commit of the clone), the
# push's changes are not established and no build is spent: `skip` with the reason (the
# maintainer's ruling on #313, F6). The same holds when git cannot compare the two commits (an object
# missing from the clone): its error is logged and the gate skips, giving the reason, rather than read
# a partial list. Exits 2 on a missing argument or an <after> that is not a commit.
#
# Tested by scripts/ci/mobile-delivery-needed.test.sh.

set -euo pipefail

if [ "$#" -ne 2 ] || [ -z "$1" ] || [ -z "$2" ]; then
  echo "usage: mobile-delivery-needed.sh <before> <after>" >&2
  exit 2
fi
before=$1
after=$2

git rev-parse --verify --quiet "$after^{commit}" >/dev/null || { echo "not a commit of this clone: $after" >&2; exit 2; }

if [[ "$before" =~ ^0+$ ]]; then
  echo "skip: the push has no previous commit ($before): its range cannot be known, no EAS build started"
  exit 0
fi
if ! git rev-parse --verify --quiet "$before^{commit}" >/dev/null; then
  echo "skip: the push's previous commit $before is not in this clone: its range cannot be known, no EAS build started"
  exit 0
fi

# The list is written whole and git's status checked before any path is read: a comparison that
# fails part-way is never taken for "no mobile change", nor for a build on the paths it listed.
changed=$(mktemp)
trap 'rm -f "$changed"' EXIT
if ! git diff --name-only -z --no-renames "$before" "$after" >"$changed"; then
  echo "skip: git could not compare $before..$after: the push's changes cannot be known, no EAS build started"
  exit 0
fi

while IFS= read -r -d '' path; do
  case "$path" in
    apps/mobile/*|packages/api-client/*|packages/identity-client/*|design/registry.json)
      echo "build: $before..$after changes ${path//[[:cntrl:]]/?}"
      exit 0
      ;;
  esac
done <"$changed"

echo "skip: no mobile change in $before..$after: no EAS build started"
