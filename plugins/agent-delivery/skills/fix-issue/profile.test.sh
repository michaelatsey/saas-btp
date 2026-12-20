#!/usr/bin/env bash
# Tests plugins/agent-delivery/skills/fix-issue/profile.sh (issue #460): the repository profile the agent tooling
# reads, checked before step 1 of /fix-issue. Every profile lives under mktemp -d, except the
# repository's own, which must pass.
#
#   bash plugins/agent-delivery/skills/fix-issue/profile.test.sh   # from the repository root
set -u
HERE="$(cd "$(dirname "$(realpath "$0")")" && pwd)"
P="$HERE/profile.sh"
ROOT="$(git -C "$HERE" rev-parse --show-toplevel)"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }
run() { local rc=0; AGENT_PROFILE="$W/p.json" bash "$P" "$@" > "$W/out" 2> "$W/err" || rc=$?; echo "$rc"; }

cat > "$W/valid.json" <<'EOF'
{
  "schema": "agent-profile/1",
  "$comment": "test",
  "repository": "atseandco/cloud-platform",
  "logins": { "agent": "atseandco-dev-agents[bot]", "maintainer": "michaelatsey" },
  "decisions_index": "docs/decisions/index.md",
  "issues": { "convention": "docs/issues-convention.md", "classification": "native-types", "labels": [] },
  "protected_paths": [
    { "class": 9, "patterns": ["**"] },
    { "class": 6, "patterns": [".claude/**", ".github/**"], "$comment": "kept" }
  ],
  "verification": [
    { "paths": ["**/*.tf"], "commands": ["tofu fmt -check -recursive", "tofu init -backend=false", "tofu validate"] },
    { "paths": ["apps/api/**"], "instructions": "apps/api/CLAUDE.md" }
  ],
  "run_bounds": { "attempts_per_issue": 3, "main_moved_free_stops_per_issue": 2, "minutes_per_run": 180, "minutes_per_codex_review": 15 }
}
EOF
variant() { jq "$1" "$W/valid.json" > "$W/p.json"; }

# 1. a valid profile
cp "$W/valid.json" "$W/p.json"
expect "check: valid" 0 "$(run check)"
ok "check: says valid" 'grep -qF "profile: valid" "$W/out"'
# 2. the repository's own profile is valid
rc=0; AGENT_PROFILE="$ROOT/.claude/agent-profile.json" bash "$P" check >/dev/null 2>&1 || rc=$?
expect "check: this repository's profile" 0 "$rc"
rc=0; ( cd "$ROOT" && env -u AGENT_PROFILE bash "$P" check ) >/dev/null 2>&1 || rc=$?
expect "check: found at the work tree's root by default" 0 "$rc"
# 3. each invalid case stops with 3 and names the key
bad() { # name jq-filter key-named
  variant "$2"; local rc; rc="$(run check)"
  if [ "$rc" = 3 ] && grep -qF -- "$3" "$W/err"; then echo "PASS invalid: $1"; pass=$((pass+1))
  else echo "FAIL invalid: $1 (exit $rc, $(head -c 200 "$W/err"))"; fail=$((fail+1)); fi
}
bad "unknown key"            '.extra = 1'                                  'extra'
bad "missing key"            'del(.decisions_index)'                       'decisions_index'
bad "schema version"         '.schema = "agent-profile/2"'                 'schema'
bad "repository shape"       '.repository = "cloud-platform"'              'repository'
bad "empty agent login"      '.logins.agent = ""'                          'logins.agent'
bad "unknown logins key"     '.logins.owner = "x"'                         'logins.owner'
bad "absolute path"          '.decisions_index = "/etc/passwd"'            'decisions_index'
bad "path escaping the root" '.issues.convention = "../x.md"'              'issues.convention'
bad "classification"         '.issues.classification = "tags"'             'issues.classification'
bad "labels not strings"     '.issues.labels = [1]'                        'issues.labels'
bad "class out of range"     '.protected_paths[0].class = 10'              'protected_paths[0].class'
bad "no protected pattern"   '.protected_paths = []'                       'protected_paths'
bad "empty pattern list"     '.protected_paths[1].patterns = []'           'protected_paths[1].patterns'
bad "verification empty"     '.verification = []'                          'verification'
bad "rule with both"         '.verification[1].commands = ["x"]'           'verification[1]'
bad "rule with neither"      '.verification[0] |= del(.commands)'          'verification[0]'
bad "rule without paths"     '.verification[0].paths = []'                 'verification[0].paths'
bad "bound negative"         '.run_bounds.minutes_per_run = -1'            'run_bounds.minutes_per_run'
bad "bound not integer"      '.run_bounds.attempts_per_issue = 2.5'        'run_bounds.attempts_per_issue'
bad "bound missing"          '.run_bounds |= del(.minutes_per_codex_review)' 'run_bounds.minutes_per_codex_review'
printf 'not json' > "$W/p.json"
expect "check: not JSON" 3 "$(run check)"
rm -f "$W/p.json"
expect "check: no profile" 3 "$(run check)"
ok "check: no profile, says where" 'grep -qF "$W/p.json" "$W/err"'
# 4. get: a value, raw for a string, JSON otherwise; a refused read of an invalid profile
cp "$W/valid.json" "$W/p.json"
expect "get repository" 0 "$(run get repository)"
ok "get repository: raw" '[ "$(cat "$W/out")" = "atseandco/cloud-platform" ]'
run get run_bounds.attempts_per_issue >/dev/null
ok "get a bound" '[ "$(cat "$W/out")" = 3 ]'
run get logins.agent >/dev/null
ok "get the agent login" '[ "$(cat "$W/out")" = "atseandco-dev-agents[bot]" ]'
expect "get an unknown key" 3 "$(run get nothing.here)"
variant '.extra = 1'
expect "get from an invalid profile" 3 "$(run get repository)"
# 5. patterns: one "class pattern" per line, in the profile's order
cp "$W/valid.json" "$W/p.json"
run patterns >/dev/null
ok "patterns" '[ "$(cat "$W/out")" = "$(printf "9 **\n6 .claude/**\n6 .github/**")" ]'
# 6. verify: the rules a list of changed paths triggers, one JSON object per line
printf 'main.tf\nmodules/dns/records.tf\nREADME.md\n' > "$W/changed"
rc=0; AGENT_PROFILE="$W/p.json" bash "$P" verify < "$W/changed" > "$W/out" 2>&1 || rc=$?
expect "verify" 0 "$rc"
ok "verify: the tofu rule once" '[ "$(wc -l < "$W/out")" = 1 ] && [ "$(jq -r ".commands[0]" "$W/out")" = "tofu fmt -check -recursive" ]'
printf 'apps/api/src/A.cs\n' | AGENT_PROFILE="$W/p.json" bash "$P" verify > "$W/out" 2>&1
ok "verify: an instructions rule" '[ "$(jq -r .instructions "$W/out")" = "apps/api/CLAUDE.md" ]'
printf 'docs/x.md\n' | AGENT_PROFILE="$W/p.json" bash "$P" verify > "$W/out" 2>&1
ok "verify: no rule, nothing printed" '[ ! -s "$W/out" ]'
expect "unknown command" 2 "$(run frobnicate)"

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
