#!/usr/bin/env bash
# Tests for run-plan.sh (issue #398): reading back the latest plan an earlier attempt
# posted on an issue, and refusing to post a plan file that is malformed or holds a
# secret-shaped value or a path of the repository. Every fixture is built at runtime in a
# temporary directory; nothing reaches GitHub (latest --from, post --to).
# Fake secret values are assembled at runtime, so that this file passes the scan.
#
#   bash plugins/agent-delivery/skills/fix-issue/run-plan.test.sh      # from the repository root
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
S="$(cd "$(dirname "$(realpath "$0")")" && pwd)/run-plan.sh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }

# comment id body login author_association created_at
cm() { jq -n --argjson id "$1" --arg b "$2" --arg l "$3" --arg a "$4" --arg t "$5" \
  '{id:$id, body:$b, user:{login:$l}, author_association:$a, created_at:$t,
    html_url:("https://github.com/o/r/issues/363#issuecomment-" + ($id|tostring))}'; }
# The accounts whose plans are trusted come from the repository profile (#460)
jq -n '{logins: {agent: "bot", maintainer: "maint"}}' > "$W/profile.json"
latest() { AGENT_PROFILE="$W/profile.json" bash "$S" latest --from "$W/c.json" 363; }

# 1. No plan on the issue: 1, and it says so
jq -s . <(cm 1 "Run stopped: review" bot COLLABORATOR 2026-12-07T19:00:00Z) > "$W/c.json"
latest >"$W/1.out"; expect "latest: none" 1 $?
ok "latest: none said" 'grep -qF "run-plan: no Run plan comment on #363" "$W/1.out"'

# 2. A plan posted by the repository's owner is read back, with its comment named
jq -s . <(cm 2 $'Run plan: stop\n\n## Plan\nowner plan' maint OWNER 2026-12-07T20:00:00Z) > "$W/c.json"
latest >"$W/2.out"; expect "latest: owner" 0 $?
ok "latest: owner, comment named" 'head -1 "$W/2.out" | grep -qF "comment 2 by maint (OWNER) at 2026-12-07T20:00:00Z"'
ok "latest: owner, body printed" 'grep -qx "owner plan" "$W/2.out"'

# 3. A plan posted by the account the run authenticates as is read back
jq -s . <(cm 3 $'Run plan: continue\n\n## Plan\nbot plan' bot COLLABORATOR 2026-12-07T20:00:00Z) > "$W/c.json"
latest >"$W/3.out"; expect "latest: run account" 0 $?
ok "latest: run account, body printed" 'grep -qx "bot plan" "$W/3.out"'

# 4. A later plan posted by anyone else is ignored and reported; the earlier one is read
jq -s . <(cm 4 $'Run plan: stop\n\n## Plan\nbot plan' bot COLLABORATOR 2026-12-07T20:00:00Z) \
        <(cm 5 $'Run plan: continue\n\n## Plan\nforeign plan' someone NONE 2026-12-07T21:00:00Z) \
        <(cm 6 $'Run plan: continue\n\n## Plan\ncontributor plan' other CONTRIBUTOR 2026-12-07T22:00:00Z) > "$W/c.json"
latest >"$W/4.out"; expect "latest: others ignored" 0 $?
ok "latest: others ignored, earlier plan read" 'grep -qx "bot plan" "$W/4.out" && ! grep -q "foreign plan\|contributor plan" "$W/4.out"'
ok "latest: others ignored, reported" 'head -1 "$W/4.out" | grep -qF "ignored: 2"'

# 5. Of two accepted plans, the latest by creation time, whatever the order returned
jq -s . <(cm 8 $'Run plan: stop\n\n## Plan\nnewer' bot COLLABORATOR 2026-12-07T22:00:00Z) \
        <(cm 7 $'Run plan: stop\n\n## Plan\nolder' maint OWNER 2026-12-07T21:00:00Z) > "$W/c.json"
latest >"$W/5.out"; expect "latest: newest" 0 $?
ok "latest: newest read" 'grep -qx "newer" "$W/5.out" && ! grep -qx "older" "$W/5.out"'

# 6. A first line that is not exactly "Run plan: continue|stop" is not a plan; CRLF is
jq -s . <(cm 9 $'Run plan: maybe\n\nx' maint OWNER 2026-12-07T23:00:00Z) \
        <(cm 10 $'Note: Run plan: stop\n\ny' maint OWNER 2026-12-07T23:10:00Z) \
        <(cm 11 $'Run plan: stop\r\n\r\n## Plan\r\ncrlf plan' maint OWNER 2026-12-07T22:00:00Z) > "$W/c.json"
latest >"$W/6.out"; expect "latest: malformed first lines" 0 $?
ok "latest: CRLF plan read, malformed ones not" 'grep -q "crlf plan" "$W/6.out" && head -1 "$W/6.out" | grep -qF "comment 11"'
ok "latest: the malformed plan is reported as ignored" 'head -1 "$W/6.out" | grep -qF "ignored: 1"'

# 6b. trusted by login: the maintainer as a member is read; another owner-associated login is not
jq -s . <(cm 12 $'Run plan: stop\n\n## Plan\nmember plan' maint MEMBER 2026-12-08T10:00:00Z) \
        <(cm 13 $'Run plan: continue\n\n## Plan\nintruder plan' intruder OWNER 2026-12-08T11:00:00Z) > "$W/c.json"
latest >"$W/6b.out"; expect "latest: by login" 0 $?
ok "latest: the maintainer's plan read, the other login's ignored" 'grep -qx "member plan" "$W/6b.out" && head -1 "$W/6b.out" | grep -qF "ignored: 1"'

# 7. Usage: a non-numeric issue
AGENT_PROFILE="$W/profile.json" bash "$S" latest --from "$W/c.json" abc 2>/dev/null; expect "latest: issue not a number" 2 $?

# Post, to a file in place of GitHub
plan() { printf '## Plan\n%s\n\n## Obligations\nnone\n\n## Ledger\nnone\n' "$1" > "$W/plan.md"; }
post() { rm -f "$W/body.md"; bash "$S" post --to "$W/body.md" "$@"; }

# 8. A well-formed plan: the body is the first line, a blank line, then the file
plan "touch scripts/ci/x.sh"
post 363 stop "$W/plan.md" >"$W/8.out"; expect "post: well formed" 0 $?
ok "post: first line" '[ "$(head -1 "$W/body.md")" = "Run plan: stop" ]'
ok "post: then a blank line and the file" '[ "$(tail -n +3 "$W/body.md")" = "$(cat "$W/plan.md")" ]'

# 9. A secret-shaped value: 3, its value not printed, nothing written
tok="ghp_$(printf 'a%.0s' $(seq 36))"
plan "GH_TOKEN=$tok"
post 363 stop "$W/plan.md" >"$W/9.out" 2>&1; expect "post: secret" 3 $?
ok "post: secret, nothing written" '[ ! -e "$W/body.md" ]'
ok "post: secret, value not printed" '! grep -qF "$tok" "$W/9.out"'

# 10. A path of the repository: 9, nothing written
plan "edit $REPO/scripts/ci/x.sh"
post 363 continue "$W/plan.md" >/dev/null 2>&1; expect "post: repository path" 9 $?
ok "post: repository path, nothing written" '[ ! -e "$W/body.md" ]'

# 11. A file without the three sections: 2, nothing written
printf '## Plan\nonly a plan\n' > "$W/plan.md"
post 363 stop "$W/plan.md" 2>"$W/11.err"; expect "post: missing sections" 2 $?
ok "post: missing sections named" 'grep -qF "## Obligations" "$W/11.err" && grep -qF "## Ledger" "$W/11.err"'
ok "post: missing sections, nothing written" '[ ! -e "$W/body.md" ]'

# 12. Usage: a decision other than continue or stop, a non-numeric issue, a missing file
plan "x"
post 363 revise "$W/plan.md" 2>/dev/null; expect "post: decision revise" 2 $?
post abc stop "$W/plan.md" 2>/dev/null; expect "post: issue not a number" 2 $?
post 363 stop "$W/none.md" 2>/dev/null; expect "post: no such file" 2 $?
ok "post: usage errors, nothing written" '[ ! -e "$W/body.md" ]'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
