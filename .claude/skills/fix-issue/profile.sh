#!/usr/bin/env bash
#
# The repository profile of the agent tooling (issue #460, ADR-ORG-016): what /fix-issue, the
# agreement review and their hooks need to know about the repository they run in, kept in that
# repository, so that the tooling itself names no repository.
#
#   profile.sh check            checks the profile; /fix-issue runs it before step 1
#   profile.sh get <key>        prints a value (a dotted path): a string raw, anything else JSON
#   profile.sh patterns         prints the protected-path table, "<class> <glob>" per line
#   profile.sh verify           reads changed paths on stdin, prints each verification rule
#                               they trigger, one JSON object per line, in the profile's order
#   profile.sh regex <glob>     prints the anchored ERE of a glob, as the other commands match it
#
# The profile is AGENT_PROFILE, or else .claude/agent-profile.json at the root of the git work
# tree. Its format is "agent-profile/1"; every key is required, no other is accepted, and "$comment"
# is allowed at its top level and in each table entry:
#   repository          "<owner>/<name>"
#   logins              { agent, maintainer }: the GitHub logins whose comments the tooling trusts
#   decisions_index     path of the decisions index the plan and the reviews check
#   issues              { convention: path, classification: "labels" | "native-types",
#                         labels: [label or "<prefix>:*" pattern the agents may set] }
#   protected_paths     [ { class: 1..9 (ADR-ORG-009), patterns: [glob] } ], at least one pattern
#   verification        [ { paths: [glob], instructions: path } | { paths: [glob], commands: [cmd] } ]
#   run_bounds          { attempts_per_issue, main_moved_free_stops_per_issue, minutes_per_run,
#                         minutes_per_codex_review }: integers, 0 or more
# Paths are relative to the work tree's root, never absolute and never through "..". In a glob,
# "**" alone is any path, "**/" any number of directories, a trailing "/**" anything below the
# directory, "*" anything within one path segment.
#
# Exit: 0 done; 2 usage; 3 no profile, an invalid one (each problem named, key first), or an
# unknown key.

set -uo pipefail

die() { local code="$1"; shift; echo "profile: $*" >&2; exit "$code"; }
command -v jq > /dev/null || die 2 "jq is required"

profile_path() {
  if [ -n "${AGENT_PROFILE:-}" ]; then printf '%s' "$AGENT_PROFILE"; return; fi
  local top; top="$(git rev-parse --show-toplevel 2> /dev/null)" || die 3 "not inside a git work tree, and AGENT_PROFILE is not set"
  printf '%s/.claude/agent-profile.json' "$top"
}

# Every problem of the profile, "<key>: <problem>" per line; nothing when it is valid.
problems() {
  jq -r '
    def str: type == "string" and length > 0;
    def rel: str and (startswith("/") | not) and ((split("/") | index("..")) == null);
    def nat: type == "number" and . >= 0 and . == floor;
    def strs: type == "array" and all(.[]; str);
    def only($k; $at): (keys - $k - ["$comment"])[] | "\($at)\(.): unknown key";
    def need($k; $at): ($k - keys)[] | "\($at)\(.): missing";
    if type != "object" then "(root): not an object" else
    ["schema","repository","logins","decisions_index","issues","protected_paths","verification","run_bounds"] as $top
    | only($top; ""), need($top; ""),
      (if has("schema") and .schema != "agent-profile/1" then "schema: \(.schema | tojson), expected \"agent-profile/1\"" else empty end),
      (if has("repository") and (.repository | type == "string" and test("^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$") | not) then "repository: not \"<owner>/<name>\"" else empty end),
      (.logins // null | if . == null then empty elif type != "object" then "logins: not an object" else
         only(["agent","maintainer"]; "logins."), need(["agent","maintainer"]; "logins."),
         (to_entries[] | select(.key != "$comment" and (.value | str | not)) | "logins.\(.key): not a non-empty string")
       end),
      (if has("decisions_index") and (.decisions_index | rel | not) then "decisions_index: not a relative path inside the work tree" else empty end),
      (.issues // null | if . == null then empty elif type != "object" then "issues: not an object" else
         only(["convention","classification","labels"]; "issues."), need(["convention","classification","labels"]; "issues."),
         (if has("convention") and (.convention | rel | not) then "issues.convention: not a relative path inside the work tree" else empty end),
         (if has("classification") and (.classification | IN("labels","native-types") | not) then "issues.classification: \(.classification | tojson), expected \"labels\" or \"native-types\"" else empty end),
         (if has("labels") and (.labels | type == "array" and all(.[]; type == "string" and length > 0) | not) then "issues.labels: not a list of labels" else empty end)
       end),
      (.protected_paths // null | if . == null then empty elif type != "array" then "protected_paths: not a list" else
         (if ([.[] | .patterns? // [] | .[]] | length) == 0 then "protected_paths: no pattern" else empty end),
         (to_entries[] | .key as $i | .value | "protected_paths[\($i)]." as $at
          | if type != "object" then "protected_paths[\($i)]: not an object" else
              only(["class","patterns"]; $at), need(["class","patterns"]; $at),
              (if has("class") and (.class | nat and . >= 1 and . <= 9 | not) then "\($at)class: not an integer from 1 to 9" else empty end),
              (if has("patterns") and (.patterns | strs and length > 0 | not) then "\($at)patterns: not a non-empty list of globs" else empty end)
            end)
       end),
      (.verification // null | if . == null then empty elif type != "array" or length == 0 then "verification: not a non-empty list" else
         (to_entries[] | .key as $i | .value | "verification[\($i)]" as $at
          | if type != "object" then "\($at): not an object" else
              only(["paths","instructions","commands"]; "\($at)."), need(["paths"]; "\($at)."),
              (if has("paths") and (.paths | strs and length > 0 | not) then "\($at).paths: not a non-empty list of globs" else empty end),
              (if (has("instructions") and has("commands")) or ((has("instructions") or has("commands")) | not)
                 then "\($at): exactly one of instructions or commands" else empty end),
              (if has("instructions") and (.instructions | rel | not) then "\($at).instructions: not a relative path inside the work tree" else empty end),
              (if has("commands") and (.commands | strs and length > 0 | not) then "\($at).commands: not a non-empty list of commands" else empty end)
            end)
       end),
      (.run_bounds // null | if . == null then empty elif type != "object" then "run_bounds: not an object" else
         ["attempts_per_issue","main_moved_free_stops_per_issue","minutes_per_run","minutes_per_codex_review"] as $b
         | only($b; "run_bounds."), need($b; "run_bounds."),
           (to_entries[] | select(.key != "$comment" and (.value | nat | not)) | "run_bounds.\(.key): not an integer, 0 or more")
       end)
    end' "$1"
}

load() { # -> PROFILE, after checking it
  PROFILE="$(profile_path)"
  [ -f "$PROFILE" ] || die 3 "no profile at $PROFILE"
  jq -e . "$PROFILE" > /dev/null 2>&1 || die 3 "$PROFILE: not a JSON document"
  local p; p="$(problems "$PROFILE")" || die 3 "$PROFILE: cannot be read"
  if [ -n "$p" ]; then
    printf 'profile: %s\n' "$p" >&2
    die 3 "$PROFILE: invalid ($(grep -c . <<<"$p") problem(s)); fix it in an issue the maintainer approves (ADR-ORG-009)"
  fi
}

to_regex() {
  local g="$1" r
  [ "$g" = "**" ] && { printf '^.*$'; return; }
  r="$(sed -e 's/[.+?()|^$[]/\\&/g' \
           -e 's#\*\*/#\x01#g' -e 's#/\*\*$#\x02#' \
           -e 's#\*#[^/]*#g' \
           -e 's#\x01#(.*/)?#g' -e 's#\x02#/.*#' <<<"$g")"
  printf '^%s$' "$r"
}

case "${1:-}" in
  check)
    [ $# -eq 1 ] || die 2 "usage: profile.sh check"
    load; echo "profile: valid ($PROFILE)" ;;
  get)
    [ $# -eq 2 ] || die 2 "usage: profile.sh get <key>"
    load
    jq -er --arg k "$2" 'getpath($k | split(".")) | if . == null then error("unknown") elif type == "string" then . else tojson end' \
      "$PROFILE" 2> /dev/null || die 3 "no key $2 in $PROFILE" ;;
  patterns)
    load; jq -r '.protected_paths[] | .class as $c | .patterns[] | "\($c) \(.)"' "$PROFILE" ;;
  verify)
    load
    changed="$(cat)"
    n="$(jq '.verification | length' "$PROFILE")"
    for ((i = 0; i < n; i++)); do
      hit=0
      while IFS= read -r g; do
        re="$(to_regex "$g")"
        while IFS= read -r path; do
          [ -n "$path" ] && [[ "$path" =~ $re ]] && { hit=1; break; }
        done <<<"$changed"
        [ "$hit" -eq 1 ] && break
      done < <(jq -r --argjson i "$i" '.verification[$i].paths[]' "$PROFILE")
      if [ "$hit" -eq 1 ]; then jq -c --argjson i "$i" '.verification[$i] | del(."$comment")' "$PROFILE"; fi
    done ;;
  regex)
    [ $# -eq 2 ] || die 2 "usage: profile.sh regex <glob>"
    to_regex "$2"; echo ;;
  *) die 2 "usage: profile.sh check | get <key> | patterns | verify | regex <glob>" ;;
esac
