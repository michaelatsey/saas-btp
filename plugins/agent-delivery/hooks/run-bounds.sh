#!/usr/bin/env bash
# Duration bound of an agent run (issue #370). Claude Code runs it as a hook of the
# agent-delivery plugin (hooks/hooks.json), with the hook's JSON input on stdin:
#
#   run-bounds.sh session-start   SessionStart: notes when the run started
#   run-bounds.sh pre-tool-use    PreToolUse: refuses every tool call once the run has
#                                 lasted minutes_per_run, except the command that
#                                 declares the stop (skills/fix-issue/declare-stop.sh of the plugin)
#
# The limit comes from run_bounds of the repository profile, .claude/agent-profile.json
# (AGENT_PROFILE overrides it, for tests).
# The start of a run is kept per session in .claude/logs/runs/<session_id>.start, which git
# ignores. Nothing here reads the status line.
#
# A missing tool or an unreadable bounds file refuses the tool call (exit 2, message on
# stderr) rather than letting the bound stop acting silently.

set -uo pipefail

ROOT="${CLAUDE_PROJECT_DIR:-$(pwd)}"
BOUNDS="${AGENT_PROFILE:-$ROOT/.claude/agent-profile.json}"
STATE="$ROOT/.claude/logs/runs"
PLUGIN="${CLAUDE_PLUGIN_ROOT:-$(cd "$(dirname "$(realpath "$0")")/.." && pwd)}"
STOP_SCRIPT="$PLUGIN/skills/fix-issue/declare-stop.sh"

fail() { echo "run-bounds: $1" >&2; exit 2; }

command -v jq >/dev/null 2>&1 || fail "jq is required to check the run bounds; install it or stop the run"

input="$(cat)"
session="$(jq -r '.session_id // empty' <<<"$input" 2>/dev/null)" || fail "hook input is not JSON"
[ -n "$session" ] || fail "hook input has no session_id"
case "$session" in *[!A-Za-z0-9._-]*) fail "unexpected session_id: $session" ;; esac
start_file="$STATE/$session.start"

note_start() {
  mkdir -p "$STATE" || fail "cannot create $STATE"
  [ -s "$start_file" ] || date +%s > "$start_file" || fail "cannot write $start_file"
}

case "${1:-}" in
  session-start)
    # A resumed or compacted session keeps the start it already has; a new one gets now.
    note_start
    exit 0
    ;;
  pre-tool-use)
    limit="$(jq -er '.run_bounds.minutes_per_run | select(type == "number" and . > 0)' "$BOUNDS" 2>/dev/null)" \
      || fail "cannot read a positive minutes_per_run from $BOUNDS"
    # A session whose SessionStart hook did not run is bounded from its first tool call.
    note_start
    started="$(cat "$start_file")"
    case "$started" in ''|*[!0-9]*) fail "unreadable start in $start_file" ;; esac
    now="$(date +%s)"
    elapsed=$(( (now - started) / 60 ))
    if awk -v e="$elapsed" -v l="$limit" 'BEGIN { exit !(e < l) }'; then
      exit 0
    fi

    # Past the bound, only the command that declares the stop runs: a single invocation
    # of the script, with no shell control characters that could chain another command.
    tool="$(jq -r '.tool_name // empty' <<<"$input")"
    cmd="$(jq -r '.tool_input.command // empty' <<<"$input")"
    # The script's path is the plugin's, quoted or not, alone or after "bash".
    rest="${cmd#bash }"; rest="${rest#\"$STOP_SCRIPT\"}"; [ "$rest" = "${cmd#bash }" ] && rest="${rest#"$STOP_SCRIPT"}"
    if [ "$tool" = "Bash" ] && [ "$rest" != "${cmd#bash }" ] && [[ "$rest" == [[:space:]]* ]] \
       && [[ "$cmd" != *[\;\&\|\`\<\>$'\n']* ]] && [[ "$cmd" != *'$('* ]]; then
      exit 0
    fi

    reason="Run bound reached: duration. This run has lasted $elapsed minutes; the limit is $limit minutes (minutes_per_run in the repository profile). Every tool call is now refused except one: declare the stop on the issue with $STOP_SCRIPT <issue> duration \"$elapsed min\" \"$limit min\" \"<what was done: branch, commits, pull request, last step reached>\". Then report the same in the conversation and stop."
    jq -n --arg reason "$reason" --arg msg "Run bound reached: duration $elapsed min, limit $limit min. Tool calls are refused; the run declares its stop and stops." '{
      systemMessage: $msg,
      hookSpecificOutput: {
        hookEventName: "PreToolUse",
        permissionDecision: "deny",
        permissionDecisionReason: $reason
      }
    }'
    exit 0
    ;;
  *)
    fail "usage: run-bounds.sh session-start|pre-tool-use"
    ;;
esac
