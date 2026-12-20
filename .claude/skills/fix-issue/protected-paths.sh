#!/usr/bin/env bash
# Lists the protected paths among changed paths, without AI (issues #382, #460). A path is
# protected when the repository profile's table (protected_paths) holds a pattern that matches
# it; in this repository that table is ADR-ORG-009's protected classes (5, 6, 7, 9) and every
# path under infra/ (§4). The profile is AGENT_PROFILE, or else .claude/agent-profile.json at the
# root of the work tree; its globs follow profile.sh.
#
#   protected-paths.sh <base>   the paths <base>...HEAD changes, renames as delete and add
#   protected-paths.sh -        the paths read from standard input, one per line (tests)
#
# Prints each protected path once, in input order. Exit 0 with or without protected paths,
# 2 on usage, a failed git command, or a profile that cannot be read or holds no pattern. The
# Dependabot exception of ADR-ORG-009 §3 is not applied: /fix-issue opens no Dependabot pull
# request.

set -euo pipefail

die() { echo "protected-paths: $1" >&2; exit 2; }

HERE="$(cd "$(dirname "$(realpath "$0")")" && pwd)"
if [ -n "${AGENT_PROFILE:-}" ]; then PROFILE="$AGENT_PROFILE"
else PROFILE="$(git rev-parse --show-toplevel 2>/dev/null)/.claude/agent-profile.json" || die "not inside a git work tree"; fi
[ -f "$PROFILE" ] || die "no repository profile at $PROFILE"
mapfile -t PATTERNS < <(jq -r '.protected_paths[]?.patterns[]?' "$PROFILE" 2>/dev/null) \
  || die "cannot read protected_paths from the repository profile $PROFILE"
[ "${#PATTERNS[@]}" -gt 0 ] || die "no protected pattern in the repository profile $PROFILE"

REGEXES=()
for p in "${PATTERNS[@]}"; do REGEXES+=("$(bash "$HERE/profile.sh" regex "$p")"); done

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
