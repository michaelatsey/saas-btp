#!/usr/bin/env bash
# Tests the agent-delivery plugin as a whole (issue #460, ADR-ORG-016): its tooling names no
# repository, owner, login, application path or label, since those come from each repository's
# profile; its manifest, hooks and marketplace entry point at files that exist; its scripts are
# executable.
#
#   bash plugins/agent-delivery/tooling.test.sh   # from the repository root
set -u
PLUG="$(cd "$(dirname "$(realpath "$0")")" && pwd)"
ROOT="$(git -C "$PLUG" rev-parse --show-toplevel)"
pass=0; fail=0
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }

# 1. No value of one repository in the tooling. Tests, READMEs and the manifest may name them;
#    a shell comment may cite an issue or a decision, but holds no value the tooling reads.
VALUES='michaelatsey|saas-btp|atseandco|michaelatse-bot|(^|[^A-Za-z0-9_-])apps/|\.claude-context|(type|prio|ctx):[a-z*]'
hits="$(cd "$PLUG" && git ls-files -co --exclude-standard . \
  | grep -v -E '(\.test\.sh|README\.md|\.claude-plugin/plugin\.json)$' \
  | while IFS= read -r f; do
      grep -n -H -E "$VALUES" -- "$f" | grep -v -E '^[^:]+:[0-9]+:[[:space:]]*#'
    done)"
ok "no repository value in the tooling" '[ -z "$hits" ]'
[ -z "$hits" ] || printf '%s\n' "$hits" | sed 's/^/  /'

# 2. The manifest and the marketplace entry
ok "plugin.json: valid, named agent-delivery" 'jq -e ".name == \"agent-delivery\" and (.version | type == \"string\")" "$PLUG/.claude-plugin/plugin.json" >/dev/null'
ok "marketplace: lists the plugin at its directory" \
  '[ "$(jq -r ".plugins[] | select(.name == \"agent-delivery\") | .source" "$ROOT/.claude-plugin/marketplace.json")" = "./plugins/agent-delivery" ]'
ok "skill: fix-issue's frontmatter names it" 'sed -n 2p "$PLUG/skills/fix-issue/SKILL.md" | grep -qx "name: fix-issue"'
ok "agent: reviewer's frontmatter names it" 'sed -n 2p "$PLUG/agents/reviewer.md" | grep -qx "name: reviewer"'

# 3. Every hook command runs a script of the plugin that exists and is executable
missing=""
while IFS= read -r cmd; do
  f="$(sed -E 's#^"\$\{CLAUDE_PLUGIN_ROOT\}/([^"]+)".*#\1#' <<<"$cmd")"
  [ -x "$PLUG/$f" ] || missing="$missing $f"
done < <(jq -r '.hooks[][].hooks[].command' "$PLUG/hooks/hooks.json")
ok "hooks: every command is an executable script of the plugin" '[ -z "$missing" ]'
[ -z "$missing" ] || echo "  missing or not executable:$missing"

# 4. Every script of the plugin is executable
notx="$(cd "$PLUG" && git ls-files -co --exclude-standard . | grep -E '\.sh$|/bin/' | while IFS= read -r f; do [ -x "$f" ] || echo "$f"; done)"
ok "every script is executable" '[ -z "$notx" ]'
[ -z "$notx" ] || printf '  %s\n' $notx

# 5. The skill reaches its scripts through the plugin root, never through a repository path
ok "SKILL.md: scripts through \${CLAUDE_PLUGIN_ROOT}" '! grep -nE "(^|[^}])/?\.claude/(skills|hooks|agents|identity)/" "$PLUG/skills/fix-issue/SKILL.md"'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
