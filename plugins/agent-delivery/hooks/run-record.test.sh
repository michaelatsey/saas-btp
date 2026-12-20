#!/usr/bin/env bash
# Tests for the run records of issue #371: run-record.sh (status line snapshot, start on
# /fix-issue, close, outcome, publication, idempotence, recovery) and
# scripts/metrics/feature-report.sh. A stub `gh` stands in for GitHub: nothing is posted.
#
#   bash plugins/agent-delivery/hooks/run-record.test.sh      # from the repository root
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
PLUG="$(cd "$(dirname "$(realpath "$0")")/.." && pwd)"
RR="$PLUG/hooks/run-record.sh"
FR="$REPO/scripts/metrics/feature-report.sh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }

P="$W/dv2"; L="$W/runs"; G="$W/gh"; mkdir -p "$P" "$L" "$G/posts" "$W/bin"
printf '{"logins": {"agent": "bot", "maintainer": "maint"}, "run_bounds": {"attempts_per_issue": 2, "main_moved_free_stops_per_issue": 2, "minutes_per_run": 180, "minutes_per_codex_review": 15}}\n' > "$W/bounds.json"
echo '[]' > "$G/timeline.json"; echo '[]' > "$G/comments.json"
# The stub answers the calls run-record.sh and attempts.sh make, from files in $G.
cat > "$W/bin/gh" <<STUB
#!/usr/bin/env bash
args="\$*"
case "\$args" in
  *"repos/{owner}/{repo} --jq .full_name"*) echo o/r ;;
  *"--paginate --slurp repos/o/r/issues/"*"/timeline"*)
     [ -e "$G/fail-timeline" ] && { echo "stub gh: timeline refused" >&2; exit 1; }
     printf '['; cat "$G/timeline.json"; printf ']' ;;
  *"--paginate --slurp repos/o/r/issues/"*"/comments"*) printf '['; cat "$G/comments.json"; printf ']' ;;
  *"repos/o/r/issues/"*"/comments -F body=@"*)
     [ -e "$G/fail-post" ] && exit 1
     f="\${args##*body=@}"; n=\$(ls "$G/posts" | wc -l); cp "\$f" "$G/posts/\$n.md"
     jq --rawfile b "\$f" '. + [{body: \$b, created_at: "2000-01-01T00:00:00Z"}]' "$G/comments.json" > "$G/c.tmp" && mv "$G/c.tmp" "$G/comments.json"
     echo '{"html_url":"https://example.invalid/c"}' ;;
  *) echo "stub gh: unexpected \$args" >&2; exit 1 ;;
esac
STUB
chmod +x "$W/bin/gh"
rr() { CLAUDE_PROJECT_DIR="$P" RUN_LOG_DIR="$L" AGENT_PROFILE="$W/bounds.json" PATH="$W/bin:$PATH" bash "$RR" "$@"; }
runfile() { ls "$L"/run-*.json 2>/dev/null | grep -v published | head -1; }

# 1. The status line writes the session's cost snapshot and prints a line
out="$(rr statusline <<<'{"session_id":"s1","model":{"display_name":"Opus"},"cost":{"total_cost_usd":0.5,"total_duration_ms":120000}}')"; expect "statusline" 0 $?
ok "statusline: snapshot written" '[ "$(jq -r .cost_usd "$L/s1.cost.json")" = 0.5 ]'
ok "statusline: prints a line" '[ "$out" = "Opus · est. \$0.5 · 2 min" ]'
# 2. Another command starts no run
rr expansion <<<'{"session_id":"s1","command_name":"deliver-bp","command_args":"BP-002"}'; expect "other command" 0 $?
ok "other command: no run" '[ -z "$(runfile)" ]'
# 3. /fix-issue 270 starts a run: cost baseline from the snapshot, attempts counted
rr expansion <<<'{"session_id":"s1","command_name":"fix-issue","command_args":"270"}'; expect "fix-issue starts a run" 0 $?
f="$(runfile)"
ok "run: open, issue 270, workspace dv2" '[ "$(jq -r "[.status,.issue,.workspace]|join(\" \")" "$f")" = "open 270 dv2" ]'
ok "run: cost baseline is the snapshot" '[ "$(jq -r ".cost_baseline + \" \" + (.cost_start_usd|tostring)" "$f")" = "snapshot 0.5" ]'
ok "run: attempts before and limit" '[ "$(jq -r "[.attempts_before,.attempt_limit]|join(\" \")" "$f")" = "0 2" ]'
start="$(jq -r .started_at "$f")"; se="$(jq -r .started_epoch "$f")"
# 4. Codex calls inside the run's window, one outside; a pull request opened during the run
printf '{"at_epoch":%s,"step":"plan","cycle":1,"exit":0,"tokens":1200}\n{"at_epoch":%s,"step":"plan","cycle":2,"exit":0,"tokens":800}\n{"at_epoch":%s,"step":"diff","cycle":1,"exit":8,"tokens":null}\n{"at_epoch":1,"step":"plan","cycle":9,"exit":0,"tokens":99999}\n' "$se" "$se" "$se" > "$L/codex-calls.jsonl"
printf '{"at_epoch":%s,"waited_s":600,"held_s":250,"exit":0,"command":"dotnet"}\n{"at_epoch":%s,"waited_s":30,"held_s":60,"exit":1,"command":"dotnet"}\n{"at_epoch":1,"waited_s":9999,"held_s":9999,"exit":0,"command":"docker"}\n' "$se" "$se" > "$L/docker-lock.jsonl"
jq -n --arg t "$start" '[{event:"cross-referenced", source:{issue:{number:375, state:"open", created_at:$t, body:"Closes #270", repository:{full_name:"o/r"}, pull_request:{merged_at:null}}}}]' > "$G/timeline.json"
rr statusline <<<'{"session_id":"s1","model":{"display_name":"Opus"},"cost":{"total_cost_usd":1.92,"total_duration_ms":2520000}}' >/dev/null
# 5. SessionEnd closes the run and publishes it
rr session-end <<<'{"session_id":"s1","hook_event_name":"SessionEnd","reason":"prompt_input_exit"}'; expect "session-end" 0 $?
ok "published: one comment" '[ "$(ls "$G/posts" | wc -l)" = 1 ]'
ok "published: first line" 'head -1 "$G/posts/0.md" | grep -qE "^Run record: pr-opened #375 on #270, [0-9]+ min, run s1-[0-9]+$"'
j="$W/rec.json"; sed -n '/^```json$/,/^```$/p' "$G/posts/0.md" | sed '1d;$d' > "$j"
ok "record: schema and outcome" '[ "$(jq -r "[.schema,.outcome,.pull_request,.end_source]|join(\" \")" "$j")" = "run-record/1 pr-opened 375 session-end" ]'
ok "record: cost is the run's share" '[ "$(jq -r "[.claude_cost.estimated_usd,.claude_cost.status]|join(\" \")" "$j")" = "1.42 estimated" ]'
ok "record: review cycles per step" '[ "$(jq -c .review_cycles "$j")" = "{\"diff\":1,\"plan\":2}" ]'
ok "record: Codex calls in the window only" '[ "$(jq -r "[(.codex.calls|length),.codex.total_tokens]|join(\" \")" "$j")" = "3 2000" ]'
ok "record: Docker workloads in the window only (#494)" '[ "$(jq -c .docker "$j")" = "{\"status\":\"measured\",\"workloads\":2,\"waited_seconds\":630,\"held_seconds\":310}" ]'
ok "published: local record kept as published" '[ -z "$(runfile)" ] && ls "$L"/run-*.published.json >/dev/null 2>&1'
# 6. Idempotent: the same record is not posted twice
cp "$(ls "$L"/run-*.published.json | head -1)" "$W/again.json"
jq '. + {status:"closed", started_epoch:0, cost_baseline:"snapshot"}' "$W/again.json" > "$L/run-again.json"
rr publish; expect "publish again" 0 $?
ok "idempotent: still one comment" '[ "$(ls "$G/posts" | wc -l)" = 1 ]'
rm -f "$L"/run-*.json
# 7. A failed post leaves the record pending, retried at the next session start
echo '[]' > "$G/timeline.json"; echo '[]' > "$G/comments.json"; rm -f "$L/codex-calls.jsonl" "$L/docker-lock.jsonl"
rr expansion <<<'{"session_id":"s2","command_name":"fix-issue","command_args":"271"}'
touch "$G/fail-post"
rr session-end <<<'{"session_id":"s2","reason":"other"}' 2>"$W/7.err"; expect "session-end with a failed post" 0 $?
ok "failed post: record pending" '[ "$(jq -r .status "$(runfile)")" = closed ]'
ok "no Docker log: not read, never zero (#494)" '[ "$(jq -c .docker "$(runfile)")" = "{\"status\":\"not-read\",\"workloads\":null,\"waited_seconds\":null,\"held_seconds\":null}" ]'
ok "failed post: said so" 'grep -qF "not published; they stay pending" "$W/7.err"'
ok "failed post: cost not read is not zero" '[ "$(jq -r ".claude_cost.status + \" \" + (.claude_cost.estimated_usd|tostring)" "$(runfile)")" = "not-read null" ]'
rm -f "$G/fail-post"
rr session-start <<<'{"session_id":"s3","source":"startup"}'; expect "session-start retries" 0 $?
ok "retried: posted, outcome interrupted" 'head -1 "$G/posts/1.md" | grep -qE "^Run record: interrupted on #271"'
# 8. A run left open by a session that ended without SessionEnd is recovered
echo '[]' > "$G/comments.json"
rr expansion <<<'{"session_id":"s4","command_name":"fix-issue","command_args":"272"}'
f="$(runfile)"; s4="$(jq -r .started_epoch "$f")"; s4iso="$(jq -r .started_at "$f")"
jq -n --argjson at "$((s4 + 600))" '{cost_usd: 0.3, measured_epoch: $at}' > "$L/s4.cost.json"
jq -n --arg t "$s4iso" '[{body: "Run stopped: duration\n\n- Value: 181 min", created_at: $t}]' > "$G/comments.json"
rr session-start <<<'{"session_id":"s5","source":"startup"}'; expect "recovery" 0 $?
ok "recovered: stopped with its reason" 'head -1 "$G/posts/2.md" | grep -qE "^Run record: stopped \(duration\) on #272, 10 min"'
sed -n '/^```json$/,/^```$/p' "$G/posts/2.md" | sed '1d;$d' > "$j"
ok "recovered: end source and assumed-zero baseline" '[ "$(jq -r "[.end_source,.claude_cost.baseline,.claude_cost.estimated_usd]|join(\" \")" "$j")" = "recovered assumed-zero 0.3" ]'
# 9. A cost snapshot older than the run's start is stale, not a zero
echo '[]' > "$G/comments.json"
rr expansion <<<'{"session_id":"s6","command_name":"fix-issue","command_args":"273"}'
jq -n '{cost_usd: 0.9, measured_epoch: 1}' > "$L/s6.cost.json"
rr session-end <<<'{"session_id":"s6","reason":"other"}'
sed -n '/^```json$/,/^```$/p' "$G/posts/3.md" | sed '1d;$d' > "$j"
ok "stale cost" '[ "$(jq -r ".claude_cost.status + \" \" + (.claude_cost.estimated_usd|tostring)" "$j")" = "stale null" ]'
# 10. An issue whose timeline is larger than one command-line argument may be (128 KiB on
#     Linux) is published: the timeline never reaches jq as an argument
echo '[]' > "$G/comments.json"
rr expansion <<<'{"session_id":"s7","command_name":"fix-issue","command_args":"274"}'
s7iso="$(jq -r .started_at "$(runfile)")"
head -c 200000 /dev/zero | tr '\0' x > "$W/pad.txt"
jq -n --arg t "$s7iso" --rawfile pad "$W/pad.txt" '[{event:"commented", body:$pad}, {event:"cross-referenced", source:{issue:{number:380, state:"open", created_at:$t, body:"Closes #274", repository:{full_name:"o/r"}, pull_request:{merged_at:null}}}}]' > "$G/timeline.json"
ok "long timeline: larger than 128 KiB" '[ "$(wc -c < "$G/timeline.json")" -gt 131072 ]'
rr session-end <<<'{"session_id":"s7","reason":"other"}' 2>"$W/10.err"; expect "long timeline: session-end" 0 $?
ok "long timeline: published with its pull request" 'head -1 "$G/posts/4.md" 2>/dev/null | grep -qE "^Run record: pr-opened #380 on #274, [0-9]+ min"'
ok "long timeline: nothing pending" '[ -z "$(runfile)" ]'
echo '[]' > "$G/timeline.json"
# 11. A count attempts.sh cannot make is recorded as null, and its error is kept in the log
touch "$G/fail-timeline"
rr expansion <<<'{"session_id":"s8","command_name":"fix-issue","command_args":"275"}'; expect "attempts unavailable" 0 $?
ok "attempts unavailable: recorded as null" '[ "$(jq -r .attempts_before "$(runfile)")" = null ]'
ok "attempts unavailable: the error is logged" 'grep -qF "stub gh: timeline refused" "$L/errors.log" 2>/dev/null'
ok "attempts unavailable: the log names the issue" 'grep -qE "attempts.sh gave no count for #275" "$L/errors.log" 2>/dev/null'
rm -f "$G/fail-timeline"
ok "attempts unavailable: the limit falls back to the bounds file" '[ "$(jq -r .attempt_limit "$(ls "$L"/run-s8-*.json | head -1)")" = 2 ]'
# 12. A grant by the maintainer raises the recorded limit; one by an agent's account does not (#388)
jq -n '[{body:"Run attempts granted: 1", author_association:"OWNER", user:{login:"maint"}}, {body:"Run attempts granted: 5", author_association:"COLLABORATOR", user:{login:"bot"}}]' > "$G/comments.json"
rr expansion <<<'{"session_id":"s9","command_name":"fix-issue","command_args":"276"}'; expect "granted: run starts" 0 $?
ok "granted: the recorded limit is the granted one" '[ "$(jq -r .attempt_limit "$(ls "$L"/run-s9-*.json | head -1)")" = 3 ]'
echo '[]' > "$G/comments.json"

# feature-report.sh from saved JSON
D="$W/feature"; mkdir -p "$D"
echo '[{"number":270},{"number":272}]' > "$D/sub_issues.json"
jq -n --rawfile a "$G/posts/0.md" '[{body:$a},{body:"Maintainer time: 20 min, decision"},{body:"Maintainer time: 15 min, review"},{body:"Note: Maintainer time: 99 min, review"}]' > "$D/comments-270.json"
jq -n --rawfile a "$G/posts/2.md" '[{body:$a},{body:"Maintainer time: 10 min, merge"},{body:"Maintainer time: 5 min, nap"}]' > "$D/comments-272.json"
jq -n '[{body:"Maintainer time: 30 min, acceptance"},{body:"Maintainer time: 12 min, relay"}]' > "$D/comments-305.json"
bash "$FR" --from "$D" 305 --json > "$W/fr.json"; expect "feature-report" 0 $?
ok "report: runs and outcomes" '[ "$(jq -c "[.runs.count,.runs.by_outcome]" "$W/fr.json")" = "[2,{\"pr-opened\":1,\"stopped\":1}]" ]'
ok "report: cost over the runs that carry it" '[ "$(jq -r "[.runs.estimated_cost_usd,.runs.runs_with_cost]|join(\" \")" "$W/fr.json")" = "1.72 2" ]'
ok "report: governance and operations" '[ "$(jq -c "[.maintainer_minutes.governance.total,.maintainer_minutes.operations.total,.maintainer_minutes.total]" "$W/fr.json")" = "[50,37,87]" ]'
ok "report: unknown kind and quoted lines ignored" '[ "$(jq -r .maintainer_minutes.operations.review "$W/fr.json")" = 15 ]'
bash "$FR" --from "$D" 305 > "$W/fr.txt"; expect "feature-report text" 0 $?
ok "report text: maintainer line" 'grep -qF "Maintainer time: 87 min; governance 50 (decision 20, acceptance 30); operations 37" "$W/fr.txt"'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
