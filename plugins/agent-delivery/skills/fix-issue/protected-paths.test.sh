#!/usr/bin/env bash
# Tests for protected-paths.sh (issue #382): which changed paths are protected under
# ADR-ORG-009 §4, one path of each protected class, paths that only look protected, a diff
# with none, and the diff of a branch read from git. Every fixture is built at runtime in a
# temporary directory; nothing reaches GitHub.
#
#   bash plugins/agent-delivery/skills/fix-issue/protected-paths.test.sh      # from the repository root
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
S="$(cd "$(dirname "$(realpath "$0")")" && pwd)/protected-paths.sh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
# The table comes from the repository profile (issue #460); the git fixture of case 5 has none.
export AGENT_PROFILE="$REPO/.claude/agent-profile.json"
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }
# protected <path>: the path alone, read from standard input, is listed as protected
protected() { [ "$(printf '%s\n' "$1" | bash "$S" - 2>/dev/null)" = "$1" ]; }
# free <path>: the path alone is not listed, and the script still succeeds
free() { out="$(printf '%s\n' "$1" | bash "$S" - 2>/dev/null)" && [ -z "$out" ]; }

# 1. One path of each protected class (ADR-ORG-009 §3), and infra/**
ok "class 9: deploy workflow"            'protected .github/workflows/deploy-api-staging.yml'
ok "class 9: deliver workflow"           'protected .github/workflows/deliver-api-staging.yml'
ok "class 9: publish workflow"           'protected .github/workflows/publish-api-images.yml'
ok "class 9: infra/coolify"              'protected infra/coolify/identity/compose.yml'
ok "class 7: a decision"                 'protected .claude-context/context/decisions/ai-os/ADR-ORG-009-x.md'
ok "class 7: process.md"                 'protected docs/business-processes/BP-002-access-platform/process.md'
ok "class 7: acceptance.md"              'protected docs/business-processes/BP-002-access-platform/acceptance.md'
ok "class 7: contract.md"                'protected docs/business-processes/BP-002-access-platform/contract.md'
ok "class 7: docs/domain"                'protected docs/domain/person.md'
ok "class 6: .claude"                    'protected .claude/skills/fix-issue/SKILL.md'
ok "class 6: root CLAUDE.md"             'protected CLAUDE.md'
ok "class 6: nested CLAUDE.md"           'protected apps/api/CLAUDE.md'
ok "class 6: AGENTS.md"                  'protected AGENTS.md'
ok "class 6: .mcp.json"                  'protected .mcp.json'
ok "class 6: other .github path"         'protected .github/workflows/ci-api.yml'
ok "class 6: pull request template"      'protected .github/pull_request_template.md'
ok "class 5: SECURITY.md"                'protected SECURITY.md'
ok "class 4 under infra/: infra/**"      'protected infra/supabase/config.toml'
ok "infra/**: any other infra path"      'protected infra/docker/compose.yml'
ok "class 6: the plugin"                  'protected plugins/agent-delivery/skills/fix-issue/SKILL.md'
ok "class 6: the marketplace"             'protected .claude-plugin/marketplace.json'

# 2. Paths that are not protected, some of them close to a protected pattern
ok "class 3: code"                       'free apps/api/src/Program.cs'
ok "class 4: openapi"                    'free apps/api/openapi/openapi.json'
ok "class 2: package.json"               'free package.json'
ok "class 1: other BP document"          'free docs/business-processes/BP-002-access-platform/notes.md'
ok "class 1: README.md"                  'free README.md'
ok "BP document one level too deep"      'free docs/business-processes/BP-002/drafts/contract.md'
ok "not a CLAUDE.md"                     'free docs/MY-CLAUDE.md'
ok "not .claude/"                        'free .claude-context/context/product/issues-convention.md'
ok "not a decisions file"                'free .claude-context/context/decisions-notes.md'
ok "workflow name only looks like one"   'free scripts/ci/deploy-api.yml'

# 3. A list: only the protected paths, in input order, once each
printf '%s\n' apps/api/src/A.cs .claude/hooks/run-record.sh docs/domain/person.md \
  apps/api/src/A.cs .claude/hooks/run-record.sh >"$W/list"
bash "$S" - <"$W/list" >"$W/3.out"; expect "list" 0 $?
ok "list: protected paths, in order, once" '[ "$(cat "$W/3.out")" = "$(printf "%s\n" .claude/hooks/run-record.sh docs/domain/person.md)" ]'

# 4. A diff with no protected path: nothing printed, exit 0
printf '%s\n' apps/api/src/A.cs apps/web/app/page.tsx >"$W/none"
bash "$S" - <"$W/none" >"$W/4.out"; expect "none" 0 $?
ok "none: nothing printed" '[ ! -s "$W/4.out" ]'
printf '' | bash "$S" - >"$W/4b.out"; expect "empty input" 0 $?
ok "empty input: nothing printed" '[ ! -s "$W/4b.out" ]'

# 5. A branch read from git: changed, added, deleted and renamed paths against its base
G="$W/repo"; git init -q -b main "$G"
gitq() { git -C "$G" -c user.name=t -c user.email=t@t -c commit.gpgsign=false "$@"; }
mkdir -p "$G/.claude/hooks" "$G/apps/api" "$G/docs/domain"
echo a >"$G/.claude/hooks/old.sh"; echo a >"$G/apps/api/A.cs"; echo a >"$G/SECURITY.md"
gitq add -A; gitq commit -qm base
gitq switch -qc work
gitq mv .claude/hooks/old.sh apps/api/moved.sh        # a protected path renamed out
echo b >>"$G/apps/api/A.cs"                           # a free path changed
echo a >"$G/docs/domain/new.md"                       # a protected path added
gitq rm -q SECURITY.md                                # a protected path deleted
gitq add -A; gitq commit -qm work
(cd "$G" && bash "$S" main) >"$W/5.out"; expect "git" 0 $?
ok "git: renamed-out, deleted and added protected paths" '[ "$(sort "$W/5.out")" = "$(printf "%s\n" .claude/hooks/old.sh SECURITY.md docs/domain/new.md | sort)" ]'
ok "git: only the branch's changes" '! grep -q apps/ "$W/5.out"'
(cd "$G" && bash "$S" no-such-base) >/dev/null 2>&1; expect "git: unknown base" 2 $?

# 5b. Another repository's profile: its own table, every path protected
jq -n '{schema: "agent-profile/1", protected_paths: [{class: 9, patterns: ["**"]}]}' > "$W/all.json"
ok "another profile: any path protected" '[ "$(printf "%s\n" main.tf modules/a/b.tf | AGENT_PROFILE="$W/all.json" bash "$S" - 2>/dev/null)" = "$(printf "%s\n" main.tf modules/a/b.tf)" ]'
jq -n '{schema: "agent-profile/1", protected_paths: [{class: 6, patterns: [".github/**"]}]}' > "$W/gh.json"
ok "another profile: its table only" '[ -z "$(printf "%s\n" .claude/x docs/domain/p.md | AGENT_PROFILE="$W/gh.json" bash "$S" - 2>/dev/null)" ]'
printf '.claude/x\n' | AGENT_PROFILE="$W/none.json" bash "$S" - >/dev/null 2>"$W/5b.err"; expect "no profile: refused" 2 $?
ok "no profile: says so" 'grep -qF "profile" "$W/5b.err"'
jq -n '{schema: "agent-profile/1", protected_paths: []}' > "$W/empty.json"
printf '.claude/x\n' | AGENT_PROFILE="$W/empty.json" bash "$S" - >/dev/null 2>&1; expect "no pattern: refused" 2 $?

# 6. Usage
bash "$S" >/dev/null 2>&1; expect "usage: no argument" 2 $?
bash "$S" a b >/dev/null 2>&1; expect "usage: two arguments" 2 $?

echo "passed: $pass, failed: $fail"
[ "$fail" -eq 0 ]
