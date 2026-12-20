#!/usr/bin/env bash
#
# Tests scripts/ci/check-agent-tooling.sh (issue #460, ADR-ORG-016) on fixtures built at runtime
# under mktemp -d: a stand-in checkout of atseandco/agent-delivery (a git repository with the
# plugin's manifest, its run-record.sh and a stub agent-delivery-profile) and a stand-in
# repository root with .claude/settings.json and .claude/agent-profile.json. Nothing reaches
# the network.
#
#   bash scripts/ci/check-agent-tooling.test.sh   # from the repository root

set -uo pipefail

CHECK="$PWD/scripts/ci/check-agent-tooling.sh"
[ -f "$CHECK" ] || { echo "no such script: $CHECK" >&2; exit 2; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
pass=0; fail=0

expect() { # name expected-exit actual-exit
  if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass + 1))
  else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail + 1)); fi
}
ok() { # name condition
  if eval "$2"; then echo "PASS $1"; pass=$((pass + 1)); else echo "FAIL $1"; fail=$((fail + 1)); fi
}

# The stand-in checkout of atseandco/agent-delivery, version 9.9.9.
AD="$work/agent-delivery"; P="$AD/plugins/agent-delivery"
mkdir -p "$P/.claude-plugin" "$P/hooks" "$P/bin"
printf '{"name": "agent-delivery", "version": "9.9.9"}\n' > "$P/.claude-plugin/plugin.json"
printf '#!/usr/bin/env bash\nexit 0\n' > "$P/hooks/run-record.sh"
# The stub records its arguments, its working directory and AGENT_PROFILE, and exits with
# STUB_PROFILE_EXIT.
cat > "$P/bin/agent-delivery-profile" <<STUB
#!/usr/bin/env bash
printf '%s|%s|%s\n' "\$*" "\$PWD" "\${AGENT_PROFILE:-}" >> "$work/profile-calls"
exit "\${STUB_PROFILE_EXIT:-0}"
STUB
chmod +x "$P/hooks/run-record.sh" "$P/bin/agent-delivery-profile"
git -C "$AD" init -q
git -C "$AD" -c user.name=t -c user.email=t@example.invalid add -A
git -C "$AD" -c user.name=t -c user.email=t@example.invalid commit -q -m fixture
SHA="$(git -C "$AD" rev-parse HEAD)"
OTHER="0123456789abcdef0123456789abcdef01234567"

STATUS='"${CLAUDE_CODE_PLUGIN_CACHE_DIR:-$HOME/.claude/plugins}"/cache/atseandco-agents/agent-delivery/9.9.9/hooks/run-record.sh statusline'

# root <name> <jq filter applied to the valid settings>: a stand-in repository root.
root() {
  local r="$work/$1"
  mkdir -p "$r/.claude"
  echo '{"schema": "agent-profile/1"}' > "$r/.claude/agent-profile.json"
  jq -n --arg sha "$SHA" --arg status "$STATUS" '{
      extraKnownMarketplaces: {"atseandco-agents": {source: {source: "github", repo: "atseandco/agent-delivery", ref: $sha}}},
      enabledPlugins: {"agent-delivery@atseandco-agents": true},
      statusLine: {type: "command", command: $status},
      permissions: {deny: []}
    }' | jq "$2" > "$r/.claude/settings.json"
  echo "$r"
}
run() { # name root -> output in $work/<name>.out, exit code echoed
  bash "$CHECK" "$AD" "$2" > "$work/$1.out" 2>&1; echo $?
}
says() { grep -qF -- "$2" "$work/$1.out"; }

# A valid pin, enabled plugin, status line and profile.
R="$(root valid .)"; rm -f "$work/profile-calls"
expect "valid: accepted" 0 "$(run valid "$R")"
ok "valid: names the pin and the version" 'says valid "pinned $SHA, version 9.9.9"'
ok "valid: the profile check ran once, from the root, on the root's profile" \
  '[ "$(cat "$work/profile-calls")" = "check|$R|$R/.claude/agent-profile.json" ]'

# Each departure is refused, named.
R="$(root repo '.extraKnownMarketplaces["atseandco-agents"].source.repo = "michaelatsey/saas-btp"')"
expect "another repository: refused" 1 "$(run repo "$R")"
ok "another repository: named" 'says repo "atseandco/agent-delivery"'

R="$(root branch '.extraKnownMarketplaces["atseandco-agents"].source.ref = "main"')"
expect "a branch, not a commit: refused" 1 "$(run branch "$R")"
ok "a branch, not a commit: named" 'says branch "full commit SHA"'

R="$(root noref 'del(.extraKnownMarketplaces["atseandco-agents"].source.ref)')"
expect "no ref: refused" 1 "$(run noref "$R")"

R="$(root other --arg o "$OTHER" '.extraKnownMarketplaces["atseandco-agents"].source.ref = $o')"
expect "a pin other than the checkout: refused" 1 "$(run other "$R")"
ok "a pin other than the checkout: names both" 'says other "$OTHER" && says other "$SHA"'

R="$(root disabled '.enabledPlugins["agent-delivery@atseandco-agents"] = false')"
expect "plugin not enabled: refused" 1 "$(run disabled "$R")"
ok "plugin not enabled: named" 'says disabled "agent-delivery@atseandco-agents"'

R="$(root oldstatus '.statusLine.command |= sub("9\\.9\\.9"; "1.0.0")')"
expect "status line on another version: refused" 1 "$(run oldstatus "$R")"
ok "status line on another version: names the expected command" 'says oldstatus "$STATUS"'

R="$(root nostatus 'del(.statusLine)')"
expect "no status line: refused" 1 "$(run nostatus "$R")"

R="$(root profile .)"
STUB_PROFILE_EXIT=3 bash "$CHECK" "$AD" "$R" > "$work/profile.out" 2>&1; expect "invalid profile: refused" 1 $?
ok "invalid profile: named" 'says profile "agent-profile.json"'

R="$(root copy .)"; mkdir -p "$R/plugins/agent-delivery"
expect "a copy of the plugin in the repository: refused" 1 "$(run copy "$R")"
ok "a copy of the plugin: named" 'says copy "plugins/agent-delivery"'

R="$(root market .)"; mkdir -p "$R/.claude-plugin"; echo '{}' > "$R/.claude-plugin/marketplace.json"
expect "a marketplace in the repository: refused" 1 "$(run market "$R")"
ok "a marketplace in the repository: named" 'says market ".claude-plugin/marketplace.json"'

# Every departure is reported in one run, not only the first.
R="$(root two '.enabledPlugins = {} | del(.statusLine)')"
expect "two departures: refused" 1 "$(run two "$R")"
ok "two departures: both named" 'says two "agent-delivery@atseandco-agents" && says two "statusLine"'

# Unreadable inputs and usage.
R="$(root badjson .)"; echo '{' > "$R/.claude/settings.json"
expect "settings not JSON: unreadable" 2 "$(run badjson "$R")"
R="$(root nomanifest .)"
mv "$P/.claude-plugin/plugin.json" "$work/plugin.json.away"
expect "checkout without the plugin's manifest: unreadable" 2 "$(run nomanifest "$R")"
mv "$work/plugin.json.away" "$P/.claude-plugin/plugin.json"
bash "$CHECK" > /dev/null 2>&1; expect "no argument: usage" 2 $?
bash "$CHECK" "$work/nowhere" "$R" > /dev/null 2>&1; expect "no such checkout: usage" 2 $?

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
