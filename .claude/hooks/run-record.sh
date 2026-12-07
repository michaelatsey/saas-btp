#!/usr/bin/env bash
# Run records of agent runs (issue #371). The agent never posts a record: hooks and
# review.sh collect it, this script closes and publishes it.
#
#   run-record.sh statusline      status line command: writes the session's cost snapshot,
#                                 prints a short status line
#   run-record.sh expansion       UserPromptExpansion on /fix-issue <N>: closes any open run
#                                 of the session, starts a new one
#   run-record.sh session-end     SessionEnd: closes the session's open run, publishes
#   run-record.sh session-start   SessionStart: closes runs left open by a session that ended
#                                 without SessionEnd, publishes every unpublished record
#   run-record.sh publish         publishes every closed, unpublished record of the workspace
#
# A workspace, a Claude Code session, a run (one /fix-issue invocation, its run_id) and an
# attempt (#370) are distinct. State lives in .claude/logs/runs/ (ignored by git;
# RUN_LOG_DIR overrides it, for tests): <session>.cost.json, run-<run_id>.json,
# codex-calls.jsonl (written by review.sh). A record is published once, as a comment on
# the run's issue: first line "Run record: <outcome> on #<N>, ...", then a JSON block in the
# format "run-record/1" (issues-convention.md). Publication is idempotent on run_id; a
# record that could not be published stays pending and is retried at the next session start.
#
# The estimated cost is the run's share of the session's cumulative cost the status line
# reports, a client-side estimate at list price, never a billed amount. An unavailable or
# stale measure is recorded as such, never as zero. No bound reads it (#370).

set -uo pipefail

ROOT="${CLAUDE_PROJECT_DIR:-$(pwd)}"
STATE="${RUN_LOG_DIR:-$ROOT/.claude/logs/runs}"
BOUNDS="${RUN_BOUNDS_FILE:-$ROOT/.claude/run-bounds.json}"
ATTEMPTS="$(dirname "$(realpath "$0")")/../skills/fix-issue/attempts.sh"

command -v jq >/dev/null 2>&1 || { echo "run-record: jq is required" >&2; exit 1; }
mkdir -p "$STATE" 2>/dev/null || { echo "run-record: cannot create $STATE" >&2; exit 1; }

iso() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ; }
now() { date +%s; }
read_input() { input="$(cat)"; session="$(jq -r '.session_id // empty' <<<"$input" 2>/dev/null)"
  case "$session" in ''|*[!A-Za-z0-9._-]*) session="" ;; esac; }

# Closes one run file: end time, cost share, Codex calls in the run's window.
close_run() { # file end_epoch end_source
  local f="$1" end="$2" src="$3" start sess cost_file c_end c_at c_start base status share
  start="$(jq -r .started_epoch "$f")"; sess="$(jq -r .session_id "$f")"
  cost_file="$STATE/$sess.cost.json"
  c_start="$(jq -r '.cost_start_usd // empty' "$f")"; base="$(jq -r .cost_baseline "$f")"
  status="not-read"; share="null"
  if [ -s "$cost_file" ]; then
    c_end="$(jq -r '.cost_usd // empty' "$cost_file")"; c_at="$(jq -r '.measured_epoch // 0' "$cost_file")"
    if [ -n "$c_end" ] && [ "$c_at" -ge "$start" ]; then
      share="$(jq -n --argjson e "$c_end" --argjson s "${c_start:-0}" '($e - $s) * 10000 | round / 10000')"; status="estimated"
    elif [ -n "$c_end" ]; then status="stale"; fi
  fi
  local calls="[]"
  if [ -s "$STATE/codex-calls.jsonl" ]; then
    calls="$(jq -s --argjson s "$start" --argjson e "$end" '[ .[] | select(.at_epoch >= $s and .at_epoch <= $e) ]' "$STATE/codex-calls.jsonl")"
  fi
  local tmp; tmp="$(mktemp)"
  jq --argjson end "$end" --arg endiso "$(iso "$end")" --arg src "$src" --argjson share "$share" \
     --arg status "$status" --argjson calls "$calls" '
    .status = "closed" | .ended_epoch = $end | .ended_at = $endiso | .end_source = $src
    | .duration_seconds = ($end - .started_epoch)
    | .codex = { calls: [ $calls[] | {step, cycle, exit, tokens} ],
                 total_tokens: ([ $calls[] | .tokens // 0 ] | add // 0) }
    | .review_cycles = ([ $calls[] | select(.step != null) ] | group_by(.step)
                        | map({ key: .[0].step, value: (map(.cycle) | max) }) | from_entries)
    | .claude_cost = { estimated_usd: $share, status: $status, baseline: .cost_baseline,
                       note: "client-side estimate at list price from the status line; not a billed amount" }' \
     "$f" > "$tmp" && mv "$tmp" "$f"
}

# Reads the run's outcome from GitHub: a pull request that closes the issue, opened after the
# run started, else a stop declared after it started, else interrupted.
resolve_outcome() { # file repo -> prints JSON {outcome, pull_request, stop_reason}
  local f="$1" repo="$2" issue started ended timeline comments
  issue="$(jq -r .issue "$f")"; started="$(jq -r .started_at "$f")"; ended="$(jq -r .ended_at "$f")"
  timeline="$(gh api --paginate --slurp "repos/$repo/issues/$issue/timeline?per_page=100" | jq 'add // []')" || return 1
  comments="$(gh api --paginate --slurp "repos/$repo/issues/$issue/comments?per_page=100" | jq 'add // []')" || return 1
  jq -n --argjson t "$timeline" --argjson c "$comments" --arg repo "$repo" --arg n "$issue" \
        --arg s "$started" --arg e "$ended" '
    ([ $t[] | select(.event == "cross-referenced") | .source.issue
       | select(.pull_request != null and .repository.full_name == $repo)
       | select((.body // "") | test("(?i)\\b(close[sd]?|fix(e[sd])?|resolve[sd]?) #" + $n + "\\b"))
       | select(.created_at >= $s and .created_at <= $e) ] | sort_by(.created_at) | first) as $pr
    | ([ $c[] | select(.created_at >= $s and .created_at <= $e)
         | ((.body // "") | split("\n")[0] | sub("\r$"; "") | capture("^Run stopped: (?<r>[a-z-]+)$").r) ]
       | last) as $stop
    | if $pr != null then {outcome: "pr-opened", pull_request: $pr.number, stop_reason: null}
      elif $stop != null then {outcome: "stopped", pull_request: null, stop_reason: $stop}
      else {outcome: "interrupted", pull_request: null, stop_reason: null} end'
}

publish() {
  local f repo published=0 failed=0
  shopt -s nullglob
  local files=("$STATE"/run-*.json)
  [ ${#files[@]} -gt 0 ] || return 0
  repo="$(cd "$ROOT" && gh api "repos/{owner}/{repo}" --jq .full_name 2>/dev/null)" || { echo "run-record: cannot resolve the repository; records stay pending" >&2; return 1; }
  for f in "${files[@]}"; do
    [ "$(jq -r .status "$f")" = closed ] || continue
    local id issue outcome existing body tmp
    id="$(jq -r .run_id "$f")"; issue="$(jq -r .issue "$f")"
    outcome="$(resolve_outcome "$f" "$repo")" || { failed=$((failed+1)); continue; }
    # Idempotent: a record already on the issue is not posted again.
    existing="$(gh api --paginate --slurp "repos/$repo/issues/$issue/comments?per_page=100" \
      | jq --arg id "$id" '[ add // [] | .[] | select((.body // "") | contains("\"run_id\": \"" + $id + "\"")) ] | length')" \
      || { failed=$((failed+1)); continue; }
    tmp="$(mktemp)"
    jq --argjson o "$outcome" --arg repo "$repo" '. + $o + {repository: $repo}
      | {schema, run_id, repository, issue, workspace, session_id, started_at, ended_at, end_source,
         duration_seconds, outcome, pull_request, stop_reason, attempts_before, attempt_limit,
         review_cycles, codex, claude_cost}' "$f" > "$tmp.json"
    if [ "$existing" -eq 0 ]; then
      body="$(jq -r '"Run record: \(.outcome)\(if .pull_request then " #\(.pull_request)" elif .stop_reason then " (\(.stop_reason))" else "" end) on #\(.issue), \(.duration_seconds / 60 | floor) min, run \(.run_id)"' "$tmp.json")"
      { printf '%s\n\n```json\n' "$body"; jq . "$tmp.json"; printf '```\n'; } > "$tmp"
      if ! gh api "repos/$repo/issues/$issue/comments" -F "body=@$tmp" >/dev/null; then
        failed=$((failed+1)); rm -f "$tmp" "$tmp.json"; continue
      fi
    fi
    mv "$tmp.json" "${f%.json}.published.json"; rm -f "$f" "$tmp"
    published=$((published+1))
  done
  [ "$failed" -eq 0 ] || { echo "run-record: $failed record(s) not published; they stay pending" >&2; return 1; }
}

case "${1:-}" in
  statusline)
    read_input
    if [ -n "$session" ]; then
      jq --argjson at "$(now)" '{cost_usd: (.cost.total_cost_usd // null), duration_ms: (.cost.total_duration_ms // null), measured_epoch: $at}' \
        <<<"$input" > "$STATE/$session.cost.json.tmp" 2>/dev/null && mv "$STATE/$session.cost.json.tmp" "$STATE/$session.cost.json"
    fi
    jq -r '"\(.model.display_name // "Claude") · est. $\((.cost.total_cost_usd // 0) * 100 | round / 100) · \((.cost.total_duration_ms // 0) / 60000 | floor) min"' <<<"$input" 2>/dev/null || true
    exit 0
    ;;
  expansion)
    read_input
    [ -n "$session" ] || exit 0
    name="$(jq -r '.command_name // empty' <<<"$input")"; args="$(jq -r '.command_args // empty' <<<"$input")"
    [[ "$name" =~ (^|:)fix-issue$ ]] || exit 0
    issue="${args%% *}"; case "$issue" in ''|*[!0-9]*) exit 0 ;; esac
    t="$(now)"
    for f in "$STATE"/run-*.json; do
      [ -e "$f" ] || continue
      [ "$(jq -r '.status + " " + .session_id' "$f")" = "open $session" ] && close_run "$f" "$t" "next-run"
    done
    before="$(timeout 20 bash "$ATTEMPTS" "$issue" 2>/dev/null | sed -n 's/^attempts: \([0-9]*\) on.*/\1/p')"
    limit="$(jq -r '.attempts_per_issue // empty' "$BOUNDS" 2>/dev/null)"
    cstart="null"; base="assumed-zero"
    if [ -s "$STATE/$session.cost.json" ] && [ "$(jq -r '.cost_usd // empty' "$STATE/$session.cost.json")" != "" ]; then
      cstart="$(jq -r .cost_usd "$STATE/$session.cost.json")"; base="snapshot"
    fi
    id="$session-$t"
    jq -n --arg id "$id" --argjson issue "$issue" --arg ws "$(basename "$ROOT")" --arg sess "$session" \
          --argjson t "$t" --arg tiso "$(iso "$t")" --arg before "$before" --arg limit "$limit" \
          --argjson cstart "$cstart" --arg base "$base" '
      {schema: "run-record/1", run_id: $id, issue: $issue, workspace: $ws, session_id: $sess,
       status: "open", started_epoch: $t, started_at: $tiso,
       attempts_before: (if $before == "" then null else ($before | tonumber) end),
       attempt_limit: (if $limit == "" then null else ($limit | tonumber) end),
       cost_start_usd: $cstart, cost_baseline: $base}' > "$STATE/run-$id.json"
    exit 0
    ;;
  session-end)
    read_input
    t="$(now)"
    for f in "$STATE"/run-*.json; do
      [ -e "$f" ] || continue
      [ "$(jq -r '.status + " " + .session_id' "$f")" = "open $session" ] && close_run "$f" "$t" "session-end"
    done
    publish
    exit 0
    ;;
  session-start)
    read_input
    # A run left open by another session ended without SessionEnd (terminal closed, process
    # killed): its end is the last status line update of its session, else its start.
    for f in "$STATE"/run-*.json; do
      [ -e "$f" ] || continue
      [ "$(jq -r .status "$f")" = open ] || continue
      s="$(jq -r .session_id "$f")"; [ "$s" = "$session" ] && continue
      end="$(jq -r '.measured_epoch // empty' "$STATE/$s.cost.json" 2>/dev/null)"
      st="$(jq -r .started_epoch "$f")"
      { [ -n "$end" ] && [ "$end" -ge "$st" ]; } || end="$st"
      close_run "$f" "$end" "recovered"
    done
    publish
    exit 0
    ;;
  publish) publish; exit $? ;;
  *) echo "usage: run-record.sh statusline|expansion|session-end|session-start|publish" >&2; exit 2 ;;
esac
