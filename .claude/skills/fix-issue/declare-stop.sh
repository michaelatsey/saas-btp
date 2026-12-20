#!/usr/bin/env bash
# Declares the stop of a /fix-issue run on its issue (issue #370), as one comment in a
# fixed format that a script counts without AI (attempts.sh) and that the decision inbox
# (step 3 of the agent production system) takes over.
#
#   declare-stop.sh <issue> <reason> <value> <limit> <done>
#
#   reason  attempts | duration | codex-review | review | reviewer-unavailable | main-moved
#           | decision | failure
#           attempts, duration and codex-review are the run bounds of the repository profile;
#           review is the review cap or a disagreement; reviewer-unavailable is a reviewer
#           or its validator that could not run (review.sh exit 6 or 7, issue #445);
#           main-moved is the rebase onto origin/main at step 9 stopped on a conflict, main
#           having moved under the branch (issue #465);
#           decision is an open decision or a question only the maintainer or the client
#           can answer; failure is anything else that stops the run.
#   value   what was observed for the bound ("<n> min", "<n> attempts"), or - for no bound
#   limit   the bound's limit ("<n> min"), or - for no bound
#   done    what the run did: branch, commits, pull request, last step reached
#
# The comment, posted on the issue:
#
#   Run stopped: <reason>
#
#   - Value: <value>
#   - Limit: <limit>
#   - Done: <done>
#   - Stopped at: <UTC time>
#
# Its first line alone identifies it; every stop except "attempts" and
# "reviewer-unavailable" counts as an attempt, and "main-moved" only beyond
# main_moved_free_stops_per_issue (attempts.sh).
# Exit 0 posted, 2 usage error or the post failed.

set -euo pipefail

die() { echo "declare-stop: $1" >&2; exit 2; }

[ $# -eq 5 ] || die "usage: declare-stop.sh <issue> <reason> <value> <limit> <done>"
issue="$1" reason="$2" value="$3" limit="$4" done_text="$5"
case "$issue" in ''|*[!0-9]*) die "issue must be a number: $issue" ;; esac
case "$reason" in attempts|duration|codex-review|review|reviewer-unavailable|main-moved|decision|failure) ;; *) die "unknown reason: $reason" ;; esac
[ -n "$value" ] && [ -n "$limit" ] && [ -n "$done_text" ] || die "value, limit and done must not be empty"

body="$(mktemp)"
trap 'rm -f "$body"' EXIT
printf 'Run stopped: %s\n\n- Value: %s\n- Limit: %s\n- Done: %s\n- Stopped at: %s\n' \
  "$reason" "$value" "$limit" "$done_text" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$body"

url="$(gh api "repos/{owner}/{repo}/issues/$issue/comments" -F "body=@$body" --jq '.html_url')" \
  || die "could not post the stop on issue #$issue"
echo "declared: $url"
