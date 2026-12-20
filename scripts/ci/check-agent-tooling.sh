#!/usr/bin/env bash
#
# Checks that this repository uses the agent tooling as ADR-ORG-016 decides (issue #460), against
# a checkout of atseandco/agent-delivery at the pinned commit:
#   - .claude/settings.json registers the marketplace atseandco-agents from the GitHub repository
#     atseandco/agent-delivery, pinned by `ref` to a full commit SHA, which is the checkout's
#     HEAD, and enables agent-delivery@atseandco-agents;
#   - its statusLine runs run-record.sh statusline from the installed copy of that commit: the
#     plugin cache path names the version of the checkout's plugin manifest, as Claude Code
#     names a cached plugin's directory (cache/<marketplace>/<plugin>/<version>/);
#   - .claude/agent-profile.json passes the plugin's `agent-delivery-profile check`;
#   - the repository keeps no copy of the tooling: no plugins/agent-delivery/, no
#     .claude-plugin/marketplace.json.
# Every departure is reported, not only the first.
#
#   check-agent-tooling.sh <agent-delivery checkout> [<repository root>]
#
# The root defaults to the work tree of the current directory. Exit 0 when every check passes,
# 1 when one fails, 2 on usage or an unreadable input.

set -uo pipefail

die() { echo "check-agent-tooling: $1" >&2; exit 2; }
command -v jq >/dev/null 2>&1 || die "jq is required"

[ $# -ge 1 ] && [ $# -le 2 ] || die "usage: check-agent-tooling.sh <agent-delivery checkout> [<repository root>]"
AD="$1"
[ -d "$AD" ] || die "no such checkout: $AD"
ROOT="${2:-$(git rev-parse --show-toplevel 2>/dev/null)}"
[ -n "$ROOT" ] && [ -d "$ROOT" ] || die "no repository root"
ROOT="$(cd "$ROOT" && pwd)"

MARKET="atseandco-agents"
PLUGIN="agent-delivery"
SOURCE_REPO="atseandco/agent-delivery"
SETTINGS="$ROOT/.claude/settings.json"
PROFILE="$ROOT/.claude/agent-profile.json"
MANIFEST="$AD/plugins/$PLUGIN/.claude-plugin/plugin.json"

jq -e . "$SETTINGS" > /dev/null 2>&1 || die "not readable as JSON: .claude/settings.json"
version="$(jq -r '.version // empty' "$MANIFEST" 2>/dev/null)" || version=""
[ -n "$version" ] || die "no version in the checkout's plugins/$PLUGIN/.claude-plugin/plugin.json"
head="$(git -C "$AD" rev-parse HEAD 2>/dev/null)" || die "the checkout is not a git work tree: $AD"

failed=0
fail() { echo "FAIL $1"; failed=1; }

src="$(jq -c --arg m "$MARKET" '.extraKnownMarketplaces[$m].source // empty' "$SETTINGS")"
[ "$(jq -r '.source // empty' <<<"${src:-{\}}")" = github ] && [ "$(jq -r '.repo // empty' <<<"${src:-{\}}")" = "$SOURCE_REPO" ] \
  || fail ".claude/settings.json: extraKnownMarketplaces.$MARKET.source is not {source: github, repo: $SOURCE_REPO}: ${src:-absent}"
ref="$(jq -r '.ref // empty' <<<"${src:-{\}}")"
if ! [[ "$ref" =~ ^[0-9a-f]{40}$ ]]; then
  fail ".claude/settings.json: extraKnownMarketplaces.$MARKET.source.ref is not a full commit SHA: ${ref:-absent}"
elif [ "$ref" != "$head" ]; then
  fail ".claude/settings.json pins $ref, the checkout is at $head"
fi

[ "$(jq -r --arg p "$PLUGIN@$MARKET" '.enabledPlugins[$p] // false' "$SETTINGS")" = true ] \
  || fail ".claude/settings.json: enabledPlugins does not enable $PLUGIN@$MARKET"

expected="\"\${CLAUDE_CODE_PLUGIN_CACHE_DIR:-\$HOME/.claude/plugins}\"/cache/$MARKET/$PLUGIN/$version/hooks/run-record.sh statusline"
[ -x "$AD/plugins/$PLUGIN/hooks/run-record.sh" ] || fail "the checkout has no executable plugins/$PLUGIN/hooks/run-record.sh"
[ "$(jq -r '.statusLine.type // empty' "$SETTINGS")" = command ] && [ "$(jq -r '.statusLine.command // empty' "$SETTINGS")" = "$expected" ] \
  || fail ".claude/settings.json: statusLine is not {type: command, command: $expected}"

if [ ! -f "$PROFILE" ]; then
  fail ".claude/agent-profile.json is missing"
elif ! (cd "$ROOT" && AGENT_PROFILE="$PROFILE" "$AD/plugins/$PLUGIN/bin/agent-delivery-profile" check); then
  fail ".claude/agent-profile.json: agent-delivery-profile check refused it (output above)"
fi

[ -e "$ROOT/plugins/$PLUGIN" ] && fail "the repository keeps a copy of the plugin: plugins/$PLUGIN"
[ -e "$ROOT/.claude-plugin/marketplace.json" ] && fail "the repository keeps a marketplace: .claude-plugin/marketplace.json"

[ "$failed" -eq 0 ] || exit 1
echo "agent tooling: pinned $head, version $version, profile valid"
