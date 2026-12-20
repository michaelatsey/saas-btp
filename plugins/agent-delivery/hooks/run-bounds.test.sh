#!/usr/bin/env bash
# Tests for the run bounds of issue #370: the duration hook (run-bounds.sh), the attempts
# count (attempts.sh, from saved JSON) and the argument checks of declare-stop.sh. Every
# fixture is built at runtime in a temporary directory; nothing reaches GitHub.
#
#   bash plugins/agent-delivery/hooks/run-bounds.test.sh      # from the repository root
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
PLUG="$(cd "$(dirname "$(realpath "$0")")/.." && pwd)"
H="$PLUG/hooks/run-bounds.sh"
A="$PLUG/skills/fix-issue/attempts.sh"
D="$PLUG/skills/fix-issue/declare-stop.sh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }

P="$W/project"; mkdir -p "$P"
printf '{"logins": {"agent": "bot", "maintainer": "maint"}, "run_bounds": {"attempts_per_issue": 2, "main_moved_free_stops_per_issue": 2, "minutes_per_run": 180, "minutes_per_codex_review": 15}}\n' > "$W/bounds.json"
hook() { # mode json [bounds]
  CLAUDE_PROJECT_DIR="$P" CLAUDE_PLUGIN_ROOT="$PLUG" AGENT_PROFILE="${3:-$W/bounds.json}" bash "$H" "$1" <<<"$2"
}
tool() { printf '{"session_id":"%s","hook_event_name":"PreToolUse","tool_name":"%s","tool_input":{"command":%s}}' "$1" "$2" "$(jq -Rn --arg c "$3" '$c')"; }

# 1. SessionStart notes the start of the run
hook session-start '{"session_id":"s1","hook_event_name":"SessionStart","source":"startup"}' >"$W/1.out"; expect "session-start" 0 $?
ok "start noted" '[ -s "$P/.claude/logs/runs/s1.start" ]'
ok "session-start prints nothing into the context" '[ ! -s "$W/1.out" ]'
# 2. A resumed session keeps its start
echo 1000 > "$P/.claude/logs/runs/s1.start"
hook session-start '{"session_id":"s1","hook_event_name":"SessionStart","source":"resume"}' >/dev/null
ok "resume keeps the start" '[ "$(cat "$P/.claude/logs/runs/s1.start")" = 1000 ]'
# 3. Within the bound: the tool call goes on, with no output
date +%s > "$P/.claude/logs/runs/s2.start"
hook pre-tool-use "$(tool s2 Bash 'dotnet test')" >"$W/3.out"; expect "within the bound" 0 $?
ok "within the bound: no decision" '[ ! -s "$W/3.out" ]'
# 4. Past the bound: refused, with the bound, its value and its limit, for Claude and the user
echo $(( $(date +%s) - 181*60 )) > "$P/.claude/logs/runs/s3.start"
hook pre-tool-use "$(tool s3 Bash 'dotnet test')" >"$W/4.out"; expect "past the bound" 0 $?
ok "past the bound: deny" '[ "$(jq -r .hookSpecificOutput.permissionDecision "$W/4.out")" = deny ]'
ok "past the bound: reason names the bound, value and limit" 'jq -r .hookSpecificOutput.permissionDecisionReason "$W/4.out" | grep -qE "^Run bound reached: duration\. This run has lasted 181 minutes; the limit is 180 minutes"'
ok "past the bound: the user sees it" 'jq -r .systemMessage "$W/4.out" | grep -qF "duration 181 min, limit 180 min"'
# 5. Past the bound, any tool is refused, not only Bash
hook pre-tool-use '{"session_id":"s3","hook_event_name":"PreToolUse","tool_name":"Edit","tool_input":{"file_path":"x"}}' >"$W/5.out"
ok "past the bound: Edit refused" '[ "$(jq -r .hookSpecificOutput.permissionDecision "$W/5.out")" = deny ]'
# 6. Past the bound, the declared stop still runs
hook pre-tool-use "$(tool s3 Bash "$D 270 duration \"181 min\" \"180 min\" \"branch feat/x, step 6\"")" >"$W/6.out"; expect "declare-stop allowed" 0 $?
ok "declare-stop allowed: no decision (plain path)" '[ ! -s "$W/6.out" ]'
hook pre-tool-use "$(tool s3 Bash "bash \"$D\" 270 duration a b c")" >"$W/6.out"; expect "declare-stop allowed, quoted after bash" 0 $?
ok "declare-stop allowed: no decision" '[ ! -s "$W/6.out" ]'
# 7. ...but not chained with another command
for c in "$D 270 duration a b c; git push" \
         "$D 270 duration a b c && git push" \
         "$D 270 duration a b \"\$(git push)\"" \
         "echo $D 270 duration a b c" \
         "/tmp/skills/fix-issue/declare-stop.sh 270 duration a b c"; do
  hook pre-tool-use "$(tool s3 Bash "$c")" >"$W/7.out"
  ok "refused: $c" '[ "$(jq -r .hookSpecificOutput.permissionDecision "$W/7.out")" = deny ]'
done
# 8. No start recorded (SessionStart did not run): bounded from the first tool call
hook pre-tool-use "$(tool s4 Bash 'ls')" >/dev/null; expect "no start recorded" 0 $?
ok "start noted at the first tool call" '[ -s "$P/.claude/logs/runs/s4.start" ]'
# 9. Unreadable bounds: the tool call is refused, loudly
hook pre-tool-use "$(tool s2 Bash 'ls')" "$W/missing.json" 2>"$W/9.err"; expect "unreadable bounds" 2 $?
ok "unreadable bounds: message" 'grep -qF "cannot read a positive minutes_per_run" "$W/9.err"'
# 10. A session id that is not a plain name is refused
hook pre-tool-use "$(tool '../x' Bash 'ls')" 2>/dev/null; expect "unsafe session id" 2 $?

# Attempts, from saved JSON
pr() { # number state merged_at body
  jq -n --argjson n "$1" --arg s "$2" --arg m "$3" --arg b "$4" \
    '{event:"cross-referenced", source:{issue:{number:$n, state:$s, body:$b, repository:{full_name:"o/r"},
      pull_request:{merged_at:(if $m == "" then null else $m end)}}}}'
}
# body [author_association]: the login is the profile's maintainer for OWNER, its agent for
# COLLABORATOR, someone else otherwise; the tooling trusts the login, not the association (#460)
cm() { jq -n --arg b "$1" --arg a "${2:-NONE}" \
  '{body:$b, author_association:$a, user:{login:(if $a == "OWNER" then "maint" elif $a == "COLLABORATOR" then "bot" else "someone" end)}}'; }
cmu() { jq -n --arg b "$1" --arg l "$2" --arg a "$3" '{body:$b, user:{login:$l}, author_association:$a}'; }   # body login association
attempts() { AGENT_PROFILE="$W/bounds.json" ATTEMPTS_REPO=o/r bash "$A" --from "$W/t.json" "$W/c.json" 270; }
# 11. No earlier attempt
echo '[]' > "$W/t.json"; echo '[]' > "$W/c.json"
attempts >"$W/11.out"; expect "no attempt" 0 $?
ok "no attempt: reported" 'grep -qF "attempts: 0 on #270" "$W/11.out"'
# 12. One closed PR that closes the issue, one merged, one that only mentions it: 1 attempt
jq -s . <(pr 401 closed "" $'Fix it.\n\nCloses #270') <(pr 402 closed "2026-12-01T00:00:00Z" "Closes #270") <(pr 403 closed "" "Refs #270") > "$W/t.json"
attempts >"$W/12.out"; expect "one attempt" 0 $?
ok "one attempt: only #401 counted" 'grep -qF "pull requests closed without merge: 1 (#401)" "$W/12.out"'
# 13. Plus a declared stop on duration: 2 attempts, the bound is reached
jq -s . <(cm $'Run stopped: duration\n\n- Value: 181 min\n- Limit: 180 min') <(cm "Run stopped: attempts") <(cm "Looks good, Run stopped: review") > "$W/c.json"
attempts >"$W/13.out"; expect "bound reached" 9 $?
ok "bound reached: one declared stop counted" 'grep -qF "declared stops: 1" "$W/13.out"'
ok "bound reached: the limit is read from the bounds file" 'grep -qF "limit 2 (attempts_per_issue" "$W/13.out"'
# 14. A PR of another repository is not counted
jq -s . <(jq -n '{event:"cross-referenced", source:{issue:{number:9, state:"closed", body:"Closes #270", repository:{full_name:"x/y"}, pull_request:{merged_at:null}}}}') > "$W/t.json"
echo '[]' > "$W/c.json"
attempts >"$W/14.out"; expect "other repository" 0 $?
ok "other repository: not counted" 'grep -qF "attempts: 0 on #270" "$W/14.out"'
# 15. Unreadable bounds: refused
AGENT_PROFILE="$W/missing.json" ATTEMPTS_REPO=o/r bash "$A" --from "$W/t.json" "$W/c.json" 270 2>/dev/null; expect "attempts without bounds" 2 $?
# 16-19. Grants by the maintainer (issue #388): a comment whose first line is
# "Run attempts granted: <n>" by the repository's owner raises the limit by n
echo '[]' > "$W/t.json"
stop2() { cm "Run stopped: review" COLLABORATOR; cm $'Run stopped: decision\n\n- Value: -' COLLABORATOR; }
# 16. Two stops reach the limit of 2; one grant of 1 by the owner lifts it to 3
jq -s . <(stop2) <(cm "Run attempts granted: 1" OWNER) > "$W/c.json"
attempts >"$W/16.out"; expect "granted: bound lifted" 0 $?
ok "granted: limit 3, base and grant named" 'grep -qF "limit 3 (attempts_per_issue 2 in the repository profile, granted by the maintainer: 1)" "$W/16.out"'
ok "granted: the grant is not a stop" 'grep -qF "declared stops: 2" "$W/16.out"'
# 17. Grants add up, and a CRLF line ending is accepted
jq -s . <(stop2) <(cm "Run attempts granted: 1" OWNER) <(cm $'Run attempts granted: 2\r\n\nFor F4 and F5.' OWNER) > "$W/c.json"
attempts >"$W/17.out"; expect "grants add up" 0 $?
ok "grants add up: limit 5" 'grep -qF "limit 5 (attempts_per_issue 2 in the repository profile, granted by the maintainer: 3)" "$W/17.out"'
# 18. The same comment by an agent session's account does not count, and is reported
jq -s . <(stop2) <(cm "Run attempts granted: 1" COLLABORATOR) > "$W/c.json"
attempts >"$W/18.out"; expect "grant by a collaborator" 9 $?
ok "grant by a collaborator: limit unchanged" 'grep -qF "limit 2 (attempts_per_issue 2 in the repository profile, granted by the maintainer: 0)" "$W/18.out"'
ok "grant by a collaborator: reported as ignored" 'grep -qF "ignored grants: 1" "$W/18.out"'
# 19. Malformed grants by the owner do not count either
jq -s . <(stop2) <(cm "Run attempts granted: 0" OWNER) <(cm "Run attempts granted: -1" OWNER) \
  <(cm "Run attempts granted: 1 more" OWNER) <(cm "Note: Run attempts granted: 1" OWNER) > "$W/c.json"
attempts >"$W/19.out"; expect "malformed grants" 9 $?
ok "malformed grants: limit unchanged" 'grep -qF "limit 2 (attempts_per_issue 2 in the repository profile, granted by the maintainer: 0)" "$W/19.out"'
ok "malformed grants: three reported as ignored" 'grep -qF "ignored grants: 3" "$W/19.out"'

# declare-stop.sh refuses bad arguments before anything is posted
bash "$D" 270 slow "1" "2" "x" 2>/dev/null; expect "declare-stop: unknown reason" 2 $?
bash "$D" abc duration "1" "2" "x" 2>/dev/null; expect "declare-stop: issue not a number" 2 $?
bash "$D" 270 duration "" "2" "x" 2>/dev/null; expect "declare-stop: empty value" 2 $?

# 20-23. issue #445: a stop because a reviewer could not run (review.sh exit 6 or 7) is
# declared with reason reviewer-unavailable and is not counted as an attempt; every other
# reason still is
jq -s . <(cm "Run stopped: reviewer-unavailable" COLLABORATOR) <(cm $'Run stopped: reviewer-unavailable\r\n\n- Value: -' COLLABORATOR) > "$W/c.json"
attempts >"$W/20.out"; expect "reviewer unavailable: not an attempt" 0 $?
ok "reviewer unavailable: no declared stop counted" 'grep -qF "declared stops: 0" "$W/20.out"'
jq -s . <(stop2) <(cm "Run stopped: reviewer-unavailable" COLLABORATOR) > "$W/c.json"
attempts >"$W/21.out"; expect "reviewer unavailable beside two counted stops" 9 $?
ok "reviewer unavailable beside two counted stops: two counted" 'grep -qF "declared stops: 2" "$W/21.out"'
# 22. declare-stop.sh accepts the reason and posts it on the first line (stub gh, nothing
# reaches GitHub)
mkdir -p "$W/bin"
cat > "$W/bin/gh" <<'STUB'
#!/usr/bin/env bash
for a in "$@"; do case "$a" in body=@*) cp "${a#body=@}" "$GH_BODY_COPY" ;; esac; done
echo "https://github.com/o/r/issues/270#issuecomment-1"
STUB
chmod +x "$W/bin/gh"
PATH="$W/bin:$PATH" GH_BODY_COPY="$W/22.body" bash "$D" 270 reviewer-unavailable - - "step 2, review.sh codex exit 6" >"$W/22.out" 2>&1
expect "declare-stop: reviewer-unavailable accepted" 0 $?
ok "declare-stop: reviewer-unavailable on the first line" '[ "$(head -1 "$W/22.body" 2>/dev/null)" = "Run stopped: reviewer-unavailable" ]'
# 23. a reason that only starts with it is still refused
bash "$D" 270 reviewer-unavailable-x - - "x" 2>/dev/null; expect "declare-stop: reviewer-unavailable-x refused" 2 $?

# 24-31. issue #465: a stop because the rebase onto origin/main stopped on a conflict, main
# having moved under the branch, is declared with reason main-moved. The first
# main_moved_free_stops_per_issue of them are not counted as attempts; every one beyond is.
mm() { cm $'Run stopped: main-moved\n\n- Value: -\n- Done: step 9, rebase conflict' COLLABORATOR; }
# 24. Two main-moved stops, the free count: none counted
jq -s . <(mm) <(mm) > "$W/c.json"
attempts >"$W/24.out"; expect "main moved twice: not an attempt" 0 $?
ok "main moved twice: no declared stop counted" 'grep -qF "declared stops: 0" "$W/24.out"'
ok "main moved twice: reported with the free count" 'grep -qF "main-moved stops: 2, not counted: 2 (main_moved_free_stops_per_issue 2 in the repository profile)" "$W/24.out"'
# 25. A third one is counted, so an issue cannot be relaunched without end on this reason
jq -s . <(mm) <(mm) <(mm) > "$W/c.json"
attempts >"$W/25.out"; expect "main moved three times: one attempt" 0 $?
ok "main moved three times: one counted" 'grep -qF "declared stops: 1" "$W/25.out"'
ok "main moved three times: two not counted" 'grep -qF "main-moved stops: 3, not counted: 2" "$W/25.out"'
# 26. Beside two counted stops, a free main-moved stop adds nothing, and the bound of 2 is
# still reached by the two counted ones
jq -s . <(stop2) <(mm) > "$W/c.json"
attempts >"$W/26.out"; expect "main moved beside two counted stops" 9 $?
ok "main moved beside two counted stops: two counted" 'grep -qF "declared stops: 2" "$W/26.out"'
# 27. With a free count of 0, every main-moved stop counts
printf '{"logins": {"agent": "bot", "maintainer": "maint"}, "run_bounds": {"attempts_per_issue": 2, "main_moved_free_stops_per_issue": 0, "minutes_per_run": 180, "minutes_per_codex_review": 15}}\n' > "$W/bounds0.json"
jq -s . <(mm) > "$W/c.json"
AGENT_PROFILE="$W/bounds0.json" ATTEMPTS_REPO=o/r bash "$A" --from "$W/t.json" "$W/c.json" 270 >"$W/27.out"; expect "free count 0" 0 $?
ok "free count 0: the stop is counted" 'grep -qF "declared stops: 1" "$W/27.out"'
# 28. A bounds file without the free count, or with a negative one, is refused
printf '{"logins": {"agent": "bot", "maintainer": "maint"}, "run_bounds": {"attempts_per_issue": 2, "minutes_per_run": 180, "minutes_per_codex_review": 15}}\n' > "$W/bounds-nofree.json"
AGENT_PROFILE="$W/bounds-nofree.json" ATTEMPTS_REPO=o/r bash "$A" --from "$W/t.json" "$W/c.json" 270 2>"$W/28.err" >/dev/null; expect "free count missing" 2 $?
ok "free count missing: message" 'grep -qF "cannot read a non-negative integer main_moved_free_stops_per_issue" "$W/28.err"'
printf '{"logins": {"agent": "bot", "maintainer": "maint"}, "run_bounds": {"attempts_per_issue": 2, "main_moved_free_stops_per_issue": -1, "minutes_per_run": 180, "minutes_per_codex_review": 15}}\n' > "$W/bounds-neg.json"
AGENT_PROFILE="$W/bounds-neg.json" ATTEMPTS_REPO=o/r bash "$A" --from "$W/t.json" "$W/c.json" 270 2>/dev/null >/dev/null; expect "free count negative" 2 $?
# 29. declare-stop.sh accepts main-moved and posts it on the first line
PATH="$W/bin:$PATH" GH_BODY_COPY="$W/29.body" bash "$D" 270 main-moved - - "step 9, rebase onto origin/main stopped on conflicts" >"$W/29.out" 2>&1
expect "declare-stop: main-moved accepted" 0 $?
ok "declare-stop: main-moved on the first line" '[ "$(head -1 "$W/29.body" 2>/dev/null)" = "Run stopped: main-moved" ]'
# 30. a reason that only starts with it is refused
bash "$D" 270 main-moved-x - - "x" 2>/dev/null; expect "declare-stop: main-moved-x refused" 2 $?
# 32. a grant is trusted by its author's login, the profile's maintainer, not by its association (#460)
jq -s . <(stop2) <(cmu "Run attempts granted: 1" maint MEMBER) > "$W/c.json"
attempts >"$W/32.out"; expect "grant by the maintainer as a member" 0 $?
ok "grant by the maintainer as a member: counted" 'grep -qF "limit 3 (attempts_per_issue 2 in the repository profile, granted by the maintainer: 1)" "$W/32.out"'
jq -s . <(stop2) <(cmu "Run attempts granted: 1" intruder OWNER) > "$W/c.json"
attempts >"$W/33.out"; expect "grant by another owner-associated login" 9 $?
ok "grant by another login: ignored" 'grep -qF "granted by the maintainer: 0); ignored grants: 1" "$W/33.out"'

# 31. the repository's bounds file holds the free count, as a non-negative integer
ok "repository bounds: main_moved_free_stops_per_issue set" 'jq -e ".run_bounds.main_moved_free_stops_per_issue | type == \"number\" and . >= 0 and . == floor" "$REPO/.claude/agent-profile.json" >/dev/null'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
