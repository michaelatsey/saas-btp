#!/usr/bin/env bash
# Counts the earlier attempts on an issue and checks them against attempts_per_issue in
# .claude/run-bounds.json (issue #370), without AI, from GitHub:
#
#   - a pull request of this repository, closed without merge, whose body closes the issue
#     (Close, Closes, Closed, Fix, Fixes, Fixed, Resolve, Resolves, Resolved #<issue>);
#   - a declared stop on the issue (declare-stop.sh), whatever its reason except "attempts".
#
#   attempts.sh <issue>                                     reads GitHub through gh api
#   attempts.sh --from <timeline.json> <comments.json> <issue>   reads saved JSON (tests)
#
# Exit 0 below the bound, 9 the bound is reached, 2 usage, unreadable bounds or a failed read.
# RUN_BOUNDS_FILE overrides the bounds file, for tests.

set -euo pipefail

die() { echo "attempts: $1" >&2; exit 2; }

REPO_ROOT="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
BOUNDS="${RUN_BOUNDS_FILE:-$REPO_ROOT/.claude/run-bounds.json}"
command -v jq >/dev/null 2>&1 || die "jq is required"

if [ "${1:-}" = "--from" ]; then
  [ $# -eq 4 ] || die "usage: attempts.sh --from <timeline.json> <comments.json> <issue>"
  timeline="$(cat "$2")" || die "cannot read $2"
  comments="$(cat "$3")" || die "cannot read $3"
  issue="$4"
  repo="${ATTEMPTS_REPO:-}"
  [ -n "$repo" ] || die "--from needs ATTEMPTS_REPO=<owner>/<repo>"
else
  [ $# -eq 1 ] || die "usage: attempts.sh <issue>"
  issue="$1"
  case "$issue" in ''|*[!0-9]*) die "issue must be a number: $issue" ;; esac
  repo="$(gh api "repos/{owner}/{repo}" --jq '.full_name')" || die "cannot resolve the repository"
  timeline="$(gh api --paginate --slurp "repos/$repo/issues/$issue/timeline?per_page=100" | jq 'add // []')" \
    || die "cannot read the timeline of #$issue"
  comments="$(gh api --paginate --slurp "repos/$repo/issues/$issue/comments?per_page=100" | jq 'add // []')" \
    || die "cannot read the comments of #$issue"
fi
case "$issue" in ''|*[!0-9]*) die "issue must be a number: $issue" ;; esac

limit="$(jq -er '.attempts_per_issue | select(type == "number" and . > 0)' "$BOUNDS" 2>/dev/null)" \
  || die "cannot read a positive attempts_per_issue from $BOUNDS"

closed_prs="$(jq -r --arg repo "$repo" --arg n "$issue" '
  [ .[] | select(.event == "cross-referenced")
        | .source.issue
        | select(.pull_request != null and .state == "closed" and .pull_request.merged_at == null)
        | select(.repository.full_name == $repo)
        | select((.body // "") | test("(?i)\\b(close[sd]?|fix(e[sd])?|resolve[sd]?) #" + $n + "\\b"))
        | .number ] | unique | map("#" + tostring) | join(" ")' <<<"$timeline")" \
  || die "unreadable timeline"
stops="$(jq -r '
  [ .[] | (.body // "") | split("\n")[0] | sub("\r$"; "")
        | select(test("^Run stopped: (duration|codex-review|review|decision|failure)$")) ] | length' <<<"$comments")" \
  || die "unreadable comments"

prs=0; [ -n "$closed_prs" ] && prs=$(wc -w <<<"$closed_prs")
total=$(( prs + stops ))
echo "attempts: $total on #$issue (pull requests closed without merge: $prs${closed_prs:+ ($closed_prs)}; declared stops: $stops); limit $limit (attempts_per_issue in .claude/run-bounds.json)"
[ "$total" -lt "$limit" ] || exit 9
