#!/usr/bin/env bash
# Counts the earlier attempts on an issue and checks them against attempts_per_issue in
# run_bounds of the repository profile (issue #370, #460), without AI, from GitHub:
#
#   - a pull request of this repository, closed without merge, whose body closes the issue
#     (Close, Closes, Closed, Fix, Fixes, Fixed, Resolve, Resolves, Resolved #<issue>);
#   - a declared stop on the issue (declare-stop.sh), whatever its reason except "attempts"
#     and "reviewer-unavailable": a reviewer that could not run is a fault of the tooling,
#     not of the run (issue #445);
#   - a declared stop with reason "main-moved", beyond the first
#     main_moved_free_stops_per_issue of them: a rebase conflict at step 9 comes from merges
#     by others, not from the run, but an issue must not be relaunched without end on it
#     (issue #465).
#
# The limit is attempts_per_issue plus the attempts the maintainer granted on the issue
# (issue #388): a comment whose first line is exactly "Run attempts granted: <n>", n a
# positive integer, posted by the maintainer's login (logins.maintainer in the repository
# profile, issue #460; an association such as OWNER is not read, since an organization's
# repository gives none to its maintainer). A grant posted by anyone else, an agent's account
# included, is ignored and reported, as is a malformed one. Only the maintainer posts a grant,
# himself.
#
#   attempts.sh <issue>                                     reads GitHub through gh api
#   attempts.sh --from <timeline.json> <comments.json> <issue>   reads saved JSON (tests)
#
# Exit 0 below the bound, 9 the bound is reached, 2 usage, unreadable bounds or a failed read.
# AGENT_PROFILE overrides the repository profile (.claude/agent-profile.json), for tests.

set -euo pipefail

die() { echo "attempts: $1" >&2; exit 2; }

# The repository is the one the run works in (the hook's project, or the current work tree),
# not the plugin's, which may be installed elsewhere (issue #460).
REPO_ROOT="${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}"
[ -n "$REPO_ROOT" ] || die "not inside a git work tree"
BOUNDS="${AGENT_PROFILE:-$REPO_ROOT/.claude/agent-profile.json}"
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

limit="$(jq -er '.run_bounds.attempts_per_issue | select(type == "number" and . > 0)' "$BOUNDS" 2>/dev/null)" \
  || die "cannot read a positive attempts_per_issue from $BOUNDS"
maintainer="$(jq -er '.logins.maintainer | select(type == "string" and length > 0)' "$BOUNDS" 2>/dev/null)" \
  || die "cannot read logins.maintainer from the repository profile $BOUNDS"
free_moved="$(jq -er '.run_bounds.main_moved_free_stops_per_issue | select(type == "number" and . >= 0 and . == floor)' "$BOUNDS" 2>/dev/null)" \
  || die "cannot read a non-negative integer main_moved_free_stops_per_issue from $BOUNDS"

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
moved="$(jq -r '
  [ .[] | (.body // "") | split("\n")[0] | sub("\r$"; "")
        | select(. == "Run stopped: main-moved") ] | length' <<<"$comments")" \
  || die "unreadable comments"
free=$(( moved < free_moved ? moved : free_moved ))
stops=$(( stops + moved - free ))

grants="$(jq -r --arg m "$maintainer" '
  [ .[] | { line: ((.body // "") | split("\n")[0] | sub("\r$"; "")), who: (.user.login // "") }
        | select(.line | startswith("Run attempts granted:")) ] as $all
  | [ $all[] | select(.who == $m and (.line | test("^Run attempts granted: [1-9][0-9]*$"))) ] as $valid
  | "\([ $valid[] | .line | ltrimstr("Run attempts granted: ") | tonumber ] | add // 0) \(($all | length) - ($valid | length))"' <<<"$comments")" \
  || die "unreadable comments"
granted="${grants% *}"; ignored="${grants#* }"

prs=0; [ -n "$closed_prs" ] && prs=$(wc -w <<<"$closed_prs")
total=$(( prs + stops ))
base="$limit"; limit=$(( base + granted ))
note=""; [ "$ignored" -eq 0 ] || note="; ignored grants: $ignored (not posted by the maintainer's login, or malformed)"
echo "attempts: $total on #$issue (pull requests closed without merge: $prs${closed_prs:+ ($closed_prs)}; declared stops: $stops; main-moved stops: $moved, not counted: $free (main_moved_free_stops_per_issue $free_moved in the repository profile)); limit $limit (attempts_per_issue $base in the repository profile, granted by the maintainer: $granted)$note"
[ "$total" -lt "$limit" ] || exit 9
