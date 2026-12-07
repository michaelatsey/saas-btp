#!/usr/bin/env bash
# Totals of one feature's run records and maintainer's time (issue #371), without AI.
#
#   feature-report.sh <feature> [--json]                    reads GitHub through gh api
#   feature-report.sh --from <dir> <feature> [--json]       reads saved JSON (tests):
#       <dir>/sub_issues.json, <dir>/comments-<N>.json for the feature and each sub-issue
#
# Reads, on the feature issue and each of its sub-issues:
#   - run records: comments whose first line begins "Run record: ", with a ```json block in
#     the format "run-record/1" (issues-convention.md);
#   - the maintainer's time: comments whose first line is
#     "Maintainer time: <minutes> min, <kind>", kind one of decision, acceptance (governance)
#     or review, merge, relay, gesture, recovery (operations).
# Prints totals; --json prints them as JSON. Exit 0, 2 usage or a failed read.

set -euo pipefail
die() { echo "feature-report: $1" >&2; exit 2; }
command -v jq >/dev/null 2>&1 || die "jq is required"

from=""; json=0; args=()
while [ $# -gt 0 ]; do
  case "$1" in
    --from) from="${2:-}"; shift 2 ;;
    --json) json=1; shift ;;
    *) args+=("$1"); shift ;;
  esac
done
[ ${#args[@]} -eq 1 ] || die "usage: feature-report.sh [--from <dir>] <feature> [--json]"
feature="${args[0]}"
case "$feature" in ''|*[!0-9]*) die "feature must be an issue number: $feature" ;; esac

if [ -n "$from" ]; then
  subs="$(cat "$from/sub_issues.json")" || die "cannot read $from/sub_issues.json"
  comments_of() { cat "$from/comments-$1.json" 2>/dev/null || echo '[]'; }
else
  repo="$(gh api "repos/{owner}/{repo}" --jq .full_name)" || die "cannot resolve the repository"
  subs="$(gh api --paginate --slurp "repos/$repo/issues/$feature/sub_issues?per_page=100" | jq 'add // []')" \
    || die "cannot read the sub-issues of #$feature"
  comments_of() { gh api --paginate --slurp "repos/$repo/issues/$1/comments?per_page=100" | jq 'add // []'; }
fi

numbers="$(jq -r '.[].number' <<<"$subs")"
all="[]"
for n in "$feature" $numbers; do
  c="$(comments_of "$n")" || die "cannot read the comments of #$n"
  all="$(jq --argjson c "$c" --argjson n "$n" '. + [ $c[] | {issue: $n, body: (.body // "")} ]' <<<"$all")"
done

report="$(jq --argjson feature "$feature" --argjson subs "$subs" '
  def first_line: split("\n")[0] | sub("\r$"; "");
  ([ .[] | select(.body | first_line | startswith("Run record: "))
         | (.body | capture("(?s)```json\\n(?<j>.*?)\\n```").j | fromjson?) ]
   | map(select(.schema == "run-record/1"))) as $runs
  | ([ .[] | (.body | first_line | capture("^Maintainer time: (?<m>[0-9]+) min, (?<k>decision|acceptance|review|merge|relay|gesture|recovery)$")) ]
     | map({minutes: (.m | tonumber), kind: .k})) as $time
  | def total(k): [ $time[] | select(.kind == k) | .minutes ] | add // 0;
  {
    feature: $feature,
    sub_issues: ($subs | length),
    runs: {
      count: ($runs | length),
      by_outcome: ($runs | group_by(.outcome) | map({key: .[0].outcome, value: length}) | from_entries),
      duration_minutes: ([ $runs[] | .duration_seconds ] | add // 0 | . / 60 | floor),
      review_cycles: ([ $runs[] | .review_cycles | to_entries[] ] | group_by(.key)
                      | map({key: .[0].key, value: (map(.value) | add)}) | from_entries),
      codex_tokens: ([ $runs[] | .codex.total_tokens // 0 ] | add // 0),
      estimated_cost_usd: ([ $runs[] | select(.claude_cost.status == "estimated") | .claude_cost.estimated_usd ] | add // 0 | . * 100 | round / 100),
      runs_with_cost: ([ $runs[] | select(.claude_cost.status == "estimated") ] | length)
    },
    maintainer_minutes: {
      governance: { decision: total("decision"), acceptance: total("acceptance") },
      operations: { review: total("review"), merge: total("merge"), relay: total("relay"),
                    gesture: total("gesture"), recovery: total("recovery") }
    }
  }
  | .maintainer_minutes.governance.total = (.maintainer_minutes.governance | add)
  | .maintainer_minutes.operations.total = (.maintainer_minutes.operations | add)
  | .maintainer_minutes.total = (.maintainer_minutes.governance.total + .maintainer_minutes.operations.total)
' <<<"$all")"

if [ "$json" -eq 1 ]; then echo "$report"; exit 0; fi
jq -r '
  "Feature #\(.feature): \(.sub_issues) sub-issue(s)",
  "Runs: \(.runs.count) (\(.runs.by_outcome | to_entries | map("\(.key) \(.value)") | join(", ") | if . == "" then "none" else . end)); duration \(.runs.duration_minutes) min",
  "Review cycles: \(.runs.review_cycles | to_entries | map("\(.key) \(.value)") | join(", ") | if . == "" then "none" else . end); Codex tokens: \(.runs.codex_tokens)",
  "Estimated Claude cost: $\(.runs.estimated_cost_usd) over \(.runs.runs_with_cost) of \(.runs.count) run(s) (client-side estimate, not a billed amount)",
  "Maintainer time: \(.maintainer_minutes.total) min; governance \(.maintainer_minutes.governance.total) (decision \(.maintainer_minutes.governance.decision), acceptance \(.maintainer_minutes.governance.acceptance)); operations \(.maintainer_minutes.operations.total) (review \(.maintainer_minutes.operations.review), merge \(.maintainer_minutes.operations.merge), relay \(.maintainer_minutes.operations.relay), gesture \(.maintainer_minutes.operations.gesture), recovery \(.maintainer_minutes.operations.recovery))"
' <<<"$report"
