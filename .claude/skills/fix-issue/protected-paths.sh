#!/usr/bin/env bash
# Lists the protected paths among changed paths, without AI (issue #382). A path is
# protected when ADR-ORG-009 §3 puts it in class 5, 6, 7 or 9, or when it is under infra/
# (ADR-ORG-009 §4). The rows below are the rows of that table whose class is protected;
# they come first in the table, so the first-match rule cannot give such a path a lower
# class. The table itself stays in ADR-ORG-009: this is its only copy outside it.
#
#   protected-paths.sh <base>   the paths <base>...HEAD changes, renames as delete and add
#   protected-paths.sh -        the paths read from standard input, one per line (tests)
#
# Prints each protected path once, in input order. Exit 0 with or without protected paths,
# 2 on usage or a failed git command. The Dependabot exception of §3 is not applied:
# /fix-issue opens no Dependabot pull request.

set -euo pipefail

die() { echo "protected-paths: $1" >&2; exit 2; }

PATTERNS=(
  # class 9
  '.github/workflows/deliver-*.yml' '.github/workflows/deploy-*.yml'
  '.github/workflows/publish-*.yml' 'infra/coolify/**'
  # class 7
  '.claude-context/context/decisions/**' 'docs/business-processes/*/process.md'
  'docs/business-processes/*/acceptance.md' 'docs/business-processes/*/contract.md'
  'docs/domain/**'
  # class 6
  '.claude/**' 'CLAUDE.md' '**/CLAUDE.md' 'AGENTS.md' '.mcp.json' '.github/**'
  # class 5
  'SECURITY.md'
  # §4: every path under infra/, whatever its class
  'infra/**'
)

# A glob of the table as an anchored ERE: `**/` is any number of directories, a trailing
# `/**` anything below the directory, `*` anything within one path segment.
to_regex() {
  local r
  r="$(sed -e 's/[.+?()|^$[]/\\&/g' \
           -e 's#\*\*/#\x01#g' -e 's#/\*\*$#\x02#' \
           -e 's#\*#[^/]*#g' \
           -e 's#\x01#(.*/)?#g' -e 's#\x02#/.*#' <<<"$1")"
  printf '^%s$' "$r"
}
REGEXES=()
for p in "${PATTERNS[@]}"; do REGEXES+=("$(to_regex "$p")"); done

[ $# -eq 1 ] || die "usage: protected-paths.sh <base> | protected-paths.sh -"
if [ "$1" = "-" ]; then
  paths="$(cat)"
else
  git rev-parse --verify --quiet "$1^{commit}" >/dev/null || die "unknown base: $1"
  paths="$(git diff --name-only --no-renames "$1...HEAD")" || die "git diff failed against $1"
fi

declare -A seen=()
while IFS= read -r path; do
  [ -n "$path" ] || continue
  [ -z "${seen[$path]+x}" ] || continue
  for re in "${REGEXES[@]}"; do
    if [[ "$path" =~ $re ]]; then seen[$path]=1; printf '%s\n' "$path"; break; fi
  done
done <<<"$paths"
